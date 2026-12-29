# How water drips off aircraft: facts (helper A)

Marks: **[S]** stated by the linked source, read for this. **[S-]** seen only in a search result's extract, page not opened. **[C]** calculated here from the formula given. **[G]** guess. Units m, s, ml; drop size by radius R.
Water at 20 C: density 998 kg/m3, surface tension 0.0728 N/m, viscosity 1e-6 m2/s. Turning rotors: see rotor_facts.md.

## What B needs first

| | figure | mark |
|---|---|---|
| Capillary length | 2.7 mm | [S] 1 |
| Drip off a thin edge (1-3 mm) | 0.050-0.074 ml, R 2.3-2.6 mm | [C] a |
| Drip off a point (bolt, wire, antenna tip, 1-2 mm across) | 0.019-0.034 ml, R 1.7-2.0 mm | [C] a |
| Drip off a flat or rounded belly | 0.08-0.13 ml, R 2.6-3.1 mm; clean, well wetted skin up to about R 3.6 | [C] b |
| Water left hanging after the drop goes | 27-39 % of the pendant volume; it springs back and trembles | [C] a |
| Time to fill, 0.05 ml drop | 0.05 ml / flow: 0.01 ml/s 5 s; 0.05 ml/s 1 s; 0.25 ml/s 0.2 s | [C] |
| Neck, visible part | 10-25 ms, that is 1-2 frames at 60/s | [G] c |
| Drip turns to string | about 1.1-1.6 ml/s at one place (3-5 mm wide), some 20-30 drops a second | [C] d |
| Spacing by theory | 24 mm | [C] from [S] 2 |
| Falling speed (R 2.3 mm) | 2.4 m/s after 0.3 m, 4.2 after 1 m, 5.6 after 2 m, 6.5 after 3 m | [C] e |

## 1. Hanging drops

- Tate: weight = 2 pi r sigma, the ideal. [S] https://en.wikipedia.org/wiki/Stalagmometric_method Only part of that falls. Share by Harkins-Brown, x = r / V^(1/3):
  1 - 0.9121x - 2.109x^2 + 13.38x^3 - 27.29x^4 + 27.53x^5 - 13.58x^6 + 2.593x^7 (Lee-Chan-Pogaku fit, valid 0-1.2). The coefficients are from memory, not from an opened page; that such a fit exists is [S-] https://hal.inrae.fr/hal-03345528v1/document
- a) Result, wetted radius r -> volume, share, R:

| r mm | ml | share | R mm |
|---|---|---|---|
| 0.5 | 0.019 | 0.82 | 1.7 |
| 1 | 0.034 | 0.73 | 2.0 |
| 1.5 | 0.048 | 0.68 | 2.25 |
| 2 | 0.061 | 0.65 | 2.4 |
| 3 | 0.086 | 0.61 | 2.7 |
| 5 | 0.142 | 0.61 | 3.2 |

  A thin edge is treated as a round tip with the same wetted rim (edge thickness + 4-5 mm along it [G]).
