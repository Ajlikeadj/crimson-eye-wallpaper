/* A small software compositor for the seal.
   GDI+ charges roughly 10 microseconds per DrawImageUnscaled, which at a few
   thousand glyphs a frame is the entire budget. Here a glyph is rasterised once
   as a white coverage mask and tinted while it is blended, so the atlas is
   keyed by character alone and never misses because a fade moved the colour.
   The blend itself is a handful of integer ops per pixel.

   The canvas owns one 32bppPArgb bitmap; everything is composed in its pixels
   and pushed to the window with a single BitBlt. */

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CrimsonEyeNative
{
    unsafe class Canvas : IDisposable
    {
        public readonly int W, H;
        readonly Bitmap bmp;
        BitmapData data;
        uint* p;
        int stride;
        readonly bool direct;

        public Canvas(int w, int h)
        {
            W = w; H = h;
            bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        }

        /* Direct mode: compose into a buffer someone else owns — the window's
           DIB section — so a finished frame needs no copy before it is shown.
           The buffer must outlive the canvas and stay 32bpp premultiplied. */
        public Canvas(int w, int h, IntPtr bits, int strideBytes)
        {
            W = w; H = h;
            direct = true;
            stride = strideBytes;
            p = (uint*)bits;
        }

        public bool Direct { get { return direct; } }

        public Bitmap Bitmap { get { return bmp; } }

        public void Dispose()
        {
            if (direct) return;
            Unlock();
            bmp.Dispose();
        }

        public void Lock()
        {
            if (direct || data != null) return;
            data = bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            stride = data.Stride;
            p = (uint*)data.Scan0;
        }

        public void Unlock()
        {
            if (direct || data == null) return;
            bmp.UnlockBits(data);
            data = null;
            p = null;
        }

        public void Clear(uint argb)
        {
            Lock();
            if ((W % 2) == 0 && (stride % 8) == 0)
            {
                ulong pair = ((ulong)argb << 32) | argb;
                int half = W / 2;
                for (int y = 0; y < H; y++)
                {
                    ulong* row = (ulong*)((byte*)p + y * stride);
                    for (int x = 0; x < half; x++) row[x] = pair;
                }
            }
            else
            {
                for (int y = 0; y < H; y++)
                {
                    uint* row = p + ((y * stride) >> 2);
                    for (int x = 0; x < W; x++) row[x] = argb;
                }
            }
        }

        /* Darken the whole surface toward black by `k` (0 keeps it, 1 is black).
           Used when the seal sleeps: the light goes out of the whole frame. */
        public void Dim(double k)
        {
            if (k <= 0.001) return;
            if (k > 1) k = 1;
            uint m = (uint)Math.Round((1 - k) * 256);
            if (m >= 256) return;
            Lock();
            for (int y = 0; y < H; y++)
            {
                uint* row = p + ((y * stride) >> 2);
                for (int x = 0; x < W; x++)
                {
                    uint v = row[x];
                    uint rb = (((v & 0x00FF00FF) * m) >> 8) & 0x00FF00FF;
                    uint ga = ((((v >> 8) & 0x00FF00FF) * m) >> 8) & 0x00FF00FF;
                    row[x] = 0xFF000000u | rb | (ga << 8);
                }
            }
        }

        /* Pre-multiplied source over destination. The destination stays opaque,
           which keeps the alpha channel at 255 for the final BitBlt. */
        static uint Over(uint d, uint s, uint a)
        {
            uint na = 255 - a;
            uint lo = (((d & 0x00FF00FF) * na + 0x00800080) >> 8) & 0x00FF00FF;
            uint hi = ((((d >> 8) & 0x00FF00FF) * na + 0x00800080) >> 8) & 0x00FF00FF;
            return (((s & 0x00FF00FF) + lo) & 0x00FF00FF) |
                   (((((s >> 8) & 0x00FF00FF) + hi) & 0x00FF00FF) << 8);
        }

        /* One pixel, for the dev "is anything drawn" probe. */
        public uint Pixel(int x, int y)
        {
            if (x < 0 || y < 0 || x >= W || y >= H) return 0;
            Lock();
            return *(p + ((y * stride) >> 2) + x);
        }

        public void Blend(int x, int y, uint src)
        {
            if (x < 0 || y < 0 || x >= W || y >= H) return;
            uint a = src >> 24;
            if (a == 0) return;
            uint* row = p + ((y * stride) >> 2) + x;
            if (a == 255) { *row = src; return; }
            *row = Over(*row, src, a);
        }

        /* Bake-time write, for one-off textures such as the backdrop. */
        public void Put(int x, int y, uint argb)
        {
            if (x < 0 || y < 0 || x >= W || y >= H) return;
            Lock();
            *(p + ((y * stride) >> 2) + x) = argb;
        }

        /* memmove straight from ntdll: the frame copy is a few megabytes every
           frame and the native routine is several times quicker than a managed
           store loop. */
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        static extern void MemMove(IntPtr dst, IntPtr src, IntPtr len);

        /* Straight frame copy. Both surfaces share a format, so when the rows
           are packed the whole frame goes across in one native memmove; only a
           padded stride falls back to row-by-row stores. */
        public void CopyFrom(Canvas src)
        {
            if (src.W != W || src.H != H) return;
            Lock();
            src.Lock();
            if (stride == W * 4 && src.stride == W * 4)
            {
                MemMove((IntPtr)p, (IntPtr)src.p, (IntPtr)(W * H * 4));
                return;
            }
            if ((W & 1) == 0)
            {
                int half = W >> 1;
                for (int y = 0; y < H; y++)
                {
                    ulong* d = (ulong*)((byte*)p + y * stride);
                    ulong* s = (ulong*)((byte*)src.p + y * src.stride);
                    for (int x = 0; x < half; x++) d[x] = s[x];
                }
            }
            else
            {
                for (int y = 0; y < H; y++)
                {
                    uint* d = p + ((y * stride) >> 2);
                    uint* s = src.p + ((y * src.stride) >> 2);
                    for (int x = 0; x < W; x++) d[x] = s[x];
                }
            }
        }

        /* A straight copy of a premultiplied tile, honouring its ink box. */
        public void Blit(Tile t, int x, int y)
        {
            if (t.Empty) return;
            Lock();
            int x0 = Math.Max(Math.Max(0, x + t.X0), 0), y0 = Math.Max(0, y + t.Y0);
            int x1 = Math.Min(W, x + t.X1), y1 = Math.Min(H, y + t.Y1);
            if (x1 <= x0 || y1 <= y0) return;

            fixed (uint* tile = t.Px)
            {
                for (int yy = y0; yy < y1; yy++)
                {
                    uint* dst = p + ((yy * stride) >> 2) + x0;
                    uint* src = tile + (yy - y) * t.W + (x0 - x);
                    for (int xx = x0; xx < x1; xx++)
                    {
                        uint s = *src++;
                        uint a = s >> 24;
                        if (a == 0) { dst++; continue; }
                        if (a == 255) { *dst++ = s; continue; }
                        *dst = Over(*dst, s, a);
                        dst++;
                    }
                }
            }
        }

        /* Glyphs are positioned by their centre, like canvas fillText. */
        public void BlitCentered(Tile t, double x, double y)
        {
            Blit(t, (int)Math.Round(x) - (t.W >> 1), (int)Math.Round(y) - (t.H >> 1));
        }

        /* Tint a coverage mask with a colour: this is what makes one tile per
           character enough. `rgb` is straight colour, `alpha` scales the whole
           glyph. */
        public void BlitTinted(Tile t, int x, int y, uint rgb, uint alpha)
        {
            if (t.Empty || alpha == 0) return;
            Lock();
            int x0 = Math.Max(0, x + t.X0), y0 = Math.Max(0, y + t.Y0);
            int x1 = Math.Min(W, x + t.X1), y1 = Math.Min(H, y + t.Y1);
            if (x1 <= x0 || y1 <= y0) return;

            fixed (uint* tile = t.Px)
            {
                for (int yy = y0; yy < y1; yy++)
                {
                    uint* dst = p + ((yy * stride) >> 2) + x0;
                    uint* src = tile + (yy - y) * t.W + (x0 - x);
                    for (int xx = x0; xx < x1; xx++)
                    {
                        uint cov = *src++ >> 24;
                        if (cov == 0) { dst++; continue; }
                        if (alpha != 255) cov = (cov * alpha + 127) / 255;
                        if (cov == 0) { dst++; continue; }
                        if (cov == 255) { *dst++ = rgb | 0xFF000000; continue; }
                        uint pr = (((rgb & 0x00FF00FF) * cov + 0x00800080) >> 8) & 0x00FF00FF;
                        uint pg = (((rgb >> 8) & 0x00FF00FF) * cov + 0x00800080) >> 8 & 0x00FF00FF;
                        *dst = Over(*dst, pr | (pg << 8) | (cov << 24), cov);
                        dst++;
                    }
                }
            }
        }

        public void BlitCenteredTinted(Tile t, double x, double y, uint rgb, uint alpha)
        {
            BlitTinted(t, (int)Math.Round(x) - (t.W >> 1), (int)Math.Round(y) - (t.H >> 1), rgb, alpha);
        }

        /* Bilinear rotation for the inscription on the ring. The tile is a
           white coverage mask, so only the alpha channel carries the shape and
           that is the only channel blended here: the sample coordinates step
           incrementally across the row and the mix is two integer lerps, not a
           four-channel double mix per pixel. */
        public void BlitRotated(Tile t, double gx, double gy, double angle, uint rgb, uint alpha)
        {
            if (t.Empty || alpha == 0) return;
            Lock();
            double ca = Math.Cos(angle), sa = Math.Sin(angle);
            double half = Math.Sqrt(t.W * t.W + t.H * t.H) * 0.5 + 1;
            int x0 = (int)Math.Max(0, gx - half), x1 = (int)Math.Min(W, Math.Ceiling(gx + half));
            int y0 = (int)Math.Max(0, gy - half), y1 = (int)Math.Min(H, Math.Ceiling(gy + half));
            if (x1 <= x0 || y1 <= y0) return;
            double hw = t.W * 0.5 - 0.5, hh = t.H * 0.5 - 0.5;
            int tw = t.W, th = t.H;

            fixed (uint* tile = t.Px)
            {
                for (int y = y0; y < y1; y++)
                {
                    double dy = y + 0.5 - gy;
                    uint* dst = p + ((y * stride) >> 2);
                    double dx0 = x0 + 0.5 - gx;
                    double sx = dx0 * ca + dy * sa + hw;
                    double sy = -dx0 * sa + dy * ca + hh;
                    for (int x = x0; x < x1; x++, sx += ca, sy -= sa)
                    {
                        if (sx < 0 || sy < 0) continue;
                        int ix = (int)sx, iy = (int)sy;
                        if (ix >= tw - 1 || iy >= th - 1) continue;
                        double fx = sx - ix, fy = sy - iy;
                        int o = iy * tw + ix;
                        int a00 = (int)(tile[o] >> 24), a10 = (int)(tile[o + 1] >> 24);
                        int a01 = (int)(tile[o + tw] >> 24), a11 = (int)(tile[o + tw + 1] >> 24);
                        int top = a00 + (int)((a10 - a00) * fx);
                        int bot = a01 + (int)((a11 - a01) * fx);
                        int cov = top + (int)((bot - top) * fy);
                        if (cov <= 0) continue;
                        uint a = (uint)cov;
                        if (a > 255) a = 255;
                        if (alpha != 255) a = (a * alpha + 127) / 255;
                        if (a == 0) continue;
                        if (a >= 255) { dst[x] = rgb | 0xFF000000; continue; }
                        uint pr = (((rgb & 0x00FF00FF) * a + 0x00800080) >> 8) & 0x00FF00FF;
                        uint pg = ((((rgb >> 8) & 0x00FF00FF) * a + 0x00800080) >> 8) & 0x00FF00FF;
                        dst[x] = Over(dst[x], pr | (pg << 8) | (a << 24), a);
                    }
                }
            }
        }

        /* Coverage for the small ring dot (radius 0.8) at every 1/8-pixel
           sub-pixel offset: a 3x3 block of alphas, rasterised once instead of
           a sqrt per pixel per dot. The ring arcs draw thousands of these a
           frame, so it is worth the 576-byte table. */
        static readonly byte[] dotCov = BuildDotCov();

        static byte[] BuildDotCov()
        {
            var t = new byte[8 * 8 * 9];
            for (int fy = 0; fy < 8; fy++)
                for (int fx = 0; fx < 8; fx++)
                    for (int ky = -1; ky <= 1; ky++)
                        for (int kx = -1; kx <= 1; kx++)
                        {
                            double dx = kx + 0.5 - fx / 8.0;
                            double dy = ky + 0.5 - fy / 8.0;
                            double cov = 1.3 - Math.Sqrt(dx * dx + dy * dy);
                            if (cov < 0) cov = 0;
                            if (cov > 1) cov = 1;
                            t[((fy * 8 + fx) * 9) + (ky + 1) * 3 + (kx + 1)] = (byte)(cov * 255 + 0.5);
                        }
            return t;
        }

        /* The same radius-0.8 soft dot as Dot(), from the coverage table.
           `argb` carries the colour (its alpha scales the whole dot). */
        public void DotSoft(double x, double y, uint argb)
        {
            Lock();
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
            int fx = (int)((x - ix) * 8); if (fx < 0) fx = 0; else if (fx > 7) fx = 7;
            int fy = (int)((y - iy) * 8); if (fy < 0) fy = 0; else if (fy > 7) fy = 7;
            if (ix < -2 || iy < -2 || ix > W + 1 || iy > H + 1) return;
            int baseA = (int)(argb >> 24);
            if (baseA == 0) return;
            uint rgb = argb & 0x00FFFFFF;
            int o = (fy * 8 + fx) * 9;
            for (int ky = -1; ky <= 1; ky++)
            {
                int py = iy + ky;
                if (py < 0 || py >= H) continue;
                uint* row = p + ((py * stride) >> 2);
                int ro = o + (ky + 1) * 3;
                for (int kx = -1; kx <= 1; kx++)
                {
                    int cov = dotCov[ro + kx + 1];
                    if (cov == 0) continue;
                    int px = ix + kx;
                    if (px < 0 || px >= W) continue;
                    uint a = baseA == 255 ? (uint)cov : (uint)((baseA * cov + 127) / 255);
                    if (a == 0) continue;
                    if (a >= 255) { row[px] = rgb | 0xFF000000; continue; }
                    uint pr = (((rgb & 0x00FF00FF) * a + 0x00800080) >> 8) & 0x00FF00FF;
                    uint pg = ((((rgb >> 8) & 0x00FF00FF) * a + 0x00800080) >> 8) & 0x00FF00FF;
                    row[px] = Over(row[px], pr | (pg << 8) | (a << 24), a);
                }
            }
        }

        /* A soft round dot. The coverage ramp keeps a ring of them from reading
           as a staircase, which a filled rectangle always does. */
        public void Dot(double x, double y, double radius, uint argb)
        {
            Lock();
            int x0 = (int)Math.Floor(x - radius - 0.5), x1 = (int)Math.Ceiling(x + radius + 0.5);
            int y0 = (int)Math.Floor(y - radius - 0.5), y1 = (int)Math.Ceiling(y + radius + 0.5);
            if (x1 <= 0 || y1 <= 0 || x0 >= W || y0 >= H) return;
            uint rgb = argb & 0x00FFFFFF;
            uint baseA = argb >> 24;

            for (int py = y0; py < y1; py++)
            {
                if (py < 0 || py >= H) continue;
                double dy = py + 0.5 - y;
                uint* row = p + ((py * stride) >> 2);
                for (int px = x0; px < x1; px++)
                {
                    if (px < 0 || px >= W) continue;
                    double dx = px + 0.5 - x;
                    double cov = radius + 0.5 - Math.Sqrt(dx * dx + dy * dy);
                    if (cov <= 0) continue;
                    if (cov > 1) cov = 1;
                    uint a = (uint)(baseA * cov + 0.5);
                    if (a == 0) continue;
                    if (a >= 255) { row[px] = rgb | 0xFF000000; continue; }
                    uint pr = (((rgb & 0x00FF00FF) * a + 0x00800080) >> 8) & 0x00FF00FF;
                    uint pg = ((((rgb >> 8) & 0x00FF00FF) * a + 0x00800080) >> 8) & 0x00FF00FF;
                    row[px] = Over(row[px], pr | (pg << 8) | (a << 24), a);
                }
            }
        }

        /* Radial bloom. The texture keeps straight (unpremultiplied) colour so
           the alpha can be modulated here without darkening the centre.
           The bloom covers a very large square, but its sample only changes
           once per texel (a 128-wide texture stretched over ~1600 px), so the
           loop walks the texture and blends each texel as one premultiplied
           block instead of re-sampling and re-premultiplying every pixel. */
        public void Glow(double cx, double cy, double radius, double alpha, Tile tex)
        {
            if (alpha <= 0.004 || radius < 1) return;
            Lock();
            int x0 = (int)Math.Max(0, cx - radius), x1 = (int)Math.Min(W, Math.Ceiling(cx + radius));
            int y0 = (int)Math.Max(0, cy - radius), y1 = (int)Math.Min(H, Math.Ceiling(cy + radius));
            if (x1 <= x0 || y1 <= y0) return;
            double left = cx - radius, top = cy - radius;
            double scale = tex.W / (radius * 2);
            double inv = 1.0 / scale;
            int ai = (int)(alpha * 256.0 + 0.5);
            if (ai <= 0) return;
            if (ai > 256) ai = 256;

            /* A small bloom (the wisps' orbs, a few dozen pixels) has fewer
               pixels than the texture has texels: sample per pixel instead of
               walking the whole texture. */
            if (inv < 2.0)
            {
                for (int y = y0; y < y1; y++)
                {
                    int ty = (int)((y + 0.5 - top) * scale);
                    if (ty < 0) ty = 0; if (ty >= tex.H) ty = tex.H - 1;
                    uint* row = p + ((y * stride) >> 2);
                    for (int x = x0; x < x1; x++)
                    {
                        int tx = (int)((x + 0.5 - left) * scale);
                        if (tx < 0) tx = 0; if (tx >= tex.W) tx = tex.W - 1;
                        uint s = tex.Px[ty * tex.W + tx];
                        uint sa = s >> 24;
                        if (sa == 0) continue;
                        uint a = (sa * (uint)ai) >> 8;
                        if (a == 0) continue;
                        if (a > 255) a = 255;
                        uint rgb = s & 0x00FFFFFF;
                        uint na = 255 - a;
                        uint d = row[x];
                        uint lo = (((d & 0x00FF00FF) * na + 0x00800080) >> 8) & 0x00FF00FF;
                        uint hi = ((((d >> 8) & 0x00FF00FF) * na + 0x00800080) >> 8) & 0x00FF00FF;
                        uint sr = (((rgb & 0x00FF00FF) * a + 0x00800080) >> 8) & 0x00FF00FF;
                        uint sg = ((((rgb >> 8) & 0x00FF00FF) * a + 0x00800080) >> 8) & 0x00FF00FF;
                        row[x] = ((sr + lo) & 0x00FF00FF) | (((sg + hi) & 0x00FF00FF) << 8);
                    }
                }
                return;
            }

            int tw = tex.W, th = tex.H;
            uint[] px = tex.Px;
            /* Column spans depend only on tx: work them out once per glow. */
            int* xaTab = stackalloc int[tw];
            int* xbTab = stackalloc int[tw];
            for (int tx = 0; tx < tw; tx++)
            {
                int xa = (int)Math.Ceiling(left + (tx * inv) - 0.5);
                int xb = (int)Math.Ceiling(left + ((tx + 1) * inv) - 0.5);
                if (xa < x0) xa = x0;
                if (xb > x1) xb = x1;
                xaTab[tx] = xa;
                xbTab[tx] = xb;
            }
            for (int ty = 0; ty < th; ty++)
            {
                int ya = (int)Math.Ceiling(top + (ty * inv) - 0.5);
                int yb = (int)Math.Ceiling(top + ((ty + 1) * inv) - 0.5);
                if (ya < y0) ya = y0;
                if (yb > y1) yb = y1;
                if (yb <= ya) continue;
                int trow = ty * tw;
                for (int tx = 0; tx < tw; tx++)
                {
                    uint s = px[trow + tx];
                    uint sa = s >> 24;
                    if (sa == 0) continue;
                    uint a = (sa * (uint)ai) >> 8;
                    if (a == 0) continue;
                    if (a > 255) a = 255;
                    int xa = xaTab[tx], xb = xbTab[tx];
                    if (xb <= xa) continue;

                    uint rgb = s & 0x00FFFFFF;
                    uint na = 255 - a;
                    uint sr = (((rgb & 0x00FF00FF) * a + 0x00800080) >> 8) & 0x00FF00FF;
                    uint sg = (((rgb >> 8) & 0x00FF00FF) * a + 0x00800080) >> 8 & 0x00FF00FF;
                    for (int y = ya; y < yb; y++)
                    {
                        uint* row = p + ((y * stride) >> 2) + xa;
                        for (int x = xa; x < xb; x++, row++)
                        {
                            uint d = *row;
                            uint lo = (((d & 0x00FF00FF) * na + 0x00800080) >> 8) & 0x00FF00FF;
                            uint hi = ((((d >> 8) & 0x00FF00FF) * na + 0x00800080) >> 8) & 0x00FF00FF;
                            *row = ((sr + lo) & 0x00FF00FF) | (((sg + hi) & 0x00FF00FF) << 8);
                        }
                    }
                }
            }
        }

        /* Source-over copy of a rectangular region, used for the baked seal
           layer: its transparent pixels are skipped, its glyph pixels blend. */
        public void BlendFrom(Canvas src, int x, int y, int w, int h)
        {
            Lock();
            src.Lock();
            int x0 = Math.Max(0, x), y0 = Math.Max(0, y);
            int x1 = Math.Min(W, x + w), y1 = Math.Min(H, y + h);
            if (x1 <= x0 || y1 <= y0) return;
            for (int yy = y0; yy < y1; yy++)
            {
                uint* d = p + ((yy * stride) >> 2) + x0;
                uint* s = src.p + ((yy * src.stride) >> 2) + x0;
                for (int xx = x0; xx < x1; xx++)
                {
                    uint v = *s++;
                    uint a = v >> 24;
                    if (a == 0) { d++; continue; }
                    if (a == 255) { *d++ = v; continue; }
                    *d = Over(*d, v, a);
                    d++;
                }
            }
        }
    }

    /* One glyph rasterised once as a white coverage mask, with the box its ink
       actually occupies so blits touch a few hundred pixels, not the padding. */
    unsafe class Tile
    {
        public readonly int W, H;
        public readonly uint[] Px;
        public readonly int X0, Y0, X1, Y1;

        public Tile(int w, int h, uint[] px, int x0, int y0, int x1, int y1)
        {
            W = w; H = h; Px = px;
            X0 = x0; Y0 = y0; X1 = x1; Y1 = y1;
        }

        public bool Empty { get { return X1 <= X0 || Y1 <= Y0; } }

        /* Straight-colour texture with its own alpha (the glow). */
        public static Tile FromArgb(int w, int h, uint[] px)
        {
            return new Tile(w, h, px, 0, 0, w, h);
        }

        public static Tile FromBitmap(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            var px = new uint[w * h];
            int x0 = w, y0 = h, x1 = 0, y1 = 0;
            BitmapData d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                for (int y = 0; y < h; y++)
                {
                    uint* row = (uint*)((byte*)d.Scan0 + y * d.Stride);
                    int o = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        uint v = row[x];
                        px[o + x] = v;
                        if (v >> 24 == 0) continue;
                        if (x < x0) x0 = x;
                        if (x >= x1) x1 = x + 1;
                        if (y < y0) y0 = y;
                        if (y >= y1) y1 = y + 1;
                    }
                }
            }
            finally { bmp.UnlockBits(d); }
            return new Tile(w, h, px, x0, y0, x1, y1);
        }
    }
}
