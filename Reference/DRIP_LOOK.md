# Drips off an aircraft: numbers for the game

From `drip_sim.py`. **SIM** came out of the simulation, **CALC** a formula solved here, **FIT** a line laid through SIM, **A** from drip_facts.md,
**GUESS** put in by hand. R = radius of a ball of the same volume. Flow q in ml/s, rain i in mm/h.
Nothing here was checked against film of a real aircraft: none was found.

## In short

1. A place hangs a drop 5 to 7 mm long, never longer while it rests, then lets go within 40 ms. About a fifth stays.
2. Rain spreads over very many weak places and a few strong ones. Strings belong at the few points where water collects, even in a storm.
3. After the rain the flow halves within seconds after a storm, half a minute after light rain. Places stop one after another.
4. Before a bright sky falling drops cannot be seen. Before something dark they are faint grey dashes to some 5 m. Against a lamp they flash.
5. From 12-15 m/s of air on nothing hangs, and nothing that leaves is worth drawing as a drop.

## 1. The hanging drop (CALC, Young-Laplace; agrees with its weight balance within 0.03 %)

Most it holds: rim 1 mm (bolt, wire) 0.035 ml; rim 2 mm (thin edge) 0.073; rim 2.5 mm 0.096; under a belly (contact angle 75 deg) 0.109.

Radius in mm from top to tip in eight even steps (then 0), by how full it is:

| place, share of the most | long mm | 0 | 1/8 | 2/8 | 3/8 | 4/8 | 5/8 | 6/8 | 7/8 |
|---|---|---|---|---|---|---|---|---|---|
| bolt 0.25 | 2.2 | 1.0 | 1.15 | 1.23 | 1.27 | 1.25 | 1.18 | 1.03 | 0.78 |
| bolt 0.5 | 3.2 | 1.0 | 1.24 | 1.41 | 1.51 | 1.54 | 1.48 | 1.32 | 1.01 |
| bolt 1 | 5.3 | 1.0 | 1.06 | 1.28 | 1.55 | 1.74 | 1.81 | 1.70 | 1.35 |
| edge 0.25 | 2.2 | 2.0 | 1.97 | 1.92 | 1.83 | 1.71 | 1.54 | 1.31 | 0.96 |
| edge 0.5 | 3.5 | 2.0 | 2.07 | 2.09 | 2.08 | 2.01 | 1.87 | 1.62 | 1.22 |
| edge 0.75 | 4.6 | 2.0 | 2.08 | 2.15 | 2.19 | 2.18 | 2.07 | 1.84 | 1.40 |
| edge 1 | 6.5 | 2.0 | 1.85 | 1.88 | 2.00 | 2.12 | 2.15 | 2.01 | 1.60 |
| belly 0.25 | 2.2 | 2.50 | 2.42 | 2.31 | 2.17 | 2.00 | 1.79 | 1.50 | 1.09 |
| belly 0.5 | 3.1 | 3.05 | 2.94 | 2.81 | 2.65 | 2.45 | 2.19 | 1.85 | 1.35 |
| belly 1 | 5.4 | 3.16 | 3.02 | 2.92 | 2.82 | 2.70 | 2.51 | 2.19 | 1.65 |

## 2. Letting go (SIM: the drop as a stack of round slices with surface tension, weight and friction; water kept to 1e-13)

| flow ml/s | bolt, rim 1 mm: a second, ml, R mm | thin edge, rim 2 mm | blunt edge or belly, rim 3 mm |
|---|---|---|---|
| 0.02 | 0.6, 0.036, 2.0 | 0.3, 0.063, 2.5 | - |
| 0.1 | 2.6, 0.038, 2.1 | 1.4, 0.068, 2.5 | 1.0, 0.094, 2.8 |
| 0.25 | 5.8, 0.041, 2.1 | 3.2, 0.076, 2.6 | 2.4, 0.101, 2.9 |
| 0.5 | 10, 0.049, 2.3 | 6, 0.079, 2.7 | 4.4, 0.106, 2.9 |
| 0.8 | 20, 0.047, 2.3 | 9, 0.086, 2.7 | 6.7, 0.109, 3.0 |
| 1.1 | string | 13, 0.089, 2.8 | 13, 0.07 (0.05-0.13), uneven |
| 1.5 | string | string | string |

