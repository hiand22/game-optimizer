using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace VrOptimizer
{
    // Рисование моделей с проверкой глубины (z-buffer): каждый пиксель показывает ближайшую к зрителю грань.
    // Поэтому грани не перепутываются при повороте, как бывало при сортировке по средней глубине.
    static class Raster3D
    {
        // Треугольник на экране. Z — глубина (больше — ближе к зрителю)
        public struct Tri
        {
            public float X0, Y0, Z0, X1, Y1, Z1, X2, Y2, Z2;
            public float U0, V0, U1, V1, U2, V2;   // координаты картинки в вершинах (0..1)
            public int Argb;                        // цвет без картинки (уже с затенением)
            public int[] Tex;                       // пиксели картинки (ARGB) или null
            public int TexW, TexH;
            public float Shade;                     // затенение картинки (0..1)
        }

        static readonly Dictionary<Bitmap, int[]> pixels = new Dictionary<Bitmap, int[]>();

        // Пиксели картинки: читаются один раз и хранятся, пока жива картинка
        public static int[] PixelsOf(Bitmap tex)
        {
            int[] px;
            if (pixels.TryGetValue(tex, out px)) return px;
            using (var conv = new Bitmap(tex.Width, tex.Height, PixelFormat.Format32bppArgb))
            {
                using (var gg = Graphics.FromImage(conv)) gg.DrawImage(tex, 0, 0, tex.Width, tex.Height);
                var data = conv.LockBits(new Rectangle(0, 0, conv.Width, conv.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                px = new int[conv.Width * conv.Height];
                Marshal.Copy(data.Scan0, px, 0, px.Length);
                conv.UnlockBits(data);
            }
            pixels[tex] = px;
            return px;
        }

        public static Bitmap Render(List<Tri> tris, int w, int h, int background)
        {
            var col = new int[w * h];
            var depth = new float[w * h];
            for (int i = 0; i < col.Length; i++)
            {
                col[i] = background;
                depth[i] = float.NegativeInfinity;
            }
            foreach (var t in tris) Draw(t, w, h, col, depth);

            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(col, 0, data.Scan0, col.Length);
            bmp.UnlockBits(data);
            return bmp;
        }

        static void Draw(Tri t, int w, int h, int[] col, float[] depth)
        {
            float area = (t.X1 - t.X0) * (t.Y2 - t.Y0) - (t.X2 - t.X0) * (t.Y1 - t.Y0);
            if (Math.Abs(area) < 1e-6f) return;
            int minX = Math.Max(0, (int)Math.Floor(Math.Min(t.X0, Math.Min(t.X1, t.X2))));
            int maxX = Math.Min(w - 1, (int)Math.Ceiling(Math.Max(t.X0, Math.Max(t.X1, t.X2))));
            int minY = Math.Max(0, (int)Math.Floor(Math.Min(t.Y0, Math.Min(t.Y1, t.Y2))));
            int maxY = Math.Min(h - 1, (int)Math.Ceiling(Math.Max(t.Y0, Math.Max(t.Y1, t.Y2))));
            const float eps = -1e-4f;
            for (int py = minY; py <= maxY; py++)
            {
                for (int px = minX; px <= maxX; px++)
                {
                    float x = px + 0.5f, y = py + 0.5f;
                    float l1 = ((x - t.X0) * (t.Y2 - t.Y0) - (t.X2 - t.X0) * (y - t.Y0)) / area;
                    float l2 = ((t.X1 - t.X0) * (y - t.Y0) - (x - t.X0) * (t.Y1 - t.Y0)) / area;
                    float l0 = 1 - l1 - l2;
                    if (l0 < eps || l1 < eps || l2 < eps) continue;
                    float z = l0 * t.Z0 + l1 * t.Z1 + l2 * t.Z2;
                    int idx = py * w + px;
                    if (z <= depth[idx]) continue;   // уже видно что-то ближе
                    depth[idx] = z;
                    if (t.Tex == null)
                    {
                        col[idx] = t.Argb;
                        continue;
                    }
                    float u = l0 * t.U0 + l1 * t.U1 + l2 * t.U2;
                    float v = l0 * t.V0 + l1 * t.V1 + l2 * t.V2;
                    int tx = Math.Max(0, Math.Min(t.TexW - 1, (int)(u * (t.TexW - 1))));
                    int ty = Math.Max(0, Math.Min(t.TexH - 1, (int)((1 - v) * (t.TexH - 1))));
                    col[idx] = Dim(t.Tex[ty * t.TexW + tx], t.Shade);
                }
            }
        }

        // Затемнить цвет: s = 1 — без изменений
        static int Dim(int argb, float s)
        {
            int r = (int)(((argb >> 16) & 255) * s);
            int g = (int)(((argb >> 8) & 255) * s);
            int b = (int)((argb & 255) * s);
            return unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
        }
    }
}
