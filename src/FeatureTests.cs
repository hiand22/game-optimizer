using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Xml;

namespace VrOptimizer
{
    // Самопроверка новых функций: значок, автозапуск, отчёт после игры, очистка кэша, VR, проверка файлов.
    // Настоящие настройки не меняются: всё, что пишет, — во временной папке.
    static class FeatureTests
    {
        public static string Run()
        {
            var sb = new StringBuilder();
            int fail = 0;
            Action<bool, string> check = (ok, msg) => { sb.AppendLine((ok ? "PASS " : "FAIL ") + msg); if (!ok) fail++; };
            string tmp = Path.Combine(Path.GetTempPath(), "game-optimizer-feature-test-" + Process.GetCurrentProcess().Id);
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
            Directory.CreateDirectory(tmp);
            string oldBackupDir = Backup.OverrideDir;
            string oldCode = Lang.Code;
            Lang.UseForTest("ru");   // русские строки проверяются по-русски, каким бы ни был выбран язык программы
            try
            {
                // --- немецкий язык: весь словарь переведён, шаблоны и «из» работают
                string table = Lang.CheckTable();
                check(table.Contains(" noGerman=0 ") && table.Contains(" badPlaceholders=0"), "lang table: " + table);
                string oldLang = Lang.Code;
                try
                {
                    Lang.UseForTest("de");
                    string a = Lang.T("Настройки"), b = Lang.F("Версия {0}", "1.8.11"), c = Lang.T("2505 МГц из 3090"),
                           d = Lang.T("Проверить обновления"), e2 = Lang.T("Режим «Турбо»");
                    check(a == "Einstellungen" && b == "Version 1.8.11" && c == "2505 MHz von 3090" && d == "Nach Updates suchen",
                          "german: " + a + " | " + b + " | " + c + " | " + d + " | " + e2);
                    Lang.UseForTest("en");
                    check(Lang.T("Настройки") == "Settings", "english after german: " + Lang.T("Настройки"));
                }
                finally { Lang.UseForTest(oldLang); }
                check(MainForm.WhatsNewLinesForTest("## What's new in 2\n\n- one\n\n<details>\n<summary><b>Deutsch</b></summary>\n\n### Was ist neu in Version 2\n\n- eins\n\n### Installation\n\n- x\n</details>\n\n### Что нового в версии 2\n\n- раз\n\nSHA256: x", "de") == "eins" &&
                      MainForm.WhatsNewLinesForTest("## What's new in 2\n\n- one\n\n### Что нового в версии 2\n\n- раз\n\nSHA256: x", "uk") == "one",
                      "what's new in the app language (de → German, uk without Ukrainian → English)");

                // --- 1.8.12: новости, «Что нового» этой версии, цвет HSV, конфиденциальность
                string oldLang2 = Lang.Code;
                try
                {
                    Lang.UseForTest("de");
                    var posts = News.ParsePosts("{\"news\":[{\"date\":\"2026-12-04\",\"title\":{\"ru\":\"Привет\",\"en\":\"Hello\"},\"text\":{\"ru\":\"a\\nb\",\"de\":\"eins\\nzwei\"}},{\"date\":\"x\"}]}");
                    check(posts.Count == 1 && posts[0].Title == "Hello" && posts[0].Lines.Count == 2 && posts[0].Lines[0] == "eins" && posts[0].Meta == "04.12.2026",
                          "news: German falls back to English title, German text, date (" + (posts.Count > 0 ? posts[0].Title + " | " + string.Join("/", posts[0].Lines) + " | " + posts[0].Meta : "none") + ")");
                    var emb = ReleaseNotes.Embedded("de");
                    check(emb.Count > 0 && emb.Count == ReleaseNotes.Embedded("ru").Count && emb.Count == ReleaseNotes.Embedded("en").Count && emb.Count == ReleaseNotes.Embedded("uk").Count,
                          "what's new embedded in 4 languages, same count: " + emb.Count);
                    string pt = Privacy.Text;
                    check(pt.Contains("GitHub") && !Privacy.Lines.Any(l => Lang.T(l) == l), "privacy text translated (de): " + pt.Substring(0, Math.Min(60, pt.Length)));
                }
                finally { Lang.UseForTest(oldLang2); }
                Color back = ColorPickerDialog.FromHsv(0, 0, 0);
                double hh, ss, vv;
                ColorPickerDialog.ToHsv(System.Drawing.ColorTranslator.FromHtml("#2EC27E"), out hh, out ss, out vv);
                var rt = ColorPickerDialog.FromHsv(hh, ss, vv);
                check(back.ToArgb() == Color.Black.ToArgb() && System.Drawing.ColorTranslator.ToHtml(rt) == "#2EC27E", "color HSV round trip: " + System.Drawing.ColorTranslator.ToHtml(rt));

                // --- 1.8.13: «Готов к игре?» (только чтение) и «Клавиатура и мышь» (откат только своих значений)
                check(Backup.IsAllowed(new RegEntry { Path = @"HKCU:\Control Panel\Mouse", Name = "MouseSpeed" }) &&
                      Backup.IsAllowed(new RegEntry { Path = @"HKCU:\Control Panel\Accessibility\StickyKeys", Name = "Flags" }) &&
                      !Backup.IsAllowed(new RegEntry { Path = @"HKCU:\Control Panel\Mouse", Name = "MouseSensitivity" }) &&
                      !Backup.IsAllowed(new RegEntry { Path = @"HKCU:\Control Panel\Accessibility\StickyKeys", Name = "Other" }) &&
                      !Backup.IsAllowed(new RegEntry { Path = @"HKCU:\Control Panel\Desktop", Name = "Flags" }),
                      "input tweaks: restore allows only own values");
                sb.AppendLine("input now: " + InputTweaks.Status());
                var ready = new List<string>();
                var oldSink = Log.Sink;
                Log.Sink = delegate(string text, string kind) { ready.Add(kind + ": " + text); };
                try { GameReady.Run(null); }
                finally { Log.Sink = oldSink; }
                check(ready.Count >= 3 && ready[0] == "head: Готов к игре?" && (ready.Last().StartsWith("ok: Готов к игре!") || ready.Last().StartsWith("info: Замечаний:")),
                      "game ready check: " + ready.Count + " lines");
                foreach (var l in ready) sb.AppendLine("    " + l);
                string oldLang3 = Lang.Code;
                try
                {
                    Lang.UseForTest("de");
                    foreach (var l in ready) { int c = l.IndexOf(": "); sb.AppendLine("    de: " + Lang.T(l.Substring(c + 2))); }
                    string mem = Lang.T(string.Format("Свободной памяти мало: {0:0.0} ГБ из {1:0.0}. Закрой лишнее — кнопка «Выбрать программы…» выше.", 2.4, 31.6));
                    check(mem.StartsWith("Wenig freier Speicher:") && mem.Contains("„Apps auswählen…“"), "ready check text in German: " + mem);
                }
                finally { Lang.UseForTest(oldLang3); }

                // --- 1.8.14 бета: «Проверка DLSS в игре» на подставной папке игры
                var d5 = Dlss5List.Parse("{\"games\":[\"Hogwarts Legacy\",\"  \",\"Cyber Test Game\"]}");
                check(d5.Count == 2 && Dlss5List.Has(d5, "Hogwarts Legacy Deluxe Edition") && !Dlss5List.Has(d5, "Cyberpunk 2077"), "dlss5 list: parse and match by name");
                string gdir = Path.Combine(tmp, "Cyberpunk 2077");
                Directory.CreateDirectory(Path.Combine(gdir, "bin", "x64"));
                File.WriteAllText(Path.Combine(gdir, "bin", "x64", "nvngx_dlss.dll"), "");
                File.WriteAllText(Path.Combine(gdir, "bin", "x64", "dlss5_inject.dll"), "");
                var sc = DlssCheck.Scan(gdir);
                check(sc.Dlss.Count == 1 && sc.Dlss[0].StartsWith("Super Resolution") && sc.Mods.Count == 1 && sc.Mods[0] == "dlss5_inject.dll", "dlss scan: files and fan-mod hint");
                var dl = new List<string>();
                var oldSink2 = Log.Sink;
                Log.Sink = delegate(string text, string kind) { dl.Add(kind + ": " + text); };
                bool hasDlss;
                try { hasDlss = DlssCheck.Run(new GameInfo { Name = "Cyberpunk 2077", Dir = gdir }, d5, false); }
                finally { Log.Sink = oldSink2; }
                check(hasDlss && dl[0] == "head: DLSS в игре «Cyberpunk 2077»" && dl.Any(l => l.StartsWith("info: DLSS 5 официально нет")) && dl.Any(l => l.StartsWith("warn: Похоже, в игре уже стоит фанатский мод")),
                      "dlss check: not official, fan mod warned (" + dl.Count + " lines)");
                foreach (var l in dl) sb.AppendLine("    " + l);
                string oldLang4 = Lang.Code;
                try { Lang.UseForTest("de"); sb.AppendLine("    de: " + Lang.T(dl.First(l => l.StartsWith("warn:")).Substring(6))); }
                finally { Lang.UseForTest(oldLang4); }
                // --- значок
                var i16 = AppIcon.Load(16); var i0 = AppIcon.Load(0);
                check(i16 != null && i16.Width == 16 && i0 != null, "app icon from resource: 16px=" + (i16 != null ? i16.Width.ToString() : "null") + " all=" + (i0 != null));
                // значок игры из ярлыка: в своей временной папке создаём игру и ярлык на неё, программа должна взять значок ярлыка
                string icoRoot = Path.Combine(Path.GetTempPath(), "go-icontest-" + Guid.NewGuid().ToString("N"));
                try
                {
                    string icoGameDir = Path.Combine(icoRoot, "Game");
                    string icoLnkDir = Path.Combine(icoRoot, "shortcuts");
                    Directory.CreateDirectory(icoGameDir);
                    Directory.CreateDirectory(icoLnkDir);
                    File.Copy(Path.Combine(Environment.SystemDirectory, "notepad.exe"), Path.Combine(icoGameDir, "DemoGame.exe"), true);
                    Install.CreateShortcut(Path.Combine(icoLnkDir, "Demo.lnk"), Path.Combine(icoGameDir, "DemoGame.exe"), icoGameDir);
                    Profiles.ShortcutFolders = new List<string> { icoLnkDir };
                    Profiles.ForgetShortcuts();
                    var icoGame = new GameInfo { Name = "Demo", Dir = icoGameDir, Source = "Steam" };
                    var icoImg = Profiles.ShortcutIconFor(icoGame);
                    check(icoImg != null && icoImg.Width >= 16, "game icon from a shortcut: " + (icoImg != null ? icoImg.Width + "px" : "none"));
                }
                finally
                {
                    Profiles.ShortcutFolders = null;
                    Profiles.ForgetShortcuts();
                    try { Directory.Delete(icoRoot, true); } catch { }
                }

                // --- игры из ярлыков (GOG, Ubisoft, Rockstar): игра — да; программа без файлов движка, деинсталлятор и папка, уже найденная — нет
                string shRoot = Path.Combine(Path.GetTempPath(), "go-shortcut-" + Guid.NewGuid().ToString("N"));
                try
                {
                    string shGame = Path.Combine(shRoot, "Games", "Demo RPG");
                    string shTool = Path.Combine(shRoot, "Games", "Tool");
                    string shTaken = Path.Combine(shRoot, "Games", "Taken");
                    string shStart = Path.Combine(shRoot, "Start");
                    foreach (var shDir in new[] { shGame, shTool, shTaken, shStart }) Directory.CreateDirectory(shDir);
                    File.WriteAllText(Path.Combine(shGame, "UnityPlayer.dll"), "");
                    File.WriteAllText(Path.Combine(shTaken, "UnityPlayer.dll"), "");
                    string shNotepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                    File.Copy(shNotepad, Path.Combine(shGame, "DemoRpg.exe"), true);
                    File.Copy(shNotepad, Path.Combine(shGame, "unins000.exe"), true);
                    File.Copy(shNotepad, Path.Combine(shTool, "DemoTool.exe"), true);
                    File.Copy(shNotepad, Path.Combine(shTaken, "Taken.exe"), true);
                    Install.CreateShortcut(Path.Combine(shStart, "Demo RPG.lnk"), Path.Combine(shGame, "DemoRpg.exe"), shGame);
                    Install.CreateShortcut(Path.Combine(shStart, "Uninstall Demo RPG.lnk"), Path.Combine(shGame, "unins000.exe"), shGame);
                    Install.CreateShortcut(Path.Combine(shStart, "Demo Tool.lnk"), Path.Combine(shTool, "DemoTool.exe"), shTool);
                    Install.CreateShortcut(Path.Combine(shStart, "Taken.lnk"), Path.Combine(shTaken, "Taken.exe"), shTaken);
                    Profiles.ShortcutFolders = new List<string> { shStart };
                    Profiles.ForgetShortcuts();
                    var shFound = Profiles.ShortcutGames(new List<string> { shTaken }, null);
                    string shNames = string.Join(", ", shFound.Select(sx => sx.Name + " [" + sx.Source + "]").ToArray());
                    check(shFound.Count == 1 && shFound[0].Name == "Demo RPG" && shFound[0].Source == Profiles.ShortcutSource && shFound[0].LaunchExe == "DemoRpg.exe" &&
                          string.Equals(shFound[0].Dir, shGame, StringComparison.OrdinalIgnoreCase),
                          "games from shortcuts: only the game is found (" + (shNames.Length > 0 ? shNames : "none") + ")");
                    // кнопка «Играть»: игра из ярлыка открывает сам ярлык, у Steam-игры остаётся адрес Steam, у игры без ярлыка кнопки нет
                    string shLnk = Path.Combine(shStart, "Demo RPG.lnk");
                    check(shFound.Count == 1 && string.Equals(shFound[0].LaunchLnk, shLnk, StringComparison.OrdinalIgnoreCase) &&
                          string.Equals(Profiles.LaunchTarget(shFound[0]), shLnk, StringComparison.OrdinalIgnoreCase) &&
                          Profiles.LaunchTarget(new GameInfo { Source = "Steam", AppId = "730" }) == "steam://rungameid/730" &&
                          Profiles.LaunchTarget(new GameInfo { Source = Profiles.ShortcutSource }) == null,
                          "play button: shortcut game opens its shortcut, Steam keeps its link, no shortcut means no button");
                }
                finally
                {
                    Profiles.ShortcutFolders = null;
                    Profiles.ForgetShortcuts();
                    try { Directory.Delete(shRoot, true); } catch { }
                }

                // --- проверка DLSS: карточки с квадратиками — можно отметить несколько игр, повторное нажатие снимает отметку
                var pkGames = new List<GameInfo> { new GameInfo { Name = "A", Source = "Steam" }, new GameInfo { Name = "B", Source = "Steam" }, new GameInfo { Name = "C", Source = "Steam" } };
                Func<List<int>> pkChosen;
                using (var pk = GamePicker.BuildMany("Проверка", "Отметь", pkGames, "Проверить", "Пусто", 520, out pkChosen))
                {
                    GamePicker.SelectForTest(pk, 0);
                    GamePicker.SelectForTest(pk, 2);
                    string pkBoth = string.Join(",", pkChosen().Select(pv => pv.ToString()).ToArray());
                    GamePicker.SelectForTest(pk, 0);
                    string pkOne = string.Join(",", pkChosen().Select(pv => pv.ToString()).ToArray());
                    check(pkBoth == "0,2" && pkOne == "2", "game cards: several games can be ticked, a second press unticks (" + pkBoth + " then " + pkOne + ")");
                }

                // --- окно с карточками для любых пунктов: отмеченный заранее остаётся отмеченным, пробел отмечает пункт
                var itItems = new List<PickItem> { new PickItem("First", "1 ГБ", Glyph.Apps, true), new PickItem("Second", "", Glyph.Apps, false), new PickItem("Third", "2 ГБ", Glyph.Memory, false) };
                Func<List<int>> itChosen;
                using (var itForm = GamePicker.BuildItems("Проверка", "Отметь", itItems, "Готово", "accent", "Пусто", 520, false, out itChosen))
                {
                    string itStart = string.Join(",", itChosen().Select(iv => iv.ToString()).ToArray());
                    GamePicker.KeyForTest(itForm, 1, System.Windows.Forms.Keys.Space);
                    string itAfter = string.Join(",", itChosen().Select(iv => iv.ToString()).ToArray());
                    check(itStart == "0" && itAfter == "0,1", "item cards: a pre-checked item stays ticked, space ticks the focused card (" + itStart + " then " + itAfter + ")");
                }

                // --- откат: только свои значения по именам; подложенная запись (автозапуск, чужой параметр) не проходит
                check(Backup.IsAllowed(new RegEntry { Path = @"HKCU:\Software\Microsoft\GameBar", Name = "AutoGameModeEnabled", Kind = "DWord", Existed = true, Value = 0 }) &&
                      Backup.IsAllowed(new RegEntry { Path = @"HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", Name = "ShowCopilotButton", Kind = "DWord", Existed = false }) &&
                      !Backup.IsAllowed(new RegEntry { Path = @"HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", Name = "Hidden", Kind = "DWord", Existed = true, Value = 1 }) &&
                      !Backup.IsAllowed(new RegEntry { Path = @"HKCU:\Software\Microsoft\Windows\CurrentVersion\Run", Name = "Evil", Kind = "String", Existed = false }) &&
                      !Backup.IsAllowed(new RegEntry { Path = @"HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", Name = "Other", Kind = "DWord", Existed = false }) &&
                      !Backup.IsAllowed(new RegEntry { Path = @"HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", Name = "App", Kind = "String", Existed = true, Value = "x" }),
                      "restore: only the values the program changes, by name; an injected autostart entry is refused");

                // --- повреждённая копия: не затирается, рядом остаётся .broken, программа об этом предупреждает
                string brDir = Path.Combine(Path.GetTempPath(), "go-brokenbk-" + Guid.NewGuid().ToString("N"));
                string brOld = Backup.OverrideDir;
                try
                {
                    Directory.CreateDirectory(brDir);
                    Backup.OverrideDir = brDir;
                    File.WriteAllText(Backup.FilePath, "{ это не json");
                    var brB = Backup.Load();
                    check(brB.Damaged && brB.Registry.Count == 0 && File.Exists(Backup.FilePath + ".broken") && Backup.DamagedCopy != null,
                          "damaged backup: kept aside as .broken and flagged");
                }
                finally { Backup.OverrideDir = brOld; Backup.DamagedCopy = null; try { Directory.Delete(brDir, true); } catch { } }

                // --- настройки вентиляторов: если файл не записался, это не проходит молча
                string svFile = Path.Combine(Path.GetTempPath(), "go-savefail-" + Guid.NewGuid().ToString("N") + ".txt");
                string svOld = Backup.OverrideDir;
                bool svTaken = Tuning.FanTaken;
                try
                {
                    File.WriteAllText(svFile, "x");          // «папка» — это файл: туда ничего не записать
                    Backup.OverrideDir = svFile;
                    Tuning.FanTaken = true;
                    Tuning.Save();
                    check(Tuning.SaveError != null, "tuning save: a failed write is reported (" + (Tuning.SaveError ?? "none") + ")");
                }
                finally { Backup.OverrideDir = svOld; Tuning.FanTaken = svTaken; Tuning.SaveError = null; try { File.Delete(svFile); } catch { } }

                // --- вентиляторы без температуры: выбранные обороты держим (не меньше минимума), кривые — 70 %
                check(FanController.Target("fixed", 45, 30, double.NaN) == 45 && FanController.Target("fixed", 20, 30, double.NaN) == 30 &&
                      FanController.Target("quiet", 0, 30, double.NaN) == 70, "fan without temperature: fixed value kept, clamped to the minimum; curves use 70%");

                // --- nvidia-smi: не чаще раза в интервал (каждый запуск — новый процесс)
                if (NvSmi.Available)
                {
                    var nvA = NvSmi.QueryCached(5000);
                    var nvB = NvSmi.QueryCached(5000);
                    check(ReferenceEquals(nvA, nvB), "nvidia-smi is asked at most once per interval");
                }

                // --- журнал изменений: «было» из копии; значения, которых не было, показываются как «нет»; ничего не меняет
                var jb = new Backup();
                jb.Registry.Add(new RegEntry { Path = @"HKCU:\Software\VR-Optimizer-SelfTest", Name = "JournalTest", Existed = false, Kind = "DWord", Group = "gamemode", Title = "Тест журнала" });
                var jgroups = ChangeJournal.Build(jb);
                check(jgroups.Any(g => g.Key == "gamemode" && g.Lines.Any(l => l.Was.StartsWith("нет"))), "change journal: a value that did not exist is shown as none");

                // --- почему упала частота: под нагрузкой карта была ниже пика, и причина — лимит мощности
                var clk = new SessionStats();
                for (int i = 0; i < 40; i++)
                {
                    var clkSnap = new MonSnapshot { Gpu = new GpuSample { Ok = true, Util = 96, CoreMHz = i < 20 ? 2700 : 2100, Temp = 70 } };
                    if (i >= 20) clkSnap.Gpu.Throttle.Add("лимит мощности");
                    clk.Add(clkSnap, false, false);
                }
                var clkRep = GameReport.Build("Тест", "fps", DateTime.Now.AddMinutes(-40), DateTime.Now, clk, null);
                check(clkRep.Notes.Any(n => n[0] == "tip" && n[1].Contains("лимита мощности")), "fps drop: the power limit is named as the reason, with its share of the time");

                // --- проверка VR: правила на выдуманных состояниях (сбор с компьютера здесь не нужен)
                var vrNone = VrHealth.Evaluate(new VrState());
                check(vrNone.Any(x => x.Level == "nodata" && x.Title == "Шлем не найден"), "vr health: no headset is reported as no data, not as an error");
                var vrWifi = new VrState { HeadsetFound = true, WirelessHeadset = true, WifiBand = "2,4 ГГц", OpenXrKnown = true, PowerHigh = true, GpuLoad = 50, FreeRamGB = 10 };
                check(VrHealth.Evaluate(vrWifi).Any(x => x.Level == "bad" && x.Title.Contains("2,4")), "vr health: Wi-Fi 2.4 GHz with a wireless headset is a problem");
                var vrHot = new VrState { HeadsetFound = true, OpenXrKnown = true, PowerHigh = true, GpuLoad = 80, GpuThrottle = new List<string> { "перегрев (драйвер)" }, FreeRamGB = 10 };
                check(VrHealth.Evaluate(vrHot).Any(x => x.Level == "bad" && x.Title.Contains("перегревается")), "vr health: thermal throttling is a problem");
                var vrLimit = new VrState { HeadsetFound = true, OpenXrKnown = true, PowerHigh = true, GpuLoad = 95, GpuPowerW = 245, GpuLimitW = 250, GpuMaxLimitW = 300, FreeRamGB = 10 };
                check(VrHealth.Evaluate(vrLimit).Any(x => x.Level == "warn" && x.Title.Contains("лимит мощности")), "vr health: a power limit below the card maximum is named");
                var vrGood = new VrState { HeadsetFound = true, OpenXrKnown = true, PowerHigh = true, GpuLoad = 40, GpuPowerW = 100, GpuLimitW = 250, GpuMaxLimitW = 300, FreeRamGB = 10 };
                check(!VrHealth.Evaluate(vrGood).Any(x => x.Level == "bad" || x.Level == "warn"), "vr health: a healthy state has no problems or warnings");

                // --- Wi-Fi: разбор списка сетей и подключения (байты по описанию wlanapi.h, настоящий Wi-Fi не нужен)
                byte[] wfList = new byte[8 + 2 * 360];
                BitConverter.GetBytes(2).CopyTo(wfList, 4);                        // dwNumberOfItems
                byte[] wfBssidA = { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66 }, wfBssidB = { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF };
                byte[] wfBssidNone = { 1, 2, 3, 4, 5, 6 };
                Array.Copy(wfBssidA, 0, wfList, 8 + 40, 6);                        // запись 0: BSSID
                BitConverter.GetBytes(2447000).CopyTo(wfList, 8 + 92);             // запись 0: частота центра, кГц
                Array.Copy(wfBssidB, 0, wfList, 8 + 360 + 40, 6);                  // запись 1: BSSID
                BitConverter.GetBytes(5500000).CopyTo(wfList, 8 + 360 + 92);       // запись 1: частота центра, кГц
                byte[] wfConn = new byte[600];
                BitConverter.GetBytes(1).CopyTo(wfConn, 0);                        // isState: подключено
                Array.Copy(wfBssidB, 0, wfConn, 560, 6);                           // BSSID подключения
                byte[] wfConnOff = (byte[])wfConn.Clone();
                BitConverter.GetBytes(4).CopyTo(wfConnOff, 0);                     // isState: отключено
                check(WlanBand.CenterFreqKhz(wfList, wfBssidB) == 5500000 && WlanBand.CenterFreqKhz(wfList, wfBssidA) == 2447000 && WlanBand.CenterFreqKhz(wfList, wfBssidNone) == 0,
                      "wifi: the frequency is taken only from the entry with the same BSSID");
                byte[] wfGot = WlanBand.ConnectedBssid(wfConn);
                check(wfGot != null && wfGot.Length == 6 && wfGot[0] == 0xAA && wfGot[5] == 0xFF && WlanBand.ConnectedBssid(wfConnOff) == null && WlanBand.ConnectedBssid(new byte[10]) == null,
                      "wifi: the connected BSSID is read only when the interface is connected");
                check(WlanBand.BandFromKhz(2447000) == "2,4 ГГц" && WlanBand.BandFromKhz(5500000) == "5 ГГц" && WlanBand.BandFromKhz(5975000) == "6 ГГц" && WlanBand.BandFromKhz(3000000) == null && WlanBand.BandFromKhz(0) == null,
                      "wifi: frequency to band (2,4 / 5 / 6 GHz; anything else is unknown)");
                string wfNow = null, wfErr = null;
                try { wfNow = Info.WifiBand(); } catch (Exception wfEx) { wfErr = wfEx.Message; }
                check(wfErr == null, "wifi: Info.WifiBand does not throw on this PC (now: " + (wfNow ?? "none") + ")");

                // --- результат «Проверка VR»: строки делятся на разделы по заголовкам; карточка раздела строится
                var crBefore = Log.Sink;
                var crRep = CheckReport.Capture(delegate { Log.Head("A"); Log.Ok("x"); Log.Warn("y"); Log.Head("B"); Log.Tip("z"); });
                check(crRep.Count == 2 && crRep[0].Title == "A" && crRep[0].Lines.Count == 2 && crRep[0].Lines[1].Kind == "warn" && crRep[1].Title == "B" && crRep[1].Lines[0].Kind == "tip" && Log.Sink == crBefore,
                      "vr report: lines are grouped under their heading and the log sink is restored");
                check(new CheckSectionCard(crRep[0], Ui.Px(700)).CardHeight > 0, "vr report: a section card is built and has a height");

                // --- сбор результата действия: заголовок начинает раздел; заголовок окна не повторяется в карточке
                var rcCol = new ResultCollector();
                rcCol.Add("Заголовок", "head");
                rcCol.Add("строка", "ok");
                check(rcCol.Sections.Count == 1 && rcCol.HasLines && rcCol.Sections[0].Title == "Заголовок" && rcCol.Sections[0].Lines[0].Kind == "ok",
                      "result collector: a heading starts a section and its lines are kept");
                check(CheckReport.TakeTitle(rcCol.Sections, "запасной") == "Заголовок" && rcCol.Sections[0].Title == "" && CheckReport.TakeTitle(new List<CheckSection>(), "запасной") == "запасной",
                      "result window: the first heading becomes the title and is not repeated in the card");

                // --- сбор данных VR только читает систему и не должен падать
                VrState vhNow = null;
                string vhErr = null;
                try { vhNow = VrHealth.Collect(); } catch (Exception vhEx) { vhErr = vhEx.Message; }
                check(vhErr == null && vhNow != null, "vr health: collecting the system state does not throw" + (vhErr != null ? " (" + vhErr + ")" : ""));

                // --- схемы питания: какую оставить и какие копии лишние (чистая логика, без powercfg)
                var pwPlans = new List<KeyValuePair<string, string>> {
                    new KeyValuePair<string, string>("aaaaaaaa-0000-0000-0000-000000000001", "Игровой оптимизатор"),
                    new KeyValuePair<string, string>("aaaaaaaa-0000-0000-0000-000000000002", "VR Optimizer"),
                    new KeyValuePair<string, string>("aaaaaaaa-0000-0000-0000-000000000003", "Game Optimizer") };
                const string pwA = "aaaaaaaa-0000-0000-0000-000000000001", pwB = "aaaaaaaa-0000-0000-0000-000000000002", pwC = "aaaaaaaa-0000-0000-0000-000000000003";
                check(Power.PickKeep(pwPlans, pwB.ToUpperInvariant(), pwA) == pwB && Power.PickKeep(pwPlans, "bbbbbbbb-0000-0000-0000-000000000009", pwC) == pwC && Power.PickKeep(pwPlans, null, "cccccccc-0000-0000-0000-000000000000") == pwA,
                      "power: the kept plan is the active own one, else the saved one, else the first");
                var pwExtra1 = Power.ExtraOf(pwPlans, pwB, pwA);
                var pwExtra2 = Power.ExtraOf(pwPlans, pwA, pwA);
                check(pwExtra1.Count == 1 && pwExtra1[0].Key == pwC && pwExtra2.Count == 2,
                      "power: extra copies are neither the kept nor the active one; the active one is never extra");

                // --- автозапуск: описание задачи (без регистрации) и текущее состояние
                var xml = new XmlDocument();
                xml.LoadXml(Autostart.BuildXml(@"C:\Program Files\Игровой оптимизатор\GameOptimizer.exe", "S-1-5-21-1-2-3-1001"));
                var ns = new XmlNamespaceManager(xml.NameTable); ns.AddNamespace("t", "http://schemas.microsoft.com/windows/2004/02/mit/task");
                string cmd = xml.SelectSingleNode("//t:Command", ns).InnerText, lvl = xml.SelectSingleNode("//t:RunLevel", ns).InnerText, arg = xml.SelectSingleNode("//t:Arguments", ns).InnerText;
                check(cmd == "\"C:\\Program Files\\Игровой оптимизатор\\GameOptimizer.exe\"" && lvl == "HighestAvailable" && arg == "--tray", "autostart task xml: cmd=" + cmd + " level=" + lvl + " args=" + arg);
                sb.AppendLine("autostart now: " + (Autostart.TaskCommand() ?? "off") + " | why not: " + (Autostart.WhyNot() ?? "-"));

                // --- отчёт после игры: искусственная игра — горячо, видеопамять кончилась, упор в процессор
                var st = new SessionStats();
                for (int k = 0; k < 60; k++)
                {
                    var s = new MonSnapshot { CpuUsage = 55, RamPct = 70, RamTotalGB = 32, Cores = new double[] { 99, 40, 30, 20 } };
                    s.Gpu = new GpuSample { Ok = true, Temp = 70 + k / 3.0, Util = 60, VramUsedMB = 7900, VramTotalMB = 8192, PowerW = 150 };
                    if (k > 40) s.Gpu.Throttle.Add("перегрев (аппаратно)");
                    st.Add(s, false, false);
                }
                var rep = GameReport.Build("Test Game", "fps", DateTime.Now.AddMinutes(-42), DateTime.Now, st, null);
                var kinds = string.Join(",", rep.Notes.Select(n => n[0]));
                check(rep.Notes.Any(n => n[0] == "warn" && n[1].Contains("грелась")) && rep.Notes.Any(n => n[1].Contains("Видеопамяти не хватало")) &&
                      rep.Notes.Any(n => n[1].Contains("сбрасывала частоты")) && rep.Notes.Any(n => n[1].Contains("упиралось в процессор")),
                      "game report notes: " + kinds + " | " + rep.Line);
                var round = GameReport.FromDict((IDictionary<string, object>)new JavaScriptSerializer().DeserializeObject(new JavaScriptSerializer().Serialize(rep.ToDict())));
                check(round.Game == rep.Game && round.Notes.Count == rep.Notes.Count && Math.Abs(round.MaxGpuTemp - rep.MaxGpuTemp) < 0.2 && round.Minutes == rep.Minutes,
                      "game report save/load: " + round.Line);
                var calm = new SessionStats();
                for (int k = 0; k < 40; k++) calm.Add(new MonSnapshot { CpuUsage = 20, RamPct = 40, Cores = new double[] { 30 }, Gpu = new GpuSample { Temp = 60, Util = 40 } }, false, false);
                var rep2 = GameReport.Build("Calm", "quality", DateTime.Now.AddMinutes(-5), DateTime.Now, calm, null);
                check(rep2.Notes.All(n => n[0] != "warn"), "calm game has no warnings: " + string.Join(" | ", rep2.Notes.Select(n => n[1])));

                // --- очистка кэша: удаляет только своё, по ссылке наружу не ходит
                string cache = Path.Combine(tmp, "cache"), outside = Path.Combine(tmp, "outside");
                Directory.CreateDirectory(Path.Combine(cache, "sub")); Directory.CreateDirectory(outside);
                File.WriteAllText(Path.Combine(cache, "a.bin"), new string('x', 1000));
                File.WriteAllText(Path.Combine(cache, @"sub\b.bin"), new string('y', 500));
                File.WriteAllText(Path.Combine(outside, "victim.txt"), "must stay");
                string junction = Path.Combine(cache, "link");
                string o;
                Util.Run(Util.SysPath("cmd.exe"), "/c mklink /J \"" + junction + "\" \"" + outside + "\"", out o);
                bool hasJunction = Directory.Exists(junction);
                var item = new CleanItem { Key = "test", Title = "test" };
                item.Dirs.Add(cache);
                int failed;
                long freed = Cleanup.Clean(item, out failed);
                check(!File.Exists(Path.Combine(cache, "a.bin")) && !File.Exists(Path.Combine(cache, @"sub\b.bin")) && File.Exists(Path.Combine(outside, "victim.txt")) && freed == 1500,
                      "cleanup: freed=" + freed + " failed=" + failed + " junction made=" + hasJunction + " victim kept=" + File.Exists(Path.Combine(outside, "victim.txt")));
                check(!Cleanup.SafeRoot(junction) || !hasJunction, "cleanup refuses a folder that is a link: " + !Cleanup.SafeRoot(junction));
                try { if (hasJunction) Directory.Delete(junction); } catch { }
                var items = Cleanup.Items();
                sb.AppendLine("cleanup items (read-only): " + string.Join("; ", items.Select(x => x.Key + "=" + Util.FormatSize(x.Bytes / 1048576.0) + " in " + x.Dirs.Count + " dirs")));

                // --- VR: модели шлемов
                var fams = new[] { "Oculus Quest2", "Meta Quest 3", "Meta Quest 3S", "eureka", "panther", "seacliff", "Valve Index", "Vive Pro 2", "quest2", "" };
                var want = new[] { "quest2", "quest3", "quest3s", "quest3", "quest3s", "questpro", "index", "vivepro2", "quest2", "" };
                var got = fams.Select(Headset.FamilyOf).ToArray();
                check(got.SequenceEqual(want), "headset families: " + string.Join(",", got));
                var hs = Headset.Detect();
                sb.AppendLine(string.Format("headset (real, read-only): found={0} family={1} name={2} conn={3} driver={4} hzNow={5} cableNow={6} seen={7} sources={8} battery={9}/{10} ctrls={11}",
                    hs.Found, hs.Family, hs.Name, hs.Connection, hs.Driver, hs.HzNow, hs.CableNow, hs.Seen, string.Join("+", hs.Sources), hs.BatteryL, hs.BatteryR, string.Join("+", hs.Controllers)));
                using (var art = HeadsetArt.Draw(hs.Family, 176, 112, !hs.Found)) check(art.Width == 176, "headset picture drawn");

                // --- OpenXR (только чтение)
                var rts = OpenXr.Runtimes();
                string act = OpenXr.Active();
                sb.AppendLine("openxr runtimes: " + string.Join("; ", rts.Select(r => r.Name + " = " + r.Path)) + " | active=" + act + " (" + (act == null ? "-" : OpenXr.FriendlyName(act)) + ")");
                check(string.IsNullOrEmpty(act) || OpenXr.IsKnownRuntime(act), "active openxr runtime is in the list");
                check(!OpenXr.IsKnownRuntime(@"C:\Windows\System32\drivers\etc\hosts") && !OpenXr.IsKnownRuntime(""), "unknown file is not accepted as openxr runtime");
                check(!Backup.IsAllowed(new RegEntry { Path = OpenXr.KeyPath, Name = "ActiveRuntime", Existed = true, Value = Path.Combine(tmp, "evil.json") }) &&
                      !Backup.IsAllowed(new RegEntry { Path = OpenXr.KeyPath, Name = "Other", Existed = false }),
                      "rollback will not set openxr to a planted file");

                // --- SteamVR: наборы и запись настроек на копии файла
                string real = Vr.VrSettingsPath();
                var all = SteamVrSettings.Load();
                double r0 = SteamVrSettings.Recommended(all, 2);
                sb.AppendLine("steamvr: file=" + (real ?? "-") + " now: " + (all == null ? "-" : SteamVrSettings.Current(all)) + " | recommended scale=" + r0 + " preset=" + SteamVrSettings.RecommendedPreset(r0));
                foreach (var p in SteamVrSettings.Presets)
                    sb.AppendLine("  plan " + p + ": " + string.Join(", ", SteamVrSettings.Plan(p, hs, r0).Select(kv => kv.Key + "=" + kv.Value)));
                string copy = Path.Combine(tmp, "steamvr.vrsettings");
                if (real != null && File.Exists(real)) File.Copy(real, copy);
                else File.WriteAllText(copy, "{\n   \"steamvr\" : {\n      \"supersampleScale\" : 1.2,\n      \"supersampleManualOverride\" : true\n   }\n}\n");
                string before = File.ReadAllText(copy);
                Vr.SettingsOverride = copy;
                Backup.OverrideDir = Path.Combine(tmp, "backup");
                if (Vr.SteamVrRunning()) sb.AppendLine("SKIP steamvr write test: SteamVR is running");
                else
                {
                    string e1 = SteamVrSettings.Apply(SteamVrSettings.Plan("smooth", hs, 1.5));
                    var after = SteamVrSettings.Section(SteamVrSettings.Load());
                    check(e1 == null && Vr.Val(after, "supersampleManualOverride") is bool && (bool)Vr.Val(after, "supersampleManualOverride") &&
                          Math.Abs(Convert.ToDouble(Vr.Val(after, "supersampleScale")) - 0.8) < 0.001 && Vr.Val(after, "enableHomeApp") is bool && !(bool)Vr.Val(after, "enableHomeApp"),
                          "steamvr preset written: " + (e1 ?? "ok") + " now " + SteamVrSettings.Current(SteamVrSettings.Load()));
                    string e2 = SteamVrSettings.Apply(SteamVrSettings.Plan("quality", hs, 1.5));   // второй раз — копия «как было» не перезаписывается
                    string e3 = SteamVrSettings.Restore();
                    var a = new JavaScriptSerializer().Serialize(new JavaScriptSerializer().DeserializeObject(before));
                    var b = new JavaScriptSerializer().Serialize(new JavaScriptSerializer().DeserializeObject(File.ReadAllText(copy)));
                    check(e2 == null && e3 == null && a == b && !SteamVrSettings.HasBackup, "steamvr restore gives the original settings back (" + (e2 ?? "ok") + "/" + (e3 ?? "ok") + ")");
                    check(File.ReadAllText(copy).Contains("\n   \"steamvr\" : {"), "steamvr file keeps its 3-space format");
                }

                // --- сводка о компьютере («Главное», «Мониторинг»)
                check(PcSummary.CleanCpu("Intel(R) Core(TM) Ultra 7 265F") == "Intel Core Ultra 7 265F" &&
                      PcSummary.CleanCpu("AMD Ryzen 7 7800X3D 8-Core Processor") == "AMD Ryzen 7 7800X3D" &&
                      PcSummary.CleanCpu("Intel(R) Core(TM) i5-8250U CPU @ 1.60GHz") == "Intel Core i5-8250U", "cpu names cleaned");
                check(PcSummary.ShortMaker("ASUSTeK COMPUTER INC.") == "ASUS" && PcSummary.ShortMaker("Micro-Star International Co., Ltd.") == "MSI" &&
                      PcSummary.ShortMaker("Acer") == "Acer", "maker names shortened");
                check(PcSummary.Bytes(2000398934016) == string.Format("{0:0.00} ТБ", 1.82) && PcSummary.Bytes(729.7 * 1073741824.0) == string.Format("{0:0.#} ГБ", 729.7),
                      "sizes: " + PcSummary.Bytes(2000398934016) + ", " + PcSummary.Bytes(729.7 * 1073741824.0));
                var pcs = PcSummary.Read();
                sb.AppendLine("pc summary: " + pcs.Platform + " | " + pcs.Cpu + " | " + pcs.Gpu + " | " + pcs.Ram + " | " + pcs.Storage + " | " + pcs.Windows + " | apps " + pcs.Apps);
                check(pcs.Cpu != "—" && pcs.Ram != "—" && pcs.Windows != "—" && pcs.Apps > 0, "pc summary read");
                long nrx, ntx;
                bool net = PcLive.NetTotals(out nrx, out ntx);
                var drv = PcLive.Drives();
                sb.AppendLine("live: uptime " + PcLive.UptimeText + " | processes " + PcLive.Processes() + " | services " + PcLive.RunningServices() +
                              " | net " + net + " " + PcSummary.Bytes(nrx) + "/" + PcSummary.Bytes(ntx) + " | drives " + string.Join(", ", drv.Select(d => d.Name + (d.System ? "*" : "") + " " + PcSummary.Bytes(d.Total - d.Free) + "/" + PcSummary.Bytes(d.Total))));
                check(PcLive.Uptime.TotalSeconds > 0 && PcLive.Processes() > 10 && PcLive.RunningServices() > 10 && drv.Any(d => d.System), "live counters work");

                // --- разное железо: видеокарты (встроенная или отдельная, производитель, поколение), процессоры, память
                var gpus = new[] {
                    // название, встроенная?, производитель, поколение NVIDIA (DLSS), поколение AMD, FSR 4.1
                    new object[] { "NVIDIA GeForce RTX 5070", false, "nvidia", 5, 0, false },
                    new object[] { "NVIDIA GeForce RTX 4060 Laptop GPU", false, "nvidia", 4, 0, false },
                    new object[] { "NVIDIA GeForce RTX 3050 Ti Laptop GPU", false, "nvidia", 3, 0, false },
                    new object[] { "NVIDIA GeForce RTX 2080 SUPER", false, "nvidia", 2, 0, false },
                    new object[] { "NVIDIA GeForce GTX 1660 SUPER", false, "nvidia", 1, 0, false },
                    new object[] { "NVIDIA GeForce GTX 1050 Ti", false, "nvidia", 1, 0, false },
                    new object[] { "NVIDIA GeForce MX450", false, "nvidia", 1, 0, false },   // как GTX: без RTX и DLSS
                    new object[] { "AMD Radeon RX 9070 XT", false, "amd", 0, 4, true },
                    new object[] { "AMD Radeon RX 7800 XT", false, "amd", 0, 3, true },
                    new object[] { "AMD Radeon RX 7600S", false, "amd", 0, 3, true },
                    new object[] { "AMD Radeon RX 6600", false, "amd", 0, 2, true },
                    new object[] { "AMD Radeon RX 5700 XT", false, "amd", 0, 1, false },
                    new object[] { "Radeon RX 580 Series", false, "amd", 0, 0, false },
                    new object[] { "AMD Radeon(TM) Graphics", true, "amd", 0, 0, false },
                    new object[] { "AMD Radeon 780M Graphics", true, "amd", 0, 3, false },
                    new object[] { "AMD Radeon(TM) 890M Graphics", true, "amd", 0, 3, true },
                    new object[] { "AMD Radeon 8060S Graphics", true, "amd", 0, 3, true },
                    new object[] { "AMD Radeon(TM) RX Vega 10 Graphics", true, "amd", 0, 0, false },
                    new object[] { "AMD Radeon(TM) Vega 8 Graphics", true, "amd", 0, 0, false },
                    new object[] { "Radeon RX Vega 64", false, "amd", 0, 0, false },
                    new object[] { "Intel(R) UHD Graphics 620", true, "intel", 0, 0, false },
                    new object[] { "Intel(R) Iris(R) Xe Graphics", true, "intel", 0, 0, false },
                    new object[] { "Intel(R) Arc(TM) Graphics", true, "intel", 0, 0, false },
                    new object[] { "Intel(R) Arc(TM) 140V GPU (16GB)", true, "intel", 0, 0, false },
                    new object[] { "Intel(R) Arc(TM) A770 Graphics", false, "intel", 0, 0, false },
                    new object[] { "Intel(R) Arc(TM) B580 Graphics", false, "intel", 0, 0, false },
                    new object[] { "Intel(R) Arc(TM) Pro A60", false, "intel", 0, 0, false }
                };
                var bad = new List<string>();
                foreach (var gg in gpus)
                {
                    string n = (string)gg[0];
                    if (Info.IsIntegratedName(n) != (bool)gg[1]) bad.Add(n + ": integrated=" + Info.IsIntegratedName(n));
                    if (GpuVendor.Of(n) != (string)gg[2]) bad.Add(n + ": vendor=" + GpuVendor.Of(n));
                    if ((string)gg[2] == "nvidia" && NvTech.Generation(n) != (int)gg[3]) bad.Add(n + ": nv gen=" + NvTech.Generation(n));
                    if ((string)gg[2] == "amd" && AmdGpu.Generation(n) != (int)gg[4]) bad.Add(n + ": amd gen=" + AmdGpu.Generation(n));
                    if ((string)gg[2] == "amd" && AmdGpu.Fsr41(n) != (bool)gg[5]) bad.Add(n + ": fsr4.1=" + AmdGpu.Fsr41(n));
                }
                check(bad.Count == 0, gpus.Length + " GPU names: integrated / vendor / generation / FSR 4.1" + (bad.Count > 0 ? " — " + string.Join("; ", bad) : ""));
                // главная видеокарта в разных сочетаниях
                Func<string[], double[], string> pick = (names, vram) =>
                {
                    var l = names.Select((nm, i) => new GpuInfo { Name = nm, VramGB = vram[i], Integrated = Info.IsIntegratedName(nm), Basic = Info.IsBasicName(nm) }).ToList();
                    var p = GpuVendor.Pick(l);
                    return p == null ? "-" : p.Name;
                };
                var combos = new[] {
                    new object[] { new[] { "AMD Radeon(TM) Graphics", "NVIDIA GeForce RTX 4060 Laptop GPU" }, new[] { 0.5, 8.0 }, "NVIDIA GeForce RTX 4060 Laptop GPU" },
                    new object[] { new[] { "Intel(R) UHD Graphics 770", "AMD Radeon RX 7800 XT" }, new[] { 1.0, 16.0 }, "AMD Radeon RX 7800 XT" },
                    new object[] { new[] { "AMD Radeon(TM) RX Vega 10 Graphics", "NVIDIA GeForce GTX 1650" }, new[] { 2.0, 4.0 }, "NVIDIA GeForce GTX 1650" },
                    new object[] { new[] { "Intel(R) Iris(R) Xe Graphics", "Intel(R) Arc(TM) A370M Graphics" }, new[] { 2.0, 4.0 }, "Intel(R) Arc(TM) A370M Graphics" },
                    new object[] { new[] { "Microsoft Basic Display Adapter", "Intel(R) UHD Graphics 620" }, new[] { 0.0, 1.0 }, "Intel(R) UHD Graphics 620" },
                    new object[] { new[] { "AMD Radeon 780M Graphics" }, new[] { 4.0 }, "AMD Radeon 780M Graphics" }
                };
                var badc = combos.Where(c => pick((string[])c[0], (double[])c[1]) != (string)c[2]).Select(c => string.Join(" + ", (string[])c[0]) + " → " + pick((string[])c[0], (double[])c[1])).ToList();
                check(badc.Count == 0, "main GPU in " + combos.Length + " combinations (laptops, iGPU + card, Arc, basic adapter)" + (badc.Count > 0 ? " — " + string.Join("; ", badc) : ""));
                // только встроенная графика: сильная (780M, 890M, 8060S, Arc в Core Ultra) или обычная (UHD, Iris, Vega)
                check(Checks.StrongIntegrated("AMD Radeon 780M Graphics") && Checks.StrongIntegrated("AMD Radeon(TM) 890M Graphics") && Checks.StrongIntegrated("AMD Radeon 8060S Graphics") &&
                      Checks.StrongIntegrated("Intel(R) Arc(TM) Graphics") && !Checks.StrongIntegrated("Intel(R) UHD Graphics 620") && !Checks.StrongIntegrated("Intel(R) Iris(R) Xe Graphics") &&
                      !Checks.StrongIntegrated("AMD Radeon(TM) Vega 8 Graphics") && !Checks.StrongIntegrated("AMD Radeon(TM) Graphics"), "integrated graphics: strong or basic");
                // процессоры: ноутбучные — без советов про разгон в BIOS
                var cpus = new[] {
                    new object[] { "Intel(R) Core(TM) Ultra 7 265F", false }, new object[] { "Intel(R) Core(TM) i9-14900K", false },
                    new object[] { "Intel(R) Core(TM) i5-8250U CPU @ 1.60GHz", true }, new object[] { "13th Gen Intel(R) Core(TM) i7-13700H", true },
                    new object[] { "Intel(R) Core(TM) i9-14900HX", true }, new object[] { "Intel(R) Core(TM) Ultra 7 155H", true },
                    new object[] { "Intel(R) Core(TM) Ultra 7 258V", true }, new object[] { "AMD Ryzen 7 7800X3D 8-Core Processor", false },
                    new object[] { "AMD Ryzen 5 5600G with Radeon Graphics", false }, new object[] { "AMD Ryzen 7 7840HS w/ Radeon 780M Graphics", true },
                    new object[] { "AMD Ryzen 5 5500U with Radeon Graphics", true }, new object[] { "AMD Ryzen AI 9 HX 370 w/ Radeon 890M", true },
                    new object[] { "AMD Ryzen 9 7945HX with Radeon Graphics", true }
                };
                var badcpu = cpus.Where(c => CpuInfo.IsMobile((string)c[0]) != (bool)c[1]).Select(c => (string)c[0] + " mobile=" + CpuInfo.IsMobile((string)c[0])).ToList();
                check(badcpu.Count == 0, cpus.Length + " CPU names: laptop or desktop" + (badcpu.Count > 0 ? " — " + string.Join("; ", badcpu) : ""));
                check(CpuInfo.OcNote("AMD Ryzen 7 7840HS w/ Radeon 780M Graphics").Contains("ноутбука") && CpuInfo.OcNote("AMD Ryzen 7 7800X3D").Contains("PBO") &&
                      CpuInfo.OcNote("Intel(R) Core(TM) i5-13600K").Contains("K"), "CPU overclock advice: laptop / Ryzen desktop / Intel K");
                // минимум программы: Intel Core i5 3-го поколения (4 ядра); ниже — старые Intel, Pentium/Celeron/Core 2, меньше 4 ядер
                var minCpu = new[] {
                    new object[] { "Intel(R) Core(TM) i5-3470 CPU @ 3.20GHz", 4L, false }, new object[] { "Intel(R) Core(TM) i5-2400 CPU @ 3.10GHz", 4L, true },
                    new object[] { "Intel(R) Core(TM) i5-750 @ 2.67GHz", 4L, true }, new object[] { "Intel(R) Core(TM)2 Quad CPU Q6600 @ 2.40GHz", 4L, true },
                    new object[] { "Intel(R) Pentium(R) G4560 CPU @ 3.50GHz", 2L, true }, new object[] { "Intel(R) Core(TM) i3-3220 CPU @ 3.30GHz", 2L, true },
                    new object[] { "Intel(R) Core(TM) i5-1135G7 @ 2.40GHz", 4L, false }, new object[] { "13th Gen Intel(R) Core(TM) i7-13700H", 14L, false },
                    new object[] { "Intel(R) Core(TM) i5-8250U CPU @ 1.60GHz", 4L, false }, new object[] { "AMD FX-8350 Eight-Core Processor", 8L, false },
                    new object[] { "AMD Ryzen 3 1200 Quad-Core Processor", 4L, false }
                };
                var badMin = minCpu.Where(c => Checks.IsBelowCpuMinimum((string)c[0], (long)c[1]) != (bool)c[2]).Select(c => (string)c[0]).ToList();
                check(badMin.Count == 0, "CPU minimum (Intel Core i5 3rd gen, 4 cores): " + string.Join("; ", badMin));
                // плавный переход: после анимации контрол и страница стоят на своих местах (в том числе при прерванной анимации)
                var slidePanel = new System.Windows.Forms.Panel();
                var slideChild = new System.Windows.Forms.Panel { Top = 40, Height = 30, Width = 50 };
                slidePanel.Controls.Add(slideChild);
                Slide.In(slideChild, 24, 40);
                Slide.In(slideChild, 24, 40);   // второй запуск прерывает первый
                var stackSlide = new StackPanel();
                stackSlide.Controls.Add(new System.Windows.Forms.Panel { Height = 30 });
                stackSlide.PlaySlideIn(24, 40);
                int slideEnd = Environment.TickCount + 2000;
                while ((slideChild.Top != 40 || stackSlide.SlideOffset != 0) && Environment.TickCount < slideEnd) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(5); }
                check(slideChild.Top == 40 && stackSlide.SlideOffset == 0, "slide-in ends in place (child top=" + slideChild.Top + ", offset=" + stackSlide.SlideOffset + ")");
                // раскладка переставила контрол во время анимации — он остаётся на новом месте, а не уезжает
                var slideMoved = new System.Windows.Forms.Panel { Top = 40, Height = 30, Width = 50 };
                slidePanel.Controls.Add(slideMoved);
                Slide.In(slideMoved, 24, 60);
                System.Windows.Forms.Application.DoEvents();
                slideMoved.Top = 10;   // как будто RelayoutInfo поставил таблицу на новое место
                int movedEnd = Environment.TickCount + 2000;
                while (slideMoved.Top != 10 && Environment.TickCount < movedEnd) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(5); }
                System.Threading.Thread.Sleep(120);
                System.Windows.Forms.Application.DoEvents();
                check(slideMoved.Top == 10, "slide keeps the position set by layout (top=" + slideMoved.Top + ")");
                // память: 50 переходов Slide и 50 переходов страницы — сколько остаётся после них (управляемая куча и вся память процесса)
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                long memManagedBefore = GC.GetTotalMemory(true);
                long memPrivateBefore = Process.GetCurrentProcess().PrivateMemorySize64;
                var memPanel = new System.Windows.Forms.Panel();
                var memChild = new System.Windows.Forms.Panel { Top = 40, Height = 30, Width = 50 };
                memPanel.Controls.Add(memChild);
                var memStack = new StackPanel();
                memStack.Controls.Add(new System.Windows.Forms.Panel { Height = 30 });
                long memPeak = memManagedBefore;
                for (int mi = 0; mi < 50; mi++)
                {
                    Slide.In(memChild, 24, 30);
                    memStack.PlaySlideIn(24, 30);
                    int memUntil = Environment.TickCount + 60;
                    while (Environment.TickCount < memUntil) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(2); }
                    memPeak = Math.Max(memPeak, GC.GetTotalMemory(false));
                }
                int memEnd = Environment.TickCount + 300;
                while (Environment.TickCount < memEnd) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(2); }
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                long memManagedAfter = GC.GetTotalMemory(true);
                long memPrivateAfter = Process.GetCurrentProcess().PrivateMemorySize64;
                check(memChild.Top == 40 && memStack.SlideOffset == 0, string.Format("animation memory: managed heap {0} KB -> {1} KB after 50 transitions (peak {2} KB); process private memory {3} MB -> {4} MB",
                    memManagedBefore / 1024, memManagedAfter / 1024, memPeak / 1024, memPrivateBefore / 1048576, memPrivateAfter / 1048576));
                memPanel.Dispose(); memStack.Dispose();
                // папка программы: английское имя; при переезде копируются папки (models, pawnio), старые exe — нет
                check(Install.FolderName == "GameOptimizer" && Install.DefaultDir.EndsWith("\\GameOptimizer") && Install.AppName == "Игровой оптимизатор" &&
                      !Install.NeedsFolderMove(), "install folder is GameOptimizer; not moving in the test");
                string copyFrom = Path.Combine(Path.GetTempPath(), "go-copy-" + Guid.NewGuid().ToString("N")), copyTo = copyFrom + "-to";
                Directory.CreateDirectory(Path.Combine(copyFrom, "models")); Directory.CreateDirectory(Path.Combine(copyFrom, "pawnio"));
                File.WriteAllText(Path.Combine(copyFrom, "GameOptimizer.exe"), "exe");
                File.WriteAllText(Path.Combine(copyFrom, "GameOptimizer.old.exe"), "old");
                File.WriteAllText(Path.Combine(copyFrom, "models", "a.fbx"), "123");
                File.WriteAllText(Path.Combine(copyFrom, "pawnio", "IntelMSR.bin"), "abcd");
                bool treeOk = Install.CopyTree(copyFrom, copyTo);
                check(treeOk && File.Exists(Path.Combine(copyTo, "models", "a.fbx")) && File.Exists(Path.Combine(copyTo, "pawnio", "IntelMSR.bin")) &&
                      !File.Exists(Path.Combine(copyTo, "GameOptimizer.exe")) && !File.Exists(Path.Combine(copyTo, "GameOptimizer.old.exe")), "CopyTree copies the folders and skips old exe copies");
                check(Install.CopiedAll(copyFrom, copyTo), "CopiedAll: everything is in the new folder");
                File.WriteAllText(Path.Combine(copyFrom, "extra.txt"), "not copied");
                check(!Install.CopiedAll(copyFrom, copyTo), "CopiedAll: a file missing in the new folder blocks cleanup");
                try { Directory.Delete(copyFrom, true); Directory.Delete(copyTo, true); } catch { }
                // полная цепочка переезда со старым названием — в песочнице (TestRoot): старая папка уходит только после проверки
                string savedTestRoot = Install.TestRoot, chainRoot = Path.Combine(Path.GetTempPath(), "go-root-" + Guid.NewGuid().ToString("N"));
                Install.TestRoot = chainRoot;
                string chainKey = Install.UninstallKey;   // ключ теста (с -SelfTest), запоминаем, пока TestRoot установлен
                try
                {
                    string legacyPf = Install.LegacyPfDir, newPf = Path.Combine(chainRoot, "pf-new");
                    Directory.CreateDirectory(Path.Combine(legacyPf, "models")); Directory.CreateDirectory(Path.Combine(legacyPf, "pawnio"));
                    File.Copy(System.Windows.Forms.Application.ExecutablePath, Path.Combine(legacyPf, "GameOptimizer.exe"), true);
                    File.WriteAllText(Path.Combine(legacyPf, "models", "a.fbx"), "123");
                    File.WriteAllText(Path.Combine(legacyPf, "pawnio", "IntelMSR.bin"), "abcd");
                    string movedExe = Install.MoveInstall(legacyPf, newPf);
                    check(File.Exists(movedExe) && File.Exists(Path.Combine(newPf, "models", "a.fbx")) && File.Exists(Path.Combine(newPf, "pawnio", "IntelMSR.bin")),
                          "migration copies the exe and the models / pawnio folders");
                    check(Install.InstalledDir() != null && Install.SameDir(Install.InstalledDir(), newPf), "migration: registry points to the new folder");
                    Install.CleanupLegacy();
                    check(!Directory.Exists(legacyPf) && File.Exists(Path.Combine(newPf, "pawnio", "IntelMSR.bin")), "old folder with the Russian name is removed after the copy");
                }
                finally
                {
                    try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(chainKey, false); } catch { }   // только тестовый ключ
                    Install.TestRoot = savedTestRoot;
                    try { Directory.Delete(chainRoot, true); } catch { }
                }
                // разгон процессора по плате: чипсет, совместимость, текст без лишних пробелов
                check(CpuInfo.Chipset("Acer H810M41") == "H810" && CpuInfo.Chipset("ROG STRIX Z790-E GAMING") == "Z790" &&
                      CpuInfo.Chipset("MSI MAG B650 TOMAHAWK") == "B650" && CpuInfo.Chipset("Generic board") == null, "chipset from board name");
                check(CpuInfo.OcNote("Intel(R) Core(TM) Ultra 7 265K", "ROG STRIX Z890-E").Contains("на плате Z-серии") &&
                      CpuInfo.OcNote("Intel(R) Core(TM) Ultra 7 265K", "Acer H810M41").Contains("не подходит") &&
                      CpuInfo.OcNote("Intel(R) Core(TM) Ultra 7 265F", "ROG STRIX Z890-E").Contains("буквой K"), "CPU overclock vs motherboard");
                check(!CpuInfo.OcNote("Intel(R) Core(TM) Ultra 7 265K", "").Contains("  "), "no double spaces when the board is unknown");
                // возврат разгона: только если драйвер сбросил частоты к заводским
                check(Tuning.NeedsRestore(0, 0, 100, 500) && !Tuning.NeedsRestore(100, 500, 100, 500) &&
                      !Tuning.NeedsRestore(0, 300, 100, 500) && !Tuning.NeedsRestore(0, 0, 0, 0), "overclock restore only from factory clocks");
                // после аварийного закрытия вентиляторы могли остаться на ручном режиме: без прав администратора программа должна сказать об этом,
                // и флаг не должен сниматься, пока автоматика не вернулась (только в обычном запуске, без прав — и без изменения железа)
                if (!Util.IsAdmin())
                {
                    string fanDir = Path.Combine(Path.GetTempPath(), "go-fan-test-" + Guid.NewGuid().ToString("N"));
                    string fanOld = Backup.OverrideDir;
                    try
                    {
                        Backup.OverrideDir = fanDir;
                        Tuning.FanTaken = true;
                        Tuning.Save();
                        Tuning.FanTaken = false;
                        string fanNote = Tuning.Startup();
                        check(fanNote != null && fanNote.Contains("администратора") && Tuning.FanTaken, "fan: after a crash, a start without admin rights says so and keeps the flag");
                        Tuning.FanTaken = false;
                    }
                    finally { Backup.OverrideDir = fanOld; try { Directory.Delete(fanDir, true); } catch { } }
                }
                // ссылки запуска игр через Steam и Epic
                check(Profiles.LaunchUrl(new GameInfo { Source = "Steam", AppId = "730" }) == "steam://rungameid/730" &&
                      Profiles.LaunchUrl(new GameInfo { Source = "Steam" }) == null &&
                      Profiles.LaunchUrl(new GameInfo { Source = "Epic", AppName = "Fortnite" }) == "com.epicgames.launcher://apps/Fortnite?action=launch&silent=true", "game launch links");
                // главный exe игры: не инструменты разработчика (CS2: cs2.exe, а не vconsole2.exe)
                check(Profiles.LooksLikeMainExe("cs2.exe") && !Profiles.LooksLikeMainExe("vconsole2.exe") &&
                      !Profiles.LooksLikeMainExe("UnityCrashHandler64.exe") && !Profiles.LooksLikeMainExe("readme.txt"), "game main exe skips tools");
                // 3D-модели: есть грани и все номера вершин в них существуют
                var models = new[] { Model3DFactory.Headset("quest2"), Model3DFactory.Headset("index"), Model3DFactory.Headset("beyond"), Model3DFactory.Tower(), Model3DFactory.Gpu() };
                check(models.All(md => md.F.Count > 10 && md.C.Count == md.F.Count && md.UV.Count == md.F.Count && md.Tex.Count == md.F.Count && md.F.All(f => f.All(vi => vi >= 0 && vi < md.V.Count))), "3D models: faces point at real vertices");
                check(FbxReader.Load(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "no-such-model-xyz.fbx"), System.Drawing.Color.White) == null, "FBX reader: missing file gives no model");
                // датчики: минимум, максимум и среднее; нет данных — «—»; до первого замера — только заголовки групп
                var sst = new SensorStat(); sst.Add(2); sst.Add(5); sst.Add(3);
                check(sst.Min == 2 && sst.Max == 5 && Math.Abs(sst.Avg - 10.0 / 3) < 1e-9 && SensorFmt.Num(double.NaN, 0, "°C") == "—" && SensorFmt.Num(62, 0, "°C") == "62 °C", "sensors: min, max, average, dash when no data");
                var snap = new MonSnapshot { RamTotalGB = 32, RamUsedGB = 12, RamPct = 37 };
                check(Sensors.Build(new MonSnapshot(), 0).Count == 1 && Sensors.Build(snap, 0).Count == 5 && Sensors.Build(snap, 0).All(gr => gr.Items.Count > 0),
                    "sensors: waiting line before first snapshot, five groups after");
                // по ядрам: одна строка на каждое ядро, со своей загрузкой
                var coreSnap = new MonSnapshot { RamTotalGB = 32, RamUsedGB = 12, RamPct = 37, Cores = new double[] { 10, 90, 0, 55 } };
                var coreRows = Sensors.Build(coreSnap, 4).Where(gr => gr.Title == "Процессор").SelectMany(gr => gr.Items).Where(it => it.Key != null && it.Key.StartsWith("cpu.core")).ToList();
                check(coreRows.Count == 4 && coreRows[1].Name == "Ядро 2" && coreRows[1].Value == 90, "per-core rows: one line per core with its load (" + coreRows.Count + ")");
                // видеокарта NVIDIA без оборотов и запаса до перегрева (так бывает на ноутбуках): рядом с прочерком — причина
                var nvNoFan = new MonSnapshot { RamTotalGB = 32, RamUsedGB = 12, RamPct = 37, Gpu = new GpuSample { Ok = true, Name = "NVIDIA GeForce RTX 3050 Laptop GPU", Temp = 70, Util = 30 } };
                var nvGroup = Sensors.Build(nvNoFan, 4).FirstOrDefault(gr => gr.Title == "NVIDIA GeForce RTX 3050 Laptop GPU");
                check(nvGroup != null && nvGroup.Items.Any(it => it.Name == "Почему нет оборотов" && it.Text != null) && nvGroup.Items.Any(it => it.Name == "Почему нет запаса до перегрева" && it.Text != null),
                    "sensors: NVIDIA card without fan speed or headroom says why");
                // модуль PawnIO, вшитый в программу, — ровно тот, чей хеш закреплён (иначе программа его не примет)
                var embeddedModule = PawnIoCpu.EmbeddedModule();
                using (var embSha = System.Security.Cryptography.SHA256.Create())
                    check(embeddedModule != null && BitConverter.ToString(embSha.ComputeHash(embeddedModule)).Replace("-", "") == PawnIoCpu.ModuleSha256, "PawnIO module built into the program has the pinned hash");
                // установка мода из папки: исполняемые не переносятся, главный exe ищется в Win64 игры, старый файл сохраняется как .bak
                string dmRoot = Path.Combine(Path.GetTempPath(), "go-dlssmod-" + Guid.NewGuid().ToString("N"));
                string dmSrc = Path.Combine(dmRoot, "mod"), dmGame = Path.Combine(dmRoot, "game");
                string dmWin = Path.Combine(dmGame, "Stalker2", "Binaries", "Win64"), dmEngine = Path.Combine(dmGame, "Engine", "Binaries", "Win64");
                Directory.CreateDirectory(Path.Combine(dmSrc, "sub")); Directory.CreateDirectory(dmWin); Directory.CreateDirectory(dmEngine);
                File.WriteAllText(Path.Combine(dmSrc, "dxgi.dll"), "new-dxgi");
                File.WriteAllText(Path.Combine(dmSrc, "sub", "nvngx_dlssnr.dll"), "new-nv");
                File.WriteAllText(Path.Combine(dmSrc, "installer.exe"), "bad");
                File.WriteAllText(Path.Combine(dmSrc, "setup.bat"), "bad");
                File.WriteAllText(Path.Combine(dmWin, "Stalker2-Win64-Shipping.exe"), "x");
                File.WriteAllText(Path.Combine(dmEngine, "CrashReportClient.exe"), "x");
                File.WriteAllText(Path.Combine(dmWin, "dxgi.dll"), "old-dxgi");
                var dmPlan = DlssModInstall.Plan(dmSrc);
                check(dmPlan.Count == 2 && !dmPlan.Any(p => p.EndsWith(".exe") || p.EndsWith(".bat")) && DlssModInstall.HasDll(dmPlan), "mod install: plan skips programs and scripts, keeps dll files");
                // наша сборка: подпись от sign-dlss-build.ps1 принимается, подмена архива и отсутствие подписи — нет
                const string obSha = "f9e764f670ae17f1a85965e53ac3fe6610983b55c5a21da1a5f7f6bc779c252e";
                const string obSig = "OVsq7fVkIJJT7ifdoWszzrzgNMgjpkuehc1ddU3hJD7QVRPrWsf8x3hpGgDCZNSDUpXlDdgd/0SPMAdH/HmmW6BHavM6UyN0tCqE8AOCp46EWOrfs1LLHfbfBx1C/73yJ6mdR/ysP1DS+heNC7Me2s3HhyqNacWSzrCOE4zR2cVjANEP2HxyH1lNGZp/emRJ3Uhgtvkbo7dCx+LGQHA6ePCoBQhqjV8Yk1OnRlWLZbdldS06X9LlnOuP9f3PqW6qNu7yXqkvW0zXzyGMrUyJj4MVLoVO5WMoNC1Jg7nrn8TKdrjh9AlgnKa6JYp/Hqi5UvxqoSr5KK1OjHfA91WVcuQN3TGSRWtrdNjJCH2rMSadYfFL2o2iEaK/gCZ/c6j+3L5t5qMvx1lXP0byhg2x8AeeYqsptNl9hBFmFdltBOJ3yF99fkgM6xhSuqKFdvsFbJS+QVj1kB16LdFawKB6DIJ2Pozs3VS83E55LFS/uDYcAWap/adYHk2oJDNAWV1f";
                check(OurDlssBuild.SignatureOk(obSha, obSig), "our build: signature from sign-dlss-build.ps1 is accepted");
                check(!OurDlssBuild.SignatureOk(obSha.Substring(0, 63) + "f", obSig), "our build: changed archive hash is refused");
                check(!OurDlssBuild.SignatureOk(obSha, ""), "our build: missing signature is refused");
                check(DlssModInstall.FindGameFolder(dmGame) == dmWin,"mod install: game folder is the Win64 with the game exe, not the engine tools folder");
                var dmLog = DlssModInstall.Copy(dmSrc, dmWin, dmPlan);
                string dmBak = Directory.GetFiles(dmWin, "dxgi.dll.bak-*").FirstOrDefault();
                check(File.ReadAllText(Path.Combine(dmWin, "dxgi.dll")) == "new-dxgi" && dmBak != null && File.ReadAllText(dmBak) == "old-dxgi" &&
                      File.Exists(Path.Combine(dmWin, "sub", "nvngx_dlssnr.dll")) && dmLog.All(l => !l.Error), "mod install: copies files, keeps the old dll as .bak");
                try { Directory.Delete(dmRoot, true); } catch { }
                // архивы мода: вариант и серия из названия, нужный архив под видеокарту, распаковка без «../» и программ
                var arcNames = new[] {
                    "OptiScaler DLSS 5 NR for RTX 40 series 2533 1 2026-09-04T22-47Z RqxkLxsZ2.zip",
                    "OptiScaler DLSS 5 NR for RTX 50 series 2533 1 2026-09-04T22-47Z GROhYO9Av.zip",
                    "OptiScaler DLSS NR PreSR Multipass for RTX20-30-40 2533 1 2026-09-11T22-33Z m28tJ8I9m.zip",
                    "OptiScaler DLSS NR PreSR Multipass for RTX50 2533 1 2026-09-11T22-34Z 5XCFfCkTA.zip",
                    "OptiScaler-DLSSNR-v0.1.1-dlssnr.zip",
                    "RenoDx DLSS 5 NR FULL BINARIES for RTX 40 series 2533 2 2026-08-30T14-29Z MOu6RuXZp.zip",
                    "RenoDx DLSS 5 NR FULL BINARIES for RTX 50 series 2533 1 2026-08-30T11-30Z lh6Cy6moE.zip" };
                var arcItems = arcNames.Select(n => DlssArchive.Parse(Path.Combine("C:\\mods", n))).Where(x => x != null).ToList();
                check(arcItems.Count == 6 && !arcItems.Any(x => x.Name.StartsWith("OptiScaler-DLSSNR", StringComparison.Ordinal)), "archives: variant and RTX series come from the name; an archive without a series is skipped");
                var pick50 = DlssArchive.Pick(arcItems, "OptiScaler", 5);
                check(pick50 != null && pick50.Name.Contains("50 series 2533") && !pick50.PreSR, "archives: RTX 50 gets the plain OptiScaler build, not PreSR");
                var pick40 = DlssArchive.Pick(arcItems, "OptiScaler", 4);
                check(pick40 != null && pick40.Name.Contains("40 series 2533"), "archives: RTX 40 gets the archive made for the 40 series");
                var pick30 = DlssArchive.Pick(arcItems, "OptiScaler", 3);
                var pick20 = DlssArchive.Pick(arcItems, "OptiScaler", 2);
                check(pick30 != null && pick30.Name.Contains("RTX20-30-40") && pick20 != null && pick20.Name.Contains("RTX20-30-40"), "archives: RTX 20 and RTX 30 get the shared 20-30-40 archive");
                var pickRenoDx30 = DlssArchive.Pick(arcItems, "RenoDx", 3);
                var pickRenoDx40 = DlssArchive.Pick(arcItems, "RenoDx", 4);
                check(pickRenoDx30 == null && pickRenoDx40 != null && pickRenoDx40.Name.Contains("40 series"), "archives: RenoDx has no RTX 30 archive, RTX 40 gets its own");
                string arcRoot = Path.Combine(Path.GetTempPath(), "go-arc-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(arcRoot);
                string arcZip = Path.Combine(arcRoot, "RenoDx DLSS 5 NR FULL BINARIES for RTX 50 series test.zip");
                using (var zs = new System.IO.Compression.ZipArchive(File.Create(arcZip), System.IO.Compression.ZipArchiveMode.Create))
                {
                    using (var w1 = new StreamWriter(zs.CreateEntry("DLSS_5_full_binaries/dxgi.dll").Open())) w1.Write("dx");
                    using (var w2 = new StreamWriter(zs.CreateEntry("DLSS_5_full_binaries/setup.exe").Open())) w2.Write("bad");
                    using (var w3 = new StreamWriter(zs.CreateEntry("../escape.dll").Open())) w3.Write("bad");
                }
                string arcOut = Path.Combine(arcRoot, "out");
                DlssArchive.Extract(arcZip, arcOut);
                string arcMod = DlssArchive.ModRoot(arcOut);
                check(File.Exists(Path.Combine(arcMod, "dxgi.dll")) && !File.Exists(Path.Combine(arcMod, "setup.exe")), "archives: the mod is taken from its folder, programs are not extracted");
                check(!File.Exists(Path.Combine(arcRoot, "escape.dll")) && !File.Exists(Path.Combine(arcOut, "escape.dll")), "archives: a path that leaves the folder is not extracted");
                try { Directory.Delete(arcRoot, true); } catch { }
                // настоящие архивы мода: только если указана папка в переменной GO_DLSS_ARCHIVES. Распаковка во временную папку, в игру ничего не копируется
                string realDir = Environment.GetEnvironmentVariable("GO_DLSS_ARCHIVES");
                if (!string.IsNullOrEmpty(realDir) && Directory.Exists(realDir))
                {
                    var realItems = DlssArchive.Scan(realDir);
                    check(realItems.Count >= 4, "real archives: the folder has mod archives the program understands (" + realItems.Count + ")");
                    foreach (var realVariant in new[] { "OptiScaler", "RenoDx" })
                        foreach (int rgen in new[] { 2, 3, 4, 5 })
                        {
                            var realPick = DlssArchive.Pick(realItems, realVariant, rgen);
                            string realLabel = "real archives: " + realVariant + " for RTX " + rgen + "0 -> " + (realPick == null ? "none" : realPick.Name);
                            if (realPick == null) { check(realVariant == "RenoDx" && (rgen == 2 || rgen == 3), realLabel); continue; }
                            string realTmp = Path.Combine(Path.GetTempPath(), "go-real-" + Guid.NewGuid().ToString("N"));
                            try
                            {
                                DlssArchive.Extract(realPick.Path, realTmp);
                                var realPlan = DlssModInstall.Plan(DlssArchive.ModRoot(realTmp));
                                check(realPlan.Count > 0 && DlssModInstall.HasDll(realPlan) && !realPlan.Any(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)), realLabel + " - unpacks, has dll, no programs");
                            }
                            finally { try { Directory.Delete(realTmp, true); } catch { } }
                        }
                }
                // узкое окно (минимум программы 880 px): названия не залезают на числа; график прячется раньше
                // ширина от минимума окна до широкого 2K/4K-экрана, масштаб Windows 100–200 %: названия не залезают на числа
                bool layoutOk = true;
                float keepScale = Ui.Scale;
                try
                {
                    foreach (float dpiScale in new[] { 1f, 1.25f, 1.5f, 1.75f, 2f })
                    {
                        Ui.Scale = dpiScale;
                        for (int wd = Ui.Px(480); wd <= Ui.Px(2600); wd += Ui.Px(20))
                        {
                            var lc = SensorTable.MakeCols(wd);
                            layoutOk &= lc.NameW >= Ui.Px(60) && lc.NumX[0] > lc.NameX && lc.NumX[0] < lc.NumX[1] && lc.NumX[1] < lc.NumX[2] && lc.NumX[2] < lc.NumX[3]
                                && lc.NumX[3] + lc.NumW <= wd && lc.NameX + lc.NameW <= lc.NumX[0] && (lc.GraphW == 0 || lc.GraphX >= lc.NumX[3] + lc.NumW);
                        }
                    }
                }
                finally { Ui.Scale = keepScale; }
                check(layoutOk && SensorTable.MakeCols(Ui.Px(570)).GraphW == 0 && SensorTable.MakeCols(Ui.Px(1400)).GraphW > 0, "sensors: table fits at every width 480-2600 px and 100-200 % scale");
                // диалог с кнопками: текст переносится внутри окна при любом масштабе (раньше ширину умножали на масштаб дважды и текст обрезался)
                float keepScaleBtn = Ui.Scale;
                bool buttonsWrap = true;
                try
                {
                    foreach (float dpiScale in new[] { 1f, 1.25f, 1.5f, 2f })
                    {
                        Ui.Scale = dpiScale;
                        using (var bd = new ButtonsDialog("Тест", string.Concat(Enumerable.Repeat("очень длинная строка текста диалога ", 40)), new[] { "А", "Б" }, 0))
                        {
                            var panel = bd.Controls.OfType<System.Windows.Forms.FlowLayoutPanel>().First();
                            var lbl = panel.Controls.OfType<System.Windows.Forms.Label>().First();
                            if (lbl.MaximumSize.Width != Ui.Px(620)) buttonsWrap = false;
                        }
                    }
                }
                finally { Ui.Scale = keepScaleBtn; }
                check(buttonsWrap, "buttons dialog: text wraps inside the window at 100-200 % scale");
                // счётчики процессора и диска (PDH): базовая частота как у WMI, один замер — миллисекунды (WMI — сотни)
                PerfCounters.Sample();                       // первый замер только запоминает счётчики
                System.Threading.Thread.Sleep(1100);
                var pfTimer = System.Diagnostics.Stopwatch.StartNew();
                var pf1 = PerfCounters.Sample();
                long pfMs = pfTimer.ElapsedMilliseconds;
                double pfAvg, pfMax, pfNom; bool pfOk = PowerFreq.TryRead(out pfAvg, out pfMax, out pfNom); double wmiMaxClock = Util.L(Util.P(Util.Wmi("SELECT MaxClockSpeed FROM Win32_Processor").FirstOrDefault(), "MaxClockSpeed"));
                check(pf1 != null && pf1.Cores.Length > 0 && pf1.DiskPct >= 0 && pf1.DiskPct <= 100 && pf1.ReadMBs >= 0 && pfOk && Math.Abs(pfNom - wmiMaxClock) < 1 && pfAvg > 100 && pfAvg <= pfMax + 1 && pfMs < 100,
                    "perf counters: nominal clock = WMI MaxClockSpeed, current clock in range, one read in " + pfMs + " ms");
                check(pf1 != null && pf1.Cores.All(tC => tC >= 0 && tC <= 100), "perf counters: core loads are within 0-100 %");

                // --- во время игры: датчики реже (не чаще раза в 3 с), программа уступает процессор и потом возвращает приоритет
                int gmInterval0 = SysMonitor.Interval;
                bool gmQuiet0 = SysMonitor.Quiet;
                SysMonitor.Interval = 1000;
                SysMonitor.Quiet = false;
                int gmNormal = SysMonitor.EffectiveInterval;
                SysMonitor.Quiet = true;
                int gmGame1 = SysMonitor.EffectiveInterval;
                SysMonitor.Interval = 2000;
                int gmGame2 = SysMonitor.EffectiveInterval;
                SysMonitor.Interval = gmInterval0;
                SysMonitor.Quiet = gmQuiet0;
                check(gmNormal == 1000 && gmGame1 == SysMonitor.QuietIntervalMs && gmGame2 == SysMonitor.QuietIntervalMs && SysMonitor.EffectiveInterval == gmInterval0,
                    "game: sensors every 3 s on 1 s and 2 s pages, back to normal after");
                // свежий объект процесса на каждое чтение: у Process значение приоритета запоминается при первом чтении
                Func<System.Diagnostics.ProcessPriorityClass> gmRead = delegate
                {
                    using (var gmMe = System.Diagnostics.Process.GetCurrentProcess()) return gmMe.PriorityClass;
                };
                var gmPrio0 = gmRead();
                Profiles.SetYield(true);
                var gmLow = gmRead();
                Profiles.SetYield(false);
                var gmBack = gmRead();
                check(gmLow == System.Diagnostics.ProcessPriorityClass.BelowNormal && gmBack == gmPrio0,
                    "game: program yields the CPU (BelowNormal) and restores its own priority");

                // --- железо разных классов: ноутбуки, портативные приставки, гибриды, AMD/Intel без NVIDIA
                check(Laptop.VendorOf("ASUSTeK COMPUTER INC.", "ROG Ally RC71L") == "asus" && Laptop.VendorOf("LENOVO", "Legion Go 83E1") == "lenovo" &&
                      Laptop.VendorOf("Micro-Star International Co., Ltd.", "Katana") == "msi" && Laptop.VendorOf("Acer", "Predator PO3-665") == "acer" &&
                      Laptop.VendorOf("Valve", "Jupiter") == "other",
                      "makers: ASUS ROG Ally, Lenovo Legion Go, MSI, Acer; unknown handheld is not guessed");
                // «Вернуть как было» без прав администратора: админ нужен только там, где Windows без него не даст записать
                var rsBk = new Backup();
                rsBk.Registry.Add(new RegEntry { Path = @"HKCU:\Software\Test", Name = "a", Group = "gamemode", Kind = "DWord" });
                rsBk.Registry.Add(new RegEntry { Path = @"HKLM:\SYSTEM\CurrentControlSet\Services\Spooler", Name = "Start", Group = "svc:Spooler", Kind = "DWord" });
                check(!rsBk.GroupNeedsAdmin("gamemode") && rsBk.GroupNeedsAdmin("svc:Spooler") && rsBk.GroupNeedsAdmin("tune") && rsBk.GroupNeedsAdmin("nv:perf") &&
                      rsBk.GroupNeedsAdmin("power") && !rsBk.GroupNeedsAdmin("steamvr") && !rsBk.GroupNeedsAdmin("unknown-group"),
                      "restore: admin only for machine keys, NVIDIA, tuning and power plan");
                // оформление: старые варианты прозрачности → проценты; ползунок не выходит за 70–100 %
                check(Theme.LegacyGlassPct(0) == 100 && Theme.LegacyGlassPct(1) == 93 && Theme.LegacyGlassPct(2) == 85 &&
                      Theme.ReadPct("150", 100, 70, 100) == 100 && Theme.ReadPct("abc", 90, 70, 100) == 90 && Theme.ReadPct("10", 100, 70, 100) == 70,
                      "look: old transparency options map to percent, slider stays in 70-100");
                // датчики в отдельном окне создаются и не падают (окно не показываем)
                try { using (var sensorsTest = new SensorsWindow(() => 4)) check(sensorsTest.Text.Length > 0, "sensors window: builds in its own form"); }
                catch (Exception ex) { check(false, "sensors window: " + ex.Message); }
                // сведения о видеокарте (вкладки как у GPU-Z): строка nvidia-smi, старый драйвер, ошибка вместо данных
                var gcFull = new GpuCardData();
                check(GpuCard.ParseNvidia("NVIDIA GeForce RTX 5070, 621.47, 98.05.36.40.18, 0x2F0410DE, 0xA7631025, 4, 4, 16, 16, 3090, 14001, 175.00, 250.00, 250.00, 12227, 12.0", gcFull) &&
                      gcFull.Name == "NVIDIA GeForce RTX 5070" && gcFull.Vbios == "98.05.36.40.18" && gcFull.PciId == "10DE 2F04 - 1025 A763" &&
                      gcFull.PcieNow == "PCIe x16 4.0" && gcFull.MaxCoreMHz == 3090 && gcFull.PowerMin == 175 && gcFull.PowerDefault == 250 &&
                      gcFull.ComputeCap == "12.0" && gcFull.VramMB == 12227,
                      "gpu card: nvidia-smi line parsed (name, BIOS, PCI-ID, bus, clocks, power, CUDA)");
                var gcBasic = new GpuCardData();
                check(GpuCard.ParseNvidia("NVIDIA GeForce RTX 3060, 566.36, 94.06.2C.00.1F, 0x252310DE, 0x14D01043, 100.00, 170.00, 170.00, 12288", gcBasic) &&
                      gcBasic.PowerDefault == 170 && gcBasic.PciId == "10DE 2523 - 1043 14D0" && gcBasic.VramMB == 12288,
                      "gpu card: short nvidia-smi line (older driver) still parsed");
                check(!GpuCard.ParseNvidia("Field \"x\" is not a valid field", new GpuCardData()) && !GpuCard.ParseNvidia("", new GpuCardData()),
                      "gpu card: error text or empty output is not read as data");
                check(GpuCard.AdjustText(175, 250, 250).Contains("30 %") && GpuCard.AdjustText(175, 250, 250).Contains("+0 %") && GpuCard.AdjustText(double.NaN, 250, 250) == null,
                      "gpu card: power adjustment range as in GPU-Z (-30 % ... +0 %)");
                check(GpuCard.RamTypeName(16) == "GDDR7" && GpuCard.RamTypeName(3) == null && GpuCard.RamMakerName(6) == "Hynix" && GpuCard.RamMakerName(0) == null,
                      "gpu card: memory type and maker from NvAPI codes (GDDR7, Hynix); unknown codes give nothing");
                var gcTable = new InfoTable();
                gcTable.Groups = GpuCard.AdvancedPage(gcFull);
                check(gcTable.HeightFor(Ui.Px(500)) > Ui.Px(100), "gpu card: info table is tall enough for its rows");
                // температура процессора Intel из регистров PawnIO: значения с реального ПК (TjMax 105 °C, пакет — 41 ниже максимума)
                double pawnT1, pawnT2, pawnT3;
                check(PawnIoCpu.Decode(0x08691400UL, 0x88290800UL, out pawnT1) && Math.Abs(pawnT1 - 64) < 0.001 &&
                      !PawnIoCpu.Decode(0x08691400UL, 0x08290800UL, out pawnT2) && !PawnIoCpu.Decode(0x0UL, 0x88290800UL, out pawnT3),
                      "cpu temp via PawnIO: TjMax 105 minus readout gives 64; invalid bit or missing TjMax gives nothing");
                // готовые профили NVIDIA: названия и строки про выгоду и цену переведены (на английском и немецком не осталось русского)
                bool nvBad = Nv.PresetHints.Length != Nv.PresetNames.Length;
                string nvOldLang = Lang.Code;
                try
                {
                    foreach (var nvCode in new[] { "en", "de" })
                    {
                        Lang.UseForTest(nvCode);
                        foreach (var nvText in Nv.PresetNames.Concat(Nv.PresetHints.Where(x => x.Length > 0)))
                            if (System.Text.RegularExpressions.Regex.IsMatch(Lang.T(nvText), "[А-Яа-яЁёІіЇїЄєҐґ]")) nvBad = true;
                    }
                }
                finally { Lang.UseForTest(nvOldLang); }
                check(!nvBad, "nvidia presets: names and hint lines have English and German translations");
                // счётчик FPS на известных кадрах (без PresentMon): средний FPS и 1% low без пауз, живой FPS за последние две секунды
                var fpsSt = new FpsStats();
                for (int k = 0; k < 1000; k++) fpsSt.Add(16.0);
                for (int k = 0; k < 10; k++) fpsSt.Add(100.0);
                fpsSt.Add(5000); fpsSt.Add(5000); fpsSt.Add(5000);   // загрузка: в FPS не входит
                check(fpsSt.Frames == 1010 && fpsSt.Pauses == 3 && Math.Abs(fpsSt.Average - 59.41) < 0.01 && Math.Abs(fpsSt.OnePercentLow - 10.83) < 0.02,
                      "fps: average 59.4 and 1% low 10.8 from 1010 frames, pauses left out (" + fpsSt.Average.ToString("0.00") + " / " + fpsSt.OnePercentLow.ToString("0.00") + ")");
                var fpsLive = new FpsStats();
                for (int k = 0; k < 300; k++) fpsLive.Add(1000.0 / 60);
                check(Math.Abs(fpsLive.Live - 60) < 0.5, "fps: live counter reads the last two seconds (" + fpsLive.Live.ToString("0.0") + ")");
                // разбор CSV от PresentMon: колонка времени кадра — по заголовку (с BOM тоже); строка с лишним столбцом пропускается
                string fpsHead = "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,FrameType,TimeInQPC,MsBetweenSimulationStart,MsBetweenPresents";
                int fpsCol = FpsParse.ColumnOf(fpsHead, FpsParse.FrameColumn);
                double fpsMs1, fpsMs2, fpsMs3;
                bool fpsRow = FpsParse.FrameMs("game.exe,1234,0x1,DXGI,0,0,0,Hardware: Independent Flip,Application,100.0,0.0,16.667", fpsCol, 12, out fpsMs1);
                bool fpsBanner = FpsParse.FrameMs("PresentMon 2.6.1", fpsCol, 12, out fpsMs2);
                bool fpsExtraComma = FpsParse.FrameMs("my, game.exe,1234,0x1,DXGI,0,0,0,Hardware,Application,100.0,0.0,16.667", fpsCol, 12, out fpsMs3);
                check(fpsCol == 11 && FpsParse.ColumnOf("\uFEFF" + fpsHead, FpsParse.FrameColumn) == 11 && fpsRow && Math.Abs(fpsMs1 - 16.667) < 1e-9 && !fpsBanner && !fpsExtraComma,
                      "fps: frame time column found by header (BOM too); banner and extra-comma rows are skipped");
                // права и файл: без администратора, в папке, куда пишут все, или с плохим файлом замер не стартует; вне игры замера нет
                check(FpsMeter.Blocker(false, false, true) != null && FpsMeter.Blocker(true, true, true) != null && FpsMeter.Blocker(true, false, false) != null && FpsMeter.Blocker(true, false, true) == null
                      && FpsMeter.Note == null && double.IsNaN(FpsMeter.LiveFps()) && FpsMeter.ExplainError("failed to start trace session: access denied.").Contains("Performance Log Users"),
                      "fps: no admin, a folder anyone can write to or a bad file each block the meter; nothing runs outside a session; access denied gets a readable reason");
                // PresentMon, вшитый в программу, — ровно тот файл, чей SHA-256 закреплён; лицензии PresentMon рядом
                var fpsExe = FpsMeter.Embedded("PresentMon.exe");
                check(fpsExe != null && FpsMeter.SameHash(fpsExe, FpsMeter.ExeSha256) && FpsMeter.Embedded("PresentMon-LICENSE.txt") != null && FpsMeter.Embedded("PresentMon-THIRD_PARTY.txt") != null,
                      "PresentMon built into the program has the pinned hash; its license files are built in too");
                // отчёт: 1% low ниже 60% от среднего — совет про подтормаживания; FPS не измерен — причина; FPS переживает сохранение в истории
                var fpsRep = GameReport.Build("FPS test", "fps", DateTime.Now.AddMinutes(-30), DateTime.Now, new SessionStats { AvgFps = 120, Low1Fps = 50, Samples = 40 }, null);
                var fpsRepNo = GameReport.Build("FPS test", "fps", DateTime.Now.AddMinutes(-30), DateTime.Now, new SessionStats { FpsNote = "Замер FPS работает только с правами администратора: перезапусти программу и нажми «Да»." }, null);
                check(fpsRep.Notes.Any(n => n[0] == "tip" && n[1].Contains("1%")) && fpsRepNo.Notes.Any(n => n[0] == "info" && n[1].Contains("администратора")) && GameReport.FromDict(fpsRep.ToDict()).AvgFps == 120,
                      "report: 1% low under 60% of the average gives a tip; no FPS measurement gives the reason; FPS survives history");
                // датчики: группа «Игра» есть, пока идёт замер или есть причина; без игры её нет
                var fpsSnap = new MonSnapshot { RamTotalGB = 16, RamUsedGB = 6, RamPct = 37, GameFps = 143.2 };
                check(Sensors.Build(fpsSnap, 4).Any(gr => gr.Title == "Игра" && gr.Items.Any(it => it.Key == "game.fps" && it.Value == 143.2)) &&
                      Sensors.Build(new MonSnapshot { RamTotalGB = 16, RamUsedGB = 6, RamPct = 37 }, 4).All(gr => gr.Title != "Игра"),
                      "sensors: game group with live FPS while a measurement runs, absent otherwise");
                // запись датчиков в CSV: заголовок, две строки, значения с точкой и без пустых ячеек
                SensorLog.FolderOverride = Path.Combine(Path.GetTempPath(), "go-sensorlog-test-" + Guid.NewGuid().ToString("N"));
                var slGroups = new List<SensorGroup>();
                var slG = new SensorGroup { Title = "GPU test" };
                slG.Add("log.temp", "Температура ядра", "°C", 40.5, 0);
                slG.Add("log.util", "Загрузка ядра", "%", 18, 0);
                slGroups.Add(slG);
                string slPath = null;
                try
                {
                    using (var sl = new SensorLog())
                    {
                        sl.Begin();
                        sl.Write(slGroups);
                        slG.Items[0].Value = 41.25;
                        sl.Write(slGroups);
                        slPath = sl.FilePath;
                    }
                    var slLines = File.ReadAllLines(slPath, Encoding.UTF8);
                    check(slLines.Length == 3 && slLines[0].Split(';').Length == 3 && slLines[1].EndsWith(";40.5;18") && slLines[2].EndsWith(";41.25;18"),
                          "sensor log: CSV has a header and one row per second, dot decimals, no empty cells");
                }
                catch (Exception ex) { check(false, "sensor log: " + ex.Message); }
                finally { try { if (Directory.Exists(SensorLog.FolderOverride)) Directory.Delete(SensorLog.FolderOverride, true); } catch { } SensorLog.FolderOverride = null; }
                check(Laptop.VendorOf("Dell Inc.", "G15 5530") == "dell" && Laptop.VendorOf("Alienware", "m18 R2") == "dell" && PcSummary.ShortMaker("Dell Inc.") == "Dell",
                      "makers: Dell and Alienware laptops");
                check(GpuVendor.Of("AMD Radeon(TM) 780M Graphics") == "amd" && GpuVendor.Of("Intel(R) Iris(R) Xe Graphics") == "intel" &&
                      GpuVendor.Of("NVIDIA GeForce RTX 4060 Laptop GPU") == "nvidia" && GpuVendor.Of("Microsoft Basic Display Adapter") == "",
                      "GPU names: AMD APU, Intel, NVIDIA laptop, basic adapter");
                check(AmdGpu.Generation("AMD Radeon(TM) 780M Graphics") == 3 && AmdGpu.Generation("AMD Radeon RX 7800 XT") == 3 &&
                      AmdGpu.Generation("AMD Radeon RX 9070 XT") == 4 && AmdGpu.Generation("AMD Radeon RX 580") == 0,
                      "AMD generations: 780M (handheld APU), RX 7800 XT, RX 9070 XT, RX 580");
                var tHyb = new List<GpuInfo> { new GpuInfo { Name = "Intel(R) UHD Graphics", Integrated = true }, new GpuInfo { Name = "NVIDIA GeForce RTX 4060 Laptop GPU", VramGB = 8 } };
                var tHand = new List<GpuInfo> { new GpuInfo { Name = "AMD Radeon(TM) 780M Graphics", Integrated = true } };
                var tBasic = new List<GpuInfo> { new GpuInfo { Name = "Microsoft Basic Display Adapter", Basic = true } };
                check(GpuVendor.Pick(tHyb).Name.StartsWith("NVIDIA") && GpuVendor.Pick(tHand).Name.StartsWith("AMD") && GpuVendor.Pick(tBasic) == null && GpuVendor.Pick(null) == null,
                      "main GPU: discrete beats integrated (laptop), APU alone (handheld), basic adapter ignored");

                // --- датчики на разных наборах данных: без исключений, у каждой строки есть название, пустых строк нет
                var tV = new List<MonSnapshot>();
                tV.Add(new MonSnapshot());   // данных ещё нет
                tV.Add(new MonSnapshot { RamTotalGB = 16, RamUsedGB = 6, RamPct = 37, CpuUsage = 20, CpuMHz = 3000, CpuBaseMHz = 2600, CpuTemp = double.NaN,
                    Cores = new[] { 10.0, 90, 5 }, Gpu = new GpuSample { Ok = true, Name = "NVIDIA GeForce RTX 4060 Laptop GPU", Temp = 80, Util = 99, CoreMHz = 1500, MemMHz = 8000,
                    MaxCoreMHz = 2400, VramUsedMB = 3000, VramTotalMB = 8192, PowerW = 90, PowerLimitW = 115, FanPct = 60, TempHeadroom = 7, PcieGen = 4, PcieWidth = 16,
                    PState = "P0", Throttle = new List<string> { "лимит мощности" }, Source = "nvidia-smi" } });   // NVIDIA-ноутбук со снижением частоты
                tV.Add(new MonSnapshot { RamTotalGB = 16, RamUsedGB = 9, RamPct = 56, CpuUsage = 60, CpuMHz = 2800, CpuBaseMHz = 3300, CpuTemp = double.NaN,
                    Cores = new double[8], Gpu = new GpuSample { Ok = true, Name = "AMD Radeon(TM) 780M Graphics", Temp = double.NaN, Util = 40, MemMHz = 5600,
                    VramUsedMB = 512, VramTotalMB = 4096, FanRpm = 3200, Source = "windows" } });   // портативная приставка: только данные Windows
                tV.Add(new MonSnapshot { RamTotalGB = 8, RamUsedGB = 3, Gpu = new GpuSample { Ok = true, Name = "Intel(R) UHD Graphics", Util = 10, Source = "windows" } });   // Intel без датчиков
                tV.Add(new MonSnapshot { RamTotalGB = 8, RamUsedGB = 3, Gpu = new GpuSample { Ok = false } });   // видеокарта не отвечает
                tV.Add(new MonSnapshot { RamTotalGB = 16, RamUsedGB = 6, RamPct = 37, GameFps = 143.2, Gpu = new GpuSample { Ok = true, Name = "NVIDIA GeForce RTX 4060 Laptop GPU", Temp = 70, Util = 95, Source = "nvidia-smi" } });   // идёт игра, FPS измеряется
                tV.Add(new MonSnapshot { RamTotalGB = 16, RamUsedGB = 6, RamPct = 37, GameFpsNote = "Замер FPS работает только с правами администратора: перезапусти программу и нажми «Да»." });   // игра идёт, замера нет — причина в строке
                foreach (string tNote in new[] { FpsMeter.ExplainError("failed to start trace session: access denied."), FpsMeter.ExplainError("something else"), "Жду первые кадры игры…",
                    "Кадров не видно: игра ещё грузится или рисует через API, который PresentMon не читает.", FpsMeter.Blocker(true, true, true), FpsMeter.Blocker(true, false, false) })
                    tV.Add(new MonSnapshot { RamTotalGB = 16, RamUsedGB = 6, RamPct = 37, GameFpsNote = tNote });   // все причины FPS — тоже переведены
                bool tBad = false;
                var tLabels = new List<string>();
                foreach (var tSnap in tV)
                {
                    var tKeys = new HashSet<string>();   // ключи должны быть уникальны внутри одного набора данных
                    foreach (var grp in Sensors.Build(tSnap, 4))
                    {
                        if (string.IsNullOrEmpty(grp.Title)) tBad = true;
                        tLabels.Add(grp.Title);
                        foreach (var itm in grp.Items)
                        {
                            if (string.IsNullOrEmpty(itm.Name)) tBad = true;
                            if (itm.Text != null) { if (itm.Text.Length == 0 || itm.Key != null) tBad = true; tLabels.Add(itm.Text); }
                            else { if (itm.Key == null || !tKeys.Add(itm.Key)) tBad = true; }
                            tLabels.Add(itm.Name);
                        }
                    }
                }
                check(!tBad, "sensors: no empty rows or titles, unique keys, on five hardware sets");
                // каждая подпись переведена (на английском и немецком не осталось русского)
                string tOldLang = Lang.Code;
                var tUntr = new List<string>();
                try
                {
                    foreach (var code in new[] { "en", "de" })
                    {
                        Lang.UseForTest(code);
                        foreach (var lbl in tLabels.Where(x => !string.IsNullOrEmpty(x)).Distinct())
                            if (System.Text.RegularExpressions.Regex.IsMatch(Lang.T(lbl), "[А-Яа-яЁёІіЇїЄєҐґ]")) tUntr.Add(code + ": " + lbl);
                    }
                }
                finally { Lang.UseForTest(tOldLang); }
                check(tUntr.Count == 0, "sensors: every label is translated" + (tUntr.Count > 0 ? " — missing: " + string.Join(" | ", tUntr.Take(6)) : ""));
                // таблица датчиков принимает эти наборы и не падает при разной высоте
                var tTable = new SensorTable();
                foreach (var tSnap in tV) { tTable.Feed(Sensors.Build(tSnap, 4), true); }
                tTable.ResetMinMax();
                check(tTable.HeightFor(Ui.Px(800)) > 0, "sensors: table accepts all data sets and resets min/max");
                // история одного датчика: минута, без роста; сброс минимума и максимума не трогает историю
                var tSt = new SensorStat();
                for (int i = 0; i < 100; i++) tSt.Add(i);
                check(tSt.Hist.Count == SysMonitor.HistoryLen && tSt.Min == 0 && tSt.Max == 99, "sensor history keeps one minute");
                tSt.ResetMinMax(); tSt.Add(7);
                check(tSt.Min == 7 && tSt.Max == 7 && tSt.Avg == 7 && tSt.Hist.Count == SysMonitor.HistoryLen, "reset restarts min, max and average, history stays");
                // память: LPDDR, половинная частота от BIOS, ноутбук — без ложного «XMP выключен»
                check(Ram.TypeName(35) == "LPDDR5" && Ram.TypeName(30) == "LPDDR4" && Ram.TypeName(34) == "DDR5" && Ram.TypeName(26) == "DDR4" && Ram.TypeName(0) == "", "memory types incl. LPDDR4/5");
                check(Ram.Effective(1600, 3200) == 3200 && Ram.Effective(4800, 6000) == 4800 && Ram.Effective(0, 3200) == 0, "half clock from BIOS corrected");
                check(Ram.XmpLooksOff(4800, 6000, false, false) && !Ram.XmpLooksOff(4800, 6000, true, false) && !Ram.XmpLooksOff(6400, 7500, false, true) &&
                      !Ram.XmpLooksOff(0, 6000, false, false) && !Ram.XmpLooksOff(5600, 5600, false, false), "XMP advice only for desktops with known, lower speed");

                // --- справность аккумулятора (ноутбук): расчёт, советы и текст; на ПК без батареи чтение даёт «нет данных»
                check(BatteryHealth.Compute(50000, 40000) == 80 && BatteryHealth.Compute(50000, 60000) == 100 &&
                      BatteryHealth.Compute(0, 40000) == -1 && BatteryHealth.Compute(50000, 0) == -1,
                      "battery health: 80 % for 40 000 of 50 000, above 100 is capped, missing data is -1");
                check(BatteryHealth.Advice(95) == "Батарея в отличном состоянии." && BatteryHealth.Advice(85) == "Батарея в хорошем состоянии." &&
                      BatteryHealth.Advice(70).StartsWith("Заметный износ") && BatteryHealth.Advice(40).StartsWith("Сильный износ"),
                      "battery health: advice by level");
                string bhText = BatteryHealth.Describe(BatteryHealth.Make(50000, 40000, 312, "Samsung AA-PBXN4AR"));
                check(bhText.StartsWith("80 % от заводской ёмкости: сейчас полная ёмкость 40 000 из 50 000 мВт·ч.") &&
                      bhText.Contains(" Циклов заряда: 312. ") && bhText.EndsWith("Батарея: Samsung AA-PBXN4AR."),
                      "battery health text, with cycles and model: " + bhText);
                string bhWorn = BatteryHealth.Describe(BatteryHealth.Make(50000, 25000, -1, ""));
                check(bhWorn.StartsWith("50 % от заводской ёмкости") && bhWorn.Contains("Циклов заряда драйвер не сообщает.") &&
                      bhWorn.Contains("Сильный износ") && !bhWorn.Contains("Батарея: "),
                      "battery health text: cycles not reported, no model, heavy wear: " + bhWorn);
                check(BatteryHealth.Describe(null).StartsWith("Данных о ёмкости нет"), "battery health: no data text");
                var bhLive = BatteryHealth.Read();   // синхронно: на ноутбуке тест проверяет настоящие данные, на ПК без батареи — null
                check(bhLive == null || (bhLive.Pct >= 0 && bhLive.Pct <= 100 && bhLive.Design > 0 && bhLive.Full > 0),
                      "battery health: live read is empty or sane (" + (bhLive == null ? "no battery data" : bhLive.Pct + " %") + ")");
                // фоновое чтение, им пользуется строка в разделе «Ноутбук»: оно завершается и не зависает
                var bhWatch = Stopwatch.StartNew();
                BatteryHealth.Get();
                while (BatteryHealth.Pending() && bhWatch.ElapsedMilliseconds < 5000) System.Threading.Thread.Sleep(20);
                check(!BatteryHealth.Pending(), "battery health: background read finishes (" + bhWatch.ElapsedMilliseconds + " ms)");
                // профили игр: пресет «Баланс» — в списке между «Качеством» и «Максимумом FPS», схема питания — сбалансированная
                check(Profiles.ChoiceKeys.Length == 6 && Profiles.ChoiceKeys[1] == "quality" && Profiles.ChoiceKeys[2] == "balance" && Profiles.ChoiceKeys[3] == "fps" && Profiles.KindNames["balance"] == "Баланс",
                      "game profiles: «Баланс» is listed between «Качество» and «Максимум FPS»");
                check(Profiles.GamePlanFor("balance", null) == Power.Balanced && Profiles.GamePlanFor("balance", "x") == Power.Balanced,
                      "game profiles: «Баланс» uses the balanced power plan while the game runs");
                check(Profiles.GamePlanFor("fps", null) != Power.Balanced && Profiles.GamePlanFor("quality", null) != Power.Balanced,
                      "game profiles: «Качество» and «Максимум FPS» keep their plan, not the balanced one");
                var balGame = new GameInfo { Name = "Тест", Dir = "C:\\x", Profile = "balance", Kind = "quality" };
                string balText = Profiles.AdviceText(balGame, null);
                check(balText.Contains("Профиль: «Баланс»") && balText.Contains("схема питания — сбалансированная") && Profiles.Advice("balance", 2).Length > 0 && Profiles.Advice("balance", 0).Length > 0,
                      "game profiles: «Баланс» advice and description");
                // запуск программы: вывод и код; зависшая программа останавливается по таймауту и не держит приложение
                string runOut;
                int runCode = Util.Run("cmd.exe", "/c echo battery-test", out runOut);
                check(runCode == 0 && runOut.Contains("battery-test"), "run: output and exit code of a console program");
                string hangOut;
                var hangWatch = Stopwatch.StartNew();
                int hangCode = Util.Run("ping.exe", "-n 8 127.0.0.1", out hangOut, 1000);
                hangWatch.Stop();
                check(hangCode == -1 && hangWatch.ElapsedMilliseconds < 5000,
                      "run: a hung program is stopped after the timeout (" + hangWatch.ElapsedMilliseconds + " ms)");

                // --- проверка файлов программы (только чтение)
                foreach (var l in SelfCheck.Run(false)) sb.AppendLine("  selfcheck [" + l.Kind + "] " + l.Text);
            }
            catch (Exception ex) { check(false, "EXCEPTION " + ex); }
            finally
            {
                Vr.SettingsOverride = null;
                Backup.OverrideDir = oldBackupDir;
                Lang.UseForTest(oldCode);
                try { Directory.Delete(tmp, true); } catch { }
            }
            sb.AppendLine(fail == 0 ? "FEATURES: PASS" : "FEATURES: FAIL (" + fail + ")");
            return sb.ToString();
        }
    }
}
