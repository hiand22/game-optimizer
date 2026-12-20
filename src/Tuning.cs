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
            if (double.IsNaN(t)) return 70;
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

        public static void Save()
        {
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
            catch { }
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
            if (AfterburnerRunning)
            {
                say("Разгон видеокарты не вернул: работает MSI Afterburner, он ставит свои частоты. Закрой его — и программа вернёт разгон при следующем запуске.", "warn");
                return;
            }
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

    // Ползунок в стиле Windows 11
    class FluentSlider : Control
    {
        int min, max = 100, val, step = 1;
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

        public void Setup(int minimum, int maximum, int stepValue, int value)
        {
            min = minimum; max = Math.Max(minimum, maximum); step = Math.Max(1, stepValue);
            val = Snap(value);
            Invalidate();
        }

        int Snap(int v)
        {
            v = Math.Max(min, Math.Min(max, v));
            if (step > 1) v = Math.Min(max, min + (int)Math.Round((v - min) / (double)step) * step);
            return v;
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
            Color acc = Enabled ? Theme.Accent : Theme.TextDim;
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

        public static string Restore(string scheme, string overlay)
        {
            string o;
            if (Power.Exists(scheme) && Util.Run("powercfg.exe", "/setactive " + scheme, out o) != 0) return "Windows не принял настройку";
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
            Color acc = Editable && Enabled ? Theme.Accent : Theme.TextDim;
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
            int LW = Ui.Px(370);   // ширина содержимого левой колонки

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
            left.Layout += delegate { foreach (var pg in new[] { cpuPage, gpuPage }) pg.SetBounds(Ui.Px(8), Ui.Px(64), left.Width - Ui.Px(8), Math.Max(Ui.Px(100), left.Height - Ui.Px(64))); };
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
            Note(cpuPage, "PL1/PL2 на настольных Intel — только в BIOS. Ограничь частоту — будет меньше ватт, тише и холоднее." +
                          (double.IsNaN(watts) ? "" : " Сейчас процессор берёт " + Math.Round(watts) + " Вт."), LW);
            sCpuMHz = SliderRow(cpuPage, "Max CPU Frequency", 1500, NoCap, 100, Tuning.ManCpuMHz > 0 ? Tuning.ManCpuMHz : NoCap,
                v => v >= NoCap ? "без ограничения" : v + " МГц", LW);
            Note(cpuPage, CpuInfo.Name + ". " + CpuInfo.OcNote(CpuInfo.Name), LW);

            // GPU: видеокарта в 3D — тащи мышкой, чтобы повернуть
            if (ThreeD.On) gpuPage.Controls.Add(new Model3DView { Mesh = Model3DFactory.Gpu(), Size = new Size(LW, Ui.Px(150)), Margin = new Padding(0, 0, 0, Ui.Px(2)) });
            Head(gpuPage, gpuName ?? "Видеокарта", LW);
            Note(gpuPage, preset.Family + " обычно держит " + preset.Typical + " (по отзывам владельцев). Напряжение не трогается, разгон сбрасывается перезагрузкой.", LW);
            sCore = SliderRow(gpuPage, "Core Clock Offset", hasOc ? (int)Math.Max(oc.CoreMinMHz, -300) : 0, hasOc ? (int)Math.Min(oc.CoreMaxMHz, 600) : 0, 5,
                hasOc ? (int)Math.Round(oc.CoreMHz) : 0, v => (v > 0 ? "+" : "") + v + " МГц", LW);
            Note(gpuPage, "Прибавка к частоте ядра: больше FPS. Слишком много — вылеты.", LW);
            sMem = SliderRow(gpuPage, "Memory Clock Offset", hasOc ? (int)Math.Max(oc.MemMinMHz, -500) : 0, hasOc ? (int)oc.MemMaxMHz : 0, 50,
                hasOc ? (int)Math.Round(oc.MemMHz) : 0, v => (v > 0 ? "+" : "") + v + " МГц", LW);
            Note(gpuPage, "Прибавка к частоте видеопамяти.", LW);
            sCore.Enabled = sMem.Enabled = hasOc;
            sPower = SliderRow(gpuPage, "Power Limit", hasPw ? mn : 0, hasPw ? mx : 0, 5, hasPw ? (Tuning.ManPowerW > 0 ? Tuning.ManPowerW : cur) : 0,
                v => v + " Вт" + (hasPw && df > 0 ? " (" + Math.Round(v * 100.0 / df) + " %)" : ""), LW);
            sPower.Enabled = hasPw;
            Note(gpuPage, hasPw ? (mx <= df ? "Сколько ватт берёт видеокарта. Выше " + df + " Вт нельзя, ниже — тише и холоднее."
                                            : "Сколько ватт берёт видеокарта. Заводская — " + df + " Вт.")
                                : "Недоступно для этой видеокарты.", LW);

            // ---- кривая: пресеты и своя
            string fan0 = Tuning.ManFan == "fixed" ? "custom" : Tuning.ManFan;
            int pi = Math.Max(0, Array.IndexOf(PresetKeys, fan0));
            Action<int> loadPreset = delegate(int i)
            {
                if (i == 1) chart.SetValues(FanController.Sample(FanController.QuietCurve));
                else if (i == 2) chart.SetValues(FanController.Sample(FanController.TurboCurve));
                chart.Editable = i != 0;
                chart.Invalidate();
            };
            if (Tuning.ManFan == "fixed") chart.SetValues(Enumerable.Repeat(Math.Max(chart.MinPct, Tuning.ManFanPct), FanController.CurveTemps.Length).ToArray());
            cPreset.SelectedIndex = pi;
            loadPreset(pi);
            bool loading = false;
            cPreset.SelectedIndexChanged += delegate { if (!loading) loadPreset(cPreset.SelectedIndex); };
            chart.Changed += delegate { if (cPreset.SelectedIndex != 3) { loading = true; cPreset.SelectedIndex = 3; loading = false; } };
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
                cMode.SelectedIndex = 0; cCpu.SelectedIndex = 0; cPreset.SelectedIndex = 0;
            };
            ok.Click += delegate
            {
                Core = sCore.Value; Mem = sMem.Value; PowerW = sPower.Value;
                Cpu = cCpu.SelectedIndex <= 0 ? "keep" : (cCpu.SelectedIndex - 1).ToString();
                CpuMHz = sCpuMHz.Value >= NoCap ? 0 : sCpuMHz.Value;
                PowerMode = cMode.SelectedIndex - 1;
                Fan = PresetKeys[Math.Max(0, cPreset.SelectedIndex)];
                Curve = (int[])chart.Values.Clone();
                FanPct = Curve.Max();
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

        static FluentSlider SliderRow(Control parent, string title, int min, int max, int step, int value, Func<int, string> fmt, int w)
        {
            var head = new Panel { Size = new Size(w, Ui.Px(24)), BackColor = Theme.Bg, Margin = new Padding(0, Ui.Px(8), 0, 0) };
            var l1 = new Label { Text = Lang.T(title), Font = Theme.Body, ForeColor = Theme.TextSecondary, AutoSize = true, Location = new Point(0, Ui.Px(2)) };
            var l2 = new Label { Font = Theme.Semibold, ForeColor = Theme.Text, AutoSize = false, TextAlign = ContentAlignment.MiddleRight, Bounds = new Rectangle(w - Ui.Px(200), 0, Ui.Px(200), Ui.Px(24)) };
            head.Controls.Add(l1); head.Controls.Add(l2);
            var s = new FluentSlider { Width = w, Margin = new Padding(0) };
            s.Setup(min, max, step, value);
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
