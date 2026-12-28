using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

namespace VrOptimizer
{
    // Проверка «Профилей игр»: поиск игр, подбор профиля, слежение за запуском и советы после игры. Steam, Epic и ярлыки здесь
    // выдуманные, во временной папке; ноутбук и видеокарта — тоже
    static class ProfileTests
    {
        class Desktop : LaptopDevice { public bool Ac = true; public override bool IsLaptop { get { return false; } } public override bool OnAc { get { return Ac; } } }

        // Видеокарта, мощностью которой программа не управляет (AMD, Intel), и та, которой управляет (NVIDIA)
        class Card : TuneDevice
        {
            public bool Mine;
            public override bool PowerInfo(out int cur, out int min, out int max, out int factory) { cur = 250; min = 175; max = 300; factory = 250; return Mine; }
        }

        public static void Run(Action<bool, string> check)
        {
            string oldDir = Backup.OverrideDir, oldLang = Lang.Code, oldPretend = Laptop.Pretend, oldEpic = Profiles.EpicFolder, oldSteam = Vr.SteamOverride;
            var oldTune = Tuning.Device;
            var oldLaptop = Laptop.Device;
            bool oldAuto = Profiles.AutoEnabled;
            string dir = Path.Combine(Path.GetTempPath(), "go-profile-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                Backup.OverrideDir = Path.Combine(dir, "settings");
                Laptop.Pretend = null;
                Laptop.Device = new Desktop();
                Lang.UseForTest("ru");
                Names(check);
                Folders(check, dir);
                Owners(check);
                Epic(check);
                Search(check, dir);
                VrFiles(check, dir);
                Reports(check);
                Link(check, dir);
            }
            catch (Exception ex) { check(false, "profile tests: EXCEPTION " + ex); }
            finally
            {
                Backup.OverrideDir = oldDir;
                Profiles.EpicFolder = oldEpic;
                Vr.SteamOverride = oldSteam;
                Profiles.ShortcutFolders = null;
                Profiles.ForgetShortcuts();
                Tuning.Device = oldTune;
                Laptop.Device = oldLaptop;
                Laptop.Pretend = oldPretend;
                Lang.UseForTest(oldLang);
                Profiles.LoadSettings();   // настройки в памяти — снова настоящие
                Profiles.AutoEnabled = oldAuto;
                try { Unlink(dir); Directory.Delete(dir, true); } catch { }
            }
        }

        // ---------- названия

        static void Names(Action<bool, string> check)
        {
            Func<string, bool, string> kind = Profiles.AutoKind;
            var wrong = new List<string>();
            foreach (string name in new[] { "Rust", "Rust - Staging Branch", "Apex Legends™", "Counter-Strike 2", "Tom Clancy's Rainbow Six® Siege X", "PUBG: BATTLEGROUNDS", "Call of Duty®", "Overwatch® 2",
                                            "DOOM Eternal", "Battlefield™ 6", "VALORANT", "THE FINALS", "PAYDAY 2", "Dota 2", "QUAKE" })
                if (kind(name, false) != "fps") wrong.Add(name);
            foreach (string name in new[] { "Rusty Lake Hotel", "Apex Construct", "Doomblade", "Trust No One", "Adota", "Earthquake Simulator" })
                if (kind(name, false) != "quality") wrong.Add(name);
            check(wrong.Count == 0, "game names: shooters are matched by whole words" + Tail(wrong));

            check(kind("PAYDAY 2", true) == "fps" && kind("Half-Life: Alyx", true) == "vr" && kind("DOOM VFR", true) == "vr" && kind("DOOM VFR", false) == "vr" && kind("Beat Saber", true) == "vr" &&
                  kind("Fallout 4 VR", false) == "vr" && kind("VRChat", false) == "quality" && kind("Portal 2", false) == "quality",
                  "game names: a shooter with a VR mode keeps the high priority profile, VR titles stay VR");

            wrong.Clear();
            foreach (string name in new[] { "Proton Experimental", "Proton 9.0 (Beta)", "Proton Hotfix", "Proton EasyAntiCheat Runtime", "Proton BattlEye Runtime", "Proton Next", "SteamVR", "SteamVR Media Player",
                                            "Steam Linux Runtime 3.0 (sniper)", "Steamworks Common Redistributables", "Wallpaper Engine", "3DMark Demo", "Blender" })
                if (!Profiles.NotGame(name)) wrong.Add(name);
            foreach (string name in new[] { "Proton Pulse", "Protonwar", "Blenderman", "Spacewars Arena", "Portal 2" })
                if (Profiles.NotGame(name)) wrong.Add(name);
            check(wrong.Count == 0, "game names: Proton and tools are hidden, games with similar names are not" + Tail(wrong));
        }

