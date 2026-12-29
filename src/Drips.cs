using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace CanopyRain
{
    // The drops that hang from aircraft and fall off them (BodyRunoff), for the graphics card. A drop that lets go is written
    // down once, with where, when and how it left and the air it falls through; from that the shader works out by itself where
    // it is at any later time (pass "Drips"). So it costs nothing while it falls, and nothing about it can jump. What hangs is
    // sent anew each frame, only close to the camera (pass "Hanging").
    internal sealed class Drips : IDisposable
    {
        internal const int Max = 6144, MaxHanging = 512, Each = 12;      // drops to one entry: a stretch of string is so many
        // Reference/DRIP_LOOK.md: how long a thread hangs before it breaks up (m for each ml/s), at least and at most.
        private const float ThreadEach = 0.025f, ThreadLeast = 0.025f, ThreadMost = 0.085f;
        // What stays behind springs back and bobs: how much at first, how fast it calms (1/s), how fast it bobs (radians a second).
        private const float Bobs = 0.4f, Calms = 25f, Beats = 420f, Springs = 700f;
        private const float FallsTo = 13f;                               // metres from the camera falling drops are made to (the shader fades them out before)
        internal const float HangsTo = 7f;                               // metres from the camera a hanging drop is shown to
        private const float G = 9.81f;
        private const float Longest = 3.5f;                              // seconds a drop is followed
        private const float BreaksAt = 0.0040f;                          // radius that holds together at 15 m/s, in the wake behind an edge (m; a guess)

        private readonly Vector4[] let = new Vector4[Max * 4], hang = new Vector4[MaxHanging * 3];
        private ComputeBuffer falling, hanging;
        private int head, tail, sent, hangs;                             // entries from tail to head, wrapped into the array
        private double clock;
        private Vector3 origin, eye, ahead;

        internal float Clock => (float)clock;
        internal int Falling => head - tail;
        internal int Hanging => hangs;
        internal bool Seen => head > tail || hangs > 0;
        internal int Born { get; private set; }

        // The air a drop leaves into: the wind and what a rotor pushes down there (local; m/s).
        internal static Vector3 Air(Vector3 p, Vector3 wind) => RotorWash.Count == 0 ? wind : wind + RotorWash.At(p);

        private static uint seed = 2463534242u;
        internal static float Any()
        {
            seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5;
            return (seed >> 8) * (1f / 16777216f);
        }

        // Before the aircraft are stepped.
        internal void Begin(float dt, Vector3 eye, Vector3 ahead)
        {
            this.ahead = ahead;
            this.eye = eye;
            hangs = 0;
            clock += dt;
            Vector3 home = Datum.originPosition;
            float back = clock > 512.0 ? 512f : 0f;
            if (home != origin || back > 0f)                             // the world's origin has moved, or the clock is set back to keep it exact
            {
                Vector4 by = home - origin;
                by.w = -back;
                for (int i = tail; i < head; i++) let[i % Max * 4] += by;
                sent = tail;
                origin = home;
                clock -= back;
            }
            while (tail < head && Clock > let[tail % Max * 4].w + let[tail % Max * 4 + 3].x + let[tail % Max * 4 + 3].z + 0.4f) tail++;
            if (tail == head) head = tail = sent = head % Max;
            if (sent < tail) sent = tail;
        }

        // One lets go. at: where it was as it left, past seconds ago; moves: how fast that place moves; ml: how much; runs: a stretch
        // of string, at flow ml a second; fall: metres to what is below; speed: of the air past the place.
        internal void Let(Vector3 at, Vector3 moves, Vector3 air, float past, float ml, bool runs, float flow, float fall, float weight, float speed)
        {
            if (weight <= 0.004f) return;
            float dx = at.x - eye.x, dz = at.z - eye.z, dy = Mathf.Max(Mathf.Max(at.y - fall - eye.y, eye.y - at.y), 0f);      // to its way down
            if (dx * dx + dy * dy + dz * dz > FallsTo * FallsTo) return;
            if (head - tail >= Max) { tail++; if (sent < tail) sent = tail; }
            float radius = Radius(runs ? 0.045f : ml), whole = radius;
            if (speed > 12f) radius = Mathf.Min(radius, BreaksAt * (15f / speed) * (15f / speed));      // moving air breaks drops up
            int many = runs || radius < whole * 0.8f ? Each : 1;
            float span = runs ? ml / Mathf.Max(flow, 0.1f) : many > 1 ? 0.03f : 0f;
            float drop = runs ? Thread(flow) : 0.009f;
            Vector3 from = at + Vector3.down * drop, v = moves + Vector3.down * (runs ? 0.9f : 0.15f);
            // Drag that grows with the speed itself: exact for how it falls in the end, close before.
            float ends = Mathf.Max(9.65f - 10.3f * Mathf.Exp(-1200f * radius), 1f);           // what this size falls at in the end (m/s)
            float rush = (v - air).magnitude, tau = ends / G * Mathf.Min(1f, ends / Mathf.Max(rush, 0.1f));
            float life = Lands(Mathf.Max(fall - drop, 0.01f), v.y, air.y, tau);
            int n = head++ % Max * 4;
            let[n] = new Vector4(from.x, from.y, from.z, Clock - past);
            let[n + 1] = new Vector4(v.x, v.y, v.z, radius);
            let[n + 2] = new Vector4(air.x, air.y, air.z, tau);
            let[n + 3] = new Vector4(life, many + (life < Longest ? 0.5f : 0f), span, weight);
            Born++;
        }

        internal static float Radius(float ml) => 0.0062035f * Mathf.Pow(ml, 1f / 3f);

        // Seconds until it is so far down.
        internal static float Lands(float fall, float vy, float air, float tau)
        {
            float ends = air - G * tau, more = tau * (vy - ends), t = Mathf.Sqrt(2f * fall / G);
            for (int i = 0; i < 3; i++)
            {
                float e = Mathf.Exp(-t / tau), y = ends * t + more * (1f - e), v = ends + (vy - ends) * e;
                t = Mathf.Clamp(t - (y + fall) / Mathf.Min(v, -0.3f), 0.001f, Longest);
            }
            return t;
        }

        // How long the unbroken thread is under a place that runs (m).
        private static float Thread(float flow) => Mathf.Clamp(flow * ThreadEach, ThreadLeast, ThreadMost);

        // Whether one that hangs there can be seen at all: near enough, and not well outside the picture (70 degrees off its middle).
        internal bool Sees(in Vector3 at)
        {
            float x = at.x - eye.x, y = at.y - eye.y, z = at.z - eye.z, away = x * x + y * y + z * z;
            if (away > HangsTo * HangsTo) return false;
            float before = x * ahead.x + y * ahead.y + z * ahead.z + 0.3f;
            return before > 0f && before * before > 0.117f * away;
        }

        // One hangs there now. way: down, or as the air leans it; ml of goes; belly: under a round body, not from an edge; flow: ml/s when it runs as a string; left: seconds since the last one; neck: 0 to 1 while it stretches to go.
        internal void Hang(Vector3 at, Vector3 way, float ml, float goes, float flow, float left, float own, float weight, bool belly, float neck)
        {
            if (hangs >= MaxHanging || ml < 0.003f) return;
            float x = at.x - eye.x, y = at.y - eye.y, z = at.z - eye.z, away = x * x + y * y + z * z;
            // After a drop has gone the rest springs back and trembles.
            float shake = left < 0.25f && flow <= 0f ? Bobs * Mathf.Exp(-left * Calms) * Mathf.Cos(left * Beats) + 1.5f * Mathf.Exp(-left * Springs) : 0f;
            if (neck > 0f) shake = 4f + Mathf.Min(neck, 1f);
            float fade = Mathf.Min(weight, 1f) * (1f - Mathf.InverseLerp(HangsTo * 0.6f, HangsTo, Mathf.Sqrt(away)));
            int n = hangs++ * 3;
            ref Vector4 h = ref hang[n];
            h.x = at.x; h.y = at.y; h.z = at.z; h.w = Mathf.Pow(goes / (belly ? 0.109f : 0.073f), 1f / 3f);       // against the drops the shader knows the outlines of
            h = ref hang[n + 1];
            h.x = way.x; h.y = way.y; h.z = way.z; h.w = flow > 0f ? Thread(flow) : 0f;
            h = ref hang[n + 2];
            h.x = Mathf.Min(ml / goes, 0.999f) + (belly ? 1f : 0f); h.y = shake; h.z = own; h.w = fade;
        }

        // After them.
        internal void Send()
        {
            if (sent < head)
            {
                if (falling == null) falling = new ComputeBuffer(Max * 4, 16);
                int from = sent % Max, n = head - sent, first = Mathf.Min(n, Max - from);
                falling.SetData(let, from * 4, from * 4, first * 4);
                if (n > first) falling.SetData(let, 0, 0, (n - first) * 4);
                sent = head;
            }
            if (hangs == 0) return;
            if (hanging == null) hanging = new ComputeBuffer(MaxHanging * 3, 16);
            hanging.SetData(hang, 0, 0, hangs * 3);
        }

        private static readonly int LetId = Shader.PropertyToID("_RainLet"), HangId = Shader.PropertyToID("_RainHang"), FromId = Shader.PropertyToID("_RainLetFrom"), SeenId = Shader.PropertyToID("_RainLetSeen");
        private int fallPass = -1, hangPass = -1;

        // camera: its motion (m/s); shutter: seconds a picture is open; size: times their size the falling drops are drawn.
        internal void Draw(CommandBuffer cmd, Material material, Vector3 camera, float shutter, float size)
        {
            if (fallPass < 0) { fallPass = material.FindPass("Drips"); hangPass = material.FindPass("Hanging"); }
            cmd.SetGlobalVector(FromId, new Vector4(tail % Max, Clock, Max, size));
            cmd.SetGlobalVector(SeenId, new Vector4(camera.x, camera.y, camera.z, shutter));
            if (hangs > 0 && hanging != null)
            {
                material.SetBuffer(HangId, hanging);
                cmd.DrawProcedural(Matrix4x4.identity, material, hangPass, MeshTopology.Triangles, hangs * 6);
            }
            if (head > tail && falling != null)
            {
                material.SetBuffer(LetId, falling);
                cmd.DrawProcedural(Matrix4x4.identity, material, fallPass, MeshTopology.Triangles, (Each + 1) * 6, head - tail);
            }
        }

        internal void Clear() { tail = sent = head; hangs = 0; }

        public void Dispose()
        {
            falling?.Release(); hanging?.Release();
            falling = hanging = null;
        }
    }
}
