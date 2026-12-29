using System;
using System.Collections.Generic;

namespace LocalWeather
{
    // Weather that changes by itself: storms build up, live and rain themselves out, others take their place, and every so
    // often the whole sky gives way to another kind. Times are in seconds of flying. No Unity in here either.
    internal sealed class Director
    {
        private sealed class Brew { public List<StormMap.Cell> Cells; public double Born, Grow, End, Fade; }

        internal StormMap.Kind Kind;
        internal double Cover = 1, Tall = 1, Haste = 1, ToX, ToZ = 1;       // as they are now
        internal double Left => until - now;
        internal bool Hurried => now < hurry;       // changing before your eyes, because it was asked to
        internal int Alive => brews.Count;

        private readonly List<Brew> brews = new List<Brew>();
        private readonly Random dice;
        private readonly double period;
        private double now, until, aimCover = 1, aimTall = 1, aimHaste = 1, aimTurn, turn, nextNew, hurry;

        internal Director(double period, Random dice) { this.period = period; this.dice = dice; turn = aimTurn = dice.NextDouble() * Math.PI * 2; Head(); }

        private double D(double a, double b) => a + (b - a) * dice.NextDouble();
        private void Head() { ToX = Math.Sin(turn); ToZ = Math.Cos(turn); }

        // How likely each kind of sky is, from a dry climate to a stormy one. Even in the stormiest it opens up now and then.
        private static readonly double[] climates = { 0, 0.25, 0.75, 0.9, 1 };
        private static readonly double[][] odds =
        {                //  clear showers storms cluster front
            new[] { 0.72, 0.27, 0.01, 0.00, 0.00 },
            new[] { 0.42, 0.34, 0.14, 0.04, 0.06 },
            new[] { 0.17, 0.24, 0.29, 0.14, 0.16 },
            new[] { 0.17, 0.14, 0.32, 0.19, 0.18 },
            new[] { 0.20, 0.05, 0.36, 0.20, 0.19 },
        };

        internal double Wet = 0.5;       // the climate, 0 dry to 1 stormy: what the mission's weather is set to

        // The next kind of sky. Behind a front it likes to clear; fronts, clusters and (where it is not dry) clear skies never come twice running.
        // asked: someone just chose this climate, so it should look like it: no clear sky for a thunderstorm, no front for a clear day, and only showers for scattered cloud.
        // here: and at once, so nothing that is still on its way.
        private StormMap.Kind Next(bool asked, bool here)
        {
            int k = 0; while (k < 3 && Wet > climates[k + 1]) k++;
            double t = Math.Min(1, Math.Max(0, (Wet - climates[k]) / (climates[k + 1] - climates[k]))), sum = 0;
            var w = new double[5];
            for (int i = 0; i < 5; i++) w[i] = odds[k][i] + (odds[k + 1][i] - odds[k][i]) * t;
            if (until > 0)
            {
                if (Kind == StormMap.Kind.Front) w[(int)StormMap.Kind.Clear] *= 2.5;
                if (Kind == StormMap.Kind.Front || Kind == StormMap.Kind.Cluster || (Kind == StormMap.Kind.Clear && Wet > 0.4)) w[(int)Kind] = 0;
            }
            if (asked)
                for (int i = 0; i < 5; i++)
                    if (Wet > 0.6 ? i < (int)StormMap.Kind.Storms : Wet < 0.2 ? i > (int)StormMap.Kind.Clear : Wet < 0.45 && i > (int)StormMap.Kind.Showers) w[i] = 0;
            if (here) { w[(int)StormMap.Kind.Front] = 0; if (Wet > 0.4) w[(int)StormMap.Kind.Clear] = 0; }
            foreach (double v in w) sum += v;
            if (sum <= 0) return Wet < 0.2 ? StormMap.Kind.Clear : asked && Wet < 0.45 ? StormMap.Kind.Showers : StormMap.Kind.Storms;
            double at = dice.NextDouble() * sum;
            for (int i = 0; i < 5; i++) { at -= w[i]; if (at < 0) return (StormMap.Kind)i; }
            return StormMap.Kind.Showers;
        }