        static string Tail(List<string> list) { return list.Count == 0 ? "" : ": " + string.Join(", ", list); }

        // ---------- папки

        static void Folders(Action<bool, string> check, string dir)
        {
            string old = Directory.GetCurrentDirectory();
            try
            {
                Directory.SetCurrentDirectory(dir);   // «C:» без «\» — это папка, открытая на диске последней
                string drive = dir.Substring(0, 2);
                check(Vr.Folder(drive + "\\") == drive + "\\" && Vr.Folder(drive) == drive + "\\" && Vr.Folder(drive + "/") == drive + "\\" && Path.Combine(Vr.Folder(drive + "\\"), "steamapps") == drive + "\\steamapps",
                      "folders: a library in the root of a drive stays the root, not the current folder of that drive");
            }
            finally { Directory.SetCurrentDirectory(old); }
            check(Vr.Folder("C:/Games/Epic Games\\Fortnite/") == @"C:\Games\Epic Games\Fortnite" && Vr.Folder(@"C:\Games\") == @"C:\Games" && Vr.Folder(@"\\nas\games\X\") == @"\\nas\games\X", "folders: slashes are written one way");
            check(Vr.Inside(@"C:\Games\Doom\doom.exe", @"c:\games\doom") && !Vr.Inside(@"C:\Games\Doom 2\doom.exe", @"C:\Games\Doom") && !Vr.Inside(@"C:\Games\Doom", @"C:\Games\Doom"),
                  "folders: «Doom 2» is not inside «Doom»");
        }

        static void Link(string link, string target)
        {
            string o;
            Util.Run(Util.SysPath("cmd.exe"), "/c mklink /J \"" + link + "\" \"" + target + "\"", out o);
            if (!Directory.Exists(link)) throw new IOException("ссылка на папку не создалась: " + o);
        }

        // Ссылки убираем раньше папок: сама ссылка — не папка с файлами
        static void Unlink(string dir)
        {
            foreach (string sub in Directory.GetDirectories(dir))
                if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) Directory.Delete(sub); else Unlink(sub);
        }

        // ---------- чья это программа

        static void Owners(Action<bool, string> check)
        {
            var games = new List<GameInfo> {
                new GameInfo { Name = "Big", Dir = @"D:\Games" },
                new GameInfo { Name = "Mod", Dir = @"D:\Games\Mod" },
                new GameInfo { Name = "Moved", Dir = @"C:\Steam\steamapps\common\Moved", RealDir = @"E:\Moved" },
                new GameInfo { Name = "Root", Dir = @"F:\" }, new GameInfo { Name = "Demo", Dir = "" } };
            Func<string, string> of = path => { var g = Profiles.OwnerOf(path, games); return g == null ? "-" : g.Name; };
            check(of(@"D:\Games\bin\game.exe") == "Big" && of(@"d:\games\mod\game.exe") == "Mod" && of(@"D:\Games\Mod 2\game.exe") == "Big", "game process: the closest game folder wins");
            games.Reverse();
            check(of(@"D:\Games\Mod\x64\game.exe") == "Mod", "game process: ...in any order of the list");
            check(of(@"E:\Moved\bin\game.exe") == "Moved" && of(@"C:\Steam\steamapps\common\Moved\game.exe") == "Moved", "game process: a game moved with a folder link is found by its real folder");
            check(of(@"F:\Tools\tool.exe") == "-" && of(@"C:\Windows\explorer.exe") == "-" && of(@"\\nas\share\game.exe") == "-", "game process: a game in the root of a drive does not take every program on it");
        }

        // ---------- Epic

        static string Item(string name, string dir, string app, params string[] kinds)
        {
            return new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "DisplayName", name }, { "InstallLocation", dir }, { "AppName", app }, { "LaunchExecutable", "Bin/Game.exe" }, { "AppCategories", kinds } });
        }

