using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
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
        public string RealDir;     // куда папка ведёт на самом деле, если это ссылка (игру перенесли на другой диск); нет ссылки — null
        public string AppId;       // Steam: номер игры (для steam://rungameid)
        public string AppName;     // Epic: внутреннее имя (для запуска через лаунчер)
        public string LaunchExe;   // Epic и ярлыки: главный файл игры, относительно папки игры
        public string LaunchLnk;   // ярлык, из которого найдена игра: запускается двойным щелчком, как из «Пуска»
        public string IconFile;    // Steam: значок из кэша Steam
        public bool IsVr;
        public string Kind;      // quality / fps / vr — подобрано автоматически
        public string Profile;   // auto / quality / fps / vr / off — выбор человека
        public string Effective { get { return Profile == null || Profile == "auto" ? Kind : Profile; } }
        public GameInfo Copy() { return (GameInfo)MemberwiseClone(); }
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
            { "quality", "Качество" }, { "balance", "Баланс" }, { "fps", "Высокий приоритет" }, { "vr", "VR" }, { "off", "Выключен" }
        };

        static readonly string[] NotGames = {
            "Steamworks Common Redistributables", "SteamVR", "Wallpaper Engine", "Soundpad", "FPS Monitor", "DSX",
            "Steam Linux Runtime", "Spacewar", "3DMark", "OBS Studio", "Blender", "Unreal Engine", "Porthole", "Nate Hand Gesture"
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
            "Counter-Strike", "Valorant", "Fortnite", "Apex Legends", "Overwatch", "Rainbow Six", "PUBG", "Rust", "Multiplayer", "Warzone",
            "Marvel Rivals", "Deadlock", "The Finals", "Dota", "League of Legends", "Escape from Tarkov", "Battlefield", "Call of Duty",
            "ULTRAKILL", "DOOM", "Quake", "Rocket League", "PAYDAY"
        };

        // Названия сравниваем целыми словами: «Rust» — это не «Rusty Lake», а «Proton Pulse» и «Protonwar» — игры, не Proton
        static bool HasWords(string name, string words) { return Regex.IsMatch(name, @"(^|\W)" + Regex.Escape(words) + @"(\W|$)", RegexOptions.IgnoreCase); }
        public static bool NotGame(string name)
        {
            return NotGames.Any(n => Regex.IsMatch(name, "^" + Regex.Escape(n) + @"(\W|$)", RegexOptions.IgnoreCase)) ||
                   Regex.IsMatch(name, @"^Proton($| (\d|Experimental|Hotfix|Next|EasyAntiCheat|BattlEye))", RegexOptions.IgnoreCase);
        }

        static bool VrInName(string name) { return Regex.IsMatch(name, @"(^|\W)VF?R(\W|$)"); }   // VFR — так называется DOOM для шлема

        // Какой профиль подобрать самой. Шутеру важнее отклик, даже если в него можно играть и в шлеме
        public static string AutoKind(string name, bool vr)
        {
            return VrInName(name) ? "vr" : FpsGames.Any(f => HasWords(name, f)) ? "fps" : vr ? "vr" : "quality";
        }

        // ---------- настройки (профили игр, автовключение)
        static string SettingsPath { get { return Path.Combine(Backup.DirPath, "profiles.json"); } }
        public static bool AutoEnabled;
        static readonly Dictionary<string, string> chosen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // На случай, если программа закроется посреди игры: схема питания до игры, схема программы и поднятые процессы
        static string restorePlan, gamePlan;
        static List<GameSession.Raised> raised = new List<GameSession.Raised>();
        // Есть ли в папке игры VR-файлы. «Да» — пока не поменяется само правило; «нет» — на неделю (дата проверки): игру могли смотреть,
        // пока она скачивалась
        const int VrRule = 2;   // 2 — файлы в папке движка Unreal не считаются
        static readonly HashSet<string> vrGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, DateTime> notVr = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        const int NotVrDays = 7;
        static readonly object settingsGate = new object();   // настройки меняют окно, поиск игр и таймер сеанса — все в разных потоках

        public static GameSystem Computer = new GameSystem();   // самопроверка подставляет выдуманный компьютер

        static bool unread;   // файл есть, но прочитать его не вышло: затирать его нельзя, там выбор профилей

        public static void LoadSettings()
        {
            lock (settingsGate)
            {
                unread = false;
                chosen.Clear(); vrGames.Clear(); notVr.Clear(); raised.Clear();
                restorePlan = gamePlan = null;
                try
                {
                    string text = Util.ReadAllTextSafe(SettingsPath);
                    if (text == null) return;
                    var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
                    object v;
                    if (d.TryGetValue("AutoEnabled", out v) && v is bool) AutoEnabled = (bool)v;
                    if (d.TryGetValue("RestorePlan", out v)) restorePlan = Util.Guid(v as string);
                    if (d.TryGetValue("GamePlan", out v)) gamePlan = Util.Guid(v as string);
                    if (d.TryGetValue("Games", out v) && v is Dictionary<string, object>)
                        foreach (var kv in (Dictionary<string, object>)v) if (Array.IndexOf(ChoiceKeys, kv.Value as string) >= 0) chosen[kv.Key] = (string)kv.Value;
                    // Из VrCache берём только «да». «Нет» прежние версии писали сюда и тогда, когда поиск не успел закончиться.
                    // И «да» — только по нынешнему правилу: по прежнему VR-играми считались и обычные игры на Unreal
                    if (d.TryGetValue("VrRule", out v) && v is int && (int)v == VrRule && d.TryGetValue("VrCache", out v) && v is Dictionary<string, object>)
                        foreach (var kv in (Dictionary<string, object>)v) if (kv.Value is bool && (bool)kv.Value) vrGames.Add(kv.Key);
                    if (d.TryGetValue("NotVr", out v) && v is Dictionary<string, object>)
                        foreach (var kv in (Dictionary<string, object>)v)
                        {
                            DateTime at;
                            if (DateTime.TryParseExact(kv.Value as string, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out at) && NotVrFresh(at)) notVr[kv.Key] = at;
                        }
                    if (d.TryGetValue("BoostedPids", out v) && v is System.Collections.IEnumerable && !(v is string))
                        foreach (var item in (System.Collections.IEnumerable)v)
                        {
                            var r = ReadRaised(item as IDictionary<string, object>);
                            if (r != null) raised.Add(r);
                        }
                }
                catch (Exception ex) { unread = File.Exists(SettingsPath); ErrorLog.Write("настройки профилей игр", ex); }
            }
        }

        // Файл не прочитался при запуске, а к записи его могли отпустить: берём его, а сверху — то, что поменялось за это время
        static bool ReadAgain()
        {
            var picked = chosen.ToList();
            var vr = vrGames.ToList();
            var no = notVr.ToList();
            bool auto = AutoEnabled;
            string plan = restorePlan, ours = gamePlan;
            var up = raised.ToList();
            LoadSettings();
            foreach (var kv in picked) chosen[kv.Key] = kv.Value;
            foreach (string dir in vr) vrGames.Add(dir);
            foreach (var kv in no) notVr[kv.Key] = kv.Value;
            AutoEnabled |= auto;
            if (plan != null || up.Count > 0) { restorePlan = plan; gamePlan = ours; raised = up; }   // идёт игра: её запись важнее старой
            return !unread;
        }

        // Непрочитанный файл откладываем рядом. false — не вышло и это: тогда не сохраняем, чтобы его не затереть
        static bool SetAside()
        {
            try
            {
                string copy = SettingsPath + ".broken";
                if (File.Exists(copy)) copy += "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(SettingsPath, copy);
                return true;
            }
            catch { return !File.Exists(SettingsPath); }
        }

        public static void SaveSettings()
        {
            lock (settingsGate)
            {
                if (unread && !ReadAgain() && !SetAside()) return;
                unread = false;
                try
                {
                    var d = new Dictionary<string, object> {
                        { "AutoEnabled", AutoEnabled }, { "RestorePlan", restorePlan }, { "GamePlan", gamePlan },
                        { "Games", chosen.ToDictionary(k => k.Key, k => (object)k.Value) },
                        { "VrRule", VrRule }, { "VrCache", vrGames.ToDictionary(k => k, k => (object)true) },
                        { "NotVr", notVr.ToDictionary(k => k.Key, k => (object)k.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) },
                        { "BoostedPids", raised.Select(r => new Dictionary<string, object> {
                            { "Pid", r.Pid }, { "Start", r.Start }, { "Set", r.Set.ToString() }, { "Prior", r.Was.ToString() } }).ToList() }
                    };
                    Util.WriteAllTextSafe(SettingsPath, new JavaScriptSerializer().Serialize(d));
                }
                catch { }
            }
        }

        // Запись о поднятом процессе. Файл может поправить любая программа, а мы бываем запущены с правами администратора,
        // поэтому берём только то, что программа делает сама: подняла с обычного до повышенного или высокого
        static GameSession.Raised ReadRaised(IDictionary<string, object> d)
        {
            try
            {
                var r = new GameSession.Raised { Pid = Convert.ToInt32(d["Pid"]), Start = Convert.ToInt64(d["Start"]),
                    Set = (ProcessPriorityClass)Enum.Parse(typeof(ProcessPriorityClass), (string)d["Set"]),
                    Was = (ProcessPriorityClass)Enum.Parse(typeof(ProcessPriorityClass), (string)d["Prior"]) };
                bool ours = r.Was == ProcessPriorityClass.Normal && (r.Set == ProcessPriorityClass.High || r.Set == ProcessPriorityClass.AboveNormal);
                return ours ? r : null;
            }
            catch { return null; }
        }

        public static void SetChoice(string dir, string profile) { lock (settingsGate) chosen[dir] = profile; }

        // Папку игры теперь пишем одним видом: выбор, запомненный под прежней записью, переносим
        static void MoveChoice(string from, string to)
        {
            lock (settingsGate)
            {
                string p;
                if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase) || !chosen.TryGetValue(from, out p)) return;
                chosen.Remove(from);
                if (!chosen.ContainsKey(to)) chosen[to] = p;
            }
        }

        // Пока идёт игра, в файле лежит, что вернуть, если программа закроется (s == null — игра кончилась, запись не нужна)
        public static void Remember(GameSession s)
        {
            lock (settingsGate)
            {
                restorePlan = s == null ? null : s.PlanBefore;
                gamePlan = s == null ? null : s.PlanOurs;
                raised = s == null ? new List<GameSession.Raised>() : s.Raises;
                SaveSettings();
            }
        }

        // Если прошлый раз программа закрылась посреди игры — вернуть схему питания и приоритеты процессов.
        // Самопроверка и снимки экрана этого не делают: рядом может работать настоящая программа со своей игрой
        public static void RecoverAfterCrash() { if (!Program.TestRun) RecoverAfterCrash(Computer); }
        public static void RecoverAfterCrash(GameSystem sys)
        {
            if (restorePlan == null && raised.Count == 0) return;
            GameSession.Recover(sys, restorePlan, gamePlan, raised);
            Remember(null);
        }

        // ---------- класс ПК
        public static PcTier GetTier()
        {
            var gpus = Info.GetGpus();
            var main = gpus.Where(g => !g.Integrated && !g.Basic).OrderByDescending(g => g.VramGB).FirstOrDefault() ?? gpus.FirstOrDefault();
            var cpu = Util.Wmi("SELECT NumberOfCores FROM Win32_Processor").FirstOrDefault();
            return TierOf(main, Util.L(Util.P(cpu, "NumberOfCores")), Info.TotalRamGB());
        }

        // Чего Windows не сообщил (main == null, 0 ядер), того в строке нет, а класс тогда не выше среднего: советы по графике — общие.
        // Иначе сбой WMI или драйвера превращал сильный компьютер в «Начальный: без видеокарты, 0 ядер, 0 ГБ ОЗУ»
        public static PcTier TierOf(GpuInfo main, long cores, double ram)
        {
            double vram = main != null && !main.Integrated ? main.VramGB : 0;
            int g1 = main == null ? 1 : vram >= 15 ? 3 : vram >= 11 ? 2 : vram >= 7.5 ? 1 : 0;
            int c1 = cores <= 0 ? 1 : cores >= 8 ? 3 : cores >= 6 ? 2 : cores >= 4 ? 1 : 0;
            int r1 = !(ram > 0) ? 1 : ram >= 30 ? 3 : ram >= 15 ? 2 : ram >= 7.5 ? 1 : 0;
            int level = Math.Min(g1, Math.Min(c1, r1));
            string[] names = { "Начальный", "Средний", "Высокий", "Топовый" };
            var known = new List<string>();
            if (main != null) known.Add(Regex.Replace(main.Name, @"^(NVIDIA|AMD|Intel\(R\))\s+(GeForce\s+)?", "") + (vram > 0 ? " (" + Lang.F("{0} ГБ", ((int)Math.Round(vram)).ToString()) + ")" : ""));
            if (cores > 0) known.Add(Lang.F("{0} ядер", cores));
            if (ram > 0) known.Add(Lang.F("{0} ГБ ОЗУ", ((int)Math.Round(ram)).ToString()));
            return new PcTier { Level = level, Name = Lang.T(names[level]), Summary = string.Join(" · ", known) };
        }

        // ---------- поиск игр
        // Можно ли играть в шлеме: так сказано в названии, так считает сам Steam или рядом с игрой лежат библиотеки SteamVR и Oculus
        static bool LooksVr(GameInfo g, ICollection<string> steamVr)
        {
            if (VrInName(g.Name) || (g.Source == "Steam" && g.AppId != null && steamVr.Contains(g.AppId))) return true;
            string dir = g.Dir;
            bool? known = VrKnown(dir);
            if (known.HasValue) return known.Value;
            bool complete, found = HasVrFiles(dir, 3000, out complete);
            lock (settingsGate)
            {
                if (found) { vrGames.Add(dir); notVr.Remove(dir); }
                else if (complete) notVr[dir] = DateTime.Today;   // не успели досмотреть — не записываем: посмотрим при следующем поиске игр
            }
            return found;
        }

        // Что уже известно про папку игры: VR-файлы есть, их нет (смотрели на этой неделе) или пора смотреть (null)
        public static bool? VrKnown(string dir)
        {
            lock (settingsGate)
            {
                DateTime at;
                if (vrGames.Contains(dir)) return true;
                return notVr.TryGetValue(dir, out at) && NotVrFresh(at) ? false : (bool?)null;
            }
        }

        static bool NotVrFresh(DateTime at) { return at <= DateTime.Today && (DateTime.Today - at).TotalDays < NotVrDays; }

        // Папка самого движка Unreal: библиотеки SteamVR и Oculus он кладёт туда и в обычных играх, по ним судить нельзя
        static bool UnrealEngine(string dir)
        {
            return string.Equals(Path.GetFileName(dir), "Engine", StringComparison.OrdinalIgnoreCase) && Directory.Exists(Path.Combine(dir, @"Binaries\ThirdParty"));
        }

        // Есть ли в папке игры библиотека SteamVR или Oculus. complete = false — время вышло раньше, чем папка кончилась: «нет» ещё не ответ
        public static bool HasVrFiles(string dir, int limitMs, out bool complete)
        {
            var sw = Stopwatch.StartNew();
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                if (sw.ElapsedMilliseconds >= limitMs) { complete = false; return false; }
                string d = stack.Pop();
                try
                {
                    if (File.Exists(Path.Combine(d, "openvr_api.dll")) || File.Exists(Path.Combine(d, "OVRPlugin.dll"))) { complete = true; return true; }
                    foreach (var sub in Directory.GetDirectories(d)) if (!UnrealEngine(sub)) stack.Push(sub);
                }
                catch { }   // нет доступа к папке — смотрим остальные
            }
            complete = true;
            return false;
        }

        // Пустая папка — игры ещё нет: Steam создаёт папку заранее, а файлы кладёт туда, когда всё скачает
        public static bool HasFiles(string dir)
        {
            if (!Directory.Exists(dir)) return false;
            try { return Directory.EnumerateFileSystemEntries(dir).Any(); }
            catch { return true; }   // папку не дают прочитать — она есть, судить не берёмся
        }

        // Значение из файла Steam: "ключ"  "значение". Кавычки и «\» внутри записаны как \" и \\
        static string SteamValue(string text, string key)
        {
            string raw = Regex.Match(text, "\"" + key + "\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"").Groups[1].Value;
            return Regex.Replace(raw, @"\\(.)", "$1");
        }

        public static string EpicFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");   // самопроверка подставляет свою

        // Игра из манифеста Epic. null — не игра: дополнение (папка у него та же, что у самой игры) или плагин для Unreal Engine.
        // raw — папка так, как её записал Epic: под этой записью прежние версии программы помнили выбор профиля
        public static GameInfo EpicGame(string json, out string raw)
        {
            object d = new JavaScriptSerializer().DeserializeObject(json);
            string name = Vr.Val(d, "DisplayName") as string;
            raw = Vr.Val(d, "InstallLocation") as string;
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(raw) || NotGame(name)) return null;
            var kinds = new List<string>();
            var list = Vr.Val(d, "AppCategories") as System.Collections.IEnumerable;
            if (list != null) foreach (object k in list) kinds.Add(k as string);
            if (kinds.Contains("plugins") || kinds.Contains("plugins/engine") || (kinds.Contains("addons") && !kinds.Contains("addons/launchable"))) return null;
            return new GameInfo { Name = name, Dir = Vr.Folder(raw), Source = "Epic", AppName = Vr.Val(d, "AppName") as string, LaunchExe = Vr.Val(d, "LaunchExecutable") as string };
        }

        public static List<GameInfo> FindGames()
        {
            var games = new List<GameInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ForgetShortcuts();   // ярлыки ищем заново: игра, добавленная с ярлыком, видна сразу

            // Steam
            string steam = Vr.SteamPath();
            foreach (string lib in steam == null ? new List<string>() : Vr.SteamLibraries(steam))
            {
                string apps = Path.Combine(lib, "steamapps");
                string[] files;
                try { files = Directory.GetFiles(apps, "appmanifest_*.acf"); }
                catch { continue; }   // эта библиотека не читается — остальные ни при чём
                foreach (var acf in files)
                {
                    try
                    {
                        string t = File.ReadAllText(acf, Encoding.UTF8);
                        string name = SteamValue(t, "name"), inst = SteamValue(t, "installdir");
                        string appid = Regex.Match(SteamValue(t, "appid"), @"^\d+$").Value;
                        // Steam иногда не пишет название («appid_730») — берём известное название или имя папки игры
                        var idm = Regex.Match(name, @"^appid_(\d+)$");
                        if (idm.Success)
                        {
                            string known;
                            name = KnownSteamNames.TryGetValue(idm.Groups[1].Value, out known) ? known : inst.Replace('_', ' ');
                        }
                        if (name.Length == 0 || inst.Length == 0 || NotGame(name) || NotGame(inst.Replace('_', ' '))) continue;
                        string dir = Path.Combine(apps, "common", inst);
                        if (!HasFiles(dir) || !seen.Add(dir)) continue;
                        games.Add(new GameInfo { Name = name, Dir = dir, Source = "Steam", AppId = appid, IconFile = SteamIcon(steam, appid) });
                    }
                    catch { }
                }
            }

            // Epic Games
            string[] items = new string[0];
            try { items = Directory.GetFiles(EpicFolder, "*.item"); } catch { }   // Epic не стоит
            foreach (var item in items)
            {
                try
                {
                    string raw;
                    var g = EpicGame(File.ReadAllText(item, Encoding.UTF8), out raw);
                    if (g == null || !HasFiles(g.Dir) || !seen.Add(g.Dir)) continue;
                    MoveChoice(raw, g.Dir);
                    games.Add(g);
                }
                catch { }
            }

            foreach (var g in games)
            {
                g.RealDir = Vr.RealFolder(g.Dir);
                if (g.RealDir != null) seen.Add(g.RealDir);   // ярлык этой же игры бывает и на настоящую папку
            }

            // Игры из ярлыков: GOG, Ubisoft, Rockstar и другие лаунчеры — то, что не нашлось в Steam и Epic
            try
            {
                var more = ShortcutGames(seen, steam);
                foreach (var g in more) g.RealDir = Vr.RealFolder(g.Dir);
                games.AddRange(more);
            }
            catch { }

            var steamVr = Vr.SteamVrApps(steam);
            foreach (var g in games)
            {
                g.IsVr = LooksVr(g, steamVr);
                g.Kind = AutoKind(g.Name, g.IsVr);
                string p;
                lock (settingsGate) g.Profile = chosen.TryGetValue(g.Dir, out p) && p != null ? p : "auto";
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

        // Значок Steam. Раньше лежал как <appid>_icon.jpg; в новых версиях Steam — маленькая квадратная картинка
        // внутри папки librarycache\<appid>\ (с хэш-именем). Берём самую маленькую квадратную (до 128 px).
        // Если ничего нет — прежний путь; тогда значок возьмётся из главного файла игры.
        static string SteamIcon(string steam, string appid)
        {
            string cache = Path.Combine(steam, "appcache", "librarycache");
            string top = Path.Combine(cache, appid + "_icon.jpg");
            if (File.Exists(top)) return top;
            string dir = Path.Combine(cache, appid);
            string best = null;
            int bestSize = int.MaxValue;
            try
            {
                if (!Directory.Exists(dir)) return top;
                foreach (var f in Directory.GetFiles(dir))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext != ".jpg" && ext != ".png") continue;
                    try
                    {
                        using (var img = Image.FromFile(f))
                            if (img.Width == img.Height && img.Width <= 128 && img.Width < bestSize) { bestSize = img.Width; best = f; }
                    }
                    catch { }
                }
            }
            catch { }
            return best ?? top;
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
            try { return ShortcutIconFor(g); } catch { return null; }
        }

        // Запасной значок: ярлык Windows на рабочем столе или в «Пуске», который ведёт в папку игры.
        // Нужен, когда у игры нет значка в кэше Steam и её главный файл не нашёлся.
        public static List<string> ShortcutFolders;   // для самопроверки — свои папки; обычно null (рабочий стол и «Пуск»)
        static Dictionary<string, string> shortcutTargets;   // путь к файлу → ярлык, который на него ведёт (сравнение без регистра)
        static readonly object shortcutLock = new object();

        public static void ForgetShortcuts()
        {
            lock (shortcutLock) shortcutTargets = null;
        }

        static IEnumerable<string> ShortcutDirs()
        {
            if (ShortcutFolders != null) return ShortcutFolders;
            return new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
            };
        }

        static void CollectShortcuts(string dir, int depth, Dictionary<string, string> acc)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            foreach (var lnk in Directory.GetFiles(dir, "*.lnk"))
            {
                string target = Install.ShortcutTarget(lnk);
                if (!string.IsNullOrEmpty(target) && !acc.ContainsKey(target)) acc[target] = lnk;
            }
            if (depth > 0)
                foreach (var sub in Directory.GetDirectories(dir)) CollectShortcuts(sub, depth - 1, acc);
        }

        // Значок ярлыка, который ведёт на главный exe игры
        public static Image ShortcutIconFor(GameInfo g)
        {
            if (g == null || string.IsNullOrEmpty(g.Dir)) return null;
            string dirPrefix = Path.GetFullPath(g.Dir).TrimEnd('\\') + "\\";
            string best = null, lnk = null;
            foreach (var kv in ShortcutMap())
            {
                if (!kv.Key.StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!LooksLikeMainExe(Path.GetFileName(kv.Key))) continue;
                if (best == null || kv.Key.Length < best.Length) { best = kv.Key; lnk = kv.Value; }
            }
            if (lnk == null) return null;
            using (var ic = System.Drawing.Icon.ExtractAssociatedIcon(lnk))
                return ic == null ? null : ic.ToBitmap();
        }

        // Все ярлыки: путь к файлу → ярлык. Собираются один раз (ForgetShortcuts сбрасывает).
        static Dictionary<string, string> ShortcutMap()
        {
            lock (shortcutLock)
            {
                if (shortcutTargets == null)
                {
                    var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var d in ShortcutDirs()) CollectShortcuts(d, 2, found);
                    shortcutTargets = found;
                }
                return shortcutTargets;
            }
        }

        public const string ShortcutSource = "Ярлык";   // откуда игра: поле «Источник» в списке игр

        // Игры, которых нет в Steam и Epic: GOG, Ubisoft, Rockstar и другие. Берём ярлыки на рабочем столе и в «Пуске»,
        // которые ведут на exe. Программа считается игрой, только если рядом с exe (или на пару папок выше) есть файлы движка
        // или магазина. У браузеров, Office и лаунчеров таких файлов нет.
        static readonly string[] GameMarkerFiles = { "UnityPlayer.dll", "GameAssembly.dll", "steam_api.dll", "steam_api64.dll",
            "galaxy64.dll", "EOSSDK-Win64-Shipping.dll", "uplay_r1_loader.dll", "uplay_r1_loader64.dll", "uplay_r2_loader64.dll" };
        static readonly string[] GameMarkerDirs = { "Engine", "MonoBleedingEdge" };
        // Программы, которые не игры: лаунчеры, браузеры, редакторы движков (у них тоже есть файлы движка)
        static readonly string[] NotGameExes = { "galaxyclient", "upc", "ubisoftgamelauncher", "ubisoftconnect", "eadesktop", "ealaunch",
            "eashell", "battle.net", "epicgameslauncher", "steam", "steamwebhelper", "discord", "onedrive", "teams", "chrome", "msedge",
            "firefox", "code", "devenv", "unity", "unrealeditor", "ue4editor", "ue5editor" };
        // Папки, где лежат программы, а не игры (в том числе сами лаунчеры; игры рядом с лаунчером сюда не попадают)
        static readonly string[] NotGamePaths = { "\\windows\\", "\\windowsapps\\", "\\microsoft\\", "\\microsoft office\\", "\\google\\",
            "\\mozilla\\", "\\adobe\\", "\\nvidia corporation\\", "\\amd\\", "\\intel\\", "\\logitech\\", "\\lghub\\", "\\jetbrains\\",
            "\\gameoptimizer\\", "\\rockstar games\\launcher\\", "\\epic games\\launcher\\", "\\gog galaxy\\", "\\ea desktop\\",
            "\\battle.net\\", "\\ubisoft connect\\", "\\python\\", "\\git\\", "\\onedrive\\", "\\discord\\", "\\docker" };
        // Ярлык с такими словами в названии — удаление, справка, сайт (это не игра)
        static readonly string[] NotGameNames = { "uninstall", "remove", "удал", "видал", "readme", "manual", "help", "support",
            "website", "forum", "документ", "довідк", "справк" };

        static bool HasGameMarkers(string dir)
        {
            try
            {
                foreach (var f in GameMarkerFiles) if (File.Exists(Path.Combine(dir, f))) return true;
                foreach (var d in GameMarkerDirs) if (Directory.Exists(Path.Combine(dir, d))) return true;
                if (Directory.GetDirectories(dir, "*_Data").Length > 0) return true;
                if (Directory.GetFiles(dir, "*.rpf").Length > 0) return true;
            }
            catch { }
            return false;
        }

        // Папка игры: сама папка exe или до двух папок выше (Unreal: Игра\Binaries\Win64\Игра.exe)
        static bool LooksLikeGameDir(string dir)
        {
            string d = dir;
            for (int i = 0; i < 3 && !string.IsNullOrEmpty(d); i++)
            {
                if (HasGameMarkers(d)) return true;
                if (Path.GetPathRoot(d) == d) break;
                d = Path.GetDirectoryName(d);
            }
            return false;
        }

        // taken — папки игр, которые уже найдены (Steam, Epic). steamRoot — папка Steam: её программы не игры.
        public static List<GameInfo> ShortcutGames(ICollection<string> taken, string steamRoot)
        {
            string steam = string.IsNullOrEmpty(steamRoot) ? null : Vr.Folder(steamRoot);
            var byDir = new Dictionary<string, GameInfo>(StringComparer.OrdinalIgnoreCase);
            var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in ShortcutMap())
            {
                string exe = kv.Key, lnk = kv.Value;
                string file = Path.GetFileName(exe);
                if (!LooksLikeMainExe(file) || !File.Exists(exe)) continue;
                string stem = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
                string low = exe.ToLowerInvariant();
                if (Array.IndexOf(NotGameExes, stem) >= 0 || NotGamePaths.Any(p => low.Contains(p))) continue;
                if (steam != null && Vr.Inside(exe, steam)) continue;
                string name = Path.GetFileNameWithoutExtension(lnk);
                string nameLow = name.ToLowerInvariant();
                if (string.IsNullOrEmpty(name) || NotGame(name) || NotGameNames.Any(w => nameLow.Contains(w))) continue;
                string dir = Path.GetDirectoryName(exe);
                if (taken != null && taken.Any(t => dir.Equals(t, StringComparison.OrdinalIgnoreCase) ||
                                                    dir.StartsWith(t.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))) continue;
                if (!LooksLikeGameDir(dir)) continue;
                long size = 0;
                try { size = new FileInfo(exe).Length; } catch { }
                // Из нескольких ярлыков на одну папку берём тот, где самый большой exe (обычно это сама игра)
                if (byDir.ContainsKey(dir) && sizes[dir] >= size) continue;
                byDir[dir] = new GameInfo { Name = name, Dir = dir, Source = ShortcutSource, LaunchExe = file, LaunchLnk = lnk };
                sizes[dir] = size;
            }
            return byDir.Values.ToList();
        }

        // Адрес для запуска игры через Steam или Epic (тот же, что в их кнопке «Играть»)
        public static string LaunchUrl(GameInfo g)
        {
            if (g.Source == "Steam" && !string.IsNullOrEmpty(g.AppId)) return "steam://rungameid/" + g.AppId;
            if (g.Source == "Epic" && !string.IsNullOrEmpty(g.AppName)) return "com.epicgames.launcher://apps/" + Uri.EscapeDataString(g.AppName) + "?action=launch&silent=true";
            return null;
        }

        // Что открыть кнопкой «Играть»: адрес Steam или Epic, а для игры из ярлыка — сам ярлык (с его параметрами и папкой)
        public static string LaunchTarget(GameInfo g)
        {
            string url = LaunchUrl(g);
            if (url != null) return url;
            return !string.IsNullOrEmpty(g.LaunchLnk) && File.Exists(g.LaunchLnk) ? g.LaunchLnk : null;
        }

        // ---------- советы под железо
        public static string[] Advice(string kind, int level)
        {
            switch (kind)
            {
                case "balance":
                    if (level >= 2) return new[] {
                        Up(Lang.T("Пресет «Высокие», DLSS «Баланс»: картинка чуть мягче, чем на «Качестве», зато FPS заметно выше.")),
                        Lang.T("Трассировка лучей — по вкусу: без неё FPS выше ещё заметнее.")
                    };
                    return new[] {
                        Up(Lang.T("Пресет «Средние», DLSS «Баланс» или «Производительность» — компромисс между картинкой и FPS."))
                    };
                case "fps":
                    return new[] {
                        level >= 2
                            ? Lang.T("Пресет «Низкие» или «Средние»: тени, эффекты и постобработка — низко, текстуры — высокие (видеопамяти хватает).")
                            : Lang.T("Пресет «Низкие» или «Средние»: тени, эффекты и постобработка — низко, текстуры — средние."),
                        Lang.T("Где менять текстуры: в меню графики игры, пункт «Качество текстур» (в некоторых играх — «Текстуры»)."),
                        GpuVendor.V(Lang.T("V-Sync — выкл. NVIDIA Reflex — «Вкл + ускорение» (если есть в игре). Сглаживание — минимальное."),
                                    Lang.T("V-Sync — выкл. AMD Anti-Lag 2 — вкл (если есть в игре), иначе Radeon Anti-Lag в AMD Software. Сглаживание — минимальное.")),
                        level >= 2 ? Up(Lang.T("DLSS — «Качество»: картинка почти та же, FPS выше.")) : Up(Lang.T("DLSS — «Баланс» или «Производительность»: это главный источник FPS.")),
                        GpuVendor.V(Lang.T("Frame Generation добавляет задержку — включай его, только если FPS ниже 60 и Reflex включён."),
                                    Lang.T("Frame Generation добавляет задержку — включай его, только если FPS ниже 60 и Anti-Lag 2 включён.")),
                        GpuVendor.V(Lang.T("Если монитор с G-SYNC — ограничь FPS чуть ниже его частоты (например 141 для 144 Гц)."),
                                    Lang.T("Если монитор с FreeSync — ограничь FPS чуть ниже его частоты (например 141 для 144 Гц)."))
                    };
                case "vr":
                    if (level >= 2) return new[] {
                        Lang.T("SteamVR: разрешение 100–120%, частота 90 Гц (Quest 3 тянет и 120 Гц в лёгких играх)."),
                        Lang.T("Quest Link: частота 90 Гц, разрешение «Рекомендуемое» или на шаг выше."),
                        Lang.T("В игре: пресет «Высокие», тени — средние (в VR они дорогие).")
                    };
                    if (level == 1) return new[] {
                        Lang.T("SteamVR: разрешение 90–100%, частота 80–90 Гц."),
                        Lang.T("В игре: пресет «Средние», тени и сглаживание — низко.")
                    };
                    return new[] {
                        Lang.T("SteamVR: разрешение 70–80%, частота 72 Гц."),
                        Lang.T("В игре: пресет «Низкие». Если всё равно лагает — включи Motion Smoothing (SteamVR) или ASW (Quest Link).")
                    };
                default:
                    if (level >= 3) return new[] {
                        Up(Lang.T("Пресет «Ультра», трассировка лучей — вкл. DLSS «Качество» или DLAA. Разрешение 1440p–4K.")),
                        GpuVendor.V(Lang.T("Frame Generation — если в тяжёлых сценах FPS ниже 60."),
                                    Lang.T("Frame Generation (FSR) или AMD Fluid Motion Frames — если в тяжёлых сценах FPS ниже 60."))
                    };
                    if (level == 2) return new[] {
                        Up(Lang.T("Пресет «Высокие» или «Ультра», DLSS «Качество». Разрешение 1440p.")),
                        Up(Lang.T("Трассировка лучей — можно, с DLSS «Баланс». Тяжёлый path tracing (например в Cyberpunk 2077) — с DLSS «Производительность» и Frame Generation.")),
                        Up(Lang.T("Если FPS выше 100 — попробуй DLAA вместо DLSS: картинка станет ещё чётче."))
                    };
                    if (level == 1) return new[] {
                        Lang.T("Пресет «Высокие», трассировка лучей — выкл. DLSS/FSR «Баланс». Разрешение 1080p–1440p."),
                        Lang.T("Тени и объёмные эффекты — на шаг ниже: они съедают больше всего FPS.")
                    };
                    return new[] {
                        Lang.T("Пресет «Средние» или «Низкие». DLSS/FSR «Производительность». Разрешение 1080p."),
                        Lang.T("Закрывай браузер и лишние программы перед игрой — блок «Подготовка к игре» в «Профилях игр».")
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
            Log.Head(Lang.F("Твой ПК: класс «{0}»", tier.Name));
            Log.Info(tier.Summary);
            foreach (var kind in new[] { "quality", "balance", "fps", "vr" })
            {
                var list = games.Where(g => g.Effective == kind).Select(g => g.Name).ToList();
                if (list.Count == 0) continue;
                Log.Head(Lang.F("Профиль «{0}»", Lang.T(KindNames[kind])));
                Log.Dim(Lang.F("Игры: {0}", string.Join(", ", list)));
                foreach (var a in Advice(kind, tier.Level)) Log.Tip(a);
            }
            var off = games.Where(g => g.Effective == "off").Select(g => g.Name).ToList();
            if (off.Count > 0) Log.Dim(Lang.F("Без профиля: {0}", string.Join(", ", off)));
            Log.Head(Lang.T("Что программа делает сама, когда запускаешь игру"));
            Log.Info(Lang.T("Работает, пока программа открыта (её можно свернуть) и включено «Автоматически при запуске игры»."));
            Log.Tip(Lang.T("Игре — высокий приоритет у «Высокого приоритета» и повышенный у остальных. Питание — на максимум, у «Баланса» — сбалансированное. Для VR-игр SteamVR и Quest Link — высокий приоритет в любом профиле, кроме «Выключен»."));
            Log.Tip(Lang.T("Это прибавит FPS, только если игру тормозит процессор или экономия энергии. Просадки из-за видеокарты, видеопамяти или перегрева профиль не лечит."));
            Log.Tip(Lang.T("После игры всё возвращается, а здесь появится сводка: сколько играл, максимальная температура и загрузка видеокарты и процессора."));
        }

        public static readonly string[] ChoiceKeys = { "auto", "quality", "balance", "fps", "vr", "off" };

        // Советы для одной игры (кнопка «?» в списке игр)
        public static string AdviceText(GameInfo g, PcTier tier)
        {
            var sb = new StringBuilder();
            string eff = g.Effective;
            string kind = eff == "off" ? g.Kind : eff;
            if (tier != null) sb.AppendLine(Lang.F("Твой ПК: класс «{0}»", tier.Name) + " — " + tier.Summary + ".");
            sb.AppendLine(Lang.F("Профиль: «{0}»", Lang.T(KindNames[eff])) + (g.Profile == null || g.Profile == "auto" ? " " + Lang.T("(подобран автоматически)") : "") + ".");
            sb.AppendLine();
            sb.AppendLine(Lang.T("Настройки графики под твоё железо:"));
            foreach (var a in Advice(kind, tier != null ? tier.Level : 1)) sb.AppendLine("•  " + a);
            sb.AppendLine();
            if (eff == "off") sb.Append(Lang.T("Профиль выключен — при запуске этой игры программа ничего не меняет."));
            else if (eff == "balance") sb.Append(Lang.T("Когда игра запущена (если включено «Автоматически при запуске игры»): игре — повышенный приоритет, схема питания — сбалансированная. Экономит энергию, FPS может быть ниже, чем у «Высокого приоритета». После игры всё вернётся."));
            else
            {
                if (eff == "fps") sb.AppendLine(Lang.T("Когда игра запущена (если включено «Автоматически при запуске игры»): игре — высокий приоритет, питание — на максимум."));
                else if (eff == "vr") sb.AppendLine(Lang.T("Когда игра запущена (если включено «Автоматически при запуске игры»): игре — повышенный приоритет, питание — на максимум, VR-программам — высокий приоритет."));
                else sb.AppendLine(Lang.T("Когда игра запущена (если включено «Автоматически при запуске игры»): игре — повышенный приоритет, питание — на максимум."));
                sb.Append(Lang.T("Это прибавит FPS, только если игру тормозит процессор или экономия энергии. Просадки из-за видеокарты, видеопамяти или перегрева профиль не лечит. После игры всё вернётся."));
            }
            // VR-программы (SteamVR, Quest Link) поднимаются у любой VR-игры, кроме «Выключен»
            if (eff != "off" && eff != "vr" && WantsVrBoost(g)) sb.Append(" " + Lang.T("VR-программам (SteamVR, Quest Link) — высокий приоритет."));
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

        public static Action<string, string> Notify;   // (текст, вид) — окно программы показывает это в «Результате»
        static System.Threading.Timer watcher;
        static List<GameInfo> watchGames = new List<GameInfo>();
        static GameSession active;
        static readonly object sync = new object();
        static readonly Dictionary<int, string> pathCache = new Dictionary<int, string>();

        static void Say(string text, string kind) { var n = Notify; if (n != null) n(text, kind); }

        // Самопроверка и снимки экрана за играми не следят: рядом может работать настоящая программа, и две мешали бы друг другу
        public static void StartWatcher(List<GameInfo> games)
        {
            Watch(games);
            if (watcher == null && !Program.TestRun) watcher = new System.Threading.Timer(delegate { Tick(); }, null, 2000, 3000);
        }

        public static void Watch(List<GameInfo> games) { lock (sync) watchGames = games.ToList(); }

        // Чья это программа: игра, в папке которой она лежит. Папка одной игры бывает внутри папки другой — тогда та, что ближе к программе
        public static GameInfo OwnerOf(string path, IEnumerable<GameInfo> games)
        {
            GameInfo best = null;
            int depth = 0;
            foreach (var g in games)
            {
                int d = Math.Max(Vr.Inside(path, g.Dir) ? g.Dir.Length : 0, g.RealDir != null && Vr.Inside(path, g.RealDir) ? g.RealDir.Length : 0);
                if (d > depth) { best = g; depth = d; }
            }
            return best;
        }

        public static string ActiveGameName { get { lock (sync) return active != null ? active.Game.Name : null; } }
        public static string ActiveKind { get { lock (sync) return active != null ? active.Game.Effective : null; } }
        public static string LastSession;   // сводка последней игры — для раздела «Профили игр»

        // Для режима работы и «Ускорения»: какую схему питания выбрал сам человек (во время игры включена может быть схема профиля)
        // и отметка, что сейчас он выбрал её заново (см. GameSession)
        public static string UserPlan(string now) { var s = Session(); return s == null ? now : s.UserPlan(now); }
        public static void PlanTaken() { var s = Session(); if (s != null) s.PlanTaken(); }
        static GameSession Session() { lock (sync) return active; }

        public static HashSet<int> ActivePids()
        {
            lock (sync) return active != null ? active.Pids : new HashSet<int>();
        }

        static readonly object tickGate = new object();   // проверка всегда одна; закрытие программы ждёт, пока она кончится
        static readonly WhoPlays who = new WhoPlays();
        public static Stopwatch Closing;                  // программа закрывается: за играми больше не следим (см. Shutdown)

        public static void Tick()
        {
            if (!System.Threading.Monitor.TryEnter(tickGate)) return;   // прошлая проверка ещё идёт
            try { if (Closing == null || Closing.Elapsed.TotalSeconds > 30) TickCore(); }
            catch { }
            finally { System.Threading.Monitor.Exit(tickGate); }
        }

        static void TickCore()
        {
            List<GameInfo> games;
            // копии: профиль в списке могут поменять прямо посреди проверки
            lock (sync) games = watchGames.Select(g => g.Copy()).ToList();
            // Пока за играми не следим, номера закрытых программ достаются новым: запомненные пути больше не верны
            if (!AutoEnabled || games.All(g => g.Effective == "off")) { pathCache.Clear(); EndSession(false); return; }
            var running = new Dictionary<int, GameInfo>();
            var alive = new HashSet<int>();
            foreach (var p in Process.GetProcesses())
            {
                int pid = p.Id;
                p.Dispose();
                if (pid <= 4) continue;
                alive.Add(pid);
                string path;
                if (!pathCache.TryGetValue(pid, out path))
                {
                    path = ImagePath(pid);
                    if (path == null) continue;
                    pathCache[pid] = path;
                }
                var owner = OwnerOf(path, games);
                if (owner != null && owner.Effective != "off") running[pid] = owner;
            }
            games.RemoveAll(g => g.Effective == "off");
            foreach (var dead in pathCache.Keys.Where(k => !alive.Contains(k)).ToList()) pathCache.Remove(dead);

            var s = active;
            var play = who.Pick(Computer, running, s == null ? null : s.Game);
            if (s != null && (play == null || !SameGame(play, s.Game)))
            {
                // Игра закрылась, если она есть в списке, а процессов у неё нет. Нет в списке — ей выключили профиль, а сама она ещё идёт
                bool runs = running.Values.Any(g => SameGame(g, s.Game));
                if (runs) Say(Lang.F("Теперь ты играешь в «{0}»: профиль переходит к этой игре.", play.Name), "head");
                EndSession(!runs && games.Any(g => SameGame(g, s.Game)));
                s = null;
            }
            if (play == null) return;
            var mine = running.Where(kv => SameGame(kv.Value, play)).Select(kv => kv.Key).ToList();
            var now = running[mine[0]];   // та же игра, но с профилем, который выбран сейчас
            if (s == null) { StartSession(now, mine); return; }
            string kind = s.Game.Effective;
            if (now.Effective != kind || now.IsVr != s.Game.IsVr)
            {
                s.Change(now, mine, Backup.Load().PowerPlanNew);
                if (now.Effective != kind) foreach (var l in ChangeLines(s)) Say(l[0], l[1]);
            }
            if (s.Update(mine)) { var l = PrioLine(s); Say(l[0], l[1]); }
            FpsMeter.Follow(MainOf(mine));   // лаунчер запустил саму игру — FPS считаем уже у неё
        }

        // По папке, а не по ссылке: «Найти игры заново» во время игры создаёт список заново, а игра та же
        public static bool SameGame(GameInfo a, GameInfo b) { return string.Equals(a.Dir, b.Dir, StringComparison.OrdinalIgnoreCase); }

        // Главный процесс игры; когда он один, искать окна незачем
        static int MainOf(ICollection<int> pids) { return pids.Count == 1 ? pids.First() : Computer.MainPid(pids); }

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

        // Нужен ли высокий приоритет VR-программам: у VR-игры (по названию или по файлам SteamVR и Oculus) — в любом профиле,
        // кроме «Выключен»; у обычной игры — только если человек сам выбрал профиль «VR»
        public static bool WantsVrBoost(GameInfo g)
        {
            return g.Effective == "vr" || (g.IsVr && g.Effective != "off");
        }

        // Приоритет для сообщения — по главному процессу игры; если его нет — процесс уже закрылся
        public static string MainPrio(IDictionary<int, string> results, int mainPid)
        {
            string st;
            return results.TryGetValue(mainPid, out st) ? st : "gone";
        }

        static string PrioText(string st)
        {
            switch (st)
            {
                case "high": return Lang.T("высокий");
                case "above": return Lang.T("повышенный");
                case "kept": return Lang.T("уже был выше обычного, не менял");
                case "low": return Lang.T("ниже обычного, не менял");
                case "changed": return Lang.T("поменяли во время игры, не трогал");
                case "gone": return Lang.T("процесс уже закрылся");
                default: return Lang.T("Windows или античит не дали поменять");
            }
        }

        static string PlanText(string st)
        {
            switch (st)
            {
                case "max": return Lang.T("переключил на максимум");
                case "balanced": return Lang.T("переключил на сбалансированную");
                case "already": return Lang.T("уже такая, не менял");
                default: return Lang.T("не удалось переключить");
            }
        }

        // Схема питания на время игры: «Баланс» — сбалансированная (без максимума); остальные — выбранная пользователем или максимальная
        public static string GamePlanFor(string kind, string userPlanNew) { return GamePlanFor(kind, userPlanNew, Power.Exists); }
        public static string GamePlanFor(string kind, string userPlanNew, Func<string, bool> exists)
        {
            if (kind == "balance") return Power.Balanced;
            if (!string.IsNullOrEmpty(userPlanNew) && exists(userPlanNew)) return userPlanNew;
            return exists(Power.Ultimate) ? Power.Ultimate : Power.High;
        }

        // Что написать в начале игры: текст и вид строки. Отдельно от показа — самопроверка читает те же слова, что и человек
        public static List<string[]> StartLines(GameSession s)
        {
            string kind = s.Game.Effective;
            var lines = new List<string[]>();
            lines.Add(new[] { "Запущена игра «" + s.Game.Name + "» — включён профиль «" + KindNames[kind] + "»" +
                (s.PlanOurs != null ? (kind == "balance" ? ", схема питания — сбалансированная" : ", питание на максимуме") : "") + ".", "ok" });
            lines.Add(PrioLine(s));
            if (s.Plan == "failed" || s.Plan == "already") lines.Add(new[] { Lang.F("Схема питания: {0}.", PlanText(s.Plan)), s.Plan == "failed" ? "warn" : "info" });
            return lines;
        }

        static string[] PrioLine(GameSession s)
        {
            return new[] { Lang.F("Приоритет игры: {0}.", PrioText(s.Prio)), s.Prio == "blocked" ? "warn" : "info" };
        }

        // Что написать, когда профиль поменяли прямо во время игры
        public static List<string[]> ChangeLines(GameSession s)
        {
            return new List<string[]> {
                new[] { Lang.F("Профиль игры «{0}» теперь «{1}».", s.Game.Name, Lang.T(KindNames[s.Game.Effective])), "ok" },
                PrioLine(s),
                new[] { Lang.F("Схема питания: {0}.", PlanText(s.Plan)), s.Plan == "failed" ? "warn" : "info" } };
        }

        // Что написать в конце: «всё вернул» — только если вернулось действительно всё, «закрыта» — только если игру закрыли,
        // а не выключили ей профиль
        public static string EndLine(string game, string played, List<string> problems, bool closed)
        {
            if (!closed)
                return problems.Count == 0 ? Lang.F("Профиль игры «{0}» больше не действует. Всё вернул как было.", game)
                                           : Lang.F("Профиль игры «{0}» больше не действует. Вернул не всё: {1}.", game, string.Join("; ", problems));
            return problems.Count == 0 ? "Игра «" + game + "» закрыта (" + played + "). Всё вернул как было."
                                       : Lang.F("Игра «{0}» закрыта ({1}). Вернул не всё: {2}.", game, Lang.T(played), string.Join("; ", problems));
        }

        static void StartSession(GameInfo g, IEnumerable<int> pids)
        {
            var s = new GameSession(g, Computer) { Changed = Remember };
            lock (sync) active = s;   // сразу: что бы ни случилось дальше, после игры всё вернётся
            s.Begin(pids, Backup.Load().PowerPlanNew);

            SetYield(true);
            SysMonitor.Quiet = true;
            SysMonitor.Acquire();
            SysMonitor.ResetPeaks();
            SysMonitor.StartStats();
            string fpsWhy = FpsMeter.Begin(MainOf(s.Pids));   // замер FPS: PresentMon, нужны права администратора
            foreach (var l in StartLines(s)) Say(l[0], l[1]);
            Say(fpsWhy == null ? "Замер FPS идёт: PresentMon читает время кадров из Windows и в игру не заходит. Итог будет в отчёте после игры." : fpsWhy, fpsWhy == null ? "info" : "warn");
            if (g.Effective != "balance" && Laptop.OnBattery) Say(Lang.T("Ноутбук работает от батареи — подключи зарядку, иначе видеокарта сильно режет мощность."), "warn");
        }

        // closed: игру закрыли. false — она ещё идёт, но профиль ей выключили, он перешёл к другой игре или закрывается сама программа
        static void EndSession(bool closed)
        {
            GameSession s;
            lock (sync) { s = active; active = null; }
            if (s == null) return;

            var problems = s.Finish();   // схема питания и приоритеты — как были до игры
            Remember(null);
            var stats = SysMonitor.TakeStats() ?? new SessionStats();
            var fps = FpsMeter.End();   // замер FPS закрываем до отчёта: его итог попадает в отчёт
            if (fps != null) { stats.AvgFps = fps.Avg; stats.Low1Fps = fps.Low1; stats.FpsFrames = fps.Frames; stats.FpsNote = fps.Note; }
            SysMonitor.Release();
            SysMonitor.Quiet = false;
            SetYield(false);

            // Отчёт об игре: цифры, выводы и советы; хранится в истории (последние 30 игр)
            Headset hs = null;
            if (s.Game.Effective == "vr" || stats.VrSeen) { try { hs = Headset.Detect(); } catch { } }
            var report = GameReport.Build(s.Game.Name, s.Game.Effective, s.Start, DateTime.Now, stats, hs);
            GameHistory.Add(report);
            LastSession = report.Line + " · " + string.Format(closed ? "закрыта в {0:HH:mm}" : "профиль действовал до {0:HH:mm}", report.End);
            Say(EndLine(s.Game.Name, report.Played, problems, closed), "head");
            Say(report.Line, "info");
            foreach (var n in report.Notes) Say(n[1], n[0]);
            var cb = ReportReady;
            if (cb != null && closed) cb(report);   // игра ещё идёт — окном с отчётом её не перекрываем, он останется в истории
        }

        public static Action<GameReport> ReportReady;   // окно программы показывает отчёт

        // Программа закрывается: вернуть всё как было и больше ничего не менять. Иначе проверка, которая успеет пройти до выхода,
        // снова включит профиль открытой игре, и вернуть его будет уже некому. Полминуты, а не навсегда: выключение Windows могут отменить,
        // и тогда программа работает дальше
        public static void Shutdown()
        {
            lock (tickGate)
            {
                Closing = Stopwatch.StartNew();
                EndSession(false);
            }
        }
    }

}
