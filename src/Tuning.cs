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
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetFanControlPolicy_v2(IntPtr dev, uint fan, out uint policy);

        static readonly object sync = new object();
        static bool missing, ok;
        static DateTime askAgain;
        static IntPtr dev;
        static string name;

        public static bool Ready
        {
            get
            {
                lock (sync)
                {
                    // Драйвер не ответил (программа могла запуститься раньше него) — спросим ещё раз через полминуты
                    if (!ok && !missing && DateTime.UtcNow >= askAgain)
                    {
                        askAgain = DateTime.UtcNow.AddSeconds(30);
                        try
                        {
                            ok = nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out dev) == 0;
                            if (ok)
                            {
                                var sb = new StringBuilder(96);
                                if (nvmlDeviceGetName(dev, sb, 96) == 0) name = sb.ToString();
                            }
                        }
                        catch { ok = false; missing = true; }   // нет nvml.dll, то есть и драйвера NVIDIA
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

        // Вентиляторами сейчас управляет не автоматика карты, а программа? null — драйвер этого не сообщает
        public static bool? FansManual()
        {
            bool? manual = null;
            try
            {
                for (int i = 0, n = FanCount; i < n; i++)
                {
                    uint policy;   // 0 — по температуре (автоматика), 1 — вручную
                    if (nvmlDeviceGetFanControlPolicy_v2(dev, (uint)i, out policy) == 0) manual = manual == true || policy == 1;
                }
            }
            catch (EntryPointNotFoundException) { }   // старый драйвер
            return manual;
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
        static TuneDevice card = Tuning.Device;   // чьими вентиляторами управляем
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
                card = Tuning.Device;
                if (k == "auto")
                {
                    // вентиляторов у карты нет (или её сменили) — возвращать нечего
                    int rc0 = (kind != "auto" || Tuning.FanTaken) && card.FanCount > 0 ? card.FansAuto() : 0;
                    kind = "auto";
                    last = -1;
                    if (rc0 == 0) Tuning.FanTaken = false;   // не вышло вернуть автоматику (нет прав) — запомним, что вентиляторы ещё на ручном
                    return Nvml.Err(rc0);
                }
                kind = k;
                fixedPct = pct;
                custom = curve != null ? (int[])curve.Clone() : null;
                if (k == "custom" && custom == null) kind = "fixed";
                minPct = card.FanMin();
                last = -1;
                int rc = ApplyNow();
                if (rc != 0) { kind = "auto"; if (card.FansAuto() == 0) Tuning.FanTaken = false; return Nvml.Err(rc); }
                Tuning.FanTaken = true;
                timer = new System.Threading.Timer(delegate { lock (sync) { if (kind != "auto") ApplyNow(); } }, null, 2000, 2000);
                return null;
            }
        }

        static int same;

        static int ApplyNow()
        {
            int want = Target(kind, fixedPct, minPct, card.TempC(), custom);
            if (last >= 0 && want < last) want = Math.Max(want, last - 4);   // вниз — плавно, без «качелей»
            // то же значение — раз в 30 секунд всё равно повторяем: после сна компьютера драйвер сам возвращает автоматику
            if (want == last && ++same < 15) return 0;
            same = 0;
            int rc = card.SetFans(want);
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

        static double baseMHz = double.NaN;

        // Базовая частота, как в диспетчере задач (у процессоров с разными ядрами — быстрых ядер). NaN — Windows её не сообщила
        public static double BaseMHz
        {
            get
            {
                if (double.IsNaN(baseMHz))
                {
                    try { baseMHz = Util.L(Util.P(Util.Wmi("SELECT MaxClockSpeed FROM Win32_Processor").FirstOrDefault(), "MaxClockSpeed")); }
                    catch { baseMHz = 0; }
                }
                return baseMHz > 0 ? baseMHz : double.NaN;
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

        public static TuneDevice Device = new TuneDevice();   // самопроверка подставляет выдуманный компьютер

        public static string Mode = "balance";
        public static int ManPowerW, ManFanPct = 60, ManCpuMHz, ManPowerMode = -1;
        public static int[] NewCurve() { return new[] { 30, 35, 45, 55, 65, 80, 95, 100 }; }
        public static int[] ManCurve = NewCurve();                              // своя кривая вентилятора, % на 30…100 °C
        public static string PlanScheme, PlanOverlay;                           // схема и режим питания Windows до программы
        static string PlanSet;                                                  // какую схему включила сама программа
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

        // Настраивал ли человек «Вручную». Возвращать тут нечего, но настройки храним: выключит режим — не придётся вводить их заново
        static bool HasManual { get { return ManPowerW != 0 || ManFan != "auto" || ManCpu != "keep" || ManCpuMHz != 0 || ManPowerMode != -1 || !ManCurve.SequenceEqual(NewCurve()); } }

        // Есть ли что возвращать (по файлу в текущей папке настроек — самопроверка подменяет папку)
        public static bool FileHasChanges() { return OwnFileHasChanges() || Laptop.FileHasChanges(); }

        static bool OwnFileHasChanges()
        {
            string text;
            try { text = Util.ReadAllTextSafe(FilePath); }
            catch { return true; }   // файл есть, но не читается: пусть лучше предложит вернуть
            // прежние версии отметки не писали, зато и файл хранили, только пока было что возвращать
            return text != null && !Regex.IsMatch(text, "\"Changed\"\\s*:\\s*false");
        }

        // Программу удаляют: свои настройки «Вручную» больше не нужны. Не вернулось что-то — файл остаётся
        public static void Uninstall()
        {
            try { if (!OwnFileHasChanges()) File.Delete(FilePath); }
            catch { }
        }

        // Режим поверх «Сбалансированной», который был до «Вручную»; null — программа его здесь не меняла
        public static string OverlayBefore { get { return string.Equals(PlanScheme, Power.Balanced, StringComparison.OrdinalIgnoreCase) ? PlanOverlay : null; } }

        public static void Load()
        {
            Mode = "balance"; ManPowerW = 0; ManFanPct = 60; ManFan = "auto"; ManCpu = "keep"; ManCpuMHz = 0;
            OcCore = OcMem = 0; OcAt = null; FanTaken = PowerChanged = false; CpuScheme = null; CpuAc = CpuDc = -1;
            FreqScheme = null; FreqAc = FreqDc = Freq1Ac = Freq1Dc = -1;
            ManPowerMode = -1; ManCurve = NewCurve(); PlanScheme = PlanOverlay = PlanSet = null;
            try
            {
                string text = Util.ReadAllTextSafe(FilePath);
                if (text == null) return;
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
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
                if (!HasChanges && !HasManual) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
                Directory.CreateDirectory(Backup.DirPath);
                var d = new Dictionary<string, object> {
                    { "Changed", HasChanges }, { "Mode", Mode }, { "ManPowerW", ManPowerW }, { "ManFanPct", ManFanPct }, { "ManFan", ManFan }, { "ManCpu", ManCpu },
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

        // Сколько ватт режим даёт видеокарте; df — заводская мощность
        static int PowerFor(Plan p, int mn, int mx, int df)
        {
            int w = p.PowerW > 0 ? p.PowerW : p.PowerPct >= 1000 ? mx : (int)Math.Round(df * p.PowerPct / 100.0);
            return Math.Max(mn, Math.Min(mx, w));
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
            bool pw = Device.PowerInfo(out cur, out mn, out mx, out df);
            var p = PlanFor(mode);
            int w = pw ? PowerFor(p, mn, mx, df) : 0;
            string power = !pw ? "" : w == df ? w + " Вт (заводская)" : "до " + w + " Вт (из " + df + ")";
            if (pw && mode == "turbo" && mx <= df) power = mx + " Вт — это максимум для неё";
            string gpu = pw ? "Видеокарта: " + power + ", " + FanShort(p.Fan, p.FanPct) + ". " : "";
            switch (mode)
            {
                case "quiet": return gpu + "Процессор: " + CpuShort(p.Cpu, p.CpuMHz) + ". Для работы и кино — в тяжёлых играх FPS ниже.";
                case "turbo": return gpu + "Процессор: " + CpuShort(p.Cpu, p.CpuMHz) + ". Для тяжёлых игр и VR.";
                case "manual": return gpu + "Процессор: " + CpuShort(p.Cpu, p.CpuMHz) + "." + (p.PowerMode >= 0 ? " Windows Power Mode: " + WinPowerMode.Names[p.PowerMode] + "." : "");
                default: return "Как задумал производитель: " + (pw ? power + ", вентиляторы — автоматика, " : "") + "CPU Boost: Default.";
            }
        }

        // Включить режим. say(текст, вид) — куда писать, что сделано
        public static void ApplyMode(string mode, Action<string, string> say)
        {
            var p = PlanFor(mode);
            // Видеокартой ноутбука управляет его прошивка. Трогаем её, только если надо вернуть то, что поменяла прежняя версия программы
            bool card = !Laptop.IsLaptop || PowerChanged || FanTaken;
            if (Laptop.IsLaptop) { p.PowerW = 0; p.PowerPct = 100; p.Fan = "auto"; }

            int cur, mn, mx, df;
            if (card && Device.PowerInfo(out cur, out mn, out mx, out df))
            {
                int w = PowerFor(p, mn, mx, df);
                int rc = w == cur ? 0 : Device.SetPowerW(w);
                if (rc == 0)
                {
                    PowerChanged = w != df;
                    say("Мощность видеокарты: " + (w == df ? w + " Вт (заводская)" : "до " + w + " Вт (заводская " + df + " Вт)") + ".", "ok");
                }
                else if (!Laptop.IsLaptop) say("Мощность видеокарты не поменялась: " + Nvml.Err(rc) + ".", "warn");   // на ноутбуке её почти всегда держит прошивка
            }

            if (card && Device.FanCount > 0)
            {
                string err = FanController.Set(p.Fan, p.FanPct, p.Curve);
                if (err != null) say("Вентиляторы: не получилось — " + err + ".", "warn");
                else say("Вентиляторы: " + FanText(p.Fan, p.FanPct) + (p.Fan == "auto" ? "." : ". Работает, пока программа открыта (можно свернуть)."), "ok");
            }

            bool restored;
            string perr = ApplyPowerMode(p.PowerMode, out restored);
            if (perr != null) say("Windows Power Mode: " + Lang.T("не получилось") + " — " + Lang.T(perr) + ".", "warn");
            else if (p.PowerMode >= 0) say("Windows Power Mode: " + WinPowerMode.Names[p.PowerMode] + ".", "ok");
            else if (restored) say("Windows Power Mode: как было до программы.", "ok");

            string cerr = ApplyCpu(p.Cpu);
            string ferr = ApplyFreq(p.CpuMHz);
            if (cerr != null || ferr != null) say("Процессор: не получилось — " + (cerr ?? ferr) + ".", "warn");
            else say("Процессор: " + CpuText(p.Cpu, p.CpuMHz) + ".", "ok");

            Mode = mode;
            Save();
            if (SaveError != null) say(Lang.F("Настройки не записались ({0}). Если программа закроется аварийно, вентиляторы могут остаться на ручном режиме.", SaveError), "warn");
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        // Режим питания Windows (как в G-Helper). -1 — вернуть, как было до программы
        static string ApplyPowerMode(int mode, out bool restored)
        {
            restored = false;
            try
            {
                if (mode < 0 && PlanScheme == null) return null;
                string now = Device.ActivePlan();
                // Пока идёт игра, может быть включена схема её профиля. Выбор человека — та, к которой профиль вернётся после игры
                string mine = Device.UserPlan(now);
                bool chosenLater = PlanScheme != null && PlanSet != null && mine != null && !Same(mine, PlanSet);
                if (mode < 0)
                {
                    if (chosenLater) { PlanScheme = PlanOverlay = PlanSet = null; return null; }   // схему потом выбрал сам человек или «Ускорение»: не перебиваем
                    string err0 = Device.RestorePowerMode(PlanScheme, PlanOverlay);
                    if (err0 == null) { PlanScheme = PlanOverlay = PlanSet = null; restored = true; Device.PlanTaken(); }
                    return err0;
                }
                // Прежней считаем схему до «Вручную», а если человек с тех пор выбрал другую — её
                string scheme = PlanScheme, overlay = PlanOverlay, overlayNow = Device.Overlay();
                if (scheme == null || chosenLater) { scheme = mine; overlay = overlayNow; }
                string err = Device.SetPowerMode(mode);
                if (err != null)
                {
                    if (now != null && !Same(Device.ActivePlan(), now)) Device.RestorePowerMode(now, overlayNow);   // схема уже сменилась, а режим не включился
                    return err;
                }
                PlanScheme = scheme; PlanOverlay = overlay; PlanSet = Device.ActivePlan();
                Device.PlanTaken();
                return null;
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
                    if (Device.PlanExists(FreqScheme))
                    {
                        bool ok = Device.WriteCpu(FreqScheme, CpuBoost.FreqP, FreqAc, FreqDc);
                        Device.WriteCpu(FreqScheme, CpuBoost.FreqE, Freq1Ac, Freq1Dc);
                        if (!ok) return "Windows не принял настройку";
                    }
                    FreqScheme = null; FreqAc = FreqDc = Freq1Ac = Freq1Dc = -1;
                    return null;
                }
                string scheme, s1; int ac, dc, ac1, dc1;
                if (!Device.ReadCpu(CpuBoost.FreqP, out scheme, out ac, out dc)) return "не получилось прочитать схему питания";
                Device.ReadCpu(CpuBoost.FreqE, out s1, out ac1, out dc1);   // энергоэффективных ядер может не быть
                if (FreqScheme != null && !string.Equals(FreqScheme, scheme, StringComparison.OrdinalIgnoreCase))
                {
                    if (Device.PlanExists(FreqScheme)) { Device.WriteCpu(FreqScheme, CpuBoost.FreqP, FreqAc, FreqDc); Device.WriteCpu(FreqScheme, CpuBoost.FreqE, Freq1Ac, Freq1Dc); }
                    FreqScheme = null;
                }
                if (FreqScheme == null) { FreqScheme = scheme; FreqAc = ac; FreqDc = dc; Freq1Ac = Math.Max(0, ac1); Freq1Dc = Math.Max(0, dc1); }
                bool w = Device.WriteCpu(scheme, CpuBoost.FreqP, mhz, mhz);
                Device.WriteCpu(scheme, CpuBoost.FreqE, mhz, mhz);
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
                    if (Device.PlanExists(CpuScheme) && !Device.WriteCpu(CpuScheme, CpuBoost.Boost, CpuAc, CpuDc)) return "Windows не принял настройку";
                    CpuScheme = null; CpuAc = CpuDc = -1;
                    return null;
                }
                string scheme; int ac, dc;
                if (!Device.ReadCpu(CpuBoost.Boost, out scheme, out ac, out dc)) return "не получилось прочитать схему питания";
                if (CpuScheme != null && !string.Equals(CpuScheme, scheme, StringComparison.OrdinalIgnoreCase))
                {
                    if (Device.PlanExists(CpuScheme)) Device.WriteCpu(CpuScheme, CpuBoost.Boost, CpuAc, CpuDc);   // схему сменили — прежней вернём её значение
                    CpuScheme = null;
                }
                if (CpuScheme == null) { CpuScheme = scheme; CpuAc = ac; CpuDc = dc; }    // запомнить, как было, — один раз
                int v = CpuVal(cpu);
                return Device.WriteCpu(scheme, CpuBoost.Boost, v, v) ? null : "Windows не принял настройку";
            }
            catch (Exception ex) { return ex.Message; }
        }

        // Разгон видеокарты (смещение частот, как в MSI Afterburner). Запоминаем то, что драйвер поставил на самом деле
        public static string SetOc(int core, int mem)
        {
            double c = core, m = mem;
            string err = Overclock.SetOffsets(ref c, ref m);
            if (err != null) return err;
            OcCore = (int)Math.Round(c); OcMem = (int)Math.Round(m);
            OcAt = OcCore != 0 || OcMem != 0 ? DateTime.UtcNow.ToString("o") : null;
            ocSeen = OcAt != null;
            Save();
            return null;
        }

        // Просили больше, чем поставил драйвер, — сказать, что это его предел. null — стоит то, что просили
        public static string OcLimit(int core, int mem)
        {
            if (Math.Abs(core - OcCore) <= 15 && Math.Abs(mem - OcMem) <= 50) return null;
            return Lang.F("Больше драйвер этой видеокарте не даёт. Задано было: ядро {0} МГц, память {1} МГц.", Signed(core), Signed(mem));
        }

        public static string Signed(int v) { return (v > 0 ? "+" : v < 0 ? "−" : "") + Math.Abs(v); }

        // Возвращаем, только если драйвер сбросил частоты к заводским (после перезагрузки). Если уже стоит что-то другое —
        // это поставил кто-то другой (например, NVIDIA App), и программа его не трогает.
        public static bool NeedsRestore(double coreNow, double memNow, int core, int mem)
        {
            if (core == 0 && mem == 0) return false;
            if (Math.Abs(coreNow) > 1 || Math.Abs(memNow) > 1) return false;
            return true;
        }

        static bool ocSeen;   // в этом запуске программы наш разгон уже действовал

        static bool InForce(GpuOcInfo now) { return Math.Abs(now.CoreMHz - OcCore) <= 1 && Math.Abs(now.MemMHz - OcMem) <= 1; }

        // Наш разгон перебила другая программа (например, MSI Afterburner)? Заводские частоты сами по себе этого не значат: драйвер ставит их
        // при каждой перезагрузке, а без прав администратора вернуть разгон нельзя. Другую программу подозреваем, только если в этом запуске
        // наш разгон уже действовал или вместо него стоит чужой
        public static bool Overridden(GpuOcInfo now)
        {
            if (now == null || !now.Ok || (OcCore == 0 && OcMem == 0) || InForce(now)) return false;
            return ocSeen || !NeedsRestore(now.CoreMHz, now.MemMHz, OcCore, OcMem);
        }

        // Драйвер NVIDIA сбрасывает разгон после перезагрузки — вернуть сохранённый (при запуске программы).
        // Не возвращаем, если после разгона был сбой: аварийное выключение, синий экран или перезапуск драйвера видеокарты.
        public static void RestoreOc(Action<string, string> say)
        {
            if (OcCore == 0 && OcMem == 0) return;
            var r = Device.ReadOc();
            if (r.NoCard) return;   // видеокарту сменили на другую: разгонять нечего
            if (!r.Ok) { say(Lang.T("Разгон видеокарты не вернулся: драйвер пока не отвечает. Перезапусти программу — она попробует снова."), "warn"); return; }
            if (!NeedsRestore(r.CoreMHz, r.MemMHz, OcCore, OcMem)) { ocSeen = InForce(r); return; }
            if (!Device.Admin) { say(Lang.F("Разгон видеокарты (ядро {0} МГц, память {1} МГц) сейчас не действует: драйвер сбросил его при перезагрузке, а вернуть без прав администратора нельзя.", Signed(OcCore), Signed(OcMem)), "warn"); return; }
            // Запущенный MSI Afterburner возврат не блокирует: он мешает только тогда, когда реально меняет частоты.
            // Это видно по чтению драйвера: SetOffsets сверяет значения после записи, а вкладка разгона предупреждает о расхождении.
            DateTime at;
            if (!DateTime.TryParse(OcAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out at))
                at = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.UtcNow;
            string crash = Device.CrashSince(at);
            if (crash != null)
            {
                say(Lang.F("Разгон видеокарты не вернул: после него {0}. Так бывает, когда разгон слишком сильный. Попробуй «Разогнать автоматически» → «Осторожно».", Lang.T(crash)), "warn");
                OcCore = OcMem = 0; OcAt = null; Save();
                return;
            }
            string err = SetOc(OcCore, OcMem);
            if (err == null) say(Lang.F("Разгон видеокарты вернул: ядро {0} МГц, память {1} МГц. Драйвер сбрасывает его после перезагрузки.", Signed(OcCore), Signed(OcMem)), "ok");
            else say(Lang.F("Разгон видеокарты не вернулся: {0}.", Lang.T(err)), "warn");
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

        // Вернуть заводское. anyOc — сбросить разгон, даже если его включала другая программа.
        // Режим ноутбука возвращает не этот метод, а Laptop.RestoreFirmware
        public static void ResetAll(bool anyOc, Action<string, string> say)
        {
            Load();
            var oc = Device.ReadOc();
            bool ours = OcCore != 0 || OcMem != 0, on = oc.Ok && (Math.Abs(oc.CoreMHz) >= 1 || Math.Abs(oc.MemMHz) >= 1);
            if (on ? anyOc || ours : ours && !oc.Ok && !oc.NoCard)
            {
                double core = 0, mem = 0;
                string err = Overclock.SetOffsets(ref core, ref mem);
                if (err == null) say("Разгон видеокарты сброшен — заводские частоты.", "ok");
                else say("Разгон не сбросился: " + err + ". Перезагрузка компьютера тоже его сбросит.", "warn");
            }
            OcCore = OcMem = 0; OcAt = null;   // и при ошибке тоже: иначе при следующем запуске программа включила бы его снова
            ApplyMode("balance", say);
        }

        // При запуске программы: если в прошлый раз она закрылась аварийно — вентиляторы снова в авто; режим — как был
        public static string Startup()
        {
            Load();
            ocSeen = false;
            var notes = new List<string>();
            if (!Device.Admin) StartupLimited(notes);
            else
            {
                if (FanTaken)
                {
                    string err = FanController.Set("auto", 0);
                    if (err != null) notes.Add("Вентиляторы: не получилось — " + err + ".");
                    Save();
                }
                try { RestoreOc(delegate(string t, string k) { notes.Add(t); }); } catch { }
                // Раньше «Тихий» и «Турбо» на ноутбуке включались и здесь. Теперь это режимы самого ноутбука
                if (Laptop.IsLaptop && Mode != "manual" && Mode != "balance")
                {
                    string old = Mode;
                    ApplyMode("balance", delegate { });
                    Laptop.Load();
                    if (Laptop.Mode == null) Laptop.ApplyMode(old, true);
                }
                if (Mode != "balance")
                {
                    var warn = new List<string>();
                    ApplyMode(Mode, delegate(string t, string k) { if (k == "warn" || k == "bad") warn.Add(t); });
                    notes.Add("Режим «" + ModeName(Mode) + "» включён, как в прошлый раз." + (warn.Count > 0 ? " " + string.Join(" ", warn) : ""));
                }
            }
            return notes.Count > 0 ? string.Join(" ", notes) : null;
        }

        // Без прав администратора драйвер не даёт менять разгон, мощность и вентиляторы: говорим, что из выбранного сейчас не действует
        static void StartupLimited(List<string> notes)
        {
            // после перезагрузки автоматику вернул сам драйвер — тогда и пугать нечем
            if (FanTaken && Device.FansManual() == false) { FanTaken = false; Save(); }
            if (FanTaken) notes.Add("Вентиляторы видеокарты остались на ручном режиме после прошлого сбоя. Запусти программу от имени администратора — она вернёт автоматику.");
            int said = notes.Count;
            try { RestoreOc(delegate(string t, string k) { notes.Add(t); }); } catch { }
            var p = PlanFor(Mode);
            int cur, mn, mx, df;
            bool power = Device.PowerInfo(out cur, out mn, out mx, out df) && PowerFor(p, mn, mx, df) != cur;
            if (!Laptop.IsLaptop && Mode != "balance" && (power || (p.Fan != "auto" && Device.FanCount > 0)))
                notes.Add(Lang.F("Режим «{0}» сейчас действует не полностью: мощность и вентиляторы видеокарты без прав администратора не поменять.", Lang.T(ModeName(Mode))));
            if (notes.Count > said) notes.Add("Закрой программу, открой снова и нажми «Да» в окне Windows.");
        }

        // При закрытии программы: вентиляторы — обратно автоматике производителя
        public static void Shutdown()
        {
            try { if (FanController.Kind != "auto" || FanTaken) { FanController.Set("auto", 0); Save(); } }
            catch { }
        }

        public static bool AfterburnerRunning { get { return Util.Running("MSIAfterburner"); } }
    }

    // Что «Разгон и охлаждение» читает и меняет в драйвере и в Windows. Этот класс — настоящий компьютер.
    // Самопроверка подставляет выдуманный (TuneTests.cs) и прогоняет на нём тот же код
    class TuneDevice
    {
        public virtual bool Admin { get { return Util.IsAdmin(); } }

        // видеокарта: смещение частот, мощность, вентиляторы. Коды ошибок — как у драйвера, их текст — в Nvml.Err
        public virtual GpuOcInfo ReadOc() { return Overclock.Read(); }
        public virtual string WriteOc(bool memory, double mhz) { return Overclock.Write(memory, mhz); }
        public virtual bool PowerInfo(out int cur, out int min, out int max, out int factory) { return Nvml.PowerInfo(out cur, out min, out max, out factory); }
        public virtual int SetPowerW(int w) { return Nvml.SetPowerW(w); }
        public virtual double TempC() { return Nvml.TempC(); }
        public virtual int FanCount { get { return Nvml.FanCount; } }
        public virtual int FanMin() { return Nvml.FanMin(); }
        public virtual int SetFans(int pct) { return Nvml.SetFans(pct); }
        public virtual int FansAuto() { return Nvml.FansAuto(); }
        public virtual bool? FansManual() { return Nvml.FansManual(); }

        // схема питания Windows и режим поверх неё
        public virtual string ActivePlan() { return Power.ActiveGuid(); }
        public virtual bool PlanExists(string guid) { return Power.Exists(guid); }
        public virtual string Overlay() { return WinPowerMode.OverlayNow().ToString(); }
        public virtual string SetPowerMode(int mode) { return WinPowerMode.Set(mode); }
        public virtual string RestorePowerMode(string scheme, string overlay) { return WinPowerMode.Restore(scheme, overlay); }

        // пока идёт игра с профилем: схема, которую выбрал сам человек, и отметка, что сейчас он выбрал её заново
        public virtual string UserPlan(string now) { return Profiles.UserPlan(now); }
        public virtual void PlanTaken() { Profiles.PlanTaken(); }

        // турбобуст и предел частоты процессора — настройки схемы питания
        public virtual bool ReadCpu(string setting, out string scheme, out int ac, out int dc) { return CpuBoost.ReadSetting(setting, out scheme, out ac, out dc); }
        public virtual bool WriteCpu(string scheme, string setting, int ac, int dc) { return CpuBoost.WriteSetting(scheme, setting, ac, dc); }

        public virtual string CrashSince(DateTime sinceUtc) { return Tuning.CrashSince(sinceUtc); }
    }

}
