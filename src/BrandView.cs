using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Мягкое сияние цветами значка: три пятна плавают, каждое по своему кругу. Пятно — произведение двух кривых, по ширине и
    // по высоте, поэтому на точку хватает умножения. Дробная часть цвета не отбрасывается, а рассеивается узором по соседним
    // точкам: иначе на тёмном фоне видны полосы
    sealed class Glow : IDisposable
    {
        public static readonly Color Dark = Ui.Hex("#10151D"), Teal = Ui.Hex("#1FC8A8"), Blue = Ui.Hex("#2F6FED"), Violet = Ui.Hex("#5B4BE0");
        static readonly float[] Scatter = new[] { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 }.Select(v => (v + 0.5f) / 16).ToArray();

        Bitmap bmp;
        float phase, power;      // при каких они нарисована картинка
        public Color One = Teal, Two = Blue, Three = Violet;   // цвета пятен
        Color one, two, three;   // какими они были на картинке

        public void Dispose() { if (bmp != null) bmp.Dispose(); bmp = null; }

        // Карточка r, залитая сиянием. t — куда пятна уплыли, strength — насколько они яркие
        public void Fill(Graphics g, Rectangle r, float t, float strength)
        {
            if (r.Width < 2 || r.Height < 2) return;   // страницу ещё не разложили
            Render(r.Width, r.Height, t, strength);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Ui.Px(8)))
            {
                using (var brush = new TextureBrush(bmp, WrapMode.Clamp)) { brush.TranslateTransform(r.X, r.Y); g.FillPath(brush, path); }
                using (var pen = new Pen(Color.FromArgb(34, 255, 255, 255))) g.DrawPath(pen, path);
            }
        }

        void Render(int w, int h, float t, float strength)
        {
            if (bmp != null && bmp.Width == w && bmp.Height == h && phase == t && power == strength && one == One && two == Two && three == Three) return;
            phase = t;
            power = strength;
            one = One; two = Two; three = Three;
            if (bmp == null || bmp.Width != w || bmp.Height != h) { Dispose(); bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb); }
            var spots = new[] {
                Spot(0.50f, 0.18 + 0.20 * Math.Sin(t * 1.1), 0.10 + 0.10 * Math.Cos(t * 0.9), w, h),
                Spot(0.62f, 0.88 + 0.16 * Math.Cos(t * 0.8), 0.46 + 0.14 * Math.Sin(t * 1.2), w, h),
                Spot(0.42f, 0.30 + 0.22 * Math.Cos(t * 0.7 + 2), 0.98 + 0.08 * Math.Sin(t + 1), w, h)
            };
            var line = new int[w];
            var d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            for (int y = 0; y < h; y++)
            {
                float a = spots[0][w + y], b = spots[1][w + y], c = spots[2][w + y];
                for (int x = 0; x < w; x++)
                {
                    float i = a * spots[0][x], j = b * spots[1][x], k = c * spots[2][x], add = Scatter[(y & 3) * 4 + (x & 3)];
                    line[x] = (int)(Dark.R + i * (one.R - Dark.R) + j * (two.R - Dark.R) + k * (three.R - Dark.R) + add) << 16
                            | (int)(Dark.G + i * (one.G - Dark.G) + j * (two.G - Dark.G) + k * (three.G - Dark.G) + add) << 8
                            | (int)(Dark.B + i * (one.B - Dark.B) + j * (two.B - Dark.B) + k * (three.B - Dark.B) + add);
                }
                Marshal.Copy(line, 0, new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), w);
            }
            bmp.UnlockBits(d);
        }

        // Две кривые пятна подряд: сначала по ширине, потом по высоте (с яркостью)
        float[] Spot(float strength, double x, double y, int w, int h)
        {
            var f = new float[w + h];
            for (int i = 0; i < w; i++) f[i] = (float)Math.Exp(-Math.Pow((i / (double)w - x) / 0.62, 2));
            for (int i = 0; i < h; i++) f[w + i] = (float)Math.Exp(-Math.Pow((i / (double)h - y) / 0.30, 2)) * strength * power;
            return f;
        }
    }

    // Общее для окон установки и обновления. Слева — карточка программы: пока идёт работа, вокруг значка бежит кольцо.
    // Справа — страницы: первая и политика у каждого окна свои, а ход работы и итог рисуются здесь
    abstract class BrandView : FlowView
    {
        public enum Page { Ask, Policy, Work }

        static readonly string[] Promises = { "Всё можно вернуть как было", "Без рекламы и телеметрии", "Открытый код, GPL-3.0" };

        readonly string version;                         // версия под названием программы
        readonly Color accent = Theme.BrandAccent;
        protected readonly Color ink;                    // он же, но для тонких линий и мелких значков
        readonly Bitmap icon;
        readonly Font nameFont;
        protected Rectangle area;                        // правая половина

        Page page = Page.Ask;
        Bitmap before, after;                            // снимки прежней и новой страницы, пока одна сменяет другую
        int way = 1;                                     // куда они едут: 1 — вперёд, -1 — назад
        readonly Tween[] intro = { new Tween(0), new Tween(0), new Tween(0), new Tween(0), new Tween(0) };   // карточка слева и блоки справа
        readonly Tween swap = new Tween(1);

        bool working, finished;
        Outcome outcome;
        string doneTitle = "", doneText = "", note = "";
        readonly Tween result = new Tween(0), ring = new Tween(0), progress = new Tween(0);

        readonly Tween flow = new Tween(0), power = new Tween(0.75f);   // как быстро плывёт сияние и насколько оно яркое
        readonly Glow glow = new Glow();
        int last;
        bool resumed;                                    // окно продолжает то, что начала прежняя версия программы
        public float Phase;                              // куда уплыло сияние

        protected BrandView(string version)
        {
            this.version = version;
            ink = Theme.InkFor(accent, Theme.Card, Theme.Text);
            try { icon = BigIcon(Ui.Px(88)); } catch { }
            for (float size = 16; ; size -= 0.5f)   // название программы — в одну строку, какой бы ни был язык
            {
                nameFont = new Font(Theme.FontTitle, size);
                if (size <= 11 || TextWrap.Measure(Lang.T(Install.AppName), nameFont).Width <= BrandWidth - Ui.Px(28)) break;
                nameFont.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Drop(); glow.Dispose(); if (icon != null) icon.Dispose(); nameFont.Dispose(); }
            base.Dispose(disposing);
        }

        void Drop()
        {
            if (before != null) before.Dispose();
            if (after != null) after.Dispose();
            before = after = null;
        }

        // ---------- что добавляет само окно
        protected abstract void DrawPage(Graphics g, Page p);        // первая страница и политика
        protected abstract Control[] On(Page p);                     // кнопки и переключатели страницы
        protected abstract Rectangle[] Blocks { get; }               // блоки первой страницы (до четырёх): при открытии появляются по очереди
        protected abstract string WorkTitle { get; }                 // над шагами, пока идёт работа (уже на языке программы)
        protected abstract string WorkText { get; }                  // под ним: папка или пояснение, тоже уже переведённое

        public override Color Accent { get { return accent; } }
        public Page Now { get { return page; } }
        protected bool Resting { get { return before == null; } }    // страница стоит на месте: ни появления, ни смены

        public override bool Moving
        {
            get
            {
                return (working && !finished) || flow.Value > 0 || (steps != null && steps.Running) || intro.Concat(new[] { swap, result, ring, progress, power }).Any(t => t.Running);
            }
        }

        // ---------- раскладка
        static int Edge { get { return Ui.Px(16); } }
        static int BrandWidth { get { return Ui.Px(248); } }

        // Правая половина окна и высота, при которой карточке слева хватает места под значок, название и обещания
        protected static Rectangle RightHalf(int width) { int x = Edge + BrandWidth + Ui.Px(24); return new Rectangle(x, 0, width - x - Ui.Px(24), 0); }
        protected static int Least(bool compact) { return Ui.Px(compact ? 330 : 390); }

        // ---------- движение
        // Открытие: слева проступает карточка программы, справа блоки по очереди поднимаются на свои места
        public override void Intro()
        {
            shown = true;
            last = Motion.Now;
            Drop();
            if (resumed) foreach (var t in intro) t.To(1, 0);   // то же окно стоит на том же месте: появляться нечему
            else
            {
                before = PageShot();
                for (int i = 0; i < intro.Length; i++) { intro[i].To(0, 0); intro[i].To(1, 400, i == 0 ? 0 : 60 + i * 55); }
                Drift(1);
                if (page != Page.Work) Drift(0);
            }
            Settle();
        }

        // Сияние плывёт, пока идёт работа, а в покое останавливается: неподвижное окно ничего не рисует и не тратит
        void Drift(int speed)
        {
            flow.To(speed, speed > 0 ? 0 : 1800);
            power.To(speed > 0 ? 1 : 0.75f, speed > 0 ? 500 : 1800);
        }

        public override void Settle()
        {
            int now = Motion.Now;
            Phase += Math.Max(0, now - last) / 1000f * flow.Value;
            last = now;
            if (!swap.Running && !intro.Any(t => t.Running)) Drop();
            foreach (var p in new[] { Page.Ask, Page.Policy })
                foreach (var c in On(p))
                {
                    bool on = shown && before == null && p == page;
                    if (c.Visible == on) continue;
                    c.Visible = on;
                    if (on && c is ScrollCard) c.Focus();   // листать можно сразу: колесом и клавишами
                }
        }

        // Страница сменяется другой: прежняя уезжает и гаснет, новая приезжает с той же стороны
        public virtual void Go(Page next)
        {
            Drop();
            before = PageShot();
            way = next > page ? 1 : -1;
            page = next;
            foreach (var c in On(Page.Ask).Concat(On(Page.Policy))) c.Visible = false;
            if (next != Page.Work) after = PageShot();   // на них ничего не движется, хватит одного снимка
            if (next == Page.Ask) { if (working && !finished) Drift(0); working = false; ring.To(0, 250); }
            swap.To(0, 0);
            swap.To(1, 380);
            Wake();
        }

        Bitmap PageShot()
        {
            if (page == Page.Work) return Snapshot(DrawWork);
            return Snapshot(g => DrawPage(g, page), On(page));
        }

        // ---------- ход работы
        public void ShowWork(string[] names)
        {
            Begin(names, 0);
            if (page != Page.Work) Go(Page.Work);
            ring.To(1, 300);
            Wake();
        }

        // Окно сразу открывается на ходе работы. done — столько первых шагов уже сделала прежняя версия программы
        public void OpenAtWork(string[] names, int done)
        {
            page = Page.Work;
            resumed = done > 0;
            Begin(names, done);
            if (resumed) progress.To(At(done, 0.8), 0);   // прежнее окно довело кольцо досюда
            ring.To(1, resumed ? 0 : 300);
        }

        void Begin(string[] names, int done)
        {
            steps = new StepList(names, done);
            working = true;
            finished = false;
            note = "";
            result.To(0, 0);
            progress.To(At(done, 0), 0);
            Drift(1);
        }

        // Где кольцо, когда сделана доля part (0..1) шага i. Обычно шаги равны
        protected virtual float At(int i, double part) { return (float)((i + part) / steps.Count); }

        // Кольцо доходит почти до конца шага сразу, а остаток — когда шаг закончился
        public override void StepBegan(int i)
        {
            base.StepBegan(i);
            if (i >= 0 && i < steps.Count) progress.To(At(i, 0.8), 900);
        }

        // Шаг сам знает, сколько сделано: кольцо идёт за ним
        public void StepPart(int i, double part) { progress.To(At(i, part), 250); }

        public void Finish(Outcome o, string title, string text, string remark)
        {
            outcome = o;
            if (o == Outcome.Failed) steps.Stop(); else { StepBegan(steps.Count); progress.To(1, 350); }
            doneTitle = title;
            doneText = TextWrap.Wrap(Lang.T(text), Theme.Body, area.Width);
            note = string.IsNullOrEmpty(remark) ? "" : Draw.NoteText(remark, area.Width);
            finished = true;
            result.To(1, 620);
            Drift(0);
            Wake();
        }

        // ---------- рисование
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            if (!shown) return;
            DrawBrand(g);
            if (before == null) { if (page == Page.Work) DrawWork(g); else DrawPage(g, page); return; }
            var all = new Rectangle(area.X - Ui.Px(12), 0, Width - area.X + Ui.Px(12), Height);
            g.SetClip(all);
            if (intro.Any(t => t.Running))
            {
                var blocks = page == Page.Work ? new[] { all } : Blocks;
                var shot = page == Page.Work ? PageShot() : before;   // на ходе работы что-то движется и во время появления
                for (int i = 0; i < blocks.Length; i++) if (blocks[i].Width > 0) Draw.Faded(g, shot, blocks[i], 0, (int)((1 - intro[i + 1].Value) * Ui.Px(32)), intro[i + 1].Value);
                if (shot != before) shot.Dispose();
            }
            else
            {
                float v = swap.Value;
                Draw.Faded(g, before, all, -way * (int)(v * Ui.Px(24)), 0, 1 - v / 0.5f);
                var next = after ?? PageShot();
                Draw.Faded(g, next, all, way * (int)((1 - v) * Ui.Px(28)), 0, (v - 0.25f) / 0.75f);
                if (next != after) next.Dispose();
            }
            g.ResetClip();
        }

        // Ход работы и итог: заголовок, шаги и, если есть, примечание — посередине высоты
        void DrawWork(Graphics g)
        {
            float v = result.Part, seen = result.Value;
            int titleH = Theme.Title.Height, line = Theme.Body.Height, textH = line + (int)((Math.Max(line, TextWrap.Measure(doneText, Theme.Body).Height) - line) * seen);
            int noteH = note.Length == 0 ? 0 : Draw.NoteHeight(note);
            int all = titleH + Ui.Px(4) + textH + Ui.Px(18) + steps.Height + (int)((noteH > 0 ? noteH + Ui.Px(8) : 0) * seen);
            int y = Math.Max(Ui.Px(20), (Height - all) / 2);

            // подпись сменяется: старая гаснет, новая загорается
            bool old = !finished || v < 0.4f;
            float shade = !finished ? 0 : old ? v / 0.4f : 1 - (v - 0.4f) / 0.6f;
            const TextFormatFlags one = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
            TextRenderer.DrawText(g, old ? WorkTitle : Lang.T(doneTitle), Theme.Title, new Rectangle(area.X - Ui.Px(1), y, area.Width, titleH), Theme.Blend(Theme.Text, Theme.Bg, shade), Theme.Bg, one);
            y += titleH + Ui.Px(4);
            Color under = Theme.Blend(Theme.TextSecondary, Theme.Bg, shade);
            if (old) TextRenderer.DrawText(g, WorkText, Theme.Body, new Rectangle(area.X, y, area.Width, line + 2), under, Theme.Bg, TextWrap.Flags | TextFormatFlags.SingleLine | TextFormatFlags.PathEllipsis);
            else TextWrap.Draw(g, doneText, Theme.Body, new Rectangle(area.X, y, area.Width, textH), under, Theme.Bg);
            y += textH + Ui.Px(18);
            var card = new Rectangle(area.X, y, area.Width, steps.Height);
            steps.Paint(g, card, ink);
            bool bad = outcome == Outcome.Failed;
            if (noteH > 0 && seen > 0.02f) Draw.Note(g, new Rectangle(card.X, card.Bottom + Ui.Px(8), card.Width, noteH), note, bad ? "\uE711" : "\uE7BA", Draw.For(outcome), bad ? Draw.RedBack : Draw.YellowBack, seen);
        }

        // ---------- карточка программы слева
        void DrawBrand(Graphics g)
        {
            var r = new Rectangle(Edge, Edge, BrandWidth, Math.Max(Ui.Px(120), Height - Edge * 2));
            float seen = intro[0].Value;
            glow.Fill(g, r, Phase, power.Value);

            // значок, вокруг него — кольцо, а в конце в углу — кружок с итогом
            float cx = r.X + r.Width / 2f, cy = r.Y + Ui.Px(96), half = Ui.Px(64), thick = Ui.Px(4), about = ring.Value;
            if (icon != null)
            {
                float s = icon.Width * (0.82f + 0.18f * seen);
                if (seen >= 1) g.DrawImage(icon, (int)(cx - icon.Width / 2f), (int)(cy - icon.Height / 2f), icon.Width, icon.Height);
                else { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(icon, cx - s / 2, cy - s / 2, s, s); }
            }
            if (about > 0)
            {
                var c = new RectangleF(cx - half, cy - half, half * 2, half * 2);
                int a = (int)(255 * about);
                float done = finished ? result.Part : 0;
                using (var pen = new Pen(Color.FromArgb(a * 30 / 255, 255, 255, 255), thick)) g.DrawEllipse(pen, c);
                float sweep = 360 * progress.Value;
                if (sweep > 0.5f)
                    using (var brush = new LinearGradientBrush(RectangleF.Inflate(c, thick, thick), Color.FromArgb(a, Theme.Blend(Glow.Teal, Draw.For(outcome), done)), Color.FromArgb(a, Theme.Blend(Ui.Hex("#5B96FF"), Draw.For(outcome), done)), 45f))
                    using (var pen = new Pen(brush, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, c, -90, Math.Min(359.9f, sweep));
                if (finished)
                {
                    float size = Ui.Px(34) * about, at = Ui.Px(36);
                    var badge = new RectangleF(cx + at - size / 2, cy + at - size / 2, size, size);
                    float rim = Math.Min(1, done / 0.3f), cut = size / 2 * (1 - rim) - Ui.Px(3) * rim;
                    using (var b = new SolidBrush(Glow.Dark)) g.FillEllipse(b, RectangleF.Inflate(badge, -cut, -cut));
                    Draw.Result(g, badge, done, outcome);
                }
            }

            const TextFormatFlags mid = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            int y = (int)cy + Ui.Px(78);
            TextRenderer.DrawText(g, Lang.T(Install.AppName), nameFont, new Rectangle(r.X, y, r.Width, nameFont.Height), Color.White, mid);
            y += nameFont.Height + Ui.Px(2);
            TextRenderer.DrawText(g, Lang.F("Версия {0}", version), Theme.Small, new Rectangle(r.X, y, r.Width, Theme.Small.Height), Ui.Hex("#C6D0DC"), mid);

            int row = Ui.Px(24), py = r.Bottom - Ui.Px(16) - row * Promises.Length, width = Promises.Max(p => TextWrap.Measure(Lang.T(p), Theme.Small).Width) + Ui.Px(24), px = r.X + (r.Width - width) / 2;
            if (py > y + Theme.Small.Height + Ui.Px(8))
                for (int i = 0; i < Promises.Length; i++)
                {
                    TextRenderer.DrawText(g, "\uE73E", Theme.IconsSmall, new Rectangle(px - Ui.Px(2), py + i * row, Ui.Px(20), row), Ui.Hex("#5FE3C8"), mid | TextFormatFlags.NoPadding);
                    TextRenderer.DrawText(g, Lang.T(Promises[i]), Theme.Small, new Rectangle(px + Ui.Px(24), py + i * row, r.Right - px - Ui.Px(24), row), Ui.Hex("#DCE4EE"), TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }

            if (seen < 1) using (var b = new SolidBrush(Color.FromArgb((int)(255 * (1 - seen)), Theme.Bg))) g.FillRectangle(b, r);
        }

        // Значок крупно. Картинка 256×256 лежит в файле значка как PNG, а класс Icon такую не читает — достаём её сами
        static Bitmap BigIcon(int size)
        {
            byte[] ico;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("GameOptimizer.ico"))
            using (var ms = new MemoryStream()) { s.CopyTo(ms); ico = ms.ToArray(); }
            for (int i = 0; i < BitConverter.ToUInt16(ico, 4); i++)
            {
                int len = BitConverter.ToInt32(ico, 6 + i * 16 + 8), at = BitConverter.ToInt32(ico, 6 + i * 16 + 12);
                if (ico[at] != 0x89 || ico[at + 1] != 'P') continue;
                var bmp = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
                using (var ms = new MemoryStream(ico, at, len))
                using (var big = Image.FromStream(ms))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(big, new Rectangle(0, 0, size, size));
                }
                return bmp;
            }
            using (var small = AppIcon.Load(size)) return small.ToBitmap();
        }
    }

    // Карточка с длинным текстом: абзацы со значками или точками
    class ScrollCard : ScrollView
    {
        sealed class Part { public string Icon, Text; public int Top, Height; }

        readonly string[] icons, lines;
        public Color Ink = Theme.AccentInk;              // цвет значков и точек
        readonly List<Part> parts = new List<Part>();
        int full;                                        // высота текста

        // lines — абзацы на языке программы, icons — значок к каждому; null — просто точки
        public ScrollCard(string[] icons, string[] lines)
        {
            this.icons = icons;
            this.lines = lines;
            AccessibleRole = AccessibleRole.StaticText;
            AccessibleName = string.Join("\n\n", lines);
        }

        protected override int Full { get { return full; } }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            full = Split(Width, parts);
            Clamp();
        }

        // Какой высоты карточка, если весь текст виден сразу
        public int FullHeight(int width) { return Split(width, new List<Part>()); }

        // Где начинается текст и сколько места между абзацами
        int Indent { get { return Ui.Px(icons == null ? 34 : 52); } }
        int Gap { get { return Ui.Px(icons == null ? 9 : 14); } }

        // Разложить абзацы по ширине; возвращает высоту всего текста
        int Split(int width, List<Part> to)
        {
            to.Clear();
            int y = Ui.Px(14), w = width - Indent - Ui.Px(26);
            if (w < Ui.Px(80)) return 0;
            for (int i = 0; i < lines.Length; i++)
            {
                var p = new Part { Icon = icons == null ? null : icons[i], Text = TextWrap.Wrap(lines[i], Theme.Body, w), Top = y };
                p.Height = TextWrap.Measure(p.Text, Theme.Body).Height;
                to.Add(p);
                y += p.Height + Gap;
            }
            return y - Gap + Ui.Px(14);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            Draw.Card(g, ClientRectangle);
            int y0 = -(int)Math.Round(Offset);
            foreach (var p in parts)
            {
                int y = y0 + p.Top;
                if (y + p.Height < 0 || y > Height) continue;
                if (p.Icon != null) Draw.Glyph(g, p.Icon, Theme.Icons, new Rectangle(Ui.Px(14), y, Ui.Px(26), Theme.Body.Height), Ink, Theme.Card);
                else Draw.Box(g, new RectangleF(Ui.Px(17), y + (Theme.Body.Height - Ui.Px(5)) / 2f, Ui.Px(5), Ui.Px(5)), Ink, Ui.Px(2.5));
                TextWrap.Draw(g, p.Text, Theme.Body, new Rectangle(Indent, y, Width - Indent - Ui.Px(20), p.Height), Theme.TextSecondary, Theme.Card);
            }
            PaintEdges(g, new Rectangle(1, 0, Width - Ui.Px(16), Height), Theme.Card);
            using (var p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Ui.Px(8))) using (var pen = new Pen(Theme.Stroke)) g.DrawPath(pen, p);
            PaintBar(g);
            if (Focused && ShowFocusCues) using (var p = Theme.Round(new RectangleF(1.5f, 1.5f, Width - 3, Height - 3), Ui.Px(8))) using (var pen = new Pen(Theme.Text, Ui.Px(1.5))) g.DrawPath(pen, p);
        }
    }
}
