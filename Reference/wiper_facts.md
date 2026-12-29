# Wiper facts: rain water on the pane with a blade passing

**S** = sourced (number = link below), **W** = worked out here, **G** = guessed, tune by eye.
Main gap: no UH-60 figure for rate, sweep, park place, phase or airspeed limit was found.

## Numbers for the simulation

| What | Use | Mark |
|---|---|---|
| Film behind a good blade | 0.3 um or less; poorer wipe 0.65 um | S1 |
| That film is gone after | 1 s at 0.3 um; 3 s at 0.65 um. Try 2-5 s in saturated air | S1; saturated air G |
| Film under the moving rubber | about 2 um at stroke ends, 4-6 um mid-stroke (bench, only 5 mm/s) | S2 |
| Rate, CH-47, not UH-60 | slow about 80, fast about 138 "times per minute" | S3 |
| Rate to try on the UH-60 | LOW 80, HI 135 single strokes/min = 0.75 s and 0.44 s each | G, from S3 |
| Sweep angle, arm | 60 deg; blade covers radius 0.24-0.60 m; tip path 0.63 m; area 0.16 m2 | G; measure the model |
| Rain landing, light 2.5 mm/h | hover 0.5, 60 kt 4.7, 100 kt 7.5, 140 kt 10 um/s | W |
| Rain landing, heavy 25 mm/h | hover 5, 60 kt 34, 100 kt 53, 140 kt 72 um/s | W |
| Fresh hits (drops over 0.5 mm), light | hover 0.12, 100 kt 1.6 per cm2 per s | W |
| Fresh hits, heavy | hover 0.4, 100 kt 5 per cm2 per s | W |
| "Fully wet" pane | 30 % covered, drops 0.3 mm deep on average = 90 um mean water | G |
| Back to fully wet, light | hover 180 s; 60 kt 19 s; 100 kt 12 s | W, from the 90 um guess |
| Back to fully wet, heavy | hover 18 s; 60 kt 2.6 s; 100 kt 1.7 s | W, same |
| First stroke over a full pane | about 14 ml pushed off | W |
| Ridge ahead of the blade, steady wiping on LOW | light hover 0.5 mm; heavy hover 1.7 mm; light 100 kt 2 mm; cap at 3-5 mm | W; cap G |
| Line left at each turning point | 1-3 mm wide, broken into beads in 0.2-0.5 s | G |
| Drops 3-4 mm wide on a 30 deg pane | slide down at 3-7 m/s air, stall near 7, climb at 8-12 m/s | S4 (simulated) |
| Large drops on a level plate | come loose at about 12.8 m/s | S5 |
| Drops under about 1 mm | stay put to about 20-25 m/s | G |
| Chatter / reversal thump / squeal | under 100 Hz / 100-500 Hz / about 1 kHz | S2, S6 |
| Chatter band spacing | 10-30 mm at 1 m/s (speed / frequency, 30-100 Hz) | W |
| Rotor downwash, hover | 12 m/s at the disc, up to 24 m/s well below (17,000 lb) | W |

**How the worked figures were made.** Pane at 45 deg. Rain water in the air = 0.089 x R^0.84 g/m3 (0.19 light, 1.33 heavy); drop counts from the standard Marshall-Palmer spread (from memory, not looked up here). In flight it is multiplied by airspeed and sin 45, then the hover rate is added. Air bending drops around the nose is ignored, so flight figures are upper limits. Ridge = water landed during one stroke x tip path, as a quarter-round.

## How it should look

