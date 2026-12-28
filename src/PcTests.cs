using System;
using System.Collections.Generic;
using System.Linq;

namespace VrOptimizer
{
    // Самопроверка: как программа понимает компьютер и шлем — память, видеокарты, процессор, модель шлема, OpenXR. Ничего не меняет
    static class PcTests
    {
        public static void Run(Action<bool, string> check)
        {
            Memory(check);
            Cards(check);
            Cpu(check);
            Class(check);
            Glasses(check);
        }

        static string Tail(List<string> bad) { return bad.Count == 0 ? "" : " (" + string.Join("; ", bad) + ")"; }

        // Что программа пишет в «Результат»
        static List<string> Said(Action act)
        {
            var said = new List<string>();
            var old = Log.ThreadSink;
            string lang = Lang.Code;
            try { Lang.UseForTest("ru"); Log.ThreadSink = (t, k) => said.Add(k + ": " + t); act(); }
            finally { Log.ThreadSink = old; Lang.UseForTest(lang); }
            return said;
        }

        static void Memory(Action<bool, string> check)
        {
            var parts = new Dictionary<string, long> {
                { "M378B5273DH0-CH9", 0 }, { "M378A5244CB0-CRC", 0 }, { "M471A5143EB0-CPB", 0 }, { "99U5474-038.A00LF", 0 }, { "99U5700-032.A00G", 0 }, { "R7416G2606U2S", 0 },
                { "R9416G3206U2S-UO", 0 }, { "CT8G4DFS8266.M8FE", 0 }, { "CT8G4DFD8213.C16FA11", 0 }, { "CT16G48C40U5.M8A1", 0 }, { "HMA81GU6AFR8N-UH", 0 }, { "", 0 },
                { "RMUA5110ME78HAF-2666", 2666 }, { "RMSA3300ME78HBF-2666", 2666 }, { "CMK32GX5M2B5600C36", 5600 }, { "CMK16GX4M2B3200C16", 3200 }, { "F5-6000J3038F16G", 6000 },
                { "F4-3200C16-16GVK", 3200 }, { "F4-3733C17-8GTZR", 3733 }, { "KF560C36-16", 6000 }, { "KF432C16BB/8", 3200 }, { "KF3200C16D4/8GX", 3200 }, { "KHX2666C16D4/8G", 2666 },
                { "TEAMGROUP-UD4-3200", 3200 }, { "4400 C19 Series", 4400 }
            };
            var bad = parts.Where(p => Ram.RatedFromPart(p.Key) != p.Value).Select(p => p.Key + ": " + Ram.RatedFromPart(p.Key) + " вместо " + p.Value).ToList();
            check(bad.Count == 0, "memory: a model number is not taken for its speed, " + parts.Count + " part numbers" + Tail(bad));
            check(Ram.RatedTogether(new long[] { 3200, 2666 }) == 2666 && Ram.RatedTogether(new long[] { 3200, 0 }) == 3200 && Ram.RatedTogether(new long[] { 0, 0 }) == 0 && Ram.RatedTogether(new long[0]) == 0,
                  "memory: sticks with different speeds are judged by the slowest one, an unknown speed doesn't count");

            double total = Info.TotalRamGB(), free = Info.FreeRamGB();
            double wmi = Util.L(Util.P(Util.Wmi("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault(), "TotalPhysicalMemory")) / 1073741824.0;
            check(total > 0 && free > 0 && free <= total && (wmi <= 0 || Math.Abs(total - wmi) < 0.1), "memory: the amount comes from Windows itself, not from WMI (" + total + " GB, " + wmi.ToString("0.0") + " by WMI)");
        }

        static void Cards(Action<bool, string> check)
        {
            var names = new Dictionary<string, bool> {
                { "Intel(R) Arc(TM) B390 GPU", true }, { "Intel(R) Arc(TM) B370 GPU", true }, { "Intel(R) Arc(TM) Pro B390 GPU", true }, { "Intel(R) Arc(TM) 140T GPU (16GB)", true }, { "Intel(R) Graphics", true },
                { "Intel(R) Arc(TM) B580 Graphics", false }, { "Intel(R) Arc(TM) B570 Graphics", false }, { "Intel(R) Arc(TM) Pro B60 Graphics", false }, { "Intel(R) Arc(TM) A380 Graphics", false }
            };
            var bad = names.Where(n => Info.IsIntegratedName(n.Key) != n.Value).Select(n => n.Key).ToList();
            check(bad.Count == 0 && Checks.StrongIntegrated("Intel(R) Arc(TM) B390 GPU"), "graphics: Arc B370 and B390 are built into the processor, other Arc A and B are cards" + Tail(bad));
            check(!Checks.StrongIntegrated("AMD Radeon(TM) 610M") && Checks.StrongIntegrated("AMD Radeon(TM) 680M") && Checks.StrongIntegrated("AMD Radeon(TM) 660M") && Checks.StrongIntegrated("AMD Radeon 780M Graphics"),
                  "graphics: Radeon 610M is not called strong");

            var unreal = new[] { "IddSampleDriver Device HDR", "RustDeskIddDriver Device", "OrayIddDriver Device", "Virtual Display Driver", "Parsec Virtual Display Adapter", "Meta Virtual Monitor", "Microsoft Remote Display Adapter" };
            var real = new[] { "NVIDIA GeForce RTX 5070 Ti", "AMD Radeon RX 7800 XT", "Intel(R) UHD Graphics 770", "AMD Radeon(TM) Graphics", "Microsoft Basic Display Adapter" };
            bad = unreal.Where(n => !Info.IsVirtualName(n)).Concat(real.Where(Info.IsVirtualName)).ToList();
            check(bad.Count == 0, "graphics: virtual monitors are not video cards" + Tail(bad));

            const ulong GB = 1UL << 30;
            Func<string, string, ulong, Info.DriverRecord> rec = (key, name, mem) => new Info.DriverRecord { Key = key, Name = name, Memory = mem };
            var records = new List<Info.DriverRecord> { rec(@"{x}\0000", "NVIDIA GeForce RTX 3060", 0), rec(@"{x}\0001", "NVIDIA GeForce RTX 3060", 12 * GB), rec(@"{x}\0002", "NVIDIA GeForce RTX 3060", 8 * GB), rec(@"{x}\0003", "Intel(R) UHD Graphics 770", GB) };
            check(Info.MemoryOf(records, @"{X}\0002", "NVIDIA GeForce RTX 3060") == 8 * GB && Info.MemoryOf(records, @"{x}\0000", "NVIDIA GeForce RTX 3060") == 12 * GB && Info.MemoryOf(records, null, "NVIDIA GeForce RTX 3060") == 12 * GB &&
                  Info.MemoryOf(records, null, "AMD Radeon RX 7800 XT") == 0 && Info.MemoryOf(new List<Info.DriverRecord>(), null, "x") == 0,
                  "graphics: memory is read from the record of this very card, not of the one that was here before");
        }

        static void Cpu(Action<bool, string> check)
        {
            var old = new[] { "Intel(R) Core(TM) i5 CPU         750  @ 2.67GHz", "Intel(R) Core(TM) i7 CPU         920  @ 2.67GHz", "Intel(R) Core(TM) i7 CPU       Q 720  @ 1.60GHz", "Intel(R) Core(TM) i7 CPU       X 980  @ 3.33GHz" };
            var fresh = new[] { "Intel(R) Core(TM) i5-3470 CPU @ 3.20GHz", "Intel(R) Core(TM) i5-10400F CPU @ 2.90GHz", "Intel(R) Core(TM) Ultra 7 265K", "Intel(R) Core(TM) 7 240H", "AMD Ryzen 5 3600 6-Core Processor" };
            var bad = old.Where(n => !Checks.IsBelowCpuMinimum(n, 4)).Concat(fresh.Where(n => Checks.IsBelowCpuMinimum(n, 6))).ToList();
            check(bad.Count == 0, "processor: first generation Core i5 and i7 are below the minimum" + Tail(bad));

            var silent = Said(delegate { Checks.CpuVerdict("", 0); });
            var small = Said(delegate { Checks.CpuVerdict("Intel(R) Pentium(R) CPU G4560 @ 3.50GHz", 2); });
            check(silent.Count == 1 && silent[0].StartsWith("warn: Windows не сообщил, какой здесь процессор") && small.Any(s => s.StartsWith("bad: Меньше 4 ядер")), "processor: no answer from Windows is not «less than 4 cores» (" + string.Join(" | ", silent) + ")");

            Func<double, double, bool> low = GameReady.LowSpace;
            check(!low(280, 4000) && !low(130, 2000) && !low(60, 1000) && low(45, 1000) && low(30, 500) && low(14, 100) && !low(20, 120) && low(5, 0), "disk space: 280 GB free on a 4 TB drive is not «low»");
        }

        // Класс компьютера: чего Windows не сообщил, то не «0» и не «нет»
        static void Class(Action<bool, string> check)
        {
            string lang = Lang.Code;
            try
            {
                Lang.UseForTest("ru");
                var card = new GpuInfo { Name = "NVIDIA GeForce RTX 5070", VramGB = 12 };
                Func<GpuInfo, long, double, string> of = (g, cores, ram) => { var t = Profiles.TierOf(g, cores, ram); return t.Level + " " + t.Summary; };
                var want = new Dictionary<string, string> {
                    { of(card, 20, 31.8), "2 RTX 5070 (12 ГБ) · 20 ядер · 32 ГБ ОЗУ" },
                    { of(new GpuInfo { Name = "NVIDIA GeForce RTX 5080", VramGB = 16 }, 8, 64), "3 RTX 5080 (16 ГБ) · 8 ядер · 64 ГБ ОЗУ" },
                    { of(new GpuInfo { Name = "AMD Radeon 780M Graphics", VramGB = 4, Integrated = true }, 8, 32), "0 Radeon 780M Graphics · 8 ядер · 32 ГБ ОЗУ" },
                    { of(card, 2, 32), "0 RTX 5070 (12 ГБ) · 2 ядер · 32 ГБ ОЗУ" },
                    { of(card, 0, 32), "1 RTX 5070 (12 ГБ) · 32 ГБ ОЗУ" },
                    { of(null, 0, 32), "1 32 ГБ ОЗУ" },
                    { of(null, 0, double.NaN), "1 " },
                    { of(null, 12, 4), "0 12 ядер · 4 ГБ ОЗУ" }
                };
                var bad = want.Where(w => w.Key != w.Value).Select(w => w.Key + " вместо " + w.Value).ToList();
                check(bad.Count == 0, "PC class: what Windows didn't report is neither «0 cores» nor «no graphics card»" + Tail(bad));
            }
            finally { Lang.UseForTest(lang); }
        }

        static void Glasses(Action<bool, string> check)
        {
            var models = new Dictionary<string, string> {
                { "VIVE Cosmos", "other" }, { "VIVE Focus 3", "other" }, { "VIVE Focus Vision", "other" }, { "VIVE XR Elite", "other" }, { "Vive MV", "vive" }, { "Vive. MV", "vive" }, { "VIVE_Pro MV", "vivepro" }, { "VIVE Pro 2 MV", "vivepro2" },
                { "Oculus Quest", "quest1" }, { "Index", "index" }
            };
            var bad = models.Where(m => Headset.FamilyOf(m.Key) != m.Value).Select(m => m.Key + ": " + Headset.FamilyOf(m.Key)).ToList();
            check(bad.Count == 0, "headset: Vive Cosmos, Focus and XR Elite don't get the screen of the first Vive" + Tail(bad));

            // журнал SteamVR при подключении через Steam Link: после шлема в нём руки и контроллеры
            const string head = "Mon Dec 21 2026 05:29:07.412 [Info] - vrlink: ";
            string log = head + "ReceivedHMDStaticProps. Model Number: Oculus Quest2, Serial Number: VRLINKHMDQUEST2 (2)\r\n" + head + "ModelNumber Oculus Quest2\r\n" + head + "ModelNumber VRLink Hand Tracker (Left Hand)\r\n" +
                         head + "ModelNumber VRLink Hand Tracker (Right Hand)\r\n" + head + "ModelNumber Oculus Quest2 (Left Controller)\r\n" + head + "ModelNumber Oculus Quest2 (Right Controller)\r\n";
            var hands = new List<string>();
            string model = Headset.ModelFromLog(log, hands);
            check(model == "Oculus Quest2" && hands.Count == 2 && hands.All(c => c.Contains("Controller")), "headset: Steam Link's hand tracking is not taken for the headset (" + model + ")");
            var index = new List<string>();
            string own = Headset.ModelFromLog("ModelNumber Index\nModelNumber Knuckles Left\nModelNumber Knuckles Right\nModelNumber VIVE Tracker 3.0 MV\nModelNumber Valve Lighthouse\n", index);
            check(own == "Index" && index.Count == 2 && Headset.ModelFromLog("ModelNumber Vive Tracker MV\n", index) == null && Headset.ModelFromLog("", index) == null, "headset: body trackers and base stations are not taken for the headset (" + own + ")");

            // частота — только та, что шлем умеет
            Func<string, int, int[], string> tip = (family, level, rates) =>
                string.Join(" | ", Said(delegate { VrInfo.Recommend(new Headset { Found = true, Family = family, Name = "x", Connection = "Virtual Desktop (Wi-Fi)", WiFi = true, Rates = rates }, new PcTier { Level = level }, 1.5); }));
            string first = tip("quest1", 3, new[] { 72 }), pro = tip("questpro", 1, new[] { 72, 90 }), second = tip("quest2", 2, new[] { 72, 80, 90, 120 });
            check(first.Contains("частота 72 Гц") && pro.Contains("частота 72 Гц") && second.Contains("частота 90 Гц"), "headset: the advice names a refresh rate this headset has");

            // среда OpenXR указана, а файла нет
            var found = VrHealth.Evaluate(new VrState { HeadsetFound = true, OpenXrKnown = false, OpenXrPath = "x", PowerHigh = true, GpuLoad = 40, FreeRamGB = 12 });
            var lost = found.FirstOrDefault(v => v.Title.Contains("OpenXR"));
            check(lost != null && lost.Level == "warn" && lost.Title == "OpenXR" && lost.Cause.Contains("удалён или повреждён"), "openxr: a missing runtime file is called missing, not «another runtime»");
        }
    }
}