- Volume that falls (FIT, 5 %): bolt 0.0355 + 0.015 sqrt(q); thin edge 0.063 + 0.027 sqrt(q); blunt 0.088 + 0.022 sqrt(q) ml. Time between drops = volume / q.
- At one place the drops differ by only 1-3 % while it drips slowly, some 20 % near the string limit. Differences belong BETWEEN places: give each its own rim.
- **String from 0.95 ml/s at a bolt, 1.3 at an edge.** Agrees with A's 1.1-1.6. No separate limit for going back was simulated: use A's (on 1.4, off 1.0).
- The string breaks up at 25 mm x q below the edge (1.5: 39, 2: 55, 2.5: 67, 3.2: 80-86 mm; each break 20 % either way), about 60-80 drops a second,
  uneven: median R 1.75-2.0, from 1.3 to 2.5 mm, and 0.5 to 2 small ones each, R 0.5-0.65. Below its break it is a loose row of drops, not a line.
- Small drops: one for about every second drop, R 0.1-0.5 mm (blunt edge: two each, up to 0.7). They follow 5-10 mm behind and fall back.

Time line (rim 2 mm, 0.18 ml/s; 0 = neck breaks):

| ms | -100 | -60 | -40 | -30 | -20 | -10 | -6 | -2 | 0 | 3 | 6 | 10 | 15 | 20 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| tip, mm below the edge | 5.8 | 6.5 | 7.6 | 8.2 | 8.8 | 10.2 | 10.7 | 11.5 | 11.9 | 12.4 | 13.1 | 14.4 | 15.8 | 19.6 |
| neck radius mm | 2.0 | 1.9 | 1.7 | 1.5 | 1.2 | 0.8 | 0.6 | 0.3 | 0 | | | | | |
| neck, mm below the edge | 1.0 | 1.2 | 1.7 | 1.9 | 2.2 | 2.9 | 3.2 | 5.0 | 5.9 | | | | | |
| left hanging, long mm | | | | | | | | | 5.9 | 2.0 | 1.8 | 2.3 | 3.1 | 2.5 |
| falling drop, long x wide mm | | | | | | | | | 5.4 x 5.0 | 4.9 x 5.1 | 4.4 x 5.7 | 4.5 x 5.8 | 4.6 x 5.4 | 5.9 x 5.0 |

- Neck radius = 0.175 mm x (ms left)^0.62 (FIT). The neck shows for about 40 ms, 2-3 frames; A guessed 10-25.
- **What stays is 13-22 % (typically 20) of what hung, not 30-35.** A's 27-39 % is measured against the ideal weight 2 pi r sigma, which never
  hangs. A's size of what falls is right: within 5 % at 0.02 ml/s.
- What stays springs back in 3 ms, then bobs by about 1 mm for some 60 ms while it fills.
- The falling drop trembles at sqrt(8 sigma / rho R^3) / 2 pi (29 Hz at R 2.6, 43 at 2.0), length over width from 0.75 to 1.25.

## 3. Where the water goes (SIM, on test shapes; each cell of skin holds water, the rest runs to a lower neighbour)

Landed against fallen plus held: relative error 1e-14 or less. PUT IN: grip from contact angles 80/45 (A, partly guess), rivulets 5 mm wide, skin
that is uneven by about a degree and holds up to 0.2 mm (0.06 once it has run). All GUESS, so take shares and spacings as "of this kind".

**Wing**: 2.4 m of span, 1.5-1.1 m deep, swept 40 deg, nose 2 deg up, tip 3 deg low, flap gap, pylon and store; catches 3.4 m2.

