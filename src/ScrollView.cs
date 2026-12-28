using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Плавная прокрутка колесом, клавишами и мышью, справа тонкая полоса, как в Windows 11. Что внутри и какой оно высоты, решает наследник
    abstract class ScrollView : Control
    {
        readonly Tween pos = new Tween(0), wide = new Tween(0);
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer { Interval = 15 };
        int target, grab = -1;                           // куда едем, за какое место держат полосу
        bool widened;

        protected ScrollView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Theme.Bg;
            anim.Tick += delegate { Invalidate(); if (Moving) return; anim.Stop(); Clamp(); };
        }

        protected override void Dispose(bool disposing) { if (disposing) anim.Dispose(); base.Dispose(disposing); }

        protected abstract int Full { get; }             // высота всего, что внутри
        protected virtual int FullSoon { get { return Full; } }   // какой она станет, когда движение закончится
        protected virtual bool Moving { get { return pos.Running || wide.Running; } }
        protected int Most { get { return Math.Max(0, Full - Height); } }
        protected float Offset { get { return Math.Min(pos.Value, Most); } }

        // Что-то задвигалось: рисовать, пока движение не закончится
        protected void Animate() { if (Motion.On) anim.Start(); else Invalidate(); }

        // Содержимое стало короче: не остаться ниже его конца
        protected void Clamp()
        {
            if (target <= Last) return;
            target = Last;
            pos.To(target, 0);
        }
        int Last { get { return Math.Max(0, FullSoon - Height); } }

        public void Rewind() { target = 0; pos.To(0, 0); }

        protected void Scroll(int to, int ms)
        {
            target = Math.Max(0, Math.Min(Last, to));
            pos.To(target, ms);
            anim.Start();
        }

        public void Wheel(int delta) { Scroll(target - delta * Theme.Body.Height * 3 / 120, 220); }

        // Прокрутить так, чтобы полоса от top до bottom была видна
        protected void Reveal(int top, int bottom)
        {
            if (top < target) Scroll(top, 240);
            else if (bottom > target + Height) Scroll(Math.Min(top, bottom - Height), 240);
        }

        // ---------- клавиши и мышь
        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            int line = Theme.Body.Height * 2, page = Height - line;
            switch (e.KeyCode)
            {
                case Keys.Up: Scroll(target - line, 160); break;
                case Keys.Down: Scroll(target + line, 160); break;
                case Keys.PageUp: Scroll(target - page, 260); break;
                case Keys.PageDown: case Keys.Space: Scroll(target + page, 260); break;
                case Keys.Home: Scroll(0, 320); break;
                case Keys.End: Scroll(Last, 320); break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (Most <= 0) { base.OnMouseWheel(e); return; }   // помещается целиком — колесо достаётся странице
            Wheel(e.Delta);
            var h = e as HandledMouseEventArgs;
            if (h != null) h.Handled = true;
        }

        // Ползунок: где он сейчас и какой высоты
        Rectangle Thumb
        {
            get
            {
                int track = Height - Ui.Px(12), h = Math.Max(Ui.Px(28), track * Height / Math.Max(1, Full));
                return new Rectangle(Width - Ui.Px(14), Ui.Px(6) + (int)((track - h) * Offset / Math.Max(1, Most)), Ui.Px(14), h);
            }
        }

        // Мышь у полосы: это прокрутка, а не нажатие на то, что внутри
        protected bool OnBar(int x) { return Most > 0 && x >= Thumb.X; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            var t = Thumb;
            if (e.Button == MouseButtons.Left && OnBar(e.X))
            {
                if (e.Y >= t.Y && e.Y < t.Bottom) grab = e.Y - t.Y;
                else Scroll(target + (e.Y < t.Y ? -1 : 1) * (Height - Theme.Body.Height * 2), 260);
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            Widen(grab >= 0 || e.X >= Thumb.X);
            if (grab >= 0) Scroll((e.Y - grab - Ui.Px(6)) * Most / Math.Max(1, Height - Ui.Px(12) - Thumb.Height), 0);
            base.OnMouseMove(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { grab = -1; base.OnMouseUp(e); }
        protected override void OnMouseLeave(EventArgs e) { if (grab < 0) Widen(false); base.OnMouseLeave(e); }

        void Widen(bool on)
        {
            if (widened == on) return;
            widened = on;
            wide.To(on ? 1 : 0, 140);
            anim.Start();
        }

        // ---------- рисование
        // У краёв, за которыми есть ещё что-то, содержимое плавно растворяется в цвете back
        protected void PaintEdges(Graphics g, Rectangle r, Color back)
        {
            Fade(g, new Rectangle(r.X, r.Y, r.Width, Ui.Px(28)), back, true, Math.Min(1, Offset / Ui.Px(24)));
            Fade(g, new Rectangle(r.X, r.Bottom - Ui.Px(28), r.Width, Ui.Px(28)), back, false, Math.Min(1, (Most - Offset) / Ui.Px(24)));
        }

        static void Fade(Graphics g, Rectangle r, Color back, bool top, float seen)
        {
            if (seen <= 0) return;
            Color solid = Color.FromArgb((int)(255 * seen), back), clear = Color.FromArgb(0, back);
            using (var b = new LinearGradientBrush(new Rectangle(r.X, r.Y - 1, r.Width, r.Height + 2), top ? solid : clear, top ? clear : solid, 90f)) g.FillRectangle(b, r);
        }

        protected void PaintBar(Graphics g)
        {
            if (Most <= 0) return;
            float w = Ui.Px(2) + Ui.Px(4) * wide.Value;
            var t = Thumb;
            Draw.Box(g, new RectangleF(Width - Ui.Px(5) - w, t.Y, w + 1, t.Height), Theme.Blend(Theme.TextDim, Theme.Text, grab >= 0 ? 0.4f : 0), w / 2);
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    }
}
