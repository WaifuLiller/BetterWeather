using UnityEngine;

namespace CanopyRain
{
    // The ice on the canopy over time: it creeps in from the edges while the aircraft stands in falling snow, and the
    // airflow of the takeoff roll takes it off again. How it looks is the glass shader's business.
    // What is left to see is Amount * (1 - Clearing), so growing and melting are both worked out on that: ice that starts
    // growing again half melted first wins back what it lost (Clearing runs back to 0), then goes on from there.
    internal sealed class GlassFrost
    {
        private const float Settle = 1f / 12f;      // the part of the growing time in which nothing shows yet: 10 s of 120
        private const float Linger = 60f;           // seconds to melt off under a roof, or when the snow has stopped
        private const float Blow = 0.2f;            // the share the airflow takes off in a second, at 60 m/s and over
        private const float Aloft = 0.12f;          // the least it loses in a second once flying: gone in about 8 s

        internal float Amount { get; private set; }     // 0..1, how far the crystals have grown in from the edges
        internal float Clearing { get; private set; }   // 0..1, how far that has melted off; at 1 nothing is left
        private float settled;                          // 0..1, how long it has stood in the snow before any ice shows

        internal void Clear() => Amount = Clearing = settled = 0f;

        // airspeed counts the wind, groundSpeed does not: only a moving aircraft is blown clear, however hard the wind blows.
        internal void Step(float dt, float snowing, float open, float airspeed, float groundSpeed, bool onGround, float growTime)
        {
            if (!(dt > 0f)) return;
            float falls = snowing * open;
            float taxiing = Mathf.InverseLerp(6f, 12f, groundSpeed);        // slows the growing; from 12 m/s it melts instead
            if (onGround && falls > 0.05f && taxiing < 1f) Grow(dt * Mathf.Clamp(falls, 0.3f, 1.5f) * (1f - taxiing), growTime);
            else
            {
                float moving = onGround ? Mathf.InverseLerp(12f, 20f, groundSpeed) : 1f;
                float melt = Blow * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(12f, 60f, airspeed)) * moving;
                if (!onGround) melt = Mathf.Max(melt, Aloft);
                else if (falls <= 0.05f) melt = Mathf.Max(melt, 1f / Linger);
                Melt(dt, melt);
            }
        }

        private void Grow(float dt, float growTime)
        {
            growTime = Mathf.Max(growTime, 0.1f);
            // Nothing shows at first; what is left of a long frame after that already grows.
            float wait = (1f - settled) * growTime * Settle;
            if (dt < wait) { settled += dt / (growTime * Settle); return; }
            settled = 1f;
            dt -= wait;
            // Quick at the edges, slower towards the middle: this reaches 1 just as the growing time is up.
            float ice = Amount * (1f - Clearing);
            ice += (1.5f - ice) * (1f - Mathf.Exp(-dt * 1.0986f / (growTime * (1f - Settle))));
            if (ice >= Amount) { Amount = Mathf.Min(ice, 1f); Clearing = 0f; }
            else Clearing = 1f - ice / Amount;
        }

        private void Melt(float dt, float melt)
        {
            settled = Mathf.Max(settled - dt * 0.1f, 0f);
            Clearing += dt * melt;
            if (Amount <= 0f || Clearing >= 1f) Amount = Clearing = 0f;     // none left to see: the next ice starts afresh
        }
    }
}
