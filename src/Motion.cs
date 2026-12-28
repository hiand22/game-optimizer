using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace VrOptimizer
{
    // Движение в окнах: число плавно идёт к цели и в конце замедляется — так двигается всё в Windows 11.
    // Если в Windows выключены «Эффекты анимации», числа меняются сразу.
    static class Motion
    {
        [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint param, ref int value, uint flags);
        static readonly Stopwatch watch = Stopwatch.StartNew();
        static readonly int start = Environment.TickCount & 0xFFFFFF;   // часы общие: у двух версий программы, сменяющих друг друга, кольца крутятся в такт

        public static bool On = WindowsAnimates();
        public static int FakeNow = -1;   // для снимков: время задаёт проверка
        public static int FakeDrift;      // для проверки: на сколько миллисекунд время уходит с каждым вопросом «который час»

        public static int Now
        {
            get
            {
                if (FakeNow < 0) return start + (int)watch.ElapsedMilliseconds;
                int now = FakeNow;
                FakeNow += FakeDrift;
                return now;
            }
        }

        static bool WindowsAnimates()
        {
            int v = 1;
            try { if (!SystemParametersInfo(0x1042, 0, ref v, 0)) return true; } catch { return true; }   // SPI_GETCLIENTAREAANIMATION
            return v != 0;
        }

        // Кольцо «идёт работа», как в Windows 11: дуга вырастает до половины круга, догоняет сама себя и начинает снова
        public static void DrawRing(Graphics g, RectangleF r, Color color, float thick)
        {
            double t = (Now % 2000) / 1000.0;
            double start = t < 1 ? 450 * t : 450 + 630 * (t - 1), sweep = t < 1 ? 180 * t : 180 * (2 - t);
            using (var pen = new Pen(color, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(pen, RectangleF.Inflate(r, -thick / 2, -thick / 2), (float)(start % 360) - 90, (float)Math.Max(1, sweep));
        }

        // Галочка, которая рисуется сама: part от 0 до 1 — какая её часть уже видна
        public static void DrawTick(Graphics g, RectangleF r, float part, Color color, float thick)
        {
            if (part <= 0) return;
            PointF a = At(r, 0.28f, 0.53f), b = At(r, 0.44f, 0.68f), c = At(r, 0.73f, 0.36f);
            float ab = Length(a, b), bc = Length(b, c), len = (ab + bc) * Math.Min(1, part);
            using (var pen = new Pen(color, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                if (len <= ab) g.DrawLine(pen, a, Between(a, b, len / ab));
                else g.DrawLines(pen, new[] { a, b, Between(b, c, (len - ab) / bc) });
            }
        }

        static PointF At(RectangleF r, float x, float y) { return new PointF(r.X + r.Width * x, r.Y + r.Height * y); }
        static PointF Between(PointF a, PointF b, float t) { return new PointF(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t); }
        static float Length(PointF a, PointF b) { return (float)Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)); }
    }

    // Одно движение: откуда, куда и за сколько миллисекунд
    class Tween
    {
        float from, to;
        int start, ms;

        public Tween(float value) { from = to = value; }

        public bool Running { get { return ms > 0 && Motion.Now - start < ms; } }

        // Какая часть времени прошла, от 0 до 1
        public float Part { get { return ms <= 0 ? 1 : Math.Max(0, Math.Min(1, (Motion.Now - start) / (float)ms)); } }

        public float Value { get { return from + (to - from) * (1 - (float)Math.Pow(1 - Part, 3)); } }

        // Новая цель. Прежнее движение не прыгает: новое начинается с того места, где оно сейчас
        public void To(float target, int duration, int delay = 0)
        {
            from = Value;
            to = target;
            start = Motion.Now + delay;
            ms = Motion.On ? duration : 0;
        }
    }
}
