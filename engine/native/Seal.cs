/* Crimson Eye Seal — native renderer, core.
   Replaces the canvas/JS renderer with GDI+. Every glyph is rasterised once into
   a small bitmap and then blitted, which is what the browser's glyph cache did
   for us before; the seal itself is baked into one full-screen bitmap and only
   re-baked when it has actually moved.

   Written for csc.exe from .NET Framework 4.0 (C# 5): no interpolation, no
   null-conditional operators, no expression-bodied members. */

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace CrimsonEyeNative
{
    static class Num
    {
        public const double TAU = Math.PI * 2.0;
        public static double Clamp(double v, double a, double b) { return v < a ? a : (v > b ? b : v); }
        public static float Clampf(double v, double a, double b) { return (float)(v < a ? a : (v > b ? b : v)); }
        public static double Lerp(double a, double b, double t) { return a + (b - a) * t; }
    }

    /* The palette is the same one the page used: five colour families times
       seven brightness levels, each scaled by an alpha. Pre-blending every
       combination once avoids allocating colours in the frame loop. */
    static class Pal
    {
        public const int Families = 6;
        public const int Levels = 7;
        public const int Buckets = Families * Levels;

        public static readonly float[][] Fam = new float[][]
        {
            new float[] { 232, 216, 212 }, // bone
            new float[] { 255, 52, 36 },   // crimson
            new float[] { 136, 9, 17 },    // blood
            new float[] { 255, 92, 54 },   // ember
            new float[] { 255, 188, 174 }, // pale
            // Cold bone-white, not blue: the field and the lock-on glint read as
            // typed light, which is the only thing on this wallpaper that is not
            // either bone or blood.
            new float[] { 198, 212, 220 },
        };
        public static readonly float[] Lev = { 0.09f, 0.2f, 0.32f, 0.48f, 0.66f, 0.85f, 1f };

        static readonly Color[, ,] dim = new Color[Families, Levels, 101];
        static readonly SolidBrush[, ,] brush = new SolidBrush[Families, Levels, 101];

        static Pal()
        {
            for (int f = 0; f < Families; f++)
                for (int l = 0; l < 7; l++)
                    for (int a = 0; a <= 100; a++)
                    {
                        float k = Lev[l] * (a / 100f);
                        int r = (int)Math.Round(Fam[f][0] * k);
                        int g = (int)Math.Round(Fam[f][1] * k);
                        int b = (int)Math.Round(Fam[f][2] * k);
                        if (r > 255) r = 255; if (g > 255) g = 255; if (b > 255) b = 255;
                        Color c = Color.FromArgb(255, r, g, b);
                        dim[f, l, a] = c;
                        brush[f, l, a] = new SolidBrush(c);
                    }
        }

        static int Q(double alpha)
        {
            int q = (int)Math.Round(alpha * 100.0);
            if (q < 0) q = 0; if (q > 100) q = 100;
            return q;
        }

        public static Color Dim(int fam, int lev, double alpha)
        {
            return dim[fam, lev, Q(alpha)];
        }

        public static Color Solid(int fam, int lev)
        {
            return dim[fam, lev, 100];
        }

        public static SolidBrush Brush(int fam, int lev, double alpha)
        {
            return brush[fam, lev, Q(alpha)];
        }

        public static SolidBrush Brush(int fam, int lev)
        {
            return brush[fam, lev, 100];
        }

        /* For the few places that need a colour outside the ladder. */
        public static SolidBrush Raw(Color c)
        {
            int key = c.ToArgb();
            SolidBrush b;
            if (!raw.TryGetValue(key, out b))
            {
                b = new SolidBrush(c);
                raw[key] = b;
            }
            return b;
        }

        static readonly Dictionary<int, SolidBrush> raw = new Dictionary<int, SolidBrush>();
    }

    /* One bitmap per distinct (character, colour). The renderer asks for a glyph
       a few hundred thousand times a minute but only a few thousand distinct
       tiles ever exist, so this turns text rendering into a bitmap blit. */
    class Glyphs
    {
        readonly Font font;
        readonly Font wide;
        readonly int tw, th;
        readonly Dictionary<char, Tile> cache = new Dictionary<char, Tile>();

        /* How many distinct tiles exist — a cheap way to see whether the atlas
           is behaving in the perf log. */
        public int Count { get { return cache.Count; } }

        public Glyphs(float px, float cellW, float cellH)
        {
            font = MakeFont(px);
            // Runes and the geometric marks come from a fallback face and are a
            // little wider; give every tile room so nothing is clipped.
            wide = font;
            tw = (int)Math.Ceiling(cellW) + 8;
            th = (int)Math.Ceiling(cellH) + 8;
        }

        public static Font MakeFont(float px)
        {
            string[] want = { "Cascadia Mono", "Cascadia Code", "Consolas" };
            for (int i = 0; i < want.Length; i++)
            {
                try
                {
                    var f = new Font(want[i], px, FontStyle.Regular, GraphicsUnit.Pixel);
                    if (f.Name == want[i]) return f;
                    f.Dispose();
                }
                catch { }
            }
            return new Font(FontFamily.GenericMonospace, px, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        /* The page measured its cell width with measureText; GDI+ must do the
           same or every ring ends up a different density than the browser. */
        public static float Advance(Font f)
        {
            using (var bmp = new Bitmap(8, 8))
            using (var g = Graphics.FromImage(bmp))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                var sf = StringFormat.GenericTypographic;
                sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                SizeF s = g.MeasureString("MMMMMMMMMM", f, PointF.Empty, sf);
                return s.Width / 10f;
            }
        }

        /* A white coverage mask: the colour is applied at blit time, so a glyph
           is rasterised once no matter how many fades it goes through. */
        public Tile Get(char ch)
        {
            Tile t;
            if (cache.TryGetValue(ch, out t)) return t;

            using (var bmp = new Bitmap(tw, th, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.TextRenderingHint = TextRenderingHint.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    using (var f = new SolidBrush(Color.White))
                    using (var sf = new StringFormat(StringFormat.GenericTypographic))
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        sf.FormatFlags |= StringFormatFlags.NoClip;
                        g.DrawString(ch.ToString(), wide, f, new RectangleF(0, 0, tw, th), sf);
                    }
                }
                t = Tile.FromBitmap(bmp);
            }
            cache[ch] = t;
            return t;
        }

        /* Centred on the point, exactly like canvas fillText with
           textAlign/textBaseline set to middle. */
        public void Draw(Canvas c, char ch, Color col, double x, double y)
        {
            int argb = col.ToArgb();
            c.BlitCenteredTinted(Get(ch), x, y,
                (uint)(argb & 0x00FFFFFF), (uint)((argb >> 24) & 0xFF));
        }

        public void Draw(Canvas c, char ch, int fam, int lev, double alpha, double x, double y)
        {
            Draw(c, ch, Pal.Dim(fam, lev, alpha), x, y);
        }
    }

    partial class Seal
    {
        /* ── Layout ──────────────────────────────────────── */
        public int W, H;
        public float cellW = 8f, cellH = 12f, fontSize = 11f;
        public int cols, rows;
        public float cx, cy; public double R, Rbase;

        public Glyphs glyphs;
        public Glyphs runeSet;
        public bool WallMode = true;

        public Canvas Surface;

        float[] noiseA, noiseB, noiseC;
        readonly Random rng = new Random();

        /* ── State ───────────────────────────────────────── */
        public double Time;
        public double MsBake, MsEye, MsBuckets, MsDust, MsFx, MsLayerBlit;
        public double MsRings, MsBand, MsStar, MsLunes, MsFrame;

        /* Per-effect timers, for the --shot profile line. Cheap enough (one
           timestamp read either side) to leave in permanently. */
        public static readonly string[] ProfNames = {
            "field", "fstar", "glitch", "whisper", "dust", "wisps", "roses", "lattice", "ash",
            "power", "pdust", "tether", "pool", "smoke", "cascade", "starpulse",
            "arcs", "watch", "ripple", "cracks", "veins", "outline", "rims", "lid",
            "arctext", "orbits", "embers", "bleed", "drips"
        };
        public readonly double[] ProfMs = new double[ProfNames.Length];
        long pt0;
        void PT0() { pt0 = System.Diagnostics.Stopwatch.GetTimestamp(); }
        static double Since(long t0)
        {
            return (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * (1000.0 / System.Diagnostics.Stopwatch.Frequency);
        }
        void PTE(int i) { ProfMs[i] += Since(pt0); }
        public double RotA = 0.18, RotB = -0.10;
        public double Zoom = 1, ZoomTarget = 1;
        public double GazeX, GazeY;
        public double PointerX = 0.5, PointerY = 0.48;
        public double Charge, Pulse, Flash, Shake, ShakeX, ShakeY;
        public double Open = 0.86, BlinkT = -1;
        public double Stare, Watch, Idle;
        public bool Charging;
        public double LastMove, LastCursor, NextBlink = 4, NextSaccade, NextPulse = 6, NextWhisper = 8;
        double saccadeX, saccadeY;

        /* The heartbeat: two thumps on a slow cycle. It feeds the bloom and a
           fraction of a percent of scale, which is all it takes to read as
           something alive under the floorboards. */
        public double Beat;
        /* 0..1. When it rises the seal stops drifting and fixes on the pointer:
           lids narrow, the iris goes white-hot, and it holds. */
        public double LockOn;
        double lockStart = -1, nextLock = 24;
        /* 0..1. A slow narrowing every so often, unconnected to the pointer:
           the lid drops almost to a slit for a couple of seconds as if the eye
           had taken offence, the slit thins, the iris burns hotter, then it
           eases open again. */
        public double Glare;
        double glareStart = -1, nextGlare = 9;
        /* 0..1. Spikes when the pointer darts across the page: the pupil snaps
           narrow for a moment and a small shock ring runs off the ward, then it
           settles back. */
        public double Startle;
        double lastPointerT = -10;
        /* 0..1. Every minute or so the seal "sleeps": the lid sinks shut, the
           glow and the typed page dim almost to black, and then it snaps open
           again with a violent pulse — the jump you were waiting for. */
        public double Sleep;
        double sleepStart = -1, nextSleep = 42, sleepLen = 4.6;
        bool sleepWoke, sleepWhispered, sleepEyed;

        /* ── Effects ─────────────────────────────────────── */
        public class Ember
        {
            public double x, y, vx, vy, life, max, sway, size; public char glyph;
        }
        public class Ripple
        {
            public double r, w, speed, life, power;
        }
        public class Whisper
        {
            public double x, y, age, dur, seed, drift; public string text; public int lev;
            public bool big, flash, sleep;
        }
        public class Drip
        {
            public double x, y, y0, len, speed, life, max; public char glyph;
        }
        /* A hairline fracture running out from the ring when the seal is struck. */
        public class Crack
        {
            public double ang, r0, r1, life, max, seed;
        }
        /* A bolt of static crawling across the ward. */
        public class Arc
        {
            public double ang, r0, r1, life, max, seed;
        }
        /* A fleck of ash falling through the page. */
        public class Ash
        {
            public double x, y, vx, vy, phase, size; public char c;
        }
        /* A cold eye opening in the dark around the seal. Position is in
           screen pixels; it is only an outline, an iris and a slit. */
        public class Watcher
        {
            public double x, y, rx, age, dur, blinkAt, seed, wakeAt;
        }

        public readonly List<Ember> Embers = new List<Ember>();
        public readonly List<Ripple> Ripples = new List<Ripple>();
        public readonly List<Whisper> Whispers = new List<Whisper>();
        public readonly List<Drip> Drips = new List<Drip>();
        public readonly List<Crack> Cracks = new List<Crack>();
        public readonly List<Arc> Arcs = new List<Arc>();
        public readonly List<Watcher> Watchers = new List<Watcher>();
        Ash[] ash = new Ash[0];

        /* Blood seeping out of the ward ring: a bead wells up at a point on the
           ring, runs down the outside of the circle and lets go, falling under
           its own weight. */
        public class RingDrip { public double x0, y0, life, max, size; }
        public readonly List<RingDrip> RingDrips = new List<RingDrip>();
        double nextBleed = 2.5;

        /* The rune cascade: a bright head that runs around the outer band when
           the seal locks on, igniting the runes as it passes. */
        double cascadeStart = -1, cascadeLen = 1.6;
        /* A bead of light running down each arm of the pentagram on lock-on. */
        double starPulseStart = -1;
        /* A torn page: horizontal bands of the field displaced and re-inked. */
        double glitch, glitchSeed;

        Canvas Backdrop;
        Glyphs bigSet;

        /* The field: the whole frame is typed on, faintly, so the seal sits in a
           sheet of text instead of floating in a void. It is baked with the
           backdrop; only a few hundred cells are re-inked per frame to keep the
           page breathing. */
        struct FieldCell { public float x, y, phase, d; public char c; public int fam, lev; }
        FieldCell[] fieldTwinkle = new FieldCell[0];
        /* Every typed cell is kept, with its distance from the centre, so a
           wave of light can travel outward through the page without the field
           itself having to be redrawn. */
        FieldCell[] fieldAll = new FieldCell[0];
        double fieldWaveT = -100, nextFieldWave = 7;
        /* A rare cold streak across the dark background: a falling star with a
           short tail of glyphs. Purely atmosphere; it never touches the seal. */
        double starT = -100, nextStar = 4.5, starLife = 0.9, starX, starY, starVx, starVy;

        static readonly string FieldPunct = "·.'`,-:;";
        static readonly string FieldMark = "·.:;+*x=<>/|";
        static readonly string FieldText = "abcdefghijklmnopqrstuvwxyz0123456789+=<>/*-";

        static readonly string[] DustGlyphs = { "·", "∙", ".", "`", "'", "·", "·" };
        static readonly string[] Motes = { "·", "✦", "•", "∙", "`", "*" };

        struct Speck { public float x, y, phase; public int fam, kind, gi; }
        Speck[] dust = new Speck[0];

        /* Slow lights circling the seal in the dark outside the ward, like
           sparks that escaped the circle and are still drawn back to it. */
        public class Wisp
        {
            public double a, w, r0, rd, rw, ph, tw; public int fam; public bool spark;
        }
        public readonly List<Wisp> Wisps = new List<Wisp>();

        static readonly string[] Marks = { "◇", "✦", "◆", "○", "◉", "·", "✧", "●", "+", "◈", "×", "∙" };
        static readonly char[] Runes = {
            '\u16a0','\u16a2','\u16a6','\u16a8','\u16b1','\u16b3','\u16b7','\u16b9',
            '\u16ba','\u16be','\u16c1','\u16c3','\u16c7','\u16c8','\u16c9','\u16ca',
            '\u16cf','\u16d2','\u16d6','\u16d7','\u16da','\u16dc','\u16de','\u16df'
        };

        /* The eye is deliberately asymmetric: the upper lid is the sharper
           curve, so it lands over the iris like a hood, and the lower lid is
           fuller. Both meet at sharp corners. */
        const double EyeW = 0.6, EyeTop = 0.302, EyeBot = 0.278;
        const double EyePowTop = 1.3, EyePowBot = 0.8;

        static double ShapeTop(double uT) { return Math.Pow(Math.Max(0, 1 - uT * uT), EyePowTop); }
        static double ShapeBot(double uT) { return Math.Pow(Math.Max(0, 1 - uT * uT), EyePowBot); }

        public void Layout(int w, int h)
        {
            W = w; H = h;
            double baseSize = Math.Min(W, H);
            fontSize = (float)Math.Round(Num.Clamp(baseSize / 80.0, 8, 15));

            // Measure the mono advance instead of guessing at 0.746em: the guess
            // made every ring about a quarter looser than the browser.
            float advance;
            using (var probe = Glyphs.MakeFont(fontSize))
            {
                advance = Glyphs.Advance(probe);
            }
            cellW = Math.Max(5f, advance);
            cellH = Math.Max(8f, fontSize * 1.06f);

            const int maxCells = 26000;
            double n = (W / (double)cellW) * (H / (double)cellH);
            if (n > maxCells)
            {
                double scale = Math.Sqrt(n / maxCells);
                cellW *= (float)scale;
                cellH *= (float)scale;
                fontSize *= (float)scale;
            }

            cols = (int)Math.Ceiling(W / (double)cellW) + 1;
            rows = (int)Math.Ceiling(H / (double)cellH) + 1;

            noiseA = new float[cols * rows];
            noiseB = new float[cols * rows];
            noiseC = new float[cols * rows];
            for (int i = 0; i < noiseA.Length; i++)
            {
                noiseA[i] = (float)rng.NextDouble();
                noiseB[i] = (float)rng.NextDouble();
                noiseC[i] = (float)rng.NextDouble();
            }

            if (glyphs != null) glyphs = null;
            glyphs = new Glyphs(fontSize, cellW, cellH);
            runeSet = new Glyphs(Math.Max(10f, (float)Math.Round(fontSize * 0.92)), cellW, cellH);

            if (Surface != null) Surface.Dispose();
            Surface = new Canvas(W, H);
            Surface.Clear(0xFF000000);

            BuildBackdrop();
            BuildDust();
            BuildAsh();
            BuildWisps();
            ResetRoses();
        }

        /* The backdrop is baked once per layout: a soft crimson core inside the
           ward, then the typed field over everything outside it. The field is
           what makes the screen read as a page rather than a void, and because
           it is baked, its density costs nothing per frame. */
        void BuildBackdrop()
        {
            if (Backdrop != null) { Backdrop.Dispose(); Backdrop = null; }
            Backdrop = new Canvas(W, H);

            double ccx = W * 0.5, ccy = H * 0.487;
            double rad = Math.Min(W, H) * 0.43 * 1.02;
            var grain = new Random(1907);

            /* The backdrop is a place, not a void: a dark red nebula hangs in
               the field outside the ward, built from two crossed slow waves so
               its ribbons stretch and tear like smoke. It is baked with the
               gradient, so the depth costs nothing per frame. */
            for (int y = 0; y < H; y++)
            {
                double dy = (y + 0.5 - ccy) / rad;
                for (int x = 0; x < W; x++)
                {
                    double dx = (x + 0.5 - ccx) / rad;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    double r = 0, g = 0, b = 0;
                    if (d < 1)
                    {
                        double warm = Math.Pow(1 - d, 2.6) * 0.105;
                        r = 255 * warm;
                        g = 40 * warm;
                        b = 30 * warm;
                    }
                    double env = Math.Exp(-Math.Pow((d - 1.8) / 0.66, 2));
                    if (env > 0.004)
                    {
                        double n1 = Math.Sin(x * 0.0041 + Math.Sin(y * 0.0031 + 0.7) * 1.8)
                                  * Math.Sin(y * 0.0047 + Math.Sin(x * 0.0026) * 1.3);
                        double n2 = Math.Sin((x + y) * 0.0083 + 2.1) * Math.Sin((x - y) * 0.0067 + 0.4);
                        double n3 = Math.Sin(x * 0.0013 - y * 0.0017 + 1.3) * 0.5 + 0.5;
                        double cl = Num.Clamp(0.48 + 0.34 * n1 + 0.24 * n2 + 0.18 * (n3 - 0.5), 0, 1);
                        double neb = env * Math.Pow(cl, 2.2);
                        r += neb * 86;
                        g += neb * 6.5;
                        b += neb * 13;
                    }
                    double n = grain.NextDouble() - 0.5;
                    int ri = (int)Num.Clamp(r + n * 1.6, 0, 255);
                    int gi = (int)Num.Clamp(g + n * 0.9, 0, 255);
                    int bi = (int)Num.Clamp(b + n * 1.0, 0, 255);
                    Backdrop.Put(x, y, 0xFF000000u | ((uint)ri << 16) | ((uint)gi << 8) | (uint)bi);
                }
            }

            BuildField(Backdrop, rad);
            Backdrop.Unlock();
        }

        /* Faint type over the whole sheet. The ward's own circle is left as pure
           black so the seal has somewhere to sit, then the page thickens outward
           and brightest along one diagonal, the way a page catches light.

           It is laid out as short words with gaps between them, not as scattered
           cells: the gaps keep the screen black, and the runs make it read as
           something typed rather than as noise. */
        void BuildField(Canvas dst, double ward)
        {
            var rnd = new Random(90210);
            var tw = new List<FieldCell>();
            var all = new List<FieldCell>();
            fieldTwinkle = new FieldCell[0];
            fieldAll = new FieldCell[0];

            double fx = W * 0.5, fy = H * 0.487;
            double hole = ward * 1.1;
            double far = Math.Sqrt(W * W + H * H) * 0.5;

            for (int j = 0; j < rows; j++)
            {
                double y = (j + 0.5) * cellH;
                double dy = y - fy;
                double rowLit = 0.58 + rnd.NextDouble() * 0.6;

                int i = rnd.Next(0, 3);
                while (i < cols)
                {
                    double x = (i + 0.5) * cellW;
                    double dx = x - fx;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    if (d < hole) { i += 2; continue; }

                    // 0 at the ward's edge, 1 at the far corners
                    double e = Num.Clamp((d - hole) / (far - hole), 0, 1);
                    e = Math.Pow(e, 0.55);

                    double cloud = 0.5 + 0.5 * Math.Sin(x * 0.0023 + Math.Sin(y * 0.0017) * 2.1)
                                             * Math.Sin(y * 0.0029 + 1.7);
                    double light = 0.78 + 0.42 * cloud;

                    /* Most lines are broken up: the page is mostly blank, and
                       the wards are where it thickens. */
                    double start = Num.Clamp(0.08 + 0.78 * e, 0, 0.94) * light * rowLit;
                    if (rnd.NextDouble() > start) { i += 1 + rnd.Next(3); continue; }

                    /* Thin antialiased strokes only reach about half their
                       nominal coverage, so the ladder sits a level higher than
                       the target luminance suggests. */
                    int lev;
                    double alpha;
                    if (e < 0.16) { lev = 1; alpha = 0.55; }
                    else if (e < 0.42) { lev = 2; alpha = 0.5; }
                    else if (e < 0.72) { lev = 2; alpha = 0.72; }
                    else { lev = 3; alpha = 0.6; }

                    /* Close to the ward the page is scorched; it cools to bone
                       as it gets further out. The mix is per word, so there is
                       no ring where the two colours meet. */
                    double boneP = Num.Clamp((e - 0.02) / 0.15, 0, 1);
                    int fam = rnd.NextDouble() < boneP ? 5 : 1;
                    double ink = fam == 5 ? alpha : alpha * 0.8;

                    string set = e < 0.28 ? FieldPunct : (e < 0.6 ? FieldMark : FieldText);
                    int len = 2 + rnd.Next(2 + (int)(5 * e));

                    for (int k = 0; k < len && i + k < cols; k++)
                    {
                        // A word trailing off into the dark just stops.
                        if (k > 0 && rnd.NextDouble() < 0.1 * (1 - e)) break;
                        char ch = set[rnd.Next(set.Length)];
                        double gx = (i + k + 0.5) * cellW;
                        glyphs.Draw(dst, ch, fam, lev, ink, gx, y);

                        FieldCell fa;
                        fa.x = (float)gx; fa.y = (float)y;
                        double ddx = gx - fx;
                        fa.d = (float)Math.Sqrt(ddx * ddx + dy * dy);
                        fa.c = ch; fa.lev = lev; fa.fam = fam; fa.phase = 0;
                        all.Add(fa);

                        if (e > 0.28 && rnd.NextDouble() < 0.05 && tw.Count < 900)
                        {
                            FieldCell fc;
                            fc.x = (float)gx; fc.y = (float)y; fc.d = fa.d;
                            fc.c = ch; fc.lev = lev; fc.fam = fam;
                            fc.phase = (float)(rnd.NextDouble() * Num.TAU);
                            tw.Add(fc);
                        }
                    }

                    i += len + 1 + rnd.Next(2);
                }
            }
            fieldTwinkle = tw.ToArray();
            fieldAll = all.ToArray();
            /* Sorted by distance from the centre, so a resonance wave only
               has to look at the thin band of cells it is actually lighting
               rather than at the whole page. */
            Array.Sort(fieldAll, delegate(FieldCell a, FieldCell bb) { return a.d.CompareTo(bb.d); });
        }

        /* First index of a cell at least `dist` from the centre. */
        static int FieldLower(FieldCell[] a, double dist)
        {
            int lo = 0, hi = a.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (a[mid].d < dist) lo = mid + 1; else hi = mid;
            }
            return lo;
        }

        /* The live part of the field: a few hundred cells catching the light,
           plus a wave of resonance that spreads out from the ward through the
           whole typed page, lighting each line as it passes and letting it
           cool again behind. */
        void DrawField(Canvas g, double t)
        {
            double lift = (0.55 + 0.45 * LockOn + 0.25 * Beat) * (1 - 0.85 * Sleep);
            for (int i = 0; i < fieldTwinkle.Length; i++)
            {
                FieldCell fc = fieldTwinkle[i];
                double s = Math.Sin(t * 1.35 + fc.phase);
                if (s <= 0.62) continue;
                double k = (s - 0.62) / 0.38;
                glyphs.Draw(g, fc.c, fc.fam, fc.lev, 0.34 * k * lift, fc.x, fc.y);
            }

            double age = t - fieldWaveT;
            if (age < 0 || age > 4.8 || fieldAll.Length == 0) return;
            double prog = age / 4.8;
            double hole = Math.Min(W, H) * 0.43 * 1.02 * 1.1;
            double far = Math.Sqrt(W * W + H * H) * 0.5 * 1.05;
            double e = 1 - (1 - prog) * (1 - prog);
            double waveR = hole + (far - hole) * e;
            double w = Math.Min(W, H) * 0.07 + 14;
            double fade = (1 - prog) * Math.Min(1, 0.5 + age * 2.5);
            if (w <= 0.5) return;
            int lo = FieldLower(fieldAll, waveR - w);
            int hi = FieldLower(fieldAll, waveR + w);
            for (int i = lo; i < hi; i++)
            {
                FieldCell fc = fieldAll[i];
                double band = fc.d - waveR;
                double k = 1 - Math.Abs(band) / w;
                k *= k;
                int lev = fc.lev + 3; if (lev > 6) lev = 6;
                glyphs.Draw(g, fc.c, 5, lev, 0.86 * k * fade, fc.x, fc.y);
            }
        }

        /* The falling star: a pale head with a fading tail of slashes, crossing
           a corner of the page in under a second. */
        void DrawFallingStar(Canvas g, double t)
        {
            double age = t - starT;
            if (age < 0 || age > starLife) return;
            double k = age / starLife;
            double env = Math.Sin(k * Math.PI);
            double hx = starX + starVx * age, hy = starY + starVy * age;
            double sl = Math.Sqrt(starVx * starVx + starVy * starVy) + 1e-6;
            double ux = -starVx / sl, uy = -starVy / sl;
            double nx = -uy, ny = ux;
            char lch = LineGlyph(starVx, starVy);
            const int tail = 20;
            double step = cellW * 1.3;
            for (int i = 0; i <= tail; i++)
            {
                double f = (double)i / tail;
                double wob = 0.45 * Math.Sin(i * 0.8 + age * 9) * f;
                double x = hx + ux * step * i + nx * cellW * wob;
                double y = hy + uy * step * i + ny * cellH * wob;
                double a = env * Math.Pow(1 - f, 1.7);
                char ch = i == 0 ? '✦' : (i <= 2 ? '∙' : lch);
                int fam = i == 0 ? 4 : (i % 4 == 0 ? 4 : 5);
                int lev = i == 0 ? 6 : (i < 3 ? 5 : 4);
                glyphs.Draw(g, ch, fam, lev, 0.82 * a, x, y);
            }
            if (glowTex == null) glowTex = BuildGlowTex();
            g.Glow(hx, hy, cellW * 3.6, 0.12 * env, glowTex);
        }

        /* The circling lights: a ring of them, each on its own orbit and its
           own twinkle, all behind the ward. */
        void BuildWisps()
        {
            var r = new Random(4411);
            Wisps.Clear();
            const int n = 22;
            for (int i = 0; i < n; i++)
            {
                Wisp w = new Wisp();
                w.a = ((i + r.NextDouble() * 0.7) / n) * Num.TAU;
                double dir = (i & 1) == 0 ? 1 : -1;
                w.w = dir * (0.012 + r.NextDouble() * 0.036);
                w.r0 = 1.24 + r.NextDouble() * 0.5;
                w.rd = 0.03 + r.NextDouble() * 0.05;
                w.rw = 0.25 + r.NextDouble() * 0.4;
                w.ph = r.NextDouble() * Num.TAU;
                w.tw = 0.6 + r.NextDouble() * 0.9;
                double f = r.NextDouble();
                w.fam = f < 0.5 ? 5 : (f < 0.72 ? 4 : (f < 0.9 ? 3 : 1));
                w.spark = r.NextDouble() < 0.28;
                Wisps.Add(w);
            }
        }

        void DrawWisps(Canvas g, double t)
        {
            if (Wisps.Count == 0) return;
            double hot = Num.Clamp(0.4 + Charge * 0.5 + LockOn * 0.4 + Pulse * 0.4 + Beat * 0.2, 0, 1);
            for (int i = 0; i < Wisps.Count; i++)
            {
                Wisp w = Wisps[i];
                double rr = R * (w.r0 + w.rd * Math.Sin(t * w.rw + w.ph));
                double tw = 0.5 + 0.5 * Math.Sin(t * w.tw + w.ph * 2);
                double al = Math.Min(0.95, (0.22 + 0.62 * tw * tw) * (0.75 + 0.35 * hot));
                double ca = Math.Cos(w.a), sa = Math.Sin(w.a);
                double px = cx + ca * rr, py = cy + sa * rr;
                if (w.spark && tw > 0.66)
                    glyphs.Draw(g, '✦', w.fam == 1 ? 4 : w.fam, 6, al, px, py);
                else if (tw > 0.45)
                    glyphs.Draw(g, '·', w.fam, tw > 0.82 ? 6 : 5, al, px, py);

                double sgn = w.w >= 0 ? 1 : -1;
                for (int k = 1; k <= 3; k++)
                {
                    double ta = w.a - sgn * k * 0.022 * (1 + hot * 0.6);
                    double tr = rr * (1 + k * 0.004);
                    glyphs.Draw(g, k < 3 ? '·' : '∙', w.fam, k == 1 ? 5 : 4,
                        Math.Min(0.7, al * (1 - k * 0.24)), cx + Math.Cos(ta) * tr, cy + Math.Sin(ta) * tr);
                }
            }
        }

        /* The dust never moves, it only twinkles, so it is collected once. */
        void BuildDust()
        {
            var list = new List<Speck>();
            double half = Math.Min(W, H) * 0.43 * 1.42;
            for (int j = 0; j < rows; j++)
            {
                for (int i = 0; i < cols; i++)
                {
                    float px = (float)((i + 0.5) * cellW);
                    float py = (float)((j + 0.5) * cellH);
                    double du = (px - W * 0.5) / half;
                    double dv = (py - H * 0.487) / half;
                    double d = Math.Sqrt(du * du + dv * dv);
                    if (d > 1.35) continue;
                    double density = 0.02 + 0.1 * Math.Pow(d, 2.2);
                    if (rng.NextDouble() > density) continue;
                    Speck s = new Speck();
                    s.x = px; s.y = py;
                    s.phase = (float)(rng.NextDouble() * Num.TAU);
                    s.fam = rng.NextDouble() < 0.72 ? 0 : 1;
                    s.kind = rng.NextDouble() < 0.22 ? 1 : 0;
                    s.gi = rng.Next(Motes.Length);
                    list.Add(s);
                }
            }
            dust = list.ToArray();
        }

        /* Ash drifts down through the whole page: the one motion that is not
           tied to the seal, so the empty screen never looks frozen. */
        void BuildAsh()
        {
            int n = (int)Num.Clamp((W * H) / 14000.0, 60, 240);
            ash = new Ash[n];
            char[] set = { '·', '.', '\'', '`', '∙', ',' };
            for (int i = 0; i < n; i++)
            {
                Ash a = new Ash();
                a.x = rng.NextDouble();
                a.y = rng.NextDouble();
                a.vx = (rng.NextDouble() - 0.5) * 0.006;
                a.vy = 0.006 + rng.NextDouble() * 0.016;
                a.phase = rng.NextDouble() * Num.TAU;
                a.size = rng.NextDouble();
                a.c = set[rng.Next(set.Length)];
                ash[i] = a;
            }
        }

        /* ── Input from the host ─────────────────────────── */
        public void Pointer(double px, double py)
        {
            double nx = Num.Clamp(px / W, 0, 1);
            double ny = Num.Clamp(py / H, 0, 1);
            /* How fast did the pointer cross the page since the last sample? The
               cursor feeds several times per rendered frame, so the speed is
               measured against wall-clock time, not the render clock. */
            double nowWall = DateTime.UtcNow.Ticks * 1e-7;
            double dtp = nowWall - lastPointerT;
            double step = Math.Abs(nx - PointerX) * W + Math.Abs(ny - PointerY) * H;
            if (dtp > 0.008 && dtp < 0.25 && step > 0)
            {
                double speed = step / dtp;              /* px per second */
                double fast = (speed - 900) / 1800;     /* 0 at 900 px/s, 1 at 2700 px/s */
                if (fast > 0 && Startle < 0.55)
                {
                    Startle = Math.Min(1, Startle + Math.Min(1, fast) * 0.6);
                    if (Startle > 0.6 && LastCursor > 0 && WallMode)
                    {
                        Ripples.Add(new Ripple { r = 0.3, w = 0.03, speed = 0.7, life = 1, power = 0.22 });
                        if (Ripples.Count > 5) Ripples.RemoveAt(0);
                    }
                }
            }
            if (dtp > 0.008 || dtp < 0) lastPointerT = nowWall;
            LastCursor = Time;
            if (Math.Abs(nx - PointerX) * W + Math.Abs(ny - PointerY) * H > 3)
                LastMove = Time;
            PointerX = nx;
            PointerY = ny;
        }

        public void BeginCharge() { Charging = true; }
        public void EndCharge()
        {
            if (!Charging) return;
            Charging = false;
            Pulse = Math.Max(Pulse, 0.7);
            Shake = Math.Max(Shake, 2.6);
            SpawnBurst();
        }

        public void Blink() { BlinkT = 0; }

        public void TriggerPulse(double strength, bool auto)
        {
            Pulse = Math.Max(Pulse, 0.34 + strength * 0.5);
            Shake = Math.Max(Shake, auto ? 1.2 + strength * 3.4 : 3 + strength * 2.6);
            Ripples.Add(new Ripple { r = 0.32, w = 0.035 + 0.02 * strength, speed = 0.5 + 0.5 * strength, life = 1, power = strength });
            if (Ripples.Count > 5) Ripples.RemoveAt(0);
            /* Every pulse sends a wave of resonance out through the page. */
            fieldWaveT = Time;
        }

        /* Test hook for offscreen frames: pretend a resonance wave started at
           `when` (used by --shot --wave so a frame can be caught mid-sweep). */
        public void WaveAt(double when) { fieldWaveT = when; }
        public void SetStartle(double v) { Startle = v; }

        void SpawnBurst()
        {
            for (int i = 0; i < 34; i++) SpawnEmber(true);
        }

        void SpawnEmber(bool burst)
        {
            if (Embers.Count > 190) return;
            double a = rng.NextDouble() * Num.TAU;
            double rad = 0.94 + Math.Pow(rng.NextDouble(), 0.7) * 0.66;
            Ember e = new Ember();
            e.x = Math.Cos(a) * rad;
            e.y = Math.Sin(a) * rad * 0.94 + (burst ? 0 : 0.35);
            e.vx = (rng.NextDouble() - 0.5) * 0.05;
            e.vy = -0.045 - rng.NextDouble() * 0.07;
            e.life = 0;
            e.max = 2.2 + rng.NextDouble() * 3.4;
            e.glyph = Motes[rng.Next(Motes.Length)][0];
            e.sway = rng.NextDouble() * Num.TAU;
            e.size = rng.NextDouble();
            Embers.Add(e);
        }

        void SpawnWhisper()
        {
            SpawnWhisper(false);
        }

        void SpawnWhisper(bool big)
        {
            string[] lines = {
                "YOU ARE SEEN", "IT SEES YOU", "TURN AROUND", "STILL HERE",
                "I NEVER LEFT", "LOOK AWAY", "DON'T BLINK", "NOT ALONE",
                "BEHIND YOU", "DON'T LOOK", "CLOSER", "STILL BREATHING"
            };
            Whisper w = new Whisper();
            w.text = lines[rng.Next(lines.Length)];
            if (big)
            {
                /* The loud ones come when it locks on: smaller set, worse words. */
                string[] loud = { "IT SEES YOU", "DON'T BLINK", "TOO LATE", "I AM HERE" };
                w.text = loud[rng.Next(loud.Length)];
            }
            double side = rng.NextDouble();
            w.x = side < 0.5 ? 0.06 + rng.NextDouble() * 0.16 : 0.74 + rng.NextDouble() * 0.18;
            w.y = 0.1 + rng.NextDouble() * 0.8;
            w.age = 0;
            w.dur = 7 + rng.NextDouble() * 6;
            w.seed = rng.NextDouble() * 10;
            w.drift = (rng.NextDouble() - 0.5) * 0.004;
            w.lev = 2;
            w.big = big;
            if (big)
            {
                w.y = 0.2 + rng.NextDouble() * 0.6;
                w.dur = 4.5;
                w.drift = 0;
            }
            Whispers.Add(w);
        }

        /* A word spoken while the seal sleeps: centered where the eye should
           be, big and pale, seen through the dimmed frame. */
        void SpawnSleepWhisper()
        {
            string[] lines = { "STILL HERE", "DON'T WAKE IT", "NOT ALONE", "IT WAITS", "CLOSER" };
            string text = lines[rng.Next(lines.Length)];
            double step = cellW * 2.42;
            Whisper w = new Whisper();
            w.text = text;
            w.x = (W * 0.5 - (text.Length - 1) * step * 0.5) / W;
            w.y = 0.44;
            w.age = 0;
            w.dur = Math.Max(1.2, sleepLen - 1.15 - 0.08);
            w.seed = rng.NextDouble() * 10;
            w.drift = 0;
            w.lev = 5;
            w.big = true;
            w.sleep = true;
            Whispers.Add(w);
            Log.W("hush t=" + Time.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        }

        void SpawnCracks(int n)
        {
            for (int i = 0; i < n; i++)
            {
                double ang = rng.NextDouble() * Num.TAU;
                bool fromRing = rng.NextDouble() < 0.55;
                Crack ck = new Crack();
                ck.ang = ang;
                ck.r0 = fromRing
                    ? 0.865 + rng.NextDouble() * 0.11
                    : 0.3 + rng.NextDouble() * 0.3;
                ck.r1 = ck.r0 + 0.24 + rng.NextDouble() * 0.36;
                ck.life = 0;
                ck.max = 2.8 + rng.NextDouble() * 1.6;
                ck.seed = rng.NextDouble() * 100;
                Cracks.Add(ck);

                /* About half throw a short branch, which is what makes it read
                   as broken stone instead of a scratch. */
                if (rng.NextDouble() < 0.55 && Cracks.Count < 24)
                {
                    Crack br = new Crack();
                    br.ang = ang + (rng.NextDouble() - 0.5) * 0.26;
                    br.r0 = Num.Lerp(ck.r0, ck.r1, 0.42 + rng.NextDouble() * 0.2);
                    br.r1 = br.r0 + (ck.r1 - ck.r0) * (0.35 + rng.NextDouble() * 0.3);
                    br.life = 0;
                    br.max = ck.max * 0.72;
                    br.seed = rng.NextDouble() * 100;
                    Cracks.Add(br);
                }
            }
            if (Cracks.Count > 24) Cracks.RemoveRange(0, Cracks.Count - 24);
        }

        /* Static crawling across the ward. Bolts start on the ring and walk
           outward or inward, forked, and die out in well under a second. */
        void SpawnArcs(int n)
        {
            for (int i = 0; i < n; i++)
            {
                Arc a = new Arc();
                a.ang = rng.NextDouble() * Num.TAU;
                bool outward = rng.NextDouble() < 0.55;
                a.r0 = outward ? 0.92 + rng.NextDouble() * 0.1 : 0.55 + rng.NextDouble() * 0.3;
                a.r1 = outward ? a.r0 + 0.14 + rng.NextDouble() * 0.3
                               : Math.Max(0.2, a.r0 - 0.2 - rng.NextDouble() * 0.25);
                a.life = 0;
                a.max = 0.28 + rng.NextDouble() * 0.42;
                a.seed = rng.NextDouble() * 100;
                Arcs.Add(a);
            }
            if (Arcs.Count > 18) Arcs.RemoveRange(0, Arcs.Count - 18);
        }

        /* Pairs of eyes opening in the dark around the seal. They keep clear of
           the ward and of the screen edges, and they look at the pointer. */
        void SpawnWatchers(int pairs)
        {
            /* cx/cy/R are set by Paint; in the offscreen --shot run they have
               not been set yet when lock-on fires, so fall back to the layout
               defaults. */
            bool laid = R > 0;
            double small = Math.Min(W, H);
            double rcx = laid ? cx : W * 0.5;
            double rcy = laid ? cy : H * 0.487;
            double rr = laid ? R : small * 0.43;
            if (cellW <= 0) return;
            for (int i = 0; i < pairs; i++)
            {
                if (Watchers.Count + 2 > 8) break;

                /* Each eye is 11 cells wide; the pair leaves a couple of cells
                   of dark between them. */
                double gap = cellW * 13.5;
                double x0 = 60 + gap, x1 = W - 60 - gap;
                if (x1 < x0) { x0 = W * 0.5; x1 = W * 0.5; }
                double y0 = 70 + cellH, y1 = H - 70 - cellH;
                if (y1 < y0) { y0 = H * 0.5; y1 = H * 0.5; }

                double px = x0 + rng.NextDouble() * Math.Max(1, x1 - x0);
                double py = y0 + rng.NextDouble() * Math.Max(1, y1 - y0);
                for (int tries = 0; tries < 14; tries++)
                {
                    double dx = px - rcx, dy = py - rcy;
                    if (Math.Sqrt(dx * dx + dy * dy) > rr * 1.36) break;
                    px = x0 + rng.NextDouble() * Math.Max(1, x1 - x0);
                    py = y0 + rng.NextDouble() * Math.Max(1, y1 - y0);
                }

                double tilt = (rng.NextDouble() - 0.5) * cellH * 0.8;
                double dur = 4.4 + rng.NextDouble() * 2.2;
                double blinkAt = 1.0 + rng.NextDouble() * 2.4;
                /* The pair wakes unevenly: both start as shut slits in the
                   dark, and one opens a beat before the other. */
                double wake = 0.12 + rng.NextDouble() * 0.3;
                for (int k = -1; k <= 1; k += 2)
                {
                    Watcher w = new Watcher();
                    w.x = px + k * gap * 0.5;
                    w.y = py + k * tilt;
                    w.rx = gap * 0.5;
                    w.age = 0;
                    w.dur = dur;
                    w.blinkAt = blinkAt;
                    w.wakeAt = wake;
                    w.seed = rng.NextDouble() * 10;
                    Watchers.Add(w);
                    wake += 0.35 + rng.NextDouble() * 0.55;
                }
            }
        }

        void SpinRingDrip(double hot)
        {
            if (RingDrips.Count >= 18) return;
            bool laid = R > 0;
            double rcx = laid ? cx : W * 0.5;
            double rcy = laid ? cy : H * 0.487;
            double rr = laid ? R : Math.Min(W, H) * 0.43;
            /* the upper and side arcs only: a bead wells on the outer rim and
               hangs in the dark field outside the ward, where it can be seen */
            double a = -Math.PI * (0.06 + rng.NextDouble() * 0.88);
            RingDrip d = new RingDrip();
            d.x0 = rcx + Math.Cos(a) * rr * 1.082;
            d.y0 = rcy + Math.Sin(a) * rr * 1.082;
            d.life = 0;
            d.max = 2.4 + rng.NextDouble() * 2.2;
            d.size = 0.7 + rng.NextDouble() * 0.9 * (0.5 + hot);
            RingDrips.Add(d);
            Log.W("bleed t=" + Time.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                + " at " + d.x0.ToString("0") + "," + d.y0.ToString("0"));
        }

        /* Each ward drip: a bead at the ring, a short run down the outside of
           the circle, then a free fall that fades as it goes. */
        void DrawRingBleed(Canvas g, double t)
        {
            if (RingDrips.Count == 0 || R <= 0) return;
            double rgb = 0.05 + 0.035 * R;
            for (int i = 0; i < RingDrips.Count; i++)
            {
                RingDrip d = RingDrips[i];
                double u = d.life / d.max;
                double fade = Num.Clamp(d.life * 3.0, 0, 1) * Num.Clamp((1 - u) * 2.2, 0, 1);
                if (fade <= 0.02) continue;
                double bx = SnapX(d.x0);

                /* the bead at the ward, swelling then shrinking */
                double bead = Math.Min(1, d.life * 1.6) * (1 - Num.Clamp((d.life - 0.55) * 2.2, 0, 1));
                if (bead > 0.03)
                {
                    double rr = d.size * (0.55 + 0.45 * bead);
                    glyphs.Draw(g, '∙', 3, 6, 0.95 * fade * bead, bx, SnapY(d.y0));
                    if (bead > 0.55) glyphs.Draw(g, '·', 1, 5, 0.8 * fade * bead, bx - rr * cellW * 0.9, SnapY(d.y0));
                }

                /* the run: from the ring down, accelerating */
                double runY = d.y0 + (d.life * 0.55 + d.life * d.life * 0.42) * rgb * 2.6 * d.size;
                double top = d.y0;
                int seg = 0;
                for (double ty = runY - cellH; ty > top && seg < 7; ty -= cellH, seg++)
                    glyphs.Draw(g, '│', 1, 5, (0.62 - seg * 0.06) * fade, bx, SnapY(ty));

                /* the drop at the head */
                glyphs.Draw(g, '·', 3, 6, 0.95 * fade, bx, SnapY(runY));
                if (d.size > 1.1) glyphs.Draw(g, '·', 2, 5, 0.8 * fade, bx + cellW, SnapY(runY + cellH * 0.4));
            }
        }

        /* Blood welling out from under the lower lid. */
        void SpawnTear()
        {
            double u = (rng.NextDouble() - 0.5) * 0.66;
            double uT = Math.Min(1, Math.Abs(u) / EyeW);
            double y0 = EyeBot * ShapeBot(uT) * 0.84;
            Drip d = new Drip();
            d.x = u;
            d.y = y0;
            d.y0 = y0;
            d.len = 0;
            d.speed = 0.09 + rng.NextDouble() * 0.12;
            d.life = 0;
            d.max = 3.2 + rng.NextDouble() * 2.4;
            d.glyph = '·';
            Drips.Add(d);
        }

        /* A word that is there for half a second and then gone: the jump-scare
           note. It uses the big set and a higher palette level than a whisper. */
        void SpawnFlash()
        {
            if (Whispers.Count >= 4) return;
            string[] jump = { "BEHIND YOU", "LOOK UP", "DON'T TURN", "TOO CLOSE", "I SEE YOU", "RUN" };
            Whisper w = new Whisper();
            w.text = jump[rng.Next(jump.Length)];
            w.big = true;
            w.flash = true;
            w.x = 0.2 + rng.NextDouble() * 0.36;
            w.y = 0.24 + rng.NextDouble() * 0.5;
            w.age = 0;
            w.dur = 0.55 + rng.NextDouble() * 0.25;
            w.seed = rng.NextDouble() * 10;
            w.drift = 0;
            Whispers.Add(w);
        }

        void TriggerGlitch(double power)
        {
            glitch = Math.Max(glitch, power);
            glitchSeed = rng.NextDouble() * 1000;
        }

        void SpawnDrip()
        {
            double a = -1.35 + rng.NextDouble() * 0.7;
            Drip d = new Drip();
            d.x = Math.Cos(a) * 0.995;
            d.y = Math.Sin(a) * 0.995;
            d.y0 = d.y;
            d.len = 0;
            d.speed = 0.08 + rng.NextDouble() * 0.16;
            d.life = 0;
            d.max = 4.5 + rng.NextDouble() * 5;
            d.glyph = rng.NextDouble() < 0.5 ? '·' : '∙';
            Drips.Add(d);
        }

        /* ── Update ──────────────────────────────────────── */
        public void Step(double dt)
        {
            if (dt > 0.1) dt = 0.1;
            Time += dt;
            double t = Time;

            Zoom = Num.Lerp(Zoom, ZoomTarget, 1 - Math.Exp(-dt * 5));

            /* Heartbeat: two thumps per cycle, the second softer. */
            double bph = t - Math.Floor(t / 1.15) * 1.15;
            double bt1 = Math.Exp(-Math.Pow((bph - 0.05) / 0.05, 2));
            double bt2 = 0.55 * Math.Exp(-Math.Pow((bph - 0.21) / 0.055, 2));
            Beat = Math.Max(bt1, bt2);

            /* Lock-on: every so often it stops drifting and fixes on you. */
            if (lockStart >= 0 && t - lockStart > 3.4) lockStart = -1;
            if (lockStart < 0 && t > nextLock)
            {
                lockStart = t;
                /* One every 26–52 s: often enough to be caught, rare enough to
                   still make you look twice. */
                nextLock = t + 26 + rng.NextDouble() * 26;
                Flash = Math.Max(Flash, 0.55);
                /* The whole seal takes the blow, not just the eye. */
                TriggerPulse(0.4, true);
                SpawnArcs(2 + rng.Next(2));
                cascadeStart = t;
                starPulseStart = t;
                TriggerGlitch(1);
                SpawnWatchers(1 + rng.Next(2));
                for (int i = 0; i < 4; i++) SpawnTear();
                if (rng.NextDouble() < 0.55) SpawnFlash();
                if (Whispers.Count < 2) SpawnWhisper(true);
                Log.W("lock-on t=" + t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            }
            LockOn = Num.Lerp(LockOn, lockStart >= 0 ? 1 : 0,
                1 - Math.Exp(-dt * (lockStart >= 0 ? 5.5 : 1.6)));

            /* The idle glare: never while it is locked on, so the two never
               fight over the lid. */
            if (glareStart >= 0 && t - glareStart > 2.3) glareStart = -1;
            if (glareStart < 0 && lockStart < 0 && t > nextGlare)
            {
                glareStart = t;
                nextGlare = t + 15 + rng.NextDouble() * 14;
                Log.W("glare t=" + t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            }
            double glareTarget = 0;
            if (glareStart >= 0)
            {
                double gp = Num.Clamp((t - glareStart) / 2.3, 0, 1);
                glareTarget = Math.Pow(Math.Sin(gp * Math.PI), 0.6);
            }
            Glare = Num.Lerp(Glare, glareTarget, 1 - Math.Exp(-dt * 4.5));

            /* The dark sleep: never while locked on or glaring; it sinks shut on
               its own, holds a breath, then snaps open. */
            if (sleepStart >= 0 && t - sleepStart > sleepLen) sleepStart = -1;
            if (sleepStart < 0 && lockStart < 0 && glareStart < 0 && t > nextSleep)
            {
                sleepStart = t;
                sleepWoke = false;
                sleepWhispered = false;
                sleepEyed = false;
                nextSleep = t + 58 + rng.NextDouble() * 34;
                Log.W("sleep t=" + t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            }
            double sleepTarget = 0;
            if (sleepStart >= 0)
            {
                double sp = t - sleepStart;
                /* Once the lid is down, something speaks in the dark, right
                   where the eye should be. */
                if (!sleepWhispered && sp > 1.15)
                {
                    sleepWhispered = true;
                    SpawnSleepWhisper();
                }
                /* In the blackness, eyes open around the seal: the dark is not
                   empty while the lid is down. */
                if (!sleepEyed && sp > 2.15)
                {
                    sleepEyed = true;
                    SpawnWatchers(1 + rng.Next(2));
                }
                if (sp < 3.0) sleepTarget = Num.Clamp(sp / 2.6, 0, 1);
                else if (sp < sleepLen - 0.22) sleepTarget = 1;
                else sleepTarget = 0;
                if (!sleepWoke && sp > sleepLen - 0.22)
                {
                    /* the snap: the whole seal takes the blow */
                    sleepWoke = true;
                    TriggerPulse(0.86, true);
                    Shake = Math.Max(Shake, 6.0);
                    Flash = Math.Max(Flash, 0.5);
                    SpawnCracks(3 + rng.Next(3));
                    SpawnArcs(2 + rng.Next(3));
                    TriggerGlitch(0.9);
                    SpawnTear(); SpawnTear();
                    if (rng.NextDouble() < 0.75) SpawnFlash();
                    Log.W("wake t=" + t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            Sleep = Num.Lerp(Sleep, sleepTarget, 1 - Math.Exp(-dt * 5.5));

            if (Charging && WallMode && t - LastCursor > 1.5) EndCharge();
            if (Charging)
            {
                Charge = Math.Min(1, Charge + dt * 0.62);
                Pulse = Math.Max(Pulse, Charge * 0.18);
            }
            else
            {
                Charge = Math.Max(0, Charge - dt * 1.5);
            }
            Pulse = Math.Max(0, Pulse - dt * 1.5);
            Flash = Math.Max(0, Flash - dt * 2.3);
            Startle *= Math.Exp(-dt * 3.2);

            Shake *= Math.Exp(-dt * 7);
            ShakeX = (rng.NextDouble() - 0.5) * Shake;
            ShakeY = (rng.NextDouble() - 0.5) * Shake;

            RotA += dt * (0.055 + Charge * 0.7 + Pulse * 0.3);
            RotB -= dt * (0.032 + Charge * 0.5 + Pulse * 0.22);

            double idleTarget = Num.Clamp((t - LastMove - 4.2) / 4, 0, 1);
            Idle = Num.Lerp(Idle, idleTarget, 1 - Math.Exp(-dt * 0.9));

            double nx = (PointerX - 0.5) * 2;
            double ny = (PointerY - 0.48) * 2;
            double pointerGX = Num.Clamp(nx, -1, 1) * 0.125;
            double pointerGY = Num.Clamp(ny, -1, 1) * 0.058;

            double prox = Num.Clamp(1 - Math.Sqrt(Math.Pow(PointerX - 0.5, 2) + Math.Pow(PointerY - 0.487, 2)) / 0.52, 0, 1);
            Watch = Num.Lerp(Watch, prox, 1 - Math.Exp(-dt * 2.4));

            if (t > NextSaccade)
            {
                NextSaccade = t + 1.2 + rng.NextDouble() * 3.8;
                saccadeX = (rng.NextDouble() - 0.5) * 0.035;
                saccadeY = (rng.NextDouble() - 0.5) * 0.018;
            }

            double hold = Num.Clamp(Stare, 0, 1);
            double idleMix = Idle * (1 - hold * 0.8);
            double idleGX = Math.Sin(t * 0.23) * 0.06 + Math.Sin(t * 0.57 + 1.7) * 0.022;
            double idleGY = Math.Cos(t * 0.31 + 0.6) * 0.026 + Math.Sin(t * 0.77) * 0.012;
            double gx = Num.Lerp(pointerGX, idleGX, idleMix) + saccadeX * (0.4 + idleMix * 0.6);
            double gy = Num.Lerp(pointerGY, idleGY, idleMix) + saccadeY * (0.4 + idleMix * 0.6);

            /* Locked on, nothing wanders: it goes straight for you. */
            if (LockOn > 0.001)
            {
                gx = Num.Lerp(gx, Num.Clamp(nx, -1, 1) * 0.152, LockOn);
                gy = Num.Lerp(gy, Num.Clamp(ny, -1, 1) * 0.072, LockOn);
            }

            double track = 1 - Math.Exp(-dt * (6.5 + hold * 9));
            GazeX = Num.Lerp(GazeX, gx, track);
            GazeY = Num.Lerp(GazeY, gy, track);

            if (t > NextPulse)
            {
                bool violent = rng.NextDouble() < 0.2;
                NextPulse = t + (violent
                    ? 13 + rng.NextDouble() * 9
                    : (WallMode ? 8.5 : 11) + rng.NextDouble() * (WallMode ? 6.5 : 9));
                if (WallMode || Idle > 0.55)
                {
                    TriggerPulse(violent ? 0.82 : (WallMode ? 0.24 : 0.28), true);
                    if (violent)
                    {
                        Shake = Math.Max(Shake, 5.2);
                        SpawnCracks(3 + rng.Next(3));
                        SpawnArcs(2 + rng.Next(3));
                        TriggerGlitch(0.85);
                        SpawnWatchers(1);
                        SpawnTear(); SpawnTear();
                        if (rng.NextDouble() < 0.7) SpawnFlash();
                        Log.W("cracks t=" + t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
                    }
                }
            }

            if (Stare > 0) Stare = Math.Max(0, Stare - dt * 0.55);
            if (Sleep < 0.25) NextBlink -= dt;
            if (NextBlink <= 0 && BlinkT < 0 && Sleep < 0.25) BlinkT = 0;
            if (BlinkT >= 0)
            {
                BlinkT += dt / 0.27;
                Open = 1 - Math.Sin(Num.Clamp(BlinkT, 0, 1) * Math.PI);
                if (BlinkT >= 1)
                {
                    BlinkT = -1;
                    double r = rng.NextDouble();
                    if (r < 0.28) { NextBlink = 6 + rng.NextDouble() * 9; Stare = 1; }
                    else if (r < 0.5) { NextBlink = 0.16; }
                    else { NextBlink = 2.6 + rng.NextDouble() * 5.2; }
                }
            }
            else
            {
                /* Rest is a glare, not a stare: the lid sits on the iris, so the
                   eye is never fully open. */
                double lid = 0.8 - Charge * 0.2 - LockOn * 0.3 - Glare * 0.27;
                Open = Num.Lerp(Open, Num.Clamp(lid, 0.4, 0.9), 1 - Math.Exp(-dt * 8));
                if (Sleep > 0.001) Open = Num.Lerp(Open, 0.0, Sleep);
            }

            double rate = 4 + Charge * 52 + Pulse * 12;
            emberAcc += dt * rate;
            while (emberAcc > 1) { emberAcc -= 1; SpawnEmber(false); }

            for (int i = Embers.Count - 1; i >= 0; i--)
            {
                Ember em = Embers[i];
                em.life += dt;
                em.x += (em.vx + Math.Sin(t * 0.7 + em.sway) * 0.012) * dt;
                em.y += em.vy * dt;
                if (em.life > em.max || em.y < -1.9) Embers.RemoveAt(i);
            }

            for (int i = Ripples.Count - 1; i >= 0; i--)
            {
                Ripple rp = Ripples[i];
                rp.r += dt * rp.speed;
                rp.life -= dt * 0.55;
                if (rp.life <= 0 || rp.r > 2.4) Ripples.RemoveAt(i);
            }

            if (t > NextWhisper && Whispers.Count < 2)
            {
                NextWhisper = t + 12 + rng.NextDouble() * 20;
                SpawnWhisper();
            }
            for (int i = Whispers.Count - 1; i >= 0; i--)
            {
                Whisper wh = Whispers[i];
                wh.age += dt;
                if (wh.age > wh.dur) Whispers.RemoveAt(i);
            }

            for (int i = Watchers.Count - 1; i >= 0; i--)
            {
                Watcher wt = Watchers[i];
                wt.age += dt;
                if (wt.age > wt.dur) Watchers.RemoveAt(i);
            }
            /* Even at rest the dark is not empty: a pair opens now and then. */
            if (t > nextWatcher)
            {
                nextWatcher = t + 34 + rng.NextDouble() * 40;
                SpawnWatchers(1);
            }

            /* The circling lights quicken when the circle is charged or struck. */
            double wispSpin = 1 + Charge * 2.6 + LockOn * 2.0 + Pulse * 1.6;
            for (int i = 0; i < Wisps.Count; i++) Wisps[i].a += Wisps[i].w * wispSpin * dt;

            /* The ward bleeds: more often when it is charged, locked on or
               struck, so a hot seal runs. */
            if (t > nextBleed)
            {
                double hotK = Num.Clamp(Charge * 0.7 + LockOn * 0.6 + Pulse * 0.6, 0, 1);
                nextBleed = t + (2.6 + rng.NextDouble() * 4.2) * (1 - 0.62 * hotK);
                SpinRingDrip(hotK);
                if (hotK > 0.5 && RingDrips.Count < 14) SpinRingDrip(hotK);
            }
            for (int i = RingDrips.Count - 1; i >= 0; i--)
            {
                RingDrip rd = RingDrips[i];
                rd.life += dt;
                if (rd.life > rd.max) RingDrips.RemoveAt(i);
            }

            /* A wave of resonance through the typed field every so often, even
               at rest, so the page itself feels alive. */
            if (t > nextFieldWave)
            {
                fieldWaveT = t;
                nextFieldWave = t + 9 + rng.NextDouble() * 9;
                Log.W("wave t=" + t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            }

            /* A falling star every so often, somewhere in the dark field. */
            if (t > nextStar)
            {
                nextStar = t + 7 + rng.NextDouble() * 9;
                starT = t;
                starLife = 0.7 + rng.NextDouble() * 0.45;
                double dir = rng.NextDouble() < 0.5 ? -1 : 1;
                starX = (dir > 0 ? 0.10 + rng.NextDouble() * 0.55 : 0.35 + rng.NextDouble() * 0.55) * W;
                starY = (0.04 + rng.NextDouble() * 0.30) * H;
                double sp = Math.Min(W, H) * (0.72 + rng.NextDouble() * 0.34);
                double ang = 0.30 + rng.NextDouble() * 0.35;
                starVx = Math.Cos(ang) * sp * dir;
                starVy = Math.Sin(ang) * sp;
                Log.W("star t=" + t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            }

            /* The black roses: the garden grows faster when the circle is
               charged or struck. */
            StepRoses(dt, t);

            double dripRate = 0.3 + Charge * 3.4 + Pulse * 1.8;
            dripAcc += dt * dripRate;
            while (dripAcc > 1) { dripAcc -= 1; SpawnDrip(); }
            for (int i = Drips.Count - 1; i >= 0; i--)
            {
                Drip d = Drips[i];
                d.life += dt;
                d.y += d.speed * dt;
                if (d.life > d.max || d.y > 1.75) Drips.RemoveAt(i);
            }

            for (int i = Cracks.Count - 1; i >= 0; i--)
            {
                Crack ck = Cracks[i];
                ck.life += dt;
                if (ck.life > ck.max) Cracks.RemoveAt(i);
            }

            for (int i = Arcs.Count - 1; i >= 0; i--)
            {
                Arc ar = Arcs[i];
                ar.life += dt;
                if (ar.life > ar.max) Arcs.RemoveAt(i);
            }

            /* idle crackle: a lone bolt now and then, so the ward is never quite
               settled */
            if (t > nextArc)
            {
                nextArc = t + 6 + rng.NextDouble() * 11;
                SpawnArcs(1);
            }

            if (glitch > 0) glitch = Math.Max(0, glitch - dt * 2.6);

            for (int i = 0; i < ash.Length; i++)
            {
                Ash a = ash[i];
                a.x += a.vx * dt + Math.Sin(t * 0.5 + a.phase) * 0.0006;
                a.y += a.vy * dt * (0.75 + 0.5 * a.size);
                if (a.y > 1.02) { a.y = -0.02; a.x = rng.NextDouble(); }
                if (a.x < -0.02) a.x = 1.01;
                if (a.x > 1.02) a.x = -0.01;
            }
        }

        double emberAcc, dripAcc, nextArc = 9, nextWatcher = 26;

        /* ── Frame ───────────────────────────────────────── */
        /* The Graphics overload exists for the offscreen --shot check; the live
           wallpaper composes into the software surface and BitBlts it. */
        /* Build every glyph tile and the glow texture up front, at layout
           time, so the first live frame is not the one that pays for the
           whole atlas. Called once per layout, off the render thread. */
        public void Warm()
        {
            if (glyphs == null) return;
            const string set = "abcdefghijklmnopqrstuvwxyz0123456789+=<>/*-.:;|╱╲│─∙·,✦◆◇:";
            for (int i = 0; i < set.Length; i++)
            {
                glyphs.Get(set[i]);
                if (runeSet != null) runeSet.Get(set[i]);
            }
            for (int i = 0; i < Runes.Length; i++)
            {
                glyphs.Get(Runes[i]);
                if (runeSet != null) runeSet.Get(Runes[i]);
            }
            if (glowTex == null) glowTex = BuildGlowTex();
            if (bigSet == null) bigSet = new Glyphs(fontSize * 2.2f, cellW * 2.2f, cellH * 2.2f);
            const string bigChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ' ";
            for (int i = 0; i < bigChars.Length; i++) bigSet.Get(bigChars[i]);
            /* One throwaway full paint JITs every draw path before the window
               is ever shown; without it the first live frame carried the
               whole compile bill (~100 ms). */
            try { Paint(); } catch { }
        }

        /* Swap the compositing surface for one that draws straight into the
           host's DIB section: the running wallpaper then shows each frame with
           no bitmap-to-DIB copy in between. Layout has already built the GDI+
           surface, which the offscreen shot paths still use. */
        public void UseDirectSurface(IntPtr bits, int stride)
        {
            if (bits == IntPtr.Zero) return;
            if (Surface != null) Surface.Dispose();
            Surface = new Canvas(W, H, bits, stride);
            Surface.Clear(0xFF000000);
        }

        public void Paint(Graphics g)
        {
            Paint();
            if (Surface == null || Surface.Bitmap == null) return;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImageUnscaled(Surface.Bitmap, 0, 0);
        }

        public void Paint()
        {
            if (Surface == null) return;
            Canvas g = Surface;

            double t = Time;
            double RbaseNow = Math.Min(W, H) * 0.43 * Zoom;
            R = RbaseNow * (1 + Pulse * 0.028 + Charge * 0.006 + Beat * 0.004);
            Rbase = RbaseNow;
            cx = (float)(W * 0.5 + (PointerX - 0.5) * 18 * Zoom + ShakeX);
            cy = (float)(H * 0.487 + (PointerY - 0.48) * 12 * Zoom + ShakeY);

            double tremor = 0.4 + Charge * 1.6 + Pulse * 1.3;
            cx += (float)((Math.Sin(t * 31.7) + Math.Sin(t * 17.3 + 1.1)) * tremor * 0.5);
            cy += (float)((Math.Cos(t * 27.1) + Math.Sin(t * 13.9 + 2.2)) * tremor * 0.5);

            EnsureBuckets();

            long swB = System.Diagnostics.Stopwatch.GetTimestamp();
            if (Backdrop != null) g.CopyFrom(Backdrop);
            else g.Clear(0xFF000000);
            MsBake += Since(swB);

            /* The bloom only runs when the pulse or the heartbeat is high; the
               backdrop already supplies the resting depth. */
            /* The core breathes slowly even at rest and flares with the beat,
               the charge and every pulse: the seal's own heat in the page. */
            double breathe = 0.5 + 0.5 * Math.Sin(t * 0.55);
            double gl = 0.020 + 0.020 * breathe + Beat * 0.05 + Pulse * 0.1 + Charge * 0.055 + Flash * 0.26;
            /* While the seal sleeps, its light goes out almost entirely. */
            gl *= 1 - 0.92 * Sleep;
            DrawGlow(g, (gl + Flash * 0.2) * (1 - 0.7 * Sleep), R * (0.92 + 0.03 * breathe + Flash * 0.14));

            long swD = System.Diagnostics.Stopwatch.GetTimestamp();
            PT0(); DrawField(g, t); PTE(0);
            PT0(); DrawFallingStar(g, t); PTE(1);
            PT0(); DrawGlitch(g, t); PTE(2);
            PT0(); DrawWhispers(g, t); PTE(3);
            PT0(); DrawDust(t); PTE(4);
            PT0(); DrawWisps(g, t); PTE(5);
            PT0(); DrawRoses(g, t); PTE(6);
            PT0(); DrawLattice(g, t); PTE(7);
            PT0(); DrawAsh(g, t); PTE(8);
            MsDust += Since(swD);

            long swE = System.Diagnostics.Stopwatch.GetTimestamp();
            DrawEyeCells(t);
            MsEye += Since(swE);

            long swK = System.Diagnostics.Stopwatch.GetTimestamp();
            DrawBuckets(g);
            MsBuckets += Since(swK);

            long swL = System.Diagnostics.Stopwatch.GetTimestamp();
            // The seal is cheap enough now to draw every frame, and drawing it
            // live keeps the tremor and the pulse breathing in the geometry
            // instead of quantising them to a bake rate.
            DrawSeal(g, t);
            PT0(); DrawPower(g, t); PTE(9);
            PT0(); DrawPowerDust(g, t); PTE(10);
            PT0(); DrawTether(g, t); PTE(11);
            PT0(); DrawBloodPool(g, t); PTE(12);
            PT0(); DrawSmoke(g, t); PTE(13);
            PT0(); DrawCascade(g, t); PTE(14);
            PT0(); DrawStarPulse(g, t); PTE(15);
            MsLayerBlit += Since(swL);

            long swF = System.Diagnostics.Stopwatch.GetTimestamp();

            PT0(); DrawArcs(g, t); PTE(16);
            PT0(); DrawWatchers(g, t); PTE(17);
            PT0(); DrawRipples(g, t); PTE(18);
            PT0(); DrawCracks(g, t); PTE(19);
            PT0(); DrawVeins(g, t, Num.Clamp(Open, 0, 1)); PTE(20);
            PT0(); DrawEyeOutline(g, t, Num.Clamp(Open, 0, 1)); PTE(21);
            PT0(); DrawEyeRims(g, t, 0.252 * (1 + 0.012 * Math.Sin(t * 1.1)) * (1 + 0.035 * Charge) * R, Num.Clamp(Open, 0, 1)); PTE(22);
            PT0(); DrawLidShadow(g, t, Num.Clamp(Open, 0, 1)); PTE(23);
            PT0(); DrawArcText(g, t); PTE(24);
            PT0(); DrawOrbiters(g, t); PTE(25);
            PT0(); DrawEmbers(g, t); PTE(26);
            PT0(); DrawRingBleed(g, t); PTE(27);
            PT0(); DrawDrips(g, t); PTE(28);
            MsFx += Since(swF);

            /* While the seal sleeps, the whole frame goes dark: not just the
               bloom and the field, the circle too, as if a lid had come down
               over the screen. */
            if (Sleep > 0.01) Surface.Dim(0.8 * Sleep);

            // Leave the surface unlocked so the host can take its HDC.
            Surface.Unlock();
        }

        public int GlyphCount { get { return (glyphs == null ? 0 : glyphs.Count) + (runeSet == null ? 0 : runeSet.Count); } }

        /* Coarse "is anything actually drawn" probe for the log: the fraction of
           sampled pixels in the surface that are not black. */
        public double Ink()
        {
            if (Surface == null) return -1;
            Surface.Lock();
            try
            {
                int lit = 0, n = 0;
                for (int y = 0; y < H; y += 8)
                {
                    for (int x = 0; x < W; x += 8)
                    {
                        n++;
                        if (Surface.Pixel(x, y) != 0xFF000000) lit++;
                    }
                }
                return n == 0 ? 0 : (double)lit / n;
            }
            finally { Surface.Unlock(); }
        }

        /* Micro-benchmark for the offscreen shot: what a glyph blit really costs. */
        public string Bench()
        {
            using (var c = new Canvas(420, 420))
            {
                c.Clear(0xFF000000);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 5000; i++) glyphs.Draw(c, '·', Pal.Solid(1, 5), 20 + (i % 90), 20 + (i / 90));
                sw.Stop();
                double dot = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                for (int i = 0; i < 5000; i++) runeSet.Draw(c, '\u16a0', Pal.Solid(1, 5), 20 + (i % 90), 20 + (i / 90));
                sw.Stop();
                double rune = sw.Elapsed.TotalMilliseconds;
                c.Unlock();
                return "bench dot=" + dot.ToString("0.0") + "ms rune=" + rune.ToString("0.0") + "ms per5000";
            }
        }

        /* Ambient bloom. The page used a radial gradient; the same profile is
           baked into a small texture once and modulated per frame. */
        Tile glowTex;

        void DrawGlow(Canvas g, double alpha, double rad)
        {
            if (glowTex == null) glowTex = BuildGlowTex();
            g.Glow(cx, cy, rad, Num.Clamp(alpha, 0, 1), glowTex);
        }

        static Tile BuildGlowTex()
        {
            const int n = 128;
            uint[] px = new uint[n * n];
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    double dx = (x + 0.5) / n * 2 - 1;
                    double dy = (y + 0.5) / n * 2 - 1;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    if (d >= 1) continue;
                    double a = Math.Pow(1 - d, 2.2);
                    double k = Num.Clamp(d / 0.5, 0, 1);
                    int r = (int)Num.Lerp(255, 140, k);
                    int gg = (int)Num.Lerp(46, 8, k);
                    int bb = (int)Num.Lerp(30, 16, k);
                    // straight colour: Canvas.Glow does the premultiply
                    px[y * n + x] = ((uint)(a * 255) << 24) | ((uint)r << 16) | ((uint)gg << 8) | (uint)bb;
                }
            }
            return Tile.FromArgb(n, n, px);
        }

        /* ── Small helpers ───────────────────────────────── */
        /* A ring of dots. Chrome drew antialiased 2x2 rects here, so a soft disc
           of the same diameter reads identically and costs one blend per pixel. */
        void DotArc(Canvas g, double radiusPx, double spacingPx, int fam, int lev, double alpha)
        {
            double span = Num.TAU;
            int count = Math.Max(6, (int)Math.Round((span * radiusPx) / spacingPx));
            uint c = (uint)Pal.Dim(fam, lev, alpha).ToArgb();
            for (int i = 0; i < count; i++)
            {
                double a = (span * i) / count;
                g.DotSoft(cx + Math.Cos(a) * radiusPx, cy + Math.Sin(a) * radiusPx, c);
            }
        }

        static char LineGlyph(double dx, double dy)
        {
            double ax = Math.Abs(dx), ay = Math.Abs(dy);
            if (ax < 0.35 * ay) return '│';
            if (ay < 0.35 * ax) return '─';
            return dx * dy > 0 ? '╲' : '╱';
        }

        bool InEye(double rx, double ry)
        {
            double u = Math.Abs(rx) / EyeW;
            if (u >= 1) return false;
            double lid = EyeTop * ShapeTop(u) + 0.02;
            return Math.Abs(ry) < lid;
        }

        /* ── The deeper layer ────────────────────────────── */
        /* Extra sigil work: a counter-rotating second script band, a faint
           inverted star, a dashed inner ring, rays in the gaps between the
           medallions and small florets outside the ward. Then a braided
           guilloche under the ward ring, a zigzag chevron band, two inner
           dotted rings, and two hands sweeping the ward in opposite
           directions. Drawn under the eye and under the pentagram, so it
           reads as the older, buried circle that the bright one was cut
           from. */
        void DrawLattice(Canvas g, double t)
        {
            double rotP = -Math.PI / 2 + Math.Sin(t * 0.03) * 0.03 + RotB * 0.25;

            // second script band, running against the outer one
            double bandR = R * 1.093;
            int count = Math.Max(30, (int)Math.Round((Num.TAU * bandR) / (cellW * 3.05)));
            for (int i = 0; i < count; i++)
            {
                double a = -((double)i / count) * Num.TAU + RotB * 0.55;
                char ch = Runes[(i * 7 + 3) % Runes.Length];
                double fl = 0.55 + 0.45 * Math.Sin(t * 0.5 - i * 1.3);
                double px = cx + Math.Cos(a) * bandR, py = cy + Math.Sin(a) * bandR;
                if (i % 9 == 0) runeSet.Draw(g, ch, 5, 4, 0.42 + 0.34 * fl, px, py);
                else runeSet.Draw(g, ch, 1, 3, 0.3 + 0.3 * fl, px, py);
            }

            // dashed ring, spectral every eighth mark
            double dr = R * 0.885;
            int dn = Math.Max(40, (int)Math.Round((Num.TAU * dr) / (cellW * 1.55)));
            for (int i = 0; i < dn; i++)
            {
                if ((i >> 2) % 3 != 0) continue;
                double a = ((double)i / dn) * Num.TAU + RotA * 0.12;
                bool cold = i % 8 == 0;
                glyphs.Draw(g, '·', cold ? 5 : 2, cold ? 4 : 3, cold ? 0.8 : 0.62,
                    cx + Math.Cos(a) * dr, cy + Math.Sin(a) * dr);
            }

            // inverted star, dim, barely there
            double vr = R * 0.862;
            for (int i = 0; i < 5; i++)
            {
                double a0 = rotP + Math.PI / 5 + ((double)i / 5) * Num.TAU;
                double a1 = a0 + (2.0 / 5) * Num.TAU;
                double x0 = Math.Cos(a0) * vr, y0 = Math.Sin(a0) * vr;
                double x1 = Math.Cos(a1) * vr, y1 = Math.Sin(a1) * vr;
                double len = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
                int steps = Math.Max(3, (int)Math.Round(len / (cellW * 1.45)));
                char gl = LineGlyph(x1 - x0, y1 - y0);
                for (int k = 0; k <= steps; k++)
                {
                    double tt = (double)k / steps;
                    double sx = Num.Lerp(x0, x1, tt), sy = Num.Lerp(y0, y1, tt);
                    if (InEye(sx / R, sy / R)) continue;
                    glyphs.Draw(g, gl, 2, 3, 0.5, cx + sx, cy + sy);
                }
            }

            // rays in the five gaps between the medallions
            for (int i = 0; i < 5; i++)
            {
                double amid = rotP + ((double)i / 5) * Num.TAU;
                for (int k = -1; k <= 1; k++)
                {
                    double a = amid + k * 0.06;
                    for (double rad = R * 0.75; rad < R * 0.93; rad += cellH * 1.2)
                    {
                        double px = cx + Math.Cos(a) * rad, py = cy + Math.Sin(a) * rad;
                        if (InEye(px / R, py / R)) continue;
                        bool tip = rad > R * 0.905;
                        glyphs.Draw(g, '·', tip ? 5 : 2, tip ? 4 : 3, tip ? 0.75 : 0.55, px, py);
                    }
                }
            }

            // florets riding just outside the ward
            for (int i = 0; i < 10; i++)
            {
                double a = rotP + ((double)i / 10) * Num.TAU + Math.PI / 10;
                double fx = cx + Math.Cos(a) * R * 1.142;
                double fy = cy + Math.Sin(a) * R * 1.142;
                double rr = R * 0.016;
                for (int k = 0; k < 5; k++)
                {
                    double ka = ((double)k / 5) * Num.TAU - RotA * 0.3;
                    glyphs.Draw(g, '·', k == 0 ? 3 : 1, k == 0 ? 5 : 4, 0.62,
                        fx + Math.Cos(ka) * rr, fy + Math.Sin(ka) * rr);
                }
            }

            /* How hot the buried geometry runs: it lights up as the seal is
               charged, struck or locked on, so the pattern is never static
               wallpaper. */
            double heat = 0.5 * LockOn + 0.35 * Pulse + 0.25 * Charge;

            // guilloche: two strands braided between the ward and the lune arcs
            double brR = R * 0.971;
            double brW = R * 0.010;
            double brSpin = RotA * 0.4;
            int brN = Math.Max(60, (int)Math.Round((Num.TAU * brR) / (cellW * 1.6)));
            for (int i = 0; i < brN; i++)
            {
                double a = ((double)i / brN) * Num.TAU;
                double s0 = Math.Sin(a * 12 + brSpin);
                double ca = Math.Cos(a), sa = Math.Sin(a);
                for (int st = -1; st <= 1; st += 2)
                {
                    double r = brR + st * s0 * brW;
                    glyphs.Draw(g, st < 0 ? '·' : '∙', st < 0 ? 4 : 1, 4,
                        (st < 0 ? 0.56 : 0.66) * (0.8 + 0.35 * heat), cx + ca * r, cy + sa * r);
                }
            }
            // the 24 knots where the strands cross, some flashing
            for (int k = 0; k < 24; k++)
            {
                double a = (k * Math.PI - brSpin) / 12;
                double fl = 0.5 + 0.5 * Math.Sin(t * 2.1 - k * 0.9);
                glyphs.Draw(g, fl > 0.86 ? '✦' : '+', fl > 0.86 ? 4 : 3,
                    fl > 0.86 ? 5 : 4, 0.45 + 0.35 * fl + 0.2 * heat,
                    cx + Math.Cos(a) * brR, cy + Math.Sin(a) * brR);
            }

            // chevron: a zigzag band between the dashed ring and the lunes,
            // with a bright mark travelling round its peaks
            double zzR = R * 0.915;
            double zzA = R * 0.014;
            int zzN = 70;
            double zzSpin = RotA * 0.28;
            for (int i = 0; i < zzN; i++)
            {
                double a0 = ((double)i / zzN) * Num.TAU + zzSpin;
                double a1 = ((double)(i + 1) / zzN) * Num.TAU + zzSpin;
                double r0 = (i % 2 == 0) ? zzR + zzA : zzR - zzA;
                double r1 = (i % 2 == 0) ? zzR - zzA : zzR + zzA;
                double x0 = cx + Math.Cos(a0) * r0, y0 = cy + Math.Sin(a0) * r0;
                double x1 = cx + Math.Cos(a1) * r1, y1 = cy + Math.Sin(a1) * r1;
                double dx = x1 - x0, dy = y1 - y0;
                double len = Math.Sqrt(dx * dx + dy * dy);
                int steps = Math.Max(2, (int)Math.Round(len / (cellW * 1.15)));
                char gl2 = LineGlyph(dx, dy);
                double wv = 0.5 + 0.5 * Math.Sin(t * 1.5 - i * 0.38);
                for (int k = 0; k < steps; k++)
                {
                    double tt = (k + 0.5) / steps;
                    glyphs.Draw(g, gl2, 1, 4, 0.42 + 0.34 * (wv + 0.3 * heat),
                        x0 + dx * tt, y0 + dy * tt);
                }
                if (i % 2 == 0)
                {
                    bool hot = wv > 0.84;
                    glyphs.Draw(g, hot ? '✦' : '·', hot ? 4 : 5, hot ? 5 : 4,
                        0.5 + 0.45 * wv * (0.6 + 0.4 * heat), x0, y0);
                }
            }

            // two inner dotted rings around the eye; the inner medallions ride
            // the outer one and the conduit starts at its edge
            double in1 = R * 0.672;
            int n1 = Math.Max(36, (int)Math.Round((Num.TAU * in1) / (cellW * 1.55)));
            for (int i = 0; i < n1; i++)
            {
                double a = ((double)i / n1) * Num.TAU - RotB * 0.22;
                double ca = Math.Cos(a), sa = Math.Sin(a);
                if (InEye(ca * 0.672, sa * 0.672)) continue;
                bool mark = i % 9 == 0;
                glyphs.Draw(g, mark ? '·' : '∙', mark ? 5 : 1, mark ? 5 : 3,
                    mark ? 0.85 : 0.55, cx + ca * in1, cy + sa * in1);
            }
            double in2 = R * 0.56;
            int n2 = Math.Max(30, (int)Math.Round((Num.TAU * in2) / (cellW * 2.0)));
            for (int i = 0; i < n2; i++)
            {
                double a = ((double)i / n2) * Num.TAU + RotA * 0.3;
                double ca = Math.Cos(a), sa = Math.Sin(a);
                if (InEye(ca * 0.56, sa * 0.56)) continue;
                bool tick = i % 3 == 0;
                glyphs.Draw(g, tick ? '·' : '∙', tick ? 3 : 1, tick ? 4 : 3,
                    tick ? 0.7 : 0.5, cx + ca * in2, cy + sa * in2);
            }

            // two hands sweeping the ward in opposite directions, like a clock
            // the circle uses to measure something other than time
            for (int h = 0; h < 2; h++)
            {
                double a = h == 0 ? RotA * 1.15 : -RotB * 1.45 + 1.9;
                double r0 = R * (h == 0 ? 0.70 : 0.84);
                double r1 = R * 0.992;
                double len = r1 - r0;
                int steps = Math.Max(6, (int)Math.Round(len / (cellH * 0.56)));
                double ca = Math.Cos(a), sa = Math.Sin(a);
                char lg = LineGlyph(ca, sa);
                for (int k = 0; k < steps; k++)
                {
                    double tt = (double)k / steps;
                    double rad = r0 + len * tt;
                    double px = cx + ca * rad, py = cy + sa * rad;
                    if (k > 0 && k % 6 == 0)
                        glyphs.Draw(g, '·', h == 0 ? 1 : 5, 5, 0.6 + 0.3 * tt, px, py);
                    else
                        glyphs.Draw(g, lg, h == 0 ? 1 : 3, 3 + (tt > 0.6 ? 1 : 0),
                            0.18 + 0.6 * tt * tt, px, py);
                }
                glyphs.Draw(g, '·', h == 0 ? 1 : 3, 5, 0.7,
                    cx + ca * (r1 - cellH * 1.6), cy + sa * (r1 - cellH * 1.6));
                glyphs.Draw(g, '✦', h == 0 ? 4 : 3, 6, 0.95, cx + ca * r1, cy + sa * r1);
            }
        }

        /* ── ash ─────────────────────────────────────────── */
        void DrawAsh(Canvas g, double t)
        {
            for (int i = 0; i < ash.Length; i++)
            {
                Ash a = ash[i];
                double px = a.x * W, py = a.y * H;

                /* the ward keeps a clear window: ash thins out toward the eye */
                double dx = px - cx, dy = py - cy;
                double d = Math.Sqrt(dx * dx + dy * dy) / R;
                double keep = Num.Clamp((d - 0.45) / 0.6, 0.15, 1);

                double fl = 0.55 + 0.45 * Math.Sin(t * (1.1 + a.size) + a.phase);
                int lev = a.size > 0.7 ? 2 : 1;
                glyphs.Draw(g, a.c, 0, lev, (0.1 + 0.3 * fl) * keep, SnapX(px), SnapY(py));
            }
        }

        /* ── the torn page ───────────────────────────────── */
        /* On a strike, horizontal bands of the type tear sideways and scatter.
           The band geometry is fixed by the strike's seed and only the ink
           flickers, so it reads as a tear rather than as noise. */
        void DrawGlitch(Canvas g, double t)
        {
            if (glitch <= 0.01) return;

            int bands = 7;
            int budget = 1500;
            const string chars = "abcdefghijklmnopqrstuvwxyz0123456789+=<>/*-.:;|";

            for (int b = 0; b < bands && budget > 0; b++)
            {
                double h1 = Frac(Math.Sin((b + 1) * 12.9898 + glitchSeed) * 43758.5453);
                double h2 = Frac(Math.Sin((b + 1) * 78.233 + glitchSeed) * 24634.6345);
                double h3 = Frac(Math.Sin((b + 1) * 39.425 + glitchSeed) * 12345.6789);

                int row = 1 + (int)(h1 * (rows - 4));
                int height = 1 + (int)(h2 * 2.4);
                int shift = (int)Math.Round((h3 - 0.5) * cols * 0.42);

                for (int r = 0; r < height; r++)
                {
                    double y = (row + r + 0.5) * cellH;
                    for (int i = 0; i < cols; i += 1)
                    {
                        if (budget <= 0) break;
                        double n = Frac(Math.Sin(i * 12.9898 + r * 78.233 + glitchSeed) * 43758.5453);
                        if (n > 0.42) continue;

                        int j = i + shift;
                        if (j < 0 || j >= cols) continue;
                        char ch = chars[(int)(n * chars.Length) % chars.Length];
                        bool red = Frac(n * 7.13) < 0.28;
                        glyphs.Draw(g, ch, red ? 1 : 0, red ? 3 : 2,
                            glitch * (0.22 + 0.3 * n), (j + 0.5) * cellW, y);
                        budget--;
                    }
                }
            }
        }

        static double Frac(double v) { return v - Math.Floor(v); }

        /* ── the rune cascade ────────────────────────────── */
        /* A bright head running around the outer band, lighting each rune as it
           passes. Only runs for a few seconds after a lock-on. */
        void DrawCascade(Canvas g, double t)
        {
            if (cascadeStart < 0) return;
            double age = t - cascadeStart;
            if (age > 3.4) { cascadeStart = -1; return; }

            double head = -Math.PI / 2 + age * 2.4;
            double bandR = R * 1.045;

            for (int k = 0; k <= 46; k++)
            {
                double back = k / 46.0;
                double a = head - back * cascadeLen;
                double fade = Math.Pow(1 - back, 1.6) * Num.Clamp((3.4 - age) / 0.8, 0, 1);
                if (fade <= 0.03) continue;

                int idx = (int)Math.Floor(((a % Num.TAU + Num.TAU) % Num.TAU) / Num.TAU * 64) % Runes.Length;
                char ch = Runes[(idx + k) % Runes.Length];
                bool flash = back < 0.1;
                int fam = flash ? 4 : (k % 5 == 0 ? 3 : 1);
                int lev = flash ? 6 : (int)Num.Clamp(5 - back * 2, 3, 6);
                glyphs.Draw(g, ch, fam, lev, 0.85 * fade,
                    SnapX(cx + Math.Cos(a) * bandR), SnapY(cy + Math.Sin(a) * bandR));

                /* a second, wider pass so the wave has body */
                glyphs.Draw(g, '·', flash ? 4 : 3, 3, 0.4 * fade,
                    SnapX(cx + Math.Cos(a) * (bandR - cellH * 1.6)), SnapY(cy + Math.Sin(a) * (bandR - cellH * 1.6)));
            }
        }

        /* ── smoke off the blood ─────────────────────────── */
        /* Thin wisps rising from the blood under the ward. They grow with
           charge and flare with every pulse, so the pool reads as something
           hot and alive rather than a painted band. */
        void DrawSmoke(Canvas g, double t)
        {
            double baseY = cy + R * 0.955;
            double span = R * 1.0;
            double power = Num.Clamp(0.26 + Charge * 0.6 + Pulse * 0.48 + LockOn * 0.45 + Beat * 0.1, 0, 1);

            for (int i = 0; i < 10; i++)
            {
                double h1 = Frac(Math.Sin((i + 1) * 12.9898) * 43758.5453);
                double h2 = Frac(Math.Sin((i + 1) * 78.233) * 24634.6345);
                double h3 = Frac(Math.Sin((i + 1) * 39.425) * 12345.6789);

                double x0 = cx + (h1 * 2 - 1) * span * 0.9;
                double phase = h2 * Num.TAU;
                double tall = power * R * (0.30 + 0.44 * h3) * (0.72 + 0.28 * Math.Sin(phase + t * 0.6));
                if (tall < cellH * 1.6) continue;

                int steps = (int)(tall / (cellH * 1.1));
                for (int k = 0; k < steps; k++)
                {
                    double tt = (double)k / steps;
                    double sway = Math.Sin(t * 0.8 + phase + k * 0.34) * (0.012 + 0.06 * tt) * R;
                    double curl = Math.Sin(t * 0.31 + phase * 1.9) * 0.07 * tt * R;
                    double px = x0 + sway + curl;
                    double py = baseY - k * cellH * 1.1;
                    double fade = (1 - tt * 0.85) * (0.6 + 0.32 * Math.Sin(t * 0.9 + phase + tt * 4));
                    if (fade <= 0.06) continue;

                    bool warm = tt < 0.25;
                    char ch = k % 4 == 0 ? '~' : (k % 4 == 2 ? '\'' : '·');
                    double a = Num.Clamp(fade * (warm ? 0.95 : 0.8), 0, 0.9);
                    glyphs.Draw(g, ch, warm ? 2 : 0, warm ? 4 : 3, a, SnapX(px), SnapY(py));
                }
            }
        }

        /* ── the star carries the charge ─────────────────── */
        /* On lock-on a bead of light runs from each vertex down its arm toward
           the next point of the pentagram, trailing cinders behind it. */
        void DrawStarPulse(Canvas g, double t)
        {
            if (starPulseStart < 0) return;
            double age = t - starPulseStart;
            if (age > 1.6) { starPulseStart = -1; return; }

            double Rv = R * 0.995;
            double rotP = -Math.PI / 2 + Math.Sin(t * 0.03) * 0.03 + RotB * 0.25;
            const int pent = 5;
            for (int i = 0; i < pent; i++)
            {
                double head = Num.Clamp((age - i * 0.07) / 0.85, 0, 1);
                if (head <= 0) continue;
                double fade = Num.Clamp((1.6 - age) / 0.5, 0, 1);

                double a0 = rotP + ((double)i / pent) * Num.TAU;
                double a1 = rotP + ((double)((i + 2) % pent) / pent) * Num.TAU;
                double x0 = Math.Cos(a0) * Rv, y0 = Math.Sin(a0) * Rv;
                double x1 = Math.Cos(a1) * Rv, y1 = Math.Sin(a1) * Rv;

                int trail = 11;
                for (int k = 0; k < trail; k++)
                {
                    double tt = head - (k / (double)(trail - 1)) * 0.22;
                    if (tt < 0 || tt > 1) continue;
                    double sx = x0 + (x1 - x0) * tt, sy = y0 + (y1 - y0) * tt;
                    if (InEye(sx / R, sy / R)) continue;
                    double f = Math.Pow(1 - (double)k / trail, 1.5) * fade;
                    if (f <= 0.04) continue;

                    bool hot = k == 0;
                    char ch = hot ? '✦' : (k < 3 ? '·' : '∙');
                    int fam = hot ? 4 : 3;
                    int lev = hot ? 6 : (k < 4 ? 5 : 3);
                    glyphs.Draw(g, ch, fam, lev, (hot ? 0.95 : 0.7) * f,
                        SnapX(cx + sx), SnapY(cy + sy));
                }
            }
        }

        /* ── static ──────────────────────────────────────── */
        void DrawArcs(Canvas g, double t)
        {
            for (int i = 0; i < Arcs.Count; i++)
            {
                Arc ar = Arcs[i];
                double u = Num.Clamp(ar.life / ar.max, 0, 1);
                double fade = Math.Pow(1 - u, 0.7);
                double flick = 0.55 + 0.45 * Math.Sin(t * 47 + ar.seed * 3.1);
                double alpha = fade * flick;
                if (alpha <= 0.03) continue;

                int steps = 16;
                double px = 0, py = 0;
                for (int k = 0; k <= steps; k++)
                {
                    double tt = (double)k / steps;
                    double rad = Num.Lerp(ar.r0, ar.r1, tt);
                    double a = ar.ang + Math.Sin(k * 2.4 + ar.seed) * 0.022 * (0.3 + tt);
                    double gx = cx + Math.Cos(a) * rad * R;
                    double gy = cy + Math.Sin(a) * rad * R;
                    char ch = k == 0 ? '·' : LineGlyph(gx - px, gy - py);
                    px = gx; py = gy;

                    bool core = k % 4 == 0;
                    glyphs.Draw(g, ch, core ? 5 : 3, core ? 6 : 4, alpha * (core ? 0.95 : 0.6),
                        SnapX(gx), SnapY(gy));

                    /* forks */
                    if (k > 2 && k < steps - 2 && k % 5 == 0)
                    {
                        double fa = a + (Math.Sin(k * 9.1 + ar.seed) > 0 ? 0.13 : -0.13);
                        double fr = rad + 0.045;
                        double fx = cx + Math.Cos(fa) * fr * R;
                        double fy = cy + Math.Sin(fa) * fr * R;
                        glyphs.Draw(g, LineGlyph(fx - gx, fy - gy), 5, 4, alpha * 0.5, SnapX(fx), SnapY(fy));
                    }
                }
            }
        }

        /* ── the slick under the seal ────────────────────── */
        /* Not a pool across the desktop: a shallow band of blood that seeps out
           from under the ward's bottom edge and rises as the seal is charged. */
        void DrawBloodPool(Canvas g, double t)
        {
            double depth = (0.014 + 0.085 * Charge + 0.055 * Pulse + 0.014 * Beat) * R + cellH * 0.5;
            double baseY = cy + R * 0.955;
            double halfW = R * 1.02;

            int i0 = (int)((cx - halfW) / cellW);
            int i1 = (int)((cx + halfW) / cellW);

            for (int i = i0; i <= i1; i++)
            {
                double x = (i + 0.5) * cellW;
                double u = (x - cx) / halfW;
                if (u < -1 || u > 1) continue;
                double edge = Math.Sqrt(Math.Max(0, 1 - u * u));

                double surf = baseY
                    + Math.Sin(x * 0.021 + t * 1.25) * cellH * 0.85
                    + Math.Sin(x * 0.0083 - t * 0.72) * cellH * 0.55
                    - edge * R * 0.03;

                int rowsFill = (int)Math.Round((depth * edge) / cellH);
                for (int r = 0; r <= rowsFill; r++)
                {
                    double y = surf + r * cellH;
                    double k = (double)r / Math.Max(1, rowsFill);
                    if (Frac(Math.Sin(i * 12.9898 + r * 78.233) * 43758.5453) > 0.72 - k * 0.3) continue;
                    int lev = r == 0 ? 4 : (k < 0.5 ? 3 : 2);
                    glyphs.Draw(g, r == 0 ? '─' : '·', 2, lev,
                        (r == 0 ? 0.62 : 0.42 - k * 0.2) * (0.5 + 0.5 * edge), x, SnapY(y));
                }
            }
        }

        /* ── cracks ──────────────────────────────────────── */
        /* A violent pulse fractures the ward. Each crack runs outward from the
           ring and is revealed front-to-back over its first quarter second, so
           it reads as something breaking rather than a line switching on. */
        void DrawCracks(Canvas g, double t)
        {
            for (int i = 0; i < Cracks.Count; i++)
            {
                Crack ck = Cracks[i];
                double u = Num.Clamp(ck.life / ck.max, 0, 1);
                double fade = Math.Pow(1 - u, 1.35);
                if (fade <= 0.02) continue;

                double reveal = Num.Clamp(u / 0.16, 0, 1);
                int steps = Math.Max(5, (int)Math.Round(((ck.r1 - ck.r0) * R) / (cellH * 0.52)));
                double prevX = 0, prevY = 0;
                for (int k = 0; k <= steps; k++)
                {
                    double tt = (double)k / steps;
                    if (tt > reveal) break;

                    double rad = Num.Lerp(ck.r0, ck.r1, tt);
                    double a = ck.ang
                        + Math.Sin(k * 2.7 + ck.seed) * 0.008 * (1 - tt * 0.35)
                        + Math.Sin(k * 0.83 + ck.seed * 2.1) * 0.003;
                    double px = cx + Math.Cos(a) * rad * R;
                    double py = cy + Math.Sin(a) * rad * R;
                    char ch = k == 0 ? '✦' : LineGlyph(px - prevX, py - prevY);
                    prevX = px; prevY = py;

                    bool near = k < 4;
                    bool cold = k % 6 == 0;
                    int fam = near ? 3 : (cold ? 5 : (k % 3 == 0 ? 4 : 1));
                    int lev = near ? 6 : (cold ? 4 : (k % 3 == 0 ? 4 : 3));
                    double al = fade * (near ? 1 : 0.78);
                    glyphs.Draw(g, ch, fam, lev, al, px, py);
                }
            }
        }

        /* ── The seal ────────────────────────────────────── */
        /* ── the power in the circle ─────────────────────── */
        static double Phase(double a)
        {
            a = a % Num.TAU;
            if (a > Math.PI) a -= Num.TAU;
            if (a < -Math.PI) a += Num.TAU;
            return a;
        }

        /* The ward is not only drawn, it is working. A wave of charge runs round
           the circle the way current runs round a circuit: each pentagram
           vertex flares as the wave reaches it, then the medallion beside it,
           and a bead of light runs out along the conduit from the inner
           medallion to the outer one. A gleam runs round each ward ring. The
           whole circuit quickens as the seal is charged, pulsed or locked
           on. */
        void DrawPower(Canvas g, double t)
        {
            if (glowTex == null) glowTex = BuildGlowTex();

            double rotP = -Math.PI / 2 + Math.Sin(t * 0.03) * 0.03 + RotB * 0.25;
            const int pent = 5;
            double step = Num.TAU / pent;
            double speed = 0.62 + Charge * 1.05 + LockOn * 0.85 + Pulse * 0.6;
            double phase = t * speed;
            double hot = Num.Clamp(0.45 + Charge * 0.4 + LockOn * 0.35 + Pulse * 0.35, 0, 1);

            for (int i = 0; i < pent; i++)
            {
                // the vertex, then half a step later the medallion beside it
                double av = rotP + i * step;
                double dv = Math.Abs(Phase(phase - av));
                double fv = Math.Exp(-(dv * dv) / (0.34 * 0.34));
                if (fv > 0.04)
                {
                    double vxp = cx + Math.Cos(av) * R * 0.995;
                    double vyp = cy + Math.Sin(av) * R * 0.995;
                    g.Glow(vxp, vyp, R * (0.07 + 0.05 * fv), fv * (0.26 + 0.2 * hot), glowTex);
                    glyphs.Draw(g, '✦', 4, 6, Num.Clamp(0.45 + 0.55 * fv, 0, 1), vxp, vyp);
                    for (int k = 0; k < 4; k++)
                    {
                        double ra = ((double)k / 4) * Num.TAU + t * 0.4 + i;
                        double rr = R * (0.020 + 0.026 * fv);
                        glyphs.Draw(g, '·', 4, 5, 0.85 * fv, vxp + Math.Cos(ra) * rr, vyp + Math.Sin(ra) * rr);
                    }
                }

                double am = rotP + (i + 0.5) * step;
                double dm = Math.Abs(Phase(phase - am));
                double fm = Math.Exp(-(dm * dm) / (0.40 * 0.40));
                if (fm <= 0.02) continue;

                double mx = cx + Math.Cos(am) * R * 0.808;
                double my = cy + Math.Sin(am) * R * 0.808;
                double rrM = R * 0.082;

                g.Glow(mx, my, R * (0.13 + 0.07 * fm), fm * (0.36 + 0.2 * hot), glowTex);

                // the medallion's inner dot ring catches the charge
                double mrIn = rrM * 0.80;
                int dotN = 20;
                for (int k = 0; k < dotN; k++)
                {
                    double a = ((double)k / dotN) * Num.TAU - RotB * 0.3 + i;
                    glyphs.Draw(g, '·', 4, 6, fm * (k % 2 == 0 ? 0.95 : 0.7),
                        mx + Math.Cos(a) * mrIn, my + Math.Sin(a) * mrIn);
                }
                // a burning star and a small halo at the centre
                glyphs.Draw(g, '✦', 4, 6, fm, mx, my);
                for (int k = 0; k < 8; k++)
                {
                    double ra = ((double)k / 8) * Num.TAU + t * 0.6 + i;
                    double rr2 = rrM * (0.34 + 0.12 * fm);
                    glyphs.Draw(g, '·', 5, 5, 0.85 * fm, mx + Math.Cos(ra) * rr2, my + Math.Sin(ra) * rr2);
                }

                // discharge: a bead runs outward along the conduit
                double gap = R * (0.808 - 0.622) - rrM - R * 0.050;
                if (gap > cellH)
                {
                    double tt = Num.Clamp(1 - fm, 0, 1);
                    for (int k = 0; k < 6; k++)
                    {
                        double tk = tt - k * 0.035;
                        if (tk < 0 || tk > 1) continue;
                        double rad = R * 0.622 + R * 0.050 + gap * tk;
                        bool head = k == 0;
                        glyphs.Draw(g, head ? '✦' : '·', head ? 4 : 5, head ? 6 : 5 - k,
                            (head ? 0.95 : 0.7) * fm, cx + Math.Cos(am) * rad, cy + Math.Sin(am) * rad);
                    }
                }
            }

            // a gleam running round each of the two ward rings
            double[] ringR = { 1.028, 1.064 };
            for (int rI = 0; rI < 2; rI++)
            {
                double gA = phase * 0.9 + rI * 1.7;
                for (int k = 0; k < 26; k++)
                {
                    double a = gA - k * 0.030;
                    double f = 1 - k / 26.0;
                    double rr = R * ringR[rI];
                    glyphs.Draw(g, '·', 4, k < 4 ? 6 : 4, 0.72 * f * f,
                        cx + Math.Cos(a) * rr, cy + Math.Sin(a) * rr);
                }
            }
        }

        /* A halo of light motes drifting round the outside of the ward, each
           on its own slow orbit and its own twinkle, as if the circle were
           shedding sparks of what it is made of. */
        void DrawPowerDust(Canvas g, double t)
        {
            const int n = 34;
            for (int i = 0; i < n; i++)
            {
                double h1 = Frac(Math.Sin((i + 1) * 12.9898 + 4.1) * 43758.5453);
                double h2 = Frac(Math.Sin((i + 1) * 78.233 + 1.7) * 24634.6345);
                double h3 = Frac(Math.Sin((i + 1) * 39.425 + 9.3) * 12345.6789);
                double dir = (i & 1) == 0 ? 1 : -1;
                double a = h1 * Num.TAU + t * dir * (0.05 + 0.09 * h2) + RotA * 0.2;
                double rad = R * (1.055 + 0.17 * h3 + 0.018 * Math.Sin(t * 0.5 + i * 1.9));
                double tw = 0.5 + 0.5 * Math.Sin(t * (0.7 + 1.3 * h2) + i * 2.3);
                double al = 0.16 + 0.66 * tw * tw;
                char ch = tw > 0.86 ? '✦' : (tw > 0.55 ? '·' : '∙');
                int fam = h2 < 0.45 ? 4 : (h2 < 0.8 ? 3 : 5);
                int lev = tw > 0.86 ? 6 : 5;
                glyphs.Draw(g, ch, fam, lev, al,
                    cx + Math.Cos(a) * rad, cy + Math.Sin(a) * rad);
            }
        }

        void DrawSeal(Canvas g, double t)
        {
            long p0 = System.Diagnostics.Stopwatch.GetTimestamp();
            DotArc(g, R * 1.118, cellW * 2.4, 2, 3, 0.32);

            double rotO = RotA * 0.06;
            double rotP = -Math.PI / 2 + Math.Sin(t * 0.03) * 0.03 + RotB * 0.25;

            // ── the outer ward: three rings with the alphabet cut between ──
            DotArc(g, R * 1.064, cellW * 0.32, 1, 5, 0.95);
            DotArc(g, R * 1.028, cellW * 0.32, 1, 5, 0.95);

            /* On lock-on and violent pulses the ward rings surge white-hot
               for a moment, the way heated iron does. */
            double surge = Num.Clamp(LockOn * 1.05 + Pulse * 0.9, 0, 1);
            if (surge > 0.02)
            {
                double sa = 0.9 * surge;
                DotArc(g, R * 1.064, cellW * 0.30, 5, 6, sa);
                DotArc(g, R * 1.028, cellW * 0.30, 5, 6, sa);
                DotArc(g, R * 1.046, cellW * 0.75, 5, 5, sa * 0.55);
            }

            MsRings += Since(p0); p0 = System.Diagnostics.Stopwatch.GetTimestamp();
            double bandR = R * 1.046;
            int bandCount = Math.Max(40, (int)Math.Round((Num.TAU * bandR) / (cellW * 1.45)));
            /* Two pale reading lights run opposite ways round the script band,
               as if the words were being spoken aloud; they quicken when the
               seal is charged, locked on or pulsed. */
            double readSpeed = 0.42 * (1 + Charge * 1.2 + LockOn * 0.9 + Pulse * 0.8);
            double readA = rotO * 2.0 + t * readSpeed;
            double readB = -rotO * 1.5 - t * readSpeed * 0.71 + 1.3;
            for (int i = 0; i < bandCount; i++)
            {
                double a = ((double)i / bandCount) * Num.TAU + rotO;
                bool hot = i % 8 == 0;
                bool cold = i % 13 == 6;
                double flick = 0.7 + 0.3 * Math.Sin(t * 0.62 + i * 1.7);
                char ch = Runes[i % Runes.Length];
                Color col = hot ? Pal.Solid(3, 6)
                          : cold ? Pal.Dim(5, 4, 0.55 + 0.3 * flick)
                          : Pal.Dim(1, 5, 0.4 + 0.36 * flick);
                double gx = cx + Math.Cos(a) * bandR, gy = cy + Math.Sin(a) * bandR;
                runeSet.Draw(g, ch, col, gx, gy);

                double dA = AngleDist(a, readA);
                if (dA < 0.55)
                {
                    double kk = 1 - dA / 0.55; kk = Math.Pow(kk, 1.5);
                    runeSet.Draw(g, ch, Pal.Dim(4, 6, 0.95 * kk), gx, gy);
                    if (dA < 0.21)
                    {
                        double kc = 1 - dA / 0.21; kc *= kc;
                        runeSet.Draw(g, ch, Pal.Dim(5, 6, kc), gx, gy);
                    }
                }
                double dB = AngleDist(a, readB);
                if (dB < 0.36)
                {
                    double kk = 1 - dB / 0.36; kk *= kk;
                    runeSet.Draw(g, ch, Pal.Dim(5, 5, 0.8 * kk), gx, gy);
                }
            }

            // compass ticks just inside the ward
            for (int i = 0; i < 60; i++)
            {
                double a = ((double)i / 60) * Num.TAU - rotO * 0.4;
                bool major = i % 5 == 0;
                double rr = R * (major ? 1.014 : 1.018);
                glyphs.Draw(g, '·', major ? 1 : 1, 5, major ? 0.95 : 0.9, cx + Math.Cos(a) * rr, cy + Math.Sin(a) * rr);
                if (major)
                {
                    glyphs.Draw(g, LineGlyph(Math.Cos(a) * 0.001, 1), 1, 4, 0.8,
                        cx + Math.Cos(a) * R * 1.008, cy + Math.Sin(a) * R * 1.008);
                }
            }

            // ── the ward the figure is bound to ──
            double Rv = R * 0.995;
            DotArc(g, Rv, cellW * 0.3, 1, 5, 0.9);
            if (surge > 0.02) DotArc(g, Rv, cellW * 0.3, 5, 6, 0.85 * surge);

            MsBand += Since(p0); p0 = System.Diagnostics.Stopwatch.GetTimestamp();

            // ── the pentagram ──
            const int pent = 5;
            double[] vx = new double[pent], vy = new double[pent], va = new double[pent];
            for (int i = 0; i < pent; i++)
            {
                double a = rotP + ((double)i / pent) * Num.TAU;
                va[i] = a;
                vx[i] = Math.Cos(a) * Rv;
                vy[i] = Math.Sin(a) * Rv;
            }

            for (int i = 0; i < pent; i++)
            {
                double a0 = va[i], a1 = va[(i + 2) % pent];
                double x0 = Math.Cos(a0) * Rv, y0 = Math.Sin(a0) * Rv;
                double x1 = Math.Cos(a1) * Rv, y1 = Math.Sin(a1) * Rv;
                double len = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
                double ux = (x1 - x0) / len, uy = (y1 - y0) / len;
                int steps = Math.Max(2, (int)Math.Round(len / (cellW * 0.55)));
                char gl = LineGlyph(x1 - x0, y1 - y0);

                int shade = -1;
                for (int k = 0; k <= steps; k++)
                {
                    double tt = (double)k / steps;
                    double sx = Num.Lerp(x0, x1, tt), sy = Num.Lerp(y0, y1, tt);
                    if (InEye(sx / R, sy / R)) continue;
                    double rh = Math.Sqrt(sx * sx + sy * sy) / R;
                    double alpha = rh >= 0.70 ? 1 : Math.Max(0.34, Math.Round((0.34 + 0.66 * Math.Pow((rh - 0.30) / 0.40, 2)) * 10) / 10);
                    int sh = (int)Math.Round(alpha * 100);
                    if (sh != shade) { shade = sh; }
                    glyphs.Draw(g, gl, 3, 6, alpha, cx + sx, cy + sy);
                }

                // runes along both faces of the arm
                double mx = (x0 + x1) * 0.5, my = (y0 + y1) * 0.5;
                double nxv = -uy, nyv = ux;
                if (nxv * mx + nyv * my < 0) { nxv = -nxv; nyv = -nyv; }
                int rowCount = Math.Max(8, (int)Math.Round(len / (cellW * 1.3)));
                double ink = 0.5 + 0.4 * Math.Max(0, Math.Min(1, Math.Sqrt(mx * mx + my * my) / R));
                for (int side = -1; side <= 1; side += 2)
                {
                    for (int k = 0; k < rowCount; k++)
                    {
                        double tt = (k + 0.5) / rowCount;
                        double kx = x0 + (x1 - x0) * tt + nxv * side * cellH * 1.18;
                        double ky = y0 + (y1 - y0) * tt + nyv * side * cellH * 1.18;
                        if (InEye(kx / R, ky / R)) continue;
                        char ch = Runes[(i * 17 + k * 3 + (side > 0 ? 7 : 0)) % Runes.Length];
                        if (k % 4 == 0) runeSet.Draw(g, ch, Pal.Solid(3, 6), cx + kx, cy + ky);
                        else runeSet.Draw(g, ch, 1, 6, ink, cx + kx, cy + ky);
                    }
                }

                // a bead that walks the arm from vertex to vertex, always on
                double run = (t * 0.14 + i * 0.23) % 1.0;
                for (int k = 0; k < 5; k++)
                {
                    double bt = run - k * 0.022;
                    if (bt < 0 || bt > 1) continue;
                    double sx = x0 + (x1 - x0) * bt, sy = y0 + (y1 - y0) * bt;
                    if (InEye(sx / R, sy / R)) continue;
                    bool head = k == 0;
                    char bg = head ? '✦' : (k < 3 ? '·' : '∙');
                    glyphs.Draw(g, bg, head ? 4 : 3, head ? 6 : 4 - k,
                        head ? 0.95 : 0.7 - k * 0.1, cx + sx, cy + sy);
                }
            }

            MsStar += Since(p0); p0 = System.Diagnostics.Stopwatch.GetTimestamp();

            // ── the five lunes ──
            for (int i = 0; i < pent; i++)
            {
                double amid = rotP + ((i + 0.5) / pent) * Num.TAU;

                double arcR = R * 0.945;
                const double arcSpan = 0.62;
                int arcCount = Math.Max(14, (int)Math.Round((arcSpan * 2 * arcR) / (cellW * 1.12)));
                for (int k = 0; k < arcCount; k++)
                {
                    double a = amid + Num.Lerp(-arcSpan, arcSpan, arcCount == 1 ? 0.5 : (double)k / (arcCount - 1));
                    bool hot = k == (arcCount >> 1);
                    char ch = Runes[(i * 13 + k * 5 + 7) % Runes.Length];
                    double px = cx + Math.Cos(a) * arcR, py = cy + Math.Sin(a) * arcR;
                    /* a band of light reading round the rune ring, five
                       crests to the circle */
                    double lw = Math.Sin(a * 6 - t * 2.2);
                    if (hot) runeSet.Draw(g, ch, Pal.Solid(4, 6), px, py);
                    else if (lw > 0.86) runeSet.Draw(g, ch, 3, 6, 0.95, px, py);
                    else runeSet.Draw(g, ch, 1, 6, 0.62 + 0.3 * Math.Sin(t * 0.8 + k * 0.7), px, py);
                }

                for (int dir = -1; dir <= 1; dir += 2)
                {
                    double a = amid + dir * (arcSpan + 0.055);
                    glyphs.Draw(g, '·', 3, 5, 0.9, cx + Math.Cos(a) * arcR, cy + Math.Sin(a) * arcR);
                    glyphs.Draw(g, '·', 1, 4, 0.9, cx + Math.Cos(a) * R * 0.978, cy + Math.Sin(a) * R * 0.978);
                }

                // medallion
                double mr = R * 0.808;
                double mx = cx + Math.Cos(amid) * mr;
                double my = cy + Math.Sin(amid) * mr;
                double rr = R * 0.082;

                int rimN = Math.Max(16, (int)Math.Round((Num.TAU * rr) / (cellW * 1.02)));
                for (int k = 0; k < rimN; k++)
                {
                    double a = ((double)k / rimN) * Num.TAU + RotB * 0.1;
                    char ch = Runes[(i * 5 + k * 3 + 11) % Runes.Length];
                    double px = mx + Math.Cos(a) * rr, py = my + Math.Sin(a) * rr;
                    if (k % 4 == 0) runeSet.Draw(g, ch, Pal.Solid(3, 6), px, py);
                    else runeSet.Draw(g, ch, 1, 6, 0.62, px, py);
                }

                double mrIn = rr * 0.80;
                int dotN = Math.Max(16, (int)Math.Round((Num.TAU * mrIn) / (cellW * 0.72)));
                for (int k = 0; k < dotN; k++)
                {
                    double a = ((double)k / dotN) * Num.TAU - RotB * 0.3 + i;
                    if (k % 3 == 0) glyphs.Draw(g, '·', 4, 6, 0.95, mx + Math.Cos(a) * mrIn, my + Math.Sin(a) * mrIn);
                    else glyphs.Draw(g, '·', 1, 4, 0.85, mx + Math.Cos(a) * mrIn, my + Math.Sin(a) * mrIn);
                }

                for (int k = 0; k < 4; k++)
                {
                    double a = ((double)k / 4) * Num.TAU + i;
                    for (int d = 1; d <= 2; d++)
                    {
                        double rad = mrIn * (0.32 + d * 0.2);
                        glyphs.Draw(g, '·', 2, 5, 0.8, mx + Math.Cos(a) * rad, my + Math.Sin(a) * rad);
                    }
                }

                if (i % 2 == 1) glyphs.Draw(g, '✦', Pal.Solid(4, 6), mx, my);
                else runeSet.Draw(g, Runes[(i * 5 + 2) % Runes.Length], Pal.Solid(4, 6), mx, my);

                // inner medallion and the conduit back to the outer one
                double mr2 = R * 0.622;
                double nx2 = cx + Math.Cos(amid) * mr2;
                double ny2 = cy + Math.Sin(amid) * mr2;
                double rr2 = R * 0.050;
                int n2 = Math.Max(12, (int)Math.Round((Num.TAU * rr2) / (cellW * 0.85)));
                for (int k = 0; k < n2; k++)
                {
                    double a = ((double)k / n2) * Num.TAU - RotB * 0.22 + i;
                    if (k % 3 == 0) glyphs.Draw(g, '·', 3, 4, 0.95, nx2 + Math.Cos(a) * rr2, ny2 + Math.Sin(a) * rr2);
                    else glyphs.Draw(g, '·', 1, 4, 0.85, nx2 + Math.Cos(a) * rr2, ny2 + Math.Sin(a) * rr2);
                }
                glyphs.Draw(g, i % 2 == 1 ? '◇' : '◆', 3, 4, 0.9, nx2, ny2);

                double gap = mr - mr2 - rr - rr2;
                if (gap > cellH * 1.4)
                {
                    int steps = Math.Max(2, (int)Math.Round(gap / (cellH * 1.3)));
                    for (int k = 1; k < steps; k++)
                    {
                        double rad = mr2 + rr2 + (gap * k) / steps;
                        glyphs.Draw(g, '·', 1, 3, 0.9, cx + Math.Cos(amid) * rad, cy + Math.Sin(amid) * rad);
                    }
                }
            }

            // nodes on the pentagon the arms hide behind the eye
            for (int i = 0; i < pent; i++)
            {
                double a = rotP + ((double)(i + 1) / pent) * Num.TAU + Math.PI / pent;
                if (InEye(Math.Cos(a) * 0.5, Math.Sin(a) * 0.5)) continue;
                glyphs.Draw(g, '◇', Pal.Solid(2, 6), cx + Math.Cos(a) * R * 0.5, cy + Math.Sin(a) * R * 0.5);
            }

            // the vertices, on the ward; the top one burns
            for (int i = 0; i < pent; i++)
            {
                bool hot = i == 0;
                if (hot) glyphs.Draw(g, '✦', Pal.Solid(4, 6), cx + vx[i], cy + vy[i]);
                else glyphs.Draw(g, '◆', Pal.Solid(3, 6), cx + vx[i], cy + vy[i]);
            }

            MsLunes += Since(p0); p0 = System.Diagnostics.Stopwatch.GetTimestamp();

            // ── eye frame ──
            DotArc(g, R * 0.748, cellW * 0.36, 3, 6, 0.8);
            DotArc(g, R * 0.700, cellW * 1.5, 2, 5, 0.75);

            for (int i = 0; i < 40; i++)
            {
                double a = ((double)i / 40) * Num.TAU - RotB * 0.12;
                if (i % 4 == 0) glyphs.Draw(g, '·', 3, 5, 0.9, cx + Math.Cos(a) * R * 0.728, cy + Math.Sin(a) * R * 0.728);
                else glyphs.Draw(g, '∙', 1, 3, 0.85, cx + Math.Cos(a) * R * 0.728, cy + Math.Sin(a) * R * 0.728);
            }

            for (int i = 0; i < 10; i++)
            {
                double a = rotP + ((double)i / 10) * Num.TAU + Math.PI / 10;
                char ch = i % 2 == 1 ? '◇' : '◆';
                glyphs.Draw(g, ch, Pal.Solid(1, 6), cx + Math.Cos(a) * R * 0.748, cy + Math.Sin(a) * R * 0.748);
            }
            MsFrame += Since(p0);
        }

        /* Smallest absolute angle between two headings. The atan2(sin, cos)
           form this replaces cost ten times as much in the band loop. */
        static double AngleDist(double a, double b)
        {
            double d = (a - b) % Num.TAU;
            if (d > Math.PI) d -= Num.TAU;
            else if (d < -Math.PI) d += Num.TAU;
            return d < 0 ? -d : d;
        }
    }
}