        static void Epic(Action<bool, string> check)
        {
            string raw;
            var g = Profiles.EpicGame(Item("Hades", "D:/Epic Games/Hades/", "Min", "public", "games", "applications"), out raw);
            check(g != null && g.Dir == @"D:\Epic Games\Hades" && raw == "D:/Epic Games/Hades/" && g.AppName == "Min" && g.LaunchExe == "Bin/Game.exe" && g.Source == "Epic", "Epic: the game folder is written the way Windows names it");
            check(Profiles.EpicGame(Item("Hades — Soundtrack", "D:/Epic Games/Hades", "X", "addons", "digitalextras"), out raw) == null &&
                  Profiles.EpicGame(Item("Water Shader", @"C:\UE\Plugins", "Y", "plugins", "plugins/engine"), out raw) == null &&
                  Profiles.EpicGame(Item("Expansion", @"D:\Epic Games\Exp", "Z", "addons", "addons/launchable"), out raw) != null &&
                  Profiles.EpicGame(Item("Unreal Engine", @"C:\UE", "UE", "engines"), out raw) == null, "Epic: add-ons and engine plugins are not games, a separate expansion is");
            check(Profiles.EpicGame("{\"DisplayName\":\"X\"}", out raw) == null && Profiles.EpicGame("{\"DisplayName\":\"Old\",\"InstallLocation\":\"D:\\\\Old\"}", out raw) != null, "Epic: a manifest without a folder is skipped, one without categories is a game");
        }

        // ---------- весь поиск: Steam в двух папках, Epic и ярлыки

        static void Put(string file, string text = "x") { Directory.CreateDirectory(Path.GetDirectoryName(file)); File.WriteAllText(file, text, new UTF8Encoding(false)); }

        static int nextApp = 10;
        static string Steam(string lib, string name, string folder, params string[] files)
        {
            string id = name == "PAYDAY 2" ? "218620" : (nextApp++).ToString();
            Put(Path.Combine(lib, "steamapps", "appmanifest_" + id + ".acf"),
                "\"AppState\"\n{\n\t\"appid\"\t\t\"" + id + "\"\n\t\"name\"\t\t\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"\n\t\"StateFlags\"\t\t\"4\"\n\t\"installdir\"\t\t\"" + folder + "\"\n}\n");
            string dir = Path.Combine(lib, "steamapps", "common", folder);
            Directory.CreateDirectory(dir);
            foreach (string f in files) Put(Path.Combine(dir, f));
            return dir;
        }

        static void Search(Action<bool, string> check, string dir)
        {
            string steam = Path.Combine(dir, "Steam"), second = Path.Combine(dir, "Library"), moved = Path.Combine(dir, "Moved library"), epic = Path.Combine(dir, "Epic"), start = Path.Combine(dir, "Start");
            foreach (string d in new[] { steam, moved, start }) Directory.CreateDirectory(d);
            Link(second, moved);   // библиотеку перенесли, а на старом месте оставили ссылку
            Func<string, string> vdf = p => "\t\t\"path\"\t\t\"" + p.Replace("\\", "\\\\") + "\"\n";
            Put(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), "\"libraryfolders\"\n{\n" + vdf(steam.ToUpperInvariant()) + vdf(@"D:\bad|name?") + vdf(Path.Combine(dir, "gone")) + vdf(second + "\\") + vdf(second) + "}\n");
            check(Vr.SteamLibraries(steam).SequenceEqual(new[] { steam, second }), "steam: every library is listed once, a broken or missing one does not hide the rest");