1. **Behind the blade.** The film is thinner than a light wave, so it does not bend the view. Show clear glass with a faint sheen for 1-3 s, not a wet layer (W). Dirt or wax makes it smear and streak (S7). Fine arcs come from nicks in the rubber: 1-4 arcs, 0.2-0.5 mm wide, at a fixed radius on every stroke, beading at once (G).
2. **Pushed water.** The ridge is thicker toward the outer end, where the path is longer (W). At each reversal the blade leaves its ridge behind as a line. Beads from it run down, or back in the airflow. Some water slings off the outer end as a short fan of drops; a few drops fall from the arm onto clean glass (all G).
3. **Drops coming back.** Fresh hits are small, round, separate and evenly scattered. Old drops outside the sector are bigger, uneven, merged, with run tracks. The contrast makes a crisp sector edge, softest just ahead of the blade's return (G). In heavy rain at speed the pane is nearly wet again between strokes (W). Most aircraft wipers cannot keep a good view in heavy rain (S8).
4. **Faults, keep faint.** Chatter comes from the rubber sticking and slipping, dirty glass, a wrong blade angle, or rubber that has taken a set and will not flip over (S9, S10). It shows as bands across the stroke, often in one direction only. Lift from fast air makes it worse (S9). Suggest 5-10 % strength, more on a nearly dry pane (G).
5. **Helicopter details.** The Chinook has OFF/SLOW/MED/FAST/PARK. PARK is held until the blades reach the inboard edge; OFF stops them at once, wherever they are (S3). Army manuals for other aircraft forbid use on dry glass (S11). Collins lists the UH/MH-60 among its wiper aircraft and offers pilot/copilot synchronising (S12); whether the UH-60 has it is unknown. Take park place and in-step or mirrored motion from photos and film.
6. **Air.**
   - *Parked, rotor turning at flat pitch:* gravity rules, drops run down, with slight shivering (G).
   - *Hover:* downwash is near the 7-13 m/s where drops start to move, so they jitter and creep in changing directions. Air close under the hub is slower than the average figure (G).
   - *60-140 kt (31-72 m/s):* far above that range. Drops over about 1 mm streak up and back, few big ones survive, and the ridge line is blown off quickly (W from S4, S5). Slipstream lifts the blade, causing streaks, and many aircraft wipers have a speed limit (S8). No UH-60 limit found.

## Links

- S1 Wiper strip patent US 8186003, search excerpt only: https://image-ppubs.uspto.gov/dirsearch-public/print/downloadPdf/8186003
- S2 Water film and vibration under a wiper rubber, 2024: https://www.frontiersin.org/articles/10.3389/fmech.2024.1471045/full
- S3 CH-47 wiper check (does not say whether a "time" is one stroke or there-and-back): https://ch-47helicopters.tpub.com/TM-55-1520-240-T-3/css/TM-55-1520-240-T-3_592.htm ; PARK held to the inboard stop, excerpt only: https://chinookhelicopters.tpub.com/TM-55-1520-240-23-10/css/TM-55-1520-240-23-10_98.htm
- S4 Drops on a windscreen in airflow, simulation, 2024: https://mdpi.com/2076-3417/14/9/3763
- S5 Drops freed by wind and gravity, excerpt only: https://arxiv.org/pdf/2009.04059
- S6 Reversal noise band, excerpt only; the search did not tie the figure to one paper. Likely: https://issuu.com/irjet/docs/irjet-v6i10225
- S7 Streaks and smears, excerpt only: https://help.rainx.com/support/solutions/articles/19000173958-rain-x-expert-fit-conventional-blade-streaks-smears
- S8 SKYbrary, excerpt only (page refused the reader): https://skybrary.aero/articles/aircraft-rain-protection
- S9 Chatter patent, excerpt only: https://image-ppubs.uspto.gov/dirsearch-public/print/downloadPdf/5206969
- S10 GM chatter bulletin, excerpt only; one of these two: https://static.nhtsa.gov/odi/tsbs/2025/MC-11015215-0001.pdf , https://static.nhtsa.gov/odi/tsbs/2024/MC-11008000-0001.pdf
- S11 Dry glass caution, excerpt only: https://aviationandaccessories.tpub.com/TM-55-1510-219-10/css/TM-55-1510-219-10_64.htm
- S12 Collins wiper systems, excerpt only: https://www.rtx.com/collinsaerospace/what-we-do/industries/military-and-defense/exteriors/windshield-wiper-wash-system

Not read: the UH-60 operator's manual. The copies found were PDFs, or a web copy that refused access (403).
