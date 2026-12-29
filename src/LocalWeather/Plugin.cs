using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BepInEx.Configuration;
using BepInEx.Logging;
using CanopyRain;
using HarmonyLib;
using NuclearOption;
using NuclearOption.Effects.VolumetricClouds;
using UnityEngine;
using UnityEngine.Rendering;

namespace LocalWeather
{
    // Weather that differs from place to place and changes as you fly, instead of the mission's: the game's own clouds, laid out from a map with storms in it.
    // The rain follows the storms too, see RainLink. Single player only.
    // Started by Better Weather's own plugin; the name stays because the Debug Menu finds it by that.
    public sealed class Plugin : MonoBehaviour
    {
        private enum Sky { Off, Dynamic }

        private static Plugin me;
        private static ConfigFile Config;
        private static ManualLogSource Logger;

        internal static Plugin Begin(GameObject host, ConfigFile config, ManualLogSource log)
        {
            Config = config;
            Logger = log;
            return host.AddComponent<Plugin>();
        }

        private static readonly VolumetricCloudWeatherSettings blend = new VolumetricCloudWeatherSettings();

        private ConfigEntry<float> change;
        private ConfigEntry<bool> auto;
        private Harmony harmony;
        private Sky mode;
        private LevelInfo level;
        private VolumetricCloudSettings clouds;
        private VolumetricCloudWeatherSettings fair, thunder;
        private Texture2D original, map;
        private float[] red, green;
        private int wide, high;
        private StormMap.Ground ground;
        private Task painting;
        private ushort[] painted;
        private float[] falling;
        private List<StormMap.Cell> coming;     // the storms being painted; they count once the map is up
        private Director director;
        private Sky? wish;
        private bool quiet;
        private LevelInfo begun;
        private float nextPaint, nextLink, climate, moved, lastSet;
        private bool byHand, snap, snapping;     // the sky was set: the map being painted is to be there in one go, haze and mirrors with it
        private int layings;
        private double laying, slowest;     // milliseconds, for the log
        private float? churn;     // the game's own: how much faster than the clouds their fine detail slides
        private bool under;
        private Vector3 lastEye;
        private Material rainMaterial;
        private Vector2 way, pushed;     // where the storms head, and how far they were moved beyond what the wind did
        private float nextSay, fairAt = 0.25f, haste = 1f;
        private StormMap.Kind last = StormMap.Kind.Front;
        private readonly System.Random dice = new System.Random();
        private List<StormMap.Cell> cells = new List<StormMap.Cell>();
        private bool laid, reported, overhead;
        private float sayUntil;
        private string say = "";

        private void Awake()
        {
            me = this;
            RainLink.Log = Logger;
            auto = Config.Option("Weather", "Automatic", true, "Every single player mission gets weather that changes as you fly, instead of the one weather all over. How stormy it gets goes by the weather set for the mission, from mostly open sky to storm after storm. Off: the mission's own weather. Takes effect at once.");
            auto.SettingChanged += (_, _) => { LevelInfo now = NetworkSceneSingleton<LevelInfo>.i; if (now != null && Ready(now)) { begun = now; wish = auto.Value ? Sky.Dynamic : Sky.Off; quiet = false; } };
            change = Config.Option("Weather", "Change speed", 1f, new ConfigDescription("How fast the weather changes. At 1 a kind of sky lasts some 6 to 28 minutes and a storm takes 3 to 5 to build; 2 is twice as fast.", new AcceptableValueRange<float>(0.25f, 10f)));
            harmony = new Harmony("local.betterweather.sky");
            harmony.PatchAll(typeof(LocalSky));
            harmony.PatchAll(typeof(LocalLight));
            harmony.PatchAll(typeof(LocalMirror));
            Shadows.Log = Logger;
            Try("carrying the cloud shadows", () => { harmony.PatchAll(typeof(Shadows.Redraw)); harmony.PatchAll(typeof(Shadows.Between)); harmony.PatchAll(typeof(Shadows.Lay)); });
            Logger.LogInfo($"Changing weather ready: it starts by itself {auto.Value}");
        }

