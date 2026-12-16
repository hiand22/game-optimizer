using System;
using System.Drawing;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Полоска «идёт проверка»: светлый блок ездит по дорожке туда-сюда. Двигает её таймер окна (Step).
    class ProgressSweep : Control
    {
        float pos = -0.3f;

        public ProgressSweep()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(Ui.Px(150), Ui.Px(6));
            BackColor = Theme.Card;
        }

        // Шаг анимации: блок уезжает вправо и появляется слева снова
        public void Step()
        {
            pos += 0.035f;
            if (pos > 1f) pos = -0.3f;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            var track = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var b = new SolidBrush(Theme.Control)) g.FillRectangle(b, track);
            float x0 = Math.Max(0, pos) * Width;
            float x1 = Math.Min(1, pos + 0.3f) * Width;
            if (x1 > x0)
                using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, x0, 0, x1 - x0, Height - 1);
        }
    }
}
