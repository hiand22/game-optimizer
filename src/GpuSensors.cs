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

        static GpuSample cached;
        static int cachedAt;
        static bool cacheSet;

        // Не чаще раза в maxAgeMs: каждый запуск nvidia-smi — новый процесс, а опрос идёт раз в секунду.
        // Между запусками отдаём прошлый результат: для датчиков это незаметно, для процессора — заметная нагрузка
        public static GpuSample QueryCached(int maxAgeMs)
        {
            int now = Environment.TickCount;
            if (cacheSet && unchecked(now - cachedAt) < maxAgeMs) return cached;
            cached = QueryOnce();
            cachedAt = now;
            cacheSet = true;
            return cached;
        }
    }

}