            const string engine = @"Engine\Binaries\ThirdParty\OpenVR\OpenVRv1_5_17\Win64\openvr_api.dll";
            Steam(steam, "PAYDAY 2", "PAYDAY 2", "payday2_win32_release.exe", "openvr_api.dll");
            Steam(steam, "Rusty Lake Hotel", "Rusty Lake Hotel", "RustyLakeHotel.exe");
            Steam(steam, "Proton Pulse", "Proton Pulse", "ProtonPulse.exe");
            Steam(steam, "Proton Experimental", "Proton - Experimental", "proton");
            Steam(steam, "\"Glow Ball\" - The billiard puzzle game", "Glow Ball", "GlowBall.exe");
            Steam(steam, "Still downloading", "Still downloading");
            string flat = Steam(second, "Flat Unreal Game", "Flat Unreal Game", "Flat.exe", engine);
            string known = Steam(second, "Unreal Game for a headset", "Headset", "Headset.exe", engine);
            string knownId = (nextApp - 1).ToString();
            Steam(second, "Boneworks", "BONEWORKS", "BONEWORKS.exe", @"BONEWORKS_Data\Plugins\openvr_api.dll");
            Put(Path.Combine(steam, "config", "steamapps.vrmanifest"), "{\"source\":\"steam\",\"applications\":[{\"app_key\":\"steam.app.218620\"},{\"app_key\":\"steam.app." + knownId + "\"},{\"app_key\":\"steam.overlay.400\"},5,{}]}");
            check(string.Join(",", Vr.SteamVrApps(steam).OrderBy(x => x.Length)) == knownId + ",218620" && Vr.SteamVrApps(dir).Count == 0 && Vr.SteamVrApps(null).Count == 0, "steam: the list of VR games kept for SteamVR is read; no file, no answer");

            string hades = Path.Combine(dir, "Epic Games", "Hades");
            Put(Path.Combine(hades, "Bin", "Game.exe"));
            string rawDir = hades.Replace('\\', '/') + "/";
            Put(Path.Combine(epic, "0.item"), Item("Hades — Soundtrack", rawDir, "S", "addons"));   // раньше самой игры
            Put(Path.Combine(epic, "1.item"), Item("Hades", rawDir, "H", "games"));
            Put(Path.Combine(epic, "2.item"), "{ оборвано");

            // ярлык на игру, которую уже нашли в Steam: ведёт на настоящую папку, а Steam знает папку-ссылку
            string real = flat.Replace(second, moved);
            string shGame = Path.Combine(dir, "GOG", "Demo RPG");
            foreach (string d in new[] { shGame, real }) { Put(Path.Combine(d, "UnityPlayer.dll")); File.Copy(Util.SysPath("notepad.exe"), Path.Combine(d, "DemoRpg.exe"), true); }
            Install.CreateShortcut(Path.Combine(start, "Flat again.lnk"), Path.Combine(real, "DemoRpg.exe"), real);
            Install.CreateShortcut(Path.Combine(start, "Demo RPG.lnk"), Path.Combine(shGame, "DemoRpg.exe"), shGame);

