using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Строка в карточках «Будет удалено» и «Останется»
    class UninstallItem
    {
        public readonly string Icon, Title, Detail, Folder;   // под названием — пояснение или папка (её не переводим)
        public UninstallItem(string icon, string title, string detail = null, string folder = null) { Icon = icon; Title = title; Detail = detail; Folder = folder; }
    }

    // Окно удаления в стиле Windows 11: что удалится и что останется, ход удаления и итог — всё в одном окне.
    // Само оно ничего не удаляет: работу ему передают снаружи (Install), поэтому посмотреть на него можно без удаления.
    class UninstallForm : FlowForm
    {
        readonly UninstallView view;
        readonly Func<bool> appOpen;
        readonly Func<bool, Action<int>, string> remove;

        // appOpen — открыта ли ещё сама программа; remove — удаление: оставить ли историю и какой шаг начался, возвращает примечание
        public UninstallForm(List<UninstallItem> gone, List<UninstallItem> kept, Func<bool> appOpen, Func<bool, Action<int>, string> remove)
            : this(new UninstallView(gone, kept), appOpen, remove) { }

        UninstallForm(UninstallView view, Func<bool> appOpen, Func<bool, Action<int>, string> remove) : base("Игровой оптимизатор", view, 760)
        {
            this.view = view;
            this.appOpen = appOpen;
            this.remove = remove;
            view.Keep.CheckedChanged += delegate { view.MoveHistory(); Wake(); };
            Buttons("Удалить", "Отмена");
            ok.Click += delegate { Start(); };
            cancel.Click += delegate { Close(); };
        }

        void Start()
        {
            if (busy) return;
            // открытая программа не даст удалить свой файл и снова запишет свои настройки
            if (appOpen != null && appOpen()) { Hint("Программа сейчас открыта. Закрой её через значок у часов и нажми «Удалить» ещё раз."); return; }
            bool keep = view.Keep.Checked;
            view.ShowWork();
            Work(delegate(Action<int> step) { try { return remove(keep, step) ?? ""; } catch (Exception ex) { return ex.Message; } }, Finish);
        }

        void Finish(string note)
        {
            view.Finish(note.Trim());
            Buttons(null, "Закрыть");
            cancel.Focus();
        }

        // ---------- что показать
        // Только то, что есть на этом компьютере: в списках нет строк «если было включено»
        public static List<UninstallItem> Gone(string dir)
        {
            var l = new List<UninstallItem>();
            l.Add(new UninstallItem("\uE71D", "Программа", folder: dir));
            l.Add(new UninstallItem("\uE71B", "Ярлыки", "Рабочий стол и меню «Пуск»"));
            l.Add(new UninstallItem("\uE8FD", "Запись в «Установленных приложениях»"));
            l.Add(new UninstallItem("\uE713", "Настройки программы", "Язык, оформление, журнал ошибок"));
            if (Autostart.Enabled) l.Add(new UninstallItem("\uE7E8", "Автозапуск вместе с Windows"));
            return l;
        }

        public static List<UninstallItem> Kept(string dir)
        {
            var l = new List<UninstallItem>();
            string models = Path.Combine(dir, "models");
            if (AnyFile(SensorLog.Folder, "*.csv")) l.Add(new UninstallItem("\uE9D9", "Записи датчиков", folder: SensorLog.Folder));
            if (AnyFile(models, "*")) l.Add(new UninstallItem("\uE7B8", "Свои модели шлемов", folder: models));
            if (File.Exists(Path.Combine(PawnIoCpu.LibraryDir, "PawnIOLib.dll"))) l.Add(new UninstallItem("\uE950", "Драйвер PawnIO", "Удаляется отдельно, в «Установленных приложениях»"));
            if (BetaFeatures.On) l.Add(new UninstallItem("\uE7FC", "Моды DLSS 5 в играх", "Если ставил их, сначала убери в разделе «NVIDIA»"));
            return l;
        }

        static bool AnyFile(string dir, string mask)
        {
            try { return Directory.Exists(dir) && Directory.EnumerateFiles(dir, mask, SearchOption.AllDirectories).Any(); } catch { return false; }
        }

        // ---------- для проверки вида: ничего не удаляют
        // Настоящее окно с выдуманным удалением; списки — для установленной программы, если она есть
        public static UninstallForm Preview()
        {
            string dir = Install.InstalledDir() ?? Updater.Dir;
            return new UninstallForm(Gone(dir), Kept(dir), null, delegate(bool keep, Action<int> step)
            {
                for (int i = 0; i < 3; i++) { step(i); Thread.Sleep(700); }
                return "";
            });
        }

        // Кадры окна: появление, переезд строки, ход удаления и итог
        public static void SaveFrames(string dir, string note)
        {
            using (var f = Preview())
                f.SaveFrames(dir, 9000, delegate(int t)
                {
                    if (t == 1600) f.view.Keep.Checked = true;
                    if (t == 3200) { f.view.ShowWork(); f.BeginWork(); f.view.StepBegan(0); }
                    if (t == 4200 && note.Length > 0) f.view.StepBegan(-1);
                    if (t == 4200) f.view.StepBegan(1);
                    if (t == 5000) f.view.StepBegan(2);
                    if (t == 5800) { f.EndWork(); f.Finish(note); }
                });
        }
    }

    // Содержимое окна удаления. Рисуется целиком здесь (кроме переключателя), поэтому карточки и строки могут плавно появляться и переезжать
    class UninstallView : FlowView
    {
        // Строка карточки, разложенная по ширине
        sealed class Line { public UninstallItem Item; public string Title, Detail, Folder; public Rectangle Bounds; }

        public readonly KeySwitch Keep;

        readonly List<UninstallItem> gone, kept;
        readonly UninstallItem history = new UninstallItem("\uE81C", "История игр, отчёты и профили игр");
        readonly List<Line> lines = new List<Line>();
        readonly Image icon;
        Line historyGone, historyKept;                         // место строки «История…» в левой и в правой карточке
        Rectangle head, left, right, keepCard;                 // блоки страницы: по очереди появляются при открытии
        string title, sub, keepTitle, keepDetail, note = "";

        readonly Tween[] intro = { new Tween(0), new Tween(0), new Tween(0), new Tween(0) };
        readonly Tween travel = new Tween(0), hover = new Tween(0), swap = new Tween(1), result = new Tween(0);
        Bitmap before;                                         // снимок прежней страницы, пока одна сменяет другую
        bool working, finished;

        public UninstallView(List<UninstallItem> gone, List<UninstallItem> kept)
        {
            steps = new StepList(new[] { "Возвращаю настройки Windows и NVIDIA", "Убираю ярлыки и автозапуск", "Удаляю файлы и настройки программы" });
            this.gone = gone;
            this.kept = kept;
            try { using (var i = AppIcon.Load(Ui.Px(48))) icon = i.ToBitmap(); } catch { }
            Keep = new KeySwitch { Visible = false };
            Controls.Add(Keep);
            // для программ чтения с экрана: окно рисует текст само
            AccessibleName = Lang.T("Удалить «Игровой оптимизатор»?");
            AccessibleDescription = Lang.T("Будет удалено") + ": " + string.Join(", ", gone.Select(x => Lang.T(x.Title))) + ". " + Lang.T("Останется") + ": " + string.Join(", ", kept.Select(x => Lang.T(x.Title))) + ".";
            Keep.AccessibleName = Lang.T("Оставить историю игр, отчёты и профили игр");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { if (before != null) before.Dispose(); if (icon != null) icon.Dispose(); }
            base.Dispose(disposing);
        }

        public override bool Moving
        {
            get { return (working && !finished) || result.Running || travel.Running || hover.Running || swap.Running || intro.Any(t => t.Running) || steps.Running; }
        }

        // ---------- раскладка страницы с вопросом
        public override int Arrange(int width, bool compact)
        {
            int pad = Ui.Px(24), gap = Ui.Px(12), textX = pad + Ui.Px(62), textW = width - textX - pad;
            title = TextWrap.Wrap(Lang.T("Удалить «Игровой оптимизатор»?"), Theme.Title, textW);
            sub = TextWrap.Wrap(Lang.T("Перед удалением программа вернёт настройки Windows и NVIDIA, которые она меняла."), Theme.Body, textW);
            int titleH = TextWrap.Measure(title, Theme.Title).Height;
            head = new Rectangle(pad, Ui.Px(16), width - pad * 2, Math.Max(Ui.Px(52), titleH + Ui.Px(2) + TextWrap.Measure(sub, Theme.Body).Height));

            lines.Clear();
            int cardW = (width - pad * 2 - gap) / 2, top = head.Bottom + Ui.Px(18), rows = top + Ui.Px(52);
            int leftEnd = Place(gone, pad, rows, cardW, compact), rightEnd = Place(kept, pad + cardW + gap, rows, cardW, compact);
            historyGone = NewLine(history, pad, leftEnd, cardW, compact);
            historyKept = NewLine(history, pad + cardW + gap, rightEnd, cardW, compact);
            int cardH = Math.Max(historyGone.Bounds.Bottom, historyKept.Bounds.Bottom) + Ui.Px(10) - top;
            left = new Rectangle(pad, top, cardW, cardH);
            right = new Rectangle(pad + cardW + gap, top, cardW, cardH);

            int keepW = width - pad * 2 - Ui.Px(58 + 16) - Keep.Width - Ui.Px(16);
            keepTitle = TextWrap.Wrap(Lang.T("Оставить историю игр, отчёты и профили игр"), Theme.Body, keepW);
            keepDetail = TextWrap.Wrap(Lang.T("Пригодятся, если поставишь программу снова."), Theme.Small, keepW);
            int keepH = TextWrap.Measure(keepTitle, Theme.Body).Height + TextWrap.Measure(keepDetail, Theme.Small).Height + Ui.Px(28);
            keepCard = new Rectangle(pad, top + cardH + Ui.Px(8), width - pad * 2, keepH);
            Keep.Location = new Point(keepCard.Right - Ui.Px(16) - Keep.Width, keepCard.Top + (keepH - Keep.Height) / 2);
            return keepCard.Bottom + Ui.Px(20);
        }

        int Place(List<UninstallItem> items, int x, int y, int w, bool compact)
        {
            foreach (var it in items)
            {
                var l = NewLine(it, x, y, w, compact);
                lines.Add(l);
                y = l.Bounds.Bottom;
            }
            return y;
        }

        static Line NewLine(UninstallItem it, int x, int y, int w, bool compact)
        {
            int tw = w - Ui.Px(46 + 14);
            var l = new Line { Item = it, Title = TextWrap.Wrap(Lang.T(it.Title), Theme.Body, tw) };
            if (!compact) { l.Folder = it.Folder; l.Detail = it.Detail == null ? null : TextWrap.Wrap(Lang.T(it.Detail), Theme.Small, tw); }
            int h = TextWrap.Measure(l.Title, Theme.Body).Height + (l.Folder != null ? Theme.Small.Height : l.Detail != null ? TextWrap.Measure(l.Detail, Theme.Small).Height : 0) + Ui.Px(12);
            l.Bounds = new Rectangle(x, y, w, h);
            return l;
        }

        // ---------- движение
        // Открытие: заголовок, карточки и переключатель по очереди поднимаются на свои места
        public override void Intro()
        {
            shown = true;
            before = Snapshot(DrawAsk, Keep);
            for (int i = 0; i < intro.Length; i++) intro[i].To(1, 380, 30 + i * 55);
            Settle();
        }

        public override void Settle()
        {
            if (before != null && !swap.Running && !intro.Any(t => t.Running)) { before.Dispose(); before = null; }
            if (Keep.Visible != (shown && !working && before == null)) Keep.Visible = !Keep.Visible;
        }

        // Переключатель нажали: строка «История…» переезжает в другую карточку
        public void MoveHistory() { travel.To(Keep.Checked ? 1 : 0, 420); }

        public void ShowWork()
        {
            if (before != null) before.Dispose();
            before = Snapshot(DrawAsk, Keep);
            working = true;
            Keep.Visible = false;
            swap.To(0, 0);
            swap.To(1, 420);
        }

        public void Finish(string text)
        {
            StepBegan(steps.Count);
            note = text.Length == 0 ? "" : Draw.NoteText(text, WorkWidth);
            finished = true;
            result.To(1, 620);
        }

        // ---------- мышь: нажать можно на всю карточку с переключателем, а не только на него самого
        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool over = !working && Keep.Visible && keepCard.Contains(e.Location);
            Cursor = over ? Cursors.Hand : Cursors.Default;
            Hover(over);
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { Hover(!working && keepCard.Contains(PointToClient(MousePosition))); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && !working && Keep.Visible && keepCard.Contains(e.Location)) Keep.Checked = !Keep.Checked;
            base.OnMouseClick(e);
        }
        bool hovered;
        void Hover(bool on)
        {
            if (hovered == on) return;
            hovered = on;
            hover.To(on ? 1 : 0, 140);
            Wake();
        }

        // ---------- рисование
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            if (!shown) return;   // до появления — пустой фон, чтобы готовая страница не мелькнула
            if (working && before != null && swap.Running)
            {
                float v = swap.Value;
                Draw.Faded(g, before, new Rectangle(0, 0, before.Width, before.Height), 0, -(int)(v * Ui.Px(20)), 1 - v / 0.5f);
                using (var next = Snapshot(DrawWork)) Draw.Faded(g, next, new Rectangle(0, 0, next.Width, next.Height), 0, (int)((1 - v) * Ui.Px(28)), (v - 0.3f) / 0.7f);
            }
            else if (working) DrawWork(g);
            else if (before != null)
            {
                var blocks = new[] { head, left, right, keepCard };
                for (int i = 0; i < blocks.Length; i++) Draw.Faded(g, before, blocks[i], 0, (int)((1 - intro[i].Value) * Ui.Px(32)), intro[i].Value);
            }
            else DrawAsk(g);
        }

        void DrawAsk(Graphics g)
        {
            if (icon != null) g.DrawImage(icon, new Rectangle(head.X, head.Y + Ui.Px(2), Ui.Px(48), Ui.Px(48)));
            int tx = head.X + Ui.Px(62), titleH = TextWrap.Measure(title, Theme.Title).Height;
            TextWrap.Draw(g, title, Theme.Title, new Rectangle(tx, head.Y, head.Right - tx, titleH), Theme.Text, Theme.Bg);
            TextWrap.Draw(g, sub, Theme.Body, new Rectangle(tx + 1, head.Y + titleH + Ui.Px(2), head.Right - tx, head.Height), Theme.TextSecondary, Theme.Bg);

            DrawCard(g, left, "Будет удалено", "\uE74D", Draw.Red, Draw.RedBack);
            DrawCard(g, right, "Останется", "\uE73E", Draw.Green, Draw.GreenBack);
            foreach (var l in lines) DrawLine(g, l, l.Bounds.Location, Theme.Card);

            // переключатель
            Color back = Theme.Blend(Theme.Card, Color.White, 0.035f * hover.Value);
            Draw.Box(g, keepCard, back, Ui.Px(8), Theme.Stroke);
            if (Keep.BackColor != back) Keep.BackColor = back;
            int th = TextWrap.Measure(keepTitle, Theme.Body).Height;
            Draw.Glyph(g, "\uE81C", Theme.Icons, new Rectangle(keepCard.X + Ui.Px(16), keepCard.Y, Ui.Px(26), keepCard.Height), Theme.Text, back);
            TextWrap.Draw(g, keepTitle, Theme.Body, new Rectangle(keepCard.X + Ui.Px(58), keepCard.Y + Ui.Px(13), keepCard.Width, th), Theme.Text, back);
            TextWrap.Draw(g, keepDetail, Theme.Small, new Rectangle(keepCard.X + Ui.Px(58), keepCard.Y + Ui.Px(13) + th + Ui.Px(1), keepCard.Width, keepCard.Height), Theme.TextDim, back);

            // «История…» — в своей карточке или на пути между ними: тогда она приподнята и чуть светлее
            float v = travel.Value, lift = (float)Math.Sin(Math.PI * v);
            if (kept.Count == 0)
                TextRenderer.DrawText(g, Lang.T("Ничего не останется"), Theme.Body, new Rectangle(right.X, right.Y + Ui.Px(44), right.Width, right.Height - Ui.Px(54)),
                    Theme.Blend(Theme.TextDim, Theme.Card, Math.Min(1, v * 2)), Theme.Card, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            Point a = historyGone.Bounds.Location, b = historyKept.Bounds.Location;
            var at = new Point((int)Math.Round(a.X + (b.X - a.X) * v), (int)Math.Round(a.Y + (b.Y - a.Y) * v - lift * Ui.Px(8)));
            Color chip = Theme.Blend(Theme.Card, Color.White, 0.09f * lift);
            if (lift > 0.01f) Draw.Box(g, new RectangleF(at.X + Ui.Px(4), at.Y, historyGone.Bounds.Width - Ui.Px(8), historyGone.Bounds.Height), chip, Ui.Px(6));
            DrawLine(g, historyGone, at, chip);
        }

        static void DrawCard(Graphics g, Rectangle r, string name, string glyph, Color color, Color back)
        {
            Draw.Card(g, r);
            var badge = new Rectangle(r.X + Ui.Px(12), r.Y + Ui.Px(12), Ui.Px(28), Ui.Px(28));
            Draw.Box(g, badge, back, Ui.Px(6));
            Draw.Glyph(g, glyph, Theme.IconsSmall, badge, color, back);
            TextRenderer.DrawText(g, Lang.T(name), Theme.Semibold, new Rectangle(badge.Right + Ui.Px(10), badge.Y, r.Width - Ui.Px(60), badge.Height), Theme.Text, Theme.Card,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        static void DrawLine(Graphics g, Line l, Point at, Color back)
        {
            int tx = at.X + Ui.Px(50), tw = l.Bounds.Width - Ui.Px(46 + 14), y = at.Y + Ui.Px(6);
            int th = TextWrap.Measure(l.Title, Theme.Body).Height;
            Draw.Glyph(g, l.Item.Icon, Theme.IconsSmall, new Rectangle(at.X + Ui.Px(12), y, Ui.Px(28), Theme.Body.Height), Theme.TextSecondary, back);
            TextWrap.Draw(g, l.Title, Theme.Body, new Rectangle(tx, y, tw, th), Theme.Text, back);
            // длинный путь сокращаем посередине: начало и последняя папка видны
            if (l.Folder != null) TextRenderer.DrawText(g, l.Folder, Theme.Small, new Rectangle(tx, y + th, tw, Theme.Small.Height + 2), Theme.TextDim, back, TextWrap.Flags | TextFormatFlags.SingleLine | TextFormatFlags.PathEllipsis);
            else if (l.Detail != null) TextWrap.Draw(g, l.Detail, Theme.Small, new Rectangle(tx, y + th, tw, l.Bounds.Height), Theme.TextDim, back);
        }

        static int WorkWidth { get { return Ui.Px(440); } }

        // Ход удаления и итог: кольцо, под ним шаги; в конце кольцо становится кружком с галочкой
        void DrawWork(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float v = result.Part, seen = result.Value;
            bool good = note.Length == 0;
            int size = Ui.Px(64), cardH = steps.Height, titleH = Theme.Title.Height, subH = Theme.Body.Height;
            int noteH = good ? 0 : Draw.NoteHeight(note);
            int all = size + Ui.Px(16) + titleH + Ui.Px(4) + subH + Ui.Px(22) + cardH + (int)((noteH > 0 ? noteH + Ui.Px(8) : 0) * seen);
            int cx = Width / 2, y = Math.Max(Ui.Px(12), (Height - all) / 2);

            var circle = new RectangleF(cx - size / 2f, y, size, size);
            if (v < 0.35f || !finished) Motion.DrawRing(g, circle, Theme.Blend(Theme.AccentInk, Theme.Bg, finished ? v / 0.35f : 0), Ui.Px(5));
            if (finished) Draw.Result(g, circle, v, good ? Outcome.Good : Outcome.Partly);
            y += size + Ui.Px(16);

            // подпись сменяется: старая гаснет, новая загорается
            const TextFormatFlags mid = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            bool old = !finished || v < 0.4f;
            float shade = !finished ? 0 : old ? v / 0.4f : 1 - (v - 0.4f) / 0.6f;
            TextRenderer.DrawText(g, Lang.T(old ? "Удаляю программу…" : "Программа удалена"), Theme.Title, new Rectangle(0, y, Width, titleH), Theme.Blend(Theme.Text, Theme.Bg, shade), Theme.Bg, mid);
            y += titleH + Ui.Px(4);
            if (!old && good)
                TextRenderer.DrawText(g, Lang.T("Настройки Windows и NVIDIA, которые она меняла, возвращены."), Theme.Body, new Rectangle(0, y, Width, subH), Theme.Blend(Theme.TextSecondary, Theme.Bg, shade), Theme.Bg, mid);
            y += subH + Ui.Px(22);

            var card = new Rectangle(cx - WorkWidth / 2, y, WorkWidth, cardH);
            steps.Paint(g, card, Theme.AccentInk);
            if (noteH > 0 && seen > 0.02f) Draw.Note(g, new Rectangle(card.X, card.Bottom + Ui.Px(8), card.Width, noteH), note, "\uE7BA", Draw.Yellow, Draw.YellowBack, seen);
        }
    }
}
