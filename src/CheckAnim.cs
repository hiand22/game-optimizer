using System;
using System.Drawing;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Полоска «идёт проверка»: светлый блок едет по дорожке слева направо. Двигает её таймер проверки (Step),
    // поэтому без проверки она ничего не рисует и процессор не занимает.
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
            pos += 0.025f;
            if (pos > 1f) pos = -0.3f;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            using (var b = new SolidBrush(Theme.ControlHover)) g.FillRectangle(b, 0, 0, Width, Height);
            float x0 = Math.Max(0, pos) * Width;
            float x1 = Math.Min(1, pos + 0.3f) * Width;
            if (x1 > x0)
                using (var b = new SolidBrush(Theme.AccentInk)) g.FillRectangle(b, x0, 0, x1 - x0, Height);
        }
    }
}
