using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using HarmonyLib;
using NuclearOption.Effects.VolumetricClouds;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace CanopyRain
{
    // The game's own lightning (one straight string of sparks somewhere before the camera) stands aside for ours. It is only
    // awake in weather that has lightning, which is how we know when there is some.
    [HarmonyPatch(typeof(Lightning), "Update")]
    internal static class GameLightning
    {
        internal static int Seen = -10;

        private static bool Prefix(Lightning __instance)
        {
            if (!Plugin.Storms.Value || LightningStorm.Failed) return true;
            Seen = Time.frameCount;
            if (__instance.flashLight != null) __instance.flashLight.enabled = false;
            return false;
        }
    }

    // Whoever asks the game for a strike outright (the debug menu's button) gets one of ours, before the camera.
    [HarmonyPatch(typeof(Lightning), "GenerateStrike")]
    internal static class GameStrike
    {
        private static bool Prefix()
        {
            if (!Plugin.Storms.Value || LightningStorm.Failed || LightningStorm.Now == null) return true;
            LightningStorm.Now.Ask(1);
            return false;
        }
    }

    // Thunderstorms: flashes come from the storm clouds and nowhere else, most of them inside the cloud, some to
    // the ground, a few crawling along under it. Each lights the world and the cloud, and is heard when its sound gets here.
    internal sealed class LightningStorm : IDisposable
    {
        internal static bool Failed;
        internal static LightningStorm Now;

        private enum Kind { Cloud, Ground, Crawl }
        private const int Lamps = 4, Flashes = 3;
        private const float Sound = 340f, Reach = 30000f, Enough = 0.35f;      // how much storm cloud there must be over a strike

        private sealed class Strike
        {
            internal Bolts.Flash Flash;
            internal Kind Kind;
            internal Vector3 Low, Mid;                       // from the world's own middle, as Flash.Top is
            internal readonly Light[] Lights = new Light[Lamps];     // the first lights the world, the others only the cloud
            internal readonly VolumetricCloudLocalLight[] InCloud = new VolumetricCloudLocalLight[Lamps];
            internal readonly Vector3[] At = new Vector3[Lamps];
            internal bool Live;
        }
        private struct Thunder { internal Vector3 At, To; internal float Age, Loud; }
        private struct Place { internal Vector2 At; internal float Weight; }

        private readonly Strike[] strikes = new Strike[Flashes];
        private readonly List<Thunder> thunder = new List<Thunder>();
        private readonly List<Place> places = new List<Place>();
        private readonly System.Random random = new System.Random();
        private readonly Bolts bolts;
        private GameObject host;
        // Each roll of thunder is two sounds: the bolt itself, from where it struck, and what comes back off clouds and hills a
        // moment later, dull and from all round.
        private readonly AudioSource[] voices = new AudioSource[4], echoes = new AudioSource[4];
        private readonly AudioLowPassFilter[] air = new AudioLowPassFilter[4], echoAir = new AudioLowPassFilter[4];
        private readonly float[] loudness = new float[4], highs = new float[4];
        private float muffled;                       // 1: in a closed cockpit
        internal Action<float> Shake;                // a strike close by is felt, as the game's explosions are
        private readonly Dictionary<string, AudioClip> clips = new Dictionary<string, AudioClip>();
        private static readonly (string name, float from, int rate)[] Sounds =
        {
            ("close0", 0f, 44100), ("close1", 0f, 44100), ("close2", 0f, 44100), ("mid0", 1300f, 44100), ("mid1", 1300f, 44100), ("mid2", 1300f, 44100),
            ("far0", 4500f, 22050), ("far1", 4500f, 22050), ("far2", 4500f, 22050)
        };
        private readonly Dictionary<string, Task<float[]>> unpacked = new Dictionary<string, Task<float[]>>();
        private float next = -1f;
        private float[] cloud;                       // the game's map of cloud overhead, read back now and then
        private int cloudSize;
        private Vector4 cloudAt;
        private float nextMap;
        private bool reading, heard;
        internal float Least = 1f;                   // the thinnest storm cloud any of them came from
        internal int Ground, Clouds, Crawls, Rolls, Homeless;      // the last: with no storm to come from, so left out
        internal bool Storm { get; private set; }
        private readonly Queue<int> asked = new Queue<int>();      // wanted now, in view

        // 0: a flash inside the cloud, 1: a strike to the ground, 2: a crawler, 3: a strike to the ground close by. In any weather. The debug menu calls this by name.
        internal void Ask(int kind) { if (asked.Count < 3 && kind >= 0 && kind <= 3) asked.Enqueue(kind); }

        internal LightningStorm()
        {
            using Stream s = typeof(LightningStorm).Assembly.GetManifestResourceStream("CanopyRain.bolts.bin");
            using var all = new MemoryStream();
            s.CopyTo(all);
            bolts = new Bolts(all.ToArray());
            Now = this;
        }

        // Read off to the side as soon as there may be thunder, and not before: it takes 35 MB.
        private bool unpacks;
        private void Unpack()
        {
            if (unpacks) return;
            unpacks = true;
            foreach (var sound in Sounds) unpacked[sound.name] = Task.Run(() => Read(sound.name));
        }

        private float Rand() => (float)random.NextDouble();
        private float Rand(float a, float b) => a + (b - a) * Rand();

        internal bool IsOurs(Light l)
        {
            foreach (Strike s in strikes) if (s != null) foreach (Light o in s.Lights) if (o == l) return true;
            return false;
        }

        internal bool Any
        {
            get { foreach (Strike s in strikes) if (s != null && s.Live && s.Flash.Channel) return true; return false; }
        }

        // The light of the flashes where the camera is, for the rain and the drops: as the ground gets it.
        internal Color Here { get; private set; }

        internal void Step(float dt, Vector3 eye, Vector3 ahead, LevelInfo level, float open, float inside, Transform parent)
        {
            Vector3 origin = Datum.originPosition;
            Storm = Plugin.Storms.Value && Time.frameCount - GameLightning.Seen <= 2;
            if (Storm || asked.Count > 0) Unpack();
            if (dt > 0f && Storm)
            {
                LookUp();                            // so that the first one knows where the storms are, too
                if (next < 0f) next = Rand(1f, 5f);
                next -= dt * (Plugin.Snow.Value ? 0f : 1f);
                if (next <= 0f)
                {
                    // Storms strike in bursts: mostly some seconds apart, now and then hard on each other's heels.
                    next = Rand() < 0.2f ? Rand(0.4f, 1.5f) : -7f * Mathf.Log(1f - 0.95f * Rand()) + 1f;
                    Begin(eye, level, origin, parent);
                }
            }
            if (asked.Count > 0 && dt > 0f)
            {
                int which = asked.Dequeue();
                Kind kind = which == 3 ? Kind.Ground : (Kind)which;
                Vector2 way = new Vector2(ahead.x, ahead.z);
                way = way.sqrMagnitude > 1e-4f ? way.normalized : Vector2.up;
                float aside = Rand(-0.35f, 0.35f), far = which == 3 ? Rand(460f, 600f) : kind == Kind.Cloud ? Rand(4000f, 8000f) : kind == Kind.Crawl ? Rand(1500f, 4000f) : Rand(2000f, 6000f), c = Mathf.Cos(aside), n = Mathf.Sin(aside);
                Begin(eye, level, origin, parent, new Vector2(eye.x - origin.x, eye.z - origin.z) + new Vector2(way.x * c - way.y * n, way.x * n + way.y * c) * far, kind);
            }
            Color here = Color.clear;
            float bright = Plugin.FlashBrightness.Value;
            foreach (Strike s in strikes)
            {
                if (s == null || !s.Live) continue;
                s.Flash.Age += dt;
                if (s.Flash.Age > s.Flash.Ends || !Plugin.Storms.Value) { End(s); continue; }
                float to = s.Flash.Age, from = to - Mathf.Max(dt, 1e-3f);
                float all = s.Flash.Light(from, to, false);
                if (s.Kind == Kind.Crawl && s.Flash.Age < s.Flash.Grows) all = Mathf.Max(all, 0.3f * s.Flash.Power);
                Color tint = new Color(0.768f, 0.759f, 1f);      // the game's
                for (int i = 0; i < Lamps; i++)
                {
                    float power;
                    if (i == 0) power = all * (s.Kind == Kind.Ground ? 4e6f : s.Kind == Kind.Crawl ? 2e6f : 1.2e6f) * Mathf.Lerp(0.3f, 1f, open);      // no shadows, so less of it under a roof
                    else if (s.Kind == Kind.Ground) power = all * 5e6f * (i == 1 ? 0.5f : i == 2 ? 0.3f : 0.2f);
                    else if (s.Kind == Kind.Crawl)
                    {
                        // Lit as the front comes by, not before; all of it at the last flash.
                        float grown = s.Flash.Age / s.Flash.Grows, since = grown - (i - 1f) / (Lamps - 2);
                        power = since < 0f ? 0f : all * 3e6f * (grown < 1f ? Mathf.Exp(-since / 0.25f) : 1f);
                    }
                    else
                    {
                        // Each part of the cloud has bursts of its own.
                        power = 0f;
                        for (int k = i - 1; k < s.Flash.Strokes.Length; k += Lamps - 1)
                        {
                            float a = to - s.Flash.Strokes[k];
                            if (a > 0f) power += s.Flash.Strong[k] * Mathf.Exp(-a / 0.07f) * Mathf.Clamp01(a / 0.012f);
                        }
                        power *= s.Flash.Power * 7e6f;
                    }
                    Light l = s.Lights[i];
                    l.enabled = power * bright > 1e3f;
                    // The cloud's lights are next to nothing to the world, which has the first: only the cloud multiplies them up.
                    if (i == 0) l.intensity = power * bright;
                    else { l.intensity = 1f; s.InCloud[i].cloudInfluence = Mathf.Max(power * bright, 1f); }
                    l.color = tint;
                    l.transform.position = origin + s.At[i];
                    if (i == 0) here += tint * (power * bright / Mathf.Max((origin + s.At[0] - eye).sqrMagnitude, 250000f));
                }
            }
            here.a = 0f;                         // only light: the rain is no more opaque for it
            Here = here;
            muffled = Mathf.MoveTowards(muffled, inside, dt * 4f);
            Hear(dt, eye, origin, parent);
            Muffle(open);
        }

        // The cloud map the rain shafts use, brought over from the graphics card.
        private void LookUp()
        {
            if (reading || Time.unscaledTime < nextMap || !SystemInfo.supportsAsyncGPUReadback) return;
            if (!CloudMap.Find(out Texture map, out Vector4 at)) { cloud = null; return; }
            nextMap = Time.unscaledTime + 4f;
            reading = true;
            Vector3 origin = Datum.originPosition;
            int size = map.width;
            AsyncGPUReadback.Request(map, 0, TextureFormat.RFloat, r =>
            {
                reading = false;
                if (r.hasError) return;
                NativeArray<float> d = r.GetData<float>();
                if (cloud == null || cloud.Length != d.Length) cloud = new float[d.Length];
                d.CopyTo(cloud);
                cloudSize = size;
                cloudAt = new Vector4(at.x - origin.x, at.y - origin.z, at.z, 0f);
            });
        }

        // How much cloud there is over or round a place (local), 0..1; none until the map is in.
        internal float CloudAt(Vector3 at)
        {
            LookUp();
            Vector3 p = at - Datum.originPosition;
            return cloud == null ? 0f : CloudOver(new Vector2(p.x, p.z));
        }

        private float CloudOver(Vector2 p)       // from the world's own middle
        {
            if (cloud == null || cloudSize == 0) return 1f;
            int x = (int)(((p.x - cloudAt.x) * cloudAt.z + 0.5f) * cloudSize), y = (int)(((p.y - cloudAt.y) * cloudAt.z + 0.5f) * cloudSize);
            if (x < 0 || y < 0 || x >= cloudSize || y >= cloudSize) return 0f;
            return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.3f, 0.8f, cloud[y * cloudSize + x]));
        }

        // Somewhere under a storm within reach, the near and the heavy ones first: places all round are tried, and the cloud there asked for.
        // way: only in about that direction, a wanted distance off (a strike asked for outright); then the best cover near that.
        private bool Find(Vector2 eye, out Vector2 found, Vector2? wish = null)
        {
            const int Tries = 160;
            places.Clear();
            float sum = 0f;
            for (int i = 0; i < Tries; i++)
            {
                // Evenly by distance rather than by area, which has as many tries near as far.
                float far = Reach * (i + Rand()) / Tries, turn = Rand() * 6.2832f;
                Vector2 c = eye + new Vector2(Mathf.Cos(turn), Mathf.Sin(turn)) * far;
                if (wish != null) { far *= 0.6f; c = wish.Value + new Vector2(Mathf.Cos(turn), Mathf.Sin(turn)) * far; }
                float cover = CloudOver(c);
                if (cover < Enough) continue;
                float w = cover * cover * (wish != null ? Mathf.Exp(-far / 1500f) : Mathf.Min(far / 4000f, 1f) / (1f + far * far * far / (9000f * 9000f * 9000f)));
                if (w < 1e-6f) continue;
                places.Add(new Place { At = c, Weight = w });
                sum += w;
            }
            float pick = Rand() * sum;
            foreach (Place p in places) { pick -= p.Weight; if (pick <= 0f) { found = p.At; return true; } }
            found = default;
            return false;
        }

        // Where the clouds can first be seen from below: their layer begins at 250 m under its nominal height, but they thicken so
        // slowly that its lowest 300 to 600 m look empty, and a bolt from there would hang in clear air.
        internal static float Underside(LevelInfo level) =>
            level.useVolumetricClouds ? level.cloudHeight - 250f + 0.075f * Mathf.Max(level.GetVolumetricCloudWeather().thickness, 500f) : level.cloudHeight - 50f;

        // The share of a flash's points that have storm cloud over them.
        private float Covered(Bolts.Flash f)
        {
            int n = 0, over = 0;
            for (int i = 0; i < f.Shape.Trunk.Length; i += Mathf.Max(1, f.Shape.Trunk.Length / 12), n++)
            {
                Vector3 p = f.At(f.Shape.Trunk[i]);
                if (CloudOver(new Vector2(p.x, p.z)) >= Enough * 0.6f) over++;
            }
            return over / (float)Mathf.Max(n, 1);
        }

        private void Begin(Vector3 eye, LevelInfo level, Vector3 origin, Transform parent, Vector2? spot = null, Kind wanted = Kind.Ground)
        {
            Strike s = null;
            for (int i = 0; i < Flashes && s == null; i++)
            {
                if (strikes[i] == null) strikes[i] = Make(parent);
                if (!strikes[i].Live) s = strikes[i];
            }
            if (s == null && spot != null)
            {
                // Asked for outright, it takes the place of the one that has gone on longest.
                foreach (Strike o in strikes) if (s == null || o.Flash.Age > s.Flash.Age) s = o;
                End(s);
            }
            if (s == null) return;
            bool thick = level.useVolumetricClouds;
            Vector2 here = new Vector2(eye.x - origin.x, eye.z - origin.z);
            float underside = Underside(level);
            if (!Find(here, out Vector2 at, spot)) { Homeless++; return; }          // no storm: no lightning, not even when asked
            float roll = Rand();
            Kind kind = spot != null ? wanted : roll < 0.5f ? Kind.Cloud : roll < 0.85f ? Kind.Ground : Kind.Crawl;
            // Never on top of the camera.
            Vector2 away = at - here;
            if (kind == Kind.Ground && away.magnitude < 450f)
            {
                at = here + (away.sqrMagnitude > 1f ? away.normalized : Vector2.right) * Rand(450f, 1200f);
                if (CloudOver(at) < Enough) { Homeless++; return; }
            }

            var f = new Bolts.Flash { Turn = Rand() * 6.2832f, Mirror = Rand() < 0.5f ? -1f : 1f, Power = Rand(0.7f, 1.25f) };
            float high = underside + Rand(150f, 350f);        // well into the cloud, so that its end does not show
            if (kind == Kind.Ground)
            {
                float floor = 0f;
                Vector3 from = origin + new Vector3(at.x, underside, at.y);
                if (Physics.Raycast(from, Vector3.down, out RaycastHit hit, underside + 10f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) floor = Mathf.Max(hit.point.y - origin.y, 0f);
                f.Shape = Pick(false);
                f.Height = high - floor;
                if (f.Height < 250f) return;                 // a mountain in the cloud
                // Its top is in the cloud there; the shape leans, so its foot is somewhere else, on ground of its own height.
                f.Channel = true;
                f.Top = new Vector3(at.x, high, at.y);
                for (int i = 0; i < 2; i++)
                {
                    Vector3 foot = f.At(f.Shape.Trunk[f.Shape.Trunk.Length - 1]);
                    floor = Physics.Raycast(origin + new Vector3(foot.x, underside, foot.z), Vector3.down, out hit, underside + 10f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ? Mathf.Max(hit.point.y - origin.y, 0f) : 0f;
                    f.Height = high - floor;
                    if (f.Height < 250f) return;
                    at = new Vector2(foot.x, foot.z);
                }
                if ((at - here).magnitude < 400f) { Homeless++; return; }
                Bolts.Flash.ToGround(f, random);
                s.Mid = f.At(f.Shape.Trunk[f.Shape.Trunk.Length / 2]);
                s.Low = new Vector3(at.x, floor, at.y);
                s.At[0] = s.Mid;
                // The cloud's lights sit on the channel itself, spread down its upper part: the glow is the bolt's, not a spot beside it.
                for (int i = 1; i < Lamps; i++) s.At[i] = f.At(f.Shape.Trunk[(int)((f.Shape.Trunk.Length - 1) * (i == 1 ? 0f : i == 2 ? 0.1f : 0.22f))]);
                Ground++;
            }
            else
            {
                float thickness = thick ? Mathf.Max(level.GetVolumetricCloudWeather().thickness, 500f) : 300f;
                bool crawl = kind == Kind.Crawl;
                f.Shape = Pick(true);
                f.Channel = crawl;
                f.Height = Rand(4500f, 7500f);
                f.Grows = Rand(0.45f, 0.8f);
                // Along the cloud's own underside, which is a little uneven, not below it. Of a few ways it could go, the one with the most cloud over it.
                f.Top = new Vector3(at.x, underside + Rand(10f, 70f), at.y);
                if (crawl)
                {
                    float best = -1f, turn = f.Turn;
                    for (int i = 0; i < 10 && best < 1f; i++)
                    {
                        f.Turn = Rand() * 6.2832f;
                        if (i == 5) f.Height *= 0.6f;               // a small storm: a shorter one
                        float c = Covered(f);
                        if (c > best || i == 5) { best = c; turn = f.Turn; }
                    }
                    f.Turn = turn;
                    if (best < 0.75f) { crawl = false; kind = Kind.Cloud; f.Channel = false; }      // it would run out into the open: a flash inside, then
                }
                Bolts.Flash.InCloud(f, random, crawl ? f.Grows : Rand(0.35f, 1f), crawl);
                float level_ = crawl ? underside + 120f : underside + thickness * Rand(0.12f, 0.45f);
                Vector3 centre = new Vector3(at.x, level_, at.y);
                s.At[0] = new Vector3(at.x, underside, at.y);
                for (int i = 1; i < Lamps; i++)
                    s.At[i] = crawl ? f.At(f.Shape.Trunk[(f.Shape.Trunk.Length - 1) * (i - 1) / (Lamps - 2)])
                                    : Inside(centre, thickness);
                s.Mid = centre;
                s.Low = new Vector3(at.x, underside, at.y);
                if (crawl) Crawls++; else Clouds++;
            }
            Least = Mathf.Min(Least, CloudOver(new Vector2(f.Top.x, f.Top.z)));
            f.Age = 0f;
            s.Flash = f;
            s.Kind = kind;
            s.Live = true;
            thunder.Add(new Thunder { At = s.Low, To = kind == Kind.Ground ? f.Top : s.Mid, Age = -f.Strokes[0], Loud = kind == Kind.Ground ? 1f : kind == Kind.Crawl ? 0.8f : 0.6f });
        }

        // A place in the same cloud, for one of a flash's lights.
        private Vector3 Inside(Vector3 centre, float thickness)
        {
            float wide = 1500f;
            for (int i = 0; i < 6; i++, wide *= 0.7f)
            {
                Vector3 p = centre + new Vector3(Rand(-wide, wide), Rand(-0.1f, 0.15f) * thickness, Rand(-wide, wide));
                if (CloudOver(new Vector2(p.x, p.z)) >= Enough) return p;
            }
            return centre;
        }

        private Bolts.Shape Pick(bool crawls)
        {
            int n = 0;
            foreach (Bolts.Shape b in bolts.Shapes) if (b.Crawls == crawls) n++;
            int k = random.Next(n);
            foreach (Bolts.Shape b in bolts.Shapes) if (b.Crawls == crawls && k-- == 0) return b;
            return bolts.Shapes[0];
        }

        private Strike Make(Transform parent)
        {
            Host(parent);
            var s = new Strike();
            for (int i = 0; i < Lamps; i++)
            {
                var g = new GameObject("CanopyRain flash") { hideFlags = HideFlags.HideAndDontSave };
                g.transform.SetParent(host.transform, false);
                Light l = s.Lights[i] = g.AddComponent<Light>();
                l.type = LightType.Point;
                l.range = 20000f;                  // as the game's
                l.shadows = LightShadows.None;
                l.enabled = false;
                if (i == 0) continue;
                l.intensity = 1f;                  // for the cloud alone, which takes its lights by this mark on them
                s.InCloud[i] = g.AddComponent<VolumetricCloudLocalLight>();
                s.InCloud[i].cloudInfluence = 1f;
            }
            return s;
        }

        private void Host(Transform parent)
        {
            if (host != null) return;
            host = new GameObject("CanopyRain lightning") { hideFlags = HideFlags.HideAndDontSave };
            host.transform.SetParent(parent, false);
        }

        private static void End(Strike s)
        {
            s.Live = false;
            foreach (Light l in s.Lights) if (l != null) l.enabled = false;
        }

        // Each roll of thunder waits until its sound, spreading at 340 m/s, gets to the camera, wherever that has gone meanwhile.
        private void Hear(float dt, Vector3 eye, Vector3 origin, Transform parent)
        {
            for (int i = thunder.Count - 1; i >= 0 && dt > 0f; i--)
            {
                Thunder t = thunder[i];
                t.Age += dt;
                Vector3 a = origin + t.At, ab = t.To - t.At;
                float k = Mathf.Clamp01(Vector3.Dot(eye - a, ab) / Mathf.Max(ab.sqrMagnitude, 1f));
                Vector3 nearest = a + ab * k;
                float far = (nearest - eye).magnitude;
                if (t.Age * Sound < far) { thunder[i] = t; if (t.Age > 60f) thunder.RemoveAt(i); continue; }
                thunder.RemoveAt(i);
                if (far > 16000f || Plugin.ThunderVolume.Value <= 0f) continue;       // farther than thunder carries
                Play(nearest, far, t.Loud, parent);
            }
            // The game pauses by stopping time.
            bool still = Time.timeScale <= 0f;
            if (still == heard) return;
            heard = still;
            foreach (AudioSource[] all in new[] { voices, echoes })
                foreach (AudioSource v in all) if (v != null) { if (still) v.Pause(); else v.UnPause(); }
        }

        // The air takes the highs the farther it comes, and so do a closed canopy and a roof, while it sounds.
        private void Muffle(float open)
        {
            float shut = Mathf.Lerp(1f, 0.16f, muffled) * Mathf.Lerp(0.2f, 1f, open), kept = Mathf.Lerp(1f, 0.8f, muffled) * Mathf.Lerp(0.6f, 1f, open);
            for (int i = 0; i < voices.Length; i++)
            {
                if (voices[i] == null || !voices[i].isPlaying && !echoes[i].isPlaying) continue;
                air[i].cutoffFrequency = Mathf.Clamp(Mathf.Min(highs[i], 16000f * shut), 500f, 22000f);
                echoAir[i].cutoffFrequency = Mathf.Min(air[i].cutoffFrequency, 700f);
                voices[i].volume = loudness[i] * kept;
                echoes[i].volume = loudness[i] * kept * 0.35f;
            }
        }

        private AudioSource Voice(string name, out AudioLowPassFilter filter)
        {
            var g = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            g.transform.SetParent(host.transform, false);
            AudioSource v = g.AddComponent<AudioSource>();
            filter = g.AddComponent<AudioLowPassFilter>();
            v.playOnAwake = false;
            v.loop = false;
            v.dopplerLevel = 0f;
            v.priority = 40;
            v.rolloffMode = AudioRolloffMode.Linear;     // how loud is worked out here, not by Unity
            v.minDistance = 90000f;
            v.maxDistance = 100000f;
            v.bypassListenerEffects = true;              // as the game does with far explosions: muffled by filters of its own
            return v;
        }

        private void Play(Vector3 from, float far, float loud, Transform parent)
        {
            Host(parent);
            if (far < 2500f) Shake?.Invoke(Mathf.Clamp01(0.5f * loud * (500f / Mathf.Max(far, 500f)) * (500f / Mathf.Max(far, 500f))));
            float bin = 0f;
            foreach (var s in Sounds) if (far >= s.from) bin = Mathf.Max(bin, s.from);
            int n = 0;
            foreach (var s in Sounds) if (s.from == bin) n++;
            int pick = random.Next(n);
            foreach (var s in Sounds)
            {
                if (s.from != bin || pick-- != 0) continue;
                int slot = -1;
                for (int i = 0; i < voices.Length; i++) if (voices[i] == null || !voices[i].isPlaying) { slot = i; break; }
                if (slot < 0)
                {
                    // All busy: the one that has nearly died away gives its place, if this one is louder.
                    float least = Wants(far, loud);
                    for (int i = 0; i < voices.Length; i++) { float still = voices[i].volume * Mathf.Exp(-voices[i].time / 2.5f); if (still < least) { least = still; slot = i; } }
                    if (slot < 0) return;
                    voices[slot].Stop();
                    echoes[slot].Stop();
                }
                if (voices[slot] == null)
                {
                    voices[slot] = Voice("CanopyRain thunder", out air[slot]);
                    echoes[slot] = Voice("CanopyRain thunder echo", out echoAir[slot]);
                }
                AudioSource v = voices[slot], back = echoes[slot];
                loudness[slot] = Loudness(far, loud);
                highs[slot] = Mathf.Clamp(22000f / Mathf.Max(far / Sound, 1f), 1200f, 22000f);      // the game's own rule, a little brighter
                v.clip = back.clip = Clip(s.name, s.rate);
                v.outputAudioMixerGroup = back.outputAudioMixerGroup = SoundManager.i != null ? SoundManager.i.HeavyEffectsMixer : null;      // where its booms go
                // All of it from there, so that it stays put when the head turns; close by it fills more of the sky.
                v.spatialBlend = 1f;
                v.spread = Mathf.Lerp(75f, 20f, Mathf.InverseLerp(500f, 4000f, far));
                back.spatialBlend = 0f;
                v.transform.position = from;
                v.pitch = back.pitch = Rand(0.92f, 1.06f);
                back.PlayDelayed(Mathf.Lerp(0.35f, 0.9f, Mathf.InverseLerp(500f, 8000f, far)));
                v.Play();
                Rolls++;
                return;
            }
        }

        // As loud as it goes right overhead, a rumble in the distance. Never more than full, and those still sounding count
        // towards that, so that a burst of near strikes does not add up to something that hurts.
        private float Loudness(float far, float loud)
        {
            float want = Wants(far, loud);
            float sounding = 0f;
            foreach (AudioSource v in voices) if (v != null && v.isPlaying) sounding += v.volume * Mathf.Exp(-v.time / 2.5f);
            return Mathf.Min(want, Mathf.Max(1f - sounding, 0.25f * want));
        }

        private static float Wants(float far, float loud) => Mathf.Clamp01(Mathf.Pow(600f / Mathf.Max(far, 600f), 0.7f) * loud * Mathf.InverseLerp(16000f, 11000f, far) * Plugin.ThunderVolume.Value);

        private AudioClip Clip(string name, int rate)
        {
            if (clips.TryGetValue(name, out AudioClip c) && c != null) return c;
            // Read off to the side as the storm begins; by the time the first thunder gets here it is long done.
            float[] data = unpacked.TryGetValue(name, out Task<float[]> t) ? t.Result : Read(name);
            unpacked.Remove(name);
            c = AudioClip.Create("CanopyRain thunder " + name, data.Length / 2, 2, rate, false);
            c.hideFlags = HideFlags.HideAndDontSave;
            c.SetData(data, 0);
            return clips[name] = c;
        }

        private static float[] Read(string name)
        {
            using Stream s = typeof(LightningStorm).Assembly.GetManifestResourceStream("CanopyRain.thunder_" + name + ".pcm");
            using var all = new MemoryStream();
            s.CopyTo(all);
            byte[] raw = all.ToArray();
            var data = new float[raw.Length / 2];
            for (int i = 0; i < data.Length; i++) data[i] = (short)(raw[2 * i] | raw[2 * i + 1] << 8) / 32768f;
            return data;
        }

        internal void Draw(CommandBuffer cmd, in Frame f, Material material)
        {
            LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
            if (level == null) return;
            Vector3 eye = f.Camera.transform.position, origin = Datum.originPosition;
            float underside = Underside(level);
            foreach (Strike s in strikes)
            {
                if (s == null || !s.Live || !s.Flash.Channel) continue;
                bolts.Draw(cmd, material, s.Flash, origin, eye, Mathf.Max(Time.deltaTime, 1f / 240f), f.Color, f.Descriptor.width, f.Descriptor.height, new Bolts.Air
                {
                    Bright = 35f * Plugin.FlashBrightness.Value, Light = 4e6f * Plugin.FlashBrightness.Value, Scatter = 1.6e-5f, Lost = 8e-5f, CloudBase = origin.y + underside,
                    Shows = eye.y - origin.y > underside + 100f ? 0.05f : 1f, Clouds = level.useVolumetricClouds, Tint = new Color(0.62f, 0.66f, 1f)
                });
            }
        }

        public void Dispose()
        {
            bolts.Dispose();
            if (host != null) UnityEngine.Object.Destroy(host);
            foreach (AudioClip c in clips.Values) if (c != null) UnityEngine.Object.Destroy(c);
            if (Now == this) Now = null;
        }
    }

    // After the clouds and before the wet ground, which so mirrors it.
    internal sealed class LightningPass : GraphPass
    {
        internal LightningStorm Storm;
        internal Material Material;

        internal LightningPass() : base("Lightning", RenderPassEvent.BeforeRenderingTransparents + 1, readsDepthTexture: true, readsGlobals: true) { }

        protected override void Draw(CommandBuffer cmd, in Frame f)
        {
            if (Storm == null || Material == null || !Storm.Any) return;
            WorldView.Set(cmd, f.Camera);
            WorldView.Size(cmd, f.Descriptor.width, f.Descriptor.height);
            Storm.Draw(cmd, f, Material);
        }
    }
}
