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
    // Видеокарта NVIDIA через официальный NVML (nvml.dll ставится вместе с драйвером):
    // температура, лимит мощности и вентиляторы. Менять можно только с правами администратора.
    static class Nvml
    {
        [DllImport("nvml.dll")] static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr dev);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetName(IntPtr dev, StringBuilder name, uint len);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr dev, int sensor, out uint t);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerManagementLimit(IntPtr dev, out uint mw);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerManagementLimitConstraints(IntPtr dev, out uint min, out uint max);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerManagementDefaultLimit(IntPtr dev, out uint mw);
        [DllImport("nvml.dll")] static extern int nvmlDeviceSetPowerManagementLimit(IntPtr dev, uint mw);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetNumFans(IntPtr dev, out uint n);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetFanSpeed_v2(IntPtr dev, uint fan, out uint pct);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetMinMaxFanSpeed(IntPtr dev, out uint min, out uint max);
        [DllImport("nvml.dll")] static extern int nvmlDeviceSetFanSpeed_v2(IntPtr dev, uint fan, uint pct);
        [DllImport("nvml.dll")] static extern int nvmlDeviceSetDefaultFanSpeed_v2(IntPtr dev, uint fan);


        static readonly object sync = new object();
        static bool tried, ok;
        static IntPtr dev;
        static string name;

        public static bool Ready
        {
            get
            {
                lock (sync)
                {
                    if (!tried)
                    {
                        tried = true;
                        try
                        {
                            ok = nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out dev) == 0;
                            if (ok)
                            {
                                var sb = new StringBuilder(96);
                                if (nvmlDeviceGetName(dev, sb, 96) == 0) name = sb.ToString();
                            }
                        }
                        catch { ok = false; }   // нет драйвера NVIDIA
                    }
                    return ok;
                }
            }
        }

        public static string Name { get { return Ready ? name : null; } }

        public static string Err(int rc)
        {
            switch (rc)
            {
                case 0: return null;
                case 3: return "драйвер этого не поддерживает";
                case 4: return "нужны права администратора";
                case 999: return "видеокарта NVIDIA не найдена";
                default: return "ошибка драйвера (код " + rc + ")";
            }
        }

        public static double TempC()
        {
            if (!Ready) return double.NaN;
            uint t;
            return nvmlDeviceGetTemperature(dev, 0, out t) == 0 ? t : double.NaN;
        }

        public static bool PowerInfo(out int curW, out int minW, out int maxW, out int defW)
        {
            curW = minW = maxW = defW = 0;
            if (!Ready) return false;
            uint c, mn, mx, df;
            if (nvmlDeviceGetPowerManagementLimit(dev, out c) != 0 || nvmlDeviceGetPowerManagementLimitConstraints(dev, out mn, out mx) != 0 ||
                nvmlDeviceGetPowerManagementDefaultLimit(dev, out df) != 0) return false;
            curW = (int)Math.Round(c / 1000.0);
            minW = (int)Math.Ceiling(mn / 1000.0);
            maxW = (int)Math.Floor(mx / 1000.0);
            defW = (int)Math.Round(df / 1000.0);
            return true;
        }

        public static int SetPowerW(int w)
        {
            if (!Ready) return 999;
            uint mn, mx;
            if (nvmlDeviceGetPowerManagementLimitConstraints(dev, out mn, out mx) != 0) return 3;
            long mw = Math.Max(mn, Math.Min(mx, (long)w * 1000));
            return nvmlDeviceSetPowerManagementLimit(dev, (uint)mw);
        }

        public static int FanCount
        {
            get { if (!Ready) return 0; uint n; return nvmlDeviceGetNumFans(dev, out n) == 0 ? (int)n : 0; }
        }

        public static int FanPct()
        {
            if (!Ready) return -1;
            uint p;
            return nvmlDeviceGetFanSpeed_v2(dev, 0, out p) == 0 ? (int)p : -1;
        }

        public static int FanMin()
        {
            if (!Ready) return 30;
            uint mn, mx;
            return nvmlDeviceGetMinMaxFanSpeed(dev, out mn, out mx) == 0 ? (int)mn : 30;
        }

        public static int SetFans(int pct)
        {
            int n = FanCount, rc = n == 0 ? 3 : 0;
            for (int i = 0; i < n; i++) { int r = nvmlDeviceSetFanSpeed_v2(dev, (uint)i, (uint)pct); if (r != 0) rc = r; }
            return rc;
        }

        public static int FansAuto()
        {
            int n = FanCount, rc = n == 0 ? 3 : 0;
            for (int i = 0; i < n; i++) { int r = nvmlDeviceSetDefaultFanSpeed_v2(dev, (uint)i); if (r != 0) rc = r; }
            return rc;
        }
    }

    // Кривая вентиляторов видеокарты: работает, пока программа открыта. При закрытии — снова автоматика производителя.
    static class FanController
    {
        // температура °C → обороты %
        public static readonly int[,] QuietCurve = { { 45, 30 }, { 58, 35 }, { 66, 45 }, { 72, 60 }, { 78, 80 }, { 83, 100 } };
        public static readonly int[,] TurboCurve = { { 35, 40 }, { 50, 50 }, { 60, 65 }, { 68, 80 }, { 75, 100 } };

        static readonly object sync = new object();
        static System.Threading.Timer timer;
        static string kind = "auto";
        static int fixedPct, minPct = 30, last = -1;
        static int[] custom;
        public static readonly int[] CurveTemps = { 30, 40, 50, 60, 70, 80, 90, 100 };   // точки своей кривой (°C)

        public static int[,] ToCurve(int[] values)
        {
            var c = new int[CurveTemps.Length, 2];
            for (int i = 0; i < CurveTemps.Length; i++) { c[i, 0] = CurveTemps[i]; c[i, 1] = values != null && i < values.Length ? values[i] : 60; }
            return c;
        }

        // Пресеты в виде точек на тех же температурах (для графика)
        public static int[] Sample(int[,] curve) { return CurveTemps.Select(x => Interp(curve, x)).ToArray(); }

        public static string Kind { get { lock (sync) return kind; } }

        public static int Interp(int[,] c, double t)
        {
            int n = c.GetLength(0);
            if (t <= c[0, 0]) return c[0, 1];
            for (int i = 1; i < n; i++)
                if (t <= c[i, 0])
                    return (int)Math.Round(c[i - 1, 1] + (c[i, 1] - c[i - 1, 1]) * (t - c[i - 1, 0]) / (c[i, 0] - c[i - 1, 0]));
            return c[n - 1, 1];
        }

        // Сколько поставить при такой температуре. Страховка: от 80 °C — не меньше 75 %, от 85 °C — всегда 100 %
        public static int Target(string k, int fixedValue, int minValue, double t, int[] curve = null)
        {
            // Температуры нет, кривую считать не по чему: постоянные обороты, которые выбрал человек, держим; иначе 70 %
            if (double.IsNaN(t)) return Math.Max(minValue, Math.Min(100, k == "fixed" ? fixedValue : 70));
            int v = k == "quiet" ? Interp(QuietCurve, t) : k == "turbo" ? Interp(TurboCurve, t) : k == "custom" && curve != null ? Interp(ToCurve(curve), t) : fixedValue;
            if (t >= 80) v = Math.Max(v, 75);
            if (t >= 85) v = 100;
            return Math.Max(minValue, Math.Min(100, v));
        }

        // Включить кривую («quiet», «turbo»), постоянные обороты («fixed») или автоматику («auto»). Возвращает текст ошибки или null
        public static string Set(string k, int pct, int[] curve = null)
        {
            lock (sync)
            {
                if (timer != null) { timer.Dispose(); timer = null; }
                if (k == "auto")
                {
                    int rc0 = kind != "auto" || Tuning.FanTaken ? Nvml.FansAuto() : 0;
                    kind = "auto";
                    last = -1;
                    if (rc0 == 0) Tuning.FanTaken = false;   // не вышло вернуть автоматику (нет прав) — запомним, что вентиляторы ещё на ручном
                    return Nvml.Err(rc0);
                }
                kind = k;
                fixedPct = pct;
                custom = curve != null ? (int[])curve.Clone() : null;
                if (k == "custom" && custom == null) kind = "fixed";
                minPct = Nvml.FanMin();
                last = -1;
                int rc = ApplyNow();
                if (rc != 0) { Nvml.FansAuto(); kind = "auto"; return Nvml.Err(rc); }
                Tuning.FanTaken = true;
                timer = new System.Threading.Timer(delegate { lock (sync) { if (kind != "auto") ApplyNow(); } }, null, 2000, 2000);
                return null;
            }
        }

        static int same;

        static int ApplyNow()
        {
            int want = Target(kind, fixedPct, minPct, Nvml.TempC(), custom);
            if (last >= 0 && want < last) want = Math.Max(want, last - 4);   // вниз — плавно, без «качелей»
            // то же значение — раз в 30 секунд всё равно повторяем: после сна компьютера драйвер сам возвращает автоматику
            if (want == last && ++same < 15) return 0;
            same = 0;
            int rc = Nvml.SetFans(want);
            if (rc == 0) last = want;
            return rc;
        }
    }

    // Процессор через схему питания Windows: турбобуст (PERFBOOSTMODE, 7 режимов как в G-Helper)
    // и ограничение частоты (PROCFREQMAX — производительные ядра, PROCFREQMAX1 — энергоэффективные)
    static class CpuBoost
    {
        const string Sub = "54533251-82be-4824-96c1-47b60b740d00";
        public const string Boost = "be337238-0d82-4146-a960-4f3749d470c7";
        public const string FreqP = "75b0ae3f-bce0-45a7-8c89-c9611c25e100", FreqE = "75b0ae3f-bce0-45a7-8c89-c9611c25e101";

        public static bool Read(out string scheme, out int ac, out int dc) { return ReadSetting(Boost, out scheme, out ac, out dc); }
        public static bool Write(string scheme, int ac, int dc) { return WriteSetting(scheme, Boost, ac, dc); }

        public static bool ReadSetting(string setting, out string scheme, out int ac, out int dc)
        {
            ac = dc = -1;
            scheme = Power.ActiveGuid();
            if (scheme == null) return false;
            string o = Util.Run("powercfg.exe", "/qh " + scheme + " " + Sub + " " + setting);
            var m = Regex.Matches(o, "0x([0-9a-fA-F]{8})");
            if (m.Count < 2) return false;
            ac = (int)Math.Min(int.MaxValue, Convert.ToInt64(m[m.Count - 2].Groups[1].Value, 16));
            dc = (int)Math.Min(int.MaxValue, Convert.ToInt64(m[m.Count - 1].Groups[1].Value, 16));
            return true;
        }

        public static bool WriteSetting(string scheme, string setting, int ac, int dc)
        {
            if (Util.Guid(scheme) == null || ac < 0 || dc < 0) return false;
            string o;
            int c1 = Util.Run("powercfg.exe", "/setacvalueindex " + scheme + " " + Sub + " " + setting + " " + ac, out o);
            int c2 = Util.Run("powercfg.exe", "/setdcvalueindex " + scheme + " " + Sub + " " + setting + " " + dc, out o);
            if (string.Equals(scheme, Power.ActiveGuid(), StringComparison.OrdinalIgnoreCase)) Util.Run("powercfg.exe", "/setactive " + scheme, out o);
            return c1 == 0 && c2 == 0;
        }

        // Варианты для выпадающего списка (как в G-Helper)
        public static readonly string[] Titles = {
            "Disabled — тихо и холодно, но медленнее",
            "Enabled — обычный",
            "Aggressive — максимум частоты (для игр)",
            "Efficient Enabled — включается реже",
            "Efficient Aggressive — экономно, но быстро",
            "Aggressive at Guaranteed — агрессивный, если гарантирован",
            "Efficient Aggressive at Guaranteed — экономный агрессивный, если гарантирован"
        };

        public static string Name(int v)
        {
            switch (v)
            {
                case 0: return "Disabled";
                case 1: return "Enabled";
                case 2: return "Aggressive";
                case 3: return "Efficient Enabled";
                case 4: return "Efficient Aggressive";
                case 5: return "Aggressive at Guaranteed";
                case 6: return "Efficient Aggressive at Guaranteed";
                default: return "Unknown";
            }
        }
    }

    static class CpuInfo
    {
        static string name;

        public static string Name
        {
            get
            {
                if (name == null)
                {
                    try { name = Util.S(Util.P(Util.Wmi("SELECT Name FROM Win32_Processor").FirstOrDefault(), "Name")).Trim(); }
                    catch { name = ""; }
                }
                return name;
            }
        }

        // Можно ли разгонять этот процессор и как
        // Ноутбучный процессор: Intel …U/H/HX/P/V, Core Ultra …H/U/V, Ryzen …U/H/HS/HX, Ryzen AI
        public static bool IsMobile(string n)
        {
            n = n ?? "";
            if (Regex.IsMatch(n, @"Ryzen\s+AI\b", RegexOptions.IgnoreCase)) return true;
            var m = Regex.Match(n, @"\b(?:i[3579]-|Ryzen\s+\d\s+(?:PRO\s+)?|Ultra\s+\d\s+|Core\s+\d\s+)\d{3,5}([A-Z]{0,3})\b", RegexOptions.IgnoreCase);
            return m.Success && Regex.IsMatch(m.Groups[1].Value, "^(U|H|HS|HX|HK|P|V|Y|M|G7|G4|G1)$", RegexOptions.IgnoreCase);
        }

        static string board;

        // Материнская плата: производитель и модель (например «Acer H810M41»)
        public static string Board
        {
            get
            {
                if (board == null)
                {
                    try
                    {
                        var b = Util.Wmi("SELECT Manufacturer, Product FROM Win32_BaseBoard").FirstOrDefault();
                        board = (Util.S(Util.P(b, "Manufacturer")) + " " + Util.S(Util.P(b, "Product"))).Trim();
                    }
                    catch { board = ""; }
                }
                return board;
            }
        }

        // Чипсет платы по её названию: Intel — Z790, H810, B760…; AMD — X670E, B650…
        public static string Chipset(string b)
        {
            var m = Regex.Match(b ?? "", @"(?<![A-Z0-9])([ZHBQ]\d{3}|[XBA]\d{3})", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
        }

        // Склеить предложения через пробел, пропуская пустые (например, если плату не удалось определить)
        static string Sentences(params string[] parts) { return string.Join(" ", parts.Where(p => !string.IsNullOrEmpty(p))); }

        public static string OcNote(string n) { return OcNote(n, Board); }

        // Разгон процессора: Intel — только модели с буквой K и только на платах Z-серии; AMD (PBO) — на платах X и B
        public static string OcNote(string n, string boardName)
        {
            n = n ?? "";
            if (IsMobile(n))
                return "Процессор ноутбука: разгон закрыт производителем (и в BIOS ноутбука его обычно нет). Режим работы меняет турбобуст и лимиты — так ноутбук тише или быстрее.";
            string chip = Chipset(boardName);
            string plate = string.IsNullOrEmpty(boardName) ? null : chip != null ? Lang.F("Плата: {0} (чипсет {1}).", boardName, chip) : Lang.F("Плата: {0}.", boardName);
            const string mode = "Режим работы меняет только турбобуст.";
            if (n.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var m = Regex.Match(n, @"(\d{3,5})([A-Z]{0,3})\b");
                bool k = m.Success && m.Groups[2].Value.Contains("K");
                if (!k) return Sentences("Процессор не разблокирован: разгоняются только модели Intel с буквой K — частоты не поднять.", plate,
                                         "Режим работы меняет турбобуст: «Тихий» выключает, «Турбо» делает агрессивным.");
                if (chip == null) return Sentences("Разблокированная модель (K). Разгон — в BIOS или Intel XTU, программа его не трогает.",
                                                   "Плату не удалось определить: для разгона нужна плата на чипсете Z-серии (Z790, Z890).", plate);
                if (chip[0] != 'Z') return Sentences("Разблокированная модель (K), но плата для разгона не подходит: нужен чипсет Z-серии.", plate,
                                                     "Множитель на ней не поднять. " + mode);
                return Sentences("Разблокированная модель (K) на плате Z-серии: разгон — в BIOS или Intel XTU, программа его не трогает (для автоматики это рискованно).", mode);
            }
            if (n.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (chip == null) return Sentences("Ryzen лучше всего ускоряется функцией Precision Boost Overdrive (PBO) в BIOS или в AMD Ryzen Master — нужна плата на чипсете X или B.", mode);
                if (chip[0] == 'X' || chip[0] == 'B') return Sentences("Плата подходит для PBO. Ryzen разгоняется функцией PBO в BIOS или в AMD Ryzen Master.", plate, mode);
                return Sentences("Плата не подходит для PBO: Ryzen разгоняется только на чипсетах X или B.", plate, mode);
            }
            return "Режим работы меняет турбобуст процессора.";
        }
    }

    // Сколько обычно держат такие же видеокарты — по обзорам и отзывам владельцев (Reddit, форумы). Значения в МГц, как в MSI Afterburner
    class OcPreset
    {
        public string Family, Typical;
        public int SafeCore, SafeMem, AboveCore, AboveMem;
    }

    static class OcPresets
    {
        static readonly object[][] Table = {
            new object[] { @"RTX\s*5090", "RTX 5090", 150, 1000, 250, 1500, "ядро +200…+350 МГц, память +1500…+2000 МГц" },
            new object[] { @"RTX\s*5080", "RTX 5080", 250, 1500, 350, 2000, "ядро +300…+450 МГц, память +2000…+3000 МГц" },
            new object[] { @"RTX\s*5070\s*Ti", "RTX 5070 Ti", 250, 1500, 350, 2000, "ядро +300…+450 МГц, память +2000…+3000 МГц" },
            new object[] { @"RTX\s*5070", "RTX 5070", 200, 1500, 300, 2000, "ядро +200…+400 МГц, память +1500…+3000 МГц" },
            new object[] { @"RTX\s*506\d", "RTX 5060", 200, 1500, 300, 2000, "ядро +250…+400 МГц, память +2000…+3000 МГц" },
            new object[] { @"RTX\s*50\d\d", "RTX 50", 200, 1500, 300, 2000, "ядро +200…+400 МГц, память +1500…+3000 МГц" },
            new object[] { @"RTX\s*40\d\d", "RTX 40", 120, 800, 180, 1200, "ядро +150…+250 МГц, память +1000…+1500 МГц" },
            new object[] { @"RTX\s*30[89]0", "RTX 3080/3090", 75, 400, 120, 700, "ядро +100…+150 МГц, память +500…+1000 МГц (память GDDR6X сильно греется)" },
            new object[] { @"RTX\s*30\d\d", "RTX 30", 75, 500, 120, 800, "ядро +100…+150 МГц, память +600…+1000 МГц" },
            new object[] { @"RTX\s*20\d\d|GTX\s*16\d\d", "RTX 20 / GTX 16", 60, 400, 100, 600, "ядро +80…+120 МГц, память +400…+800 МГц" },
        };

        public static OcPreset For(string gpuName)
        {
            string n = gpuName ?? "";
            foreach (var r in Table)
                if (Regex.IsMatch(n, (string)r[0], RegexOptions.IgnoreCase))
                    return new OcPreset { Family = (string)r[1], SafeCore = (int)r[2], SafeMem = (int)r[3], AboveCore = (int)r[4], AboveMem = (int)r[5], Typical = (string)r[6] };
            return new OcPreset { Family = "эта видеокарта", SafeCore = 50, SafeMem = 200, AboveCore = 75, AboveMem = 300, Typical = "сильно зависит от карты — начинай с ядра +50 МГц" };
        }
    }

    // Режимы работы (как в G-Helper): мощность и вентиляторы видеокарты, турбобуст процессора; плюс разгон.
    // Всё запоминается в tuning.json и возвращается кнопкой «Сбросить к заводским» или «Вернуть как было».
    static class Tuning
    {
        public static readonly string[] Modes = { "quiet", "balance", "turbo", "manual" };
        public static readonly string[] ModeNames = { "Тихий", "Баланс", "Турбо", "Вручную" };

        public static string Mode = "balance";
        public static int ManPowerW, ManFanPct = 60, ManCpuMHz, ManPowerMode = -1;
        public static int[] ManCurve = { 30, 35, 45, 55, 65, 80, 95, 100 };   // своя кривая вентилятора, % на 30…100 °C
        public static string PlanScheme, PlanOverlay;                           // схема и режим питания Windows до программы
        static string PlanSet;                                                  // какую схему включила сама программа
        static bool starting;                                                   // режим включается заново при запуске программы
        public static string ManFan = "auto", ManCpu = "keep";   // ManCpu: «keep» или режим турбобуста 0…6
        public static int OcCore, OcMem;
        public static string OcAt;                                  // когда последний раз ставили разгон (UTC, «o»)
        public static bool FanTaken, PowerChanged;
        public static string CpuScheme;
        public static int CpuAc = -1, CpuDc = -1;
        public static string FreqScheme;                         // ограничение частоты: как было до программы
        public static int FreqAc = -1, FreqDc = -1, Freq1Ac = -1, Freq1Dc = -1;

        public const string AdminNote = "Для этого нужны права администратора: закрой программу, открой снова и нажми «Да» в окне Windows.";

        public static string ModeName(string k) { int i = Array.IndexOf(Modes, k); return i < 0 ? k : ModeNames[i]; }

        static string FilePath { get { return Path.Combine(Backup.DirPath, "tuning.json"); } }

        public static bool HasChanges { get { return Mode != "balance" || OcCore != 0 || OcMem != 0 || OcAt != null || PowerChanged || CpuScheme != null || FreqScheme != null || PlanScheme != null || FanTaken; } }

        // Есть ли что возвращать (по файлу в текущей папке настроек — самопроверка подменяет папку)
        public static bool FileHasChanges() { return File.Exists(FilePath); }

        public static void Load()
        {
            Mode = "balance"; ManPowerW = 0; ManFanPct = 60; ManFan = "auto"; ManCpu = "keep"; ManCpuMHz = 0;
            OcCore = OcMem = 0; OcAt = null; FanTaken = PowerChanged = false; CpuScheme = null; CpuAc = CpuDc = -1;
            FreqScheme = null; FreqAc = FreqDc = Freq1Ac = Freq1Dc = -1;
            ManPowerMode = -1; ManCurve = new[] { 30, 35, 45, 55, 65, 80, 95, 100 }; PlanScheme = PlanOverlay = PlanSet = null;
            try
            {
                if (!File.Exists(FilePath)) return;
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(FilePath, Encoding.UTF8));
                Func<string, object> g = k => { object v; return d.TryGetValue(k, out v) ? v : null; };
                Func<string, int, int> i = (k, def) => { var v = g(k); try { return v == null ? def : Convert.ToInt32(v); } catch { return def; } };
                Mode = g("Mode") as string ?? "balance";
                if (Array.IndexOf(Modes, Mode) < 0) Mode = "balance";
                ManPowerW = i("ManPowerW", 0); ManFanPct = i("ManFanPct", 60);
                ManFan = g("ManFan") as string ?? "auto"; ManCpu = g("ManCpu") as string ?? "keep";
                OcCore = i("OcCore", 0); OcMem = i("OcMem", 0);
                OcAt = g("OcAt") as string;
                FanTaken = g("FanTaken") is bool && (bool)g("FanTaken");
                PowerChanged = g("PowerChanged") is bool && (bool)g("PowerChanged");
                CpuScheme = Util.Guid(g("CpuScheme") as string);   // только настоящий GUID схемы и значения 0…6
                CpuAc = i("CpuAc", -1); CpuDc = i("CpuDc", -1);
                if (CpuAc < 0 || CpuAc > 6 || CpuDc < 0 || CpuDc > 6) { CpuScheme = null; CpuAc = CpuDc = -1; }
                if (ManPowerW < 0 || ManPowerW > 2000) ManPowerW = 0;
                if (ManFanPct < 0 || ManFanPct > 100) ManFanPct = 60;
                if (Math.Abs(OcCore) > 1000 || Math.Abs(OcMem) > 6000) OcCore = OcMem = 0;
                if (OcCore == 0 && OcMem == 0) OcAt = null;
                if (ManCpu == "quiet") ManCpu = "0";        // так было в версии 1.5
                if (ManCpu == "turbo") ManCpu = "2";
                if (CpuVal(ManCpu) < 0) ManCpu = "keep";
                ManCpuMHz = i("ManCpuMHz", 0);
                ManPowerMode = i("ManPowerMode", -1);
                if (ManPowerMode < -1 || ManPowerMode > 3) ManPowerMode = -1;
                var mc = g("ManCurve") as System.Collections.ArrayList;
                if (mc != null && mc.Count == FanController.CurveTemps.Length)
                {
                    var arr = new int[mc.Count];
                    bool okc = true;
                    for (int k = 0; k < mc.Count; k++) { try { arr[k] = Convert.ToInt32(mc[k]); } catch { okc = false; } if (arr[k] < 0 || arr[k] > 100) okc = false; }
                    for (int k = 1; k < arr.Length; k++) arr[k] = Math.Max(arr[k], arr[k - 1]);   // с ростом температуры обороты не падают
                    if (okc) ManCurve = arr;
                }
                PlanScheme = Util.Guid(g("PlanScheme") as string);
                PlanOverlay = g("PlanOverlay") as string;
                PlanSet = Util.Guid(g("PlanSet") as string);
                Guid og;
                if (PlanOverlay != null && !Guid.TryParse(PlanOverlay, out og)) { PlanScheme = null; PlanOverlay = null; }
                if (ManCpuMHz < 0 || ManCpuMHz > 10000) ManCpuMHz = 0;
                FreqScheme = Util.Guid(g("FreqScheme") as string);
                FreqAc = i("FreqAc", -1); FreqDc = i("FreqDc", -1); Freq1Ac = i("Freq1Ac", -1); Freq1Dc = i("Freq1Dc", -1);
                if (FreqAc < 0 || FreqDc < 0 || Freq1Ac < 0 || Freq1Dc < 0 || FreqAc > 100000 || FreqDc > 100000 || Freq1Ac > 100000 || Freq1Dc > 100000)
                { FreqScheme = null; FreqAc = FreqDc = Freq1Ac = Freq1Dc = -1; }
            }
            catch { }
        }

        public static int CpuVal(string cpu) { int v; return cpu != null && int.TryParse(cpu, out v) && v >= 0 && v <= 6 ? v : -1; }

        // Почему последнее сохранение не записалось (null — всё записано). Раньше ошибка терялась молча: тогда после
        // аварийного закрытия программа не узнала бы, что вентиляторы остались на ручном режиме
        public static string SaveError;

        public static void Save()
        {
            SaveError = null;
            try
            {
                if (!HasChanges) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
                Directory.CreateDirectory(Backup.DirPath);
                var d = new Dictionary<string, object> {
                    { "Mode", Mode }, { "ManPowerW", ManPowerW }, { "ManFanPct", ManFanPct }, { "ManFan", ManFan }, { "ManCpu", ManCpu },
                    { "OcCore", OcCore }, { "OcMem", OcMem }, { "OcAt", OcAt }, { "FanTaken", FanTaken }, { "PowerChanged", PowerChanged },
                    { "CpuScheme", CpuScheme }, { "CpuAc", CpuAc }, { "CpuDc", CpuDc }, { "ManCpuMHz", ManCpuMHz },
                    { "FreqScheme", FreqScheme }, { "FreqAc", FreqAc }, { "FreqDc", FreqDc }, { "Freq1Ac", Freq1Ac }, { "Freq1Dc", Freq1Dc },
                    { "ManPowerMode", ManPowerMode }, { "ManCurve", ManCurve }, { "PlanScheme", PlanScheme }, { "PlanOverlay", PlanOverlay }, { "PlanSet", PlanSet }
                };
                Util.WriteAllTextSafe(FilePath, new JavaScriptSerializer().Serialize(d));
            }
            catch (Exception ex) { SaveError = ex.Message; }
        }

        class Plan { public int PowerPct = 100, PowerW, FanPct, CpuMHz, PowerMode = -1; public string Fan = "auto", Cpu = "keep"; public int[] Curve; }

        static Plan PlanFor(string mode)
        {
            switch (mode)
            {
                case "quiet": return new Plan { PowerPct = 80, Fan = "quiet", Cpu = "0" };
                case "turbo": return new Plan { PowerPct = 1000, Fan = "turbo", Cpu = "2" };
                case "manual": return new Plan { PowerW = ManPowerW, Fan = ManFan, FanPct = ManFanPct, Cpu = ManCpu, CpuMHz = ManCpuMHz, PowerMode = ManPowerMode, Curve = ManCurve };
                default: return new Plan();
            }
        }

        public static string FanText(string fan, int pct)
        {
            switch (fan)
            {
                case "quiet": return "тихая кривая (при нагреве всё равно разгоняются)";
                case "turbo": return "турбо-кривая — громче, зато карта холоднее";
                case "fixed": return "постоянно " + pct + " % (при 80 °C — не меньше 75 %, при 85 °C — 100 %)";
                case "custom": return "своя кривая (при 80 °C — не меньше 75 %, при 85 °C — 100 %)";
                default: return "автоматика производителя";
            }
        }

        public static string CpuText(string cpu, int mhz)
        {
            int v = CpuVal(cpu);
            string s = v < 0 ? "CPU Boost: Default" : "CPU Boost: " + CpuBoost.Name(v) + (v == 0 ? " " + Lang.T("(холоднее и тише, но медленнее)") : "");
            return s + (mhz > 0 ? ", " + Lang.T("частота не выше " + mhz + " МГц") : "");
        }

        static string FanShort(string fan, int pct)
        {
            switch (fan)
            {
                case "quiet": return "тихая кривая вентиляторов";
                case "turbo": return "турбо-кривая вентиляторов (громче, но холоднее)";
                case "fixed": return "вентиляторы постоянно " + pct + " %";
                case "custom": return "своя кривая вентиляторов";
                default: return "вентиляторы — автоматика";
            }
        }

        static string CpuShort(string cpu, int mhz)
        {
            int v = CpuVal(cpu);
            string s = v < 0 ? "CPU Boost: Default" : "CPU Boost: " + CpuBoost.Name(v);
            return s + (mhz > 0 ? ", " + Lang.T("не выше " + mhz + " МГц") : "");
        }

        // Что режим сделает на этом компьютере (коротко)
        public static string Describe(string mode)
        {
            int cur, mn, mx, df;
            bool pw = Nvml.PowerInfo(out cur, out mn, out mx, out df);
            var p = PlanFor(mode);
            int w = !pw ? 0 : p.PowerW > 0 ? p.PowerW : p.PowerPct >= 1000 ? mx : (int)Math.Round(df * p.PowerPct / 100.0);
            if (pw) w = Math.Max(mn, Math.Min(mx, w));
            string power = !pw ? "" : w == df ? w + " Вт (заводская)" : "до " + w + " Вт (из " + df + ")";
            if (pw && mode == "turbo" && mx <= df) power = mx + " Вт — это максимум для неё";
            string gpu = pw ? "Видеокарта: " + power + ", " + FanShort(p.Fan, p.FanPct) + ". " : "";
            string lap = mode != "manual" && Laptop.HasVendorMode ? " Ноутбук " + Laptop.VendorName + ": режим «" + Laptop.ModeName(mode) + "»." : "";
            switch (mode)
            {
                case "quiet": return gpu + "Процессор: " + CpuShort(p.Cpu, p.CpuMHz) + "." + lap + " Для работы и кино — в тяжёлых играх FPS ниже.";
                case "turbo": return gpu + "Процессор: " + CpuShort(p.Cpu, p.CpuMHz) + "." + lap + " Для тяжёлых игр и VR.";
                case "manual": return gpu + "Процессор: " + CpuShort(p.Cpu, p.CpuMHz) + "." + (p.PowerMode >= 0 ? " Windows Power Mode: " + WinPowerMode.Names[p.PowerMode] + "." : "");
                default: return "Как задумал производитель: " + (pw ? power + ", вентиляторы — автоматика, " : "") + "CPU Boost: Default." + lap;
            }
        }

        // Включить режим. say(текст, вид) — куда писать, что сделано
        public static void ApplyMode(string mode, Action<string, string> say)
        {
            var p = PlanFor(mode);

            int cur, mn, mx, df;
            if (Nvml.PowerInfo(out cur, out mn, out mx, out df))
            {
                int w = p.PowerW > 0 ? p.PowerW : p.PowerPct >= 1000 ? mx : (int)Math.Round(df * p.PowerPct / 100.0);
                w = Math.Max(mn, Math.Min(mx, w));
                int rc = w == cur ? 0 : Nvml.SetPowerW(w);
                if (rc == 0)
                {
                    PowerChanged = w != df;
                    say("Мощность видеокарты: " + (w == df ? w + " Вт (заводская)" : "до " + w + " Вт (заводская " + df + " Вт)") + ".", "ok");
                }
                else say("Мощность видеокарты не поменялась: " + Nvml.Err(rc) + ".", "warn");
            }

            if (Nvml.Ready && Nvml.FanCount > 0)
            {
                string err = FanController.Set(p.Fan, p.FanPct, p.Curve);
                if (err != null) say("Вентиляторы: не получилось — " + err + ".", "warn");
                else say("Вентиляторы: " + FanText(p.Fan, p.FanPct) + (p.Fan == "auto" ? "." : ". Работает, пока программа открыта (можно свернуть)."), "ok");
            }

            bool restored;
            string perr = ApplyPowerMode(p.PowerMode, out restored);
            if (perr != null) say("Windows Power Mode: " + Lang.T("не получилось") + " — " + perr + ".", "warn");
            else if (p.PowerMode >= 0) say("Windows Power Mode: " + WinPowerMode.Names[p.PowerMode] + ".", "ok");
            else if (restored) say("Windows Power Mode: как было до программы.", "ok");

            // ноутбук ASUS / Lenovo: тот же режим в прошивке (как Fn+F5 / Fn+Q)
            if (mode != "manual" && !starting && Laptop.HasVendorMode)   // при запуске прошивка и так помнит режим (его могли сменить Fn+F5)
            {
                string lerr = Laptop.ApplyMode(mode, true);
                if (lerr != null) say("Режим ноутбука: не получилось — " + lerr + ".", "warn");
                else say("Режим ноутбука " + Laptop.VendorName + ": «" + Laptop.ModeName(mode) + "».", "ok");
            }

            string cerr = ApplyCpu(p.Cpu);
            string ferr = ApplyFreq(p.CpuMHz);
            if (cerr != null || ferr != null) say("Процессор: не получилось — " + (cerr ?? ferr) + ".", "warn");
            else say("Процессор: " + CpuText(p.Cpu, p.CpuMHz) + ".", "ok");

            Mode = mode;
            Save();
            if (SaveError != null) say(Lang.F("Настройки не записались ({0}). Если программа закроется аварийно, вентиляторы могут остаться на ручном режиме.", SaveError), "warn");
        }

        // Режим питания Windows (как в G-Helper). -1 — вернуть, как было до программы
        static string ApplyPowerMode(int mode, out bool restored)
        {
            restored = false;
            try
            {
                if (mode < 0)
                {
                    if (PlanScheme == null) return null;
                    // схему потом сменили (сам пользователь, «Ускорение» или профиль игры) — чужой выбор не перебиваем
                    string now = Power.ActiveGuid();
                    if (PlanSet != null && now != null && !now.Equals(PlanSet, StringComparison.OrdinalIgnoreCase)) { PlanScheme = PlanOverlay = PlanSet = null; return null; }
                    string err0 = WinPowerMode.Restore(PlanScheme, PlanOverlay);
                    if (err0 == null) { PlanScheme = null; PlanOverlay = null; PlanSet = null; restored = true; }
                    return err0;
                }
                if (PlanScheme == null) { PlanScheme = Power.ActiveGuid(); PlanOverlay = WinPowerMode.OverlayNow().ToString(); }   // запомнить один раз
                string err = WinPowerMode.Set(mode);
                if (err == null) PlanSet = Power.ActiveGuid();
                return err;
            }
            catch (Exception ex) { return ex.Message; }
        }

        // Ограничение частоты процессора (МГц; 0 — без ограничения, как было до программы)
        static string ApplyFreq(int mhz)
        {
            try
            {
                if (mhz <= 0)
                {
                    if (FreqScheme == null) return null;
                    if (Power.Exists(FreqScheme))
                    {
                        bool ok = CpuBoost.WriteSetting(FreqScheme, CpuBoost.FreqP, FreqAc, FreqDc);
                        CpuBoost.WriteSetting(FreqScheme, CpuBoost.FreqE, Freq1Ac, Freq1Dc);
                        if (!ok) return "Windows не принял настройку";
                    }
                    FreqScheme = null; FreqAc = FreqDc = Freq1Ac = Freq1Dc = -1;
                    return null;
                }
                string scheme, s1; int ac, dc, ac1, dc1;
                if (!CpuBoost.ReadSetting(CpuBoost.FreqP, out scheme, out ac, out dc)) return "не получилось прочитать схему питания";
                CpuBoost.ReadSetting(CpuBoost.FreqE, out s1, out ac1, out dc1);   // энергоэффективных ядер может не быть
                if (FreqScheme != null && !string.Equals(FreqScheme, scheme, StringComparison.OrdinalIgnoreCase))
                {
                    if (Power.Exists(FreqScheme)) { CpuBoost.WriteSetting(FreqScheme, CpuBoost.FreqP, FreqAc, FreqDc); CpuBoost.WriteSetting(FreqScheme, CpuBoost.FreqE, Freq1Ac, Freq1Dc); }
                    FreqScheme = null;
                }
                if (FreqScheme == null) { FreqScheme = scheme; FreqAc = ac; FreqDc = dc; Freq1Ac = Math.Max(0, ac1); Freq1Dc = Math.Max(0, dc1); }
                bool w = CpuBoost.WriteSetting(scheme, CpuBoost.FreqP, mhz, mhz);
                CpuBoost.WriteSetting(scheme, CpuBoost.FreqE, mhz, mhz);
                return w ? null : "Windows не принял настройку";
            }
            catch (Exception ex) { return ex.Message; }
        }

        static string ApplyCpu(string cpu)
        {
            try
            {
                if (CpuVal(cpu) < 0)
                {
                    if (CpuScheme == null) return null;
                    if (Power.Exists(CpuScheme) && !CpuBoost.Write(CpuScheme, CpuAc, CpuDc)) return "Windows не принял настройку";
                    CpuScheme = null; CpuAc = CpuDc = -1;
                    return null;
                }
                string scheme; int ac, dc;
                if (!CpuBoost.Read(out scheme, out ac, out dc)) return "не получилось прочитать схему питания";
                if (CpuScheme != null && !string.Equals(CpuScheme, scheme, StringComparison.OrdinalIgnoreCase))
                {
                    if (Power.Exists(CpuScheme)) CpuBoost.Write(CpuScheme, CpuAc, CpuDc);   // схему сменили — прежней вернём её значение
                    CpuScheme = null;
                }
                if (CpuScheme == null) { CpuScheme = scheme; CpuAc = ac; CpuDc = dc; }    // запомнить, как было, — один раз
                int v = CpuVal(cpu);
                return CpuBoost.Write(scheme, v, v) ? null : "Windows не принял настройку";
            }
            catch (Exception ex) { return ex.Message; }
        }

        // Разгон видеокарты (смещение частот, как в MSI Afterburner)
        public static string SetOc(int core, int mem)
        {
            string err = Overclock.SetOffsets(core, mem);
            if (err == null) { OcCore = core; OcMem = mem; OcAt = core != 0 || mem != 0 ? DateTime.UtcNow.ToString("o") : null; Save(); }
            return err;
        }

        static string Signed(int v) { return (v > 0 ? "+" : v < 0 ? "−" : "") + Math.Abs(v); }

        // Возвращаем, только если драйвер сбросил частоты к заводским (после перезагрузки). Если уже стоит что-то другое —
        // это поставил кто-то другой (например, NVIDIA App), и программа его не трогает.
        public static bool NeedsRestore(double coreNow, double memNow, int core, int mem)
        {
            if (core == 0 && mem == 0) return false;
            if (Math.Abs(coreNow) > 1 || Math.Abs(memNow) > 1) return false;
            return true;
        }

        // Драйвер NVIDIA сбрасывает разгон после перезагрузки — вернуть сохранённый (при запуске программы).
        // Не возвращаем, если после разгона был сбой: аварийное выключение, синий экран или перезапуск драйвера видеокарты.
        public static void RestoreOc(Action<string, string> say)
        {
            if (OcCore == 0 && OcMem == 0) return;
            if (!Util.IsAdmin() || GpuVendor.IsAmd) return;
            var r = Overclock.Read();
            if (!r.Ok) { say(Lang.T("Разгон видеокарты не вернулся: драйвер пока не отвечает. Перезапусти программу — она попробует снова."), "warn"); return; }
            if (!NeedsRestore(r.CoreMHz, r.MemMHz, OcCore, OcMem)) return;
            // Запущенный MSI Afterburner возврат не блокирует: он мешает только тогда, когда реально меняет частоты.
            // Это видно по чтению драйвера: SetOffsets сверяет значения после записи, а вкладка разгона предупреждает о расхождении.
            DateTime at;
            if (!DateTime.TryParse(OcAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out at))
                at = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.UtcNow;
            string crash = CrashSince(at);
            if (crash != null)
            {
                say(Lang.F("Разгон видеокарты не вернул: после него {0}. Так бывает, когда разгон слишком сильный. Попробуй «Разогнать автоматически» → «Осторожно».", Lang.T(crash)), "warn");
                OcCore = OcMem = 0; OcAt = null; Save();
                return;
            }
            string err = Overclock.SetOffsets(OcCore, OcMem);
            if (err == null)
            {
                OcAt = DateTime.UtcNow.ToString("o"); Save();
                say(Lang.F("Разгон видеокарты вернул: ядро {0} МГц, память {1} МГц. Драйвер сбрасывает его после перезагрузки.", Signed(OcCore), Signed(OcMem)), "ok");
            }
            else say(Lang.F("Разгон видеокарты не вернулся: {0}.", err), "warn");
        }

        // Был ли сбой после разгона: журнал «Система» — аварийное выключение (Kernel-Power 41), синий экран (1001),
        // перезапуск драйвера видеокарты (Display 4101, nvlddmkm 153)
        public static string CrashSince(DateTime sinceUtc)
        {
            try
            {
                string t = sinceUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
                string q = "*[System[TimeCreated[@SystemTime>='" + t + "'] and (" +
                           "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or " +
                           "(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001) or " +
                           "(Provider[@Name='Display'] and EventID=4101) or " +
                           "(Provider[@Name='nvlddmkm'] and EventID=153))]]";
                using (var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(
                    new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName, q)))
                using (var e = reader.ReadEvent())
                {
                    if (e == null) return null;
                    switch (e.Id)
                    {
                        case 41: return "компьютер выключился аварийно";
                        case 1001: return "был синий экран";
                        default: return "драйвер видеокарты перезапускался";
                    }
                }
            }
            catch { return null; }
        }

        // Вернуть заводское. anyOc — сбросить разгон, даже если его включала другая программа
        public static void ResetAll(bool anyOc, Action<string, string> say)
        {
            Load();
            var oc = Overclock.Read();
            bool hasOc = oc.Ok && (Math.Abs(oc.CoreMHz) >= 1 || Math.Abs(oc.MemMHz) >= 1);
            if (hasOc && (anyOc || OcCore != 0 || OcMem != 0))
            {
                string err = Overclock.SetOffsets(0, 0);
                if (err == null) say("Разгон видеокарты сброшен — заводские частоты.", "ok");
                else say("Разгон не сбросился: " + err + ". Перезагрузка компьютера тоже его сбросит.", "warn");
            }
            OcCore = OcMem = 0; OcAt = null;
            ApplyMode("balance", say);
        }

        // При запуске программы: если в прошлый раз она закрылась аварийно — вентиляторы снова в авто; режим — как был
        public static string Startup()
        {
            Load();
            // Без прав администратора вернуть автоматику нельзя: сообщаем, иначе вентиляторы так и останутся на ручном режиме
            if (!Util.IsAdmin()) return FanTaken ? "Вентиляторы видеокарты остались на ручном режиме после прошлого сбоя. Запусти программу от имени администратора — она вернёт автоматику." : null;
            if (FanTaken) { Nvml.FansAuto(); FanTaken = false; Save(); }
            var notes = new List<string>();
            try { RestoreOc(delegate(string t, string k) { notes.Add(t); }); } catch { }
            if (Mode == "balance") return notes.Count > 0 ? string.Join(" ", notes) : null;
            var warn = new List<string>();
            starting = true;
            try { ApplyMode(Mode, delegate(string t, string k) { if (k == "warn" || k == "bad") warn.Add(t); }); }
            finally { starting = false; }
            notes.Add("Режим «" + ModeName(Mode) + "» включён, как в прошлый раз." + (warn.Count > 0 ? " " + string.Join(" ", warn) : ""));
            return string.Join(" ", notes);
        }

        // При закрытии программы: вентиляторы — обратно автоматике производителя
        public static void Shutdown()
        {
            try { if (FanController.Kind != "auto" || FanTaken) { FanController.Set("auto", 0); Save(); } }
            catch { }
        }

        public static bool AfterburnerRunning { get { return Util.Running("MSIAfterburner"); } }
    }

}
