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
        // «Вручную» — только на ASUS: свои настройки процессора поверх обычного режима, как свои режимы в G-Helper
        public static string[] ModeKeysFor { get { return ModeVia == "asus" ? new[] { "quiet", "balance", "turbo", "manual" } : ModeKeys; } }
        public static string[] ModeNamesFor { get { return ModeVia == "asus" ? new[] { "Тихий", "Баланс", "Турбо", "Вручную" } : ModeNames; } }
        public static readonly int[] Limits = { 60, 80, 100 };

        // Настройки (laptop.json)
        public static string Mode;          // последний режим, выбранный в программе; null — не меняли
        public static int ChargeLimit;      // 0 — программа лимит не ставила
        public static bool Auto;            // от батареи — тихо и 60 Гц, от сети — как выбрано
        // Что поменяло «Авто» и должно вернуть (0 и null — нечего). В файле, потому что программу могут закрыть раньше, чем ноутбук включат в сеть
        static int autoHz;                  // частота экрана до него
        static string autoMode;             // режим ноутбука до него (ModeKeysFor)
        static string autoWindows;          // режим питания Windows от батареи до него (GUID)
        // Файл прежней версии: она этого не записывала. От батареи у неё всегда стояли «Тихий» и 60 Гц, а от сети — выбранный режим и самая высокая частота
        static bool autoOld;
        // Каким всё было до программы — для «Вернуть как было». Запоминаем один раз, при первой удачной смене режима
        public static bool FirmwareTouched;          // программа меняла режим прошивки (как Fn+F5 / Fn+Q)
        public static int FirmwareBefore = -1;       // прежний режим: 1 — тихий, 2 — баланс, 3 — турбо; -1 — неизвестен (ASUS его не сообщает)
        public static string WindowsBeforeAc, WindowsBeforeDc;   // прежний режим питания Windows (GUID) от сети и от батареи; null — не меняли

        public static LaptopDevice Device = new LaptopDevice();   // самопроверка подставляет выдуманный ноутбук

        static bool detected, isLaptop;
        static string maker = "", model = "", vendor = "other";
        static readonly int[] PortableChassis = { 8, 9, 10, 11, 14, 30, 31, 32 };

        public static bool IsLaptop { get { return Device.IsLaptop; } }
        public static bool Portable { get { Detect(); return isLaptop; } }   // так считает само железо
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

        public static bool OnAc { get { return Pretend != null || Device.OnAc; } }
        // Ноутбук без зарядки. Просто «питание от батареи» Windows показывает и на обычном ПК с бесперебойником
        public static bool OnBattery { get { return IsLaptop && !OnAc; } }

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
                return Device.Via;
            }
        }

        public static bool HasVendorMode { get { return IsLaptop && ModeVia != "windows"; } }

        public static string ModeName(string key) { int i = Array.IndexOf(ModeKeysFor, key); return i < 0 ? key : ModeNamesFor[i]; }

        // Текущий режим (номер в ModeKeysFor): у Lenovo читается из прошивки, без прошивки — из Windows, у ASUS — тот, что включила программа.
        // -1 — неизвестен
        public static int CurrentModeIndex()
        {
            if (Pretend == null && ModeVia == "lenovo")
            {
                int v = Device.Firmware();
                if (v > 0) return v <= 3 ? v - 1 : -1;   // больше 3 — свой режим из программы Lenovo
            }
            if (Pretend == null && ModeVia == "windows")
            {
                int w = Device.WindowsModeNow();   // 0 — экономия, 1 — баланс, 2 — производительность; другая схема — ничего не подсвечиваем
                return w >= 0 && w <= 2 ? w : -1;
            }
            string own = autoMode != null ? "quiet" : Mode ?? (FirmwareTouched ? "balance" : null);
            return own == null ? -1 : Array.IndexOf(ModeKeysFor, own);
        }

        // Какой режим прошивки работает под «Вручную»: выбранный до него; null — «Баланс»
        public static string ManualBase;

        // Режим прошивки: своего номера у «Вручную» в ней нет
        static string Real(string key) { return key == "manual" ? ManualBase ?? "balance" : key; }

        // Включить режим ноутбука. Возвращает ошибку или null
        public static string ApplyMode(string key, bool remember)
        {
            if (Array.IndexOf(ModeKeysFor, key) < 0) return "неизвестный режим";
            if (Pretend != null) return null;   // в режиме имитации (--pretend-laptop) настоящее железо не трогаем и настройки не сохраняем
            bool manual = key == "manual";
            if (manual && remember && Mode != "manual") ManualBase = Mode;
            string hw = Real(key);
            string via = ModeVia;
            if (via != "windows")
            {
                int before = FirmwareTouched ? -1 : Device.Firmware();   // читаем до смены, а запоминаем, только если смена удалась
                string err = SetFirmware(hw);
                if (err != null) return err;   // прошивка отказала — режим Windows тоже не трогаем, иначе они разойдутся
                if (!FirmwareTouched) { FirmwareTouched = true; FirmwareBefore = before; }
            }
            // режим Windows — вместе с режимом ноутбука (как в G-Helper); схему питания не трогаем
            bool ac = OnAc;
            string was = (ac ? WindowsBeforeAc : WindowsBeforeDc) == null ? (Tuning.OverlayBefore ?? Device.WindowsMode(ac)) : null;
            string werr = Device.ApplyWindowsMode(hw == "quiet" ? 0 : hw == "turbo" ? 2 : 1);
            if (werr == null && was != null) { if (ac) WindowsBeforeAc = was; else WindowsBeforeDc = was; }
            bool ok = werr == null || via != "windows";   // у ASUS и Lenovo режим уже включила прошивка, режим Windows — в дополнение к нему
            if (ok && remember)
            {
                Mode = key == "balance" ? null : key;
                autoMode = null;   // режим выбрал сам человек: «Авто» прежний уже не возвращает
                if (!ac) autoWindows = null;
            }
            Save();
            return ok ? null : werr;
        }

        // Режим выбрал человек. «Вручную» — это режим ноутбука и свои настройки процессора (Tuning); любой другой режим их выключает
        public static string Choose(string key, Action<string, string> say)
        {
            if (Pretend != null) return null;
            Action<string, string> warn = (t, k) => { if (k == "warn" || k == "bad") say(t, k); };
            bool manual = key == "manual", own = Tuning.Mode == "manual";
            if (!manual && Tuning.Mode != "balance") Tuning.ApplyMode("balance", warn);   // до смены режима: иначе вернулся бы и прежний режим Windows
            string err = ApplyMode(key, true);
            if (err == null && manual) Tuning.ApplyMode("manual", say);
            if (err != null && !manual && own) Tuning.ApplyMode("manual", warn);          // режим не сменился — свои настройки остаются
            return err;
        }

        // Режим прошивки; null — получилось, иначе причина
        static string SetFirmware(string key)
        {
            if (ModeVia == "lenovo" && key == "turbo" && !OnAc) return "Lenovo включает «Турбо» только от сети";
            return Device.SetFirmware(key);
        }

        // «Вернуть как было»: режим прошивки — каким был до программы, и только если программа его меняла.
        // say: "ok" — вернул, "note" — человеку стоит знать, "warn" — не вышло
        public static void RestoreFirmware(Action<string, string> say)
        {
            if (Pretend != null) return;
            Load();   // отдельная копия с правами администратора и удаление программы страницу «Ноутбук» не открывают: настройки ещё не прочитаны
            if (!HasBefore) return;
            if (Auto) { Auto = false; say("«Авто» от сети и батареи выключено.", "note"); }   // иначе оно тут же поменяло бы всё снова
            int hz;
            string herr = HzBack(out hz);
            if (herr != null) say("Частота экрана: не получилось — " + Lang.T(herr) + ".", "warn");
            else if (hz > 0) say("Экран: " + hz + " Гц.", "ok");
            autoMode = autoWindows = null;   // режимы вернутся ниже и в RestoreWindowsMode — сразу те, что были до программы
            Save();
            if (!FirmwareTouched) return;
            bool known = FirmwareBefore >= 1 && FirmwareBefore <= 3;
            string err = SetFirmware(ModeKeys[known ? FirmwareBefore - 1 : 1]);
            if (err != null) { say("Режим ноутбука: не получилось — " + err + ".", "warn"); return; }
            FirmwareTouched = false; FirmwareBefore = -1; Mode = null;
            Save();
            if (known) say("Режим ноутбука: возвращён.", "ok");
            else say("Режим ноутбука: поставил «Баланс». Каким он был до программы, неизвестно.", "note");
        }

        // «Вернуть как было»: режим питания Windows от сети и от батареи. Вызывать после схемы питания: в Windows 10 режим действует поверх неё
        public static void RestoreWindowsMode(Action<string, string> say)
        {
            if (Pretend != null) return;
            Load();
            if (WindowsBeforeAc == null && WindowsBeforeDc == null) return;
            bool acLeft = WindowsBeforeAc != null && !Device.RestoreWindowsMode(true, WindowsBeforeAc);
            bool dcLeft = WindowsBeforeDc != null && !Device.RestoreWindowsMode(false, WindowsBeforeDc);
            if (!acLeft) WindowsBeforeAc = null;
            if (!dcLeft) WindowsBeforeDc = null;   // что не вернулось, остаётся записанным: можно нажать ещё раз
            Save();
            if (acLeft) say(OnAc ? WindowsRefused : "Режим питания Windows от сети не вернулся. Подключи зарядку и нажми «Вернуть как было» ещё раз.", "warn");
            if (dcLeft) say(!OnAc ? WindowsRefused : "Режим питания Windows от батареи не вернулся. Отключи зарядку и нажми «Вернуть как было» ещё раз.", "warn");
        }
        const string WindowsRefused = "Режим питания Windows не вернулся: Windows не принял настройку.";

        public static string ModeHint()
        {
            switch (ModeVia)
            {
                case "asus": return "Тихий — тише и холоднее, Турбо — максимум FPS, вентиляторы громче. Режим питания Windows меняется вместе с ним. Вручную — выбранный режим и свои настройки процессора: CPU Boost и частота. Свои обороты вентиляторов — в G-Helper или Armoury Crate.";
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

        static bool AutoLeft { get { return autoHz > 0 || autoMode != null || autoWindows != null; } }

        // Вызывается раз в несколько секунд; что-то делает, только когда сменился источник питания
        public static void Tick(Action<string, string> say)
        {
            if (Pretend != null || !IsLaptop) return;
            bool ac = OnAc, first = lastAc == null;
            if (lastAc == ac) return;
            lastAc = ac;
            if (Auto && !ac) AutoQuiet(say);
            // программа только открылась от сети: возвращать нечего, если «Авто» ничего не оставило с прошлого раза
            else if (AutoLeft || (Auto && !first)) AutoBack(ac ? "От сети: {0}." : "От батареи: {0}.", Auto && !first, say);
        }

        // Переключатель «Авто»
        public static void SetAuto(bool on, Action<string, string> say)
        {
            Auto = on;
            Save();
            if (Pretend != null) return;
            lastAc = on ? (bool?)null : OnAc;
            if (on) Tick(say);
            else if (AutoLeft) AutoBack("«Авто» выключено: {0}.", false, say);
        }

        // Программу закрыл человек, а «Авто» работает, только пока она открыта
        public static void Shutdown()
        {
            try { if (Pretend == null && AutoLeft) AutoBack("«Авто» выключено: {0}.", false, delegate { }); }
            catch { }
        }

        // Частоту экрана выбрал сам человек: «Авто» прежнюю уже не возвращает
        public static string SetHz(int hz)
        {
            string err = Device.SetHz(hz);
            if (err == null && autoHz > 0) { autoHz = 0; Save(); }
            return err;
        }

        static void AutoQuiet(Action<string, string> say)
        {
            var parts = new List<string>();
            var rates = Device.Rates();
            int low = ScreenHz.Pick60(rates), hz = Device.Hz(), hw = Device.Firmware();
            if (low > 0 && hz > low && Device.SetHz(low) == null) { autoHz = hz; parts.Add("экран " + low + " Гц"); }
            else if (autoOld && low > 0 && hz == low && rates.Max() > low) autoHz = rates.Max();

            string err = null;
            if (hw <= 3)   // больше 3 — свой режим из программы Lenovo: вернуть его потом не получится, поэтому не трогаем
            {
                // Вернёмся к выбранному в программе. «Тихий» и «Турбо», если прошивка их сообщает, — выбор кнопкой Fn+Q, он важнее;
                // «Баланс» — нет: на него Lenovo могла перейти сама, когда отключили зарядку
                string mode = autoMode ?? (hw == 1 && !autoOld ? "quiet" : hw == 3 ? "turbo" : Mode ?? "balance");
                string windows = autoWindows ?? Device.WindowsMode(false);
                err = ApplyMode("quiet", false);
                if (err == null)
                {
                    parts.Add("режим «Тихий»");
                    if (HasVendorMode && mode != "quiet") autoMode = mode;
                    autoWindows = windows != Device.WindowsMode(false) ? windows : null;
                }
            }
            autoOld = false;
            Save();
            AutoSay("От батареи: {0}.", true, parts, err, say);
        }

        // Вернуть то, что поменяло «Авто», и только это. idle — писать, даже если менять нечего
        static void AutoBack(string phrase, bool idle, Action<string, string> say)
        {
            var parts = new List<string>();
            string err = null;
            int hz;
            HzBack(out hz);
            if (hz > 0) parts.Add("экран " + hz + " Гц");
            if (autoMode != null && Device.Firmware() > 1) autoMode = null;   // «Тихий» уже сменили кнопкой Fn+Q
            else if (autoMode != null)
            {
                // от сети режим Windows ставим вместе с режимом ноутбука, а от батареи свой вернёт WindowsBack
                err = OnAc && autoMode == Mode ? ApplyMode(Mode, false) : SetFirmware(Real(autoMode));
                if (err == null)
                {
                    parts.Add("режим «" + ModeName(autoMode) + "»");
                    if (FirmwareBefore == Array.IndexOf(ModeKeys, Real(autoMode)) + 1) { FirmwareTouched = false; FirmwareBefore = -1; }   // снова как до программы
                    autoMode = null;
                }
            }
            // без прошивки режим от сети Windows помнит сама; но если его выбрали от батареи, от сети он ещё не стоит
            else if (Auto && OnAc && idle && Mode != null && !HasVendorMode)
            {
                err = ApplyMode(Mode, false);
                if (err == null) parts.Add("режим «" + ModeName(Mode) + "»");
            }
            WindowsBack();
            Save();
            AutoSay(phrase, idle, parts, err, say);
        }

        static void AutoSay(string phrase, bool idle, List<string> parts, string err, Action<string, string> say)
        {
            if (parts.Count > 0 || (idle && err == null)) say(Lang.F(phrase, Lang.T(parts.Count > 0 ? string.Join(", ", parts) : "менять нечего")), "ok");
            if (err != null) say("Режим ноутбука: не получилось — " + err + ".", "warn");
        }

        // Частота экрана до «Авто»; hz — какую поставили (0 — ничего не меняли). Ответ: null или почему не вышло — тогда вернём в другой раз
        static string HzBack(out int hz)
        {
            hz = 0;
            if (autoHz == 0) return null;
            var rates = Device.Rates();
            if (!rates.Contains(autoHz)) return Lang.F("у главного экрана сейчас нет частоты {0} Гц", autoHz);   // подключили другой монитор
            if (Device.Hz() == ScreenHz.Pick60(rates))   // другую частоту уже выбрал сам человек
            {
                string err = Device.SetHz(autoHz);
                if (err != null) return err;
                hz = autoHz;
            }
            autoHz = 0;
            return null;
        }

        // Режим Windows от батареи до «Авто». В Windows 10 его можно вернуть, только пока ноутбук работает от батареи
        static void WindowsBack()
        {
            if (autoWindows == null || !Device.RestoreWindowsMode(false, autoWindows)) return;
            if (WindowsBeforeDc == autoWindows) WindowsBeforeDc = null;   // снова как до программы
            autoWindows = null;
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
            Mode = ManualBase = null; ChargeLimit = 0; Auto = false;
            autoHz = 0; autoMode = autoWindows = null; autoOld = false;
            FirmwareTouched = false; FirmwareBefore = -1; WindowsBeforeAc = WindowsBeforeDc = null;
            try
            {
                string text = Util.ReadAllTextSafe(FilePath);
                if (text == null) return;
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
                object v;
                if (d.TryGetValue("Mode", out v) && v is string && Array.IndexOf(ModeKeysFor, (string)v) >= 0) Mode = (string)v;
                if (Mode == "balance") Mode = null;
                if (d.TryGetValue("ManualBase", out v) && v is string && Array.IndexOf(ModeKeys, (string)v) >= 0) ManualBase = (string)v;
                if (d.TryGetValue("ChargeLimit", out v)) { try { ChargeLimit = Convert.ToInt32(v); } catch { } }
                if (ChargeLimit < 40 || ChargeLimit >= 100) ChargeLimit = 0;
                if (d.TryGetValue("Auto", out v) && v is bool) Auto = (bool)v;
                autoOld = Auto && !d.ContainsKey("AutoHz");
                if (d.TryGetValue("AutoHz", out v)) { try { autoHz = Math.Max(0, Convert.ToInt32(v)); } catch { } }
                if (d.TryGetValue("AutoMode", out v) && v is string && Array.IndexOf(ModeKeysFor, (string)v) >= 0) autoMode = (string)v;
                if (d.TryGetValue("AutoWindows", out v)) autoWindows = Util.Guid(v as string);
                if (d.TryGetValue("FirmwareTouched", out v))
                {
                    FirmwareTouched = v is bool && (bool)v;
                    if (d.TryGetValue("FirmwareBefore", out v)) { try { FirmwareBefore = Convert.ToInt32(v); } catch { } }
                    if (d.TryGetValue("WindowsBeforeAc", out v)) WindowsBeforeAc = Util.Guid(v as string);
                    if (d.TryGetValue("WindowsBeforeDc", out v)) WindowsBeforeDc = Util.Guid(v as string);
                }
                else if (Mode != null)
                {
                    // Файл прежней версии: режим программа меняла, но каким он был, не записала. Прежним считаем «Баланс» — так отдают и завод, и Windows
                    FirmwareTouched = ModeVia != "windows";
                    WindowsBeforeAc = WindowsBeforeDc = WinPowerMode.BalancedMode;
                }
            }
            catch { }
        }

        static bool HasBefore { get { return FirmwareTouched || WindowsBeforeAc != null || WindowsBeforeDc != null || AutoLeft; } }

        // Меняла ли программа режим ноутбука — есть ли что возвращать. По файлу: страница «Ноутбук» могла ещё не открываться
        public static bool FileHasChanges()
        {
            if (Pretend != null || !File.Exists(FilePath)) return false;
            Load();
            return HasBefore;
        }

        public static void Save()
        {
            if (Pretend != null) return;
            try
            {
                if (Mode == null && ChargeLimit == 0 && !Auto && !HasBefore) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
                Directory.CreateDirectory(Backup.DirPath);
                var d = new Dictionary<string, object> { { "Mode", Mode }, { "ManualBase", Mode == "manual" ? ManualBase : null }, { "ChargeLimit", ChargeLimit }, { "Auto", Auto },
                    { "AutoHz", autoHz }, { "AutoMode", autoMode }, { "AutoWindows", autoWindows },
                    { "FirmwareTouched", FirmwareTouched }, { "FirmwareBefore", FirmwareBefore }, { "WindowsBeforeAc", WindowsBeforeAc }, { "WindowsBeforeDc", WindowsBeforeDc } };
                Util.WriteAllTextSafe(FilePath, new JavaScriptSerializer().Serialize(d));
            }
            catch { }
        }

        // При запуске программы: лимит заряда — снова (некоторые ASUS сбрасывают его после перезагрузки)
        public static string Startup()
        {
            Load();
            lastAc = null;
            if (Pretend != null || !IsLaptop || ChargeLimit <= 0 || Vendor != "asus") return null;
            return AsusAcpi.Set(AsusAcpi.BatteryLimit, ChargeLimit) ? null : "Лимит заряда " + ChargeLimit + " % не поставился — прошивка не приняла команду.";
        }

        // «Вернуть как было»: режим «Баланс», заряд до 100 %, экран — максимум, «Авто» выключено
        public static void Reset(Action<string, string> say)
        {
            Load();
            Auto = false; autoHz = 0; autoMode = null;   // режим и частоту ставим ниже
            WindowsBack();
            if (HasVendorMode || Mode != null || Tuning.Mode != "balance")
            {
                string e = Choose("balance", say);
                say(e == null ? "Режим ноутбука: «Баланс»." : "Режим ноутбука: не получилось — " + e + ".", e == null ? "ok" : "warn");
            }
            if (HasChargeLimit)
            {
                string e = SetChargeLimit(100);
                say(e == null ? "Батарея заряжается до 100 %." : "Лимит заряда: не получилось — " + e + ".", e == null ? "ok" : "warn");
            }
            var rates = Device.Rates();
            if (rates.Count > 1 && Device.Hz() < rates.Max())
            {
                string e = Device.SetHz(rates.Max());
                say(e == null ? "Экран: " + rates.Max() + " Гц." : "Частота экрана: не получилось — " + e + ".", e == null ? "ok" : "warn");
            }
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
                FirmwareTouched = false; WindowsBeforeAc = WindowsBeforeDc = null;   // режимы к этому времени уже вернул Actions.Restore
                autoHz = 0; autoMode = autoWindows = null;
                Save();
            }
            catch { }
        }
    }

    // Что режим ноутбука читает и меняет в железе и в Windows. Этот класс — настоящий ноутбук; самопроверка подставляет выдуманный
    class LaptopDevice
    {
        public virtual bool IsLaptop { get { return Laptop.Portable; } }

        // "asus", "lenovo" — режимами управляет прошивка; "windows" — только режим питания Windows
        public virtual string Via
        {
            get
            {
                if (Laptop.Vendor == "asus" && AsusAcpi.ModeSupported) return "asus";
                if (Laptop.Vendor == "lenovo" && LenovoWmi.Supported) return "lenovo";
                return "windows";
            }
        }

        public virtual bool OnAc { get { return SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Offline; } }

        // Режим прошивки сейчас: 1 — тихий, 2 — баланс, 3 — турбо; -1 — не читается (так у ASUS)
        public virtual int Firmware() { return Via == "lenovo" ? LenovoWmi.Get() : -1; }

        // null — прошивка приняла, иначе причина
        public virtual string SetFirmware(string key)
        {
            switch (Via)
            {
                case "asus": return AsusAcpi.SetMode(key);
                case "lenovo": return LenovoWmi.Set(Array.IndexOf(Laptop.ModeKeys, key) + 1);
                default: return "прошивка ноутбука не отвечает";
            }
        }

        // Режим питания Windows: включить 0…2 сейчас; прочитать и вернуть прежний — отдельно от сети и от батареи
        public virtual string ApplyWindowsMode(int mode) { return WinPowerMode.SetOverlay(mode); }
        public virtual string WindowsMode(bool ac) { return WinPowerMode.UserMode(ac, OnAc); }
        public virtual int WindowsModeNow() { return WinPowerMode.Current(); }
        public virtual bool RestoreWindowsMode(bool ac, string mode) { return WinPowerMode.SetUserMode(ac, OnAc, mode); }

        // Частота экрана: какие есть, сейчас, поставить
        public virtual List<int> Rates() { return ScreenHz.Rates(); }
        public virtual int Hz() { return ScreenHz.Current(); }
        public virtual string SetHz(int hz) { return ScreenHz.Set(hz); }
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

    // Частота обновления экранов: у ноутбука меняем её на основном, для проверки компьютера читаем все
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
        const int CurrentSettings = -1, DM_DISPLAYFREQUENCY = 0x400000, Interlaced = 2;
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
            try
            {
                var cur = New();
                if (EnumDisplaySettings(Device, CurrentSettings, ref cur)) return Rates(Device, cur);
            }
            catch { }
            return new List<int>();
        }

        // Windows перечисляет только то, что умеет подключённый монитор; чересстрочные режимы пропускаем
        static List<int> Rates(string device, DEVMODE cur)
        {
            var res = new SortedSet<int>();
            var d = New();
            for (int i = 0; i < 2000 && EnumDisplaySettings(device, i, ref d); i++)
            {
                if (d.dmPelsWidth == cur.dmPelsWidth && d.dmPelsHeight == cur.dmPelsHeight && d.dmBitsPerPel == cur.dmBitsPerPel
                    && d.dmDisplayFrequency > 1 && (d.dmDisplayFlags & Interlaced) == 0)
                    res.Add(d.dmDisplayFrequency);
                d = New();
            }
            return res.ToList();
        }

        // Все мониторы: разрешение, частота сейчас и наибольшая. Удалённый рабочий стол — не монитор
        public static List<MonitorRate> All()
        {
            var res = new List<MonitorRate>();
            try
            {
                if (SystemInformation.TerminalServerSession) return res;
                foreach (var s in Screen.AllScreens)
                {
                    var cur = New();
                    if (!EnumDisplaySettings(s.DeviceName, CurrentSettings, ref cur) || cur.dmDisplayFrequency < 24) continue;
                    int max = Rates(s.DeviceName, cur).DefaultIfEmpty(0).Max();
                    res.Add(new MonitorRate { Width = cur.dmPelsWidth, Height = cur.dmPelsHeight, Now = cur.dmDisplayFrequency, Max = Math.Max(max, cur.dmDisplayFrequency) });
                }
            }
            catch { }
            return res;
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