        // A new kind of sky. at once: it is there, full grown. Else the old one thins out over some minutes while this one builds.
        // asked: at once, and it is what was asked for right where you are: a storm over you for a thunderstorm, none for a clear day.
        internal void Change(double x, double z, double size, double? wind, bool atOnce, bool asked = false)
        {
            atOnce |= asked;
            Kind = Next(atOnce, asked);
            if (atOnce) brews.Clear();
            foreach (Brew b in brews)
            {
                double end = now + D(120, 360);
                if (now >= b.End - b.Fade || end >= b.End) continue;     // one already dying is left to it
                b.End = end; b.Fade = Math.Max(end - now, 1);
            }
            aimTurn = wind ?? turn + D(-0.8, 0.8);
            StormMap.Sky sky = StormMap.Roll(Kind, x, z, Math.Sin(aimTurn), Math.Cos(aimTurn), size, period, dice, Wet);
            aimCover = sky.Cover; aimTall = sky.Tall; aimHaste = sky.Haste;
            until = now + 60 * (Kind switch { StormMap.Kind.Clear => Wet > 0.5 ? D(5, 9) : D(8, 16), StormMap.Kind.Showers => D(9, 16), StormMap.Kind.Storms => D(12, 20), StormMap.Kind.Cluster => D(14, 22), _ => D(20, 28) });
            bool one = Kind == StormMap.Kind.Front || Kind == StormMap.Kind.Cluster;
            if (asked && Wet < 0.2) sky.Groups.RemoveAll(g => g.Exists(c => Math.Sqrt(Math.Pow(StormMap.Wrap(c.X - x, period), 2) + Math.Pow(StormMap.Wrap(c.Z - z, period), 2)) < size + 2 * c.Radius));
            for (int i = 0; i < sky.Groups.Count; i++) Add(sky.Groups[i], one && (i == 0 || Kind == StormMap.Kind.Cluster), atOnce);
            if (asked && Wet > 0.85) Above(x, z, size, 0);
            nextNew = now + D(60, 180);
            if (atOnce) { Cover = aimCover; Tall = aimTall; Haste = aimHaste; turn = aimTurn; Head(); }
        }

        // One right there, full grown in some seconds, for about a quarter of an hour or until the sky changes.
        internal void Overhead(double x, double z, double size)
        {
            hurry = Math.Max(hurry, now + 9);
            Above(x, z, size, 7);
            until = Math.Max(until, now + 300);
        }

        private void Above(double x, double z, double size, double grow) => brews.Add(new Brew { Cells = StormMap.Grow(x, z, size, 1, dice.Next(100000), true), Born = now - (grow > 0 ? 0 : 1), Grow = Math.Max(grow, 1), End = now + 900, Fade = 240 });

        private void Add(List<StormMap.Cell> cells, bool lasts, bool grown)
        {
            double grow = lasts ? D(180, 260) : D(150, 330), fade = D(180, 360), life = lasts ? until - now + fade : D(480, 1000) * (0.8 + 0.6 * Wet), born = now + (grown || lasts ? 0 : D(0, 200));
            if (grown) { born = now - grow; if (!lasts) life *= D(0.5, 1); else life += grow; }
            brews.Add(new Brew { Cells = cells, Born = born, Grow = grow, End = born + Math.Max(life, grow + fade), Fade = fade });
        }

        // wind: the way it blows where the mission has wind, which the weather then goes with.
        internal bool Step(double dt, double x, double z, double size, double? wind)
        {
            now += dt;
            brews.RemoveAll(b => now >= b.End);
            double ease = 1 - Math.Exp(-dt / 100), sky = Hurried ? 1 - Math.Exp(-dt / 4) : ease;
            Cover += (aimCover - Cover) * sky; Tall += (aimTall - Tall) * sky; Haste += (aimHaste - Haste) * ease;
            if (wind.HasValue) aimTurn = wind.Value;
            double off = aimTurn - turn; off -= Math.PI * 2 * Math.Floor(off / (Math.PI * 2) + 0.5);
            turn += off * ease; Head();
            if (now >= until) { Change(x, z, size, wind, false); return true; }
            if (now >= nextNew)                                  // others come up where storms have gone
            {
                nextNew = now + D(50, 170) / StormMap.Plenty(Wet);
                int most = Kind switch { StormMap.Kind.Clear => 1, StormMap.Kind.Showers => 9, StormMap.Kind.Storms => 6, _ => Wet > 0.7 ? 4 : 3 };
                if (brews.Count < most * StormMap.Plenty(Wet) && until - now > 240)
                {
                    StormMap.Kind from = (Kind == StormMap.Kind.Storms || (Wet > 0.7 && Kind != StormMap.Kind.Clear)) && dice.NextDouble() < 0.3 + 0.4 * Wet ? StormMap.Kind.Storms : StormMap.Kind.Showers;
                    List<List<StormMap.Cell>> some = StormMap.Roll(from, x, z, ToX, ToZ, size, period, dice, Wet).Groups;
                    if (some.Count > 0) Add(some[0], false, false);
                }
            }
            return false;
        }

        // The storms as they stand: young and old ones smaller and lower.
        internal List<StormMap.Cell> Cells()
        {
            var all = new List<StormMap.Cell>();
            foreach (Brew b in brews)
            {
                double life = StormMap.Smooth(0, b.Grow, now - b.Born) * (1 - StormMap.Smooth(b.End - b.Fade, b.End, now));
                if (life <= 0) continue;
                foreach (StormMap.Cell c in b.Cells)
                {
                    StormMap.Cell d = c;
                    d.Power *= life; d.Radius *= 0.6 + 0.4 * life; d.Gone = 1 - life;
                    all.Add(d);
                }
            }
            return all;
        }
    }
}
