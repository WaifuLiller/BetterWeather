using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace CanopyRain
{
    // Each frame: how hard it rains where the player's aircraft is (the mission's weather, below the cloud tops), how
    // much water is on the canopy (it builds up in rain, dries slowly parked and blows off fast at speed), how far the
    // airflow has pushed it back, and the canopy glass to draw it on. Hands the rain pass to the cockpit camera.
    // After the others: an aircraft mod moves its wiper blades in LateUpdate too, and the water goes by where they are in this frame.
    [DefaultExecutionOrder(1000)]
    internal sealed class RainController : MonoBehaviour
    {
        private readonly RainPass pass = new RainPass();
        private readonly WorldRainPass world = new WorldRainPass();
        private readonly LightningPass flashes = new LightningPass();
        private LightningStorm storm;
        private readonly ShaftPass shafts = new ShaftPass();
        private readonly WetSkinPass skins = new WetSkinPass(false), ownSkin = new WetSkinPass(true);
        private readonly Dictionary<Aircraft, WetSkin> wetSkins = new Dictionary<Aircraft, WetSkin>();
        private float nextSkins;
        private readonly RainSound sound = new RainSound();
        private float soundOpen = 1f, soundHeight, nextHeight;
        private int soundFailed, flashFailed;                     // how often; tried again a few times, some seconds later
        private float soundAgain, flashAgain;
        private Vector3 falls, blows;                             // the rain's motion and the wind, for while the game is paused
        private readonly GlowPass glow = new GlowPass();
        private readonly RainLamps lamps = new RainLamps();
        private readonly RotorRain rotors = new RotorRain();
        private static readonly int GroundWetId = Shader.PropertyToID("_RainGroundWet");
        private readonly RainSim sim = new RainSim();
        private readonly LevelGlass lying = new LevelGlass();
        private readonly Wipers wipers = new Wipers();
        private float onGlass;                                    // for the aircraft's wipers (WIPERS.md): 0 dry, about 0.5 in a thunderstorm
        private static readonly int OnGlassId = Shader.PropertyToID("_CanopyRainOnGlass");
        private float slowed;                                     // 0 at full speed, 1 in slow motion or paused
        private Vector3 rainFallen, lastCam, camVelocity, steady;
        private static readonly float[] StreakMany = { 5000f, 28000f, 40000f }, StreakShows = { 0.38f, 0.25f, 0.17f }, StreakWidth = { 0.7f, 0.6f, 0.55f }, StreakNear = { 1.6f, 2.8f, 8.4f };     // each box starts where the one inside thins out
        private readonly RainShelter shelter = new RainShelter();
        private readonly Dictionary<Aircraft, BodyRunoff> bodies = new Dictionary<Aircraft, BodyRunoff>();
        private readonly List<Aircraft> near = new List<Aircraft>(), gone = new List<Aircraft>();
        private readonly RaycastHit[] under = new RaycastHit[32];
        private float nextBodies;
        private readonly Drips drips = new Drips();
        private const float DripScale = 1.25f;                    // times their size falling drips are drawn: the rain is drawn 2.5 times
        private readonly Downpour pour = new Downpour();
        private float camTime, runoff, openness = 1f, gusts;
        private bool camKnown;
        private Aircraft aircraft;
        private Vector4 canopy;
        private float wet, misted, clouded, travel, clock, nextLog;
        private readonly GlassFrost frost = new GlassFrost();
        private readonly CloudIce rime = new CloudIce();
        private float inCloud;                              // 0..1, how thick the cloud is that the aircraft is in
        private static readonly int RimeId = Shader.PropertyToID("_RainRime");
        private static readonly int FrostId = Shader.PropertyToID("_RainFrost");
        private bool active, hooked, reported, surveyed;
        private Vector3 smoothAir, lastVelocity, pulled;

        private static readonly int AircraftId = Shader.PropertyToID("_RainAircraft");
        private static readonly int CanopyId = Shader.PropertyToID("_RainCanopy");
        private static readonly int StateId = Shader.PropertyToID("_RainState");
        private static readonly int LookId = Shader.PropertyToID("_RainLook");
        private static readonly int MistId = Shader.PropertyToID("_RainMist");
        private static readonly int AirId = Shader.PropertyToID("_RainAir");
        private static readonly int HitId = Shader.PropertyToID("_RainHit");
        private static readonly int SunId = Shader.PropertyToID("_RainSun");
        private static readonly int SunColorId = Shader.PropertyToID("_RainSunColor");
        private static readonly int AmbientId = Shader.PropertyToID("_RainAmbient");
        private static readonly int TileId = Shader.PropertyToID("_RainTile");
        private static readonly int ColorId = Shader.PropertyToID("_RainColor");


        private void OnEnable()
        {
            RainShelter.Solid = IsRoof;
            Shader.SetGlobalFloat(GroundWetId, 0f);            // the ground stays as the game has it
            if (!hooked) { RenderPipelineManager.beginCameraRendering += OnBeginCamera; hooked = true; }
        }

        private void OnDisable()
        {
            if (hooked) { RenderPipelineManager.beginCameraRendering -= OnBeginCamera; hooked = false; }
            active = false;
            world.Any = shafts.Any = glow.Any = false;
            DropSkins();
            sound.Silence();
            Shader.SetGlobalFloat(OnGlassId, onGlass = 0f);
        }

        private void LateUpdate()
        {
            Listen();
            Flash();
            try { Tick(); }
            catch (Exception e)
            {
                // Nothing may stay on screen frozen: start the water again, and draw no rain until the next good frame.
                active = world.Any = shafts.Any = glow.Any = false;
                DropSkins();
                sim.Clear();
                lying.Clear();
                wipers.Clear();
                onGlass = 0f;
                frost.Clear();
                rime.Clear();
                pour.Clear();
                shelter.Off();
                if (!reported) { reported = true; Plugin.Log?.LogWarning("Canopy rain failed: " + e); }
            }
            Shader.SetGlobalFloat(OnGlassId, onGlass);
        }

        // Lightning goes by the weather alone, whether or not it rains here.
        private void Flash()
        {
            if (LightningStorm.Failed)
            {
                if (flashFailed >= 3 || Time.unscaledTime < flashAgain) return;
                LightningStorm.Failed = false;
            }
            try
            {
                CameraStateManager cameras = SceneSingleton<CameraStateManager>.i;
                Camera main = cameras != null ? cameras.mainCamera : null;
                LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
                if (main == null || level == null) { storm?.Dispose(); storm = null; return; }
                if (RainAssets.Material() == null) { LightningStorm.Failed = true; flashFailed = 3; return; }     // nothing to draw it with: the game's own stays
                storm ??= new LightningStorm { Shake = k => SceneSingleton<CameraStateManager>.i?.ShakeCamera(k, 0f) };
                storm.Step(Time.deltaTime, main.transform.position, main.transform.forward, level, shelter.Open(main.transform.position, 1f), aircraft != null && aircraft.IsCameraInCockpit ? 1f - Mathf.Clamp01(aircraft.MeanOpening) : 0f, transform);
                if (Plugin.DebugLog.Value && Time.unscaledTime >= nextFlashLog)
                {
                    nextFlashLog = Time.unscaledTime + 10f;
                    Plugin.Log?.LogInfo($"Lightning: {(storm.Storm ? "storm" : "none in this weather")}, to the ground {storm.Ground}, in cloud {storm.Clouds}, crawling {storm.Crawls}, thunder heard {storm.Rolls}, left out for want of a storm {storm.Homeless}, least cloud over one {storm.Least:0.00}");
                }
            }
            catch (Exception e)
            {
                LightningStorm.Failed = true;            // the game's own comes back
                flashFailed++;
                flashAgain = Time.unscaledTime + 20f;
                storm?.Dispose();
                storm = null;
                Plugin.Log?.LogWarning("Lightning failed: " + e);
            }
        }
        private float nextFlashLog;

        // What the rain sounds like where the camera is.
        private void Listen()
        {
            if (soundFailed > 0 && (soundFailed >= 3 || Time.unscaledTime < soundAgain)) return;
            try
            {
                CameraStateManager cameras = SceneSingleton<CameraStateManager>.i;
                Camera main = cameras != null ? cameras.mainCamera : null;
                LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
                RainMix mix = default;
                Vector3 toRoof = default;
                if (main != null && level != null && Time.timeScale > 0f && Plugin.Mode.Value != RainMode.Off && Plugin.RainVolume.Value > 0f)
                {
                    Vector3 eye = main.transform.position;
                    Weather(eye, out float rain, out _);
                    rain = Mathf.Clamp01((Plugin.Mode.Value == RainMode.Always ? 1f : rain) * Plugin.Intensity.Value);
                    if (rain > 0.001f && !Plugin.Snow.Value)       // snow falls without a sound
                    {
                        if (Time.unscaledTime >= nextHeight)
                        {
                            nextHeight = Time.unscaledTime + 0.25f;
                            soundHeight = Mathf.Max(eye.y - Datum.originPosition.y, 0f);          // above the sea
                            int n = Physics.RaycastNonAlloc(eye, Vector3.down, under, 100f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                            for (int i = 0; i < n; i++) if (under[i].rigidbody == null) soundHeight = Mathf.Min(soundHeight, under[i].distance);
                        }
                        soundOpen = Mathf.MoveTowards(soundOpen, shelter.Open(eye, 1f), Time.unscaledDeltaTime);
                        bool cockpit = aircraft != null && aircraft.IsCameraInCockpit;
                        float inside = cockpit ? 1f - Mathf.Clamp01(aircraft.MeanOpening) : 0f;
                        float airspeed = cockpit && aircraft.rb != null ? (aircraft.rb.linearVelocity - level.windVelocity).magnitude : 0f;
                        mix = RainMix.At(rain, soundOpen, cockpit, inside, airspeed, soundHeight, shelter.Roof(eye, out toRoof), toRoof.y);
                    }
                }
                if (aircraft != null && aircraft.IsCameraInCockpit && mix.Cutoff > 0f)
                {
                    // Off the roof's edge onto the canopy: a roar as it goes over.
                    float drums = 0.45f * pour.Hitting * (1f - Mathf.Clamp01(aircraft.MeanOpening));
                    mix.Heavy = Mathf.Max(mix.Heavy, drums);
                    mix.Rush = Mathf.Max(mix.Rush, drums * 0.7f);
                }
                sound.Play(transform, mix, Plugin.RainVolume.Value, 1f, cameras, main != null ? main.transform.position : default, toRoof);
            }
            catch (Exception e)
            {
                soundFailed++;
                soundAgain = Time.unscaledTime + 20f;
                sound.Dispose();
                Plugin.Log?.LogWarning("Rain sound failed: " + e);
            }
        }

        private void Tick()
        {
            float dt = Time.deltaTime;
            Aircraft me = GameManager.GetLocalAircraft(out Aircraft local) ? local : null;
            if (!ReferenceEquals(me, aircraft))        // also when it is gone: to Unity a destroyed one equals none
            {
                aircraft = me;
                wet = misted = clouded = onGlass = 0f;
                sim.Clear();
                lying.Clear();
                wipers.Clear();
                frost.Clear();
                rime.Clear();
                pour.Clear();
                if (pass.Dome != null) { Destroy(pass.Dome); pass.Dome = null; }
                pass.Lens = false;
                pass.Edges.Dispose();                  // the last one's glass: drawn anew before anything lies on it
                surveyed = false;
                paneRecheck = 0f; paneWait = 2f;
                ScreenGlass.Clear();
                FindGlass();
            }
            if (aircraft == null)
            {
                // No aircraft (spectating, or after a crash): the glass is not drawn, but the rain still falls where the camera is.
                active = false;
                if (dt <= 0f) { Hold(); return; }
                CameraStateManager cams = SceneSingleton<CameraStateManager>.i;
                Camera view = cams != null ? cams.mainCamera : null;
                float here = 0f;
                if (view != null && Plugin.Mode.Value != RainMode.Off)
                {
                    Weather(view.transform.position, out float weatherRain, out _);
                    here = Mathf.Clamp01((Plugin.Mode.Value == RainMode.Always ? 1f : weatherRain) * Plugin.Intensity.Value);
                }
                LevelInfo levelHere = NetworkSceneSingleton<LevelInfo>.i;
                UpdateFallingRain(dt, here, levelHere != null ? levelHere.windVelocity : Vector3.zero);
                KeepHaze(here);
                UpdateWetWorld(dt);
                return;
            }
            // The glass found was replaced (a mod's own cockpit): look again, less and less often while it finds nothing better, since a search scans the scene.
            if (pass.Panes.Count > 0 && Time.unscaledTime > paneRecheck && CockpitEye(out _) && AllPanesOff()) { paneRecheck = Time.unscaledTime + paneWait; paneWait = Mathf.Min(paneWait * 2f, 60f); pass.Panes.Clear(); }
            if (pass.Panes.Count == 0 && pass.Dome == null) { if (Drone()) BuildLens(); else if (!TryGlassNearEye()) TryBuildDome(); }
            if (pass.Lens) PlaceLens();
            Transform on = pass.Lens ? lens : aircraft.transform;          // what the glass moves with
            if (pass.Fit() && pass.Fitted.Count > 0)
            {
                CanopyAxis();
                if (pass.Fitted.Count < pass.Panes.Count) Plugin.Log?.LogInfo($"Glass on the aircraft now: {pass.Fitted.Count} of {pass.Panes.Count} panes.");
            }
            if (!surveyed && Plugin.DebugLog.Value) SurveyCockpit();
            pass.DomeMatrix = on.localToWorldMatrix;
            pass.Aircraft = on;
            if (dt <= 0f) { Hold(); return; }   // paused: keep the water where it is

            // Rain where the aircraft is, and cloud mist inside the cloud layer.
            float rain = 0f, mist = 0f, cloudHere = 0f;
            if (Plugin.Mode.Value != RainMode.Off)
            {
                Weather(aircraft.transform.position, out float weatherRain, out mist);
                rain = Plugin.Mode.Value == RainMode.Always ? 1f : weatherRain;
                rain = Mathf.Clamp01(rain * Plugin.Intensity.Value);
                cloudHere = mist;
            }

            // The airflow: the aircraft's motion through the air (its velocity less the wind), in any direction. Each
            // part of the glass works out from it (and gravity) which way its water runs; this is how fast: a slow
            // creep down the glass when parked, streaming across it at speed.
            Rigidbody rb = aircraft.rb;
            Vector3 velocity = rb != null ? rb.linearVelocity : Vector3.zero;
            LevelInfo levelInfo = NetworkSceneSingleton<LevelInfo>.i;
            Vector3 wind = levelInfo != null ? levelInfo.windVelocity : Vector3.zero;
            Vector3 throughAir = velocity - wind;
            float airspeed = throughAir.magnitude;
            float speed = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(12f, 120f, airspeed));
            float flow = 0.015f + 0.05f * speed + 2.5f * speed * speed;
            travel += flow * dt;
            if (travel > 5000f) travel = 0f;
            clock += dt * (1f + 3f * speed);
            if (clock > 5000f) clock = 0f;

            // Water on the glass: builds up in rain (faster at speed, more hits), dries slowly parked, blows off at speed.
            // At high speed the airflow strips the glass almost clean, as on a real jet: from 30 m/s (about 110 km/h) up to 110 m/s
            // nearly all the water is blown off as fast as it lands.
            // Under a roof no rain lands on the glass.
            // Each part of it gets wet as it comes out into the rain, and where the water off the roof's edge falls on it.
            float outside = rain;
            float snowing = Plugin.Snow.Value ? Thickness(rain) : 0f;
            if (Plugin.Snow.Value) rain = 0f;             // only what melts wets the glass
            // Canopies stand open in the hangar: measure again as they close.
            if (airspeed < 30f && pass.Panes.Count > 0 && Time.unscaledTime >= nextMeasure) { nextMeasure = Time.unscaledTime + 0.5f; CanopyAxis(); }
            pour.Front = glassEnds.x;
            pour.Back = glassEnds.y;
            pour.Seat = aircraft.cockpitViewPoint != null ? on.InverseTransformPoint(aircraft.cockpitViewPoint.position) : new Vector3(canopy.x, canopy.y, canopy.z);
            pour.Step(dt, on.worldToLocalMatrix, new Vector3(canopy.x, canopy.y + canopy.w * 0.85f, canopy.z), shelter, runoff, airspeed, wind);
            pour.Send();
            openness = pour.Open;
            // Ice: only standing or taxiing in falling snow. The game's own speed is over the ground (or the deck it stands on).
            frost.Step(dt, Plugin.Snow.Value ? Thickness(outside) : 0f, openness, airspeed, aircraft.speed, aircraft.radarAlt < 1f, Tuned.IceTime);
            Shader.SetGlobalVector(FrostId, new Vector4(frost.Amount, frost.Clearing, Tuned.SnowBrightness, 0f));
            // And ice from flying in cold cloud.
            inCloud = Mathf.MoveTowards(inCloud, Mathf.Max(cloudHere, CloudAround(aircraft.transform.position)), dt * 0.5f);
            rime.Step(dt, inCloud, CanopyRain.CloudIce.Air(aircraft.transform.position.GlobalY(), Plugin.Snow.Value, rain), airspeed, aircraft.radarAlt < 1f, Tuned.CloudIceTime, rain * openness);
            if (rime.Amount > 0f) RainAssets.Ice();
            Shader.SetGlobalVector(RimeId, new Vector4(rime.Amount, rime.Clearing, Tuned.SnowBrightness, rime.Glassy));
            gusts = Mathf.MoveTowards(gusts, pour.Shows, dt / 2f);
            rain *= openness;
            mist *= openness;
            if (pour.Dry && (sim.Count > 0 || sim.Flakes > 0)) sim.Clear();
            if (pour.Dry) wet = misted = clouded = 0f;
            rain = Mathf.Max(rain, pour.Most * 0.6f);
            float blown = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(30f, 110f, airspeed)) * Tuned.SpeedClearing;
            float target = Mathf.Max(rain, mist * 0.5f) * (1f - blown);
            if (wet < target) wet = Mathf.MoveTowards(wet, target, dt * (0.08f + 0.4f * rain) * (1f + 2f * speed));
            else wet = Mathf.MoveTowards(wet, target, dt * (0.01f + 0.25f * speed + 0.6f * blown));

            // The mist between the drops is slower: it creeps over the glass in patches, and goes as the water does.
            float creep = 2.3f / Tuned.MistTime * Mathf.Clamp(rain / 0.54f, 0.3f, 1.5f);
            if (misted < target) misted += (target - misted) * (1f - Mathf.Exp(-dt * creep));
            else misted = Mathf.MoveTowards(misted, target, dt * (0.01f + 0.25f * speed + 0.6f * blown));
            clouded = Mathf.MoveTowards(clouded, mist, dt * (mist > clouded ? 0.25f : 0.5f));

            // The drops themselves, simulated.
            sim.Snow.FlakeScale = Tuned.GlassFlakeScale;
            sim.Snow.MeltTime = Tuned.MeltTime;
            sim.Snow.Bright = Tuned.SnowBrightness;
            // The snow on it slides by the wind and by its weight, as those in the cockpit feel it: turns and the takeoff run count.
            Vector3 gained = velocity - lastVelocity;                       // in jumps, as the physics steps: evened out over a sixth of a second
            lastVelocity = velocity;
            pulled *= Mathf.Exp(-dt * 6f);
            if (gained.sqrMagnitude < 15f * 15f) pulled += gained * 6f;
            sim.SnowAir = on.InverseTransformDirection(OnLens(-throughAir));
            sim.SnowPull = on.InverseTransformDirection(OnLens(Vector3.down * 9.81f - Vector3.ClampMagnitude(pulled, 40f)));
            sim.Snow.Look(pass.Edges, snowing > 0f || sim.Flakes > 0);
            sim.Advance(dt, rain, mist, airspeed, blown, snowing * openness);
            // Drops the size of rain, as many a second as melt: that is what the melting snow is worth.
            onGlass = Mathf.Clamp01(rain + snowing * openness * 0.5f);

            // And those on the glass that lies nearly level, and on the glass the wipers sweep.
            bool wetGlass = wet > 0.002f || misted > 0.002f || clouded > 0.002f || pour.Most > 0f || sim.Count > 0 || sim.Flakes > 0;
            lying.Step(dt, pass.Edges, wetGlass && !pour.Dry, sim.SnowPull, sim.SnowAir, sim.Melted, rain, mist, airspeed, blown, snowing * openness, sim.Count < 200);
            wipers.Parts ??= to => { if (aircraft != null && aircraft.partLookup != null) foreach (UnitPart part in aircraft.partLookup) if (part != null) to.Add(part.transform); };
            wipers.Step(dt, aircraft.transform, pour.Seat, sim, wetGlass && !pour.Dry, rain, mist, airspeed, blown, snowing * openness, aircraft.transform.InverseTransformDirection(smoothAir), aircraft.transform.InverseTransformDirection(Vector3.down),
                1f, creep, misted);

            pass.Material = RainAssets.Material();
            bool shown = OutsideGlass();
            bool glass = pass.Material != null && (pass.Panes.Count > 0 || pass.Dome != null || shown);
            active = glass && (wet > 0.002f || misted > 0.002f || clouded > 0.002f || pour.Most > 0f || sim.Count > 0 || sim.Flakes > 0 || frost.Amount > 0.002f || rime.Amount > 0.002f
                || snowing * openness > 0f);           // the snow waits for the glass to be drawn and read before any can lie on it
            if (glass) { pass.Sim = sim; pass.Level = lying.Shown > 0f ? lying.Sim : null; pass.Wipers = wipers; }
            if (shown) { outer.Material = pass.Material; outer.Sim = pass.Sim; outer.Level = pass.Level; outer.Wipers = pass.Wipers; outer.Aircraft = aircraft.transform; }
            outerAny = shown && active;
            Shader.SetGlobalVector(TileId, new Vector4(RainSim.Tile, 1f / RainSim.Tile, 1f / RainSim.Resolution, pass.Sim != null ? 1f : 0f));
            UpdateFallingRain(dt, outside, wind);
            KeepHaze(outside);
            UpdateWetWorld(dt);

            if (Plugin.DebugLog.Value && Time.unscaledTime >= nextLog)
            {
                nextLog = Time.unscaledTime + 5f;
                LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
                Plugin.Log?.LogInfo($"weather {PresetName()} (conditions {(level != null ? level.conditions : -1f):0.00}), rain {outside:0.00} (open sky {openness:0.00}, {shelter.EdgeCount} dripping edges, {Traced()} places on {bodies.Count} aircraft, {drips.Falling} drips falling, {drips.Hanging} hanging), mist {mist:0.00}, " +
                    $"storm fog taken back {StormFog.Removed:0.00000} (now {RenderSettings.fogDensity:0.00000}, mode {RenderSettings.fogMode}, colour {RenderSettings.fogColor}), sun {Sunlight(aircraft.transform.position):0.00}, game haze kept {CloudHaze.Keep:0.00}, rain colour {Shader.GetGlobalColor(ColorId)} sky light {RenderSettings.ambientSkyColor}, " +
                    $"water {wet:0.00} ({sim.Count} drops, {sim.Flakes} flakes on the glass, {sim.Snow.Sliding} sliding{(sim.Snow.Ready ? "" : ", glass not read yet")}), {lying.Sim.Count} on {lying.Area:0.00} m2 lying level, misted {misted:0.00}, in cloud {inCloud:0.00} at {aircraft.transform.position.GlobalY():0} m, glass {rime.Skin:0} degrees, cloud ice {rime.Amount:0.00} (melted {rime.Clearing:0.00}, glassy {rime.Glassy:0.00}), ice {frost.Amount:0.00} (melted {frost.Clearing:0.00}, edges drawn {pass.Edges.Drawn} times, {aircraft.speed:0} m/s over the ground, {aircraft.radarAlt:0.0} m up), glass wet front {pour.At(0f, 0.8f):0.0} left {pour.At(-0.5f, 0.2f):0.0} right {pour.At(0.5f, 0.2f):0.0} behind {pour.At(0f, -0.8f):0.0} ({pour.Out:0.0} m of it out, seat {pour.Seat.z:0.0}, glass {glassEnds.y:0.0} to {glassEnds.x:0.0}), falling rain {(world.Any ? world.Flat ? "flat" : $"{world.Drops[0].x + world.Drops[1].x + world.Drops[2].x:0} {(world.Snow ? "flakes" : "drops")}, slowed {slowed:0.0}" : "off")}, airspeed {airspeed:0} m/s, glass {pass.Panes.Count}{(pass.Dome != null ? " + built-in canopy" : "")}, drawing {active}, lamps {lamps.Count} of {lamps.Found}, shafts {(shafts.Any ? $"{shafts.Shaft.x:0.00} under {shafts.Base:0} m (cloud map {CloudMap.Find(out _, out _)})" : "off")}, wipers {wipers.State()}, sound {sound.Heard} ({soundHeight:0} m up, open {soundOpen:0.00}), {Time.smoothDeltaTime * 1000f:0.0} ms a frame");
            }
            if (!active) return;

            Shader.SetGlobalMatrix(AircraftId, on.worldToLocalMatrix);
            Shader.SetGlobalVector(CanopyId, canopy);
            Shader.SetGlobalVector(StateId, new Vector4(rain, wet, travel, speed));
            Shader.SetGlobalVector(LookId, new Vector4(1f, 1f, clouded, clock));
            Shader.SetGlobalVector(MistId, new Vector4(Plugin.Mist.Value, 1f, misted, 0f));
            // The air streaming past the glass, and the rain coming at it (falling at about 9 m/s, carried by the wind).
            // Smoothed, so the water's direction eases round in manoeuvres instead of jumping with every bump.
            smoothAir = Vector3.Lerp(smoothAir, -throughAir, 1f - Mathf.Exp(-dt * 2f));
            Shader.SetGlobalVector(AirId, new Vector4(smoothAir.x, smoothAir.y, smoothAir.z, smoothAir.magnitude));
            if (pass.Lens) LensAir();
            Vector3 rainComing = OnLens(wind + Vector3.down * 9f - velocity);
            Shader.SetGlobalVector(HitId, new Vector4(rainComing.x, rainComing.y, rainComing.z, 0f));
            SetSun(aircraft.transform.position);
            Shader.SetGlobalColor(AmbientId, RenderSettings.ambientSkyColor + (storm != null ? storm.Here * 0.25f : Color.clear));
        }

        // The weather where the aircraft is. With the game's volumetric clouds (0.35 on) the presets blend into one another
        // along `conditions`, each reached at its own coverage value, so the rain builds with them: dry up to Moderate
        // Cloud, OvercastRain at Overcast, ThunderstormRain at Thunderstorm. With them off it goes by the old cloud
        // layer's preset. Rain thins out toward the cloud tops, and inside solid cloud the glass mists over.
        private static void Weather(Vector3 at, out float rain, out float mist)
        {
            rain = mist = 0f;
            LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
            if (level == null) return;
            if (level.useVolumetricClouds)
            {
                WeatherSet[] sets = level.volumetricCloudSettings != null ? level.volumetricCloudSettings.weatherSets : null;
                if (sets == null || sets.Length == 0) return;
                int i = VolumetricPreset(level, sets);
                rain = PresetRain(sets[i]);
                if (i > 0 && sets[i] != null && sets[i - 1] != null)
                    rain = Mathf.Lerp(PresetRain(sets[i - 1]), rain, Mathf.InverseLerp(sets[i - 1].coverage, sets[i].coverage, level.conditions));
                var clouds = level.GetVolumetricCloudWeather();
                float altitude = at.GlobalY(), bottom = level.cloudHeight - 250f, depth = Mathf.Max(clouds.thickness, 1f);
                float up = (altitude - bottom) / depth;                // 0 at the cloud base, 1 at the tops
                rain *= 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.3f, 1f, up));
                if (up >= 0f && up <= 1f) mist = Mathf.InverseLerp(0.8f, 1f, clouds.baseCoverage);
                return;
            }
            CloudLayer layer = level.cloudLayer;
            if (layer == null) return;
            rain = PresetRain(layer.currentWeatherSet);
            float floor = layer.transform.position.y, top = floor + Mathf.Max(layer.layerThickness, 0f);
            if (at.y > top) rain = 0f;
            float coverage = layer.currentWeatherSet != null ? layer.currentWeatherSet.coverage : 0f;
            if (at.y >= floor && at.y <= top) mist = Mathf.Clamp01(coverage);
        }

        // How thick the cloud is that a place lies in, 0..1, by the game's map of its clouds: also in broken cloud, for which Weather gives none.
        private float CloudAround(Vector3 at)
        {
            LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
            if (level == null || !level.useVolumetricClouds || storm == null || Plugin.Mode.Value == RainMode.Off) return 0f;
            float up = (at.GlobalY() - (level.cloudHeight - 250f)) / Mathf.Max(level.GetVolumetricCloudWeather().thickness, 500f);
            if (up < 0.05f || up > 1f) return 0f;
            float cover = storm.CloudAt(at);
            // Thin at the base; only the thickest reach the top.
            return cover * Mathf.InverseLerp(0.05f, 0.12f, up) * (1f - Mathf.InverseLerp(0.25f + 0.55f * cover, 0.35f + 0.65f * cover, up));
        }

        // How much sun gets through the cloud overhead, 0..1. The game used to switch its sun off under heavy cloud; with
        // the volumetric clouds (0.35 on) it leaves it on and shades the world itself, which the rain does not see.
        private static float Sunlight(Vector3 at)
        {
            LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
            if (level == null || !level.useVolumetricClouds) return 1f;
            var clouds = level.GetVolumetricCloudWeather();
            float up = (at.GlobalY() - (level.cloudHeight - 250f)) / Mathf.Max(clouds.thickness, 1f);
            float under = 1f - Mathf.SmoothStep(0f, 1f, up);
            return 1f - under * Mathf.InverseLerp(0.7f, 1f, clouds.baseCoverage);
        }

        // As the game picks it (LevelInfo.UpdateVisuals): the first preset whose coverage the conditions do not exceed.
        private static int VolumetricPreset(LevelInfo level, WeatherSet[] sets)
        {
            int i = 0;
            while (i < sets.Length - 1 && (sets[i] == null || level.conditions > sets[i].coverage)) i++;
            return i;
        }

        // How thickly it snows where it would rain so hard: 1 in a thunderstorm.
        private static float Thickness(float rain) => rain <= 0f ? 0f : Mathf.Pow(Mathf.Clamp(rain / 0.54f, 0f, 2f), 0.7f);

        private static readonly Dictionary<WeatherSet, float> presets = new Dictionary<WeatherSet, float>();
        private static float PresetRain(WeatherSet set)
        {
            if (set == null) return 0f;
            if (!presets.TryGetValue(set, out float rain)) presets[set] = rain = RainBy(set);      // asked for many times a frame
            return rain;
        }

        private static float RainBy(WeatherSet set)
        {
            string name = ((set.displayName ?? "") + " " + set.name).ToLowerInvariant();
            if (name.Contains("overcast")) return Tuned.OvercastRain;      // first: from 0.35 it has lightning too
            if (set.lightning || name.Contains("thunder") || name.Contains("storm") || name.Contains("rain")) return Tuned.ThunderstormRain;
            return 0f;
        }

        private static string PresetName()
        {
            LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
            WeatherSet set = null;
            if (level != null && level.useVolumetricClouds)
            {
                WeatherSet[] sets = level.volumetricCloudSettings != null ? level.volumetricCloudSettings.weatherSets : null;
                if (sets != null && sets.Length > 0) set = sets[VolumetricPreset(level, sets)];
            }
            else if (level != null && level.cloudLayer != null) set = level.cloudLayer.currentWeatherSet;
            return set != null ? (string.IsNullOrEmpty(set.displayName) ? set.name : set.displayName) : "none";
        }

        // The canopy glass the game lists for the aircraft. Most have none to find here, as their parts come loose from them in flight: then it is looked for from the seat.
        private void FindGlass()
        {
            pass.Panes.Clear();
            if (aircraft == null) return;
            // The aircraft, and its cockpit, which can sit outside the aircraft's own hierarchy.
            var roots = new List<Transform> { aircraft.transform };
            foreach (Cockpit cockpit in FindObjectsOfType<Cockpit>())
                if (cockpit != null && cockpit.aircraft == aircraft && !cockpit.transform.IsChildOf(aircraft.transform)) roots.Add(cockpit.transform);
            foreach (Transform root in roots)
                foreach (Canopy c in root.GetComponentsInChildren<Canopy>(true))
                    if (c != null && c.glassRenderers != null)
                        foreach (Renderer r in c.glassRenderers) Add(r);
            if (pass.Panes.Count == 0)
            {
                Plugin.Log?.LogInfo($"No canopy glass listed on {aircraft.name}; it will be looked for round the pilot in cockpit view.");
                return;
            }
            pass.Fit();
            CanopyAxis();
            LogGlass();
        }

        // The glass of our own aircraft that the world camera shows when it looks from outside, held in a list of its own: from the pilot's
        // seat the game shows other glass. Looked for again every three seconds, as doors come off and parts are shot away.
        private readonly RainPass outer = new RainPass(outside: true);
        private readonly List<RainPass.Glass> outerWas = new List<RainPass.Glass>();
        private bool outerAny;
        private float nextOuter;
        private Aircraft outerOf;
        private const float OuterReach = 60f, OuterLeast = 0.35f;      // from how far off (m); smaller panes are lamps and sensors (m)

        private bool OutsideGlass()
        {
            CameraStateManager cameras = SceneSingleton<CameraStateManager>.i;
            Camera main = cameras != null ? cameras.mainCamera : null;
            if (main == null || aircraft.IsCameraInCockpit || (main.transform.position - aircraft.transform.position).sqrMagnitude > OuterReach * OuterReach) return false;
            if (aircraft != outerOf || Time.unscaledTime >= nextOuter)
            {
                int had = aircraft == outerOf ? outer.Panes.Count : -1;
                outerOf = aircraft;
                nextOuter = Time.unscaledTime + 3f;
                outerWas.Clear();
                outerWas.AddRange(outer.Panes);
                outer.Panes.Clear();
                List<Renderer> shell = SkinOf(aircraft);
                Renderer[] solids = null;
                Vector3 seat = aircraft.cockpitViewPoint != null ? aircraft.cockpitViewPoint.position : aircraft.transform.position;
                foreach (Renderer r in shell)
                {
                    if ((main.cullingMask & (1 << r.gameObject.layer)) == 0 || IsWeapon(r)) continue;
                    bool pane = false;
                    foreach (Material m in r.sharedMaterials) pane |= GlassShader(m);
                    pane |= ScreenGlass.Named(r);
                    // By the seat it can be the cover of a screen, seen through the canopy.
                    if (pane && aircraft.cockpitViewPoint != null && r.bounds.SqrDistance(seat) < 2f * 2f) pane = Window(r, seat, solids ??= shell.ToArray());
                    if (pane) Add(outer.Panes, r, OuterLeast);
                }
                // The same panes as before stay the same to the map of the glass, which is then not drawn again.
                for (int i = 0; i < outer.Panes.Count; i++)
                    foreach (RainPass.Glass was in outerWas)
                        if (was.Renderer == outer.Panes[i].Renderer && was.Submeshes.AsSpan().SequenceEqual(outer.Panes[i].Submeshes)) { outer.Panes[i] = was; break; }
                outer.Fit();
                if (outer.Panes.Count != had) Plugin.Log?.LogInfo($"Glass seen from outside on {aircraft.name}: {outer.Panes.Count} panes.");
                // Never seen from the seat yet: this glass gives the canopy's shape.
                if (pass.Panes.Count == 0 && pass.Dome == null && outer.Fitted.Count > 0) CanopyAxis(outer.Fitted);
            }
            return outer.Fitted.Count > 0;
        }

        private void LogGlass()
        {
            var names = new StringBuilder();
            foreach (RainPass.Glass g in pass.Panes) names.Append(names.Length > 0 ? ", " : "").Append(g.Renderer.name).Append(g.Submeshes.Length < g.Renderer.sharedMaterials.Length ? $" (part {string.Join("+", g.Submeshes)})" : "");
            Plugin.Log?.LogInfo($"Canopy glass on {aircraft.name}: {pass.Panes.Count} ({names})");
        }

        // Cockpit view: the canopy glass round the pilot's eye, wherever it sits (on many aircraft it belongs to a
        // separate cockpit section, not the aircraft's own model): parts drawn with the game's glass or canopy shaders.
        // The see-through inner glass is drawn in cockpit view and the outer glass hidden, so drawn parts are preferred.
        private bool TryGlassNearEye()
        {
            if (!CockpitEye(out Vector3 eye)) return false;
            var shown = new List<Renderer>();
            var hidden = new List<Renderer>();
            var off = new List<Renderer>();
            Renderer[] all = FindObjectsOfType<Renderer>(true);
            foreach (Renderer r in all)
            {
                if (r == null || !(r is MeshRenderer || r is SkinnedMeshRenderer)) continue;
                Bounds b = r.bounds;
                float size = b.size.magnitude;
                if (size < 0.5f && !ScreenGlass.Named(r) || size > 8f || b.SqrDistance(eye) > 9f || !IsCanopyGlass(r) || IsWeapon(r) || ScreenGlass.Barred(r) || !Window(r, eye, all)) continue;
                // Glass a mod has switched off (a replaced cockpit's old canopy) counts as hidden too.
                bool drawn = r.enabled && !r.forceRenderingOff, on = r.gameObject.activeInHierarchy;
                (drawn && on ? shown : hidden).Add(r);
                if (drawn && !on && Ours(r.transform)) off.Add(r);
            }
            // A mesh with glass among other things may be the plane's cockpit with its HUD, or its nose with a lamp: only a pane of
            // a canopy's size in it counts, unless there is nothing else.
            List<Renderer> found = shown.Count > 0 ? shown : hidden;
            // Some aircraft show their outer glass from the seat too, a finger's breadth outside the inner: the rain lies on one of them, the inner.
            for (int i = found.Count - 1; i >= 0; i--)
                foreach (Renderer other in found)
                    if (other != found[i] && SamePane(found[i], other) && (InnerGlass(other) && !InnerGlass(found[i]) || InnerGlass(other) == InnerGlass(found[i]) && found.IndexOf(other) < i)) { found.RemoveAt(i); break; }
            foreach (Renderer r in found) if (AllGlass(r) || ScreenGlass.Named(r)) Add(r); else Add(r, 0.8f);
            if (pass.Panes.Count == 0) foreach (Renderer r in found) Add(r);
            if (pass.Panes.Count == 0) return false;
            // The window of a door that is off now and can come back on: held, and wet only while it is there (RainPass.Fit).
            if (shown.Count > 0) foreach (Renderer r in off) if (AllGlass(r)) Add(r);
            pass.Fit();
            CanopyAxis();
            LogGlass();
            string screens = ScreenGlass.Told();
            if (screens.Length > 0) Plugin.Log?.LogInfo("Glass with something solid close behind it: " + screens + ".");
            return true;
        }

        // The glass as the pilot sees it: the game draws that with a shader of its own.
        private static bool InnerGlass(Renderer r)
        {
            foreach (Material m in r.sharedMaterials) if (m != null && m.shader != null && m.shader.name.EndsWith("/canopy_int")) return true;
            return false;
        }

        private static bool SamePane(Renderer a, Renderer b)
        {
            Bounds x = a.bounds, y = b.bounds;
            return (x.center - y.center).sqrMagnitude < 0.05f * 0.05f && (x.size - y.size).sqrMagnitude < 0.12f * 0.12f;
        }

        // On the player's aircraft, or on a part of it: while flying these are bodies of their own.
        private bool Ours(Transform t)
        {
            if (t.IsChildOf(aircraft.transform)) return true;
            UnitPart part = t.GetComponentInParent<UnitPart>(true);
            return part != null && part.parentUnit == aircraft;
        }

        // Whether every pane held is switched off (a mod's replacement cockpit hides the old glass), so it is looked for again.
        private float paneRecheck, paneWait = 2f;

        private bool AllPanesOff()
        {
            foreach (RainPass.Glass g in pass.Panes)
                if (g.Renderer != null && g.Renderer.enabled && !g.Renderer.forceRenderingOff && g.Renderer.gameObject.activeInHierarchy) return false;
            return true;
        }

        // Weapons carried near the cockpit (missile seekers use the game's glass shader too) are not canopy glass.
        private static bool IsWeapon(Renderer r)
        {
            if (r.GetComponentInParent<Missile>(true) != null || r.GetComponentInParent<MountedMissile>(true) != null) return true;
            string n = r.name.ToLowerInvariant();
            return n.Contains("missile") || n.StartsWith("agm") || n.StartsWith("aam") || n.Contains("rocket") || n.Contains("bomb");
        }

        private static bool IsCanopyGlass(Renderer r)
        {
            if (ScreenGlass.Named(r)) return true;
            foreach (Material m in r.sharedMaterials) if (GlassShader(m)) return true;
            string n = r.name.ToLowerInvariant();
            Material first = r.sharedMaterial;
            return n.Contains("canopy") && !n.Contains("frame") && first != null && first.renderQueue >= 2900;
        }

        internal static bool GlassShader(Material m)
        {
            if (m == null || m.shader == null) return false;
            string shader = m.shader.name.ToLowerInvariant();
            return shader.Contains("glass") || shader.Contains("canopy");
        }

        private static bool AllGlass(Renderer r)
        {
            bool any = false;
            foreach (Material m in r.sharedMaterials) if (GlassShader(m)) any = true; else if (m != null) return false;
            return any || r.sharedMaterials.Length == 1;
        }

        // Whether the cockpit camera has come to this aircraft's seat. By the seat itself: on a big one that is over 20 m from its middle.
        private bool InSeat(Vector3 eye)
        {
            Transform seat = aircraft.cockpitViewPoint;
            return aircraft.IsCameraInCockpit && (eye - (seat != null ? seat : aircraft.transform).position).sqrMagnitude < 400f;
        }

        // The pilot's eye (the cockpit camera), when in cockpit view in this aircraft.
        private bool CockpitEye(out Vector3 eye)
        {
            eye = Vector3.zero;
            CameraStateManager cameras = SceneSingleton<CameraStateManager>.i;
            Camera cockpit = cameras != null ? cameras.cockpitCamRender : null;
            if (cockpit == null || !cockpit.isActiveAndEnabled || aircraft == null) return false;
            eye = cockpit.transform.position;
            return InSeat(eye);
        }

        // The canopy's shape in aircraft space: an axis along it, below the glass, for the drops' surface coordinates.
        private float nextMeasure;
        private Vector2 glassEnds = new Vector2(1.8f, -1.8f);     // front and back, forward in aircraft space
        private void CanopyAxis() => CanopyAxis(pass.Fitted);

        private void CanopyAxis(List<RainPass.Glass> panes)
        {
            Transform frame = aircraft.transform;
            bool any = false;
            Vector3 min = Vector3.zero, max = Vector3.zero;
            foreach (RainPass.Glass g in panes)
            {
                if (g.Renderer == null) continue;
                Bounds b = g.Renderer.localBounds;
                if (g.Renderer is MeshRenderer && g.Mesh != null)          // the glass alone: the mesh can be a whole nose
                    for (int k = 0; k < g.Submeshes.Length; k++) { Bounds one = g.Mesh.GetSubMesh(g.Submeshes[k]).bounds; if (k == 0) b = one; else b.Encapsulate(one); }
                Matrix4x4 toAircraft = frame.worldToLocalMatrix * g.Renderer.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 p = toAircraft.MultiplyPoint3x4(corner);
                    if (!any) { min = max = p; any = true; }
                    else { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
                }
            }
            if (!any) return;
            glassEnds = new Vector2(max.z, min.z);
            float height = Mathf.Max(max.y - min.y, 0.3f);
            float axisY = min.y - height * 0.5f;
            var now = new Vector4((min.x + max.x) * 0.5f, axisY, (min.z + max.z) * 0.5f, Mathf.Max(max.y - axisY, 0.3f));
            if ((now - canopy).sqrMagnitude > 0.02f * 0.02f) canopy = now;
        }

        // DebugLog: once per aircraft, in cockpit view, every renderer within 3 m of the pilot's eye, wherever it sits in
        // the scene (the cockpit model can be separate from the aircraft), to find each aircraft's canopy glass.
        private void SurveyCockpit()
        {
            CameraStateManager cameras = SceneSingleton<CameraStateManager>.i;
            Camera cockpit = cameras != null ? cameras.cockpitCamRender : null;
            if (cockpit == null || !cockpit.isActiveAndEnabled) return;
            Vector3 eye = cockpit.transform.position;
            if (!InSeat(eye)) return;
            surveyed = true;

            var near = new List<KeyValuePair<float, Renderer>>();
            foreach (Renderer r in FindObjectsOfType<Renderer>(true))
            {
                if (r == null || !(r is MeshRenderer || r is SkinnedMeshRenderer)) continue;
                float d = Mathf.Sqrt(r.bounds.SqrDistance(eye));
                if (d < 3f) near.Add(new KeyValuePair<float, Renderer>(d, r));
            }
            near.Sort((a, b) => a.Key.CompareTo(b.Key));
            var lines = new StringBuilder();
            int listed = 0;
            foreach (KeyValuePair<float, Renderer> entry in near)
            {
                if (listed++ >= 120) break;
                Renderer r = entry.Value;
                lines.Append("\n  ").Append(entry.Key.ToString("0.00")).Append(" m | ").Append(Path(r.transform))
                    .Append(" | ").Append(r.GetType().Name).Append(r.enabled && r.gameObject.activeInHierarchy ? "" : " (off)")
                    .Append(" | layer ").Append(LayerMask.LayerToName(r.gameObject.layer))
                    .Append(" | size ").Append(r.bounds.size.ToString("0.00"));
                foreach (Material m in r.sharedMaterials)
                    if (m != null) lines.Append(" | ").Append(m.name).Append(" [").Append(m.shader != null ? m.shader.name : "-").Append(", queue ").Append(m.renderQueue).Append("]");
                foreach (RainPass.Glass g in pass.Panes) if (g.Renderer == r) { lines.Append(" | <- rain glass"); break; }
            }
            Plugin.Log?.LogInfo($"Cockpit survey of {aircraft.name}: {near.Count} renderers within 3 m of the eye (distance | path | type | layer | size | materials):" + lines);
        }

        private static string Path(Transform t)
        {
            string path = t.name;
            for (int i = 0; i < 4 && t.parent != null; i++) { t = t.parent; path = t.name + "/" + path; }
            return path;
        }

        // A canopy shape round the pilot's eye: a stretched, closed shell all round (the cockpit frame, panel and floor
        // still cover it), built once the cockpit camera is in place.
        private void TryBuildDome()
        {
            CameraStateManager cameras = SceneSingleton<CameraStateManager>.i;
            Camera cockpit = cameras != null ? cameras.cockpitCamRender : null;
            if (cockpit == null || !cockpit.isActiveAndEnabled) return;
            if (!InSeat(cockpit.transform.position)) return;
            Vector3 eye = aircraft.transform.InverseTransformPoint(cockpit.transform.position);
            Vector3 radii = new Vector3(0.8f, 0.7f, 1.3f);
            Vector3 centre = eye + new Vector3(0f, 0.05f, 0.15f);
            const int Rings = 28, Segments = 32;
            var verts = new List<Vector3>((Rings + 1) * (Segments + 1));
            var normals = new List<Vector3>(verts.Capacity);
            var tris = new List<int>(Rings * Segments * 6);
            for (int i = 0; i <= Rings; i++)
            {
                float phi = Mathf.Lerp(0.02f, 170f, i / (float)Rings) * Mathf.Deg2Rad;     // from straight ahead to behind
                for (int j = 0; j <= Segments; j++)
                {
                    // All the way round (0 = up), so it has no open edge; the panel and cockpit cover the lower part.
                    float theta = Mathf.Lerp(-180f, 180f, j / (float)Segments) * Mathf.Deg2Rad;
                    Vector3 dir = new Vector3(Mathf.Sin(phi) * Mathf.Sin(theta), Mathf.Sin(phi) * Mathf.Cos(theta), Mathf.Cos(phi));
                    Vector3 p = Vector3.Scale(dir, radii);
                    verts.Add(centre + p);
                    normals.Add(new Vector3(p.x / (radii.x * radii.x), p.y / (radii.y * radii.y), p.z / (radii.z * radii.z)).normalized);
                }
            }
            for (int i = 0; i < Rings; i++)
                for (int j = 0; j < Segments; j++)
                {
                    int a = i * (Segments + 1) + j, b = a + Segments + 1;
                    tris.Add(a); tris.Add(b); tris.Add(a + 1);
                    tris.Add(a + 1); tris.Add(b); tris.Add(b + 1);
                }
            var mesh = new Mesh { name = "CanopyRain.Dome", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            pass.Dome = mesh;
            canopy = new Vector4(centre.x, centre.y - 1f, centre.z, 1.7f);
            glassEnds = new Vector2(centre.z + radii.z, centre.z - radii.z);
            Plugin.Log?.LogInfo($"Built-in canopy shape placed round the pilot's eye at {eye} (aircraft space).");
        }

        // A drone has nobody in it and no glass: what the player sees is its camera, and the rain falls on the window before that.
        private bool Drone() => aircraft.pilots != null && aircraft.pilots.Length > 0 && aircraft.pilots[0] != null && aircraft.pilots[0].category == Pilot.Category.Mechanical;

        private Transform lens;
        private const float LensAway = 0.25f;           // from the camera (m): near, so the drops look large, as they do on a camera
        // The water's own directions suit glass that leans back like a windscreen (Surface in the shader): the lens's space leans by this much,
        // and the drops on it are as wide as they are high.
        private static readonly Quaternion LensLean = Quaternion.Euler(28.07f, 0f, 0f);

        private void BuildLens()
        {
            if (!CockpitEye(out _)) return;
            if (lens == null) { lens = new GameObject("CanopyRain lens") { hideFlags = HideFlags.HideAndDontSave }.transform; }
            const int Across = 32, Up = 16;
            const float HalfWide = 0.9f, HalfHigh = 0.45f;            // more than the widest view shows
            var verts = new List<Vector3>();
            var normals = new List<Vector3>();
            var tris = new List<int>();
            Quaternion into = Quaternion.Inverse(LensLean);
            for (int i = 0; i <= Up; i++)
                for (int j = 0; j <= Across; j++)
                {
                    verts.Add(into * new Vector3(Mathf.Lerp(-HalfWide, HalfWide, j / (float)Across), Mathf.Lerp(-HalfHigh, HalfHigh, i / (float)Up), LensAway));
                    normals.Add(into * Vector3.forward);
                }
            for (int i = 0; i < Up; i++)
                for (int j = 0; j < Across; j++)
                {
                    int a = i * (Across + 1) + j, b = a + Across + 1;
                    tris.Add(a); tris.Add(b); tris.Add(a + 1);
                    tris.Add(a + 1); tris.Add(b); tris.Add(b + 1);
                }
            var mesh = new Mesh { name = "CanopyRain.Lens", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            pass.Dome = mesh;
            pass.Lens = true;
            pass.LensAway = LensAway;
            Bounds box = mesh.bounds;
            canopy = new Vector4(0f, box.center.y - 6f, box.center.z, 6f);       // nearly flat: rolled out from a line far below it
            glassEnds = new Vector2(box.max.z, box.min.z);
            Plugin.Log?.LogInfo($"{aircraft.name} is flown by its camera: the rain falls on the lens.");
        }

        // With the camera wherever it looks; between views, at its place on the aircraft.
        private void PlaceLens()
        {
            Transform at = CockpitEye(out _) ? SceneSingleton<CameraStateManager>.i.cockpitCamRender.transform : aircraft.cockpitViewPoint != null ? aircraft.cockpitViewPoint : aircraft.transform;
            lens.SetPositionAndRotation(at.position, at.rotation * LensLean);
        }

        // The lens turns with the view, and the water on it must not turn round with every look to the side: it runs down the picture, whichever way that points.
        // Sent as an airflow, strong enough that the pull of the ground hardly bends it.
        private void LensAir()
        {
            Vector3 down = lens.rotation * Quaternion.Inverse(LensLean) * Vector3.down;
            Shader.SetGlobalVector(AirId, new Vector4(down.x, down.y, down.z, Mathf.Max(smoothAir.magnitude, 150f)));
        }

        // What meets the lens does so as if the camera looked straight ahead.
        private Vector3 OnLens(Vector3 way) => pass.Lens ? lens.rotation * Quaternion.Inverse(LensLean) * (Quaternion.Inverse(aircraft.transform.rotation) * way) : way;

        // least: the size in metres a pane must have to count.
        private void Add(Renderer r, float least = 0f) => Add(pass.Panes, r, least);

        private static void Add(List<RainPass.Glass> panes, Renderer r, float least)
        {
            if (r == null || !(r is MeshRenderer || r is SkinnedMeshRenderer)) return;
            foreach (RainPass.Glass g in panes) if (g.Renderer == r) return;
            Mesh mesh = MeshOf(r);
            if (mesh == null || ScreenGlass.Barred(r)) return;
            if (ScreenGlass.Named(r)) least = 0f;
            // Nor the same pane built in twice over, one in the other.
            foreach (RainPass.Glass g in panes)
                if (g.Renderer != null && g.Mesh == mesh && (g.Renderer.transform.position - r.transform.position).sqrMagnitude < 1e-6f && Quaternion.Angle(g.Renderer.transform.rotation, r.transform.rotation) < 0.1f) return;
            List<int> subs = GlassParts(r, mesh);
            for (int i = subs.Count - 1; i >= 0; i--)
                if (ScreenGlass.Is(r, subs[i]) || least > 0f && Vector3.Scale(mesh.GetSubMesh(subs[i]).bounds.size, r.transform.lossyScale).magnitude < least) subs.RemoveAt(i);
            if (subs.Count > 0) panes.Add(new RainPass.Glass { Renderer = r, Mesh = mesh, Part = r.GetComponentInParent<UnitPart>(true), Submeshes = subs.ToArray() });
        }

        // Only what is made of glass, or all of it when none is marked so (glass by its name).
        private static List<int> GlassParts(Renderer r, Mesh mesh)
        {
            Material[] made = r.sharedMaterials;
            bool marked = false;
            foreach (Material m in made) marked |= GlassShader(m);
            var parts = new List<int>();
            for (int s = 0; s < mesh.subMeshCount; s++) if (!marked || s < made.Length && GlassShader(made[s])) parts.Add(s);
            return parts;
        }

        // Whether there is a window in it, and not only covers of screens.
        private static bool Window(Renderer r, Vector3 eye, Renderer[] all)
        {
            Mesh mesh = MeshOf(r);
            return mesh == null || ScreenGlass.Look(r, mesh, GlassParts(r, mesh), eye, all, RainAssets.Material());
        }

        private static Mesh MeshOf(Renderer r)
        {
            if (r is SkinnedMeshRenderer skinned) return skinned.sharedMesh;
            MeshFilter filter = r.GetComponent<MeshFilter>();
            return filter != null ? filter.sharedMesh : null;
        }

        // Cockpit view only: the cockpit camera, stacked on the world camera, gets the rain pass.
        private void OnBeginCamera(ScriptableRenderContext context, Camera rendering)
        {
            if (rendering == null) return;
            CameraStateManager cameras = SceneSingleton<CameraStateManager>.i;
            if (cameras == null) return;
            if (rendering == cameras.mainCamera)
            {
                MeasureCamera(rendering.transform.position);
                shelter.Place(rendering.transform.position);
            }

            // Lightning first: the rain hangs before it.
            if (storm != null && storm.Any && rendering == cameras.mainCamera)
            {
                flashes.Storm = storm;
                flashes.Material = RainAssets.Material();
                rendering.GetUniversalAdditionalCameraData()?.scriptableRenderer?.EnqueuePass(flashes);
            }

            // The falling rain on the world camera, round wherever it is.
            if ((world.Any || shafts.Any || glow.Any || skins.Any || outerAny && active) && rendering == cameras.mainCamera)
            {
                UniversalAdditionalCameraData main = rendering.GetUniversalAdditionalCameraData();
                if (main != null && main.scriptableRenderer != null)
                {
                    if (skins.Any) main.scriptableRenderer.EnqueuePass(skins);
                    if (shafts.Any) main.scriptableRenderer.EnqueuePass(shafts);
                    if (outerAny && active && aircraft != null && !aircraft.IsCameraInCockpit) main.scriptableRenderer.EnqueuePass(outer);
                    if (glow.Any) main.scriptableRenderer.EnqueuePass(glow);
                    if (world.Any) main.scriptableRenderer.EnqueuePass(world);
                }
            }

            if (ownSkin.Any && rendering == cameras.cockpitCamRender)
            {
                ScriptableRenderer inside = rendering.GetUniversalAdditionalCameraData()?.scriptableRenderer;
                if (inside != null) inside.EnqueuePass(ownSkin);
            }

            if (!active) return;
            Camera cockpit = cameras.cockpitCamRender;
            if (cockpit == null || rendering != cockpit || !cockpit.isActiveAndEnabled) return;
            UniversalAdditionalCameraData data = rendering.GetUniversalAdditionalCameraData();
            if (data == null || data.scriptableRenderer == null) return;
            if (pass.Lens && lens != null && aircraft != null)
            {
                PlaceLens();                     // the camera may have moved since
                LensAir();
                pass.DomeMatrix = lens.localToWorldMatrix;
                Shader.SetGlobalMatrix(AircraftId, lens.worldToLocalMatrix);
            }
            data.scriptableRenderer.EnqueuePass(pass);
        }

        // Water off the aircraft near the camera: the nearest few, each with the water on its skin.
        private void UpdateBodies(float dt, float rain, bool frozen, Vector3 wind, Vector3 eye, Vector3 ahead)
        {
            float rate = rain <= 0.001f ? 0f : RainPhysics.Rate(rain) / 3600f;       // mm a second
            if (Time.unscaledTime >= nextBodies)
            {
                nextBodies = Time.unscaledTime + 1f;
                near.Clear();
                foreach (Aircraft a in UnitRegistry.allAircraft)
                    if (a != null && a.rb != null && (a.transform.position - eye).sqrMagnitude < 60f * 60f && a.rb.linearVelocity.sqrMagnitude < 45f * 45f) near.Add(a);
                near.Sort((a, b) => (a.transform.position - eye).sqrMagnitude.CompareTo((b.transform.position - eye).sqrMagnitude));
                if (near.Count > 4) near.RemoveRange(4, near.Count - 4);
                gone.Clear();
                foreach (Aircraft a in bodies.Keys) if (a == null || !near.Contains(a)) gone.Add(a);
                foreach (Aircraft a in gone) { bodies[a].Drop(); bodies.Remove(a); }
                // It has been out in this rain since before we got here, unless there is a roof over it.
                foreach (Aircraft a in near) if (!bodies.ContainsKey(a)) bodies[a] = new BodyRunoff(a.transform, frozen ? 0f : BodyRunoff.Steady(rate * shelter.Open(a.transform.position + Vector3.up, 3f)));
            }
            drips.Begin(dt, eye, ahead);
            foreach (KeyValuePair<Aircraft, BodyRunoff> pair in bodies)
            {
                Aircraft a = pair.Key;
                BodyRunoff body = pair.Value;
                if (a == null || a.rb == null) continue;
                Vector3 moves = a.rb.linearVelocity, past = Vector3.ClampMagnitude(wind - moves, 40f);
                past.y = 0f;
                // Moving air drives the water aft over the skin; how much against its weight is a guess from the drag of a flat plate.
                if (body.Due(Time.time)) body.Begin(SkinOf(a), turning, RainAssets.Material(), Vector3.down + past * (past.magnitude / 670f), Time.time);
                body.Step(drips, dt, rate * shelter.Open(a.transform.position + Vector3.up, 3f), moves, a.rb.angularVelocity, wind, eye, 1f, frozen);
            }
            drips.Send();
        }

        private void DropBodies()
        {
            foreach (BodyRunoff b in bodies.Values) b.Drop();
            bodies.Clear();
            drips.Clear();
        }

        // Whether water still comes off any of them, or is on its way down: that goes on for minutes after the rain.
        private bool Dripping()
        {
            if (drips.Seen) return true;
            foreach (BodyRunoff b in bodies.Values) if (b.Given > 0f) return true;
            return false;
        }

        private int Traced() { int n = 0; foreach (BodyRunoff b in bodies.Values) n += b.Count; return n; }

        // What is seen of an aircraft: its solid parts and glass, without flames, blurred propellers and the like.
        private readonly List<Renderer> skin = new List<Renderer>(), turning = new List<Renderer>();       // and its rotor and propeller blades
        private List<Renderer> SkinOf(Aircraft a)
        {
            skin.Clear();
            turning.Clear();
            had.Clear();
            if (turns.Count > 20000) turns.Clear();
            AddSkin(a.transform);
            foreach (UnitPart part in a.partLookup)              // its parts can sit outside its own hierarchy
                if (part != null && !part.transform.IsChildOf(a.transform)) AddSkin(part.transform);
            return skin;
        }

        private readonly HashSet<Renderer> had = new HashSet<Renderer>();
        private readonly Dictionary<Renderer, bool> turns = new Dictionary<Renderer, bool>();      // by its name; asking for that makes garbage

        private void AddSkin(Transform root)
        {
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
            {
                if (!(r is MeshRenderer || r is SkinnedMeshRenderer) || !r.enabled || r.shadowCastingMode == ShadowCastingMode.ShadowsOnly || had.Contains(r)) continue;
                Material m = r.sharedMaterial;
                if (m == null || m.shader == null || r.bounds.size.magnitude > 90f) continue;
                string shader = m.shader.name.ToLowerInvariant();
                if (m.renderQueue >= 2900 && !shader.Contains("glass") && !shader.Contains("canopy")) continue;
                if (shader.EndsWith("/lod") || shader.Contains("parachute")) continue;
                if (!turns.TryGetValue(r, out bool turn))
                {
                    string n = r.name.ToLowerInvariant();
                    turns[r] = turn = n.Contains("blade") || n.Contains("rotor") || n.Contains("prop");
                }
                had.Add(r);
                (turn ? turning : skin).Add(r);
            }
        }

        // Ships are cover as buildings are; aircraft, vehicles and weapons are not.
        private static bool IsRoof(Collider c)
        {
            Unit unit = c.GetComponentInParent<Unit>();
            return unit != null ? unit is Building || unit is Ship : c.GetComponentInParent<UnitPart>() == null && c.attachedRigidbody.isKinematic;
        }

        // The world camera's velocity, taken as it draws (it has then finished moving for the frame) and in global
        // coordinates, so a shift of the floating origin is not motion.
        private void MeasureCamera(Vector3 p)
        {
            float dt = Time.deltaTime;
            if (dt <= 0f || Time.time == camTime) return;
            Vector3 at = new Vector3(p.GlobalX(), p.GlobalY(), p.GlobalZ());
            if (camKnown)
            {
                Vector3 v = (at - lastCam) / dt;
                if (v.magnitude < 1500f) camVelocity = Vector3.Lerp(camVelocity, v, 1f - Mathf.Exp(-dt * 10f));   // a change of view is not motion
            }
            lastCam = at;
            camTime = Time.time;
            camKnown = true;
        }

        // Rain falling through the air: about 8 m/s down, carried by the wind. The drops keep their places in
        // the world; their streaks run the way they fall, whatever the camera does, but for a slight lean (RainPhysics.Seen).
        // The camera's velocity is measured from frame to frame (it is not always on the aircraft).
        private void UpdateFallingRain(float dt, float rain, Vector3 wind)
        {
            CameraStateManager cameras = SceneSingleton<CameraStateManager>.i;
            Camera main = cameras != null ? cameras.mainCamera : null;
            Material material = RainAssets.Material();
            blows = wind;
            if (main != null) rotors.Step(dt, main.transform.position, wind, Plugin.Snow.Value ? 0f : rain);      // the air of helicopters near by, before all that goes by it
            if (main == null || material == null || (rain <= 0.001f && runoff <= 0.01f && !Dripping()))
            {
                world.Any = false;
                camKnown = false;
                runoff = 0f;
                shelter.Off();
                DropBodies();
                return;
            }
            Vector3 camPos = main.transform.position;

            bool snow = world.Snow = Plugin.Snow.Value;
            Vector3 fall = wind + Vector3.down * (snow ? 1.1f : 8f);
            falls = fall;
            rainFallen += fall * dt;
            rainFallen = new Vector3(Mathf.Repeat(rainFallen.x, 72f), Mathf.Repeat(rainFallen.y, 72f), Mathf.Repeat(rainFallen.z, 72f));
            for (int k = 0; k < RainPhysics.Speeds; k++)
            {
                Vector3 p = world.Fallen[k] + new Vector3(wind.x, wind.y - (snow ? RainPhysics.SinkOf(k) : RainPhysics.SpeedOf(k)), wind.z) * dt;
                world.Fallen[k] = new Vector3(Mathf.Repeat(p.x, 72f), Mathf.Repeat(p.y, 72f), Mathf.Repeat(p.z, 72f));
            }
            // How fast we go: the aircraft's own speed when we are with it, not the camera's, which swings with every pitch and
            // look round it.
            bool with = aircraft != null && aircraft.rb != null && (aircraft.transform.position - camPos).sqrMagnitude < 200f * 200f;
            steady = Vector3.Lerp(steady, with ? aircraft.rb.linearVelocity : camVelocity, 1f - Mathf.Exp(-dt * 1.5f));
            Vector3 relative = fall - steady, seen = RainPhysics.Seen(fall, steady, Tuned.RainLean);

            // Roofs: what they keep dry, and the water off their edges, which takes a while to start and longer to stop.
            runoff = Mathf.MoveTowards(runoff, snow ? 0f : Mathf.Clamp01(rain * 1.6f), dt * (!snow && rain * 1.6f > runoff ? 0.2f : snow ? 0.2f : 0.03f));
            if (rain > 0.001f || runoff > 0.01f) shelter.Step(camPos, fall, camVelocity.magnitude, Time.time, Tuned.Runoff * runoff);
            else shelter.Off();
            // In the cockpit the rain blows in under a roof only once some of the glass is out in it: until then it stays bone dry.
            shelter.Gusts = aircraft != null && aircraft.IsCameraInCockpit ? gusts : 1f;
            UpdateBodies(dt, snow ? 0f : rain, snow, wind, camPos, main.transform.forward);
            shelter.Send();
            world.Drips = drips;
            world.Moves = camVelocity;
            world.Shutter = Tuned.DropBlur * 0.001f * Mathf.Clamp01(Time.timeScale);
            world.DripScale = DripScale;
            world.Shelter = shelter;
            world.Run = new Vector4(1f, Mathf.Repeat(Time.time, 3600f), wind.x, wind.z);

            // As many as the rain has (RainPhysics).
            float amount = RainPhysics.Count(rain, 1f) / RainPhysics.Count(0.54f, 1f);
            float shown = Mathf.Lerp(0.6f, 1f, rain);
            // Rushing past at speed it would look like a jump to lightspeed: fade it as the camera speeds up.
            float rush = relative.magnitude, fast = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(12f, 100f, rush));
            float calm = Mathf.Lerp(1f, Tuned.SpeedStreaks, fast);
            // The light way, for slower computers: flat streaks, a quarter as many and with no picture of the scene in them.
            world.Flat = !Plugin.Drops3D.Value && !snow;
            if (world.Flat)
            {
                world.Fallen1 = rainFallen;
                for (int k = 0; k < 3; k++)
                    world.Streaks[k] = new Vector4(Mathf.Clamp((int)(StreakMany[k] * amount), 0, 70000), StreakShows[k] * shown * calm, StreakWidth[k], StreakNear[k]);
            }
            if (!snow && !world.Flat)
            {
                world.Rarer = RainPhysics.Slope(rain);
                world.Scale = Tuned.DropScale;
                // In the game's slow motion (a twentieth) every drop is there to be looked at: clear, bigger, and no fading at speed.
                slowed = Mathf.MoveTowards(slowed, Mathf.InverseLerp(0.6f, 0.1f, Time.timeScale), Time.unscaledDeltaTime * 2.5f);
                float slow = Mathf.SmoothStep(0f, 1f, slowed);
                calm = Mathf.Lerp(calm, 1f, slow);
                world.Close = Mathf.Lerp(world.Scale, Tuned.SlowDropScale, slow);
                world.Clock = Mathf.Repeat(Time.time, 600f);
                // Out of the cockpit they may come right up to the camera.
                float nearest = aircraft != null && aircraft.IsCameraInCockpit ? 1.1f : Mathf.Lerp(1.1f, 0.5f, slow);
                Vector3 lean = seen - fall;
                // Slowed time or a pause freezes them into round drops.
                world.Blow = new Vector4(wind.x + lean.x, wind.y + lean.y, wind.z + lean.z, Tuned.DropBlur * 0.001f * Mathf.Clamp01(Time.timeScale));
                world.Drops[0] = new Vector4(Mathf.Min((int)(26000f * amount), 80000), 1.0f, 0.95f * Mathf.Lerp(shown, 1f, slow) * calm, nearest);
                world.Drops[1] = new Vector4(Mathf.Min((int)(80000f * amount), 200000), 1.4f, 0.80f * shown * calm, 2.9f);
                world.Drops[2] = new Vector4(Mathf.Min((int)(160000f * amount), 300000), 2.0f, 0.60f * shown * calm, 8.6f);
            }
            if (snow)
            {
                slowed = Mathf.MoveTowards(slowed, Mathf.InverseLerp(0.6f, 0.1f, Time.timeScale), Time.unscaledDeltaTime * 2.5f);
                float slow = Mathf.SmoothStep(0f, 1f, slowed), thick = Thickness(rain);
                world.Rarer = 0.5f;
                world.Scale = Tuned.FlakeScale;
                world.Close = Mathf.Lerp(world.Scale, Tuned.SlowFlakeScale, slow);
                world.Clock = Mathf.Repeat(Time.time, 600f);
                world.Home = new Vector3(Mathf.Repeat(camPos.GlobalX(), 72f), Mathf.Repeat(camPos.GlobalY(), 72f), Mathf.Repeat(camPos.GlobalZ(), 72f));
                float nearest = aircraft != null && aircraft.IsCameraInCockpit ? 1.1f : Mathf.Lerp(1.1f, 0.5f, slow);
                // It is so slow that all its running past is our own speed: that is what smears it, up to half a metre.
                Vector3 past = wind - camVelocity;
                float shutter = Mathf.Min(0.003f, 0.5f / Mathf.Max(past.magnitude, 1f)) * Mathf.Clamp01(Time.timeScale);
                world.Blow = new Vector4(past.x, past.y, past.z, shutter);
                float clear = Mathf.Lerp(calm, 1f, slow);
                world.Drops[0] = new Vector4(Mathf.Min((int)(30000f * thick), 80000), 1.4f, clear, nearest);
                world.Drops[1] = new Vector4(Mathf.Min((int)(140000f * thick), 300000), 2.2f, clear, 2.9f);
                world.Drops[2] = new Vector4(Mathf.Min((int)(300000f * thick), 600000), 3.0f, 0.95f * clear, 8.6f);
            }
            world.Material = material;
            world.Any = true;
            world.Fall = new Vector4(seen.x, seen.y, seen.z, 1f / 40f);
        }

        // The sun as the drops mirror it, on the glass and in the air. Always kept up to date: left from the last wet glass, a noon
        // sun went on glinting in the rain at night, a ring of bright drops round where it had been.
        private static void SetSun(Vector3 at)
        {
            Light sun = RenderSettings.sun;
            float sunlight = Sunlight(at);
            bool lit = sun != null && sun.isActiveAndEnabled && sun.intensity * sunlight > 0.01f;
            Shader.SetGlobalVector(SunId, lit ? (Vector4)(-sun.transform.forward) + new Vector4(0f, 0f, 0f, 1f) : Vector4.zero);
            Shader.SetGlobalColor(SunColorId, lit ? sun.color * (sun.intensity * sunlight) : Color.black);
        }

        private void SetRainColor(Vector3 camPos)
        {
            SetSun(camPos);
            Light sun = RenderSettings.sun;
            // A drop shows the sky round it, so it is about as bright as that: next to nothing against the sky itself, a pale
            // grain against dark ground and buildings, as in photographs of heavy rain. The sun adds a little.
            Color light = RenderSettings.fog ? RenderSettings.fogColor : RenderSettings.ambientSkyColor;
            if (sun != null && sun.isActiveAndEnabled) light += sun.color * (sun.intensity * 0.05f * Sunlight(camPos));
            if (storm != null) light += storm.Here * 0.25f;
            Shader.SetGlobalColor(ColorId, light);
        }

        // How much of the game's own haze under storm cloud stays where it rains.
        private static void KeepHaze(float rain) => CloudHaze.Keep = Mathf.Lerp(1f, Tuned.StormFog, Mathf.Clamp01(rain / 0.15f));

        // The rain on the world: the water on aircraft, lamps shining in the rain, and far off shafts of rain under the clouds.
        // All go by the rain at the ground, whatever height the camera is at. LocalWeather.RainLink knows this one by its name.
        private void UpdateWetWorld(float dt)
        {
            CameraStateManager cameras = SceneSingleton<CameraStateManager>.i;
            Camera main = cameras != null ? cameras.mainCamera : null;
            LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
            Material material = RainAssets.Material();
            if (main == null || level == null || material == null || Plugin.Mode.Value == RainMode.Off)
            {
                shafts.Any = glow.Any = false;
                rotors.Off();
                DropSkins();
                lamps.Off();
                return;
            }
            Vector3 eye = main.transform.position;
            Weather(new Vector3(eye.x, Datum.originPosition.y, eye.z), out float rain, out _);
            rain = Mathf.Clamp01((Plugin.Mode.Value == RainMode.Always ? 1f : rain) * Plugin.Intensity.Value);

            Color haze = RenderSettings.fog ? RenderSettings.fogColor : RenderSettings.ambientSkyColor;
            SkyLight.Guess = haze * 0.5f;
            UpdateSkins(dt, Plugin.Snow.Value ? 0f : rain, eye, material);

            SetRainColor(eye);
            if (rain > 0.01f || drips.Seen) Lamps(eye);
            else lamps.Off();
            glow.Material = material;
            float hazy = 0.0065f * Mathf.Clamp01(rain / 0.54f);
            glow.Haze = lamps.Count > 0 ? hazy : 0f;
            lamps.Haze(hazy);
            glow.Any = glow.Haze > 0f;

            shafts.Any = level.useVolumetricClouds && rain > 0.01f;
            if (shafts.Any)
            {
                Vector3 wind = level.windVelocity;
                // The clouds drift with the wind as the rain does, so a shaft leans only by how much the wind changes below them.
                Vector2 lean = Vector2.ClampMagnitude(new Vector2(wind.x, wind.z) / 8f * 0.3f, 0.5f);
                shafts.Material = material;
                shafts.Base = LightningStorm.Underside(level);
                shafts.Shaft = new Vector4(Mathf.Clamp01(rain / 0.54f), lean.x, lean.y, 1000f);
                shafts.Drift = level.volumetricCloudOffset;
                shafts.Light = new Vector4(0.97f, 0.975f, 0.98f, 18000f);     // all but the tone of the sky above it
            }
        }

        // Lamps in the rain and the drips.
        private void Lamps(Vector3 eye)
        {
            lamps.Begin(eye, Time.time, PhysicsLayers.CockpitMask);
            lamps.Send(1f);
        }

        // Paused, all of it hangs there, but the free camera goes on, and the world's origin with it: what has a place in the world
        // is told where that is now, and the roofs near the camera go on being looked for.
        private void Hold()
        {
            CameraStateManager cameras = SceneSingleton<CameraStateManager>.i;
            Camera main = cameras != null ? cameras.mainCamera : null;
            if (main == null) return;
            Vector3 eye = main.transform.position;
            if (shelter.Any) { shelter.Step(eye, falls, 0f, Time.time, Tuned.Runoff * runoff); shelter.Send(); }
            if (Datum.originPosition != heldAt)
            {
                heldAt = Datum.originPosition;
                if (drips.Seen) { drips.Begin(0f, eye, main.transform.forward); drips.Send(); }
            }
            if (lamps.Count > 0) Lamps(eye);
            rotors.Still(blows);
        }
        private Vector3 heldAt;

        // The water on the aircraft near the camera and on the player's own. One seen for the first time has stood there
        // in the rain already; after that it wets in about half a minute, and at speed the air takes much of it off.
        private void UpdateSkins(float dt, float rain, Vector3 eye, Material material)
        {
            const float Range = 250f;
            const int Most = 8;
            if (Time.unscaledTime >= nextSkins)
            {
                nextSkins = Time.unscaledTime + 1f;
                near.Clear();
                if (rain > 0.005f || wetSkins.Count > 0)
                    foreach (Aircraft a in UnitRegistry.allAircraft)
                        if (a != null && a.rb != null && (a == aircraft || (a.transform.position - eye).sqrMagnitude < Range * Range)) near.Add(a);
                near.Sort((a, b) => (a.transform.position - eye).sqrMagnitude.CompareTo((b.transform.position - eye).sqrMagnitude));
                if (near.Count > Most) near.RemoveRange(Most, near.Count - Most);
                gone.Clear();
                foreach (Aircraft a in wetSkins.Keys) if (a == null || !near.Contains(a)) gone.Add(a);
                foreach (Aircraft a in gone) { wetSkins[a].Release(); wetSkins.Remove(a); }
                foreach (Aircraft a in near) if (!wetSkins.ContainsKey(a)) wetSkins[a] = new WetSkin(a.transform, SkinTarget(a, rain));
            }
            skins.Skins.Clear();
            ownSkin.Skins.Clear();
            bool looked = false;
            foreach (KeyValuePair<Aircraft, WetSkin> pair in wetSkins)
            {
                Aircraft a = pair.Key;
                WetSkin skin = pair.Value;
                if (a == null || a.rb == null) continue;
                float target = SkinTarget(a, rain);
                skin.Wet = Mathf.MoveTowards(skin.Wet, target, dt * (target > skin.Wet ? 0.033f : 0.012f));
                if (skin.Wet <= 0.005f) continue;
                if (!looked && skin.Due(Time.time)) { skin.Look(SkinOf(a), Indoors(a), material, Time.time); looked = true; }      // one a frame
                skins.Skins.Add(skin);
                if (a == aircraft) ownSkin.Skins.Add(skin);
            }
            skins.Material = ownSkin.Material = material;
            skins.Strength = ownSkin.Strength = 1f;
            skins.Rain = ownSkin.Rain = Mathf.Clamp01(rain * 1.8f);
            skins.Any = skins.Skins.Count > 0;
            ownSkin.Any = ownSkin.Skins.Count > 0;
        }

        private readonly HashSet<Renderer> indoors = new HashSet<Renderer>();
        private HashSet<Renderer> Indoors(Aircraft a)
        {
            indoors.Clear();
            if (a.cockpitRenderers != null) foreach (Renderer r in a.cockpitRenderers) if (r != null) indoors.Add(r);
            return indoors;
        }

        private float SkinTarget(Aircraft a, float rain)
        {
            float blown = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(40f, 200f, a.rb.linearVelocity.magnitude));
            return Mathf.Clamp01(rain * 2f) * (1f - 0.6f * blown) * shelter.Open(a.transform.position + Vector3.up, 3f);
        }

        private void DropSkins()
        {
            skins.Any = ownSkin.Any = false;
            skins.Skins.Clear();
            ownSkin.Skins.Clear();
            foreach (WetSkin s in wetSkins.Values) s.Release();
            wetSkins.Clear();
        }

        private void OnDestroy()
        {
            Shader.SetGlobalFloat(OnGlassId, 0f);
            wipers.Dispose();
            lamps.Off();
            rotors.Off();
            sim.Dispose();
            lying.Dispose();
            if (pass.Dome != null) Destroy(pass.Dome);
            if (lens != null) Destroy(lens.gameObject);
            pass.Edges.Dispose();
            outer.Edges.Dispose();
            pour.Dispose();
            sound.Dispose();
            storm?.Dispose();
            shelter.Dispose();
            BodyRunoff.Finish();
            drips.Dispose();
            SkyLight.Release(); WaterTables.Release();
        }
    }
}
