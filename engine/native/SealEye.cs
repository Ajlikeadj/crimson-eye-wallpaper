/* Crimson Eye Seal — native renderer, the eye and the weather around it.
   The eye is the only part that changes every frame, so it is the only part
   drawn per cell; everything outside it is baked. */

using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace CrimsonEyeNative
{
    partial class Seal
    {
        struct Put { public int x, y; public char c; }

        Put[][] bucket = new Put[0][];
        int[] bucketN = new int[0];
        const int BucketCap = 1600;

        void EnsureBuckets()
        {
            if (bucket.Length == Pal.Buckets) return;
            bucket = new Put[Pal.Buckets][];
            bucketN = new int[Pal.Buckets];
            for (int i = 0; i < Pal.Buckets; i++) bucket[i] = new Put[BucketCap];
        }

        void Place(int fam, int lev, double x, double y, char c)
        {
            if (bucket.Length != Pal.Buckets) return;
            int b = fam * Pal.Levels + lev;
            if (b < 0) b = 0; if (b > Pal.Buckets - 1) b = Pal.Buckets - 1;
            int n = bucketN[b];
            if (n >= BucketCap) return;
            Put p;
            p.x = (int)Math.Round(x);
            p.y = (int)Math.Round(y);
            p.c = c;
            bucket[b][n] = p;
            bucketN[b] = n + 1;
        }

        void DrawBuckets(Canvas g)
        {
            for (int b = 0; b < Pal.Buckets; b++)
            {
                int n = bucketN[b];
                if (n == 0) continue;
                Color c = Pal.Solid(b / Pal.Levels, b % Pal.Levels);
                Put[] arr = bucket[b];
                for (int i = 0; i < n; i++)
                    glyphs.Draw(g, arr[i].c, c, arr[i].x, arr[i].y);
                bucketN[b] = 0;
            }
        }

        /* ── dust ────────────────────────────────────────── */
        void DrawDust(double t)
        {
            if (dust.Length == 0) return;
            for (int i = 0; i < dust.Length; i++)
            {
                Speck d = dust[i];
                double tw = 0.5 + 0.5 * Math.Sin(t * (d.kind != 0 ? 1.4 : 0.9) + d.phase);
                if (tw <= (d.kind != 0 ? 0.45 : 0.35)) continue;
                int gl = d.kind != 0 ? 1 + (tw > 0.85 ? 2 : 0) : 1 + (tw > 0.82 ? 1 : 0);
                Place(d.fam, gl, d.x, d.y, DustGlyphs[d.gi][0]);
            }
        }

        /* ── the eye ─────────────────────────────────────── */
        void DrawEyeCells(double t)
        {
            EnsureBuckets();

            double open = Num.Clamp(Open, 0, 1);
            double dil = 1 + Watch * 0.22 + Stare * 0.1 + Pulse * 0.06 + Beat * 0.02 + LockOn * 0.05;
            double dilW = 1 + (dil - 1) * 2.2;
            double irisR = 0.252 * (1 + 0.012 * Math.Sin(t * 1.1)) * (1 + 0.035 * Charge);

            double eyeU = EyeW + 0.06;
            double eyeV = Math.Max(EyeTop, EyeBot) + 0.1;
            int i0 = Math.Max(0, (int)Math.Floor((cx - eyeU * R) / cellW) - 1);
            int i1 = Math.Min(cols - 1, (int)Math.Ceiling((cx + eyeU * R) / cellW) + 1);
            int j0 = Math.Max(0, (int)Math.Floor((cy - eyeV * R) / cellH) - 1);
            int j1 = Math.Min(rows - 1, (int)Math.Ceiling((cy + eyeV * R) / cellH) + 1);

            for (int j = j0; j <= j1; j++)
            {
                double py = (j + 0.5) * cellH;
                double dy = py - cy;

                for (int i = i0; i <= i1; i++)
                {
                    double px = (i + 0.5) * cellW;
                    double dx = px - cx;
                    int idx = j * cols + i;
                    if (idx < 0 || idx >= noiseA.Length) continue;
                    double eu = dx / R;
                    double ev = dy / R;

                    char gl2 = '\0';
                    int gf = 0, gl = 0;

                    if (Math.Abs(eu) < EyeW + 0.03 && Math.Abs(ev) < eyeV)
                    {
                        double uT = Math.Min(1, Math.Abs(eu) / EyeW);
                        double lidTop = EyeTop * ShapeTop(uT) * open;
                        double lidBot = EyeBot * ShapeBot(uT) * open;

                        if (ev > -lidTop && ev < lidBot)
                        {
                            double du = eu - GazeX;
                            double dv = ev - GazeY;
                            double ir = Math.Sqrt(du * du + dv * dv);
                            bool closed = open < 0.14;

                            if (closed)
                            {
                                if (Math.Abs(ev) < 0.011 && uT < 0.84)
                                {
                                    gl2 = '─'; gf = 3; gl = uT > 0.7 ? 3 : 5;
                                }
                            }
                            else if (ir < irisR * 1.005)
                            {
                                double ia = Math.Atan2(dv, du);
                                double rimT = ir / irisR;
                                /* Locked on, the slit tightens rather than
                                   widens: a fixed, narrow stare. */
                                double pw = irisR * 0.112 * dilW * (1 - 0.55 * LockOn) * (1 - 0.38 * Glare)
                                          * (1 - 0.5 * Startle);
                                double ph = irisR * 0.58 * (1 + (dil - 1) * 0.3) * (1 + 0.08 * LockOn);

                                /* The slit is not a clean ellipse: it is torn
                                   along its length, which is what makes it read
                                   as something other than a cat's pupil. */
                                double tear = 1
                                    + 0.06 * Math.Sin(dv / ph * 9.5 + t * 1.3)
                                    + 0.035 * Math.Sin(dv / ph * 21 - t * 0.8);
                                double pe = Math.Sqrt((du * du) / (pw * pw) + (dv * dv) / (ph * ph)) / tear;

                                if (pe < 1)
                                {
                                    /* Inside the slit: near-black, with the heat
                                       showing only at the tear line itself. */
                                    if (pe > 0.86)
                                    {
                                        gl2 = pe > 0.95 ? '∙' : '·';
                                        gf = 2; gl = 3;
                                    }
                                    else if (pe > 0.62 && noiseA[idx] > 0.82)
                                    {
                                        gl2 = '·'; gf = 2; gl = 2;
                                    }
                                }
                                else if (pe < 1.15)
                                {
                                    /* the burnt edge of the slit: heat only in
                                       short bursts, so it does not glow */
                                    if (noiseB[idx] > 0.55) { gl2 = ':'; gf = 2; gl = 5; }
                                    else { gl2 = '·'; gf = 2; gl = 3; }
                                }
                                else if (rimT > 0.9)
                                {
                                    if (noiseA[idx] > 0.4) { gl2 = '·'; gf = 2; gl = 4; }
                                }
                                else
                                {
                                    double fib = Math.Abs(Math.Sin(ia * 20 + 0.35));
                                    double collar = Math.Abs(rimT - 0.46);
                                    double nn = noiseA[idx] * 0.6 + noiseB[idx] * 0.4;
                                    double dens = 0.44 + 0.34 * rimT;
                                    /* palette levels stop at 6: clamp there, or a
                                       hot lock-on or glare would index past the table */
                                    int hot = (int)Num.Clamp(5 + Math.Round(Charge * 1.0 + Pulse * 0.45 + LockOn * 1.0 + Glare * 0.8), 5, 6);
                                    if (collar < 0.045)
                                    {
                                        gl2 = '·'; gf = 3; gl = 6;
                                    }
                                    else if (fib > 0.9)
                                    {
                                        gl2 = LineGlyph(du, dv); gf = 3; gl = hot;
                                    }
                                    else if (nn < dens)
                                    {
                                        gl2 = '·'; gf = 1;
                                        gl = (int)Num.Clamp(hot + (rimT > 0.68 ? 1 : 0), 3, 6);
                                    }
                                }
                            }
                            else if (ir < irisR * 1.05)
                            {
                                if (noiseA[idx] > 0.72) { gl2 = '·'; gf = 2; gl = 2; }
                            }
                            else
                            {
                                double corner = uT;
                                bool upper = ev < -lidTop * 0.7;
                                bool lower = ev > lidBot * 0.72;
                                double nn = noiseA[idx];
                                double wet = 0.5 + 0.5 * Math.Sin(eu * 17 - ev * 11 - t * 0.6);

                                /* Bloodshot: the sclera is a red organ, not a
                                   white one. Only the corners keep any bone. */
                                double heat = Num.Clamp(1 - (ir - irisR * 1.02) / (irisR * 0.9), 0, 1);
                                bool bloody = heat > 0.1 && nn < 0.34 + heat * 0.62;

                                if (upper)
                                {
                                    if (nn > 0.72) { gl2 = '·'; gf = bloody ? 2 : 0; gl = 3; }
                                }
                                else if (nn > 0.5)
                                {
                                    gl2 = nn > 0.94 ? '+' : nn > 0.8 ? ':' : nn > 0.7 ? '.' : '·';
                                    gf = bloody ? 2 : 0;
                                    int lvl = 5 - (lower ? 1 : 0) - (corner > 0.78 ? 1 : 0);
                                    if (wet > 0.9) lvl += 1;
                                    if (bloody) lvl -= 2;
                                    gl = (int)Num.Clamp(lvl, bloody ? 2 : 4, bloody ? 3 : 6);
                                }

                                if (corner > 0.62 && noiseB[idx] > 0.94)
                                {
                                    gl2 = noiseC[idx] > 0.5 ? '╱' : '·';
                                    gf = 2; gl = 2;
                                }
                            }

                            double hx = GazeX - 0.075, hy = GazeY - 0.085;
                            double hd = Math.Sqrt((eu - hx) * (eu - hx) + (ev - hy) * (ev - hy));
                            if (open > 0.22 && hd < 0.026)
                            {
                                gl2 = hd < 0.013 ? '✦' : '·';
                                gf = 5; gl = 6;
                            }
                            double hx2 = GazeX + 0.08, hy2 = GazeY + 0.08;
                            double hd2 = Math.Sqrt((eu - hx2) * (eu - hx2) + (ev - hy2) * (ev - hy2));
                            if (open > 0.22 && hd2 < 0.01)
                            {
                                gl2 = '·'; gf = 4; gl = 5;
                            }

                            /* Locked on, the iris picks up a cold ring at its
                               outer edge: the one cold note in the whole seal. */
                            if (LockOn > 0.15 && ir < irisR * 1.02 &&
                                Math.Abs(ir / irisR - 0.955) < 0.032 && noiseB[idx] > 0.55)
                            {
                                gl2 = '·'; gf = 5; gl = 5;
                            }
                        }
                    }

                    if (gl2 != '\0') Place(gf, gl, px, py, gl2);
                }
            }
        }

        /* ── the lash line ───────────────────────────────── */
        void DrawEyeOutline(Canvas g, double t, double open)
        {
            double ox = cx + GazeX * 0.16 * R;
            double span = EyeW * R;
            int n = Math.Max(26, (int)Math.Round((span * 2) / (cellW * 0.95)));
            double glow = 0.55 + 0.45 * Math.Sin(t * 0.9);

            for (int side = -1; side <= 1; side += 2)
            {
                for (int i = 0; i <= n; i++)
                {
                    double u = Num.Lerp(-0.97, 0.97, (double)i / n);
                    double uT = Math.Abs(u);
                    double ev = side * (side < 0 ? EyeTop * ShapeTop(uT) : EyeBot * ShapeBot(uT)) * open;
                    double gx = ox + u * EyeW * R;
                    double gy = cy + ev * R;

                    double u2 = Math.Min(0.97, Math.Abs(u) + 0.02);
                    double ev2 = side * (side < 0 ? EyeTop * ShapeTop(u2) : EyeBot * ShapeBot(u2)) * open;
                    double slope = (ev2 - ev) / ((u2 - uT) * EyeW) * (u < 0 ? -1 : 1);
                    char glyph = open < 0.2 ? '─' : LineGlyph(1, slope * 1.15);

                    bool hot = uT > 0.82;

                    /* The upper lid is heavy and dark, the lower one catches the
                       light: that asymmetry is most of the menace. */
                    if (side < 0)
                    {
                        if (hot) glyphs.Draw(g, glyph, 2, 2, 0.5, gx, gy);
                        else glyphs.Draw(g, glyph, 2, 3, 0.78, gx, gy);
                    }
                    else
                    {
                        if (hot) glyphs.Draw(g, glyph, 2, 4, 0.4, gx, gy);
                        else glyphs.Draw(g, glyph, 4, 5, 0.72 + glow * 0.22, gx, gy);
                    }
                }
            }

            /* Corner barbs, swept out and up past the tip of the eye. */
            if (open > 0.3)
            {
                for (int side = -1; side <= 1; side += 2)
                {
                    for (int k = 0; k < 3; k++)
                    {
                        double u = 0.84 + k * 0.05;
                        double ex = ox + side * u * EyeW * R;
                        double ey = cy - (EyeTop * ShapeTop(u) * open - 0.012) * R;
                        double len = (0.035 + 0.028 * k) * open;
                        int steps = Math.Max(1, (int)Math.Round((len * R) / cellH));
                        for (int m = 1; m <= steps; m++)
                        {
                            double tt = (double)m / steps;
                            double gx = ex + side * tt * len * R * 0.9;
                            double gy = ey - tt * len * R * 1.5;
                            glyphs.Draw(g, m == steps ? '·' : LineGlyph(side * 0.9, -1.5),
                                m == steps ? 3 : 1, m == steps ? 5 : 4,
                                (1 - tt * 0.7) * 0.5, gx, gy);
                        }
                    }
                }
            }
        }

        /* ── the hood ────────────────────────────────────── */
        /* No brow and no horns: the weight sits on the lid itself. A dense band
           of ink just above the upper lid, heaviest along the lid line and
           thinning upward, so the eye reads as looking out from under a heavy
           hood. It is clipped to the eye's own width, so it never becomes a
           face. */
        void DrawLidShadow(Canvas g, double t, double open)
        {
            if (open < 0.25) return;

            double ox = cx + GazeX * 0.16 * R;
            int span = Math.Max(30, (int)Math.Round((EyeW * 2.0 * R) / cellW));

            for (int i = 0; i <= span; i++)
            {
                double u = Num.Lerp(-0.985, 0.985, (double)i / span);
                double uT = Math.Abs(u);
                double lid = EyeTop * ShapeTop(uT) * open;

                /* deepest over the pupil, gone by the corners */
                double depth = 0.055 * Math.Pow(1 - uT * uT, 0.5) * (0.7 + 0.3 * open);
                double depthR = depth * R;
                if (depthR < cellH * 0.5) continue;

                int rows = (int)Math.Round(depthR / cellH);
                for (int r = 0; r <= rows; r++)
                {
                    double tt = (double)r / Math.Max(1, rows);
                    double gy = cy - (lid + 0.004 + tt * depth) * R;
                    double gx = ox + u * EyeW * R;
                    double nn = 0.5 + 0.5 * Math.Sin(i * 12.9898 + r * 78.233);

                    /* solid right at the lid, breaking up quickly above it */
                    double dens = 1.04 - tt * 0.85 - uT * uT * 0.3;
                    if (nn > dens) continue;

                    int lev = tt < 0.35 ? 3 : 1;
                    glyphs.Draw(g, r == 0 ? '─' : '·', 0, lev, 0.55 - tt * 0.3, gx, gy);
                }
            }
        }

        /* Bloodshot veins, drawn from the corners into the sclera. */
        void DrawVeins(Canvas g, double t, double open)
        {
            if (open < 0.45) return;
            double ox = cx + GazeX * 0.16 * R;
            double irisPx = 0.252 * R;

            for (int side = -1; side <= 1; side += 2)
            {
                for (int v = 0; v < 3; v++)
                {
                    double y0 = (0.06 - v * 0.055) * R;
                    double sx = ox + side * EyeW * R * 0.95;
                    double ex = ox + side * irisPx * 1.35;
                    int steps = 12;
                    double prevX = 0, prevY = 0;
                    for (int k = 0; k <= steps; k++)
                    {
                        double tt = (double)k / steps;
                        double gx = Num.Lerp(sx, ex, tt);
                        double gy = cy + y0 + Math.Sin(tt * 6.4 + v * 2.1) * 0.012 * R * (0.4 + tt);
                        if (!ClipEye(gx, gy, open)) { prevX = gx; prevY = gy; continue; }
                        char ch = k == 0 ? '·' : LineGlyph(gx - prevX, gy - prevY);
                        prevX = gx; prevY = gy;
                        glyphs.Draw(g, ch, 2, 3, (1 - tt) * 0.34, gx, gy);
                    }
                }
            }
        }

        /* ── rim, spikes and pupil edge ──────────────────── */
        void DrawEyeRims(Canvas g, double t, double irisPx, double open)
        {
            if (open < 0.2) return;
            double ox = cx + GazeX * R;
            double oy = cy + GazeY * R;

            int n = Math.Max(24, (int)Math.Round((Num.TAU * irisPx) / (cellW * 0.34)));
            for (int i = 0; i < n; i++)
            {
                double a = ((double)i / n) * Num.TAU + RotA * 0.02;
                double gx = ox + Math.Cos(a) * irisPx * 0.985;
                double gy = oy + Math.Sin(a) * irisPx * 0.985;
                if (!ClipEye(gx, gy, open)) continue;
                if (i % 11 == 0) glyphs.Draw(g, '·', Pal.Solid(4, 6), gx, gy);
                else glyphs.Draw(g, '·', 3, 5, 0.55, gx, gy);
            }

            for (int i = 0; i < 14; i++)
            {
                double a = ((double)i / 14) * Num.TAU + 0.18;
                double len = 0.055 + 0.03 * ((i * 5) % 3);
                for (int k = 0; k < 4; k++)
                {
                    double rr = (0.86 + ((double)k / 4) * len) * irisPx;
                    double gx = ox + Math.Cos(a) * rr;
                    double gy = oy + Math.Sin(a) * rr;
                    if (!ClipEye(gx, gy, open)) continue;
                    if (k == 0) glyphs.Draw(g, '·', Pal.Solid(3, 6), gx, gy);
                    else glyphs.Draw(g, '·', 3, 4, 0.8 - k * 0.16, gx, gy);
                }
            }

            double dil = 1 + Watch * 0.22 + Stare * 0.1 + Pulse * 0.06 + Beat * 0.02 + LockOn * 0.05;
            double dilW = 1 + (dil - 1) * 2.2;
            double pw2 = irisPx * 0.112 * dilW * (1 - 0.55 * LockOn);
            double ph2 = irisPx * 0.58 * (1 + (dil - 1) * 0.3) * (1 + 0.08 * LockOn);
            int m = Math.Max(20, (int)Math.Round((Num.TAU * Math.Sqrt((pw2 * pw2 + ph2 * ph2) / 2)) / (cellW * 0.4)));
            for (int i = 0; i < m; i++)
            {
                double a = ((double)i / m) * Num.TAU;
                double gx = ox + Math.Cos(a) * pw2;
                double gy = oy + Math.Sin(a) * ph2;
                if (!ClipEye(gx, gy, open)) continue;
                if (i % 4 == 0) glyphs.Draw(g, '·', Pal.Solid(4, 6), gx, gy);
                else glyphs.Draw(g, '·', Pal.Solid(3, 6), gx, gy);
            }

            /* Locked on, the iris throws a hard fan of rays at the lids. */
            if (LockOn > 0.03)
            {
                int rays = 20;
                for (int i = 0; i < rays; i++)
                {
                    double a = ((double)i / rays) * Num.TAU + RotA * 0.12;
                    double tip = 1.06 + 0.4 * LockOn * (0.5 + 0.5 * Math.Sin(i * 2.3));
                    for (int k = 0; k < 5; k++)
                    {
                        double rr = irisPx * Num.Lerp(1.03, tip, k / 4.0);
                        double gx = ox + Math.Cos(a) * rr;
                        double gy = oy + Math.Sin(a) * rr;
                        if (!ClipEye(gx, gy, open)) continue;
                        bool cold = (i % 5) == 0;
                        glyphs.Draw(g, k == 4 ? '·' : LineGlyph(Math.Cos(a), Math.Sin(a)),
                            cold ? 5 : 3, cold ? 5 : 4,
                            0.6 * LockOn * (1 - k * 0.16), gx, gy);
                    }
                }
            }
        }

        bool ClipEye(double gx, double gy, double open)
        {
            double eu = (gx - cx) / R;
            double ev = (gy - cy) / R;
            if (Math.Abs(eu) > EyeW) return false;
            double uT = Math.Abs(eu) / EyeW;
            double top = EyeTop * ShapeTop(uT) * open;
            double bot = EyeBot * ShapeBot(uT) * open;
            return ev > -top + 0.008 && ev < bot - 0.008;
        }

        /* ── inscription outside the ward ────────────────── */
        void DrawArcText(Canvas g, double t)
        {
            string text = "OCULUS · SANGUINIS · SIGILLUM";
            double rad = R * 1.1;
            double step = (fontSize * 0.8) / rad;
            double start = -Math.PI / 2 - (step * text.Length) / 2;

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                double a = start + step * i;
                double flick = 0.55 + 0.45 * Math.Sin(t * 0.8 + i * 0.9);
                Color c;
                if (ch == '·')
                {
                    c = Color.FromArgb(122, 255, 116, 94);
                }
                else
                {
                    int gg = 158 + (int)Math.Round(flick * 52);
                    int bb = 132 + (int)Math.Round(flick * 44);
                    int aa = (int)Math.Round((0.34 + flick * 0.28) * 255);
                    c = Color.FromArgb(aa, 255, gg, bb);
                }
                GlyphRotated(g, ch, c, cx + Math.Cos(a) * rad, cy + Math.Sin(a) * rad, a + Math.PI / 2);
            }
        }

        void GlyphRotated(Canvas g, char ch, Color c, double x, double y, double angle)
        {
            int argb = c.ToArgb();
            g.BlitRotated(glyphs.Get(ch), x, y, angle,
                (uint)(argb & 0x00FFFFFF), (uint)((argb >> 24) & 0xFF));
        }

        /* ── orbiters ────────────────────────────────────── */
        void DrawOrbiters(Canvas g, double t)
        {
            double[] bs = { 0.6, 2.4, 4.4 };
            double[] sp = { 0.19, -0.13, 0.24 };
            char[] gl = { '✦', '◆', '✧' };
            int[] fam = { 4, 1, 3 };
            for (int i = 0; i < 3; i++)
            {
                double a = bs[i] + t * sp[i] + RotA * 0.2;
                double px = cx + Math.Cos(a) * 1.032 * R;
                double py = cy + Math.Sin(a) * 1.032 * R;
                glyphs.Draw(g, gl[i], Pal.Solid(fam[i], 6), SnapX(px), SnapY(py));
            }

            /* two small marks riding the inner dotted ring in opposite
               directions */
            double[] ib = { 1.1, 4.2 };
            double[] isp = { 0.21, -0.16 };
            for (int i = 0; i < 2; i++)
            {
                double a = ib[i] + t * isp[i] - RotB * 0.22;
                double px = cx + Math.Cos(a) * 0.672 * R;
                double py = cy + Math.Sin(a) * 0.672 * R;
                glyphs.Draw(g, i == 0 ? '✧' : '·', i == 0 ? 4 : 5, 6, 0.95, SnapX(px), SnapY(py));
            }
        }

        /* ── embers ──────────────────────────────────────── */
        void DrawEmbers(Canvas g, double t)
        {
            for (int i = 0; i < Embers.Count; i++)
            {
                Ember em = Embers[i];
                double life = em.life / em.max;
                double fade = Math.Sin(Num.Clamp(life, 0, 1) * Math.PI);
                if (fade <= 0.05) continue;
                double px = cx + (em.x + Math.Sin(t * 0.8 + em.sway) * 0.03) * R;
                double py = cy + em.y * R;
                if (px < -cellW || px > W + cellW || py < -cellH || py > H + cellH) continue;

                double eu = (px - cx) / R;
                double ev = (py - cy) / R;
                if (Math.Abs(eu) < EyeW + 0.025 && Math.Abs(ev) < Math.Max(EyeTop, EyeBot) + 0.09)
                {
                    double uT = Math.Abs(eu) / EyeW;
                    if (uT < 1)
                    {
                        double top = EyeTop * ShapeTop(uT);
                        double bot = EyeBot * ShapeBot(uT);
                        if (ev > -top - 0.04 && ev < bot + 0.04) continue;
                    }
                }

                int lev = (int)Num.Clamp(Math.Round(2 + fade * 3 + (em.size)), 1, 6);
                int fam = em.glyph == '·' ? 1 : 3;
                glyphs.Draw(g, em.glyph, Pal.Solid(fam, lev), SnapX(px), SnapY(py));
            }
        }

        /* ── blood leaving the seal ──────────────────────── */
        void DrawDrips(Canvas g, double t)
        {
            for (int i = 0; i < Drips.Count; i++)
            {
                Drip d = Drips[i];
                double fade = Num.Clamp(d.life * 2.5, 0, 1) * Num.Clamp((d.max - d.life) * 1.4, 0, 1);
                if (fade <= 0.02) continue;
                double bx = SnapX(cx + d.x * R);
                double headY = cy + d.y * R;
                double top = cy + d.y0 * R;

                int seg = 0;
                for (double ty = headY - cellH; ty > top && seg < 5; ty -= cellH, seg++)
                    glyphs.Draw(g, '│', 1, 3, (0.5 - seg * 0.09) * fade, bx, SnapY(ty));

                glyphs.Draw(g, '·', 1, 5, 0.95 * fade, bx, SnapY(headY));
            }
        }

        /* ── shockwaves ──────────────────────────────────── */
        void DrawRipples(Canvas g, double t)
        {
            for (int k = 0; k < Ripples.Count; k++)
            {
                Ripple rp = Ripples[k];
                double wv = Num.Clamp(rp.life, 0, 1);
                if (rp.r < 0.09 || wv <= 0.34) continue;
                double rad = rp.r * R;
                int count = Math.Min(520, Math.Max(8, (int)Math.Round((Num.TAU * rad) / (cellW * 1.2))));
                int lev = (int)Num.Clamp(2 + Math.Round(wv * 4), 2, 6);
                for (int i = 0; i < count; i++)
                {
                    double a = ((double)i / count) * Num.TAU;
                    char ch = wv > 0.8 ? LineGlyph(-Math.Sin(a), Math.Cos(a)) : '·';
                    glyphs.Draw(g, ch, 3, lev, 0.9,
                        SnapX(cx + Math.Cos(a) * rad), SnapY(cy + Math.Sin(a) * rad));
                }
            }
        }

        /* ── whispers ────────────────────────────────────── */
        void DrawWhispers(Canvas g, double t)
        {
            if (Whispers.Count == 0) return;
            for (int i = 0; i < Whispers.Count; i++)
            {
                Whisper w = Whispers[i];
                double u = Num.Clamp(w.age / w.dur, 0, 1);
                double env = Math.Sin(u * Math.PI);
                double flick = w.sleep
                    ? 0.78 + 0.22 * Math.Sin(t * 4.6 + w.seed * 7)
                    : (w.flash
                        ? 0.68 + 0.32 * Math.Sin(t * 43 + w.seed * 7)
                        : 0.72 + 0.28 * Math.Sin(t * 11 + w.seed * 7));
                double gain = w.sleep ? 1.0 : (w.flash ? 1.0 : 0.62);
                double a = Num.Clamp(Math.Pow(env, 0.6) * flick * gain, 0,
                    w.sleep ? 0.95 : (w.flash ? 0.96 : (w.big ? 0.8 : 0.62)));
                if (a <= 0.005) continue;
                double bx = W * (w.x + w.drift * w.age);
                double by = H * (w.y + Math.Sin(t * 0.5 + w.seed) * 0.006);

                Glyphs set = glyphs;
                double step = cellW * 1.18;
                if (w.big)
                {
                    if (bigSet == null)
                        bigSet = new Glyphs(fontSize * 2.2f, cellW * 2.2f, cellH * 2.2f);
                    set = bigSet;
                    step = cellW * 2.42;
                }
                /* The loud ones have to actually carry across a black screen,
                   so they sit above the small whispers; the flash words go one
                   level higher again. */
                int wl = w.sleep ? 6 : (w.flash ? 5 : (w.big ? 4 : 3));
                for (int k = 0; k < w.text.Length; k++)
                    set.Draw(g, w.text[k], 0, wl, a, bx + k * step, by);
            }
        }

        /* ── watchers ────────────────────────────────────── */
        /* Pairs of cold eyes that open in the dark around the seal. Each one is
           typed on the cell grid, eleven columns wide:

                  ╱───────╲
              <──(·│·)──>
                  ╲───────╱

           There is no face around it: just an almond, an iris and a vertical
           slit. The iris slides a column toward the pointer, the lids blink,
           and the eye is gone before you can be sure it was there. */
        void DrawWatchers(Canvas g, double t)
        {
            if (Watchers.Count == 0) return;
            double ppx = PointerX * W;

            for (int i = 0; i < Watchers.Count; i++)
            {
                Watcher w = Watchers[i];
                double env = Num.Clamp(w.age * 2.2, 0, 1) * Num.Clamp((w.dur - w.age) * 1.4, 0, 1);
                if (env <= 0.02) continue;

                /* the lid drops now and then */
                double open = 1;
                double bt = w.age - w.blinkAt;
                if (bt > 0 && bt < 0.34) open = 1 - Math.Sin(Num.Clamp(bt / 0.34, 0, 1) * Math.PI);
                open = Num.Clamp(open, 0, 1);

                double fl = 0.82 + 0.18 * Math.Sin(t * 2.3 + w.seed);
                double x0 = SnapX(w.x), y0 = SnapY(w.y);

                /* where the iris sits: one column toward the pointer */
                double dxp = ppx - x0;
                int sh = dxp > cellW * 3 ? 1 : (dxp < -cellW * 3 ? -1 : 0);

                /* not awake yet: just a dim slit lying in the dark, with the
                   faintest glint where the lid will part */
                if (w.age < w.wakeAt)
                {
                    double asleep = Num.Clamp(w.age / Math.Max(0.01, w.wakeAt), 0, 1);
                    double a = (0.25 + 0.35 * asleep) * env;
                    glyphs.Draw(g, '<', 2, 3, a * 0.7, x0 - 5 * cellW, y0);
                    for (int c = -4; c <= 4; c++)
                        glyphs.Draw(g, '─', 2, 3, a, x0 + c * cellW, y0);
                    glyphs.Draw(g, '>', 2, 3, a * 0.7, x0 + 5 * cellW, y0);
                    glyphs.Draw(g, '·', 5, 4, a * 0.8 * (0.5 + 0.5 * Math.Sin(t * 3.1 + w.seed)), x0, y0);
                    continue;
                }

                if (open < 0.3)
                {
                    /* shut */
                    for (int c = -4; c <= 4; c++)
                        glyphs.Draw(g, '─', 0, 3, 0.5 * env, x0 + c * cellW, y0);
                    continue;
                }

                if (open < 0.72)
                {
                    /* squinting: one line */
                    glyphs.Draw(g, '<', 0, 3, 0.6 * env, x0 - 5 * cellW, y0);
                    for (int c = -4; c <= 4; c++)
                        glyphs.Draw(g, c == sh ? '│' : '─', c == sh ? 5 : 0, c == sh ? 5 : 3,
                            (c == sh ? 0.9 : 0.7) * env, x0 + c * cellW, y0);
                    glyphs.Draw(g, '>', 0, 3, 0.6 * env, x0 + 5 * cellW, y0);
                    continue;
                }

                /* lids: dim upper, brighter lower. The corners slant in toward
                   the pupil so the shape is an almond, not a rectangle. */
                for (int c = -4; c <= 4; c++)
                {
                    char tch = c == -4 ? '╱' : (c == 4 ? '╲' : '─');
                    char bch = c == -4 ? '╲' : (c == 4 ? '╱' : '─');
                    glyphs.Draw(g, tch, 0, 3, 0.6 * env * fl, x0 + c * cellW, y0 - cellH);
                    glyphs.Draw(g, bch, 0, 5, 0.92 * env * fl, x0 + c * cellW, y0 + cellH);
                }
                glyphs.Draw(g, '<', 0, 4, 0.8 * env * fl, x0 - 5 * cellW, y0);
                glyphs.Draw(g, '>', 0, 4, 0.8 * env * fl, x0 + 5 * cellW, y0);

                /* middle row: dashes out to the corners, iris and slit inside */
                for (int c = -4; c <= 4; c++)
                {
                    int d = c - sh;
                    if (d == 0)
                        glyphs.Draw(g, '│', 5, 6, 0.98 * env * fl, x0 + c * cellW, y0);
                    else if (d == -2 || d == 2)
                        glyphs.Draw(g, d < 0 ? '(' : ')', 5, 5, 0.85 * env * fl, x0 + c * cellW, y0);
                    else if (d == -1 || d == 1)
                        glyphs.Draw(g, '·', 5, 4, 0.85 * env * fl, x0 + c * cellW, y0);
                    else
                        glyphs.Draw(g, '─', 0, 4, 0.75 * env * fl, x0 + c * cellW, y0);
                }
            }
        }

        /* When the eye locks on, a chain of glyphs snaps tight between the eye
           and the pointer, with a pale bead running down it; the cursor gets a
           small turning lock-ring. It fades with the lock, so nothing lingers
           once the eye lets go. */
        void DrawTether(Canvas g, double t)
        {
            /* While the button is held the chain runs the other way and burns
               crimson: the seal is drinking the charge out of the pointer. */
            bool feed = Charging && LockOn < 0.3;
            double a = Math.Max(LockOn, Charge * 0.95);
            if (a < 0.02) return;
            double px = PointerX * W, py = PointerY * H;
            double dx = px - cx, dy = py - cy;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < R * 0.7) return;
            double ux = dx / len, uy = dy / len;

            /* Where the ray leaves the eye (an ellipse, scaled a little). */
            double eu = ux / (EyeW * R * 0.94), ev = uy / (EyeTop * R);
            double d0 = 1.0 / Math.Sqrt(eu * eu + ev * ev);
            if (d0 > len - 26) return;
            double sx = cx + ux * d0, sy = cy + uy * d0;
            double ex = px - ux * 20, ey = py - uy * 20;
            double tlen = Math.Sqrt((ex - sx) * (ex - sx) + (ey - sy) * (ey - sy));
            int n = Math.Max(3, (int)Math.Round(tlen / (cellW * 1.05)));
            char lch = LineGlyph(dx, dy);

            /* the tether itself: a taut line of glyphs, pale every fifth link,
               or burning crimson when it is drawing charge out of the pointer */
            for (int i = 0; i <= n; i++)
            {
                double u = (double)i / n;
                double x = sx + (ex - sx) * u, y = sy + (ey - sy) * u;
                double env = Math.Min(1, Math.Min(u * 7, (1 - u) * 7));
                int fam, lev;
                if (feed)
                {
                    fam = (i % 5 == 0) ? 3 : ((i % 3 == 0) ? 4 : 1);
                    lev = (i % 5 == 0 || i % 3 == 0) ? 6 : 5;
                }
                else
                {
                    fam = (i % 7 == 0) ? 5 : ((i % 4 == 0) ? 4 : 1);
                    lev = (i % 7 == 0 || i % 4 == 0) ? 6 : 5;
                }
                glyphs.Draw(g, lch, fam, lev, (i % 2 == 0 ? 0.92 : 0.6) * a * env, x, y);
            }

            /* a bead of force runs from the eye to the pointer — or, when
               feeding, from the pointer back into the eye */
            double bead = feed
                ? 1.0 - ((t * (0.9 + Charge * 0.9)) % 1.0)
                : (t * (0.8 + LockOn * 0.9)) % 1.0;
            double bx = sx + (ex - sx) * bead, by = sy + (ey - sy) * bead;
            double bfade = Math.Min(1, Math.Min(bead * 8, (1 - bead) * 8));
            if (glowTex == null) glowTex = BuildGlowTex();
            g.Glow(bx, by, cellW * 3.2, 0.16 * a * bfade, glowTex);
            glyphs.Draw(g, feed ? '◆' : '✦', feed ? 3 : 4, 6, 0.95 * a * bfade, bx, by);
            glyphs.Draw(g, '·', 5, 6, 0.9 * a * bfade, bx - ux * cellW * 0.9, by - uy * cellH * 0.5);

            /* the lock-ring turning round the pointer; crimson when feeding */
            for (int k = 0; k < 12; k++)
            {
                double ang = k * (Num.TAU / 12) + t * 0.9;
                double rr = 20 + 2.5 * Math.Sin(t * 2.6 + k * 1.3);
                char ch = k % 3 == 0 ? '✦' : (k % 3 == 1 ? '·' : '∙');
                int fam = k % 3 == 0 ? (feed ? 3 : 4) : (k % 3 == 1 ? (feed ? 4 : 5) : 1);
                int lev = k % 3 == 0 ? 6 : 5;
                double tw = 0.62 + 0.38 * Math.Sin(t * 3.1 + k * 0.9);
                glyphs.Draw(g, ch, fam, lev, tw * a, px + Math.Cos(ang) * rr, py + Math.Sin(ang) * rr * 0.9);
            }
            glyphs.Draw(g, '◆', feed ? 3 : 4, 6, 0.8 * a, px, py);
        }

        double SnapX(double px) { return Math.Round((px - cellW * 0.5) / cellW) * cellW + cellW * 0.5; }
        double SnapY(double py) { return Math.Round((py - cellH * 0.5) / cellH) * cellH + cellH * 0.5; }
    }
}
