using System;
using UnityEngine;

namespace CanopyRain
{
    // Where the rain on an aircraft goes. From two pictures of it, straight down from above and straight up from below (where on
    // the body each pixel is, and which part it belongs to), the water is followed: what lands on each patch of upper skin runs
    // downhill to an edge, clings on underneath round a thick body for as long as that falls away steeply, and lets go. What
    // leaves is gathered into drip places. Nothing is lost: the places' catchments add up to all that the rain strikes.
    // "Downhill" is told by the caller, so that a tilted aircraft drains to its low side and moving air drives the water aft.
    // Runs on a worker thread, one aircraft at a time; everything it needs is kept from one time to the next.
    internal sealed class DripAccount
    {
        internal const int N = 512, MaxPlaces = 384, Room = 1536;    // places kept; places found before the least of them are left out
        internal struct Place
        {
            public Vector3 At;       // body space
            public int Part;         // which part it hangs on (as told in the pictures), -1 none
            public float Area;       // its catchment: flat ground that would catch as much rain (m2)
            public float Thick;      // how thick the body is there: a trailing edge is thin (m)
            public int Was;          // which of the places given it goes on from, -1 a new one
        }

        // Guesses, not measured: how much rain driven by wind strikes a square metre of upright skin, against level ground (the mean
        // over all sides), out in the open and tucked under the aircraft.
        private const float Side = 0.10f, Tucked = 0.05f;
        private const float Cling = 0.25f;                      // the underside must fall away more steeply than this to keep its water (rise over run)
        private const float Sharp = 0.03f;                      // thinner than this is an edge the water does not get round (m)
        private const float Step = 0.25f;                       // lower than this on to another part: it falls through the air (m)
        private const float Bumps = 0.0015f;                    // skin is not even: this leads the water into rivulets (m)
        private const float Most = 0.55f, Beside = 1.2f;        // the most one place takes (m2: 7.7 ml/s in heavy rain, the simulated wing's strongest), and how far the rest gets (m)
        private const float Gap = 0.25f;                        // the widest that places draw their water from (m)

        internal readonly Vector4[] Top = new Vector4[N * N], Under = new Vector4[N * N];
        internal readonly Place[] Places = new Place[Room];
        internal int Count;
        internal float In, Out;                                 // all that the rain strikes, all that the places give (m2 of level ground)

        private readonly float[] high = new float[N * N], low = new float[N * N], fill = new float[N * N], flow = new float[N * N], sunk = new float[N * N];
        private readonly int[] order = new int[N * N], rank = new int[N * N], heap = new int[N * N], sorted = new int[N * N];
        private readonly float[] keys = new float[N * N];
        private readonly int[] from = new int[N * N];           // leaving: the pixel, or its complement when it leaves the upper skin
        private readonly float[] much = new float[N * N];
        private readonly int[] head = new int[Cells * Cells], next = new int[Room];
        private readonly float[] worth = new float[Room];
        private readonly int[] place = new int[Room];
        private const int Cells = 160;
        private int heaped, leaving;

        private static readonly int[] dx = { 1, -1, 0, 0, 1, 1, -1, -1 }, dz = { 0, 0, 1, -1, 1, -1, 1, -1 };

        // up: against the pull on the water (body space). old: places already there, at their parts as they are now; they are gone on with.
        internal void Run(Vector3 up, Place[] old, int olds)
        {
            Count = leaving = 0;
            In = Out = 0f;
            float m = PixelSize();
            if (m <= 0f) return;
            float each = m * m;
            for (int i = 0; i < N * N; i++)
            {
                rank[i] = -1; flow[i] = sunk[i] = 0f;
                Vector4 a = Top[i], b = Under[i];
                high[i] = a.w > 0.5f ? a.x * up.x + a.y * up.y + a.z * up.z + Bump(a.x, a.z) : float.NaN;
                low[i] = b.w > 0.5f ? b.x * up.x + b.y * up.y + b.z * up.z : float.NaN;
                if (a.w > 0.5f) { flow[i] = each; In += each; }
            }
            int n = Fill();
            RunOff(n, m);
            Beneath(m);
            Gather(old, olds);
        }

        // Metres a pixel, from the picture itself.
        private float PixelSize()
        {
            int first = -1, last = -1;
            for (int i = 0; i < Top.Length; i++) if (Top[i].w > 0.5f) { if (first < 0) first = i; last = i; }
            if (first < 0 || last / N == first / N) return 0f;
            float m = Math.Abs(Top[last].z - Top[first].z) / (last / N - first / N);
            return m > 1e-4f ? m : 0f;
        }

        private static float Bump(float x, float z)
        {
            unchecked
            {
                uint h = (uint)((int)Math.Floor(x * 18f) * 374761393 + (int)Math.Floor(z * 18f) * 668265263);
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xFFFF) / 65535f * Bumps;
            }
        }