- b) Flat underside: largest drop in balance (Young-Laplace, solved numerically) by contact angle of the skin: 110 deg (waxed) 0.033 ml; 87 deg (plain paint) 0.077 ml, hangs 5 mm; 70 deg 0.127 ml; 50 deg 0.20 ml, hangs 6 mm. This is what hangs just before it goes; what falls is smaller by an unknown share [G: 60-90 %]. [C]
- **A hanging drop is 4-6 mm tall, never longer.** Anything longer looks like an icicle. [C]
- Check from nature: drips off tulip-tree branches and leaves up to R 3.4 mm bare and 2.8 mm in leaf; under maize mostly R 1.6-2.9 mm, falling at 1.4-5 m/s. [S-] https://mediatum.ub.tum.de/doc/1542887/1542887.pdf (the search did not tie each figure to one page)
- Leaf drip size is set by contact angle; its spread by the length and width of the contact at the hanging place. So give each place its own size. [S-] https://agris.fao.org/search/es/records/65df7f194c5aef494fe2f3ea
- c) Time scale of the neck sqrt(rho R^3 / sigma) = 13 ms at R 2.3 mm. [C] Growth is slow, then it goes at once: over 90 % of the period looks like a still, slowly fattening bead. [G]
- Satellites: the thread between drop and stub breaks into one or several small drops of widely differing size. [S-] https://scilit.com/publications/64c9744305a3c11cbf146d26ba91c48d (viscous drops). For water: usually one, R 0.2-0.6 mm, following just above the main drop. [G]
- d) Clanet-Lasheras formula (from memory, not checked against the paper), tube 2 / 3 / 4 / 5 mm: 0.8 / 1.1 / 1.4 / 1.6 ml/s. [C] Back from string to drip happens at a lower flow than the way up, and near the limit some 10-15 drops come before the string stands. [S] https://arxiv.org/html/2507.06800v1 So use two limits, e.g. on at 1.4, off at 1.0 ml/s [G].
- String: breaks up after about 12 sqrt(rho r^3 / sigma) of travel time, 5-15 cm, into drops of about 1.9 string widths (as already in runoff_drops.py). [C]
- Free drops shiver: 43 Hz at R 2 mm, 31 Hz at R 2.5 mm. [C] sqrt(8 sigma / rho R^3) / 2 pi; the range 30-350 Hz for 5 to 1 mm is [S-] https://cecas.clemson.edu/~jsaylor/paperPdfs/jtech.v26.n11.pdf They flicker at that rate in a streak.

### Spacing
- 1: https://en.wikipedia.org/wiki/Capillary_length ; 2: wavelength 2 pi sqrt(2) x capillary length, wider on a slope: divided by sqrt(sin a), a from the vertical. [S] https://ar5iv.labs.arxiv.org/html/1503.02345
- Films under about 0.3 mm do not drip of themselves (silicone oil); with a slight tilt the drops wander, join and drip even so. [S] https://www.epfl.ch/labs/lfmi/projects/accomplished-projects/rayleigh-taylor/
- That is for an even film. On an aircraft the water arrives in a few rivulets, so the places are set by rivets, seams, dirt, low points and corners. Suggested: active places 3-30 cm apart, strongly uneven (log-normal, middle 8 cm), the flow between them differing by a factor of 10; 24 mm only as the closest two can be, and only in heavy rain. [G]
- Places stay put for minutes (the wet track feeds them); they change when two rivulets join. [G]

## 2. Water on the skin

