# Turning rotors in rain: what the game needs

Units: metres, seconds, ml. Facts and sources: rotor_facts.md. Simulation: rotor_sim.py.

## 1. The air a rotor drives (for everybody)
`src/RotorWash.cs`, one file of its own that needs nothing else:

    Vector3 air = wind + RotorWash.At(point);      // point: local coordinates, as Transform.position; m/s, world axes

It adds up to four rotors, main and tilted ones (tail rotors are left out), and is zero when none turns near by: `RotorWash.Count == 0`.
`RotorRain` fills `RotorWash.Discs` once a frame before UpdateBodies. Both branches can hold the same file.
A drop of terminal speed vt in it: `dv/dt = g - g |v - air| (v - air) / vt^2`.
Good to know: UH-60 at 9 t: 13 m/s at the disc, 16-20 m/s 1 R below it, up to 23 m/s out along the ground at 1.2-1.8 R;
nothing outside the narrowing stream (0.75-0.85 R) until the ground, where it all turns outwards.


## 2. What is drawn
| | Shown when | Numbers |
|---|---|---|
| Rain bent by the rotors | any main rotor turning within 200 m (fading from 160) | each drop followed from 1.3 R above the disc in 12 steps (8 and 6 in the bigger boxes) |
| Spray off wet ground | hub under 7 R, outwash over 12 m/s, full at 26; ground wet, not the sea (the game's own) | 450 cards from 0.85-2 R, in gusts, 1.1-2 s; opacity 0.36; earth a third of tarmac |
| Water flung off | tips at 3-75 m/s while water stands on the blades | up to 9000 drops of 713 / v^2 mm (Weber 12), 0.25-3.2 mm, stopping in 2.17 m per mm |
| Vapour at the tips | cold 3.8 K x (tip / 221)^2 x load^2 above 3.6 K (drizzle) to 2.6 K (storm) | a tenth of a turn in level flight, 0.4 at 1.35 g; ragged; gone when frames are too far apart to show it steadily |

Not drawn: mist off the blades at full speed and a visible disc (0.7 % through the rim), snow.
Why spray is as plain as it is: half the 50 mm/h that falls on the ring, a third of a second in the air, is about 1.6 l. As 0.1 mm mist over 50 m x 1.5 m seen from the side that hides about 27 %. The third of a second, the half and the size are guesses. As 0.5 mm drops only it would hardly show (reference renders).

## 3. Checks
- Ring wake: 0.90 of the ideal speed at the disc, 1.97-2.0 far below (theory 1 and 2), outwash 1.70-1.76 at 1.36-1.45 R (measured 1.7-1.8 R, at most 2.0). The game's formula is off by 0.2-0.32 of the speed at the disc (rms) and follows the measured shape where the two differ. It also fades out at 4-5.5 R, which `fit` leaves out.
- 12 steps land 0.12 m from 400 steps on average, nine in ten under 0.22 m.
- `render` uses the game's formula for the paths, so it checks how the rain looks, not where it goes. Its spray is a guess.
- ROTOR_BODY: int32 count, then seven float32 a vertex (x, up, forward, normal in the same order, glass 0/1), three vertices a triangle.

## 4. Joining with other branches
- Own files: src/RotorRain.cs, src/RotorWash.cs, Unity/Assets/Shaders/RotorRain.cginc. Own pass "Rotor", last in CanopyRain.shader and found by name.
- Lines elsewhere: CanopyRain.shader (marker 59, the include, pass 3 Streaks, pass 21 Drops), RainAssets.cs (marker), RainController.cs (two fields, UpdateRotors, the pass), RainPass.cs (EyeShift twice), Plugin.cs (config "Rotors").
- After a join the bundle has to be built again; this branch's RotorWash.cs is the newer one.
