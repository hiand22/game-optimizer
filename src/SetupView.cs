using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Что установщик увидел на компьютере. Отдельно от окна: его можно показать в любом состоянии, ничего не устанавливая
    class SetupState
    {
        public string Dir;                // куда ставить
        public string Old, OldDir;        // какая версия стоит и где (null — программы ещё нет)
        public bool Moving, OldName;      // переезд в Program Files: из папки пользователя или из папки с русским названием
        public bool AppOpen;              // программа сейчас открыта
        public bool Driver;               // предложить драйвер для температуры процессора
        public bool Accepted;             // политику конфиденциальности уже приняли раньше

        public static SetupState Now()
        {
            string at = Install.InstalledDir();
            var s = new SetupState { OldDir = at, OldName = Install.IsLegacyPfDir(at) };
            s.Moving = at != null && (s.OldName || Install.IsUserLocation(at));
            s.Dir = at != null && !s.Moving ? at : Install.DefaultDir;
            if (at != null && File.Exists(Path.Combine(at, Updater.ExeName))) s.Old = Install.InstalledFileVersion() ?? Install.InstalledVersion();
            s.AppOpen = Process.GetProcessesByName("GameOptimizer").Length > 0;
            s.Driver = PawnIoCpu.Supported && !PawnIoCpu.DriverInstalled;
            s.Accepted = Privacy.Accepted;
            return s;
        }

        public bool Same { get { return Old == BuildInfo.Version; } }
        public bool Update { get { return Old != null && !Same && !Updater.IsNewerThanCurrent(Old); } }

        public string Title { get { return Same ? "Переустановка" : Update ? "Обновление" : "Установка"; } }
        public string Button { get { return Same ? "Переустановить" : Update ? "Обновить" : "Установить"; } }
        public string About
        {
            get
            {
                if (Old == null) return Lang.T("Ускорение ПК для игр и VR: проверка компьютера, мониторинг, профили игр, настройки NVIDIA и разгон.");
                if (Same) return Lang.T("Эта версия уже стоит. Можно поставить её ещё раз: настройки и профили игр сохранятся.");
                return Update ? Lang.F("Сейчас стоит версия {0}. Настройки и профили игр сохранятся.", Old) : Lang.F("Сейчас стоит версия {0}, она новее этой.", Old);
            }
        }

        // О чём предупредить до установки (null — не о чем)
        public string Tip
        {
            get
            {
                var l = new List<string>();
                if (OldName) l.Add(Lang.T("Папка программы станет GameOptimizer — ярлыки обновятся сами, настройки сохранятся."));
                else if (Moving) l.Add(Lang.T("Программа переедет в Program Files — там её файл нельзя подменить без прав администратора. Ярлыки обновятся сами."));
                if (AppOpen) l.Add(Lang.T(Update && !Moving ? "Программа сейчас открыта — после установки она сама предложит перезапуститься в новую версию."
                                                            : "Программа сейчас открыта — после установки закрой её и открой снова из меню «Пуск»."));
                return l.Count == 0 ? null : string.Join(" ", l);
            }
        }
    }

    // Содержимое окна установки: настройки, политика конфиденциальности, ход установки и итог (последние два — в BrandView)
    class SetupView : BrandView
    {
        // Строка: значок, название, пояснение (или папка), справа — переключатель или кнопка
        sealed class Row
        {
            public string Icon, Title, Detail;
            public bool Folder;                          // пояснение — папка: не переводим, длинную сокращаем посередине
            public Control Right;
            public string Name, Small;                   // те же тексты, разложенные по ширине
            public Rectangle Bounds;
            public readonly Tween Lit = new Tween(0);    // подсветка под мышью
            public bool Over;
        }

        public readonly KeySwitch Desktop = new KeySwitch { Checked = true }, Launch = new KeySwitch { Checked = true }, Driver = new KeySwitch();
        public readonly TickBox Agree = new TickBox();
        public readonly RoundButton Change = new RoundButton { Accent = false, Text = "Изменить…" }, Read = new RoundButton { Accent = false, Text = "Прочитать" };
        readonly ScrollCard policy = new ScrollCard(Privacy.Icons, Privacy.Lines.Select(l => Lang.T(l)).ToArray());

        readonly SetupState state;
        readonly List<Row> rows = new List<Row>();
        readonly Row folder, agree;
        readonly Control[] own;                          // элементы страницы с настройками
        Rectangle head, tipBar, options;                 // блоки этой страницы
        string title, about, tip, policyTitle;
        readonly Tween alarm = new Tween(0);

        public SetupView(SetupState state) : base(BuildInfo.Version)
        {
            this.state = state;
            rows.Add(folder = new Row { Icon = "\uE8B7", Title = "Папка программы", Detail = state.Dir, Folder = true, Right = Change });
            rows.Add(new Row { Icon = Glyph.Display, Title = "Ярлык на рабочем столе", Detail = "Ярлык в меню «Пуск» создаётся всегда", Right = Desktop });
            if (!state.AppOpen) rows.Add(new Row { Icon = "\uE768", Title = "Запустить после установки", Right = Launch });
            if (state.Driver) rows.Add(new Row { Icon = "\uE9CA", Title = "Температура процессора", Detail = "Драйвер PawnIO: скачается с GitHub", Right = Driver });
            agree = new Row { Title = "Принимаю политику конфиденциальности", Right = Read };
            Agree.Checked = state.Accepted;

            own = rows.Select(r => r.Right).Concat(new Control[] { Agree, Read }).ToArray();
            foreach (var b in new[] { Change, Read }) { b.Height = Ui.Px(32); b.FitWidth(96); b.Under = Theme.Card; }
            foreach (var c in own.Concat(new Control[] { policy })) { c.Visible = false; Controls.Add(c); }
            foreach (var c in own) c.MouseLeave += delegate { Light(RowAt(PointToClient(MousePosition))); };   // с кнопки мышь может уйти сразу за окно

            Agree.CheckedChanged += delegate { if (Agree.Checked) { alarm.To(0, 200); Wake(); } };
            // для программ чтения с экрана: окно рисует текст само
            AccessibleName = Lang.T(state.Title);
            AccessibleDescription = state.About + (state.Tip == null ? "" : " " + state.Tip);
            foreach (var r in rows) r.Right.AccessibleName = Lang.T(r.Title);
            Agree.AccessibleName = Lang.T(agree.Title);
            Read.AccessibleName = Lang.T("Прочитать") + ": " + Lang.T("Конфиденциальность");
        }

        public override bool Moving { get { return base.Moving || alarm.Running || rows.Concat(new[] { agree }).Any(r => r.Lit.Running); } }
        protected override Control[] On(Page p) { return p == Page.Ask ? own : p == Page.Policy ? new Control[] { policy } : new Control[0]; }
        protected override Rectangle[] Blocks { get { return new[] { head, tipBar, options, agree.Bounds }; } }
        protected override string WorkTitle { get { return Lang.T(state.Update ? "Обновляю…" : "Устанавливаю…"); } }
        protected override string WorkText { get { return folder.Detail; } }

        // ---------- раскладка
        public override int Arrange(int width, bool compact)
        {
            area = RightHalf(width);
            title = TextWrap.Wrap(Lang.T(state.Title), Theme.Title, area.Width);
            policyTitle = TextWrap.Wrap(Lang.T("Конфиденциальность"), Theme.Title, area.Width);
            about = TextWrap.Wrap(state.About, Theme.Body, area.Width);
            head = new Rectangle(area.X, Ui.Px(compact ? 12 : 20), area.Width, TextWrap.Measure(title, Theme.Title).Height + Ui.Px(2) + TextWrap.Measure(about, Theme.Body).Height);
            int y = head.Bottom + Ui.Px(compact ? 10 : 16);
            tip = state.Tip == null ? null : TextWrap.Wrap(state.Tip, Theme.Small, area.Width - Ui.Px(46 + 16));
            if (tip != null)
            {
                tipBar = new Rectangle(area.X, y, area.Width, Draw.NoteHeight(tip));
                y = tipBar.Bottom + Ui.Px(8);
            }
            options = new Rectangle(area.X, y, area.Width, 0);
            y += Ui.Px(3);
            foreach (var r in rows) { Place(r, y, compact); y = r.Bounds.Bottom; }
            options.Height = y + Ui.Px(3) - options.Y;
            Place(agree, options.Bottom + Ui.Px(8), compact);
            Agree.Location = new Point(agree.Bounds.X + Ui.Px(29) - Agree.Width / 2, agree.Bounds.Y + (agree.Bounds.Height - Agree.Height) / 2);
            return Math.Max(agree.Bounds.Bottom + Ui.Px(20), Least(compact));
        }

        void Place(Row r, int y, bool compact)
        {
            int w = area.Width - Ui.Px(56 + 12 + 16) - r.Right.Width;
            r.Name = TextWrap.Wrap(Lang.T(r.Title), Theme.Body, w);
            r.Small = r.Detail == null || (compact && !r.Folder) ? null : r.Folder ? r.Detail : TextWrap.Wrap(Lang.T(r.Detail), Theme.Small, w);
            int text = TextWrap.Measure(r.Name, Theme.Body).Height + (r.Small == null ? 0 : r.Folder ? Theme.Small.Height : TextWrap.Measure(r.Small, Theme.Small).Height);
            r.Bounds = new Rectangle(area.X, y, area.Width, Math.Max(text + Ui.Px(compact ? 14 : 22), Ui.Px(compact ? 42 : 48)));
            r.Right.Location = new Point(r.Bounds.Right - Ui.Px(16) - r.Right.Width, y + (r.Bounds.Height - r.Right.Height) / 2);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int top = head.Y + Theme.Title.Height + Ui.Px(12);
            policy.Bounds = new Rectangle(area.X, top, area.Width, Math.Max(1, Height - top - Ui.Px(20)));
        }

        // Папку поменяли
        public void ShowFolder(string dir) { folder.Detail = folder.Small = dir; Invalidate(); }

        public override void Go(Page next)
        {
            if (next == Page.Policy) policy.Rewind();
            if (Agree.Checked) alarm.To(0, 0);
            base.Go(next);
        }

        // Нажали «Установить», а политика не принята: её строка загорается жёлтым, пока не поставят галочку
        public void Alarm() { alarm.To(1, 200); Wake(); }

        // ---------- мышь: нажать можно на всю строку, а не только на переключатель
        Row RowAt(Point p)
        {
            if (Now != Page.Ask || !Resting) return null;
            return rows.Concat(new[] { agree }).FirstOrDefault(r => r != folder && r.Bounds.Contains(p));
        }

        protected override void OnMouseMove(MouseEventArgs e) { Light(RowAt(e.Location)); base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { Light(RowAt(PointToClient(MousePosition))); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            var r = e.Button == MouseButtons.Left ? RowAt(e.Location) : null;
            var c = r == null ? null : r == agree ? Agree : r.Right as KeySwitch;
            if (c != null) c.Checked = !c.Checked;
            base.OnMouseClick(e);
        }
        protected override void OnMouseWheel(MouseEventArgs e) { Wheel(e.Delta); base.OnMouseWheel(e); }
        public void Wheel(int delta) { if (Now == Page.Policy) policy.Wheel(delta); }

        void Light(Row over)
        {
            Cursor = over != null ? Cursors.Hand : Cursors.Default;
            foreach (var r in rows.Concat(new[] { agree }))
            {
                if (r.Over == (r == over)) continue;
                r.Over = r == over;
                r.Lit.To(r.Over ? 1 : 0, 140);
                Wake();
            }
        }

        // ---------- рисование
        protected override void DrawPage(Graphics g, Page p)
        {
            if (p == Page.Ask) DrawAsk(g);
            else TextWrap.Draw(g, policyTitle, Theme.Title, new Rectangle(head.X - Ui.Px(1), head.Y, area.Width, Theme.Title.Height), Theme.Text, Theme.Bg);
        }

        void DrawAsk(Graphics g)
        {
            int titleH = TextWrap.Measure(title, Theme.Title).Height;
            TextWrap.Draw(g, title, Theme.Title, new Rectangle(head.X - Ui.Px(1), head.Y, head.Width, titleH), Theme.Text, Theme.Bg);
            TextWrap.Draw(g, about, Theme.Body, new Rectangle(head.X, head.Y + titleH + Ui.Px(2), head.Width, head.Height), Theme.TextSecondary, Theme.Bg);
            if (tip != null) Draw.Note(g, tipBar, tip, "\uE946", Theme.AccentInk, Theme.Blend(Theme.Card, Theme.Accent, 0.16f));
            Draw.Card(g, options);
            for (int i = 0; i < rows.Count; i++)
            {
                DrawRow(g, rows[i]);
                if (i == 0) continue;
                using (var pen = new Pen(Theme.Blend(Theme.Card, Color.White, 0.06f))) g.DrawLine(pen, options.X + Ui.Px(16), rows[i].Bounds.Y, options.Right - Ui.Px(16), rows[i].Bounds.Y);
            }
            Draw.Box(g, agree.Bounds, Theme.Card, Ui.Px(8), Theme.Blend(Theme.Stroke, Draw.Yellow, alarm.Value));
            DrawRow(g, agree);
        }

        static void DrawRow(Graphics g, Row r)
        {
            Color back = Theme.Blend(Theme.Card, Color.White, 0.045f * r.Lit.Value);
            if (r.Lit.Value > 0) Draw.Box(g, RectangleF.Inflate(r.Bounds, -Ui.Px(4), -Ui.Px(3)), back, Ui.Px(5));
            if (r.Right is ToggleSwitch && r.Right.BackColor != back) r.Right.BackColor = back;
            int x = r.Bounds.X + Ui.Px(56), w = r.Right.Left - Ui.Px(12) - x, name = TextWrap.Measure(r.Name, Theme.Body).Height;
            int small = r.Small == null ? 0 : r.Folder ? Theme.Small.Height : TextWrap.Measure(r.Small, Theme.Small).Height, y = r.Bounds.Y + (r.Bounds.Height - name - small) / 2;
            if (r.Icon != null) Draw.Glyph(g, r.Icon, Theme.Icons, new Rectangle(r.Bounds.X + Ui.Px(16), r.Bounds.Y, Ui.Px(26), r.Bounds.Height), Theme.Text, back);
            TextWrap.Draw(g, r.Name, Theme.Body, new Rectangle(x, y, w + Ui.Px(4), name), Theme.Text, back);
            var under = new Rectangle(x, y + name, w, small + 2);
            if (r.Folder) TextRenderer.DrawText(g, r.Small, Theme.Small, under, Theme.TextDim, back, TextWrap.Flags | TextFormatFlags.SingleLine | TextFormatFlags.PathEllipsis);
            else if (r.Small != null) TextWrap.Draw(g, r.Small, Theme.Small, under, Theme.TextDim, back);
        }
    }

    // Галочка в стиле Windows 11: квадратик заливается цветом, и на нём рисуется сама галочка
    class TickBox : KeySwitch
    {
        public TickBox() { Size = new Size(Ui.Px(26), Ui.Px(26)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            float v = Part, s = Ui.Px(20);
            var r = new RectangleF((Width - s) / 2f, (Height - s) / 2f, s, s);
            Color fill = Theme.Blend(Hovered ? Theme.ControlHover : Theme.Control, Hovered ? Theme.AccentHover : Theme.Accent, v);
            Draw.Box(g, r, fill, Ui.Px(4), Theme.Blend(Theme.TextSecondary, fill, v));
            Motion.DrawTick(g, RectangleF.Inflate(r, Ui.Px(1), Ui.Px(1)), (v - 0.25f) / 0.75f, Theme.AccentText, Ui.Px(2));
            DrawFocus(g);
        }
    }
}