- Contact angles: car panel unwaxed 87 deg, waxed 115 deg, after five washes 102 deg. [S-] a wax maker's patent; the search did not say which of https://image-ppubs.uspto.gov/dirsearch-public/print/downloadPdf/7393401 or .../9399722 or .../5962074. **No measured angle found for military paint, but a photo shows it:** a matt grey F-16 after rain is covered in small separate beads, thousands of them, with many narrow, nearly parallel cleared tracks running straight down the slope of the skin, a few cm apart. [photo P1] So matt paint beads too; angles for it 80 / 45 deg [G]. The table's last column (70/20) is for old, dirty skin [G]; it does also happen: P2.
- Largest bead that stays put (Furmidge, k = 0.75; k 0.5-0.9 [S] https://pmc.ncbi.nlm.nih.gov/articles/PMC12080332/ ), base width in mm [C], angles for paint partly [G]:

| slope | waxed 110/85 | gloss 87/55 | matt, dirty 70/20 |
|---|---|---|---|
| 5 deg | 9 | 14 | 21 |
| 15 deg | 5.4 | 8 | 12 |
| 45 deg | 3.2 | 5 | 7 |
| upright | 2.7 | 4 | 6 |

  Bigger ones run and take the small ones with them.
- An even film, 2.5 m of run: at 5 / 25 / 50 mm/h 0.27 / 0.47 / 0.59 mm on 3 deg slope; 0.11 / 0.18 / 0.23 mm on 60 deg. [C] h = (3 nu q / g sin a)^(1/3)
- On paint such thin films break into rivulets that leave at the trailing edge. [S-] https://saemobilus.sae.org/downloads/papers/2023-01-0792/Full%20Text%20PDF (in flight)
- Rivulets on plastic sheet (contact angle 70/35) meander above a critical flow; standing meanders seen at 1.08 and 1.40 ml/s, 32 deg slope. [S-] https://arxiv.org/abs/physics/0510089 One rivulet on a wing in ordinary rain carries less than that: it runs nearly straight, 3-8 mm wide [G].
- Which way: straight down the slope of the skin. Parked nose-up or level, a wing drains to the trailing edge, and along the edge to whichever end is lower (dihedral: root, anhedral: tip). Panel gaps and flap gaps catch and lead it sideways to their low end. A fuselage side runs round the belly by adhesion and drips along the lowest line or at any lip before it. The front half of a leading edge drips at its lowest line, but gets little: only what lands ahead of the crest. [G, geometry]
- Air presses water to a rounded edge: the larger the radius and the speed, the further it goes before leaving (car mirrors). [S-] https://saemobilus.sae.org/content/2024-01-5030

### After the rain
- Draining film, 2.5 m at 5 deg: 0.54 mm after 10 s, 0.31 after 30 s, 0.22 after 1 min, 0.10 after 5 min. Flow off the edge = 1420 t^-1.5 ml/s per metre: 3.1 at 1 min, 0.27 at 5 min, 0.10 at 10 min. [C] That is 61, 5 and 2 drops/s per metre; places run dry one after another rather than all slowing together [G].
- The film really stops at some 0.05-0.2 mm, held as beads: 0.05-0.2 litre per m2 that only evaporates. [G]
- So: brisk for 1-2 min, single drips 5-10 min, stragglers from seams, flaps and drains for up to 30 min. [G] One home owner's roof leak: 3-4 drops a minute, ended about 5 min after the rain. [S-] https://finehomebuilding.com/forum/roof-leak-playing-hide-and-seek

## 3. How much [C]

Plan area x rain. Typhoon wing 51.2 m2, span 10.95 m, length 15.96 m [S-] https://www.scribd.com/document/194518268/Eurofighter-Technical-Guide-2013 ; whole aircraft from above about 75 m2 [G]. UH-60: fuselage 15.27 m, width 2.36 m [S, M model] https://en.wikipedia.org/wiki/Sikorsky_UH-60_Black_Hawk ; about 45 m2 from above with tail and sponsons, no blades [G].

| | 5 mm/h | 25 mm/h | 50 mm/h |
|---|---|---|---|
| Typhoon wing, l/h | 256 | 1,280 | 2,560 |
| Typhoon whole, l/h | 375 | 1,875 | 3,750 |
| UH-60, l/h | 225 | 1,125 | 2,250 |
| Edge fed by 1 m of skin: ml/s per m | 1.4 | 6.9 | 13.9 |
| ... drops/s per m (0.05 ml) | 28 | 139 | 278 |
| Edge fed by 2.5 m | 3.5 / 69 | 17 / 347 | 35 / 694 |
| Edge fed by 4 m | 5.6 / 111 | 28 / 556 | 56 / 1,110 |

- With 12 places per metre and 2.5 m of skin: 5 mm/h 0.29 ml/s each, 6 drops a second: fast dripping. 25 mm/h 1.4 ml/s each: right at the string limit. 50 mm/h: strings at most places. So **light rain drips, 25 mm/h mixes, 50 mm/h strings**. [C on G]
- These are upper limits: all the water of the strip going to one edge, none lost at seams or by splashing.

## 4. Where parked aircraft drip

Photos looked at in the browser (small versions):
- P1 F-16, matt grey, after rain: beads and straight tracks on the upper skin, darker line along panel gaps. https://www.dvidshub.net/image/8950119/vipers-stand-ready-any-weather
- P2 **UH-60 on a rainy apron, seen from below the stabilator, close:** the underside is wet too: dark wet patches with ragged edges and many fine streaks running from front to rear edge, closest together outboard. So water does creep round the edges to the underside before it drips. No falling drop can be made out. https://www.dvidshub.net/image/8872262/soaring-higher-guard-pilots-training
- P3 UH-60L in rain, some 15 m off: skin dark and shiny, wet ground mirrors it; no drips to be seen. https://www.dvidshub.net/image/3951230/rain-shine
- P4 F-35s in rain, some 25 m off: wet ground, puddles, no drips to be seen. https://www.dvidshub.net/image/8289371/115th-fighter-wing-performs-flight-operations-rain ; the same on a ship: https://www.dvidshub.net/image/6361068/if-aint-raining
- P5 Chinooks and Black Hawk parked in rain, blades drooping far out: no drips to be seen, some 60 m. https://www.dvidshub.net/image/8320970/muir-ahp-rain
- P6 HH-60W in a rain chamber with 45 mph wind [S-]: a bright mist of rain and splash round the hull, no single drips to be seen. https://www.dvidshub.net/image/6165251/hh-60-rain-testing
- P7 Typhoon parked, dry, wet stains and puddles on the concrete near it; good for the shape of edges, tanks and doors. https://www.dvidshub.net/image/7636975/eurofighter-typhoons-raf-coningsby-stop-raf-mildenhall
- **From these: at 15 m and more nobody sees the drips of a parked aircraft in a still photo. Dark shiny skin and the mirror on the ground carry the look; drips belong to the last 5-10 m** (in motion perhaps a little further [G]).

No photo or video found that shows drips leaving an aircraft's edge, so the order below is reasoned, not observed.
- Control surfaces hold rain and let it go as a stream when the flaps move. [S-] https://www.flyingmag.com/?p=8162
- H-60: some airframes had no drain hole in one fitting, or it was closed by sealant; water then stands inside. [S-] https://maintenanceprocedures.tpub.com/TB-1-1520-237-20-207/TB-1-1520-237-20-2070002.htm
- Order of strength, by the area that feeds them [G]:
  Typhoon: 1 trailing edge of the wing, most at the flaperon ends and gaps; 2 wing root and the lowest line of the fuselage; 3 intake lower lip; 4 stores and pylons (water runs down the pylon, along the store, drips from its lowest line and its tail); 5 open gear doors' lower edges; 6 canard trailing edges and tips; 7 nozzle's lower rim; 8 wheels and struts, nearly none (they wet the ground at their foot).
  UH-60: 1 cabin side below the engine deck: door sill and the lower fuselage edge; 2 upper cowling edges and the gutter over the doors; 3 stabilator trailing edge; 4 blade tips: the blades droop, water runs outward and drips from the tip and the last part of the trailing edge, well clear of the fuselage; 5 blade roots and hub onto the deck (unseen); 6 stub wings or external stores; 7 tail boom's lowest line, tail wheel strut; 8 exhausts, refuelling probe tip, steps, antennas: single drips.
- One standing blade, about 8 m x 0.53 m (size from memory): 21 / 106 / 212 l/h at 5 / 25 / 50 mm/h = 5.9 / 29 / 59 ml/s in all. [C] Its section falls away more steeply than its droop, so most leaves along the two edges, more of it outboard; the tip gets some 10-20 %: about 0.6-1.2 ml/s at 5 mm/h (quick drips), strings above 10-15 mm/h. [G]

## 5. Air

- Pull of the wind on a hanging or falling drop of R 2.3 mm against its weight: 5 m/s 0.25; 10 m/s 1.0; 15 m/s 2.3; 20 m/s 4; 30 m/s 9. [C] 0.5 rho U^2 Cd A, Cd 0.5. So at 5 m/s drops lean about 14 deg, at 10 m/s they leave at 45 deg.
- Largest drop that survives (We = 12): 10 m/s any drip; 15 m/s R 1.6 mm; 20 m/s 0.9; 30 m/s 0.4; 45 m/s 0.18; 60 m/s 0.1 mm. [C] In the slower wake behind an edge real ones are perhaps two to three times larger [G].
- Beads lying on rough aluminium: 0.2 ml move below 7.9 m/s, 0.125 ml below 9.9 m/s, trembling at 15-66 Hz. [S] https://ar5iv.labs.arxiv.org/html/2105.03507
- With rising wind a 0.035 ml bead trembles, then slides by fits and starts, then runs. [S] https://uwaterloo.ca/fluid-mechanics-research-lab/research/water-droplet-shedding-turbulent-boundary-layer
- For the effect: under 5 m/s as parked, slanting; 5-12 m/s drops leave smaller and sooner, streaks on the skin turn aft; 12-25 m/s no hanging drops, short strings off trailing edges turning to spray within some 10-30 cm; over 30 m/s only a fine mist off the edge, invisible beyond some 20 m. [G]

## 6. Landing

- A drip of R 2.3 mm from 1 m: We 1,110, Re 19,300; from 2 m: We 1,980, Re 25,800. [C] Splash limit on a thin film We Oh^-0.4 = 2,100 + 5,880 H^1.44 (H film/drop; Cossali, from memory) = 2,300: ours are 14,000-25,000, **always a splash on wet ground**. [C]
- Dry, rough ground: small drops thrown out at once at the rim (prompt splash), no crown. Wet: crown. Deep water: crater, crown, then a central jet that may shed a drop. [S] https://en.wikipedia.org/wiki/Drop_impact
- Deep pool: crown widest at about 3 ms, highest at about 12 ms. [S-] https://arxiv.org/pdf/2302.02728 On a thin film: shorter, gone in 10-20 ms. [G] That is one frame at 60/s: show it as a flick, not as an animation.
- Sizes: wet patch or crown 20-30 mm across, spread 6 times the drop [C, We^(1/4)]; crown 5-10 mm tall; 5-20 secondary drops of R 0.1-0.5 mm, up to 5-20 cm high and 10-40 cm out. [G]
- Ring on standing water: runs out at 0.23 m/s or more, seen for about 0.5 s to 10-15 cm. [C speed: slowest wave on water; rest G]
- Dry concrete under a parked aircraft: dark spots 25-30 mm, joining to a dark line under the edge within minutes. While it rains the ground is wet anyway, and the drip line shows as a row of livelier splashes. [G]

## 7. How it looks

- Streak at 1/60 s = speed / 60: 4 cm after 0.3 m, 7 cm after 1 m, 9 cm after 2 m, 11 cm after 3 m; 1-2 mm in the first frame. [C] **Length must grow with the fall.**
- A drop covers each point of its streak for only size/speed = 1.1 ms of 16.7: a streak is about 12 % opaque after 0.3 m, 7 % after 1 m, 5 % after 2 m. [C] Same principle in https://ar5iv.labs.arxiv.org/html/2009.03683 [S]. A hanging drop is 100 % there: hanging beads are the plain part, falling ones faint.
- A drop shows about 165 deg of the scene, upside down: 94 % let through, 6 % mirrored. [S] same page. So its brightness is about the mean of its surroundings, sky included, whatever is right behind it: brighter than a dark hull, slightly darker than a bright sky. Before the sky it nearly vanishes; before a dark hull or shadow it shows best. [G from S]
- The hanging bead: bright low part (sky upside down, so the sky is at the BOTTOM), dark top, a tiny glint. [C, optics]
- Lamplight: only near the lamp's direction (seen against the lamp) strongly bright; the streak then breaks into dashes by the shivering, about one dash per 10-15 cm at 5 m/s. [C]
- Pixels, 1080 lines, 60 deg field: 4.6 mm is 4.3 px at 1 m, 0.9 at 5 m, 0.4 at 10 m, 0.07 at 60 m. [C] Beyond about 10 m only the sum shows: a faint, uneven veil under the edge, and the splashes. Fade by coverage, do not fatten.

## 8. Not found
- Any photo or video of drips leaving a parked aircraft; drip counts; a taxiing jet's drips. Videos were not watched.
- Measured contact angles of military topcoat (a report that has a section on it: https://apps.dtic.mil/sti/pdfs/ADA595229.pdf , PDF, not opened).
- Measured film thickness on a wing in rain (https://ntrs.nasa.gov/citations/19920012452 , the page has no figures).
- Measured secondary drops of a 4.6 mm drip on concrete, and drop sizes off a trailing edge against speed: the search service refused those searches, so sections 5 and 6 rest on formulas and guesses.
- The papers behind three formulas quoted from memory: the Lee-Chan-Pogaku fit, Clanet-Lasheras, Cossali.
- e) Fall computed with drag for a sphere, raised for flattening of large drops: terminal 9.2 m/s at R 2 mm, 9.9 at 2.5 mm; the usual measured value is about 9 (from memory).
