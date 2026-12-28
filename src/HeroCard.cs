using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Карточка-заставка: слева подпись, крупное название и плашки с самым нужным, справа — сама вещь в 3D на фоне сияния.
    // Так выглядят видеокарта в окне «Датчики» и ноутбук в своём разделе
    class HeroCard : Control, IMeasured
    {
        public readonly Model3DView Model;
        readonly Glow glow = new Glow();
        readonly Font big = new Font(Theme.FontTitle, 17f);
        string caption = "", title = "";
        string[] tags = new string[0];

        public HeroCard(Model3DView model)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            Model = model;
            Model.Visible = ThreeD.On;
            Model.Under = g => { var was = g.Save(); g.TranslateTransform(-Model.Left, -Model.Top); PaintBack(g); g.Restore(was); };
            Controls.Add(Model);
        }

        protected override void Dispose(bool disposing) { if (disposing) { glow.Dispose(); big.Dispose(); } base.Dispose(disposing); }

        // Тексты — уже на языке программы; пустые плашки пропускаются
        public void Say(string caption, string title, params string[] tags)
        {
            var now = tags.Where(t => !string.IsNullOrEmpty(t)).ToArray();
            if (caption == this.caption && title == this.title && now.SequenceEqual(this.tags)) return;
            this.caption = caption;
            this.title = title;
            this.tags = now;
            AccessibleName = string.Join(", ", new[] { caption, title }.Concat(now));
            if (Parent != null) Parent.PerformLayout();
            Invalidate();
        }

        int Pad { get { return Ui.Px(24); } }
        int TagH { get { return Ui.Px(26); } }
        int ModelW(int width) { return ThreeD.On ? Math.Min(Ui.Px(300), width * 2 / 5) : 0; }
        int TextW(int width) { return Math.Max(Ui.Px(120), width - ModelW(width) - Pad - Ui.Px(8)); }

        // Где какая плашка: не влезла в строку — на следующую
        List<Rectangle> Tags(int width, int y)
        {
            var list = new List<Rectangle>();
            int x = Pad, right = Pad + TextW(width), gap = Ui.Px(8);
            foreach (var t in tags)
            {
                int w = Math.Min(SensorLook.Width(t, Theme.Small) + Ui.Px(22), right - Pad);
                if (x > Pad && x + w > right) { x = Pad; y += TagH + Ui.Px(6); }
                list.Add(new Rectangle(x, y, w, TagH));
                x += w + gap;
            }
            return list;
        }

        int TitleH(int width) { return TextWrap.Measure(TextWrap.Wrap(title, big, TextW(width)), big).Height; }
        int TextH(int width)
        {
            int top = Theme.Body.Height + Ui.Px(4) + TitleH(width), tagTop = top + Ui.Px(12);
            return tags.Length == 0 ? top : Tags(width, tagTop).Last().Bottom;
        }

        public int HeightFor(int width) { return Math.Max(ThreeD.On ? Ui.Px(156) : 0, TextH(width) + Ui.Px(44)); }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int w = ModelW(Width);
            Model.SetBounds(Math.Max(0, Width - w - Ui.Px(8)), Ui.Px(4), Math.Max(1, w), Math.Max(1, Height - Ui.Px(8)));
        }

        void PaintBack(Graphics g) { glow.Fill(g, ClientRectangle, 2, 0.75f); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            PaintBack(g);
            int w = TextW(Width), y = Math.Max(Ui.Px(12), (Height - TextH(Width)) / 2);
            TextRenderer.DrawText(g, caption, Theme.Body, new Rectangle(Pad, y, w, Theme.Body.Height + 2), Color.FromArgb(205, 214, 228), SensorLook.Line);
            y += Theme.Body.Height + Ui.Px(4);
            int h = TitleH(Width);
            TextRenderer.DrawText(g, TextWrap.Wrap(title, big, w), big, new Rectangle(Pad, y, w + Ui.Px(4), h), Color.White, TextWrap.Flags);
            var at = Tags(Width, y + h + Ui.Px(12));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 0; i < at.Count; i++)
            {
                using (var path = Theme.Round(new RectangleF(at[i].X + 0.5f, at[i].Y + 0.5f, at[i].Width - 1, at[i].Height - 1), at[i].Height / 2f))
                using (var b = new SolidBrush(Color.FromArgb(38, 255, 255, 255))) g.FillPath(b, path);
                TextRenderer.DrawText(g, tags[i], Theme.Small, at[i], Color.White, SensorLook.Line | TextFormatFlags.HorizontalCenter);
            }
        }

        // ---------- для проверки
        internal List<Rectangle> TagsForTest { get { return Tags(Width, 0); } }
    }
}