| | 5 mm/h | 25 | 50 |
|---|---|---|---|
| falls, ml/s | 3.6 (not yet settled) | 23 | 47 |
| rear edge / front edge / store and pylon / low outer end, % | 20 / 31 / 27 / 22 | 18 / 29 / 31 / 21 | 18 / 28 / 32 / 21 |
| rear edge: places over 0.01 ml/s per metre | 10 | 23 | 24 |
| gaps between them, cm, 10 / 50 / 90 % | 3.6 / 10 / 15 | 2.6 / 3.9 / 6.5 | 2.6 / 3.9 / 5.2 |
| flow there, ml/s, 10 / 50 / 90 % / most | 0.012 / 0.019 / 0.03 / 0.04 | 0.014 / 0.06 / 0.14 / 0.2 | 0.02 / 0.11 / 0.24 / 0.4 |
| strongest single place of the whole wing | 0.7 | 3.8 | 7.7 |

**Round fuselage**: 2.2 m across, door with a sill that stands out; catches 7.2 m2.

| | 5 mm/h | 25 |
|---|---|---|
| falls, ml/s | 16 (still draining from 25) | 49 |
| belly, each side: gaps, cm, 10 / 50 / 90 % | 4 / 9 / 20 | 4 / 9 / 19 |
| flow there, ml/s, 10 / 50 / 90 % | 0.08 / 0.18 / 0.3 | 0.3 / 0.8 / 1.25 |
| door sill: three places in 1.2 m, ml/s | 0.6-0.85 each | 2-2.7 each: strings |

- All places together: the strongest tenth gives 35-57 % of the water, a quarter 63-79 %, the weaker half 2-9 %. Between neighbours on one edge the
  spread is smaller: log-normal, sigma 0.9 (0.35 in light rain).
- **Against A:** spacing of the same kind, but closer in steady rain on an edge (median 4 cm, not 8), and 8-10 cm in light rain and on bellies.
  "50 mm/h: strings at most places" does not hold here: an edge mostly drips even then, with strings at ends, corners, sills, pylons and store tails.
- **The front edge gets a real share** where a wing lies nearly level: all that lands ahead of the crest, 28-31 % here, not "little".
- A belly does not drip along its lowest line on dry skin: water lets go in a band on each side, 16-27 deg round from the lowest line (median 24).
  Skin already wet should let it creep on to about 7-12 deg (CALC). Your limit of 0.25 rise over run (14 deg) lies between: keep it.
- 10-20 % of the drops strike another part below first and drip again from there.
- Places keep still: the same ones lead through all rain rates.

### Starting, easing, stopping

- First drips come once the skin has taken some 0.2 mm: about 30 s at 25 mm/h, 90 s at 5; full flow at about twice that.
- More rain: the flow follows within some 15 s.
- **After the rain, flow / flow before = 1 / (1 + (t / T)^1.8), T = 6.5 s x (50 / i)^(2/3)** (FIT, within a third from 1 to 0.01): T 6.5 s after 50 mm/h,
  10 after 25, 30 after 5. A's t^-1.5 has the right tail, but is far too strong: it lets the whole skin drain as one film; only rivulets do.
- Wing after 50 mm/h: 47 ml/s, 12 after 10 s, 3 after 25 s, 0.7 after 1 min, 0.3 after 2, 0.1 after 3, 0.05 after 5-7 min.
- Places dripping within 5 s: 285, then 198 at 10 s, 95 at 25, 24 at 65, 11 at 2 min, 5 at 3 min, 2-3 at 7 min. **Fade the number of places and the
  rate of each, not the size of the drops.**
- 0.04 mm stays on the skin as beads (0.32 l on this wing) and only dries.

### The UH-60's own hull (SIM, 25 mm/h, cells of 3.5 cm, cabin shut, no rotor, no stores)

Catches 29 m2 (A guessed 45 with sponsons and tail), drips 198 ml/s from some 770 places. A tenth of them gives 75 %. 29 places run over 1.3 ml/s
and carry 53 %: strings. The strongest, 5 to 10 ml/s, sit where belly, steps and wheels gather the water; how strong exactly depends on this
model's folds and on the coarse cells, so cap them.

