using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace VrOptimizer
{
    class GpuInfo
    {
        public string Name, Driver;
        public double VramGB;
        public DateTime? DriverDate;
        public int? AgeDays;
        public bool Integrated, Basic;
    }

    class VrApp
    {
        public string Name;
        public List<string> Exes = new List<string>();
    }

    class AppUsage
    {
        public string Name, Title;
        public double MB;
        public bool HasWindow;
        public List<Process> Procs = new List<Process>();
    }

    class NetInfo
    {
        public string Name;
        public bool Ethernet, Wifi;
        public double Bps;
    }

    static class Info
    {
        public static readonly string[] VrNames = {
            "vrserver", "vrcompositor", "vrmonitor", "vrdashboard", "vrwebhelper", "vrstartup", "vrservice",
            "OVRServer_x64", "OVRServiceLauncher", "OVRRedir", "OculusClient", "OculusDash", "Meta Quest Link",
            "VirtualDesktop.Streamer", "VirtualDesktop.Service", "ALVR Dashboard", "alvr_dashboard",
            "steam", "steamwebhelper"
        };
        public static readonly string[] BoostNames = { "vrserver", "vrcompositor", "OVRServer_x64", "VirtualDesktop.Streamer" };
        public static readonly string[] ProtectedNames = VrNames.Concat(new[] {
            "explorer", "powershell", "pwsh", "cmd", "conhost", "WindowsTerminal", "OpenConsole",
            "ApplicationFrameHost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp",
            "TextInputHost", "SystemSettings", "LockApp", "Taskmgr", "Widgets", "WidgetBoard", "PhoneExperienceHost",
            "NVIDIA app", "NVIDIA Overlay", "RadeonSoftware", "VR-Optimizer", "GameOptimizer"
        }).ToArray();

        public const string GpuPrefKey = @"HKCU:\Software\Microsoft\DirectX\UserGpuPreferences";
        public const string GpuSchedKey = @"HKLM:\SYSTEM\CurrentControlSet\Control\GraphicsDrivers";   // аппаратное планирование: HwSchMode 2 = вкл

        // ---------- Видеокарты
        public static bool IsBasicName(string name)
        {
            return Regex.IsMatch(name ?? "", "Basic Display|Базовый видеоадаптер|Базовий відеоадаптер|Базовый адаптер дисплея", RegexOptions.IgnoreCase);
        }

        // Встроенная в процессор графика (а не отдельная видеокарта) — по названию:
        // Intel UHD / Iris / «Arc Graphics», Arc 1xxV и B370/B390 в процессорах — встроенные, остальные Arc A/B (A770, B580, Pro A60) — отдельные;
        // AMD «Radeon Graphics», 680M–890M, 8050S/8060S, Vega 3–11 (Ryzen 2000–5000) — встроенные, RX / Pro / FirePro — отдельные.
        public static bool IsIntegratedName(string name)
        {
            name = name ?? "";
            if (Regex.IsMatch(name, "Intel", RegexOptions.IgnoreCase))
                return !Regex.IsMatch(name, @"Arc(\(TM\))?\s+(Pro\s+)?(?!B3[79]0)[AB]\d{2,3}", RegexOptions.IgnoreCase);
            if (Regex.IsMatch(name, "Radeon", RegexOptions.IgnoreCase))
            {
                if (Regex.IsMatch(name, @"Vega\s*\d{1,2}\b", RegexOptions.IgnoreCase) && !Regex.IsMatch(name, @"Vega\s*(56|64)\b|Frontier|Radeon VII", RegexOptions.IgnoreCase)) return true;   // Ryzen с Vega 3–11
                if (Regex.IsMatch(name, @"\bRX\b|\bRX\s*\d|\bPro\b|FirePro|\bR[579]\s*\d{3}|\bHD\s*\d{4}", RegexOptions.IgnoreCase)) return false;
                return Regex.IsMatch(name, @"Graphics|\d{3}M\b|80[0-9]0S\b", RegexOptions.IgnoreCase);
            }
            return false;
        }

        // Виртуальные мониторы (Virtual Desktop, Parsec, RustDesk и т.п.) — не видеокарты
        public static bool IsVirtualName(string name)
        {
            return Regex.IsMatch(name ?? "", "Virtual|Remote Display|Parsec|Mirage|Idd(Cx|Sample|Driver)|Indirect|SpaceDesk|Splashtop|DisplayLink|Sunshine|Meta Monitor|Oculus", RegexOptions.IgnoreCase);
        }

        // Запись драйвера в реестре: ключ, название карты и сколько у неё памяти
        public class DriverRecord { public string Key, Name; public ulong Memory; }

        // Память этой карты — из записи её драйвера. От прежней карты остаётся своя запись, иногда с тем же названием. Не нашли по ключу —
        // берём самую большую с таким названием: запись без размера ничего не говорит
        public static ulong MemoryOf(List<DriverRecord> records, string driverKey, string name)
        {
            var own = records.FirstOrDefault(r => r.Memory > 0 && string.Equals(r.Key, driverKey, StringComparison.OrdinalIgnoreCase));
            return own != null ? own.Memory : records.Where(r => r.Name == name).Select(r => r.Memory).DefaultIfEmpty(0UL).Max();
        }

        const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";

        public static List<GpuInfo> GetGpus()
        {
            // Настоящий объём видеопамяти — в реестре (WMI показывает не больше 4 ГБ)
            var regInfo = new List<DriverRecord>();
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + DisplayClass))
                {
                    if (cls != null)
                    {
                        foreach (var sn in cls.GetSubKeyNames())
                        {
                            if (!Regex.IsMatch(sn, @"^\d{4}$")) continue;
                            try
                            {
                                using (var k = cls.OpenSubKey(sn))
                                {
                                    if (k == null) continue;
                                    var desc = k.GetValue("DriverDesc") as string;
                                    if (string.IsNullOrEmpty(desc)) continue;
                                    ulong mem = 0;
                                    foreach (var n in new[] { "HardwareInformation.qwMemorySize", "HardwareInformation.MemorySize" })
                                    {
                                        object v = k.GetValue(n);
                                        if (v == null) continue;
                                        var bb = v as byte[];
                                        if (bb != null)
                                        {
                                            if (bb.Length >= 8) mem = BitConverter.ToUInt64(bb, 0);
                                            else if (bb.Length >= 4) mem = BitConverter.ToUInt32(bb, 0);
                                        }
                                        else if (v is int) mem = unchecked((uint)(int)v);
                                        else if (v is long) mem = unchecked((ulong)(long)v);
                                        if (mem > 0) break;
                                    }
                                    regInfo.Add(new DriverRecord { Key = DisplayClass + "\\" + sn, Name = desc, Memory = mem });
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            var list = new List<GpuInfo>();
            foreach (var c in Util.Wmi("SELECT Name, PNPDeviceID, AdapterRAM, DriverVersion, DriverDate FROM Win32_VideoController"))
            {
                string name = Util.S(Util.P(c, "Name")).Trim();
                if (name.Length == 0 || IsVirtualName(name)) continue;

                var g = new GpuInfo { Name = name };
                g.Basic = IsBasicName(name);
                g.Integrated = IsIntegratedName(name);

                ulong mem = MemoryOf(regInfo, Reg.Get(@"HKLM:\SYSTEM\CurrentControlSet\Enum\" + Util.S(Util.P(c, "PNPDeviceID")), "Driver") as string, name);
                if (mem == 0) mem = (ulong)Util.L(Util.P(c, "AdapterRAM"));
                g.VramGB = Math.Round(mem / 1073741824.0, 1);

                string dd = Util.S(Util.P(c, "DriverDate"));
                if (dd.Length > 0)
                {
                    try
                    {
                        g.DriverDate = ManagementDateTimeConverter.ToDateTime(dd);
                        g.AgeDays = (int)(DateTime.Now - g.DriverDate.Value).TotalDays;
                    }
                    catch { }
                }

                // 32.0.15.6094 -> 560.94 (так версию пишет NVIDIA)
                string drv = Util.S(Util.P(c, "DriverVersion"));
                var m = Regex.Match(drv, @"(\d+)\.(\d+)$");
                if (name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 && m.Success)
                {
                    string s = m.Groups[1].Value + m.Groups[2].Value.PadLeft(4, '0');
                    if (s.Length >= 5) { s = s.Substring(s.Length - 5); drv = s.Substring(0, 3) + "." + s.Substring(3); }
                }
                g.Driver = drv;
                list.Add(g);
            }
            return list;
        }

        // ---------- VR-программы
        public static List<VrApp> GetVrSoftware()
        {
            var found = new List<VrApp>();

            // SteamVR (во всех библиотеках Steam)
            string steam = Vr.SteamPath();
            if (steam != null)
            {
                foreach (var lib in Vr.SteamLibraries(steam))
                {
                    string dir = Path.Combine(lib, @"steamapps\common\SteamVR");
                    if (Directory.Exists(dir))
                    {
                        var app = new VrApp { Name = "SteamVR" };
                        foreach (var exe in new[] { "vrserver.exe", "vrcompositor.exe" })
                        {
                            string p = Path.Combine(dir, @"bin\win64\" + exe);
                            if (File.Exists(p)) app.Exes.Add(p);
                        }
                        found.Add(app);
                        break;
                    }
                }
            }

            // Meta Quest Link (папка «Oculus» или «Meta Horizon»)
            var bases = new List<string>();
            foreach (var b in new[] {
                Environment.GetEnvironmentVariable("OculusBase"),
                Environment.GetEnvironmentVariable("OculusBase", EnvironmentVariableTarget.Machine),
                Reg.Get(@"HKLM:\SOFTWARE\WOW6432Node\Oculus VR, LLC\Oculus", "Base") as string })
                if (!string.IsNullOrEmpty(b)) bases.Add(b);
            foreach (var p in Process.GetProcessesByName("OVRServer_x64"))
            {
                try { bases.Add(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(p.MainModule.FileName)))); } catch { }
                p.Dispose();
            }
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            bases.Add(Path.Combine(pf, "Meta Horizon"));
            bases.Add(Path.Combine(pf, "Oculus"));
            foreach (var b in bases)
            {
                string ovr = Path.Combine(b, @"Support\oculus-runtime\OVRServer_x64.exe");
                if (File.Exists(ovr))
                {
                    var app = new VrApp { Name = "Meta Quest Link" };
                    app.Exes.Add(ovr);
                    found.Add(app);
                    break;
                }
            }

            // Virtual Desktop Streamer
            string vd = Path.Combine(pf, @"Virtual Desktop Streamer\VirtualDesktop.Streamer.exe");
            if (File.Exists(vd))
            {
                var app = new VrApp { Name = "Virtual Desktop" };
                app.Exes.Add(vd);
                found.Add(app);
            }
            return found;
        }

        // ---------- Программы и память
        static readonly HashSet<string> SkipProcs = new HashSet<string>(new[] {
            "Idle", "System", "Registry", "Memory Compression", "Secure System", "smss", "csrss", "wininit", "services",
            "lsass", "svchost", "dwm", "fontdrvhost", "winlogon", "MsMpEng", "MpDefenderCoreService", "NisSrv",
            "SecurityHealthService", "audiodg", "spoolsv", "WmiPrvSE", "RuntimeBroker", "sihost", "taskhostw",
            "ctfmon", "SearchIndexer", "dllhost", "conhost", "backgroundTaskHost", "powershell", "VR-Optimizer", "GameOptimizer"
        }, StringComparer.OrdinalIgnoreCase);

        public static List<AppUsage> GetHeavyApps(bool windowedOnly, int top)
        {
            var groups = new Dictionary<string, AppUsage>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                string n;
                try { n = p.ProcessName; } catch { continue; }
                if (SkipProcs.Contains(n)) continue;
                AppUsage a;
                if (!groups.TryGetValue(n, out a)) { a = new AppUsage { Name = n, Title = n }; groups[n] = a; }
                try { a.MB += p.WorkingSet64 / 1048576.0; } catch { }
                try { if (p.MainWindowHandle != IntPtr.Zero) a.HasWindow = true; } catch { }
                a.Procs.Add(p);
            }
            var list = groups.Values.Where(a => !windowedOnly || a.HasWindow).OrderByDescending(a => a.MB).ToList();
            if (top > 0 && list.Count > top) list = list.Take(top).ToList();

            // Понятное название программы («Google Chrome» вместо chrome)
            foreach (var a in list)
            {
                foreach (var p in a.Procs)
                {
                    try
                    {
                        string d = p.MainModule.FileVersionInfo.FileDescription;
                        if (!string.IsNullOrEmpty(d) && d.Trim().Length > 0) { a.Title = d.Trim(); break; }
                    }
                    catch { }
                }
            }
            return list;
        }

        // Своя память процессов (как в Диспетчере задач): имя -> байты
        public static Dictionary<string, double> PrivateBytes()
        {
            var h = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Util.Wmi("SELECT Name, WorkingSetPrivate FROM Win32_PerfFormattedData_PerfProc_Process"))
            {
                string n = Util.S(Util.P(p, "Name"));
                if (n == "_Total" || n == "Idle") continue;
                n = Regex.Replace(n, @"#\d+$", "");
                double v = Util.L(Util.P(p, "WorkingSetPrivate"));
                double cur;
                h[n] = h.TryGetValue(n, out cur) ? cur + v : v;
            }
            return h;
        }

        // Память спрашиваем у ядра Windows, а не через WMI: на компьютерах, где служба WMI отключена, выходило «0 ГБ»
        [StructLayout(LayoutKind.Sequential)]
        class MemoryStatus { public uint Size = 64, Load; public ulong Total, Free, PageTotal, PageFree, VirtualTotal, VirtualFree, Extended; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatus m);

        static double RamGB(Func<MemoryStatus, ulong> part)
        {
            var m = new MemoryStatus();
            return GlobalMemoryStatusEx(m) ? Math.Round(part(m) / 1073741824.0, 1) : double.NaN;
        }
        public static double TotalRamGB() { return RamGB(m => m.Total); }
        public static double FreeRamGB() { return RamGB(m => m.Free); }

        // ---------- Сеть. Самое быстрое подключение — первым: при двух кабелях все проверки говорят об одном и том же
        public static List<NetInfo> UpAdapters()
        {
            var list = new List<NetInfo>();
            foreach (var a in Util.Wmi(@"root\StandardCimv2", "SELECT Name, NdisPhysicalMedium, ReceiveLinkSpeed, Speed, ConnectorPresent, InterfaceOperationalStatus FROM MSFT_NetAdapter"))
            {
                object cp = Util.P(a, "ConnectorPresent");
                if (!(cp is bool) || !(bool)cp) continue;
                if (Util.L(Util.P(a, "InterfaceOperationalStatus")) != 1) continue;
                long med = Util.L(Util.P(a, "NdisPhysicalMedium"));
                double bps = Util.L(Util.P(a, "ReceiveLinkSpeed"));
                if (bps <= 0) bps = Util.L(Util.P(a, "Speed"));
                list.Add(new NetInfo { Name = Util.S(Util.P(a, "Name")), Ethernet = med == 14, Wifi = med == 9 || med == 1, Bps = bps });
            }
            return list.OrderByDescending(x => x.Bps).ToList();
        }

        public static string SpeedText(double bps)
        {
            if (bps >= 1e9) return Lang.T(string.Format("{0:0.#} Гбит/с", bps / 1e9));
            return Lang.T(string.Format("{0:0} Мбит/с", bps / 1e6));
        }

        // Диапазон Wi-Fi: сначала Native Wi-Fi API (числа, язык Windows не важен), если не вышло — разбор текста netsh.
        // null — ПК не на Wi-Fi или диапазон узнать не удалось: это не значит, что он на кабеле
        public static string WifiBand()
        {
            string band = null;
            bool? connected = null;
            try { band = WlanBand.Connected(out connected); } catch { band = null; }
            if (band != null || connected == false) return band;
            string t = Util.Run("netsh.exe", "wlan show interfaces");
            var m = Regex.Match(t, @"(2[.,]4|5|6)\s*(GHz|ГГц)", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value.Replace('.', ',') + " ГГц";
            return null;
        }
    }

    // ---------- Схема питания
    static class Power
    {
        public const string Ultimate = "e9a42b02-d5df-448d-aa00-03f14749eb61";
        public const string High = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
        public const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
        // Своя схема питания: название и описание — на языке программы. Прежние названия тоже свои:
        // «VR Optimizer» — так программа называлась раньше; по ним находим и переименовываем старые схемы.
        public static readonly string[] OwnNames = { "VR Optimizer", "Игровой оптимизатор", "Ігровий оптимізатор", "Game Optimizer" };
        public static string PlanName { get { return Lang.T("Игровой оптимизатор"); } }
        public static string PlanDescription { get { return Lang.T("Максимум производительности для игр и VR. Создано программой «Игровой оптимизатор»."); } }
        public static bool IsOwnName(string name) { return OwnNames.Any(x => string.Equals((name ?? "").Trim(), x, StringComparison.OrdinalIgnoreCase)); }

        // Что ставим в 0: USB (выборочная приостановка), Wi-Fi (энергосбережение), PCI Express (управление питанием)
        public static readonly string[][] Tweaks = {
            new[] { "2a737441-1930-4402-8d77-b2bebba308a3", "48e6b7a6-50f5-4782-a5d4-53bb8f07e226" },
            new[] { "19cbb8fa-5279-450e-9fac-8a3d5fedd0c1", "12bbebe6-58d6-4636-95bb-3217ef867c1a" },
            new[] { "501a4d13-42af-4429-9fd1-a8218c268e20", "ee12f906-d277-404b-b6da-e5fa1a576df5" }
        };

        static string Cfg(string args) { return BoostState.Device.PowerCfg(args); }
        public static bool Same(string a, string b) { return a != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        public static void GetActive(out string guid, out string name)
        {
            guid = null; name = null;
            foreach (var p in BoostState.Device.Plans(true)) { guid = p.Key; name = p.Value; break; }
            if (guid == null)
            {
                string o = Cfg("/getactivescheme");
                guid = Util.Guid(o);
                var m = Regex.Match(o, @"\(([^)]+)\)");
                if (m.Success) name = m.Groups[1].Value;
            }
        }

        public static string ActiveGuid()
        {
            string g, n;
            GetActive(out g, out n);
            return g;
        }

        public static bool Exists(string guid)
        {
            if (string.IsNullOrEmpty(guid)) return false;
            return Cfg("/list").ToLowerInvariant().Contains(guid.ToLowerInvariant());
        }

        // Текущее значение (от сети) настройки в активной схеме
        public static int? SettingAc(string sub, string setting)
        {
            string o = Cfg("/query SCHEME_CURRENT " + sub + " " + setting);
            var m = Regex.Matches(o, "0x([0-9a-fA-F]{8})");
            if (m.Count >= 2) return Convert.ToInt32(m[m.Count - 2].Groups[1].Value, 16);
            return null;
        }

        // Проверка: настройка выключена (значение 0) и от сети, и от батареи. null — на этом компьютере такой настройки нет
        public static bool? TweakOff(string sub, string setting)
        {
            string o = Cfg("/query SCHEME_CURRENT " + sub + " " + setting);
            var m = Regex.Matches(o, "0x([0-9a-fA-F]{8})");
            if (m.Count < 2) return null;
            return Convert.ToInt32(m[m.Count - 2].Groups[1].Value, 16) == 0 && Convert.ToInt32(m[m.Count - 1].Groups[1].Value, 16) == 0;
        }

        // Все схемы питания: GUID и название. Через WMI — названия по-русски/по-украински читаются без искажений;
        // нет WMI — из «powercfg /list».
        public static List<KeyValuePair<string, string>> AllPlans()
        {
            var r = new List<KeyValuePair<string, string>>();
            try
            {
                r.AddRange(BoostState.Device.Plans(false));
            }
            catch { }
            if (r.Count == 0)
                foreach (Match m in Regex.Matches(Cfg("/list"), @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\(([^)\r\n]*)\)"))
                {
                    string g = m.Groups[1].Value.ToLowerInvariant();
                    if (!r.Any(x => x.Key == g)) r.Add(new KeyValuePair<string, string>(g, m.Groups[2].Value));
                }
            return r;
        }

        // Все свои схемы, что есть в Windows (бывает несколько: старые версии, потерянная резервная копия)
        public static List<string> OwnPlans() { return AllPlans().Where(p => IsOwnName(p.Value)).Select(p => p.Key).ToList(); }

        public static List<string> ParseOwnPlans(string list)
        {
            var r = new List<string>();
            foreach (Match m in Regex.Matches(list ?? "",
                @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\(([^)\r\n]*)\)"))
            {
                string g = m.Groups[1].Value.ToLowerInvariant();
                if (IsOwnName(m.Groups[2].Value) && !r.Contains(g)) r.Add(g);
            }
            return r;
        }

        // При запуске: своя схема — одна и с понятным названием на языке программы. Ничего не удаляет: лишние копии
        // (их оставляли старые версии) показывает ExtraPlans, а удаляет DeletePlans — только с согласия пользователя.
        // Возвращает, что сделано (переименование), или null.
        public static string Tidy(Backup b)
        {
            var plans = AllPlans().Where(p => IsOwnName(p.Value)).ToList();
            if (plans.Count == 0) return null;
            string keep = PickKeep(plans, ActiveGuid(), b.PowerPlanNew);
            // копия для «Вернуть как было» должна указывать на оставшуюся схему
            if (!string.Equals(b.PowerPlanNew, keep, StringComparison.OrdinalIgnoreCase)) { b.PowerPlanNew = keep; b.Save(); }
            bool renamed = false;
            var kp = plans.First(p => p.Key == keep);
            if (kp.Value != PlanName)
            {
                Cfg("/changename " + keep + " \"" + PlanName + "\" \"" + PlanDescription + "\"");
                renamed = AllPlans().Any(p => p.Key == keep && p.Value == PlanName);
            }
            return renamed ? string.Format("Схема питания теперь называется «{0}».", PlanName) : null;
        }

        // Какую свою схему оставить: включённую, если она своя; иначе сохранённую; иначе первую
        public static string PickKeep(List<KeyValuePair<string, string>> plans, string activeGuid, string savedGuid)
        {
            string active = (activeGuid ?? "").ToLowerInvariant(), saved = (savedGuid ?? "").ToLowerInvariant();
            if (plans.Any(p => p.Key == active)) return active;
            if (plans.Any(p => p.Key == saved)) return saved;
            return plans[0].Key;
        }

        // Лишние свои схемы: не оставленная и не включённая (включённую не трогаем никогда)
        public static List<KeyValuePair<string, string>> ExtraOf(List<KeyValuePair<string, string>> plans, string keep, string activeGuid)
        {
            string active = (activeGuid ?? "").ToLowerInvariant();
            return plans.Where(p => p.Key != keep && p.Key != active).ToList();
        }

        // Лишние копии, которые можно удалить с согласия пользователя
        public static List<KeyValuePair<string, string>> ExtraPlans(Backup b)
        {
            if (b.Unread) return new List<KeyValuePair<string, string>>();   // какая схема наша, неизвестно — лишних не называем
            var plans = AllPlans().Where(p => IsOwnName(p.Value)).ToList();
            if (plans.Count < 2) return new List<KeyValuePair<string, string>>();
            string active = ActiveGuid();
            return ExtraOf(plans, PickKeep(plans, active, b.PowerPlanNew), active);
        }

        // Удаляет лишние копии (список пересчитывается заново). Что удалено, пишет в копию: оттуда это попадает в журнал изменений.
        public static int DeletePlans(Backup b)
        {
            int removed = 0;
            foreach (var p in ExtraPlans(b))
            {
                Cfg("/delete " + p.Key);
                if (!Exists(p.Key)) { removed++; b.PowerPlansRemoved.Add(p.Value); }
            }
            if (removed > 0) b.Save();
            return removed;
        }

        // Схема «на максимум»: своя, «Максимальная» или «Высокая производительность» (по GUID или по названию)
        public static bool IsHigh(string guid, string name)
        {
            if (string.IsNullOrEmpty(guid)) return false;
            if (guid.Equals(High, StringComparison.OrdinalIgnoreCase) || guid.Equals(Ultimate, StringComparison.OrdinalIgnoreCase)) return true;
            return IsOwnName(name) || Regex.IsMatch(name ?? "", "Ultimate|High perf|Максимальн|Высокая производ|Висока продуктив|Höchstleistung|Ultimative Leistung", RegexOptions.IgnoreCase);
        }

        // Включает свою схему. Пока идёт игра с профилем, включена может быть схема профиля: прежней считаем ту, что выбрал сам человек
        public static bool Enable(Backup b, bool laptop)
        {
            string now = ActiveGuid(), active = now == null ? null : BoostState.Device.UserPlan(now);
            string guid = null;
            var own = OwnPlans();
            if (!string.IsNullOrEmpty(b.PowerPlanNew) && Exists(b.PowerPlanNew))
            {
                guid = b.PowerPlanNew;
            }
            else if (own.Count > 0)
            {
                guid = active != null && own.Contains(active) ? active : own[0];   // своя схема уже есть — новую не плодим
                b.PowerPlanNew = guid;
            }
            else
            {
                // Ноутбук — «Высокая производительность», ПК — «Максимальная»
                var templates = laptop ? new[] { High, Ultimate } : new[] { Ultimate, High };
                foreach (var tpl in templates)
                {
                    string g = Util.Guid(Cfg("/duplicatescheme " + tpl));
                    if (g != null && g != tpl && Exists(g)) { guid = g; break; }
                }
                if (guid == null) return false;
                Cfg("/changename " + guid + " \"" + PlanName + "\" \"" + PlanDescription + "\"");
                b.PowerPlanNew = guid;
            }
            if (string.IsNullOrEmpty(b.PowerPlanOld) && active != null && active != guid && !own.Contains(active)) b.PowerPlanOld = active;
            b.Save();

            foreach (var t in Tweaks)
            {
                Cfg("/setacvalueindex " + guid + " " + t[0] + " " + t[1] + " 0");
                Cfg("/setdcvalueindex " + guid + " " + t[0] + " " + t[1] + " 0");
            }
            Cfg("/setactive " + guid);
            if (!Same(ActiveGuid(), guid)) return false;
            BoostState.Device.PlanTaken();   // человек выбрал её сам: после игры профиль её не поменяет
            return true;
        }

        // Возвращает схему питания человека и удаляет свои. true — получилось всё; said — что написать
        public static bool Restore(Backup b, out string said)
        {
            var own = OwnPlans();   // все свои схемы, включая лишние копии
            if (!string.IsNullOrEmpty(b.PowerPlanNew) && !own.Contains(b.PowerPlanNew.ToLowerInvariant())) own.Add(b.PowerPlanNew.ToLowerInvariant());
            string target = Balanced;
            if (!string.IsNullOrEmpty(b.PowerPlanOld) && !own.Contains(b.PowerPlanOld.ToLowerInvariant()) && Exists(b.PowerPlanOld)) target = b.PowerPlanOld;
            string now = ActiveGuid(), mine = now == null ? null : BoostState.Device.UserPlan(now);
            // Человек сам уже выбрал другую схему (может быть, перед игрой, которая сейчас идёт) — её и оставляем
            bool chosen = mine != null && !own.Contains(mine.ToLowerInvariant());
            if (chosen) target = mine;
            if (!Same(now, target)) Cfg("/setactive " + target);
            now = ActiveGuid();
            bool back = Same(now, target);
            if (back) BoostState.Device.PlanTaken();
            foreach (var g in own)
                if (now != null && Exists(g) && !Same(g, now)) Cfg("/delete " + g);
            bool left = own.Any(Exists);
            said = !back ? "Windows не вернула прежнюю схему питания. Попробуй ещё раз или выбери её сам: «Панель управления» → «Электропитание»."
                 : left ? "Прежняя схема питания включена, но схему «Игровой оптимизатор» Windows удалить не дала."
                 : chosen ? "Схема «Игровой оптимизатор» удалена. Включена другая схема питания — её не трогал."
                 : "Схема питания возвращена, схема «Игровой оптимизатор» удалена.";
            return back && !left;
        }
    }
}
