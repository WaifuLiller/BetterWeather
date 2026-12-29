# Turning helicopter rotors in rain: facts

Marks: [S] read in the source named; [R] only seen in a search result, page not opened; [C] worked out by rotor_sim.py or by hand; [K] textbook knowledge, no page read; [G] guess.
Three searches (drop break-up on blades, secondary break-up, spray in hover) were refused by the search service and one forum page (pprune) by its site. Those points rest on [K], [C] and Reference/drip_facts.md of the drips work.

## The machines
| | UH-60L | small (MH-6 like) |
|---|---|---|
| Disc across | 16.3 m (53.6 ft), 4 blades, chord 0.53 m [S1] | 8.3 m, 6 blades [K] |
| Tips | 221 m/s (725 ft/s), 258 rpm [S1] | 208 m/s [C] |
| Weight used | 9 t (the page's mission weight is 16,976 lb = 7.7 t) [S1] | 1.6 t [K] |
| Air through the disc in hover, sqrt(T / 2 rho A) | 13.1 m/s [C] | 10.8 m/s [C] |
| A blade passes every | 0.058 s | 0.021 s |

## The air
- Below the disc it speeds up, but measured streams never reach the ideal twice the speed at the disc [S3].
- Near the ground it turns outwards: fastest 1.7-1.8 R from the hub, at most 2.0-2.1 times the speed at the disc, 0.05-0.08 R over the ground [S2]; fading from about 1.4 R on [S3]. Here: up to 23 m/s for the UH-60 [C].
- Felt out to about three rotor diameters (FAA handbook, quoted on a forum) [S4]. A US Forest Service guide wants a Black Hawk well over 160 ft up for under 30 mph at the ground [R1].
- At 30 m/s forward the speed through the disc is down to 5.7 m/s (Glauert) and the stream trails behind: no spray [C].

## Water on the blade
- Drops meet the outer blade at up to 220 m/s and shatter (Weber number far over 12) [K]. Whatever leaves the tip at full speed is under 0.1 mm and stops within 0.3 m [C].
- The film runs aft with the air and outwards with the spin, leaving at the trailing edge and the tip [K].
- Blades meet about 9.5 % of the drops passing through the disc: 0.23 l/s at 50 mm/h [C]. As 0.12 mm mist that dims the view through the rim by 0.7 %, 4 % along its edge [C]: hardly to be seen.
- Rain costs little lift: propeller simulation, thrust -2.4 %, torque +2.2 % [S5].
- Starting and stopping is different: at 11 m/s at the tip 3 mm drops hold together and carry 7.5 m, at 22 m/s 1.5 mm and 7.3 m, at 33 m/s 0.65 mm and 3.6 m, at 55 m/s 0.23 mm and 1.1 m [C]. About 1.6 l stands on wet blades, for a film of 0.1 mm [G].

## Vapour at the tips
- The air in a tip vortex's core is colder by 2 to 8 K, depending on how fast it turns (0.22 to 0.44 of tip speed, [S6]) [C]. Fog shows where that passes the dew point, so in very damp air and hard pulls.
- Reported on a Mi-8 as short dashes on the retreating side in very humid air [S7]; tip vapour is known from the V-22 too [S8].
- Rain does not mean saturated air: 1-3 K short of the dew point is usual [G].

## What people see
| | Plain to the eye | Notes |
|---|---|---|
| Rain driven down, thinned and bent outwards under the disc | yes, against dark ground and in lamps | 12-16 m/s instead of 4-9, about half as dense, leaning some 50 degrees out near the ground at 2-3 R [C] |
| Spray off wet ground in low hover | yes, from every side | torn up at 0.9-2.05 R; coarse drops stay under 0.5 m, fine mist rises to 2-3 m [G] |
| Water flung off at start and stop | near by only, for seconds | |
| Vapour at the tips | seldom; photographs more than the eye | |
| Mist off the blades at full speed, a visible disc | hardly | not built |

- 5 mm/h: a slight bending and wisps over puddles. 25: clear bending in lamps, a low haze round a hover. 50: a haze over the ground at 1-3 R.
- Cockpit: longer, fewer, steeper streaks; in low hover haze low at the sides. The view ahead stays open.
- 10-50 m: bending and spray. 200 m: only the haze, and barely.
- Against a grey sky rain hardly shows at all at a 1/60 s shutter; it shows against dark things (reference renders). At night only what is in a lamp's beam shows, and there spray is brightest.

## Snow (not built)
Flakes follow the air nearly fully (fall about 1 m/s), so a rotor would swirl them much more than rain, and lying dry snow rises into a white-out in low hover [K]. The game's falling flakes should use RotorWash.At, and lying snow a cloud of its own.

## Sources
- S1 https://sikorskyarchives.com/home/sikorsky-product-history/helicopter-innovation-era/sikorsky-s-70a-uh-60l-black-hawk-family/
- S2 https://ntrs.nasa.gov/citations/20160006428
- S3 https://ntrs.nasa.gov/citations/20180007937
- S4 https://www.pilotsofamerica.com/community/goto/post?id=1677701
- S5 https://www.mdpi.com/2226-4310/12/11/975
- S6 NASA report 20030071256, https://ntrs.nasa.gov/citations/20030071256
- S7 https://www.metabunk.org/goto/post?id=213403
- S8 https://en.wikipedia.org/wiki/Wingtip_vortices
- R1 https://www.fs.usda.gov/t-d/programs/wfcs/pubs/pdfpubs/user_gd/ug-15.pdf
