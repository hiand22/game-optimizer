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
        // Треугольник на экране. Z — единица, делённая на расстояние до зрителя (больше — ближе): так глубина и картинка
        // не искажаются перспективой. Цвет задан в вершинах и плавно меняется между ними
        public struct Tri
        {
            public float X0, Y0, Z0, X1, Y1, Z1, X2, Y2, Z2;
            public float R0, G0, B0, R1, G1, B1, R2, G2, B2;   // цвет 0..255. С картинкой: R — на что её умножить, G — сколько белого добавить
            public float U0, V0, U1, V1, U2, V2;               // координаты картинки в вершинах (0..1)
            public int[] Tex;                                  // пиксели картинки (ARGB) или null
            public int TexW, TexH;
            public int Alpha;                                  // 255 — непрозрачный, меньше — стекло: сквозь него видно то, что дальше
            public int Face;                                   // номер грани (с единицы): по нему стекло не красит общий край двух своих треугольников дважды
            public float Far;                                  // глубина всей грани: по ней стекло рисуется от дальнего к ближнему
        }

        static readonly Dictionary<Bitmap, int[]> pixels = new Dictionary<Bitmap, int[]>();

        // Пиксели картинки: читаются один раз и хранятся, пока жива картинка
        public static int[] PixelsOf(Bitmap tex)
        {
            int[] px;
            lock (pixels)
            {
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
            }
            return px;
        }

        // Холст вдвое больше картинки по каждой стороне: из четырёх точек получается одна, и края моделей гладкие.
        // Очень большую картинку (масштаб экрана 200 %) рисуем точка в точку: точки там и так мелкие
        public sealed class Canvas
        {
            const int Large = 600000;
            public readonly int Width, Height, Over;
            readonly int w, h;
            readonly int[] col;       // цвет, уже умноженный на непрозрачность; 0 — пусто
            readonly float[] depth;
            int[] seen;               // какая стеклянная грань легла в точку последней; нет стекла — нет и массива

            public Canvas(int width, int height)
            {
                Width = width;
                Height = height;
                Over = (long)width * height > Large ? 1 : 2;
                w = width * Over;
                h = height * Over;
                col = new int[w * h];
                depth = new float[w * h];
            }

            public void Clear()
            {
                Array.Clear(col, 0, col.Length);
                Array.Clear(depth, 0, depth.Length);   // 0 — бесконечно далеко
                if (seen != null) Array.Clear(seen, 0, seen.Length);
            }

            // Где в строке доля l + k·i не меньше eps
            static void Narrow(float l, float k, float eps, ref int from, ref int to)
            {
                if (k > 1e-9f) { double i = Math.Ceiling((eps - l) / k); if (i > from) from = i > to ? to + 1 : (int)i; }
                else if (k < -1e-9f) { double i = Math.Floor((eps - l) / k); if (i < to) to = i < from ? from - 1 : (int)i; }
                else if (l < eps) to = from - 1;
            }

            static int Byte(float v) { return v <= 0 ? 0 : v >= 255 ? 255 : (int)v; }

            public void Draw(ref Tri s)
            {
                float x0 = s.X0 * Over, y0 = s.Y0 * Over, ax = s.X1 * Over - x0, ay = s.Y1 * Over - y0, bx = s.X2 * Over - x0, by = s.Y2 * Over - y0;
                float area = ax * by - bx * ay;
                if (!(area > 1e-6f || area < -1e-6f)) return;   // так отсеиваются и «не числа» из испорченной модели
                float lowX = Math.Min(0, Math.Min(ax, bx)) + x0, highX = Math.Max(0, Math.Max(ax, bx)) + x0, lowY = Math.Min(0, Math.Min(ay, by)) + y0, highY = Math.Max(0, Math.Max(ay, by)) + y0;
                if (highX < 0 || highY < 0 || lowX >= w || lowY >= h) return;
                int minX = lowX <= 0 ? 0 : (int)lowX, maxX = highX >= w - 1 ? w - 1 : (int)Math.Ceiling(highX);
                int minY = lowY <= 0 ? 0 : (int)lowY, maxY = highY >= h - 1 ? h - 1 : (int)Math.Ceiling(highY);
                // l1 и l2 — доли второй и третьей вершины в точке; вдоль строки меняются на один и тот же шаг
                float inv = 1 / area, l1x = by * inv, l1y = -bx * inv, l2x = -ay * inv, l2y = ax * inv;
                float z1 = s.Z1 - s.Z0, z2 = s.Z2 - s.Z0, zx = l1x * z1 + l2x * z2;
                bool tex = s.Tex != null, one = !tex && s.R0 == s.R1 && s.R1 == s.R2 && s.G0 == s.G1 && s.G1 == s.G2 && s.B0 == s.B1 && s.B1 == s.B2;
                bool solid = s.Alpha >= 255;
                float eps = solid ? -1e-4f : 0;                // крошечный запас, чтобы между соседними гранями не было щелей; стеклу он дал бы полоску
                if (!solid && seen == null) seen = new int[w * h];
                int argb = unchecked((int)0xFF000000) | Byte(s.R0) << 16 | Byte(s.G0) << 8 | Byte(s.B0);
                for (int py = minY; py <= maxY; py++)
                {
                    float dy = py + 0.5f - y0, dx = minX + 0.5f - x0;
                    float l1 = dx * l1x + dy * l1y, l2 = dx * l2x + dy * l2y;
                    int from = 0, to = maxX - minX;
                    Narrow(l1, l1x, eps, ref from, ref to);
                    Narrow(l2, l2x, eps, ref from, ref to);
                    Narrow(1 - l1 - l2, -l1x - l2x, eps, ref from, ref to);
                    if (from > to) continue;
                    l1 += from * l1x;
                    l2 += from * l2x;
                    float z = s.Z0 + l1 * z1 + l2 * z2;
                    int idx = py * w + minX + from;
                    for (int i = from; i <= to; i++, idx++, l1 += l1x, l2 += l2x, z += zx)
                    {
                        if (z <= depth[idx]) continue;   // уже видно что-то ближе
                        if (solid) depth[idx] = z;
                        else if (seen[idx] == s.Face) continue;
                        else seen[idx] = s.Face;
                        int c = argb;
                        if (tex)
                        {
                            float l0 = 1 - l1 - l2, m = l0 * s.R0 + l1 * s.R1 + l2 * s.R2, add = l0 * s.G0 + l1 * s.G1 + l2 * s.G2;
                            float u = (l0 * s.U0 * s.Z0 + l1 * s.U1 * s.Z1 + l2 * s.U2 * s.Z2) / z, v = (l0 * s.V0 * s.Z0 + l1 * s.V1 * s.Z1 + l2 * s.V2 * s.Z2) / z;
                            int tx = Math.Max(0, Math.Min(s.TexW - 1, (int)(u * s.TexW))), ty = Math.Max(0, Math.Min(s.TexH - 1, (int)((1 - v) * s.TexH)));
                            int p = s.Tex[ty * s.TexW + tx];
                            c = unchecked((int)0xFF000000) | Byte(((p >> 16) & 255) * m + add) << 16 | Byte(((p >> 8) & 255) * m + add) << 8 | Byte((p & 255) * m + add);
                        }
                        else if (!one)
                        {
                            float l0 = 1 - l1 - l2;
                            c = unchecked((int)0xFF000000) | Byte(l0 * s.R0 + l1 * s.R1 + l2 * s.R2) << 16 | Byte(l0 * s.G0 + l1 * s.G1 + l2 * s.G2) << 8 | Byte(l0 * s.B0 + l1 * s.B1 + l2 * s.B2);
                        }
                        col[idx] = solid ? c : Over1(c, s.Alpha, col[idx]);
                    }
                }
            }

            // Стекло цвета c с непрозрачностью a поверх того, что уже нарисовано
            static int Over1(int c, int a, int under)
            {
                int k = 255 - a;
                int r = (((c >> 16) & 255) * a + ((under >> 16) & 255) * k) / 255, g = (((c >> 8) & 255) * a + ((under >> 8) & 255) * k) / 255, b = ((c & 255) * a + (under & 255) * k) / 255;
                int all = (255 * a + ((under >> 24) & 255) * k) / 255;
                return all << 24 | r << 16 | g << 8 | b;
            }

            // Готовая картинка; пустые места прозрачны
            public Bitmap ToBitmap()
            {
                int[] small = col;
                if (Over == 2)
                {
                    small = new int[Width * Height];
                    for (int y = 0; y < Height; y++)
                    {
                        int a = y * 2 * w, b = a + w, o = y * Width;
                        for (int x = 0; x < Width; x++, a += 2, b += 2)
                        {
                            int p = col[a], q = col[a + 1], r = col[b], s = col[b + 1];
                            if (p == q && q == r && r == s) { small[o + x] = p; continue; }
                            const int mask = 0x00FF00FF;
                            int rb = ((p & mask) + (q & mask) + (r & mask) + (s & mask) + 0x00020002) >> 2 & mask;
                            int ag = (((p >> 8) & mask) + ((q >> 8) & mask) + ((r >> 8) & mask) + ((s >> 8) & mask) + 0x00020002) >> 2 & mask;
                            small[o + x] = ag << 8 | rb;
                        }
                    }
                }
                var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
                var data = bmp.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                Marshal.Copy(small, 0, data.Scan0, small.Length);
                bmp.UnlockBits(data);
                return bmp;
            }
        }
    }
}
