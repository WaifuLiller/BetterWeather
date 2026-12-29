namespace CanopyRain
{
    // How it all looks, settled by eye over many flights. These were options once.
    internal static class Tuned
    {
        internal const float OvercastRain = 0.35f, ThunderstormRain = 0.54f;     // how hard it rains in the game's own weathers, 0 to 1
        internal const float MistTime = 30f;             // the glass mists over, in a thunderstorm (s)
        internal const float SpeedClearing = 0.95f;      // how clean the airflow blows the glass at speed
        internal const float DropScale = 2.5f, SlowDropScale = 5f;       // times their real size; close by in slow motion
        internal const float DropBlur = 6f;              // how long drops smear (ms)
        internal const float RainLean = 12f;             // how far the rain may lean towards you (degrees)
        internal const float SpeedStreaks = 0.25f;       // what is left of the rain rushing past at speed
        internal const float Runoff = 0.15f;             // water off the edges of roofs
        internal const float StormFog = 0.33f;           // how much of the game's own haze stays where it rains
        internal const float FlakeScale = 3f, SlowFlakeScale = 6.5f, GlassFlakeScale = 3f, SnowBrightness = 0.55f;
        internal const float MeltTime = 6f;              // a middling flake on the glass (s)
        internal const float IceTime = 120f, CloudIceTime = 20f;         // the glass ices up, in snow and in the thickest cloud (s)
        internal const float StormSize = 9000f, StormSpeed = 30f;        // a large storm, from its middle (m); how fast they travel (m/s)
    }
}