            Vr.SteamOverride = steam;
            Profiles.EpicFolder = epic;
            Profiles.ShortcutFolders = new List<string> { start };
            Profiles.LoadSettings();
            Profiles.SetChoice(rawDir, "balance");   // выбор, который запомнила прежняя версия
            var games = Profiles.FindGames();
            var got = games.Select(g => g.Name + "=" + g.Kind + (g.IsVr ? "+VR" : "") + (g.RealDir != null ? "+link" : "")).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var want = new[] { "\"Glow Ball\" - The billiard puzzle game=quality", "Boneworks=vr+VR+link", "Demo RPG=quality", "Flat Unreal Game=quality+link", "Hades=quality", "PAYDAY 2=fps+VR",
                               "Proton Pulse=quality", "Rusty Lake Hotel=quality", "Unreal Game for a headset=vr+VR+link" }.OrderBy(x => x, StringComparer.Ordinal).ToList();
            check(got.SequenceEqual(want), "game search: Steam, Epic and shortcuts give the right games and profiles" + (got.SequenceEqual(want) ? "" : ": " + string.Join(" | ", got)));
            var f = games.FirstOrDefault(g => g.Name == "Flat Unreal Game");
            check(f != null && f.Dir == flat && string.Equals(f.RealDir, real, StringComparison.OrdinalIgnoreCase), "game search: behind a folder link the real folder is known too");
            var h = games.FirstOrDefault(g => g.Name == "Hades");
            check(h != null && h.Dir == hades && h.Profile == "balance" && h.LaunchExe == "Bin/Game.exe", "game search: a profile chosen under the old spelling of an Epic folder is kept");
            Profiles.LoadSettings();
            h = Profiles.FindGames().FirstOrDefault(g => g.Name == "Hades");
            check(h != null && h.Profile == "balance", "game search: ...and after a restart too");

            Vr.SteamOverride = Path.Combine(dir, "no steam here");
            Profiles.EpicFolder = Path.Combine(dir, "no epic here");
            check(Profiles.FindGames().Select(g => g.Name).SequenceEqual(new[] { "Flat again", "Demo RPG" }.OrderBy(x => x)), "game search: without Steam and Epic the shortcuts still work");

            // программы самого Steam и известные «не игры» по ярлыкам тоже не берём; папка Steam в реестре бывает записана другими буквами
            foreach (string d in new[] { Path.Combine(steam, "tools"), Path.Combine(dir, "Soundpad") }) { Put(Path.Combine(d, "steam_api64.dll")); File.Copy(Util.SysPath("notepad.exe"), Path.Combine(d, "Thing.exe")); }
            Install.CreateShortcut(Path.Combine(start, "Steam thing.lnk"), Path.Combine(steam, "tools", "Thing.exe"), steam);
            Install.CreateShortcut(Path.Combine(start, "Soundpad.lnk"), Path.Combine(dir, "Soundpad", "Thing.exe"), dir);
            Profiles.ForgetShortcuts();
            check(Profiles.ShortcutGames(new List<string>(), steam.ToUpperInvariant() + "/").Select(g => g.Name).OrderBy(x => x).SequenceEqual(new[] { "Demo RPG", "Flat again" }), "game search: shortcuts of Steam itself and of known tools are not games");
        }

        // ---------- VR-файлы

        static void VrFiles(Action<bool, string> check, string dir)
        {
            bool complete;
            string a = Path.Combine(dir, "vr", "a"), b = Path.Combine(dir, "vr", "b"), c = Path.Combine(dir, "vr", "c");
            Put(Path.Combine(a, @"Engine\Binaries\ThirdParty\Oculus\OVRPlugin\OVRPlugin\Win64\OVRPlugin.dll"));
            Put(Path.Combine(b, @"Engine\Binaries\ThirdParty\OpenVR\openvr_api.dll"));
            Put(Path.Combine(b, @"Game\Plugins\OVRPlugin.dll"));
            Put(Path.Combine(c, @"Engine\openvr_api.dll"));   // просто папка с таким именем, не движок Unreal
            check(!Profiles.HasVrFiles(a, 3000, out complete) && complete && Profiles.HasVrFiles(b, 3000, out complete) && Profiles.HasVrFiles(c, 3000, out complete),
                  "vr search: VR libraries inside the Unreal engine folder are not proof, the game's own are");
        }