        // Fill every hollow up to where it spills over, inwards from the edges, lowest first. After this each patch has a neighbour
        // nearer the edge that lies no higher.
        private int Fill()
        {
            heaped = 0;
            for (int z = 0; z < N; z++)
                for (int x = 0; x < N; x++)
                {
                    int i = z * N + x;
                    if (float.IsNaN(high[i]) || !Rim(x, z)) continue;
                    fill[i] = high[i]; rank[i] = -2;
                    Push(i);
                }
            int n = 0;
            while (heaped > 0)
            {
                int i = Pop();
                rank[i] = n; order[n++] = i;
                int x = i % N, z = i / N;
                for (int d = 0; d < 8; d++)
                {
                    int a = x + dx[d], b = z + dz[d];
                    if (a < 0 || b < 0 || a >= N || b >= N) continue;
                    int j = b * N + a;
                    if (rank[j] != -1 || float.IsNaN(high[j])) continue;
                    fill[j] = Math.Max(high[j], fill[i] + 1e-6f); rank[j] = -2;
                    Push(j);
                }
            }
            return n;
        }

        private bool Rim(int x, int z) => x == 0 || z == 0 || x == N - 1 || z == N - 1 || float.IsNaN(high[z * N + x - 1]) || float.IsNaN(high[z * N + x + 1]) || float.IsNaN(high[z * N + x - N]) || float.IsNaN(high[z * N + x + N]);

        // Down the upper skin, highest first, to its edges and over them.
        private void RunOff(int n, float m)
        {
            for (int k = n - 1; k >= 0; k--)
            {
                int i = order[k], x = i % N, z = i / N, best = -1;
                float steep = 0f;
                for (int d = 0; d < 8; d++)
                {
                    int a = x + dx[d], b = z + dz[d];
                    if (a < 0 || b < 0 || a >= N || b >= N) continue;
                    int j = b * N + a;
                    if (float.IsNaN(high[j]) || rank[j] > k || rank[j] < 0) continue;
                    float s = (fill[i] - fill[j]) * (d < 4 ? 1f : 0.7071f);
                    if (s > steep) { steep = s; best = j; }
                }
                bool rim = Rim(x, z);
                if (rim && (best < 0 || steep < 0.02f * m)) { Over(i, m); continue; }
                if (best < 0) { Over(i, m); continue; }
                // Off a blade or a wing on to something of another make well below it: seen to fall, and then runs on from there.
                if (fill[i] - fill[best] > Step && Part(Top[i]) != Part(Top[best])) { Leave(~i, flow[i]); continue; }
                flow[best] += flow[i];
            }
        }

        // Over the edge at this patch. What the wind drives at the side of the body there comes with it.
        private void Over(int i, float m)
        {
            float q = flow[i];
            if (float.IsNaN(low[i])) { Leave(~i, q); return; }
            float thick = high[i] - low[i];
            if (thick > m) { float side = m * Math.Min(thick, 4f) * Side; q += side; In += side; }
            if (thick < Sharp) Leave(i, q);
            else sunk[i] += q;
        }

        private void Beneath(float m)
        {
            int n = 0;
            for (int z = 1; z < N - 1; z++)
                for (int x = 1; x < N - 1; x++)
                {
                    int i = z * N + x;
                    if (float.IsNaN(low[i])) continue;
                    // Upright faces of what hangs below: stores, struts, wheels, open doors.
                    for (int d = 0; d < 4; d += 2)
                    {
                        int j = i + dx[d] + dz[d] * N;
                        if (float.IsNaN(low[j])) continue;
                        float wall = Math.Abs(low[i] - low[j]);
                        if (wall < 2f * m) continue;
                        float side = m * Math.Min(wall, 3f) * Tucked;
                        sunk[low[i] < low[j] ? i : j] += side; In += side;
                    }
                }
            for (int i = 0; i < N * N; i++) if (!float.IsNaN(low[i])) { keys[n] = -low[i]; sorted[n++] = i; }
            Array.Sort(keys, sorted, 0, n);
            for (int k = 0; k < n; k++)
            {
                int i = sorted[k], x = i % N, z = i / N, best = -1;
                if (sunk[i] <= 0f) continue;
                float steep = Cling * m;
                for (int d = 0; d < 8; d++)
                {
                    int a = x + dx[d], b = z + dz[d];
                    if (a < 0 || b < 0 || a >= N || b >= N) continue;
                    int j = b * N + a;
                    if (float.IsNaN(low[j])) continue;
                    float s = (low[i] - low[j]) * (d < 4 ? 1f : 0.7071f);
                    if (s > steep) { steep = s; best = j; }
                }
                if (best < 0) Leave(i, sunk[i]);
                else sunk[best] += sunk[i];
            }
        }

        private void Leave(int at, float q)
        {
            if (q <= 0f) return;
            // A patch can be left from above and from below, never more: there is room.
            if (leaving < from.Length) { from[leaving] = at; much[leaving++] = q; }
        }

