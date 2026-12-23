using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace VrOptimizer
{
    // 2. Ускорение, возврат и 3. «Подготовка к игре»
    static class Actions
    {
        static void Step(string okText, Action a)
        {
            try { a(); Log.Ok(okText); }
            catch (Exception ex) { Log.Bad(okText.TrimEnd('.') + " — не получилось: " + ex.Message); }
        }

        // Записать значение и сразу перечитать: «готово» пишем, только когда значение реально сохранилось
        static void WriteChecked(Action write, Func<bool> check, string okText, string badText)
        {
            try { write(); }
            catch (Exception ex) { Log.Bad(badText + " " + ex.Message); return; }
            bool ok;
            try { ok = check(); } catch { ok = false; }
            if (ok) Log.Ok(okText); else Log.Warn(badText);
        }

        public static void Optimize(bool power, bool gameMode, bool dvr, bool gpu, bool hags = false)
        {
            var b = Backup.Load();
            b.WarnDamaged(Log.Warn);
            Log.Head("Ускорение ПК");

            if (power)
            {
                bool laptop = Util.Wmi("SELECT BatteryStatus FROM Win32_Battery").Count > 0;
                bool ok = false;
                try { ok = Power.Enable(b, laptop); } catch { ok = false; }
                if (ok)
                {
                    Log.Ok("Схема «Игровой оптимизатор» включена и активна.");
                    // каждую настройку перечитываем из схемы: «выключена» пишем, только если Windows её действительно выключила
                    string[] good = { "USB: экономия энергии выключена — проверено.", "Wi-Fi: энергосбережение адаптера выключено — проверено.", "PCI Express: экономия энергии выключена — проверено." };
                    string[] bad = { "USB: экономия энергии не выключилась — Windows не дала записать.", "Wi-Fi: энергосбережение не выключилось — Windows не дала записать.", "PCI Express: экономия энергии не выключилась — Windows не дала записать." };
                    for (int i = 0; i < Power.Tweaks.Length && i < good.Length; i++)
                    {
                        if (Power.TweakOff(Power.Tweaks[i][0], Power.Tweaks[i][1])) Log.Ok(good[i]);
                        else Log.Warn(bad[i]);
                    }
                    if (laptop) Log.Tip("Ноутбук: играй с подключённой зарядкой, иначе Windows всё равно снизит мощность.");
                }
                else if (!Util.IsAdmin())
                {
                    Log.Bad("Не получилось включить схему питания: нужны права администратора. Закрой программу, запусти снова и нажми «Да» в окне Windows.");
                }
                else
                {
                    Log.Warn("Windows не дал создать схему питания (так бывает на некоторых ноутбуках). Открываю настройки — выбери «Режим питания: Максимальная производительность».");
                    try { Process.Start("ms-settings:powersleep"); } catch { }
                }
            }

            if (gameMode)
                WriteChecked(delegate {
                    b.SetReg(@"HKCU:\Software\Microsoft\GameBar", "AutoGameModeEnabled", 1, RegistryValueKind.DWord, "gamemode", "");
                    b.SetReg(@"HKCU:\Software\Microsoft\GameBar", "AllowAutoGameMode", 1, RegistryValueKind.DWord, "gamemode", "");
                }, () => Reg.GetInt(@"HKCU:\Software\Microsoft\GameBar", "AutoGameModeEnabled") == 1,
                "Игровой режим Windows включён — проверено.", "Игровой режим Windows не включился: Windows не сохранила значение.");

            if (dvr)
                WriteChecked(delegate {
                    b.SetReg(@"HKCU:\System\GameConfigStore", "GameDVR_Enabled", 0, RegistryValueKind.DWord, "dvr", "");
                    b.SetReg(@"HKCU:\Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, RegistryValueKind.DWord, "dvr", "");
                }, () => Reg.GetInt(@"HKCU:\System\GameConfigStore", "GameDVR_Enabled") == 0 && Reg.GetInt(@"HKCU:\Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled") == 0,
                "Запись Xbox Game Bar выключена — проверено.", "Запись Xbox Game Bar не выключилась: значение не сохранилось.");

            if (hags)
                WriteChecked(delegate {
                    b.SetReg(Info.GpuSchedKey, "HwSchMode", 2, RegistryValueKind.DWord, "hags", "");
                }, () => Reg.GetInt(Info.GpuSchedKey, "HwSchMode") == 2,
                "Аппаратное планирование записано. Вступит после перезагрузки — если видеокарта и драйвер его поддерживают.",
                "Аппаратное планирование не записалось: значение не сохранилось.");

            if (gpu)
            {
                try
                {
                    var names = new List<string>();
                    int total = 0, saved = 0;
                    foreach (var s in Info.GetVrSoftware())
                    {
                        foreach (var exe in s.Exes)
                        {
                            total++;
                            b.SetReg(Info.GpuPrefKey, exe, "GpuPreference=2;", RegistryValueKind.String, "gpu", "");
                            if ((Reg.Get(Info.GpuPrefKey, exe) as string) == "GpuPreference=2;") saved++;
                        }
                        if (s.Exes.Count > 0) names.Add(s.Name);
                    }
                    if (names.Count > 0) Log.Ok("На мощной видеокарте теперь работают: " + string.Join(", ", names) + ".");
                    else Log.Dim("VR-программы не найдены — пункт про видеокарту пропущен.");
                    if (saved < total) Log.Warn(Lang.F("Не все программы записались: {0} из {1}.", saved, total));
                }
                catch (Exception ex) { Log.Bad("Видеокарта для VR — не получилось: " + ex.Message); }
            }

            b.Save();
            Log.Head("Готово!");
            Log.Tip("Перезапусти игры и VR-программы, чтобы всё подхватилось (а лучше перезагрузи компьютер).");
            Log.Tip("Перед игрой загляни в «Профили игр» — блок «Подготовка к игре» закроет лишнее и освободит память.");
            Log.Tip("Отменить всё можно в «Настройках» → «Вернуть как было».");
        }

        // Ноутбук с двумя видеокартами: найденные игры и VR-программы — всегда на дискретной
        public static void GamesOnDgpu(List<GameInfo> games)
        {
            Log.Head("Игры на мощной видеокарте");
            var b = Backup.Load();
            var names = new List<string>();
            int files = 0;
            foreach (var g in games ?? new List<GameInfo>())
            {
                try
                {
                    var exes = Laptop.GameExes(g.Dir);
                    foreach (var exe in exes) b.SetReg(Info.GpuPrefKey, exe, "GpuPreference=2;", RegistryValueKind.String, "gpugames", "");
                    if (exes.Count > 0) { names.Add(g.Name); files += exes.Count; }
                }
                catch (Exception ex) { Log.Warn(g.Name + ": не получилось — " + ex.Message); }
            }
            try
            {
                foreach (var s in Info.GetVrSoftware())
                {
                    foreach (var exe in s.Exes) b.SetReg(Info.GpuPrefKey, exe, "GpuPreference=2;", RegistryValueKind.String, "gpu", "");
                    if (s.Exes.Count > 0) names.Add(s.Name);
                }
            }
            catch (Exception ex) { Log.Warn("VR-программы: не получилось — " + ex.Message); }
            b.Save();
            if (names.Count == 0) { Log.Dim("Игры не найдены — менять нечего. Нажми «Найти игры заново» в «Профилях игр»."); return; }
            Log.Ok("На мощной видеокарте теперь запускаются: " + string.Join(", ", names) + ".");
            Log.Dim("Файлов игр: " + files + ". Это то же, что «Параметры → Дисплей → Графика → Высокая производительность».");
            Log.Tip("Перезапусти игры, чтобы это подхватилось. Вернуть можно в «Настройках» → «Вернуть как было».");
        }

        public static void Restore(List<string> groups)
        {
            Log.Head("Возврат настроек");
            var b = Backup.Load();
            b.WarnDamaged(Log.Warn);
            if (groups == null || groups.Count == 0)
            {
                groups = b.Groups();
                if (Tuning.FileHasChanges()) groups.Add("tune");
                if (SteamVrSettings.HasBackup) groups.Add("steamvr");
            }
            if (groups.Count == 0)
            {
                Log.Info("Возвращать нечего — программа ещё ничего не меняла (или всё уже возвращено).");
                return;
            }
            var titles = new Dictionary<string, string>();
            foreach (var g in groups) titles[g] = b.GroupTitle(g);
            var failedGroups = new List<string>();

            // Разгон и охлаждение (свой файл tuning.json)
            if (groups.Contains("tune"))
            {
                try
                {
                    var warn = new List<string>();
                    Tuning.ResetAll(false, delegate(string t, string k) { if (k == "warn" || k == "bad") warn.Add(t); });
                    foreach (var w in warn) Log.Warn(w);
                    if (warn.Count > 0) failedGroups.Add("tune");
                }
                catch (Exception ex) { Log.Bad("Разгон и охлаждение — не получилось: " + ex.Message); failedGroups.Add("tune"); }
            }

            // Настройки SteamVR (свой файл steamvr-backup.json)
            if (groups.Contains("steamvr") && SteamVrSettings.HasBackup)
            {
                try
                {
                    string err = SteamVrSettings.Restore();
                    if (err != null) { Log.Bad("Настройки SteamVR — не получилось: " + err); failedGroups.Add("steamvr"); }
                }
                catch (Exception ex) { Log.Bad("Настройки SteamVR — не получилось: " + ex.Message); failedGroups.Add("steamvr"); }
            }

            // Схема питания
            if (groups.Contains("power") && !string.IsNullOrEmpty(b.PowerPlanNew))
            {
                try
                {
                    Power.Restore(b);
                    b.PowerPlanNew = null;
                    b.PowerPlanOld = null;
                    Log.Ok("Схема питания возвращена, схема «Игровой оптимизатор» удалена.");
                }
                catch (Exception ex) { Log.Bad("Схема питания — не получилось: " + ex.Message); failedGroups.Add("power"); }
            }

            // Реестр
            var keep = new List<RegEntry>();
            foreach (var r in b.Registry)
            {
                string g = r.Group ?? "";
                if ((groups.Contains(g) || g.Length == 0) && !Backup.IsAllowed(r))
                {
                    Log.Warn("Пропущено: " + r.Path + " — этот раздел программа не меняет (запись в файле копии подозрительная).");
                    continue;   // не возвращаем и не храним дальше
                }
                if (groups.Contains(g) || g.Length == 0)
                {
                    try
                    {
                        Backup.RestoreEntry(r);
                        if (g.StartsWith("svc:") && r.Name == "Start" && r.Existed) Memory.SyncServiceStart(r);
                    }
                    catch
                    {
                        keep.Add(r);
                        Log.Bad("Не получилось вернуть: " + r.Name + " (" + r.Path + ")");
                        if (!failedGroups.Contains(g)) failedGroups.Add(g);
                    }
                }
                else keep.Add(r);
            }
            b.Registry = keep;
            if (groups.Contains(InputTweaks.Group)) InputTweaks.ApplyFromRegistry();   // клавиатура и мышь — сразу, без выхода из Windows

            // Настройки драйвера NVIDIA
            var nvSel = b.Nvidia.Where(n => groups.Contains(n.Group)).ToList();
            if (nvSel.Count > 0)
            {
                try
                {
                    var nvFailed = Nv.Restore(nvSel);
                    b.Nvidia = b.Nvidia.Where(n => !groups.Contains(n.Group)).Concat(nvFailed).ToList();
                    foreach (var f in nvFailed)
                    {
                        Log.Bad("NVIDIA не вернул: " + f.Name);
                        if (!failedGroups.Contains(f.Group)) failedGroups.Add(f.Group);
                    }
                }
                catch (Exception ex)
                {
                    Log.Bad("NVIDIA: не получилось вернуть — " + ex.Message);
                    foreach (var g in nvSel.Select(n => n.Group).Distinct()) if (!failedGroups.Contains(g)) failedGroups.Add(g);
                }
            }

            foreach (var g in groups)
                if (g != "power" && !failedGroups.Contains(g)) Log.Ok(titles[g] + " — как было.");

            if (groups.Contains("copilot") && b.CopilotRemoved)
            {
                b.CopilotRemoved = false;
                Log.Tip("Приложение Copilot было удалено — открываю Microsoft Store, оттуда его можно поставить обратно.");
                try { Process.Start("ms-windows-store://search/?query=Microsoft%20Copilot"); } catch { }
            }

            if (b.IsEmpty)
            {
                b.DeleteFile();
                Log.Ok("Всё вернулось как было до оптимизации.");
            }
            else
            {
                b.Save();
                var left = b.Groups().Select(g => b.GroupTitle(g)).ToList();
                if (left.Count > 0) Log.Tip("Оставлено ускоренным: " + string.Join("; ", left) + ".");
            }
        }

        public static void GamePrep(List<AppUsage> apps)
        {
            Log.Head("Подготовка к игре");
            double before = Info.FreeRamGB();

            foreach (var a in apps)
            {
                Log.Dim("Закрываю: " + a.Title);
                // Без /F — программа закрывается как по крестику и может спросить про сохранение
                Util.Run("taskkill.exe", "/IM \"" + a.Name + ".exe\"");
            }
            if (apps.Count > 0)
            {
                Util.Wait(4);
                foreach (var a in apps)
                {
                    if (Util.Running(a.Name)) Log.Warn("Ещё работает: " + a.Title + " — может, спрашивает про сохранение или осталась в трее у часов. Закрой вручную.");
                    else Log.Ok("Закрыто: " + a.Title);
                }
            }

            var boosted = new List<string>();
            foreach (var n in Info.BoostNames)
            {
                foreach (var p in Process.GetProcessesByName(n))
                {
                    try
                    {
                        if (p.PriorityClass != ProcessPriorityClass.High && p.PriorityClass != ProcessPriorityClass.RealTime)
                            p.PriorityClass = ProcessPriorityClass.High;
                        if (!boosted.Contains(n)) boosted.Add(n);
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            if (boosted.Count > 0) Log.Ok("Высокий приоритет у VR: " + string.Join(", ", boosted));
            else Log.Tip("VR-программы не запущены — для обычных игр это не нужно. Для VR: раздел «VR» → «Высокий приоритет для VR», когда VR уже запущен.");

            if (Util.Running("wallpaper32", "wallpaper64")) Log.Tip("Wallpaper Engine всё ещё работает — поставь его на паузу.");

            double after = Info.FreeRamGB();
            if (after - before >= 0.1) Log.Ok(string.Format("Освобождено памяти: {0:N1} ГБ. Свободно сейчас: {1:N1} ГБ.", after - before, after));
            else Log.Info(string.Format("Свободно памяти: {0:N1} ГБ.", after));
            Log.Head("Можно играть. Удачной игры!");
        }
    }

    // 4. Освободить память: автозагрузка, фоновые службы, Copilot
    class MemItem
    {
        public string Kind, Group, Name, Path, Title;
        public bool Rec;
        public string[] Procs = new string[0];
        public List<string> Services = new List<string>();
        public double MB;
    }

    static class Memory
    {
        public const string RunKey = @"HKCU:\Software\Microsoft\Windows\CurrentVersion\Run";
        public const string ApprovedRun = @"HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        public const string StoreTasks = @"HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

        class Known
        {
            public string Title; public bool Rec; public string[] Procs;
            public Known(string title, bool rec, params string[] procs) { Title = title; Rec = rec; Procs = procs; }
        }

        class KnownSvc
        {
            public string Key, Title, Pattern; public bool Rec; public string[] Procs;
            public KnownSvc(string key, bool rec, string pattern, string title, params string[] procs) { Key = key; Rec = rec; Pattern = pattern; Title = title; Procs = procs; }
        }

        // Известные программы в автозагрузке: название, рекомендую ли выключить, их процессы
        static readonly Dictionary<string, Known> KnownRun = new Dictionary<string, Known>(StringComparer.OrdinalIgnoreCase) {
            { "EpicGamesLauncher", new Known("Epic Games Launcher", true, "EpicGamesLauncher", "EpicWebHelper", "EpicOnlineServicesUserHelper", "EOSOverlayRenderer-Win64-Shipping") },
            { "RobloxPlayerBeta",  new Known("Roblox (висит в трее)", true, "RobloxPlayerBeta") },
            { "Discord",           new Known("Discord", false, "Discord") },
            { "Steam",             new Known("Steam (сам запустится, когда откроешь SteamVR или игру)", false, "steam", "steamwebhelper", "steamservice") },
            { "OneDrive",          new Known("OneDrive (синхронизация файлов в облако)", false, "OneDrive", "OneDrive.Sync.Service") },
            { "LGHUB",             new Known("Logitech G HUB (профили мыши и клавиатуры)", false, "lghub_system_tray", "lghub_agent", "lghub") }
        };

        static readonly Dictionary<string, Known> KnownStore = new Dictionary<string, Known>(StringComparer.OrdinalIgnoreCase) {
            { "WhatsAppDesktop", new Known("WhatsApp", false, "WhatsApp.Root", "WhatsApp") },
            { "TranslucentTB",   new Known("TranslucentTB (прозрачная панель задач)", false, "TranslucentTB") },
            { "UnigramPreview",  new Known("Telegram (Unigram)", false, "Telegram") },
            { "MSTeams",         new Known("Microsoft Teams", false, "ms-teams") },
            { "GamingApp",       new Known("Xbox", false, "XboxPcApp", "XboxPcAppFT") },
            { "WindowsTerminal", new Known("Терминал Windows", false, "WindowsTerminal") }
        };

        // Фоновые службы, без которых игры и VR работают
        public static bool IsKnownService(string name)
        {
            return KnownServices.Any(k => Regex.IsMatch(name ?? "", k.Pattern, RegexOptions.IgnoreCase));
        }

        static readonly KnownSvc[] KnownServices = {
            new KnownSvc("intel-dsa",   false, "^(DSAService|DSAUpdateService)$",                "Intel Driver & Support Assistant (проверка драйверов Intel)", "DSAService", "DSAUpdateService", "DSATray"),
            new KnownSvc("intel-sur",   true,  "^(ESRV_SVC_.+|SystemUsageReportSvc_.+)$",        "Intel Energy Server и System Usage Report (телеметрия Intel)", "esrv_svc", "esrv", "SurSvc"),
            new KnownSvc("intel-telem", true,  "^(IntelCollectorService|IntelTelemetryAgent)$", "Intel Collector и Telemetry Agent (сбор статистики Intel)", "collector_service", "telemetry_agent"),
            new KnownSvc("presentmon",  true,  "^PresentMonSharedService$",                      "Intel PresentMon (счётчик FPS от Intel)", "PresentMonService"),
            new KnownSvc("bonjour",     false, "^Bonjour Service$",                              "Bonjour (Apple: поиск принтеров и устройств в сети)", "mDNSResponder")
        };

        public static List<string> CopilotPackages()
        {
            string o = Util.PowerShell("Get-AppxPackage -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'Microsoft.Copilot*' -and -not $_.NonRemovable } | ForEach-Object { $_.PackageFullName }");
            return o.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        }

        public static bool CopilotBlocked()
        {
            return Reg.GetInt(@"HKCU:\Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot") == 1
                && CopilotPackages().Count == 0;
        }

        public static List<MemItem> GetItems()
        {
            var mem = Info.PrivateBytes();
            var items = new List<MemItem>();

            if (!CopilotBlocked())
                items.Add(new MemItem { Kind = "copilot", Group = "copilot", Name = "copilot", Rec = true, Title = "Microsoft Copilot — удалить и запретить", Procs = new[] { "Copilot", "M365Copilot" } });

            // Автозагрузка (как вкладка «Автозагрузка» в Диспетчере задач)
            try
            {
                using (var run = Reg.OpenRead(RunKey))
                using (var appr = Reg.OpenRead(ApprovedRun))
                {
                    if (run != null)
                    {
                        foreach (var n in run.GetValueNames())
                        {
                            if (string.IsNullOrEmpty(n)) continue;
                            if (appr != null)
                            {
                                var v = appr.GetValue(n) as byte[];
                                if (v != null && v.Length > 0 && v[0] % 2 == 1) continue;   // уже выключено
                            }
                            Known k;
                            string title; bool rec; string[] procs;
                            if (KnownRun.TryGetValue(n, out k)) { title = k.Title; rec = k.Rec; procs = k.Procs; }
                            else
                            {
                                title = n; rec = false;
                                var m = Regex.Match(Util.S(run.GetValue(n)), @"([^\\/""]+)\.exe", RegexOptions.IgnoreCase);
                                procs = new[] { m.Groups[1].Value };
                            }
                            items.Add(new MemItem { Kind = "run", Group = "run:" + n, Name = n, Rec = rec, Title = "Автозапуск: " + title, Procs = procs });
                        }
                    }
                }
            }
            catch { }

            // Автозапуск приложений из Microsoft Store
            try
            {
                using (var root = Reg.OpenRead(StoreTasks))
                {
                    if (root != null)
                    {
                        foreach (var pkg in root.GetSubKeyNames())
                        {
                            if (pkg.StartsWith("Claude_", StringComparison.OrdinalIgnoreCase)) continue;
                            using (var pk = root.OpenSubKey(pkg))
                            {
                                if (pk == null) continue;
                                foreach (var task in pk.GetSubKeyNames())
                                {
                                    using (var tk = pk.OpenSubKey(task))
                                    {
                                        if (tk == null) continue;
                                        object st = tk.GetValue("State");
                                        if (!(st is int) || (int)st != 2) continue;
                                        string app = Regex.Replace(Regex.Replace(pkg, "_[^_]+$", ""), @"^[^.]+\.", "");
                                        Known k;
                                        string title; string[] procs;
                                        if (KnownStore.TryGetValue(app, out k)) { title = k.Title; procs = k.Procs; }
                                        else { title = app; procs = new[] { app }; }
                                        items.Add(new MemItem { Kind = "store", Group = "store:" + pkg, Name = app, Path = StoreTasks + "\\" + pkg + "\\" + task, Rec = false, Title = "Автозапуск: " + title, Procs = procs });
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            // Фоновые службы
            var svcs = Util.Wmi("SELECT Name, StartMode FROM Win32_Service");
            foreach (var def in KnownServices)
            {
                var match = svcs.Where(s => Regex.IsMatch(Util.S(Util.P(s, "Name")), def.Pattern, RegexOptions.IgnoreCase)
                                         && Util.S(Util.P(s, "StartMode")) == "Auto")
                                .Select(s => Util.S(Util.P(s, "Name"))).ToList();
                if (match.Count == 0) continue;
                items.Add(new MemItem { Kind = "svc", Group = "svc:" + def.Key, Name = def.Key, Rec = def.Rec, Services = match, Title = "Служба: " + def.Title, Procs = def.Procs });
            }

            foreach (var it in items)
            {
                double bytes = 0;
                foreach (var p in it.Procs)
                {
                    double v;
                    if (!string.IsNullOrEmpty(p) && mem.TryGetValue(p, out v)) bytes += v;
                }
                it.MB = Math.Round(bytes / 1048576.0);
            }
            return items.OrderByDescending(i => i.Rec).ThenByDescending(i => i.MB).ToList();
        }

        public static void DisableCopilot(Backup b)
        {
            string t = Backup.Titles["copilot"];
            b.SetReg(@"HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowCopilotButton", 0, RegistryValueKind.DWord, "copilot", t);
            bool blocked = false;
            try
            {
                // Раздел Policies закрыт от записи без прав администратора
                b.SetReg(@"HKCU:\Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, RegistryValueKind.DWord, "copilot", t);
                b.SetReg(@"HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, RegistryValueKind.DWord, "copilot", t);
                blocked = true;
            }
            catch { Log.Warn("Запрет Copilot не поставлен: нужны права администратора. Перезапусти программу и нажми «Да» в окне Windows."); }

            var pkgs = CopilotPackages();
            if (pkgs.Count == 0)
            {
                Log.Ok(blocked ? "Приложения Copilot нет. Поставлен запрет, чтобы Windows его не включала, кнопка Copilot спрятана."
                               : "Приложения Copilot нет, кнопка Copilot спрятана.");
                return;
            }
            foreach (var p in Process.GetProcessesByName("Copilot").Concat(Process.GetProcessesByName("M365Copilot")))
            {
                // сначала по-хорошему (как по крестику), жёстко — только если не закрылась
                try { if (!p.CloseMainWindow() || !p.WaitForExit(3000)) p.Kill(); } catch { }
                p.Dispose();
            }
            foreach (var full in pkgs)
            {
                string o = Util.PowerShell("try { Remove-AppxPackage -Package '" + full.Replace("'", "''") + "' -ErrorAction Stop; 'OK' } catch { 'ERR: ' + $_.Exception.Message }").Trim();
                if (o.StartsWith("OK"))
                {
                    b.CopilotRemoved = true;
                    b.Save();
                    Log.Ok("Удалено приложение: " + full);
                }
                else Log.Bad("Не получилось удалить " + full + ": " + o);
            }
            Log.Ok("Copilot выключен и запрещён.");
        }

        // true — служба остановлена (сейчас или уже была остановлена). Раньше ошибка глоталась, и программа писала «остановлена»
        static bool StopService(string name)
        {
            try
            {
                using (var sc = new ServiceController(name))
                {
                    if (sc.Status == ServiceControllerStatus.Stopped) return true;
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
                    return true;
                }
            }
            catch { return false; }
        }

        // После возврата значения Start в реестре сообщаем об этом и самой Windows
        public static void SyncServiceStart(RegEntry e)
        {
            string svc = e.Path.Substring(e.Path.LastIndexOf('\\') + 1);
            long v = 0;
            try { v = Convert.ToInt64(e.Value); } catch { }
            string mode = v == 2 ? "auto" : v == 3 ? "demand" : v == 4 ? "disabled" : null;
            if (mode == null) return;
            if (mode == "auto" && Reg.GetInt(e.Path, "DelayedAutostart") == 1) mode = "delayed-auto";
            Util.Run("sc.exe", "config \"" + svc + "\" start= " + mode);
            if (mode.EndsWith("auto"))
            {
                try
                {
                    using (var sc = new ServiceController(svc))
                        if (sc.Status == ServiceControllerStatus.Stopped) sc.Start();
                }
                catch { }
            }
        }

        public static void Free(List<MemItem> items)
        {
            var b = Backup.Load();
            b.WarnDamaged(Log.Warn);
            Log.Head("Освобождение памяти");
            bool admin = Util.IsAdmin();
            double total = 0;
            foreach (var it in items)
            {
                if (it.Kind == "svc" && !admin)
                {
                    Log.Bad(it.Title + ": нужны права администратора — перезапусти программу и нажми «Да».");
                    continue;
                }
                try
                {
                    switch (it.Kind)
                    {
                        case "copilot":
                            DisableCopilot(b);
                            break;
                        case "run":
                            {
                                // Так же, как «Отключить» в Диспетчере задач: 03 = выключено + время
                                var val = new byte[12];
                                val[0] = 3;
                                Array.Copy(BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()), 0, val, 4, 8);
                                b.SetReg(ApprovedRun, it.Name, val, RegistryValueKind.Binary, it.Group, it.Title);
                                Log.Ok(it.Title + " — выключен");
                                break;
                            }
                        case "store":
                            b.SetReg(it.Path, "State", 1, RegistryValueKind.DWord, it.Group, it.Title);
                            Log.Ok(it.Title + " — выключен");
                            break;
                        case "svc":
                            {
                                bool allStopped = true;
                                foreach (var s in it.Services)
                                {
                                    b.SetReg(@"HKLM:\SYSTEM\CurrentControlSet\Services\" + s, "Start", 3, RegistryValueKind.DWord, it.Group, it.Title);
                                    Util.Run("sc.exe", "config \"" + s + "\" start= demand");
                                    if (!StopService(s)) allStopped = false;
                                }
                                if (allStopped) Log.Ok(it.Title + " — остановлена, больше не запускается сама");
                                else Log.Warn(Lang.F("{0}: остановить сейчас не получилось. Перезагрузи компьютер — служба не запустится сама, если настройка запуска сохранилась.", it.Title));
                                break;
                            }
                    }
                    total += it.MB;
                }
                catch (Exception ex) { Log.Bad(it.Title + ": не получилось — " + ex.Message); }
            }
            b.Save();

            Log.Head("Готово!");
            if (total > 0) Log.Ok("Это примерно " + Util.FormatSize(total) + " оперативной памяти.");
            Log.Tip("Службы уже остановлены. Программы из автозагрузки перестанут запускаться со следующего включения — перезагрузи компьютер, чтобы освободить всё.");
            Log.Tip("Сами программы не удалены — их можно открывать как обычно.");
            Log.Tip("Вернуть любой пункт можно кнопкой «Вернуть как было».");
        }
    }
}
