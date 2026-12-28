using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Окно проверки компьютера и результатов всех кнопок. Слева карточка с итогом: кольцо, вывод словами и счётчики.
    // Справа разделы карточками, как в «Параметрах» Windows 11: нажми на карточку, и она раскроется

    // Знаки у строк: галочка, треугольник, крестик, лампочка или просто точка
    static class CheckMark
    {
        public static Color For(string kind, Color ink)
        {
            switch (kind)
            {
                case "ok": return Draw.Green;
                case "warn": return Draw.Yellow;
                case "bad": return Draw.Red;
                case "tip": return ink;
                case "dim": return Theme.TextDim;
                default: return Theme.TextSecondary;
            }
        }

        // back — цвет под знаком; seen — насколько знак уже виден
        public static void Paint(Graphics g, string kind, Rectangle r, Color ink, Color back, float seen = 1)
        {
            Color c = Theme.Blend(back, For(kind, ink), seen);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (kind == "ok") Motion.DrawTick(g, RectangleF.Inflate(new RectangleF(r.X, r.Y, r.Width, r.Height), Ui.Px(1), Ui.Px(1)), 1, c, Ui.Px(2));
            else if (kind == "warn" || kind == "bad" || kind == "tip") Draw.Glyph(g, kind == "warn" ? "\uE7BA" : kind == "bad" ? "\uE711" : Glyph2.Bulb, Theme.IconsSmall, r, c, back);
            else
            {
                float d = Ui.Px(5);
                using (var b = new SolidBrush(c)) g.FillEllipse(b, r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
            }
        }
    }

    // Карточка слева. Счётчик можно нажать: справа останутся только такие строки
    class CheckHero : Control
    {
        public static readonly string[] Kinds = { "ok", "warn", "bad", "tip" };
        static readonly string[] Names = { "В порядке", "Замечания", "Проблемы", "Советы" };
        // Цвета сияния: замечания — янтарные, проблемы — красные, всё хорошо — как у значка программы
        static readonly Color[] Calm = { Glow.Teal, Glow.Blue, Glow.Violet }, Amber = { Ui.Hex("#D9971C"), Ui.Hex("#B4541A"), Ui.Hex("#5B4BE0") }, Alarm = { Ui.Hex("#D8485C"), Ui.Hex("#A3244A"), Ui.Hex("#5B4BE0") };

        readonly Glow glow = new Glow();
        readonly Tween turn = new Tween(0), mark = new Tween(0), work = new Tween(0), power = new Tween(0.75f), flow = new Tween(0), seen = new Tween(0), tint = new Tween(0);
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer { Interval = 15 };
        readonly Font big = new Font(Theme.FontTitle, 16f), glyphs = new Font(Theme.FontIcons, 26f);
        readonly Color ink = Theme.InkFor(Theme.BrandAccent, Glow.Dark, Color.White);
        int last;
        float phase = 2;

        int[] counts = new int[4];
        readonly bool check;                             // это проверка: показать и нулевые счётчики
        Outcome? state;
        string verdict = "", sub = "", stage = "", stageIcon = Glyph.Refresh;
        bool working;
        int hover = -1;

        public string Filter;                            // какие строки оставить справа; null — все
        public event Action Filtered;

        public CheckHero(bool check)
        {
            this.check = check;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Bg;
            anim.Tick += delegate { Step(); if (!Moving) anim.Stop(); };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { anim.Dispose(); glow.Dispose(); big.Dispose(); glyphs.Dispose(); }
            base.Dispose(disposing);
        }

        bool Moving { get { return working || flow.Value > 0 || new[] { turn, mark, work, power, seen, tint }.Any(t => t.Running); } }

        void Step()
        {
            int now = Motion.Now;
            phase += Math.Max(0, now - last) / 1000f * flow.Value;
            last = now;
            Invalidate();
        }

        void Wake()
        {
            last = Motion.Now;
            if (Motion.On) anim.Start();
            Invalidate();
        }

        // Итог: кольцо заполняется цветами, потом появляется знак
        public void Show(List<CheckSection> sections, string about)
        {
            working = false;
            verdict = Lang.T(CheckReport.Verdict(sections, check, out state));
            sub = about ?? "";
            counts = Kinds.Select(k => CheckReport.Count(CheckReport.Cards(sections), k)).ToArray();
            Filter = null;
            seen.To(1, 350);
            work.To(0, 250);
            turn.To(0, 0); turn.To(1, 1100, 80);
            mark.To(0, 0); mark.To(1, 620, 520);
            tint.To(0, 0); tint.To(1, 900);
            flow.To(1, 0); flow.To(0, 1800);
            power.To(0.75f, 1800);
            Wake();
        }

        // Идёт проверка: кольцо крутится, в середине значок того, что проверяется
        public void Begin()
        {
            working = true;
            state = null;
            counts = new int[4];
            verdict = Lang.T("Проверяю…");
            sub = stage = "";
            stageIcon = Glyph.Refresh;
            Filter = null;
            work.To(1, 250);
            turn.To(0, 0); mark.To(0, 0); tint.To(0, 500);
            flow.To(1, 400);
            power.To(1, 500);
            Wake();
        }

        public void Stage(string title, IEnumerable<CheckSection> ready)
        {
            stage = Lang.T(title);
            stageIcon = CheckReport.Icon(title);
            counts = Kinds.Select(k => CheckReport.Count(ready, k)).ToArray();
            Invalidate();
        }

        // ---------- раскладка
        int[] Rows { get { return Enumerable.Range(0, 4).Where(i => check || counts[i] > 0).ToArray(); } }
        static int RowH { get { return Ui.Px(34); } }
        // Кольцо и вывод стоят чуть выше середины места, которое остаётся над счётчиками
        int RingTop { get { return Ui.Px(30) + (int)(Math.Max(0, Height - Least) * 0.4f); } }
        static int RingSize { get { return Ui.Px(124); } }
        string Wrapped(string text, Font font) { return TextWrap.Wrap(text, font, Width - Ui.Px(32)); }

        // Высота, при которой всё помещается
        public int Least
        {
            get
            {
                int h = Ui.Px(30) + RingSize + Ui.Px(18) + TextWrap.Measure(Wrapped(verdict, big), big).Height;
                if (sub.Length > 0) h += Ui.Px(6) + TextWrap.Measure(Wrapped(sub, Theme.Small), Theme.Small).Height;
                return h + Ui.Px(18) + Rows.Length * RowH + Ui.Px(14);
            }
        }

        Rectangle RowAt(int n) { return new Rectangle(Ui.Px(12), Height - Ui.Px(12) - (Rows.Length - n) * RowH, Width - Ui.Px(24), RowH - Ui.Px(4)); }

        int HitRow(Point p)
        {
            var rows = Rows;
            for (int n = 0; n < rows.Length; n++) if (counts[rows[n]] > 0 && RowAt(n).Contains(p)) return rows[n];
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = working ? -1 : HitRow(e.Location);
            if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            int h = working || e.Button != MouseButtons.Left ? -1 : HitRow(e.Location);
            if (h >= 0) SetFilter(Filter == Kinds[h] ? null : Kinds[h]);
            base.OnMouseClick(e);
        }

        public void SetFilter(string kind)
        {
            Filter = kind;
            Invalidate();
            if (Filtered != null) Filtered();
        }

        // ---------- рисование
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            var to = state == Outcome.Failed ? Alarm : state == Outcome.Partly ? Amber : Calm;
            glow.One = Theme.Blend(Calm[0], to[0], tint.Value); glow.Two = Theme.Blend(Calm[1], to[1], tint.Value); glow.Three = Theme.Blend(Calm[2], to[2], tint.Value);
            glow.Fill(g, ClientRectangle, phase, power.Value);

            var ring = new RectangleF((Width - RingSize) / 2f, RingTop, RingSize, RingSize);
            PaintRing(g, ring);

            const TextFormatFlags mid = TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            int y = (int)ring.Bottom + Ui.Px(18);
            string v = Wrapped(verdict, big);
            int h = TextWrap.Measure(v, big).Height;
            TextRenderer.DrawText(g, v, big, new Rectangle(0, y, Width, h), Color.White, mid);
            y += h + Ui.Px(6);
            string s = working ? stage : sub;
            if (s.Length > 0) TextRenderer.DrawText(g, Wrapped(s, Theme.Small), Theme.Small, new Rectangle(0, y, Width, Height), Ui.Hex("#C6D0DC"), mid);

            var rows = Rows;
            for (int n = 0; n < rows.Length; n++)
            {
                int i = rows[n];
                var r = RowAt(n);
                bool on = Filter == Kinds[i], dim = counts[i] == 0;
                if (on || hover == i) using (var p = Theme.Round(r, Ui.Px(5))) using (var b = new SolidBrush(Color.FromArgb(on ? 44 : 22, 255, 255, 255))) g.FillPath(b, p);
                Color text = dim ? Ui.Hex("#8E99A8") : Color.White;
                var at = new Rectangle(r.X + Ui.Px(10), r.Y + (r.Height - Ui.Px(18)) / 2, Ui.Px(18), Ui.Px(18));
                PaintMark(g, Kinds[i], at, dim ? text : CheckMark.For(Kinds[i], ink));
                const TextFormatFlags line = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                TextRenderer.DrawText(g, Lang.T(Names[i]), Theme.Body, new Rectangle(at.Right + Ui.Px(12), r.Y, r.Width, r.Height), text, line);
                int shown = working ? counts[i] : (int)Math.Round(counts[i] * Math.Min(1, turn.Value));
                TextRenderer.DrawText(g, shown.ToString(), Theme.Semibold, new Rectangle(r.X, r.Y, r.Width - Ui.Px(12), r.Height), text, line | TextFormatFlags.Right);
            }
            if (seen.Value < 1) using (var b = new SolidBrush(Color.FromArgb((int)(255 * (1 - seen.Value)), Theme.Bg))) g.FillRectangle(b, ClientRectangle);
        }

        // На сиянии нет одного цвета под знаком, поэтому значки шрифта рисуются без фона
        static void PaintMark(Graphics g, string kind, Rectangle r, Color c)
        {
            if (kind == "ok") { Motion.DrawTick(g, RectangleF.Inflate(new RectangleF(r.X, r.Y, r.Width, r.Height), Ui.Px(1), Ui.Px(1)), 1, c, Ui.Px(2)); return; }
            TextRenderer.DrawText(g, kind == "warn" ? "\uE7BA" : kind == "bad" ? "\uE711" : Glyph2.Bulb, Theme.IconsSmall, r, c,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        // Кольцо: сколько в порядке, сколько замечаний и проблем; доли идут по кругу друг за другом
        void PaintRing(Graphics g, RectangleF r)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float thick = Ui.Px(8), about = work.Value;
            var c = RectangleF.Inflate(r, -thick / 2, -thick / 2);
            using (var pen = new Pen(Color.FromArgb(34, 255, 255, 255), thick)) g.DrawEllipse(pen, c);
            if (about > 0)
            {
                Motion.DrawRing(g, r, Color.FromArgb((int)(255 * about), Ui.Hex("#7FB0FF")), thick);
                if (working) TextRenderer.DrawText(g, stageIcon, glyphs, Rectangle.Round(r), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                if (working) return;
            }
            var parts = Enumerable.Range(0, 3).Where(i => counts[i] > 0).ToArray();
            float gap = parts.Length > 1 ? 14 : 0, all = parts.Sum(i => counts[i]), left = 360 * turn.Value;
            if (parts.Length == 0) Arc(g, c, 0, Math.Min(359.9f, left), ink, thick);
            else
            {
                // даже одно замечание из тридцати должно быть заметно, поэтому у доли есть наименьшая длина
                float least = 16, free = 360 - parts.Length * (gap + least), at = 0;
                foreach (int i in parts)
                {
                    float full = parts.Length == 1 ? 359.9f : least + free * counts[i] / all;
                    if (left > at) Arc(g, c, at + (parts.Length > 1 ? gap / 2 : 0), Math.Min(full, left - at), CheckMark.For(Kinds[i], ink), thick);
                    at += full + gap;
                }
            }
            float size = Ui.Px(64);
            var disc = new RectangleF(r.X + (r.Width - size) / 2, r.Y + (r.Height - size) / 2, size, size);
            if (state.HasValue) Draw.Result(g, disc, mark.Part, state.Value);
            else if (mark.Value > 0) TextRenderer.DrawText(g, Glyph.Info, glyphs, Rectangle.Round(r), Theme.Blend(Glow.Dark, Color.White, mark.Value), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        static void Arc(Graphics g, RectangleF r, float from, float sweep, Color color, float thick)
        {
            if (sweep < 0.5f) return;
            using (var pen = new Pen(color, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, r, from - 90, sweep);
        }

        // ---------- для проверки
        internal int[] CountsForTest { get { return counts; } }
        internal string VerdictForTest { get { return verdict; } }
        internal Outcome? StateForTest { get { return state; } }
        internal void StepForTest() { anim.Stop(); Step(); }
        internal bool MovingForTest { get { return Moving; } }
    }

    // Разделы карточками
    class CheckList : ScrollView
    {
        // Строка раздела. Page — раздел программы, кнопка в который стоит под строкой; LinkTop — где она
        sealed class Row { public string Kind, Text, Page; public int Top, Height, LinkTop; public Rectangle Link; }

        sealed class Item
        {
            public CheckSection From;
            public string Icon, Brief;
            public string[] Pages;                       // для каждой строки — в какой раздел ведёт кнопка под ней, или null
            public Outcome? Mark;                        // знак справа; null — в разделе только сведения и советы
            public readonly List<Row> Rows = new List<Row>();
            public bool Open;
            public int Inside;                           // высота раскрытой части
            public readonly Tween Size = new Tween(0);   // сколько раскрытой части видно сейчас
            public readonly Tween Enter = new Tween(1);  // карточка поднимается на место
            public readonly Tween Shown = new Tween(1);  // счётчик слева оставляет не все карточки
            public Rectangle At;                         // где она была на прошлом кадре
            public bool Titled { get { return !string.IsNullOrEmpty(From.Title); } }
        }

        readonly List<Item> items = new List<Item>();
        readonly Color ink = Theme.InkFor(Theme.BrandAccent, Theme.Card, Theme.Text);
        string filter;
        int hover = -1, current = -1, fitted = -1;
        Row overLink;                                    // кнопка под мышкой

        public Action<string> OpenPage;                  // перейти в раздел программы; null — кнопок нет
        public string From;                              // в каком разделе мы уже
        public event Action Changed;                     // карточку раскрыли или свернули

        public CheckList() { AccessibleRole = AccessibleRole.StaticText; }

        // ---------- что показать
        public void Fill(List<CheckSection> sections)
        {
            items.Clear();
            current = hover = -1;
            filter = null;
            Rewind();
            // коротко и так видно всё, а в длинном списке раскрыто то, что требует внимания
            bool all = sections.Count <= 2 || sections.Sum(s => s.Lines.Count) <= 9;
            foreach (var s in sections) Put(s, all || Bad(s));
            Fit();
            foreach (var it in items) it.Size.To(it.Open ? it.Inside : 0, 0);
            Tell();
        }

        // Проверка идёт: готовый раздел встаёт в конец списка
        public void Append(CheckSection s)
        {
            Put(s, Bad(s));
            Fit();
            var it = items[items.Count - 1];
            it.Size.To(it.Open ? it.Inside : 0, 0);
            it.Enter.To(0, 0);
            it.Enter.To(1, 360);
            Animate();
        }

        public void Clear() { items.Clear(); filter = null; current = hover = -1; Rewind(); Invalidate(); Tell(); }
        public void Done() { Tell(); }   // разделов больше не будет

        static bool Bad(CheckSection s) { return s.Lines.Any(l => l.Kind == "bad" || l.Kind == "warn"); }

        void Put(CheckSection s, bool open)
        {
            items.Add(new Item { From = s, Icon = CheckReport.Icon(s.Title), Brief = CheckReport.Brief(s), Mark = CheckReport.State(new[] { s }),
                Pages = OpenPage != null ? CheckReport.Pages(s, From) : new string[s.Lines.Count], Open = open || string.IsNullOrEmpty(s.Title) });
        }

        // Весь текст для программ чтения с экрана
        void Tell() { AccessibleName = CheckReport.PlainText(items.Select(i => i.From)); if (Changed != null) Changed(); }

        // Карточки по очереди поднимаются на места
        public void Intro()
        {
            for (int i = 0; i < items.Count; i++) { items[i].Enter.To(0, 0); items[i].Enter.To(1, 420, 120 + Math.Min(i, 10) * 45); }
            Animate();
        }

        public string Filter
        {
            get { return filter; }
            set
            {
                if (filter == value) return;
                filter = value;
                Fit();
                foreach (var it in items)
                {
                    bool on = Kept(it);
                    it.Shown.To(on ? 1 : 0, 220);
                    if (on) it.Size.To(filter != null || it.Open ? it.Inside : 0, 220);
                }
                Rewind();
                Animate();
                if (Changed != null) Changed();
            }
        }

        bool Kept(Item it) { return filter == null || it.From.Lines.Any(l => l.Kind == filter); }

        // Есть что раскрывать и всё ли уже раскрыто
        public bool Foldable { get { return items.Count(i => i.Titled) > 2; } }
        public bool AllOpen { get { return items.All(i => i.Open); } }

        public void OpenAll(bool open)
        {
            foreach (var it in items) if (it.Titled) Turn(it, open);
            if (!open) Scroll(0, 240);
            Clamp();
            Animate();
            if (Changed != null) Changed();
        }

        static void Turn(Item it, bool open)
        {
            it.Open = open;
            it.Size.To(open ? it.Inside : 0, 240);
        }

        void Toggle(int i)
        {
            if (filter != null || !items[i].Titled) return;   // со счётчиком раскрыто всё, что осталось
            Turn(items[i], !items[i].Open);
            if (items[i].Open)
            {
                int top = Ui.Px(2);
                for (int k = 0; k < i; k++) top += SoonOf(items[k]) + Gap;
                Reveal(top, top + SoonOf(items[i]) + Gap);
            }
            Animate();
            if (Changed != null) Changed();
        }

        // ---------- раскладка
        static int Gap { get { return Ui.Px(6); } }
        static int TextX { get { return Ui.Px(56); } }
        int CardW { get { return Width - Ui.Px(16); } }
        static int HeadOf(Item it) { return it.Titled ? Ui.Px(62) : 0; }
        static int HeightOf(Item it) { return (int)Math.Round((HeadOf(it) + it.Size.Value) * it.Shown.Value); }
        int SoonOf(Item it) { return !Kept(it) ? 0 : HeadOf(it) + (filter != null || it.Open ? it.Inside : 0); }

        protected override int Full { get { return Ui.Px(4) + items.Sum(i => HeightOf(i) + (int)(Gap * i.Shown.Value)); } }
        protected override int FullSoon { get { return Ui.Px(4) + items.Where(Kept).Sum(i => SoonOf(i) + Gap); } }
        public int Natural { get { return FullSoon; } }   // какой высоты список без прокрутки
        protected override bool Moving { get { return base.Moving || items.Any(i => i.Size.Running || i.Enter.Running || i.Shown.Running); } }

        // Разбить строки по ширине карточки
        void Fit()
        {
            int w = CardW - TextX - Ui.Px(20);
            fitted = Width;
            if (w < Ui.Px(80)) return;
            foreach (var it in items)
            {
                it.Rows.Clear();
                int y = it.Titled ? Ui.Px(12) : Ui.Px(16);
                for (int i = 0; i < it.From.Lines.Count; i++)
                {
                    var l = it.From.Lines[i];
                    if (filter != null && l.Kind != filter) continue;
                    var row = new Row { Kind = l.Kind, Text = TextWrap.Wrap(Lang.T(l.Text), Theme.Body, w), Top = y, Page = it.Pages[i] };
                    row.Height = Math.Max(Theme.Body.Height, TextWrap.Measure(row.Text, Theme.Body).Height);
                    it.Rows.Add(row);
                    y += row.Height + Ui.Px(10);
                    if (row.Page != null) { row.LinkTop = y; y += LinkH + Ui.Px(14); }
                }
                it.Inside = y + Ui.Px(6);
            }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (fitted == Width) return;
            Fit();
            foreach (var it in items) if (it.Size.Value > 0) it.Size.To(it.Inside, 0);
            Clamp();
        }

        static int LinkH { get { return Ui.Px(32); } }
        static string LinkText(string page) { return Lang.F("Открыть раздел «{0}»", Lang.T(CheckReport.PageName(page))); }

        // ---------- мышь и клавиши
        int HeadAt(Point p)
        {
            if (OnBar(p.X)) return -1;
            for (int i = 0; i < items.Count; i++)
            {
                var r = items[i].At;
                if (items[i].Titled && p.X >= r.X && p.X < r.Right && p.Y >= r.Y && p.Y < r.Y + HeadOf(items[i]) && items[i].Shown.Value >= 1) return i;
            }
            return -1;
        }
        Row LinkAt(Point p) { return OnBar(p.X) ? null : items.SelectMany(i => i.Rows).FirstOrDefault(r => r.Link.Contains(p)); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var link = LinkAt(e.Location);
            int h = link == null && filter == null ? HeadAt(e.Location) : -1;
            if (h == hover && overLink == link) return;
            hover = h;
            overLink = link;
            Cursor = h >= 0 || link != null ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; overLink = null; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            var link = LinkAt(e.Location);
            int head = HeadAt(e.Location);
            if (link != null) OpenPage(link.Page);
            else if (head >= 0) { current = head; Toggle(head); }
        }

        // Tab ходит по карточкам и только потом уходит на кнопки, Enter и пробел раскрывают
        int Next(int step)
        {
            for (int i = current + step; i >= 0 && i < items.Count; i += step) if (items[i].Titled && Kept(items[i])) return i;
            return -1;
        }
        protected override bool IsInputKey(Keys k)
        {
            if (k == Keys.Tab) return Next(1) >= 0;
            if (k == (Keys.Tab | Keys.Shift)) return Next(-1) >= 0;
            return k == Keys.Enter ? current >= 0 : base.IsInputKey(k);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Tab)
            {
                current = Next(e.Shift ? -1 : 1);
                int top = Ui.Px(2);
                for (int k = 0; k < current; k++) top += SoonOf(items[k]) + (Kept(items[k]) ? Gap : 0);
                Reveal(top, top + HeadOf(items[current]) + Gap);
                Invalidate();
                e.Handled = true;
            }
            else if (current >= 0 && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)) { Toggle(current); e.Handled = true; }
            else base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e)
        {
            if (current < 0 && ShowFocusCues) current = Next(1);
            base.OnGotFocus(e);
        }

        // ---------- рисование
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            int y = Ui.Px(2) - (int)Math.Round(Offset);
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                int h = HeightOf(it);
                it.At = new Rectangle(0, y, CardW, h);
                foreach (var row in it.Rows) row.Link = Rectangle.Empty;
                if (h > 1 && y + h > 0 && y < Height) PaintCard(g, i, it);
                y += h + (int)(Gap * it.Shown.Value);
            }
            PaintEdges(g, new Rectangle(0, 0, CardW, Height), Theme.Bg);
            PaintBar(g);
        }

        void PaintCard(Graphics g, int i, Item it)
        {
            float seen = it.Enter.Value;
            if (seen <= 0) return;
            var r = it.At;
            r.Y += (int)((1 - seen) * Ui.Px(28));
            // карточка проступает: каждый её цвет — смесь с цветом окна
            Func<Color, Color> mix = c => seen >= 1 ? c : Theme.Blend(Theme.Bg, c, seen);
            bool head = hover == i;
            Color back = mix(head ? Theme.Blend(Theme.Card, Color.White, 0.045f) : Theme.Card);
            Draw.Box(g, r, back, Ui.Px(8), mix(Theme.Stroke));
            if (it.Shown.Value < 1) return;   // карточка складывается: текст в неё уже не помещается

            float grow = it.Inside > 0 ? Math.Min(1, it.Size.Value / it.Inside) : 0;
            int top = HeadOf(it);
            if (top > 0) PaintHead(g, it, new Rectangle(r.X, r.Y, r.Width, top), back, grow, mix);
            if (Focused && ShowFocusCues && i == current)
                using (var p = Theme.Round(new RectangleF(r.X + 1.5f, r.Y + 1.5f, r.Width - 3, r.Height - 3), Ui.Px(7))) using (var pen = new Pen(Theme.Text, Ui.Px(1.5))) g.DrawPath(pen, p);
            if (grow <= 0) return;
            if (top > 0) using (var pen = new Pen(Theme.Blend(back, Theme.Stroke, grow))) g.DrawLine(pen, r.X + 1, r.Y + top, r.Right - 2, r.Y + top);
            foreach (var row in it.Rows)
            {
                if (row.Page != null) PaintLink(g, it, row, r.X + TextX, r.Y + top + row.LinkTop, back, mix);
                float line = Math.Min(1, (it.Size.Value - row.Top - row.Height) / Ui.Px(12));
                int y = r.Y + top + row.Top;
                if (line <= 0 || y > Height || y + row.Height < 0) continue;
                CheckMark.Paint(g, row.Kind, new Rectangle(r.X + Ui.Px(20), y + (Theme.Body.Height - Ui.Px(18)) / 2, Ui.Px(18), Ui.Px(18)), mix(ink), back, line);
                Color text = row.Kind == "dim" ? Theme.TextDim : row.Kind == "tip" ? Theme.TextSecondary : Theme.Text;
                TextWrap.Draw(g, row.Text, Theme.Body, new Rectangle(r.X + TextX, y, r.Width, row.Height), Theme.Blend(back, mix(text), line), back);
            }
        }

        // Кнопка «Открыть раздел …» под строкой
        void PaintLink(Graphics g, Item it, Row row, int x, int y, Color back, Func<Color, Color> mix)
        {
            float link = Math.Min(1, (it.Size.Value - row.LinkTop - LinkH) / Ui.Px(12));
            if (link <= 0 || y > Height || y + LinkH < 0) return;
            string s = LinkText(row.Page);
            int w = TextWrap.Measure(s, Theme.Body).Width + Ui.Px(48);
            var b = new Rectangle(x, y, w, LinkH);
            Color fill = Theme.Blend(back, overLink == row ? Theme.ControlHover : Theme.Control, link), fore = Theme.Blend(back, mix(Theme.Text), link);
            Draw.Box(g, b, fill, Ui.Px(4), Theme.Blend(fill, Color.White, 0.1f * link));
            TextRenderer.DrawText(g, s, Theme.Body, new Rectangle(b.X + Ui.Px(14), b.Y, b.Width, b.Height), fore, fill, TextWrap.Flags | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            Draw.Glyph(g, Glyph.Chevron, Theme.IconsSmall, new Rectangle(b.Right - Ui.Px(28), b.Y, Ui.Px(18), b.Height), Theme.Blend(back, Theme.TextDim, link), fill);
            if (it.Enter.Value >= 1) row.Link = b;
        }

        // Шапка карточки: значок, название, самое важное одной строкой, знак и стрелка
        void PaintHead(Graphics g, Item it, Rectangle r, Color back, float grow, Func<Color, Color> mix)
        {
            Draw.Glyph(g, it.Icon, Theme.Icons, new Rectangle(r.X + Ui.Px(14), r.Y + (r.Height - Ui.Px(30)) / 2, Ui.Px(30), Ui.Px(30)), mix(Theme.Text), back);
            int line = Theme.Semibold.Height, two = line + Ui.Px(2) + Theme.Small.Height, w = r.Width - TextX - Ui.Px(76);
            float up = (r.Height - two) / 2f, mid = (r.Height - line) / 2f, dim = 1 - Math.Min(1, grow * 2);
            const TextFormatFlags one = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, Lang.T(it.From.Title), Theme.Semibold, new Rectangle(r.X + TextX, r.Y + (int)(up + (mid - up) * grow), w, line + 2), mix(Theme.Text), back, one);
            if (dim > 0) TextRenderer.DrawText(g, it.Brief.Replace('\n', ' '), Theme.Small, new Rectangle(r.X + TextX, r.Y + (int)up + line + Ui.Px(2), w, Theme.Small.Height + 2), Theme.Blend(back, mix(Theme.TextDim), dim), back, one);

            float size = Ui.Px(20);
            var badge = new RectangleF(r.Right - Ui.Px(66), r.Y + (r.Height - size) / 2f, size, size);
            if (it.Mark.HasValue) Draw.Result(g, badge, it.Enter.Value >= 1 ? 1 : 0, it.Mark.Value);
            // стрелка вниз, у раскрытой карточки — вверх
            float cx = r.Right - Ui.Px(24), cy = r.Y + r.Height / 2f, a = Ui.Px(5), b = Ui.Px(2.5) * (1 - 2 * grow);
            using (var pen = new Pen(mix(Theme.TextSecondary), Ui.Px(1.5)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[] { new PointF(cx - a, cy - b), new PointF(cx, cy + b), new PointF(cx + a, cy - b) });
        }

        // ---------- для проверки
        internal int CountForTest { get { return items.Count(i => Kept(i)); } }
        internal int OpenForTest { get { return items.Count(i => i.Open && Kept(i)); } }
        internal int RowsForTest { get { return items.Where(Kept).Sum(i => i.Rows.Count); } }
        internal int LinksForTest { get { return items.Sum(i => i.Pages.Count(p => p != null)); } }
        internal void ToggleForTest(int i) { Toggle(i); }
        internal bool MovingForTest { get { return Moving; } }
        internal void ScrollForTest(int y) { Scroll(y, 0); }
        // Строки, которые не помещаются в карточку по ширине, и названия, которые обрезаны
        internal IEnumerable<string> CutForTest()
        {
            foreach (var it in items)
            {
                foreach (var row in it.Rows) if (TextWrap.Measure(row.Text, Theme.Body).Width > CardW - TextX - Ui.Px(4)) yield return row.Text;
                if (it.Titled && TextWrap.Measure(Lang.T(it.From.Title), Theme.Semibold).Width > CardW - TextX - Ui.Px(76)) yield return Lang.T(it.From.Title);
                foreach (var p in it.Pages) if (p != null && TextX + TextWrap.Measure(LinkText(p), Theme.Body).Width + Ui.Px(48) > CardW) yield return LinkText(p);
            }
        }
    }

    class CheckReportWindow : Form
    {
        readonly CheckHero hero;
        readonly CheckList list;
        readonly TextLabel under;
        readonly RoundButton fold, copy, close, report, again;
        readonly Action recheck;
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 40 };
        List<CheckSection> sections;
        Thread worker;

        public event Action<List<KeyValuePair<string, string>>> Rechecked;   // проверили ещё раз: новые строки
        public string GoTo;                              // какой раздел программы открыть, когда окно закроется

        // again — сделать проверку заново; null — это результат действия, а не проверка.
        // from — раздел программы, из которого открыто окно: будут кнопки «Открыть раздел» в другие разделы; null — кнопок нет
        public CheckReportWindow(List<CheckSection> found, string title, Action again = null, string from = null)
        {
            recheck = again;
            AutoScaleMode = AutoScaleMode.None;
            Text = Lang.T(title);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            Load += delegate { Native.DarkTitle(Handle); Native.PlainCaption(Handle); };
            if (Theme.WindowOpacity < 1 && !Program.TestRun) Opacity = Theme.WindowOpacity;   // прозрачность — как у главного окна

            int width = Ui.Px(920), edge = Ui.Px(16), bar = Ui.Px(68), x = edge + Ui.Px(252) + Ui.Px(24), w = width - x - Ui.Px(24);
            Color strip = Theme.Blend(Theme.Bg, Color.Black, 0.14f);

            hero = new CheckHero(again != null) { Left = edge, Top = edge, Width = Ui.Px(252) };
            hero.Filtered += delegate { list.Filter = hero.Filter; };

            var head = new TextLabel { Text = title, Font = Theme.Title, ForeColor = Theme.Text, BackColor = Theme.Bg, AutoSize = true, MaximumSize = new Size(w, 0), Location = new Point(x - Ui.Px(1), Ui.Px(18)) };
            Controls.Add(head);
            int y = head.Top + head.GetPreferredSize(Size.Empty).Height + Ui.Px(4);
            under = new TextLabel { Font = Theme.Small, ForeColor = Theme.TextDim, BackColor = Theme.Bg, Location = new Point(x, y + Ui.Px(6)), Size = new Size(w, Theme.Small.Height + 2) };
            fold = new RoundButton { Accent = false, Height = Ui.Px(30), Font = Theme.Small, Visible = false };
            fold.Click += delegate
            {
                if (list.Filter != null) hero.SetFilter(null); else list.OpenAll(!list.AllOpen);
            };
            Controls.Add(fold);
            Controls.Add(under);

            list = new CheckList { Location = new Point(x, 0), Width = w + Ui.Px(16), Height = Ui.Px(200) };
            if (from != null) { list.From = from; list.OpenPage = delegate(string page) { GoTo = page; Close(); }; }
            Controls.Add(hero);
            Controls.Add(list);
            list.Changed += delegate { FitFold(x + w, y); };
            Take(found);
            // строка под заголовком и кнопка «Развернуть всё» стоят на одной линии; нет ни того, ни другого — список сразу под заголовком
            bool line = under.Text.Length > 0 || list.Foldable;
            int top = line ? y + Ui.Px(36) : y + Ui.Px(8);

            // высота — по содержимому, но не больше экрана
            var area = Screen.PrimaryScreen.WorkingArea;
            int most = Math.Min(Ui.Px(760), area.Height - Ui.Px(60)) - bar, need = Math.Max(edge * 2 + hero.Least, top + list.Natural + Ui.Px(12));
            int body = Math.Max(edge * 2 + hero.Least, Math.Min(most, need));
            ClientSize = new Size(width, body + bar);
            hero.Height = body - edge * 2;
            list.SetBounds(x, top, list.Width, body - top - Ui.Px(8));

            var footer = new Panel { Bounds = new Rectangle(0, body, width, bar), BackColor = strip };
            footer.Paint += delegate(object s, PaintEventArgs e) { using (var pen = new Pen(Theme.Blend(Theme.Bg, Color.Black, 0.45f))) e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0); };
            Controls.Add(footer);
            Func<string, bool, Action, RoundButton> button = delegate(string text, bool main, Action click)
            {
                var b = new RoundButton { Text = text, Accent = main, Fill = Theme.BrandAccent, Height = Ui.Px(34), Top = (bar - Ui.Px(34)) / 2 };
                b.FitWidth(130);
                b.Click += delegate { click(); };
                footer.Controls.Add(b);
                return b;
            };
            if (again != null) this.again = button("Проверить ещё раз", false, StartAgain);
            report = button("Сообщить о проблеме", false, delegate { Report.ShowDialog(this, CheckReport.PlainText(sections)); });
            copy = button("Скопировать текст", false, Copy);
            close = button("Закрыть", true, Close);
            if (this.again != null) this.again.Left = Ui.Px(16);
            report.Left = this.again != null ? this.again.Right + Ui.Px(8) : Ui.Px(16);
            close.Left = width - Ui.Px(24) - close.Width;
            copy.Left = close.Left - Ui.Px(8) - copy.Width;
            // надписи по очереди слева направо, чтобы и Tab ходил так же
            int tab = 0;
            foreach (var c in new Control[] { list, fold, this.again, report, copy, close }) if (c != null) c.TabIndex = tab++;
            ShowReport();
            AcceptButton = CancelButton = close;
            poll.Tick += delegate { Poll(); };
        }

        protected override void Dispose(bool disposing) { if (disposing) poll.Dispose(); base.Dispose(disposing); }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Intro();
        }

        void Intro()
        {
            if (worker != null) return;
            hero.Show(sections, About());
            list.Intro();
        }

        // Новый результат: разделы, итог слева и строка под заголовком
        void Take(List<CheckSection> found)
        {
            sections = found;
            under.Text = CheckReport.Subtitle(found) ?? "";
            list.Fill(CheckReport.Cards(found));
            hero.Show(found, About());
        }

        // Пояснение к итогу слева — только у проверки
        string About()
        {
            if (recheck == null) return "";
            var cards = CheckReport.Cards(sections);
            int bad = CheckReport.Count(cards, "bad"), warn = CheckReport.Count(cards, "warn");
            return bad + warn == 0 ? Lang.T("Играм и VR ничего не мешает.") : Lang.T("Нажми на раздел справа: там написано, что делать.");
        }

        // «Развернуть всё», «Свернуть всё», а если слева выбран счётчик — «Показать всё»
        void FitFold(int right, int top)
        {
            bool on = list.Foldable && worker == null;
            fold.Visible = on;
            fold.Text = list.Filter != null ? "Показать всё" : list.AllOpen ? "Свернуть всё" : "Развернуть всё";
            fold.FitWidth(110);
            fold.Location = new Point(right - fold.Width, top);
            under.Width = Math.Max(Ui.Px(40), (on ? fold.Left - Ui.Px(12) : right) - under.Left);
            fold.Invalidate();
        }

        void ShowReport() { report.Visible = worker == null && CheckReport.Count(sections, "bad") > 0; }   // при ошибках — отчёт разработчику

        void Copy()
        {
            try { Clipboard.SetText(CheckReport.PlainText(sections)); }
            catch { return; }   // буфер обмена занят другой программой: надпись на кнопке не меняем
            copy.Text = "Скопировано";
        }

        // ---------- проверить ещё раз, не закрывая окна
        readonly Queue<KeyValuePair<string, string>> queue = new Queue<KeyValuePair<string, string>>();
        List<KeyValuePair<string, string>> lines;
        ResultCollector fresh;
        bool ready;
        int placed;                                      // сколько готовых разделов уже стоит в списке

        void StartAgain()
        {
            if (worker != null) return;
            lines = new List<KeyValuePair<string, string>>();
            fresh = new ResultCollector();
            ready = false;
            placed = 0;
            lock (queue) queue.Clear();
            worker = new Thread(delegate ()
            {
                Log.ThreadSink = delegate(string text, string kind) { lock (queue) queue.Enqueue(new KeyValuePair<string, string>(text, kind)); };
                try { recheck(); }
                catch (Exception ex) { ErrorLog.Write("повторная проверка", ex); }
                finally { lock (queue) ready = true; }
            });
            worker.IsBackground = true;
            again.Enabled = copy.Enabled = false;
            copy.Text = "Скопировать текст";
            ShowReport();
            hero.Begin();
            list.Clear();
            worker.Start();
            poll.Start();
        }

        // Забрать строки из потока проверки: раздел готов, когда начался следующий
        void Poll()
        {
            KeyValuePair<string, string>[] batch;
            bool done;
            lock (queue) { batch = queue.ToArray(); queue.Clear(); done = ready; }
            foreach (var l in batch) { lines.Add(l); fresh.Add(l.Key, l.Value); }
            var all = fresh.Sections;
            // название самой проверки — это заголовок окна, а не раздел
            if (all.Count > 0 && all[0].Title.Length > 0 && Lang.T(all[0].Title) == Text) all[0].Title = "";
            for (; placed < all.Count - (done ? 0 : 1); placed++)
                foreach (var s in CheckReport.Cards(new List<CheckSection> { all[placed] })) list.Append(s);
            if (all.Count > 0 && all[all.Count - 1].Title.Length > 0) hero.Stage(all[all.Count - 1].Title, CheckReport.Cards(all));
            if (!done) return;
            poll.Stop();
            worker = null;
            sections = all;
            under.Text = CheckReport.Subtitle(all) ?? "";
            under.Invalidate();
            hero.Show(all, About());
            list.Done();
            again.Enabled = copy.Enabled = true;
            ShowReport();
            if (Rechecked != null) Rechecked(lines);
        }

        // ---------- для проверки вида
        internal CheckHero HeroForTest { get { return hero; } }
        internal CheckList ListForTest { get { return list; } }
        internal void AgainForTest() { StartAgain(); }
        internal bool WorkingForTest { get { return worker != null; } }
        internal RoundButton FoldForTest { get { return fold; } }

        // Окно по кадрам: время выдуманное, имя кадра — миллисекунды; at — что происходит в этот момент
        internal void SaveFrames(string dir, int until, Action<int> at)
        {
            Directory.CreateDirectory(dir);
            Motion.On = true;
            Motion.FakeNow = 0;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-30000, -30000);
            Show();
            Application.DoEvents();
            for (int t = 0; t <= until; t += 40)
            {
                Motion.FakeNow = t;
                at(t);
                hero.StepForTest();
                using (var bmp = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppRgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(BackColor);
                    foreach (Control c in Controls.Cast<Control>().Reverse()) if (c.Visible) c.DrawToBitmap(bmp, c.Bounds);
                    bmp.Save(Path.Combine(dir, t.ToString("0000") + ".png"), ImageFormat.Png);
                }
            }
            Close();
            Motion.FakeNow = -1;
        }
    }
}