        // The places: those there already first, so that they stay; then where most leaves. Each takes in what leaves close by.
        private void Gather(Place[] old, int olds)
        {
            Array.Clear(head, 0, head.Length);
            for (int k = 0; k < olds && Count < Room; k++)
            {
                Place p = old[k];
                p.Area = 0f; p.Was = k;
                Put(p);
            }
            for (int k = 0; k < leaving; k++) { keys[k] = -much[k]; sorted[k] = k; }
            Array.Sort(keys, sorted, 0, leaving);
            float rest = 0f;
            for (int s = 0; s < leaving; s++)
            {
                int k = sorted[s], i = from[k];
                bool above = i < 0;
                if (above) i = ~i;
                Vector3 p = above ? Top[i] : Under[i];
                int near = Near(p, Reach(p));
                if (near < 0 && Count >= Room) near = Near(p, Gap);
                if (near >= 0) { Places[near].Area += much[k]; Out += much[k]; continue; }
                if (Count >= Room) { rest += much[k]; continue; }
                float thick = float.IsNaN(low[i]) || above ? 0f : float.IsNaN(high[i]) ? 0.1f : high[i] - low[i];
                Put(new Place { At = p, Part = Part(above ? Top[i] : Under[i]), Area = much[k], Thick = thick, Was = -1 });
                Out += much[k];
            }
            // More places than there is room for: the others give that much more.
            if (rest > 0f && Out > 0f)
            {
                float more = (Out + rest) / Out;
                for (int k = 0; k < Count; k++) Places[k].Area *= more;
                Out += rest;
            }
            Choose();
            Spill();
        }

        // Only so many are kept: those that give most, with something over for those there already. The nearest take on the others' water.
        private void Choose()
        {
            if (Count <= MaxPlaces) return;
            for (int k = 0; k < Count; k++) { place[k] = k; worth[k] = -Places[k].Area * (Places[k].Was >= 0 ? 1.6f : 1f); }
            Array.Sort(worth, place, 0, Count);
            Array.Sort(place, 0, MaxPlaces);
            for (int s = MaxPlaces; s < Count; s++)
            {
                Place p = Places[place[s]];
                int best = 0;
                float least = float.MaxValue;
                for (int k = 0; k < MaxPlaces; k++) { float d = (Places[place[k]].At - p.At).sqrMagnitude; if (d < least) { least = d; best = place[k]; } }
                Places[best].Area += p.Area;
            }
            for (int k = 0; k < MaxPlaces; k++) Places[k] = Places[place[k]];
            Count = MaxPlaces;
        }

        // A place gives up only so much; what is over goes to those beside it, the nearest first.
        private void Spill()
        {
            for (int k = 0; k < Count; k++)
                for (int tries = 0; tries < 12 && Places[k].Area > Most; tries++)
                {
                    int best = -1;
                    float least = Beside * Beside;
                    for (int j = 0; j < Count; j++)
                    {
                        if (Places[j].Area >= Most * 0.8f || j == k) continue;
                        Vector3 d = Places[j].At - Places[k].At;
                        if (d.sqrMagnitude < least) { least = d.sqrMagnitude; best = j; }
                    }
                    if (best < 0) break;
                    float move = Math.Min(Places[k].Area - Most, Most * (0.8f + 0.2f * tries / 12f) - Places[best].Area);
                    Places[k].Area -= move; Places[best].Area += move;
                }
        }

        // How far round itself a place draws its water, a different length for each.
        private static float Reach(Vector3 p)
        {
            float h = Bump(p.x * 1.37f + 11f, p.z * 1.91f - 5f) / Bumps;
            return 0.06f + (Gap - 0.06f) * h * h;
        }

        private static int Part(Vector4 v) => (int)(v.w + 0.5f) - 1;
        private static int Cell(float v) => Math.Min(Math.Max((int)Math.Floor(v / Gap) + Cells / 2, 0), Cells - 1);

        private void Put(Place p)
        {
            int c = Cell(p.At.z) * Cells + Cell(p.At.x);
            next[Count] = head[c] - 1;
            Places[Count] = p;
            head[c] = ++Count;
        }

        private int Near(Vector3 p, float reach)
        {
            int cx = Cell(p.x), cz = Cell(p.z), best = -1;
            float least = reach * reach;
            for (int b = Math.Max(cz - 1, 0); b <= Math.Min(cz + 1, Cells - 1); b++)
                for (int a = Math.Max(cx - 1, 0); a <= Math.Min(cx + 1, Cells - 1); a++)
                    for (int k = head[b * Cells + a] - 1; k >= 0; k = next[k])
                    {
                        float x = Places[k].At.x - p.x, y = Places[k].At.y - p.y, z = Places[k].At.z - p.z, d = x * x + z * z + y * y;
                        if (d < least) { least = d; best = k; }
                    }
            return best;
        }

        // A heap, lowest first.
        private void Push(int i)
        {
            int k = heaped++;
            float f = fill[i];
            while (k > 0)
            {
                int up = (k - 1) >> 1;
                if (fill[heap[up]] <= f) break;
                heap[k] = heap[up]; k = up;
            }
            heap[k] = i;
        }

        private int Pop()
        {
            int top = heap[0], i = heap[--heaped], k = 0;
            float f = fill[i];
            while (true)
            {
                int c = 2 * k + 1;
                if (c >= heaped) break;
                if (c + 1 < heaped && fill[heap[c + 1]] < fill[heap[c]]) c++;
                if (fill[heap[c]] >= f) break;
                heap[k] = heap[c]; k = c;
            }
            if (heaped > 0) heap[k] = i;
            return top;
        }
    }
}
