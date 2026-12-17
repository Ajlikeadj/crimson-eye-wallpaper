using System;
using System.Collections.Generic;

namespace CrimsonEyeNative
{
    /* ── The black roses ─────────────────────────────────── */
    /* A slow garden grows round the outside of the ward. Every so often a
       thorned stem pushes out from the edge of the circle, bends along its
       own arc and stops; then the head opens petal by petal into a black
       rose — dark blood petals with a pale bone rim and a bright spiral at
       the heart. The seal's heat (charge, lock-on, a pulse) makes the garden
       grow faster. When a rose is fully open it is baked once into the
       backdrop and costs nothing per frame after that, so the garden can
       keep filling the dark sides of the screen without touching the frame
       budget. */
    partial class Seal
    {
        public class Rose
        {
            public double ang0, curl, bend, r0, r1, seed, size;
            public double grow, bloom, speed, bspeed;
            public double hx, hy;
        }

        const int MaxRoses = 16;
        public readonly List<Rose> Roses = new List<Rose>();
        readonly List<Rose> rosesDone = new List<Rose>();
        double nextRose = 3.5;

        /* Three thorned briar strands creep round the dark gap between the
           ward and its roses, winding in and out. When they meet and close
           the loop the briar is baked into the backdrop, so it is only drawn
           live while it is still growing. */
        struct BriarPt { public double x, y; public int kind; public char ch; }
        BriarPt[] briar;
        int briarCount;
        double briarGrow;
        bool briarBaked;

        double BaseR { get { return Math.Min(W, H) * 0.43; } }
        double BaseCx { get { return W * 0.5; } }
        double BaseCy { get { return H * 0.487; } }

        void ResetRoses()
        {
            Roses.Clear();
            rosesDone.Clear();
            nextRose = 3.5;
            briarGrow = 0;
            briarBaked = false;
            BuildBriar();
        }

        void BuildBriar()
        {
            const int strands = 3;
            double R0 = BaseR, cx0 = BaseCx, cy0 = BaseCy;
            double arc = Num.TAU / strands;
            int per = Math.Max(40, (int)Math.Round((arc * R0 * 1.135) / (cellW * 0.82)));
            briarCount = per * strands;
            briar = new BriarPt[briarCount];
            double[] xs = new double[per], ys = new double[per];
            int idx = 0;
            for (int s = 0; s < strands; s++)
            {
                double a0 = s * arc + 0.38;
                for (int i = 0; i < per; i++)
                {
                    double u = (double)i / per;
                    double a = a0 + u * arc;
                    double rr = 1.165 + 0.030 * Math.Sin(i * 0.19 + s * 2.1)
                               + 0.012 * Math.Sin(i * 0.071 + s * 0.7);
                    xs[i] = cx0 + Math.Cos(a) * rr * R0;
                    ys[i] = cy0 + Math.Sin(a) * rr * R0;
                }
                for (int i = 0; i < per; i++)
                {
                    int ip = (i + per - 1) % per, inx = (i + 1) % per;
                    double tx = xs[inx] - xs[ip], ty = ys[inx] - ys[ip];
                    BriarPt p;
                    p.x = xs[i];
                    p.y = ys[i];
                    p.kind = 0;
                    p.ch = LineGlyph(tx, ty);
                    if (i % 31 == 17) p.kind = 2;          /* leaf */
                    else if (i % 53 == 29) p.kind = 3;     /* pale glint */
                    else if (i % 9 == 4) { p.kind = 1; p.ch = LineGlyph(-ty, tx); } /* thorn */
                    briar[idx++] = p;
                }
            }
        }

        void StepBriar(double dt)
        {
            if (briarBaked || briar == null) return;
            double heat = 1 + Charge * 2.4 + LockOn * 1.8 + Pulse * 1.4;
            briarGrow = Math.Min(1, briarGrow + dt * heat / 250.0);
            if (briarGrow >= 1 && Backdrop != null)
            {
                DrawBriar(Backdrop, 0, false);
                Backdrop.Unlock();
                briarBaked = true;
            }
        }

