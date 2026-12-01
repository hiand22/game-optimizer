using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Данные видеокарты NVIDIA из официальной утилиты nvidia-smi (ставится вместе с драйвером)
    class GpuSample
    {
        public bool Ok;
        public string Name = "", PState = "";
        public double Temp = double.NaN, TempHeadroom = double.NaN, Util = double.NaN, MemUtil = double.NaN;
        public double CoreMHz = double.NaN, MemMHz = double.NaN, MaxCoreMHz = double.NaN, MaxMemMHz = double.NaN;
        public double VramUsedMB = double.NaN, VramTotalMB = double.NaN;
        public double PowerW = double.NaN, PowerLimitW = double.NaN, PowerMaxW = double.NaN, PowerMinW = double.NaN, PowerDefaultW = double.NaN, FanPct = double.NaN;
        public double PcieGen = double.NaN, PcieWidth = double.NaN;
        public List<string> Throttle = new List<string>();
    }

    static class NvSmi
    {
        public static string ExePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"); } }
        public static bool Available { get { return File.Exists(ExePath); } }

        const string FullFields = "name,temperature.gpu,temperature.gpu.tlimit,utilization.gpu,utilization.memory,clocks.gr,clocks.mem,clocks.max.gr,clocks.max.mem," +
            "memory.used,memory.total,power.draw,power.limit,power.max_limit,power.min_limit,power.default_limit,fan.speed,pstate,pcie.link.gen.current,pcie.link.width.current," +
            "clocks_event_reasons.sw_power_cap,clocks_event_reasons.hw_slowdown,clocks_event_reasons.sw_thermal_slowdown,clocks_event_reasons.hw_thermal_slowdown";
        const string BasicFields = "name,temperature.gpu,utilization.gpu,utilization.memory,clocks.gr,clocks.mem,clocks.max.gr,clocks.max.mem,memory.used,memory.total,power.draw,power.limit,fan.speed,pstate";
        static bool useBasic;

        static double D(string s)
        {
            double v;
            s = (s ?? "").Trim();
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : double.NaN;
        }

        static GpuSample Parse(string line, bool basic)
        {
            var s = new GpuSample();
            if (string.IsNullOrEmpty(line)) return s;
            var f = line.Split(',').Select(x => x.Trim()).ToArray();
            int i = 0;
            Func<string> next = () => i < f.Length ? f[i++] : "";
            s.Name = next(); s.Temp = D(next());
            if (!basic) s.TempHeadroom = D(next());
            s.Util = D(next()); s.MemUtil = D(next());
            s.CoreMHz = D(next()); s.MemMHz = D(next()); s.MaxCoreMHz = D(next()); s.MaxMemMHz = D(next());
            s.VramUsedMB = D(next()); s.VramTotalMB = D(next());
            s.PowerW = D(next()); s.PowerLimitW = D(next());
            if (!basic) { s.PowerMaxW = D(next()); s.PowerMinW = D(next()); s.PowerDefaultW = D(next()); }
            s.FanPct = D(next()); s.PState = next();
            if (!basic)
            {
                s.PcieGen = D(next()); s.PcieWidth = D(next());
                string[] names = { "лимит мощности", "аппаратное снижение", "перегрев (драйвер)", "перегрев (аппаратно)" };
                for (int k = 0; k < names.Length; k++) if (next() == "Active") s.Throttle.Add(names[k]);
            }
            s.Ok = !double.IsNaN(s.Temp) || !double.IsNaN(s.Util);
            return s;
        }

        public static GpuSample QueryOnce()
        {
            if (!Available) return new GpuSample();
            string o = Util.Run(ExePath, "--query-gpu=" + (useBasic ? BasicFields : FullFields) + " --format=csv,noheader,nounits");
            if (!useBasic && o.IndexOf("not a valid field", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                useBasic = true;
                o = Util.Run(ExePath, "--query-gpu=" + BasicFields + " --format=csv,noheader,nounits");
            }
            string line = o.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            return Parse(line, useBasic);
        }
    }

    // Снимок всех показателей
    class MonSnapshot
    {
        public GpuSample Gpu = new GpuSample();
        public double CpuUsage = double.NaN, CpuMHz = double.NaN, CpuBaseMHz = double.NaN, CpuTemp = double.NaN;
        public double[] Cores = new double[0];
        public double RamTotalGB, RamUsedGB, RamPct;
        public double DiskPct = double.NaN, DiskReadMBs = double.NaN, DiskWriteMBs = double.NaN;
        public double NetDownMbit = double.NaN, NetUpMbit = double.NaN;
        public List<KeyValuePair<string, double>> TopCpu = new List<KeyValuePair<string, double>>();
    }

    // Сбор показателей в фоне (раз в секунду), история для графиков и пиковые значения
    static class SysMonitor
    {
        [StructLayout(LayoutKind.Sequential)] struct FILETIME { public uint Low, High; }
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
        [StructLayout(LayoutKind.Sequential)]
        class MEMORYSTATUSEX
        {
            public uint dwLength = 64, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX m);

        public const int HistoryLen = 60;
        public static readonly Queue<double> HistGpuTemp = new Queue<double>(), HistGpuUtil = new Queue<double>(),
                                             HistCpu = new Queue<double>(), HistRam = new Queue<double>(), HistNet = new Queue<double>();
        public static double PeakGpuTemp, PeakGpuUtil, PeakGpuPower, PeakCpu, PeakRam, PeakVram;
        public static DateTime PeakSince = DateTime.Now;

        static readonly object sync = new object();
        static MonSnapshot latest = new MonSnapshot();
        static Thread worker;
        static volatile int users;
        static bool cpuTempTried; static string cpuTempNote;

        public static MonSnapshot Latest { get { lock (sync) return latest; } }
        public static string CpuTempNote { get { return cpuTempNote; } }

        // Включить сбор (может просить несколько частей программы: страница «Мониторинг», профиль игры)
        public static void Acquire()
        {
            lock (sync)
            {
                users++;
                if (worker != null) return;
                worker = new Thread(Loop);
                worker.IsBackground = true;
                worker.Start();
            }
        }

        public static void Release() { lock (sync) { if (users > 0) users--; } }

        public static void ResetPeaks()
        {
            lock (sync) { PeakGpuTemp = PeakGpuUtil = PeakGpuPower = PeakCpu = PeakRam = PeakVram = 0; PeakSince = DateTime.Now; }
        }

        static void Push(Queue<double> q, double v)
        {
            q.Enqueue(double.IsNaN(v) ? 0 : v);
            while (q.Count > HistoryLen) q.Dequeue();
        }

        static ulong Ft(FILETIME f) { return ((ulong)f.High << 32) | f.Low; }

        static void Loop()
        {
            ulong lastIdle = 0, lastTotal = 0;
            long lastRx = 0, lastTx = 0;
            var lastProc = new Dictionary<int, TimeSpan>();
            var sw = Stopwatch.StartNew();
            double lastT = 0;
            int tick = 0;
            while (true)
            {
                lock (sync) { if (users <= 0) { worker = null; return; } }
                var s = new MonSnapshot();
                double now = sw.Elapsed.TotalSeconds, dt = Math.Max(0.2, now - lastT);
                lastT = now;
                try { s.Gpu = NvSmi.QueryOnce(); } catch { }

                // Процессор: общая загрузка (как в Диспетчере задач)
                try
                {
                    FILETIME i, k, u;
                    if (GetSystemTimes(out i, out k, out u))
                    {
                        ulong idle = Ft(i), total = Ft(k) + Ft(u);
                        if (lastTotal > 0 && total > lastTotal) s.CpuUsage = Math.Max(0, Math.Min(100, 100.0 * (1 - (double)(idle - lastIdle) / (total - lastTotal))));
                        lastIdle = idle; lastTotal = total;
                    }
                }
                catch { }

                // Частота и загрузка ядер
                try
                {
                    var cores = new List<KeyValuePair<string, double>>();
                    foreach (var o in Util.Wmi("SELECT Name, ProcessorFrequency, PercentProcessorPerformance, PercentProcessorUtility FROM Win32_PerfFormattedData_Counters_ProcessorInformation"))
                    {
                        string n = Util.S(Util.P(o, "Name"));
                        if (n == "_Total")
                        {
                            s.CpuBaseMHz = Util.L(Util.P(o, "ProcessorFrequency"));
                            s.CpuMHz = s.CpuBaseMHz * Util.L(Util.P(o, "PercentProcessorPerformance")) / 100.0;
                        }
                        else if (!n.EndsWith("_Total")) cores.Add(new KeyValuePair<string, double>(n, Math.Min(100, Util.L(Util.P(o, "PercentProcessorUtility")))));
                    }
                    s.Cores = cores.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Value).ToArray();
                }
                catch { }

                // Температура процессора: Windows отдаёт только датчик ACPI (и то не везде, нужны права администратора)
                if (!cpuTempTried || !double.IsNaN(latest.CpuTemp))
                {
                    cpuTempTried = true;
                    var z = Util.Wmi(@"root\wmi", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
                    if (z.Count > 0) s.CpuTemp = z.Max(o => Util.L(Util.P(o, "CurrentTemperature"))) / 10.0 - 273.15;
                    else cpuTempNote = "Температура процессора без драйвера недоступна (смотри в HWiNFO)";
                }

                // Память
                try
                {
                    var m = new MEMORYSTATUSEX();
                    if (GlobalMemoryStatusEx(m))
                    {
                        s.RamTotalGB = m.ullTotalPhys / 1073741824.0;
                        s.RamUsedGB = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
                        s.RamPct = m.dwMemoryLoad;
                    }
                }
                catch { }

                // Диск
                try
                {
                    var d = Util.Wmi("SELECT PercentDiskTime, DiskReadBytesPersec, DiskWriteBytesPersec FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk WHERE Name='_Total'").FirstOrDefault();
                    if (d != null)
                    {
                        s.DiskPct = Math.Min(100, Util.L(Util.P(d, "PercentDiskTime")));
                        s.DiskReadMBs = Util.L(Util.P(d, "DiskReadBytesPersec")) / 1048576.0;
                        s.DiskWriteMBs = Util.L(Util.P(d, "DiskWriteBytesPersec")) / 1048576.0;
                    }
                }
                catch { }

                // Сеть
                try
                {
                    long rx = 0, tx = 0;
                    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        var st = ni.GetIPv4Statistics();
                        rx += st.BytesReceived; tx += st.BytesSent;
                    }
                    if (lastRx > 0) { s.NetDownMbit = Math.Max(0, rx - lastRx) * 8 / 1e6 / dt; s.NetUpMbit = Math.Max(0, tx - lastTx) * 8 / 1e6 / dt; }
                    lastRx = rx; lastTx = tx;
                }
                catch { }

                // Самые прожорливые программы по процессору (раз в 2 секунды)
                if (tick % 2 == 0)
                {
                    try
                    {
                        var cur = new Dictionary<int, TimeSpan>();
                        var usage = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                        int cpus = Environment.ProcessorCount;
                        foreach (var p in Process.GetProcesses())
                        {
                            try
                            {
                                if (p.Id == 0) continue;
                                var t = p.TotalProcessorTime;
                                cur[p.Id] = t;
                                TimeSpan prev;
                                if (lastProc.TryGetValue(p.Id, out prev))
                                {
                                    double pct = (t - prev).TotalSeconds / (dt * 2) / cpus * 100;
                                    double was;
                                    usage[p.ProcessName] = (usage.TryGetValue(p.ProcessName, out was) ? was : 0) + pct;
                                }
                            }
                            catch { }
                            finally { p.Dispose(); }
                        }
                        lastProc = cur;
                        s.TopCpu = usage.OrderByDescending(kv => kv.Value).Take(5).Where(kv => kv.Value >= 0.5).ToList();
                    }
                    catch { }
                }
                else s.TopCpu = latest.TopCpu;

                lock (sync)
                {
                    latest = s;
                    Push(HistGpuTemp, s.Gpu.Temp); Push(HistGpuUtil, s.Gpu.Util); Push(HistCpu, s.CpuUsage); Push(HistRam, s.RamPct);
                    Push(HistNet, s.NetDownMbit);
                    if (!double.IsNaN(s.Gpu.Temp)) PeakGpuTemp = Math.Max(PeakGpuTemp, s.Gpu.Temp);
                    if (!double.IsNaN(s.Gpu.Util)) PeakGpuUtil = Math.Max(PeakGpuUtil, s.Gpu.Util);
                    if (!double.IsNaN(s.Gpu.PowerW)) PeakGpuPower = Math.Max(PeakGpuPower, s.Gpu.PowerW);
                    if (!double.IsNaN(s.Gpu.VramUsedMB)) PeakVram = Math.Max(PeakVram, s.Gpu.VramUsedMB);
                    if (!double.IsNaN(s.CpuUsage)) PeakCpu = Math.Max(PeakCpu, s.CpuUsage);
                    PeakRam = Math.Max(PeakRam, s.RamPct);
                }
                tick++;
                int wait = 1000 - (int)((sw.Elapsed.TotalSeconds - now) * 1000);
                if (wait > 50) Thread.Sleep(wait);
            }
        }

        public static double[] Hist(Queue<double> q) { lock (sync) return q.ToArray(); }
    }

    // Карточка показателя: заголовок, большое значение, подробности и график
    class MetricCard : Control
    {
        public string Icon, Title, Value = "—", Sub = "";
        public List<string[]> Details = new List<string[]>();   // пары «название — значение»
        public double[] Graph = new double[0];
        public double GraphMax = 100;
        public string GraphLabel = "";
        public int Columns = 3;

        public MetricCard(string icon, string title)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            Icon = icon; Title = title;
            Height = Ui.Px(150);
        }

        public int HeightFor(int width)
        {
            int rows = (Details.Count + Columns - 1) / Columns;
            return Ui.Px(96) + rows * Ui.Px(22) + Ui.Px(14);
        }

        static string Fmt(double v, string unit) { return double.IsNaN(v) ? "—" : Math.Round(v).ToString("0") + unit; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.FillCard(g, this, Theme.Card, Ui.Px(6));
            int pad = Ui.Px(18);
            TextRenderer.DrawText(g, Icon, Theme.Icons, new Rectangle(pad - Ui.Px(2), Ui.Px(14), Ui.Px(28), Ui.Px(28)), Theme.Text, Theme.Card, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Title, Theme.Semibold, new Point(pad + Ui.Px(34), Ui.Px(18)), Theme.TextSecondary, Theme.Card, TextWrap.Flags);
            using (var big = new Font(Theme.FontTitle, 18f))
                TextRenderer.DrawText(g, Value, big, new Point(pad, Ui.Px(46)), Theme.Text, Theme.Card, TextWrap.Flags);
            TextRenderer.DrawText(g, Sub, Theme.Small, new Point(pad, Ui.Px(78)), Theme.TextDim, Theme.Card, TextWrap.Flags);

            // график справа (если он есть у этой карточки)
            int gw = Math.Min(Ui.Px(360), Width / 2 - Ui.Px(20)), gh = Ui.Px(62);
            var gr = new Rectangle(Width - gw - pad, Ui.Px(20), gw, gh);
            bool hasGraph = GraphLabel.Length > 0;
            if (hasGraph)
                using (var p = Theme.Round(gr, Ui.Px(4))) using (var b = new SolidBrush(Theme.Blend(Theme.Card, Color.Black, 0.25f))) { g.SmoothingMode = SmoothingMode.AntiAlias; g.FillPath(b, p); }
            if (hasGraph && Graph.Length > 1 && GraphMax > 0)
            {
                var pts = new List<PointF>();
                for (int i = 0; i < Graph.Length; i++)
                {
                    float x = gr.Left + gr.Width * (i + SysMonitor.HistoryLen - Graph.Length) / (float)(SysMonitor.HistoryLen - 1);
                    float y = gr.Bottom - 2 - (float)(Math.Min(1, Math.Max(0, Graph[i] / GraphMax)) * (gr.Height - 4));
                    pts.Add(new PointF(x, y));
                }
                var fill = new List<PointF>(pts) { new PointF(pts[pts.Count - 1].X, gr.Bottom), new PointF(pts[0].X, gr.Bottom) };
                using (var b = new SolidBrush(Color.FromArgb(50, Theme.Accent))) g.FillPolygon(b, fill.ToArray());
                using (var pen = new Pen(Theme.Accent, Math.Max(1.5f, Ui.Scale * 1.5f))) g.DrawLines(pen, pts.ToArray());
            }
            if (GraphLabel.Length > 0)
                TextRenderer.DrawText(g, GraphLabel, Theme.Small, new Rectangle(gr.Left, gr.Bottom + Ui.Px(2), gr.Width, Ui.Px(18)), Theme.TextDim, Theme.Card, TextFormatFlags.Right | TextWrap.Flags);

            // подробности
            int top = Ui.Px(104), colW = (Width - pad * 2) / Columns;
            for (int i = 0; i < Details.Count; i++)
            {
                int c = i % Columns, r = i / Columns;
                int x = pad + c * colW, y = top + r * Ui.Px(22);
                var d = Details[i];
                var lw = TextRenderer.MeasureText(d[0] + ": ", Theme.Small, Size.Empty, TextWrap.Flags).Width;
                TextRenderer.DrawText(g, d[0] + ": ", Theme.Small, new Point(x, y), Theme.TextDim, Theme.Card, TextWrap.Flags);
                TextRenderer.DrawText(g, d[1], Theme.Small, new Rectangle(x + lw, y, colW - lw - Ui.Px(6), Ui.Px(20)), Theme.Text, Theme.Card, TextWrap.Flags | TextFormatFlags.EndEllipsis);
            }
        }
    }
}
