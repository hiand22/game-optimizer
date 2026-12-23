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
    // Снимок всех показателей
    class MonSnapshot
    {
        public GpuSample Gpu = new GpuSample();
        public double CpuUsage = double.NaN, CpuMHz = double.NaN, CpuBaseMHz = double.NaN, CpuTemp = double.NaN, CpuWatts = double.NaN;
        public double[] Cores = new double[0];
        public double RamTotalGB, RamUsedGB, RamPct;
        public double DiskPct = double.NaN, DiskReadMBs = double.NaN, DiskWriteMBs = double.NaN;
        public double NetDownMbit = double.NaN, NetUpMbit = double.NaN;
        public List<ProcRow> Procs = new List<ProcRow>();
        public double GameFps = double.NaN;      // живой FPS игры (PresentMon), NaN — замера нет
        public string GameFpsNote;               // почему FPS сейчас не показываем (null — показываем число или игры нет)
    }

    // Строка таблицы процессов: одна программа (все её процессы вместе, как в диспетчере задач)
    class ProcRow
    {
        public string Name, Title;
        public int Count, FirstPid;
        public double Cpu, MemMB, DiskMBs, Gpu = double.NaN;
        public List<int> Pids = new List<int>();
    }

    // Процессы: процессор, память (личный рабочий набор), диск — одним системным вызовом, как это делает диспетчер задач
    static class ProcSampler
    {
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, System.Text.StringBuilder path, ref int size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        struct Prev { public long Create, Cpu, Io; }
        static Dictionary<int, Prev> prev = new Dictionary<int, Prev>();
        static long prevStamp;
        static IntPtr buf = IntPtr.Zero;
        static int bufLen;
        static readonly Dictionary<string, string> titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static bool Read()
        {
            if (buf == IntPtr.Zero) { bufLen = 1 << 20; buf = Marshal.AllocHGlobal(bufLen); }
            for (int attempt = 0; attempt < 6; attempt++)
            {
                int need;
                int st = NtQuerySystemInformation(5, buf, bufLen, out need);   // SystemProcessInformation
                if (st == 0) return true;
                if (st != unchecked((int)0xC0000004)) return false;           // буфер мал — увеличим
                Marshal.FreeHGlobal(buf);
                bufLen = Math.Max(need + (1 << 16), bufLen * 2);
                buf = Marshal.AllocHGlobal(bufLen);
            }
            return false;
        }

        // Понятное название программы (описание из exe, как в диспетчере задач)
        static string Describe(int pid)
        {
            if (pid == 4) return Lang.T("Система");
            IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new System.Text.StringBuilder(1024);
                int size = sb.Capacity;
                if (!QueryFullProcessImageName(h, 0, sb, ref size)) return null;
                string d = (FileVersionInfo.GetVersionInfo(sb.ToString()).FileDescription ?? "").Trim();
                return d.Length > 0 ? d : null;
            }
            catch { return null; }
            finally { CloseHandle(h); }
        }

        public static List<ProcRow> Sample(Dictionary<int, double> gpuByPid)
        {
            if (!Read()) return null;
            long now = Stopwatch.GetTimestamp();
            double dt = prevStamp == 0 ? 0 : (now - prevStamp) / (double)Stopwatch.Frequency;
            bool rates = dt > 0.3 && dt < 8;
            int cpus = Environment.ProcessorCount;
            var cur = new Dictionary<int, Prev>();
            var groups = new Dictionary<string, ProcRow>(StringComparer.OrdinalIgnoreCase);
            long off = 0;
            while (true)
            {
                // SYSTEM_PROCESS_INFORMATION (x64)
                IntPtr p = new IntPtr(buf.ToInt64() + off);
                int next = Marshal.ReadInt32(p, 0);
                int pid = (int)Marshal.ReadInt64(p, 0x50);
                if (pid != 0)
                {
                    long ws = Marshal.ReadInt64(p, 0x08);                                   // личный рабочий набор
                    long create = Marshal.ReadInt64(p, 0x20);
                    long cpu = Marshal.ReadInt64(p, 0x28) + Marshal.ReadInt64(p, 0x30);     // user + kernel, 100 нс
                    long io = Marshal.ReadInt64(p, 0xE8) + Marshal.ReadInt64(p, 0xF0);      // прочитано + записано, байт
                    int nlen = Marshal.ReadInt16(p, 0x38) & 0xFFFF;
                    IntPtr nptr = Marshal.ReadIntPtr(p, 0x40);
                    string name = nlen > 0 && nptr != IntPtr.Zero ? Marshal.PtrToStringUni(nptr, nlen / 2) : (pid == 4 ? "System" : "pid " + pid);
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
                    cur[pid] = new Prev { Create = create, Cpu = cpu, Io = io };
                    double cpuPct = 0, disk = 0;
                    Prev was;
                    if (rates && prev.TryGetValue(pid, out was) && was.Create == create)
                    {
                        cpuPct = Math.Max(0, (cpu - was.Cpu) / (dt * 1e7) / cpus * 100);
                        disk = Math.Max(0, (io - was.Io) / 1048576.0 / dt);
                    }
                    ProcRow row;
                    if (!groups.TryGetValue(name, out row))
                    {
                        row = new ProcRow { Name = name, FirstPid = pid, Gpu = gpuByPid != null ? 0 : double.NaN };
                        groups[name] = row;
                    }
                    row.Count++;
                    row.Pids.Add(pid);
                    row.Cpu += cpuPct; row.MemMB += ws / 1048576.0; row.DiskMBs += disk;
                    double gp;
                    if (gpuByPid != null && gpuByPid.TryGetValue(pid, out gp)) row.Gpu = Math.Min(100, row.Gpu + gp);
                }
                if (next <= 0) break;
                off += next;
                if (off >= bufLen) break;
            }
            prev = cur;
            prevStamp = now;

            int resolved = 0;
            foreach (var r in groups.Values)
            {
                r.Cpu = Math.Min(100, r.Cpu);
                string t;
                if (!titles.TryGetValue(r.Name, out t) && resolved++ < 200) { t = Describe(r.FirstPid); titles[r.Name] = t; }
                r.Title = string.IsNullOrEmpty(t) ? r.Name : t;
            }
            return groups.Values.ToList();
        }
    }

    // Мощность процессора в ваттах — встроенный счётчик Windows «Energy Meter» (RAPL), без сторонних драйверов
    static class CpuPower
    {
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out FmtValue value);
        [StructLayout(LayoutKind.Sequential)] struct FmtValue { public uint Status; public double Value; }

        static readonly object sync = new object();
        static IntPtr query, counter;
        static bool failed;
        static DateTime last = DateTime.MinValue;
        static double lastValue = double.NaN;

        // Счётчик не открылся: процессор (или Windows) его не отдаёт — показывать пустую строку незачем
        public static bool Broken { get { lock (sync) return failed; } }

        public static double Watts()
        {
            lock (sync)
            {
                if (failed) return double.NaN;
                if ((DateTime.Now - last).TotalMilliseconds < 900) return lastValue;   // зовут из разных мест — не чаще раза в секунду
                try
                {
                    if (query == IntPtr.Zero)
                    {
                        if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0 ||
                            PdhAddEnglishCounter(query, @"\Energy Meter(RAPL_Package0_PKG)\Power", IntPtr.Zero, out counter) != 0) { failed = true; return double.NaN; }
                    }
                    last = DateTime.Now;
                    if (PdhCollectQueryData(query) != 0) return lastValue = double.NaN;
                    FmtValue v;
                    if (PdhGetFormattedCounterValue(counter, 0x200 | 0x8000, IntPtr.Zero, out v) != 0 || (v.Status != 0 && v.Status != 1)) return lastValue = double.NaN;
                    return lastValue = v.Value / 1000.0;   // в счётчике — милливатты
                }
                catch { failed = true; return double.NaN; }
            }
        }
    }

    // Загрузка видеокарты по процессам — те же счётчики «GPU Engine», что у диспетчера задач
    static class GpuEngines
    {
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref int bufferSize, out int itemCount, IntPtr items);
        const uint Format = 0x200 | 0x8000;   // PDH_FMT_DOUBLE | PDH_FMT_NOCAP100
        const int MoreData = unchecked((int)0x800007D2);
        static IntPtr query, counter, memCounter;
        static bool failed;
        static readonly System.Text.RegularExpressions.Regex Inst = new System.Text.RegularExpressions.Regex(@"^pid_(\d+)_(.*)_engtype_");
        static readonly System.Text.RegularExpressions.Regex Luid = new System.Text.RegularExpressions.Regex(@"luid_0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+");

        // Вся видеокарта (по LUID адаптера): загрузка, % — как в диспетчере задач; занятая видеопамять, МБ
        public static readonly object Totals = new object();
        public static Dictionary<string, double> UtilByLuid = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public static Dictionary<string, double> VramByLuid = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        // Значения счётчика по всем экземплярам: имя → значение
        internal static List<KeyValuePair<string, double>> ReadArray(IntPtr c)
        {
            var res = new List<KeyValuePair<string, double>>();
            int size = 0, count;
            if (PdhGetFormattedCounterArray(c, Format, ref size, out count, IntPtr.Zero) != MoreData || size <= 0) return res;
            IntPtr mem = Marshal.AllocHGlobal(size);
            try
            {
                if (PdhGetFormattedCounterArray(c, Format, ref size, out count, mem) != 0) return null;
                int item = IntPtr.Size + 16;   // PDH_FMT_COUNTERVALUE_ITEM_W: имя, статус, double
                for (int i = 0; i < count; i++)
                {
                    IntPtr it = new IntPtr(mem.ToInt64() + (long)i * item);
                    int status = Marshal.ReadInt32(it, IntPtr.Size);
                    if (status != 0 && status != 1) continue;
                    double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(it, IntPtr.Size + 8));
                    res.Add(new KeyValuePair<string, double>(Marshal.PtrToStringUni(Marshal.ReadIntPtr(it, 0)) ?? "", v));
                }
            }
            finally { Marshal.FreeHGlobal(mem); }
            return res;
        }

        public static Dictionary<int, double> Sample()
        {
            if (failed) return null;
            try
            {
                if (query == IntPtr.Zero)
                {
                    if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0 ||
                        PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out counter) != 0) { failed = true; return null; }
                    if (PdhAddEnglishCounter(query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out memCounter) != 0) memCounter = IntPtr.Zero;
                    PdhCollectQueryData(query);
                    return new Dictionary<int, double>();   // первый замер — данных ещё нет
                }
                if (PdhCollectQueryData(query) != 0) return null;
                var items = ReadArray(counter);
                if (items == null) return null;
                var engines = new Dictionary<int, Dictionary<string, double>>();
                var total = new Dictionary<string, double>();   // блок видеокарты → сумма по всем процессам
                foreach (var kv in items)
                {
                    var m = Inst.Match(kv.Key);
                    if (!m.Success) continue;
                    int pid = int.Parse(m.Groups[1].Value);
                    string eng = m.Groups[2].Value;
                    Dictionary<string, double> d;
                    if (!engines.TryGetValue(pid, out d)) engines[pid] = d = new Dictionary<string, double>();
                    double was;
                    d.TryGetValue(eng, out was);
                    d[eng] = was + kv.Value;
                    total.TryGetValue(eng, out was);
                    total[eng] = was + kv.Value;
                }
                var util = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in total)
                {
                    var lm = Luid.Match(kv.Key);
                    if (!lm.Success) continue;
                    double was;
                    util[lm.Value] = Math.Min(100, Math.Max(util.TryGetValue(lm.Value, out was) ? was : 0, kv.Value));
                }
                var vram = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                if (memCounter != IntPtr.Zero)
                    foreach (var kv in ReadArray(memCounter) ?? new List<KeyValuePair<string, double>>())
                    {
                        var lm = Luid.Match(kv.Key);
                        if (lm.Success) { double was; vram[lm.Value] = (vram.TryGetValue(lm.Value, out was) ? was : 0) + kv.Value / 1048576.0; }
                    }
                lock (Totals) { UtilByLuid = util; VramByLuid = vram; }
                // как в диспетчере задач: загрузка самого занятого блока видеокарты
                return engines.ToDictionary(kv => kv.Key, kv => Math.Min(100, kv.Value.Values.Max()));
            }
            catch { failed = true; return null; }
        }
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
        public static double PeakGpuTemp, PeakGpuUtil, PeakGpuPower, PeakCpu, PeakRam, PeakVram, PeakCpuWatts;
        public static DateTime PeakSince = DateTime.Now;
        public static SessionStats Stats;   // идёт игра с профилем — копим данные для отчёта после игры
        static bool vrNow;

        static readonly object sync = new object();
        static MonSnapshot latest = new MonSnapshot();
        static Thread worker;
        static volatile int users;
        static string cpuTempNote;

        public static volatile bool WantProcs;      // собирать таблицу процессов (открыт «Мониторинг»)
        public static volatile int Interval = 1000; // как часто обновлять, мс

        // Идёт игра: датчики опрашиваются реже, таблица процессов не собирается — чтобы не отнимать кадры у игры
        public static volatile bool Quiet;
        public const int QuietIntervalMs = 3000;
        public static int EffectiveInterval { get { return Quiet ? Math.Max(Interval, QuietIntervalMs) : Interval; } }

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

        public static void StartStats() { lock (sync) Stats = new SessionStats(); }
        public static SessionStats TakeStats() { lock (sync) { var s = Stats; Stats = null; return s; } }

        public static void ResetPeaks()
        {
            lock (sync) { PeakGpuTemp = PeakGpuUtil = PeakGpuPower = PeakCpu = PeakRam = PeakVram = PeakCpuWatts = 0; PeakSince = DateTime.Now; }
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
            var sw = Stopwatch.StartNew();
            double lastT = 0;
            int tick = 0;
            while (true)
            {
                lock (sync) { if (users <= 0) { worker = null; return; } }
                var s = new MonSnapshot();
                double now = sw.Elapsed.TotalSeconds, dt = Math.Max(0.2, now - lastT);
                lastT = now;
                // Видеокарта: NVIDIA — через nvidia-smi; AMD, Intel (или нет nvidia-smi) — данные от самой Windows
                if (GpuVendor.Main != "amd" && GpuVendor.Main != "intel") { try { s.Gpu = NvSmi.QueryCached(2500); } catch { } }
                bool viaWindows = !s.Gpu.Ok;
                Dictionary<int, double> eng = null;
                if (viaWindows)
                {
                    try { eng = GpuEngines.Sample(); } catch { }
                    try { s.Gpu = D3dGpu.Sample(); } catch { }
                }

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

                // Процессор и диск: счётчики PDH (быстро); если их нет — WMI, как раньше
                PerfSample pf = null;
                try { pf = PerfCounters.Sample(); } catch { }

                // Частота и загрузка ядер
                if (pf != null) s.Cores = pf.Cores;
                else try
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

                // частота: текущая и номинальная — прямо от Windows, не расчётом по счётчику «% Processor Performance»
                double pAvg, pMax, pNom;
                if (PowerFreq.TryRead(out pAvg, out pMax, out pNom)) { s.CpuMHz = pAvg; s.CpuBaseMHz = pNom; }

                try { s.CpuWatts = CpuPower.Watts(); } catch { }

                // Температура процессора Intel: через драйвер PawnIO (если он установлен и программа с правами администратора).
                // Датчик ACPI Windows здесь не используем: это датчик платы, а не процессора.
                double pawnTemp = PawnIoCpu.Sample();
                if (!double.IsNaN(pawnTemp)) { s.CpuTemp = pawnTemp; cpuTempNote = null; }
                else cpuTempNote = PawnIoCpu.Reason ?? "нет данных";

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
                if (pf != null) { s.DiskPct = pf.DiskPct; s.DiskReadMBs = pf.ReadMBs; s.DiskWriteMBs = pf.WriteMBs; }
                else try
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
                        if (ni.OperationalStatus != OperationalStatus.Up || !IsPhysical(ni)) continue;   // виртуальные адаптеры (WSL, Hyper-V) повторяют трафик физического
                        var st = ni.GetIPv4Statistics();
                        rx += st.BytesReceived; tx += st.BytesSent;
                    }
                    if (lastRx > 0) { s.NetDownMbit = Math.Max(0, rx - lastRx) * 8 / 1e6 / dt; s.NetUpMbit = Math.Max(0, tx - lastTx) * 8 / 1e6 / dt; }
                    lastRx = rx; lastTx = tx;
                }
                catch { }

                // Процессы — как в диспетчере задач (только пока открыт «Мониторинг»), раз в 2 секунды
                bool procsNow = WantProcs && !Quiet;   // во время игры таблицу процессов не собираем
                if (procsNow && (tick % 2 == 0 || latest.Procs.Count == 0))
                {
                    try { s.Procs = ProcSampler.Sample(viaWindows ? eng : GpuEngines.Sample()) ?? latest.Procs; }
                    catch { s.Procs = latest.Procs; }
                }
                else s.Procs = WantProcs ? latest.Procs : new List<ProcRow>();

                // Для отчёта после игры: от батареи ли, запущен ли VR (раз в 10 замеров — это дороже)
                bool onBattery = false;
                var stats = Stats;
                if (stats != null)
                {
                    try { onBattery = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline; } catch { }
                    if (tick % 10 == 0) { try { vrNow = Util.Running(Info.BoostNames); } catch { } }
                }

                // Живой FPS игры (PresentMon) — для датчиков; без замера поля пустые
                s.GameFps = FpsMeter.LiveFps();
                s.GameFpsNote = FpsMeter.Note;

                lock (sync)
                {
                    latest = s;
                    // Stats читаем под замком: после TakeStats() в отчёт уже ничего не допишется (иначе — гонка с окном отчёта)
                    if (Stats != null) Stats.Add(s, onBattery, vrNow);
                    Push(HistGpuTemp, s.Gpu.Temp); Push(HistGpuUtil, s.Gpu.Util); Push(HistCpu, s.CpuUsage); Push(HistRam, s.RamPct);
                    Push(HistNet, s.NetDownMbit);
                    if (!double.IsNaN(s.Gpu.Temp)) PeakGpuTemp = Math.Max(PeakGpuTemp, s.Gpu.Temp);
                    if (!double.IsNaN(s.Gpu.Util)) PeakGpuUtil = Math.Max(PeakGpuUtil, s.Gpu.Util);
                    if (!double.IsNaN(s.Gpu.PowerW)) PeakGpuPower = Math.Max(PeakGpuPower, s.Gpu.PowerW);
                    if (!double.IsNaN(s.Gpu.VramUsedMB)) PeakVram = Math.Max(PeakVram, s.Gpu.VramUsedMB);
                    if (!double.IsNaN(s.CpuUsage)) PeakCpu = Math.Max(PeakCpu, s.CpuUsage);
                    if (!double.IsNaN(s.CpuWatts)) PeakCpuWatts = Math.Max(PeakCpuWatts, s.CpuWatts);
                    PeakRam = Math.Max(PeakRam, s.RamPct);
                }
                tick++;
                int wait = EffectiveInterval - (int)((sw.Elapsed.TotalSeconds - now) * 1000);
                if (wait > 50) Thread.Sleep(wait);
            }
        }

        // Физические адаптеры: проводной и Wi-Fi. Виртуальные (Hyper-V, WSL) повторяют трафик физического — их не считаем
        static bool IsPhysical(NetworkInterface ni)
        {
            if (ni.NetworkInterfaceType != NetworkInterfaceType.Ethernet && ni.NetworkInterfaceType != NetworkInterfaceType.Wireless80211) return false;
            string d = (ni.Description ?? "") + " " + (ni.Name ?? "");
            return d.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) < 0 && d.IndexOf("Hyper-V", StringComparison.OrdinalIgnoreCase) < 0 && d.IndexOf("vEthernet", StringComparison.OrdinalIgnoreCase) < 0 && d.IndexOf("Bluetooth", StringComparison.OrdinalIgnoreCase) < 0;
        }

        public static double[] Hist(Queue<double> q) { lock (sync) return q.ToArray(); }
    }

}