        void DrawBriar(Canvas g, double t, bool live)
        {
            if (briar == null || briarBaked) return;
            int vis = (int)(briarCount * briarGrow);
            for (int i = 0; i < vis; i++)
            {
                BriarPt p = briar[i];
                double tw = 0.78 + 0.22 * Math.Sin(i * 0.13 + t * 0.7);
                if (p.kind == 2)
                {
                    glyphs.Draw(g, '∙', 2, 5, 0.9, p.x, p.y);
                    glyphs.Draw(g, '·', 0, 4, 0.55, p.x + cellW, p.y - cellH * 0.4);
                }
                else if (p.kind == 3)
                {
                    glyphs.Draw(g, '·', 0, 5, 0.55 + 0.35 * tw * (live ? 1 : 0), p.x, p.y);
                }
                else if (p.kind == 1)
                {
                    glyphs.Draw(g, p.ch, 1, 4, 0.78, p.x, p.y);
                }
                else
                {
                    glyphs.Draw(g, p.ch, 2, 5, 0.9 * (live ? tw : 1), p.x, p.y);
                }
            }
            if (live && vis > 0 && vis < briarCount)
            {
                BriarPt tip = briar[vis - 1];
                glyphs.Draw(g, '✦', 4, 5, 0.85, tip.x, tip.y);
            }
        }

        static bool RoseClash(double ax, double ay, double asz, double bx, double by, double bsz)
        {
            double dx = ax - bx, dy = ay - by;
            return Math.Sqrt(dx * dx + dy * dy) < (asz + bsz) * 2.5;
        }

        /* Pick a spot in the field outside the ward where a whole rose, stem
           and petals, fits on screen and clear of the others. Because the
           ward nearly touches the top and bottom of the screen, those are
           mostly the dark left and right margins, with a few in the lower
           corners. */
        void SpawnRose()
        {
            if (Roses.Count + rosesDone.Count >= MaxRoses) return;
            double R0 = BaseR, cx0 = BaseCx, cy0 = BaseCy;

            for (int tries = 0; tries < 70; tries++)
            {
                double aH = rng.NextDouble() * Num.TAU;
                double r1 = 1.38 + rng.NextDouble() * 0.23;
                double size = R0 * (0.072 + rng.NextDouble() * 0.042);
                double hx = cx0 + Math.Cos(aH) * r1 * R0;
                double hy = cy0 + Math.Sin(aH) * r1 * R0;
                double mx = size * 2.0 + 18, my = size * 1.6 + 16;
                if (hx - mx < 0 || hx + mx > W || hy - my < 0 || hy + my > H) continue;

                bool clash = false;
                for (int i = 0; i < Roses.Count && !clash; i++)
                    clash = RoseClash(Roses[i].hx, Roses[i].hy, Roses[i].size, hx, hy, size);
                for (int i = 0; i < rosesDone.Count && !clash; i++)
                    clash = RoseClash(rosesDone[i].hx, rosesDone[i].hy, rosesDone[i].size, hx, hy, size);
                if (clash) continue;

                Rose rs = new Rose();
                rs.hx = hx; rs.hy = hy;
                rs.size = size;
                rs.r1 = r1;
                rs.r0 = 1.145;
                rs.curl = (rng.NextDouble() - 0.5) * 0.36;
                rs.bend = (rng.NextDouble() - 0.5) * 0.09;
                rs.ang0 = aH - rs.curl;
                rs.seed = rng.NextDouble() * Num.TAU;
                rs.grow = 0.01;
                rs.bloom = 0;
                rs.speed = 1.0 / (15 + rng.NextDouble() * 12);
                rs.bspeed = 1.0 / (5.5 + rng.NextDouble() * 3.5);
                Roses.Add(rs);
                return;
            }
        }

        void RosePoint(Rose r, double u, out double px, out double py)
        {
            /* a slow S-wiggle that dies away at both ends, so the stalk curls
               like a vine but still leaves the ward and meets its own head */
            double wig = 0.085 * Math.Sin(u * Math.PI) * Math.Sin(u * 6.3 + r.seed);
            double a = r.ang0 + r.curl * u + r.bend * Math.Sin(u * Math.PI) + wig;
            double rr = r.r0 + (r.r1 - r.r0) * u + 0.018 * Math.Sin(u * Math.PI * 2.0 + r.seed);
            px = BaseCx + Math.Cos(a) * rr * BaseR;
            py = BaseCy + Math.Sin(a) * rr * BaseR;
        }

