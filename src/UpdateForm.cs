using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Окно обновления в стиле Windows 11, такое же, как окно установки: что нового, скачивание, проверка и перезапуск.
    // Обновление начинает открытая программа, а заканчивает уже новая версия: её окно встаёт точно на место прежнего и продолжает
    // с того же шага, поэтому для человека это одно и то же окно. Само оно ничего не скачивает и не запускает: работу ему передают снаружи
    class UpdateForm : FlowForm
    {
        readonly UpdateView view;
        readonly Action<Action<int>, Action<double, string>, CancellationToken> install;
        readonly Action<string> open;
        readonly Action<Action<int>> finish;
        readonly System.Windows.Forms.Timer leave = new System.Windows.Forms.Timer { Interval = StayMs };
        CancellationTokenSource stop;
        bool ready;

        // install — скачать, проверить и поставить: какой шаг начался и сколько скачано; open — открыть новую версию (ей передаётся место окна)
        public UpdateForm(OnlineRelease release, Action<Action<int>, Action<double, string>, CancellationToken> install, Action<string> open) : this(new UpdateView(release))
        {
            this.install = install;
            this.open = open;
            Buttons("Обновить", "Позже");
            ok.Click += delegate { Start(); };
            cancel.Click += delegate { if (busy) Stop(); else Close(); };
        }

        // Новая версия заканчивает обновление. place — где стояло окно прежней (null — его не было: программа просто перезапустилась)
        public UpdateForm(string place, Action<Action<int>> finish) : this(new UpdateView(null))
        {
            this.finish = finish;
            TopMost = true;   // прежняя версия ещё закрывается: её окно не должно выскочить вперёд
            HideButtons();
            bool same = place != null && Stand(place);
            view.OpenAtWork(same ? UpdateView.All : UpdateView.Rest, same ? UpdateView.BeforeRestart : 0);
            leave.Tick += delegate { leave.Stop(); ready = true; };
        }

        UpdateForm(UpdateView view) : base("Обновление: Игровой оптимизатор", view, 800) { this.view = view; }

        protected override void Dispose(bool disposing)
        {
            if (disposing) leave.Dispose();
            base.Dispose(disposing);
        }

        // Обновить программу из интернета. true — новая версия уже открыта, этой пора закрыться
        public static bool Run(IWin32Window owner, OnlineRelease release)
        {
            string aside = null;
            using (var f = new UpdateForm(release, (step, progress, stop) => aside = Updater.DownloadAndInstall(release, step, progress, stop),
                                          place => Updater.OpenNew("--updated --place " + place, aside)))
                return f.ShowDialog(owner) == DialogResult.OK;
        }

        // Закончить обновление после перезапуска: дождаться, пока закроется прежняя версия, и убрать её файлы
        public static UpdateForm AfterRestart(int waitPid, string place)
        {
            return new UpdateForm(place, delegate(Action<int> step) { step(0); Updater.WaitExit(waitPid); step(1); Updater.CleanupOld(waitPid); });
        }

        // ---------- до перезапуска
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (finish != null) Finishing(); else ok.Focus();
        }

        void Start()
        {
            if (busy) return;
            stop = new CancellationTokenSource();
            view.ShowWork(UpdateView.All);
            Work(delegate(Action<int> step)
            {
                try
                {
                    install(step, Progress, stop.Token);
                    step(UpdateView.BeforeRestart);
                    string place = null;
                    Invoke(new Action(delegate { place = Place(); }));
                    open(place);
                    return null;
                }
                catch (Exception ex) { return stop.IsCancellationRequested ? "" : Why(ex); }
            }, After);
            StopButton("Отмена");   // пока идёт скачивание, ещё можно передумать
            cancel.Focus();
        }

        protected override void OnStep(int i) { if (install != null && i == 1) SlideButtons(); }

        void Stop() { if (cancel.Enabled && stop != null) { cancel.Enabled = false; stop.Cancel(); } }

        // Крестик и Alt+F4 во время скачивания — то же, что «Отмена»
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy) Stop();
            base.OnFormClosing(e);
        }

        void Progress(double part, string text) { Post(delegate { view.StepStatus(text); if (part >= 0) view.StepPart(0, part); Wake(); }); }

        // why: null — новая версия открыта, пусто — человек передумал, иначе — что помешало
        void After(string why)
        {
            if (why == null) { DialogResult = DialogResult.OK; Close(); return; }
            if (why.Length == 0)
            {
                view.Go(BrandView.Page.Ask);
                Buttons("Обновить", "Позже");
            }
            else
            {
                view.Finish(Outcome.Failed, "Не получилось обновить", "Программа осталась прежней версии.", why);
                Buttons("Ещё раз", "Закрыть");
            }
            ok.Focus();
        }

        static string Why(Exception ex)
        {
            if (ex is UnauthorizedAccessException && !Util.IsAdmin()) return Lang.T("Для этого нужны права администратора: закрой программу, открой снова и нажми «Да» в окне Windows.");
            return ex is WebException || ex.InnerException is SocketException ? Lang.F("нет связи с GitHub ({0})", ex.Message) : ex.Message;
        }

        // ---------- место окна: новая версия открывает своё точно поверх прежнего
        string Place() { return string.Join(",", new[] { Left, Top, ClientSize.Width, ClientSize.Height, (int)(view.Phase * 1000) }); }

        // false — место не прочитать или окна там не видно
        bool Stand(string place)
        {
            var n = new int[5];
            var parts = place.Split(',');
            for (int i = 0; i < n.Length; i++) if (i >= parts.Length || !int.TryParse(parts[i], out n[i])) return false;
            var size = SizeFromClientSize(new Size(n[2], n[3]));
            if (n[2] != ClientSize.Width || n[3] < Ui.Px(300) || !Screen.AllScreens.Any(s => s.WorkingArea.Contains(n[0] + size.Width / 2, n[1] + Ui.Px(16)) && n[3] <= s.Bounds.Height)) return false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(n[0], n[1]);
            ClientSize = new Size(n[2], n[3]);
            view.Phase = n[4] / 1000f;
            return true;
        }

        // ---------- после перезапуска
        void Finishing()
        {
            int first = view.Count - UpdateView.Rest.Length;
            Work(delegate(Action<int> step)
            {
                try { finish(i => step(first + i)); } catch (Exception ex) { ErrorLog.Write("после обновления", ex); }   // новая версия уже стоит и открыта — это не помеха
                return true;
            }, delegate
            {
                view.Finish(Outcome.Good, "Готово!", "Открываю программу…", null);
                HideButtons();
                leave.Start();
            });
        }

        // Показать окно и вернуться, когда всё сделано, но не закрывать его: оно уйдёт, когда на экране будет окно программы.
        // Обычный Application.Run закрыл бы его сразу, и на его месте мелькнул бы рабочий стол
        public void RunToEnd()
        {
            Show();
            while (!ready && !IsDisposed) { Application.DoEvents(); Thread.Sleep(4); }
        }

        // ---------- для проверки: ничего не скачивают и не запускают
        // online — обновление из интернета, error — связь оборвалась, resume — после перезапуска, local — новая версия уже стояла
        public static UpdateForm Preview(string kind)
        {
            Action<Action<int>> quiet = delegate(Action<int> step) { for (int i = 0; i < UpdateView.Rest.Length; i++) { step(i); Thread.Sleep(600); } };
            if (kind == "resume" || kind == "local") return new UpdateForm(kind == "resume" ? "300,200," + Ui.Px(800) + "," + Ui.Px(560) + ",1500" : null, quiet);
            return new UpdateForm(Sample(), delegate(Action<int> step, Action<double, string> progress, CancellationToken stop)
            {
                step(0);
                for (int i = 0; i <= 30; i++)
                {
                    stop.ThrowIfCancellationRequested();
                    progress(i / 30.0, SampleProgress(i / 30.0));
                    Thread.Sleep(80);
                    if (kind == "error" && i == 18) throw new IOException(Lang.T("файл скачался не полностью"));
                }
                for (int i = 1; i < UpdateView.BeforeRestart; i++) { step(i); Thread.Sleep(500); }
            }, delegate { Thread.Sleep(900); });
        }

        static OnlineRelease Sample()
        {
            return new OnlineRelease { Version = "1.9", Size = 3460301, Notes = "## " + ReleaseNotes.Marker(Lang.Code) + "\n" + string.Join("\n", ReleaseNotes.Embedded(Lang.Code).Select(l => "- " + l)) };
        }

        static string SampleProgress(double part) { return string.Format("{0:N1} из {1:N1} МБ · {2:N1} МБ/с", 3.3 * part, 3.3, 5.1); }

        // Кадры окна: появление, что нового, скачивание, остальные шаги и итог
        public static void SaveFrames(string dir, string kind)
        {
            using (var f = Preview(kind))
            {
                bool before = f.install != null, error = kind == "error";
                f.SaveFrames(dir, before ? error ? 5200 : 6400 : 3600, delegate(int t)
                {
                    if (!before)
                    {
                        int first = f.view.Count - UpdateView.Rest.Length;
                        if (t == 0) f.busy = true;
                        for (int i = 0; i < UpdateView.Rest.Length; i++) if (t == i * 800) f.view.StepBegan(first + i);
                        if (t == 1600) { f.EndWork(); f.view.Finish(Outcome.Good, "Готово!", "Открываю программу…", null); f.HideButtons(); }
                        return;
                    }
                    if (t == 1000 || t == 1300) f.view.Wheel(-240);
                    if (t == 2000) { f.view.ShowWork(UpdateView.All); f.BeginWork(); f.StopButton("Отмена"); f.view.StepBegan(0); }
                    double part = (t - 2200) / 1600.0;
                    if (part >= 0 && part <= (error ? 0.7 : 1) && t % 200 == 0) { f.view.StepStatus(SampleProgress(part)); f.view.StepPart(0, part); }
                    if (error && t == 3400) { f.EndWork(); f.After(Lang.T("файл скачался не полностью")); }
                    if (error) return;
                    for (int i = 1; i <= UpdateView.BeforeRestart; i++) if (t == 3440 + i * 520) { f.view.StepBegan(i); f.OnStep(i); }
                });
            }
        }
    }

    // Содержимое окна обновления: что нового (первая страница), ход обновления и итог (они — в BrandView)
    class UpdateView : BrandView
    {
        // Первые три шага делает открытая программа, остальные — уже новая версия
        public static readonly string[] All = { "Скачиваю новую версию", "Проверяю подпись разработчика", "Меняю файл программы", "Закрываю старую версию", "Убираю старые файлы" };
        public const int BeforeRestart = 3;
        public static readonly string[] Rest = All.Skip(BeforeRestart).ToArray();

        readonly OnlineRelease release;      // null — новая версия уже стоит, осталось закончить
        readonly ScrollCard news;            // что нового; null — описания нет
        Rectangle head, label;
        string title = "", about = "";

        public UpdateView(OnlineRelease release) : base(release == null ? BuildInfo.Version : release.Version)
        {
            this.release = release;
            var lines = release == null ? new string[0] : ReleaseNotes.Lines(release.Notes, Lang.Code).ToArray();
            if (lines.Length > 0) Controls.Add(news = new ScrollCard(null, lines) { Visible = false, Ink = ink });
            // для программ чтения с экрана: окно рисует текст само
            AccessibleName = release == null ? WorkTitle : Lang.F("Вышла версия {0}", release.Version);
            AccessibleDescription = About;
        }

        public int Count { get { return steps.Count; } }

        string About
        {
            get
            {
                if (release == null) return "";
                return release.Size <= 0 ? Lang.F("Сейчас стоит версия {0}. Настройки и профили игр сохранятся.", BuildInfo.Version)
                    : Lang.F("Сейчас стоит версия {0}. Скачается {1} МБ с GitHub, настройки и профили игр сохранятся.", BuildInfo.Version, (release.Size / 1048576.0).ToString("N1"));
            }
        }

        protected override Control[] On(Page p) { return p == Page.Ask && news != null ? new Control[] { news } : new Control[0]; }
        protected override Rectangle[] Blocks { get { return news == null ? new[] { head } : new[] { head, label, Rectangle.Inflate(news.Bounds, 1, 1) }; } }
        protected override string WorkTitle { get { return Lang.T("Обновляю…"); } }
        protected override string WorkText { get { return Lang.T("Программа перезапустится сама."); } }

        public override int Arrange(int width, bool compact)
        {
            area = RightHalf(width);
            if (release == null) return Least(compact);
            title = TextWrap.Wrap(Lang.F("Вышла версия {0}", release.Version), Theme.Title, area.Width);
            about = TextWrap.Wrap(About, Theme.Body, area.Width);
            head = new Rectangle(area.X, Ui.Px(compact ? 12 : 20), area.Width, TextWrap.Measure(title, Theme.Title).Height + Ui.Px(2) + TextWrap.Measure(about, Theme.Body).Height);
            label = new Rectangle(area.X, head.Bottom + Ui.Px(compact ? 8 : 14), area.Width, Theme.Semibold.Height);
            return news == null ? Least(compact) : Math.Max(Least(compact), NewsTop + Math.Min(news.FullHeight(area.Width), Ui.Px(compact ? 200 : 300)) + Ui.Px(20));
        }

        int NewsTop { get { return label.Bottom + Ui.Px(8); } }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (news == null) return;
            int room = Height - NewsTop - Ui.Px(20);
            news.Bounds = new Rectangle(area.X, NewsTop, area.Width, Math.Max(1, Math.Min(news.FullHeight(area.Width), room)));
        }

        protected override void OnMouseWheel(MouseEventArgs e) { Wheel(e.Delta); base.OnMouseWheel(e); }
        public void Wheel(int delta) { if (Now == Page.Ask && news != null) news.Wheel(delta); }

        // Скачивание — самый долгий шаг: ему больше половины кольца, и кольцо идёт за скачанным
        protected override float At(int i, double part)
        {
            const float big = 0.6f;
            if (steps.Count != All.Length) return base.At(i, part);
            return i == 0 ? big * (float)part : big + (1 - big) * (float)((i - 1 + part) / (All.Length - 1));
        }

        public override void StepBegan(int i)
        {
            base.StepBegan(i);
            if (i == 0 && steps.Count == All.Length) StepPart(0, 0);
        }

        protected override void DrawPage(Graphics g, Page p)
        {
            int titleH = TextWrap.Measure(title, Theme.Title).Height;
            TextWrap.Draw(g, title, Theme.Title, new Rectangle(head.X - Ui.Px(1), head.Y, head.Width, titleH), Theme.Text, Theme.Bg);
            TextWrap.Draw(g, about, Theme.Body, new Rectangle(head.X, head.Y + titleH + Ui.Px(2), head.Width, head.Height), Theme.TextSecondary, Theme.Bg);
            if (news != null) TextRenderer.DrawText(g, Lang.T("Что нового"), Theme.Semibold, label, Theme.Text, Theme.Bg, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter);
        }
    }

    // Карточка «Вышла версия…» в меню программы. Встаёт на место шапки меню (на ней тот же значок), поэтому видна всегда, даже когда меню
    // не помещается целиком. Сияние — как у окна обновления: плывёт пару секунд, потом стоит, а под мышью оживает
    class UpdateCard : Control
    {
        public readonly RoundButton Button = new RoundButton { Accent = true, Fill = Color.White, Text = "Обновить сейчас", Visible = false };

        string title = "", text = "";
        readonly Control head;               // шапка меню
        readonly Image icon;
        readonly Glow glow = new Glow();
        readonly Tween seen = new Tween(1), flow = new Tween(0);
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer { Interval = 15 };
        float phase;
        int last, full;                      // full — высота карточки целиком: она вырастает из высоты шапки, и меню съезжает плавно
        bool over;

        public UpdateCard(Control head)
        {
            this.head = head;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Bg;
            Visible = false;
            Size = head.Size;
            Margin = head.Margin;
            try { using (var i = AppIcon.Load(Ui.Px(32))) icon = i.ToBitmap(); } catch { }
            Button.Height = Ui.Px(34);
            Controls.Add(Button);
            anim.Tick += delegate { Frame(); };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { anim.Dispose(); glow.Dispose(); if (icon != null) icon.Dispose(); }
            base.Dispose(disposing);
        }

        // Показать карточку: заголовок и строка под ним (уже на языке программы)
        public void Announce(string title, string text)
        {
            this.title = TextWrap.Wrap(title, Theme.Semibold, TextWidth);
            this.text = TextWrap.Wrap(text, Theme.Small, TextWidth);
            AccessibleName = title + ". " + text;
            int body = Math.Max(Ui.Px(32), TitleHeight + TextWrap.Measure(this.text, Theme.Small).Height);
            Button.Bounds = new Rectangle(Ui.Px(14), Ui.Px(14) + body + Ui.Px(12), Width - Ui.Px(28), Button.Height);
            full = Button.Bottom + Ui.Px(14);
            if (!Visible)
            {
                seen.To(0, 0);
                seen.To(1, 420);
                head.Visible = false;
                Visible = true;
                Wave();
            }
            Frame();
        }

        public bool Moving { get { return anim.Enabled; } }

        int TextLeft { get { return Ui.Px(14 + 32 + 12); } }
        int TextWidth { get { return Width - TextLeft - Ui.Px(12); } }
        int TitleHeight { get { return TextWrap.Measure(title, Theme.Semibold).Height; } }

        // Сияние плывёт, пока мышь на карточке, и ещё пару секунд. Потом карточка ничего не рисует и не тратит
        void Wave()
        {
            flow.To(1, 0);
            if (!over) flow.To(0, 2600);
            last = Motion.Now;
            anim.Start();
        }

        void Frame()
        {
            // Карточка не всегда узнаёт, что мышь ушла: можно соскочить прямо с кнопки или открыть поверх игру. Вечно плыть сияние не должно
            if (over && (Form.ActiveForm != FindForm() || !ClientRectangle.Contains(PointToClient(MousePosition)))) Over(false);
            bool moving = seen.Running || flow.Value > 0;   // спрашиваем до работы: последний кадр нарисует следующий шаг
            int now = Motion.Now;
            phase += Math.Max(0, now - last) / 1000f * flow.Value;
            last = now;
            Height = head.Height + (int)Math.Round((full - head.Height) * seen.Value);
            Button.Visible = !seen.Running;   // кнопка плавно проступать не умеет: встаёт на место в конце
            Invalidate();
            if (!moving) anim.Stop();
        }

        // Мышь на кнопке — тоже на карточке
        protected override void OnMouseEnter(EventArgs e) { Over(true); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Over(ClientRectangle.Contains(PointToClient(MousePosition))); base.OnMouseLeave(e); }
        void Over(bool on) { if (over == on) return; over = on; Wave(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            glow.Fill(g, ClientRectangle, phase, 0.85f);
            if (icon != null) g.DrawImage(icon, Ui.Px(14), Ui.Px(15), Ui.Px(32), Ui.Px(32));
            TextWrap.Draw(g, title, Theme.Semibold, new Rectangle(TextLeft, Ui.Px(12), TextWidth + Ui.Px(4), TitleHeight), Color.White, Color.Empty);
            TextWrap.Draw(g, text, Theme.Small, new Rectangle(TextLeft, Ui.Px(12) + TitleHeight, TextWidth + Ui.Px(4), Height), Ui.Hex("#C6D0DC"), Color.Empty);
            float v = seen.Value;
            if (v < 1) using (var b = new SolidBrush(Color.FromArgb((int)(255 * (1 - v)), BackColor))) g.FillRectangle(b, ClientRectangle);
        }
    }
}
