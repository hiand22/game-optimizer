using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    class GameInfo
    {
        public string Name, Dir, Source;
        public string AppId;       // Steam: номер игры (для steam://rungameid)
        public string AppName;     // Epic: внутреннее имя (для запуска через лаунчер)
        public string LaunchExe;   // Epic: главный файл игры, относительно папки игры
        public string IconFile;    // Steam: значок из кэша Steam
        public bool IsVr;
        public string Kind;      // quality / fps / vr — подобрано автоматически
        public string Profile;   // auto / quality / fps / vr / off — выбор человека
        public string Effective { get { return Profile == null || Profile == "auto" ? Kind : Profile; } }
    }

    class PcTier
    {
        public int Level;        // 0 начальный … 3 топовый
        public string Name, Summary;
    }

    // Профили игр: подбор под железо и автоматическое включение при запуске игры
    static class Profiles
    {
        public static readonly Dictionary<string, string> KindNames = new Dictionary<string, string> {
            { "quality", "Качество" }, { "fps", "Максимум FPS" }, { "vr", "VR" }, { "off", "Выключен" }
        };

        static readonly string[] NotGames = {
            "Steamworks Common Redistributables", "SteamVR", "Wallpaper Engine", "Soundpad", "FPS Monitor", "DSX", "Proton",
            "Steam Linux Runtime", "Spacewar", "3DMark", "OBS Studio", "Blender", "Unreal Engine"
        };
        // Названия популярных игр по номеру в Steam — на случай, если Steam записал вместо названия «appid_…»
        static readonly Dictionary<string, string> KnownSteamNames = new Dictionary<string, string> {
            { "730", "Counter-Strike 2" }, { "570", "Dota 2" }, { "440", "Team Fortress 2" }, { "4000", "Garry's Mod" },
            { "546560", "Half-Life: Alyx" }, { "252490", "Rust" }, { "250820", "SteamVR" }, { "431960", "Wallpaper Engine" },
            { "228980", "Steamworks Common Redistributables" }, { "1172470", "Apex Legends" }, { "578080", "PUBG: BATTLEGROUNDS" },
            { "271590", "Grand Theft Auto V" }, { "1245620", "ELDEN RING" }, { "1091500", "Cyberpunk 2077" }, { "620980", "Beat Saber" },
            { "617830", "SUPERHOT VR" }, { "2357570", "Overwatch 2" }, { "1938090", "Call of Duty" }
        };
        static readonly string[] FpsGames = {
            "Counter-Strike", "Valorant", "Fortnite", "Apex", "Overwatch", "Rainbow Six", "PUBG", "Rust", "Multiplayer", "Warzone",
            "Marvel Rivals", "Deadlock", "The Finals", "Dota", "League of Legends", "Escape from Tarkov", "Battlefield", "Call of Duty",
            "ULTRAKILL", "DOOM", "Quake", "Rocket League"
        };

        // ---------- настройки (профили игр, автовключение)
        static string SettingsPath { get { return Path.Combine(Backup.DirPath, "profiles.json"); } }
        public static bool AutoEnabled;
        static string restorePlan;
        static Dictionary<string, string> chosen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static Dictionary<string, bool> vrCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public static void LoadSettings()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return;
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(SettingsPath, Encoding.UTF8));
                object v;
                if (d.TryGetValue("AutoEnabled", out v) && v is bool) AutoEnabled = (bool)v;
                if (d.TryGetValue("RestorePlan", out v)) restorePlan = Util.Guid(v as string);
                if (d.TryGetValue("Games", out v) && v is Dictionary<string, object>)
                    foreach (var kv in (Dictionary<string, object>)v) chosen[kv.Key] = kv.Value as string;
                if (d.TryGetValue("VrCache", out v) && v is Dictionary<string, object>)
                    foreach (var kv in (Dictionary<string, object>)v) if (kv.Value is bool) vrCache[kv.Key] = (bool)kv.Value;
            }
            catch { }
        }

        public static void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(Backup.DirPath);
                var d = new Dictionary<string, object> {
                    { "AutoEnabled", AutoEnabled }, { "RestorePlan", restorePlan },
                    { "Games", chosen.ToDictionary(k => k.Key, k => (object)k.Value) },
                    { "VrCache", vrCache.ToDictionary(k => k.Key, k => (object)k.Value) }
                };
                Util.WriteAllTextSafe(SettingsPath, new JavaScriptSerializer().Serialize(d));
            }
            catch { }
        }

        public static void SetChoice(string dir, string profile) { chosen[dir] = profile; }

        // Если прошлый раз программа закрылась посреди игры — вернуть схему питания
        public static void RecoverAfterCrash()
        {
            if (string.IsNullOrEmpty(restorePlan)) return;
            try { if (Power.Exists(restorePlan)) Util.Run("powercfg.exe", "/setactive " + restorePlan); } catch { }
            restorePlan = null;
            SaveSettings();
        }

        // ---------- класс ПК
        public static PcTier GetTier()
        {
            var gpus = Info.GetGpus();
            var main = gpus.Where(g => !g.Integrated && !g.Basic).OrderByDescending(g => g.VramGB).FirstOrDefault() ?? gpus.FirstOrDefault();
            double vram = main != null && !main.Integrated ? main.VramGB : 0;
            var cpu = Util.Wmi("SELECT NumberOfCores FROM Win32_Processor").FirstOrDefault();
            long cores = Util.L(Util.P(cpu, "NumberOfCores"));
            double ram = Util.L(Util.P(Util.Wmi("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault(), "TotalPhysicalMemory")) / 1073741824.0;
            int g1 = vram >= 15 ? 3 : vram >= 11 ? 2 : vram >= 7.5 ? 1 : 0;
            int c1 = cores >= 8 ? 3 : cores >= 6 ? 2 : cores >= 4 ? 1 : 0;
            int r1 = ram >= 30 ? 3 : ram >= 15 ? 2 : ram >= 7.5 ? 1 : 0;
            int level = Math.Min(g1, Math.Min(c1, r1));
            string[] names = { "Начальный", "Средний", "Высокий", "Топовый" };
            string gpuName = main != null ? Regex.Replace(main.Name, @"^(NVIDIA|AMD|Intel\(R\))\s+(GeForce\s+)?", "") : "без видеокарты";
            return new PcTier
            {
                Level = level,
                Name = names[level],
                Summary = string.Format("{0}{1} · {2} ядер · {3:0} ГБ ОЗУ", gpuName, vram > 0 ? string.Format(" ({0:0} ГБ)", vram) : "", cores, ram)
            };
        }

        // ---------- поиск игр
        static bool LooksVr(string name, string dir)
        {
            if (Regex.IsMatch(name, @"(^|\W)VR(\W|$)")) return true;
            bool cached;
            if (vrCache.TryGetValue(dir, out cached)) return cached;
            bool found = false;
            var sw = Stopwatch.StartNew();
            try
            {
                var stack = new Stack<string>();
                stack.Push(dir);
                while (stack.Count > 0 && !found && sw.ElapsedMilliseconds < 3000)
                {
                    string d = stack.Pop();
                    try
                    {
                        if (File.Exists(Path.Combine(d, "openvr_api.dll")) || File.Exists(Path.Combine(d, "OVRPlugin.dll"))) { found = true; break; }
                        foreach (var sub in Directory.GetDirectories(d)) stack.Push(sub);
                    }
                    catch { }
                }
            }
            catch { }
            vrCache[dir] = found;
            return found;
        }

        public static List<GameInfo> FindGames()
        {
            var games = new List<GameInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Steam
            string steam = Reg.Get(@"HKCU:\Software\Valve\Steam", "SteamPath") as string;
            if (!string.IsNullOrEmpty(steam))
            {
                steam = steam.Replace('/', '\\');
                var libs = new List<string> { steam };
                try
                {
                    string vdf = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
                    if (File.Exists(vdf))
                        foreach (Match m in Regex.Matches(File.ReadAllText(vdf, Encoding.UTF8), "\"path\"\\s+\"([^\"]+)\""))
                            libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
                }
                catch { }
                foreach (var lib in libs.Select(l => Path.GetFullPath(l).TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string apps = Path.Combine(lib, "steamapps");
                    if (!Directory.Exists(apps)) continue;
                    foreach (var acf in Directory.GetFiles(apps, "appmanifest_*.acf"))
                    {
                        try
                        {
                            string t = File.ReadAllText(acf, Encoding.UTF8);
                            string name = Regex.Match(t, "\"name\"\\s+\"([^\"]+)\"").Groups[1].Value;
                            string inst = Regex.Match(t, "\"installdir\"\\s+\"([^\"]+)\"").Groups[1].Value;
                            string appid = Regex.Match(t, "\"appid\"\\s+\"(\\d+)\"").Groups[1].Value;
                            // Steam иногда не пишет название («appid_730») — берём известное название или имя папки игры
                            var idm = Regex.Match(name, @"^appid_(\d+)$");
                            if (idm.Success)
                            {
                                string known;
                                name = KnownSteamNames.TryGetValue(idm.Groups[1].Value, out known) ? known : inst.Replace('_', ' ');
                            }
                            string instName = inst.Replace('_', ' ');
                            if (name.Length == 0 || inst.Length == 0 || NotGames.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase) || instName.StartsWith(n, StringComparison.OrdinalIgnoreCase))) continue;
                            string dir = Path.Combine(apps, "common", inst);
                            if (!Directory.Exists(dir) || !seen.Add(dir)) continue;
                            games.Add(new GameInfo { Name = name, Dir = dir, Source = "Steam", AppId = appid,
                                IconFile = Path.Combine(steam, "appcache", "librarycache", appid + "_icon.jpg") });
                        }
                        catch { }
                    }
                }
            }

            // Epic Games
            try
            {
                string man = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
                if (Directory.Exists(man))
                    foreach (var item in Directory.GetFiles(man, "*.item"))
                    {
                        try
                        {
                            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(item, Encoding.UTF8));
                            object n, l;
                            string name = d.TryGetValue("DisplayName", out n) ? n as string : null;
                            string dir = d.TryGetValue("InstallLocation", out l) ? l as string : null;
                            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(dir) || !Directory.Exists(dir) || !seen.Add(dir)) continue;
                            if (NotGames.Any(x => name.StartsWith(x, StringComparison.OrdinalIgnoreCase))) continue;
                            object an, le;
                            games.Add(new GameInfo { Name = name, Dir = dir, Source = "Epic",
                                AppName = d.TryGetValue("AppName", out an) ? an as string : null,
                                LaunchExe = d.TryGetValue("LaunchExecutable", out le) ? le as string : null });
                        }
                        catch { }
                    }
            }
            catch { }

            foreach (var g in games)
            {
                g.IsVr = LooksVr(g.Name, g.Dir);
                g.Kind = g.IsVr ? "vr" : FpsGames.Any(f => g.Name.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0) ? "fps" : "quality";
                string p;
                g.Profile = chosen.TryGetValue(g.Dir, out p) && p != null ? p : "auto";
            }
            SaveSettings();   // кэш VR-проверки
            return games.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // Главный файл игры: у Epic он записан в манифесте, у Steam — самый большой exe в папке игры (до 3 уровней вложенности).
        // Поиск ограничен по времени и числу папок: он идёт в окне программы, зависнуть из-за огромной игры нельзя.
        // Файлы, которые главным не бывают: установщики, античиты, инструменты разработчиков (vconsole2.exe у CS2 — крупнее самой игры)
        static readonly string[] NotMainExe = { "unins", "crash", "redist", "setup", "launcher", "prereq", "dxsetup", "vc_", "eac", "battleye", "helper",
            "updater", "benchmark", "install", "console", "editor", "tool", "config", "server", "dedicated", "viewer", "replay", "dotnet", "vcredist", "directx" };
        public static bool LooksLikeMainExe(string fileName)
        {
            string n = (fileName ?? "").ToLowerInvariant();
            return n.EndsWith(".exe") && !NotMainExe.Any(x => n.Contains(x));
        }
        public static string GameExe(GameInfo g)
        {
            if (!string.IsNullOrEmpty(g.LaunchExe))
            {
                string p = Path.Combine(g.Dir, g.LaunchExe);
                return File.Exists(p) ? p : null;
            }
            FileInfo best = null;
            var sw = Stopwatch.StartNew();
            var dirs = new List<KeyValuePair<string, int>> { new KeyValuePair<string, int>(g.Dir, 0) };
            for (int i = 0; i < dirs.Count && sw.ElapsedMilliseconds < 1000; i++)
            {
                try
                {
                    foreach (var f in new DirectoryInfo(dirs[i].Key).GetFiles("*.exe"))
                    {
                        if (!LooksLikeMainExe(f.Name)) continue;
                        if (best == null || f.Length > best.Length) best = f;
                    }
                    if (dirs[i].Value < 3 && dirs.Count < 400)
                        foreach (var sub in Directory.GetDirectories(dirs[i].Key)) dirs.Add(new KeyValuePair<string, int>(sub, dirs[i].Value + 1));
                }
                catch { }
            }
            return best == null ? null : best.FullName;
        }

        // Значок игры: из кэша Steam, а если его нет — значок главного файла игры
        public static Image LoadIcon(GameInfo g)
        {
            try
            {
                if (!string.IsNullOrEmpty(g.IconFile) && File.Exists(g.IconFile))
                    using (var s = File.OpenRead(g.IconFile))
                    using (var img = Image.FromStream(s)) return new Bitmap(img);
            }
            catch { }
            try
            {
                string exe = GameExe(g);
                if (exe != null)
                    using (var ic = System.Drawing.Icon.ExtractAssociatedIcon(exe))
                        if (ic != null) return ic.ToBitmap();
            }
            catch { }
            return null;
        }

        // Адрес для запуска игры через Steam или Epic (тот же, что в их кнопке «Играть»)
        public static string LaunchUrl(GameInfo g)
        {
            if (g.Source == "Steam" && !string.IsNullOrEmpty(g.AppId)) return "steam://rungameid/" + g.AppId;
            if (g.Source == "Epic" && !string.IsNullOrEmpty(g.AppName)) return "com.epicgames.launcher://apps/" + Uri.EscapeDataString(g.AppName) + "?action=launch&silent=true";
            return null;
        }

        // ---------- советы под железо
        public static string[] Advice(string kind, int level)
        {
            switch (kind)
            {
                case "fps":
                    return new[] {
                        "Пресет «Низкие» или «Средние»: тени, эффекты и постобработка — низко" + (level >= 2 ? ", текстуры — высокие (видеопамяти хватает)." : ", текстуры — средние."),
                        GpuVendor.V("V-Sync — выкл. NVIDIA Reflex — «Вкл + ускорение» (если есть в игре). Сглаживание — минимальное.",
                                    "V-Sync — выкл. AMD Anti-Lag 2 — вкл (если есть в игре), иначе Radeon Anti-Lag в AMD Software. Сглаживание — минимальное."),
                        level >= 2 ? Up("DLSS — «Качество» или выкл: FPS и так высокий, а без него меньше задержка.") : Up("DLSS — «Баланс» или «Производительность»: это главный источник FPS."),
                        GpuVendor.V("Если монитор с G-SYNC — ограничь FPS чуть ниже его частоты (например 141 для 144 Гц).",
                                    "Если монитор с FreeSync — ограничь FPS чуть ниже его частоты (например 141 для 144 Гц).")
                    };
                case "vr":
                    if (level >= 2) return new[] {
                        "SteamVR: разрешение 100–120%, частота 90 Гц (Quest 3 тянет и 120 Гц в лёгких играх).",
                        "Quest Link: частота 90 Гц, разрешение «Рекомендуемое» или на шаг выше.",
                        "В игре: пресет «Высокие», тени — средние (в VR они дорогие)."
                    };
                    if (level == 1) return new[] {
                        "SteamVR: разрешение 90–100%, частота 80–90 Гц.",
                        "В игре: пресет «Средние», тени и сглаживание — низко."
                    };
                    return new[] {
                        "SteamVR: разрешение 70–80%, частота 72 Гц.",
                        "В игре: пресет «Низкие». Если всё равно лагает — включи Motion Smoothing (SteamVR) или ASW (Quest Link)."
                    };
                default:
                    if (level >= 3) return new[] {
                        Up("Пресет «Ультра», трассировка лучей — вкл. DLSS «Качество» или DLAA. Разрешение 1440p–4K."),
                        GpuVendor.V("Frame Generation — если в тяжёлых сценах FPS ниже 60.",
                                    "Frame Generation (FSR) или AMD Fluid Motion Frames — если в тяжёлых сценах FPS ниже 60.")
                    };
                    if (level == 2) return new[] {
                        Up("Пресет «Высокие» или «Ультра», DLSS «Качество». Разрешение 1440p."),
                        Up("Трассировка лучей — можно, с DLSS «Баланс». Тяжёлый path tracing (например в Cyberpunk 2077) — с DLSS «Производительность» и Frame Generation."),
                        Up("Если FPS выше 100 — попробуй DLAA вместо DLSS: картинка станет ещё чётче.")
                    };
                    if (level == 1) return new[] {
                        "Пресет «Высокие», трассировка лучей — выкл. DLSS/FSR «Баланс». Разрешение 1080p–1440p.",
                        "Тени и объёмные эффекты — на шаг ниже: они съедают больше всего FPS."
                    };
                    return new[] {
                        "Пресет «Средние» или «Низкие». DLSS/FSR «Производительность». Разрешение 1080p.",
                        "Закрывай браузер и лишние программы перед игрой — блок «Подготовка к игре» в «Профилях игр»."
                    };
            }
        }

        // Видеокарта AMD: DLSS → FSR (на RX 6000 и новее — FSR 4.1), DLAA → FSR Native AA
        static string Up(string s)
        {
            if (!GpuVendor.IsAmd) return s;
            string fsr = AmdGpu.HasFsr41 ? "FSR 4.1" : "FSR";
            return s.Replace("DLAA вместо DLSS", "FSR Native AA вместо апскейла").Replace("DLAA", "FSR Native AA").Replace("DLSS", fsr);
        }

        public static void ShowAdvice()
        {
            var tier = GetTier();
            var games = FindGames();
            Log.Head("Твой ПК: класс «" + tier.Name + "»");
            Log.Info(tier.Summary);
            foreach (var kind in new[] { "quality", "fps", "vr" })
            {
                var list = games.Where(g => g.Effective == kind).Select(g => g.Name).ToList();
                if (list.Count == 0) continue;
                Log.Head("Профиль «" + KindNames[kind] + "»");
                Log.Dim("Игры: " + string.Join(", ", list));
                foreach (var a in Advice(kind, tier.Level)) Log.Tip(a);
            }
            var off = games.Where(g => g.Effective == "off").Select(g => g.Name).ToList();
            if (off.Count > 0) Log.Dim("Без профиля: " + string.Join(", ", off));
            Log.Head("Что программа делает сама, когда запускаешь игру");
            Log.Info("Работает, пока программа открыта (её можно свернуть) и включено «Автоматически при запуске игры».");
            Log.Tip("Игре — повышенный приоритет («Максимум FPS» — высокий), схема питания — на максимум, для VR — высокий приоритет SteamVR / Quest Link.");
            Log.Tip("После игры всё возвращается, а здесь появится сводка: сколько играл, максимальная температура и загрузка видеокарты и процессора.");
        }

        public static readonly string[] ChoiceKeys = { "auto", "quality", "fps", "vr", "off" };

        // Советы для одной игры (кнопка «?» в списке игр)
        public static string AdviceText(GameInfo g, PcTier tier)
        {
            var sb = new StringBuilder();
            string eff = g.Effective;
            string kind = eff == "off" ? g.Kind : eff;
            if (tier != null) sb.AppendLine("Твой ПК: класс «" + tier.Name + "» — " + tier.Summary + ".");
            sb.AppendLine("Профиль: «" + KindNames[eff] + "»" + (g.Profile == null || g.Profile == "auto" ? " (подобран автоматически)" : "") + ".");
            sb.AppendLine();
            sb.AppendLine("Настройки графики под твоё железо:");
            foreach (var a in Advice(kind, tier != null ? tier.Level : 1)) sb.AppendLine("•  " + a);
            sb.AppendLine();
            if (eff == "off") sb.Append("Профиль выключен — при запуске этой игры программа ничего не меняет.");
            else sb.Append("Когда игра запущена (если включено «Автоматически при запуске игры»): " +
                           (kind == "fps" ? "игре — высокий приоритет" : "игре — повышенный приоритет") + ", питание — на максимум" +
                           (kind == "vr" ? ", VR-программам — высокий приоритет" : "") + ". После игры всё вернётся само.");
            return sb.ToString();
        }

        // ---------- автоматическое включение профиля
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder path, ref int size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        class Session
        {
            public GameInfo Game;
            public DateTime Start;
            public string PrevPlan, OurPlan;
            public HashSet<int> Pids = new HashSet<int>();
        }

        public static Action<string, string> Notify;   // (текст, вид) — окно программы показывает это в «Результате»
        static System.Threading.Timer watcher;
        static List<GameInfo> watchGames = new List<GameInfo>();
        static Session active;
        static readonly object sync = new object();
        static readonly Dictionary<int, string> pathCache = new Dictionary<int, string>();

        static void Say(string text, string kind) { var n = Notify; if (n != null) n(text, kind); }

        public static void StartWatcher(List<GameInfo> games)
        {
            lock (sync) watchGames = games.Where(g => g.Effective != "off").ToList();
            if (watcher == null) watcher = new System.Threading.Timer(delegate { Tick(); }, null, 2000, 3000);
        }

        public static string ActiveGameName { get { lock (sync) return active != null ? active.Game.Name : null; } }
        public static string ActiveKind { get { lock (sync) return active != null ? active.Game.Effective : null; } }
        public static string LastSession;   // сводка последней игры — для раздела «Профили игр»

        public static HashSet<int> ActivePids()
        {
            try { lock (sync) return active != null ? new HashSet<int>(active.Pids.ToArray()) : new HashSet<int>(); }
            catch { return new HashSet<int>(); }
        }

        static int ticking;

        static void Tick()
        {
            if (System.Threading.Interlocked.Exchange(ref ticking, 1) == 1) return;
            try { TickCore(); }
            catch { }
            finally { ticking = 0; }
        }

        static void TickCore()
        {
            if (!AutoEnabled) { if (active != null) EndSession(); return; }
            List<GameInfo> games;
            lock (sync) games = watchGames;
            if (games.Count == 0) return;
            var running = new Dictionary<int, GameInfo>();
            var alive = new HashSet<int>();
            foreach (var p in Process.GetProcesses())
            {
                int pid = p.Id;
                p.Dispose();
                if (pid <= 4) continue;
                alive.Add(pid);
                string path;
                if (!pathCache.TryGetValue(pid, out path)) { path = ImagePath(pid); pathCache[pid] = path; }
                if (path == null) continue;
                foreach (var g in games)
                    if (path.StartsWith(g.Dir + "\\", StringComparison.OrdinalIgnoreCase)) { running[pid] = g; break; }
            }
            foreach (var dead in pathCache.Keys.Where(k => !alive.Contains(k)).ToList()) pathCache.Remove(dead);

            if (active == null)
            {
                var first = running.Values.FirstOrDefault();
                if (first != null) StartSession(first, running.Where(kv => kv.Value == first).Select(kv => kv.Key));
            }
            else
            {
                var mine = running.Where(kv => kv.Value == active.Game).Select(kv => kv.Key).ToList();
                if (mine.Count == 0) EndSession();
                else foreach (var pid in mine) if (active.Pids.Add(pid)) Boost(pid, active.Game.Effective);
            }
        }

        // Пока идёт игра, сама программа работает с пониженным приоритетом: процессор в первую очередь достаётся игре.
        // Повышать приоритет не нужно, поэтому прав администратора не требуется.
        static ProcessPriorityClass ownPriority;
        static bool ownPriorityLowered;

        public static void SetYield(bool on)
        {
            try
            {
                using (var me = Process.GetCurrentProcess())
                {
                    if (on && !ownPriorityLowered)
                    {
                        ownPriority = me.PriorityClass;
                        me.PriorityClass = ProcessPriorityClass.BelowNormal;
                        ownPriorityLowered = true;
                    }
                    else if (!on && ownPriorityLowered)
                    {
                        ownPriorityLowered = false;
                        me.PriorityClass = ownPriority;
                    }
                }
            }
            catch { }
        }

        static void Boost(int pid, string kind)
        {
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    var want = kind == "fps" ? ProcessPriorityClass.High : ProcessPriorityClass.AboveNormal;
                    if (p.PriorityClass == ProcessPriorityClass.Normal) p.PriorityClass = want;
                }
            }
            catch { }   // некоторые игры с античитом не дают менять приоритет — это нормально
        }

        static void StartSession(GameInfo g, IEnumerable<int> pids)
        {
            var s = new Session { Game = g, Start = DateTime.Now };
            string kind = g.Effective;
            foreach (var pid in pids) { s.Pids.Add(pid); Boost(pid, kind); }

            // схема питания — на максимум на время игры
            try
            {
                s.PrevPlan = Power.ActiveGuid();
                var b = Backup.Load();
                string target = !string.IsNullOrEmpty(b.PowerPlanNew) && Power.Exists(b.PowerPlanNew) ? b.PowerPlanNew
                              : Power.Exists(Power.Ultimate) ? Power.Ultimate : Power.High;
                if (s.PrevPlan != null && s.PrevPlan != target && Power.Exists(target))
                {
                    Util.Run("powercfg.exe", "/setactive " + target);
                    s.OurPlan = target;
                    restorePlan = s.PrevPlan;
                    SaveSettings();
                }
            }
            catch { }

            if (kind == "vr")
                foreach (var n in Info.BoostNames)
                    foreach (var p in Process.GetProcessesByName(n))
                    {
                        try { if (p.PriorityClass == ProcessPriorityClass.Normal) p.PriorityClass = ProcessPriorityClass.High; } catch { }
                        p.Dispose();
                    }

            SetYield(true);
            SysMonitor.Quiet = true;
            SysMonitor.Acquire();
            SysMonitor.ResetPeaks();
            SysMonitor.StartStats();
            lock (sync) active = s;
            Say("Запущена игра «" + g.Name + "» — включён профиль «" + KindNames[kind] + "»" + (s.OurPlan != null ? ", питание на максимуме" : "") + ".", "ok");
        }

        static void EndSession()
        {
            Session s;
            lock (sync) { s = active; active = null; }
            if (s == null) return;
            try
            {
                if (s.OurPlan != null && Power.ActiveGuid() == s.OurPlan && Power.Exists(s.PrevPlan)) Util.Run("powercfg.exe", "/setactive " + s.PrevPlan);
            }
            catch { }
            restorePlan = null;
            SaveSettings();
            var stats = SysMonitor.TakeStats();
            SysMonitor.Release();
            SysMonitor.Quiet = false;
            SetYield(false);

            // Отчёт об игре: цифры, выводы и советы; хранится в истории (последние 30 игр)
            Headset hs = null;
            if (s.Game.Effective == "vr" || (stats != null && stats.VrSeen)) { try { hs = Headset.Detect(); } catch { } }
            var report = GameReport.Build(s.Game.Name, s.Game.Effective, s.Start, DateTime.Now, stats, hs);
            GameHistory.Add(report);
            LastSession = report.Line + " · " + string.Format("закрыта в {0:HH:mm}", report.End);
            Say("Игра «" + s.Game.Name + "» закрыта (" + report.Played + "). Всё вернул как было.", "head");
            Say(report.Line, "info");
            foreach (var n in report.Notes) Say(n[1], n[0]);
            var cb = ReportReady;
            if (cb != null) cb(report);
        }

        public static Action<GameReport> ReportReady;   // окно программы показывает отчёт

        public static void Shutdown() { if (active != null) EndSession(); }
    }

}