        // ---------- отчёт после игры и проверка VR: советы, которые на этом компьютере можно выполнить

        static List<string[]> Report(double temp, double vram, bool vr)
        {
            var st = new SessionStats();
            for (int i = 0; i < 60; i++)
            {
                var s = new MonSnapshot { CpuUsage = 40, RamPct = 50, RamTotalGB = 32, Cores = new double[] { 50 } };
                s.Gpu = new GpuSample { Ok = true, Temp = temp, Util = 90, VramUsedMB = vram, VramTotalMB = 8192, PowerW = 200, CoreMHz = i < 10 ? 2800 : 2100 };
                if (i >= 10) s.Gpu.Throttle.Add("лимит мощности");
                st.Add(s, false, vr);
            }
            return GameReport.Build("X", vr ? "vr" : "quality", DateTime.Now.AddMinutes(-9), DateTime.Now, st, null).Notes;
        }

        static void Reports(Action<bool, string> check)
        {
            Func<bool, bool, string[]> texts = (laptop, mine) =>
            {
                Laptop.Device = laptop ? (LaptopDevice)new SessionTests.FakeLaptop() : new Desktop();
                Tuning.Device = new Card { Mine = mine };
                return Report(90, 8000, false).Select(n => n[1]).ToArray();
            };
            Func<string[], string, bool> has = (list, word) => list.Any(t => t.Contains(word));
            var nv = texts(false, true);
            var amd = texts(false, false);
            var lap = texts(true, true);
            check(has(nv, "режим «Тихий» в «Разгоне и охлаждении»") && has(amd, "сильно грелась") && !has(amd, "Тихий") && has(lap, "«Тихий» (раздел «Ноутбук»)") && !has(lap, "Разгон"),
                  "game report: heat advice fits the PC — «Silent» only where it lowers the power, the laptop section on a laptop");
            check(has(nv, "можно поднять в «Разгоне и охлаждении»") && has(lap, "Его задаёт сам ноутбук") && !has(lap, "можно поднять"), "game report: a laptop is not told to raise the power limit");
            check(has(nv, "Видеопамять была почти вся занята — до 7") && !has(nv, "SteamVR") && Report(60, 8000, true).Any(n => n[0] == "tip" && n[1].Contains("или разрешение в SteamVR")) &&
                  !Report(60, 7000, false).Any(n => n[1].Contains("Видеопамять")), "game report: full VRAM is a hint, not a verdict");

            var state = new VrState { HeadsetFound = true, OpenXrKnown = true, PowerHigh = true, GpuLoad = 95, GpuPowerW = 98, GpuLimitW = 100, GpuMaxLimitW = 140, FreeRamGB = 10, GpuThrottle = new List<string> { "перегрев (драйвер)" } };
            Func<string> advice = () => string.Join(" ", VrHealth.Evaluate(state).Select(x => x.Advice));
            string pc = advice();
            state.IsLaptop = true;
            string note = advice();
            check(pc.Contains("Подними лимит") && pc.Contains("радиатор") && note.Contains("Лимит задаёт сам ноутбук") && note.Contains("вентиляторы ноутбука") && !note.Contains("Подними лимит"), "vr health: a laptop gets advice for a laptop");

            Laptop.Device = new Desktop { Ac = false };   // обычный ПК на бесперебойнике
            check(!Laptop.OnBattery, "laptop: a PC on a UPS does not run «on battery»");
            var ups = VrHealth.Collect();
            Laptop.Device = new SessionTests.FakeLaptop { Ac = false };
            var bat = VrHealth.Collect();
            check(ups.OnCharger == null && !ups.IsLaptop && bat.OnCharger == false && bat.IsLaptop && Laptop.OnBattery, "vr health: a PC on a UPS is not a laptop on battery");
            Laptop.Device = new Desktop();
            Tuning.Device = new Card { Mine = true };
        }

