// Canopy Rain: water on the canopy glass, drawn over the cockpit view.
// Pass 0 draws the canopy's glass meshes again. The wet glass is misted: it blurs and hazes the view, and lights bloom
// through it. The water cuts clear through the mist: irregular drops, running rivulets that wiggle back in the airflow,
// clinging beads and a fine speckle of tiny droplets. Each drop is a little lens with a sharp, upside-down picture of
// what is behind it (read from a copy of the frame), a dark outline where light is caught inside it, and a glint.
// Pass 1 copies the frame for that (clamped, so the game's infinitely bright points cannot spread through the blur).
Shader "CanopyRain/Glass"
{
    Properties
    {
        _MainTex ("Frame", 2D) = "black" {}
        _CanopyRainShader65 ("Version marker (must match CanopyRain)", Float) = 1
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }

        CGINCLUDE
        #include "UnityCG.cginc"
        #include "RotorRain.cginc"

        sampler2D _RainScene;       // the frame behind the glass, with blurred levels
        float4 _RainScreen;         // xy: frame size in pixels, zw: one over it
        float4x4 _RainAircraft;     // world -> aircraft space (x right, y up, z forward)
        float4 _RainCanopy;         // xyz: canopy axis point (aircraft space, below the glass), w: metres per radian round it
        float4 _RainState;          // x: rain now (0..1), y: water on the glass (0..1), z: distance the water has run back (m), w: airspeed factor (0..1)
        float4 _RainLook;           // x: drop size scale, y: refraction strength, z: cloud mist (0..1), w: life clock
        float4 _RainMist;           // x: how misted wet glass gets (0..1), y: haze brightness, z: how far it has misted over (0..1, as the water)
        float4 _RainAir;            // xyz: the air's motion past the aircraft (world, m/s), w: airspeed
        float4 _RainHit;            // xyz: the rain's motion relative to the aircraft (world, m/s)
        float4 _RainSun;            // xyz: direction towards the sun, w: glint strength
        float4 _RainSunColor;
        float4 _RainAmbient;        // sky light, for the drops' edges

        // The shelter map (RainShelter): how high up the rain is stopped by roofs, round the camera.
        sampler2D _RainCover;
        float4 _RainCoverAt;        // xy: local -> map offset (wrapped), z: local height of global zero, w: map size (m), 0: no map
        float4 _RainCoverSlant;     // xy: the rain's slant (m across per m up), z: reference height (local), w: how much rain blows in under edges (0..1)
        float4 _RainCoverEye;       // xy: the map's middle (local), z: half its size

        // 1 where rain reaches a point, 0 under cover.
        float RainReaches(float3 p)
        {
            if (_RainCoverAt.w <= 0.0) return 1.0;
            float2 q = p.xz - _RainCoverSlant.xy * (p.y - _RainCoverSlant.z);
            float2 d = abs(q - _RainCoverEye.xy);
            if (max(d.x, d.y) > _RainCoverEye.z) return 1.0;
            // By the four cells round it, so that a roof's edge is a smooth line. RainShelter.Reaches does the same for the glass.
            float cells = 128.0;
            float2 c = (q + _RainCoverAt.xy) / _RainCoverAt.w * cells - 0.5, f = frac(c), at = (floor(c) + 0.5) / cells;
            float under = p.y - _RainCoverAt.z + 0.25, e = 1.0 / cells;
            float4 open = float4(under > tex2Dlod(_RainCover, float4(frac(at), 0.0, 0.0)).r, under > tex2Dlod(_RainCover, float4(frac(at + float2(e, 0.0)), 0.0, 0.0)).r,
                under > tex2Dlod(_RainCover, float4(frac(at + float2(0.0, e)), 0.0, 0.0)).r, under > tex2Dlod(_RainCover, float4(frac(at + e), 0.0, 0.0)).r);
            return lerp(lerp(open.x, open.y, f.x), lerp(open.z, open.w, f.x), f.y) > 0.5 ? 1.0 : 0.0;
        }

        // The share of the rain that gets to a point: all of it in the open; under a roof what gusts blow in past its edge, less the
        // further in (RainShelter.Share does the same for the glass).
        float RainBlown(float3 p)
        {
            if (RainReaches(p) > 0.5) return 1.0;
            float cells = 128.0, e = 1.0 / cells;
            float2 c = (p.xz - _RainCoverSlant.xy * (p.y - _RainCoverSlant.z) + _RainCoverAt.xy) / _RainCoverAt.w * cells - 0.5, f = frac(c), at = (floor(c) + 0.5) / cells;
            float4 g = float4(tex2Dlod(_RainCover, float4(frac(at), 0.0, 0.0)).g, tex2Dlod(_RainCover, float4(frac(at + float2(e, 0.0)), 0.0, 0.0)).g,
                tex2Dlod(_RainCover, float4(frac(at + float2(0.0, e)), 0.0, 0.0)).g, tex2Dlod(_RainCover, float4(frac(at + e), 0.0, 0.0)).g);
            return lerp(lerp(g.x, g.y, f.x), lerp(g.z, g.w, f.x), f.y) * _RainCoverSlant.w;
        }

        // The lamps round the camera (RainLamps): what they shine on a point in the air.
        float4 _RainLampAt[8];      // xyz: place, w: range (m)
        float4 _RainLampIs[8];      // rgb: light, w: cosine of a spot's half angle (-2: shines all round)
        float4 _RainLampTo[8];      // xyz: the way a spot points, w: one over how fast its edge fades
        float _RainLamps;
        float _RainLampOwn[8];      // 1: its mod draws its beam in the air by itself

        // Its light at p, without the falling off with distance squared.
        float3 Beam(int i, float3 p, float d2, float3 from)
        {
            float q = d2 / max(_RainLampAt[i].w * _RainLampAt[i].w, 1e-3), edge = saturate(1.0 - q * q);
            float cone = saturate((dot(from, _RainLampTo[i].xyz) - _RainLampIs[i].w) * _RainLampTo[i].w);
            return _RainLampIs[i].rgb * (edge * edge * cone * cone);
        }
        float3 Lamplight(float3 p)
        {
            float3 sum = 0.0;
            for (int i = 0; i < (int)_RainLamps; i++)
            {
                float3 d = p - _RainLampAt[i].xyz;
                float d2 = max(dot(d, d), 0.25);
                sum += Beam(i, p, d2, d / sqrt(d2)) / d2;
            }
            return min(sum, 60.0);
        }

        float hash12(float2 p)
        {
            float3 p3 = frac(float3(p.xyx) * 0.1031);
            p3 += dot(p3, p3.yzx + 33.33);
            return frac((p3.x + p3.y) * p3.z);
        }

        float3 hash33(float3 p3)
        {
            p3 = frac(p3 * float3(0.1031, 0.1030, 0.0973));
            p3 += dot(p3, p3.yxz + 33.33);
            return frac((p3.xxy + p3.yxx) * p3.zyx);
        }

        float Noise(float2 p)
        {
            float2 i = floor(p), f = frac(p);
            float2 w = f * f * (3.0 - 2.0 * f);
            return lerp(lerp(hash12(i), hash12(i + float2(1, 0)), w.x), lerp(hash12(i + float2(0, 1)), hash12(i + 1.0), w.x), w.y);
        }

        // Where on the glass a point is, in metres: u round the canopy, v along the airflow (front to back, up the
        // windscreen). The water runs towards +v.
        float2 Surface(float3 world)
        {
            float3 p = mul(_RainAircraft, float4(world, 1.0)).xyz - _RainCanopy.xyz;
            return float2(atan2(p.x, p.y) * _RainCanopy.w, -p.z + p.y * 0.6);
        }

        // One drop in its cell: an irregular blob (a circle pushed about by noise, as drops merge and wet the glass
        // unevenly). d: offset from its centre, in cell widths. x: height, yz: slope, w: radius in cell widths.
        float3 Blob(float2 d, float size, float2 warpAt, float seed)
        {
            float2 warp = float2(Noise(warpAt * 3.1 + seed), Noise(warpAt * 3.1 + seed + 17.0)) - 0.5;
            d += warp * size * 0.2;                 // nearly round, as real beads are
            float h = saturate(1.0 - dot(d, d) / (size * size));
            return float3(h, d / size);
        }

        // Drops running back in the airflow, each column at its own stick-slip pace, stretched into teardrops at speed.
        // Parked, they sit, appear and dry. x: height (0..1), yz: slope (-1..1), w: drop radius (m).
        float4 RunningDrops(float2 uv, float cell, float density, float travel, float stretch, float clock, float seed)
        {
            float2 cs = float2(cell, cell * 2.0);
            float2 a = uv / cs;
            float col = floor(a.x);
            float3 cr = hash33(float3(col, seed, 1.0));
            float run = travel / cs.y * (0.6 + 0.8 * cr.x);
            run += 0.3 * sin(run * 1.3 + cr.y * 6.283) * saturate(stretch);
            a.y -= run + cr.z * 37.0;
            float2 id = floor(a);
            float2 f = frac(a) - 0.5;
            float3 r = hash33(float3(id, seed));
            float life = clock * (0.05 + 0.1 * r.z) + r.x;
            float present = step(hash12(id + floor(life) * 3.71 + seed), density);
            float fade = smoothstep(0.0, 0.1, frac(life)) * smoothstep(1.0, 0.75, frac(life));

            float size = lerp(0.1, 0.36, r.y * r.y);                              // in cell widths
            float2 d = (f - (r.xy - 0.5) * float2(0.6, 0.5)) * float2(1.0, 2.0);
            float e = 1.0 + stretch;
            d.y /= d.y < 0.0 ? e * 1.8 : e;                                       // a longer tail than nose
            float3 b = Blob(d, size, id + f, seed);
            return float4(saturate(b.x - (1.0 - fade)) * present, b.yz, size * cell);   // fading drops shrink, not just thin
        }

        // Rivulets: thin streams that run the length of the glass in the airflow (and sit as wet lines when parked),
        // wiggling as they go and broken into lengths that move back. They wipe clear lines through the mist.
        float4 Rivulets(float2 uv, float cell, float density, float travel, float clock, float seed)
        {
            float colW = cell * 1.6;
            float x = uv.x / colW;
            float col = floor(x);
            float3 r = hash33(float3(col, seed, 5.0));
            float present = step(r.x, density);
            float v = (uv.y - travel * (0.7 + 0.6 * r.y)) / cell;
            float wander = (Noise(float2(v * 0.35, col * 1.7 + seed)) - 0.5) * 0.7 + sin(v * 1.9 + r.z * 6.283) * 0.06;
            float centre = 0.5 + (r.z - 0.5) * 0.3 + wander;
            float width = lerp(0.03, 0.08, Noise(float2(v * 0.8, col + 3.0))) ;
            float dx = frac(x) - centre;
            float lane = saturate(1.0 - abs(dx) / width);
            // Lengths of stream with gaps, which slowly change.
            float pieces = smoothstep(0.42, 0.55, Noise(float2(v * 0.06, col * 3.1 + floor(clock * 0.05 + r.y) * 13.0)));
            float h = lane * present * pieces;
            return float4(h * 0.85, dx / width, 0.0, width * colW);
        }

        // Clinging beads: pop up where rain hits, creep back in the airflow and dry or blow off.
        float4 Beads(float2 uv, float cell, float density, float travel, float clock, float seed)
        {
            float2 a = uv / cell;
            a.y -= travel / cell * 0.05;   // beads cling: they barely creep, the running drops and rivulets carry the flow
            float2 id = floor(a);
            float2 f = frac(a) - 0.5;
            float3 r = hash33(float3(id, seed));
            float life = clock * (0.1 + 0.25 * r.z) + r.x;
            float present = step(hash12(id + floor(life) * 5.13 + seed), density);
            float fade = smoothstep(0.0, 0.12, frac(life)) * smoothstep(1.0, 0.7, frac(life));   // grow in and shrink away, no popping
            float3 r2 = hash33(float3(id, seed + 7.0));
            float size = lerp(0.05, 0.36, r2.x * r2.x * r2.x);                     // mostly small, the odd big one
            float2 d = f - (r2.yz - 0.5) * (1.0 - size * 2.0);                     // anywhere in its cell
            float3 b = Blob(d, size, id + f, seed);
            return float4(saturate(b.x - (1.0 - fade)) * present, b.yz, size * cell);   // fading drops shrink, not just thin
        }

        // The simulated water (RainSim): a repeating tile of glass in flow space (the water runs to +y), each texel the
        // height of the drop over it (0..1 of its own dome) and that drop's contact radius in mm.
        sampler2D _RainDrops;
        sampler2D _RainTracks;      // the wet tracks runners leave: 1 fresh, thinning to 0
        float4 _RainTile;           // x: tile size (m), y: 1 / size, z: one texel in tile coordinates, w: 1 when simulated

        // x: height (0..1), yz: slope (-1..1, as the procedural layers), w: drop radius (m).
        float4 SimWater(sampler2D drops, sampler2D tracks, float2 q, float scale)
        {
            float2 t = q / scale * _RainTile.y;
            float e = _RainTile.z;
            float2 c = tex2Dlod(drops, float4(t, 0.0, 0.0)).rg;
            float hx = tex2Dlod(drops, float4(t + float2(e, 0.0), 0.0, 0.0)).r - tex2Dlod(drops, float4(t - float2(e, 0.0), 0.0, 0.0)).r;
            float hy = tex2Dlod(drops, float4(t + float2(0.0, e), 0.0, 0.0)).r - tex2Dlod(drops, float4(t - float2(0.0, e), 0.0, 0.0)).r;
            float a = max(c.g, 0.05) * 0.001 * scale;                          // contact radius on the glass (m)
            float2 grad = float2(hx, hy) / (2.0 * e * _RainTile.x * scale);    // height per metre
            float2 slope = -grad * a * 0.5;                                    // h = 1 - (d/a)^2, so d/a = -grad a / 2
            float len = length(slope);
            slope *= len > 1.0 ? 1.0 / len : 1.0;
            float4 w = float4(c.r, slope, a);

            // A track: a thin stream behind its drop, which breaks into beads as it thins.
            float wet = tex2Dlod(tracks, float4(t, 0.0, 0.0)).r;
            if (wet > 0.02)
            {
                float h = wet - (1.0 - wet) * 1.5 * Noise(q * 520.0 / scale);
                if (h * 0.9 > w.x)
                {
                    float2 g = float2(tex2Dlod(tracks, float4(t + float2(e, 0.0), 0.0, 0.0)).r - tex2Dlod(tracks, float4(t - float2(e, 0.0), 0.0, 0.0)).r,
                        tex2Dlod(tracks, float4(t + float2(0.0, e), 0.0, 0.0)).r - tex2Dlod(tracks, float4(t - float2(0.0, e), 0.0, 0.0)).r);
                    float2 s = -g / (2.0 * e * _RainTile.x * scale) * 0.0004 * scale;
                    float l = length(s);
                    w = float4(h * 0.9, s * (l > 1.0 ? 1.0 / l : 1.0), 0.0008 * scale);
                }
            }
            return w;
        }

        // Glass that lies nearly level (LevelGlass): water that hardly anything drives, in a tile of its own that stays where it is on the glass.
        sampler2D _RainLevelDrops, _RainLevelTracks;
        float4 _RainFelt;           // xyz: the way gravity is felt in the aircraft (its space), slowly followed, w: how far that tile shows (0..1)

        // Where the glass's outer face lies (GlassEdges, laid out by FrostPlace): xyz: from _FrostAt, w: 1 where there is glass.
        sampler2D _RainOutside;

        // It is laid by the way the glass slopes on the aircraft (n: straight out of it): outward on both sides, else to the front or back.
        float4 LevelWater(float2 uv, float3 n, bool sides, float scale)
        {
            float2 d = sides ? float2(n.x < 0.0 ? -1.0 : 1.0, 0.0) : float2(0.0, n.z < 0.0 ? 1.0 : -1.0), side = sides ? float2(0.0, 1.0) : float2(1.0, 0.0);
            float4 w = SimWater(_RainLevelDrops, _RainLevelTracks, float2(dot(uv, side), dot(uv, d)) + (sides ? 0.17 : 0.31) + d.yx * 0.11, scale);
            w.yz = w.y * side + w.z * d;
            return w;
        }

        // Where the glass is wet (Downpour), seen from above in aircraft space: x: how wet the rain has it, 0 dry; y: how much of the
        // water off a roof's edge lies on it.
        sampler2D _RainGlass;
        float4 _RainGlassAt;        // xyz: the map's middle (aircraft space), w: 1 when there is one
        float4 _RainPourRun;        // x: how far that water has run (m), y: 1 when there is any, zw: the rain's slant (aircraft x, z, m across per m up)
        float2 Poured(float3 world, float2 uv)
        {
            if (_RainGlassAt.w < 0.5) return float2(1.0, 0.0);
            float3 p = mul(_RainAircraft, float4(world, 1.0)).xyz - _RainGlassAt.xyz;
            float2 at = p.xz - _RainPourRun.zw * p.y + (float2(Noise(uv * 14.0), Noise(uv * 14.0 + 31.0)) - 0.5) * 0.16;
            return tex2Dlod(_RainGlass, float4(at / float2(3.0, 6.0) + 0.5, 0.0, 0.0)).rg;
        }
        // Thin streams running off, each as its own share of the water lasts; they narrow as they run dry.
        float4 Streams(float2 q, float cell, float much, float seed)
        {
            float x = q.x / cell, col = floor(x);
            float3 r = hash33(float3(col, seed, 5.0));
            float left = saturate((much - r.x) * 5.0);
            float v = q.y - _RainPourRun.x * (0.35 + 0.4 * r.y);
            float centre = 0.5 + (r.z - 0.5) * 0.4 + (Noise(float2(v * 16.0, col * 1.7 + seed)) - 0.5) * 0.4;
            float width = lerp(0.05, 0.11, Noise(float2(v * 34.0, col + 3.0))) * (0.4 + 0.6 * left);
            float dx = (frac(x) - centre) / width;
            float pieces = smoothstep(0.30, 0.42, Noise(float2(v * 5.0, col * 3.1 + seed)));
            return float4(saturate(1.0 - dx * dx) * pieces * step(0.001, left), clamp(dx, -1.0, 1.0), 0.0, width * cell);
        }
        // Fat drops where it lands, which shrink away or run off soon after.
        float4 Splats(float2 q, float cell, float much, float seed)
        {
            float2 a = q / cell, id = floor(a), f = frac(a) - 0.5;
            float3 r = hash33(float3(id, seed));
            float left = saturate((much - r.z) * 4.0), size = lerp(0.14, 0.38, r.x * r.x) * (0.5 + 0.5 * left);
            float3 b = Blob(f - (r.xy - 0.5) * (1.0 - size * 2.0), size, id + f, seed);
            return float4(b.x * step(0.001, left), b.yz, size * cell);
        }

        // Turns glass coordinates by an angle, so each layer's cells lie on their own slant and no grid lines up.
        float2 Turn(float2 p, float a)
        {
            float c = cos(a), s = sin(a);
            return float2(c * p.x - s * p.y, s * p.x + c * p.y);
        }

        // All the water layers for one flow direction phi (radians on the glass, 0 = +u): the glass coordinates are
        // turned so the water runs along +y, and the drops' slopes are turned back. Largest feature wins.
        // Coverage is uneven: drifting patches of wetter and drier glass, at two scales.
        float4 Water(float2 uv, float phi, float scale, float wet, float rain, float speed, float stretch, float hits,
            float travel, float clock, float sector, float2 poured, float4 wiped)
        {
            float2 d = float2(cos(phi), sin(phi));
            float2 side = float2(d.y, -d.x);
            float2 q = float2(dot(uv, side), dot(uv, d)) + (sector - 16.0 * floor(sector / 16.0)) * 11.3;   // own pattern per direction
            float2 drift = float2(0.0, travel * 0.1) + clock * float2(0.013, 0.021);
            float patch = Noise(q * 2.3 / scale + drift) * 0.65 + Noise(q * 9.1 / scale - drift * 1.7) * 0.35;
            float many = lerp(0.15, 1.7, smoothstep(0.2, 0.8, patch));
            float4 w, b;
            if (_RainTile.w > 0.5)
            {
                // The simulated drops (they land, cling, merge and run) and the tracks they leave.
                w = 0.0;
                [branch] if (wiped.x < 1.0) w = SimWater(_RainDrops, _RainTracks, q, scale);
                w.x -= wiped.x;                                              // where a wiper's own patch or level glass has the water they shrink away
            }
            else
            {
                w = RunningDrops(q, 0.014 * scale, saturate(wet * lerp(0.6, 0.25, speed) * many) * hits, travel, stretch, clock, 1.0);
                b = Rivulets(q, 0.014 * scale, saturate(wet * lerp(0.22, 0.45, speed) * many), travel, clock, 4.0);
                if (b.x > w.x) w = b;
                // Beads on slanted cells; their slope is turned back to the glass.
                b = Beads(Turn(q, 0.61), 0.006 * scale, saturate((wet * 0.5 + rain * 0.1) * many * (1.0 - 0.85 * speed)) * hits, travel * 0.35, clock * (1.0 + 0.5 * speed), 2.0);
                b.yz = Turn(b.yz, -0.61);
                if (b.x > w.x) w = b;
                b = Beads(Turn(q + 0.37, -0.93), 0.0028 * scale, saturate((wet * 0.4 + rain * 0.15 + _RainLook.z * 0.6) * many * (1.0 - 0.5 * speed)) * hits, travel * 0.25, clock * (1.0 + 0.5 * speed), 3.0);
                b.yz = Turn(b.yz, 0.93);
                if (b.x > w.x) w = b;
            }
            b = Beads(Turn(q + 0.71, 1.37), 0.0014 * scale, saturate((wet * 0.5 + _RainLook.z * 0.7) * lerp(0.5, 1.3, patch) * (_RainTile.w > 0.5 ? 0.35 : 1.0)), travel * 0.15, clock * (1.0 + 0.5 * speed), 6.0);
            b.yz = Turn(b.yz, -1.37);
            b.x -= wiped.y;
            if (b.x > w.x) w = b;
            w.x = saturate(w.x - (1.0 - poured.x) * (1.0 - poured.x));       // where it is dry or drying the drops shrink away
            poured.y *= 1.0 - wiped.y;
            if (poured.y > 0.004)
            {
                b = Streams(q, 0.045 * scale, poured.y * 0.55, 21.0);
                if (b.x > w.x) w = b;
                b = Splats(Turn(q, 0.43), 0.013 * scale, poured.y * 0.35, 23.0);
                b.yz = Turn(b.yz, -0.43);
                if (b.x > w.x) w = b;
            }
            w.yz = w.y * side + w.z * d;
            return w;
        }

        // From the Render Lab mod's rays, when it runs: the world all round the pilot by direction (the whole sphere folded on a
        // square), and in the other's alpha where the screen shows the world and not the cockpit.
        sampler2D _RlRound, _RlPane;
        float _RlRoundOn;
        float3 Round(float3 d, float lod)
        {
            d /= abs(d.x) + abs(d.y) + abs(d.z);
            float2 f = d.y >= 0.0 ? d.xz : (1.0 - abs(d.zx)) * (d.xz >= 0.0 ? 1.0 : -1.0);
            return tex2Dlod(_RlRound, float4(f * 0.5 + 0.5, 0.0, lod)).rgb;
        }

        // ---- Star crystals, after Libbrecht's photographs (SnowCrystals.com) ----
        // An ice blade from the origin along u, v (>= 0) across: half-width foot at its root swelling to w, its end cut by facets
        // (cut = sine of the facets' angle to the blade: 0.866 blunt as a crystal's corner, 0.2 a needle point).
        float StarBlade(float u, float v, float reach, float foot, float w, float cut)
        {
            float wide = lerp(foot, w, saturate(u / max(reach * 0.6, 1e-3)));
            return max(max(v - wide, cut * (u - reach) + sqrt(1.0 - cut * cut) * v), -u - w);
        }
        // A hexagonal plate with a corner along u.
        float StarPlate(float u, float v, float r)
        {
            u = abs(u); return max(0.8660254 * u + 0.5 * v, v) - r * 0.8660254;
        }
        // A white line of half-width h at distance v from its middle, dimmed instead of broken up when thinner than a pixel.
        float StarLine(float v, float h, float wide)
        {
            float soft = max(wide, h);
            return saturate((h - v) / soft + 0.5) * saturate(2.0 * h / soft);
        }
        float Star(float2 p, float3 make, float wide, out float rib, out float fill)
        {
            rib = 0.0; fill = 0.7;
            float len = length(p);
            float best = max(len - 1.0, wide);
            if (len <= max(1.05, 1.0 + 0.5 * wide))
            {
                float m = saturate(make.x / 0.78);
                float3 own = hash33(float3(make.y * 91.7, make.z * 57.3, make.x * 73.1) + 1.7);   // more numbers for this flake
                // What kind: ferns, then dendrites with ever fewer and broader branches, then simple stars.
                float fern = 1.0 - smoothstep(0.34, 0.5, m), plain = smoothstep(0.8, 0.86, m), broad = smoothstep(0.42, 0.8, m);

                // Into the nearest arm's frame: x along it, y across it.
                float turn = len > 1e-5 ? atan2(p.y, p.x) / 1.0471976 : 0.0, k = floor(turn + 0.5), a = (turn - k) * 1.0471976;
                k -= 6.0 * floor(k / 6.0);
                float2 q = len * float2(cos(a), sin(abs(a)));
                float3 arm3 = hash33(float3(k * 7.1 + (a < 0.0 ? 3.3 : 0.0), make.y * 61.0, make.z * 83.0) + 0.9);  // of this side of this arm
                float armLuck = hash12(float2(k * 5.3 + 0.7, own.x * 47.0));
                float size = 1.0 - 0.05 * armLuck - (armLuck > 0.965 ? 0.16 : 0.0);          // now and then an arm is stunted
                float gap = q.x * 0.5 - q.y * 0.8660254;                                    // to the middle line between two arms
                float hexa = dot(q, float2(0.8660254, 0.5));                                // to the facets of the middle plate
                q /= size; wide /= size;

                float cut = lerp(lerp(0.2, 0.3, own.y), lerp(0.3, 0.866, own.y), 1.0 - fern);
                float w = lerp(lerp(lerp(0.028, 0.055, make.z), 0.019, fern), lerp(0.035, 0.085, make.z), plain);
                float knob = (1.0 - fern) * smoothstep(0.45, 0.57, own.z - 0.2 * plain) * lerp(0.07, 0.17, frac(own.z * 7.0));   // plates on the ends
                float core = lerp(0.05, lerp(0.08, lerp(0.32, 0.18, plain), own.x * own.x), 1.0 - fern * 0.7);

                // The arm.
                best = StarBlade(q.x, q.y, 1.0, w * lerp(0.8, 0.45, plain), w, knob > 0.0 ? 0.866 : lerp(cut, cut * 0.6, plain * step(0.5, make.y)));
                if (knob > 0.0) best = min(best, StarPlate(q.x - 1.0 + knob, q.y, knob));
                rib = StarLine(q.y, lerp(0.012, 0.009, fern), wide) * smoothstep(1.0, 0.9, q.x);

                // Its branches, each parallel to the neighbouring arm.
                float step_ = lerp(lerp(0.12, 0.27, broad) * lerp(0.85, 1.15, make.y), lerp(0.055, 0.09, make.y), fern);
                float slope = lerp(lerp(0.6, 1.0, own.x), lerp(0.5, 1.05, own.x), fern), wild = lerp(0.18, 0.55, fern);
                float near = lerp(0.86, lerp(0.6, 0.95, own.y), fern), few = lerp(1.0, own.x > 0.45 ? 0.3 * own.x : 0.0, plain);   // how full; most simple stars have no more than stubs
                float foot = q.x - q.y * 0.57735, cell = floor(foot / step_), twigs = 1.0, twigRib = 0.0;
                for (int i = 0; i < 2; i++)
                {
                    float n = cell + (frac(foot / step_) > 0.5 ? i : -i);
                    float3 luck = hash33(float3(n * 3.7, own.y * 71.0, own.z * 37.0) + 2.3);                         // the same on all arms
                    float3 odd = frac(luck.yzx * 17.0 + arm3 + n * float3(0.618, 0.414, 0.732));                     // and what differs
                    luck = lerp(luck, odd, wild);
                    float at = (n + 0.5 + (luck.x - 0.5) * lerp(0.35, 0.6, fern)) * step_;
                    float reach = min(at * near, (1.0 - at) * slope) * few * (1.0 - 0.7 * luck.y * lerp(luck.y, 1.0, 0.5 * fern)) * smoothstep(core * 0.8, core + 0.1, at);
                    float thick = min(step_ * lerp(lerp(0.16, 0.26, luck.z), lerp(0.22, 0.46, luck.z), fern), 0.05);
                    if (reach > thick * 1.2 && at < 0.97)
                    {
                        float2 r = float2(q.x - at, q.y);
                        float u = dot(r, float2(0.5, 0.8660254)), v = abs(dot(r, float2(0.8660254, -0.5)));
                        float d = StarBlade(u, v, reach, thick * 0.6, thick, cut);
                        if (fern < 1.0)
                        {
                            // Side branches on it, and a plate on its end.
                            float s = lerp(0.075, 0.12, make.z), c = (floor((u - v * 0.57735) / s) + 0.5) * s, r2 = min(step_ * 0.55, (reach - c) * 0.7);
                            if (c > 0.05 && r2 > 0.02)
                                d = min(d, StarBlade(dot(float2(u - c, v), float2(0.5, 0.8660254)), abs(dot(float2(u - c, v), float2(0.8660254, -0.5))), r2, 0.012, 0.02, cut));
                            float r3 = min(knob * 0.75, reach * 0.4);
                            if (r3 > 0.0) d = min(d, StarPlate(u - reach + r3, v, r3));
                        }
                        if (d < twigs) { twigs = d; twigRib = StarLine(v, thick * 0.25, wide) * smoothstep(reach, reach * 0.8, u); }
                    }
                }
                // Branches finer than a pixel become an even haze of the same shape.
                float blur = smoothstep(0.35, 0.75, wide / step_);
                if (blur > 0.0)
                {
                    float far = max(min(foot * near, (1.0 - foot) * slope) * few * 0.75, 0.0), t = q.y * 1.1547;
                    float env = max((t - far) * 0.7, core - foot), thin = lerp(0.65, 0.35, saturate(t / (far + 1e-3)));   // thinner outwards
                    twigs = lerp(twigs, max(env, wide * (0.5 - thin * saturate(0.5 - env / wide))), blur);
                    twigRib = lerp(twigRib, 0.25, blur);
                }
                if (few <= 0.0) twigs = 1.0;
                if (twigs < best) { best = twigs; rib = max(rib, twigRib * 0.8); }
                best = max(best * size, 0.012 - gap);                                       // arms never grow together
                wide *= size;

                // The plate in the middle, with a ring where it paused.
                float mid = hexa - core * 0.8660254;
                if (mid < 0.0) rib = max(rib, 0.6 * StarLine(abs(mid + core * 0.35), 0.008, wide));
                best = min(best, mid);
                // Bevelled edges.
                rib = max(rib, 0.65 * (1.0 - fern) * StarLine(abs(best + 0.012), 0.006, wide));
                fill = lerp(0.66, 0.8, fern);
            }
            return best;
        }

        // A thin line x away from its middle and h half as thick; thinner than a pixel it gets fainter instead of flickering.
        float PlateLine(float x, float h, float wide)
        {
            float soft = max(h, wide * 0.75);
            return h / soft * (1.0 - smoothstep(soft * 0.35, soft + wide * 0.35, abs(x)));
        }

        // Distance to a hexagon with a corner along x, r from its middle to a corner (q.y never negative).
        float PlateHex(float2 q, float r)
        {
            return max(abs(q.x) * 0.8660254 + q.y * 0.5, q.y) - r * 0.8660254;
        }

        // Plates: plain hexagons, sectored ones, stars with broad flat arms, and plates that had begun to branch at the corners.
        // After photographs by K. Libbrecht (SnowCrystals.com).
        float Plate(float2 p, float3 make, float wide, out float rib, out float fill)
        {
            float kind = saturate((make.x - 0.78) / 0.22);
            float3 seed = float3(make.y * 61.7, make.z * 47.3, kind * 83.1);
            float3 one = hash33(seed + 1.7), two = hash33(seed.zxy + 9.2), luck = hash33(seed.yzx + 23.4);

            // How far out towards the nearest three of the six sides. Every side grew at its own speed, so the crystal is
            // a little lopsided while its angles stay right, as in real ones.
            float3 x = float3(p.x * 0.8660254 + p.y * 0.5, p.y, p.y * 0.5 - p.x * 0.8660254);
            float3 up = step(0.0, x), slow = 1.0 + 0.075 * lerp(two, one, up);
            bool star = kind > 0.46;
            if (kind < 0.05) slow += 0.45 * lerp(float3(0, 1, 0), float3(1, 0, 1), up);      // now and then nearly a triangle
            float3 m = abs(x) * slow;
            float top = max(m.x, max(m.y, m.z)), low = min(m.x, min(m.y, m.z)), mid = m.x + m.y + m.z - top - low;
            float2 q = float2((top + mid) * 0.5773503, top - mid);      // along the nearest arm, and off to its side
            float side = (mid - low) * 0.5773503;                       // off the middle of the nearest side
            float sector = dot(step(top, m), float3(1.3, 2.9, 4.1) + up * 7.7);
            float grain = Noise(float2(top * 17.0 + luck.x * 40.0, sector + luck.y * 30.0)) - 0.5;   // steps along the sides
            float wave = Noise(p * 9.0 + luck.xy * 50.0) - 0.5;
            float fine = saturate(1.35 - wide * 20.0);                   // what is too small to see from here
            float bold = lerp(0.009, 0.019, two.y);                     // how thick its rim is
            float chance = frac(sin(sector * 12.9 + luck.z * 40.0) * 437.5);                 // one for each of the six sides
            float d;

            if (!star)
            {
                float3 away = abs(x) - 0.8660254 / slow;
                d = max(away.x, max(away.y, away.z));
                float open = smoothstep(0.02, 0.1, q.y);                // away from the corners
                rib = 0.95 * PlateLine(d + bold, bold, wide);
                rib = max(rib, 0.5 * PlateLine(d + lerp(0.04, 0.07, luck.z), 0.006, wide));
                if (kind < 0.3)
                {
                    // Plain: a clear middle, and bands beside the rim where it grew thicker.
                    float a = lerp(0.62, 0.74, make.y), b = lerp(0.36, 0.55, make.z), c = lerp(0.1, 0.24, luck.x);
                    rib = max(rib, lerp(0.25, 0.65, luck.y) * PlateLine(top - a, 0.009, wide));
                    rib = max(rib, lerp(0.7, 0.3, luck.y) * PlateLine(top - b, 0.013, wide));
                    rib = max(rib, lerp(0.1, 0.6, chance) * open * smoothstep(0.0, 0.1, q.y - 0.1 * chance) * PlateLine(top - (a + b) * 0.5 - 0.02, lerp(0.01, 0.03, one.y), wide));
                    rib = max(rib, 0.55 * saturate(luck.z * 2.0 - 0.6) * PlateLine(top - c, 0.007, wide));
                    // The etched star inside, its points towards the corners.
                    rib = max(rib, 0.45 * step(0.4, two.z) * fine * PlateLine(top + q.y * 0.45 - b * 0.9 + wave * 0.09, 0.007, wide));
                    fill = 0.12 + 0.1 * smoothstep(b - 0.03, b + 0.03, top) + 0.07 * smoothstep(a - 0.03, a + 0.03, top);
                }
                else
                {
                    // Sectored: a ridge to each corner, thinner outwards, from a small hexagon in the middle.
                    float hub = lerp(0.05, 0.3, make.y * make.y), h = lerp(0.03, 0.011, saturate(q.x));
                    float from = smoothstep(hub - 0.02, hub + 0.04, top);
                    rib = max(rib, from * max(0.85 * PlateLine(q.y - h, 0.008, wide), 0.45 * PlateLine(q.y, h, wide)));
                    rib = max(rib, 0.7 * PlateLine(top - hub, 0.01, wide));
                    // Small dents where the sides are farthest from the vapour.
                    float in_ = -d, deep = lerp(0.02, 0.34, make.z * chance);
                    rib = max(rib, 0.6 * smoothstep(0.03, 0.08, deep) * PlateLine(side - max(deep - in_, 0.0) * 0.22, 0.008, wide) * (1.0 - smoothstep(deep * 0.8, deep, in_)));
                    rib = max(rib, 0.4 * open * fine * smoothstep(0.18, 0.4, grain) * from);
                    fill = 0.17 + 0.12 * grain * open * fine * from;
                }
            }
            else
            {
                // Stars: at each corner a hexagon of its own on a broad stem, a second one behind it for the shoulders.
                bool bud = kind > 0.78;
                float core = bud ? lerp(0.52, 0.74, make.y) : lerp(0.2, 0.46, make.y);
                float r2 = bud ? lerp(0.15, 0.27, luck.x) : lerp(0.24, 0.36, luck.x);
                float r = r2 * (make.z < 0.4 ? 1.0 : lerp(0.5, 0.78, make.z));               // broad ends, or a smaller tip
                float back = 1.0 - max(r, r2) - lerp(0.05, 0.2, luck.y), broad = r2;
                back = max(back, 1.0 - 1.5 * r - 0.6 * r2);                                  // and the two overlap well
                if (r2 * 2.15 > back) core = max(core, back * 1.12);                         // arms that meet leave no holes
                float uneven = 1.0 + 0.2 * dot(p, one.xy - 0.5);                             // broader on one half
                r *= uneven; r2 *= uneven;
                float2 tip = float2(q.x - 1.0 + r, q.y), rear = float2(q.x - back, q.y);
                float inner = top - core * 0.8660254;
                float stem = max(q.y - broad * (lerp(0.18, 0.42, luck.z) + 0.25 * q.x), q.x - back);
                d = min(min(PlateHex(tip, r), PlateHex(rear, r2)), min(inner, stem));

                rib = 0.95 * PlateLine(d + bold, bold, wide);
                rib = max(rib, 0.4 * PlateLine(d + 0.045, 0.006, wide));
                // The ridge along each arm, and on some the ones to the corners of its end.
                float hub = core * lerp(0.3, 0.7, one.z), h = lerp(0.028, 0.008, saturate(q.x));
                float from = smoothstep(hub, hub + 0.1, q.x);
                rib = max(rib, from * max(0.8 * PlateLine(q.y - h, 0.007, wide), 0.4 * PlateLine(q.y, h, wide)));
                if (two.z > 0.45)
                    rib = max(rib, 0.6 * PlateLine(rear.x * 0.8660254 - q.y * 0.5, 0.009, wide) * smoothstep(0.0, 0.05, rear.x));
                // Hexagons left in the middle from when it was small.
                rib = max(rib, 0.65 * PlateLine(top - hub * 0.8660254, 0.01, wide));
                rib = max(rib, 0.4 * two.x * PlateLine(top - hub * 0.5, 0.007, wide));
                float arm = smoothstep(core - 0.08, core + 0.05, q.x);
                float open = smoothstep(0.02, 0.08, q.y) * fine;
                rib = max(rib, 0.35 * open * arm * smoothstep(0.15, 0.4, grain));
                fill = 0.13 + 0.09 * arm + 0.14 * grain * open * arm + 0.05 * smoothstep(0.02, -0.02, top - hub * 0.8660254);
            }
            // Ridges catch the light better on one half, and are worn unevenly.
            rib = saturate(rib * (0.88 + 0.35 * dot(p, luck.xy - 0.5) + 0.45 * wave));
            fill = saturate(fill + 0.05 * wave * fine);
            return d;
        }

        // A needle or thin column of half length l and half width w, along x and round the origin, seen from the side.
        // Clear ice with a white rim on both sides, two hollow ends, and often a split tip.
        float NeedleRod(float2 q, float l, float w, float odd, float wide, out float rib, out float fill)
        {
            // Ends ragged: cut slanting, or in two unequal prongs.
            float side = q.y / w, cut = (odd - 0.5) * 5.0 * w * clamp(side, -1.5, 1.5);
            float2 b = float2(abs(q.x) - l + abs(cut) * 0.7, abs(q.y) - w);
            float e = max(b.x, b.y);
            e = b.x > 0.0 && b.y > 0.0 ? length(b) : e;
            if (abs(odd - 0.5) < 0.35) e = max(e, min(w * 0.22 - abs(q.y - w * (odd - 0.5) * 0.5), abs(q.x) - (l - 0.08 - 0.3 * odd)));
            float fine = saturate(1.6 - wide / w);                              // finer than a pixel there is only its mean
            float rim = smoothstep(-0.55 * w, -0.1 * w, b.y), axis = 0.55 * (1.0 - smoothstep(0.0, 0.3 * w, abs(q.y + w * 0.25)));
            rib = lerp(0.5, max(rim, axis), fine);
            // The hollows at the ends look darker, between white walls.
            fill = lerp(0.6, 0.42, fine * smoothstep(l * 0.35, l * 0.75, abs(q.x)));
            return e;
        }

        // Needles: one, a few side by side that grew together, or two or three crossed. make.x: how they lie, y, z: sizes.
        float Needle(float2 p, float3 make, float wide, out float rib, out float fill)
        {
            float best = 10.0;
            rib = 0.0; fill = 0.55;
            float kind = frac(make.x * 7.13 + make.y * 3.1);
            int many = kind < 0.4 ? 1 : kind < 0.75 ? 2 : 3;
            bool bundle = frac(make.z * 5.7 + make.x * 11.3) < 0.5;
            float w = lerp(0.028, 0.06, make.z * make.z);
            [loop] for (int j = 0; j < many; j++)
            {
                float3 h = hash33(float3(make.y * 91.0 + j * 7.3, make.z * 57.0 + j * 1.9, make.x * 73.0));
                float turn = bundle ? (h.x - 0.5) * 0.16 : j * 1.05 + (h.x - 0.5) * 0.9;
                float l = j == 0 ? 0.95 : lerp(0.45, 0.8, h.y);
                float2 q = Turn(p, turn);
                if (j > 0) q -= float2((h.z - 0.5) * (bundle ? 0.5 : 0.3), bundle ? (j == 1 ? 1.5 : -1.5) * w : (h.y - 0.5) * 0.3);
                float r, f, e = NeedleRod(q, l, w * (j == 0 ? 1.0 : lerp(0.7, 1.0, h.z)), h.y, wide, r, f);
                if (e < best) { best = e; rib = r; fill = f; }
            }
            return max(best, length(p) - 1.0);
        }

        // A crystal that broke: how far outside what is left of it a place is (negative: still there). Any six-armed crystal or plate:
        // e = max(e, Broken(p, make, much)), p before it is folded. much 0..1: how many are broken. Never leaves loose bits: it goes by arms.
        float Broken(float2 p, float3 make, float much)
        {
            float3 h = hash33(float3(make.y * 83.0 + 2.7, make.z * 59.0 + 1.3, make.x * 71.0 + 5.1));
            float gone = -1.0;
            if (h.x < much && dot(p, p) > 1e-6)
            {
                float first = floor(h.y * 5.999), many = 1.0;           // one arm, no more
                    float a = atan2(p.y, p.x) / 1.0471976, k = floor(a + 0.5), f = (a - k) * 1.0471976, len = length(p);
                float2 q = len * float2(cos(f), sin(f));                                         // its own arm along x
                float next = k + (q.y > 0.0 ? 1.0 : -1.0);
                float mine = fmod(k - first + 12.0, 6.0), other = fmod(next - first + 12.0, 6.0);
                if (mine < many - 0.5)
                {
                    float2 cut = float2(0.22, 0.65);                                             // where it snapped
                    float rough = (Noise(p * 7.0 + h.yz * 40.0) - 0.5) * 0.1;
                    gone = q.x - lerp(cut.x, cut.y, frac(h.z * 5.3 + mine * 0.618)) + rough;
                    float side = q.x * 0.5 - abs(q.y) * 0.8660254;                               // to the next arm's share
                    if (other < many - 0.5) side = max(side, q.x * 0.5 + abs(q.y) * 0.8660254 - lerp(cut.x, cut.y, frac(h.z * 5.3 + other * 0.618)) + rough);
                    gone = min(gone, side);
                }
            }
            return gone;
        }

        // A crystal so thickly rimed that its shape is lost, or graupel: a rough white lump.
        float Lump(float2 p, float3 make, float wide, out float rib, out float fill)
        {
            float2 q = Turn(p, make.y * 6.2831853), at = make.yz * 60.0;
            q.y /= lerp(0.65, 1.0, make.z);
            float big = Noise(q * 2.2 + at), small = Noise(q * 7.0 + at.yx), fine = Noise(p * 17.0 + at);
            float e = length(q) - (0.72 + 0.28 * (big - 0.5) + 0.15 * (small - 0.5) + 0.05 * (fine - 0.5));
            rib = lerp(0.55, saturate(0.15 + 0.5 * small + 0.55 * fine), saturate(1.5 - wide * 10.0));
            fill = 0.92;
            return max(e * 0.8, length(p) - 1.0);
        }

        // How far outside a snow crystal's edge a place is (negative: in it), for a crystal of radius 1. make: three random numbers, x the kind:
        // stars under 0.56 (ferns, dendrites, simple ones), plates to 0.74, needles to 0.95, rimed lumps. wide: a pixel, in radii.
        // rib: how much of a white ridge there is; fill: how white the ice is beside them.
        float Crystal(float2 p, float3 make, float wide, out float rib, out float fill)
        {
            float e;
            [branch] if (make.x < 0.56)
            {
                e = Star(p, float3(make.x / 0.56 * 0.78, make.yz), wide, rib, fill);
                float gone = Broken(p, make, 0.22);
                rib = max(rib, 0.4 * smoothstep(-0.03, -0.01, gone));
                e = max(e, gone);
            }
            else [branch] if (make.x < 0.74) e = Plate(p, float3(0.78 + (make.x - 0.56) / 0.18 * 0.22, make.yz), wide, rib, fill);
            else [branch] if (make.x < 0.95) e = Needle(p, float3((make.x - 0.74) / 0.21, make.yz), wide, rib, fill);
            else e = Lump(p, make, wide, rib, fill);
            return e;
        }

        // The kinds in a clump: mostly stars and needles, which hook into one another.
        float Member(float t)
        {
            return t < 0.66 ? t / 0.66 * 0.559 : t < 0.73 ? 0.56 + (t - 0.66) / 0.07 * 0.179 : 0.74 + (t - 0.73) / 0.27 * 0.23;
        }

        // Snow lying on the glass and sliding over it (SnowSlide), each flake where it is on the canopy itself. A map (the pass "Settled")
        // only says which flake is where; its crystals are worked out here for every pixel of the screen, so they stay sharp however close
        // one looks.
        float _RainIceOn;           // how bright the snow is, 0: there is none
        #if SHADER_TARGET >= 45
        // Five per flake: xyz: where (aircraft space), w: radius (m) | xyz: its own x axis along the glass, w: melted (0..1) | xyz: its y axis,
        // w: radius of its water on the glass (m) | xy: the way it is drawn out, and how far (radii), zw: its make | x: crystals, y: how far it shows
        StructuredBuffer<float4> _RainSnowBuf;
        Texture2D<float2> _RainSnowMap;         // x: the last flake drawn there + 1, y: 10000 - the first
        sampler2D _RainSnowTrail;               // the wet they leave behind: 1 fresh, thinning to 0
        float4 _RainSnowSize;                   // xy: the size of the map being drawn (pixels)

        // One flake. in_: from its middle, in radii; pixel: how wide one is there, in radii.
        // Times its own cover: x: light, y: how wet, z: which way its faces glint; w: cover.
        float4 Settled(float2 in_, float melt, float4 own, float pixel)
        {
            int many = (int)own.w;
            float shows = frac(own.w) / 0.99;
            float draw = 1.0 - 0.72 * smoothstep(0.3, 1.0, melt), through = 1.0, close = 1.0;
            float2 d = in_ / draw, sum = 0.0;
            float uneven = 0.7 + 0.6 * Noise(in_ * 2.5 + own.yz * 50.0);
            [loop] for (int j = 0; j < many; j++)
            {
                float3 h = hash33(float3(j * 3.1 + 1.7, own.y * 97.0, own.z * 61.0)), g = hash33(float3(own.z * 83.0, j * 5.3 + 2.9, own.y * 41.0));
                float size = many > 1 ? (j == 0 ? 0.66 : j == 1 ? 0.55 : lerp(0.28, 0.46, h.z)) : 1.0;
                float2 place = many > 1 ? float2(cos(h.x * 6.2831853), sin(h.x * 6.2831853)) * sqrt(h.y) * (1.0 - size) : 0.0;
                // It leans on the others or on the glass, and is seen a little from the side.
                float2 p = Turn((d - place) / size, own.x + g.x * 6.2831853);
                p.y /= many > 1 ? lerp(0.5, 1.0, g.y) : lerp(0.85, 1.0, g.y);
                float3 make = float3(many > 1 ? Member(g.z) : own.y, h.x, g.x);
                float wide = pixel / (size * draw);
                if (length(p) > 1.15 + 0.5 * wide) continue;             // further out than its slush reaches
                float rib, fill, e = Crystal(Turn(p, g.y * 6.2831853), make, wide, rib, fill);
                if (dot(p, p) < 1.1) close = min(close, e * size);       // further out it is only the distance to its rim
                e += (melt * (0.012 + 0.05 * dot(p, p)) + pow(melt, 6.0) * 0.45) * uneven;
                float cover = saturate(-e / wide + 0.5);
                cover *= lerp(1.0, 0.7, saturate((wide - 0.05) * 4.0));  // arms finer than a pixel fill only some of it
                float body = cover * lerp(fill, 1.0, rib);
                sum += through * body * float2(lerp(0.75, 1.1, rib) * (1.0 - 0.1 * j) * 0.7, frac(g.z * 7.0));
                through *= 1.0 - body;
            }
            // Water soaks up between the arms: slush, softer than the crystals, on its way to a bead.
            float slush = smoothstep(0.15, 0.55, melt) * saturate(1.0 - close / (0.05 + 0.05 * uneven)) * 0.45 * through;
            sum += slush * float2(0.5, 0.3);
            through -= slush;
            float a = 1.0 - through, wet = smoothstep(0.05, 0.8, melt);
            return float4(sum.x, wet * a, sum.y, a) * (shows * (1.0 - 0.25 * wet) * smoothstep(1.0, 0.82, melt));
        }

        #endif

        // How near the glass's edge a point of it is (GlassEdges keeps the map). The glass is unrolled as from a line along the
        // canopy with a round cap at each end, seen from above: no seam but straight down. The map holds metres to the edge.
        sampler2D _FrostEdge;
        float4 _FrostAt;            // xyz: middle of that line (aircraft space), w: half its length (m)
        float4 _FrostMap;           // xy: map per metre, z: metres per radian, w: 1 when there is a map
        static const float FrostWide = 0.36;        // from the edge to where the frost's reach ends (m)

        // Where in the map (0..1) a point lies, from the middle of the line in aircraft space.
        float2 FrostPlace(float3 p)
        {
            float run = clamp(p.z, -_FrostAt.w, _FrostAt.w);
            float3 q = float3(p.xy, p.z - run);
            float side = length(q.xz);
            float2 way = side > 1e-5 ? q.xz / side : float2(0.0, 0.0);
            return (way * (atan2(side, q.y) * _FrostMap.z) + float2(0.0, run)) * _FrostMap.xy + 0.5;
        }

        // Metres to the nearest edge (1 at most).
        float FrostAway(float3 world)
        {
            if (_FrostMap.w <= 0.0) return 1.0;
            float2 at = FrostPlace(mul(_RainAircraft, float4(world, 1.0)).xyz - _FrostAt.xyz);
            if (any(abs(at - 0.5) > 0.499)) return 1.0;               // a window by one's feet can lie past the map: no ice there
            return tex2Dlod(_FrostEdge, float4(at, 0.0, 0.0)).r;
        }

        #if SHADER_TARGET >= 45
        // Takes back how far a flake is drawn out.
        float2 Undrawn(float2 d, float2 way)
        {
            float much = length(way);
            if (much < 0.01) return d;
            float2 n = way / much;
            return d - n * dot(d, n) * (much / (1.0 + much));
        }

        // One flake at p (aircraft space); pixel: how wide one is on the glass (m). bead: the water under it, x: height, yzw: the way it slopes.
        float4 Lying(int flake, float3 p, float pixel, inout float4 bead, inout float wide)
        {
            float4 a = _RainSnowBuf[flake * 5], b = _RainSnowBuf[flake * 5 + 1], c = _RainSnowBuf[flake * 5 + 2], e = _RainSnowBuf[flake * 5 + 3];
            float2 own = _RainSnowBuf[flake * 5 + 4].xy;
            float3 off = p - a.xyz;
            if (dot(off, off) > 0.01) return 0.0;                      // another pane, in front of or behind this one
            float2 d = float2(dot(off, b.xyz), dot(off, c.xyz)), at = Undrawn(d, e.xy);
            if (c.w > 1e-5)
            {
                float2 in_ = at / c.w;
                in_ += (float2(Noise(in_ * 1.4 + e.zw * 60.0), Noise(in_ * 1.4 + e.wz * 90.0 + 17.0)) - 0.5) * 0.35;
                float h = 1.0 - dot(in_, in_);
                if (h > bead.x) { bead = float4(h, b.xyz * in_.x + c.xyz * in_.y); wide = c.w; }
            }
            if (b.w >= 1.0) return 0.0;
            float much = length(e.xy);
            return Settled(at / a.w, b.w, float4(0.0, e.z, e.w, own.x + 0.99 * own.y), pixel / (a.w * (1.0 + 0.5 * much))) / (1.0 + 0.3 * much);
        }

        // Metres on the glass from the trail map's height, for its slope.
        float Trail(float2 at) { return tex2Dlod(_RainSnowTrail, float4(at, 0.0, 0.0)).r; }

        // The snow at a place. water: as Water gives it, but the slope as a way in aircraft space: x: height, yzw: slope.
        float4 Snow(float3 world, float pixel, out float4 water, out float wide)
        {
            water = 0.0;
            wide = 0.0;
            float4 ice = 0.0;
            if (_FrostMap.w <= 0.0) return ice;
            float3 p = mul(_RainAircraft, float4(world, 1.0)).xyz;
            float2 at = FrostPlace(p - _FrostAt.xyz);
            if (any(abs(at - 0.5) > 0.499)) return ice;
            float wet = Trail(at);
            [branch] if (wet > 0.02)
            {
                // Thinning, it breaks into beads.
                float h = (wet - (1.0 - wet) * 1.4 * Noise(p.xz * 420.0 + p.y * 310.0)) * 0.8;
                if (h > 0.0)
                {
                    float2 t = 0.0015 * _FrostMap.xy;
                    float2 g = float2(Trail(at + float2(t.x, 0.0)) - Trail(at - float2(t.x, 0.0)), Trail(at + float2(0.0, t.y)) - Trail(at - float2(0.0, t.y)));
                    water = float4(h, float3(-g.x, 0.0, -g.y) * 0.4);
                    wide = 0.0012;
                }
            }
            float2 which = _RainSnowMap.Load(int3(int2(at * float2(1024.0, 1536.0)), 0));
            [branch] if (which.x > 0.5)
            {
                int last = (int)(which.x - 0.5), first = (int)(10000.5 - which.y);
                ice = Lying(last, p, pixel, water, wide);
                [branch] if (first != last) ice += Lying(first, p, pixel, water, wide) * (1.0 - ice.a);
            }
            return ice;
        }
        #endif

        // 1 at the edge .. 0 from FrostWide on.
        float FrostReach(float3 world)
        {
            float s = saturate(1.0 - FrostAway(world) / FrostWide);
            return s * s * (3.0 - 2.0 * s);
        }

        float4 _RainFrost;          // x: how far the ice has grown in from the edges, y: how far that has melted off (0..1), z: how white it is

        // Frost on the glass: hoar frost and rime, as parked aircraft and cars get it outdoors. Ice starts at scattered seeds and grows out from
        // each as a star of straight needles, long ones first, small ones later between them, until they lock into a matt crust.
        // Everything is a union of shapes that only ever lengthen and widen with the depth of the frost, so growth never moves or drops anything.

        float3 RimeHash(float3 p)
        {
            p = frac(p * float3(0.1031, 0.1030, 0.0973));
            p += dot(p, p.yxz + 33.33);
            return frac((p.xxy + p.yxx) * p.zyx);
        }

        float RimeNoise(float2 p)
        {
            float2 i = floor(p), f = frac(p), w = f * f * (3.0 - 2.0 * f);
            float4 h = frac(float4(RimeHash(float3(i, 3.7)).x, RimeHash(float3(i + float2(1, 0), 3.7)).x, RimeHash(float3(i + float2(0, 1), 3.7)).x, RimeHash(float3(i + 1.0, 3.7)).x));
            return lerp(lerp(h.x, h.y, w.x), lerp(h.z, h.w, w.x), w.y);
        }

        // How much of a pixel (wide) a strip of half width hw covers, its middle off from the pixel's.
        float RimeStrip(float off, float hw, float wide)
        {
            return saturate((min(off + wide * 0.5, hw) - max(off - wide * 0.5, -hw)) / wide);
        }

        void RimeAdd(float w, float light, float glint, inout float4 sum)
        {
            sum = float4(sum.x + w * light, w > sum.w ? glint : sum.y, sum.z + w, max(sum.w, w));
        }

        // Lays one lot of crystals under another; share: how much of them shows.
        void RimeUnder(float4 low, float share, float light, inout float4 sum)
        {
            low.xzw *= share;
            sum = float4(sum.x + low.x * light, low.w > sum.w ? low.y : sum.y, sum.z + low.z, max(sum.w, low.w));
        }

        // One size of crystal: sheaves of needles, each spread from a seed to one side and, shorter, to the other. span: cells looked at each way (3, or 2
        // for sheaves that stay under half a cell); cell: how far apart the seeds are (m); depth: how far into the frost this place is (0: its front);
        // late: how much later the last seed starts than the first; hw: half a needle's width, in cells; swell: how much wider deep in the frost, until they lock;
        // barbs: how long its side twigs are.
        // sum: x: light, y: the uppermost one's glint, z: weight, w: the uppermost one's; bare: what is still uncovered.
        void RimeSheaves(float2 uv, int span, float cell, float seed, float depth, float late, float gain, float hw, float swell, float barbs, float thaw, float pixel, inout float4 sum, inout float bare)
        {
            float2 q = uv / cell, id = span == 3 ? floor(q) - 1.0 : floor(q - 0.5);
            float wide = pixel / cell, most = span == 3 ? 1.0 : 0.5;
            [unroll] for (int j = 0; j < span * span; j++)
            {
                float2 c = id + float2(j % span, j / span);
                float3 h = RimeHash(float3(c, seed));
                float2 d = q - c - h.xy;
                float far = frac(h.x * 23.9), grown = saturate((depth - h.z * late) * gain) * most * (0.55 + 0.45 * far), r2 = dot(d, d);
                [branch] if (r2 < grown * grown)
                {
                    float4 own = float4(frac(h.xyz * float3(7.31, 11.7, 17.3)), far);
                    float2 way;
                    sincos(own.x * 6.2831853, way.y, way.x);
                    float along = dot(d, way), side = along < 0.0 ? -1.0 : 1.0, t = abs(along), across = dot(d, float2(-way.y, way.x));
                    across += (own.y - 0.5) * 0.5 * t * t / most;               // they bend a little
                    float gap = lerp(0.10, 0.42, own.z * own.z), last = floor(1.5 + own.w * 3.5);
                    float k = clamp(floor(across / max(t * gap, 1e-5) + 0.5), -last, last);
                    float3 e = RimeHash(float3(k * 3.0 + side + 0.5, h.xy * 91.0 + seed));
                    float off = across - (k + (e.x - 0.5) * 0.55) * gap * t;
                    float tip = grown * (0.2 + 0.8 * e.y) * (side > 0.0 ? 1.0 : 0.3 + 0.5 * own.y) * (1.0 - 0.4 * thaw) - t;
                    float body = hw * (0.5 + e.z) * saturate(tip / most * 3.0) * (0.6 + 0.6 * grown / most + swell * saturate(depth - 0.1)) * (1.0 - 0.8 * thaw);
                    float a = abs(off), cover = RimeStrip(off, body, wide);
                    // Side twigs at 60 degrees, shorter towards the tip.
                    [branch] if (barbs > 0.0 && tip > 0.0)
                    {
                        float rung = hw * 5.5, foot = (t - a * 0.577) / rung + e.x, n = floor(foot), luck = frac(sin(n * 91.7 + e.z * 78.2) * 43758.5);
                        float twig = (tip * barbs * luck - a) / max(wide, hw * 0.7);
                        cover = max(cover, saturate(twig) * RimeStrip((frac(foot) - 0.5) * rung * 0.866, hw * 0.5 * saturate(twig * 0.5), wide) * (1.0 - thaw));
                    }
                    // Which of its two slopes one sees, and how that lies to the light.
                    float2 slope = float2(-way.y, way.x) * (off > 0.0 ? 1.0 : -1.0);
                    float lit = dot(slope, float2(0.5, 0.866)), ridge = saturate(1.0 - a / max(body, wide * 0.5)), plain = saturate(wide / (hw * 2.0) - 0.6);
                    float light = lerp(0.68 + 0.17 * lit + 0.28 * ridge, 0.80, plain * 0.6) + 0.20 * (e.z - 0.5);
                    float w = cover * exp2(3.0 * h.z + 2.0 * ridge);
                    RimeAdd(w, light, frac(e.x * 5.0 + (off > 0.0 ? 0.37 : 0.0)), sum);
                    bare *= 1.0 - cover;
                }
            }
        }

        // The crust: single needles lying across each other every way, sets of lanes at many angles. size: a lane's length and width (m); hw: half a
        // needle's width, in lane widths.
        void RimeFelt(float2 uv, int sets, float2 size, float seed, float depth, float late, float gain, float hw, float thaw, float pixel, inout float4 sum, inout float bare)
        {
            uv += 0.0085 * sin(uv.yx * float2(31.0, 37.0) + 1.9 * sin(uv * 19.0 + seed));       // the angles wander over the glass
            float bend = 2.0 * sin(uv.x * 47.0 + uv.y * 21.0);
            float2 way = float2(0.921, 0.389);
            [unroll] for (int j = 0; j < sets; j++)
            {
                way = float2(way.x * 0.6374 - way.y * 0.7705, way.x * 0.7705 + way.y * 0.6374);          // 50.4 degrees on, so no two sets are alike
                float big = 0.7 + 0.31 * ((j * 3) % 7) / 2.0, wide = pixel / (size.y * (0.6 + 0.4 * big));        // and no two of one size
                float2 q = float2(dot(uv, way), dot(uv, float2(-way.y, way.x))) / (size * float2(big, 0.6 + 0.4 * big)) + j * 3.37;
                // Each way has places where it is the common one.
                float common = 0.5 + 0.5 * sin(dot(uv, float2(61.0 + 17.0 * j, 83.0 - 23.0 * j)) + bend + j * 2.4);
                float row = floor(q.y);
                q.x += frac(sin(row * 12.9898 + j * 4.1 + seed) * 43758.5);
                float2 at = float2(q.x - floor(q.x), q.y - row - 0.5);
                float3 h = RimeHash(float3(floor(q.x), row, seed + j * 5.0));
                float grown = saturate((depth - (h.z * 0.7 + common * 0.3) * late) * gain);
                float x = h.x > 0.5 ? at.x : 1.0 - at.x, tip = grown * (0.2 + 0.8 * h.y) - x;
                float off = at.y - (frac(h.x * 7.3) - 0.5) * 0.4 * (x * 2.0 - 1.0) - (frac(h.y * 9.1) - 0.5) * 0.3;
                float body = hw * (0.55 + 0.9 * frac(h.z * 5.7)) * (0.45 + 0.65 * h.y) * saturate(tip * 2.2) * saturate(x * 12.0 + 0.2) * (0.7 + 0.6 * grown) * (1.0 - 0.8 * thaw);
                float cover = RimeStrip(off, body, wide), ridge = saturate(1.0 - abs(off) / max(body, wide * 0.5));
                float lit = dot(float2(-way.y, way.x), float2(0.5, 0.866)) * (off > 0.0 ? 1.0 : -1.0), plain = saturate(wide / (hw * 2.0) - 0.6);
                float light = lerp(0.66 + 0.15 * lit + 0.26 * ridge, 0.77, plain * 0.6) + 0.30 * (h.z - 0.5);
                float w = cover * exp2(4.0 * h.y + 2.0 * ridge);
                RimeAdd(w, light, frac(h.x * 5.0 + (off > 0.0 ? 0.37 : 0.0)), sum);
                bare *= 1.0 - cover;
            }
        }

        // uv: metres on the glass; reach: 0 far from any edge of the glass .. 1 at it; amount: 0..1 iced; clear: 0..1 melted off;
        // pixel: how wide a screen pixel is there (m). x: light, y: how much it blurs what is behind, z: glint facet, w: cover.
        float4 Frost(float2 uv, float reach, float amount, float clear, float pixel)
        {
            float4 frost = 0.0;
            float front = reach - 1.0 + 0.8 * pow(saturate(amount), 0.65);                         // only ever rises with amount
            [branch] if (amount > 0.001 && clear < 0.999 && front > 0.0)
            {
                pixel = max(pixel, 1e-6);
                // It comes in patches: some places start later.
                float patchy = RimeNoise(uv * 8.0) * 0.6 + RimeNoise(uv.yx * 23.0 + 5.3) * 0.4;
                float depth = front - 0.34 * smoothstep(0.2, 0.8, patchy) * min(saturate(front * 2.0), saturate(1.25 - front));
                // Melting: the thin inner parts first.
                float thaw = saturate(clear * 1.9 - 0.9 * saturate(depth * 1.4));
                depth -= 0.35 * thaw;
                float ahead = depth + 0.10 * saturate(front * 4.0);                 // the longest needles run ahead of the rest
                [branch] if (ahead > 0.0)
                {
                    float4 sum = 0.0;
                    float bare = 1.0;
                    RimeSheaves(uv, 3, 0.050, 11.0, ahead, 0.30, 4.0, 0.0060, 0.6, 0.22, thaw, pixel, sum, bare);
                    float2 turned = float2(0.8 * uv.x - 0.6 * uv.y, 0.6 * uv.x + 0.8 * uv.y);
                    float4 felt = 0.0;
                    float open = 1.0;
                    RimeFelt(uv, 7, float2(0.0105, 0.0016), 71.0, depth - 0.02, 0.45, 2.6, 0.17, thaw, pixel, felt, open);
                    RimeUnder(felt, 0.5 * bare, 1.0, sum);                              // they lie under the stars
                    bare *= open;
                    // Seen from close by, finer ones between those; from further off they are the grain below.
                    float near = saturate(2.0 - pixel * 5000.0);
                    [branch] if (near > 0.0 && bare > 0.002)
                    {
                        felt = 0.0;
                        open = 1.0;
                        RimeFelt(turned, 3, float2(0.0040, 0.0008), 97.0, depth - 0.05, 0.45, 2.4, 0.21, thaw, pixel, felt, open);
                        RimeUnder(felt, 0.4 * near * bare, 0.88, sum);
                        bare *= lerp(1.0, open, near * 0.9);
                    }
                    // Under it all grains of the finest rime, scattered first, closing up last.
                    float grain = lerp(RimeNoise(uv * 1900.0 + 9.1), 0.5, saturate(pixel * 1500.0 - 0.6));
                    float lump = RimeNoise(turned * 210.0);
                    float film = smoothstep(0.17, 0.7, depth + 0.16 * (grain - 0.5) + 0.30 * (lump - 0.5)) * (0.5 + 0.4 * grain);
                    film *= 1.0 - smoothstep(0.0, 0.6, thaw + 0.3 * (grain - 0.5) * thaw);
                    float needles = 1.0 - bare, dust = film * bare, cover = needles + dust;
                    float light = ((sum.z > 1e-5 ? sum.x / sum.z : 0.8) * needles + (0.44 + 0.22 * grain) * dust) / max(cover, 1e-4);
                    // Melting, it goes glassy and thin and leaves lumps of water, which only bend the view, to the last.
                    float gone = smoothstep(1.0, 0.85, thaw), wet = smoothstep(0.0, 0.5, thaw);
                    float water = wet * smoothstep(0.35, 0.6, lump + 0.25 * (1.0 - thaw)) * smoothstep(0.0, 0.1, depth);
                    frost.x = lerp(light, 0.62, 0.55 * wet);
                    frost.y = max(saturate(film + needles * 0.45) * (1.0 - 0.6 * wet), 0.35 * water) * gone;
                    frost.z = sum.y;
                    frost.w = saturate(cover * (1.0 - 0.35 * wet) * gone);
                }
            }
            return frost;
        }

        float4 _RainRime;           // ice from cloud. x: how far it has grown, y: how far that has melted off, z: how white it is, w: 0 white rime .. 1 clear ice

        // The simulated ice (Reference/ice_sim.py), 0.4 m of glass with the air coming from +y. When a point ices over (0..1) and how thick it
        // ends up: xy for white rime, zw for clear ice from drops that spread and ran back before they froze.
        sampler2D _RainIceTile;
        static const float IceTile = 0.4;

        // How thick the ice is at q (metres on the unrolled glass, y fore and aft), depth: how far it has grown there. x: rime, y: clear ice, zw: how much of the glass each covers.
        float4 IceAt(float2 q, float depth, float lod)
        {
            float4 t = tex2Dlod(_RainIceTile, float4(q / IceTile, 0.0, lod));
            float2 since = depth - t.xz, soft = float2(0.05, 0.07) + 0.05 * lod;
            return float4(saturate(since * float2(2.6, 3.2)) * t.yw, smoothstep(0.0, soft, since));
        }

        // world: on the glass; face: how squarely it faces forward. xy: slope of its surface (unrolled), z: how much is covered, w: how thick.
        float4 Crust(float3 world, float face, float pixel)
        {
            float amount = _RainRime.x, clear = _RainRime.y, glassy = _RainRime.w;
            float3 p = mul(_RainAircraft, float4(world, 1.0)).xyz - _FrostAt.xyz;
            float run = clamp(p.z, -_FrostAt.w, _FrostAt.w), side = length(float2(p.x, p.z - run));
            float2 way = side > 1e-5 ? float2(p.x, p.z - run) / side : float2(0.0, 0.0);
            float2 q = way * (atan2(side, p.y) * _FrostMap.z) + float2(0.0, run);
            float edge = FrostReach(world), front = smoothstep(0.02, 0.55, face);
            // The frames catch it first, then the glass that faces the air; the sides stay almost clear. Water runs back before it freezes: that reaches further.
            float where_ = front * (0.66 + 0.50 * edge) + (1.0 - front) * lerp(0.60 * edge * edge, 0.34 + 0.50 * edge, glassy);
            float patchy = RimeNoise(q * 9.0 + 2.2) * 0.7 + RimeNoise(q * float2(31.0, 12.0) + 13.0) * 0.3;
            float grown = pow(saturate(amount), 0.8), depth = where_ * 1.25 * grown - 0.28 * patchy * (1.0 - 0.5 * grown);
            float thaw = saturate(clear * 1.7 - 0.7 * saturate(where_));         // the thin parts go first
            depth -= thaw * (0.25 + 0.95 * saturate(depth));
            if (depth <= 0.0) return 0.0;
            q.x += 0.003 * sin(q.y * 17.0);                                       // so that the tile does not show
            float lod = max(log2(max(pixel, 1e-5) * 1024.0 / IceTile), 0.0), step_ = max(pixel, 0.0005);
            float melt = max(glassy, smoothstep(0.0, 0.5, thaw));                 // melting, the white goes clear
            float4 a = IceAt(q, depth, lod), b = IceAt(q + float2(step_, 0.0), depth, lod), c = IceAt(q + float2(0.0, step_), depth, lod);
            float2 rime = float2(b.x, c.x) - a.x, ice = float2(b.y, c.y) - a.y;
            return float4(lerp(rime * 0.0016, ice * 0.0021, glassy) / step_, lerp(a.z, a.w, glassy), lerp(a.x, a.y, glassy)) * float4(1.0, 1.0, 1.0, 1.0 - 0.3 * melt);
        }

        // A drop of the simulated water: d: from its middle in radii (the water runs to +y), a: its radius (m); shape and form: as pass 2 has them.
        float4 Dome(float2 d, float a, float4 shape, float4 form)
        {
            // Out of round: longer along one axis, shorter across it. Sag: narrower upstream, fuller where it hangs.
            float m = length(form.xy);
            if (m > 0.001)
            {
                float turn = 0.5 * atan2(form.y, form.x), longer = sqrt(1.0 + m);
                float2 ax = float2(cos(turn), sin(turn));
                float along = dot(d, ax) / longer, across = dot(d, float2(-ax.y, ax.x)) * longer;
                d = ax * along + float2(-ax.y, ax.x) * across;
            }
            d.x *= 1.0 + 0.45 * form.z * saturate(0.3 - d.y);
            float th = atan2(d.y, d.x);
            float edge = 1.0 + (0.11 * sin(2.0 * th + shape.x) + 0.07 * sin(3.0 * th + shape.y) + 0.04 * sin(5.0 * th + shape.z)) * shape.w;
            float h = 1.0 - pow(dot(d, d) / (edge * edge), form.w);
            clip(h);
            return float4(h, a * 1000.0, 0.0, 0.0);
        }

        // The glass the wipers sweep (Wipers): a flat patch for each blade that moves, or has moved, with its own water in place of the tile's.
        float _RainWipers;          // how many
        float4 _RainWipeX[4];       // aircraft space -> where on the patch (0..1 across)
        float4 _RainWipeY[4];       // and up it
        float4 _RainWipeN[4];       // xyz: out of the glass, w: with it, how far a point is off the plane (m)
        float4 _RainWipeSize[4];    // xy: its size (m), z: its clock (s), w: 1, going to 0 as the tile takes over
        float4 _RainWipeTexel[4];   // xy: one texel of its water, z: the drops' size
        float4 _RainWipeBack;       // how fast things come back on wiped glass (1/s): x: the mist, y: cloud's, z: the finest drops; w: how fast a stroke's sheen goes
        static const float WipeNear = 0.022;        // the patch shows this far beyond the wiped glass (m)
        #if SHADER_TARGET >= 45
        Texture2D<float2> _RainWipeDrops0, _RainWipeDrops1, _RainWipeDrops2, _RainWipeDrops3;       // as _RainDrops
        // Where the blade has been: x: when (the patch's clock), y: how far along the blade (0..1), z: how far off the plane the glass is there (m), all times w: 1 there
        Texture2D<float4> _RainWipeMap0, _RainWipeMap1, _RainWipeMap2, _RainWipeMap3;
        SamplerState rain_linear_clamp_sampler;

        struct Wipe { float which, shown, when, along, wiped, back; float2 at; };

        // Whether the glass here is what blade k sweeps, and if it did so last, how it left it.
        void WipeOn(int k, Texture2D<float4> map, float3 p, float3 nout, float inwards, float2 rag, inout Wipe best)
        {
            float2 at = float2(dot(p, _RainWipeX[k].xyz) + _RainWipeX[k].w, dot(p, _RainWipeY[k].xyz) + _RainWipeY[k].w);
            if (any(abs(at - 0.5) > 0.5) || dot(nout, _RainWipeN[k].xyz) < 0.4) return;
            // The patch shows some way out over glass the blade does not touch, with a ragged border: there both have the same water.
            static const float2 ring[8] = { float2(1, 0), float2(0.35, 0.35), float2(0, 1), float2(-0.35, 0.35), float2(-1, 0), float2(-0.35, -0.35), float2(0, -1), float2(0.35, -0.35) };
            float2 metre = 1.0 / _RainWipeSize[k].xy, off = at + rag * metre;
            float4 here = map.SampleLevel(rain_linear_clamp_sampler, at, 0.0), about = here;
            [unroll] for (int i = 0; i < 8; i++) about += map.SampleLevel(rain_linear_clamp_sampler, off + ring[i] * WipeNear * metre, 0.0);
            if (about.w < 0.01) return;
            // The glass curves, and the map has how far off the plane it is: other panes in front or behind are left alone.
            float off_ = dot(p, _RainWipeN[k].xyz) + _RainWipeN[k].w - about.z / about.w, lies = 1.0 - smoothstep(0.035, 0.05, abs(off_));
            float shown = smoothstep(0.1, 1.6, about.w) * lies * saturate(_RainWipeSize[k].w * 1.7 - 0.7 * Noise(at * _RainWipeSize[k].xy * 60.0));
            float when = here.w > 0.01 ? here.x / here.w - _RainWipeSize[k].z : -1000.0;       // seconds ago, negative
            if (shown <= 0.0 || (best.which >= 0.0 && when < best.when)) return;                // where two sweep, the last one's water
            best.which = k;
            best.shown = shown;
            best.when = when;
            best.at = at;
            // A pane modelled as thick glass has two faces, and water on both. The rubber only touches the outer one: what it leaves is not
            // seen again on the inner, until the wipers have long stood still.
            best.back = inwards * smoothstep(0.008, 0.012, -off_) * (1.0 - smoothstep(8.0, 24.0, _RainWipeSize[k].z - about.x / about.w));
            best.along = here.y / max(here.w, 0.01);
            best.wiped = smoothstep(0.2, 0.8, here.w) * lies * saturate(_RainWipeSize[k].w * 1.7);
        }

        // As SimWater, but the slope is a way in aircraft space (yzw), and wide: the drop's radius (m).
        float4 WipeWater(int k, Texture2D<float2> water, float2 at, out float wide)
        {
            float2 e = _RainWipeTexel[k].xy;
            float2 c = water.SampleLevel(rain_linear_clamp_sampler, at, 0.0);
            float hx = water.SampleLevel(rain_linear_clamp_sampler, at + float2(e.x, 0.0), 0.0).x - water.SampleLevel(rain_linear_clamp_sampler, at - float2(e.x, 0.0), 0.0).x;
            float hy = water.SampleLevel(rain_linear_clamp_sampler, at + float2(0.0, e.y), 0.0).x - water.SampleLevel(rain_linear_clamp_sampler, at - float2(0.0, e.y), 0.0).x;
            wide = max(c.y, 0.05) * 0.001 * _RainWipeTexel[k].z;
            float2 slope = -float2(hx, hy) / (2.0 * e * _RainWipeSize[k].xy) * wide * 0.5;
            float len = length(slope);
            slope *= len > 1.0 ? 1.0 / len : 1.0;
            return float4(c.x, (_RainWipeX[k].xyz * _RainWipeSize[k].x) * slope.x + (_RainWipeY[k].xyz * _RainWipeSize[k].y) * slope.y);
        }
        #endif

        static const float OutsideBead = 0.7, OutsideShine = 0.30;       // from outside: the speckle's size (the picture's dots), and how much of the sky's light it shows
        float _RainFromOut;         // 1: seen from outside the aircraft, by the world camera

        struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; };
        struct v2f { float4 pos : SV_POSITION; float3 world : TEXCOORD0; float3 normal : TEXCOORD1; };

        v2f vert(appdata v)
        {
            v2f o;
            float4 w = mul(unity_ObjectToWorld, v.vertex);
            o.world = w.xyz;
            o.pos = mul(UNITY_MATRIX_VP, w);
            o.normal = UnityObjectToWorldNormal(v.normal);
            // From many metres off the glass's own depth is too close to tell from this: a five-thousandth nearer (4 mm at 20 m).
            #if defined(UNITY_REVERSED_Z)
            o.pos.z *= 1.0 + 0.0002 * saturate(_RainFromOut);
            #endif
            return o;
        }

        float4 frag(v2f i) : SV_Target
        {
            float rain = _RainState.x, wet = _RainState.y, travel = _RainState.z, speed = _RainState.w;
            float scale = max(_RainLook.x, 0.2);
            float clock = _RainLook.w;
            float2 uv = Surface(i.world);

            float3 V = normalize(_WorldSpaceCameraPos - i.world);
            float3 N = normalize(i.normal);
            if (dot(N, V) < 0.0) N = -N;
            float3 Nout = -N;                                    // the glass's outside faces away from the eye
            float kept = 1.0, near = 1.0;
            [branch] if (_RainFromOut > 0.5)
            {
                // From outside it is the side away from the canopy's middle: toward the eye on the near side, away from it on the
                // far side, seen through the canopy.
                float3 mid = mul(_RainAircraft, float4(i.world, 1.0)).xyz, face = mul((float3x3)_RainAircraft, N);
                Nout = dot(face, mid - _RainCanopy.xyz) >= 0.0 ? N : -N;
                // Of two panes one behind the other, or the two faces of thick glass, only the outer one is wet.
                [branch] if (_FrostMap.w > 0.0)
                {
                    float3 at = mid - _FrostAt.xyz;
                    float4 outer = tex2Dlod(_RainOutside, float4(FrostPlace(at), 0.0, 0.0));
                    kept = 1.0 - outer.w * smoothstep(0.004, 0.010, dot(outer.xyz - at, face * (dot(face, mid - _RainCanopy.xyz) >= 0.0 ? 1.0 : -1.0)));
                }
                // Drops finer than the picture's own dots would flicker: further off they give way to a soft sheen.
                near = 1.0 - smoothstep(0.002, 0.008, max(length(ddx(i.world)), length(ddy(i.world))));
            }

            // The glass's own directions (cotangent frame): T and B turn a direction in the world into one across
            // the glass (u, v); the same frame tilts the glint below.
            float2 dx = ddx(uv), dy = ddy(uv);
            float3 dp1 = ddx(i.world), dp2 = ddy(i.world);
            float3 dp2perp = cross(dp2, N), dp1perp = cross(N, dp1);
            // The sign of this determinant flips when the frame is drawn upside down (as when rendering into a texture
            // on DirectX); without it every direction on the glass comes out reversed and the water runs uphill.
            float handed = dot(dp1, dp2perp) < 0.0 ? -1.0 : 1.0;
            float3 T = (dp2perp * dx.x + dp1perp * dy.x) * handed;
            float3 B = (dp2perp * dx.y + dp1perp * dy.y) * handed;
            float invMax = rsqrt(max(max(dot(T, T), dot(B, B)), 1e-20));

            // Which way the water runs here: the airflow over the glass (the aircraft's true direction through the air,
            // sideslip and climb included), which wins from about 25 m/s, and gravity, which pulls it down the glass
            // when slow or parked.
            float3 air = _RainAir.xyz;
            float3 airAlong = air - Nout * dot(air, Nout);
            float airLen = length(airAlong);
            float3 down = float3(0.0, -1.0, 0.0);
            float3 drive = (airLen > 1e-4 ? airAlong / airLen : 0.0) * pow(_RainAir.w / 25.0, 2.0) + (down - Nout * dot(down, Nout));
            float2 flow = float2(dot(T, drive), dot(B, drive)) * invMax;
            float phi = dot(flow, flow) > 1e-8 ? atan2(flow.y, flow.x) : 1.5708;

            // Rain lands hardest on glass facing the rain as it comes at the aircraft (falling, blown by the wind, and
            // met head-on at speed): the windscreen at speed, the top when parked; sheltered glass gets little.
            float hits = saturate(0.15 + -dot(_RainHit.xyz, Nout) / 9.0);

            // The water in 22.5-degree flow directions, so it runs the right way all over the canopy while every drop
            // moves straight within its direction. Between two directions the one shrinks away as the other grows, over a
            // narrow band only: shrinking would wipe out the thin tracks.
            float stretch = speed * 4.0;
            float sector = phi / 0.392699;
            float s0 = floor(sector), t = smoothstep(0.35, 0.65, sector - s0);
            float2 poured = Poured(i.world, uv);
            float4 wiped = 0.0;                                  // how much a wiper has taken: x: of the tile's drops, y: the finest, z: the mist, w: cloud's
            float sheen = 0.0;
            #if SHADER_TARGET >= 45
            Wipe wipe = (Wipe)0;
            wipe.which = -1.0;
            [branch] if (_RainWipers > 0.5)
            {
                float3 p = mul(_RainAircraft, float4(i.world, 1.0)).xyz, nout = normalize(mul((float3x3)_RainAircraft, Nout));
                float inwards = dot(i.normal, Nout) < 0.0 ? 1.0 : 0.0;
                float2 rag = (float2(Noise(uv * 90.0) + Noise(uv * 230.0) * 0.5, Noise(uv * 90.0 + 41.0) + Noise(uv * 230.0 + 41.0) * 0.5) - 0.75) * 0.012;
                WipeOn(0, _RainWipeMap0, p, nout, inwards, rag, wipe);
                [branch] if (_RainWipers > 1.5) WipeOn(1, _RainWipeMap1, p, nout, inwards, rag, wipe);
                [branch] if (_RainWipers > 2.5) WipeOn(2, _RainWipeMap2, p, nout, inwards, rag, wipe);
                [branch] if (_RainWipers > 3.5) WipeOn(3, _RainWipeMap3, p, nout, inwards, rag, wipe);
                if (wipe.which >= 0.0)
                {
                    wiped = float4(wipe.shown, wipe.wiped * exp(wipe.when * _RainWipeBack.zxy));
                    // What gets under the rubber: beads finer than a pixel, in fine lines at the same places on every stroke, most of them next to nothing.
                    float line_ = Noise(float2(wipe.along * 260.0, wipe.which * 7.0));
                    sheen = wipe.wiped * exp(wipe.when * _RainWipeBack.w) * line_ * line_ * line_;
                }
            }
            #endif
            // How much of the glass here is the level tile's: by its tilt against the gravity felt, over a ragged border. Steeper than 35 degrees none.
            float lies = 0.0, rag_ = 0.0;
            float3 slopes = 0.0;
            [branch] if (_RainFelt.w > 0.001)
            {
                slopes = normalize(mul((float3x3)_RainAircraft, Nout));
                lies = slopes.y > 0.0 ? (1.0 - smoothstep(0.36, 0.58, length(_RainFelt.xyz - slopes * dot(_RainFelt.xyz, slopes)))) * _RainFelt.w : 0.0;
                rag_ = Noise(uv * 26.0) - 0.5;                          // no finer than the drops: they shrink whole, not cut open
                lies = smoothstep(0.2, 0.8, lies + rag_ * 4.0 * lies * (1.0 - lies));
            }
            float4 taken = float4(min(wiped.x + lies, 1.0), wiped.yzw);
            float4 w0 = Water(uv, s0 * 0.392699, scale, wet, rain, speed, stretch, hits, travel, clock, s0, poured, taken);
            float4 w1 = Water(uv, (s0 + 1.0) * 0.392699, scale, wet, rain, speed, stretch, hits, travel, clock, s0 + 1.0, poured, taken);
            w0.x -= t;
            w1.x -= 1.0 - t;
            float4 w = w1.x > w0.x ? w1 : w0;
            [branch] if (lies > 0.0)
            {
                // Where two ways of sloping meet both tiles shrink away over a narrow, ragged band, which stays where it is on the glass.
                float beside = smoothstep(-0.1, 0.1, (abs(slopes.x) - abs(slopes.z)) / max(length(slopes.xz), 1e-4) + rag_ * 0.4), dry = 1.0 - lies + wiped.x + (1.0 - poured.x) * (1.0 - poured.x);
                // A pane modelled as thick glass has two faces: the rain lies on the outer one.
                [branch] if (dot(i.normal, Nout) < 0.0 && _FrostMap.w > 0.0)
                {
                    float3 at = mul(_RainAircraft, float4(i.world, 1.0)).xyz - _FrostAt.xyz;
                    float4 outside = tex2Dlod(_RainOutside, float4(FrostPlace(at), 0.0, 0.0));
                    dry += outside.w * smoothstep(0.004, 0.008, dot(outside.xyz - at, slopes));
                }
                float4 l = 0.0;
                [branch] if (beside > 0.0) { l = LevelWater(uv, slopes, true, scale); l.x -= 1.0 - beside; }
                [branch] if (beside < 1.0) { float4 m = LevelWater(uv, slopes, false, scale); m.x -= beside; if (m.x > l.x) l = m; }
                l.x -= dry;
                if (l.x > max(w.x, 0.0)) w = l;
            }
            #if SHADER_TARGET >= 45
            [branch] if (wipe.which >= 0.0)
            {
                float wide;
                float4 own;
                [branch] if (wipe.which < 0.5) own = WipeWater(0, _RainWipeDrops0, wipe.at, wide);
                else [branch] if (wipe.which < 1.5) own = WipeWater(1, _RainWipeDrops1, wipe.at, wide);
                else [branch] if (wipe.which < 2.5) own = WipeWater(2, _RainWipeDrops2, wipe.at, wide);
                else own = WipeWater(3, _RainWipeDrops3, wipe.at, wide);
                own.x -= 1.0 - wipe.shown + wipe.back + (1.0 - poured.x) * (1.0 - poured.x);
                if (own.x > max(w.x, 0.0))
                {
                    float3 lean = mul(own.yzw, (float3x3)_RainAircraft);       // back into the world
                    w = float4(own.x, float2(dot(lean, T), dot(lean, B)) * invMax, wide);
                }
            }
            float4 ice = 0.0;
            [branch] if (_RainIceOn > 0.001)
            {
                float4 melt;
                float melted;
                ice = Snow(i.world, max(length(dx), length(dy)) * 0.8, melt, melted) * smoothstep(0.0, 0.6, poured.x);
                melt.x -= (1.0 - poured.x) * (1.0 - poured.x) + wiped.z;
                if (melt.x > max(w.x, 0.0))
                {
                    float3 lean = mul(melt.yzw, (float3x3)_RainAircraft);      // back into the world
                    float2 s = float2(dot(lean, T), dot(lean, B)) * invMax;
                    float l = length(s);
                    w = float4(melt.x, s * (l > 1.0 ? 1.0 / l : 1.0), melted);
                }
            }
            #endif
            w.x = saturate(w.x);

            // Water edges, smoothed over a pixel.
            float aa = max(fwidth(w.x), 1e-4);
            float mask = smoothstep(0.0, aa * 1.5, w.x) * near;
            float2 slope = w.yz;
            float nz = sqrt(saturate(1.0 - dot(slope, slope)));

            // From the glass to the screen: how far a step across the glass moves on screen.
            float det = dx.x * dy.y - dx.y * dy.x;
            float2 toScreen0 = float2(dy.y, -dx.y), toScreen1 = float2(-dy.x, dx.x);   // inverse Jacobian columns (times det)

            // A drop is a tiny fisheye lens: it bends the view by up to ~25 degrees at its edge, so it shows a wide,
            // shrunken, upside-down picture of the scene (the sky at its bottom, the ground at its top), sharp: the
            // water clears the mist. The bend is an angle, so its reach on screen is set by the camera's focal length.
            float2 dirPx = abs(det) > 1e-12 ? (toScreen0 * slope.x + toScreen1 * slope.y) / det : 0.0;
            float dirLen = length(dirPx);
            float focalPx = _RainScreen.y * 0.5 * abs(UNITY_MATRIX_P[1][1]);
            float2 px = dirLen > 1e-6 ? -dirPx / dirLen * length(slope) * 0.45 * focalPx * _RainLook.y : 0.0;
            float pxLen = length(px);
            px *= pxLen > _RainScreen.y * 0.35 ? _RainScreen.y * 0.35 / pxLen : 1.0;
            float dropPixels = w.w / max(length(dx) + length(dy), 1e-6) * 2.0;
            float lod = lerp(1.4, 0.0, saturate(dropPixels / 14.0));

            float2 screen = i.pos.xy * _RainScreen.zw;
            float3 seen = tex2Dlod(_RainScene, float4(screen + px * _RainScreen.zw, 0.0, lod)).rgb;

            if (_RlRoundOn > 0.5 && mask > 0.0)
            {
                // The drop as it is: it bends the view far past the screen's edge and round the cockpit's frame. What the
                // screen shows of the world out there is taken from it, the rest from the rays.
                float3 across = (T * slope.x + B * slope.y) * invMax, D = -V;
                across -= D * dot(across, D);
                float bend = saturate(length(slope)) * 0.75 * _RainLook.y;
                float3 way = D * cos(bend) - across / max(length(across), 1e-5) * sin(bend);
                float4 h = mul(UNITY_MATRIX_VP, float4(_WorldSpaceCameraPos + way, 1.0));
                float2 u = h.xy / max(h.w, 1e-4) * float2(0.5, -0.5) + 0.5;
                float2 in_ = smoothstep(0.0, 0.05, u) * smoothstep(0.0, 0.05, 1.0 - u);
                float shows = h.w > 0.0 ? in_.x * in_.y * smoothstep(0.6, 1.0, tex2Dlod(_RlPane, float4(u, 0.0, 0.0)).a) : 0.0;
                seen = lerp(Round(way, lod), tex2Dlod(_RainScene, float4(u, 0.0, lod)).rgb, shows);
            }

            // Light caught inside the drop near its edge: a dark outline, and a bright crescent on the far side.
            float edge = smoothstep(0.82, 1.0, length(slope));               // a thin dark outline, not a ring
            seen *= lerp(1.0, 0.45, edge);

            // The drop's surface for the glint: tilt the glass normal by the drop's slope.
            float3 Nd = normalize(N * nz - (T * slope.x + B * slope.y) * invMax);
            float spec = pow(saturate(dot(reflect(-V, Nd), _RainSun.xyz)), 350.0) * _RainSun.w;
            float fres = pow(1.0 - saturate(dot(Nd, V)), 4.0);
            seen += _RainSunColor.rgb * spec * 12.0 + _RainAmbient.rgb * fres * 0.4;
            [branch] if (_RainFromOut > 0.5)
            {
                // Before a dark cockpit it is the sky that shows a drop: mirrored on its upper side, and, brighter, gathered by the drop
                // as by a lens and thrown back out near its lower edge.
                float3 lean = (T * slope.x + B * slope.y) * -invMax;
                float steep = length(slope), up = reflect(-V, Nd).y;
                float mirrored = (0.03 + 0.97 * pow(1.0 - saturate(dot(Nd, V)), 5.0)) * smoothstep(-0.2, 0.4, up);
                float gathered = smoothstep(0.35, 0.85, steep) * (1.0 - smoothstep(0.93, 1.0, steep)) * saturate(-lean.y / max(steep, 1e-3));
                seen += _RainAmbient.rgb * 2.0 * (mirrored + 0.45 * gathered);
            }

            // The misted glass between the water: a heavy blur with a pale haze from the light around, which makes
            // lights bloom. Slow ripples in the wet film bend it a little.
            // It comes in patches, which spread and join as the glass mists over.
            float film = _RainMist.z * poured.x * (1.0 - wiped.z), patchy = Noise(uv * 9.0) * 0.65 + Noise(uv * 31.0 + 4.7) * 0.35;
            film *= lerp(smoothstep(0.35, 0.75, patchy), 1.0, smoothstep(0.05, 0.40, film));
            float mist = saturate(_RainMist.x * film * 1.4 * (1.0 - 0.6 * speed) + _RainLook.z * poured.x * 0.6 * (1.0 - wiped.w) + 0.12 * sheen);   // the airflow thins the film
            float2 fp = uv * 14.0 / scale + clock * float2(0.09, 0.21);
            float ripple = Noise(fp) - Noise(fp + 7.3);
            float2 filmPx = float2(ripple, Noise(fp * 1.7 + 3.1) - 0.5) * 4.0 * film;
            float2 filmUv = screen + filmPx * _RainScreen.zw;
            float3 blurred = tex2Dlod(_RainScene, float4(filmUv, 0.0, lerp(0.5, 4.5, mist))).rgb;
            float3 glow = tex2Dlod(_RainScene, float4(filmUv, 0.0, 6.5)).rgb;
            float3 fogged = lerp(blurred, glow, 0.35 * mist) + glow * 0.25 * mist * _RainMist.y;
            float speckle = Noise(uv * 900.0 / scale) * 0.08 * mist;                // the misting's own grain
            fogged *= 1.0 - speckle;
            float fogAlpha = saturate(mist * (0.85 + 0.15 * ripple) + film * 0.15);
            [branch] if (_RainFromOut > 0.5)
            {
                // The film is on this side of the glass, so it does not veil the view as the misted glass before one's eyes does. What it
                // does is mirror the sky a little, and the drops too small to see do the same: the glass stays clear, with a fine speckle of
                // them on it. That is as fine as the picture's dots from any distance, and sits still on the glass. Only the wall toward
                // the eye has it: the far one, seen through it, would end in a hard edge across the canopy.
                float front = dot(Nout, V) > 0.0 ? 1.0 : 0.0;
                float beads = saturate(wet * 1.6) * poured.x * (1.0 - wiped.x) * (1.0 - near) * (1.0 - 0.5 * speed) * front;
                float fine = log2(max(max(length(dx), length(dy)) * OutsideBead, 0.002)), step_ = floor(fine);
                float2 grain = uv * exp2(-step_);
                float dots = smoothstep(0.50, 0.95, lerp(Noise(grain), Noise(grain * 0.5 + 5.7), fine - step_));
                float all = saturate(0.35 * film * front + beads);
                float mirrored = 0.03 + 0.97 * pow(1.0 - saturate(dot(N, V)), 4.0);
                fogAlpha = all * (0.35 + 0.25 * dots);
                fogged = lerp(tex2Dlod(_RainScene, float4(filmUv, 0.0, 1.0 + all)).rgb, glow, 0.1 * all) + _RainAmbient.rgb * (mirrored * 0.4 + beads * (0.02 + OutsideShine * dots));
            }

            float3 colour = lerp(fogged, seen, mask);
            float alpha = max(mask, fogAlpha);

            #if SHADER_TARGET >= 45
            [branch] if (_RainIceOn > 0.001)
            {
                if (ice.a > 0.004)
                {
                    float3 is = ice.rgb / ice.a;
                    // It stands against the light: what comes through it from outside, and the sky's light on it.
                    float3 snow = (glow * 0.35 + _RainAmbient.rgb * 0.9) * (is.x / 0.7);
                    snow += _RainSunColor.rgb * _RainSun.w * (0.2 + 0.7 * pow(saturate(dot(-V, _RainSun.xyz)), 4.0)) * is.x;
                    float2 lie = float2(cos(is.z * 6.2831853), sin(is.z * 6.2831853)) * 0.35;
                    float3 face = normalize(N + (T * lie.x + B * lie.y) * invMax);
                    snow += _RainSunColor.rgb * _RainSun.w * pow(saturate(dot(reflect(-V, face), _RainSun.xyz)), 200.0) * 4.0 * (1.0 - is.y);
                    snow += Lamplight(i.world) * 0.4;
                    snow *= _RainIceOn;
                    // Soaked, it goes glassy.
                    float3 through = tex2Dlod(_RainScene, float4(screen, 0.0, 2.5)).rgb;
                    snow = lerp(snow, through, 0.35 * is.y);
                    float under = alpha * (1.0 - ice.a), all = ice.a + under;
                    colour = (snow * ice.a + colour * under) / max(all, 1e-4);
                    alpha = all;
                }
            }

            // Ice over all of it, creeping in from the glass's edges.
            [branch] if (_RainFrost.x > 0.001)
            {
                float4 rime = Frost(uv, FrostReach(i.world), _RainFrost.x, _RainFrost.y, max(length(dx), length(dy)) * 0.8);
                [branch] if (max(rime.w, rime.y) > 0.002)
                {
                    float3 through = tex2Dlod(_RainScene, float4(screen, 0.0, lerp(0.5, 5.0, rime.y))).rgb;
                    float3 white = (glow * 0.35 + _RainAmbient.rgb * 0.9) * rime.x;
                    float ahead = saturate(dot(-V, _RainSun.xyz));
                    white += _RainSunColor.rgb * _RainSun.w * (0.15 + 0.45 * pow(ahead, 6.0)) * rime.x;
                    // A face throws the sun at the eye: off it from behind, bent through it from ahead.
                    float2 lie = float2(cos(rime.z * 6.2831853), sin(rime.z * 6.2831853)) * (0.05 + 0.5 * frac(rime.z * 7.3));
                    float3 tilt = (T * lie.x + B * lie.y) * invMax;
                    white += _RainSunColor.rgb * _RainSun.w * (pow(saturate(dot(reflect(-V, normalize(N + tilt)), _RainSun.xyz)), 300.0) + pow(saturate(dot(normalize(tilt - V), _RainSun.xyz)), 700.0)) * 4.0;
                    white = (white + Lamplight(i.world) * 0.7 * rime.x) * _RainFrost.z;
                    float hazed = saturate(rime.y * 1.6), a = 1.0 - (1.0 - rime.w) * (1.0 - hazed);
                    float3 frosted = lerp(through, white, rime.w / max(a, 1e-4));
                    float under = alpha * (1.0 - a), all = a + under;
                    colour = (frosted * a + colour * under) / max(all, 1e-4);
                    alpha = all;
                }
            }

            // Ice from cloud.
            [branch] if (_RainRime.x > 0.001 && _RainRime.y < 0.999 && _FrostMap.w > 0.0)
            {
                float3 nose = normalize(_RainAircraft[2].xyz);
                float4 crust = Crust(i.world, dot(Nout, nose), max(length(dx), length(dy)) * 0.8);
                [branch] if (crust.z > 0.002)
                {
                    float glassy = max(_RainRime.w, smoothstep(0.0, 0.5, _RainRime.y));
                    float3 across = normalize(_RainAircraft[0].xyz);                // the slope as a tilt in the world
                    float3 tilt = -(across * crust.x + nose * crust.y);
                    tilt -= N * dot(tilt, N);
                    float2 bend = mul((float3x3)UNITY_MATRIX_V, tilt).xy * float2(1.0, _ProjectionParams.x < 0.0 ? -1.0 : 1.0);
                    bend /= 1.0 + length(bend);                                      // never so far that it brings in the window's frame
                    float ahead = saturate(dot(-V, _RainSun.xyz)), lit = dot(tilt, float3(0.25, 0.9, 0.0));
                    float3 face = normalize(N + tilt);

                    // White rime: grains that scatter the light. Thin, the day shines through it; thick, it is a white crust lit from outside.
                    float thick = saturate(crust.w * 2.4);
                    float3 blurred_ = tex2Dlod(_RainScene, float4(screen + bend * 0.02, 0.0, 4.5)).rgb;
                    float3 white = (glow * 0.40 + _RainAmbient.rgb * 0.95) * clamp(0.90 + 0.80 * lit, 0.45, 1.30) * lerp(1.0, 0.80, thick);
                    white += _RainSunColor.rgb * _RainSun.w * (0.15 + 0.55 * pow(ahead, 6.0) * (1.0 - 0.5 * thick));
                    white = (white + Lamplight(i.world) * 0.7) * _RainRime.z;
                    float3 rime = lerp(blurred_, white, 0.45 + 0.50 * thick);

                    // Clear ice: a lumpy lens. The view goes through it, bent and a little blurred, and its slopes catch the sky and the sun.
                    float3 through = tex2Dlod(_RainScene, float4(screen + bend * 0.022, 0.0, 2.0 + 2.5 * saturate(crust.w * 1.8))).rgb;
                    float rim = 0.02 + 0.98 * pow(1.0 - saturate(abs(dot(face, V))), 5.0);
                    float3 ice_ = lerp(through, glow, 0.35 * saturate(crust.w * 1.8)) * clamp(1.0 + 0.45 * lit - 0.20 * saturate(length(tilt)), 0.45, 1.35) + _RainAmbient.rgb * (0.45 * rim + 0.05 * saturate(crust.w * 1.4));
                    ice_ += (_RainSunColor.rgb * _RainSun.w * 2.0 + Lamplight(i.world)) * pow(saturate(dot(reflect(-V, face), _RainSun.xyz)), 160.0);

                    float a = crust.z * lerp(0.55 + 0.45 * thick, 1.0, glassy);
                    float3 iced = lerp(rime, ice_, glassy);
                    float under = alpha * (1.0 - a), all = a + under;
                    colour = (iced * a + colour * under) / max(all, 1e-4);
                    alpha = all;
                }
            }
            #endif
            return float4(colour, alpha * kept);
        }

        sampler2D _MainTex;
        float4 fragCopy(v2f_img i) : SV_Target
        {
            float4 c = tex2D(_MainTex, i.uv);
            return clamp(c, 0.0, 64.0);
        }
        ENDCG

        Pass
        {
            Name "Rain"
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            ENDCG
        }

        Pass
        {
            Name "Copy"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragCopy
            ENDCG
        }

        // Pass 2: draws the simulated drops (RainSim) into the water tile, each a dome (a teardrop when running), the
        // highest water winning where drops overlap. Each drop is drawn nine times, offset by the tile, so the tile
        // repeats seamlessly.
        Pass
        {
            Name "Splat"
            ZWrite Off
            ZTest Always
            Cull Off
            BlendOp Max
            Blend One One
            CGPROGRAM
            #pragma vertex vertSplat
            #pragma fragment fragSplat
            #pragma target 4.5

            StructuredBuffer<float4> _RainDropBuf;     // three per drop: x, y: position in the tile (m), z: contact radius (m), w: tail length (radii), under 1: how still it is after a drop fell into it; its own outline (three phases, raggedness); xy: out of round (size, twice the angle), z: sag, w: flatness

            float4 _RainWay;                           // xy: the way the water runs in the tile, z: 1 for the level glass's

            struct v2s { float4 pos : SV_POSITION; float2 d : TEXCOORD0; float2 a : TEXCOORD1; float4 shape : TEXCOORD2; float4 form : TEXCOORD3; };

            v2s vertSplat(uint vid : SV_VertexID)
            {
                uint quad = vid / 6u, corner = vid - quad * 6u;
                uint drop = quad / 9u, copy = quad - drop * 9u;
                float4 dr = _RainDropBuf[drop * 3u];
                float4 shape = _RainDropBuf[drop * 3u + 1u];
                float4 form = _RainDropBuf[drop * 3u + 2u];
                float2 offset = float2((float)(copy % 3u) - 1.0, (float)(copy / 3u) - 1.0) * _RainTile.x;
                // Corners of two triangles: (-1,-1) (1,-1) (1,1) / (-1,-1) (1,1) (-1,1).
                float2 k = corner == 0u || corner == 3u ? float2(-1.0, -1.0) : corner == 1u ? float2(1.0, -1.0)
                    : corner == 5u ? float2(-1.0, 1.0) : float2(1.0, 1.0);
                float a = dr.z, tail = max(dr.w, 1.0);
                float2 local = float2(k.x * a, k.y > 0.0 ? a : -a * tail) * (1.3 + 0.5 * length(form.xy));   // the tail trails behind (-y); room for a ragged edge
                float2 p = (dr.xy + offset + float2(_RainWay.y, -_RainWay.x) * local.x + _RainWay.xy * local.y) * _RainTile.y;                     // 0..1 across the tile
                v2s o;
                float y = p.y * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                y = -y;
                #endif
                o.pos = float4(p.x * 2.0 - 1.0, y, 0.5, 1.0);
                o.d = float2(local.x / a, local.y > 0.0 ? local.y / a : local.y / (a * tail));
                o.a = float2(a, 1.0 - min(dr.w, 1.0));
                // Its own ragged outline: the edge of a drop on glass catches on the surface and is never a true circle.
                o.shape = shape;
                o.form = form;
                return o;
            }

            float4 fragSplat(v2s i) : SV_Target
            {
                float4 h = Dome(i.d, i.a.x, i.shape, i.form);
                h.y *= lerp(1.0, pow(i.form.w, -0.2), _RainWay.z);         // lying flat, it is only at its rim that it is steep: the slopes are told by this
                // A pool a drop has just fallen into: soft rings run outward and die down in a quarter of a second.
                [branch] if (i.a.y > 0.0)
                {
                    float r2 = dot(i.d, i.d);
                    h.x -= i.a.y * 0.035 * saturate(1.0 - r2) * (1.0 + sin(sqrt(r2) * 15.0 + 8.0 * log(i.a.y)));
                }
                return h;
            }
            ENDCG
        }

        // Pass 3: rain falling through the air round the camera, drawn into the world before the cockpit, in nested
        // layers (near, mid, far boxes round the camera that wrap as the rain moves). Each drop is a thin streak along
        // its motion relative to the camera over one exposure: falling (and blown by the wind) when still, rushing
        // past at speed. Close drops are wider (their real size), distant ones hairlines.
        Pass
        {
            Name "Streaks"
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vertStreak
            #pragma fragment fragStreak
            #pragma target 3.5

            float4 _RainFall;      // xyz: the rain's motion relative to the camera (world, m/s), w: exposure (s)
            float4 _RainBox;       // xyz: where the falling rain has got to (wraps in the box), w: box size (m)
            float4 _RainStreak;    // x: streaks drawn, y: opacity, z: least width (pixels), w: nearest distance (m)
            float4 _RainEye;       // xyz: camera position, w: this layer's seed
            float4 _RainColor;

            struct v2r { float4 pos : SV_POSITION; float2 st : TEXCOORD0; float alpha : TEXCOORD1; float3 lit : TEXCOORD2; };

            v2r vertStreak(uint vid : SV_VertexID)
            {
                v2r o;
                uint id = vid / 6u, corner = vid - id * 6u;
                o.pos = float4(0.0, 0.0, -2.0, 1.0);
                o.st = 0.0;
                o.alpha = 0.0;
                o.lit = 0.0;
                if ((float)id >= _RainStreak.x) return o;

                float3 h = hash33(float3((float)(id % 4096u) + 0.5, (float)(id / 4096u) + 17.5, 3.7 + _RainEye.w));
                float S = _RainBox.w;
                float3 local = frac(h + _RainBox.xyz / S) * S - S * 0.5;
                float3 p0 = _RainEye.xyz + local + _RainRotorEye[6].xyz, moves = _RainFall.xyz, bent = 0.0;
                if (_RainRotors > 0.5 && !RotorBend(p0, float3(_RainFall.x, -8.0, _RainFall.z), 12, bent)) return o;      // in a rotor's air
                if (_RainRotors > 0.5) moves += bent - float3(_RainFall.x, -8.0, _RainFall.z);
                float dist = max(length(local), length(p0 - _RainEye.xyz));
                if (RainBlown(p0) <= frac(h.y * 11.7)) return o;   // under a roof
                float3 trail = moves * _RainFall.w * lerp(0.8, 1.2, frac(h.x * 7.13));
                float tl = length(trail);
                trail *= tl > S * 0.25 ? S * 0.25 / tl : 1.0;
                float3 p1 = p0 - trail;

                float4 c0 = mul(UNITY_MATRIX_VP, float4(p0, 1.0));
                float4 c1 = mul(UNITY_MATRIX_VP, float4(p1, 1.0));
                if (c0.w < 0.1 || c1.w < 0.1) return o;
                float2 screen = _ScreenParams.xy;
                float2 s0 = c0.xy / c0.w * screen, s1 = c1.xy / c1.w * screen;     // pixels (doubled)
                float2 along = s1 - s0;
                float lenPx = length(along) * 0.5;
                along = lenPx > 1e-3 ? along / (lenPx * 2.0) : float2(0.0, 1.0);
                float2 across = float2(-along.y, along.x);

                // A raindrop is 1-4 mm across: wide close by, a hairline far off (with the opacity scaled to match).
                float focal = screen.y * 0.5 * abs(UNITY_MATRIX_P[1][1]);
                float dropPx = lerp(0.0006, 0.0020, h.z * h.z * h.z) * focal / c0.w;
                float width = max(_RainStreak.z, dropPx);
                float thin = saturate(dropPx / _RainStreak.z);

                // Two triangles over (t along, side across): (0,-1) (1,-1) (1,1) / (0,-1) (1,1) (0,1).
                float t = corner == 1u || corner == 2u || corner == 4u ? 1.0 : 0.0;
                float side = corner == 2u || corner == 4u || corner == 5u ? 1.0 : -1.0;
                float4 c = t > 0.5 ? c1 : c0;
                float2 grow = (across * side * width + along * (t > 0.5 ? 1.0 : -1.0) * width) / screen * 2.0;
                c.xy += grow * c.w;
                o.pos = c;
                o.st = float2(t, side);

                // Fainter when spread over a long streak; faded in outside the canopy and out at the box's edge.
                float fade = smoothstep(_RainStreak.w, _RainStreak.w * 1.6, length(p0 - _RainEye.xyz)) * (1.0 - smoothstep(S * 0.3, S * 0.5, dist));
                o.alpha = _RainStreak.y * fade * lerp(1.0, 0.35, saturate(lenPx / 300.0)) * lerp(0.45, 1.0, h.y) * lerp(0.6, 1.0, thin);
                o.lit = o.alpha > 0.002 ? Lamplight(p0) * 0.5 : 0.0;
                return o;
            }

            float4 fragStreak(v2r i) : SV_Target
            {
                float a = i.alpha * (1.0 - i.st.y * i.st.y) * smoothstep(0.0, 0.2, i.st.x) * smoothstep(1.0, 0.75, i.st.x);
                return float4(_RainColor.rgb + i.lit, a);
            }
            ENDCG
        }

        // Pass 4: rain in the distance, as curtains of fine streaks on shells round the camera (5 m to 80 m),
        // drawn only where the scene lies beyond them (read from the depth buffer), so hills, buildings and the ground
        // in front cut them off. The streaks run along the rain's motion relative to the camera: straight down when
        // still, fanning out from the point you fly towards at speed.
        Pass
        {
            Name "Curtains"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vertCurtain
            #pragma fragment fragCurtain
            #pragma target 3.5

            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4x4 _RainInvVP;   // screen (NDC) -> world for this camera
            float4 _RainFall;      // xyz: the rain's motion relative to the camera (world, m/s), w: exposure (s)
            float4 _RainEye;       // xyz: camera position, w: time the rain has fallen (s)
            float4 _RainCurtain;   // x: opacity, y: nearest shell (m), z: rain 0..1
            float4 _RainColor;

            struct v2c { float4 pos : SV_POSITION; };

            v2c vertCurtain(uint vid : SV_VertexID)
            {
                v2c o;
                float2 p = float2((vid << 1) & 2, vid & 2);                       // one triangle over the screen
                o.pos = float4(p * 2.0 - 1.0, 0.5, 1.0);
                return o;
            }

            // One shell: the streaks on a sphere of radius R round the camera, seen along direction dir. Every streak
            // has its own place across its lane, length, gap and strength, so no lines or stripes form; most lane
            // stretches are empty.
            float Shell(float3 dir, float3 axis, float R, float speed, float time, float seed)
            {
                float c = dot(dir, axis);
                float s = sqrt(saturate(1.0 - c * c));
                float3 side = normalize(abs(axis.y) < 0.99 ? cross(axis, float3(0, 1, 0)) : cross(axis, float3(1, 0, 0)));
                float3 up = cross(side, axis);
                float phi = atan2(dot(dir, up), dot(dir, side));                  // round the rain's motion
                float along = acos(clamp(c, -1.0, 1.0)) * R;                      // metres from where the rain comes from
                float lanes = 1500.0 + 330.0 * seed;
                float x = phi / 6.2832 * lanes;
                float lane = floor(x);
                float3 r = hash33(float3(lane, seed * 31.7, R));
                float ddxX = ddx(x), ddyX = ddy(x);
                ddxX -= lanes * round(ddxX / lanes);                             // no blow-up where the angle wraps round
                ddyX -= lanes * round(ddyX / lanes);
                float pixel = abs(ddxX) + abs(ddyX) + 1e-4;                      // one pixel, in lanes

                // Falling segments along the lane, each with its own spacing.
                float len = clamp(speed / 50.0, 0.15, 3.0);                     // its smear over the exposure
                float spacing = len * (1.6 + 1.6 * r.y) + 0.25;
                float y = (along - time * speed * lerp(0.85, 1.15, r.z)) / spacing + r.y * 13.0;
                float cell = floor(y);
                float3 q = hash33(float3(lane + 0.5, cell, seed * 7.3 + R));
                float present = step(0.45, q.z);                                  // about half of the stretches
                float centre = 0.15 + 0.7 * q.x;                                  // anywhere across the lane
                float width = pixel * lerp(0.4, 1.0, q.y);
                float across = abs(frac(x) - centre);
                float lineMask = (1.0 - smoothstep(0.0, width + pixel * 0.5, across)) * lerp(0.35, 1.0, q.y);
                float seg = frac(y) - q.x * 0.3;
                float l = len / spacing * lerp(0.6, 1.0, q.z);
                float segMask = smoothstep(0.0, l * 0.3, seg) * (1.0 - smoothstep(l * 0.6, l, seg));
                return lineMask * segMask * present * smoothstep(0.03, 0.25, s);
            }

            float4 fragCurtain(v2c i) : SV_Target
            {
                float2 uv = i.pos.xy / _ScreenParams.xy;
                float raw = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv);
                float2 ndc = float2(uv.x * 2.0 - 1.0, uv.y * 2.0 - 1.0);
                #if UNITY_UV_STARTS_AT_TOP
                ndc.y = -ndc.y;
                #endif
                float4 far = mul(_RainInvVP, float4(ndc, raw, 1.0));
                float3 hit = far.xyz / far.w;
                float sceneDist = length(hit - _RainEye.xyz);
                #if defined(UNITY_REVERSED_Z)
                if (raw <= 0.0) sceneDist = 1e6;                                  // sky
                #else
                if (raw >= 1.0) sceneDist = 1e6;
                #endif
                float4 farPlane = mul(_RainInvVP, float4(ndc, 0.5, 1.0));
                float3 dir = normalize(farPlane.xyz / farPlane.w - _RainEye.xyz);

                float speed = length(_RainFall.xyz);
                float3 axis = speed > 0.01 ? _RainFall.xyz / speed : float3(0, -1, 0);
                float a = 0.0;
                float R = _RainCurtain.y;
                [unroll] for (int k = 0; k < 6; k++)
                {
                    float vis = smoothstep(R * 0.9, R * 1.1, sceneDist) * RainBlown(_RainEye.xyz + dir * R);
                    a += Shell(dir, -axis, R, speed, _RainEye.w, k + 1.0) * vis * lerp(1.0, 0.6, k / 5.0);
                    R *= 1.75;
                }
                return float4(_RainColor.rgb, saturate(a) * _RainCurtain.x);
            }
            ENDCG
        }

        // Pass 5: splashes where rain hits the ground (and buildings and aircraft) round the camera: a ring spreading
        // on the surface and a little crown of spray thrown up, each lasting a fraction of a second.
        Pass
        {
            Name "Splashes"
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vertSplash
            #pragma fragment fragSplash
            #pragma target 4.5

            StructuredBuffer<float4> _RainSplashBuf;   // two per splash: position (xyz), age (0..1); surface normal (xyz), size (m)
            float4 _RainColor;
            float4 _RainSplash;    // x: opacity

            struct v2p { float4 pos : SV_POSITION; float2 q : TEXCOORD0; float2 info : TEXCOORD1; float3 lit : TEXCOORD2; };

            v2p vertSplash(uint vid : SV_VertexID)
            {
                uint quad = vid / 6u, corner = vid - quad * 6u;
                uint splash = quad / 2u, part = quad - splash * 2u;            // 0: the ring on the surface, 1: the crown
                float4 a = _RainSplashBuf[splash * 2u];
                float4 b = _RainSplashBuf[splash * 2u + 1u];
                float age = a.w, size = b.w;
                float3 n = normalize(b.xyz);
                float2 k = corner == 0u || corner == 3u ? float2(-1.0, -1.0) : corner == 1u ? float2(1.0, -1.0)
                    : corner == 5u ? float2(-1.0, 1.0) : float2(1.0, 1.0);
                float3 world;
                if (part == 0u)
                {
                    float3 t = normalize(abs(n.y) < 0.9 ? cross(n, float3(0, 1, 0)) : cross(n, float3(1, 0, 0)));
                    float3 bt = cross(n, t);
                    float r = size * (0.3 + 1.7 * age);
                    world = a.xyz + n * 0.01 + (t * k.x + bt * k.y) * r;
                }
                else
                {
                    float3 toEye = _WorldSpaceCameraPos - a.xyz;
                    float3 right = normalize(cross(n, toEye));
                    float w = size * (0.4 + 0.9 * age), hgt = size * 1.6 * sin(saturate(age * 1.3) * 3.1416);
                    world = a.xyz + right * k.x * w + n * (k.y * 0.5 + 0.5) * max(hgt, 1e-4);
                }
                v2p o;
                o.pos = mul(UNITY_MATRIX_VP, float4(world, 1.0));
                o.q = k;
                o.info = float2(age, (float)part);
                o.lit = Lamplight(a.xyz + n * 0.1) * 0.5;
                return o;
            }

            float4 fragSplash(v2p i) : SV_Target
            {
                float age = i.info.x;
                float a;
                if (i.info.y < 0.5)
                {
                    float d = length(i.q);
                    a = (1.0 - smoothstep(0.0, 0.18, abs(d - 0.85))) * (1.0 - age);
                }
                else
                {
                    // A crown: spray rising from the middle and fanning out, thinning at the top.
                    float x = i.q.x, y = i.q.y * 0.5 + 0.5;
                    float fan = abs(x) - y * 0.75;
                    a = (1.0 - smoothstep(0.0, 0.3, abs(fan))) * (1.0 - y) * (1.0 - age * age);
                }
                return float4(_RainColor.rgb + i.lit, saturate(a) * _RainSplash.x);
            }
            ENDCG
        }

        // Pass 6: rain fog, in place of the game's storm fog. Height fog fitted to a Cycles volume-scattering reference
        // (Reference/fog_sim.py): extinction sigma0 * exp(-height / H) integrated exactly along each view ray to what
        // the depth buffer says it sees (the sky: out to 40 km, or up out of the fog), the scene dimmed by the
        // transmittance T and the fog's own light added in its place: an even glow in the game's fog colour plus a
        // forward-scattered share of the sun (Henyey-Greenstein, g = 0.5). Slow drifting patches vary the density.
        Pass
        {
            Name "Fog"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend One SrcAlpha
            CGPROGRAM
            #pragma vertex vertFog
            #pragma fragment fragFog
            #pragma target 3.5

            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4x4 _RainInvVP;
            float4 _RainEye;        // xyz: camera position, w: camera altitude above sea level (m)
            float4 _RainFogParams;      // x: extinction at sea level (1/m), y: height scale (m), z: sun share, w: patchiness
            float4 _RainFogColor;       // the fog's even glow
            float4 _RainFogSun;         // xyz: direction towards the sun, w: 0..1 how much sun gets through
            float4 _RainFogSunColor;
            float4 _RainFogOrigin;      // xz: local -> global position offset (the world origin moves)
            float4 _RainFogDrift;       // xy: drift of the patches (m)

            struct v2f6 { float4 pos : SV_POSITION; };

            v2f6 vertFog(uint vid : SV_VertexID)
            {
                v2f6 o;
                float2 p = float2((vid << 1) & 2, vid & 2);
                o.pos = float4(p * 2.0 - 1.0, 0.5, 1.0);
                return o;
            }

            // Optical depth of sigma0 * exp(-z / H) along a ray from altitude z0, length d, climbing dz.
            float OpticalDepth(float z0, float d, float dz)
            {
                float H = _RainFogParams.y;
                float k = dz / H;
                float f = abs(k) < 1e-3 ? 1.0 - 0.5 * k : (1.0 - exp(-k)) / k;
                return _RainFogParams.x * exp(-z0 / H) * d * f;
            }

            float4 fragFog(v2f6 i) : SV_Target
            {
                float2 uv = i.pos.xy / _ScreenParams.xy;
                float raw = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv);
                float2 ndc = float2(uv.x * 2.0 - 1.0, uv.y * 2.0 - 1.0);
                #if UNITY_UV_STARTS_AT_TOP
                ndc.y = -ndc.y;
                #endif
                float4 h = mul(_RainInvVP, float4(ndc, raw, 1.0));
                float3 hit = h.xyz / h.w;
                float4 f = mul(_RainInvVP, float4(ndc, 0.5, 1.0));
                float3 dir = normalize(f.xyz / f.w - _RainEye.xyz);
                float d = length(hit - _RainEye.xyz);
                #if defined(UNITY_REVERSED_Z)
                bool sky = raw <= 0.0;
                #else
                bool sky = raw >= 1.0;
                #endif
                if (sky)
                {
                    // Out to 40 km, but no further than 6 height scales above the camera (the fog has run out).
                    d = 40000.0;
                    if (dir.y > 1e-3) d = min(d, 6.0 * _RainFogParams.y / dir.y);
                }
                // The sea is drawn after this but is not in the depth buffer: stop at its surface (sea level).
                if (dir.y < -1e-4 && _RainEye.w > 0.0) d = min(d, _RainEye.w / -dir.y);
                float tau = OpticalDepth(_RainEye.w, d, dir.y * d);

                // Drifting patches of thicker and thinner fog, sampled at the middle of the ray's foggy stretch.
                float3 mid = _RainEye.xyz + dir * min(d, 6000.0) * 0.5;
                float2 at = (mid.xz + _RainFogOrigin.xz + _RainFogDrift.xy) / 1800.0;
                float patch = Noise(at) * 0.65 + Noise(at * 2.7 + 5.1) * 0.35;
                tau *= lerp(1.0 - _RainFogParams.w, 1.0 + _RainFogParams.w, patch);

                float T = exp(-tau);
                float c = dot(dir, _RainFogSun.xyz);
                const float g = 0.5;
                float phase = (1.0 - g * g) / pow(1.0 + g * g - 2.0 * g * c, 1.5);   // 1 for an even spread
                float3 light = _RainFogColor.rgb + _RainFogSunColor.rgb * (_RainFogParams.z * phase * _RainFogSun.w);
                return float4(light * (1.0 - T), T);
            }
            ENDCG
        }

        // Pass 7: water running off the edges of roofs (RainShelter), after a drop-by-drop
        // simulation (Reference/runoff_drops.py). Water this thin holds no thread: it breaks into drops at the edge,
        // thousands a second per metre, bunched under the places where it gathers, and they fall as a grainy veil that
        // speeds up, thins and spreads on the way down. Each 0.75 m of edge is a ribbon hanging from it, bent by the
        // wind, with the drops worked out per pixel: what is seen s seconds of fall below the edge left it s seconds
        // ago. Plus puffs of spray where it lands.
        Pass
        {
            Name "Runoff"
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vertRun
            #pragma fragment fragRun
            #pragma target 4.5

            StructuredBuffer<float4> _RainEdgeBuf;   // two per edge: lip (xyz), amount; half its length along (xz), fall (m), seed
            float4 _RainRun;       // x: strength, y: time (s), zw: wind (m/s)
            float4 _RainColor;

            struct v2w
            {
                float4 pos : SV_POSITION;
                float4 q : TEXCOORD0;                     // ribbon: along the edge (m), below it (m), fall height (m), 0; spray: -1..1 twice, strength, 1
                nointerpolation float3 info : TEXCOORD1;  // water, seed, fade with distance
            };

            static const float VT = 8.0, G = 9.81;        // a big drop's terminal speed (m/s); gravity
            static const uint Segments = 12u, Puffs = 6u;
            static const float Lane = 0.013;              // lanes of drops: two to a jet (m)
            static const float Blur = 1.0 / 60.0;         // the exposure (s)

            // Seconds to fall y metres, with air drag, and the sideways pull of the air in that time (m per m/s).
            float FallTime(float y) { float e = exp(min(y * G / (VT * VT), 20.0)); return VT / G * log(e + sqrt(max(e * e - 1.0, 0.0))); }
            float Pull(float s) { return s - VT / G * (1.0 - exp(-s * G / VT)); }

            v2w vertRun(uint vid : SV_VertexID)
            {
                v2w o;
                o.pos = float4(0.0, 0.0, -2.0, 1.0);
                o.q = 0.0;
                o.info = 0.0;
                uint quad = vid / 6u, corner = vid - quad * 6u;
                uint part = quad % (Segments + Puffs), edge = quad / (Segments + Puffs);
                float4 a = _RainEdgeBuf[edge * 2u], b = _RainEdgeBuf[edge * 2u + 1u];
                float reach = max(length(b.xy), 0.01);                                // half its length
                float3 along = float3(b.x / reach, 0.0, b.y / reach), eye = _WorldSpaceCameraPos;
                float H = b.z, amount = a.w * _RainRun.x, fade = 1.0 - smoothstep(35.0, 48.0, distance(eye, a.xyz));
                if (amount <= 0.01 || fade <= 0.0) return o;
                float k = corner == 0u || corner == 3u || corner == 5u ? -1.0 : 1.0;
                float t = corner == 2u || corner == 4u || corner == 5u ? 1.0 : 0.0;
                float2 air = _RainRun.zw;
                float3 world;
                if (part < Segments)
                {
                    float f = ((float)part + t) / (float)Segments, y = H * f * f;      // shorter pieces near the edge
                    float s = FallTime(y);
                    float2 drift = air * Pull(s);
                    world = a.xyz + along * k * reach + float3(drift.x, -y, drift.y);
                    o.q = float4(k * reach, y, H, 0.0);
                }
                else
                {
                    float3 h = hash33(float3(b.w * 1.31 + 3.1, (float)part + 0.5, b.w * 0.17 + 9.7));
                    float beat = _RainRun.y * 6.0 + h.x * 9.0, age = frac(beat);
                    float3 own = hash33(float3(floor(beat), h.y * 90.0, b.w));
                    if (H > 59.0 || own.x > 0.3 + amount) return o;
                    float T = FallTime(H), size = lerp(0.03, 0.09, own.x);
                    float2 drift = air * Pull(T) + (own.yz - 0.5) * 0.14 * T;
                    world = a.xyz + along * (h.z - 0.5) * 2.0 * reach + float3(drift.x, -H, drift.y);
                    float3 across = normalize(cross(float3(0, 1, 0), eye - world) + 1e-5);
                    world += across * k * size * (0.5 + age) + float3(0.0, size * (0.4 + age) * t, 0.0);
                    o.q = float4(k, t * 2.0 - 1.0, 0.16 * (1.0 - age), 1.0);
                }
                o.pos = mul(UNITY_MATRIX_VP, float4(world, 1.0));
                o.info = float3(amount, b.w, fade);
                return o;
            }

            // One sheet of drops. x: along the edge (m), y: below it (m), px: pixel sizes there (m).
            float Drops(float x, float y, float2 px, float water, float seed, float wide)
            {
                float s = FallTime(y), v = max(VT * tanh(G * s / VT), 0.25);
                float gone = _RainRun.y - s;                                        // when this water left the edge
                // Knocked about sideways, more the longer it falls, differently for each bunch.
                float sway = (Noise(float2(gone * 9.0, seed + floor(x * 9.0) * 3.7)) - 0.5) * 0.07 * s;
                float lanes = (x + sway) / wide;
                float lane = floor(lanes);
                float3 l = hash33(float3(lane + 40.5, seed, wide * 300.0));
                // How much this jet carries: a few carry most of it, and each comes and goes.
                float bunch = Noise(float2((x + sway) * 11.0, seed * 5.3));
                float feed = water * (0.22 + 1.5 * bunch * bunch * bunch * bunch + 0.5 * l.x * l.x) * (0.45 + 1.1 * Noise(float2(gone * (1.0 + 2.5 * l.y), l.z * 60.0 + seed)));
                float rate = lerp(26.0, 40.0, l.y);                                 // drops a second, all slots full
                float beat = gone * rate + l.z * 17.0, slot = floor(beat);
                float3 d = hash33(float3(slot, lane + seed * 3.1, l.x * 50.0));
                if (d.x > feed) return 0.0;
                float r = lerp(0.0013, 0.0032, d.y * d.y);                          // drop radius (m)
                float span = Blur + 2.0 * r / v;                                    // seconds of fall its smear covers
                float lead = frac(beat) - d.z * max(0.0, 1.0 - span * rate);        // where in the slot it let go
                float soft = max(px.y / v * rate, 0.04);
                float len = min(span * rate, 1.0);
                float body = smoothstep(0.0, soft, lead) * (1.0 - smoothstep(len - soft, len, lead));
                // Its place across the lane wanders out as it falls.
                float off = (frac(lanes) - 0.5 - (frac(d.y * 37.0) - 0.5) * min(0.25 + 0.9 * s, 0.85)) * wide;
                float half_ = max(r, px.x * 0.6);
                float across = saturate(1.0 - off * off / (half_ * half_)) * min(1.0, r / (px.x * 0.6));
                // A smeared drop covers each spot for only part of the exposure (eased: the eye makes more of it).
                // No line at the top: drops come into sight a little way down, each lane in its own place.
                float begin = smoothstep(0.0, 1.0, (y - 0.10 * l.y * l.z) / (0.03 + 0.10 * l.x));
                return begin * body * across * pow(saturate(2.0 * r / v / span), 0.3);
            }

            float4 fragRun(v2w i) : SV_Target
            {
                float a;
                if (i.q.w > 0.5) a = saturate(1.0 - dot(i.q.xy, i.q.xy)) * i.q.z;
                else
                {
                    float2 px = float2(length(float2(ddx(i.q.x), ddy(i.q.x))), length(float2(ddx(i.q.y), ddy(i.q.y)))) + 1e-5;
                    // Far off, where jets are finer than pixels: fewer, wider lanes, each standing for several.
                    float level = max(0.0, log2(px.x * 2.0 / Lane)), whole = floor(level), wide = Lane * exp2(whole);
                    float gain = exp2(whole * 0.5), y = max(i.q.y, 0.001);
                    a = Drops(i.q.x, y, px, i.info.x, i.info.y, wide) + 0.8 * Drops(i.q.x + 0.011, y, px, i.info.x, i.info.y + 31.7, wide * 1.31);
                    a += 0.8 * Drops(i.q.x + 0.004, y, px, i.info.x, i.info.y + 63.1, wide * 1.73);
                    a = saturate(a * gain) * 0.9;
                    // The wet lip itself, glinting unevenly.
                    a = max(a, (1.0 - smoothstep(0.004, 0.012, i.q.y)) * 0.14 * Noise(float2(i.q.x * 60.0, _RainRun.y * 3.0 + i.info.y)) * saturate(i.info.x * 2.0));
                }
                return float4(_RainColor.rgb * 1.1, a * i.info.z);
            }
            ENDCG
        }

        // Pass 8: an aircraft's shape for BodyRunoff and WetSkin: where on its body (body space) each pixel is, and which part it is.
        Pass
        {
            Name "Outline"
            ZWrite On
            ZTest LEqual
            Cull Off
            CGPROGRAM
            #pragma vertex vertOutline
            #pragma fragment fragOutline
            float4x4 _RainBody;    // world -> body
            float _RainPart;
            struct v2o { float4 pos : SV_POSITION; float3 at : TEXCOORD0; };
            v2o vertOutline(float4 vertex : POSITION)
            {
                v2o o;
                float4 world = mul(unity_ObjectToWorld, float4(vertex.xyz, 1.0));
                o.pos = mul(UNITY_MATRIX_VP, world);
                o.at = mul(_RainBody, world).xyz;
                return o;
            }
            float4 fragOutline(v2o i) : SV_Target { return float4(i.at, _RainPart); }
            ENDCG
        }

        // Pass 9: the old tracks thin out.
        Pass
        {
            Name "TrackFade"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend Zero SrcColor
            CGPROGRAM
            #pragma vertex vertFade
            #pragma fragment fragFade
            #pragma target 4.5
            float _RainTrackFade;
            float4 vertFade(uint vid : SV_VertexID) : SV_POSITION { return float4(vid == 1u ? 3.0 : -1.0, vid == 2u ? 3.0 : -1.0, 0.5, 1.0); }
            float4 fragFade() : SV_Target { return _RainTrackFade; }
            ENDCG
        }

        // Pass 10: the stretches of track the runners left since the last picture, each nine times as the drops.
        Pass
        {
            Name "Track"
            ZWrite Off
            ZTest Always
            Cull Off
            BlendOp Max
            Blend One One
            CGPROGRAM
            #pragma vertex vertTrack
            #pragma fragment fragTrack
            #pragma target 4.5
            StructuredBuffer<float4> _RainTrackBuf;     // two per stretch: from xy, to zw (m in the tile); x: half width (m), y: how wet
            struct v2t { float4 pos : SV_POSITION; float2 p : TEXCOORD0; float4 ends : TEXCOORD1; float2 w : TEXCOORD2; };
            v2t vertTrack(uint vid : SV_VertexID)
            {
                uint quad = vid / 6u, corner = vid - quad * 6u;
                uint n = quad / 9u, copy = quad - n * 9u;
                float4 ends = _RainTrackBuf[n * 2u];
                float2 w = _RainTrackBuf[n * 2u + 1u].xy;
                float2 k = corner == 0u || corner == 3u ? float2(0.0, 0.0) : corner == 1u ? float2(1.0, 0.0)
                    : corner == 5u ? float2(0.0, 1.0) : float2(1.0, 1.0);
                float2 p = lerp(min(ends.xy, ends.zw) - w.x, max(ends.xy, ends.zw) + w.x, k);
                float2 at = (p + (float2((float)(copy % 3u), (float)(copy / 3u)) - 1.0) * _RainTile.x) * _RainTile.y;
                v2t o;
                float y = at.y * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                y = -y;
                #endif
                o.pos = float4(at.x * 2.0 - 1.0, y, 0.5, 1.0);
                o.p = p;
                o.ends = ends;
                o.w = w;
                return o;
            }
            float4 fragTrack(v2t i) : SV_Target
            {
                float2 along = i.ends.zw - i.ends.xy, d = i.p - i.ends.xy;
                d -= along * saturate(dot(d, along) / max(dot(along, along), 1e-12));
                float h = 1.0 - dot(d, d) / (i.w.x * i.w.x);
                clip(h);
                return h * i.w.y;
            }
            ENDCG
        }

        // Pass 11: wet ground, over the opaque scene. Water darkens what it soaks and makes its colour richer; earth, grass and
        // rock do no more than that: under a storm the sky is far brighter than the land, and even a trace of it mirrored there
        // looks like varnish. Only the tarmac of an airfield (the runways, as the game has them, and what is grey and level beside
        // them) holds a film that mirrors: the picture itself, blurred (the ray is followed through the depth buffer), or the
        // sky where that shows nothing; by Fresnel's law hardly at all looking down. Ground under a roof stays dry.
        // The result is the mirror image, plus what the richer colours keep, plus the scene dimmed by alpha.
        Pass
        {
            Name "WetGround"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend One SrcAlpha, Zero One
            CGPROGRAM
            #pragma vertex vertFull
            #pragma fragment fragWet
            #pragma target 4.5
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4x4 _RainViewInv, _RainView;   // clip <-> world, as the picture is drawn
            float4 _RainViewEye;                // xyz: camera (local), w: its height above the sea (m)
            float4 _RainViewSize;               // xy: size of the target (pixels), zw: one over it
            float4 _RainViewHome;               // xyz: local -> global offset, w: time (s)

            float4 vertFull(uint vid : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((vid << 1) & 2, vid & 2);
                return float4(p * 2.0 - 1.0, 0.5, 1.0);
            }
            float2 ToNdc(float2 uv)
            {
                float2 n = uv * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return n;
            }
            // xyz: the point seen at uv (local), w: its depth along the view (m); 1e6 for the sky.
            float4 Seen(float2 uv)
            {
                float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0.0, 0.0));
                #if defined(UNITY_REVERSED_Z)
                if (raw <= 0.0) return float4(0.0, 0.0, 0.0, 1e6);
                #else
                if (raw >= 1.0) return float4(0.0, 0.0, 0.0, 1e6);
                #endif
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), raw, 1.0));
                return float4(h.xyz / h.w, 1.0 / h.w);
            }
            float3 Towards(float2 uv)
            {
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), 0.5, 1.0));
                return normalize(h.xyz / h.w - _RainViewEye.xyz);
            }
            // Where a point is on screen: xy uv, z depth along the view (m, negative behind).
            float3 OnScreen(float3 p)
            {
                float4 h = mul(_RainView, float4(p, 1.0));
                float2 n = h.xy / max(h.w, 1e-4);
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return float3(n * 0.5 + 0.5, h.w);
            }
            float Dither(float2 px) { return frac(52.9829189 * frac(dot(px, float2(0.06711056, 0.00583715)))); }
            sampler2D _RainGroundScene;     // the picture at half size, with blurred levels
            sampler2D _RainSkyScene;        // the sky alone (pass 15): its light times how much of it shows, and that share
            // A blurred level of a picture, read smoothly (cubic B-spline, four reads). They are only some tens of pixels wide:
            // blended the plain way their pixels show as squares, and a bolt's reflection as a staircase. The picture is
            // 1 / 2^halved the size of the target.
            float4 SmoothLevel(sampler2D map, float2 uv, float level, float halved)
            {
                float2 size = max(floor(_RainViewSize.xy / exp2(level + halved)), 1.0);
                float2 at = uv * size - 0.5, f = frac(at), f2 = f * f, f3 = f2 * f;
                at -= f;
                float2 w0 = (1.0 - f) * (1.0 - f) * (1.0 - f) / 6.0, w1 = (4.0 - 6.0 * f2 + 3.0 * f3) / 6.0;
                float2 w3 = f3 / 6.0, w2 = 1.0 - w0 - w1 - w3;
                float2 a = w0 + w1, b = w2 + w3;
                float2 lo = (at - 0.5 + w1 / a) / size, hi = (at + 1.5 + w3 / b) / size;
                return (tex2Dlod(map, float4(lo.x, lo.y, 0.0, level)) * a.x + tex2Dlod(map, float4(hi.x, lo.y, 0.0, level)) * b.x) * a.y
                     + (tex2Dlod(map, float4(lo.x, hi.y, 0.0, level)) * a.x + tex2Dlod(map, float4(hi.x, hi.y, 0.0, level)) * b.x) * b.y;
            }
            // The sky round a point of the picture. Where something stands before it, from the sky beside that: nothing but
            // sky is ever in it, so an aircraft leaves no ghost. light: if there is none to see.
            float3 SkyAt(float2 uv, float3 light)
            {
                float4 sum = 0.0;
                uv = clamp(uv, 0.01, 0.99);
                [loop] for (int i = 2; i < 8 && sum.a < 0.995; i++) sum += (1.0 - sum.a) * SmoothLevel(_RainSkyScene, uv, i, 2.0);
                return lerp(light, sum.rgb / max(sum.a, 1e-3), smoothstep(0.02, 0.3, sum.a));
            }
            float4 _RainWet;                // x: how wet (0..1), y: the fog's density, w: strength
            float4 _RainRunFrom[8], _RainRunTo[8];      // the runways near: xyz their ends (local), w half their width (m)
            float _RainRuns;
            sampler2D _RainSkyLight;        // the sky's light near the horizon (pass 14), where the picture does not show it
            float4x4 _RainHull[6];          // local -> the box (-1..1) round each aircraft near: paint does not soak
            float4x4 _RainHullLand[6];      // how high the ground lies under it, at four by four places
            float4 _RainHullAt[6];          // xy: the first of them (local x and z), z: one over the way between two (1/m), w: 1, or 0 when it is far below
            float _RainHulls;

            // The game's clouds: how much of the light from a distance comes through them, in slices of depth over the picture.
            sampler3D _VC_CloudDepthTexture;
            float4 _VC_CloudDepthParams;
            float _VC_MaxDistance, _VC_RenderedCloudEnabled;

            float Through(float2 uv, float far)
            {
                if (_VC_RenderedCloudEnabled < 0.5) return 1.0;
                float w = pow(saturate(far / max(_VC_MaxDistance, 1.0)), _VC_CloudDepthParams.w);
                float here = tex3Dlod(_VC_CloudDepthTexture, float4(uv, w, 0.0)).r, eye = tex3Dlod(_VC_CloudDepthTexture, float4(uv, 0.0, 0.0)).r;
                return saturate(eye > 0.5 ? here : exp(-max(here, 0.0)));
            }

            sampler2D _RlMirror;            // what still water would mirror here, by the Render Lab mod's rays: light times a, a how much stands there
            float _RlMirrorOn;              // 1 when that mod has traced it for this picture

            // How level the land lies round a point, 0 to 1: the heights some way off to eight sides, as far as the picture shows them.
            // What sticks up steeply is a building, not the land.
            float Level(float3 p, float depth)
            {
                float reach = max(25.0, depth * 0.025), sum = 0.0, all = 0.0;
                for (int i = 0; i < 10; i++)
                {
                    float2 to;
                    sincos((i + 0.5) * 0.7853982, to.x, to.y);
                    float3 off = float3(to.x, 0.0, to.y) * reach * (i & 1 ? 1.0 : 0.6);
                    // A slope at the height of the eye looks level to those. The last two look at what is seen lower down, nearer to us.
                    float weight = 1.0;
                    if (i >= 8) { off = float3(0.0, i == 8 ? -0.5 : -1.0, 0.0) * reach; weight = 4.0; }
                    float3 o = OnScreen(p + off);
                    if (o.z <= 0.0 || any(o.xy < 0.0) || any(o.xy > 1.0)) continue;
                    float4 s = Seen(o.xy);
                    if (s.w > 1e5) continue;
                    float slope = abs(s.y - p.y) / max(length(s.xz - p.xz), 1.0);
                    weight *= 1.0 - (i >= 8 ? smoothstep(0.5, 2.0, s.y - p.y) : smoothstep(0.25, 0.5, slope));     // nearer to us yet higher: something in the way
                    sum += weight * (1.0 - smoothstep(0.015, 0.06, slope));
                    all += weight;
                }
                return all > 0.0 ? smoothstep(0.55, 0.95, sum / all) : 0.0;
            }

            // x: on a runway, y: on or beside one, where taxiways and aprons lie.
            float2 Airfield(float3 p)
            {
                float2 on = 0.0;
                for (int i = 0; i < (int)_RainRuns; i++)
                {
                    float3 a = _RainRunFrom[i].xyz, ab = _RainRunTo[i].xyz - a;
                    float len = max(length(ab.xz), 1.0);
                    float2 dir = ab.xz / len, q = p.xz - a.xz;
                    float t = dot(q, dir), side = abs(dir.x * q.y - dir.y * q.x), over = max(-t, t - len);
                    float up = abs(p.y - (a.y + ab.y * saturate(t / len)));
                    float past = max(over, side - _RainRunFrom[i].w);
                    on = max(on, float2((1.0 - smoothstep(-1.0, 1.0, past)) * (1.0 - smoothstep(1.5, 3.0, up)),
                                        (1.0 - smoothstep(250.0, 450.0, past)) * (1.0 - smoothstep(6.0, 12.0, up))));
                }
                return on;
            }

            float4 fragWet(float4 pos : SV_POSITION) : SV_Target
            {
                float4 none = float4(0.0, 0.0, 0.0, 1.0);
                float2 uv = pos.xy * _RainViewSize.zw;
                float4 at = Seen(uv);
                if (at.w > 5000.0) return none;
                float3 p = at.xyz, g = p + _RainViewHome.xyz;
                if (g.y < 0.6) return none;                                             // the sea

                // The ground's slope, from the neighbours on whichever side is nearer (the other may be past an edge).
                float2 e = _RainViewSize.zw;
                float4 l = Seen(uv - float2(e.x, 0.0)), r = Seen(uv + float2(e.x, 0.0)), b = Seen(uv - float2(0.0, e.y)), a = Seen(uv + float2(0.0, e.y));
                float3 dx = abs(l.w - at.w) < abs(r.w - at.w) ? p - l.xyz : r.xyz - p;
                float3 dy = abs(b.w - at.w) < abs(a.w - at.w) ? p - b.xyz : a.xyz - p;
                float3 n = normalize(cross(dy, dx));
                float3 V = normalize(_RainViewEye.xyz - p);
                if (dot(n, V) < 0.0) n = -n;
                float soaks = 1.0;
                for (int k = 0; k < (int)_RainHulls; k++)
                {
                    float3 q = abs(mul(_RainHull[k], float4(p, 1.0)).xyz);
                    if (max(q.x, max(q.y, q.z)) >= 1.0) continue;
                    if (_RainHullAt[k].w < 0.5) return none;
                    // The box reaches into the ground when the aircraft is low or leans: the ground in it is as wet as the rest.
                    float2 c = clamp((p.xz - _RainHullAt[k].xy) * _RainHullAt[k].z, 0.0, 2.999), f = frac(c);
                    int x = (int)c.x, z = (int)c.y;
                    float4 near_ = _RainHullLand[k][z], next_ = _RainHullLand[k][z + 1];
                    float land = lerp(lerp(near_[x], near_[x + 1], f.x), lerp(next_[x], next_[x + 1], f.x), f.y);
                    soaks = min(soaks, 1.0 - smoothstep(0.15, 0.4, p.y - land));
                }
                if (soaks <= 0.003) return none;
                float wet = _RainWet.x * soaks * RainReaches(p + float3(0.0, 0.3, 0.0));
                if (wet <= 0.003) return none;
                // It soaks and dries unevenly: some places are first, others last. Once soaked through all are alike.
                float uneven = lerp(0.5, Noise(g.xz / 11.0), 1.0 - smoothstep(300.0, 900.0, at.w)) * 0.4 + Noise(g.xz / 47.0) * 0.6;
                wet = saturate(wet * 1.7 - uneven * 0.7) * (1.0 - smoothstep(1500.0, 5000.0, at.w));
                float through = Through(uv, distance(p, _RainViewEye.xyz));      // the picture already has the clouds before it
                if (through < 0.003) return none;
                float clear = exp(-at.w * _RainWet.y);      // how much of what is seen there is the ground, and not haze

                float3 here = tex2Dlod(_RainGroundScene, float4(uv, 0.0, 0.0)).rgb;
                float top = max(here.r, max(here.g, here.b)), low = min(here.r, min(here.g, here.b));

                // Tarmac. Beside a runway it is told from the grass by being grey (on the blurred picture too, so a painted line is still
                // paved) and level.
                float2 field = Airfield(p);
                float paved = field.x;
                field.y *= 1.0 - smoothstep(900.0, 1600.0, at.w);                       // farther off the haze makes grass grey
                if (field.y > paved)
                {
                    float3 around = SmoothLevel(_RainGroundScene, uv, 3.0, 1.0).rgb;
                    around = lerp(around, here, smoothstep(0.0, 0.02, SmoothLevel(_RainSkyScene, uv, 3.0, 2.0).a));      // no sky in it, nor a bolt
                    float top2 = max(around.r, max(around.g, around.b)), low2 = min(around.r, min(around.g, around.b));
                    float tinted = min((top - low) / max(top, 1e-4), (top2 - low2) / max(top2, 1e-4)) / max(clear * clear, 0.2);
                    float grey = field.y * (1.0 - smoothstep(0.14, 0.3, tinted));
                    if (grey > 0.01) paved = max(paved, grey * Level(p, at.w));
                }
                paved *= smoothstep(0.8, 0.95, n.y);

                // A film with rougher and drier patches, not a varnish.
                float film = lerp(0.6, 1.0, lerp(0.5, smoothstep(0.25, 0.75, Noise(g.xz / 6.0) * 0.4 + Noise(g.xz / 23.0 + 9.0) * 0.6), 1.0 - smoothstep(150.0, 700.0, at.w)));
                float fresnel = 0.02 + 0.98 * pow(1.0 - saturate(V.y), 5.0);
                fresnel /= 1.0 + fresnel;                                               // rough ground never becomes a full mirror
                float mirror = fresnel * 0.36 * film * paved * wet * _RainWet.w * through;

                float3 image = tex2Dlod(_RainSkyLight, float4(0.5, 0.5, 0.0, 0.0)).rgb;
                if (mirror > 0.002)
                {
                    float3 R = float3(-V.x, V.y, -V.z);                                 // off the level
                    R.y = max(R.y, 0.01);
                    R = normalize(R);
                    const float blur = 4.2;

                    // The sky, where the picture shows the part it would mirror.
                    float3 far = OnScreen(_RainViewEye.xyz + R * 20000.0);
                    float2 edge = smoothstep(0.0, 0.25, far.xy) * smoothstep(0.0, 0.25, 1.0 - far.xy);
                    float shows = far.z > 0.0 ? edge.x * edge.y : 0.0;
                    if (shows > 0.0) image = lerp(image, SkyAt(far.xy, image), shows);

                    // Things standing on the ground: follow the ray until it passes behind what the picture shows.
                    float4 ray = 0.0;
                    if (_RlMirrorOn > 0.5)
                        ray = tex2Dlod(_RlMirror, float4(uv, 0.0, blur)) * 0.45;
                    float t = 0.15 + at.w * 0.01, last = 0.0, stride = t * (0.6 + 0.8 * Dither(pos.xy));
                    float hit = 0.0, hi = 0.0;
                    [loop] for (int s = 0; s < 22 && ray.a < 0.98; s++)
                    {
                        last = t;
                        t += stride;
                        stride *= 1.32;
                        float3 o = OnScreen(p + R * t);
                        if (o.z <= 0.0 || any(o.xy < 0.0) || any(o.xy > 1.0)) break;
                        if (o.z <= Seen(o.xy).w) continue;
                        // Behind something: look where it went behind. If it did not meet it there, it only passed behind
                        // a thing much nearer to us (an aircraft in flight), which does not stand in the way: go on.
                        float lo = last;
                        hi = t;
                        for (int j = 0; j < 6; j++)
                        {
                            float mid = (lo + hi) * 0.5;
                            float3 q = OnScreen(p + R * mid);
                            if (q.z > Seen(q.xy).w) hi = mid; else lo = mid;
                        }
                        float3 met = OnScreen(p + R * hi);
                        if (met.z - Seen(met.xy).w < 0.4 + (hi - lo) * 2.0 + met.z * 0.004) { hit = 1.0; break; }
                    }
                    hit *= 1.0 - smoothstep(600.0, 1500.0, at.w);                       // far off the depth is too coarse to tell
                    if (hit > 0.0)
                    {
                        float2 u = OnScreen(p + R * hi).xy;
                        float2 fade = smoothstep(0.0, 0.12, u) * smoothstep(0.0, 0.12, 1.0 - u);
                        float soft = blur + min(log2(1.0 + hi) * 0.5, 1.8), whole = floor(soft);
                        float3 thing = lerp(SmoothLevel(_RainGroundScene, u, whole, 1.0).rgb, SmoothLevel(_RainGroundScene, u, whole + 1.0, 1.0).rgb, soft - whole);
                        image = lerp(image, thing, hit * fade.x * fade.y * 0.55 / (1.0 + hi * 0.06));
                    }
                    image = image * (1.0 - saturate(ray.a)) + ray.rgb;
                }
                image = min(image, 40.0);
                // Water in the pores lets light in and little of it out again: bare earth goes darkest, leaves hardly change. What colour
                // there is gets stronger, as light passes it more often. Walls get less rain. Not through fog, which is no wetter.
                float leaves = smoothstep(0.0, 0.12, (here.g - max(here.r, here.b)) / max(top, 1e-4));
                float how = wet * _RainWet.w * through * clear * lerp(0.45, 1.0, smoothstep(0.2, 0.6, n.y));
                float3 keep = lerp(lerp(0.68, 0.8, leaves), 0.62, paved) * pow(max(here / max(top, 1e-4), 0.05), 0.35 * smoothstep(0.12, 0.35, (top - low) / max(top, 1e-4)));
                keep = lerp(1.0, keep, how);
                float least = min(keep.r, min(keep.g, keep.b));
                return float4(image * mirror + min(here, 40.0) * (keep - least) * (1.0 - mirror), least * (1.0 - mirror));
            }
            ENDCG
        }

        // Pass 12: rain shafts, at half size, after photographs and a path-traced reference (Reference/rain_curtains.py). Rain falls
        // wherever the map says, right across the storm's base, but in patches: cores a kilometre or two wide with thin veils between,
        // streaked, and trailing behind as it falls. It scatters light and takes none, so it shows the sky all round it: lighter than
        // the cloud it falls from, near 0.4 of the open horizon where nothing shows through and brighter where it is thin.
        // rgb: its light, a: what shows through.
        Pass
        {
            Name "Shafts"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma vertex vertFull
            #pragma fragment fragShafts
            #pragma target 4.5
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4x4 _RainViewInv, _RainView;   // clip <-> world, as the picture is drawn
            float4 _RainViewEye;                // xyz: camera (local), w: its height above the sea (m)
            float4 _RainViewSize;               // xy: size of the target (pixels), zw: one over it
            float4 _RainViewHome;               // xyz: local -> global offset, w: time (s)

            float4 vertFull(uint vid : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((vid << 1) & 2, vid & 2);
                return float4(p * 2.0 - 1.0, 0.5, 1.0);
            }
            float2 ToNdc(float2 uv)
            {
                float2 n = uv * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return n;
            }
            // xyz: the point seen at uv (local), w: its depth along the view (m); 1e6 for the sky.
            float4 Seen(float2 uv)
            {
                float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0.0, 0.0));
                #if defined(UNITY_REVERSED_Z)
                if (raw <= 0.0) return float4(0.0, 0.0, 0.0, 1e6);
                #else
                if (raw >= 1.0) return float4(0.0, 0.0, 0.0, 1e6);
                #endif
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), raw, 1.0));
                return float4(h.xyz / h.w, 1.0 / h.w);
            }
            float3 Towards(float2 uv)
            {
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), 0.5, 1.0));
                return normalize(h.xyz / h.w - _RainViewEye.xyz);
            }
            // Where a point is on screen: xy uv, z depth along the view (m, negative behind).
            float3 OnScreen(float3 p)
            {
                float4 h = mul(_RainView, float4(p, 1.0));
                float2 n = h.xy / max(h.w, 1e-4);
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return float3(n * 0.5 + 0.5, h.w);
            }
            float Dither(float2 px) { return frac(52.9829189 * frac(dot(px, float2(0.06711056, 0.00583715)))); }
            sampler2D _RainCloudMap;
            float4 _RainCloudAt;            // xy: the map's middle (local), z: one over its size (m), w: the cloud base's height above the sea (m)
            float4 _RainShaft;              // x: strength, yz: how the rain leans (m across per m down), w: nearest (m)
            float4 _MainLightPosition;      // URP's: towards the sun (or the moon)
            float4 _RainShaftDrift;         // xy: how far the wind has carried the clouds (m)
            sampler2D _RainSkyLight;
            sampler2D _RainSkyScene;        // the sky alone (pass 15): its light times how much of it shows, and that share
            // The sky round a point of the picture. Where something stands before it, from the sky beside that: nothing but
            // sky is ever in it, so an aircraft leaves no ghost. light: if there is none to see.
            float3 SkyAt(float2 uv, float3 light)
            {
                float4 sum = 0.0;
                uv = clamp(uv, 0.01, 0.99);
                for (int i = 2; i < 8; i++) sum += (1.0 - sum.a) * tex2Dlod(_RainSkyScene, float4(uv, 0.0, i));
                return lerp(light, sum.rgb / max(sum.a, 1e-3), smoothstep(0.02, 0.3, sum.a));
            }
            float4 _RainShaftColor;         // xyz: their light as a share of the sky's, w: the distance they fade into the haze over (m)

            sampler3D _VC_CloudDepthTexture;
            float4 _VC_CloudDepthParams;
            float _VC_MaxDistance, _VC_RenderedCloudEnabled;
            // How much of what is this far off shows through the clouds, as for the bolts (pass 20).
            float Through(float2 uv, float far)
            {
                if (_VC_RenderedCloudEnabled < 0.5) return 1.0;
                float w = pow(saturate(far / max(_VC_MaxDistance, 1.0)), _VC_CloudDepthParams.w);
                float here = tex3Dlod(_VC_CloudDepthTexture, float4(uv, w, 0.0)).r, eye = tex3Dlod(_VC_CloudDepthTexture, float4(uv, 0.0, 0.0)).r;
                return saturate(eye > 0.5 ? here : exp(-max(here, 0.0)));
            }

            // Noise without a grain: two grids at odd angles to each other. On one alone, a view along its lines adds whole rows of
            // cells up into flat bands with hard sides.
            float Soft(float2 p, float turn)
            {
                float2 a = float2(cos(turn), sin(turn)), b = float2(cos(turn + 0.93), sin(turn + 0.93));
                float n = Noise(float2(dot(p, a), dot(p, float2(-a.y, a.x)))) + Noise(float2(dot(p, b), dot(p, float2(-b.y, b.x))) * 1.17 + 43.7);
                return 0.5 + (n - 1.0) * 0.68;
            }

            float4 fragShafts(float4 pos : SV_POSITION) : SV_Target
            {
                const float REACH = 34000.0;
                float2 uv = pos.xy * _RainViewSize.zw;
                float4 at = Seen(uv);
                float3 dir = Towards(uv);
                float far = at.w > 9e5 ? REACH : min(distance(at.xyz, _RainViewEye.xyz), REACH), near = 0.0;
                float h0 = _RainViewEye.w, base = _RainCloudAt.w, top = base + 80.0;      // a little way up into the uneven cloud
                float4 none = float4(0.0, 0.0, 0.0, 1.0);
                if (abs(dir.y) > 1e-5)
                {
                    float a = -h0 / dir.y, b = (top - h0) / dir.y;
                    near = max(near, min(a, b));
                    far = min(far, max(a, b));
                }
                else if (h0 > top) return none;
                if (far <= near) return none;

                float2 home = _RainViewHome.xz - _RainShaftDrift.xy, eye = _RainViewEye.xz;
                bool own = _RainShaftDrift.z > 0.5;          // the map is of the rain itself; else of cloud, which covers the whole sky: then more of it stays dry
                float dry = own ? 0.43 : 0.66;
                // Rain close by is drawn drop by drop to who stands in it; from the dry, a curtain is there right up to it.
                float here = tex2Dlod(_RainCloudMap, float4((eye - _RainCloudAt.xy) * _RainCloudAt.z + 0.5, 0.0, 0.0)).r;
                float gap = lerp(150.0, _RainShaft.w, saturate(here * 3.0));

                float left = 1.0, deep = 0.0, mid = 0.0, seen = 0.0, t = 60.0;
                // Shells round the eye, the same for every pixel, so that nothing crawls over the picture.
                [loop] for (int k = 0; k < 100; k++)
                {
                    float ds = 120.0 + t * 0.018, from = t - ds * 0.5;
                    if (from >= far || left < 0.015) break;
                    float run = min(far, t + ds * 0.5) - max(near, from);
                    if (run > 0.0)
                    {
                        float h = clamp(h0 + dir.y * t, 0.0, top), fall = 1.0 - saturate(h / base);
                        // Drops fall behind the cloud more and more: the streaks curve. Half way down they are under it.
                        float2 p = eye + dir.xz * t - _RainShaft.yz * base * (fall * fall - 0.5);
                        float map = tex2Dlod(_RainCloudMap, float4((p - _RainCloudAt.xy) * _RainCloudAt.z + 0.5, 0.0, 0.0)).r;
                        float wet = own ? map : smoothstep(0.3, 0.8, map);
                        if (wet > 0.01)
                        {
                            float2 q = p + home;
                            // It wavers on the way down, so that no streak is a ruled line.
                            q += 420.0 * (float2(Noise(q / 1300.0 + h / 1100.0), Noise(q / 1300.0 - h / 1100.0 + 31.0)) - 0.5);
                            float big = Soft(q / 2400.0, 0.41), some = Soft(q / 900.0 + h / 4000.0, 1.27), fine = Soft(q / 420.0 - h / 2500.0, 2.33);
                            // Streaks finer than the steps would come out as single hard ones that flicker by as one flies: far off they blend.
                            fine = lerp(fine, 0.5, smoothstep(0.35, 1.0, ds / 420.0));
                            some = lerp(some, 0.5, smoothstep(0.35, 1.0, ds / 900.0) * 0.8);
                            float core = pow(max(0.9 * big + 0.42 * some - dry, 0.0), 1.6);
                            float rate = 60.0 * wet * wet * core * exp((fine - 0.5) * 1.3);      // mm/h
                            // Marshall-Palmer's drops; half of what they scatter goes on within a degree, and does not count.
                            float sigma = 2.9e-4 * pow(max(rate, 1e-5), 0.63) * _RainShaft.x;
                            sigma *= (1.0 - smoothstep(base - 150.0, top, h)) * smoothstep(gap, gap * 3.0, t) * (1.0 - smoothstep(REACH * 0.7, REACH * 0.97, t));
                            float haze = exp(-t / _RainShaftColor.w), lets = exp(-sigma * run), a = left * (1.0 - lets);
                            deep += a * haze * smoothstep(0.1, 0.9, wet) * saturate(rate / 4.0);
                            mid += a * t;
                            seen += a * haze;
                            left *= lets;
                        }
                    }
                    t += ds * 0.5; t += (120.0 + t * 0.018) * 0.5;
                }
                if (seen < 1e-3) return none;
                mid /= max(1.0 - left, 1e-4);
                if (h0 > base) seen *= Through(uv, mid);       // clouds between it and an eye above them
                float3 light = tex2Dlod(_RainSkyLight, float4(0.5, 0.5, 0.0, 0.0)).rgb;
                // Towards the sun the horizon glows and the rain with it, as drops scatter mostly onwards.
                float2 sunward = _MainLightPosition.xz / max(length(_MainLightPosition.xyz), 1e-3), ahead = dir.xz / max(length(dir.xz), 1e-3);
                light *= 1.0 + 0.24 * smoothstep(0.0, 0.8, dot(sunward, ahead));
                float3 tone = light * lerp(float3(0.86, 0.80, 0.75), float3(0.37, 0.34, 0.31), saturate(deep / seen));
                // Never darker than the cloud right above it, or its top would show and make a tower of it.
                float3 above = OnScreen(_RainViewEye.xyz + normalize(float3(dir.x, 1e-4, dir.z)) * max(mid, 500.0) + float3(0.0, top * 1.3 - h0, 0.0));
                if (above.z > 0.0) tone = max(tone, 0.97 * min(SkyAt(clamp(above.xy, 0.02, 0.98), light), light * 0.36));
                return float4(tone * _RainShaftColor.rgb * seen, 1.0 - seen);
            }
            ENDCG
        }

        // Pass 13: the shafts onto the picture, each pixel from those of the half-size ones at its own distance.
        Pass
        {
            Name "ShaftsOn"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend One SrcAlpha, Zero One
            CGPROGRAM
            #pragma vertex vertFull
            #pragma fragment fragOn
            #pragma target 4.5
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4x4 _RainViewInv, _RainView;   // clip <-> world, as the picture is drawn
            float4 _RainViewEye;                // xyz: camera (local), w: its height above the sea (m)
            float4 _RainViewSize;               // xy: size of the target (pixels), zw: one over it
            float4 _RainViewHome;               // xyz: local -> global offset, w: time (s)

            float4 vertFull(uint vid : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((vid << 1) & 2, vid & 2);
                return float4(p * 2.0 - 1.0, 0.5, 1.0);
            }
            float2 ToNdc(float2 uv)
            {
                float2 n = uv * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return n;
            }
            // xyz: the point seen at uv (local), w: its depth along the view (m); 1e6 for the sky.
            float4 Seen(float2 uv)
            {
                float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0.0, 0.0));
                #if defined(UNITY_REVERSED_Z)
                if (raw <= 0.0) return float4(0.0, 0.0, 0.0, 1e6);
                #else
                if (raw >= 1.0) return float4(0.0, 0.0, 0.0, 1e6);
                #endif
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), raw, 1.0));
                return float4(h.xyz / h.w, 1.0 / h.w);
            }
            float3 Towards(float2 uv)
            {
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), 0.5, 1.0));
                return normalize(h.xyz / h.w - _RainViewEye.xyz);
            }
            // Where a point is on screen: xy uv, z depth along the view (m, negative behind).
            float3 OnScreen(float3 p)
            {
                float4 h = mul(_RainView, float4(p, 1.0));
                float2 n = h.xy / max(h.w, 1e-4);
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return float3(n * 0.5 + 0.5, h.w);
            }
            float Dither(float2 px) { return frac(52.9829189 * frac(dot(px, float2(0.06711056, 0.00583715)))); }
            sampler2D _RainShaftMap;
            float4 fragOn(float4 pos : SV_POSITION) : SV_Target
            {
                float2 uv = pos.xy * _RainViewSize.zw, e = _RainViewSize.zw * 2.0;
                float mine = min(Seen(uv).w, 42000.0), total = 0.0;
                float4 sum = 0.0;
                for (int k = 0; k < 4; k++)
                {
                    float2 u = uv + (float2(k & 1, k >> 1) * 2.0 - 1.0) * e;
                    float w = 1.0 / (0.02 + abs(min(Seen(u).w, 42000.0) - mine) / (mine + 1.0));
                    sum += tex2Dlod(_RainShaftMap, float4(u, 0.0, 0.0)) * w;
                    total += w;
                }
                return sum / total;
            }
            ENDCG
        }

        // Pass 14: the sky's light near the horizon, as the picture has it, into a single pixel kept from frame to frame.
        Pass
        {
            Name "SkyLight"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vertFull
            #pragma fragment fragSky
            #pragma target 4.5
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4x4 _RainViewInv, _RainView;   // clip <-> world, as the picture is drawn
            float4 _RainViewEye;                // xyz: camera (local), w: its height above the sea (m)
            float4 _RainViewSize;               // xy: size of the target (pixels), zw: one over it
            float4 _RainViewHome;               // xyz: local -> global offset, w: time (s)

            float4 vertFull(uint vid : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((vid << 1) & 2, vid & 2);
                return float4(p * 2.0 - 1.0, 0.5, 1.0);
            }
            float2 ToNdc(float2 uv)
            {
                float2 n = uv * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return n;
            }
            // xyz: the point seen at uv (local), w: its depth along the view (m); 1e6 for the sky.
            float4 Seen(float2 uv)
            {
                float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0.0, 0.0));
                #if defined(UNITY_REVERSED_Z)
                if (raw <= 0.0) return float4(0.0, 0.0, 0.0, 1e6);
                #else
                if (raw >= 1.0) return float4(0.0, 0.0, 0.0, 1e6);
                #endif
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), raw, 1.0));
                return float4(h.xyz / h.w, 1.0 / h.w);
            }
            float3 Towards(float2 uv)
            {
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), 0.5, 1.0));
                return normalize(h.xyz / h.w - _RainViewEye.xyz);
            }
            // Where a point is on screen: xy uv, z depth along the view (m, negative behind).
            float3 OnScreen(float3 p)
            {
                float4 h = mul(_RainView, float4(p, 1.0));
                float2 n = h.xy / max(h.w, 1e-4);
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return float3(n * 0.5 + 0.5, h.w);
            }
            float Dither(float2 px) { return frac(52.9829189 * frac(dot(px, float2(0.06711056, 0.00583715)))); }
            sampler2D _RainSkyScene;
            float _RainSkyRate;
            float4 fragSky(float4 pos : SV_POSITION) : SV_Target
            {
                float3 sum = 0.0;
                float n = 0.0;
                for (int k = 0; k < 160; k++)
                {
                    float2 uv = (float2(k % 16, k / 16) + 0.5) / float2(16.0, 10.0);
                    float up = Towards(uv).y;
                    if (up < 0.01 || up > 0.5) continue;
                    float4 sky = tex2Dlod(_RainSkyScene, float4(uv, 0.0, 3.0));
                    if (sky.a < 0.5) continue;
                    sum += sky.rgb / sky.a;
                    n += 1.0;
                }
                return n < 3.0 ? 0.0 : float4(sum / n, _RainSkyRate);
            }
            ENDCG
        }

        // Pass 15: the sky alone, at a quarter size; black and clear wherever anything stands before it, and next to that.
        Pass
        {
            Name "SkyAlone"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma vertex vertFull
            #pragma fragment fragAlone
            #pragma target 4.5
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4x4 _RainViewInv, _RainView;   // clip <-> world, as the picture is drawn
            float4 _RainViewEye;                // xyz: camera (local), w: its height above the sea (m)
            float4 _RainViewSize;               // xy: size of the target (pixels), zw: one over it
            float4 _RainViewHome;               // xyz: local -> global offset, w: time (s)

            float4 vertFull(uint vid : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((vid << 1) & 2, vid & 2);
                return float4(p * 2.0 - 1.0, 0.5, 1.0);
            }
            float2 ToNdc(float2 uv)
            {
                float2 n = uv * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return n;
            }
            // xyz: the point seen at uv (local), w: its depth along the view (m); 1e6 for the sky.
            float4 Seen(float2 uv)
            {
                float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0.0, 0.0));
                #if defined(UNITY_REVERSED_Z)
                if (raw <= 0.0) return float4(0.0, 0.0, 0.0, 1e6);
                #else
                if (raw >= 1.0) return float4(0.0, 0.0, 0.0, 1e6);
                #endif
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), raw, 1.0));
                return float4(h.xyz / h.w, 1.0 / h.w);
            }
            float3 Towards(float2 uv)
            {
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), 0.5, 1.0));
                return normalize(h.xyz / h.w - _RainViewEye.xyz);
            }
            // Where a point is on screen: xy uv, z depth along the view (m, negative behind).
            float3 OnScreen(float3 p)
            {
                float4 h = mul(_RainView, float4(p, 1.0));
                float2 n = h.xy / max(h.w, 1e-4);
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return float3(n * 0.5 + 0.5, h.w);
            }
            float Dither(float2 px) { return frac(52.9829189 * frac(dot(px, float2(0.06711056, 0.00583715)))); }
            sampler2D _RainGroundScene;
            float4 fragAlone(float4 pos : SV_POSITION) : SV_Target
            {
                float2 uv = pos.xy * _RainViewSize.zw;
                for (int k = 0; k < 9; k++)
                    if (Seen(uv + (float2(k % 3, k / 3) - 1.0) * _RainViewSize.zw).w < 9e5) return 0.0;
                return float4(min(tex2Dlod(_RainGroundScene, float4(uv, 0.0, 0.0)).rgb, 40.0), 1.0);
            }
            ENDCG
        }

        // Pass 16: spray off wet ground (Spray): puffs of mist and fans of drops, lit by the sky and the lamps.
        Pass
        {
            Name "Spray"
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha, Zero One
            CGPROGRAM
            #pragma vertex vertSpray
            #pragma fragment fragSpray
            #pragma target 4.5
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4x4 _RainViewInv, _RainView;   // clip <-> world, as the picture is drawn
            float4 _RainViewEye;                // xyz: camera (local), w: its height above the sea (m)
            float4 _RainViewSize;               // xy: size of the target (pixels), zw: one over it
            float4 _RainViewHome;               // xyz: local -> global offset, w: time (s)

            float4 vertFull(uint vid : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((vid << 1) & 2, vid & 2);
                return float4(p * 2.0 - 1.0, 0.5, 1.0);
            }
            float2 ToNdc(float2 uv)
            {
                float2 n = uv * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return n;
            }
            // xyz: the point seen at uv (local), w: its depth along the view (m); 1e6 for the sky.
            float4 Seen(float2 uv)
            {
                float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0.0, 0.0));
                #if defined(UNITY_REVERSED_Z)
                if (raw <= 0.0) return float4(0.0, 0.0, 0.0, 1e6);
                #else
                if (raw >= 1.0) return float4(0.0, 0.0, 0.0, 1e6);
                #endif
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), raw, 1.0));
                return float4(h.xyz / h.w, 1.0 / h.w);
            }
            float3 Towards(float2 uv)
            {
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), 0.5, 1.0));
                return normalize(h.xyz / h.w - _RainViewEye.xyz);
            }
            // Where a point is on screen: xy uv, z depth along the view (m, negative behind).
            float3 OnScreen(float3 p)
            {
                float4 h = mul(_RainView, float4(p, 1.0));
                float2 n = h.xy / max(h.w, 1e-4);
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return float3(n * 0.5 + 0.5, h.w);
            }
            float Dither(float2 px) { return frac(52.9829189 * frac(dot(px, float2(0.06711056, 0.00583715)))); }
            StructuredBuffer<float4> _RainSprayBuf;     // three a puff: place, size; motion, how much of it is drops; opacity, seed, age (0..1)
            float4 _RainColor;
            struct v2m { float4 pos : SV_POSITION; float4 q : TEXCOORD0; float4 info : TEXCOORD1; float3 lit : TEXCOORD2; };

            v2m vertSpray(uint vid : SV_VertexID)
            {
                uint id = vid / 6u, corner = vid - id * 6u;
                float4 a = _RainSprayBuf[id * 3u], b = _RainSprayBuf[id * 3u + 1u], c = _RainSprayBuf[id * 3u + 2u];
                float2 k = corner == 0u || corner == 3u ? float2(-1.0, -1.0) : corner == 1u ? float2(1.0, -1.0)
                    : corner == 5u ? float2(-1.0, 1.0) : float2(1.0, 1.0);
                float3 toEye = _RainViewEye.xyz - a.xyz;
                float far = max(length(toEye), 0.01);
                toEye /= far;
                // Turned to face us; drawn out the way it flies, drops more than mist.
                float speed = length(b.xyz);
                float3 way = b.xyz - toEye * dot(b.xyz, toEye);
                float seen = length(way);
                way = seen > 0.3 ? way / seen : normalize(cross(toEye, float3(0.3, 0.1, 1.0)));
                float3 across = cross(way, toEye);
                float stretch = 1.0 + seen * lerp(0.012, 0.05, b.w);
                v2m o;
                o.pos = mul(UNITY_MATRIX_VP, float4(a.xyz + (way * (k.y * stretch) + across * k.x) * a.w, 1.0));
                o.q = float4(k, stretch, a.w);
                o.info = float4(c.x * smoothstep(1.0, 4.0, far), c.y, c.z, b.w);       // none in the lens
                o.lit = Lamplight(a.xyz) * 0.4;
                return o;
            }

            float4 fragSpray(v2m i) : SV_Target
            {
                float2 k = i.q.xy;
                float body = saturate(1.0 - dot(k, k));
                if (body <= 0.0) discard;
                float2 p = float2(k.x, k.y * i.q.z) + i.info.y * 7.3;
                float puff = Noise(p * 1.7 + i.info.z) * 0.6 + Noise(p * 4.1 - i.info.z * 2.0) * 0.4;
                float mist = body * body * smoothstep(0.25, 0.75, puff + body * 0.25);
                float beads = Noise(float2(k.x * 13.0, k.y * 3.0 * i.q.z) + i.info.y * 11.0);
                float drops = body * (0.25 * mist + smoothstep(0.58, 0.85, beads + puff * 0.15));
                float a = lerp(mist, drops, i.info.w) * i.info.x;
                // Soft where it meets the ground or an aircraft.
                a *= saturate((Seen(i.pos.xy * _RainViewSize.zw).w - i.pos.w) / (0.15 + i.q.w * 0.35));
                return float4(_RainColor.rgb * 0.92 + i.lit, saturate(a));
            }
            ENDCG
        }

        // Pass 17: the glow round lamps in wet air, at half size; pass 13 puts it on the picture.
        Pass
        {
            Name "Glow"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma vertex vertFull
            #pragma fragment fragGlow
            #pragma target 4.5
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4x4 _RainViewInv, _RainView;   // clip <-> world, as the picture is drawn
            float4 _RainViewEye;                // xyz: camera (local), w: its height above the sea (m)
            float4 _RainViewSize;               // xy: size of the target (pixels), zw: one over it
            float4 _RainViewHome;               // xyz: local -> global offset, w: time (s)

            float4 vertFull(uint vid : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((vid << 1) & 2, vid & 2);
                return float4(p * 2.0 - 1.0, 0.5, 1.0);
            }
            float2 ToNdc(float2 uv)
            {
                float2 n = uv * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return n;
            }
            // xyz: the point seen at uv (local), w: its depth along the view (m); 1e6 for the sky.
            float4 Seen(float2 uv)
            {
                float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0.0, 0.0));
                #if defined(UNITY_REVERSED_Z)
                if (raw <= 0.0) return float4(0.0, 0.0, 0.0, 1e6);
                #else
                if (raw >= 1.0) return float4(0.0, 0.0, 0.0, 1e6);
                #endif
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), raw, 1.0));
                return float4(h.xyz / h.w, 1.0 / h.w);
            }
            float3 Towards(float2 uv)
            {
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), 0.5, 1.0));
                return normalize(h.xyz / h.w - _RainViewEye.xyz);
            }
            // Where a point is on screen: xy uv, z depth along the view (m, negative behind).
            float3 OnScreen(float3 p)
            {
                float4 h = mul(_RainView, float4(p, 1.0));
                float2 n = h.xy / max(h.w, 1e-4);
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return float3(n * 0.5 + 0.5, h.w);
            }
            float Dither(float2 px) { return frac(52.9829189 * frac(dot(px, float2(0.06711056, 0.00583715)))); }
            float _RainHaze;            // how much of a lamp's light a metre of wet air scatters

            // Each lamp's light scattered towards us along the line of sight, as far as what stands there: evenly spaced in
            // angle as seen from the lamp, so that the falling off with distance squared is exact. No shadows.
            float4 fragGlow(float4 pos : SV_POSITION) : SV_Target
            {
                float2 uv = pos.xy * _RainViewSize.zw;
                float3 eye = _RainViewEye.xyz, dir = Towards(uv);
                float4 at = Seen(uv);
                float end = at.w > 9e5 ? 20000.0 : distance(at.xyz, eye), j = Dither(pos.xy);
                float3 sum = 0.0;
                for (int i = 0; i < (int)_RainLamps; i++)
                {
                    if (_RainLampOwn[i] > 0.5) continue;
                    float3 to = _RainLampAt[i].xyz - eye;
                    float mid = dot(to, dir), h2 = max(dot(to, to) - mid * mid, 0.04), R = _RainLampAt[i].w;
                    if (h2 >= R * R) continue;
                    float h = sqrt(h2), half_ = sqrt(R * R - h2), a = max(0.0, mid - half_), b = min(end, mid + half_);
                    if (b <= a) continue;
                    float A = atan((a - mid) / h), B = atan((b - mid) / h);
                    float3 part = 0.0;
                    [loop] for (int s = 0; s < 10; s++)
                    {
                        float t = mid + h * tan(lerp(A, B, (s + j) / 10.0));
                        float3 p = eye + dir * t, d = p - _RainLampAt[i].xyz;
                        float d2 = max(dot(d, d), 1e-3);
                        float3 from = d / sqrt(d2);
                        float turn = -dot(from, dir), fwd = 0.75 / pow(1.25 - turn, 1.5);       // water throws light mostly onward (Henyey-Greenstein, g 0.5)
                        part += Beam(i, p, d2, from) * fwd * lerp(0.2, 1.0, RainReaches(p));
                    }
                    sum += min(part * ((B - A) / h / 10.0) * 0.25 * _RainHaze, 3.0);
                }
                return float4(sum, 1.0);
            }
            ENDCG
        }

        // Pass 18: wet aircraft. The skin's own meshes again, over the lit aircraft: beads and pools of water after a
        // simulation (Reference/wet_skin.py: nearly flat, 35 degrees and upright paint), and drops running down the sides.
        // Water dims the paint under it and mirrors the sky by Fresnel's law. Too far off to see the beads, they become a
        // broken sheen as rough as they are. Only skin open to the sky, by the aircraft's own shape seen from above.
        Pass
        {
            Name "Skin"
            ZWrite Off
            ZTest LEqual
            Offset -1, -1
            Cull Back
            Blend One SrcAlpha, Zero One
            CGPROGRAM
            #pragma vertex vertSkin
            #pragma fragment fragSkin
            #pragma target 4.5
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            Texture2DArray _RainSkinMap;        // the water's slope (xy, -2..2), its square (z, 0..4), when it shows (w)
            SamplerState sampler_RainSkinMap;
            float4x4 _RainBody;                 // world -> body
            float4x4 _RainViewInv, _RainView;
            float4 _RainViewEye, _RainViewSize, _RainViewHome;
            sampler2D _RainSkinTop;             // the body seen from above: where on it (body space) each pixel is, w: 1 on it
            float4 _RainSkinLens;               // xy: its middle (body x, z), z: one over its width, w: 1 once it is there
            float4 _RainSkin;                   // x: how wet (0..1), y: strength, z: rain now, w: 1 when the depth texture is this camera's
            sampler2D _RainSkyLight, _RainSkyScene;

            struct v2s { float4 pos : SV_POSITION; float3 at : TEXCOORD0; float3 body : TEXCOORD1; float3 n : TEXCOORD2; };
            v2s vertSkin(float4 vertex : POSITION, float3 normal : NORMAL)
            {
                v2s o;
                float4 world = mul(unity_ObjectToWorld, float4(vertex.xyz, 1.0));
                o.pos = mul(UNITY_MATRIX_VP, world);
                o.at = world.xyz;
                o.body = mul(_RainBody, world).xyz;
                o.n = mul((float3x3)_RainBody, mul(normal, (float3x3)unity_WorldToObject));
                return o;
            }

            // How much of the sky a point sees past the aircraft's own wings, roof and canopy: is the body seen from above, close by, higher
            // than this very surface would be there, going by its slope? Then something else lies over it. A few centimetres are let pass, more
            // the further off and the steeper (the map's pixels are 3 to 4 cm, and skin is curved), and on upright walls, which the map
            // only shows edge on (tried on made-up bodies: 4 cm under a roof a level seat is half dry, at 8 cm all dry).
            float Open(float3 p, float3 n)
            {
                if (_RainSkinLens.w < 0.5) return 1.0;
                float2 side = n.xz * 0.3;                                   // what lands above a wall runs down it: look just outside it
                float sum = 0.0, wall = 0.12 * (1.0 - smoothstep(-0.15, 0.15, n.y));
                for (int i = 0; i < 4; i++)
                {
                    float2 q = p.xz + side + float2(i & 1 ? 0.07 : -0.07, i & 2 ? 0.07 : -0.07);
                    float4 top = tex2Dlod(_RainSkinTop, float4((q - _RainSkinLens.xy) * _RainSkinLens.z + 0.5, 0.0, 0.0));
                    if (top.w < 0.5) { sum += 1.0; continue; }
                    float3 off = top.xyz / top.w - p;
                    float rise = max(-dot(off.xz, n.xz) / max(n.y, 0.1), 0.0), let_ = 0.01 + 0.1 * length(off.xz) + 0.4 * rise + wall;
                    sum += 1.0 - smoothstep(let_, let_ * 1.6 + 0.01, off.y - rise);
                }
                return sum * 0.25;
            }

            // Water on one kind of slope. xy: its slope, z: that squared, w: how much of the skin it covers.
            float4 Water(float2 m, float layer, float2 gx, float2 gy, float wet, float fine)
            {
                // Patches from all over the panel, with ragged borders, so that it does not show its repeat.
                float2 t = m / 0.23 + 0.35 * float2(Noise(m * 21.0 + layer * 7.0), Noise(m * 21.0 + 31.0));
                t.x += 0.5 * frac(floor(t.y) * 0.5) * 2.0;
                float2 patch = floor(t);
                float2 uv = m / 0.4 + float2(hash12(patch + layer * 5.0), hash12(patch.yx + 17.0 + layer * 5.0));
                float4 s = _RainSkinMap.SampleGrad(sampler_RainSkinMap, float3(uv, layer), gx / 0.4, gy / 0.4);
                float near = smoothstep(-0.06, 0.06, s.w - lerp(1.06, 0.12, wet)), far = saturate(s.w * 1.6) * wet;
                float c = lerp(far, near, fine);
                return float4((s.xy * 4.0 - 2.0), s.z * 4.0, 1.0) * c;
            }

            // Drops on their way down a slope (m: across, uphill), each with its tail; as many as ran in the simulation.
            float4 Running(float2 m, float speed, float share)
            {
                const float2 cell = float2(0.028, 0.42);
                float col = floor(m.x / cell.x), r = hash12(float2(col, 3.0));
                float y = m.y / cell.y + _RainViewHome.w * speed * (0.6 + 0.8 * r) / cell.y + r * 17.0;
                float row = floor(y), pick = hash12(float2(col, row));
                if (pick > share) return 0.0;
                float2 at = float2(m.x - (col + 0.3 + 0.4 * hash12(float2(row, col + 9.0))) * cell.x, (frac(y) - 0.15) * cell.y);
                at.x += 0.0016 * sin(m.y * 90.0 + pick * 40.0);
                float big = 0.0024 + 0.0014 * frac(pick * 37.0), tail = big * (6.0 + 6.0 * frac(pick * 91.0));
                float along = at.y < 0.0 ? at.y / big : at.y / tail, wide = big * (at.y < 0.0 ? 1.0 : 1.0 - 0.75 * saturate(along));
                float2 q = float2(at.x / wide, along);
                float d = dot(q, q), c = 1.0 - smoothstep(0.75, 1.0, d);
                float2 slope = float2(q.x, at.y < 0.0 ? q.y : q.y * big / tail) * -0.6;
                return float4(slope, dot(slope, slope), 1.0) * c;
            }

            float4 fragSkin(v2s i) : SV_Target
            {
                float4 none = float4(0.0, 0.0, 0.0, 1.0);
                if (_RainSkin.w > 0.5)
                {
                    // Only what is really seen: not another level of detail, nor the holes of a grille.
                    float2 uv = i.pos.xy * _RainViewSize.zw;
                    float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0.0, 0.0));
                    float2 ndc = uv * 2.0 - 1.0;
                    #if UNITY_UV_STARTS_AT_TOP
                    ndc.y = -ndc.y;
                    #endif
                    float4 h = mul(_RainViewInv, float4(ndc, raw, 1.0));
                    if (length(h.xyz / h.w - i.at) > 0.02 + 0.004 * i.pos.w) return none;
                }
                float3 n = normalize(i.n), p = i.body;
                float facing = smoothstep(-0.25, 0.05, n.y);
                float3 dx = ddx(p), dy = ddy(p);
                if (facing <= 0.0) return none;
                float wet = _RainSkin.x * facing * Open(p, n);
                if (wet <= 0.004) return none;

                // The kinds of slope this is between, and which way its water runs.
                float grain = sqrt(length(dx) * length(dy)), fine = 1.0 - smoothstep(0.0012, 0.004, grain);
                float flat = smoothstep(0.86, 0.97, n.y), steep = 1.0 - smoothstep(0.35, 0.62, n.y), mid = saturate(1.0 - flat - steep);
                float2 toward = abs(n.xz);
                float sideways = smoothstep(0.4, 0.6, toward.x / max(toward.x + toward.y, 1e-4));
                float3 up = normalize(float3(0.0, 1.0, 0.0) - n * n.y + float3(1e-4, 0.0, 0.0));
                float4 sum = 0.0;                      // xy: slope across and uphill, z: squared, w: cover
                float3 lean = 0.0;                     // the slope as a direction on the body
                if (flat > 0.01)
                {
                    float4 w = Water(p.xz, 0.0, dx.xz, dy.xz, wet, fine) * flat;
                    lean += float3(w.x, 0.0, w.y);
                    sum += w;
                }
                for (int k = 0; k < 2; k++)
                {
                    float share = (1.0 - flat) * (k == 0 ? sideways : 1.0 - sideways);
                    if (share <= 0.01) continue;
                    float over = k == 0 ? p.x * -sign(n.x) : p.z * -sign(n.z);         // uphill, seen from above
                    float2 gover = k == 0 ? float2(dx.x, dy.x) * -sign(n.x) : float2(dx.z, dy.z) * -sign(n.z);
                    float2 gacross = k == 0 ? float2(dx.z, dy.z) : float2(dx.x, dy.x);
                    float across = k == 0 ? p.z : p.x;
                    float3 aside = k == 0 ? float3(0.0, 0.0, 1.0) : float3(1.0, 0.0, 0.0);
                    float4 w = 0.0;
                    float part = max(mid + steep, 1e-3);
                    if (mid > 0.01) w += Water(float2(across, over / 0.82), 1.0, float2(gacross.x, gover.x / 0.82), float2(gacross.y, gover.y / 0.82), wet, fine) * (mid / part);
                    if (steep > 0.01) w += Water(float2(across, p.y), 2.0, float2(gacross.x, dx.y), float2(gacross.y, dy.y), wet, fine) * (steep / part);
                    if (fine > 0.01 && _RainSkin.z > 0.02)
                    {
                        float4 run = Running(float2(across, lerp(over / 0.82, p.y, steep)), lerp(0.16, 0.34, steep), wet * _RainSkin.z * lerp(0.5, 1.0, steep)) * fine;
                        w = lerp(w, run, run.w);
                    }
                    lean += (aside * w.x + up * w.y) * share;
                    sum += w * share;
                }
                float cover = saturate(sum.w);
                if (cover <= 0.003) return none;

                // Lit as clear water: the paint under it is dimmer, the sky and the lamps are mirrored in it.
                float3 V = normalize(mul((float3x3)_RainBody, _RainViewEye.xyz - i.at));
                float3 tilted = n - lean / cover, N = normalize(tilted);
                float rough = sqrt(max(sum.z / cover - dot(lean, lean) / (cover * cover), 0.0));       // what is too small to see of the slopes
                float3 light = tex2Dlod(_RainSkyLight, float4(0.5, 0.5, 0.0, 0.0)).rgb;
                // The slopes too small to see lean toward and away from the eye: four of them, each by how much of it shows.
                // A side of a bead that faces away is hidden behind the bead and mirrors nothing.
                float3 along = V - n * dot(n, V);
                along /= max(length(along), 1e-3);
                float2 mirrored = 0.0;                 // x: how much is mirrored, y: that times how bright it is
                float seen = 0.0;
                for (int f = 0; f < 4; f++)
                {
                    float3 facet = normalize(tilted + along * (rough * 0.71 * (f == 0 ? -1.3 : f == 1 ? -0.45 : f == 2 ? 0.45 : 1.3)));
                    float c = saturate(dot(facet, V));
                    float fres = (0.02 + 0.98 * pow(1.0 - c, 5.0)) * smoothstep(0.0, 0.12, c);
                    float ry = mul(reflect(-V, facet), (float3x3)_RainBody).y;           // back to the world (a rotation)
                    float share = c + 0.01;
                    mirrored += float2(1.0, lerp(0.25, 1.0 + 0.35 * saturate(ry), smoothstep(-0.08, 0.08, ry))) * fres * share;
                    seen += share;
                }
                mirrored /= seen;

                float3 lit = 0.0, worldN = mul(N, (float3x3)_RainBody), worldV = mul(V, (float3x3)_RainBody);
                float tight = 2.0 / max(0.004 + rough * rough, 0.004);
                for (int l = 0; l < (int)_RainLamps; l++)
                {
                    float3 d = i.at - _RainLampAt[l].xyz;
                    float d2 = max(dot(d, d), 0.25);
                    float3 from = d / sqrt(d2), H = normalize(worldV - from);
                    lit += Beam(l, i.at, d2, from) / d2 * pow(saturate(dot(worldN, H)), tight) * tight * 0.012 * saturate(dot(worldN, -from) * 4.0);
                }
                float strength = saturate(_RainSkin.y);
                float mirror = saturate(mirrored.x * cover * strength);
                float dim = lerp(1.0, 0.64, cover * strength) * (1.0 - mirror);
                return float4(min(light * saturate(mirrored.y * cover * strength) + lit * cover * strength, 20.0), dim);
            }
            ENDCG
        }

        // Pass 19: a lightning channel (Bolts; grown by Reference/lightning.py), each stretch a soft-edged strip facing us, at
        // least a pixel wide. Into a target of its own, the brightest kept, so that joints do not show as beads.
        Pass
        {
            Name "Bolt"
            ZWrite Off
            ZTest Always
            Cull Off
            BlendOp Max
            Blend One One
            CGPROGRAM
            #pragma vertex vertBolt
            #pragma fragment fragBolt
            #pragma target 4.5
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4x4 _RainViewInv, _RainView;   // clip <-> world, as the picture is drawn
            float4 _RainViewEye;                // xyz: camera (local), w: its height above the sea (m)
            float4 _RainViewSize;               // xy: size of the target (pixels), zw: one over it
            float4 _RainViewHome;               // xyz: local -> global offset, w: time (s)

            float4 vertFull(uint vid : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((vid << 1) & 2, vid & 2);
                return float4(p * 2.0 - 1.0, 0.5, 1.0);
            }
            float2 ToNdc(float2 uv)
            {
                float2 n = uv * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return n;
            }
            // xyz: the point seen at uv (local), w: its depth along the view (m); 1e6 for the sky.
            float4 Seen(float2 uv)
            {
                float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0.0, 0.0));
                #if defined(UNITY_REVERSED_Z)
                if (raw <= 0.0) return float4(0.0, 0.0, 0.0, 1e6);
                #else
                if (raw >= 1.0) return float4(0.0, 0.0, 0.0, 1e6);
                #endif
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), raw, 1.0));
                return float4(h.xyz / h.w, 1.0 / h.w);
            }
            float3 Towards(float2 uv)
            {
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), 0.5, 1.0));
                return normalize(h.xyz / h.w - _RainViewEye.xyz);
            }
            // Where a point is on screen: xy uv, z depth along the view (m, negative behind).
            float3 OnScreen(float3 p)
            {
                float4 h = mul(_RainView, float4(p, 1.0));
                float2 n = h.xy / max(h.w, 1e-4);
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return float3(n * 0.5 + 0.5, h.w);
            }
            StructuredBuffer<float4> _BoltBuf;  // two a point: place (1 = the bolt's height), when it grew; how much hangs on it, depth of branching, 1 where a strand starts
            float4 _BoltAt;                     // xyz: its top (local), w: its height (m)
            float4 _BoltTurn;                   // xy: cosine and sine of its turn, z: -1 mirrored, w: first point
            float4 _BoltNow;                    // x: light of the channel, y: of the branches, z: how far it has grown (0..1), w: light of the growing tips
            float4 _BoltKind;                   // x: 1 crawling under the cloud, y: how long a crawler's stretch glows on (share of its growth)
            struct v2b { float4 pos : SV_POSITION; float3 q : TEXCOORD0; nointerpolation float light : TEXCOORD1; };

            float3 Place(float3 p)
            {
                p.x *= _BoltTurn.z;
                return _BoltAt.xyz + float3(p.x * _BoltTurn.x - p.y * _BoltTurn.y, p.z, p.x * _BoltTurn.y + p.y * _BoltTurn.x) * _BoltAt.w;
            }

            v2b vertBolt(uint vid : SV_VertexID)
            {
                uint seg = vid / 6u, corner = vid - seg * 6u, k = ((uint)_BoltTurn.w + seg) * 2u;
                float4 a = _BoltBuf[k], a2 = _BoltBuf[k + 1u], b = _BoltBuf[k + 2u], b2 = _BoltBuf[k + 3u];
                v2b o;
                o.pos = float4(0.0, 0.0, -1.0, 1.0);
                o.q = 0.0;
                o.light = 0.0;
                if (b2.z > 0.5 || a.w > _BoltNow.z) return o;
                bool trunk = a2.y < 0.5;
                float light = trunk ? _BoltNow.x : _BoltNow.y * (0.25 + 0.75 * saturate(a2.x * 3.0)) * (a2.y > 1.5 ? 0.6 : 1.0);
                float since = _BoltNow.z - a.w;
                if (_BoltKind.x > 0.5) light *= exp(-since / _BoltKind.y);
                light += _BoltNow.w * exp(-since * 14.0);                       // the growing tips
                if (light < 1e-3) return o;
                float4 A = mul(_RainView, float4(Place(a.xyz), 1.0)), B = mul(_RainView, float4(Place(b.xyz), 1.0));
                if (A.w < 1.0 || B.w < 1.0) return o;
                float2 pa = A.xy / A.w * _RainViewSize.xy * 0.5, pb = B.xy / B.w * _RainViewSize.xy * 0.5, along = pb - pa;
                float long_ = max(length(along), 1e-3);
                along /= long_;
                // About as wide as it looks in photographs: the channel is a hand's breadth, but dazzles.
                float metre = _RainViewSize.y * 0.5 * length(_RainView[1].xyz) / A.w;    // pixels a metre there
                float wide = metre * (trunk ? 1.6 : 0.8 * sqrt(saturate(a2.x * 3.0)) + 0.3), half_ = max(wide, 0.75);
                light *= pow(saturate(wide / half_), 0.55);
                float reach = half_ * 6.0 + 1.0;
                bool far = corner == 1u || corner >= 4u;
                float side = corner == 0u || corner == 1u || corner == 4u ? -1.0 : 1.0;
                float2 at = (far ? pb + along * reach : pa - along * reach) + float2(-along.y, along.x) * side * reach;
                o.pos = float4(at / (_RainViewSize.xy * 0.5), 0.5, 1.0);
                o.q = float3(side * reach / half_, (far ? long_ + reach : -reach) / half_, long_ / half_);
                o.light = light;
                return o;
            }

            float4 fragBolt(v2b i) : SV_Target
            {
                float2 d = float2(i.q.x, i.q.y - clamp(i.q.y, 0.0, i.q.z));
                float r2 = dot(d, d), edge = saturate(1.0 - r2 / 36.0);
                return i.light * (exp(-r2 * 1.6) + 0.035 / (1.0 + r2 * 0.6)) * edge;
            }
            ENDCG
        }

        // Pass 20: the bolt onto the picture, behind what stands before it and dimmed by the clouds before it, with the light
        // it throws into the wet air: worked out along the line of sight from points down the channel.
        Pass
        {
            Name "BoltOn"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend One One, Zero One
            CGPROGRAM
            #pragma vertex vertFull
            #pragma fragment fragBoltOn
            #pragma target 4.5
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4x4 _RainViewInv, _RainView;   // clip <-> world, as the picture is drawn
            float4 _RainViewEye;                // xyz: camera (local), w: its height above the sea (m)
            float4 _RainViewSize;               // xy: size of the target (pixels), zw: one over it
            float4 _RainViewHome;               // xyz: local -> global offset, w: time (s)

            float4 vertFull(uint vid : SV_VertexID) : SV_POSITION
            {
                float2 p = float2((vid << 1) & 2, vid & 2);
                return float4(p * 2.0 - 1.0, 0.5, 1.0);
            }
            float2 ToNdc(float2 uv)
            {
                float2 n = uv * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return n;
            }
            // xyz: the point seen at uv (local), w: its depth along the view (m); 1e6 for the sky.
            float4 Seen(float2 uv)
            {
                float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0.0, 0.0));
                #if defined(UNITY_REVERSED_Z)
                if (raw <= 0.0) return float4(0.0, 0.0, 0.0, 1e6);
                #else
                if (raw >= 1.0) return float4(0.0, 0.0, 0.0, 1e6);
                #endif
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), raw, 1.0));
                return float4(h.xyz / h.w, 1.0 / h.w);
            }
            float3 Towards(float2 uv)
            {
                float4 h = mul(_RainViewInv, float4(ToNdc(uv), 0.5, 1.0));
                return normalize(h.xyz / h.w - _RainViewEye.xyz);
            }
            // Where a point is on screen: xy uv, z depth along the view (m, negative behind).
            float3 OnScreen(float3 p)
            {
                float4 h = mul(_RainView, float4(p, 1.0));
                float2 n = h.xy / max(h.w, 1e-4);
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                return float3(n * 0.5 + 0.5, h.w);
            }
            sampler2D _BoltMap;
            float4 _BoltTint, _BoltAir;         // x: how much of the light a metre of air scatters, y: how much it takes away, z: height of the cloud's underside (local)
            float4 _BoltNodes[12];              // xyz: points down the channel, w: the light of each
            float4 _BoltFar;                    // x: how far off it is, y: 1 to go by the game's cloud picture, z: how much shows through where that is not to be had
            sampler3D _VC_CloudDepthTexture;
            float4 _VC_CloudDepthParams;
            float _VC_MaxDistance, _VC_RenderedCloudEnabled;

            // How much of what is this far off shows through the clouds. The game keeps either the share that shows or its
            // exponent: next to the eye the one is 1 and the other 0.
            float Through(float2 uv, float far)
            {
                if (_VC_RenderedCloudEnabled < 0.5 || _BoltFar.y < 0.5) return _BoltFar.z;
                float w = pow(saturate(far / max(_VC_MaxDistance, 1.0)), _VC_CloudDepthParams.w);
                float here = tex3Dlod(_VC_CloudDepthTexture, float4(uv, w, 0.0)).r, eye = tex3Dlod(_VC_CloudDepthTexture, float4(uv, 0.0, 0.0)).r;
                return saturate(eye > 0.5 ? here : exp(-max(here, 0.0)));
            }

            float4 fragBoltOn(float4 pos : SV_POSITION) : SV_Target
            {
                float2 uv = pos.xy * _RainViewSize.zw;
                float4 at = Seen(uv);
                float3 eye = _RainViewEye.xyz, dir = Towards(uv);
                float end = at.w > 9e5 ? 60000.0 : distance(at.xyz, eye);
                float through = Through(uv, _BoltFar.x);

                float bolt = tex2Dlod(_BoltMap, float4(uv, 0.0, 0.0)).r * smoothstep(_BoltFar.x * 0.97, _BoltFar.x * 1.0, end);
                float3 sum = bolt * lerp(_BoltTint.rgb, 1.0, saturate(bolt * 0.25)) * exp(-_BoltFar.x * _BoltAir.y) * through;

                // The wet air under the cloud, as far as what stands there or the cloud itself.
                if (_BoltAir.x > 0.0)
                {
                    float stop = end;
                    bool under = eye.y < _BoltAir.z;
                    if (under && dir.y > 1e-4) stop = min(stop, (_BoltAir.z - eye.y) / dir.y);
                    float glow = 0.0;
                    for (int i = 0; i < 12; i++)
                    {
                        float3 to = _BoltNodes[i].xyz - eye;
                        float mid = dot(to, dir), h = sqrt(max(dot(to, to) - mid * mid, 0.0) + 90.0 * 90.0);
                        glow += _BoltNodes[i].w * (atan((stop - mid) / h) + atan(mid / h)) / h * exp(-max(min(mid, stop), 0.0) * _BoltAir.y);
                    }
                    sum += _BoltTint.rgb * glow * _BoltAir.x * (under ? 1.0 : through);
                }
                return float4(min(sum, 200.0), 1.0);
            }
            ENDCG
        }

        // Pass 21: the falling rain as drops of water, each a body in the world: its own size (Marshall and Palmer), its own
        // speed (big drops fall faster and overtake small ones), smeared along its fall by a short exposure. Each pixel works
        // out where its line of sight meets the drop, bends it through the water and out of the far side, and shows what lies
        // that way: the scene upside down, the sky in the lower half, as a real drop does.
        Pass
        {
            Name "Drops"
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vertDrop
            #pragma fragment fragDrop
            #pragma target 4.5

            float4 _RainClass[8];       // xyz: how far the drops of this speed have fallen, less the camera's place (wraps in the box), w: their speed (m/s)
            float4 _RainDropMany;          // x: how many, y: how quickly big ones get rare (per mm), z: least size (mm), w: box (m)
            float4 _RainDropLook;       // x: opacity, y: drawn so many times their size, z: nearest distance (m), w: seed
            float4 _RainDropBlow;       // xyz: the wind and the lean (m/s), w: exposure (s)
            float4 _RainDropSlow;       // x: drawn so many times their size close by (more in slow motion), y: time (s)
            float4 _RainDropEye;        // xyz: camera, w: 1 when the picture is drawn upside down
            float4 _RainColor;
            sampler2D _RainDropScene;   // the picture behind the drops

            struct v2d
            {
                float4 pos : SV_POSITION;
                float3 ray : TEXCOORD0;                         // from the camera
                nointerpolation float4 head : TEXCOORD1;        // the drop's low end (from the camera), radius (m)
                nointerpolation float4 tail : TEXCOORD2;        // from there to its high end, opacity
                nointerpolation float4 lit : TEXCOORD3;         // the lamps on it, w: a pixel's size there (m)
                nointerpolation float flat_ : TEXCOORD4;        // its height over its width
            };

            v2d vertDrop(uint vid : SV_VertexID)
            {
                v2d o;
                o.pos = float4(0.0, 0.0, -2.0, 1.0);
                o.ray = 0.0; o.head = 0.0; o.tail = 0.0; o.lit = 0.0; o.flat_ = 1.0;
                uint id = vid / 6u, corner = vid - id * 6u;
                if ((float)id >= _RainDropMany.x) return o;

                float3 h = hash33(float3((float)(id % 4096u) + 0.5, (float)(id / 4096u) + 17.5, 3.7 + _RainDropLook.w));
                float3 g = hash33(float3((float)(id / 4096u) + 5.5, (float)(id % 4096u) + 0.25, 9.1 + _RainDropLook.w));
                float mm = min(_RainDropMany.z - log(1.0 - g.x * 0.998) / _RainDropMany.y, 6.0);
                float speed = 9.65 - 10.3 * exp(-0.6 * mm);                       // Atlas and others, metres a second
                uint kind = (uint)clamp((speed - 3.5) / 0.7, 0.0, 7.0);
                float4 fall = _RainClass[kind];

                float S = _RainDropMany.w;
                float3 at = frac(h + fall.xyz / S) * S - S * 0.5;                 // from the camera
                float dist = length(at), out_ = dist;
                if (dist > S * 0.5) return o;
                float3 pushed = 0.0;                                              // by a rotor's air
                if (_RainRotors > 0.5)
                {
                    float3 p = _RainDropEye.xyz + _RainRotorEye[kind].xyz + at, still = float3(_RainRotorWinds.x, -fall.w, _RainRotorWinds.z), moves;
                    // Off the screen by more than the rotors can move it: not worth following.
                    float4 c0 = mul(UNITY_MATRIX_VP, float4(_RainDropEye.xyz + at, 1.0));
                    float stray = _RainRotorWinds.w;
                    if (c0.w < -stray || abs(c0.x) - max(c0.w, 0.0) * 1.1 > stray * (1.0 + abs(UNITY_MATRIX_P[0][0])) || abs(c0.y) - max(c0.w, 0.0) * 1.1 > stray * (1.0 + abs(UNITY_MATRIX_P[1][1]))) return o;
                    if (!RotorBend(p, still, S > 30.0 ? 6 : S > 10.0 ? 8 : 12, moves)) return o;
                    at = p - _RainDropEye.xyz;
                    pushed = moves - still;
                    dist = length(at);
                    out_ = max(out_, dist);
                }
                if (dist < _RainDropLook.z || out_ > S * 0.5) return o;
                float4 c = mul(UNITY_MATRIX_VP, float4(_RainDropEye.xyz + at, 1.0));
                if (c.w < 0.1 || abs(c.x) > c.w * 1.1 + 0.3 || abs(c.y) > c.w * 1.1 + 0.3) return o;        // off the screen
                if (RainBlown(_RainDropEye.xyz + at) <= g.y) return o;            // under a roof

                float3 tail = -(float3(0.0, -fall.w, 0.0) + _RainDropBlow.xyz + pushed) * _RainDropBlow.w;
                float pixel = c.w * 2.0 / (_ScreenParams.y * abs(UNITY_MATRIX_P[1][1]));
                float real = mm * 0.0005 * lerp(_RainDropSlow.x, _RainDropLook.y, smoothstep(2.5, 10.0, dist)), r = max(real, pixel * 0.55);   // never under a pixel across: fainter instead
                float thin = real / r;

                // A card square to the line of sight, round the whole of it.
                float3 mid = at + tail * 0.5, look = normalize(mid);
                float3 up = tail - look * dot(tail, look);
                float shown = length(up);
                up = shown > 1e-5 ? up / shown : normalize(cross(look, float3(1.0, 0.0, 0.01)));
                float3 side = cross(look, up);
                float2 k = corner == 0u || corner == 3u ? float2(-1.0, -1.0) : corner == 1u ? float2(1.0, -1.0) : corner == 5u ? float2(-1.0, 1.0) : float2(1.0, 1.0);
                float grow = r * 1.1 + pixel;
                float3 p = mid + side * k.x * grow + up * k.y * (shown * 0.55 + grow);
                o.pos = mul(UNITY_MATRIX_VP, float4(_RainDropEye.xyz + p, 1.0));
                o.ray = p;
                o.head = float4(at, r);
                // The air flattens big drops (Pruppacher and Beard), and they quiver.
                o.flat_ = clamp(1.03 - 0.062 * mm, 0.6, 1.0) * (1.0 + 0.012 * mm * sin(_RainDropSlow.y * 900.0 / pow(max(mm, 1.0), 1.5) + g.z * 6.283));
                float fade = smoothstep(_RainDropLook.z, _RainDropLook.z * 1.5, dist) * (1.0 - smoothstep(S * 0.36, S * 0.5, out_));
                // Water smeared over a length covers each spot for a share of the exposure; the eye makes more of it than that.
                float smear = pow(2.0 * r / (2.0 * r + length(tail)), 0.35);
                o.tail = float4(tail, _RainDropLook.x * fade * smear * thin * lerp(0.7, 1.0, g.z));
                o.lit = float4(o.tail.w > 0.002 ? Lamplight(_RainDropEye.xyz + at) * 0.5 : 0.0, pixel);
                return o;
            }

            // What lies in a direction: the picture where that has it, else the sky's light above and dark ground below.
            float3 Beyond(float3 dir, float level)
            {
                float4 h = mul(UNITY_MATRIX_VP, float4(_RainDropEye.xyz + dir * 200.0, 1.0));
                float2 u = h.xy / max(h.w, 1e-3) * 0.5;
                if (_RainDropEye.w > 0.5) u.y = -u.y;
                u += 0.5;
                float2 in_ = smoothstep(-0.02, 0.08, u) * smoothstep(-0.02, 0.08, 1.0 - u);
                float has = h.w > 0.0 ? in_.x * in_.y : 0.0;
                float3 around = _RainColor.rgb * lerp(0.22, 1.0, smoothstep(-0.12, 0.2, dir.y));
                return has > 0.0 ? lerp(around, tex2Dlod(_RainDropScene, float4(saturate(u), 0.0, level)).rgb, has) : around;
            }

            float4 fragDrop(v2d i) : SV_Target
            {
                float3 d = normalize(i.ray);
                // Nearest the line of sight comes to the drop's middle line.
                // Worked out with the height stretched until the drop is round.
                float3 a = i.head.xyz, b = i.tail.xyz, real = d;
                float tall = 1.0 / i.flat_;
                a.y *= tall; b.y *= tall; d.y *= tall; d = normalize(d);
                float bb = dot(b, b), bd = dot(b, d), ad = dot(a, d), ab = dot(a, b);
                float den = bb - bd * bd;
                float s = bb > 1e-10 && den > 1e-10 ? saturate((bd * ad - ab) / den) : 0.0;
                float3 q = a + b * s;
                q -= d * dot(q, d);                                                // from the line of sight to it, square to the sight
                float r = i.head.w, off = length(q), pixel = i.lit.w;
                float cover = saturate((r - off) / pixel + 0.5);
                if (cover <= 0.0 || i.tail.w <= 0.002) discard;
                float x = min(off / r, 0.985);
                float3 n = -q / max(off, 1e-7) * x - d * sqrt(1.0 - x * x);
                n.y *= tall;
                n = normalize(n);
                d = real;

                // In through the near side, out through the far one (water 1.33).
                float3 in1 = refract(d, n, 1.0 / 1.33);
                float3 n2 = normalize(n + in1 * 2.0 * dot(-n, in1));
                float3 out_ = refract(in1, -n2, 1.33);
                if (dot(out_, out_) < 0.5) out_ = reflect(in1, -n2);
                // A drop shows nearly all there is to see in a few pixels: take the picture as coarse as that.
                float level = clamp(log2(_ScreenParams.x * 0.4 * pixel / r), 0.0, 7.0);
                float cosine = saturate(dot(-d, n)), fresnel = 0.02 + 0.98 * pow(1.0 - cosine, 5.0);
                float3 colour = lerp(Beyond(out_, level), Beyond(reflect(d, n), level + 1.0), fresnel);
                // A dark rim where the light is bent away, and the glint of the light above.
                colour *= lerp(1.0, 0.55, smoothstep(0.78, 0.98, x));
                float glint = pow(saturate(dot(n, normalize(float3(0.25, 1.0, 0.15) - d))), 60.0);
                colour += _RainColor.rgb * glint * 1.5;
                colour += _RainSunColor.rgb * pow(saturate(dot(reflect(d, n), _RainSun.xyz)), 200.0) * _RainSun.w * 6.0;
                // Too small to make any of that out: the light it gathers, as one.
                float big = saturate(r / pixel - 0.6);
                colour = lerp(_RainColor.rgb, colour, 0.35 + 0.65 * big);
                // A lamp shows as a bright point in a drop, with a paler one across from it where its light comes out.
                float cross_ = pow(saturate(dot(n, normalize(float3(-0.3, -1.1, -0.15) - d))), 14.0);
                colour += i.lit.rgb * lerp(1.0, 0.12 + 9.0 * glint + 0.9 * cross_, saturate(r / pixel * 0.4 - 0.5));

                // The smear is thinner towards its ends.
                float ends = bb > 1e-8 ? smoothstep(0.0, 0.18, s) * smoothstep(0.0, 0.25, 1.0 - s) : 1.0;
                ends = lerp(1.0, 0.35 + 0.65 * ends, saturate(sqrt(bb) / (r * 6.0)));
                return float4(max(colour, 0.0), saturate(i.tail.w * cover * ends * lerp(1.0, 1.35, big * x)));
            }
            ENDCG
        }

        // Pass 22: falling snow. Each flake is a body in the world: one crystal (a fern-like or plainer star, a plate, needles, now and
        // then a rimed lump), or, when big, a loose clump of several, every one of its own make. A pixel works out where its line of sight
        // goes through each crystal's plane, so they turn, tilt and hide one another as solid things do. They sway and tumble as
        // they sink, a metre or so a second. In motion they smear; too small to make out, they are soft white specks.
        Pass
        {
            Name "Flakes"
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vertFlake
            #pragma fragment fragFlake
            #pragma target 4.5

            float4 _RainClass[8];       // as for the drops
            float4 _RainDropMany;       // x: how many, y: how quickly big ones get rare (per mm), z: least size (mm), w: box (m)
            float4 _RainDropLook;       // x: opacity, y: drawn so many times their size, z: nearest distance (m), w: seed
            float4 _RainDropBlow;       // xyz: the wind less our own motion (m/s), w: exposure (s)
            float4 _RainDropSlow;       // x: drawn so many times their size close by, y: time (s, wraps at 600)
            float4 _RainDropEye;        // xyz: camera
            float4 _RainFlakeEye;       // xyz: the camera's place in the world, wrapped at 72 m
            float4 _RainColor;

            struct v2k
            {
                float4 pos : SV_POSITION;
                float3 ray : TEXCOORD0;                         // from the camera
                nointerpolation float4 mid : TEXCOORD1;         // its middle (from the camera), radius (m)
                nointerpolation float4 tail : TEXCOORD2;        // the way it goes in the exposure, opacity
                nointerpolation float4 lit : TEXCOORD3;         // the lamps on it, w: a pixel's size there (m)
                nointerpolation float4 face : TEXCOORD4;        // which way it faces, w: turned so far round that
                nointerpolation float3 axis : TEXCOORD6;        // along it, square to the way it faces
                nointerpolation float4 make : TEXCOORD5;        // what it is like: random numbers, w: how many crystals
            };

            #define FLAKE_TURN 6.2831853
            // Whole turns in the 600 s the clock runs before it wraps, so that nothing jumps then.
            float Beat(float hz) { return floor(hz * 600.0 + 0.5) / 600.0 * FLAKE_TURN * _RainDropSlow.y; }

            v2k vertFlake(uint vid : SV_VertexID)
            {
                v2k o;
                o.pos = float4(0.0, 0.0, -2.0, 1.0);
                o.ray = 0.0; o.mid = 0.0; o.tail = 0.0; o.lit = 0.0; o.face = 0.0; o.make = 0.0; o.axis = 0.0;
                uint id = vid / 6u, corner = vid - id * 6u;
                if ((float)id >= _RainDropMany.x) return o;

                float3 h = hash33(float3((float)(id % 4096u) + 0.5, (float)(id / 4096u) + 17.5, 5.3 + _RainDropLook.w));
                float3 g = hash33(float3((float)(id / 4096u) + 5.5, (float)(id % 4096u) + 0.25, 11.7 + _RainDropLook.w));
                float mm = min(_RainDropMany.z - log(1.0 - g.x * 0.998) / _RainDropMany.y, 14.0);
                float3 e = hash33(g * 97.0 + h.yzx * 31.0);                       // h is where it is: what it is like must not hang on that
                float clump = saturate((mm - 2.4 - 1.8 * e.y) * 2.0);                                   // over some 3 to 4 mm they are clumps
                float4 fall = _RainClass[(uint)clamp((0.25 + 0.5 * saturate(mm / 10.0) + 0.3 * (e.z - 0.5)) * 8.0, 0.0, 7.0)];

                float S = _RainDropMany.w;
                float3 at = frac(h + fall.xyz / S) * S - S * 0.5;                 // from the camera
                // Eddies carry neighbours together, and each sways by itself as well: a crystal more than a clump.
                float3 w = (at + _RainFlakeEye.xyz) * (FLAKE_TURN / 24.0);
                at += float3(sin(w.y * 2.0 + w.z + Beat(0.07)), 0.5 * sin(w.x * 2.0 - w.z + Beat(0.09)), sin(w.x - w.y * 2.0 + Beat(0.06))) * 0.45;
                float sway = lerp(0.06, 0.03, clump), rate = lerp(0.9, 0.5, saturate(mm / 10.0)) * (0.7 + 0.6 * g.y);
                at += float3(sin(Beat(rate) + g.z * 40.0), 0.3 * sin(Beat(rate * 2.0) + g.z * 80.0), cos(Beat(rate * 0.83) + g.y * 40.0)) * sway;
                float dist = length(at);
                if (dist < _RainDropLook.z || dist > S * 0.5) return o;
                float4 c = mul(UNITY_MATRIX_VP, float4(_RainDropEye.xyz + at, 1.0));
                if (c.w < 0.1 || abs(c.x) > c.w * 1.1 + 0.3 || abs(c.y) > c.w * 1.1 + 0.3) return o;        // off the screen
                if (RainBlown(_RainDropEye.xyz + at) <= g.y) return o;            // under a roof

                float3 tail = (float3(0.0, -fall.w, 0.0) + _RainDropBlow.xyz) * _RainDropBlow.w;
                float pixel = c.w * 2.0 / (_ScreenParams.y * abs(UNITY_MATRIX_P[1][1]));
                float real = mm * 0.0005 * lerp(_RainDropSlow.x, _RainDropLook.y, smoothstep(2.5, 10.0, dist)), r = max(real, pixel * 0.6);
                float thin = real / r;

                float3 look = at / dist, up = tail - look * dot(tail, look);
                float shown = length(up);
                up = shown > 1e-5 ? up / shown : normalize(cross(look, float3(1.0, 0.0, 0.01)));
                float3 side = cross(look, up);
                float2 k = corner == 0u || corner == 3u ? float2(-1.0, -1.0) : corner == 1u ? float2(1.0, -1.0) : corner == 5u ? float2(-1.0, 1.0) : float2(1.0, 1.0);
                float grow = r * 1.05 + pixel;
                float3 p = at + side * k.x * grow + up * k.y * (shown * 0.55 + grow);
                o.pos = mul(UNITY_MATRIX_VP, float4(_RainDropEye.xyz + p, 1.0));
                o.ray = p;
                o.mid = float4(at, r);

                // A crystal sinks lying flat, more or less, rocking and slowly going round; a clump tumbles.
                float tip = lerp(0.35 + 0.5 * e.x, 1.6, clump) * sin(Beat(rate) + g.z * 40.0) + lerp(0.6, 1.0, clump) * (e.y - 0.5);
                float way = e.z * FLAKE_TURN + (g.x > 0.5 ? 1.0 : -1.0) * Beat(0.05 + 0.12 * e.x);
                float3 face = float3(sin(tip) * cos(way), cos(tip), sin(tip) * sin(way));
                o.axis = float3(cos(tip) * cos(way), -sin(tip), cos(tip) * sin(way));
                o.face = float4(face, g.y * FLAKE_TURN + (e.x > 0.5 ? 1.0 : -1.0) * Beat(0.08 + 0.25 * g.z));
                o.make = float4(frac(e.x * 3.7 + e.z), g.y, frac(e.y * 7.31 + g.z), clump > 0.5 ? 2.0 + floor(5.99 * saturate((mm - 2.5) / 6.5)) : 1.0);
                if (clump <= 0.5 && mm > 2.8 && o.make.x > 0.56 && o.make.x < 0.74) o.make.x = (o.make.x - 0.56) * 3.0;       // plates stay small
                float fade = smoothstep(_RainDropLook.z, _RainDropLook.z * 1.5, dist) * (1.0 - smoothstep(S * 0.36, S * 0.5, dist));
                float smear = pow(2.0 * r / (2.0 * r + length(tail)), 0.5);
                o.tail = float4(tail, _RainDropLook.x * fade * smear * lerp(thin * thin, thin, 0.6));
                o.lit = float4(o.tail.w > 0.002 ? Lamplight(_RainDropEye.xyz + at) : 0.0, pixel);
                return o;
            }

            float4 fragFlake(v2k i) : SV_Target
            {
                float r = i.mid.w, pixel = i.lit.w;
                float3 d = normalize(i.ray), b = i.tail.xyz, a = i.mid.xyz - b * 0.5;
                if (i.tail.w <= 0.002) discard;
                float bb = dot(b, b), run = sqrt(bb);
                float3 lamp = i.lit.rgb, sun = _RainSunColor.rgb * _RainSun.w;

                // A speck, or a smear: soft, and lit all round.
                float bd = dot(b, d), ad = dot(a, d), den = bb - bd * bd;
                float s = den > 1e-10 ? saturate((bd * ad - dot(a, b)) / den) : 0.5;
                float3 q = a + b * s;
                float off = length(q - d * dot(q, d));
                float soft = saturate((r - off) / max(pixel, r * 0.6) + 0.25) * saturate((r - off) / pixel + 0.5);
                float ends = run > r ? lerp(1.0, smoothstep(0.0, 0.25, s) * smoothstep(0.0, 0.25, 1.0 - s) * 0.7 + 0.3, saturate(run / (r * 6.0))) : 1.0;
                float4 speck = float4(_RainColor.rgb * 1.1 + sun * 0.35 + lamp * 0.8, soft * ends);

                float sharp = (1.0 - smoothstep(1.5, 4.0, run / r)) * smoothstep(1.5, 4.0, r / pixel);                       // a few pixels show no shape
                float4 all = speck;
                if (sharp > 0.0)
                {
                    float3 sum = 0.0;
                    float through = 1.0, weights = 0.0, dist = length(i.mid.xyz);
                    int many = (int)i.make.w;
                    float cw, sw;
                    sincos(i.face.w, sw, cw);
                    float3 n0 = i.face.xyz, u0 = i.axis, v0 = cross(n0, u0);
                    float3 u1 = u0 * cw + v0 * sw, v1 = v0 * cw - u0 * sw;
                    [loop] for (int j = 0; j < many; j++)
                    {
                        float3 n = n0, u = u1, v = v1, mid = i.mid.xyz, make = i.make.xyz;
                        float size = r, low = 1.0;
                        if (many > 1)
                        {
                            // Its own place in the clump and tilt, which turn with the clump.
                            float3 h = hash33(float3(j * 3.1 + 1.7, i.make.x * 97.0, i.make.y * 61.0)), g = hash33(float3(i.make.z * 83.0, j * 5.3 + 2.9, i.make.x * 41.0));
                            float3 turn = normalize(h - 0.5 + float3(0.0, 0.001, 0.0)), place = (g - 0.5) * 2.0;
                            n = normalize(n0 * turn.x + u1 * turn.y + v1 * turn.z);
                            u = normalize(cross(n, abs(turn.x) < 0.9 ? n0 : u1));                // turns with the clump: never jumps
                            v = cross(n, u);
                            size = r * (j == 0 ? 0.62 : j == 1 ? 0.52 : lerp(0.26, 0.44, h.z));
                            if (many <= 4) place *= float3(0.35, 1.0, 0.5);                 // a few lie flat and nearly in a row
                            place *= (1.0 - size / r) / max(length(place), 1.0);
                            mid += (n0 * place.x + u1 * place.y + v1 * place.z) * r;
                            make = float3(Member(g.z), h.x, g.x);
                            low = saturate(0.8 + (mid.y - i.mid.y) / r * 0.5);              // the lower ones lie in the others' shade
                        }
                        if (make.x > 0.74 && make.x < 0.95)
                        {
                            // Needles are as thick as they are wide: whichever way they lie, one sees their side.
                            float3 to = d - u * dot(d, u);
                            if (dot(to, to) > 1e-4) { n = normalize(to); v = cross(n, u); }
                        }
                        else if (make.x >= 0.95)
                        {
                            float3 to = u - d * dot(u, d);                                  // a lump is as thick as it is wide
                            if (dot(to, to) < 1e-3) to = v - d * dot(v, d);
                            n = d; u = normalize(to); v = cross(n, u);
                        }
                        float nd = dot(n, d), edge = abs(nd);
                        if (edge < 0.03) continue;                                          // edge-on there is next to nothing to see
                        float t = dot(mid, n) / nd;
                        float3 hit = d * t - mid;
                        float2 p = float2(dot(hit, u), dot(hit, v)) / size;
                        float wide = pixel / (size * max(edge, 0.3));
                        if (length(p) > 1.0 + 0.5 * wide) continue;
                        float rib, fill, e = Crystal(p, make, wide, rib, fill);
                        float cover = saturate(-e / wide + 0.5) * smoothstep(0.03, 0.12, edge);
                        if (make.x > 0.74 && make.x < 0.95) cover *= lerp(1.0, 0.3, smoothstep(0.1, 0.8, wide));      // far thinner than a pixel
                        if (cover <= 0.0) continue;
                        // Ice is clear where it is thin and white along its ridges. Each ridge has two slopes, which take the light in turn.
                        float body = cover * lerp(fill, 1.0, rib);
                        float3 out_ = nd > 0.0 ? -n : n;
                        float sky = 0.85 + 0.4 * abs(n.y);
                        float3 light = _RainColor.rgb * sky * lerp(0.82, 1.12, rib) * low;
                        light += sun * low * (0.22 + 0.5 * abs(dot(n, _RainSun.xyz)));
                        float3 slope = normalize(out_ + (u * p.x + v * p.y) * (0.25 + 0.5 * rib));
                        float shine = saturate(dot(slope, normalize(_RainSun.xyz - d)));
                        light += sun * pow(shine, 220.0) * 7.0;
                        light += lamp * (0.55 + 0.35 * rib) * low + lamp * pow(saturate(dot(slope, -d)), 60.0) * 0.8;
                        light += _RainColor.rgb * pow(saturate(dot(slope, normalize(float3(0.2, 1.0, 0.1) - d))), 40.0) * 0.6;
                        float near = body * exp(-3.0 * (t - dist) / r);
                        sum += light * near;
                        weights += near;
                        through *= 1.0 - body;
                    }
                    all = lerp(speck, float4(weights > 0.0 ? sum / weights : speck.rgb, 1.0 - through), sharp);
                }
                return float4(max(all.rgb, 0.0) * _RainDropSlow.z, saturate(all.a * i.tail.w));
            }
            ENDCG
        }

        // Pass 23: which flake (SnowSlide) lies where on the glass, laid out round the canopy as in passes 24 to 27. Two are kept where they overlap: the first and the
        // last drawn. A flake sits as it fell, then melts: the thin arms go first, what is left draws together, and the water
        // gathers in a bead under it, which is drawn with the drops.
        Pass
        {
            Name "Settled"
            ZWrite Off
            ZTest Always
            Cull Off
            BlendOp Max
            Blend One One
            CGPROGRAM
            #pragma vertex vertSettled
            #pragma fragment fragSettled
            #pragma target 4.5

            struct v2i { float4 pos : SV_POSITION; float2 d : TEXCOORD0; nointerpolation float2 which : TEXCOORD1; };

            v2i vertSettled(uint vid : SV_VertexID)
            {
                uint flake = vid / 6u, corner = vid - flake * 6u;
                float4 a = _RainSnowBuf[flake * 5u], b = _RainSnowBuf[flake * 5u + 1u], c = _RainSnowBuf[flake * 5u + 2u];
                float2 way = _RainSnowBuf[flake * 5u + 3u].xy;
                float2 k = corner == 0u || corner == 3u ? float2(-1.0, -1.0) : corner == 1u ? float2(1.0, -1.0)
                    : corner == 5u ? float2(-1.0, 1.0) : float2(1.0, 1.0);
                v2i o;
                o.d = k;
                float2 off = k * (max(b.w < 1.0 ? a.w * 1.12 : 0.0, c.w * 1.3) + 0.0045);       // a little more than it covers
                off += way * (dot(off, way) / max(length(way), 1e-4));
                float2 p = FrostPlace(a.xyz + b.xyz * off.x + c.xyz * off.y - _FrostAt.xyz);
                float y = p.y * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                y = -y;
                #endif
                o.pos = float4(p.x * 2.0 - 1.0, y, 0.5, 1.0);
                o.which = float2((float)flake + 1.0, 10000.0 - (float)flake);
                return o;
            }

            float4 fragSettled(v2i i) : SV_Target
            {
                clip(1.0 - dot(i.d, i.d));
                return float4(i.which, 0.0, 0.0);
            }
            ENDCG
        }


        // Passes 24 to 27: the map of how far each part of the glass is from its edge (GlassEdges).
        // Pass 24: the glass laid out in the map: where each point of it is. Large triangles are cut up, as straight lines bend
        // in the map. Of two panes one behind the other the outer one counts.
        Pass
        {
            Name "FrostGlass"
            ZWrite On
            ZTest LEqual
            Cull Off
            CGPROGRAM
            #pragma vertex vertGlass
            #pragma hull hullGlass
            #pragma domain domainGlass
            #pragma fragment fragGlass
            #pragma target 4.6

            float4x4 _FrostInto;        // world -> aircraft space, as the map is drawn
            float4 _FrostCut;           // x: glass below this height is left out (aircraft space), yz: map size in pixels
            struct Corner { float3 p : INTERNALTESSPOS; };
            struct Cuts { float edge[3] : SV_TessFactor; float inside : SV_InsideTessFactor; };
            struct v2g { float4 pos : SV_POSITION; float3 p : TEXCOORD0; float2 at : TEXCOORD1; };

            Corner vertGlass(float4 vertex : POSITION)
            {
                Corner o;
                o.p = mul(_FrostInto, float4(mul(unity_ObjectToWorld, float4(vertex.xyz, 1.0)).xyz, 1.0)).xyz - _FrostAt.xyz;
                return o;
            }

            // A piece for every 10 cm or 10 pixels, whichever is more. The same from both sides of an edge, so no cracks open.
            float Pieces(float3 a, float3 b)
            {
                float2 across = (FrostPlace(a) - FrostPlace(b)) * _FrostCut.yz;
                return clamp(max(length(a - b) * 10.0, length(across) * 0.1), 1.0, 64.0);
            }
            Cuts CutGlass(InputPatch<Corner, 3> c)
            {
                Cuts o;
                o.edge[0] = Pieces(c[1].p, c[2].p);
                o.edge[1] = Pieces(c[2].p, c[0].p);
                o.edge[2] = Pieces(c[0].p, c[1].p);
                o.inside = max(o.edge[0], max(o.edge[1], o.edge[2]));
                return o;
            }
            [domain("tri")] [partitioning("integer")] [outputtopology("triangle_cw")] [outputcontrolpoints(3)] [patchconstantfunc("CutGlass")]
            Corner hullGlass(InputPatch<Corner, 3> c, uint i : SV_OutputControlPointID) { return c[i]; }

            [domain("tri")]
            v2g domainGlass(Cuts cuts, const OutputPatch<Corner, 3> c, float3 b : SV_DomainLocation)
            {
                v2g o;
                o.p = c[0].p * b.x + c[1].p * b.y + c[2].p * b.z;
                o.at = FrostPlace(o.p);
                float y = o.at.y * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                y = -y;
                #endif
                float far = saturate(length(float3(o.p.xy, o.p.z - clamp(o.p.z, -_FrostAt.w, _FrostAt.w))) / 8.0);
                #if !defined(UNITY_REVERSED_Z)
                far = 1.0 - far;
                #endif
                o.pos = float4(o.at.x * 2.0 - 1.0, y, far, 1.0);
                return o;
            }

            float4 fragGlass(v2g i) : SV_Target
            {
                // A piece across the line straight down is smeared over the whole map: not where it belongs.
                float2 off = (FrostPlace(i.p) - i.at) * _FrostCut.yz;
                clip(16.0 - dot(off, off));
                clip(i.p.y + _FrostAt.y - _FrostCut.x);
                return float4(i.p, 1.0);
            }
            ENDCG
        }

        // Pass 25: the glass's edges: glass with none beside it, or where it goes on elsewhere (one pane ending over another).
        // Slits under two pixels do not count: panes that meet.
        Pass
        {
            Name "FrostEdges"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma vertex vertWhole
            #pragma fragment fragEdges
            #pragma target 4.5

            Texture2D<float4> _FrostGlass;
            float4 _FrostSize;          // xy: map size in pixels, z: step, w: how far apart neighbours on one pane can be (m)
            float4 vertWhole(uint id : SV_VertexID) : SV_POSITION { return float4(id == 1u ? 3.0 : -1.0, id == 2u ? 3.0 : -1.0, 0.5, 1.0); }

            float4 fragEdges(float4 pos : SV_POSITION) : SV_Target
            {
                int2 at = int2(pos.xy), last = int2(_FrostSize.xy) - 1;
                float4 here = _FrostGlass[at];
                if (here.w < 0.5) return 0.0;
                float3 sum = 0.0;
                float n = 0.0;
                for (int k = 0; k < 8; k++)
                {
                    int2 way = k < 4 ? int2(k < 2 ? k * 2 - 1 : 0, k < 2 ? 0 : k * 2 - 5) : int2((k & 1) * 2 - 1, (k & 2) - 1);
                    int2 far = at + way * 2;
                    if (any(far < 0) || any(far > last)) continue;                      // past the map: not known
                    float4 a = _FrostGlass[at + way], b = _FrostGlass[far], c = _FrostGlass[at - way];
                    float3 slope = c.w > 0.5 ? here.xyz - c.xyz : 0.0;
                    if (dot(slope, slope) > _FrostSize.w * _FrostSize.w) slope = 0.0;
                    float most = _FrostSize.w + length(slope) * 2.0;
                    bool goes = (a.w > 0.5 && distance(a.xyz, here.xyz + slope) < most) || (b.w > 0.5 && distance(b.xyz, here.xyz + slope * 2.0) < most);
                    if (goes) continue;
                    sum += here.xyz + slope * 0.5;                                      // half a pixel on is where it ends
                    n += 1.0;
                }
                return n > 0.0 ? float4(sum / n, 1.0) : 0.0;
            }
            ENDCG
        }

        // Pass 26: hands the nearest edge on, in ever smaller steps (a jump flood), measured in metres between the points themselves.
        Pass
        {
            Name "FrostFlood"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma vertex vertWhole
            #pragma fragment fragFlood
            #pragma target 4.5

            Texture2D<float4> _FrostGlass, _FrostFrom;
            float4 _FrostSize;
            float4 vertWhole(uint id : SV_VertexID) : SV_POSITION { return float4(id == 1u ? 3.0 : -1.0, id == 2u ? 3.0 : -1.0, 0.5, 1.0); }

            float4 fragFlood(float4 pos : SV_POSITION) : SV_Target
            {
                int2 at = int2(pos.xy);
                float4 here = _FrostGlass[at];
                if (here.w < 0.5) return 0.0;
                float4 best = 0.0;
                float least = 1e6;
                for (int y = -1; y <= 1; y++)
                    for (int x = -1; x <= 1; x++)
                    {
                        float4 e = _FrostFrom[at + int2(x, y) * (int)_FrostSize.z];     // past the map reads as none
                        float3 d = e.xyz - here.xyz;
                        float far = dot(d, d);
                        if (e.w > 0.5 && far < least) { least = far; best = e; }
                    }
                return best;
            }
            ENDCG
        }

        // Pass 27: metres to that edge, for FrostAway.
        Pass
        {
            Name "FrostAway"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma vertex vertWhole
            #pragma fragment fragAway
            #pragma target 4.5

            Texture2D<float4> _FrostGlass, _FrostFrom;
            float4 vertWhole(uint id : SV_VertexID) : SV_POSITION { return float4(id == 1u ? 3.0 : -1.0, id == 2u ? 3.0 : -1.0, 0.5, 1.0); }

            float Away(int2 at)
            {
                float4 here = _FrostGlass[at], edge = _FrostFrom[at];
                if (here.w < 0.5) return -1.0;
                return edge.w > 0.5 ? min(distance(here.xyz, edge.xyz), 1.0) : 1.0;
            }
            float4 fragAway(float4 pos : SV_POSITION) : SV_Target
            {
                int2 at = int2(pos.xy);
                float far = Away(at);
                if (far >= 0.0) return far;
                // In a slit between panes that meet: as the glass on both sides of it.
                float most = 0.0;
                for (int k = 0; k < 4; k++)
                {
                    int2 way = k == 0 ? int2(1, 0) : k == 1 ? int2(0, 1) : k == 2 ? int2(1, 1) : int2(1, -1);
                    float a = Away(at + way), b = Away(at - way);
                    if (a >= 0.0 && b >= 0.0) most = max(most, (a + b) * 0.5);
                }
                return most;
            }
            ENDCG
        }

        // Pass 28: the wet that sliding snow leaves on the glass, laid out as passes 23 to 27.
        Pass
        {
            Name "SnowTrail"
            ZWrite Off
            ZTest Always
            Cull Off
            BlendOp Max
            Blend One One
            CGPROGRAM
            #pragma vertex vertTrail
            #pragma fragment fragTrail
            #pragma target 4.5
            StructuredBuffer<float4> _RainSnowTrailBuf;     // two per stretch: from (aircraft space), half its width (m); to, how wet
            struct v2t { float4 pos : SV_POSITION; float2 p : TEXCOORD0; nointerpolation float4 ends : TEXCOORD1; nointerpolation float2 w : TEXCOORD2; };
            v2t vertTrail(uint vid : SV_VertexID)
            {
                uint n = vid / 6u, corner = vid - n * 6u;
                float4 a = _RainSnowTrailBuf[n * 2u], b = _RainSnowTrailBuf[n * 2u + 1u];
                float2 metres = 1.0 / _FrostMap.xy;                                     // the map's own, near enough the glass's
                float2 from = FrostPlace(a.xyz - _FrostAt.xyz) * metres, to = FrostPlace(b.xyz - _FrostAt.xyz) * metres;
                if (distance(from, to) > 0.5) to = from;
                float2 k = corner == 0u || corner == 3u ? float2(0.0, 0.0) : corner == 1u ? float2(1.0, 0.0)
                    : corner == 5u ? float2(0.0, 1.0) : float2(1.0, 1.0);
                v2t o;
                o.p = lerp(min(from, to) - a.w, max(from, to) + a.w, k);
                float2 at = o.p * _FrostMap.xy;
                float y = at.y * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                y = -y;
                #endif
                o.pos = float4(at.x * 2.0 - 1.0, y, 0.5, 1.0);
                o.ends = float4(from, to);
                o.w = float2(a.w, b.w);
                return o;
            }
            float4 fragTrail(v2t i) : SV_Target
            {
                float2 along = i.ends.zw - i.ends.xy, d = i.p - i.ends.xy;
                d -= along * saturate(dot(d, along) / max(dot(along, along), 1e-12));
                float h = 1.0 - dot(d, d) / (i.w.x * i.w.x);
                clip(h);
                return h * i.w.y;
            }
            ENDCG
        }

        // Pass 29: where a wiper has just been, into its map (_RainWipeMap0..).
        Pass
        {
            Name "Wiped"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma vertex vertWiped
            #pragma fragment fragWiped
            #pragma target 4.5
            // Four per stretch: the blade's ends before (xy, zw), and after; how far off the plane they were; when it was where, half the rubber's width
            StructuredBuffer<float4> _RainWipeQuads;
            float4 _RainWipeArea;       // xy: the patch's corner, zw: one over its size (in its own metres)
            struct v2w { float4 pos : SV_POSITION; float3 is : TEXCOORD0; };
            v2w vertWiped(uint vid : SV_VertexID)
            {
                uint n = vid / 6u, corner = vid - n * 6u;
                float4 a = _RainWipeQuads[n * 4u], b = _RainWipeQuads[n * 4u + 1u], h = _RainWipeQuads[n * 4u + 2u], t = _RainWipeQuads[n * 4u + 3u];
                float2 k = corner == 0u || corner == 3u ? float2(0.0, 0.0) : corner == 1u ? float2(1.0, 0.0)
                    : corner == 5u ? float2(0.0, 1.0) : float2(1.0, 1.0);        // x: along the blade, y: from before to after
                float4 ends = k.y > 0.5 ? b : a;
                float2 across = normalize(ends.zw - ends.xy).yx * float2(-1.0, 1.0);
                across *= dot(b.xy + b.zw - a.xy - a.zw, across) < 0.0 ? -1.0 : 1.0;
                float2 at = (lerp(ends.xy, ends.zw, k.x) + across * (k.y > 0.5 ? t.z : -t.z) - _RainWipeArea.xy) * _RainWipeArea.zw;
                v2w o;
                float y = at.y * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                y = -y;
                #endif
                o.pos = float4(at.x * 2.0 - 1.0, y, 0.5, 1.0);
                float2 off = k.y > 0.5 ? h.zw : h.xy;
                o.is = float3(k.y > 0.5 ? t.y : t.x, k.x, k.x > 0.5 ? off.y : off.x);
                return o;
            }
            float4 fragWiped(v2w i) : SV_Target { return float4(i.is, 1.0); }
            ENDCG
        }

        // Pass 30: the water on that glass (WiperSim), as pass 2 draws the tile's, but once each and turned to the way it runs:
        // drops, the tracks they leave, and the ridge ahead of the rubber.
        Pass
        {
            Name "WipedWater"
            ZWrite Off
            ZTest Always
            Cull Off
            BlendOp Max
            Blend One One
            CGPROGRAM
            #pragma vertex vertOwn
            #pragma fragment fragOwn
            #pragma target 4.5
            StructuredBuffer<float4> _RainWipeBuf;      // three each, as WiperSim.Fill has them
            Texture2D<float4> _RainWiped;               // this patch's _RainWipeMap
            float4 _RainWipeArea, _RainWipeNow;         // Now: the blade's ends as the picture has them
            float4 _RainWipeFlow;                       // xy: the way the water runs, z: the moment the simulation is at, w: half the rubber's width (m)
            struct v2o { float4 pos : SV_POSITION; float4 d : TEXCOORD0; nointerpolation float4 a : TEXCOORD1; nointerpolation float4 b : TEXCOORD2; nointerpolation float4 c : TEXCOORD3; };

            v2o vertOwn(uint vid : SV_VertexID)
            {
                uint n = vid / 6u, corner = vid - n * 6u;
                v2o o;
                o.a = _RainWipeBuf[n * 3u];
                o.b = _RainWipeBuf[n * 3u + 1u];
                o.c = _RainWipeBuf[n * 3u + 2u];
                float2 k = corner == 0u || corner == 3u ? float2(-1.0, -1.0) : corner == 1u ? float2(1.0, -1.0)
                    : corner == 5u ? float2(-1.0, 1.0) : float2(1.0, 1.0);
                float2 p, d, f = _RainWipeFlow.xy;
                if (o.c.w > 0.0)
                {
                    float2 local = float2(k.x * o.a.z, k.y > 0.0 ? o.a.z : -o.a.z * o.a.w) * (1.3 + 0.5 * length(o.c.xy));
                    p = o.a.xy + float2(f.y, -f.x) * local.x + f * local.y;
                    d = float2(local.x / o.a.z, local.y > 0.0 ? local.y / o.a.z : local.y / (o.a.z * o.a.w));
                }
                else if (o.c.w > -1.5)
                {
                    float2 u = o.a.zw - o.a.xy;
                    u = dot(u, u) > 1e-14 ? normalize(u) : float2(0.0, 1.0);
                    p = (k.y > 0.0 ? o.a.zw : o.a.xy) + (u * k.y + float2(-u.y, u.x) * k.x) * o.b.x;
                    d = p;
                }
                else
                {
                    float2 u = _RainWipeNow.zw - _RainWipeNow.xy;
                    d = float2(lerp(o.a.x, o.a.y, k.y * 0.5 + 0.5), (k.x * 0.5 + 0.5) * max(o.a.z, o.a.w) * 2.6);
                    p = _RainWipeNow.xy + u * d.x + normalize(float2(-u.y, u.x)) * o.b.x * (_RainWipeFlow.w + d.y);
                }
                float2 at = (p - _RainWipeArea.xy) * _RainWipeArea.zw;
                o.d = float4(d, at);
                float y = at.y * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                y = -y;
                #endif
                o.pos = float4(at.x * 2.0 - 1.0, y, 0.5, 1.0);
                return o;
            }

            float4 fragOwn(v2o i) : SV_Target
            {
                if (i.c.w < -1.5)
                {
                    // Water in front of a blade stands in lumps.
                    float w = max(lerp(i.a.z, i.a.w, saturate((i.d.x - i.a.x) / max(i.a.y - i.a.x, 1e-6))), 1e-5) * (0.85 + 0.4 * Noise(float2(i.d.x * 95.0, 3.0)));
                    float x = i.d.y / w - 1.0, high = 1.0 - x * x;
                    clip(high);
                    return float4(high, w * 1000.0, 0.0, 0.0);
                }
                // The blade is ahead of the simulation: what it has gone over since is gone.
                float2 size;
                _RainWiped.GetDimensions(size.x, size.y);
                float4 swept = _RainWiped.Load(int3(int2(i.d.zw * size), 0));
                clip(swept.w > 0.5 && swept.x > _RainWipeFlow.z + 1e-4 ? -1.0 : 1.0);
                if (i.c.w < 0.0)
                {
                    float2 along = i.a.zw - i.a.xy, d = i.d.xy - i.a.xy;
                    d -= along * saturate(dot(d, along) / max(dot(along, along), 1e-12));
                    float wet = (1.0 - dot(d, d) / (i.b.x * i.b.x)) * i.b.y;
                    float h = wet - (1.0 - wet) * 1.5 * Noise(i.d.xy * 520.0);
                    clip(min(wet - 0.02, h));
                    return float4(h * 0.9, 0.8, 0.0, 0.0);
                }
                return Dome(i.d.xy, i.a.z, i.b, i.c);
            }
            ENDCG
        }

        // Water a turning rotor throws about (RotorRain; Reference/ROTOR_LOOK.md), found by its name. Three things, by _RainRotorDraw.x:
        // 0: spray its outwash tears off wet ground; 1: standing water flung off the blades as they start or stop; 2: the thin vapour
        // trails of the blade tips in wet air. Nothing is kept from frame to frame: each bit is worked out from its number and the time.
        Pass
        {
            Name "Rotor"
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha, Zero One
            CGPROGRAM
            #pragma vertex vertRotor
            #pragma fragment fragRotor
            #pragma target 4.5
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4x4 _RainViewInv;
            float4 _RainViewEye;        // xyz: camera (local)
            float4 _RainViewSize;       // zw: one over the target's size (pixels)
            float4 _RainColor;
            float4 _RainRotorDraw;      // x: what, y: which rotor, z: how much (0..1), w: time (s)
            float4 _RainRotorSpin;      // x: where a blade is (radians from Side), y: turning (radians a second), z: how many blades, w: how far the tips ride over the hub (m)
            float4 _RainRotorSide;      // xyz: from the hub, square to the shaft, w: shutter (s)
            float4 _RainRotorWind;      // xyz: the wind, w: drops drawn so many times their size
            float4 _RainRotorLand[2];   // the ground's height (local) at 1.6 radii, eight ways round
            float4 _RainRotorSoak[2];   // how wet it is there: 0 water, a hole or dry, 1 wet tarmac
            float4 _RainRotorTrail;     // x: how long a trail lasts (turns), y: how plain, z: how thick (m)

            struct v2t { float4 pos : SV_POSITION; float4 q : TEXCOORD0; nointerpolation float4 info : TEXCOORD1; nointerpolation float3 lit : TEXCOORD2; };

            float3 Round(float turn, float3 U) { float3 S = _RainRotorSide.xyz; return S * cos(turn) + cross(U, S) * sin(turn); }

            // Where on the trail it is, so many turns behind the blade: it narrows and sinks as measured wakes do (Landgrebe).
            float3 Trail(float turns, float blade, int i)
            {
                float3 U = _RainRotorUp[i].xyz;
                float every = 1.0 / _RainRotorSpin.z, second = 6.2832 / max(abs(_RainRotorSpin.y), 0.1), a = turns * second;
                float sinks = _RainRotorUp[i].w * second * (0.3 * min(turns, every) + 1.25 * max(turns - every, 0.0));
                float3 e = Round(_RainRotorSpin.x + (blade * every - turns * sign(_RainRotorSpin.y)) * 6.2832, U);
                return _RainRotorHub[i].xyz + (_RainRotorWind.xyz - _RainRotorMove[i].xyz) * a + e * (_RainRotorHub[i].w * (0.79 + 0.21 * exp(-1.9 * turns))) + U * (_RainRotorSpin.w - sinks);
            }

            v2t vertRotor(uint vid : SV_VertexID)
            {
                v2t o;
                o.pos = float4(0.0, 0.0, -2.0, 1.0); o.q = 0.0; o.info = 0.0; o.lit = 0.0;
                uint id = vid / 6u, corner = vid - id * 6u;
                float2 k = corner == 0u || corner == 3u ? float2(-1.0, -1.0) : corner == 1u ? float2(1.0, -1.0) : corner == 5u ? float2(-1.0, 1.0) : float2(1.0, 1.0);
                int i = (int)_RainRotorDraw.y, what = (int)_RainRotorDraw.x;
                float3 eye = _RainViewEye.xyz, hub = _RainRotorHub[i].xyz, U = _RainRotorUp[i].xyz;
                float R = _RainRotorHub[i].w, time = _RainRotorDraw.w, pixel = 2.0 / (_ScreenParams.y * abs(UNITY_MATRIX_P[1][1]));       // a pixel's size a metre off

                if (what == 2)
                {
                    const float Many = 30.0;                                       // stretches of each trail
                    float blade = floor(id / Many), n = id - blade * Many, t = (n + (k.y > 0.0 ? 1.0 : 0.0)) / Many * _RainRotorTrail.x;
                    float3 p = Trail(t, blade, i), q = Trail(t + 0.004, blade, i);
                    float3 look = p - eye; float far = max(length(look), 0.1); look /= far;
                    float3 side = normalize(cross(q - p, look));
                    // It has a thickness, sinks while the shutter is open, and is never under a pixel wide: paler for it.
                    float thick = _RainRotorTrail.z * sqrt(1.0 + 4.0 * t), smear = abs(dot(side, U)) * _RainRotorUp[i].w * _RainRotorSide.w;
                    float w = max(sqrt(thick * thick + smear * smear * 0.25), far * pixel * 0.8);
                    p += side * (k.x * w);
                    o.pos = mul(UNITY_MATRIX_VP, float4(p, 1.0));
                    float left = 1.0 - t / _RainRotorTrail.x, when = time - t * 6.2832 / max(abs(_RainRotorSpin.y), 0.1);
                    float patchy = smoothstep(0.35, 0.8, Noise(float2(when * 14.0, blade * 7.3 + i * 3.1)) * 0.65 + Noise(float2(when * 55.0, blade * 3.7)) * 0.35);
                    float a = _RainRotorTrail.y * _RainRotorDraw.z * patchy * left * smoothstep(0.0, 0.03, t) * thick / w * smoothstep(1.5, 4.0, far);
                    o.q = float4(k, a, 0.0);
                    o.info = float4(2.0, 0.0, 0.0, 0.0);
                    o.lit = n < 1.0 || n > Many - 2.0 ? 0.0 : Lamplight(p) * 0.3;
                    return o;
                }

                float3 h = hash33(float3((float)(id % 4096u) + 0.5, (float)(id / 4096u) + 3.5 + i, 2.3 + what));
                float T = what == 0 ? lerp(1.1, 2.0, h.x) : 1.3, x = time / T + h.y * 61.0, turn = floor(x), a = (x - turn) * T;       // how old it is (s)
                float3 g = hash33(float3((float)id * 0.731 + 0.5, fmod(turn, 997.0) + 0.5, 7.7 + i)), g2 = hash33(g * 311.0 + 1.7);

                if (what == 1)
                {
                    // Off a blade, more of it further out, along the blade's way and somewhat outwards; the air soon stops it, small drops first.
                    if (h.z > _RainRotorDraw.z) return o;
                    float w = abs(_RainRotorSpin.y), r = R * sqrt(lerp(0.12, 1.0, g.y)), v0 = w * r;
                    float3 e = Round(_RainRotorSpin.x + floor(g.x * _RainRotorSpin.z) / _RainRotorSpin.z * 6.2832 - _RainRotorSpin.y * a, U);
                    float3 way = normalize(cross(U, e) * sign(_RainRotorSpin.y) + e * (0.15 + 0.3 * g.z));
                    float mm = clamp(713.0 / max(v0 * v0, 1.0) * lerp(0.6, 1.2, g2.x), 0.25, 3.2), L = 2.17 * mm, vt = 9.65 - 10.3 * exp(-0.6 * max(mm, 0.3)), s = 1.0 + v0 * a / L;
                    float sink = vt * vt / 9.81 * log(cosh(min(9.81 * a / vt, 20.0))), washed = _RainRotorUp[i].w * 0.8 * a * saturate(a * 2.0);
                    float3 p = hub - _RainRotorMove[i].xyz * a + e * r + U * (_RainRotorSpin.w * r * r / (R * R) - washed) + way * (L * log(s)) - float3(0.0, sink, 0.0)
                        + _RainRotorMove[i].xyz * (L * (1.0 - 1.0 / s) / max(v0, 1.0)) + _RainRotorWind.xyz * (a * saturate(a));
                    float3 moves = way * (v0 / s) - float3(0.0, vt * tanh(9.81 * a / vt), 0.0) - U * _RainRotorUp[i].w * 0.8 * saturate(a * 2.0);
                    float far = distance(p, eye);
                    if (p.y < _RainRotorMove[i].w || far < 0.6) return o;
                    float3 tail = -moves * _RainRotorSide.w, look = (p - eye) / far;
                    float real = mm * 0.0005 * _RainRotorWind.w, rad = max(real, far * pixel * 0.55);
                    float3 up = tail - look * dot(tail, look); float len = length(up); up = len > 1e-5 ? up / len : normalize(cross(look, float3(1.0, 0.0, 0.01)));
                    float3 at = p + tail * 0.5 + cross(look, up) * (k.x * rad) + up * (k.y * (len * 0.5 + rad));
                    o.pos = mul(UNITY_MATRIX_VP, float4(at, 1.0));
                    o.q = float4(k, 0.75 * real / rad * pow(2.0 * rad / (2.0 * rad + len), 0.35) * smoothstep(60.0, 30.0, v0) * smoothstep(0.0, 0.05, a) * smoothstep(1.3, 1.0, a) * smoothstep(60.0, 25.0, far), 0.0);
                    o.info = float4(1.0, 0.0, 0.0, 0.0);
                    o.lit = Lamplight(p) * 0.5;
                    return o;
                }

                // Spray off wet ground: torn up from under the edge of the disc outwards, carried off along the ground in gusts.
                float around = g.x * 6.2832, F = _RainRotorLean[i].w;
                float2 e2 = float2(cos(around), sin(around));
                float high = clamp((hub.y - _RainRotorMove[i].w) / R, 0.05, 6.0), r0 = lerp(0.85, 2.0, g.y * g.y * 0.4 + g.y * 0.6), r1 = sqrt(r0 * r0 + 2.0 * 1.45 * 0.55 * F / R * a);
                bool beads = h.z < 0.3;
                float sector = around / 6.2832 * 8.0, f = frac(sector); int s0 = (int)sector % 8, s1 = (s0 + 1) % 8;
                float land = lerp(_RainRotorLand[s0 / 4][s0 % 4], _RainRotorLand[s1 / 4][s1 % 4], f), soak = lerp(_RainRotorSoak[s0 / 4][s0 % 4], _RainRotorSoak[s1 / 4][s1 % 4], f);
                float2 mid = hub.xz + _RainRotorLean[i].xz * (high * R) + (_RainRotorWind.xz * 0.5 - _RainRotorMove[i].xz) * a;
                float size = R * (beads ? lerp(0.03, 0.06, g2.x) : lerp(0.05, 0.10, g2.x)) + a * (beads ? 0.35 : 1.1);
                float lift = beads ? 0.1 + 0.5 * g2.y * a : size * 0.45 + (r1 - 0.8) * R * 0.09 * g2.y * g2.y;
                float3 p = float3(mid.x + e2.x * r1 * R, lerp(_RainRotorMove[i].w, land, min(r1 / 1.6, 2.0)) + lift, mid.y + e2.y * r1 * R);
                float3 look = p - eye; float far = max(length(look), 0.05); look /= far;
                float3 out_ = float3(e2.x, 0.06, e2.y), way = out_ - look * dot(out_, look); float seen = length(way);
                way = seen > 0.05 ? way / seen : normalize(cross(look, float3(0.3, 0.1, 1.0)));
                float open = saturate(_RainRotorSide.w / 0.006), stretch = 1.0 + seen * (beads ? 2.6 * open : 0.9);
                // The torn-off rings of the wake go over the ground as gusts: ragged, never a ring.
                float born = time - a, gust = smoothstep(0.28, 0.72, Noise(e2 * 2.3 + born * 1.1 + i * 9.0) * 0.6 + Noise(e2 * 6.1 - born * 2.7) * 0.4);
                float t = a / T, alpha = 0.32 * _RainRotorDraw.z * soak * gust * saturate(t * 7.0) * (1.0 - t) * smoothstep(beads ? 8.0 : 1.5, beads ? 22.0 : 6.0, far) * (1.0 - smoothstep(170.0, 230.0, far));
                if (alpha < 0.002) return o;
                o.pos = mul(UNITY_MATRIX_VP, float4(p + (way * (k.y * stretch) + cross(way, look) * k.x) * size, 1.0));
                o.q = float4(k, alpha, stretch);
                o.info = float4(0.0, g2.z * 64.0, t, beads ? -size : size);
                return o;
            }

            float4 fragRotor(v2t i) : SV_Target
            {
                float2 k = i.q.xy;
                if (i.info.x > 1.5) { float a = 1.0 - k.x * k.x; return float4(_RainColor.rgb * 0.95 + i.lit, saturate(i.q.z * a * a)); }
                if (i.info.x > 0.5) return float4(_RainColor.rgb + i.lit, saturate(i.q.z * (1.0 - k.x * k.x) * (1.0 - k.y * k.y * 0.8)));
                float body = saturate(1.0 - dot(k, k));
                if (body * i.q.z < 0.006) discard;
                float2 p = float2(k.x, k.y * i.q.w) + i.info.y * 7.3;
                float big = Noise(p * 1.9 + i.info.z), small = Noise(p * 4.7 - i.info.z * 2.0), puff = big * 0.6 + small * 0.4, a;
                if (i.info.w < 0.0) a = body * body * smoothstep(0.35, 1.0, Noise(float2(k.x * 4.0, k.y * i.q.w * 2.0) + i.info.y * 11.0) + puff * 0.3);
                else a = body * saturate(1.2 - dot(k, k) * (3.6 - 3.4 * big - 1.2 * small)) * smoothstep(0.2, 0.75, puff + body * 0.2);      // torn by the gusts, not a ball
                float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(i.pos.xy * _RainViewSize.zw, 0.0, 0.0));
                float2 n = i.pos.xy * _RainViewSize.zw * 2.0 - 1.0;
                #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
                #endif
                float4 b = mul(_RainViewInv, float4(n, raw, 1.0));
                #if defined(UNITY_REVERSED_Z)
                float behind = raw <= 0.0 ? 1e6 : 1.0 / b.w;
                #else
                float behind = raw >= 1.0 ? 1e6 : 1.0 / b.w;
                #endif
                a *= i.q.z * saturate((behind - i.pos.w) / (0.1 + abs(i.info.w) * 0.4));
                if (a < 0.002) discard;
                // Metres wide, and a lamp's beam may cross only a part of it: lit where each bit of it is.
                float3 lit = _RainLamps > 0.5 ? Lamplight(_RainViewEye.xyz + (b.xyz - _RainViewEye.xyz * b.w) * i.pos.w) * 0.18 : 0.0;
                return float4(_RainColor.rgb * 0.92 + lit, saturate(a));
            }
            ENDCG
        }

        // The drops that fall off aircraft (Drips, BodyRunoff). Each entry is one drop that let go, or a stretch of twelve off a
        // string of water: where, when and how it left and the air it fell into. All the rest follows from the time: its fall, the
        // small ones that broke off its neck, its smear, and the flick of water where it lands. Bodies of water as in pass Drops.
        // A drop is a few millimetres: seen from more than some 10 m nothing is left of it but a faint veil, as in photographs.
        Pass
        {
            Name "Drips"
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vertDrip
            #pragma fragment fragDrip
            #pragma target 4.5

            StructuredBuffer<float4> _RainLet;   // four per entry: place (xyz), time; velocity (xyz), radius (m); air (xyz), its hold (s); seconds of fall, how many (.5: it lands), over how long (s), strength
            float4 _RainLetFrom;                 // x: the first entry, y: time (s), z: room for so many, w: drawn so many times their size
            float4 _RainLetSeen;                 // xyz: the camera's motion (m/s), w: exposure (s)
            float4 _RainDropEye;                 // xyz: camera, w: 1 when the picture is drawn upside down
            float4 _RainColor;
            float _RainGroundWet;
            sampler2D _RainDropScene;

            struct v2d
            {
                float4 pos : SV_POSITION;
                float3 ray : TEXCOORD0;                         // from the camera; a splash: its own -1..1 twice, and which kind
                nointerpolation float4 head : TEXCOORD1;        // the drop's low end (from the camera), radius (m); a splash: 0
                nointerpolation float4 tail : TEXCOORD2;        // from there to its high end, opacity
                nointerpolation float4 lit : TEXCOORD3;         // the lamps on it, w: a pixel's size there (m)
                nointerpolation float2 flat_ : TEXCOORD4;       // its height over its width, how old a splash is (0..1)
            };

            // Reference/DRIP_LOOK.md: how often a drop has a first and a second small one behind it, and their size against its own.
            static const float SmallOne = 0.5, SmallTwo = 0.15, SmallLeast = 0.05, SmallMost = 0.20;
            static const float FadesFrom = 7.0, FadesTo = 12.0;        // metres
            static const float Smears = 1.0;       // 1: a streak is as faint as the exposure makes it; less: fuller than in truth

            v2d vertDrip(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                v2d o;
                o.pos = float4(0.0, 0.0, -2.0, 1.0);
                o.ray = 0.0; o.head = 0.0; o.tail = 0.0; o.lit = 0.0; o.flat_ = 1.0;
                uint slot = vid / 6u, corner = vid - slot * 6u, at = ((iid + (uint)_RainLetFrom.x) % (uint)_RainLetFrom.z) * 4u;
                float4 a = _RainLet[at], b = _RainLet[at + 1u], c = _RainLet[at + 2u], d = _RainLet[at + 3u];
                float many = floor(d.y), age = _RainLetFrom.y - a.w;
                bool lands = d.y > many, single = many < 1.5, ring = slot == 12u;
                float3 from = a.xyz, v = b.xyz;
                float3 h = hash33(float3(frac(a.w) * 913.0, frac(a.x * 7.0) * 271.0 + (float)slot, frac(a.z * 7.0) * 337.0));
                float r = b.w;
                if (single && !ring)
                {
                    // The drop itself, and now and then one or two small ones off its neck, close behind.
                    if (slot > 2u || (slot > 0u && h.x > (slot == 1u ? SmallOne : SmallTwo))) return o;
                    if (slot > 0u) { r *= lerp(SmallLeast, SmallMost, h.y * h.y); age -= 0.008 + 0.012 * h.z; v += (h - 0.5) * 0.12; }
                }
                else if (!ring)
                {
                    float late = ((float)slot + 0.7 * h.x) / many * d.z;
                    age -= late;
                    from += b.xyz * float3(1.0, 0.0, 1.0) * late;           // the place has gone on meanwhile
                    r *= lerp(0.65, 1.2, h.y) * (h.z > 0.8 ? 0.4 : 1.0);
                    v += (h.zxy - 0.5) * float3(0.17, 0.35, 0.17);
                }
                if (age < 0.0) return o;
                float2 k = corner == 0u || corner == 3u ? float2(-1.0, -1.0) : corner == 1u ? float2(1.0, -1.0) : corner == 5u ? float2(-1.0, 1.0) : float2(1.0, 1.0);
                float3 ends = c.xyz - float3(0.0, 9.81 * c.w, 0.0);
                float t = min(age, d.x), e = exp(-t / c.w);
                float3 p = from + ends * t + c.w * (v - ends) * (1.0 - e) - _RainDropEye.xyz;
                float dist = length(p);
                float4 clip = mul(UNITY_MATRIX_VP, float4(_RainDropEye.xyz + p, 1.0));
                if (dist < 0.15 || dist > FadesTo || clip.w < 0.05) return o;
                float pixel = clip.w * 2.0 / (_ScreenParams.y * abs(UNITY_MATRIX_P[1][1]));
                float shows = d.w * (1.0 - smoothstep(FadesFrom, FadesTo, dist));

                if (age >= d.x)
                {
                    // Landed: a flick of water, a few hundredths of a second, and on wet ground a ring running out from it.
                    float late = age - d.x, lasts = ring ? 0.30 : 0.055;
                    if (!lands || late > lasts || (ring && _RainGroundWet < 0.05) || r < 0.0009 || dist > 18.0) return o;
                    float q = late / lasts, big = r / 0.0023;
                    float near = 1.0 - smoothstep(9.0, 18.0, dist);
                    float3 world = _RainDropEye.xyz + p, side = normalize(cross(float3(0.0, 1.0, 0.0), p) + float3(1e-5, 0.0, 0.0));
                    if (ring) world += float3(k.x, 0.0, k.y) * big * (0.016 + 0.40 * late) + float3(0.0, 0.004, 0.0);
                    else world += side * k.x * big * (0.010 + 0.016 * q) + float3(0.0, (k.y * 0.5 + 0.5) * big * lerp(0.008, 0.016, h.y) * (0.35 + 1.3 * q * (1.6 - q)), 0.0);
                    o.pos = mul(UNITY_MATRIX_VP, float4(world, 1.0));
                    o.ray = float3(k, ring ? 1.0 : 0.0);
                    o.tail.w = shows * near * (ring ? 0.025 * _RainGroundWet * smoothstep(0.0, 0.1, q) : 0.30) * saturate(0.012 * big / pixel);
                    o.lit.rgb = o.tail.w > 0.002 ? Lamplight(world) * 0.5 : 0.0;
                    o.flat_ = float2(h.x, q);
                    return o;
                }
                if (ring) return o;

                float3 moves = ends + (v - ends) * e - _RainLetSeen.xyz, tail = -moves * min(_RainLetSeen.w, age);
                float real = r * lerp(1.0, _RainLetFrom.w, smoothstep(0.0, 0.05, age));
                r = max(real, pixel * 0.55);
                float thin = real / r;
                float3 mid = p + tail * 0.5, look = normalize(mid);
                float3 up = tail - look * dot(tail, look);
                float shown = length(up);
                up = shown > 1e-5 ? up / shown : normalize(cross(look, float3(1.0, 0.0, 0.01)));
                float3 side = cross(look, up);
                float grow = r * 1.15 + pixel;
                o.pos = mul(UNITY_MATRIX_VP, float4(_RainDropEye.xyz + mid + side * k.x * grow + up * k.y * (shown * 0.55 + grow), 1.0));
                o.ray = mid + side * k.x * grow + up * k.y * (shown * 0.55 + grow);
                o.head = float4(p, r);
                // Let go round, then flat, then long, trembling at its own pace, and flattened by the air as it speeds up.
                float mm = real * 2000.0;
                o.flat_.x = 1.0 + 0.25 * exp(-age * 2.0) * cos(age * 2160.0 / pow(max(mm, 1.0), 1.5) + 1.5) - 0.03 * mm * (1.0 - e);
                o.flat_.x = clamp(o.flat_.x, 0.6, 1.5);
                // Smeared over a length it covers each spot for a share of the exposure only. A lamp's light in it is stronger than any picture shows: the eye sees that whole.
                float share = 2.0 * r / (2.0 * r + length(tail)), smear = pow(share, Smears);
                o.tail = float4(tail, shows * smear * thin * thin * 0.9);
                o.lit = float4(o.tail.w > 0.002 ? Lamplight(_RainDropEye.xyz + p) * 0.5 * pow(share, 0.5 - Smears) : 0.0, pixel);
                return o;
            }

            // What lies in a direction: the picture where that has it, else the sky's light above and dark ground below.
            float3 Beyond(float3 dir, float level)
            {
                float4 h = mul(UNITY_MATRIX_VP, float4(_RainDropEye.xyz + dir * 200.0, 1.0));
                float2 u = h.xy / max(h.w, 1e-3) * 0.5;
                if (_RainDropEye.w > 0.5) u.y = -u.y;
                u += 0.5;
                // Past its edge the picture's edge goes on, ever more blurred, and gives way to the sky over some 40 degrees: no window in the drop.
                float2 out2 = max(abs(u - 0.5) - 0.5, 0.0) * 2.0 / abs(float2(UNITY_MATRIX_P[0][0], UNITY_MATRIX_P[1][1]));
                float past = length(out2), has = h.w > 0.0 ? 1.0 - smoothstep(0.0, 0.8, past) : 0.0;
                level = min(level + 6.0 * smoothstep(0.0, 0.12, past), 7.0);
                float3 around = _RainColor.rgb * lerp(0.22, 1.0, smoothstep(-0.12, 0.2, dir.y));
                return has > 0.0 ? lerp(around, tex2Dlod(_RainDropScene, float4(saturate(u), 0.0, level)).rgb, has) : around;
            }

            float4 fragDrip(v2d i) : SV_Target
            {
                if (i.tail.w <= 0.002) discard;
                if (i.head.w <= 0.0)
                {
                    float a;
                    if (i.ray.z > 0.5) { float d_ = length(i.ray.xy); a = (1.0 - smoothstep(0.0, 0.16, abs(d_ - 0.82))) * (1.0 - i.flat_.y); }
                    else
                    {
                        // Uneven spikes of water, leaning outwards, thinning at the top.
                        float x = i.ray.x, y = i.ray.y * 0.5 + 0.5, jag = 0.55 + 0.45 * Noise(float2(x * 4.0 + i.flat_.x * 50.0, i.flat_.x * 17.0));
                        a = (1.0 - smoothstep(0.0, 0.35, abs(abs(x) - y * 0.6 - 0.15))) * (1.0 - smoothstep(jag * 0.5, jag, y)) * (1.0 - i.flat_.y * i.flat_.y);
                    }
                    return float4(_RainColor.rgb + i.lit.rgb, a * i.tail.w);
                }
                float3 d = normalize(i.ray), real = d;
                float3 a = i.head.xyz, b = i.tail.xyz;
                float tall = 1.0 / i.flat_.x;
                a.y *= tall; b.y *= tall; d.y *= tall; d = normalize(d);
                float bb = dot(b, b), bd = dot(b, d), ad = dot(a, d), ab = dot(a, b), den = bb - bd * bd;
                float s = bb > 1e-10 && den > 1e-10 ? saturate((bd * ad - ab) / den) : 0.0;
                float3 q = a + b * s;
                q -= d * dot(q, d);
                float r = i.head.w, off = length(q), pixel = i.lit.w, cover = saturate((r - off) / pixel + 0.5);
                if (cover <= 0.0) discard;
                // In motion it is not a longer body of glass: each spot sees the round drop go by. What lies across its path stays where it is,
                // what lies along it runs together, and the ends are passed for a part of the exposure only.
                float run = sqrt(max(den, 0.0)), smeared = saturate(run / (2.0 * r) - 0.4), ends = 1.0;
                float3 across = run > 1e-5 ? cross(d, b) / run : 0.0;
                float u = clamp(-dot(q, across) / r, -0.985, 0.985);
                if (smeared > 0.0)
                {
                    float mid = (bd * ad - ab) / den, chord = sqrt(1.0 - u * u) * r / run;
                    ends = lerp(1.0, saturate((min(mid + chord, 1.0) - max(mid - chord, 0.0)) / min(2.0 * chord, 1.0)), smeared);
                }
                q = lerp(q, -across * u * r, smeared);
                float x = min(length(q) / r, 0.985);
                float3 n = -q / max(length(q), 1e-7) * x - d * sqrt(1.0 - x * x);
                n.y *= tall;
                n = normalize(n);
                d = real;
                float3 in1 = refract(d, n, 1.0 / 1.33), n2 = normalize(n + in1 * 2.0 * dot(-n, in1)), out_ = refract(in1, -n2, 1.33);
                if (dot(out_, out_) < 0.5) out_ = reflect(in1, -n2);
                float level = clamp(log2(_ScreenParams.x * 0.4 * pixel / r), 0.0, 7.0);
                float fresnel = 0.02 + 0.98 * pow(1.0 - saturate(dot(-d, n)), 5.0);
                float3 colour = lerp(Beyond(out_, level), Beyond(reflect(d, n), level + 1.0), fresnel) * lerp(1.0, 0.55, smoothstep(0.78, 0.98, x));
                float3 half1 = normalize(float3(0.25, 1.0, 0.15) - d), half2 = normalize(float3(-0.3, -1.1, -0.15) - d);
                float line1 = (u - dot(half1, across)) / 0.13, line2 = (u - dot(half2, across)) / 0.27;
                float glint = lerp(pow(saturate(dot(n, half1)), 60.0), 0.12 * exp(-line1 * line1), smeared);
                colour += _RainColor.rgb * glint;
                colour += _RainSunColor.rgb * pow(saturate(dot(reflect(d, n), _RainSun.xyz)), 200.0) * _RainSun.w * 4.0;
                float big = saturate(r / pixel - 0.6);
                colour = lerp(_RainColor.rgb * 0.8, colour, 0.35 + 0.65 * big);
                float cross_ = lerp(pow(saturate(dot(n, half2)), 14.0), 0.25 * exp(-line2 * line2), smeared);
                colour += i.lit.rgb * lerp(1.0, lerp(0.12, 0.02, smeared) + 9.0 * glint + 0.9 * cross_, saturate(r / pixel * 0.4 - 0.5));
                return float4(max(colour, 0.0), saturate(i.tail.w * cover * ends));
            }
            ENDCG
        }

        // The water that hangs from an aircraft: a bead that swells, stretches and is left short when its drop has gone, or, where
        // much comes, the short thread that breaks into drops below. Turned round its own axis, which the wind leans over.
        Pass
        {
            Name "Hanging"
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vertHang
            #pragma fragment fragHang
            #pragma target 4.5

            StructuredBuffer<float4> _RainHang;  // three per place: where it hangs (xyz), its size against those below; the way it hangs (xyz), length of its thread (m), 0: a bead; how full (0..1; 1 more under a belly), trembling (4 and more: its neck, 0 to 1), its own number, strength
            float4 _RainLetFrom;                 // y: time (s)
            float4 _RainDropEye;
            float4 _RainColor;
            sampler2D _RainDropScene;

            struct v2h
            {
                float4 pos : SV_POSITION;
                float3 ray : TEXCOORD0;                         // from the camera
                float2 q : TEXCOORD1;                           // across (m), down along it (0 at the skin, 1 at its end)
                nointerpolation float4 axis : TEXCOORD2;        // the way it hangs, its length (m)
                nointerpolation float4 is : TEXCOORD3;          // widest radius (m), how full, 0 off an edge, 1 under a belly, 2 a thread, its own number
                nointerpolation float4 lit : TEXCOORD4;         // the lamps on it, a pixel's size there (m)
                nointerpolation float3 fade : TEXCOORD5;        // opacity, its neck (0: none yet), its length in the outlines' mm
            };

            // The outlines of a drop at rest, worked out from surface tension against weight (Reference/drip_sim.py): its radius in mm
            // from the skin to the tip in eight steps, empty to full in quarters; and how long it is.
            static const float Edge[45] = { 2.00, 1.89, 1.77, 1.63, 1.48, 1.29, 1.07, 0.76, 0.0,  2.00, 1.97, 1.92, 1.83, 1.71, 1.54, 1.31, 0.96, 0.0,
                2.00, 2.07, 2.09, 2.08, 2.01, 1.87, 1.62, 1.22, 0.0,  2.00, 2.08, 2.15, 2.19, 2.18, 2.07, 1.84, 1.40, 0.0,  2.00, 1.85, 1.88, 2.00, 2.12, 2.15, 2.01, 1.60, 0.0 };
            static const float Belly[45] = { 1.60, 1.55, 1.48, 1.39, 1.28, 1.14, 0.96, 0.69, 0.0,  2.50, 2.42, 2.31, 2.17, 2.00, 1.79, 1.50, 1.09, 0.0,
                3.05, 2.94, 2.81, 2.65, 2.45, 2.19, 1.85, 1.35, 0.0,  3.30, 3.17, 3.04, 2.87, 2.67, 2.41, 2.05, 1.51, 0.0,  3.16, 3.02, 2.92, 2.82, 2.70, 2.51, 2.19, 1.65, 0.0 };
            static const float Long[10] = { 0.7, 2.2, 3.5, 4.6, 6.5,  1.2, 2.2, 3.1, 3.9, 5.4 };

            v2h vertHang(uint vid : SV_VertexID)
            {
                v2h o;
                uint id = vid / 6u, corner = vid - id * 6u;
                float4 a = _RainHang[id * 3u], b = _RainHang[id * 3u + 1u], c = _RainHang[id * 3u + 2u];
                bool thread = b.w > 0.0;
                float belly = floor(c.x), full = frac(c.x), step_ = full * 4.0;
                uint quarter = min((uint)step_, 3u), of = quarter + (belly > 0.5 ? 5u : 0u);
                float neck = c.y > 3.0 ? c.y - 4.0 : 0.0;
                if (c.y > 3.0) c.y = 0.0;
                float wide = thread ? 0.0014 : (belly > 0.5 ? 3.3 : 2.19) * 0.001 * a.w, tall = thread ? b.w : lerp(Long[of], Long[of + 1u], step_ - (float)quarter) * 0.001 * a.w * (1.0 + c.y);
                if (neck > 0.0) { tall += 0.0054 * a.w * pow(neck, 1.6); wide = (belly > 0.5 ? 3.3 : 2.6) * 0.001 * a.w; }
                if (thread) tall *= 0.8 + 0.4 * Noise(float2(_RainLetFrom.y * 23.0, c.z * 90.0));       // it breaks off now here, now there
                else wide /= sqrt(max(1.0 + c.y, 0.5));
                float3 at = a.xyz - _RainDropEye.xyz, look = normalize(at);
                float4 clip = mul(UNITY_MATRIX_VP, float4(a.xyz, 1.0));
                float pixel = max(clip.w, 0.05) * 2.0 / (_ScreenParams.y * abs(UNITY_MATRIX_P[1][1]));
                float drawn = max(wide, pixel * 0.55), long_ = max(tall, pixel * 1.1);
                float3 side = normalize(cross(b.xyz, look) + float3(1e-5, 0.0, 0.0));
                float2 k = corner == 0u || corner == 3u ? float2(-1.0, 0.0) : corner == 1u ? float2(1.0, 0.0) : corner == 5u ? float2(-1.0, 1.0) : float2(1.0, 1.0);
                float x = k.x * (drawn + pixel), y = lerp(-0.1 * long_, long_ + pixel, k.y);
                float3 p = at + side * x + b.xyz * y;
                o.pos = clip.w < 0.05 ? float4(0.0, 0.0, -2.0, 1.0) : mul(UNITY_MATRIX_VP, float4(_RainDropEye.xyz + p, 1.0));
                o.ray = p;
                o.q = float2(x, y / long_);
                o.axis = float4(b.xyz, long_);
                o.is = float4(drawn, full, thread ? 2.0 : belly, c.z);
                o.fade = float3(c.w * (wide / drawn) * (tall / long_) * (thread ? 0.7 : 1.0), neck, tall * 1000.0 / a.w);
                o.lit = float4(Lamplight(a.xyz) * 0.5, pixel);
                return o;
            }

            float3 Beyond(float3 dir, float level)
            {
                float4 h = mul(UNITY_MATRIX_VP, float4(_RainDropEye.xyz + dir * 200.0, 1.0));
                float2 u = h.xy / max(h.w, 1e-3) * 0.5;
                if (_RainDropEye.w > 0.5) u.y = -u.y;
                u += 0.5;
                // Past its edge the picture's edge goes on, ever more blurred, and gives way to the sky over some 40 degrees: no window in the drop.
                float2 out2 = max(abs(u - 0.5) - 0.5, 0.0) * 2.0 / abs(float2(UNITY_MATRIX_P[0][0], UNITY_MATRIX_P[1][1]));
                float past = length(out2), has = h.w > 0.0 ? 1.0 - smoothstep(0.0, 0.8, past) : 0.0;
                level = min(level + 6.0 * smoothstep(0.0, 0.12, past), 7.0);
                float3 around = _RainColor.rgb * lerp(0.22, 1.0, smoothstep(-0.12, 0.2, dir.y));
                return has > 0.0 ? lerp(around, tex2Dlod(_RainDropScene, float4(saturate(u), 0.0, level)).rgb, has) : around;
            }

            // Half its width at t down it (1 at the end), of the widest.
            float Wide(float t, float full, float kind, float own)
            {
                if (kind > 1.5)
                    return lerp(1.5, 0.55, smoothstep(0.0, 0.25, t)) * (1.0 + 0.45 * t * sin(t * 26.0 - _RainLetFrom.y * 190.0 + own * 40.0)) * sqrt(saturate((1.0 - t) * 9.0));
                // The tip is round: between the last two steps the square of the radius runs even, not the radius.
                float x = t * 8.0, y = full * 4.0;
                uint i = min((uint)x, 7u), j = min((uint)y, 3u) * 9u + i;
                float4 r = kind > 0.5 ? float4(Belly[j], Belly[j + 1u], Belly[j + 9u], Belly[j + 10u]) / 3.3 : float4(Edge[j], Edge[j + 1u], Edge[j + 9u], Edge[j + 10u]) / 2.19;
                r *= r;
                float2 across = lerp(r.xz, r.yw, x - (float)i);
                return sqrt(lerp(across.x, across.y, y - floor(min(y, 3.0))));
            }

            // The same while its drop is about to go: a root, the neck that thins, and the round drop under it (simulated: the neck is
            // 0.175 mm x (ms left) ^ 0.62, and wanders from 1 to 6 mm below the skin).
            float Necked(float t, float neck, float tall, float belly)
            {
                float y = t * tall, thin = 0.175 * pow(max(60.0 * (1.0 - neck), 0.0), 0.62), at = 1.0 + 4.9 * neck * neck * neck;
                float ball = belly > 0.5 ? 2.95 : lerp(2.17, 2.5, neck), mid = max(tall - ball * 1.03, at + 0.3), root = belly > 0.5 ? 3.16 : 2.0;
                thin = min(thin, root);
                float r = y < at ? lerp(root, thin, smoothstep(0.0, 1.0, y / at)) : y < mid ? lerp(thin, ball, smoothstep(0.0, 1.0, (y - at) / (mid - at)))
                    : ball * sqrt(saturate(1.0 - pow(abs(y - mid) / max(tall - mid, 0.1), 2.0)));
                return r / (belly > 0.5 ? 3.3 : 2.6);
            }

            float Half(float t, v2h i)
            {
                float rests = Wide(t, i.is.y, i.is.z, i.is.w);
                return i.fade.y > 0.0 ? lerp(rests * (i.is.z > 0.5 ? 1.0 : 2.19 / 2.6), Necked(t, i.fade.y, i.fade.z, i.is.z), smoothstep(0.0, 0.25, i.fade.y)) : rests;
            }

            float4 fragHang(v2h i) : SV_Target
            {
                float pixel = i.lit.w, t = saturate(i.q.y);
                float w = Half(t, i) * i.is.x, off = abs(i.q.x);
                float cover = saturate((w - off) / pixel + 0.5) * saturate((1.0 - i.q.y) * i.axis.w / pixel + 0.5);
                if (cover <= 0.0 || i.fade.x <= 0.002) discard;
                float x = clamp(i.q.x / max(w, 1e-5), -0.985, 0.985);
                float h0 = max(t - (i.is.z > 1.5 ? 0.03 : 0.0625), 0.0), h1 = min(t + (i.is.z > 1.5 ? 0.03 : 0.0625), 1.0);      // a step of the table: no bands
                float slope = (Half(h1, i) - Half(h0, i)) * i.is.x / ((h1 - h0) * i.axis.w);
                float3 d = normalize(i.ray), side = normalize(cross(i.axis.xyz, d) + float3(1e-5, 0.0, 0.0));
                float3 toward = normalize(-d + i.axis.xyz * dot(d, i.axis.xyz));
                float3 n = normalize(side * x + toward * sqrt(1.0 - x * x) - i.axis.xyz * clamp(slope, -4.0, 4.0));
                if (dot(n, d) > -0.05) n = normalize(n - d * (dot(n, d) + 0.05));
                float3 in1 = refract(d, n, 1.0 / 1.33), n2 = normalize(n + in1 * 2.0 * dot(-n, in1)), out_ = refract(in1, -n2, 1.33);
                if (dot(out_, out_) < 0.5) out_ = reflect(in1, -n2);
                float level = clamp(log2(_ScreenParams.x * 0.4 * pixel / i.is.x), 0.0, 7.0);
                float fresnel = 0.02 + 0.98 * pow(1.0 - saturate(dot(-d, n)), 5.0);
                float3 colour = lerp(Beyond(out_, level), Beyond(reflect(d, n), level + 1.0), fresnel) * lerp(1.0, 0.55, smoothstep(0.75, 0.98, abs(x)));
                float glint = pow(saturate(dot(n, normalize(float3(0.25, 1.0, 0.15) - d))), 60.0);
                colour += _RainColor.rgb * glint * 0.7;
                colour += _RainSunColor.rgb * pow(saturate(dot(reflect(d, n), _RainSun.xyz)), 200.0) * _RainSun.w * 4.0;
                float big = saturate(i.is.x / pixel - 0.6);
                colour = lerp(_RainColor.rgb * 0.7, colour, 0.35 + 0.65 * big);
                float cross_ = pow(saturate(dot(n, normalize(float3(-0.3, -1.1, -0.15) - d))), 14.0);
                colour += i.lit.rgb * lerp(0.6, 0.12 + 7.0 * glint + 0.9 * cross_, big);
                return float4(max(colour, 0.0), saturate(i.fade.x * cover));
            }
            ENDCG
        }

        // Pass 34: the glass from outside (pass 0 is the same from the seat). Seen from some metres off the drops are about as small as the
        // picture's dots: each dot is the mean of four places in it, or of two from close by, where they are larger (_RainFromOut: how many).
        Pass
        {
            Name "RainOutside"
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragOutside
            #pragma target 4.5
            float4 fragOutside(v2f i) : SV_Target
            {
                float3 right = ddx(i.world), down = ddy(i.world);
                float4 sum = 0.0;
                int many = _RainFromOut > 3.0 ? 4 : 2;
                [loop] for (int n = 0; n < many; n++)
                {
                    int k = many == 4 ? n : n * 3;
                    float2 off = float2(k & 1 ? 0.25 : -0.25, k & 2 ? 0.25 : -0.25) + (k == 0 || k == 3 ? 0.125 : -0.125) * float2(1.0, -1.0);
                    v2f at = i;
                    at.world += right * off.x + down * off.y;
                    at.pos.xy += off;
                    float4 c = frag(at);
                    sum += float4(c.rgb * c.a, c.a);
                }
                return float4(sum.rgb / max(sum.a, 1e-4), sum.a / many);
            }
            ENDCG
        }

        // Passes 35 and 36: how far a pane of glass is from the pilot's eye, and the next thing behind it (ScreenGlass).
        Pass
        {
            Name "PaneAway"
            ZWrite On
            ZTest LEqual
            Cull Off
            Blend Off
            CGPROGRAM
            #pragma vertex vertSeat
            #pragma fragment fragSeat
            #include "UnityCG.cginc"
            float4 _RainSeat, _RainSeatWay;
            struct v2s { float4 pos : SV_POSITION; float3 off : TEXCOORD0; };
            v2s vertSeat(float4 v : POSITION) { v2s o; o.pos = UnityObjectToClipPos(v); o.off = mul(unity_ObjectToWorld, float4(v.xyz, 1.0)).xyz - _RainSeat.xyz; return o; }
            float4 fragSeat(v2s i) : SV_Target { return dot(i.off, _RainSeatWay.xyz); }
            ENDCG
        }

        Pass
        {
            Name "PaneBehind"
            ZWrite On
            ZTest LEqual
            Cull Off
            Blend Off
            CGPROGRAM
            #pragma vertex vertSeat
            #pragma fragment fragSeat
            #pragma target 4.5
            #include "UnityCG.cginc"
            float4 _RainSeat, _RainSeatWay;
            Texture2D<float4> _RainPaneAway;
            struct v2s { float4 pos : SV_POSITION; float3 off : TEXCOORD0; };
            v2s vertSeat(float4 v : POSITION) { v2s o; o.pos = UnityObjectToClipPos(v); o.off = mul(unity_ObjectToWorld, float4(v.xyz, 1.0)).xyz - _RainSeat.xyz; return o; }
            float4 fragSeat(v2s i) : SV_Target
            {
                float glass = _RainPaneAway.Load(int3(int2(i.pos.xy), 0)).r, here = dot(i.off, _RainSeatWay.xyz);
                clip(glass > 0.0 && here > glass + 0.001 ? 1.0 : -1.0);
                return here;
            }
            ENDCG
        }
    }
}
