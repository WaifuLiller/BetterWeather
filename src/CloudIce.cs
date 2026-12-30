using UnityEngine;

namespace CanopyRain
{
    // Ice from flying in cloud or in freezing rain: its droplets are still water well below zero and freeze where they strike the glass, so it comes on the
    // parts that face forward and along the frames. It wants cold cloud and a moderate speed: the faster one flies, the warmer the air
    // piling up on the glass. Out of the cloud it wears off slowly in the cold and melts quickly in the warm.
    // Amount and Clearing work as those of GlassFrost do.
    internal sealed class CloudIce
    {
        private const float Lapse = 0.0065f;        // degrees lost per metre of height
        private const float Heating = 0.25f / 2010f; // degrees gained per (m/s)^2. In truth nearly four times that, with which a jet would hardly ever see ice

        internal float Amount { get; private set; }     // 0..1, how far it has grown
        internal float Clearing { get; private set; }   // 0..1, how far that has melted off
        internal float Glassy { get; private set; }     // 0: white rime, 1: clear ice, as near freezing
        internal float Skin { get; private set; }       // how warm the glass is (degrees)

        internal void Clear() => Amount = Clearing = 0f;

        // How warm the air is up there: a standard day, or one on which it snows down to the sea.
        // Rain brings cold air down with it: up to 6 degrees colder in the heaviest.
        internal static float Air(float altitude, bool snows, float rain = 0f) => (snows ? -2f : 15f - 6f * rain) - Lapse * Mathf.Clamp(altitude, 0f, 11000f);

        // How much of the cloud's water is still liquid.
        private static float Liquid(float air) => Mathf.Lerp(0.12f, 1f, Mathf.InverseLerp(-38f, -14f, air));

        // cloud: 0..1, how thick it is here. rain: 0..1, falling on the glass: below freezing its drops spread and freeze as clear ice, standing still too.
        internal void Step(float dt, float cloud, float air, float airspeed, bool onGround, float growTime, float rain = 0f)
        {
            if (!(dt > 0f)) return;
            Skin = air + airspeed * airspeed * Heating;
            float freezes = Mathf.InverseLerp(0f, -3f, Skin), falls = onGround ? 0f : cloud * Liquid(air) * freezes * Mathf.Clamp(airspeed / 150f, 0f, 1.3f);
            float drops = rain * freezes * Mathf.Clamp(0.35f + airspeed / 150f, 0f, 1.3f), all = falls + drops, grows = Mathf.Min(all, 1.3f);
            if (all > 0.02f)
            {
                float left = Amount * (1f - Clearing), aim = Mathf.Lerp(Mathf.InverseLerp(-13f, -4f, Skin), 1f, drops / all);
                Glassy = left < 0.02f ? aim : Mathf.MoveTowards(Glassy, aim, dt * 0.03f);       // new ice on the old changes how it looks but slowly
                left = Mathf.Min(left + dt * grows / Mathf.Max(growTime, 0.1f), 1f);
                if (left >= Amount) { Amount = left; Clearing = 0f; }
                else Clearing = 1f - left / Amount;
            }
            else
            {
                Clearing += dt * (Skin > 0f ? Mathf.Lerp(1f / 40f, 1f / 6f, Skin / 12f) : 1f / 45f);
                if (Amount <= 0f || Clearing >= 1f) Clear();        // none left to see
            }
        }
    }
}