        private void OnDestroy()
        {
            harmony?.UnpatchSelf();
            Restore();
            RainLink.Disconnect();
            if (me == this) me = null;
        }

        private void Update()
        {
            LevelInfo now = NetworkSceneSingleton<LevelInfo>.i;
            if (mode != Sky.Off && (now == null || now != level)) { Restore(); mode = Sky.Off; wish = null; }     // the mission ended
            if (now != null && SceneSingleton<CameraStateManager>.i == null) return;     // the mission is being taken down: the camera goes a few frames before the level does
            if (painting != null && painting.IsCompleted) Lay();
            if (laid) { Drive(); Follow(); }
            if (auto.Value && now != null && now != begun && Ready(now)) { begun = now; wish = Sky.Dynamic; quiet = true; }     // each mission, once: switched off, it stays off
            if (wish.HasValue && painting == null) { Sky next = wish.Value; wish = null; Try("changing the sky", () => Step(next)); }
            else if (overhead && painting == null) { overhead = false; Try("a storm overhead", Overhead); }
            else if (laid && Asked()) Try("the weather asked for", Answer);
            else if (mode == Sky.Dynamic && laid) Try("the changing weather", Change);
        }

        // For the Debug Menu, which finds this (and the field `me`) by name. 0: a storm right above you.
        internal void Ask(int kind) { if (kind == 0) overhead = true; }

        // On top of whatever the weather is doing; where there is none yet, that starts too.
        private void Overhead()
        {
            if (mode != Sky.Dynamic || director == null) { quiet = true; Step(Sky.Dynamic); }
            if (mode != Sky.Dynamic || director == null) return;       // it said why
            Vector2 you = You();
            director.Overhead(you.x, you.y, Tuned.StormSize);
            nextPaint = 0f;
            Say("A storm is building right above you");
        }

        private static bool Ready(LevelInfo l) => GameManager.gameState == GameState.SinglePlayer && l.useVolumetricClouds && l.volumetricCloudSettings != null && SceneSingleton<CameraStateManager>.i != null && Time.timeSinceLevelLoad > 1f;

        // You, on the map: it slides along with the weather.
        private Vector2 You()
        {
            Vector3 at = SceneSingleton<CameraStateManager>.i.transform.position - Datum.originPosition;
            return new Vector2(at.x, at.z) - Drift;
        }

        private double? Blows => Wind.magnitude > 2f ? Math.Atan2(Wind.x, Wind.y) : (double?)null;

        // Has someone moved the weather setting (the Debug Menu's slider), and let go of it? The game's own wandering is far slower than a hand.
        private bool Asked()
        {
            float set = Mathf.Clamp01(level.conditions);
            if (Mathf.Abs(set - lastSet) > 0.004f) { byHand = true; moved = Time.unscaledTime; }
            lastSet = set;
            if (!byHand) return false;
            climate = set;
            if (Time.unscaledTime - moved < 0.1f) return false;     // still sliding
            byHand = false;
            return true;
        }

        // The sky it was set to, at once, whatever was out before.
        private void Answer()
        {
            Vector2 you = You();
            director.Wet = climate;
            director.Change(you.x, you.y, Tuned.StormSize, Blows, true, true);
            nextPaint = 0f; snap = true;
            Say($"Weather set to {climate:0.00}, now {Called()}");
            Logger.LogInfo("the weather was set: " + Tells());
        }

        private string Called() => director.Kind switch { StormMap.Kind.Clear => "mostly clear", StormMap.Kind.Showers => "showers", StormMap.Kind.Storms => "storms", StormMap.Kind.Cluster => "a great cluster of storms", _ => "a storm front on its way" };

        // The changing weather: moved on every frame, drawn afresh every few seconds, each time a little different.
        private void Change()
        {
            Vector2 you = You();
            float set = Mathf.Clamp01(level.conditions);
            director.Wet = set;
            if (Mathf.Abs(set - climate) > 0.12f)      // the game let its setting wander off: the sky follows in its own time
            {
                climate = set;
                director.Change(you.x, you.y, Tuned.StormSize, Blows, false);
                Logger.LogInfo("the setting wandered: " + Tells());
            }
            if (director.Step(Time.deltaTime * change.Value, you.x, you.y, Tuned.StormSize, Blows)) { climate = set; Logger.LogInfo("the weather turns: " + Tells()); }
            way = new Vector2((float)director.ToX, (float)director.ToZ); haste = (float)director.Haste;
            if (painting != null || Time.time < nextPaint) return;
            nextPaint = Time.time + (director.Hurried ? 0.3f : Mathf.Clamp(0.7f / change.Value, 0.3f, 1f));
            Draw(director.Cells(), (float)director.Cover, (float)director.Tall);
        }

