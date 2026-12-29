// Turning rotors in the rain (RotorRain, RotorWash; Reference/ROTOR_LOOK.md): the air they drive, and the falling rain bent by it.
#ifndef ROTOR_RAIN
#define ROTOR_RAIN
float _RainRotors;              // how many
float4 _RainRotorHub[4];        // xyz: the middle of the disc (local), w: its radius (m)
float4 _RainRotorUp[4];         // xyz: the way it pulls, w: the air's speed down through it (m/s)
float4 _RainRotorLean[4];       // xyz: how far the stream is carried aside for each metre down, w: the outwash's most (m/s)
float4 _RainRotorMove[4];       // xyz: its velocity over the ground (m/s), w: the ground's local height
float4 _RainRotorWinds;         // xyz: the wind, w: further than the rotors move any drop (m)
float4 _RainRotorEye[8];        // where in still air the rain came from that passes the camera, less the camera's place, for each speed of drop

// The velocity a rotor adds to the air at p, with its hub at hub. RotorWash.At is the same: change both.
float3 RotorAir(int i, float3 p, float3 hub)
{
    float R = _RainRotorHub[i].w, ground = _RainRotorMove[i].w;
    float3 to = p - hub, U = _RainRotorUp[i].xyz;
    float down = -dot(to, U);
    if (down < -3.0 * R) return 0.0;
    to += U * down - _RainRotorLean[i].xyz * (down > 0.0 ? down : 0.5 * down);
    float off = length(to), r = off / R;
    if (r > 5.5) return 0.0;
    float d = down / R, over = max(-d, 0.0), deep = max(d, 0.0), up = max((p.y - ground) / R, 0.0), high = clamp((hub.y - ground) / R, 0.05, 1.0);
    float s = d / sqrt(1.0 + d * d), axial = d > 0.0 ? 1.0 + 0.75 * s : 1.0 + s;
    float wide = d > 0.0 ? (1.0 + 0.04 * max(d - 1.0, 0.0)) / sqrt(axial) : 1.0 + 0.8 * min(over, 2.0);
    float u = up / (0.19 + 0.23 * high), near = u * u / (u * u + 0.6), low = 1.0 / (1.0 + 25.0 * up * up);
    wide *= 1.0 + 0.35 * low;
    float edge = min(0.09 + 0.05 * deep + 0.4 * min(over, 1.5) + 0.25 * low, 0.7);
    float x = r / wide, far = max(d - 5.0, 0.0) / 6.0;
    float v = -axial * (0.62 + 0.62 * min(x, 1.0)) * (1.0 - smoothstep(1.0 - edge, 1.0 + edge, x)) * near / (1.0 + far * far) * _RainRotorUp[i].w;
    float n = (r - 0.95) / 0.45, k = 1.0 + 2.2 * abs(d);
    float drawn = -0.55 * min(r, 1.0) / ((1.0 + n * n) * k * k) * near * _RainRotorUp[i].w;
    float h = 0.16 + 0.10 * max(r - 1.3, 0.0) + 0.25 * max(1.0 - r, 0.0), y = up / h;
    float m = max(y - 0.35, 0.0) / 0.65, l = min(y / 0.35, 1.0) - 1.0, e = 1.0 + 0.414 * m * m;
    float blown = _RainRotorLean[i].w * (1.0 - smoothstep(4.0, 5.5, r)) * (r < 1.45 ? smoothstep(0.0, 1.45, r) : 1.45 / r) * (1.0 - 0.45 * l * l) / (e * e);
    return U * v + to * (drawn / max(off, 1e-3)) + float3(to.x, 0.0, to.z) * (blown / max(length(to.xz), 1e-3));
}

// A drop that in still air (the wind apart) would be at p now, falling at fall: where the rotors' air has really brought it, and how fast
// it goes, in so many steps. Followed from above the discs, so it depends on nothing but p and the rotors: no drop jumps. False: it has landed by now.
bool RotorBend(inout float3 p, float3 fall, int steps, out float3 moves)
{
    moves = fall;
    float vt = max(-fall.y, 0.5), since = 0.0, floor_ = 1e6;
    int i;
    [loop] for (i = 0; i < (int)_RainRotors; i++)
    {
        float R = _RainRotorHub[i].w, t = (_RainRotorHub[i].y + 1.3 * R - p.y) / vt;
        if (t <= 0.0) continue;
        float2 a = p.xz - _RainRotorHub[i].xz, b = (_RainRotorMove[i].xz - fall.xz) * t;          // from now back to when it was above the disc
        float2 c = a + b * saturate(-dot(a, b) / max(dot(b, b), 1e-4));
        if (dot(c, c) > 30.0 * R * R) continue;
        since = max(since, t);
        floor_ = min(floor_, _RainRotorMove[i].w);
    }
    if (since <= 0.0) return true;
    since = min(since, 12.0);
    float dt = since / steps, ago = since;
    float3 wind = float3(fall.x, 0.0, fall.z), w = float3(0.0, -vt, 0.0);
    p -= fall * since;
    [loop] for (int s = 0; s < steps; s++)
    {
        ago -= dt;
        float3 air = 0.0;
        [loop] for (i = 0; i < (int)_RainRotors; i++) air += RotorAir(i, p, _RainRotorHub[i].xyz - _RainRotorMove[i].xyz * ago);
        float f = 9.81 * length(w - air) / (vt * vt) * dt;
        w = (w + float3(0.0, -9.81 * dt, 0.0) + f * air) / (1.0 + f);
        p += (w + wind) * dt;
        if (p.y < floor_ - 0.3) return false;
    }
    moves = w + wind;
    return true;
}
#endif
