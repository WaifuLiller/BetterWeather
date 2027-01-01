# Better Weather

A BepInEx 5 plugin for *Nuclear Option*: storms that build, travel and rain themselves out, and rain you can see and hear on
your aircraft.

- **Changing weather**: storms form alone, in clusters or as fronts, with open sky between them. The sky, reflections, far fog and
  cloud shadows follow the weather where you are. How stormy it gets goes by the weather set for the mission. Single player only.
- **Rain on the glass**: drops land, cling, join, run down the canopy when parked and stream back in the airflow. Each one bends
  the view behind it. Seen from the cockpit and from outside.
- **Wipers**: aircraft that have them, such as the [MH-60L Black Hawk](https://github.com/WaifuLiller/MH-60L-BlackHawk), wipe
  the rain off the glass.
- **Dry under a roof**: a hangar keeps the rain off, and water runs off the edges of buildings.
- **Falling rain**: 3D drops, rain shafts under the storms, and water dripping off aircraft. Helicopter rotors blow the rain aside.
- **Lightning and thunder**: branching bolts, flashes inside the clouds, and thunder that takes its time to reach you.
- **Sound**: rain on the canopy, on the ground and on hangar roofs, cut from real recordings.
- **Snow and ice**: snow instead of rain if you like, and ice on the glass in cold cloud and freezing rain.

The mod's lightning is for looks and sound only: it hits nothing. In multiplayer the mission's own weather stays, and the rain
follows that.

## Install

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) for Nuclear Option and run the game once.
2. Put `BetterWeather.dll` in `BepInEx\plugins`.
3. Settings are in `BepInEx\config\local.betterweather.cfg` (created on the first launch).

Made on game version 0.35.4. A game update may break parts of it; the log (`BepInEx\LogOutput.log`) then says which.

## Settings

| Setting | Default | |
|---|---|---|
| `[Weather] Automatic` | true | changing weather in every single player mission; off: the mission's own weather |
| `[Weather] Change speed` | 1 | how fast the weather changes; 2 is twice as fast |
| `[Rain] Mode` | Weather | `Weather`, `Always` or `Off` |
| `[Rain] Intensity` | 1 | how hard it rains |
| `[Rain] Mist` | 0.75 | how much the wet glass mists over; 0 = clear |
| `[Rain] RainVolume` | 1 | 0 = silent |
| `[Falling rain] Drops3D` | true | off: simple flat streaks, for slower computers |
| `[Lightning] Lightning` | true | off: the game's own lightning |
| `[Lightning] FlashBrightness` | 1 | turn it down if flickering light troubles you |
| `[Lightning] ThunderVolume` | 1 | 0 = silent |
| `[Snow] Snow` | false | snow instead of rain |
| `[Rain] DebugLog` | false | details in the log, for finding faults |

With the [Configuration Manager](https://github.com/BepInEx/BepInEx.ConfigurationManager) you can change them in the game (F1).

## For mod makers

You can give your aircraft windscreen wipers that clear the rain. How to, with an example: [WIPERS.md](WIPERS.md).

Glass over a cockpit's screens is told from the windows by itself and stays dry. Should it get one wrong, the object's name decides:
with `NoRain` in it, it and everything below it stays dry; with `RainGlass` in it, it counts as a window.

## Building

Needs the .NET SDK and the game with BepInEx installed.

```
dotnet build BetterWeather.csproj -c Release -p:GameDir="<Nuclear Option folder>"
```

The DLL lands in the output folder's `mod`. The shader (`Unity/Assets/Shaders`) comes ready built in `Assets/canopyrain.bundle`.
To rebuild it you need Unity 2022.3.62f2: run `Unity\build-bundle.ps1`, then build the plugin again.

`Reference` holds the simulations the effects were matched to, and what was learned from them. Most run in Blender.

## Sounds

Rain and thunder are cut from recordings on [freesound.org](https://freesound.org), all CC0 (public domain). Thanks to bruno.auzet,
Anya_Media, richwise, kyles, felix.blume, wlabarron, BlueDelta, Yoyodaman234, Dave Welsh and hifijohn. Links:
[rain](Reference/rain/SOURCES.txt), [thunder](Reference/thunder/SOURCES.txt).