| aft fuselage below | cabin's lower edge | main wheels, struts, steps | tail boom and tail wheel | nose and cockpit | stabilator | cabin belly | engine deck and above |
|---|---|---|---|---|---|---|---|
| 24 % | 15 | 15 | 13 | 13 | 12 | 5 | 1 |

Against A: the lower edges lead, as reasoned there, but wheels and steps are not "nearly none", and the upper cowlings drip next to nothing (their water runs on down the side).
After the rain: 41 % at 10 s, 14 at 20, 8 at 30, 2.4 at 65, 1.4 at 90 s. T is about 8 s here (the formula says 10).

## 4. The falling drop (CALC; drag fitted to the usual measured final speeds within about 5 %, those from memory)

| R mm | final m/s | after 0.3 m | 1 m | 2 m | 3 m | 5 m |
|---|---|---|---|---|---|---|
| 0.3 | 2.4 | 1.8 m/s, 0.28 s | 2.3, 0.60 | 2.4, 1.02 | 2.4, 1.43 | 2.4, 2.26 |
| 0.5 | 3.8 | 2.1, 0.26 | 3.2, 0.52 | 3.6, 0.81 | 3.7, 1.08 | 3.8, 1.61 |
| 1.0 | 6.3 | 2.3, 0.25 | 3.9, 0.47 | 4.9, 0.70 | 5.5, 0.89 | 6.0, 1.24 |
| 2.0 | 8.7 | 2.4, 0.25 | 4.2, 0.46 | 5.6, 0.66 | 6.5, 0.83 | 7.6, 1.11 |
| 2.6 | 9.4 | 2.4, 0.25 | 4.2, 0.46 | 5.8, 0.66 | 6.8, 0.82 | 8.0, 1.09 |

Good enough in code: a drop starts at about 0.1 m/s, dv/dt = 9.81 (1 - (v / final)^2). Agrees with A.
A wind of 2 m/s carries R 2.6 mm 5 / 11 / 18 cm aside in 1 / 2 / 3 m of fall, R 1 mm 15 / 34 / 55 cm, R 0.3 mm 0.7 / 1.5 / 2.3 m: the small ones part from the large.

### Air along the aircraft (CALC with a GUESS: the air behind the edge has 0.6 of the speed; drops tear at We 12)

| air m/s | lets go at ml, R mm | R once torn | back and down after 0.1 s, m | after 0.3 s | lean |
|---|---|---|---|---|---|
| 5 | 0.072, 2.45 | - | 0.01, 0.05 | 0.10, 0.43 | 13 deg |
| 8 | 0.069, 2.4 | - | 0.03, 0.05 | 0.26, 0.41 | 34 |
| 10 | 0.063, 2.3 | - | 0.06, 0.05 | 0.44, 0.40 | 50 |
| 12 | 0.054, 2.2 | - | 0.10, 0.05 | 0.68, 0.39 | 64 |
| 15 | 0.039, 2.0 | 1.1 | 0.22, 0.05 | 1.4, 0.36 | 78 |
| 20 | 0.020, 1.6 | 0.65 | 0.54, 0.04 | 3.0, 0.31 | 86 |
| 30 | 0.006, 1.0 | 0.30 | 1.6, 0.03 | 6.8, 0.24 | 89 |
| 60 | 0.0001, 0.26 | 0.06 | 5.7, 0.02 | 18, 0.09 | level |

At 5 m/s all is as when parked, only leaning. Fade the hanging drops out from 8 to 15 m/s. At 30 a drop smears over 0.3 m and more in a frame at R 0.3 mm:
under 1 % opaque. So nothing single above 15 m/s, at most a very thin haze close behind the edge. Matches A.

## 5. Landing (CALC with formulas from memory; the crown itself was NOT simulated and there is no picture of it)