        void StepRoses(double dt, double t)
        {
            StepBriar(dt);
            double heat = 1 + Charge * 3.0 + LockOn * 2.2 + Pulse * 1.6;
            if (t > nextRose && Roses.Count + rosesDone.Count < MaxRoses)
            {
                nextRose = t + 8 + rng.NextDouble() * 10;
                SpawnRose();
            }
            for (int i = Roses.Count - 1; i >= 0; i--)
            {
                Rose rs = Roses[i];
                if (rs.grow < 1)
                    rs.grow = Math.Min(1, rs.grow + dt * rs.speed * heat);
                else if (rs.bloom < 1)
                    rs.bloom = Math.Min(1, rs.bloom + dt * rs.bspeed * heat);

                if (rs.bloom >= 1)
                {
                    /* Fully open: fold it into the baked page for good. */
                    if (Backdrop != null)
                    {
                        DrawRose(Backdrop, rs, 0, 0, 0, false);
                        Backdrop.Unlock();
                    }
                    rosesDone.Add(rs);
                    Roses.RemoveAt(i);
                }
            }
        }

        void DrawRoses(Canvas g, double t)
        {
            DrawBriar(g, t, true);
            double heat = Num.Clamp(Charge * 0.55 + LockOn * 0.55 + Pulse * 0.5 + Beat * 0.22, 0, 1);
            double storm = Num.Clamp(Pulse * 0.9 + LockOn * 0.55, 0, 1);
            for (int i = 0; i < Roses.Count; i++) DrawRose(g, Roses[i], t, heat, storm, true);

            /* Roses already folded into the backdrop cannot move any more,
               but their loose petals and their burst on a pulse or lock-on
               are still drawn live, so the whole garden answers the seal. */
            for (int i = 0; i < rosesDone.Count; i++)
            {
                Rose rs = rosesDone[i];
                DrawRosePetals(g, rs.hx, rs.hy, rs.size, 1, rs.seed, heat, storm, t, true);
            }
            DrawRoseWave(g, t);
        }

        /* As a resonance wave spreads out through the typed page it visibly
           crosses the garden: every rose it passes lights up with a pale halo
           ring and a soft flare of aura, then cools behind the wave. */
        void DrawRoseWave(Canvas g, double t)
        {
            double age = t - fieldWaveT;
            if (age < 0 || age > 4.8) return;
            if (Roses.Count == 0 && rosesDone.Count == 0) return;
            double prog = age / 4.8;
            double hole = Math.Min(W, H) * 0.43 * 1.02 * 1.1;
            double far = Math.Sqrt(W * W + H * H) * 0.5 * 1.05;
            double e = 1 - (1 - prog) * (1 - prog);
            double waveR = hole + (far - hole) * e;
            double w = 80;
            double fade = (1 - prog) * Math.Min(1, 0.5 + age * 2.5);
            if (glowTex == null) glowTex = BuildGlowTex();
            for (int pass = 0; pass < 2; pass++)
            {
                List<Rose> list = pass == 0 ? rosesDone : Roses;
                for (int i = 0; i < list.Count; i++)
                {
                    Rose rs = list[i];
                    if (pass == 1 && (rs.bloom < 0.3 || rs.grow < 0.85)) continue;
                    double dx = rs.hx - BaseCx, dy = rs.hy - BaseCy;
                    double band = Math.Sqrt(dx * dx + dy * dy) - waveR;
                    if (band < -w || band > w) continue;
                    double k = 1 - Math.Abs(band) / w; k = Math.Pow(k, 1.4);
                    double a = k * fade;
                    g.Glow(rs.hx, rs.hy, rs.size * (2.5 + 1.0 * k), 0.22 * a, glowTex);
                    for (int j = 0; j < 16; j++)
                    {
                        double ang = j * (Num.TAU / 16) + t * 0.8 + rs.seed;
                        double rr = rs.size * (1.32 + 0.10 * k + 0.03 * Math.Sin(j * 1.9 + t * 3));
                        char ch = j % 4 == 0 ? '✦' : (j % 2 == 0 ? '∙' : '·');
                        int fam = j % 2 == 0 ? 5 : 4;
                        int lev = j % 4 == 0 ? 6 : 5;
                        glyphs.Draw(g, ch, fam, lev, a * (0.72 + 0.28 * Math.Sin(j * 1.3 + t * 4)),
                            rs.hx + Math.Cos(ang) * rr, rs.hy + Math.Sin(ang) * rr * 0.92);
                    }
                }
            }
        }

