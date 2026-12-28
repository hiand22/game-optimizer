using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Как выглядят «Датчики»: сверху плитки устройств с кольцами загрузки, под ними — всё о выбранном устройстве: большой график, таблица
    // «сейчас, минимум, максимум, среднее», ядра процессора и сведения. Раздел программы и отдельное окно собраны из одних и тех же частей

    static class SensorLook
    {
        // У каждого устройства свой цвет — на плитке, на графике и в строках. Порядок подобран так, чтобы соседние различались и при дальтонизме
        static readonly string[] Kinds = { "game", "gpu", "cpu", "ram", "disk", "net" };
        static readonly Color[] Colors = { Ui.Hex("#E76624"), Ui.Hex("#00A888"), Ui.Hex("#338CED"), Ui.Hex("#E24D8B"), Ui.Hex("#0AAC23"), Ui.Hex("#9887EF") };
        static readonly string[] Icons = { Glyph.Game, Glyph.Display, Glyph.Chip, Glyph.Memory, Glyph2.Drive, Glyph.Network };

        public static Color For(string kind) { int i = Array.IndexOf(Kinds, kind); return i < 0 ? Theme.TextDim : Colors[i]; }
        public static string Icon(string kind) { int i = Array.IndexOf(Kinds, kind); return i < 0 ? Glyph.Chart : Icons[i]; }

        // Горячо: от 85 °C — предупреждение, от 95 °C — перегрев. null — не горячо, или это не температура
        public static Outcome? Heat(Sensor it)
        {
            if (it == null || it.Unit != "°C" || it.Key == "gpu.headroom" || !(it.Value >= 85)) return null;
            return it.Value >= 95 ? Outcome.Failed : Outcome.Partly;
        }

        public const TextFormatFlags Line = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextWrap.Flags;

        // Точная ширина. Без поверхности для рисования MeasureText не слушает NoPadding и прибавляет поля — единица отрывалась бы от числа
        static readonly Graphics ruler = Graphics.FromImage(new Bitmap(1, 1));
        public static int Width(string text, Font font) { return TextRenderer.MeasureText(ruler, text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextWrap.Flags).Width; }

        // Число и рядом бледная единица: «31 °C». right — прижать вправо. Горячее число — с треугольником
        public static void Number(Graphics g, Sensor it, Font font, Rectangle r, Color back, bool right = false)
        {
            // единица отделена узким промежутком, а не целым пробелом крупного шрифта
            string all = SensorFmt.Show(it), unit = it.Unit.Length > 0 && !double.IsNaN(it.Value) ? " " + SensorFmt.Unit(it.Unit) : "", num = all.EndsWith(unit, StringComparison.Ordinal) ? all.Substring(0, all.Length - unit.Length) : all;
            if (num == all) unit = "";
            Outcome? heat = Heat(it);
            int nw = Width(num, font), uw = unit.Length > 0 ? Width(unit, Theme.Small) : 0, mark = heat.HasValue ? Ui.Px(18) : 0;
            int x = right ? r.Right - nw - uw - mark : r.X;
            if (heat.HasValue) Draw.Glyph(g, "\uE7BA", Theme.IconsSmall, new Rectangle(x, r.Y, Ui.Px(14), r.Height), Draw.For(heat.Value), back);
            TextRenderer.DrawText(g, num, font, new Rectangle(x + mark, r.Y, r.Right - x - mark + 1, r.Height), double.IsNaN(it.Value) ? Theme.TextDim : Theme.Text, back, Line);
            // единица стоит на одной линии с цифрами: у шрифтов разной высоты низ строки разный
            int drop = (int)Math.Round((font.Height - Theme.Small.Height) * 0.36f);
            if (uw > 0) TextRenderer.DrawText(g, unit, Theme.Small, new Rectangle(x + mark + nw, r.Y + drop, uw + 1, r.Height), Theme.TextDim, back, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextWrap.Flags);
        }
    }

    // График одного показателя. Ось времени настоящая: точка стоит там, когда её сняли
    static class SensorChart
    {
        const int Pause = 7000;   // замеров не было дольше этого — линия прерывается

        // Шкала: проценты — до 100, температура — от 20 до 100, остальное — от нуля до круглого числа, в которое всё помещается
        internal static void Scale(Sensor it, double max, out double lo, out double hi)
        {
            lo = 0; hi = 100;
            if (it.Unit == "%") return;
            if (it.Unit == "°C") { lo = it.Key == "gpu.headroom" ? 0 : 20; if (max > 100) hi = lo + 100; return; }
            hi = Nice(Math.Max(1, Math.Max(max, double.IsNaN(it.Mark) ? 0 : it.Mark) * 1.04));
        }

        // Наименьшее круглое число не меньше v, которое красиво делится на четыре части
        static double Nice(double v)
        {
            double p = Math.Pow(10, Math.Floor(Math.Log10(v)));
            return new[] { 1, 1.2, 1.6, 2, 2.4, 3, 4, 5, 6, 8, 10 }.First(m => m * p >= v * 0.9999) * p;
        }

        static float X(RectangleF r, int at, int end, int span) { return r.Right - (float)((double)unchecked(end - at) * r.Width / span); }
        static float Y(RectangleF r, double v, double lo, double hi) { return r.Bottom - (float)(Math.Max(0, Math.Min(1, (v - lo) / (hi - lo))) * r.Height); }

        // Линия и лёгкая заливка под ней. end — какое время у правого края, span — сколько миллисекунд помещается; rise — насколько линия поднялась
        static void Trace(Graphics g, RectangleF r, SensorStat.Point[] pts, int end, int span, double lo, double hi, Color color, float thick, float rise)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 0; i < pts.Length; )
            {
                int from = i++;
                while (i < pts.Length && unchecked(pts[i].At - pts[i - 1].At) <= Pause) i++;
                var line = new PointF[i - from];
                for (int k = 0; k < line.Length; k++) line[k] = new PointF(X(r, pts[from + k].At, end, span), r.Bottom - (r.Bottom - Y(r, pts[from + k].V, lo, hi)) * rise);
                if (line.Length < 2) continue;
                var under = new List<PointF>(line) { new PointF(line[line.Length - 1].X, r.Bottom), new PointF(line[0].X, r.Bottom) };
                using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), Color.FromArgb(56, color), Color.FromArgb(10, color), 90f)) g.FillPolygon(b, under.ToArray());
                using (var pen = new Pen(color, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) g.DrawLines(pen, line);
            }
            g.SmoothingMode = old;
        }

        // Маленький график в строке таблицы и на плитке ядра
        public static void Spark(Graphics g, Rectangle r, Sensor it, SensorView v, int span, Color color, Color back)
        {
            using (var pen = new Pen(Theme.Blend(back, Color.White, 0.10f))) g.DrawLine(pen, r.X, r.Bottom, r.Right, r.Bottom);
            if (v.Points.Length < 2) return;
            double lo, hi;
            Scale(it, v.Points.Max(p => p.V), out lo, out hi);
            var state = g.Save();
            g.SetClip(new Rectangle(r.X, r.Y - 2, r.Width + 2, r.Height + 2), CombineMode.Intersect);
            Trace(g, new RectangleF(r.X, r.Y + 1, r.Width, r.Height - 2), v.Points, v.Points[v.Points.Length - 1].At, span, lo, hi, color, Math.Max(1.4f, Ui.Scale * 1.5f), 1);
            g.Restore(state);
        }

        internal static string Ago(double sec) { return sec < 1 ? Lang.T("сейчас") : sec < 100 ? Lang.F("{0} с назад", Math.Round(sec).ToString("0")) : Lang.F("{0} мин назад", (sec / 60).ToString(sec % 60 < 1 ? "0" : "0.0")); }

        // Большой график: сетка, шкала, линия сравнения («лимит 250 Вт»), точка на последнем замере, под мышкой — значение
        public static void Paint(Graphics g, Rectangle r, Sensor it, SensorView v, int end, int span, Color color, Color back, float rise, int mouse)
        {
            double lo, hi;
            Scale(it, v.Points.Length > 0 ? v.Points.Max(p => p.V) : 0, out lo, out hi);
            var steps = Enumerable.Range(0, 5).Select(i => lo + (hi - lo) * i / 4).ToArray();
            int axis = steps.Max(s => SensorLook.Width(s.ToString("0.##"), Theme.Small)), small = Theme.Small.Height;
            var plot = new Rectangle(r.X + axis + Ui.Px(12), r.Y + small / 2, r.Width - axis - Ui.Px(12) - Ui.Px(7), r.Height - small / 2 - small - Ui.Px(8));
            if (plot.Width < Ui.Px(40) || plot.Height < Ui.Px(20)) return;
            using (var pen = new Pen(Theme.Blend(back, Color.White, 0.08f)))
                foreach (var s in steps)
                {
                    int y = (int)Y(plot, s, lo, hi);
                    g.DrawLine(pen, plot.X, y, plot.Right, y);
                    TextRenderer.DrawText(g, s.ToString("0.##"), Theme.Small, new Rectangle(r.X, y - small / 2, axis, small), Theme.TextDim, back, TextFormatFlags.Right | TextWrap.Flags);
                }
            for (int i = 0; i < 3; i++)
            {
                var at = new Rectangle(plot.X, plot.Bottom + Ui.Px(6), plot.Width + Ui.Px(7), small + 2);
                TextRenderer.DrawText(g, Ago(span / 1000.0 * (2 - i) / 2), Theme.Small, at, Theme.TextDim, back, TextWrap.Flags | (i == 0 ? TextFormatFlags.Left : i == 1 ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Right));
            }

            var state = g.Save();
            g.SetClip(new Rectangle(plot.X, plot.Y - Ui.Px(2), plot.Width, plot.Height + Ui.Px(4)), CombineMode.Intersect);
            Trace(g, plot, v.Points, end, span, lo, hi, color, Math.Max(2, Ui.Scale * 2), rise);
            g.Restore(state);

            if (!double.IsNaN(it.Mark) && it.MarkName != null && it.Mark > lo && it.Mark <= hi)
            {
                int y = (int)Y(plot, it.Mark, lo, hi);
                using (var pen = new Pen(Theme.TextSecondary, Math.Max(1, Ui.Scale * 1.2f)) { DashPattern = new[] { 5f, 4f } }) g.DrawLine(pen, plot.X, y, plot.Right, y);
                string name = Lang.F(it.MarkName, Lang.T(SensorFmt.Num(it.Mark, it.Decimals == 2 ? 1 : it.Decimals, it.Unit)));
                int w = SensorLook.Width(name, Theme.Small), top = y - small - Ui.Px(3) >= r.Y ? y - small - Ui.Px(3) : y + Ui.Px(3);
                TextRenderer.DrawText(g, name, Theme.Small, new Rectangle(plot.X + Ui.Px(6), top, w + 2, small + 1), Theme.TextSecondary, back, TextWrap.Flags);
            }

            if (v.Points.Length == 0) return;
            var last = v.Points[v.Points.Length - 1];
            Dot(g, Math.Min(plot.Right, X(plot, last.At, end, span)), plot.Bottom - (plot.Bottom - Y(plot, At(v.Points, end), lo, hi)) * rise, color, back);
            if (mouse < plot.X || mouse > plot.Right) return;
            var near = v.Points.OrderBy(p => Math.Abs(X(plot, p.At, end, span) - mouse)).First();
            float nx = X(plot, near.At, end, span), ny = Y(plot, near.V, lo, hi);
            if (nx < plot.X || nx > plot.Right + 1) return;
            using (var pen = new Pen(Theme.Blend(back, Color.White, 0.35f))) g.DrawLine(pen, nx, plot.Y, nx, plot.Bottom);
            Dot(g, nx, ny, color, back);
            string val = Lang.T(SensorFmt.Num(near.V, it.Decimals, it.Unit)), when = Ago(unchecked(last.At - near.At) / 1000.0);
            int vw = SensorLook.Width(val, Theme.Semibold), ww = SensorLook.Width(when, Theme.Small), bw = vw + ww + Ui.Px(34), bh = Theme.Semibold.Height + Ui.Px(12);
            int bx = (int)nx + Ui.Px(12) + bw <= plot.Right ? (int)nx + Ui.Px(12) : (int)nx - Ui.Px(12) - bw, by = Math.Max(plot.Y, Math.Min(plot.Bottom - bh, (int)ny - bh - Ui.Px(6)));
            Color tip = Theme.Blend(back, Color.White, 0.09f);
            Draw.Box(g, new Rectangle(bx, by, bw, bh), tip, Ui.Px(6), Theme.Blend(tip, Color.White, 0.12f));
            TextRenderer.DrawText(g, val, Theme.Semibold, new Rectangle(bx + Ui.Px(12), by, vw + 2, bh), Theme.Text, tip, SensorLook.Line);
            TextRenderer.DrawText(g, when, Theme.Small, new Rectangle(bx + Ui.Px(22) + vw, by, ww + 2, bh), Theme.TextDim, tip, SensorLook.Line);
        }

        static void Dot(Graphics g, float x, float y, Color color, Color back)
        {
            float r = Ui.Px(4), ring = Ui.Px(6);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(back)) g.FillEllipse(b, x - ring, y - ring, ring * 2, ring * 2);
            using (var b = new SolidBrush(color)) g.FillEllipse(b, x - r, y - r, r * 2, r * 2);
        }

        // Значение в этот момент: между двумя замерами — на линии между ними
        static double At(SensorStat.Point[] p, int time)
        {
            for (int i = p.Length - 1; i > 0; i--)
            {
                int a = unchecked(time - p[i - 1].At), b = unchecked(p[i].At - p[i - 1].At);
                if (a >= 0) return a >= b || b <= 0 ? p[i].V : p[i - 1].V + (p[i].V - p[i - 1].V) * a / b;
            }
            return p[0].V;
        }
    }

    // Плитки устройств: загрузка — кольцом, рядом самые нужные числа. Нажатая плитка показывает всё об этом устройстве
    class SensorTiles : Control, IMeasured
    {
        sealed class Tile
        {
            public SensorGroup From;
            public readonly Tween Level = new Tween(0);
            public double Load = double.NaN;
            public List<Sensor> Numbers = new List<Sensor>();
            public Rectangle At;
        }

        readonly bool column;                            // столбиком — в отдельном окне; высоту плиток тогда задаёт высота окна
        readonly List<Tile> tiles = new List<Tile>();
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer { Interval = 25 };
        readonly Font huge = new Font(Theme.FontTitle, 15f), mid = new Font(Theme.FontSemi, 10f), big = new Font(Theme.FontSemi, 11f);
        SensorStats stats = Sensors.Live;
        Tile hover;
        string selected = "gpu";

        public event Action<string> Picked;

        public SensorTiles(bool column)
        {
            this.column = column;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Theme.Bg;
            AccessibleRole = AccessibleRole.PageTabList;
            anim.Tick += delegate
            {
                foreach (var t in tiles) if (t.Level.Running) Invalidate(Gauge(t));
                if (!tiles.Any(t => t.Level.Running)) { anim.Stop(); Invalidate(); }
            };
        }

        protected override void Dispose(bool disposing) { if (disposing) { anim.Dispose(); huge.Dispose(); mid.Dispose(); big.Dispose(); } base.Dispose(disposing); }

        public string Selected
        {
            get { return selected; }
            set { if (selected == value) return; selected = value; Invalidate(); }
        }

        public void Feed(List<SensorGroup> groups, SensorStats from)
        {
            stats = from;
            tiles.RemoveAll(t => groups.All(g => g.Kind != t.From.Kind));
            for (int i = 0; i < groups.Count; i++)
            {
                var t = tiles.FirstOrDefault(x => x.From.Kind == groups[i].Kind);
                if (t == null) tiles.Insert(Math.Min(i, tiles.Count), t = new Tile());
                t.From = groups[i];
                t.Numbers = Best(groups[i]).ToList();
                var load = groups[i].Find(LoadKey(groups[i].Kind));
                t.Load = load == null ? double.NaN : load.Value;
                // кольцо едет, только если заметно, что число изменилось
                float to = double.IsNaN(t.Load) ? 0 : (float)Math.Max(0, Math.Min(1, t.Load / 100));
                if (Math.Abs(to - t.Level.Value) > 0.004f) t.Level.To(to, SysMonitor.Quiet ? 0 : 420);
            }
            if (tiles.All(t => t.From.Kind != selected) && tiles.Count > 0) Pick("gpu");   // игру закрыли, а смотрели на её FPS
            AccessibleName = string.Join("; ", tiles.Select(t => Lang.T(t.From.Name) + " " + (double.IsNaN(t.Load) ? "" : Math.Round(t.Load) + " %, ") + string.Join(", ", t.Numbers.Select(SensorFmt.Show))));
            Place(Width);
            if (Motion.On && tiles.Any(t => t.Level.Running)) anim.Start();
            Invalidate();
        }

        static string LoadKey(string kind)
        {
            switch (kind) { case "gpu": return "gpu.util"; case "cpu": return "cpu.load"; case "ram": return "ram.pct"; case "disk": return "disk.busy"; default: return ""; }
        }

        // Самые нужные числа устройства, главное — первым. Чего этот компьютер не сообщает, того на плитке нет
        static IEnumerable<Sensor> Best(SensorGroup g)
        {
            string[] keys;
            switch (g.Kind)
            {
                case "gpu": keys = new[] { "gpu.temp", "gpu.power", "gpu.core", "gpu.vram", "gpu.fanrpm" }; break;
                case "cpu": keys = new[] { "cpu.temp", "cpu.power", "cpu.clock" }; break;
                case "ram": keys = new[] { "ram.used", "ram.free" }; break;
                case "disk": keys = new[] { "disk.read", "disk.write" }; break;
                case "net": keys = new[] { "net.down", "net.up" }; break;
                default: keys = new[] { "game.fps" }; break;
            }
            var found = keys.Select(k => g.Find(k)).Where(s => s != null).ToList();
            var known = found.Where(s => !double.IsNaN(s.Value)).ToList();
            return known.Count > 0 ? known : found.Take(1);
        }

        // ---------- раскладка
        static int Gap { get { return Ui.Px(8); } }
        static int SmallH { get { return Ui.Px(84); } }
        static int BigH { get { return Ui.Px(108); } }

        // Столбиком; в широком окне — все в ряд; обычно — видеокарта и процессор крупно, под ними остальные
        int Place(int width)
        {
            int y = 0;
            if (column)
            {
                int h = Math.Max(Ui.Px(48), Math.Min(SmallH, (Height + Gap) / Math.Max(1, tiles.Count) - Gap));
                foreach (var t in tiles) { t.At = new Rectangle(0, y, width, h); y += h + Gap; }
                return Math.Max(0, y - Gap);
            }
            var game = tiles.FirstOrDefault(t => t.From.Kind == "game");
            if (game != null) { game.At = new Rectangle(0, 0, width, SmallH); y = SmallH + Gap; }
            var main = tiles.Where(t => Large(t)).ToList();
            var rest = tiles.Where(t => t != game && !Large(t)).ToList();
            if (tiles.Count == 0) return 0;
            if (width >= Ui.Px(1200)) { Row(main.Concat(rest).ToList(), y, width, BigH); return y + BigH; }
            Row(main, y, width, BigH);
            y += BigH + Gap;
            Row(rest, y, width, SmallH);
            return y + SmallH;
        }

        static bool Large(Tile t) { return t.From.Kind == "gpu" || t.From.Kind == "cpu"; }

        static void Row(List<Tile> row, int y, int width, int h)
        {
            // большие плитки шире маленьких: на них больше чисел
            float all = row.Sum(t => Large(t) ? 1.4f : 1), one = (width - Gap * (row.Count - 1)) / all, x = 0;
            foreach (var t in row)
            {
                float w = one * (Large(t) ? 1.4f : 1);
                t.At = new Rectangle((int)x, y, (int)(x + w) - (int)x, h);
                x += w + Gap;
            }
        }

        public int HeightFor(int width) { int h = Place(width); Place(Width); return h; }
        protected override void OnResize(EventArgs e) { Place(Width); base.OnResize(e); }

        bool IsBig(Tile t) { return !column && Large(t) && t.At.Width >= Ui.Px(220); }

        Rectangle Gauge(Tile t)
        {
            bool b = IsBig(t);
            int size = b ? Ui.Px(80) : Math.Min(Ui.Px(54), t.At.Height - Ui.Px(10));
            return new Rectangle(t.At.X + Ui.Px(b ? 14 : 10), t.At.Y + (t.At.Height - size) / 2, size, size);
        }

        // ---------- мышь и клавиши
        Tile Hit(Point p) { return tiles.FirstOrDefault(t => t.At.Contains(p)); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var t = Hit(e.Location);
            if (t != hover) { hover = t; Cursor = t != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { hover = null; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            var t = Hit(e.Location);
            Focus();
            if (t != null && e.Button == MouseButtons.Left) Pick(t.From.Kind);
            base.OnMouseDown(e);
        }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            int step = e.KeyCode == Keys.Right || e.KeyCode == Keys.Down ? 1 : e.KeyCode == Keys.Left || e.KeyCode == Keys.Up ? -1 : 0;
            int i = tiles.FindIndex(t => t.From.Kind == selected) + step;
            if (step != 0 && i >= 0 && i < tiles.Count) Pick(tiles[i].From.Kind);
            e.Handled = step != 0;
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        void Pick(string kind)
        {
            Selected = kind;
            if (Picked != null) Picked(kind);
        }

        // ---------- рисование
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Bg);
            foreach (var t in tiles) if (t.At.IntersectsWith(e.ClipRectangle)) PaintTile(e.Graphics, t);
        }

        void PaintTile(Graphics g, Tile t)
        {
            var r = t.At;
            string kind = t.From.Kind;
            Color c = SensorLook.For(kind);
            bool on = kind == selected, large = IsBig(t);
            Color back = on ? Theme.Blend(Theme.Card, c, 0.14f) : t == hover ? Theme.Blend(Theme.Card, Color.White, 0.045f) : Theme.Card;
            Draw.Box(g, r, back, Ui.Px(8), on ? Theme.Blend(back, c, 0.75f) : Theme.Stroke);
            if (on && Focused && ShowFocusCues)
                using (var p = Theme.Round(new RectangleF(r.X + 2.5f, r.Y + 2.5f, r.Width - 5, r.Height - 5), Ui.Px(6))) using (var pen = new Pen(Theme.Text, Ui.Px(1.5))) g.DrawPath(pen, p);

            var ring = Gauge(t);
            bool gauge = LoadKey(kind) != "";
            if (gauge) PaintGauge(g, ring, t, c, back, large ? huge : ring.Width < Ui.Px(48) ? Theme.Small : mid);
            else
            {
                using (var b = new SolidBrush(Theme.Blend(back, c, 0.22f))) { g.SmoothingMode = SmoothingMode.AntiAlias; g.FillEllipse(b, RectangleF.Inflate(ring, -Ui.Px(4), -Ui.Px(4))); }
                Draw.Glyph(g, SensorLook.Icon(kind), Theme.Icons, ring, Theme.Text, Theme.Blend(back, c, 0.22f));
            }

            int x = ring.Right + Ui.Px(large ? 18 : 12), w = r.Right - Ui.Px(10) - x;
            if (large)
            {
                int line = Ui.Px(26), top = r.Y + (r.Height - Theme.Small.Height - Ui.Px(6) - line * 2) / 2, two = w / 2;
                TextRenderer.DrawText(g, Lang.T(t.From.Name), Theme.Small, new Rectangle(x, top, w, Theme.Small.Height + 2), Theme.TextSecondary, back, SensorLook.Line);
                top += Theme.Small.Height + Ui.Px(6);
                // два столбца чисел; в узком окне второй не помещается
                bool both = t.Numbers.Take(4).All(n => SensorLook.Width(SensorFmt.Show(n), big) + Ui.Px(14) <= two);
                for (int i = 0; i < Math.Min(both ? 4 : 2, t.Numbers.Count); i++)
                    SensorLook.Number(g, t.Numbers[i], big, new Rectangle(both ? x + i % 2 * two : x, top + (both ? i / 2 : i) * line, both ? two - Ui.Px(6) : w, line), back);
                return;
            }
            bool low = r.Height < Ui.Px(62);   // места на две строки: название и главное число
            int name = Theme.Small.Height, h1 = Ui.Px(20), h2 = low ? 0 : Ui.Px(18), y = r.Y + (r.Height - name - h1 - h2 - Ui.Px(3)) / 2;
            TextRenderer.DrawText(g, Lang.T(t.From.Name), Theme.Small, new Rectangle(x, y, w, name + 2), Theme.TextSecondary, back, SensorLook.Line);
            y += name + Ui.Px(3);
            if (Large(t))
            {
                SensorLook.Number(g, t.Numbers[0], big, new Rectangle(x, y, w, h1), back);
                string rest = "";
                foreach (var n in t.Numbers.Skip(1)) { string more = rest.Length == 0 ? SensorFmt.Show(n) : rest + " · " + SensorFmt.Show(n); if (SensorLook.Width(more, Theme.Small) <= w) rest = more; }
                if (!low) TextRenderer.DrawText(g, rest, Theme.Small, new Rectangle(x, y + h1, w, h2), Theme.TextDim, back, SensorLook.Line);
            }
            else if (kind == "game") PaintGame(g, t, new Rectangle(x, y, w, h1 + h2), back, c);
            else
            {
                // «Чтение 2,7 МБ/с». Подписи — у обоих чисел или ни у одного
                var two = t.Numbers.Take(low ? 1 : 2).ToList();
                bool named = two.All(n => SensorLook.Width(Lang.T(Label(n)), Theme.Small) + Ui.Px(6) + SensorLook.Width(SensorFmt.Show(n), Theme.Body) <= w);
                for (int i = 0; i < two.Count; i++)
                {
                    int nw = named ? SensorLook.Width(Lang.T(Label(two[i])), Theme.Small) + Ui.Px(6) : 0;
                    if (named) TextRenderer.DrawText(g, Lang.T(Label(two[i])), Theme.Small, new Rectangle(x, y + i * h1, nw, h1), Theme.TextDim, back, SensorLook.Line);
                    TextRenderer.DrawText(g, SensorFmt.Show(two[i]), Theme.Body, new Rectangle(x + nw, y + i * h1, w - nw, h1), Theme.Text, back, SensorLook.Line);
                }
            }
        }

        static string Label(Sensor s) { return s.Key == "ram.used" ? "Занято" : s.Key == "ram.free" ? "Свободно" : s.Key == "net.down" ? "↓" : s.Key == "net.up" ? "↑" : s.Name; }

        // Игра: FPS сейчас, среднее, а на широкой плитке — ещё и график за минуту
        void PaintGame(Graphics g, Tile t, Rectangle r, Color back, Color c)
        {
            var fps = t.Numbers[0];
            var v = stats.Read(fps.Key, 60000);
            SensorLook.Number(g, fps, big, new Rectangle(r.X, r.Y, r.Width, Ui.Px(20)), back);
            bool wide = r.Width >= Ui.Px(360) && !double.IsNaN(fps.Value);
            int nw = wide ? Ui.Px(190) : r.Width;
            string note = t.From.NotesLine();
            if (!double.IsNaN(fps.Value) && !double.IsNaN(v.Avg))
            {
                note = Lang.T("Среднее") + " " + v.Avg.ToString("0");
                string more = note + "  ·  " + Lang.T("Минимум") + " " + v.Min.ToString("0");
                if (SensorLook.Width(more, Theme.Small) <= nw) note = more;
            }
            if (r.Height > Ui.Px(20)) TextRenderer.DrawText(g, note, Theme.Small, new Rectangle(r.X, r.Y + Ui.Px(20), nw, Ui.Px(18)), Theme.TextDim, back, SensorLook.Line);
            if (wide) SensorChart.Spark(g, new Rectangle(r.X + Ui.Px(200), t.At.Y + Ui.Px(16), r.Right - r.X - Ui.Px(208), t.At.Height - Ui.Px(32)), fps, v, 60000, c, back);
        }

        // Кольцо загрузки: дуга в три четверти круга, снизу — значок устройства
        void PaintGauge(Graphics g, Rectangle r, Tile t, Color c, Color back, Font font)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float thick = r.Width * 0.1f, level = t.Level.Value;
            var a = RectangleF.Inflate(new RectangleF(r.X, r.Y + r.Height * 0.04f, r.Width, r.Height), -thick / 2, -thick / 2);
            using (var pen = new Pen(Theme.Blend(back, c, 0.24f), thick) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, a, 135, 270);
            if (level > 0.003f) using (var pen = new Pen(c, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, a, 135, Math.Max(1, 270 * level));
            string s = double.IsNaN(t.Load) ? "—" : Math.Round(t.Level.Running ? level * 100 : t.Load).ToString("0") + "%";
            int h = font.Height;
            TextRenderer.DrawText(g, s, font, new Rectangle(r.X, r.Y + (r.Height - h) / 2, r.Width, h), Theme.Text, back, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextWrap.Flags);
            if (r.Width >= Ui.Px(48)) Draw.Glyph(g, SensorLook.Icon(t.From.Kind), Theme.IconsSmall, new Rectangle(r.X, r.Bottom - Ui.Px(font == huge ? 17 : 13), r.Width, Ui.Px(16)), Theme.TextSecondary, back);
        }

        // ---------- для проверки
        internal IEnumerable<string> KindsForTest { get { return tiles.Select(t => t.From.Kind); } }
        internal Rectangle PlaceForTest(string kind) { return tiles.First(t => t.From.Kind == kind).At; }
        internal void PickForTest(string kind) { Pick(kind); }
    }

    // Всё о выбранном устройстве. В разделе программы высота — по содержимому (прокручивается вся страница), в отдельном окне прокручивается само
    class SensorDetails : ScrollView, IMeasured
    {
        public const int Minute = 60000;
        public Control Action;                           // кнопки в шапке справа; null — их нет
        readonly Font title = new Font(Theme.FontTitle, 13f), value = new Font(Theme.FontTitle, 21f);
        readonly System.Windows.Forms.Timer flow = new System.Windows.Forms.Timer { Interval = 40 };
        readonly Tween rise = new Tween(1);
        readonly Dictionary<string, string> charted = new Dictionary<string, string>();   // устройство → что на большом графике
        readonly Dictionary<string, SensorView> views = new Dictionary<string, SensorView>();
        readonly List<KeyValuePair<string, Rectangle>> rows = new List<KeyValuePair<string, Rectangle>>();
        readonly Rectangle[] spans = new Rectangle[2];
        SensorGroup from = new SensorGroup();
        SensorStats stats = Sensors.Live;
        Rectangle chart;
        string hover;                                    // строка под мышкой; "0" и "1" — кнопки «1 мин» и «10 мин»
        int span = Minute, mouse = -1, full;
        int names;                                       // ширина самого длинного названия в таблице

        public SensorDetails()
        {
            BackColor = Theme.Bg;
            flow.Tick += delegate
            {
                if (!Flows && !rise.Running) { flow.Stop(); return; }
                int ms = rise.Running ? 20 : 66;   // линия сдвигается на точку примерно за 66 мс: чаще рисовать незачем
                if (flow.Interval != ms) flow.Interval = ms;
                Invalidate(chart);
            };
        }

        protected override void Dispose(bool disposing) { if (disposing) { flow.Dispose(); title.Dispose(); value.Dispose(); } base.Dispose(disposing); }

        public string Kind { get { return from.Kind; } }

        public void Feed(SensorGroup group, SensorStats all)
        {
            bool other = group.Kind != from.Kind;
            from = group;
            stats = all;
            views.Clear();
            foreach (var it in group.Items) views[it.Key] = stats.Read(it.Key, Minute);
            var now = Charted;
            if (now != null && span != Minute) views["*"] = stats.Read(now.Key, span);
            AccessibleName = Lang.T(group.Name) + ": " + string.Join(", ", group.Items.Select(i => Lang.T(i.Name) + " " + SensorFmt.Show(i)).Concat(group.Facts.Select(f => Lang.T(f.Name) + " " + Lang.T(f.Text))).Concat(new[] { group.NotesLine() }).Where(x => x.Length > 0));
            names = group.Items.Where(i => !Sensors.IsCore(i)).Select(i => SensorLook.Width(Lang.T(i.Name), Theme.Body)).DefaultIfEmpty(0).Max();
            full = Walk(null, Width);
            if (other) { Rewind(); Rise(); }
            Clamp();
            if (Flows) flow.Start();
            Invalidate();
        }

        Sensor Charted
        {
            get
            {
                string key;
                Sensor s = charted.TryGetValue(from.Kind, out key) ? from.Find(key) : null;
                return s ?? from.Items.FirstOrDefault(i => !double.IsNaN(i.Value) || views.ContainsKey(i.Key) && views[i.Key].Points.Length > 0) ?? from.Items.FirstOrDefault();
            }
        }

        public void Chart(string key)
        {
            charted[from.Kind] = key;
            views["*"] = stats.Read(key, span);
            Rise();
            Invalidate();
        }

        void Rise() { rise.To(0.15f, 0); rise.To(1, 420); if (Motion.On) flow.Start(); }

        void Span(int ms)
        {
            if (span == ms) return;
            span = ms;
            var now = Charted;
            if (now != null) views["*"] = stats.Read(now.Key, ms);
            Rise();
            Invalidate();
        }

        // График плавно едет влево, пока окно перед глазами и не идёт игра: лишняя работа нагружала бы процессор
        bool Flows
        {
            get
            {
                if (!Motion.On || !Visible || span != Minute || SysMonitor.Quiet) return false;
                var f = FindForm();
                return f != null && f == Form.ActiveForm && f.WindowState != FormWindowState.Minimized;
            }
        }

        // ---------- раскладка и рисование: один и тот же проход считает высоту (g == null) и рисует
        protected override int Full { get { return full; } }
        public int HeightFor(int width) { return Walk(null, width); }
        protected override void OnResize(EventArgs e) { full = Walk(null, Width); Clamp(); base.OnResize(e); }

        static int Pad { get { return Ui.Px(20); } }
        static int RowH { get { return Ui.Px(34); } }

        // Столбцы: название слева, справа — сейчас, минимум, максимум, среднее и график. Места мало — первым прячется график
        internal class Cols { public int NameX, NameW, GraphX, GraphW, NumW, NowW; public int[] NumX = new int[4]; }

        // names — сколько места нужно самому длинному названию: у языков оно разное
        internal static Cols MakeCols(int width, int names = 0)
        {
            var c = new Cols();
            int inner = Math.Max(0, width - Pad * 2), gap = Ui.Px(10), nameMin = Math.Max(Ui.Px(174), Math.Min(names + Ui.Px(12), Ui.Px(280)));
            c.NumW = Math.Max(Ui.Px(54), Math.Min(Ui.Px(76), (inner - nameMin - Ui.Px(16)) / 4));
            c.NowW = c.NumW + Ui.Px(16);
            int left = inner - nameMin - c.NowW - c.NumW * 3;
            c.GraphW = left >= Ui.Px(96) ? Math.Min(Ui.Px(240), left - gap - Ui.Px(6)) : 0;
            c.GraphX = width - Pad - c.GraphW;
            int x = c.GraphX - (c.GraphW > 0 ? gap + Ui.Px(6) : 0);
            for (int i = 3; i >= 0; i--) { c.NumX[i] = x - (i == 0 ? c.NowW : c.NumW); x = c.NumX[i]; }
            c.NameX = Pad;
            c.NameW = Math.Max(Ui.Px(60), c.NumX[0] - Ui.Px(8) - Pad);
            return c;
        }

        Color Back { get { return Theme.Card; } }
        bool Seen(Rectangle clip, int y, int h) { return y + h > clip.Y && y < clip.Bottom; }

        int Walk(Graphics g, int width) { return Walk(g, width, 0, Rectangle.Empty); }

        int Walk(Graphics g, int width, int y0, Rectangle clip)
        {
            bool draw = g != null;
            int y = y0 + Ui.Px(18), inner = width - Pad * 2, end = draw ? clip.Bottom : int.MaxValue;   // ниже end рисовать незачем
            Color c = SensorLook.For(from.Kind), back = Back;

            // шапка: значок, название устройства и с какого времени идут минимум и максимум
            int icon = Ui.Px(40), hx = Pad + icon + Ui.Px(14), buttons = Action == null ? 0 : Action.Width + Ui.Px(16);
            bool under = Action != null && inner - icon - Ui.Px(14) - buttons < Ui.Px(170);   // кнопкам рядом с названием тесно
            if (draw && Seen(clip, y, icon))
            {
                Color chip = Theme.Blend(back, c, 0.24f);
                Draw.Box(g, new Rectangle(Pad, y, icon, icon), chip, Ui.Px(8));
                Draw.Glyph(g, SensorLook.Icon(from.Kind), Theme.Icons, new Rectangle(Pad, y, icon, icon), Theme.Text, chip);
                int tw = width - Pad - hx - (under ? 0 : buttons);
                TextRenderer.DrawText(g, from.Model ?? Lang.T(from.Title ?? ""), title, new Rectangle(hx, y - Ui.Px(2), tw, title.Height + 2), Theme.Text, back, SensorLook.Line);
                TextRenderer.DrawText(g, Lang.F("Минимум и максимум — с {0}", stats.Since.ToString("HH:mm:ss")), Theme.Small, new Rectangle(hx, y + icon - Theme.Small.Height, tw, Theme.Small.Height + 2), Theme.TextDim, back, SensorLook.Line);
            }
            if (Action != null && !draw) { var at = new Point(under ? Pad : width - Pad - Action.Width, under ? y + icon + Ui.Px(12) : y + (icon - Action.Height) / 2); if (width == Width && Action.Location != at) Action.Location = at; }
            y += icon + (under ? Ui.Px(12) + Action.Height : 0) + Ui.Px(18);

            var now = Charted;
            if (now != null && inner >= Ui.Px(120))
            {
                // большой график выбранного показателя
                if (draw)
                {
                    int left = PaintSpans(g, y, width, back, c);
                    TextRenderer.DrawText(g, Lang.T(now.Name), Theme.Body, new Rectangle(Pad, y, left - Pad - Ui.Px(10), Theme.Body.Height + 2), Theme.TextSecondary, back, SensorLook.Line);
                    SensorLook.Number(g, now, value, new Rectangle(Pad - Ui.Px(1), y + Theme.Body.Height + Ui.Px(2), inner, value.Height), back);
                }
                y += Theme.Body.Height + value.Height + Ui.Px(12);
                var at = new Rectangle(Pad, y, inner, Ui.Px(178));
                if (draw)
                {
                    chart = at;
                    SensorView v;
                    if (!views.TryGetValue(span == Minute ? now.Key : "*", out v)) v = new SensorView();
                    if (Seen(clip, at.Y, at.Height)) SensorChart.Paint(g, at, now, v, End(v), span, c, back, rise.Value, mouse);
                }
                y += at.Height + Ui.Px(14);
            }

            // таблица
            var cols = MakeCols(width, names);
            var plain = from.Items.Where(i => !Sensors.IsCore(i)).ToList();
            if (draw) rows.Clear();
            if (draw && y > end) { for (int i = 0; i < plain.Count; i++) rows.Add(new KeyValuePair<string, Rectangle>(plain[i].Key, new Rectangle(Ui.Px(8), y + Ui.Px(26) + i * RowH, width - Ui.Px(16), RowH))); return 0; }
            if (plain.Count > 0)
            {
                int hh = Ui.Px(26);
                if (draw && Seen(clip, y, hh))
                {
                    string[] heads = { "Сейчас", "Минимум", "Максимум", "Среднее" };
                    TextRenderer.DrawText(g, Lang.T("Датчик"), Theme.Small, new Rectangle(cols.NameX, y, cols.NameW, hh), Theme.TextDim, back, SensorLook.Line);
                    for (int i = 0; i < 4; i++) TextRenderer.DrawText(g, Lang.T(heads[i]), Theme.Small, new Rectangle(cols.NumX[i], y, (i == 0 ? cols.NowW : cols.NumW) - Ui.Px(2), hh), Theme.TextDim, back, SensorLook.Line | TextFormatFlags.Right);
                    if (cols.GraphW > 0) TextRenderer.DrawText(g, Lang.T("За минуту"), Theme.Small, new Rectangle(cols.GraphX, y, cols.GraphW, hh), Theme.TextDim, back, SensorLook.Line);
                }
                y += hh;
                foreach (var it in plain)
                {
                    var r = new Rectangle(Ui.Px(8), y, width - Ui.Px(16), RowH);
                    if (draw) rows.Add(new KeyValuePair<string, Rectangle>(it.Key, r));
                    if (draw && Seen(clip, y, RowH)) PaintRow(g, cols, it, r, it == now, c);
                    y += RowH;
                }
                y += Ui.Px(12);
            }

            if (y > end) return 0;
            var cores = from.Items.Where(Sensors.IsCore).ToList();
            if (cores.Count > 0) y = PaintCores(g, cores, width, y, clip, c) + Ui.Px(14);

            if (from.Facts.Count > 0)
            {
                if (draw) using (var pen = new Pen(Theme.Blend(back, Color.White, 0.08f))) g.DrawLine(pen, Pad, y, width - Pad, y);
                y += Ui.Px(16);
                y += FactGrid.Paint(draw && Seen(clip, y, Ui.Px(2000)) ? g : null, from.Facts, Pad, y, inner, back) + Ui.Px(4);
            }
            foreach (var n in from.Notes)
            {
                string text = TextWrap.Wrap(Lang.T(n), Theme.Small, inner - Ui.Px(26));
                int h = TextWrap.Measure(text, Theme.Small).Height;
                if (draw && Seen(clip, y, h))
                {
                    Draw.Glyph(g, Glyph.Info, Theme.IconsSmall, new Rectangle(Pad, y, Ui.Px(16), Theme.Small.Height), Theme.TextDim, back);
                    TextWrap.Draw(g, text, Theme.Small, new Rectangle(Pad + Ui.Px(26), y, inner, h), Theme.TextSecondary, back);
                }
                y += h + Ui.Px(10);
            }
            return y + Ui.Px(8) - y0;
        }

        // Какое время у правого края графика. Когда он едет, край отстаёт на один замер: новый отрезок появляется плавно, а не прыжком
        int End(SensorView v)
        {
            int n = v.Points.Length;
            if (n == 0) return Environment.TickCount;
            int last = v.Points[n - 1].At;
            if (!Flows || n < 2) return last;
            int step = Math.Max(500, Math.Min(3500, unchecked(last - v.Points[n - 2].At))) + 150, now = unchecked(Environment.TickCount - step);
            return unchecked(now - last) < 0 ? now : last;
        }

        // Кнопки «1 мин» и «10 мин» справа. Ответ — где начинается левая
        int PaintSpans(Graphics g, int y, int width, Color back, Color c)
        {
            int x = width - Pad, h = Ui.Px(28);
            for (int i = 1; i >= 0; i--)
            {
                string s = Lang.F("{0} мин", i == 0 ? 1 : SensorStats.KeepMs / 60000);
                int w = SensorLook.Width(s, Theme.Small) + Ui.Px(22);
                x -= w;
                spans[i] = new Rectangle(x, y, w, h);
                bool on = span == Minute == (i == 0), hot = hover == i.ToString();
                Color fill = on ? Theme.Blend(back, c, 0.24f) : Theme.Blend(back, Color.White, hot ? 0.09f : 0.04f);
                Draw.Box(g, spans[i], fill, h / 2f);
                TextRenderer.DrawText(g, s, Theme.Small, spans[i], on ? Theme.Text : Theme.TextSecondary, fill, SensorLook.Line | TextFormatFlags.HorizontalCenter);
                x -= Ui.Px(6);
            }
            return spans[0].X;
        }

        void PaintRow(Graphics g, Cols cols, Sensor it, Rectangle r, bool on, Color c)
        {
            Color back = on ? Theme.Blend(Back, c, 0.13f) : hover == it.Key ? Theme.Blend(Back, Color.White, 0.05f) : Back;
            if (back != Back) Draw.Box(g, r, back, Ui.Px(6));
            if (on) Draw.Box(g, new RectangleF(r.X, r.Y + Ui.Px(9), Ui.Px(3) + 1, r.Height - Ui.Px(18)), c, Ui.Px(1.5));
            TextRenderer.DrawText(g, Lang.T(it.Name), Theme.Body, new Rectangle(cols.NameX, r.Y, cols.NameW, r.Height), on ? Theme.Text : Theme.TextSecondary, back, SensorLook.Line);
            SensorView v;
            if (!views.TryGetValue(it.Key, out v)) v = new SensorView();
            SensorLook.Number(g, it, Theme.Semibold, new Rectangle(cols.NumX[0], r.Y, cols.NowW - Ui.Px(2), r.Height), back, true);
            double[] rest = { v.Min, v.Max, v.Avg };
            for (int i = 0; i < 3; i++) TextRenderer.DrawText(g, SensorFmt.Num(rest[i], it.Decimals, ""), Theme.Body, new Rectangle(cols.NumX[i + 1], r.Y, cols.NumW - Ui.Px(2), r.Height), Theme.TextDim, back, SensorLook.Line | TextFormatFlags.Right);
            if (cols.GraphW > 0) SensorChart.Spark(g, new Rectangle(cols.GraphX, r.Y + Ui.Px(6), cols.GraphW, r.Height - Ui.Px(12)), it, v, Minute, c, back);
        }

        // Ядра процессора плитками: номер, загрузка и график за минуту
        int PaintCores(Graphics g, List<Sensor> cores, int width, int y, Rectangle clip, Color c)
        {
            int inner = width - Pad * 2, gap = Ui.Px(8), h = Ui.Px(66);
            int most = Math.Max(2, Math.Min(cores.Count >= 20 ? 10 : 8, (inner + gap) / Ui.Px(112))), lines = (cores.Count + most - 1) / most;
            int cols = (cores.Count + lines - 1) / lines, w = (inner - gap * (cols - 1)) / cols;   // строк — как можно меньше, и все почти полные
            for (int i = 0; i < cores.Count; i++)
            {
                var r = new Rectangle(Pad + i % cols * (w + gap), y + i / cols * (h + gap), w, h);
                if (g == null || !Seen(clip, r.Y, r.Height)) continue;
                var it = cores[i];
                Color tile = Theme.Blend(Back, Color.White, 0.045f);
                Draw.Box(g, r, tile, Ui.Px(6));
                int pad = Ui.Px(10);
                TextRenderer.DrawText(g, Lang.T(it.Name), Theme.Small, new Rectangle(r.X + pad, r.Y + Ui.Px(6), w - pad * 2, Ui.Px(20)), Theme.TextDim, tile, SensorLook.Line);
                SensorLook.Number(g, it, Theme.Semibold, new Rectangle(r.X + pad, r.Y + Ui.Px(6), w - pad * 2, Ui.Px(20)), tile, true);
                SensorView v;
                if (views.TryGetValue(it.Key, out v)) SensorChart.Spark(g, new Rectangle(r.X + pad, r.Y + Ui.Px(31), w - pad * 2, h - Ui.Px(40)), it, v, Minute, c, tile);
            }
            return y + (cores.Count + cols - 1) / cols * (h + gap) - gap;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            var all = new Rectangle(0, 0, Width, Height);
            Draw.Box(g, all, Back, Ui.Px(8), Theme.Stroke);
            if (Most <= 0) { Walk(g, Width, 0, e.ClipRectangle); return; }
            var state = g.Save();
            g.SetClip(new Rectangle(1, 1, Width - 2, Height - 2), CombineMode.Intersect);
            Walk(g, Width, -(int)Math.Round(Offset), e.ClipRectangle);
            PaintEdges(g, new Rectangle(1, 1, Width - 2, Height - 2), Back);
            g.Restore(state);
            using (var p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Ui.Px(8))) using (var pen = new Pen(Theme.Stroke)) { g.SmoothingMode = SmoothingMode.AntiAlias; g.DrawPath(pen, p); }
            PaintBar(g);
        }

        // ---------- мышь и клавиши
        string Hit(Point p)
        {
            if (OnBar(p.X)) return null;
            for (int i = 0; i < 2; i++) if (spans[i].Contains(p)) return i.ToString();
            foreach (var r in rows) if (r.Value.Contains(p)) return r.Key;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            string h = Hit(e.Location);
            int m = chart.Contains(e.Location) && !OnBar(e.X) ? e.X : -1;
            if (h != hover) { hover = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
            if (m != mouse) { mouse = m; Invalidate(chart); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { hover = null; mouse = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            string h = e.Button == MouseButtons.Left ? Hit(e.Location) : null;
            if (h == "0" || h == "1") Span(h == "0" ? Minute : SensorStats.KeepMs);
            else if (h != null) Chart(h);
            base.OnMouseClick(e);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            // вверх и вниз — по строкам таблицы: график показывает выбранную
            int step = e.KeyCode == Keys.Down ? 1 : e.KeyCode == Keys.Up ? -1 : 0;
            var now = Charted;
            var keys = from.Items.Where(i => !Sensors.IsCore(i)).Select(i => i.Key).ToList();
            int to = now == null ? -1 : keys.IndexOf(now.Key) + step;
            if (step == 0) { base.OnKeyDown(e); return; }
            if (to >= 0 && to < keys.Count) Chart(keys[to]);
            e.Handled = true;
        }

        // ---------- для проверки
        internal string ChartedForTest { get { var s = Charted; return s == null ? null : s.Key; } }
        internal void ScrollForTest(int y) { Scroll(y, 0); }
        internal void SpanForTest(int ms) { Span(ms); }
        internal void MouseForTest(int x, int y) { OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, x, y, 0)); }
        internal Rectangle ChartForTest { get { return chart; } }
        internal IEnumerable<KeyValuePair<string, Rectangle>> RowsForTest { get { return rows; } }
    }

    // Плитки и подробности вместе. Раздел программы и отдельное окно ставят их по-своему, а данные получают одинаково
    class SensorBoard
    {
        public readonly SensorTiles Tiles;
        public readonly SensorDetails Details = new SensorDetails();
        public Action Changed;                           // выбрали другое устройство: у подробностей другая высота
        List<SensorGroup> groups = new List<SensorGroup>();
        SensorStats stats = Sensors.Live;

        public SensorBoard(bool column)
        {
            Tiles = new SensorTiles(column) { Selected = AppSettings.GetString("SensorsDevice") ?? "gpu" };
            Tiles.Picked += delegate(string kind)
            {
                ShowDetails();
                if (!Program.TestRun) AppSettings.SetString("SensorsDevice", kind);   // откроется то же устройство
                if (Changed != null) Changed();
            };
        }

        public void Feed(List<SensorGroup> now, SensorStats from)
        {
            groups = now;
            stats = from;
            Tiles.Feed(now, from);
            ShowDetails();
        }

        void ShowDetails()
        {
            var g = groups.FirstOrDefault(x => x.Kind == Tiles.Selected);
            if (g != null) Details.Feed(g, stats);
        }
    }

    // Сведения сеткой: бледное название, под ним значение. Длинное значение занимает два места или больше
    static class FactGrid
    {
        // g == null — только посчитать высоту
        public static int Paint(Graphics g, List<Fact> facts, int x0, int y0, int width, Color back)
        {
            int cols = Math.Max(1, Math.Min(4, width / Ui.Px(170))), cell = width / cols, h = Theme.Small.Height + Theme.Body.Height + Ui.Px(18), at = 0, y = y0;
            foreach (var f in facts)
            {
                string name = Lang.T(f.Name), text = Lang.T(f.Text);
                int mark = f.State.HasValue ? Ui.Px(22) : 0;
                int need = Math.Max(SensorLook.Width(name, Theme.Small), SensorLook.Width(text, Theme.Body) + mark) + Ui.Px(12), take = Math.Min(cols, (need + cell - 1) / cell);
                if (at + take > cols) { at = 0; y += h; }
                if (g != null)
                {
                    var r = new Rectangle(x0 + at * cell, y, take * cell - Ui.Px(10), Theme.Small.Height + 2);
                    TextRenderer.DrawText(g, name, Theme.Small, r, Theme.TextDim, back, SensorLook.Line);
                    int ty = y + Theme.Small.Height + Ui.Px(2);
                    if (f.State.HasValue) CheckMark.Paint(g, f.State == Outcome.Good ? "ok" : f.State == Outcome.Partly ? "warn" : "bad", new Rectangle(r.X, ty + (Theme.Body.Height - Ui.Px(16)) / 2, Ui.Px(16), Ui.Px(16)), Theme.Text, back);
                    TextRenderer.DrawText(g, text, Theme.Body, new Rectangle(r.X + mark, ty, r.Width - mark, Theme.Body.Height + 2), Theme.Text, back, SensorLook.Line);
                }
                at += take;
            }
            return facts.Count == 0 ? 0 : y + h - y0;
        }
    }
}
