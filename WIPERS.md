# Wipers: what the rain and an aircraft mod agree on

Neither mod references the other. All of it works by names, so it survives hot reloads and either mod being absent.

**The aircraft gives the rain its blades.** Anywhere below the aircraft, one Transform per blade whose name starts with
`CanopyRain wiper` (say `CanopyRain wiper L`), moving rigidly with the rubber, with two children named `inner` and `outer`:
the two ends of the rubber's edge where it touches the glass (within about 5 mm). Nothing else is needed: the rain follows
where they are each frame. A blade that stands still wipes nothing. A blade whose object is switched off does not count.

**The rain tells the aircraft how wet it is.** Global shader float `_CanopyRainOnGlass` (`Shader.GetGlobalFloat`):
0 dry, about 0.5 a thunderstorm, 1 the most; the rain landing on the pilot's glass now, melting snow included. 0 with no rain, under a roof, or without the rain mod.