        /* Loose petals drifting off an open rose, plus the burst thrown
           outward on lock-on and pulses. Split out so baked roses can keep
           reacting even though their heads are part of the backdrop. */
        void DrawRosePetals(Canvas g, double hx, double hy, double S, double open, double seed,
            double heat, double storm, double t, bool live)
        {
            /* On lock-on and pulses an open rose sheds a burst of petals
               outward, carried off by a wind that is not there. */
            if (live && storm > 0.05 && open > 0.5)
            {
                for (int k = 0; k < 10; k++)
                {
                    double a = seed * 3.1 + k * 0.63 + t * 0.55;
                    double rr = S * (1.25 + 3.4 * storm * (0.45 + 0.55 * Math.Sin(k * 1.7 + seed * 2)) + 0.25 * Math.Sin(t * 1.3 + k));
                    double px = hx + Math.Cos(a) * rr, py = hy + Math.Sin(a) * rr * 0.9 + 0.3 * S * storm;
                    glyphs.Draw(g, k % 3 == 0 ? '·' : (k % 3 == 1 ? '∙' : ','), k % 2 == 0 ? 2 : 0, 5,
                        0.72 * storm * (0.55 + 0.45 * Math.Sin(k * 2.3 + t * 2)), px, py);
                }
            }

            /* Loose petals and sparks come off a rose once it is fully open. */
            if (live && open > 0.72)
            {
                for (int k = 0; k < 4; k++)
                {
                    double a = seed * 1.9 + k * 1.7 + t * (0.10 + 0.035 * k);
                    double rr = S * (1.22 + 0.42 * k) * (0.85 + 0.15 * Math.Sin(t * 0.6 + k + seed));
                    double tw = 0.5 + 0.5 * Math.Sin(t * (0.9 + 0.3 * k) + k * 2.1 + seed);
                    char ch = k == 0 ? '·' : (k == 1 ? '∙' : (k == 2 ? '·' : '✦'));
                    int fam = k == 3 ? 4 : (k == 2 ? 0 : 2);
                    int lev = k == 3 ? (tw > 0.75 ? 6 : 5) : (tw > 0.6 ? 5 : 4);
                    glyphs.Draw(g, ch, fam, lev, (0.25 + 0.55 * tw * tw) * (open - 0.72) / 0.28 * (0.8 + 0.4 * heat),
                        hx + Math.Cos(a) * rr, hy + Math.Sin(a) * rr * 0.92);
                }
            }
        }

