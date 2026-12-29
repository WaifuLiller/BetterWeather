# Rain on glass that lies nearly level: numbers for the game

From `level_sim.py` (a pane 0.24 x 0.20 m, seen from below). Marks: **SIM** came out of the simulation, **PUT IN** was given to it,
**SRC** is sourced in `wiper_facts.md`, **GUESS** is a guess. s = sin(tilt), tilt from level. r = radius of the sphere of the same volume, as in `RainSim`.
Rain: storm 50 mm/h, light 3 mm/h, landing rate, sizes and the 30 % that stays as in the game. Fitted to the game at 45 degrees (1.05 mm, 0.09 m/s).
Water adds up in every run (landed against found: relative error 2e-14 or less). That proves the bookkeeping, not the look.

## In short

1. The flatter the glass, the bigger the drops grow before they run, the flatter they get, the more of the glass they cover, and the fewer runners there are.
2. Below about 15 degrees drops join into irregular pools with flat, clear middles. From below, only their rims show.
3. From 30 m/s of air on, the tilt hardly matters any more: use the game's own fast behaviour everywhere.

## Formulas

| What | Formula | Mark |
|---|---|---|
| Critical size, parked | r_c = 0.87 mm x s^-0.55, times the drop's own hold (0.7-1.6) | worked out from pinning against weight; fits 4 to 80 degrees within 2 % |
| Level glass | nothing runs; treat s as at least 0.05 and let pools cap the size | PUT IN |
| Largest drop left standing | about 1.3 r_c, up to 1.6 r_c | SIM |
| Contact radius | a = sqrt((1.35 r)^2 + 4.19 r^3 / (pi x 2.1 mm)) | PUT IN |
| Height | h = (d^-4 + 2.1^-4)^(-1/4) mm, d = 2.67 r^3 / a^2 (r, a in mm) | PUT IN; 2.1 mm needs a contact angle of 45 degrees (GUESS) |
| Typical run speed against 45 degrees | (s / 0.707)^0.33, at most 1: 0.59 at 8, 0.77 at 18, 0.91 at 33 degrees | SIM, but its drive s x h^2 is PUT IN |
| Track life | 2.6 s x sqrt(0.707 / s), at most 7.8 s | GUESS |
| Share of the glass covered once steady, storm | 0.038 x s^-0.93 | SIM, 8 to 80 degrees, within 10 % |

Flattening, height against width (mm):

| r | 0.3 | 0.5 | 1 | 1.5 | 2 | 3 | 4 | 6 |
|---|---|---|---|---|---|---|---|---|
| width | 0.85 | 1.5 | 3.1 | 5.0 | 7.0 | 11.6 | 16.7 | 28 |
| height | 0.40 | 0.62 | 1.07 | 1.37 | 1.57 | 1.78 | 1.88 | 1.97 |

The game caps r at 2.3 mm. Level glass needs about 3.5 at 8 degrees; at 0 pools reached 7 after 120 s. Beyond r = 2.5 a round drop looks wrong: join several.

## Parked, by tilt (SIM)

| Tilt | r_c mm | Largest r, storm | Covered 10 / 30 / 60 / 120 s, storm | Same, light rain | Runs in 120 s per m2, storm / light | Median and fast (90 %) run speed, mm/s |
|---|---|---|---|---|---|---|
| 0 | none | 2.8 at 10 s, 7.1 at 120 s | 8 / 22 / 40 / 65 % | 1.3 / 3.6 / 6.6 / 13 % | 0 / 0 | - |
| 8 | 2.57 | 3.3 | 8 / 22 / 24 / 24 % | 1.3 / 3.6 / 6.6 / 13 % | 1100 / 0 | 19 / 46 |
| 18 | 1.65 | 2.6 | 6 / 9 / 10 / 12 % | 1.2 / 3.4 / 6.1 / 12 % | 7700 / 100 | 24 / 57 |
| 33 | 1.21 | 1.7 | 3.5 / 5 / 7 / 6 % | 1.0 / 3.0 / 5.5 / 9 % | 20000 / 810 | 29 / 79 |
| 45 | 1.05 | 1.5 | 3 / 4 / 5 / 5 % (last at 90 s) | 1.0 / 3.0 / 5.1 / 8 % | 29000 (scaled from 90 s) / 1400 | 32 / 88 |
| 80 | 0.88 | 1.2 | 2.5 / 3.4 / 4 / 4 % | 0.9 / 2.5 / 4.0 / 6 % | 46000 / 3700 | 32 / 93 |