        private string Tells() => $"{director.Kind}, {director.Alive} storm systems, heading {(Mathf.Atan2((float)director.ToX, (float)director.ToZ) * Mathf.Rad2Deg + 360f) % 360f:000}, for {director.Left / 60.0 / change.Value:0} minutes, setting {level.conditions:0.00}";

        private void Step(Sky next)
        {
            if (GameManager.gameState != GameState.SinglePlayer) { Say("Single player only"); return; }
            level = NetworkSceneSingleton<LevelInfo>.i;
            CameraStateManager view = SceneSingleton<CameraStateManager>.i;
            if (level == null || view == null || level.volumetricCloudSettings == null) { Say("Not in a mission"); return; }
            if (!level.useVolumetricClouds) { Say("Turn on volumetric clouds in the game's graphics settings"); return; }
            if (next == Sky.Off) { Restore(); mode = next; Say("Weather back to the mission's own"); return; }
            if (original == null && !Read()) { Say("The cloud map could not be read: see the log"); return; }

            Vector2 you = You();
            director = new Director(ground.Period, dice) { Kind = last, Wet = Mathf.Clamp01(level.conditions) };
            climate = lastSet = Mathf.Clamp01(level.conditions); byHand = false;
            director.Change(you.x, you.y, Tuned.StormSize, Blows, true);
            last = director.Kind;
            way = new Vector2((float)director.ToX, (float)director.ToZ); haste = (float)director.Haste;
            string what = "Changing weather, now " + Called();
            nextPaint = Time.time + 3f;
            Logger.LogInfo("the weather starts: " + Tells());
            Draw(director.Cells(), (float)director.Cover, (float)director.Tall);
            mode = next; lastSet = Mathf.Clamp01(level.conditions); byHand = false;
            Vector2 go = Going();
            string moving = go.magnitude < 0.5f ? "standing still" : $"heading {(Mathf.Atan2(go.x, go.y) * Mathf.Rad2Deg + 360f) % 360f:000} at {go.magnitude * 3.6f:0} km/h";
            if (quiet) Logger.LogInfo(what + ", " + moving); else Say(what + ", " + moving);
        }

        // much, tall: how much ordinary cloud there is between the storms, and how high, against the game's fair weather.
        private void Draw(List<StormMap.Cell> made, float much, float tall)
        {
            var fairMap = new StormMap.Preset { Cover = Mathf.Min(fair.baseCoverage * much, 0.6f), Tall = Mathf.Min(fair.tallCoverage * tall, 0.8f) };
            var openMap = new StormMap.Preset { Cover = fairMap.Cover * 0.45, Tall = fairMap.Tall * 0.5 };
            var stormMap = new StormMap.Preset { Cover = thunder.baseCoverage, Tall = 1.0 };
            coming = made;
            snapping = snap; snap = false;
            if (painted == null) { painted = new ushort[wide * high * 2]; falling = new float[wide * high]; }
            StormMap.Ground on = ground; ushort[] o = painted; float[] f = falling;     // its own: a task left behind by a mission's end keeps them
            painting = Task.Run(() => StormMap.Paint(on, made, fairMap, openMap, stormMap, o, f));
        }

