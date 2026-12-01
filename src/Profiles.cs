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
                if (d.TryGetValue("RestorePlan", out v)) restorePlan = v as string;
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
                File.WriteAllText(SettingsPath, new JavaScriptSerializer().Serialize(d), new UTF8Encoding(false));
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
                            if (name.Length == 0 || inst.Length == 0 || NotGames.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase))) continue;
                            string dir = Path.Combine(apps, "common", inst);
                            if (!Directory.Exists(dir) || !seen.Add(dir)) continue;
                            games.Add(new GameInfo { Name = name, Dir = dir, Source = "Steam" });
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
                            games.Add(new GameInfo { Name = name, Dir = dir, Source = "Epic" });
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

        // ---------- советы под железо
        public static string[] Advice(string kind, int level)
        {
            switch (kind)
            {
                case "fps":
                    return new[] {
                        "Пресет «Низкие» или «Средние»: тени, эффекты и постобработка — низко" + (level >= 2 ? ", текстуры — высокие (видеопамяти хватает)." : ", текстуры — средние."),
                        "V-Sync — выкл. NVIDIA Reflex — «Вкл + ускорение» (если есть в игре). Сглаживание — минимальное.",
                        level >= 2 ? "DLSS — «Качество» или выкл: FPS и так высокий, а без него меньше задержка." : "DLSS — «Баланс» или «Производительность»: это главный источник FPS.",
                        "Если монитор с G-SYNC — ограничь FPS чуть ниже его частоты (например 141 для 144 Гц)."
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
                        "Пресет «Ультра», трассировка лучей — вкл. DLSS «Качество» или DLAA. Разрешение 1440p–4K.",
                        "Frame Generation — если в тяжёлых сценах FPS ниже 60."
                    };
                    if (level == 2) return new[] {
                        "Пресет «Высокие» или «Ультра», DLSS «Качество». Разрешение 1440p.",
                        "Трассировка лучей — можно, с DLSS «Баланс». Тяжёлый path tracing (например в Cyberpunk 2077) — с DLSS «Производительность» и Frame Generation.",
                        "Если FPS выше 100 — попробуй DLAA вместо DLSS: картинка станет ещё чётче."
                    };
                    if (level == 1) return new[] {
                        "Пресет «Высокие», трассировка лучей — выкл. DLSS/FSR «Баланс». Разрешение 1080p–1440p.",
                        "Тени и объёмные эффекты — на шаг ниже: они съедают больше всего FPS."
                    };
                    return new[] {
                        "Пресет «Средние» или «Низкие». DLSS/FSR «Производительность». Разрешение 1080p.",
                        "Закрывай браузер и лишние программы перед игрой — раздел «Перед игрой»."
                    };
            }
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

            SysMonitor.Acquire();
            SysMonitor.ResetPeaks();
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
            var min = (int)Math.Round((DateTime.Now - s.Start).TotalMinutes);
            Say("Игра «" + s.Game.Name + "» закрыта (" + (min < 1 ? "меньше минуты" : min + " мин") + "). Всё вернул как было.", "head");
            Say(string.Format("Максимум за игру: видеокарта {0:0} °C, загрузка {1:0}%, {2:0} Вт, видеопамять {3:0.0} ГБ · процессор {4:0}% · ОЗУ {5:0}%.",
                SysMonitor.PeakGpuTemp, SysMonitor.PeakGpuUtil, SysMonitor.PeakGpuPower, SysMonitor.PeakVram / 1024, SysMonitor.PeakCpu, SysMonitor.PeakRam), "info");
            if (SysMonitor.PeakGpuTemp >= 83) Say("Видеокарта сильно грелась — проверь, не забит ли корпус пылью и хорошо ли он продувается.", "warn");
            SysMonitor.Release();
        }

        public static void Shutdown() { if (active != null) EndSession(); }
    }

    // Окно «Профили игр»: у каждой игры свой профиль
    class ProfilesDialog : Form
    {
        static readonly string[] Keys = { "auto", "quality", "fps", "vr", "off" };
        readonly List<ComboBox> combos = new List<ComboBox>();
        readonly List<GameInfo> games;

        public ProfilesDialog(List<GameInfo> games, PcTier tier)
        {
            this.games = games;
            Text = "Профили игр";
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false; ShowIcon = false;
            var wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(Ui.Px(860), wa.Width - 40), Math.Min(Ui.Px(780), wa.Height - 40));
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            Load += delegate { Native.DarkTitle(Handle); };

            var outer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(Ui.Px(16)) };
            outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(outer);

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = new Padding(0) };
            Native.DarkControl(scroll);
            outer.Controls.Add(scroll, 0, 0);
            var grid = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Location = new Point(0, 0), Margin = new Padding(0) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.Px(470)));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.Px(300)));
            scroll.Controls.Add(grid);

            Span(grid, Ui.NewLabel("Твой ПК: класс «" + tier.Name + "» — " + tier.Summary + ".\n" +
                                   "«Авто» — программа сама выбрала профиль по игре. Советы по настройкам под твоё железо — кнопка «Советы» в разделе «Профили».",
                                   10f, "#C5C5C5", false, 0, 760));
            if (games.Count == 0) Span(grid, Ui.NewLabel("Игры не найдены (ищу в Steam и Epic Games).", 10.5f, "#FCE100", false, 12, 760));

            foreach (var g in games)
            {
                var lbl = Ui.NewLabel(g.Name + "   ·   " + g.Source + (g.IsVr ? " · VR" : ""), 10.5f, "#F2F2F2", false, 10, 460);
                var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Control, ForeColor = Theme.Text, Font = Theme.Body, Width = Ui.Px(290), Margin = new Padding(0, Ui.Px(8), 0, 0) };
                Native.DarkControl(cb, "DarkMode_CFD");
                cb.Items.Add("Авто — " + Profiles.KindNames[g.Kind]);
                cb.Items.Add("Качество"); cb.Items.Add("Максимум FPS"); cb.Items.Add("VR"); cb.Items.Add("Выключен");
                int idx = Array.IndexOf(Keys, g.Profile ?? "auto");
                cb.SelectedIndex = idx < 0 ? 0 : idx;
                combos.Add(cb);
                int r = grid.RowCount;
                grid.RowCount = r + 1;
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                grid.Controls.Add(lbl, 0, r);
                grid.Controls.Add(cb, 1, r);
            }

            var bottom = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, Ui.Px(10), 0, 0) };
            var cancel = Ui.NewButton("Отмена", "#4B5563", 120, 10.5f);
            var ok = Ui.NewButton("Сохранить", "accent", 200, 10.5f);
            cancel.Margin = new Padding(Ui.Px(8), 0, 0, 0); ok.Margin = new Padding(0);
            cancel.DialogResult = DialogResult.Cancel;
            ok.Click += delegate
            {
                for (int i = 0; i < games.Count; i++)
                {
                    games[i].Profile = Keys[combos[i].SelectedIndex];
                    Profiles.SetChoice(games[i].Dir, games[i].Profile);
                }
                Profiles.SaveSettings();
                DialogResult = DialogResult.OK;
            };
            bottom.Controls.Add(cancel);
            bottom.Controls.Add(ok);
            outer.Controls.Add(bottom, 0, 1);
            CancelButton = cancel;
        }

        static void Span(TableLayoutPanel g, Control c)
        {
            int r = g.RowCount;
            g.RowCount = r + 1;
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            g.Controls.Add(c, 0, r);
            g.SetColumnSpan(c, 2);
        }
    }
}
