using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace VrOptimizer
{
    // Steam и SteamVR: где лежат, запущены ли
    static class Vr
    {
        public static string SteamOverride;   // самопроверка: своя папка Steam

        public static string SteamPath()
        {
            if (SteamOverride != null) return SteamOverride;
            string steam = Reg.Get(@"HKCU:\Software\Valve\Steam", "SteamPath") as string;
            if (string.IsNullOrEmpty(steam)) steam = Reg.Get(@"HKLM:\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath") as string;
            if (string.IsNullOrEmpty(steam)) return null;
            steam = steam.Replace('/', '\\');
            return Directory.Exists(steam) ? steam : null;
        }

        // Папка одним видом: полный путь, «\» вместо «/» и без «\» на конце. У корня диска «\» остаётся: «D:» без неё — это не корень,
        // а папка, открытая на диске D последней
        public static string Folder(string dir)
        {
            string full = Path.GetFullPath(dir.EndsWith(":") ? dir + "\\" : dir).TrimEnd('\\');
            return full.EndsWith(":") ? full + "\\" : full;
        }

        // Лежит ли файл в этой папке или глубже
        public static bool Inside(string file, string dir)
        {
            return file.Length > dir.Length && file[dir.Length] == '\\' && file.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
        }

        // Куда папка ведёт на самом деле, если она или папка над ней — ссылка: игры переносят на другой диск, а на старом месте оставляют
        // ссылку. Путь запущенной программы Windows называет настоящий, без ссылок. null — ссылок нет или узнать не вышло
        public static string RealFolder(string dir)
        {
            try
            {
                string real = Cleanup.RealDir(dir);
                if (real == null) return null;
                real = Folder(real.StartsWith(@"\\?\UNC\") ? @"\\" + real.Substring(8) : real.StartsWith(@"\\?\") ? real.Substring(4) : real);
                return string.Equals(real, dir, StringComparison.OrdinalIgnoreCase) ? null : real;
            }
            catch { return null; }
        }

        public static List<string> SteamLibraries(string steam)
        {
            var libs = new List<string> { steam };
            string vdf = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
            try
            {
                if (File.Exists(vdf))
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf, Encoding.UTF8), "\"path\"\\s+\"([^\"]+)\""))
                        libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            }
            catch { }
            var good = new List<string>();
            foreach (string lib in libs)
            {
                try
                {
                    string full = Folder(lib);   // одну и ту же папку Steam записывает по-разному
                    if (Directory.Exists(full) && !good.Contains(full, StringComparer.OrdinalIgnoreCase)) good.Add(full);
                }
                catch { }   // испорченная запись не должна прятать остальные библиотеки
            }
            return good;
        }

        // Номера игр, которые сам Steam считает играми для шлема: этот список он держит для SteamVR. Без SteamVR файла нет
        public static HashSet<string> SteamVrApps(string steam)
        {
            var ids = new HashSet<string>();
            var apps = steam == null ? null : Val(ReadJson(Path.Combine(steam, @"config\steamapps.vrmanifest")), "applications") as IEnumerable;
            if (apps != null)
                foreach (object app in apps)
                {
                    var m = Regex.Match(Val(app, "app_key") as string ?? "", @"^steam\.app\.(\d+)$");
                    if (m.Success) ids.Add(m.Groups[1].Value);
                }
            return ids;
        }

        public static string SteamVrDir()
        {
            string steam = SteamPath();
            if (steam == null) return null;
            foreach (var lib in SteamLibraries(steam))
            {
                string d = Path.Combine(lib, @"steamapps\common\SteamVR");
                if (Directory.Exists(d)) return d;
            }
            return null;
        }

        public static string SettingsOverride;   // самопроверка: копия файла настроек во временной папке

        public static string VrSettingsPath()
        {
            if (SettingsOverride != null) return SettingsOverride;
            string steam = SteamPath();
            return steam == null ? null : Path.Combine(steam, @"config\steamvr.vrsettings");
        }

        public static bool SteamVrRunning() { return Util.Running("vrserver", "vrmonitor", "vrcompositor", "vrdashboard"); }

        // Идёт ли VR прямо сейчас: работает SteamVR или открыт домик Meta Link (OculusDash). Служба Meta (OVRServer_x64) и стример
        // Virtual Desktop сюда не входят: они запускаются вместе с Windows и работают, даже когда шлем лежит на полке
        public static bool InVr() { return InVr(n => Util.Running(n)); }
        public static bool InVr(Func<string, bool> running) { return running("vrserver") || running("vrcompositor") || running("OculusDash"); }

        public static string MetaBase()
        {
            foreach (var b in new[] {
                Environment.GetEnvironmentVariable("OculusBase"),
                Environment.GetEnvironmentVariable("OculusBase", EnvironmentVariableTarget.Machine),
                Reg.Get(@"HKLM:\SOFTWARE\WOW6432Node\Oculus VR, LLC\Oculus", "Base") as string,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Meta Horizon"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Oculus") })
                if (!string.IsNullOrEmpty(b) && File.Exists(Path.Combine(b, @"Support\oculus-runtime\OVRServer_x64.exe"))) return b.TrimEnd('\\');
            return null;
        }

        public static string VirtualDesktopDir()
        {
            string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Virtual Desktop Streamer");
            return File.Exists(Path.Combine(d, "VirtualDesktop.Streamer.exe")) ? d : null;
        }

        // JSON-файл (настройки SteamVR, данные Meta) → словари и массивы
        public static object ReadJson(string path)
        {
            try
            {
                if (path == null || !File.Exists(path)) return null;
                string text;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8)) text = sr.ReadToEnd();
                return new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 }.DeserializeObject(text);
            }
            catch { return null; }
        }

        public static IDictionary<string, object> Obj(object o, string key)
        {
            var d = o as IDictionary<string, object>;
            object v;
            return d != null && d.TryGetValue(key, out v) ? v as IDictionary<string, object> : null;
        }

        public static object Val(object o, string key)
        {
            var d = o as IDictionary<string, object>;
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }
    }

    // Какой VR-шлем у человека: по данным Meta Horizon Link, SteamVR и подключённым USB-устройствам
    class Headset
    {
        public bool Found;
        public string Family = "", Name = "", Model = "", Panel = "";
        public int ResW, ResH;
        public int[] Rates = new int[0];
        public string Connection = "", Driver = "";
        public bool WiFi, CableNow;
        public double HzNow = double.NaN;
        public DateTime Seen = DateTime.MinValue;
        public int BatteryL = -1, BatteryR = -1;
        public string Firmware;
        public List<string> Sources = new List<string>();
        public List<string> Controllers = new List<string>();

        class Spec { public string Name, Panel; public int W, H; public int[] Hz; }
        static readonly Dictionary<string, Spec> Specs = new Dictionary<string, Spec> {
            { "quest1",   new Spec { Name = "Meta Quest",       W = 1440, H = 1600, Hz = new[] { 72 },                Panel = "OLED" } },
            { "quest2",   new Spec { Name = "Meta Quest 2",     W = 1832, H = 1920, Hz = new[] { 72, 80, 90, 120 },   Panel = "LCD" } },
            { "quest3",   new Spec { Name = "Meta Quest 3",     W = 2064, H = 2208, Hz = new[] { 72, 80, 90, 120 },   Panel = "LCD, линзы pancake" } },
            { "quest3s",  new Spec { Name = "Meta Quest 3S",    W = 1832, H = 1920, Hz = new[] { 72, 80, 90, 120 },   Panel = "LCD" } },
            { "questpro", new Spec { Name = "Meta Quest Pro",   W = 1800, H = 1920, Hz = new[] { 72, 90 },            Panel = "LCD с локальным затемнением, линзы pancake" } },
            { "index",    new Spec { Name = "Valve Index",      W = 1440, H = 1600, Hz = new[] { 80, 90, 120, 144 },  Panel = "LCD" } },
            { "vive",     new Spec { Name = "HTC Vive",         W = 1080, H = 1200, Hz = new[] { 90 },                Panel = "OLED" } },
            { "vivepro",  new Spec { Name = "HTC Vive Pro",     W = 1440, H = 1600, Hz = new[] { 90 },                Panel = "OLED" } },
            { "vivepro2", new Spec { Name = "HTC Vive Pro 2",   W = 2448, H = 2448, Hz = new[] { 90, 120 },           Panel = "LCD" } },
            { "pico4",    new Spec { Name = "Pico 4",           W = 2160, H = 2160, Hz = new[] { 72, 90 },            Panel = "LCD, линзы pancake" } },
            { "reverb",   new Spec { Name = "HP Reverb G2",     W = 2160, H = 2160, Hz = new[] { 90 },                Panel = "LCD" } },
            { "beyond",   new Spec { Name = "Bigscreen Beyond", W = 2560, H = 2560, Hz = new[] { 75, 90 },            Panel = "micro-OLED" } }
        };

        // Название модели (из SteamVR, Meta или внутреннее кодовое имя) → семейство
        public static string FamilyOf(string model)
        {
            string m = Regex.Replace((model ?? "").ToLowerInvariant(), @"[\s_\-]", "");
            if (m.Length == 0) return "";
            if (m.Contains("quest3s") || m.Contains("panther")) return "quest3s";
            if (m.Contains("quest3") || m.Contains("eureka")) return "quest3";
            if (m.Contains("questpro") || m.Contains("seacliff")) return "questpro";
            if (m.Contains("quest2") || m.Contains("hollywood")) return "quest2";
            if (m.Contains("quest") || m.Contains("monterey")) return "quest1";
            if (m.Contains("index")) return "index";
            if (m.Contains("vivepro2")) return "vivepro2";
            if (m.Contains("vivepro")) return "vivepro";
            if (Regex.IsMatch(m, "vive(cosmos|focus|xrelite|flow)")) return "other";   // другие экраны: данные самого первого Vive им не подходят
            if (m.Contains("vive")) return "vive";
            if (m.Contains("pico4")) return "pico4";
            if (m.Contains("reverb")) return "reverb";
            if (m.Contains("beyond")) return "beyond";
            return "other";
        }

        public bool IsMeta { get { return Family.StartsWith("quest"); } }
        public string RatesText { get { return Rates.Length == 0 ? "" : string.Join("/", Rates.Select(r => r.ToString())) + " Гц"; } }

        void ApplyFamily(string fam, string model)
        {
            Family = fam;
            Model = model ?? "";
            Spec s;
            if (Specs.TryGetValue(fam, out s)) { Name = s.Name; ResW = s.W; ResH = s.H; Rates = s.Hz; Panel = s.Panel; }
            else Name = string.IsNullOrEmpty(model) ? "VR-шлем" : model;
            Found = true;
        }

        // Модель шлема из журнала SteamVR. Туда же пишутся контроллеры, датчики и руки без контроллеров (Steam Link: «VRLink Hand Tracker (Left Hand)»)
        public static string ModelFromLog(string log, List<string> controllers)
        {
            string model = null;
            foreach (Match m in Regex.Matches(log, @"Model ?Number:? (.+?)\s*$", RegexOptions.Multiline))
            {
                string v = m.Groups[1].Value.Trim();
                int cut = v.IndexOf(", Serial", StringComparison.Ordinal);
                if (cut > 0) v = v.Substring(0, cut);
                if (Regex.IsMatch(v, "Controller|Knuckles")) { if (!controllers.Contains(v)) controllers.Add(v); }
                else if (v.Length > 0 && !Regex.IsMatch(v, "Tracker|Base ?Station|Lighthouse", RegexOptions.IgnoreCase)) model = v;
            }
            return model;
        }

        public static string MetaCachePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Oculus\DeviceCache.json"); } }

        public static Headset Detect()
        {
            var h = new Headset();
            // --- Meta Horizon Link: %LOCALAPPDATA%\Oculus\DeviceCache.json (шлем, Air Link или кабель, батарея контроллеров)
            string metaFam = null; DateTime metaSeen = DateTime.MinValue; bool metaAir = false, metaConnected = false;
            var cache = Vr.Val(Vr.ReadJson(MetaCachePath), "devices") as object[];
            if (cache != null)
            {
                IDictionary<string, object> hmd = null; long best = -1;
                foreach (var o in cache)
                {
                    var d = o as IDictionary<string, object>;
                    if (d == null || Util.S(Vr.Val(d, "type")) != "headset") continue;
                    long seen = 0; try { seen = Convert.ToInt64(Vr.Val(d, "lastSeenAt") ?? 0); } catch { }
                    if (seen > best) { best = seen; hmd = d; }
                }
                if (hmd != null)
                {
                    metaFam = FamilyOf(Util.S(Vr.Val(hmd, "subtype")));
                    if (best > 0) metaSeen = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(best).ToLocalTime();
                    metaAir = Vr.Val(hmd, "isUsingAirLink") is bool && (bool)Vr.Val(hmd, "isUsingAirLink");
                    metaConnected = Util.S(Vr.Val(hmd, "connectionState")) == "connected";
                    string fw = Util.S(Vr.Val(Vr.Val(hmd, "firmware"), "versionState"));
                    h.Firmware = fw == "latest" ? "последняя" : fw == "" || fw == "unknown" ? null : fw;
                    // заряд контроллеров — только если Meta видела их недавно (старый заряд только запутает)
                    if (DateTime.Now - metaSeen < TimeSpan.FromHours(12))
                    foreach (var o in cache)
                    {
                        var d = o as IDictionary<string, object>;
                        if (d == null || Util.S(Vr.Val(d, "type")) != "controller") continue;
                        object b = Vr.Val(d, "batteryState");
                        if (!(b is int)) continue;
                        string sub = Util.S(Vr.Val(d, "subtype"));
                        if (sub.StartsWith("l")) h.BatteryL = (int)b; else if (sub.StartsWith("r")) h.BatteryR = (int)b;
                    }
                    h.Sources.Add("Meta Horizon Link");
                }
            }

            // --- SteamVR: последний известный шлем (настройки) и журнал последнего запуска (модель, частота, драйвер)
            string steamModel = null, steamDriver = null; DateTime steamSeen = DateTime.MinValue;
            string vs = Vr.VrSettingsPath();
            var last = Vr.Obj(Vr.ReadJson(vs), "LastKnown");
            if (last != null)
            {
                steamModel = Util.S(Vr.Val(last, "HMDModel"));
                steamDriver = Util.S(Vr.Val(last, "ActualHMDDriver"));
            }
            string log = vs == null ? null : Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(vs)), @"logs\vrserver.txt");
            if (log != null && File.Exists(log))
            {
                try
                {
                    steamSeen = File.GetLastWriteTime(log);
                    string text;
                    using (var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (fs.Length > 4 * 1024 * 1024) fs.Seek(-4 * 1024 * 1024, SeekOrigin.End);   // хватит конца журнала
                        using (var sr = new StreamReader(fs, Encoding.UTF8)) text = sr.ReadToEnd();
                    }
                    steamModel = ModelFromLog(text, h.Controllers) ?? steamModel;
                    var hz = Regex.Matches(text, @"Display Frequency: ([\d.]+)");
                    if (hz.Count > 0) h.HzNow = double.Parse(hz[hz.Count - 1].Groups[1].Value, CultureInfo.InvariantCulture);
                    var act = Regex.Matches(text, @"Active HMD set to ([A-Za-z0-9_]+)\.");
                    if (act.Count > 0) steamDriver = act[act.Count - 1].Groups[1].Value;
                }
                catch { }
            }
            if (!string.IsNullOrEmpty(steamModel)) h.Sources.Add("SteamVR");

            // --- Кабель: устройство Meta (VID 2833) подключено по USB прямо сейчас
            try { h.CableNow = Util.Wmi("SELECT PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB%VID_2833%'").Count > 0; } catch { }

            // Что свежее — то и главное
            bool steamFresher = !string.IsNullOrEmpty(steamModel) && (metaFam == null || steamSeen >= metaSeen);
            if (steamFresher) { h.ApplyFamily(FamilyOf(steamModel), steamModel); h.Seen = steamSeen; h.Driver = steamDriver ?? ""; }
            else if (metaFam != null) { h.ApplyFamily(metaFam, null); h.Seen = metaSeen; h.Driver = "oculus"; }
            if (!h.Found) return h;

            string drv = h.Driver.ToLowerInvariant();
            if (drv == "vrlink") { h.Connection = "Steam Link (Wi-Fi)"; h.WiFi = true; }
            else if (drv.Contains("virtualdesktop")) { h.Connection = "Virtual Desktop (Wi-Fi)"; h.WiFi = true; }
            else if (drv.Contains("alvr")) { h.Connection = "ALVR (Wi-Fi)"; h.WiFi = true; }
            else if (drv == "lighthouse") h.Connection = "SteamVR (базовые станции)";
            else if (drv == "oculus" || h.IsMeta)
            {
                if (h.CableNow) h.Connection = "Link (кабель)";
                else if (metaAir) { h.Connection = "Air Link (Wi-Fi)"; h.WiFi = true; }
                else h.Connection = "Link (кабель)";
            }
            if (metaConnected && !h.Sources.Contains("Meta Horizon Link")) h.Sources.Add("Meta Horizon Link");
            return h;
        }
    }

    // Рисунок шлема (свой, упрощённый — без чужих фотографий): вид спереди
    static class HeadsetArt
    {
        static GraphicsPath Round(RectangleF r, float rad) { return Theme.Round(r, rad); }

        public static Bitmap Draw(string family, int w, int h, bool dim)
        {
            var bmp = new Bitmap(w, h);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                float s = Math.Min(w / 220f, h / 140f);
                g.TranslateTransform((w - 220 * s) / 2, (h - 140 * s) / 2);
                g.ScaleTransform(s, s);

                bool dark = family == "questpro" || family == "index" || family.StartsWith("vive") || family == "beyond" || family == "reverb";
                Color body = dark ? Color.FromArgb(0x3A, 0x3D, 0x42) : Color.FromArgb(0xF1, 0xF2, 0xF4);
                Color edge = dark ? Color.FromArgb(0x22, 0x24, 0x28) : Color.FromArgb(0xC4, 0xC8, 0xCE);
                Color dot = dark ? Color.FromArgb(0x9A, 0xA3, 0xAE) : Color.FromArgb(0x2B, 0x2E, 0x33);
                if (family == "") { body = Color.FromArgb(0x5A, 0x5E, 0x66); edge = Color.FromArgb(0x44, 0x47, 0x4D); dot = Color.FromArgb(0x80, 0x85, 0x8C); }

                // ремешок
                using (var strap = new SolidBrush(Color.FromArgb(0x55, 0x59, 0x60)))
                {
                    g.FillPath(strap, Round(new RectangleF(2, 52, 30, 26), 9));
                    g.FillPath(strap, Round(new RectangleF(188, 52, 30, 26), 9));
                }
                // корпус
                var rect = family == "index" ? new RectangleF(22, 22, 176, 98) : new RectangleF(20, 26, 180, 90);
                float rad = family == "index" ? 16 : family == "quest3" || family == "quest3s" ? 30 : 38;
                using (var p = Round(rect, rad))
                {
                    using (var b = new LinearGradientBrush(new PointF(0, rect.Top), new PointF(0, rect.Bottom), Theme.Blend(body, Color.White, dark ? 0.12f : 0.4f), Theme.Blend(body, Color.Black, 0.12f)))
                        g.FillPath(b, p);
                    using (var pen = new Pen(edge, 2)) g.DrawPath(pen, p);
                }
                using (var dB = new SolidBrush(dot))
                {
                    switch (family)
                    {
                        case "quest2":
                        case "quest1":
                            foreach (var c in new[] { new PointF(42, 44), new PointF(178, 44), new PointF(42, 98), new PointF(178, 98) }) g.FillEllipse(dB, c.X - 5, c.Y - 5, 10, 10);
                            break;
                        case "quest3":
                            g.FillPath(dB, Round(new RectangleF(40, 46, 22, 50), 11));
                            g.FillPath(dB, Round(new RectangleF(103, 50, 14, 42), 7));
                            g.FillPath(dB, Round(new RectangleF(158, 46, 22, 50), 11));
                            break;
                        case "quest3s":
                            foreach (var x0 in new[] { 52f, 168f })
                                foreach (var c in new[] { new PointF(x0 - 9, 60), new PointF(x0 + 9, 60), new PointF(x0, 78) }) g.FillEllipse(dB, c.X - 6, c.Y - 6, 12, 12);
                            break;
                        case "questpro":
                            using (var visor = new SolidBrush(Color.FromArgb(0x14, 0x15, 0x18))) g.FillPath(visor, Round(new RectangleF(30, 36, 160, 66), 30));
                            foreach (var c in new[] { new PointF(48, 52), new PointF(172, 52), new PointF(110, 44) }) g.FillEllipse(dB, c.X - 4, c.Y - 4, 8, 8);
                            break;
                        case "index":
                            using (var plate = new SolidBrush(Color.FromArgb(0x2A, 0x2C, 0x30))) g.FillPath(plate, Round(new RectangleF(36, 54, 148, 56), 12));
                            using (var lens = new SolidBrush(Color.FromArgb(0x1E, 0x3A, 0x5F)))
                            {
                                g.FillEllipse(lens, 66, 30, 18, 18); g.FillEllipse(lens, 136, 30, 18, 18);
                            }
                            break;
                        case "vive":
                        case "vivepro":
                        case "vivepro2":
                            for (int yy = 0; yy < 3; yy++)
                                for (int xx = 0; xx < 7; xx++) g.FillEllipse(dB, 44 + xx * 22 - 4 + (yy % 2) * 11, 46 + yy * 20 - 4, 8, 8);
                            break;
                        default:
                            g.FillEllipse(dB, 62, 62, 12, 12); g.FillEllipse(dB, 146, 62, 12, 12);
                            break;
                    }
                }
                if (dim)
                    using (var veil = new SolidBrush(Color.FromArgb(110, Theme.Card))) g.FillRectangle(veil, -10, -10, 240, 160);
            }
            return bmp;
        }
    }

    // OpenXR: через какую программу VR-игры попадают в шлем (SteamVR, Meta Horizon Link, Virtual Desktop…)
    static class OpenXr
    {
        public const string KeyPath = @"HKLM:\SOFTWARE\Khronos\OpenXR\1";

        public class Runtime { public string Path, Name; }

        public static string Active() { return Reg.Get(KeyPath, "ActiveRuntime") as string; }

        public static string FriendlyName(string json)
        {
            string raw = Util.S(Vr.Val(Vr.Val(Vr.ReadJson(json), "runtime"), "name"));
            string file = System.IO.Path.GetFileName(json ?? "").ToLowerInvariant(), all = (raw + " " + file).ToLowerInvariant();
            if (all.Contains("steamvr") || file.StartsWith("steamxr")) return "SteamVR";
            if (all.Contains("oculus") || all.Contains("meta")) return "Meta Horizon Link";
            if (all.Contains("virtualdesktop") || all.Contains("virtual desktop") || all.Contains("vdxr")) return "Virtual Desktop (VDXR)";
            if (all.Contains("mixedreality") || all.Contains("mixed reality")) return "Windows Mixed Reality";
            if (all.Contains("pimax")) return "Pimax";
            if (all.Contains("varjo")) return "Varjo";
            if (all.Contains("wivrn")) return "WiVRn";
            return raw.Length > 0 ? raw : System.IO.Path.GetFileNameWithoutExtension(json);
        }

        // Все известные способы: зарегистрированные в Windows и стандартные места SteamVR, Meta и Windows MR
        public static List<Runtime> Runtimes()
        {
            var paths = new List<string>();
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Khronos\OpenXR\1\AvailableRuntimes"))
                    if (k != null) paths.AddRange(k.GetValueNames());
            }
            catch { }
            string act = Active();
            if (!string.IsNullOrEmpty(act)) paths.Add(act);
            string svr = Vr.SteamVrDir();
            if (svr != null) paths.Add(System.IO.Path.Combine(svr, "steamxr_win64.json"));
            string meta = Vr.MetaBase();
            if (meta != null) paths.Add(System.IO.Path.Combine(meta, @"Support\oculus-runtime\oculus_openxr_64.json"));
            paths.Add(System.IO.Path.Combine(Environment.SystemDirectory, "MixedRealityRuntime.json"));
            var list = new List<Runtime>();
            foreach (var p in paths.Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!p.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || !File.Exists(p)) continue;
                if (Vr.Val(Vr.ReadJson(p), "runtime") == null) continue;   // не описание OpenXR
                list.Add(new Runtime { Path = p, Name = FriendlyName(p) });
            }
            // одинаковые имена (две копии SteamVR) — показываем путь
            foreach (var g in list.GroupBy(r => r.Name).Where(g => g.Count() > 1))
                foreach (var r in g) r.Name += " (" + System.IO.Path.GetDirectoryName(r.Path) + ")";
            return list;
        }

        // Возвращать можно только на настоящий файл OpenXR из известных мест (файл копии лежит в папке, куда пишут обычные программы)
        public static bool IsKnownRuntime(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return Runtimes().Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        }

        public static string Set(string path)
        {
            if (!Util.IsAdmin()) return "Нужны права администратора: перезапусти программу и нажми «Да».";
            if (!IsKnownRuntime(path)) return "Это не описание OpenXR — пропущено.";
            var b = Backup.Load();
            string no = null;
            if (!b.Ready(t => no = t)) return no;
            b.SetReg(KeyPath, "ActiveRuntime", path, RegistryValueKind.String, "openxr", "OpenXR: прежний способ запуска VR-игр");
            return null;
        }
    }

    // Настройки SteamVR (steamvr.vrsettings): готовые наборы под шлем и видеокарту, с возвратом как было
    static class SteamVrSettings
    {
        public static readonly string[] Presets = { "smooth", "balanced", "quality" };
        public static readonly string[] PresetNames = { "Плавность", "Баланс", "Качество" };
        static readonly string[] OurKeys = { "supersampleManualOverride", "supersampleScale", "preferredRefreshRate", "motionSmoothing", "enableHomeApp" };
        static string BackupPath { get { return Path.Combine(Backup.DirPath, "steamvr-backup.json"); } }

        public static Dictionary<string, object> Load()
        {
            return Vr.ReadJson(Vr.VrSettingsPath()) as Dictionary<string, object>;
        }

        public static IDictionary<string, object> Section(Dictionary<string, object> all) { return Vr.Obj(all, "steamvr"); }

        // Сколько тянет видеокарта по замеру самого SteamVR (1.5 = 150 %); нет замера — по классу компьютера
        public static double Recommended(Dictionary<string, object> all, int tierLevel)
        {
            try
            {
                object v = Vr.Val(Vr.Obj(all, "GpuSpeed"), "gpuSpeedRenderTargetScale");
                if (v != null) { double d = Convert.ToDouble(v, CultureInfo.InvariantCulture); if (d > 0.2 && d < 5) return d; }
            }
            catch { }
            return tierLevel >= 3 ? 1.6 : tierLevel == 2 ? 1.3 : tierLevel == 1 ? 1.0 : 0.8;
        }

        public static string RecommendedPreset(double r) { return r >= 1.3 ? "quality" : r >= 0.9 ? "balanced" : "smooth"; }

        static bool SteamControlsHz(Headset hs)
        {
            string d = hs == null ? "" : hs.Driver.ToLowerInvariant();
            return d == "vrlink" || d == "lighthouse";
        }

        public static int PickHz(Headset hs, int want)
        {
            int[] rates = hs != null && hs.Rates.Length > 0 ? hs.Rates : new[] { 90 };
            if (rates.Contains(want)) return want;
            var lower = rates.Where(r => r <= want).ToList();
            return lower.Count > 0 ? lower.Max() : rates.Min();
        }

        // Что поменять для набора: ключ раздела "steamvr" → значение
        public static List<KeyValuePair<string, object>> Plan(string preset, Headset hs, double r)
        {
            var p = new List<KeyValuePair<string, object>>();
            Action<string, object> add = (k, v) => p.Add(new KeyValuePair<string, object>(k, v));
            if (preset == "smooth") { add("supersampleManualOverride", true); add("supersampleScale", Math.Round(Math.Max(0.5, Math.Min(1.0, r) * 0.8) * 20) / 20); }
            else if (preset == "quality") { add("supersampleManualOverride", true); add("supersampleScale", Math.Round(Math.Max(1.0, Math.Min(2.0, r)) * 20) / 20); }
            else add("supersampleManualOverride", false);
            if (SteamControlsHz(hs)) add("preferredRefreshRate", PickHz(hs, preset == "smooth" ? 80 : 90));
            add("motionSmoothing", true);
            add("enableHomeApp", false);
            return p;
        }

        public static string Describe(KeyValuePair<string, object> kv)
        {
            switch (kv.Key)
            {
                case "supersampleManualOverride": return (bool)kv.Value ? null : "Разрешение рендеринга — авто (SteamVR подбирает сам под видеокарту)";
                case "supersampleScale": return Lang.F("Разрешение рендеринга — {0}% (вручную)", Math.Round(Convert.ToDouble(kv.Value) * 100));
                case "preferredRefreshRate": return Lang.F("Частота шлема — {0} Гц", kv.Value);
                case "motionSmoothing": return "Motion Smoothing — вкл (если игра не успевает, SteamVR дорисует кадр вместо рывка)";
                case "enableHomeApp": return "SteamVR Home — выкл (меньше нагрузки, вместо дома — простое меню)";
            }
            return kv.Key;
        }

        // Сейчас в SteamVR
        public static string Current(Dictionary<string, object> all)
        {
            var s = Section(all);
            if (s == null) return Lang.T("настройки по умолчанию");
            var parts = new List<string>();
            bool manual = Vr.Val(s, "supersampleManualOverride") is bool && (bool)Vr.Val(s, "supersampleManualOverride");
            object sc = Vr.Val(s, "supersampleScale");
            if (manual && sc != null) parts.Add(Lang.F("разрешение {0}% (вручную)", Math.Round(Convert.ToDouble(sc, CultureInfo.InvariantCulture) * 100)));
            else parts.Add("разрешение — авто");
            object hz = Vr.Val(s, "preferredRefreshRate");
            if (hz != null) parts.Add(Lang.F("{0} Гц", hz));
            object ms = Vr.Val(s, "motionSmoothing");
            parts.Add("Motion Smoothing " + (ms is bool && !(bool)ms ? "выкл" : "вкл"));
            object home = Vr.Val(s, "enableHomeApp");
            parts.Add("SteamVR Home " + (home is bool && !(bool)home ? "выкл" : "вкл"));
            return string.Join(" · ", parts.Select(x => Lang.T(x)));
        }

        // Применить набор. SteamVR должен быть закрыт: при выходе он перезаписывает файл своими значениями.
        public static string Apply(List<KeyValuePair<string, object>> plan)
        {
            string path = Vr.VrSettingsPath();
            if (path == null || !File.Exists(path)) return "Файл настроек SteamVR не найден — запусти SteamVR хотя бы один раз.";
            if (Vr.SteamVrRunning()) return "Закрой SteamVR и нажми ещё раз: при выходе он перезаписывает настройки своими.";
            var all = Load();
            if (all == null) return "Не получилось прочитать настройки SteamVR.";
            var s = Section(all) as Dictionary<string, object>;
            if (s == null) { s = new Dictionary<string, object>(); all["steamvr"] = s; }

            // запоминаем прежние значения (один раз — то, что было до программы)
            var bak = Vr.ReadJson(BackupPath) as Dictionary<string, object> ?? new Dictionary<string, object>();
            foreach (var kv in plan)
                if (!bak.ContainsKey(kv.Key))
                {
                    object old;
                    bool had = s.TryGetValue(kv.Key, out old);
                    bak[kv.Key] = new Dictionary<string, object> { { "Existed", had }, { "Value", had ? old : null } };
                }
            Util.WriteAllTextSafe(BackupPath, new JavaScriptSerializer().Serialize(bak));
            foreach (var kv in plan) s[kv.Key] = kv.Value;
            Util.WriteAllTextSafe(path, Json.Write(all));
            return null;
        }

        public static bool HasBackup { get { return File.Exists(BackupPath); } }

        public static string Restore()
        {
            var bak = Vr.ReadJson(BackupPath) as Dictionary<string, object>;
            if (bak == null) return null;
            string path = Vr.VrSettingsPath();
            if (path == null || !File.Exists(path)) { try { File.Delete(BackupPath); } catch { } return null; }
            if (Vr.SteamVrRunning()) return "SteamVR открыт — закрой его и верни ещё раз.";
            var all = Load();
            if (all == null) return "Не получилось прочитать настройки SteamVR.";
            var s = Section(all) as Dictionary<string, object>;
            if (s == null) { s = new Dictionary<string, object>(); all["steamvr"] = s; }
            foreach (var kv in bak)
            {
                if (!OurKeys.Contains(kv.Key)) continue;   // только то, что программа сама меняет
                var e = kv.Value as IDictionary<string, object>;
                if (e == null) continue;
                bool had = Vr.Val(e, "Existed") is bool && (bool)Vr.Val(e, "Existed");
                object v = Vr.Val(e, "Value");
                if (!had) s.Remove(kv.Key);
                else if (v is bool || v is int || v is long || v is decimal || v is double) s[kv.Key] = v;
            }
            Util.WriteAllTextSafe(path, Json.Write(all));
            try { File.Delete(BackupPath); } catch { }
            return null;
        }
    }

    // Запись JSON так же, как его пишет SteamVR (отступ 3 пробела), — файл остаётся привычным
    static class Json
    {
        public static string Write(object o)
        {
            var sb = new StringBuilder();
            Val(sb, o, 0);
            sb.Append('\n');
            return sb.ToString();
        }

        static void Val(StringBuilder sb, object o, int depth)
        {
            var d = o as IDictionary<string, object>;
            if (d != null)
            {
                if (d.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                int i = 0;
                foreach (var kv in d)
                {
                    sb.Append(' ', (depth + 1) * 3); Str(sb, kv.Key); sb.Append(" : ");
                    Val(sb, kv.Value, depth + 1);
                    if (++i < d.Count) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(' ', depth * 3).Append('}');
                return;
            }
            if (o == null) { sb.Append("null"); return; }
            if (o is string) { Str(sb, (string)o); return; }
            if (o is bool) { sb.Append((bool)o ? "true" : "false"); return; }
            if (o is double) { sb.Append(((double)o).ToString("R", CultureInfo.InvariantCulture)); return; }
            if (o is float) { sb.Append(((float)o).ToString("R", CultureInfo.InvariantCulture)); return; }
            if (o is decimal || o is int || o is long) { sb.Append(Convert.ToString(o, CultureInfo.InvariantCulture)); return; }
            var e = o as IEnumerable;
            if (e != null)
            {
                var items = e.Cast<object>().ToList();
                if (items.Count == 0) { sb.Append("[]"); return; }
                sb.Append("[\n");
                for (int i = 0; i < items.Count; i++)
                {
                    sb.Append(' ', (depth + 1) * 3);
                    Val(sb, items[i], depth + 1);
                    if (i < items.Count - 1) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(' ', depth * 3).Append(']');
                return;
            }
            Str(sb, Convert.ToString(o, CultureInfo.InvariantCulture));
        }

        static void Str(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    // «Подробнее о VR»: всё, что видно в SteamVR, Meta Horizon Link и Virtual Desktop — ничего не меняет
    static class VrInfo
    {
        public static void Show(Headset hs)
        {
            if (hs == null) hs = Headset.Detect();
            Log.Head(hs.Found ? "Шлем: " + hs.Name : "Шлем не найден");
            if (hs.Found)
            {
                if (hs.ResW > 0) Log.Info(Lang.F("Экран: {0}×{1} на каждый глаз", hs.ResW, hs.ResH) + " · " + hs.RatesText + (hs.Panel.Length > 0 ? " · " + hs.Panel : ""));
                if (hs.Connection.Length > 0) Log.Info("Подключение: " + hs.Connection + (double.IsNaN(hs.HzNow) ? "" : " · " + Lang.F("в последний раз {0} Гц", Math.Round(hs.HzNow))));
                if (hs.BatteryL >= 0 || hs.BatteryR >= 0)
                    Log.Info(Lang.F("Заряд контроллеров (по данным Meta): левый {0}%, правый {1}%", hs.BatteryL >= 0 ? hs.BatteryL.ToString() : "—", hs.BatteryR >= 0 ? hs.BatteryR.ToString() : "—"));
                if (hs.Firmware != null) Log.Info("Прошивка шлема: " + hs.Firmware);
                if (hs.Seen > DateTime.MinValue) Log.Dim(Lang.F("Последний раз виден: {0}", hs.Seen.ToString("dd.MM HH:mm")) + " · " + Lang.T("данные:") + " " + string.Join(", ", hs.Sources));
            }
            else Log.Info("Подключи шлем и запусти SteamVR или Meta Horizon Link — программа узнает его по их данным.");

            // SteamVR
            string svr = Vr.SteamVrDir();
            Log.Head("SteamVR");
            if (svr == null) Log.Dim("Не установлен.");
            else
            {
                var all = SteamVrSettings.Load();
                var s = SteamVrSettings.Section(all);
                string ver = Util.S(Vr.Val(s, "lastVersionNotice"));
                Log.Info("Установлен" + (ver.Length > 0 ? ", версия " + ver : "") + (Vr.SteamVrRunning() ? " · сейчас запущен" : ""));
                Log.Info("Сейчас: " + SteamVrSettings.Current(all));
                var gs = Vr.Obj(all, "GpuSpeed");
                if (gs != null && Vr.Val(gs, "gpuSpeedRenderTargetScale") != null)
                    Log.Info(Lang.F("Замер SteamVR: видеокарта {0} тянет разрешение до {1}%", Util.S(Vr.Val(gs, "gpuSpeedVendor")),
                        Math.Round(Convert.ToDouble(Vr.Val(gs, "gpuSpeedRenderTargetScale"), CultureInfo.InvariantCulture) * 100)));
                object mirror = Vr.Val(s, "showMirrorView");
                if (mirror is bool) Log.Info("Окно-зеркало на мониторе: " + ((bool)mirror ? "вкл" : "выкл"));
                if (hs.Controllers.Count > 0) Log.Info("Контроллеры в последнем запуске: " + string.Join(", ", hs.Controllers));
            }

            // Meta Horizon Link
            string meta = Vr.MetaBase();
            Log.Head("Meta Horizon Link");
            if (meta == null) Log.Dim("Не установлен.");
            else
            {
                Log.Info("Установлен: " + meta + (Util.Running("OVRServer_x64") ? " · сейчас запущен" : ""));
                if (hs.IsMeta) Log.Tip("Частота и разрешение для Link и Air Link — в приложении Meta Horizon Link: «Устройства» → шлем → «Настройки графики».");
            }

            // Virtual Desktop
            Log.Head("Virtual Desktop");
            Log.Info(Vr.VirtualDesktopDir() != null ? "Установлен (Streamer)" + (Util.Running("VirtualDesktop.Streamer") ? " · сейчас запущен" : "") : "Не установлен.");

            // OpenXR
            Log.Head("OpenXR");
            string act = OpenXr.Active();
            Log.Info(string.IsNullOrEmpty(act) ? "Не выбран — VR-игры на OpenXR не запустятся." : "VR-игры на OpenXR запускаются через: " + OpenXr.FriendlyName(act));
        }

        // Советы под шлем, подключение и компьютер
        public static void Recommend(Headset hs, PcTier tier, double r)
        {
            int lvl = tier != null ? tier.Level : 1;
            Log.Head(hs.Found ? "Настройки для " + hs.Name : "Настройки VR");
            string preset = SteamVrSettings.RecommendedPreset(r);
            int i = Array.IndexOf(SteamVrSettings.Presets, preset);
            Log.Info(Lang.F("SteamVR: набор «{0}» — видеокарта тянет разрешение примерно до {1}%.", Lang.T(SteamVrSettings.PresetNames[i]), Math.Round(r * 100)));
            if (!hs.Found) return;
            if (hs.IsMeta)
            {
                string hz = SteamVrSettings.PickHz(hs, lvl >= 2 ? 90 : lvl == 1 ? 80 : 72) + " Гц";   // первый Quest умеет только 72 Гц
                string res = lvl >= 3 ? "1.3–1.5×" : lvl == 2 ? "1.2×" : lvl == 1 ? "1.0×" : "0.8–0.9×";
                if (hs.Connection.StartsWith("Steam Link"))
                {
                    Log.Tip("Steam Link: частоту выбирает SteamVR (кнопка «Применить» ниже), качество потока — в меню Steam Link в шлеме («Авто» обычно лучше всего).");
                }
                else if (hs.Connection.StartsWith("Virtual Desktop"))
                {
                    Log.Tip("Virtual Desktop: в шлеме → Streaming → качество «" + (lvl >= 2 ? "Ultra" : "High") + "», частота " + hz + (hs.Family == "quest3" || hs.Family == "quest3s" ? ", кодек AV1" : ", кодек H.264+") + ".");
                }
                else
                {
                    Log.Tip(Lang.F("Meta Horizon Link → «Устройства» → «Настройки графики»: частота {0}, разрешение рендеринга {1}.", Lang.T(hz), res));
                    if (hs.WiFi) Log.Tip("Air Link: битрейт «Динамический», компьютер — кабелем к роутеру, роутер Wi-Fi 5/6 на 5 ГГц в той же комнате.");
                    else Log.Tip("Кабель Link: порт USB 3 прямо на компьютере (синий или с пометкой SS), без удлинителей и хабов.");
                }
                if (hs.Family == "quest2" && lvl <= 1) Log.Tip("Quest 2 на слабой видеокарте: 72 Гц стабильнее, чем 90 с рывками.");
            }
            else if (hs.Driver.ToLowerInvariant() == "lighthouse")
                Log.Tip("Базовые станции: держи их без прямого солнца и зеркал в комнате — трекинг не будет «прыгать».");
        }
    }
}