        void DrawRose(Canvas g, Rose rs, double t, double heat, double storm, bool live)
        {
            if (rs.grow <= 0) return;

            /* ── the stem: a bent, thorned stalk climbing out from the ward ── */
            double len = (rs.r1 - rs.r0) * BaseR;
            int total = Math.Max(4, (int)Math.Round(len / (cellH * 0.68)));
            int vis = Math.Max(1, (int)Math.Ceiling(total * Num.Clamp(rs.grow, 0, 1)));
            double qx = 0, qy = 0;
            double[] leafU = { 0.42, 0.68 };
            for (int k = 0; k <= vis; k++)
            {
                double u = (double)k / total;
                double px, py;
                RosePoint(rs, u, out px, out py);
                if (k == 0) { qx = px; qy = py; continue; }

                double dx = px - qx, dy = py - qy;
                char ch = LineGlyph(dx, dy);
                glyphs.Draw(g, ch, 2, 5, 0.95, px, py);

                /* small thorns alternating sides */
                if (k % 4 == 2 && k < vis)
                {
                    double dl = Math.Sqrt(dx * dx + dy * dy) + 1e-6;
                    double nx = -dy / dl, ny = dx / dl;
                    double side = (k % 8 == 2) ? 1 : -1;
                    char th = Math.Abs(nx) > Math.Abs(ny) ? '─' : '│';
                    glyphs.Draw(g, th, 2, 4, 0.8, px + nx * side * cellW * 0.95, py + ny * side * cellH * 0.62);
                }

                /* a pair of leaves on the stalk, dark with a faint bone vein */
                for (int lf = 0; lf < leafU.Length; lf++)
                {
                    if (Math.Abs(u - leafU[lf]) < 0.5 / total)
                    {
                        double dl = Math.Sqrt(dx * dx + dy * dy) + 1e-6;
                        double nx = -dy / dl, ny = dx / dl;
                        double side = leafU[lf] < 0.5 ? 1 : -1;
                        for (int j = 1; j <= 3; j++)
                        {
                            double lx = px + nx * side * j * cellW * 1.15 + dx / dl * j * cellW * 0.5;
                            double ly = py + ny * side * j * cellH * 0.5 - j * cellH * 0.22;
                            glyphs.Draw(g, j == 3 ? '·' : '∙', j == 3 ? 0 : 2, j == 3 ? 4 : 5,
                                (j == 3 ? 0.6 : 0.9), lx, ly);
                        }
                    }
                }
                qx = px; qy = py;
            }

            if (rs.grow < 1 || rs.bloom <= 0.001)
            {
                /* still a bud: a tight dark knot at the tip of the stalk */
                double tipx, tipy;
                RosePoint(rs, Math.Min(1, rs.grow), out tipx, out tipy);
                double bs = rs.size * 0.30;
                glyphs.Draw(g, '∙', 2, 6, 0.95, tipx, tipy);
                glyphs.Draw(g, '·', 0, 5, 0.75, tipx - cellW * 0.7, tipy - cellH * 0.4);
                glyphs.Draw(g, '·', 2, 5, 0.85, tipx + cellW * 0.7, tipy + cellH * 0.35);
                return;
            }

            DrawRoseHead(g, rs.hx, rs.hy, rs.size, rs.bloom, rs.seed, heat, storm, t, live, rs.curl);
        }

