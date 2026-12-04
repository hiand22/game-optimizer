using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Своё окно выбора цвета кнопок (вместо стандартной палитры Windows): квадрат «насыщенность — яркость»,
    // полоска оттенков, готовые цвета, код цвета и пример кнопки — всё в оформлении программы
    class ColorPickerDialog : Form
    {
        static readonly string[] Palette = {
            "#E01B24", "#FF6FA8", "#E95420", "#FF9F1C",
            "#F6D32D", "#A3D139", "#2EC27E", "#00B894",
            "#26C6DA", "#4CC2FF", "#3584E4", "#5B6CFF",
            "#9141AC", "#C061CB", "#B0B0B0", "#FFFFFF"
        };

        double hue, sat, val;   // 0–360, 0–1, 0–1
        readonly SvBox sv;
        readonly HueBar bar;
        readonly Control preview;
        readonly TextBox hex;
        bool fillingHex;

        public Color Result { get { return FromHsv(hue, sat, val); } }

        public ColorPickerDialog(Color start)
        {
            Text = Lang.T("Свой цвет кнопок");
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false; ShowIcon = false;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            ClientSize = new Size(Ui.Px(560), Ui.Px(436));
            Load += delegate { Native.DarkTitle(Handle); Native.PlainCaption(Handle); };
            ToHsv(start.IsEmpty ? Theme.Accent : start, out hue, out sat, out val);

            int pad = Ui.Px(22), top = Ui.Px(64), size = Ui.Px(240);
            Controls.Add(new Label { Text = Lang.T("Свой цвет кнопок"), Font = new Font(Theme.FontSemi, 13f), ForeColor = Theme.Text, AutoSize = true, Location = new Point(pad, Ui.Px(16)), BackColor = Theme.Bg });

            sv = new SvBox(this) { Bounds = new Rectangle(pad, top, size, size) };
            bar = new HueBar(this) { Bounds = new Rectangle(pad + size + Ui.Px(14), top, Ui.Px(22), size) };
            Controls.Add(sv);
            Controls.Add(bar);

            int rx = pad + size + Ui.Px(58), rw = ClientSize.Width - rx - pad;
            Controls.Add(new Label { Text = Lang.T("Готовые цвета"), Font = Theme.Small, ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(rx, top - Ui.Px(2)), BackColor = Theme.Bg });
            int cell = Ui.Px(30), gap = (rw - cell * 4) / 3;
            for (int i = 0; i < Palette.Length; i++)
            {
                var c = ColorTranslator.FromHtml(Palette[i]);
                var sw = new Swatch(c) { Bounds = new Rectangle(rx + (i % 4) * (cell + gap), top + Ui.Px(22) + (i / 4) * (cell + Ui.Px(8)), cell, cell) };
                sw.Click += delegate { SetColor(c); };
                Controls.Add(sw);
            }

            int py = top + Ui.Px(22) + 4 * (cell + Ui.Px(8)) + Ui.Px(8);
            Controls.Add(new Label { Text = Lang.T("Код цвета"), Font = Theme.Small, ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(rx, py), BackColor = Theme.Bg });
            hex = new TextBox { Bounds = new Rectangle(rx, py + Ui.Px(20), rw, Ui.Px(28)), BackColor = Theme.Control, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.Body, MaxLength = 7 };
            hex.TextChanged += delegate
            {
                if (fillingHex) return;
                Color c;
                if (Theme.TryParseColor(hex.Text.Trim().StartsWith("#") ? hex.Text.Trim() : "#" + hex.Text.Trim(), out c) && hex.Text.Trim().TrimStart('#').Length == 6)
                    SetColor(c, false);
            };
            Controls.Add(hex);
            preview = new Preview(this) { Bounds = new Rectangle(rx, py + Ui.Px(60), rw, Ui.Px(40)) };
            Controls.Add(preview);

            var ok = new RoundButton { Accent = true, Text = "Готово", Height = Ui.Px(34) };
            ok.FitWidth(110);
            ok.Location = new Point(ClientSize.Width - pad - ok.Width, ClientSize.Height - Ui.Px(52));
            ok.Click += delegate { DialogResult = DialogResult.OK; };
            var cancel = new RoundButton { Accent = false, Text = "Отмена", Height = Ui.Px(34) };
            cancel.FitWidth(110);
            cancel.Location = new Point(ok.Left - Ui.Px(8) - cancel.Width, ok.Top);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(ok);
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
            Controls.Add(new Label { Text = Lang.T("Тяни кружок по квадрату и полоску оттенков — или выбери готовый цвет."), Font = Theme.Small, ForeColor = Theme.TextDim,
                                     AutoSize = false, Bounds = new Rectangle(pad, top + size + Ui.Px(12), size + Ui.Px(40), Ui.Px(40)), BackColor = Theme.Bg });
            Changed(true);
        }

        void SetColor(Color c, bool updateHex = true)
        {
            ToHsv(c, out hue, out sat, out val);
            Changed(updateHex);
        }

        internal void SetHue(double h) { hue = Math.Max(0, Math.Min(360, h)); sv.HueChanged(); Changed(true); }
        internal void SetSv(double s, double v) { sat = Math.Max(0, Math.Min(1, s)); val = Math.Max(0, Math.Min(1, v)); Changed(true); }
        internal double Hue { get { return hue; } }
        internal double Sat { get { return sat; } }
        internal double Val { get { return val; } }

        void Changed(bool updateHex)
        {
            if (updateHex)
            {
                fillingHex = true;
                hex.Text = ColorTranslator.ToHtml(Result);
                fillingHex = false;
            }
            sv.Invalidate(); bar.Invalidate(); preview.Invalidate();
        }

        public static bool Pick(IWin32Window owner, Color start, out Color chosen)
        {
            using (var d = new ColorPickerDialog(start))
            {
                bool ok = d.ShowDialog(owner) == DialogResult.OK;
                chosen = ok ? d.Result : start;
                return ok;
            }
        }

        // ---------- цвет: HSV ↔ RGB
        public static Color FromHsv(double h, double s, double v)
        {
            h = ((h % 360) + 360) % 360;
            double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c, r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromArgb((int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
        }

        public static void ToHsv(Color c, out double h, out double s, out double v)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            v = max;
            s = max <= 0 ? 0 : d / max;
            if (d <= 0) h = 0;
            else if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
        }

        // ---------- квадрат: вправо — насыщеннее, вверх — ярче
        class SvBox : Control
        {
            readonly ColorPickerDialog owner;
            Bitmap bmp;
            double bmpHue = -1;

            public SvBox(ColorPickerDialog o)
            {
                owner = o;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Cross;
            }

            public void HueChanged() { Invalidate(); }

            void Build()
            {
                if (bmp != null && bmpHue == owner.Hue && bmp.Width == Width && bmp.Height == Height) return;
                if (bmp != null) bmp.Dispose();
                int w = Math.Max(1, Width), h = Math.Max(1, Height);
                bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                var px = new int[w * h];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        px[y * w + x] = FromHsv(owner.Hue, x / (double)(w - 1), 1 - y / (double)(h - 1)).ToArgb();
                for (int y = 0; y < h; y++) Marshal.Copy(px, y * w, data.Scan0 + y * data.Stride, w);
                bmp.UnlockBits(data);
                bmpHue = owner.Hue;
            }

            void Pick(Point p) { owner.SetSv(p.X / (double)Math.Max(1, Width - 1), 1 - p.Y / (double)Math.Max(1, Height - 1)); }
            protected override void OnMouseDown(MouseEventArgs e) { Capture = true; Pick(e.Location); base.OnMouseDown(e); }
            protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Pick(e.Location); base.OnMouseMove(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Build();
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);
                using (var path = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), Ui.Px(6)))
                {
                    g.SetClip(path);
                    g.DrawImageUnscaled(bmp, 0, 0);
                    g.ResetClip();
                    using (var pen = new Pen(Color.FromArgb(60, 255, 255, 255))) g.DrawPath(pen, path);
                }
                float cx = (float)(owner.Sat * (Width - 1)), cy = (float)((1 - owner.Val) * (Height - 1)), r = Ui.Px(8);
                using (var p1 = new Pen(Color.Black, Ui.Px(3))) g.DrawEllipse(p1, cx - r, cy - r, r * 2, r * 2);
                using (var p2 = new Pen(Color.White, Ui.Px(2))) g.DrawEllipse(p2, cx - r, cy - r, r * 2, r * 2);
            }

            protected override void Dispose(bool disposing) { if (disposing && bmp != null) bmp.Dispose(); base.Dispose(disposing); }
        }

        // ---------- полоска оттенков сверху вниз
        class HueBar : Control
        {
            readonly ColorPickerDialog owner;
            public HueBar(ColorPickerDialog o)
            {
                owner = o;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Hand;
            }
            void Pick(int y) { owner.SetHue(Math.Max(0, Math.Min(1, y / (double)Math.Max(1, Height - 1))) * 360); }
            protected override void OnMouseDown(MouseEventArgs e) { Capture = true; Pick(e.Y); base.OnMouseDown(e); }
            protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Pick(e.Y); base.OnMouseMove(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);
                var rect = new RectangleF(Ui.Px(4), 0, Width - Ui.Px(8), Height - 1);
                using (var path = Theme.Round(rect, Ui.Px(5)))
                using (var br = new LinearGradientBrush(new PointF(0, 0), new PointF(0, Height), Color.Red, Color.Red))
                {
                    var blend = new ColorBlend(7);
                    for (int i = 0; i < 7; i++) { blend.Colors[i] = FromHsv(i * 60, 1, 1); blend.Positions[i] = i / 6f; }
                    br.InterpolationColors = blend;
                    g.FillPath(br, path);
                }
                float y = (float)(owner.Hue / 360 * (Height - 1));
                var m = new RectangleF(1, y - Ui.Px(4), Width - 2, Ui.Px(8));
                using (var path = Theme.Round(m, Ui.Px(3)))
                {
                    using (var p1 = new Pen(Color.Black, Ui.Px(3))) g.DrawPath(p1, path);
                    using (var p2 = new Pen(Color.White, Ui.Px(2))) g.DrawPath(p2, path);
                }
            }
        }

        // ---------- готовый цвет (кружок)
        class Swatch : Control
        {
            readonly Color color;
            bool hover;
            public Swatch(Color c)
            {
                color = c;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Hand;
            }
            protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);
                float k = hover ? Ui.Px(1) : Ui.Px(3);
                using (var b = new SolidBrush(color)) g.FillEllipse(b, k, k, Width - 1 - k * 2, Height - 1 - k * 2);
                using (var pen = new Pen(Color.FromArgb(60, 255, 255, 255))) g.DrawEllipse(pen, k, k, Width - 1 - k * 2, Height - 1 - k * 2);
            }
        }

        // ---------- пример: так будет выглядеть кнопка
        class Preview : Control
        {
            readonly ColorPickerDialog owner;
            public Preview(ColorPickerDialog o)
            {
                owner = o;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);
                Color c = owner.Result;
                var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                using (var p = Theme.Round(r, Ui.Px(4))) using (var b = new SolidBrush(c)) g.FillPath(b, p);
                TextRenderer.DrawText(g, Lang.T("Так будет выглядеть кнопка"), Theme.Body, ClientRectangle, Theme.AccentTextFor(c), c,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            }
        }
    }
}