        // The game's own map and presets, logged: they decide what the storms are made from.
        private bool Read()
        {
            clouds = level.volumetricCloudSettings;
            WeatherSet[] sets = clouds.weatherSets;
            fair = null; thunder = null;
            foreach (WeatherSet s in sets)
            {
                if (s == null || s.volumetricClouds == null) continue;
                VolumetricCloudWeatherSettings v = s.volumetricClouds;
                Logger.LogInfo($"preset {s.displayName} at {s.coverage:0.00}: cover {v.baseCoverage:0.00} tall {v.tallCoverage:0.00} thick {v.thickness:0} density {v.densityMultiplier:0.00} fog {v.ambientFog:0.00} dark {v.overcastDarkening:0.00} grey {v.atmosphereDesaturation:0.00} haze {v.atmosphereFogDarkening:0.00}");
                if (v.baseCoverage > 0.05f && (fair == null || Mathf.Abs(v.baseCoverage - 0.37f) < Mathf.Abs(fair.baseCoverage - 0.37f))) { fair = v; fairAt = s.coverage; }
                thunder = v;     // the last is the heaviest
            }
            Texture2D own = clouds.generation.macroField;
            if (fair == null || thunder == null || own == null) { Logger.LogWarning("no cloud presets or no cloud map"); return false; }
            wide = high = 512;     // the game's own is 128: too coarse to give a storm's edge any shape
            RenderTexture before = RenderTexture.active, rt = RenderTexture.GetTemporary(wide, high, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var copy = new Texture2D(wide, high, TextureFormat.RGBAFloat, false, true);
            try
            {
                Graphics.Blit(own, rt);
                RenderTexture.active = rt;
                copy.ReadPixels(new Rect(0f, 0f, wide, high), 0, 0);
                Color[] all = copy.GetPixels();
                red = new float[all.Length]; green = new float[all.Length];
                float low = 9f, top = -9f, sum = 0f, sumG = 0f;
                for (int i = 0; i < all.Length; i++) { red[i] = all[i].r; green[i] = all[i].g; low = Mathf.Min(low, red[i]); top = Mathf.Max(top, red[i]); sum += red[i]; sumG += green[i]; }
                Logger.LogInfo($"cloud map {own.name} {own.width}x{own.height} {own.graphicsFormat} mips {own.mipmapCount}, {clouds.generation.macroHorizontalPeriod:0} m across; cover {low:0.00} to {top:0.00}, mean {sum / all.Length:0.00}; tall mean {sumG / all.Length:0.00}");
                if (top - low < 0.01f) { Logger.LogWarning("the cloud map read back flat"); return false; }
            }
            finally { RenderTexture.active = before; RenderTexture.ReleaseTemporary(rt); Destroy(copy); }
            ground = new StormMap.Ground(red, green, wide, high, clouds.generation.macroHorizontalPeriod);
            original = own;
            return true;
        }

        private void Lay()
        {
            Task done = painting; painting = null;
            if (mode == Sky.Off) return;
            if (done.IsFaulted) { Logger.LogError(done.Exception); Restore(); mode = Sky.Off; Say("The storm map failed: see the log"); return; }
            Try("laying the map", () =>
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                bool first = !laid || map == null;
                if (map == null)
                    map = new Texture2D(wide, high, TextureFormat.RG32, original.mipmapCount > 1, true)
                    {
                        name = "Local weather map", hideFlags = HideFlags.HideAndDontSave, filterMode = original.filterMode, anisoLevel = original.anisoLevel,
                        wrapModeU = original.wrapModeU, wrapModeV = original.wrapModeV
                    };
                map.SetPixelData(painted, 0);
                map.Apply(true, false);
                cells = coming;
                if (first) { Use(map); nextLink = 0f; }
                if (!churn.HasValue) { churn = clouds.generation.erosionAdvectionMultiplier; clouds.generation.erosionAdvectionMultiplier = Mathf.Min(churn.Value, 1.1f); }     // at a storm's speed the edges would race
                if (!RainLink.On && Time.unscaledTime > nextLink) { nextLink = Time.unscaledTime + 60f; RainLink.Connect(); }
                if (RainLink.On)
                {
                    if (RainLink.Mask == null) RainLink.Mask = new Texture2D(wide, high, TextureFormat.RFloat, false, true) { name = "Local rain map", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
                    RainLink.Mask.SetPixelData(falling, 0);
                    RainLink.Mask.Apply(false, false);
                    RainLink.Thunder = cells.Exists(c => c.Power > 0.85);
                }
                laid = true;
                if (first) { Shadows.Forget(); Shadows.On = true; }
                if (snapping) { around = -1f; if (ReflectionProbeManager.i != null) ReflectionProbeManager.i.UpdateReflectionProbe(); }
                snapping = false;
                double took = watch.Elapsed.TotalMilliseconds; layings++; laying += took; if (took > slowest) slowest = took;
            });
        }

        // The renderer keeps its own handle on the map, made once, so that has to change with it.
        private void Use(Texture2D t)
        {
            clouds.generation.macroField = t;
            int changed = 0;
            foreach (VolumetricCloudFeature f in Resources.FindObjectsOfTypeAll<VolumetricCloudFeature>())
            {
                if (f.computeMacroFieldHandle == null || f.cloudSettings == null || f.cloudSettings.generation != clouds.generation) continue;
                f.computeMacroFieldHandle.Release();
                f.computeMacroFieldHandle = RTHandles.Alloc(t);
                changed++;
            }
            Logger.LogInfo($"cloud map now {t.name}, in {changed} renderer(s)");
        }

        private void Restore()
        {
            laid = under = snap = snapping = false;
            Shadows.On = false; Shadows.Forget();
            Split = false; around = -1f;
            if (pushed != Vector2.zero && level != null && level == NetworkSceneSingleton<LevelInfo>.i) level.NetworkvolumetricCloudOffset = level.volumetricCloudOffset - pushed;     // the mission's own clouds go back to where they were
            pushed = Vector2.zero;
            RainLink.Disconnect();
            if (original != null && clouds != null && clouds.generation != null) Try("putting the game's map back", () => Use(original));
            if (churn.HasValue && clouds != null && clouds.generation != null) clouds.generation.erosionAdvectionMultiplier = churn.Value;
            churn = null;
            original = null; red = green = null; painting = null; painted = null; falling = null; ground = null; director = null; cells = new List<StormMap.Cell>();
            if (map != null) Destroy(map);
            map = null;
        }

        // ---- What the rain asks ----
        internal static bool Laid => me != null && me.laid && me.level != null && me.level.useVolumetricClouds;
        internal static float RiseAt(Vector3 world) => me.Rise(world);
        internal static Vector2 Drift => me.level.volumetricCloudOffset;
        internal static Vector2 Way => me.Going();
        internal static Vector2 Wind => new Vector2(me.level.windVelocity.x, me.level.windVelocity.z);
        internal static float Period => me.clouds.generation.macroHorizontalPeriod;
        internal static float Base => me.level.cloudHeight - 250f;
        // The clouds' layer begins at Base, but they thicken so slowly there that the lowest 300 to 600 m of a storm cannot be seen
        // (measured in photos): what hangs from a cloud has to start this high.
        internal static float Seen => Base + Thickness * 0.075f;
        internal static float Thickness => Mathf.Max(me.thunder.thickness, 1f);
        internal static Vector3 Eye { get; private set; }
        internal static float Speed { get; private set; }

        internal static Material RainMaterial(System.Reflection.Assembly mod)
        {
            if (me.rainMaterial == null) me.rainMaterial = AccessTools.Method(mod.GetType("CanopyRain.RainAssets"), "Material")?.Invoke(null, null) as Material;
            return me.rainMaterial;
        }

        // How the storms travel: with the wind if there is any, at least at the set speed.
        private Vector2 Going()
        {
            Vector2 wind = new Vector2(level.windVelocity.x, level.windVelocity.z);
            float blows = wind.magnitude;
            return blows > 2f ? wind * (Mathf.Max(blows, Tuned.StormSpeed * haste) / blows) : way * Tuned.StormSpeed * haste;
        }

        // The game slides its clouds by the wind alone; this adds what is missing. Clouds, their shadows, rain, shafts and lightning all go by that one number.
        private void Drive()
        {
            Vector2 wind = new Vector2(level.windVelocity.x, level.windVelocity.z), go = Going();
            Vector2 more = go - wind;
            Vector2 step = more * Time.deltaTime;
            if (step != Vector2.zero) { level.NetworkvolumetricCloudOffset = level.volumetricCloudOffset + step; pushed += step; }
            if (Time.unscaledTime > nextSay)
            {
                nextSay = Time.unscaledTime + 60f;
                if (Split) Logger.LogInfo($"fog here {NearColor}, in the distance {FarColor} (storm around {around:0.00}), density {RenderSettings.fogDensity:0.000000}");
                if (layings > 0) Logger.LogInfo($"map laid {layings} times, {laying / layings:0.0} ms each, slowest {slowest:0.0} ms");
                layings = 0; laying = slowest = 0;
                Logger.LogInfo($"clouds have drifted {level.volumetricCloudOffset.x / 1000f:0.0}, {level.volumetricCloudOffset.y / 1000f:0.0} km, now {go.magnitude:0} m/s; mission wind {wind.magnitude:0.0} m/s; storm over you {StormAt(Eye):0.00}, sky drawn for {Here():0.00} (mission {level.conditions:0.00}), reflected light {(ReflectionProbeManager.i != null ? ReflectionProbeManager.i.probe.intensity : -1f):0.00}");
            }
        }

        private void Follow()
        {
            CameraStateManager view = SceneSingleton<CameraStateManager>.i;
            if (view == null) return;
            Eye = view.transform.position;
            Vector3 there = Eye - Datum.originPosition;
            if (Time.deltaTime > 0f) Speed = Mathf.Min((there - lastEye).magnitude / Time.deltaTime, 1500f);
            lastEye = there;
            RainLink.Step();
            float rain = (float)StormMap.Rain(Rise(Eye));
            if (under ? rain < 0.02f : rain > 0.1f) { under = !under; Logger.LogInfo((under ? "into" : "out of") + $" the rain at {there.x:0}, {there.z:0}, {there.y:0} m up"); }
        }

        private float StormAt(Vector3 world) => (float)StormMap.Murk(Rise(world));

        private float Rise(Vector3 world)
        {
            Vector3 p = world - Datum.originPosition;
            Vector2 drift = Drift;
            StormMap.At(cells, p.x - drift.x, p.z - drift.y, clouds.generation.macroHorizontalPeriod, out double rise, out _);
            return (float)rise;
        }

        // The weather at the camera on the game's own scale, 0 clear to 1 thunderstorm.
        private float Here()
        {
            CameraStateManager view = SceneSingleton<CameraStateManager>.i;
            return view == null ? fairAt : Mathf.Lerp(fairAt, 1f, StormAt(view.transform.position));
        }

        // The sky's picture and the light things reflect go by the mission's weather: while the game works those out, it is told the weather here.
        // Only for that long: the number itself is the mission's, and shared.
        private static void Tell(LevelInfo l, out float? own)
        {
            own = null;
            Plugin p = me;
            if (p == null || !p.laid || l == null || l != p.level || !l.useVolumetricClouds) return;
            try { float here = p.Here(); own = l.conditions; l.conditions = here; }
            catch (Exception e) { if (!p.reported) { p.reported = true; Logger.LogError(e); } }
        }

        [HarmonyPatch(typeof(LevelInfo), "ApplyVolumetricWeatherAtmosphere")]
        private static class LocalLight
        {
            private static void Prefix(LevelInfo __instance, out float? __state) => Tell(__instance, out __state);
            private static void Finalizer(LevelInfo __instance, float altitude, float? __state)
            {
                if (!__state.HasValue) return;
                __instance.conditions = __state.Value;
                try { me.Distance(altitude); }
                catch (Exception e) { Split = false; if (!me.reported) { me.reported = true; Logger.LogError(e); } }
            }
        }

        internal static bool Split { get; private set; }            // the far fog has a colour of its own
        internal static Color NearColor { get; private set; }
        internal static Color FarColor { get; private set; }
        private float around = -1f, nextAround, aroundAim;

        // The game has one fog colour for the whole world and it takes the weather over your head: under a storm all the land to the horizon goes grey, sunlit or not.
        // But that fog is only thick far away. So it goes by the weather out there, with a little of here; the haze under each storm is another thing, and stays with it.
        private void Distance(float altitude)
        {
            Split = false;
            if (Time.unscaledTime >= nextAround || around < 0f)
            {
                nextAround = Time.unscaledTime + 0.5f;
                CameraStateManager view = SceneSingleton<CameraStateManager>.i;
                if (view == null) return;
                Vector3 from = view.transform.position;
                float sum = 0f;
                for (int i = 0; i < 24; i++)
                {
                    float a = i * Mathf.PI / 12f, far = 12000f + 9000f * (i % 3);
                    sum += StormAt(from + new Vector3(Mathf.Sin(a) * far, 0f, Mathf.Cos(a) * far));
                }
                aroundAim = Mathf.Lerp(sum / 24f, StormAt(from), 0.2f);
                if (around < 0f) around = aroundAim;
            }
            around += (aroundAim - around) * (1f - Mathf.Exp(-Time.deltaTime / 3f));
            float up = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(level.cloudHeight, level.cloudHeight + thunder.thickness, altitude));
            Color clear = level.volumetricClearFogColor;
            Color grey = LevelInfo.ApplyAtmosphereTone(clear, Mathf.Lerp(fair.atmosphereDesaturation, thunder.atmosphereDesaturation, around), Mathf.Lerp(fair.atmosphereFogDarkening, thunder.atmosphereFogDarkening, around));
            NearColor = RenderSettings.fogColor;
            RenderSettings.fogColor = Color.Lerp(clear, grey, up);
            FarColor = RenderSettings.fogColor;                      // as the engine keeps it
            RenderSettings.skybox.SetColor(LevelInfo.id_FogColor, FarColor);
            Split = true;
        }

