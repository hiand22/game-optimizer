using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Ползунок в стиле Windows 11
    class FluentSlider : Control
    {
        int min, max = 100, val, step = 1;
        int[] exact = { };
        bool drag, hover;
        public event EventHandler ValueChanged;

        public FluentSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Height = Ui.Px(30);
            Cursor = Cursors.Hand;
            BackColor = Theme.Bg;
            TabStop = true;
        }

        // exactValues — значения не по шагу, на которых ползунок тоже останавливается: заводское и то, что стоит сейчас
        public void Setup(int minimum, int maximum, int stepValue, int value, params int[] exactValues)
        {
            min = minimum; max = Math.Max(minimum, maximum); step = Math.Max(1, stepValue);
            exact = exactValues.Where(v => v >= min && v <= max).ToArray();
            val = Snap(value);
            Invalidate();
        }

        int Snap(int v)
        {
            v = Math.Max(min, Math.Min(max, v));
            int near = Math.Min(max, min + (int)Math.Round((v - min) / (double)step) * step);
            foreach (int e in exact) if (Math.Abs(e - v) < Math.Abs(near - v)) near = e;
            return near;
        }

        public int Value
        {
            get { return val; }
            set
            {
                int v = Snap(value);
                if (v == val) return;
                val = v;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        int Pad { get { return Ui.Px(10); } }
        int XFor(int v) { return Pad + (int)((Width - Pad * 2) * (max == min ? 0 : (v - min) / (double)(max - min))); }
        int ValFor(int x) { return min + (int)Math.Round((x - Pad) / (double)Math.Max(1, Width - Pad * 2) * (max - min)); }

        protected override void OnMouseDown(MouseEventArgs e) { if (Enabled) { drag = true; Focus(); Value = ValFor(e.X); } base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (drag) Value = ValFor(e.X); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { drag = false; base.OnMouseUp(e); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down) Value = val - step;
            if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up) Value = val + step;
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            int cy = Height / 2;
            float th = Ui.Px(4);
            var track = new RectangleF(Pad, cy - th / 2, Width - Pad * 2, th);
            using (var p = Theme.Round(track, th / 2)) using (var b = new SolidBrush(Color.FromArgb(90, 255, 255, 255))) g.FillPath(b, p);
            int x0 = XFor(Math.Max(min, Math.Min(max, 0))), x1 = XFor(val);
            if (min >= 0) x0 = XFor(min);
            var fill = new RectangleF(Math.Min(x0, x1), cy - th / 2, Math.Abs(x1 - x0), th);
            Color acc = Enabled ? Theme.AccentInk : Theme.TextDim;
            if (fill.Width > 0) using (var p = Theme.Round(fill, th / 2)) using (var b = new SolidBrush(acc)) g.FillPath(b, p);
            float r = Ui.Px(10), ri = Ui.Px(hover || drag ? 6 : 5);
            using (var b = new SolidBrush(Theme.Control)) g.FillEllipse(b, x1 - r, cy - r, r * 2, r * 2);
            using (var pen = new Pen(Color.FromArgb(Focused ? 120 : 50, 255, 255, 255))) g.DrawEllipse(pen, x1 - r, cy - r, r * 2, r * 2);
            using (var b = new SolidBrush(acc)) g.FillEllipse(b, x1 - ri, cy - ri, ri * 2, ri * 2);
        }
    }

    // Режим питания Windows (как в G-Helper): «Best Power Efficiency / Balanced / Best Performance» — режимы поверх
    // схемы «Сбалансированная»; «High Performance Plan» — схема максимальной производительности.
    static class WinPowerMode
    {
        [DllImport("powrprof.dll")] static extern uint PowerGetEffectiveOverlayScheme(out Guid g);
        [DllImport("powrprof.dll")] static extern uint PowerSetActiveOverlayScheme(Guid g);
        // Windows 11: режим, который выбрал человек, — отдельно от сети и от батареи, какая бы схема питания ни была включена
        [DllImport("powrprof.dll")] static extern uint PowerGetUserConfiguredACPowerMode(out Guid g);
        [DllImport("powrprof.dll")] static extern uint PowerGetUserConfiguredDCPowerMode(out Guid g);
        [DllImport("powrprof.dll")] static extern uint PowerSetUserConfiguredACPowerMode(ref Guid g);
        [DllImport("powrprof.dll")] static extern uint PowerSetUserConfiguredDCPowerMode(ref Guid g);
        public static readonly string[] Names = { "Best Power Efficiency", "Balanced", "Best Performance", "High Performance Plan" };
        static readonly Guid Efficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        static readonly Guid Performance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");

        public static Guid OverlayNow()
        {
            try { Guid g; return PowerGetEffectiveOverlayScheme(out g) == 0 ? g : Guid.Empty; }
            catch { return Guid.Empty; }
        }

        // 0…3 — как в списке; -1 — включена другая схема (например, «Экономия энергии» или схема производителя)
        public static int Current()
        {
            string s, n;
            Power.GetActive(out s, out n);
            if (s != null && !s.Equals(Power.Balanced, StringComparison.OrdinalIgnoreCase))
            {
                var b = Backup.Load();
                bool high = Power.IsHigh(s, n) || (!string.IsNullOrEmpty(b.PowerPlanNew) && s.Equals(b.PowerPlanNew, StringComparison.OrdinalIgnoreCase));
                return high ? 3 : -1;
            }
            var o = OverlayNow();
            return o == Efficiency ? 0 : o == Performance ? 2 : 1;
        }

        public static string CurrentName()
        {
            int m = Current();
            return m >= 0 ? Names[m] : Lang.T("другая схема питания");
        }

        static string HighPlan()
        {
            var b = Backup.Load();
            if (!string.IsNullOrEmpty(b.PowerPlanNew) && Power.Exists(b.PowerPlanNew)) return b.PowerPlanNew;   // своя схема «VR Optimizer»
            var own = Power.OwnPlans();
            if (own.Count > 0) return own[0];
            return Power.Exists(Power.Ultimate) ? Power.Ultimate : Power.High;
        }

        public static string Set(int mode)
        {
            string o;
            if (mode == 3)
            {
                string plan = HighPlan();
                if (!Power.Exists(plan)) return "схема «Высокая производительность» не найдена";
                return Util.Run("powercfg.exe", "/setactive " + plan, out o) == 0 ? null : "Windows не принял настройку";
            }
            if (Util.Run("powercfg.exe", "/setactive " + Power.Balanced, out o) != 0) return "Windows не принял настройку";
            try { return PowerSetActiveOverlayScheme(mode == 0 ? Efficiency : mode == 2 ? Performance : Guid.Empty) == 0 ? null : "Windows не принял настройку"; }
            catch (Exception ex) { return ex.Message; }
        }

        // Только режим поверх схемы «Сбалансированная», саму схему не меняет (для ноутбука): 0 — экономия, 1 — баланс, 2 — производительность
        public static string SetOverlay(int mode)
        {
            string s = Power.ActiveGuid();
            if (s == null || !s.Equals(Power.Balanced, StringComparison.OrdinalIgnoreCase)) return "режимы Windows работают только со схемой «Сбалансированная», а сейчас включена " + CurrentName();
            try { return PowerSetActiveOverlayScheme(mode == 0 ? Efficiency : mode == 2 ? Performance : Guid.Empty) == 0 ? null : "Windows не принял настройку"; }
            catch (Exception ex) { return ex.Message; }
        }

        public static readonly string BalancedMode = Guid.Empty.ToString();   // «Balanced» — режим Windows по умолчанию

        // Режим, который сейчас выбран от сети (ac) или от батареи (GUID). В Windows 10 такой функции нет: там виден только
        // режим того питания, от которого компьютер работает сейчас (onAc). null — узнать нельзя
        public static string UserMode(bool ac, bool onAc)
        {
            try { Guid g; if ((ac ? PowerGetUserConfiguredACPowerMode(out g) : PowerGetUserConfiguredDCPowerMode(out g)) == 0) return g.ToString(); }
            catch (EntryPointNotFoundException) { }
            return ac == onAc ? OverlayNow().ToString() : null;
        }

        // Вернуть режим от сети или от батареи. false — Windows не принял (в Windows 10 — и когда питание сейчас другое)
        public static bool SetUserMode(bool ac, bool onAc, string mode)
        {
            Guid g;
            if (!Guid.TryParse(mode, out g)) return false;
            try { return (ac ? PowerSetUserConfiguredACPowerMode(ref g) : PowerSetUserConfiguredDCPowerMode(ref g)) == 0; }
            catch (EntryPointNotFoundException) { }
            return ac == onAc && PowerSetActiveOverlayScheme(g) == 0;
        }

        public static string ModeName(string mode)
        {
            Guid g;
            if (!Guid.TryParse(mode, out g)) return "—";
            return g == Efficiency ? Names[0] : g == Performance ? Names[2] : Names[1];
        }

        public static string Restore(string scheme, string overlay)
        {
            string o;
            if (!Power.Exists(scheme)) scheme = Power.Balanced;   // прежнюю схему удалили — обычная схема Windows
            if (Util.Run("powercfg.exe", "/setactive " + scheme, out o) != 0) return "Windows не принял настройку";
            Guid g;
            if (overlay != null && Guid.TryParse(overlay, out g) && string.Equals(scheme, Power.Balanced, StringComparison.OrdinalIgnoreCase))
                try { PowerSetActiveOverlayScheme(g); } catch { }
            return null;
        }
    }

    // График кривой вентилятора (как в G-Helper): точки перетаскиваются мышкой
    class FanCurveChart : Control
    {
        public int[] Values = (int[])Tuning.ManCurve.Clone();
        public int MinPct = 30;
        public bool Snap = true, Editable = true;
        public string Title = "Профиль вентилятора видеокарты, % / °C";
        public double LiveTemp = double.NaN;
        public int LivePct = -1;
        public event EventHandler Changed;
        int drag = -1, hover = -1;
        const int T0 = 20, T1 = 110;

        public FanCurveChart()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
        }

        public void SetValues(int[] v) { Values = (int[])v.Clone(); Invalidate(); }

        Rectangle Plot { get { return new Rectangle(Ui.Px(52), Ui.Px(44), Math.Max(10, Width - Ui.Px(72)), Math.Max(10, Height - Ui.Px(88))); } }
        float X(double t) { var p = Plot; return p.Left + (float)((t - T0) / (T1 - T0) * p.Width); }
        float Y(double v) { var p = Plot; return p.Bottom - (float)(v / 100.0 * p.Height); }
        int VFromY(int y) { var p = Plot; return (int)Math.Round((p.Bottom - y) * 100.0 / Math.Max(1, p.Height)); }

        int Hit(Point pt)
        {
            int r = Ui.Px(12);
            for (int i = 0; i < Values.Length; i++)
            {
                float dx = pt.X - X(FanController.CurveTemps[i]), dy = pt.Y - Y(Values[i]);
                if (dx * dx + dy * dy <= r * r) return i;
            }
            return -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (Editable && Enabled && e.Button == MouseButtons.Left) { drag = Hit(e.Location); Capture = drag >= 0; }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { drag = -1; Capture = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (drag >= 0)
            {
                int v = VFromY(e.Y);
                if (Snap) v = (int)Math.Round(v / 5.0) * 5;
                v = Math.Max(MinPct, Math.Min(100, v));
                Values[drag] = v;
                for (int i = drag + 1; i < Values.Length; i++) if (Values[i] < v) Values[i] = v;   // с ростом температуры обороты не падают
                for (int i = drag - 1; i >= 0; i--) if (Values[i] > v) Values[i] = v;
                Invalidate();
                if (Changed != null) Changed(this, EventArgs.Empty);
            }
            else
            {
                int h = Editable && Enabled ? Hit(e.Location) : -1;
                if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.SizeNS : Cursors.Default; Invalidate(); }
            }
            base.OnMouseMove(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.FillCard(g, this, Theme.Card, Ui.Px(6));
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var p = Plot;
            TextRenderer.DrawText(g, Lang.T(Title), Theme.Semibold, new Rectangle(0, Ui.Px(10), Width, Ui.Px(26)), Theme.Text, Theme.Card,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextWrap.Flags);
            using (var grid = new Pen(Color.FromArgb(38, 255, 255, 255)))
            {
                for (int t = T0; t <= T1; t += 10)
                {
                    float x = X(t);
                    g.DrawLine(grid, x, p.Top, x, p.Bottom);
                    TextRenderer.DrawText(g, t.ToString(), Theme.Small, new Rectangle((int)x - Ui.Px(20), p.Bottom + Ui.Px(3), Ui.Px(40), Ui.Px(18)), Theme.TextDim, Theme.Card, TextFormatFlags.HorizontalCenter);
                }
                for (int v = 0; v <= 100; v += 10)
                {
                    float y = Y(v);
                    g.DrawLine(grid, p.Left, y, p.Right, y);
                    TextRenderer.DrawText(g, v + "%", Theme.Small, new Rectangle(0, (int)y - Ui.Px(9), p.Left - Ui.Px(6), Ui.Px(18)), Theme.TextDim, Theme.Card, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                }
            }
            // страховка: здесь программа всё равно поднимет обороты (80 °C → 75 %, 85 °C → 100 %)
            var safe = new[] { new PointF(X(80), p.Bottom), new PointF(X(80), Y(75)), new PointF(X(85), Y(75)), new PointF(X(85), Y(100)), new PointF(X(T1), Y(100)), new PointF(X(T1), p.Bottom) };
            using (var b = new SolidBrush(Color.FromArgb(40, 255, 80, 80))) g.FillPolygon(b, safe);
            // ниже минимума вентилятор не крутится медленнее
            using (var b = new SolidBrush(Color.FromArgb(22, 255, 255, 255))) g.FillRectangle(b, p.Left, Y(MinPct), p.Width, p.Bottom - Y(MinPct));

            var pts = Values.Select((v, i) => new PointF(X(FanController.CurveTemps[i]), Y(v))).ToList();
            Color acc = Editable && Enabled ? Theme.AccentInk : Theme.TextDim;
            var fill = new List<PointF>(pts) { new PointF(pts[pts.Count - 1].X, p.Bottom), new PointF(pts[0].X, p.Bottom) };
            using (var b = new SolidBrush(Color.FromArgb(Editable ? 45 : 20, acc))) g.FillPolygon(b, fill.ToArray());
            using (var pen = new Pen(acc, Math.Max(2f, Ui.Px(2)))) g.DrawLines(pen, pts.ToArray());
            for (int i = 0; i < pts.Count; i++)
            {
                float r = Ui.Px(i == hover || i == drag ? 8 : 6);
                using (var b = new SolidBrush(acc)) g.FillEllipse(b, pts[i].X - r, pts[i].Y - r, r * 2, r * 2);
            }
            int shown = drag >= 0 ? drag : hover;
            if (shown >= 0)
                TextRenderer.DrawText(g, FanController.CurveTemps[shown] + " °C → " + Values[shown] + "%", Theme.Semibold,
                    new Point((int)pts[shown].X - Ui.Px(40), (int)pts[shown].Y - Ui.Px(30)), Theme.Text, Theme.Card);
            if (!double.IsNaN(LiveTemp) && LivePct >= 0)
            {
                float lx = X(Math.Max(T0, Math.Min(T1, LiveTemp))), ly = Y(LivePct), r = Ui.Px(6);
                using (var pen = new Pen(Color.White, 2f)) g.DrawEllipse(pen, lx - r, ly - r, r * 2, r * 2);
                TextRenderer.DrawText(g, Lang.T("сейчас") + ": " + LiveTemp.ToString("0") + " °C → " + LivePct + "%", Theme.Small,
                    new Rectangle(p.Left, p.Bottom + Ui.Px(22), p.Width, Ui.Px(18)), Theme.TextSecondary, Theme.Card, TextFormatFlags.Right);
            }
        }
    }

    // Окно «Вручную» в стиле G-Helper: слева вкладки CPU / GPU, справа — кривая вентилятора. Окно растягивается.
    class TuneDialog : Form
    {
        public int Core, Mem, PowerW, FanPct, CpuMHz, PowerMode = -1;
        public string Fan, Cpu;
        public int[] Curve;
        public Action<bool> ShowCpuTab;   // для снимков экрана: true — вкладка CPU, false — GPU
        readonly FluentSlider sCore, sMem, sPower, sCpuMHz;
        readonly ComboBox cCpu, cMode, cPreset;
        readonly FanCurveChart chart;
        readonly Timer live;
        const int NoCap = 6000;   // крайнее правое положение ползунка — «без ограничения частоты»
        static readonly string[] PresetKeys = { "auto", "quiet", "turbo", "custom" };

        public TuneDialog(GpuOcInfo oc, OcPreset preset, string gpuName, bool laptop = false)
        {
            Text = Lang.T("Разгон и охлаждение — вручную");
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true; MinimizeBox = false; ShowInTaskbar = false; ShowIcon = false;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            Load += delegate { Native.DarkTitle(Handle); };
            var wa = Screen.PrimaryScreen.WorkingArea;
            MinimumSize = new Size(Math.Min(Ui.Px(900), wa.Width - 40), Math.Min(Ui.Px(600), wa.Height - 40));
            Size = new Size(Math.Min(Ui.Px(1180), wa.Width - 60), Math.Min(Ui.Px(800), wa.Height - 60));

            bool hasOc = oc != null && oc.Ok;
            int cur, mn, mx, df;
            bool hasPw = Nvml.PowerInfo(out cur, out mn, out mx, out df);
            bool hasFan = Nvml.Ready && Nvml.FanCount > 0;
            int LW = Ui.Px(laptop ? 490 : 370);     // ширина содержимого левой колонки (на ноутбуке она одна)
            int pageTop = Ui.Px(laptop ? 14 : 64);  // над страницей — вкладки CPU / GPU; на ноутбуке их нет

            // ---- справа: кривая вентилятора
            var right = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            var hdr = new Label { Text = Lang.T("Вентиляторы видеокарты (Fan Control)"), Font = new Font(Theme.FontSemi, 11f), ForeColor = Theme.Text, AutoSize = true, BackColor = Theme.Bg };
            cPreset = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Control, ForeColor = Theme.Text, Font = Theme.Body, Width = Ui.Px(260) };
            Native.DarkControl(cPreset, "DarkMode_CFD");
            ComboFit.Attach(cPreset);
            cPreset.Items.AddRange(new object[] { Lang.T("Auto — автоматика производителя"), "Silent", "Turbo", "Custom" });
            var snap = new CheckBox { Text = Lang.T("К сетке"), Checked = true, ForeColor = Theme.Text, BackColor = Theme.Bg, AutoSize = true, Font = Theme.Body };
            chart = new FanCurveChart { MinPct = hasFan ? Nvml.FanMin() : 30, Enabled = hasFan };
            var fanNote = new TextLabel
            {
                Text = hasFan ? "Тащи точки мышкой: сколько % вентилятора при какой температуре. Красная зона — страховка от перегрева. Работает, пока программа открыта. Кулерами процессора и корпуса управляет BIOS."
                              : "Управление вентиляторами для этой видеокарты недоступно.",
                Font = Theme.Small, ForeColor = Theme.TextDim, BackColor = Theme.Bg, AutoSize = false
            };
            right.Controls.AddRange(new Control[] { hdr, cPreset, snap, chart, fanNote });
            right.Layout += delegate
            {
                int pad = Ui.Px(8), w = right.Width - pad - Ui.Px(20);
                hdr.Location = new Point(pad, Ui.Px(22));
                cPreset.Location = new Point(right.Width - Ui.Px(20) - cPreset.Width, Ui.Px(16));
                snap.Location = new Point(cPreset.Left - Ui.Px(14) - snap.Width, Ui.Px(20));
                int top = Ui.Px(60);
                if (hdr.Right + Ui.Px(12) > snap.Left)
                {
                    // узкое окно: заголовок сверху, «К сетке» и пресеты — строкой ниже
                    cPreset.Top = Ui.Px(50); snap.Top = Ui.Px(54);
                    top = Ui.Px(94);
                }
                int nh = fanNote.GetPreferredSize(new Size(w, 0)).Height;
                fanNote.SetBounds(pad, right.Height - nh - Ui.Px(6), w, nh);
                chart.SetBounds(pad, top, w, Math.Max(Ui.Px(200), fanNote.Top - top - Ui.Px(10)));
            };

            // ---- слева: вкладки CPU / GPU
            var left = new Panel { Dock = DockStyle.Left, Width = LW + Ui.Px(52), BackColor = Theme.Bg };
            // переключатель CPU / GPU — в том же стиле, что режимы работы на «Главном»
            var tabs = new Segmented(new[] { "CPU", "GPU" });
            tabs.SetBounds(Ui.Px(20), Ui.Px(16), left.Width - Ui.Px(40), Ui.Px(36));
            var cpuPage = Page();
            var gpuPage = Page();
            left.Controls.AddRange(new Control[] { tabs, cpuPage, gpuPage });
            left.Layout += delegate { foreach (var pg in new[] { cpuPage, gpuPage }) pg.SetBounds(Ui.Px(8), pageTop, left.Width - Ui.Px(8), Math.Max(Ui.Px(100), left.Height - pageTop)); };
            Action<bool> showCpu = delegate(bool c)
            {
                bool changed = cpuPage.Visible != c;
                cpuPage.Visible = c; gpuPage.Visible = !c;
                tabs.Selected = c ? 0 : 1;
                tabs.Invalidate();
                if (changed) Slide.In(c ? cpuPage : gpuPage, Ui.Px(24), 180);   // CPU / GPU плавно встаёт на место
            };
            tabs.ItemClicked += delegate { showCpu(tabs.Clicked == 0); };
            ShowCpuTab = showCpu;

            // CPU
            Head(cpuPage, "Windows Power Mode", LW);
            var modes = new List<string> { "Default — не менять" };
            modes.AddRange(WinPowerMode.Names);
            cMode = Combo(cpuPage, modes.ToArray(), Tuning.ManPowerMode + 1, LW);
            Note(cpuPage, "Режим питания Windows. Сейчас: " + WinPowerMode.CurrentName() + ".", LW);
            Head(cpuPage, "CPU Boost", LW);
            var cpuItems = new List<string> { "Default — как в Windows (не менять)" };
            cpuItems.AddRange(CpuBoost.Titles);
            cCpu = Combo(cpuPage, cpuItems.ToArray(), Tuning.CpuVal(Tuning.ManCpu) + 1, LW);
            Note(cpuPage, "Как процессор сам поднимает частоту.", LW);
            Head(cpuPage, "Лимиты мощности", LW);
            double watts = CpuPower.Watts();
            Note(cpuPage, (laptop ? "" : "PL1/PL2 на настольных Intel — только в BIOS. ") + "Ограничь частоту — будет меньше ватт, тише и холоднее." +
                          (double.IsNaN(watts) ? "" : " Сейчас процессор берёт " + Math.Round(watts) + " Вт."), LW);
            sCpuMHz = SliderRow(cpuPage, "Max CPU Frequency", 1500, NoCap, 100, Tuning.ManCpuMHz > 0 ? Tuning.ManCpuMHz : NoCap,
                v => v >= NoCap ? "без ограничения" : v + " МГц", LW);
            Note(cpuPage, CpuInfo.Name + "." + (laptop ? "" : " " + CpuInfo.OcNote(CpuInfo.Name)), LW);

            // GPU: видеокарта в 3D — тащи мышкой, чтобы повернуть
            if (ThreeD.On) gpuPage.Controls.Add(new Model3DView { Mesh = Model3DFactory.Gpu(), Size = new Size(LW, Ui.Px(150)), Margin = new Padding(0, 0, 0, Ui.Px(2)) });
            Head(gpuPage, gpuName ?? "Видеокарта", LW);
            Note(gpuPage, preset.Family + " обычно держит " + preset.Typical + " (по отзывам владельцев). Напряжение не трогается.", LW);
            sCore = SliderRow(gpuPage, "Core Clock Offset", hasOc ? (int)Math.Max(oc.CoreMinMHz, -300) : 0, hasOc ? (int)Math.Min(oc.CoreMaxMHz, 600) : 0, 5,
                hasOc ? (int)Math.Round(oc.CoreMHz) : 0, v => (v > 0 ? "+" : "") + v + " МГц", LW, 0, hasOc ? (int)Math.Round(oc.CoreMHz) : 0);
            Note(gpuPage, "Прибавка к частоте ядра: больше FPS. Слишком много — вылеты.", LW);
            sMem = SliderRow(gpuPage, "Memory Clock Offset", hasOc ? (int)Math.Max(oc.MemMinMHz, -500) : 0, hasOc ? (int)oc.MemMaxMHz : 0, 50,
                hasOc ? (int)Math.Round(oc.MemMHz) : 0, v => (v > 0 ? "+" : "") + v + " МГц", LW, 0, hasOc ? (int)Math.Round(oc.MemMHz) : 0);
            Note(gpuPage, "Прибавка к частоте видеопамяти.", LW);
            sCore.Enabled = sMem.Enabled = hasOc;
            sPower = SliderRow(gpuPage, "Power Limit", hasPw ? mn : 0, hasPw ? mx : 0, 5, hasPw ? (Tuning.ManPowerW > 0 ? Tuning.ManPowerW : cur) : 0,
                v => v + " Вт" + (hasPw && df > 0 ? " (" + Math.Round(v * 100.0 / df) + " %)" : ""), LW, df, cur);
            sPower.Enabled = hasPw;
            Note(gpuPage, hasPw ? (mx <= df ? "Сколько ватт берёт видеокарта. Выше " + df + " Вт нельзя, ниже — тише и холоднее."
                                            : "Сколько ватт берёт видеокарта. Заводская — " + df + " Вт.")
                                : "Недоступно для этой видеокарты.", LW);

            // ---- кривая: пресеты и своя
            string fan0 = Tuning.ManFan == "fixed" ? "custom" : Tuning.ManFan;
            int pi = Math.Max(0, Array.IndexOf(PresetKeys, fan0));
            // своя кривая — отдельно от образцов: «Silent» и «Turbo» только показывают свою, «Custom» возвращает её
            int[] own = Tuning.ManFan == "fixed"
                ? Enumerable.Repeat(Math.Max(chart.MinPct, Tuning.ManFanPct), FanController.CurveTemps.Length).ToArray()   // так было в прежних версиях
                : (int[])Tuning.ManCurve.Clone();
            Action<int> loadPreset = delegate(int i)
            {
                chart.SetValues(i == 1 ? FanController.Sample(FanController.QuietCurve) : i == 2 ? FanController.Sample(FanController.TurboCurve) : own);
                chart.Editable = i != 0;
                chart.Invalidate();
            };
            cPreset.SelectedIndex = pi;
            loadPreset(pi);
            bool loading = false;
            cPreset.SelectedIndexChanged += delegate { if (!loading) loadPreset(cPreset.SelectedIndex); };
            chart.Changed += delegate
            {
                own = (int[])chart.Values.Clone();
                if (cPreset.SelectedIndex != 3) { loading = true; cPreset.SelectedIndex = 3; loading = false; }
            };
            snap.CheckedChanged += delegate { chart.Snap = snap.Checked; };
            cPreset.Enabled = snap.Enabled = hasFan;

            // живая точка: текущая температура и обороты
            live = new Timer { Interval = 2000 };
            live.Tick += delegate { chart.LiveTemp = Nvml.TempC(); chart.LivePct = Nvml.FanPct(); chart.Invalidate(); };
            live.Start();
            FormClosed += delegate { live.Stop(); live.Dispose(); };
            chart.LiveTemp = Nvml.TempC(); chart.LivePct = Nvml.FanPct();

            // ---- низ: кнопки
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(64), BackColor = Theme.Bg };
            var reset = Ui.NewButton("Сбросить", "#4B5563", 140, 10.5f);
            var ok = Ui.NewButton("Применить", "accent", 200, 10.5f);
            var cancel = Ui.NewButton("Отмена", "#4B5563", 120, 10.5f);
            cancel.DialogResult = DialogResult.Cancel;
            bottom.Controls.AddRange(new Control[] { reset, ok, cancel });
            bottom.Layout += delegate
            {
                int y = Ui.Px(14);
                reset.Location = new Point(Ui.Px(20), y);
                cancel.Location = new Point(bottom.Width - Ui.Px(20) - cancel.Width, y);
                ok.Location = new Point(cancel.Left - Ui.Px(10) - ok.Width, y);
            };
            reset.Click += delegate
            {
                sCore.Value = 0; sMem.Value = 0;
                if (hasPw) sPower.Value = df;
                sCpuMHz.Value = NoCap;
                cMode.SelectedIndex = 0; cCpu.SelectedIndex = 0;
                own = Tuning.NewCurve();
                cPreset.SelectedIndex = 0; loadPreset(0);
            };
            ok.Click += delegate
            {
                Core = sCore.Value; Mem = sMem.Value; PowerW = laptop ? 0 : sPower.Value;   // вкладки GPU на ноутбуке нет: мощность видеокарты не трогаем
                Cpu = cCpu.SelectedIndex <= 0 ? "keep" : (cCpu.SelectedIndex - 1).ToString();
                CpuMHz = sCpuMHz.Value >= NoCap ? 0 : sCpuMHz.Value;
                PowerMode = cMode.SelectedIndex - 1;
                Fan = PresetKeys[Math.Max(0, cPreset.SelectedIndex)];
                Curve = own;
                FanPct = own.Max();
                DialogResult = DialogResult.OK;
            };
            CancelButton = cancel;

            // порядок важен для раскладки: сначала низ на всю ширину, потом левая колонка, остальное — график
            if (laptop)
            {
                // на ноутбуке — только процессор: вентиляторы ноутбука здесь не настраиваются (ASUS — в G-Helper / Armoury Crate),
                // разгон видеокарты не делаем
                right.Visible = false; tabs.Visible = false; gpuPage.Visible = false; cpuPage.Visible = true;
                left.Dock = DockStyle.Fill;
            }
            Controls.Add(right);
            Controls.Add(left);
            Controls.Add(bottom);
            showCpu(true);
            if (laptop)
            {
                // одна колонка — окно по её размеру, а не на весь экран
                Text = Lang.T("Процессор ноутбука — вручную");
                FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false;
                MinimumSize = Size.Empty;
                ClientSize = new Size(LW + Ui.Px(52), Math.Min(wa.Height - Ui.Px(80), pageTop + cpuPage.GetPreferredSize(Size.Empty).Height + Ui.Px(8) + bottom.Height));
            }
        }

        static FlowLayoutPanel Page()
        {
            var p = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Bg, Padding = new Padding(Ui.Px(12), 0, Ui.Px(12), Ui.Px(8)) };
            Native.DarkControl(p);
            return p;
        }

        static int Raw(int scaled) { return (int)Math.Round(scaled / Ui.Scale); }

        static void Head(Control parent, string text, int w)
        {
            parent.Controls.Add(Ui.NewLabel(text, 11f, "#FFFFFF", true, 12, Raw(w)));
        }

        static void Note(Control parent, string text, int w)
        {
            parent.Controls.Add(Ui.NewLabel(text, 9.5f, "#9D9D9D", false, 4, Raw(w)));
        }

        static FluentSlider SliderRow(Control parent, string title, int min, int max, int step, int value, Func<int, string> fmt, int w, params int[] exact)
        {
            var head = new Panel { Size = new Size(w, Ui.Px(24)), BackColor = Theme.Bg, Margin = new Padding(0, Ui.Px(8), 0, 0) };
            var l1 = new Label { Text = Lang.T(title), Font = Theme.Body, ForeColor = Theme.TextSecondary, AutoSize = true, Location = new Point(0, Ui.Px(2)) };
            var l2 = new Label { Font = Theme.Semibold, ForeColor = Theme.Text, AutoSize = false, TextAlign = ContentAlignment.MiddleRight, Bounds = new Rectangle(w - Ui.Px(200), 0, Ui.Px(200), Ui.Px(24)) };
            head.Controls.Add(l1); head.Controls.Add(l2);
            var s = new FluentSlider { Width = w, Margin = new Padding(0) };
            s.Setup(min, max, step, value, exact);
            l2.Text = Lang.T(fmt(s.Value));
            s.ValueChanged += delegate { l2.Text = Lang.T(fmt(s.Value)); };
            parent.Controls.Add(head);
            parent.Controls.Add(s);
            return s;
        }

        static ComboBox Combo(Control parent, string[] items, int index, int w)
        {
            var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Control, ForeColor = Theme.Text, Font = Theme.Body, Width = w, Margin = new Padding(0, Ui.Px(6), 0, Ui.Px(2)) };
            Native.DarkControl(cb, "DarkMode_CFD");
            ComboFit.Attach(cb);
            cb.Items.AddRange(items.Select(x => (object)Lang.T(x)).ToArray());
            cb.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, index));
            parent.Controls.Add(cb);
            return cb;
        }
    }

    // Окно с текстом и несколькими кнопками-вариантами (например, «Выше среднего» / «Осторожно» / «Отмена»)
    class ButtonsDialog : Form
    {
        public int Choice = -1;

        public ButtonsDialog(string title, string text, string[] buttons, int accent)
        {
            Text = Lang.T(title);
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false; ShowIcon = false;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            Load += delegate { Native.DarkTitle(Handle); };
            int W = Ui.Px(620);
            var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(Ui.Px(22), Ui.Px(18), Ui.Px(22), Ui.Px(8)) };
            Controls.Add(layout);
            // NewLabel сам умножает ширину на масштаб экрана, а W уже умножено — поэтому передаём 620 без масштаба,
            // иначе текст переносится шире окна и обрезается справа (ошибка на масштабе 125%)
            var lbl = Ui.NewLabel(text, 10f, "#E0E0E0", false, 0, 620);
            layout.Controls.Add(lbl);

            var row = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(Ui.Px(22), Ui.Px(8), Ui.Px(22), Ui.Px(16)), BackColor = Theme.Bg };
            var cancel = Ui.NewButton("Отмена", "#4B5563", 110, 10.5f);
            cancel.Margin = new Padding(Ui.Px(8), 0, 0, 0);
            cancel.DialogResult = DialogResult.Cancel;
            row.Controls.Add(cancel);
            for (int i = buttons.Length - 1; i >= 0; i--)
            {
                int idx = i;
                var b = Ui.NewButton(buttons[i], i == accent ? "accent" : "#4B5563", 120, 10.5f);
                ((RoundButton)b).FitWidth(120);
                b.Margin = new Padding(Ui.Px(8), 0, 0, 0);
                b.Click += delegate { Choice = idx; DialogResult = DialogResult.OK; };
                row.Controls.Add(b);
            }
            Controls.Add(row);
            CancelButton = cancel;
            int h = lbl.GetPreferredSize(new Size(W, 0)).Height;
            ClientSize = new Size(W + Ui.Px(44), h + Ui.Px(18 + 8 + 16 + 8) + Ui.Px(36) + Ui.Px(30));
        }

        public static int Show(IWin32Window owner, string title, string text, string[] buttons, int accent)
        {
            using (var d = new ButtonsDialog(title, text, buttons, accent))
                return d.ShowDialog(owner) == DialogResult.OK ? d.Choice : -1;
        }
    }
}
