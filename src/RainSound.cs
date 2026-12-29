using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Audio;

namespace CanopyRain
{
    // Plays the rain: four loops cut from recordings by Reference/rain_loops.py, as loud as RainMix says. Those on the canopy go to the
    // game's cockpit sounds; the rain outside goes to its effects, which it muffles through a closed canopy itself.
    internal sealed class RainSound : IDisposable
    {
        private const int Rate = 32000;
        private static readonly string[] Names = { "light", "heavy", "rush", "ground", "roof" };
        // The loops are equally loud; this sets them against the game's engines and wind.
        private static readonly float[] Level = { 0.55f, 0.8f, 0.9f, 0.6f, 0.7f };
        private readonly AudioSource[] sources = new AudioSource[5];
        private readonly AudioClip[] clips = new AudioClip[5];
        private readonly Raise[] raise = new Raise[5];
        private Task<float[]>[] reading;
        private AudioLowPassFilter roof;
        private GameObject host;

        internal string Heard => host == null ? "off" : $"light {sources[0].volume:0.00} heavy {sources[1].volume:0.00} rush {sources[2].volume:0.00} ground {sources[3].volume:0.00} roof {sources[4].volume:0.00}";

        internal void Play(Transform parent, in RainMix mix, float volume, float over, CameraStateManager cameras, Vector3 eye = default, Vector3 toRoof = default)
        {
            if (host == null)
            {
                if (mix.Light + mix.Heavy + mix.Rush + mix.Ground + mix.Roof <= 0f) return;
                // Read off to the side; it starts a moment later, and the picture does not wait for it.
                if (reading == null) { reading = Array.ConvertAll(Names, name => Task.Run(() => Read(name))); return; }
                foreach (Task<float[]> t in reading) if (!t.IsCompleted) return;
                Make(parent);
                reading = null;
            }
            AudioMixerGroup effects = SoundManager.i != null ? SoundManager.i.EffectsMixer : null;
            AudioMixerGroup inside = cameras != null && cameras.cockpitRattle != null ? cameras.cockpitRattle.outputAudioMixerGroup : null;
            float ease = 1f - Mathf.Exp(-Time.unscaledDeltaTime * (Time.timeScale > 0f ? 4f : 15f));
            // Rain comes in gusts: it swells and eases over some seconds, the ground's more than the canopy's.
            float gust = Mathf.PerlinNoise(Time.time * 0.21f, 3.7f) * 0.7f + Mathf.PerlinNoise(Time.time * 0.63f, 9.1f) * 0.3f - 0.5f;
            for (int i = 0; i < sources.Length; i++)
            {
                AudioSource s = sources[i];
                float to = (i == 0 ? mix.Light : i == 1 ? mix.Heavy : i == 2 ? mix.Rush : i == 3 ? mix.Ground : mix.Roof) * Level[i] * volume * (1f + gust * (i == 3 ? 0.9f : 0.35f));
                s.volume = Mathf.Lerp(s.volume, Mathf.Clamp01(to), ease);
                raise[i].Gain = over;
                AudioMixerGroup group = i >= 3 || inside == null ? effects : inside;
                if (s.outputAudioMixerGroup != group) s.outputAudioMixerGroup = group;
                if (s.volume > 0.002f) { if (!s.isPlaying) s.Play(); }
                else if (to <= 0f && s.isPlaying) s.Pause();
            }
            // From the roof itself: overhead inside, from its side when standing at the door.
            if (toRoof != Vector3.zero) sources[4].transform.position = eye + Vector3.Lerp(sources[4].transform.position - eye, toRoof, ease);
            if (mix.Cutoff > 0f) roof.cutoffFrequency = Mathf.Lerp(roof.cutoffFrequency, mix.Cutoff, ease);
        }

        private void Make(Transform parent)
        {
            host = new GameObject("CanopyRain sound") { hideFlags = HideFlags.HideAndDontSave };
            host.transform.SetParent(parent, false);
            for (int i = 0; i < sources.Length; i++)
            {
                var g = new GameObject(Names[i]) { hideFlags = HideFlags.HideAndDontSave };
                g.transform.SetParent(host.transform, false);
                clips[i] = Clip(Names[i], reading[i].Result);
                AudioSource s = sources[i] = g.AddComponent<AudioSource>();
                s.playOnAwake = false;
                s.clip = clips[i];
                s.loop = true;
                s.volume = 0f;
                s.spatialBlend = 0f;                 // all round
                s.dopplerLevel = 0f;
                s.priority = 60;
                s.time = UnityEngine.Random.value * clips[i].length * 0.99f;
                if (i == 4)
                {
                    s.spatialBlend = 1f;
                    s.spread = 110f;                 // a whole roof, not a point
                    s.rolloffMode = AudioRolloffMode.Linear;
                    s.minDistance = 90000f;          // RainMix says how loud
                    s.maxDistance = 100000f;
                }
                raise[i] = g.AddComponent<Raise>();
                if (i == 3) roof = g.AddComponent<AudioLowPassFilter>();
            }
        }

        private static float[] Read(string name)
        {
            using Stream s = typeof(RainSound).Assembly.GetManifestResourceStream("CanopyRain.rain_" + name + ".pcm");
            var raw = new byte[s.Length];
            for (int at = 0, n; at < raw.Length && (n = s.Read(raw, at, raw.Length - at)) > 0; at += n) { }
            var data = new float[raw.Length / 2];
            for (int i = 0; i < data.Length; i++) data[i] = (short)(raw[2 * i] | raw[2 * i + 1] << 8) / 32768f;
            return data;
        }

        private static AudioClip Clip(string name, float[] data)
        {
            AudioClip clip = AudioClip.Create("CanopyRain " + name, data.Length / 2, 2, Rate, false);
            clip.hideFlags = HideFlags.HideAndDontSave;
            clip.SetData(data, 0);
            return clip;
        }

        internal void Silence()
        {
            if (host == null) return;
            foreach (AudioSource s in sources) { s.volume = 0f; s.Pause(); }
        }

        public void Dispose()
        {
            if (host != null) UnityEngine.Object.Destroy(host);
            foreach (AudioClip c in clips) if (c != null) UnityEngine.Object.Destroy(c);
            host = null;
            reading = null;
        }

        // A source goes no louder than its file: this takes it past that. The loops lie 20 dB under full, so there is room. On the sound thread.
        private sealed class Raise : MonoBehaviour
        {
            internal volatile float Gain = 1f;
            private float now = 1f;

            private void OnAudioFilterRead(float[] data, int channels)
            {
                float to = Gain, step = (to - now) * channels / data.Length;
                if (now == 1f && to == 1f) return;
                for (int i = 0; i < data.Length; i += channels)
                {
                    now += step;
                    for (int c = 0; c < channels; c++) data[i + c] *= now;
                }
                now = to;
            }
        }
    }
}
