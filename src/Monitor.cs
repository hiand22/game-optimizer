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
        public string Source = "nvidia-smi";   // "windows" — данные от самой Windows (AMD, Intel, NVIDIA без nvidia-smi)
        public double FanRpm = double.NaN;
    }

    // Температура видеокарты от Windows — как в Диспетчере задач (D3DKMT, WDDM 2.4+): работает для AMD, Intel и NVIDIA
    static class D3dGpu
    {
        [StructLayout(LayoutKind.Sequential)] struct LUID { public uint Low; public int High; }
        [StructLayout(LayoutKind.Sequential)] struct ADAPTERINFO { public uint hAdapter; public LUID Luid; public uint NumOfSources; public int Precise; }
        [StructLayout(LayoutKind.Sequential)] struct ENUMADAPTERS2 { public uint NumAdapters; public IntPtr pAdapters; }
        [StructLayout(LayoutKind.Sequential)] struct QUERYADAPTERINFO { public uint hAdapter; public int Type; public IntPtr pData; public uint DataSize; }
        [StructLayout(LayoutKind.Sequential)] struct CLOSEADAPTER { public uint hAdapter; }
        [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref ENUMADAPTERS2 e);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref QUERYADAPTERINFO q);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref CLOSEADAPTER c);
        const int RegistryInfo = 8, PerfData = 62;   // KMTQAITYPE_ADAPTERREGISTRYINFO, KMTQAITYPE_ADAPTERPERFDATA
        static bool failed;

        public class Adapter { public string Name = "", Luid = ""; public double Temp = double.NaN, MemMHz = double.NaN; public long FanRpm; }

        static bool Query(uint h, int type, IntPtr buf, int size)
        {
            var q = new QUERYADAPTERINFO { hAdapter = h, Type = type, pData = buf, DataSize = (uint)size };
            return D3DKMTQueryAdapterInfo(ref q) == 0;
        }

        public static List<Adapter> Read()
        {
            var res = new List<Adapter>();
            if (failed) return res;
            try
            {
                var e = new ENUMADAPTERS2();
                if (D3DKMTEnumAdapters2(ref e) != 0 || e.NumAdapters == 0 || e.NumAdapters > 64) return res;
                int sz = Marshal.SizeOf(typeof(ADAPTERINFO));
                IntPtr list = Marshal.AllocHGlobal(sz * (int)e.NumAdapters);
                IntPtr reg = Marshal.AllocHGlobal(4 * 260 * 2), perf = Marshal.AllocHGlobal(64);
                try
                {
                    e.pAdapters = list;
                    if (D3DKMTEnumAdapters2(ref e) != 0) return res;
                    for (int i = 0; i < e.NumAdapters; i++)
                    {
                        var a = (ADAPTERINFO)Marshal.PtrToStructure(new IntPtr(list.ToInt64() + (long)i * sz), typeof(ADAPTERINFO));
                        try
                        {
                            var ad = new Adapter { Luid = string.Format("luid_0x{0:X8}_0x{1:X8}", (uint)a.Luid.High, a.Luid.Low) };
                            for (int k = 0; k < 4 * 260 * 2; k++) Marshal.WriteByte(reg, k, 0);
                            if (Query(a.hAdapter, RegistryInfo, reg, 4 * 260 * 2)) ad.Name = (Marshal.PtrToStringUni(reg) ?? "").Trim();
                            for (int k = 0; k < 64; k++) Marshal.WriteByte(perf, k, 0);
                            if (Query(a.hAdapter, PerfData, perf, 64))
                            {
                                long mem = Marshal.ReadInt64(perf, 8);
                                int temp = Marshal.ReadInt32(perf, 56);   // в десятых долях градуса
                                if (mem > 0) ad.MemMHz = mem / 1e6;
                                if (temp > 0 && temp < 2000) ad.Temp = temp / 10.0;
                                ad.FanRpm = (uint)Marshal.ReadInt32(perf, 48);
                            }
                            res.Add(ad);
                        }
                        finally { var c = new CLOSEADAPTER { hAdapter = a.hAdapter }; D3DKMTCloseAdapter(ref c); }
                    }
                }
                finally { Marshal.FreeHGlobal(list); Marshal.FreeHGlobal(reg); Marshal.FreeHGlobal(perf); }
            }
            catch { failed = true; }
            return res;
        }

        // Главная видеокарта: температура (Windows), загрузка и видеопамять (счётчики «GPU Engine» / «GPU Adapter Memory»)
        public static GpuSample Sample()
        {
            var s = new GpuSample { Source = "windows" };
            var main = GpuVendor.MainGpu;
            var list = Read().Where(x => x.Name.Length > 0 && x.Name.IndexOf("Basic Render", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            var a = list.FirstOrDefault(x => main != null && string.Equals(x.Name, main.Name, StringComparison.OrdinalIgnoreCase))
                 ?? list.FirstOrDefault(x => GpuVendor.Main != "" && GpuVendor.Of(x.Name) == GpuVendor.Main)
                 ?? list.FirstOrDefault(x => !double.IsNaN(x.Temp));
            if (a == null) return s;
            s.Name = a.Name; s.Temp = a.Temp; s.MemMHz = a.MemMHz;
            if (a.FanRpm > 0 && a.FanRpm < 20000) s.FanRpm = a.FanRpm;
            double v;
            lock (GpuEngines.Totals)
            {
                if (GpuEngines.UtilByLuid.TryGetValue(a.Luid, out v)) s.Util = v;
                if (GpuEngines.VramByLuid.TryGetValue(a.Luid, out v)) s.VramUsedMB = v;
            }
            if (main != null && main.VramGB > 0 && string.Equals(a.Name, main.Name, StringComparison.OrdinalIgnoreCase)) s.VramTotalMB = main.VramGB * 1024;
            s.Ok = !double.IsNaN(s.Temp) || !double.IsNaN(s.Util);
            return s;
        }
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
        public double CpuUsage = double.NaN, CpuMHz = double.NaN, CpuBaseMHz = double.NaN, CpuTemp = double.NaN, CpuWatts = double.NaN;
        public double[] Cores = new double[0];
        public double RamTotalGB, RamUsedGB, RamPct;
        public double DiskPct = double.NaN, DiskReadMBs = double.NaN, DiskWriteMBs = double.NaN;
        public double NetDownMbit = double.NaN, NetUpMbit = double.NaN;
        public List<ProcRow> Procs = new List<ProcRow>();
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
        static List<KeyValuePair<string, double>> ReadArray(IntPtr c)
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
        static bool cpuTempTried; static string cpuTempNote;

        public static volatile bool WantProcs;      // собирать таблицу процессов (открыт «Мониторинг»)
        public static volatile int Interval = 1000; // как часто обновлять, мс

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
                if (GpuVendor.Main != "amd" && GpuVendor.Main != "intel") { try { s.Gpu = NvSmi.QueryOnce(); } catch { } }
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

                try { s.CpuWatts = CpuPower.Watts(); } catch { }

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

                // Процессы — как в диспетчере задач (только пока открыт «Мониторинг»), раз в 2 секунды
                if (WantProcs && (tick % 2 == 0 || latest.Procs.Count == 0))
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
                int wait = Interval - (int)((sw.Elapsed.TotalSeconds - now) * 1000);
                if (wait > 50) Thread.Sleep(wait);
            }
        }

        public static double[] Hist(Queue<double> q) { lock (sync) return q.ToArray(); }
    }

    // Карточка показателя: заголовок, большое значение, подробности и график
    class MetricCard : Control, IMeasured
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
            TextRenderer.DrawText(g, Lang.T(Title), Theme.Semibold, new Point(pad + Ui.Px(34), Ui.Px(18)), Theme.TextSecondary, Theme.Card, TextWrap.Flags);
            using (var big = new Font(Theme.FontTitle, 18f))
                TextRenderer.DrawText(g, Lang.T(Value), big, new Point(pad, Ui.Px(46)), Theme.Text, Theme.Card, TextWrap.Flags);
            TextRenderer.DrawText(g, Lang.T(Sub), Theme.Small, new Point(pad, Ui.Px(78)), Theme.TextDim, Theme.Card, TextWrap.Flags);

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
                TextRenderer.DrawText(g, Lang.T(GraphLabel), Theme.Small, new Rectangle(gr.Left, gr.Bottom + Ui.Px(2), gr.Width, Ui.Px(18)), Theme.TextDim, Theme.Card, TextFormatFlags.Right | TextWrap.Flags);

            // подробности
            int top = Ui.Px(104), colW = (Width - pad * 2) / Columns;
            for (int i = 0; i < Details.Count; i++)
            {
                int c = i % Columns, r = i / Columns;
                int x = pad + c * colW, y = top + r * Ui.Px(22);
                var d = Details[i];
                string k = Lang.T(d[0]) + ": ";
                var lw = TextRenderer.MeasureText(k, Theme.Small, Size.Empty, TextWrap.Flags).Width;
                TextRenderer.DrawText(g, k, Theme.Small, new Point(x, y), Theme.TextDim, Theme.Card, TextWrap.Flags);
                TextRenderer.DrawText(g, Lang.T(d[1]), Theme.Small, new Rectangle(x + lw, y, colW - lw - Ui.Px(6), Ui.Px(20)), Theme.Text, Theme.Card, TextWrap.Flags | TextFormatFlags.EndEllipsis);
            }
        }
    }

    // Таблица процессов как в диспетчере задач: сверху общая загрузка, по нажатию на столбец — сортировка
    class ProcessTable : Control, IMeasured
    {
        public List<ProcRow> Rows = new List<ProcRow>();
        public string Sort = "cpu";
        public double TotCpu = double.NaN, TotMem = double.NaN, TotDisk = double.NaN, TotGpu = double.NaN, RamTotalMB;
        public HashSet<int> GamePids = new HashSet<int>();
        public string Sub = "";
        public int MaxRows = 12;
        static readonly string[] Keys = { "name", "cpu", "mem", "disk", "gpu" };
        static readonly string[] Heads = { "Имя", "ЦП", "Память", "Диск", "Видеокарта" };
        readonly Rectangle[] heads = new Rectangle[5];

        public ProcessTable()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
        }

        int RowH { get { return Ui.Px(27); } }
        int HeadTop { get { return Ui.Px(72); } }
        int HeadH { get { return Ui.Px(46); } }

        public int HeightFor(int width) { return HeadTop + HeadH + Ui.Px(4) + Math.Max(1, Math.Min(MaxRows, Rows.Count)) * RowH + Ui.Px(14); }

        List<ProcRow> Sorted()
        {
            IEnumerable<ProcRow> q;
            switch (Sort)
            {
                case "name": q = Rows.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase); break;
                case "mem": q = Rows.OrderByDescending(r => r.MemMB); break;
                case "disk": q = Rows.OrderByDescending(r => r.DiskMBs).ThenByDescending(r => r.Cpu); break;
                case "gpu": q = Rows.OrderByDescending(r => double.IsNaN(r.Gpu) ? -1 : r.Gpu).ThenByDescending(r => r.Cpu); break;
                default: q = Rows.OrderByDescending(r => r.Cpu).ThenByDescending(r => r.MemMB); break;
            }
            return q.Take(MaxRows).ToList();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            for (int i = 0; i < heads.Length; i++)
                if (heads[i].Contains(e.Location)) { Sort = Keys[i]; Invalidate(); }
            base.OnMouseClick(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = heads.Any(h => h.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        static string Pct(double v) { return double.IsNaN(v) ? "—" : Math.Round(v).ToString("0") + "%"; }
        static string Mem(double mb) { return mb >= 1024 ? (mb / 1024).ToString("0.00") + " ГБ" : mb.ToString("0.0") + " МБ"; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.FillCard(g, this, Theme.Card, Ui.Px(6));
            int pad = Ui.Px(18);
            TextRenderer.DrawText(g, Glyph.Apps, Theme.Icons, new Rectangle(pad - Ui.Px(2), Ui.Px(14), Ui.Px(28), Ui.Px(28)), Theme.Text, Theme.Card, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Lang.T("Процессы"), Theme.Semibold, new Point(pad + Ui.Px(34), Ui.Px(18)), Theme.TextSecondary, Theme.Card, TextWrap.Flags);
            TextRenderer.DrawText(g, Lang.T(Sub), Theme.Small, new Rectangle(pad, Ui.Px(46), Width - pad * 2, Ui.Px(18)), Theme.TextDim, Theme.Card, TextWrap.Flags | TextFormatFlags.EndEllipsis);

            int numW = Ui.Px(108), nameW = Width - pad * 2 - numW * 4;
            int[] xs = { pad, pad + nameW, pad + nameW + numW, pad + nameW + numW * 2, pad + nameW + numW * 3 };
            int[] ws = { nameW, numW, numW, numW, numW };
            string[] tots = { "", Pct(TotCpu), Pct(TotMem), Pct(TotDisk), Pct(TotGpu) };
            using (var big = new Font(Theme.FontSemi, 12f))
                for (int i = 0; i < 5; i++)
                {
                    heads[i] = new Rectangle(xs[i], HeadTop, ws[i], HeadH);
                    bool sel = Sort == Keys[i];
                    var align = i == 0 ? TextFormatFlags.Left : TextFormatFlags.Right;
                    int tx = xs[i] + Ui.Px(6), tw = ws[i] - Ui.Px(12);
                    if (tots[i].Length > 0)
                        TextRenderer.DrawText(g, tots[i], big, new Rectangle(tx, HeadTop, tw, Ui.Px(24)), Theme.Text, Theme.Card, align | TextWrap.Flags);
                    TextRenderer.DrawText(g, Lang.T(Heads[i]) + (sel ? (i == 0 ? "  ▲" : "  ▼") : ""), Theme.Small, new Rectangle(tx, HeadTop + Ui.Px(25), tw, Ui.Px(18)),
                        sel ? Theme.Accent : Theme.TextDim, Theme.Card, align | TextWrap.Flags);
                }
            int y = HeadTop + HeadH + Ui.Px(2);
            using (var pen = new Pen(Color.FromArgb(40, 255, 255, 255))) g.DrawLine(pen, pad, y - 1, Width - pad, y - 1);
            y += Ui.Px(2);

            var rows = Sorted();
            if (rows.Count == 0)
                TextRenderer.DrawText(g, Lang.T("Собираю данные…"), Theme.Small, new Rectangle(pad + Ui.Px(6), y, Width - pad * 2, RowH), Theme.TextDim, Theme.Card, TextFormatFlags.VerticalCenter | TextWrap.Flags);
            foreach (var row in rows)
            {
                bool game = GamePids.Count > 0 && row.Pids.Any(GamePids.Contains);
                string name = row.Title + (row.Count > 1 ? "  (" + row.Count + ")" : "");
                TextRenderer.DrawText(g, name, Theme.Small, new Rectangle(xs[0] + Ui.Px(6), y, ws[0] - Ui.Px(12), RowH), game ? Theme.Accent : Theme.Text, Theme.Card,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextWrap.Flags);
                Cell(g, xs[1], y, ws[1], row.Cpu / 50, row.Cpu < 0.05 ? "0%" : row.Cpu.ToString("0.0") + "%");
                Cell(g, xs[2], y, ws[2], RamTotalMB > 0 ? row.MemMB / RamTotalMB * 5 : 0, Mem(row.MemMB));
                Cell(g, xs[3], y, ws[3], row.DiskMBs / 50, row.DiskMBs < 0.05 ? "0 МБ/с" : row.DiskMBs.ToString("0.0") + " МБ/с");
                Cell(g, xs[4], y, ws[4], double.IsNaN(row.Gpu) ? 0 : row.Gpu / 60, double.IsNaN(row.Gpu) ? "—" : row.Gpu.ToString("0") + "%");
                y += RowH;
            }
        }

        // Ячейка с подсветкой: чем больше нагрузка, тем ярче (как в диспетчере задач)
        void Cell(Graphics g, int x, int y, int w, double heat, string text)
        {
            heat = Math.Max(0, Math.Min(1, heat));
            bool lit = heat > 0.01;
            Color bg = lit ? Theme.Blend(Theme.Card, Theme.Accent, (float)(0.10 + 0.35 * heat)) : Theme.Card;
            var r = new Rectangle(x + Ui.Px(2), y + Ui.Px(1), w - Ui.Px(4), RowH - Ui.Px(2));
            if (lit) using (var b = new SolidBrush(bg)) g.FillRectangle(b, r);
            TextRenderer.DrawText(g, Lang.T(text), Theme.Small, new Rectangle(r.X + Ui.Px(4), r.Y, r.Width - Ui.Px(8), r.Height), Theme.Text, bg,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextWrap.Flags);
        }
    }
}
