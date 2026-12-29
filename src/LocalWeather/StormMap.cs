using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace LocalWeather
{
    // The picture the game lays its clouds out from: R how much cloud, G how tall it may grow. No Unity in here, so it
    // can be drawn and looked at outside the game. The map repeats every Period metres; positions are map metres.
    internal static class StormMap
    {
        internal struct Cell { public double X, Z, Radius, Power, Gone; public int Seed; }     // Gone: 0 in its prime, 1 not there (yet, or any more)

        // One weather preset of the game: the two numbers it would otherwise use for the whole map at once.
        internal struct Preset { public double Cover, Tall; }

        internal static double Smooth(double a, double b, double v) { v = Math.Min(1, Math.Max(0, (v - a) / (b - a))); return v * v * (3 - 2 * v); }
        private static double Mix(double a, double b, double t) => a + (b - a) * t;
        private static double Clamp(double v) => v < 0 ? 0 : v > 1 ? 1 : v;
        internal static double Wrap(double d, double period) => d - period * Math.Floor(d / period + 0.5);

        private static double Dot(int x, int y, int n, int seed)
        {
            x = (x % n + n) % n; y = (y % n + n) % n;
            uint h = unchecked((uint)(x * 374761393 + y * 668265263 + seed * 1274126177));
            h = unchecked((h ^ (h >> 13)) * 1274126177u); h ^= h >> 16;
            return (h & 0xffffff) / (double)0xffffff;
        }

        // Smooth noise 0..1 that repeats after n steps.
        private static double Noise(double x, double y, int n, int seed)
        {
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
            double fx = x - ix, fy = y - iy; fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
            return Mix(Mix(Dot(ix, iy, n, seed), Dot(ix + 1, iy, n, seed), fx), Mix(Dot(ix, iy + 1, n, seed), Dot(ix + 1, iy + 1, n, seed), fx), fy);
        }

        private static double Ragged(double x, double z, double period, int seed)
        {
            double sum = 0, weight = 0.5;
            for (int n = 16; n <= 128; n *= 2) { sum += weight * Noise(x / period * n, z / period * n, n, seed + n); weight *= 0.5; }
            return sum / 0.9375;
        }

        // A storm is a main tower with lesser ones leaning against it, each its own size and height, so that no two look alike.
        internal static List<Cell> Grow(double x, double z, double radius, double power, int seed, bool here = false)
        {
            var dice = new Random(seed);
            // The rain hangs its shafts of rain at set places on the map: grow the storm over one, and its lesser towers over others. here: the storm itself stays where it was asked for.
            List<Cell> falls = Shafts(x, z, 14000);
            if (falls.Count > 0)
            {
                falls.Sort((p, q) => Far(p, x, z).CompareTo(Far(q, x, z)));
                if (!here) { x = falls[0].X; z = falls[0].Z; }
            }
            var all = new List<Cell> { new Cell { X = x, Z = z, Radius = radius, Power = power, Seed = seed } };
            for (int i = here ? 0 : 1; i < falls.Count && all.Count < 4; i++)
                if (Far(falls[i], x, z) < radius * 1.25)
                    all.Add(new Cell { X = falls[i].X, Z = falls[i].Z, Radius = radius * (0.45 + 0.3 * dice.NextDouble()), Power = power * (0.6 + 0.35 * dice.NextDouble()), Seed = seed });
            int more = 2 + dice.Next(3);
            double turn = dice.NextDouble() * Math.PI * 2;
            for (int i = 0; i < more; i++)
            {
                double way = turn + (i + 0.6 * dice.NextDouble()) * Math.PI * 2 / more, far = radius * (0.5 + 0.55 * dice.NextDouble());
                all.Add(new Cell { X = x + Math.Cos(way) * far, Z = z + Math.Sin(way) * far, Radius = radius * (0.35 + 0.4 * dice.NextDouble()), Power = power * (0.45 + 0.5 * dice.NextDouble()), Seed = seed });
            }
            return all;
        }

        internal enum Kind { Clear, Showers, Storms, Cluster, Front }

        // A whole sky, thrown with dice: what storms, how much ordinary cloud between them (times the game's fair weather), and how fast it all goes.
        internal sealed class Sky { public Kind Kind; public List<List<Cell>> Groups = new List<List<Cell>>(); public List<Cell> Cells { get { var all = new List<Cell>(); foreach (var g in Groups) all.AddRange(g); return all; } } public double Cover = 1, Tall = 1, Haste = 1; public int Storms; }

        // How many storms there are, against the usual: fewer in a dry climate, over three times as many in the stormiest.
        internal static double Plenty(double wet) => wet < 0.5 ? Mix(0.45, 1, wet * 2) : 1 + 2.6 * (wet * 2 - 1) * (wet * 2 - 1);

        // wet: the climate, 0 dry to 1 stormy. you: x, z on the map; to: the way the weather goes (length 1). size: the radius of a large storm.
        internal static Sky Roll(Kind kind, double x, double z, double toX, double toZ, double size, double period, Random dice, double wet = 0.5)
        {
            double D(double a, double b) => a + (b - a) * dice.NextDouble();
            int Many(int n) => (int)(n * Plenty(wet) + dice.NextDouble());
            var sky = new Sky { Kind = kind, Cover = D(0.4, 1.9) * (0.7 + 0.6 * wet), Tall = D(0.5, 1.5), Haste = D(0.4, 0.9) };
            var taken = new List<Cell>();
            void Drop(int count, double small, double large, double weak, double strong, double apart)
            {
                apart *= Mix(1, 0.62, Smooth(0.6, 1, wet));        // and closer together
                for (int i = 0; i < count; i++)
                    for (int tries = 0; tries < 12; tries++)
                    {
                        double t = dice.NextDouble(), q = t * t;                  // most of them near the small end
                        var c = new Cell { X = x + D(-0.5, 0.5) * period, Z = z + D(-0.5, 0.5) * period, Radius = size * Mix(small, large, q), Power = Mix(weak, strong, t) };
                        if (taken.Exists(o => Math.Sqrt(Math.Pow(Wrap(c.X - o.X, period), 2) + Math.Pow(Wrap(c.Z - o.Z, period), 2)) < (c.Radius + o.Radius) * apart)) continue;
                        taken.Add(c); sky.Storms++;
                        sky.Groups.Add(Grow(c.X, c.Z, c.Radius, c.Power, dice.Next(100000)));
                        break;
                    }
            }
            switch (kind)
            {
                case Kind.Clear:
                    sky.Cover = D(0.2, 1.1);
                    Drop(dice.Next(3), 0.3, 0.5, 0.55, 0.8, 1);
                    break;
                case Kind.Showers:
                    Drop(Many(6 + dice.Next(8)), 0.28, 0.6, 0.55, 0.85, 0.9);
                    break;
                case Kind.Storms:
                    Drop(Math.Max(1, Many(1 + dice.Next(3))), 0.8, 1.3, 0.9, 1, 1.2);
                    Drop(Many(2 + dice.Next(6)), 0.3, 0.8, 0.55, 0.95, 1);
                    break;
                case Kind.Cluster:
                {
                    double way = D(0, Math.PI * 2), far = D(12000, 32000), cx = x + Math.Cos(way) * far, cz = z + Math.Sin(way) * far;
                    int n = 3 + dice.Next(3);
                    for (int i = 0; i < n; i++)
                    {
                        double a = (i + D(0, 0.6)) * Math.PI * 2 / n, r = size * D(0.7, 1.3);
                        var c = new Cell { X = cx + Math.Cos(a) * r, Z = cz + Math.Sin(a) * r, Radius = size * D(0.7, 1.15), Power = D(0.8, 1) };
                        taken.Add(c);
                        sky.Groups.Add(Grow(c.X, c.Z, c.Radius, c.Power, dice.Next(100000)));
                    }
                    sky.Storms = 1;
                    Drop(Many(dice.Next(5)), 0.28, 0.55, 0.55, 0.8, 1.2);
                    if (wet > 0.7) Drop(Many(1 + dice.Next(2)), 0.5, 1.1, 0.8, 1, 1.2);
                    break;
                }
                case Kind.Front:
                {
                    double off = D(22000, 32000);
                    var front = new List<Cell>();
                    sky.Groups.Add(front);
                    Line(front, taken, x - toX * off, z - toZ * off, toX, toZ, size, dice);
                    sky.Storms = 1; sky.Haste = D(0.8, 1.1);
                    Drop(Many(dice.Next(4)), 0.28, 0.5, 0.55, 0.8, 1.3);          // a few showers out ahead of it
                    if (wet > 0.7) Drop(Many(1 + dice.Next(2)), 0.5, 1.1, 0.8, 1, 1.2);
                    break;
                }
            }
            return sky;
        }

        // A front: a wall of storms tens of kilometres long that travels broadside on, its ends trailing, lighter rain behind it.
        internal static void Line(List<Cell> all, List<Cell> taken, double x, double z, double toX, double toZ, double size, Random dice)
        {
            double D(double a, double b) => a + (b - a) * dice.NextDouble();
            double length = D(58000, 78000), bow = D(3000, 12000), wide = size * D(0.7, 0.95), step = wide * 0.72;
            int half = (int)(length / 2 / step);
            for (int i = 0; i <= half * 2; i++)
            {
                int k = (i + 1) / 2 * (i % 2 == 0 ? 1 : -1);               // from the middle outwards
                double along = k * step, end = Math.Abs(k) / (double)Math.Max(half, 1), back = bow * end * end + D(-0.2, 0.2) * wide;
                double cx = x + toZ * along - toX * back, cz = z - toX * along - toZ * back;
                List<Cell> falls = Shafts(cx, cz, 3500);                    // over a place where rain can hang, if one is near
                if (falls.Count > 0)
                {
                    falls.Sort((p, q) => Far(p, cx, cz).CompareTo(Far(q, cx, cz)));
                    cx = Mix(cx, falls[0].X, 0.7); cz = Mix(cz, falls[0].Z, 0.7);
                }
                bool weak = i > 0 && dice.NextDouble() < 0.12;              // here and there a gap to slip through
                var c = new Cell { X = cx, Z = cz, Radius = wide * D(0.8, 1.2) * (1 - 0.2 * end * end), Power = weak ? D(0.4, 0.55) : D(0.86, 1) * (1 - 0.12 * end * end), Seed = i };
                all.Add(c); taken?.Add(c);
                if (i % 2 == 0)
                {
                    double behind = wide * D(0.9, 1.5);
                    all.Add(new Cell { X = cx - toX * behind, Z = cz - toZ * behind, Radius = wide * D(0.8, 1.2), Power = D(0.4, 0.62), Seed = i });
                }
            }
        }

        // rise: how built up the storm is here, highest in the middle of a tower and falling away all the way to its edge.
        // clear: how far the open sky round the storms holds, 1 near them.
        internal static void At(IList<Cell> cells, double x, double z, double period, out double rise, out double clear)
        {
            double left = 1; clear = 0;
            double rough = (Ragged(x, z, period, 7) - 0.5) * 0.6;      // edges like a cloud's, not a coin's
            foreach (Cell c in cells)
            {
                double dx = Wrap(x - c.X, period), dz = Wrap(z - c.Z, period), d = Math.Sqrt(dx * dx + dz * dz) / c.Radius;
                if (d > 4) continue;
                d += rough;
                left *= 1 - c.Power * (1 - Smooth(0, 1.2, d));
                clear = Math.Max(clear, (1 - Smooth(1.6, 3.4, d)) * (1 - c.Gone));
            }
            rise = 1 - left;
        }

        // What a storm that built up does below: its dark (gently, from well outside), and its rain.
        internal static double Murk(double rise) => Smooth(0.15, 0.85, rise);
        internal static double Rain(double rise) => Smooth(0.35, 0.8, rise);

        private static double Far(Cell c, double x, double z) => Math.Sqrt((c.X - x) * (c.X - x) + (c.Z - z) * (c.Z - z));

        // The rain's own cells (its shader's and its lightning's sum): where on the map a shaft of rain can hang, and how wide.
        internal static List<Cell> Shafts(double x, double z, double reach)
        {
            const float size = 8000f;
            var all = new List<Cell>();
            for (int j = (int)Math.Floor((z - reach) / size); j <= (int)Math.Floor((z + reach) / size); j++)
                for (int i = (int)Math.Floor((x - reach) / size); i <= (int)Math.Floor((x + reach) / size); i++)
                {
                    if (Hash(i + 17.3f, j + 17.3f) > 0.6f) continue;
                    float r = 700f + 1200f * Hash(i + 5.1f, j + 5.1f);
                    var c = new Cell { X = (i + 0.5f) * size + (Hash(i + 71.9f, j + 71.9f) - 0.5f) * (size - 3.8f * r), Z = (j + 0.5f) * size + (Hash(i + 93.3f, j + 93.3f) - 0.5f) * (size - 3.8f * r), Radius = r, Power = 0.35 + 0.65 * Hash(i + 41.7f, j + 41.7f) };
                    if (Far(c, x, z) <= reach) all.Add(c);
                }
            return all;
        }

        private static float Hash(float x, float y)
        {
            static float F(float v) => v - (float)Math.Floor(v);
            float a = F(x * 0.1031f), b = F(y * 0.1031f), c = a;
            float d = a * (b + 33.33f) + b * (c + 33.33f) + c * (a + 33.33f);
            a += d; b += d; c += d;
            return F((a + b) * c);
        }

        // The raggedness of every spot of the map, worked out once: the storms change, that does not.
        internal sealed class Ground
        {
            public int W, H; public double Period; public float[] Red, Green, Rough, Billow;

            internal Ground(float[] red, float[] green, int w, int h, double period)
            {
                Red = red; Green = green; W = w; H = h; Period = period;
                Rough = new float[w * h]; Billow = new float[w * h];
                Parallel.For(0, h, new ParallelOptions { MaxDegreeOfParallelism = 2 }, j =>
                {
                    for (int i = 0; i < w; i++)
                    {
                        double x = (i + 0.5) / w * period, z = (j + 0.5) / h * period;
                        Rough[j * w + i] = (float)((Ragged(x, z, period, 7) - 0.5) * 0.6);
                        Billow[j * w + i] = (float)((Ragged(x, z, period, 91) - 0.5) * 2);
                    }
                });
            }
        }

        // Applies to each spot the sum the game does for the whole map: saturate((R + 2 cover - 1) / min(1, 2 cover)), and
        // G + 2 tall - 1. With the map-wide numbers then held at a half, the game's own sum leaves these as they are.
        internal static void Paint(Ground on, IList<Cell> cells, Preset fair, Preset open, Preset thunder, ushort[] o, float[] rain)
        {
            int w = on.W, h = on.H; double period = on.Period, px = period / w;
            Parallel.For(0, h, new ParallelOptions { MaxDegreeOfParallelism = 2 }, () => new double[w * 2], (j, _, row) =>
            {
                for (int i = 0; i < w; i++) { row[i] = 1; row[w + i] = 0; }
                foreach (Cell c in cells)
                {
                    double dz = Wrap((j + 0.5) / h * period - c.Z, period), reach = Math.Min(3.8 * c.Radius, period * 0.5);
                    if (Math.Abs(dz) > reach) continue;
                    double wide = Math.Sqrt(reach * reach - dz * dz);
                    int from = (int)Math.Ceiling((c.X - wide) / px - 0.5), to = Math.Min((int)Math.Floor((c.X + wide) / px - 0.5), from + w - 1);
                    for (int k = from; k <= to; k++)
                    {
                        int i = (k % w + w) % w;
                        double dx = (k + 0.5) * px - c.X, d = Math.Sqrt(dx * dx + dz * dz) / c.Radius + on.Rough[j * w + i];
                        if (d < 1.2) row[i] *= 1 - c.Power * (1 - Smooth(0, 1.2, d));
                        if (d < 3.4) row[w + i] = Math.Max(row[w + i], (1 - Smooth(1.6, 3.4, d)) * (1 - c.Gone));
                    }
                }
                for (int i = 0; i < w; i++)
                {
                    int k = j * w + i;
                    double rise = 1 - row[i], clear = row[w + i];
                    double cover = Mix(fair.Cover, open.Cover, clear), tall = Mix(fair.Tall, open.Tall, clear);
                    rain[k] = (float)Rain(rise);
                    double full = cover <= 0 ? 0 : Clamp((on.Red[k] + 2 * cover - 1) / Math.Min(1, 2 * cover));
                    double high = Clamp(on.Green[k] + 2 * tall - 1);
                    if (rise > 0)
                    {
                        // Never quite full: a full map gives a slab, walls and a flat top. Billows a few kilometres across break it up.
                        double billow = on.Billow[k] * Math.Min(1, rise * 2);
                        full = Math.Max(full, Clamp((0.92 * Math.Pow(rise, 0.7) + 0.22 * billow) * thunder.Cover));
                        high = Mix(high, Clamp(thunder.Tall * rise * rise + 0.35 * billow * rise), Smooth(0.05, 0.4, rise));
                    }
                    o[k * 2] = (ushort)(full * 65535 + 0.5);
                    o[k * 2 + 1] = (ushort)(high * 65535 + 0.5);
                }
                return row;
            }, _ => { });
        }
    }
}