        /* A rose head, seen from above: six dark outer petals unfurling in
           turn (blood-black bodies with a thin bone rim on each lip), five
           paler inner petals half-open round the heart, and a tight bright
           spiral at the centre. `dir` only shifts the petal notch so two
           neighbouring roses never face the same way. */
        void DrawRoseHead(Canvas g, double hx, double hy, double S, double open, double seed,
            double heat, double storm, double t, bool live, double dir)
        {
            /* A soft crimson aura under the bloom, strongest as it opens and
               when the seal is running hot: the roses are not just etched
               into the page, they are smouldering in it. */
            if (glowTex == null) glowTex = BuildGlowTex();
            g.Glow(hx, hy, S * (2.1 + 0.8 * open), (0.08 + 0.14 * open) * (0.7 + 0.7 * heat), glowTex);

            DrawRosePetals(g, hx, hy, S, open, seed, heat, storm, t, live);

            /* ── outer petals: six dark scallops ── */
            const int pc = 6;
            double dO = S * 0.52, rp = S * 0.50, span = 1.12;
            for (int p = 0; p < pc; p++)
            {
                double pp = Num.Clamp((open - p * 0.05) / 0.62, 0, 1);
                if (pp <= 0.03) continue;
                double pa = seed + (p + 0.5) * Num.TAU / pc + dir * 1.7;
                double od = dO * (0.30 + 0.70 * pp), prr = rp * (0.40 + 0.60 * pp);
                double ox = hx + Math.Cos(pa) * od, oy = hy + Math.Sin(pa) * od * 0.95;
                int n = Math.Max(6, (int)Math.Round((2 * span * prr) / (cellW * 0.95)));
                for (int k = 0; k <= n; k++)
                {
                    double da = ((double)k / n - 0.5) * 2 * span;
                    double a = pa + da;
                    double px = ox + Math.Cos(a) * prr;
                    double py = oy + Math.Sin(a) * prr * 0.95;
                    double tip = 1 - Math.Abs(da) / span;      // 1 at the petal's outer lip
                    if (k == n / 2)
                    {
                        /* one spark on the petal tip, brighter as the rose opens
                           and when the seal is hot */
                        glyphs.Draw(g, pp > 0.9 && heat > 0.35 ? '✦' : '·', heat > 0.35 ? 4 : 0, 5,
                            (0.6 + 0.35 * pp) * (0.85 + 0.3 * heat), px, py);
                    }
                    else if (tip > 0.88)
                    {
                        /* a thin bone catch-light on the lip of the petal */
                        glyphs.Draw(g, '·', 0, 4, (0.5 + 0.3 * pp) * (0.8 + 0.3 * heat), px, py);
                    }
                    else if (tip > 0.35)
                    {
                        /* petal lip: dark blood, so the bloom stays black */
                        glyphs.Draw(g, '·', 2, 6, 0.92 * pp, px, py);
                    }
                    else
                    {
                        glyphs.Draw(g, '∙', 2, 4, 0.75 * pp, px, py);
                    }
                }
            }

            /* ── inner petals: five pale ones round the heart ── */
            const int ic = 5;
            double dI = S * 0.28, rI = S * 0.32, spanI = 0.95;
            for (int p = 0; p < ic; p++)
            {
                double pp = Num.Clamp((open - 0.25 - p * 0.03) / 0.55, 0, 1);
                if (pp <= 0.03) continue;
                double pa = seed + (p + 0.5) * Num.TAU / ic + dir * 1.7 + 0.5;
                double od = dI * (0.45 + 0.55 * pp), prr = rI * (0.5 + 0.5 * pp);
                double ox = hx + Math.Cos(pa) * od, oy = hy + Math.Sin(pa) * od * 0.95;
                int n = Math.Max(5, (int)Math.Round((2 * spanI * prr) / (cellW * 0.95)));
                for (int k = 0; k <= n; k++)
                {
                    double da = ((double)k / n - 0.5) * 2 * spanI;
                    double a = pa + da;
                    double px = ox + Math.Cos(a) * prr;
                    double py = oy + Math.Sin(a) * prr * 0.95;
                    double tip = 1 - Math.Abs(da) / spanI;
                    if (tip > 0.4) glyphs.Draw(g, '·', 0, 4, 0.72 * pp, px, py);
                    else glyphs.Draw(g, '∙', 1, 4, 0.75 * pp, px, py);
                }
            }

            /* ── the heart: a bright spiral tightening into the bud ── */
            double S2 = S * (0.20 + 0.80 * open);
            double turns = 1.5 + 0.35 * open;
            double total = turns * Num.TAU * S2 * 0.24;
            int sn = Math.Max(8, (int)Math.Round(total / (cellW * 0.80)));
            double spin = seed * 0.7 + (live ? t * 0.04 : 0);
            for (int k = 0; k <= sn; k++)
            {
                double u = (double)k / sn;
                double a = spin + u * turns * Num.TAU;
                double r = S2 * (0.05 + 0.30 * Math.Pow(u, 0.85));
                double px = hx + Math.Cos(a) * r;
                double py = hy + Math.Sin(a) * r * 0.95;
                int fam = u < 0.4 ? 4 : (u < 0.75 ? 0 : 1);
                int lev = u < 0.4 ? 6 : 5;
                glyphs.Draw(g, u > 0.5 && k % 4 == 0 ? '∙' : '·', fam, lev,
                    (0.95 - 0.3 * u) * (0.55 + 0.45 * open), px, py);
            }

            /* a dark hollow right at the centre, and one spark when hot */
            glyphs.Draw(g, '•', 2, 5, 0.9, hx, hy);
            if (live && heat > 0.5)
                glyphs.Draw(g, '✦', 4, 6, 0.9 * heat, hx, hy);
        }
    }
}