        [HarmonyPatch(typeof(ReflectionProbeManager), nameof(ReflectionProbeManager.UpdateReflectionProbe))]
        private static class LocalMirror
        {
            private static void Prefix(ReflectionProbeManager __instance, out float? __state) => Tell(__instance.levelInfo, out __state);
            private static void Finalizer(ReflectionProbeManager __instance, float? __state) { if (__state.HasValue) __instance.levelInfo.conditions = __state.Value; }
        }

        // The map-wide numbers: half and half, which leaves the map as painted, one thickness for all, and the light of the place you are in.
        [HarmonyPatch(typeof(VolumetricCloudSettings), nameof(VolumetricCloudSettings.GetWeather))]
        private static class LocalSky
        {
            private static void Postfix(VolumetricCloudSettings __instance, ref VolumetricCloudWeatherState __result)
            {
                Plugin p = me;
                if (p == null || !p.laid || p.level == null || __instance != p.clouds) return;
                try
                {
                    CameraStateManager view = SceneSingleton<CameraStateManager>.i;
                    if (view == null) return;
                    float s = p.StormAt(view.transform.position);
                    VolumetricCloudWeatherSettings a = p.fair, b = p.thunder;
                    blend.baseCoverage = blend.tallCoverage = 0.5f;
                    blend.thickness = b.thickness;
                    blend.densityMultiplier = 0.5f * (a.densityMultiplier + b.densityMultiplier);
                    blend.ambientFog = Mathf.Lerp(a.ambientFog, b.ambientFog, Split ? p.around : s);     // far off, under all clouds alike: not thicker everywhere because you are under one
                    blend.overcastDarkening = Mathf.Lerp(a.overcastDarkening, b.overcastDarkening, s);
                    blend.atmosphereDesaturation = Mathf.Lerp(a.atmosphereDesaturation, b.atmosphereDesaturation, s);
                    blend.atmosphereFogDarkening = Mathf.Lerp(a.atmosphereFogDarkening, b.atmosphereFogDarkening, s);
                    __result = new VolumetricCloudWeatherState(blend);
                }
                catch (Exception e) { if (!p.reported) { p.reported = true; Logger.LogError(e); } }
            }
        }

        // ---- Small things ----
        private void Say(string text) { say = "Weather: " + text; sayUntil = Time.unscaledTime + 5f; Logger.LogInfo(text); }
        private void OnGUI() { if (Time.unscaledTime < sayUntil) GUI.Box(new Rect(Screen.width * 0.5f - 260f, 90f, 520f, 28f), say); }
        private void Try(string what, Action a) { try { a(); } catch (Exception e) { Logger.LogError(what + ": " + e); } }
    }
}