| fall m | speed | wet: ring of the crown, radius at 5 / 10 / 20 ms | dry: widest spot |
|---|---|---|---|
| 1 | 4.2 | 16 / 22 / 31 mm | 31 mm |
| 2 | 5.8 | 18 / 26 / 37 | 36 |
| 3 | 6.8 | 20 / 28 / 40 | 39 |

- On a wet ground a drip is 7 to 18 times over the splash limit: always a splash.
- Thrown-up drops, falling 2 m (number, size R 0.1-0.6 mm and speed GUESS; path worked out): wet ground up to 10 cm high (one in ten 16), 14 cm out (25), 0.3 s in
  the air; dry rough ground 2 cm (6), 17 cm out (29), 0.14 s. From 1 m about two thirds of that. About 12 together hold 2 % of the drip's water. Rings: level_sim's 0.4 m/s holds for thin water.

## 6. What one sees (SIM: Cycles, clear water with real refraction, 1/60 s open, as fine as 1080 lines at 60 deg)

Light in the picture with the drops against without them. A changed pixel is one that differs by over 5 %.

| | 1 m | 2 m | 5 m | 10 m | 20 m |
|---|---|---|---|---|---|
| dark hull behind: middle one / strongest twentieth of the changed pixels | +15 / +180 % | +13 / +190 | +11 / +75 | +8 / +56 | +10 / +57 |
| dark: the whole area under the edge | +0.23 % | +0.24 | +0.11 | +0.03 | +0.04 |
| bright sky behind: 99.5 % of all pixels change by less than | 0.2 % | 0.6 | 0.6 | 0.7 | 0.5 |
| night, lamp behind the drops: strongest twentieth, times the dark behind | 290 | 107 | 17 | 5 | 2.5 |

From 5 m on the middle figures are mostly grain of the render (limit of the method). Only the strongest twentieth and the area count there.

- **1 m, dark** (`1m_dark.png`): hanging beads are tiny dark balls with a light rim, brightest at the BOTTOM. Falling drops are flat grey dashes, evenly
  lit along their length, soft ends, no bright core. The string is a thin line for 7 cm, then broken dashes.
- **1 m, looking up** (`1m_sky.png`): against the sky nothing at all; the same drops show only where the dark underside is behind them.
- **5 m, dark**: a few faint dashes if one looks for them. Before the sky: nothing. Agrees with A.
- **20 m**: nothing by day. The game should draw no single drops beyond some 10-12 m; A's veil is worth at most 0.1 % of light, so leave it out.
- **Night, lamp behind** (`1m_night.png`): the only case with strong light. Not a filled streak: one or two hair-thin lines at the drop's sides, broken into dots
  by its trembling. Hanging beads are single points. A lamp in front or above does nearly nothing.
- **Frame to frame** (`frames.png`, five in a row): the same drop is by turns brighter and narrower, then paler and wider (about 2 to 1), because it trembles at
  about 30 a second against 60 frames. Give each drop its phase and let width and brightness follow length/width; no other flicker.
- **Slow motion** (`slow_dark.png`; ms from the break: -60, -24, -10, -4, 0, 2, 4, 8, 14, 22): the drop is nearly invisible inside, one sees rim, bright bottom and, upside down,
  the light and dark behind it. The fine steps on the outline come from the slices; do not copy them.

A streak's strength: seen = behind + c x (mean of the surroundings - behind), c = 2 R / (speed x 1/60 s), at most 1 (CALC; right in size against the pictures, not fitted to them).

## Pictures and limits

In `E:/VfxFix/drips_work/sim/`: the ones above, and `5m_dark`, `5m_sky`, `5m_night`, `20m_dark`, `air_5`.
The scene is a plain edge with uneven places (gaps drawn from a log-normal, not taken cell by cell from part 3) and no other rain in the air; real rain hides more.
The account knows no dirt, drain holes, wind on the skin or splashing off. The drop simulation is round: no drops sliding along an edge and joining there.
Turning rotors: see ROTOR_LOOK.md.
