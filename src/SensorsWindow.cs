using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Окно «Датчики». Слева плитки устройств, справа всё о выбранном; вторая вкладка — что это за видеокарта. Внизу — «Поверх всех окон»,
    // запись в файл и сброс минимума с максимумом. Показатели собираются, только пока открыты датчики или идёт запись
    class SensorsWindow : Form
    {
        const int TabCard = 0, TabSensors = 1;
        public const int MinW = 760, MinH = 580;   // меньше — числам и кнопкам тесно (при масштабе 100 %)
        readonly Func<int> cores;
        readonly Segmented tabs;
        readonly Panel head, body, foot;
        readonly SensorBoard board = new SensorBoard(true);
        readonly CardView card = new CardView();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly ToggleSwitch topSwitch;
        readonly RoundButton logBtn, resetBtn, closeBtn;
        readonly Label topLabel, logLabel;
        SensorLog log;
        MonSnapshot logged;   // замер, который уже записан в файл
        bool sampling, cardLoadStarted;
        int tab = TabSensors;

        public int StartTab = -1;   // вкладка, с которой открыться; -1 — та, на которой окно закрыли
        public bool NoSave;         // окно для проверки: размер и вкладку не запоминать
        internal bool HoldForTest;  // показания выдуманы: настоящие датчики не спрашивать

        public SensorsWindow(Func<int> cpuCores)
        {
            cores = cpuCores;
            Text = Lang.T("Датчики") + " — " + Lang.T("Игровой оптимизатор");
            BackColor = Theme.Bg;
            Font = Theme.Body;
            try { Icon = AppIcon.Load(32); } catch { }
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            MinimumSize = new Size(Math.Min(Ui.Px(MinW), area.Width), Math.Min(Ui.Px(MinH), area.Height));
            Size = new Size(Saved("SensorsWinW", 920, MinimumSize.Width, area.Width), Saved("SensorsWinH", 760, MinimumSize.Height, area.Height));
            // снимки и самопроверка не должны мелькать на экране
            if (Program.TestRun) { StartPosition = FormStartPosition.Manual; Location = new Point(-30000, -30000); ShowInTaskbar = false; }

            head = new Panel { Dock = DockStyle.Top, Height = Ui.Px(56), BackColor = Theme.Bg };
            tabs = new Segmented(new[] { "Видеокарта", "Датчики" }) { Location = new Point(Ui.Px(14), Ui.Px(10)) };
            tabs.ItemClicked += delegate { ShowTab(tabs.Clicked); };
            head.Controls.Add(tabs);

            Color strip = Theme.Blend(Theme.Bg, Color.Black, 0.14f);
            foot = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(62), BackColor = strip };
            foot.Paint += delegate(object o, PaintEventArgs e) { using (var pen = new Pen(Theme.Stroke)) e.Graphics.DrawLine(pen, 0, 0, foot.Width, 0); };
            topSwitch = new ToggleSwitch { Checked = AppSettings.GetBool("SensorsTop", false), BackColor = strip };
            topSwitch.CheckedChanged += delegate { TopMost = topSwitch.Checked; AppSettings.SetBool("SensorsTop", topSwitch.Checked); };
            topLabel = new Label { Text = Lang.T("Поверх всех окон"), Font = Theme.Body, ForeColor = Theme.Text, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            topLabel.Size = new Size(TextRenderer.MeasureText(topLabel.Text, Theme.Body).Width + Ui.Px(4), Ui.Px(34));
            topLabel.Click += delegate { topSwitch.Checked = !topSwitch.Checked; };
            logBtn = Button("Остановить запись", 120);
            int stopW = logBtn.Width;
            logBtn.Text = Lang.T("Писать в файл");
            logBtn.FitWidth(120);
            logBtn.Width = Math.Max(logBtn.Width, stopW);   // надпись меняется, ширина — нет
            logBtn.Click += delegate { ToggleLog(); };
            resetBtn = Button("Сбросить", 100);
            resetBtn.Click += delegate { SysMonitor.ResetPeaks(); Feed(); };
            closeBtn = Button("Закрыть", 100);
            closeBtn.Click += delegate { Close(); };
            logLabel = new Label { Font = Theme.Small, ForeColor = Theme.TextDim, AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Height = Ui.Px(20) };
            logLabel.Click += delegate { ShowLogFile(); };
            foot.Controls.AddRange(new Control[] { topSwitch, topLabel, logBtn, resetBtn, closeBtn, logLabel });
            foot.Resize += delegate { LayoutFoot(); };

            body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            body.Controls.AddRange(new Control[] { board.Tiles, board.Details, card });
            body.Resize += delegate { LayoutBody(); };
            Controls.Add(body);
            Controls.Add(foot);
            Controls.Add(head);
            CancelButton = closeBtn;

            TopMost = topSwitch.Checked && !Program.TestRun;
            timer.Tick += delegate { Feed(); };
        }

        static RoundButton Button(string text, int min)
        {
            var b = new RoundButton { Text = Lang.T(text), Height = Ui.Px(34), Accent = false };
            b.FitWidth(min);
            return b;
        }

        static int Saved(string key, int def, int min, int max)
        {
            int v;
            return Math.Max(min, Math.Min(max, int.TryParse(AppSettings.GetString(key) ?? "", out v) ? v : Ui.Px(def)));
        }

        // «Поверх всех окон» слева, кнопки справа, под ними — куда идёт запись
        void LayoutFoot()
        {
            int x = foot.Width - Ui.Px(14), y = Ui.Px(14);
            foreach (var b in new[] { closeBtn, resetBtn, logBtn }) { x -= b.Width; b.Location = new Point(x, y); x -= Ui.Px(8); }
            topLabel.Location = new Point(Ui.Px(12), y);
            topSwitch.Location = new Point(topLabel.Right, y + (Ui.Px(34) - topSwitch.Height) / 2);
            logLabel.SetBounds(Ui.Px(14), Ui.Px(56), foot.Width - Ui.Px(28), Ui.Px(20));
        }

        void LayoutBody()
        {
            int pad = Ui.Px(14), w = body.Width - pad * 2, h = body.Height - pad, left = Math.Max(Ui.Px(216), Math.Min(Ui.Px(260), w / 4));
            board.Tiles.SetBounds(pad, 0, left, h);
            board.Details.SetBounds(pad + left + Ui.Px(10), 0, w - left - Ui.Px(10), h);
            card.SetBounds(pad, 0, w, h);
        }

        void Feed()
        {
            if (HoldForTest) return;
            var s = SysMonitor.Latest;
            bool fresh = SysMonitor.Fresh(s);
            var groups = Sensors.Build(fresh ? s : new MonSnapshot(), cores());
            if (tab == TabSensors) board.Feed(groups, Sensors.Live);
            if (log == null || !log.Active || !fresh || s == logged) return;   // один замер — одна строка: во время игры они реже, чем раз в секунду
            try
            {
                logged = s;
                log.Write(groups);
                if (log.FilePath != null) LogNote(Lang.T("Записываю в файл:") + " " + LogPlace());
            }
            catch (Exception ex)
            {
                // диск полон, файл занят или нет прав: останавливаем запись, а не роняем окно на каждом тике таймера
                ErrorLog.Write("запись датчиков", ex);
                log.Stop();
                logBtn.Text = Lang.T("Писать в файл");
                LogNote(Lang.T("Не получилось записать файл"));
                SetSampling(tab == TabSensors);
            }
        }

        // ---------- запись в файл
        // Имя файла — первым: не хватит места, обрежется папка, а не имя
        string LogPlace() { return Path.GetFileName(log.FilePath) + " · " + Path.GetDirectoryName(log.FilePath); }

        // Строка под кнопками: куда идёт запись. Пустая места не занимает
        internal void LogNote(string text)
        {
            if (logLabel.Text == text) return;
            logLabel.Text = text;
            logLabel.Cursor = log != null && log.FilePath != null ? Cursors.Hand : Cursors.Default;
            foot.Height = Ui.Px(text.Length > 0 ? 84 : 62);
        }

        // Щелчок по строке с файлом — показать его в Проводнике
        void ShowLogFile()
        {
            string path = log != null ? log.FilePath : null;
            if (path == null || !File.Exists(path)) return;
            try { using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Util.SysPath("explorer.exe"), "/select,\"" + path + "\"") { UseShellExecute = false })) { } }
            catch (Exception ex) { ErrorLog.Write("папка с записью датчиков", ex); }
        }

        // Пока запись включена, программа собирает датчики и на другой вкладке
        void ToggleLog()
        {
            if (log != null && log.Active)
            {
                log.Stop();
                logBtn.Text = Lang.T("Писать в файл");
                LogNote(log.FilePath != null ? Lang.F("Сохранено: {0}", LogPlace()) : "");
                SetSampling(tab == TabSensors);
                return;
            }
            try
            {
                if (log == null) log = new SensorLog();
                log.Begin();
                logged = null;
                logBtn.Text = Lang.T("Остановить запись");
                LogNote(Lang.T("Записываю в файл:") + " …");
                SetSampling(true);
                Feed();
            }
            catch (Exception ex)
            {
                ErrorLog.Write("запись датчиков", ex);
                LogNote(Lang.T("Не получилось записать файл"));
            }
        }

        // ---------- вкладки
        void ShowTab(int i)
        {
            bool changed = tab != i;
            tab = i;
            tabs.Selected = i;
            board.Tiles.Visible = board.Details.Visible = i == TabSensors;
            card.Visible = i == TabCard;
            if (changed)
            {
                card.Rewind();
                Slide.In(i == TabSensors ? (Control)board.Details : card, Ui.Px(24), 180);
                if (i == TabSensors) Slide.In(board.Tiles, Ui.Px(24), 180);
            }
            SetSampling(i == TabSensors || (log != null && log.Active));
            if (i == TabSensors) Feed(); else LoadCardData();
        }

        void SetSampling(bool on)
        {
            if (on == sampling || HoldForTest) return;
            sampling = on;
            SysMonitor.EverySecond = on;
            if (on) { SysMonitor.Acquire(); timer.Start(); }
            else { timer.Stop(); SysMonitor.Release(); }
        }

        // Данные о видеокарте читаются один раз, в фоне (nvidia-smi и Windows отвечают за сотни миллисекунд)
        void LoadCardData()
        {
            if (cardLoadStarted || HoldForTest) return;
            cardLoadStarted = true;
            var t = new System.Threading.Thread(delegate ()
            {
                GpuCardData data = null;
                try { data = GpuCard.Read(); } catch { }
                try { BeginInvoke(new Action(delegate { card.Show(data ?? new GpuCardData()); })); } catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        // Открыть сразу на нужной вкладке: из «Разгона и охлаждения» удобнее видеокарта, с «Главного» — датчики
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try { Native.DarkTitle(Handle); Native.PlainCaption(Handle); } catch { }
            string was = AppSettings.GetString("SensorsTab");
            ShowTab(StartTab >= 0 ? StartTab : was == "0" ? TabCard : TabSensors);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // запоминаем размер (не свёрнутого и не развёрнутого на весь экран окна) и вкладку
            if (!NoSave)
            {
                var rb = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                AppSettings.SetString("SensorsWinW", rb.Width.ToString());
                AppSettings.SetString("SensorsWinH", rb.Height.ToString());
                AppSettings.SetString("SensorsTab", tab.ToString());
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (log != null) log.Dispose();
            SetSampling(false);
            timer.Dispose();
            base.OnFormClosed(e);
        }

        // ---------- для проверки
        internal SensorBoard BoardForTest { get { return board; } }
        internal CardView CardForTest { get { return card; } }
        internal Panel FootForTest { get { return foot; } }
        internal void ShowTabForTest(int i) { ShowTab(i); Util.Wait(0.26); }   // вкладка доезжает до места
    }

    // Кнопка «В отдельном окне» в «Датчиках»: окно открывается один раз, дальше — просто показывается
    partial class MainForm
    {
        SensorsWindow sensorsWin;

        void OpenSensorsWindow()
        {
            if (sensorsWin == null || sensorsWin.IsDisposed) sensorsWin = new SensorsWindow(() => cpuCores) { NoSave = Program.TestRun };
            if (sensorsWin.WindowState == FormWindowState.Minimized) sensorsWin.WindowState = FormWindowState.Normal;
            if (!sensorsWin.Visible) sensorsWin.Show();
            sensorsWin.BringToFront();
        }
    }
}