        // ---------- игра за ссылкой: Windows называет её процесс по настоящей папке. Как в SessionTests.Watch: настоящий дочерний процесс,
        // выдуманная схема питания; с правами администратора не запускаем — замер FPS остановил бы замер в настоящей программе

        static void Link(Action<bool, string> check, string dir)
        {
            if (Util.IsAdmin()) return;
            string real = Path.Combine(dir, "real place"), link = Path.Combine(dir, "steam place"), other = Path.Combine(dir, "steam place", "Inner");
            Directory.CreateDirectory(Path.Combine(real, "Inner"));
            foreach (string d in new[] { real, Path.Combine(real, "Inner") }) File.Copy(Util.SysPath("ping.exe"), Path.Combine(d, "game.exe"));
            Link(link, real);
            string known = Vr.RealFolder(link);
            check(string.Equals(known, real, StringComparison.OrdinalIgnoreCase) && Vr.RealFolder(real) == null && Vr.RealFolder(Path.Combine(dir, "nothing")) == null, "folder links: the real folder is known, an ordinary folder has none");

            var oldNotify = Profiles.Notify;
            var oldReport = Profiles.ReportReady;
            var oldComputer = Profiles.Computer;
            string oldLast = Profiles.LastSession;
            var said = new List<string>();
            var started = new List<Process>();
            Func<string, Process> run = d =>
            {
                var p = Process.Start(new ProcessStartInfo(Path.Combine(d, "game.exe"), "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
                started.Add(p);
                return p;
            };
            Action<Process> close = p => { p.Kill(); p.WaitForExit(5000); };
            const string battery = "Ноутбук работает от батареи";
            try
            {
                Profiles.Notify = (t, k) => said.Add(t);
                Profiles.ReportReady = null;
                Profiles.Computer = new SessionTests.RealProcesses();
                Profiles.Closing = null;
                Profiles.AutoEnabled = true;
                var game = new GameInfo { Name = "Тест", Dir = link, RealDir = known, Source = "Steam", Kind = "fps", Profile = "auto" };
                var inner = new GameInfo { Name = "Внутри", Dir = other, RealDir = Path.Combine(real, "Inner"), Source = "Steam", Kind = "fps", Profile = "off" };
                Laptop.Device = new Desktop { Ac = false };
                Profiles.Watch(new List<GameInfo> { game, inner });
                var silent = run(other);
                Profiles.Tick();
                check(Profiles.ActiveGameName == null, "watching: a game with its profile off stays off inside another game's folder");
                close(silent);

                var first = run(link);
                // номер этого процесса раньше был у другой программы, и её путь ещё помнится
                var cache = (Dictionary<int, string>)typeof(Profiles).GetField("pathCache", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                cache[first.Id] = @"C:\Windows\old.exe";
                Profiles.AutoEnabled = false;
                Profiles.Tick();
                Profiles.AutoEnabled = true;
                Profiles.Tick();
                check(Profiles.ActiveGameName == "Тест", "watching: a game behind a folder link is noticed, old process numbers are forgotten while watching is off");
                check(!said.Any(t => t.StartsWith(battery)), "watching: a PC on a UPS is not called a laptop");
                close(first);
                Profiles.Tick();

                Laptop.Device = new SessionTests.FakeLaptop { Ac = false };
                said.Clear();
                close(Started(run(link)));
                check(said.Any(t => t.StartsWith(battery)), "watching: a laptop on battery is told so");
                Profiles.Tick();
            }
            finally
            {
                foreach (var p in started) { try { if (!p.HasExited) p.Kill(); } catch { } p.Dispose(); }
                Profiles.Shutdown();
                Profiles.Closing = null;
                Profiles.Watch(new List<GameInfo>());
                Profiles.Notify = oldNotify;
                Profiles.ReportReady = oldReport;
                Profiles.Computer = oldComputer;
                Profiles.LastSession = oldLast;
                Laptop.Device = new Desktop();
            }
        }

        static Process Started(Process p) { Profiles.Tick(); return p; }
    }
}
