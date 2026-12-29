# Wiped glass: numbers for the game

From `wiper_sim.py` (one flat pane 0.70 x 0.76 m leaning 45 degrees, the UH-60's right blade from `sweep.json`).
Marks: **SIM** came out of the simulation. **PUT IN** is a formula or value given to it, so the simulation cannot confirm it.
**SRC** is sourced in `wiper_facts.md`. **GUESS** is a guess. Rain on glass (sizes, 30 % stays, critical radius, running) is the game's own `RainSim` model.

t = seconds since the blade passed. A = water ahead of the rubber as a cross-section, in mm2 (the same number as ml per metre of blade).

## Water adds up

Landed = on the glass + ridge + lines + film + wet tracks + run off + blown off + dried.

| Run | Rain, air | Landed ml | Found ml | Relative error |
|---|---|---|---|---|
| storm_60 | 50 mm/h, parked, 60 cycles/min | 73.8218 | 73.8218 | 5e-13 |
| storm_100 | 50 mm/h, parked, 100 cycles/min | 68.0778 | 68.0778 | 5e-13 |
| light_60 | 3 mm/h, parked, 60 | 16.2543 | 16.2543 | 1e-12 |
| flight_60 | 50 mm/h, 60 m/s, 60 | 35.6870 | 35.6870 | 1e-13 |

This proves the bookkeeping, not the look. "Dried" is large (27 to 38 %) because wet tracks and the finest specks soak away.

## Rate

60 and 100 cycles a minute (out and back) are GUESSES: 120 and 200 single strokes. No UH-60 figure is known. `wiper_facts.md` suggests
80 and 135 single strokes from the CH-47 (for the UH-60 also a guess), which is 40 and 67 cycles: not simulated. Keep the rate a setting.
Arm angle = 30.15 deg x (1 - cos(2 pi f time)).

## Ridge ahead of the rubber

- Height h = min(1.15 sqrt(A), 3) mm. Width w = 2 A / h, so 1.73 sqrt(A) mm until h reaches 3. A wedge, highest at the rubber. PUT IN (shape GUESS).
- A grows by all it meets: drops, lines, tracks, old film. Whole blade, ml, SIM:

| Run | First stroke over old rain | Later, mid-stroke | Later, near the end | Median h x w near the end, mm |
|---|---|---|---|---|
| storm_60 | 3.6 middle, 4.4 end | 0.14-0.31 | 0.45-0.93 | 0.9-1.3 x 1.4-1.9 |
| storm_100 | 4.0 middle, 7.0 end | 0.09-0.15 | 0.26-0.46 | 0.6-0.9 x 0.9-1.4 |
| light_60 | 1.5 middle, 2.2 end | 0.01-0.04 | 0.02-0.37 | 0.13-0.45 x 0.2-0.7 |
| flight_60 | 0.8 middle, 1.2 end | 0.18-0.24 | 0.47-0.54 | 1.2 x 1.85 |

- The ridge is thin in mid-stroke and fattens in the last fifth, where it picks up its own line from the cycle before.
- It is uneven along the blade: when parked single spots reach 1 to 3 mm. In flight it is more even.

## Off the ends

Pull along the blade, positive towards the upper end (PUT IN): -6.9 m/s2 (gravity), minus the blade's acceleration along its own length
(about +5.3 at 60 and +14.7 at 100 cycles in mid-stroke), plus 15 (air/60)^2 / (h in mm) in flight (15 is a GUESS).

Share of the ridge's water that leaves by the ends in one stroke; the rest becomes the line (SIM):

| Run | First stroke | Later, mean (range) | Which end |
|---|---|---|---|
| storm_60 | 57 % | 15 % (5-27) | lower only |
| storm_100 | 21 % | 9 % (2-21) | both, more at the top |
| light_60 | 47 % | 12 % (1-37) | lower only |
| flight_60 | 37 % | 30 % (26-34) | upper only |

It lands as drops of 0.4 to 1.4 mm radius (up to 2.2 in the first stroke), mostly within 1 cm of the end (spread GUESS): loose fat drops, not a drawn line.

## Lines at the turning points

- Two long, nearly upright lines. Width before beading 2.5 sqrt(A) mm, height 0.22 of that. PUT IN.
- Mean widths (SIM): storm 1.5-2.4 mm (first cycle up to 4 at 60, 8 at 100), light 0.6-1.2 (first 3.2), flight 1.8-1.9 (first 2.4).
- They bead after 6 sqrt(rho w^3 / gamma) = 0.022 s x w^1.5, w in mm: 0.04-0.1 s in a storm, 0.01-0.04 s in light rain. PUT IN
  (the usual time scale of a water thread, the 6 is a GUESS; `wiper_facts.md` guesses 0.2-0.5 s). Never a lasting solid line.
- Beads 3 widths apart, give or take 35 %, radius 1.2 sqrt(A) mm. They run once past the critical radius (about 1.05 mm x hold), so
  most of a line runs when A is over 0.7 mm2 and little of it when A is under 0.3.
- After the last wipe (SIM, water still at the line): a storm's falls to a third in 1-2 s and to a twentieth in 3-3.5 s, running down along
  itself; in light rain two thirds is still there after 6 s; in flight a fifth is left after 0.2 s and almost none after 0.4 s.
- A heavy ridge slides on when the blade brakes, up to 12 mm, once A passes 3.6 mm2 at 60 or 1.3 mm2 at 100 cycles. PUT IN.

## Film and its beads

- Mean film left = 0.5 um x sqrt(blade speed in m/s): between a good blade, 0.3, and a poorer one, 0.65 (SRC). The speed law is a GUESS.
- 0.09-0.17 ml is laid per stroke. The next stroke picks up 75-90 % of it (56 % in flight); the rest dries.
- In fine lines along each blade point's own path, about 1 mm apart (GUESS), very unequal: most carry almost nothing. The nicks keep their place on
  the blade, so the same lines come back every stroke. They are copies of one arc shifted along the blade, not circles about a centre.
- Beads against time (theory of thin threads with random scatter, not a flow simulation; drying rate SRC, contact angle about 10 degrees GUESS):

| t s | Lines beaded, 0.3 / 0.65 um | 0.3 um: per mm2 | width mm | covered | 0.65 um: per mm2 | width mm | covered |
|---|---|---|---|---|---|---|---|
| 0.01 | 41 / 32 % | 3.7 | 0.12 | 6.2 % | 2.5 | 0.18 | 9.2 % |
| 0.03 | 72 / 57 % | 3.5 | 0.12 | 6.2 % | 2.5 | 0.18 | 9.2 % |
| 0.05 | 81 / 72 % | 3.2 | 0.13 | 6.2 % | 2.4 | 0.18 | 9.2 % |
| 0.1 | 91 / 86 % | 2.7 | 0.15 | 6.1 % | 2.2 | 0.20 | 9.2 % |
| 0.2 | 95 / 94 % | 2.2 | 0.17 | 5.9 % | 1.9 | 0.22 | 9.0 % |
| 0.3 | 97 / 96 % | 1.9 | 0.18 | 5.7 % | 1.7 | 0.23 | 8.9 % |
| 0.5 | 97 / 97 % | 1.4 | 0.21 | 5.3 % | 1.4 | 0.26 | 8.6 % |
| 1 | 98 / 98 % | 0.8 | 0.25 | 4.1 % | 1.0 | 0.30 | 7.9 % |
| 2 | 98 / 98 % | 0.27 | 0.32 | 2.2 % | 0.57 | 0.36 | 6.3 % |
| 3 | 98 / 98 % | 0.10 | 0.37 | 1.1 % | 0.33 | 0.41 | 4.8 % |

- Covered: about 0.065 exp(-t/2) for a good blade, 0.095 exp(-t/4.6) for a poorer one. The fine beads vanish first, so the mean width rises.
- They stand only 4 to 10 um high.
- **The game's map has 0.24 mm pixels: these beads are at or below one pixel.** Do not draw them as drops. Use a faint speckle along the arc lines,
  its strength the covered share above. It should only show against lamps or a low sun.

## New rain on the wiped part

Drops per m2 (SIM):

- Hits that stay = 0.3 x RainPhysics.Hits: storm 2800 per m2 per s, light 1000, flight 16400. With spatter, parked: 4300 and 1160.
- Storm: N = 4300 t + 500 t^2, levelling off near 31000 (within 10 % from 0.1 s on). The t^2 part is runners from above and the beads they leave.
- Light: N = 1160 t (1 + 0.05 t) (within 12 %).
- Flight: N = 37000 (1 - exp(-t / 0.8)) (within 12 % from 0.3 s, up to 60 % too high before).

| t s | Storm N | mean r mm | water um | Light N | mean r mm | water um | Flight N | mean r mm | water um |
|---|---|---|---|---|---|---|---|---|---|
| 0.1-0.2 | 640 | 0.39 | 0.7 | 180 | 0.33 | 0.1 | 3900 | 0.25 | 0.8 |
| 0.3-0.5 | 1720 | 0.40 | 2.5 | 470 | 0.33 | 0.3 | 13000 | 0.21 | 1.3 |
| 0.75-1 | 4320 | 0.40 | 6.6 | 1140 | 0.35 | 1.1 | 25700 | 0.20 | 2.1 |
| 1.5-2 | 9410 | 0.36 | 9.3 | 2230 | 0.32 | 1.0 | 35200 | 0.20 | 2.5 |
| 3-4 | 19900 | 0.34 | 15.9 | 4740 | 0.32 | 1.6 | - | - | - |
| 6-8 | 30800 | 0.34 | 23.9 | 9150 | 0.30 | 2.6 | - | - | - |
| unwiped | 37000 | 0.34 | 26 | 38500 | 0.35 | 13 | 38500 | 0.20 | 2.8 |

- Mean size hardly changes with t: it is the size the rain lands with. Old glass looks old through its few fat merged drops and their tracks.
- The unwiped count sits at the game's own crowding limit, not at a physical one.
- `wiper_facts.md` works out far more water: 53 um/s at 25 mm/h and 100 kt, against 9 here at 50 mm/h and 60 m/s, and it guesses 90 um for a
  "fully wet" pane against 26 here. By that measure a real wiped pane in flight fills up again sooner than the game's.

## What the game needs, in order of what shows

1. The blade takes every drop and track it crosses; the wiped part starts empty, then `RainSim` fills it by itself.
2. Fat drops and running water at the two turning lines, renewed each cycle.
3. Drops thrown off the ends: the lower end parked, the upper end in flight.
4. The ridge: thin, uneven, fattening late in the stroke.
5. The film's speckle: barely there.

## Not covered

The pane's bow (6-9 mm) and frame, water running into the back of the blade, the rubber flipping over, chatter, the arm's drips, dirt, and airflow
bent by the blade. Nothing here was checked against film of a real UH-60 wiper.

## Pictures

Cycles stills in `E:/VfxFix/wipers_out`, named by rain, moment and light: `storm_1_before_day.png`, `storm_2_mid_day.png`, `storm_2_mid_dusk.png`,
`storm_3_after0.3_day.png`, `storm_4_after1_day.png`, `light_2_mid_day.png`, `light_3_after0.3_dusk.png`, `flight_2_mid_day.png`, and close up
`storm_3_after0.3_dusk_close.png`, `storm_4_after1_day_close.png`. `stills.sh` there makes them again (only through safe.sh).
