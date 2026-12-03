# Рисует значок программы (чип с молнией) и сохраняет его в game-optimizer.ico — все размеры от 16 до 256 точек.
# Запускать только если нужно поменять значок: готовый game-optimizer.ico уже лежит рядом и попадает в программу при сборке.
param([string]$Out = (Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'game-optimizer.ico'), [string]$PreviewDir)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class GoIcon
{
    static GraphicsPath Round(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath(); float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }
    static Brush Grad() { return new LinearGradientBrush(new PointF(0, 0), new PointF(256, 256), Color.FromArgb(0x1F, 0xC8, 0xA8), Color.FromArgb(0x2F, 0x6F, 0xED)); }

    // Рисуем в координатах 256×256; для маленьких размеров — меньше ножек и они толще, иначе всё сливается
    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.ScaleTransform(size / 256f, size / 256f);
            bool small = size < 32;
            float m = small ? 4 : 8;
            using (var p = Round(m, m, 256 - 2 * m, 256 - 2 * m, small ? 48 : 54)) using (var b = Grad()) g.FillPath(b, p);
            float[] pins = small ? new[] { 104f, 152f } : new[] { 96f, 128f, 160f };
            float pw = small ? 20 : 12, inner = small ? 64 : 70, outer = small ? 30 : 40;
            using (var pen = new Pen(Color.White, pw) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                foreach (float k in pins)
                {
                    g.DrawLine(pen, k, outer, k, inner); g.DrawLine(pen, k, 256 - inner, k, 256 - outer);
                    g.DrawLine(pen, outer, k, inner, k); g.DrawLine(pen, 256 - inner, k, 256 - outer, k);
                }
            float c0 = small ? 56 : 62, cs = 256 - 2 * c0;
            using (var p = Round(c0, c0, cs, cs, small ? 30 : 26)) g.FillPath(Brushes.White, p);
            var bolt = new[] { new PointF(140, 76), new PointF(96, 136), new PointF(124, 136), new PointF(112, 182), new PointF(160, 116), new PointF(132, 116), new PointF(146, 76) };
            if (small)   // молния крупнее, чтобы была видна на 16 точках
            {
                var mtx = new Matrix(); mtx.Translate(128, 129); mtx.Scale(1.18f, 1.18f); mtx.Translate(-128, -129);
                mtx.TransformPoints(bolt);
            }
            using (var b = Grad()) g.FillPolygon(b, bolt);
        }
        return bmp;
    }

    // .ico: 256 — в PNG, остальные — обычные 32-битные картинки (их понимают все версии Windows)
    public static void Save(string path, int[] sizes)
    {
        var images = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
            using (var bmp = Draw(sizes[i])) images[i] = sizes[i] >= 256 ? Png(bmp) : Dib(bmp);
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0); w.Write((ushort)1); w.Write((ushort)32);
                w.Write(images[i].Length); w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var img in images) w.Write(img);
            File.WriteAllBytes(path, ms.ToArray());
        }
    }

    static byte[] Png(Bitmap b) { using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); return ms.ToArray(); } }

    static byte[] Dib(Bitmap b)
    {
        int w = b.Width, h = b.Height, maskRow = ((w + 31) / 32) * 4;
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms))
        {
            bw.Write(40); bw.Write(w); bw.Write(h * 2); bw.Write((ushort)1); bw.Write((ushort)32);
            bw.Write(0); bw.Write(w * h * 4 + maskRow * h); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
            for (int y = h - 1; y >= 0; y--)
                for (int x = 0; x < w; x++) { var c = b.GetPixel(x, y); bw.Write(c.B); bw.Write(c.G); bw.Write(c.R); bw.Write(c.A); }
            for (int y = h - 1; y >= 0; y--)
            {
                var row = new byte[maskRow];
                for (int x = 0; x < w; x++) if (b.GetPixel(x, y).A == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
                bw.Write(row);
            }
            return ms.ToArray();
        }
    }
}
'@
[GoIcon]::Save($Out, [int[]]@(16, 20, 24, 32, 40, 48, 64, 256))
"Значок сохранён: $Out"
# Тот же значок для Linux-версии (меню приложений, окно программы)
$png = Join-Path (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)) 'linux\game-optimizer.png'
$b = [GoIcon]::Draw(256); $b.Save($png, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
"Значок для Linux: $png"
if ($PreviewDir) {
    foreach ($s in 16, 24, 32, 48, 256) { $b = [GoIcon]::Draw($s); $b.Save((Join-Path $PreviewDir "go-$s.png"), [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose() }
}
