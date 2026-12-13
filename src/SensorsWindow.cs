using System;
using System.Drawing;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Датчики в отдельном окне, как GPU-Z: можно держать рядом с игрой, а по желанию — поверх всех окон.
    // Пока окно открыто, программа собирает показатели (SysMonitor.Acquire); закрыли — сбор прекращается.
    class SensorsWindow : Form
    {
        readonly Func<int> cores;
        readonly SensorTable table;
        readonly Panel scroll;
        readonly Timer timer;
        readonly ToggleSwitch topSwitch;
        readonly RoundButton resetBtn;
        bool acquired;

        public SensorsWindow(Func<int> cpuCores)
        {
            cores = cpuCores;
            Text = Lang.T("Датчики") + " — " + Lang.T("Игровой оптимизатор");
            BackColor = Theme.Bg;
            Font = Theme.Body;
            Size = new Size(Clamp(ReadInt(AppSettings.GetString("SensorsW"), 760), 420, 2400), Clamp(ReadInt(AppSettings.GetString("SensorsH"), 620), 300, 1800));
            MinimumSize = new Size(360, 260);
            try { Icon = AppIcon.Load(32); } catch { }

            // Шапка: «Поверх всех окон»
            var head = new Panel { Dock = DockStyle.Top, Height = Ui.Px(44), BackColor = Theme.Bg };
            var topLabel = new Label { Text = Lang.T("Поверх всех окон"), Font = Theme.Body, ForeColor = Theme.TextSecondary, AutoSize = true };
            int labelW = TextRenderer.MeasureText(topLabel.Text, Theme.Body).Width;
            topLabel.Location = new Point(Ui.Px(14), Ui.Px(12));
            topSwitch = new ToggleSwitch { Checked = AppSettings.GetBool("SensorsTop", false) };
            topSwitch.Location = new Point(Ui.Px(14) + labelW + Ui.Px(14), Ui.Px(9));
            topSwitch.CheckedChanged += delegate { TopMost = topSwitch.Checked; AppSettings.SetBool("SensorsTop", topSwitch.Checked); };
            head.Controls.Add(topLabel);
            head.Controls.Add(topSwitch);

            // Таблица в прокручиваемой области: высота — по числу строк
            resetBtn = new RoundButton { Text = Lang.T("Сбросить"), Height = Ui.Px(34), Accent = false };
            resetBtn.FitWidth(130);
            resetBtn.Click += delegate { SysMonitor.ResetPeaks(); table.ResetMinMax(); Feed(); };
            scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Bg };
            table = new SensorTable();
            table.Action = resetBtn;
            table.Controls.Add(resetBtn);
            scroll.Controls.Add(table);
            scroll.Resize += delegate { Relayout(); };

            Controls.Add(scroll);   // сначала «заполнение», потом шапка — так шапка остаётся сверху
            Controls.Add(head);

            TopMost = topSwitch.Checked;
            timer = new Timer { Interval = 1000 };
            timer.Tick += delegate { Feed(); };
        }

        static int Clamp(int v, int min, int max) { return Math.Max(min, Math.Min(max, v)); }

        static int ReadInt(string s, int def)
        {
            int v;
            return int.TryParse(s ?? "", out v) ? v : def;
        }

        void Relayout()
        {
            int w = Math.Max(200, scroll.ClientSize.Width);
            table.Width = w;
            table.Height = table.HeightFor(w);
        }

        void Feed()
        {
            var s = SysMonitor.Latest;
            table.Feed(Sensors.Build(s, cores()), s.RamTotalGB > 0);
            Relayout();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try { Native.DarkTitle(Handle); Native.PlainCaption(Handle); } catch { }
            SysMonitor.Acquire();
            acquired = true;
            Feed();
            timer.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // запоминаем размер (не свёрнутого и не развёрнутого на весь экран окна)
            var rb = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            AppSettings.SetString("SensorsW", rb.Width.ToString());
            AppSettings.SetString("SensorsH", rb.Height.ToString());
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Stop();
            timer.Dispose();
            if (acquired) { SysMonitor.Release(); acquired = false; }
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
