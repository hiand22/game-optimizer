using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Окно «Датчики», как GPU-Z: три вкладки — «Видеокарта» (что это за карта), «Датчики» (живые цифры),
    // «Расширенно» (BIOS и лимит мощности), внизу — «Поверх всех окон» и «Закрыть».
    // Сбор показателей идёт только на вкладке «Датчики» (SysMonitor.Acquire / Release): на других вкладках ничего не опрашивается.
    class SensorsWindow : Form
    {
        const int TabCard = 0, TabSensors = 1, TabAdvanced = 2;
        readonly Func<int> cores;
        readonly Segmented tabs;
        readonly Panel body, sensorScroll, cardScroll, advScroll;
        readonly SensorTable table;
        readonly InfoTable cardTable, advTable;
        readonly Label loading;
        readonly System.Windows.Forms.Timer timer;
        readonly ToggleSwitch topSwitch;
        readonly RoundButton resetBtn, closeBtn, logBtn;
        readonly Label logLabel;
        SensorLog log;
        bool sampling, cardLoadStarted;
        int tab = TabSensors;

        public SensorsWindow(Func<int> cpuCores)
        {
            cores = cpuCores;
            Text = Lang.T("Датчики") + " — " + Lang.T("Игровой оптимизатор");
            BackColor = Theme.Bg;
            Font = Theme.Body;
            Size = new Size(Clamp(ReadInt(AppSettings.GetString("SensorsW"), 760), 420, 2400), Clamp(ReadInt(AppSettings.GetString("SensorsH"), 620), 300, 1800));
            MinimumSize = new Size(560, 300);
            try { Icon = AppIcon.Load(32); } catch { }

            // Шапка: вкладки
            var head = new Panel { Dock = DockStyle.Top, Height = Ui.Px(50), BackColor = Theme.Bg };
            tabs = new Segmented(new[] { "Видеокарта", "Датчики", "Расширенно" });
            tabs.Location = new Point(Ui.Px(12), Ui.Px(8));
            tabs.ItemClicked += delegate { ShowTab(tabs.Clicked); };
            head.Controls.Add(tabs);

            // Низ: «Поверх всех окон» и «Закрыть»
            var foot = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(52), BackColor = Theme.Bg };
            var topLabel = new Label { Text = Lang.T("Поверх всех окон"), Font = Theme.Body, ForeColor = Theme.TextSecondary, AutoSize = true };
            int labelW = TextRenderer.MeasureText(topLabel.Text, Theme.Body).Width;
            topLabel.Location = new Point(Ui.Px(14), Ui.Px(15));
            topSwitch = new ToggleSwitch { Checked = AppSettings.GetBool("SensorsTop", false) };
            topSwitch.Location = new Point(Ui.Px(14) + labelW + Ui.Px(14), Ui.Px(12));
            topSwitch.CheckedChanged += delegate { TopMost = topSwitch.Checked; AppSettings.SetBool("SensorsTop", topSwitch.Checked); };
            logBtn = new RoundButton { Text = Lang.T("Писать в файл"), Height = Ui.Px(34), Accent = false };
            logBtn.FitWidth(150);
            logBtn.Location = new Point(topSwitch.Right + Ui.Px(20), Ui.Px(9));
            logBtn.Click += delegate { ToggleLog(); };
            logLabel = new Label { Text = "", Font = Theme.Small, ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(logBtn.Right + Ui.Px(10), Ui.Px(17)) };
            closeBtn = new RoundButton { Text = Lang.T("Закрыть"), Height = Ui.Px(34), Accent = false };
            closeBtn.FitWidth(120);
            closeBtn.Click += delegate { Close(); };
            foot.Controls.Add(topLabel);
            foot.Controls.Add(topSwitch);
            foot.Controls.Add(logBtn);
            foot.Controls.Add(logLabel);
            foot.Controls.Add(closeBtn);
            foot.Resize += delegate { closeBtn.Location = new Point(foot.Width - closeBtn.Width - Ui.Px(14), Ui.Px(9)); };

            // Середина: три вкладки в одном месте — видна только выбранная
            body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };

            sensorScroll = new Panel { AutoScroll = true, BackColor = Theme.Bg };
            Native.DarkControl(sensorScroll);   // тёмная полоса прокрутки, как в остальной программе
            table = new SensorTable();
            resetBtn = new RoundButton { Text = Lang.T("Сбросить"), Height = Ui.Px(34), Accent = false };
            resetBtn.FitWidth(130);
            resetBtn.Click += delegate { SysMonitor.ResetPeaks(); table.ResetMinMax(); Feed(); };
            table.Action = resetBtn;
            table.Controls.Add(resetBtn);
            sensorScroll.Controls.Add(table);
            sensorScroll.Resize += delegate { Relayout(); };

            cardScroll = new Panel { AutoScroll = true, BackColor = Theme.Bg };
            Native.DarkControl(cardScroll);
            cardTable = new InfoTable();
            loading = new Label { Text = Lang.T("Читаю данные видеокарты…"), Font = Theme.Body, ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(Ui.Px(16), Ui.Px(12)) };
            cardScroll.Controls.Add(cardTable);
            cardScroll.Controls.Add(loading);
            cardScroll.Resize += delegate { RelayoutInfo(); };

            advScroll = new Panel { AutoScroll = true, BackColor = Theme.Bg };
            Native.DarkControl(advScroll);
            advTable = new InfoTable();
            advScroll.Controls.Add(advTable);
            advScroll.Resize += delegate { RelayoutInfo(); };

            body.Controls.Add(sensorScroll);
            body.Controls.Add(cardScroll);
            body.Controls.Add(advScroll);
            body.Resize += delegate { LayoutPages(); };

            Controls.Add(body);
            Controls.Add(foot);
            Controls.Add(head);

            TopMost = topSwitch.Checked;
            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += delegate { if (tab == TabSensors || (log != null && log.Active)) Feed(); };
            LayoutPages();
        }

        static int Clamp(int v, int min, int max) { return Math.Max(min, Math.Min(max, v)); }

        static int ReadInt(string s, int def)
        {
            int v;
            return int.TryParse(s ?? "", out v) ? v : def;
        }

        // Все три вкладки занимают всё место под шапкой
        void LayoutPages()
        {
            foreach (var p in new[] { sensorScroll, cardScroll, advScroll })
                p.SetBounds(0, 0, body.ClientSize.Width, body.ClientSize.Height);
        }

        void Relayout()
        {
            int w = Math.Max(200, sensorScroll.ClientSize.Width);
            table.SetBounds(0, 0, w, table.HeightFor(w));
        }

        void RelayoutInfo()
        {
            int w = Math.Max(200, cardScroll.ClientSize.Width);
            cardTable.SetBounds(0, 0, w, cardTable.HeightFor(w));
            advTable.SetBounds(0, 0, w, advTable.HeightFor(w));
        }

        void Feed()
        {
            var s = SysMonitor.Latest;
            var groups = Sensors.Build(s, cores());
            if (tab == TabSensors) { table.Feed(groups, s.RamTotalGB > 0); Relayout(); }
            if (log != null && log.Active)
            {
                try
                {
                    log.Write(groups);
                    if (log.FilePath != null) logLabel.Text = Lang.T("Записываю в файл:") + " " + Path.GetFileName(log.FilePath);
                }
                catch (Exception ex)
                {
                    // диск полон, файл занят или нет прав: останавливаем запись, а не роняем окно на каждом тике таймера
                    ErrorLog.Write("запись датчиков", ex);
                    log.Stop();
                    logBtn.Text = Lang.T("Писать в файл");
                    logLabel.Text = Lang.T("Не получилось записать файл");
                    SetSampling(tab == TabSensors);
                }
            }
        }

        // Кнопка «Писать в файл»: пока запись включена, программа собирает датчики даже на другой вкладке
        void ToggleLog()
        {
            if (log != null && log.Active)
            {
                log.Stop();
                logBtn.Text = Lang.T("Писать в файл");
                logLabel.Text = "";
                SetSampling(tab == TabSensors);
                return;
            }
            try
            {
                if (log == null) log = new SensorLog();
                log.Begin();
                logBtn.Text = Lang.T("Остановить запись");
                logLabel.Text = Lang.T("Записываю в файл:") + " …";
                SetSampling(true);
                Feed();
            }
            catch (Exception ex)
            {
                ErrorLog.Write("запись датчиков", ex);
                logLabel.Text = Lang.T("Не получилось записать файл");
            }
        }

        // для снимков экрана (--screenshots): переключает вкладку, как щелчок по ней
        // для снимков: вкладка, с которой окно открывается (как при запоминании вкладки), -1 — как в настройках
        public int StartTab = -1;
        public bool NoSave;   // для снимков: не записывать размер и вкладку в настройки

        public void ShowTabForTest(int i)
        {
            ShowTab(i);
            // дать вкладке доехать до места (плавный переход ≈ 180 мс), иначе снимок попадёт на середину анимации
            int until = Environment.TickCount + 260;
            while (Environment.TickCount < until) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
        }

        // для снимков: прокрутка вкладки «Видеокарта» (как колесом мыши)
        public void ScrollCardForTest(int y) { cardScroll.AutoScrollPosition = new Point(0, y); }
        // для снимков: прокрутка таблицы датчиков (чтобы увидеть строки процессора)
        public void ScrollSensorsForTest(int y) { sensorScroll.AutoScrollPosition = new Point(0, y); }

        void ShowTab(int i)
        {
            bool changed = tab != i;
            tab = i;
            tabs.Selected = i;
            // вкладка всегда открывается сверху: прокрутка прежнего просмотра не должна прятать заголовок
            if (changed)
            {
                sensorScroll.AutoScrollPosition = Point.Empty;
                cardScroll.AutoScrollPosition = Point.Empty;
                advScroll.AutoScrollPosition = Point.Empty;
            }
            sensorScroll.Visible = i == TabSensors;
            cardScroll.Visible = i == TabCard;
            advScroll.Visible = i == TabAdvanced;
            // новая вкладка плавно встаёт на место (при повторном нажатии той же вкладки — без анимации)
            if (changed) Slide.In(i == TabSensors ? (Control)table : i == TabCard ? cardTable : advTable, Ui.Px(24), 180);
            SetSampling(i == TabSensors || (log != null && log.Active));
            if (i == TabSensors) Feed();
            else LoadCardData();
        }

        // Сбор показателей — только пока открыта вкладка «Датчики»
        void SetSampling(bool on)
        {
            if (on == sampling) return;
            sampling = on;
            if (on) { SysMonitor.Acquire(); timer.Start(); }
            else { timer.Stop(); SysMonitor.Release(); }
        }

        // Данные о видеокарте читаются один раз, в фоне (nvidia-smi и Windows отвечают за сотни миллисекунд)
        void LoadCardData()
        {
            if (cardLoadStarted) return;
            cardLoadStarted = true;
            var t = new System.Threading.Thread(delegate ()
            {
                GpuCardData data = null;
                try { data = GpuCard.Read(); } catch { }
                try { BeginInvoke(new Action(delegate { ApplyCardData(data ?? new GpuCardData()); })); } catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        void ApplyCardData(GpuCardData d)
        {
            cardTable.Groups = GpuCard.CardPage(d);
            advTable.Groups = GpuCard.AdvancedPage(d);
            loading.Visible = false;
            RelayoutInfo();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try { Native.DarkTitle(Handle); Native.PlainCaption(Handle); } catch { }
            ShowTab(StartTab >= 0 ? StartTab : Clamp(ReadInt(AppSettings.GetString("SensorsTab"), TabSensors), TabCard, TabAdvanced));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // запоминаем размер (не свёрнутого и не развёрнутого на весь экран окна)
            // окна для снимков (NoSave) не трогают настройки пользователя
            if (!NoSave)
            {
                var rb = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                AppSettings.SetString("SensorsW", rb.Width.ToString());
                AppSettings.SetString("SensorsH", rb.Height.ToString());
                AppSettings.SetString("SensorsTab", tab.ToString());   // откроется на той же вкладке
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
    }

    // Кнопка «В отдельном окне» на странице «Датчики»: окно открывается один раз, дальше — просто показывается
    partial class MainForm
    {
        SensorsWindow sensorsWin;

        void OpenSensorsWindow()
        {
            if (sensorsWin == null || sensorsWin.IsDisposed) sensorsWin = new SensorsWindow(() => cpuCores);
            if (sensorsWin.WindowState == FormWindowState.Minimized) sensorsWin.WindowState = FormWindowState.Normal;
            if (!sensorsWin.Visible) sensorsWin.Show();
            sensorsWin.BringToFront();
        }
    }
}