- In light rain the tilt hardly shows for the first minute: nothing is big enough to run yet. It covers about 0.12 % of the glass a second.
- Light rain ends up covering more than a storm on steep glass, as fewer runners sweep it. Do not scale coverage by rain alone.
- Counts of small drops reach 40000 to 95000 per m2, over the game's own limit of about 36000 to 53000.
- Pools (wider than 6 mm) hold 40 % of the covered area at 8 degrees, 6-7 % at 18, 83 % at 0 after 120 s, about none from 33 on.
- Shape: pools fill 66-80 % of the oval drawn round them (a round drop 100 %). Draw a joined pool as its parts, not as one bigger circle.
- "A runner near level creeps and stops": only partly borne out. At 8 degrees 4 of 52 stopped; in steady rain a runner keeps meeting water and
  most reached the edge. Without fresh rain more should stop: not simulated.
- Low edge: water leaves once a pool there stands over 2.1 mm deep (PUT IN), so at 0 to 8 degrees a wet, uneven band sits along the frame.

## Airflow

Net push = gravity along the slope and the air's drag, added when it blows down the slope, against each other when it blows up it.
Drag = 0.5 x 1.2 x v^2 x 0.15 x 1.33 a h x h / (h + 0.3 mm). The 0.15 and 0.3 mm are GUESSES set so that drops of 3-4 mm start to move at 7-13 m/s and
large ones come loose near 12.8 m/s (SRC: S4, S5).

Critical r in mm:

| Air m/s | 0 | 6 | 12 | 20 | 30 | 60 |
|---|---|---|---|---|---|---|
| level | none | none | 1.62 | 0.51 | 0.26 | 0.10 |
| 18 degrees, blowing up the slope | 1.65 | 1.88 | 2.58 | 0.57 | 0.27 | 0.10 |
| 18 degrees, blowing down it | 1.65 | 1.43 | 0.92 | 0.46 | 0.26 | - |
| 45 degrees, up the slope | 1.05 | 1.16 | 1.51 | 0.78 | 0.28 | 0.10 |

- 12 m/s up an 18 degree roof (hover) nearly holds the drops still: they grow to r = 3, coverage doubles to 20 % (SIM). Blowing down it, they run early.
- 30 m/s (SIM, 10 s): 1.3 % covered, mean r 0.17, largest 0.54, 10000 drops start running per m2 per second. 60 m/s: 1.0 %, mean 0.08, largest 0.23.
- This drag strips far smaller drops than the game does (game: 0.87 mm at 30, 0.40 at 60, 0.25 at 80 m/s). Neither is proven. Keep the game's values in
  fast flight and use the tilt only below about 20 m/s, blended out by 30.

## A drop landing on wet level glass, seen from below

Small waves on 1, 2 and 3 mm of water, with the right speed for the depth and the glass's friction (SIM; the first dent is a GUESS).
The view through the ring shifts by about a third of its slope.

| Water 2 mm deep, landing r | Ring steepness at 0.02 / 0.04 / 0.06 / 0.1 s | Under 1 degree, so invisible, by |
|---|---|---|
| 0.5 mm | 3 / 1.3 / 0.7 / 0.3 degrees | 0.06 s |
| 1 mm | 8 / 4.6 / 3.1 / 1.7 | 0.15-0.2 s |
| 1.8 mm | 12 / 7 / 4.7 / 3.1 | 0.3 s |

- The ring runs outward at about 0.4 m/s: radius 9 mm at 0.02 s, 17 at 0.04, 25 at 0.06. In 1 mm of water it fades in half to three quarters of the time.
- Pools are only 6 to 40 mm wide, so the ring reaches the edge in 10 to 50 ms and comes back. What one sees is a short shiver of the whole pool,
  0.1 to 0.3 s, not a neat set of circles. (Echoes from the edge: reasoned, not simulated.)
- Only drops of r over about 0.7 mm are worth it. Of the drops over 0.5 mm that stay, the share that lands in standing water (over 0.8 mm deep) is 18 % on
  level glass over two minutes, 4 % at 8 degrees and 0.2 % at 18. So a roof at 18 degrees needs almost none.
- On merely wet or dry glass: the drop spreads flat and pulls back within about 0.1 s, as the game does now; a few specks 2-5 radii away (GUESS).

## How it looks from below

- Against an even bright sky a pool's middle is clear and shows nothing. The rim is a thin dark line, uneven in strength. No bright halo.
- Dark parts in a drop come only from the horizon and ground. On level glass few rays bend that far, so drops look paler than on the windscreen.
- Small domes keep a complete dark ring; wide flat pools have a broken, faint one.

## Pictures and limits

`E:/VfxFix/wipers_out/level_8deg_from_below.png`, `level_18deg_from_below.png`, `level_45deg_from_below.png`: storm, parked, after 60 s.

Not covered: curved panes, dirt and wax, vibration, a changing downwash, drying, drops torn apart by the air. Pools do not pull themselves rounder.
Nothing was checked against photographs of real roof windows.
