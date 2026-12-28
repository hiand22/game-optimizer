using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace VrOptimizer
{
    // Что отдают счётчики процессора и диска за один замер
    class PerfSample
    {
        // Средние по всем ядрам: номинальная частота, производительность в процентах от неё (в турбо больше 100) и частота, как её считает Windows
        public double BaseMHz = double.NaN, PerfPct = double.NaN, ActualMHz = double.NaN;
        // Частота сейчас. Готовый счётчик точнее: ядра бывают разные (быстрые и экономные). Нет его — считаем сами
        public double ClockMHz { get { return ActualMHz > 0 ? ActualMHz : BaseMHz * PerfPct / 100.0; } }
        public double[] Cores = new double[0];
        public double DiskPct = double.NaN, ReadMBs = double.NaN, WriteMBs = double.NaN;
    }

    // Процессор и диск через PDH — тот же источник, что у диспетчера задач. Запрос WMI (Win32_PerfFormattedData)
    // занимает около 270 мс, а счётчики PDH — миллисекунды. Если счётчиков нет, SysMonitor берёт данные из WMI, как раньше.
    static class PerfCounters
    {
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out FmtValue value);
        [StructLayout(LayoutKind.Sequential)] struct FmtValue { public uint Status; public double Value; }

        const uint Format = 0x200 | 0x8000;   // PDH_FMT_DOUBLE | PDH_FMT_NOCAP100
        static readonly object sync = new object();
        static IntPtr query, cFreq, cPerf, cActual, cUtil, cDisk, cRead, cWrite;
        static bool failed, primed;

        static double One(IntPtr counter)
        {
            FmtValue v;
            if (PdhGetFormattedCounterValue(counter, Format, IntPtr.Zero, out v) != 0 || (v.Status != 0 && v.Status != 1)) return double.NaN;
            return v.Value;
        }

        // Первый замер только запоминает счётчики (скорости считаются по двум замерам) — тогда null
        public static PerfSample Sample()
        {
            lock (sync)
            {
                if (failed) return null;
                try
                {
                    if (query == IntPtr.Zero)
                    {
                        if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0 ||
                            PdhAddEnglishCounter(query, @"\Processor Information(_Total)\Processor Frequency", IntPtr.Zero, out cFreq) != 0 ||
                            PdhAddEnglishCounter(query, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out cPerf) != 0 ||
                            PdhAddEnglishCounter(query, @"\Processor Information(*)\% Processor Utility", IntPtr.Zero, out cUtil) != 0 ||
                            PdhAddEnglishCounter(query, @"\PhysicalDisk(_Total)\% Disk Time", IntPtr.Zero, out cDisk) != 0 ||
                            PdhAddEnglishCounter(query, @"\PhysicalDisk(_Total)\Disk Read Bytes/sec", IntPtr.Zero, out cRead) != 0 ||
                            PdhAddEnglishCounter(query, @"\PhysicalDisk(_Total)\Disk Write Bytes/sec", IntPtr.Zero, out cWrite) != 0)
                        {
                            failed = true;
                            return null;
                        }
                        // есть не во всех версиях Windows: без него частоту посчитаем по двум предыдущим
                        if (PdhAddEnglishCounter(query, @"\Processor Information(_Total)\Actual Frequency", IntPtr.Zero, out cActual) != 0) cActual = IntPtr.Zero;
                    }
                    if (PdhCollectQueryData(query) != 0) return null;
                    if (!primed) { primed = true; return null; }

                    var s = new PerfSample();
                    s.BaseMHz = One(cFreq);
                    s.PerfPct = One(cPerf);
                    if (cActual != IntPtr.Zero) s.ActualMHz = One(cActual);
                    s.DiskPct = Math.Min(100, One(cDisk));
                    s.ReadMBs = One(cRead) / 1048576.0;
                    s.WriteMBs = One(cWrite) / 1048576.0;

                    var items = GpuEngines.ReadArray(cUtil);
                    if (items == null) return null;
                    s.Cores = InOrder(items);
                    return s;
                }
                catch { failed = true; return null; }
            }
        }

        // Загрузка ядер по их номерам, без строк «всего». Windows называет ядра «0,0», «0,1»… «0,10»: по алфавиту «0,10» встало бы
        // раньше «0,2», и «Ядро 3» показывало бы загрузку десятого
        public static double[] InOrder(IEnumerable<KeyValuePair<string, double>> items)
        {
            return items.Where(kv => !kv.Key.EndsWith("_Total")).OrderBy(kv => CoreNumber(kv.Key)).Select(kv => Math.Min(100, kv.Value)).ToArray();
        }

        // «1,10» — узел 1, ядро 10
        static int CoreNumber(string name)
        {
            int node, core;
            string[] p = name.Split(',');
            return p.Length == 2 && int.TryParse(p[0], out node) && int.TryParse(p[1], out core) ? node * 4096 + core : int.MaxValue;
        }
    }
}
