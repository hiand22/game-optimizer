using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace VrOptimizer
{
    // Ноутбук: батарея, режим охлаждения производителя (ASUS — как в G-Helper, Lenovo — как в Legion Toolkit,
    // остальные — режим питания Windows), лимит заряда, частота экрана и «Авто» от сети / от батареи.
    static class Laptop
    {
        public static string Pretend;   // для снимков экрана и самопроверки: "asus", "lenovo", "gigabyte"… — без настоящего железа

        public static readonly string[] ModeKeys = { "quiet", "balance", "turbo" };
        public static readonly string[] ModeNames = { "Тихий", "Баланс", "Турбо" };
        // «Вручную» — только на ASUS (как «Fans + Power» в G-Helper): свои обороты вентиляторов и лимит мощности
        public static string[] ModeKeysFor { get { return ModeVia == "asus" ? new[] { "quiet", "balance", "turbo", "manual" } : ModeKeys; } }
        public static string[] ModeNamesFor { get { return ModeVia == "asus" ? new[] { "Тихий", "Баланс", "Турбо", "Вручную" } : ModeNames; } }
        public static readonly int[] Limits = { 60, 80, 100 };

        // Настройки (laptop.json)
        public static string Mode;          // последний режим, выбранный в программе; null — не меняли
        public static int ChargeLimit;      // 0 — программа лимит не ставила
        public static bool Auto;            // от батареи — тихо и 60 Гц, от сети — как выбрано

        static bool detected, isLaptop;
        static string maker = "", model = "", vendor = "other";
        static readonly int[] PortableChassis = { 8, 9, 10, 11, 14, 30, 31, 32 };

        public static bool IsLaptop { get { Detect(); return isLaptop; } }
        public static string Vendor { get { Detect(); return vendor; } }
        public static string Maker { get { Detect(); return maker; } }
        public static string Model { get { Detect(); return model; } }

        static string FilePath { get { return Path.Combine(Backup.DirPath, "laptop.json"); } }

        static readonly object detectGate = new object();

        // Один раз; под замком — вызывается и из окна, и из фоновых проверок
        public static void Detect()
        {
            if (detected) return;
            lock (detectGate)
            {
                if (detected) return;
                DetectNow();
                detected = true;
            }
        }

        static void DetectNow()
        {
            if (Pretend != null)
            {
                isLaptop = true; vendor = Pretend;
                maker = Pretend == "asus" ? "ASUSTeK COMPUTER INC." : Pretend == "lenovo" ? "LENOVO" : Pretend == "gigabyte" ? "GIGABYTE" : Pretend == "msi" ? "Micro-Star International Co., Ltd." : Pretend == "dell" ? "Dell Inc." : Pretend.ToUpperInvariant();
                model = Pretend == "asus" ? "ROG Strix G16 G614JV" : Pretend == "lenovo" ? "Legion 5 15ACH6H" : Pretend == "gigabyte" ? "AORUS 15 BKF" : Pretend == "msi" ? "Katana 15 B13VFK" : Pretend == "dell" ? "G15 5530" : "Laptop";
                return;
            }
            bool mobile = false;
            try
            {
                foreach (var o in Util.Wmi("SELECT Manufacturer, Model, PCSystemType FROM Win32_ComputerSystem"))
                {
                    maker = (Util.P(o, "Manufacturer") ?? "").ToString().Trim();
                    model = (Util.P(o, "Model") ?? "").ToString().Trim();
                    if (Util.L(Util.P(o, "PCSystemType")) == 2) mobile = true;
                }
                foreach (var o in Util.Wmi("SELECT ChassisTypes FROM Win32_SystemEnclosure"))
                {
                    var ct = Util.P(o, "ChassisTypes") as ushort[];
                    if (ct != null && ct.Any(c => PortableChassis.Contains(c))) mobile = true;
                }
                // у Lenovo в Model — код (82JW), понятное название — в Version
                if (maker.IndexOf("lenovo", StringComparison.OrdinalIgnoreCase) >= 0)
                    foreach (var o in Util.Wmi("SELECT Version FROM Win32_ComputerSystemProduct"))
                    {
                        string v = (Util.P(o, "Version") ?? "").ToString().Trim();
                        if (v.Length > 2) model = v;
                    }
            }
            catch { }
            vendor = VendorOf(maker, model);
            isLaptop = mobile;
        }

        public static string VendorOf(string mk, string md)
        {
            string s = ((mk ?? "") + " " + (md ?? "")).ToLowerInvariant();
            if (s.Contains("asus")) return "asus";
            if (s.Contains("lenovo")) return "lenovo";
            if (s.Contains("gigabyte") || s.Contains("aorus")) return "gigabyte";
            if (s.Contains("micro-star") || Regex.IsMatch(s, @"\bmsi\b")) return "msi";
            if (s.Contains("hewlett") || Regex.IsMatch(s, @"^hp\b") || s.Contains("omen")) return "hp";
            if (s.Contains("acer")) return "acer";
            if (s.Contains("dell") || s.Contains("alienware")) return "dell";
            if (s.Contains("razer")) return "razer";
            return "other";
        }

        public static string VendorName
        {
            get
            {
                switch (Vendor)
                {
                    case "asus": return "ASUS"; case "lenovo": return "Lenovo"; case "gigabyte": return "Gigabyte"; case "msi": return "MSI";
                    case "hp": return "HP"; case "acer": return "Acer"; case "dell": return "Dell"; case "razer": return "Razer";
                    default: return string.IsNullOrEmpty(Maker) ? "Ноутбук" : Maker;
                }
            }
        }

        // Фирменная программа: там то, чего нет у нас (вентиляторы, лимит заряда у других марок)
        public static string VendorApp
        {
            get
            {
                switch (Vendor)
                {
                    case "asus": return "Armoury Crate / MyASUS";
                    case "lenovo": return "Lenovo Vantage / Legion Space";
                    case "gigabyte": return "Gigabyte Control Center";
                    case "msi": return "MSI Center";
                    case "hp": return "OMEN Gaming Hub / HP Command Center";
                    case "acer": return "PredatorSense / NitroSense";
                    case "dell": return "Alienware Command Center / Dell Power Manager";
                    case "razer": return "Razer Synapse";
                    default: return "программе производителя";
                }
            }
        }

        public static string Title
        {
            get
            {
                string m = Model;
                if (string.IsNullOrEmpty(m) || m.Equals("System Product Name", StringComparison.OrdinalIgnoreCase)) return VendorName;
                return m.IndexOf(VendorName, StringComparison.OrdinalIgnoreCase) >= 0 ? m : VendorName + " " + m;
            }
        }

        // ---------- батарея
        public static bool HasBattery
        {
            get
            {
                if (Pretend != null) return true;
                var s = SystemInformation.PowerStatus.BatteryChargeStatus;
                return (s & BatteryChargeStatus.NoSystemBattery) == 0 && s != BatteryChargeStatus.Unknown;
            }
        }

        public static bool OnAc { get { return Pretend != null || SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Offline; } }

        public static int BatteryPct
        {
            get
            {
                if (Pretend != null) return 76;
                float f = SystemInformation.PowerStatus.BatteryLifePercent;
                return f >= 0 && f <= 1 ? (int)Math.Round(f * 100) : -1;
            }
        }

        public static string BatteryText()
        {
            if (!HasBattery) return "Батарея не найдена";
            int p = BatteryPct;
            bool charging = Pretend != null || (SystemInformation.PowerStatus.BatteryChargeStatus & BatteryChargeStatus.Charging) != 0;
            return "Батарея " + (p >= 0 ? p + " %" : "?") + ", " + (OnAc ? (charging ? "заряжается" : "от сети") : "от батареи");
        }

        // ---------- режим охлаждения
        // "asus" — прошивка ASUS, "lenovo" — прошивка Lenovo, "windows" — только режим питания Windows
        public static string ModeVia
        {
            get
            {
                if (Pretend != null) return Pretend == "asus" || Pretend == "lenovo" ? Pretend : "windows";
                if (Vendor == "asus" && AsusAcpi.ModeSupported) return "asus";
                if (Vendor == "lenovo" && LenovoWmi.Supported) return "lenovo";
                return "windows";
            }
        }

        public static bool HasVendorMode { get { return IsLaptop && ModeVia != "windows"; } }

        public static string ModeName(string key) { int i = Array.IndexOf(ModeKeysFor, key); return i < 0 ? key : ModeNamesFor[i]; }

        // Текущий режим: у Lenovo читается из прошивки, у остальных — последний выбранный в программе
        public static int CurrentModeIndex()
        {
            if (Pretend == null && ModeVia == "lenovo")
            {
                int v = LenovoWmi.Get();
                if (v >= 1 && v <= 3) return v - 1;
            }
            if (Pretend == null && ModeVia == "windows")
            {
                int w = WinPowerMode.Current();   // 0 — экономия, 1 — баланс, 2 — производительность; другая схема — ничего не подсвечиваем
                return w >= 0 && w <= 2 ? w : -1;
            }
            return Mode == null ? -1 : Array.IndexOf(ModeKeysFor, Mode);
        }

        // Включить режим ноутбука. Возвращает ошибку или null
        public static string ApplyMode(string key, bool remember)
        {
            int i = Array.IndexOf(ModeKeysFor, key);
            if (i < 0) return "неизвестный режим";
            string err = null;
            if (Pretend == null)
            {
                switch (ModeVia)
                {
                    case "asus": err = AsusAcpi.SetMode(key); break;
                    case "lenovo":
                        if (key == "turbo" && !OnAc) return "Lenovo включает «Турбо» только от сети";
                        err = LenovoWmi.Set(i + 1);
                        break;
                }
                // режим Windows — вместе с режимом ноутбука (как в G-Helper); схему питания не трогаем
                string werr = WinPowerMode.SetOverlay(key == "quiet" ? 0 : key == "turbo" ? 2 : 1);
                if (ModeVia == "windows" && werr != null) err = werr;
            }
            // в режиме имитации (--pretend-laptop) настоящее железо не трогаем и настройки не сохраняем
            if (err == null && remember && Pretend == null) { Mode = key == "balance" ? null : key; Save(); }
            return err;
        }

        public static string ModeHint()
        {
            switch (ModeVia)
            {
                case "asus": return "Тихий — тише и холоднее, Турбо — максимум FPS, вентиляторы громче. Режим Windows можно синхронизировать с ним в Armoury Crate. Клавиша на клавиатуре зависит от модели — смотрите в руководстве. Вручную — свои обороты вентиляторов и лимит мощности, настраивается в G-Helper или Armoury Crate.";
                case "lenovo": return "То же, что Fn+Q: Quiet / Balance / Performance. «Турбо» — только от сети.";
                default:
                    return "Переключает режим питания Windows (Best Power Efficiency / Balanced / Best Performance) — многие ноутбуки сами подстраивают под него охлаждение. " +
                           "Клавиша режима на клавиатуре бывает у многих ноутбуков, и у каждого производителя она своя. " +
                           "Вентиляторы и свои режимы " + VendorName + " — в " + VendorApp + ".";
            }
        }

        // ---------- лимит заряда (сейчас — ASUS)
        public static bool HasChargeLimit
        {
            get { return Pretend != null ? Pretend == "asus" : IsLaptop && Vendor == "asus" && AsusAcpi.Supported(AsusAcpi.BatteryLimit); }
        }

        public static string SetChargeLimit(int pct)
        {
            if (pct < 40 || pct > 100) return "лимит должен быть от 40 до 100 %";
            if (Pretend == null && !AsusAcpi.Set(AsusAcpi.BatteryLimit, pct)) return "прошивка не приняла команду";
            ChargeLimit = pct >= 100 ? 0 : pct;
            Save();
            return null;
        }

        // ---------- «Авто» от сети / от батареи (пока программа открыта)
        static bool? lastAc;
        static int hzBeforeBattery;   // частота экрана до того, как «Авто» включило 60 Гц

        // Вызывается раз в несколько секунд; что-то делает, только когда сменился источник питания
        public static void Tick(Action<string, string> say)
        {
            if (!Auto || Pretend != null || !IsLaptop) { lastAc = null; return; }
            bool ac = OnAc;
            if (lastAc == ac) return;
            bool first = lastAc == null;
            lastAc = ac;
            if (first && ac) return;   // программа только открылась от сети — ничего не меняем
            var parts = new List<string>();
            var rates = ScreenHz.Rates();
            int cur = ScreenHz.Current();
            if (!ac)
            {
                int low = ScreenHz.Pick60(rates);
                if (low > 0 && cur > low && ScreenHz.Set(low) == null) { hzBeforeBattery = cur; parts.Add("экран " + low + " Гц"); }
                if (ApplyMode("quiet", false) == null) parts.Add("режим «Тихий»");
                say("От батареи: " + (parts.Count > 0 ? string.Join(", ", parts) : "менять нечего") + ".", "ok");
            }
            else
            {
                int target = hzBeforeBattery > 0 && rates.Contains(hzBeforeBattery) ? hzBeforeBattery : rates.Count > 0 ? rates.Max() : 0;
                hzBeforeBattery = 0;
                if (target > cur && ScreenHz.Set(target) == null) parts.Add("экран " + target + " Гц");
                // режим питания Windows сам помнит отдельно для сети и батареи; прошивку ASUS / Lenovo — возвращаем сами
                if (Mode != null || HasVendorMode)
                    if (ApplyMode(Mode ?? "balance", false) == null) parts.Add("режим «" + ModeName(Mode ?? "balance") + "»");
                say("От сети: " + (parts.Count > 0 ? string.Join(", ", parts) : "менять нечего") + ".", "ok");
            }
        }

        // ---------- игры на мощной видеокарте (ноутбуки с двумя видеокартами)
        public static bool Hybrid()
        {
            if (Pretend != null) return true;
            try
            {
                var g = Info.GetGpus();
                return g.Any(x => x.Integrated) && g.Any(x => !x.Integrated && !x.Basic);
            }
            catch { return false; }
        }

        public static string DiscreteName()
        {
            if (Pretend != null) return "NVIDIA GeForce RTX 4060 Laptop GPU";
            try { return Info.GetGpus().Where(x => !x.Integrated && !x.Basic).Select(x => x.Name).FirstOrDefault(); }
            catch { return null; }
        }

        static readonly Regex SkipExe = new Regex(@"^(unins.*|.*crash.*|.*report.*|.*setup.*|vc_?redist.*|dxsetup.*|dotnet.*|.*install.*|.*updat.*|.*helper.*|" +
            @"easyanticheat.*|eac.*launcher.*|beservice.*|.*_be|battleye.*|cefsharp.*|.*webview.*|quicksfv|python.*|7z.*|.*benchmark.*|.*server|.*config.*|.*settings.*)\.exe$",
            RegexOptions.IgnoreCase);
        static readonly Regex SkipDir = new Regex(@"^(_commonredist|redist|redistributables?|directx|dotnet|vcredist|easyanticheat|battleye|support|__installer|installers?|tools|thirdparty|crashreport.*|prereq.*)$",
            RegexOptions.IgnoreCase);

        // Исполняемые файлы игры (не установщики, не античит, не отчёты об ошибках): до 4 уровней папок, не больше 8 файлов
        public static List<string> GameExes(string dir)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return list;
            var queue = new Queue<KeyValuePair<string, int>>();
            queue.Enqueue(new KeyValuePair<string, int>(dir, 0));
            int visited = 0;
            while (queue.Count > 0 && list.Count < 8 && visited++ < 400)   // большие игры — не больше 400 папок
            {
                var cur = queue.Dequeue();
                try
                {
                    foreach (var f in Directory.GetFiles(cur.Key, "*.exe"))
                        if (IsGameExe(Path.GetFileName(f)) && list.Count < 8) list.Add(f);
                    if (cur.Value < 4)
                        foreach (var d in Directory.GetDirectories(cur.Key))
                            if (!SkipDir.IsMatch(Path.GetFileName(d))) queue.Enqueue(new KeyValuePair<string, int>(d, cur.Value + 1));
                }
                catch { }
            }
            return list;
        }

        public static bool IsGameExe(string name) { return !string.IsNullOrEmpty(name) && !SkipExe.IsMatch(name); }

        // ---------- настройки
        public static void Load()
        {
            Mode = null; ChargeLimit = 0; Auto = false;
            try
            {
                if (!File.Exists(FilePath)) return;
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(FilePath, System.Text.Encoding.UTF8));
                object v;
                if (d.TryGetValue("Mode", out v) && v is string && Array.IndexOf(ModeKeysFor, (string)v) >= 0) Mode = (string)v;
                if (Mode == "balance") Mode = null;
                if (d.TryGetValue("ChargeLimit", out v)) { try { ChargeLimit = Convert.ToInt32(v); } catch { } }
                if (ChargeLimit < 40 || ChargeLimit >= 100) ChargeLimit = 0;
                if (d.TryGetValue("Auto", out v) && v is bool) Auto = (bool)v;
            }
            catch { }
        }

        public static void Save()
        {
            if (Pretend != null) return;
            try
            {
                if (Mode == null && ChargeLimit == 0 && !Auto) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
                Directory.CreateDirectory(Backup.DirPath);
                var d = new Dictionary<string, object> { { "Mode", Mode }, { "ChargeLimit", ChargeLimit }, { "Auto", Auto } };
                Util.WriteAllTextSafe(FilePath, new JavaScriptSerializer().Serialize(d));
            }
            catch { }
        }

        // При запуске программы: лимит заряда — снова (некоторые ASUS сбрасывают его после перезагрузки)
        public static string Startup()
        {
            Load();
            if (Pretend != null || !IsLaptop || ChargeLimit <= 0 || Vendor != "asus") return null;
            return AsusAcpi.Set(AsusAcpi.BatteryLimit, ChargeLimit) ? null : "Лимит заряда " + ChargeLimit + " % не поставился — прошивка не приняла команду.";
        }

        // «Вернуть как было»: режим «Баланс», заряд до 100 %, экран — максимум, «Авто» выключено
        public static void Reset(Action<string, string> say)
        {
            Load();
            if (HasVendorMode || Mode != null)
            {
                string e = ApplyMode("balance", true);
                say(e == null ? "Режим ноутбука: «Баланс»." : "Режим ноутбука: не получилось — " + e + ".", e == null ? "ok" : "warn");
            }
            if (HasChargeLimit)
            {
                string e = SetChargeLimit(100);
                say(e == null ? "Батарея заряжается до 100 %." : "Лимит заряда: не получилось — " + e + ".", e == null ? "ok" : "warn");
            }
            var rates = ScreenHz.Rates();
            if (rates.Count > 1 && ScreenHz.Current() < rates.Max())
            {
                string e = Pretend != null ? null : ScreenHz.Set(rates.Max());
                say(e == null ? "Экран: " + rates.Max() + " Гц." : "Частота экрана: не получилось — " + e + ".", e == null ? "ok" : "warn");
            }
            Auto = false; Mode = null; ChargeLimit = 0;
            Save();
            say("«Авто» от сети и батареи выключено.", "ok");
        }

        // При удалении программы: батарея снова заряжается до 100 %
        public static void Uninstall()
        {
            try
            {
                Load();
                if (ChargeLimit > 0 && IsLaptop && Vendor == "asus") AsusAcpi.Set(AsusAcpi.BatteryLimit, 100);
                ChargeLimit = 0; Mode = null; Auto = false;
                Save();
            }
            catch { }
        }
    }

    // Прошивка ноутбуков ASUS (драйвер ATKACPI — тот же, через который работают Armoury Crate и G-Helper)
    static class AsusAcpi
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

        const uint Ioctl = 0x0022240C;
        const uint DSTS = 0x53545344, DEVS = 0x53564544;   // «прочитать» / «записать»
        public const uint PerfMode = 0x00120075;           // режим ROG / TUF: 0 — Balanced, 1 — Turbo, 2 — Silent
        public const uint VivoMode = 0x00110019;           // режим Vivobook / Zenbook: Turbo и Silent наоборот
        public const uint BatteryLimit = 0x00120057;       // лимит заряда, 40…100 %

        static SafeFileHandle handle;
        static bool tried;
        static readonly object gate = new object();
        static readonly Dictionary<uint, bool> support = new Dictionary<uint, bool>();

        static SafeFileHandle Open()
        {
            lock (gate)
            {
                if (tried) return handle;
                tried = true;
                try
                {
                    var h = CreateFile(@"\\.\ATKACPI", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
                    if (h.IsInvalid) h.Dispose(); else handle = h;
                }
                catch { }
                return handle;
            }
        }

        public static bool Available { get { return Open() != null; } }

        // Пакет для драйвера: код метода, длина аргументов (8), номер устройства, значение — всё little-endian
        public static byte[] Packet(uint method, uint device, uint value)
        {
            var b = new byte[16];
            BitConverter.GetBytes(method).CopyTo(b, 0);
            BitConverter.GetBytes(8u).CopyTo(b, 4);
            BitConverter.GetBytes(device).CopyTo(b, 8);
            BitConverter.GetBytes(value).CopyTo(b, 12);
            return b;
        }

        static bool Call(uint method, uint device, uint value, out int result)
        {
            result = 0;
            var h = Open();
            if (h == null) return false;
            var outBuf = new byte[16];
            int got;
            lock (gate)
            {
                try { if (!DeviceIoControl(h, Ioctl, Packet(method, device, value), 16, outBuf, 16, out got, IntPtr.Zero)) return false; }
                catch { return false; }
            }
            result = BitConverter.ToInt32(outBuf, 0);
            return true;
        }

        // Значение; отрицательное — у этой модели такого нет
        public static int Get(uint device) { int r; return Call(DSTS, device, 0, out r) ? r - 65536 : -1; }

        public static bool Set(uint device, int value) { int r; return Call(DEVS, device, (uint)value, out r) && r == 1; }

        public static bool Supported(uint device)
        {
            lock (support) { bool s; if (support.TryGetValue(device, out s)) return s; }
            bool ok = Available && Get(device) >= 0;
            lock (support) support[device] = ok;
            return ok;
        }

        public static bool ModeSupported { get { return Supported(PerfMode) || Supported(VivoMode); } }

        // Значение режима для прошивки: quiet / balance / turbo
        public static int ModeValue(string key, bool vivo)
        {
            if (key == "manual") return 3;   // «Вручную» — значение «Fans + Power» из G-Helper; на конкретной модели проверить
            int v = key == "turbo" ? 1 : key == "quiet" ? 2 : 0;
            return vivo && v != 0 ? 3 - v : v;
        }

        public static string SetMode(string key)
        {
            if (Supported(PerfMode)) return Set(PerfMode, ModeValue(key, false)) ? null : "прошивка ASUS не приняла команду";
            if (Supported(VivoMode)) return Set(VivoMode, ModeValue(key, true)) ? null : "прошивка ASUS не приняла команду";
            return "на этой модели ASUS режимы недоступны";
        }
    }

    // Прошивка Lenovo Legion / LOQ (WMI: root\WMI, LENOVO_GAMEZONE_DATA — то же, что использует Lenovo Vantage)
    static class LenovoWmi
    {
        static bool? supported;

        static int Call(string method, int? data)
        {
            using (var s = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM LENOVO_GAMEZONE_DATA"))
                foreach (ManagementObject o in s.Get())
                    using (o)
                    {
                        ManagementBaseObject inp = null;
                        if (data.HasValue) { inp = o.GetMethodParameters(method); inp["Data"] = data.Value; }
                        var outp = o.InvokeMethod(method, inp, null);
                        object v = outp == null ? null : outp["Data"];
                        return v == null ? 0 : Convert.ToInt32(v);
                    }
            throw new InvalidOperationException("LENOVO_GAMEZONE_DATA не найден");
        }

        public static bool Supported
        {
            get
            {
                if (supported == null) { try { supported = Call("IsSupportSmartFan", null) > 0; } catch { supported = false; } }
                return supported.Value;
            }
        }

        // 1 — Quiet, 2 — Balance, 3 — Performance; -1 — не прочиталось
        public static int Get() { try { return Call("GetSmartFanMode", null); } catch { return -1; } }

        public static string Set(int mode)
        {
            try
            {
                // из Quiet сразу в Performance некоторые модели не переходят — через Balance
                if (mode == 3 && Get() == 1) { Call("SetSmartFanMode", 2); Util.Wait(0.5); }
                Call("SetSmartFanMode", mode);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }
    }

    // Частота обновления основного экрана
    static class ScreenHz
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsEx(string device, ref DEVMODE dm, IntPtr hwnd, uint flags, IntPtr param);
        const int CurrentSettings = -1, DM_DISPLAYFREQUENCY = 0x400000;
        const uint CDS_UPDATEREGISTRY = 1;

        static string Device { get { try { return Screen.PrimaryScreen.DeviceName; } catch { return null; } } }

        static DEVMODE New() { var d = new DEVMODE(); d.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)); return d; }

        public static int Current()
        {
            if (Laptop.Pretend != null) return 165;
            var d = New();
            try { return EnumDisplaySettings(Device, CurrentSettings, ref d) ? d.dmDisplayFrequency : 0; }
            catch { return 0; }
        }

        // Частоты при текущем разрешении
        public static List<int> Rates()
        {
            if (Laptop.Pretend != null) return new List<int> { 60, 165 };
            var res = new SortedSet<int>();
            try
            {
                var cur = New();
                if (!EnumDisplaySettings(Device, CurrentSettings, ref cur)) return res.ToList();
                var d = New();
                for (int i = 0; i < 2000 && EnumDisplaySettings(Device, i, ref d); i++)
                {
                    if (d.dmPelsWidth == cur.dmPelsWidth && d.dmPelsHeight == cur.dmPelsHeight && d.dmBitsPerPel == cur.dmBitsPerPel && d.dmDisplayFrequency > 1)
                        res.Add(d.dmDisplayFrequency);
                    d = New();
                }
            }
            catch { }
            return res.ToList();
        }

        // Частота для батареи: 60 Гц, а если такой нет — самая низкая от 48 Гц
        public static int Pick60(List<int> rates)
        {
            if (rates == null || rates.Count == 0) return 0;
            if (rates.Contains(60)) return 60;
            var ok = rates.Where(r => r >= 48).ToList();
            return ok.Count > 0 ? ok.Min() : rates.Min();
        }

        public static string Set(int hz)
        {
            if (Laptop.Pretend != null) return null;
            try
            {
                var d = New();
                if (!EnumDisplaySettings(Device, CurrentSettings, ref d)) return "не получилось прочитать настройки экрана";
                if (d.dmDisplayFrequency == hz) return null;
                d.dmDisplayFrequency = hz;
                d.dmFields = DM_DISPLAYFREQUENCY;
                int rc = ChangeDisplaySettingsEx(Device, ref d, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
                return rc == 0 ? null : "Windows не принял частоту (код " + rc + ")";
            }
            catch (Exception ex) { return ex.Message; }
        }
    }
}
