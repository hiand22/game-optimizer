using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VrOptimizer
{
    static class Program
    {
        public static bool TestRun;   // самопроверка — без значка у часов и прочего

        [STAThread]
        static int Main(string[] args)
        {
            Native.HardenDllSearch();
            Lang.Load();
            int li = Array.IndexOf(args, "--lang");   // для проверки: показать другой язык, не меняя настройку
            if (li >= 0 && li + 1 < args.Length && Lang.Codes.Contains(args[li + 1])) Lang.Code = args[li + 1];
            int sti = Array.IndexOf(args, "--style");   // для проверки: показать другой стиль, не меняя настройку
            if (sti >= 0 && sti + 1 < args.Length && Theme.Styles.Contains(args[sti + 1])) Theme.ForceStyle = args[sti + 1];
            string selfTestOut = null, shotsDir = null, updateTest = null, updateTestDone = null, onlineTest = null;
            int waitPid = 0;
            for (int i = 0; i < args.Length; i++)
            {
                string next = i + 1 < args.Length ? args[i + 1] : null;
                if (args[i] == "--selftest") selfTestOut = next;
                if (args[i] == "--screenshots") shotsDir = next;
                if (args[i] == "--update-test") updateTest = next;
                if (args[i] == "--update-test-done") updateTestDone = next;
                if (args[i] == "--wait-pid" && next != null) int.TryParse(next, out waitPid);
                if (args[i] == "--pretend-version") Updater.VersionOverride = next;
                if (args[i] == "--online-update-test") onlineTest = next;
                if (args[i] == "--pretend-gpu" && (next == "amd" || next == "nvidia" || next == "intel" || next == "none")) GpuVendor.Pretend = next;   // снимки раздела «AMD» без AMD
                if (args[i] == "--pretend-laptop" && next != null && System.Text.RegularExpressions.Regex.IsMatch(next, "^[a-z]{2,10}$")) Laptop.Pretend = next;   // снимки раздела «Ноутбук» без ноутбука
            }
            // Самопроверка путей: где лежит программа и совпадает ли это с записью в «Установленных приложениях»
            int dpi = Array.IndexOf(args, "--diag-paths");
            if (dpi >= 0 && dpi + 1 < args.Length)
            {
                string reg = Install.InstalledDir();
                File.WriteAllText(args[dpi + 1], "exe=" + Application.ExecutablePath + "\r\ndir=" + Updater.Dir + "\r\nreg=" + reg +
                    "\r\nsame=" + (reg != null && Install.SameDir(reg, Updater.Dir)) + "\r\nuserWritable=" + Install.UsersCanWrite(Updater.Dir) +
                    "\r\nregisteredVersion=" + Install.InstalledVersion() + "\r\nneedsMove=" + Install.NeedsMove() + "\r\n", new UTF8Encoding(true));
                return 0;
            }

            // Проверка подписи обновления этой сборкой (publish.ps1 проверяет, что программа примет свой же выпуск)
            int vsi = Array.IndexOf(args, "--verify-update-signature");
            if (vsi >= 0 && vsi + 3 < args.Length)
            {
                File.WriteAllText(args[vsi + 3], !UpdateSignature.Required ? "no-key" : UpdateSignature.VerifyFile(args[vsi + 1], args[vsi + 2]) ? "ok" : "fail");
                return 0;
            }

            // «Перезагрузить в BIOS» из копии без прав администратора: эта копия запущена с правами только для перезагрузки
            if (args.Contains("--reboot-bios"))
            {
                Application.EnableVisualStyles();
                var msgs = new StringBuilder();
                Log.Sink = (t, k) => { if (k == "bad" || k == "warn") msgs.AppendLine(Lang.T(t)); };
                if (!Ram.RebootToBios() &&
                    MessageBox.Show(Lang.T("Напрямую в BIOS не получилось:") + "\n" + msgs + "\n" +
                                    Lang.T("Перезагрузить в меню «Особые варианты загрузки» Windows? Там: «Поиск и устранение неисправностей» → «Дополнительные параметры» → «Параметры встроенного ПО UEFI»."),
                                    Lang.T("Игровой оптимизатор"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    Ram.RebootToAdvancedStartup();
                return 0;
            }

            // «Вернуть как было» для пунктов, которым нужны права администратора: эта копия запущена с ними только ради них
            int rgi = Array.IndexOf(args, "--restore-groups");
            if (rgi >= 0 && rgi + 1 < args.Length)
            {
                Application.EnableVisualStyles();
                var restoreMsgs = new StringBuilder();
                Log.Sink = (t, k) => { if (k == "bad" || k == "warn" || k == "ok" || k == "tip") restoreMsgs.AppendLine(Lang.T(t)); };
                if (!Util.IsAdmin())
                    MessageBox.Show(Lang.T("Без прав администратора эти пункты не вернуть."), Lang.T("Игровой оптимизатор"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else
                {
                    Actions.Restore(args[rgi + 1].Split(',').Where(x => x.Length > 0).ToList());
                    MessageBox.Show(restoreMsgs.Length > 0 ? restoreMsgs.ToString() : Lang.T("Готово."), Lang.T("Игровой оптимизатор"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return 0;
            }

            // Отдельная копия (например, для проверки анимации из другой папки): свои имена единственного экземпляра
            int isx = Array.IndexOf(args, "--instance-suffix");
            if (isx >= 0 && isx + 1 < args.Length) NameSuffix = args[isx + 1];
            bool elevated = args.Contains("--elevated");
            bool updated = args.Contains("--updated");
            bool trayStart = args.Contains("--tray");   // запуск вместе с Windows — сразу у часов
            bool testMode = selfTestOut != null || shotsDir != null || updateTest != null || onlineTest != null || args.Contains("--instance-test") || args.Contains("--tune-test") || args.Contains("--move-test");
            TestRun = testMode;

            // Проверка обновления без окна (для самопроверки)
            if (updateTestDone != null)
            {
                Updater.CleanupOld(waitPid);
                File.AppendAllText(updateTestDone, string.Format("NEW started: version={0} stamp={1} oldFilesLeft={2}\r\n",
                    BuildInfo.Version, BuildInfo.Stamp, Updater.OldFilesLeft()));
                return 0;
            }
            if (updateTest != null)
            {
                File.AppendAllText(updateTest, "OLD started: version=" + BuildInfo.Version + " stamp=" + BuildInfo.Stamp + "\r\n");
                for (int i = 0; i < 300; i++)
                {
                    System.Threading.Thread.Sleep(1000);
                    string v;
                    if (Updater.NewerAvailable(out v))
                    {
                        File.AppendAllText(updateTest, "OLD detected newer version: " + v + "\r\n");
                        Updater.StartNew("--update-test-done \"" + updateTest + "\"");
                        return 0;
                    }
                }
                File.AppendAllText(updateTest, "OLD timeout: no newer version\r\n");
                return 1;
            }

            // для проверки: снимок окна удаления (ничего не удаляет)
            int usi = Array.IndexOf(args, "--uninstall-shot");
            if (usi >= 0 && usi + 1 < args.Length)
            {
                Application.EnableVisualStyles();
                Ui.InitScale();
                Theme.Init();
                using (var f = new UninstallForm(Updater.Dir))
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(0, 0);
                    f.Show();
                    Application.DoEvents();
                    Util.Wait(0.5);
                    Application.DoEvents();
                    using (var bmp = new Bitmap(f.Width, f.Height))
                    {
                        f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                        bmp.Save(args[usi + 1], ImageFormat.Png);
                    }
                    f.Close();
                }
                return 0;
            }

            // для проверки: снимок окна «Проверка VR» с живыми данными (ничего не меняет, другие копии не мешают)
            int cvs = Array.IndexOf(args, "--checkvr-shot");
            if (cvs >= 0 && cvs + 1 < args.Length)
            {
                Application.EnableVisualStyles();
                Ui.InitScale();
                Theme.Init();
                var found = CheckReport.Capture(Checks.RunVr);
                using (var f = new CheckReportWindow(found, Lang.T("Проверка VR")))
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(0, 0);
                    f.Show();
                    Application.DoEvents();
                    Util.Wait(0.5);
                    Application.DoEvents();
                    using (var bmp = new Bitmap(f.Width, f.Height))
                    {
                        f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                        bmp.Save(args[cvs + 1], ImageFormat.Png);
                    }
                    f.Close();
                }
                return 0;
            }

            // для проверки: снимок окна результата с разными строками (ошибка, внимание, в порядке, совет)
            int rsi = Array.IndexOf(args, "--result-shot");
            if (rsi >= 0 && rsi + 1 < args.Length)
            {
                Application.EnableVisualStyles();
                Ui.InitScale();
                Theme.Init();
                var demo = new ResultCollector();
                demo.Add("Проверка ПК", "head");
                demo.Add("Видеокарта: драйвер свежий", "ok");
                demo.Add("Температура памяти высокая", "warn");
                demo.Add("Не удалось прочитать журнал", "bad");
                demo.Add("Совет: закрой лишние программы", "tip");
                demo.Add("Нет данных о блоке питания", "dim");
                string demoTitle = CheckReport.TakeTitle(demo.Sections, "Результат");
                using (var f = new CheckReportWindow(demo.Sections, demoTitle))
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(0, 0);
                    f.Show();
                    Application.DoEvents();
                    Util.Wait(0.5);
                    Application.DoEvents();
                    using (var bmp = new Bitmap(f.Width, f.Height))
                    {
                        f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                        bmp.Save(args[rsi + 1], ImageFormat.Png);
                    }
                    f.Close();
                }
                return 0;
            }

            // для проверки: снимок окна журнала изменений с живыми данными (ничего не меняет)
            int jsi = Array.IndexOf(args, "--journal-shot");
            if (jsi >= 0 && jsi + 1 < args.Length)
            {
                Application.EnableVisualStyles();
                Ui.InitScale();
                Theme.Init();
                Tuning.Load();
                var groups = ChangeJournal.Build(Backup.Load());
                var jdump = new StringBuilder();
                foreach (var jg in groups)
                {
                    jdump.AppendLine("[" + jg.Key + "] " + Lang.T(jg.Title) + (jg.NeedsAdmin ? " (нужны права)" : ""));
                    foreach (var jl in jg.Lines) jdump.AppendLine("   " + jl.Name + " | было: " + jl.Was + " | сейчас: " + jl.Now);
                }
                File.WriteAllText(args[jsi + 1] + ".txt", jdump.ToString(), new UTF8Encoding(true));
                using (var f = new ChangeJournalWindow(groups))
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(0, 0);
                    f.Show();
                    Application.DoEvents();
                    Util.Wait(0.5);
                    Application.DoEvents();
                    using (var bmp = new Bitmap(f.Width, f.Height))
                    {
                        f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                        bmp.Save(args[jsi + 1], ImageFormat.Png);
                    }
                    f.Close();
                }
                return 0;
            }

            // для проверки: значения датчиков, как в окне «Датчики», в текстовый файл (ничего не меняет)
            int sdi = Array.IndexOf(args, "--sensors-dump");
            if (sdi >= 0 && sdi + 1 < args.Length)
            {
                SysMonitor.Acquire();
                for (int wi = 0; wi < 80 && SysMonitor.Latest.RamTotalGB <= 0; wi++) System.Threading.Thread.Sleep(500);
                System.Threading.Thread.Sleep(4000);
                var sdLines = new StringBuilder();
                foreach (var sg in Sensors.Build(SysMonitor.Latest, Environment.ProcessorCount))
                    foreach (var si in sg.Items)
                        sdLines.AppendLine(sg.Title + " | " + (si.Name ?? "") + " | " + (si.Text ?? SensorFmt.Num(si.Value, si.Decimals, si.Unit)) + " | raw=" + (si.Text == null ? si.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : "-"));
                sdLines.AppendLine("cpuTempNote=" + (SysMonitor.CpuTempNote ?? "-"));
                SysMonitor.Release();
                File.WriteAllText(args[sdi + 1], sdLines.ToString(), new UTF8Encoding(true));
                return 0;
            }
// для проверки: вывод живой проверки Wi-Fi в файл (30 секунд, ничего не меняет, окно не открывается)
            int wlg = Array.IndexOf(args, "--wifilive-log");
            if (wlg >= 0 && wlg + 1 < args.Length)
            {
                var wlText = new StringBuilder();
                var wlOld = Log.Sink;
                Log.Sink = delegate(string t, string k) { wlText.AppendLine("[" + k + "] " + Lang.T(t)); };
                try { WifiLive.Run(); }
                finally { Log.Sink = wlOld; }
                File.WriteAllText(args[wlg + 1], wlText.ToString(), new UTF8Encoding(true));
                return 0;
            }

            // Удаление программы (из «Параметры → Приложения → Установленные приложения»)
            if (args.Contains("--uninstall"))
            {
                // права администратора нужны, чтобы вернуть все настройки; если отказаться — удалим что сможем
                if (!elevated && !Util.IsAdmin())
                {
                    try
                    {
                        var up = new ProcessStartInfo(Application.ExecutablePath, "--uninstall --elevated") { UseShellExecute = true, Verb = "runas" };
                        Process.Start(up);
                        return 0;
                    }
                    catch (Win32Exception) { }
                }
                try { Native.SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Ui.InitScale();
                Theme.Init();
                Install.UninstallInteractive();
                return 0;
            }

            // для проверки: картинки всех моделей шлемов (окно не открывается, другие копии не мешают)
            int s3 = Array.IndexOf(args, "--3d-shots");
            if (s3 >= 0 && s3 + 1 < args.Length) { Model3DFactory.SaveShots(args[s3 + 1]); return 0; }

            // Программа уже открыта — просто показываем её окно (и не спрашиваем права администратора ещё раз)
            if (!testMode && !elevated && !updated && waitPid == 0 && OtherInstanceRunning())
            {
                if (trayStart) return 0;   // уже работает — при входе в Windows окно не показываем
                Application.EnableVisualStyles();
                ShowExistingWindow();
                return 0;
            }

            // Просим права администратора (нужны для схемы питания, служб и NVIDIA). Если отказаться — работаем без них.
            // При запуске вместе с Windows не спрашиваем: задача сама запускает с правами (а без них — молча работаем без них).
            if (!testMode && !elevated && !trayStart && !Util.IsAdmin())
            {
                try
                {
                    // передаём все исходные аргументы (например --pretend-laptop, --wait-pid), иначе они теряются при перезапуске с правами
                    string forwarded = string.Join(" ", args.Where(x => x != "--elevated").Select(x => "\"" + x.Replace("\"", "") + "\"").Concat(new[] { "--elevated" }));
                    var psi = new ProcessStartInfo(Application.ExecutablePath, forwarded);
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                    Process.Start(psi);
                    return 0;
                }
                catch (Win32Exception) { }
            }

            try { Native.SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e) { ErrorLog.Write("окно", e.Exception); ShowCrash(e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                ErrorLog.Write("фон", e.ExceptionObject as Exception);
                if (!testMode) Tuning.Shutdown();   // вентиляторы — обратно автоматике
            };
            if (!testMode) AppDomain.CurrentDomain.ProcessExit += delegate { Tuning.Shutdown(); };
            Ui.InitScale();
            Theme.Init();

            // Проверка обновления из интернета без окна на экране (для самопроверки; запускать копию во временной папке)
            if (onlineTest != null)
            {
                string err;
                var rel = Updater.CheckOnline(out err);
                File.AppendAllText(onlineTest, "check: " + (rel == null ? "none, " + err
                    : rel.Version + " size=" + rel.Size + " sha=" + (rel.Sha256 ?? "-") + " url=" + rel.Url) + "\r\n");
                if (rel != null && Updater.IsNewerThanCurrent(rel.Version))
                {
                    using (var sp = new UpdateSplash(0, true, rel.Version))
                    {
                        sp.StartPosition = FormStartPosition.Manual;
                        sp.Location = new Point(-30000, -30000);
                        sp.Show();
                        Application.DoEvents();
                        try
                        {
                            Updater.DownloadAndInstall(rel, sp);
                            string v, s;
                            Updater.ReadDiskVersion(out v, out s);
                            File.AppendAllText(onlineTest, "installed: " + v + "+" + s + "\r\n");
                        }
                        catch (Exception ex) { File.AppendAllText(onlineTest, "error: " + ex.Message + "\r\n"); }
                    }
                }
                else File.AppendAllText(onlineTest, "not newer than " + (Updater.VersionOverride ?? BuildInfo.Version) + "\r\n");
                return 0;
            }

            if (!testMode) Install.SyncRegisteredVersion();

            // После обновления — окно «Идёт обновление», пока закрывается старая версия и удаляются её файлы
            if (updated && waitPid > 0)
            {
                try { using (var splash = new UpdateSplash(waitPid)) Application.Run(splash); }
                catch { Updater.CleanupOld(waitPid); }
            }
            else Updater.CleanupOld(waitPid);

            // Самопроверка разгона и охлаждения (с правами администратора): включает «Тихий», небольшой разгон
            // и постоянные обороты на несколько секунд, потом возвращает всё как было. Настройки программы — во временной папке.
            int tt = Array.IndexOf(args, "--tune-test");
            if (tt >= 0 && tt + 1 < args.Length)
            {
                var log = new StringBuilder();
                Action<string> L = s => log.AppendLine(s);
                Func<string> state = delegate
                {
                    int c, mn, mx, df; Nvml.PowerInfo(out c, out mn, out mx, out df);
                    string sc; int ac, dc; CpuBoost.Read(out sc, out ac, out dc);
                    int fa, fd, fa1, fd1; CpuBoost.ReadSetting(CpuBoost.FreqP, out sc, out fa, out fd); CpuBoost.ReadSetting(CpuBoost.FreqE, out sc, out fa1, out fd1);
                    var o = Overclock.Read();
                    return string.Format("power={0}W fan={1}% fanKind={2} temp={3} cpuBoost={4}/{5} freqP={8}/{9} freqE={10}/{11} oc={6:0}/{7:0} plan={12} overlay={13}",
                        c, Nvml.FanPct(), FanController.Kind, Nvml.TempC(), ac, dc, o.CoreMHz, o.MemMHz, fa, fd, fa1, fd1, Power.ActiveGuid(), WinPowerMode.OverlayNow());
                };
                Backup.OverrideDir = Path.Combine(Path.GetTempPath(), "game-optimizer-tune-test");
                try
                {
                    try { Directory.Delete(Backup.OverrideDir, true); } catch { }
                    L("admin=" + Util.IsAdmin());
                    string before = state();
                    L("before:      " + before);
                    Tuning.Load();
                    Tuning.ApplyMode("quiet", (t, k) => L("  [" + k + "] " + t));
                    Util.Wait(5);
                    L("quiet:       " + state());
                    L("  oc set: " + (Tuning.SetOc(50, 100) ?? "ok"));
                    L("oc +50/+100: " + state());
                    L("  fixed fan: " + (FanController.Set("fixed", 45) ?? "ok"));
                    Util.Wait(4);
                    L("fixed 45%:   " + state());
                    Tuning.ManCpu = "4"; Tuning.ManCpuMHz = 3000; Tuning.ManFan = "custom";
                    Tuning.ManCurve = new[] { 40, 45, 50, 55, 65, 80, 95, 100 }; Tuning.ManPowerMode = 2;
                    Tuning.ApplyMode("manual", (t, k) => L("  [" + k + "] " + t));
                    Util.Wait(3);
                    L("manual:      " + state() + " watts=" + CpuPower.Watts());
                    Tuning.ResetAll(true, (t, k) => L("  [" + k + "] " + t));
                    Util.Wait(3);
                    string after = state();
                    L("after reset: " + after);
                    L("tuning file left: " + Tuning.FileHasChanges());
                    Func<string, string> core = s => System.Text.RegularExpressions.Regex.Replace(s, @"fan=\d+% |temp=\S+ ", "");
                    L(core(before) == core(after) ? "RESULT: PASS — всё вернулось как было" : "RESULT: FAIL — состояние отличается");
                }
                catch (Exception ex) { L("EXCEPTION " + ex); try { Tuning.ResetAll(true, (t, k) => { }); } catch { } }
                finally { try { Directory.Delete(Backup.OverrideDir, true); } catch { } Backup.OverrideDir = null; }
                File.WriteAllText(args[tt + 1], log.ToString(), new UTF8Encoding(true));
                return 0;
            }

            // Самопроверка переезда в Program Files — всё в тестовой папке (запускать копию из <root>\legacy)
            int mt = Array.IndexOf(args, "--move-test");
            if (mt >= 0 && mt + 2 < args.Length)
            {
                var log = new StringBuilder();
                try
                {
                    string root = args[mt + 1];
                    Install.TestRoot = root;
                    string legacyExe = Application.ExecutablePath;
                    using (var k = Registry.CurrentUser.CreateSubKey(Install.UninstallKey))
                    {
                        k.SetValue("InstallLocation", Updater.Dir);
                        k.SetValue("DisplayIcon", legacyExe + ",0");
                        k.SetValue("UninstallString", "\"" + legacyExe + "\" --uninstall");
                    }
                    Install.CreateShortcut(Install.DesktopLnk, legacyExe, Updater.Dir);
                    Install.CreateShortcut(Install.StartLnk, legacyExe, Updater.Dir);
                    log.AppendLine("before: userLocation=" + Install.IsUserLocation(Updater.Dir) + " registered=" + Install.SameDir(Install.InstalledDir(), Updater.Dir) +
                                   " realDefaultDir=" + Install.DefaultDir);
                    string newExe = Install.MoveToProgramFiles(Path.Combine(root, "pf"));
                    log.AppendLine("new exe exists: " + File.Exists(newExe) + " same size: " + (new FileInfo(newExe).Length == new FileInfo(legacyExe).Length));
                    log.AppendLine("desktop -> " + Install.ShortcutTarget(Install.DesktopLnk));
                    log.AppendLine("start   -> " + Install.ShortcutTarget(Install.StartLnk));
                    log.AppendLine("registry InstallLocation=" + Install.InstalledDir());
                    bool ok = Install.SameDir(Install.ShortcutTarget(Install.DesktopLnk), newExe) && Install.SameDir(Install.ShortcutTarget(Install.StartLnk), newExe) &&
                              Install.SameDir(Install.InstalledDir(), Path.Combine(root, "pf"));
                    // программа без установщика: ни записи в «Установленных приложениях», ни ярлыков — после переезда они должны появиться
                    Registry.CurrentUser.DeleteSubKeyTree(Install.UninstallKey, false);
                    try { File.Delete(Install.DesktopLnk); } catch { }
                    try { File.Delete(Install.StartLnk); } catch { }
                    string newExe2 = Install.MoveToProgramFiles(Path.Combine(root, "pf2"));
                    log.AppendLine("portable: registry=" + Install.InstalledDir() + " version=" + Install.InstalledVersion() +
                                   " desktop -> " + Install.ShortcutTarget(Install.DesktopLnk) + " start -> " + Install.ShortcutTarget(Install.StartLnk));
                    ok = ok && Install.SameDir(Install.InstalledDir(), Path.Combine(root, "pf2")) && Install.InstalledVersion() == BuildInfo.Version &&
                         Install.SameDir(Install.ShortcutTarget(Install.DesktopLnk), newExe2) && Install.SameDir(Install.ShortcutTarget(Install.StartLnk), newExe2);
                    log.AppendLine(ok ? "RESULT: PASS" : "RESULT: FAIL");
                }
                catch (Exception ex) { log.AppendLine("EXCEPTION " + ex); }
                finally { try { Registry.CurrentUser.DeleteSubKeyTree(Install.UninstallKey, false); } catch { } }
                File.WriteAllText(args[mt + 2], log.ToString(), new UTF8Encoding(true));
                return 0;
            }

            // Самопроверка «одной копии» без окон: первый ждёт сигнал, второй его подаёт
            int it = Array.IndexOf(args, "--instance-test");
            if (it >= 0 && it + 1 < args.Length)
            {
                string log = args[it + 1];
                Action<string> append = delegate(string text)
                {
                    for (int i = 0; i < 20; i++)   // обе тестовые копии пишут в один файл — повторяем, если он занят
                    {
                        try { File.AppendAllText(log, text + "\r\n"); return; }
                        catch (IOException) { System.Threading.Thread.Sleep(50); }
                    }
                };
                NameSuffix = "-SelfTest";
                append("start: other running=" + OtherInstanceRunning());
                if (TakeInstance(false))
                {
                    using (var ev = CreateShowEvent())
                        append("first: got instance, signalled=" + ev.WaitOne(15000));
                }
                else
                {
                    System.Threading.EventWaitHandle ev;
                    bool opened = System.Threading.EventWaitHandle.TryOpenExisting(ShowEvent, out ev);
                    if (opened) { ev.Set(); ev.Dispose(); }
                    append("second: instance busy, signalled first=" + opened);
                }
                return 0;
            }

            if (!testMode && !TakeInstance(updated || waitPid > 0))
            {
                if (!trayStart) ShowExistingWindow();
                return 0;
            }
            if (!testMode) Install.CleanupLegacy();   // после переезда в Program Files — убрать старую копию

            try
            {
                using (var form = new MainForm(updated, trayStart && !testMode))
                {
                    if (selfTestOut != null) { form.SelfTest(selfTestOut); return 0; }
                    if (shotsDir != null) { form.Screenshots(shotsDir); return 0; }
                    Application.Run(form);
                }
            }
            catch (Exception ex)
            {
                string outFile = selfTestOut ?? (shotsDir != null ? Path.Combine(shotsDir, "crash.txt") : null);
                if (outFile != null) { File.WriteAllText(outFile, "CRASH: " + ex, new UTF8Encoding(true)); return 1; }
                ShowCrash(ex);
            }
            return 0;
        }

        static void ShowCrash(Exception ex)
        {
            var r = MessageBox.Show(Lang.T("Что-то пошло не так:") + " " + ex.Message + "\n\n" + Lang.T("Отправить отчёт разработчику, чтобы ошибку исправили? Сначала покажу, что в нём (личных данных там нет)."),
                Lang.T("Игровой оптимизатор"), MessageBoxButtons.YesNo, MessageBoxIcon.Error);
            if (r == DialogResult.Yes) { try { Report.ShowDialog(null, null); } catch { } }
        }

        // ---------- одна копия программы: второй запуск просто показывает уже открытое окно
        static string NameSuffix = "";   // для самопроверки — свои имена, чтобы не мешать открытой программе
        static string InstanceMutex { get { return @"Local\GameOptimizer-SingleInstance" + NameSuffix; } }
        static string ShowEvent { get { return @"Local\GameOptimizer-Show" + NameSuffix; } }
        static System.Threading.Mutex instance;

        // Доступ для своего пользователя: открытая с правами администратора копия должна «слышать»
        // и обычный (без прав) второй запуск
        static System.Security.Principal.SecurityIdentifier Me()
        {
            using (var id = System.Security.Principal.WindowsIdentity.GetCurrent()) return id.User;
        }

        public static System.Threading.EventWaitHandle CreateShowEvent()
        {
            var sec = new System.Security.AccessControl.EventWaitHandleSecurity();
            sec.AddAccessRule(new System.Security.AccessControl.EventWaitHandleAccessRule(Me(),
                System.Security.AccessControl.EventWaitHandleRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            bool created;
            return new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, ShowEvent, out created, sec);
        }

        // Уже открыта копия? (проверяем до запроса прав администратора, чтобы не спрашивать зря)
        static bool OtherInstanceRunning()
        {
            try
            {
                System.Threading.Mutex m;
                if (System.Threading.Mutex.TryOpenExisting(InstanceMutex, out m)) { m.Dispose(); return true; }
                return false;
            }
            catch (UnauthorizedAccessException) { return true; }   // есть, но чужие права — всё равно открыта
            catch { return false; }
        }

        static bool TakeInstance(bool waitForOld)
        {
            bool created;
            try
            {
                var sec = new System.Security.AccessControl.MutexSecurity();
                sec.AddAccessRule(new System.Security.AccessControl.MutexAccessRule(Me(),
                    System.Security.AccessControl.MutexRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
                instance = new System.Threading.Mutex(true, InstanceMutex, out created, sec);
                if (created) return true;
                if (!waitForOld) return false;
                // после обновления старая версия ещё закрывается — подождём её
                try { return instance.WaitOne(20000); }
                catch (System.Threading.AbandonedMutexException) { return true; }
            }
            catch { return true; }   // если механизм недоступен — просто работаем
        }

        static void ShowExistingWindow()
        {
            try
            {
                System.Threading.EventWaitHandle ev;
                if (System.Threading.EventWaitHandle.TryOpenExisting(ShowEvent, out ev)) { ev.Set(); ev.Dispose(); return; }
            }
            catch { }
            MessageBox.Show(Lang.T("«Игровой оптимизатор» уже открыт — посмотри на панели задач."), Lang.T("Игровой оптимизатор"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    static class Native
    {
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetDllDirectoryW(string path);

        // Библиотеки Windows и драйвера NVIDIA — только из System32, а не из папки программы или текущей папки
        public static void HardenDllSearch()
        {
            try { SetDllDirectoryW(""); } catch { }
            string sys = Environment.SystemDirectory;
            foreach (var n in new[] { "nvapi64.dll", "nvml.dll", "dwmapi.dll", "uxtheme.dll", "pdh.dll" })
            {
                try { string p = Path.Combine(sys, n); if (File.Exists(p)) LoadLibraryW(p); } catch { }
            }
        }
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        // Заголовок окна в стиле Windows 11: тёмный, в цвет программы, скруглённые углы.
        // Кнопки «свернуть / развернуть / закрыть» остаются системными и работают как обычно.
        // На Windows 10 атрибуты 33–36 просто не действуют — окно выглядит как раньше.
        public static void DarkTitle(IntPtr hwnd)
        {
            try
            {
                int dark = 1; DwmSetWindowAttribute(hwnd, 20, ref dark, 4);          // DWMWA_USE_IMMERSIVE_DARK_MODE
                int round = 2; DwmSetWindowAttribute(hwnd, 33, ref round, 4);        // DWMWA_WINDOW_CORNER_PREFERENCE: DWMWCP_ROUND
                int caption = ColorRef(Theme.Bg); DwmSetWindowAttribute(hwnd, 35, ref caption, 4);   // DWMWA_CAPTION_COLOR
                int text = ColorRef(Theme.Text); DwmSetWindowAttribute(hwnd, 36, ref text, 4);       // DWMWA_TEXT_COLOR
            }
            catch { }
        }

        // Цвет для DWM — в порядке BGR (0x00BBGGRR)
        static int ColorRef(Color c) { return c.R | (c.G << 8) | (c.B << 16); }

        [StructLayout(LayoutKind.Sequential)] struct WtaOptions { public uint Flags, Mask; }
        [DllImport("uxtheme.dll")] static extern int SetWindowThemeAttribute(IntPtr hwnd, int attr, ref WtaOptions opts, uint size);

        // Заголовок окна без значка (он уже есть в самом окне слева); надпись остаётся, на панели задач значок тоже на месте
        public static void PlainCaption(IntPtr hwnd)
        {
            try { var o = new WtaOptions { Flags = 2, Mask = 2 }; SetWindowThemeAttribute(hwnd, 1, ref o, (uint)Marshal.SizeOf(typeof(WtaOptions))); } catch { }   // WTA_NONCLIENT: NODRAWICON
        }

        // Тёмные полосы прокрутки и списки, как в Windows 11
        public static void DarkControl(Control c, string theme = "DarkMode_Explorer")
        {
            EventHandler apply = delegate { try { SetWindowTheme(c.Handle, theme, null); } catch { } };
            if (c.IsHandleCreated) apply(c, EventArgs.Empty);
            c.HandleCreated += apply;
        }
    }

    static class Ui
    {
        public static float Scale = 1f;

        public static void InitScale()
        {
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96f; } catch { Scale = 1f; }
        }

        public static int Px(double v) { return (int)Math.Round(v * Scale); }
        public static Color Hex(string h) { return ColorTranslator.FromHtml(h); }

        public static Label NewLabel(string text, float size, string color, bool bold, int top, int maxWidth = 340)
        {
            var l = new TextLabel();
            l.Text = text;
            l.AutoSize = true;
            l.MaximumSize = new Size(Px(maxWidth), 0);
            l.Font = new Font(bold ? Theme.FontSemi : Theme.FontText, size);
            l.ForeColor = Hex(color);
            l.Margin = new Padding(0, Px(top), 0, Px(2));
            return l;
        }

        // Серые цвета — обычная кнопка, остальные — акцентная (цвет Windows)
        public static Button NewButton(string text, string color, int width = 340, float fontSize = 11f)
        {
            var b = new RoundButton();
            b.Accent = !(color == "#4B5563" || color == "#3F4451");
            b.Text = text;
            b.Font = new Font(Theme.FontText, Math.Max(9.5f, fontSize - 0.5f));
            b.Size = new Size(Px(width), Px(36));
            b.Margin = new Padding(0, Px(8), 0, Px(2));
            return b;
        }
    }

    // Главное окно в стиле «Параметров» Windows 11: меню слева, карточки справа, ниже — результат
    partial class MainForm : Form
    {
        RichTextBox rtb;
        Font fontBody, fontHead;
        ToggleSwitch tgPower, tgGameMode, tgDvr, tgHags;
        readonly List<Control> buttons = new List<Control>();      // блокируются, пока идёт работа
        readonly List<NavItem> nav = new List<NavItem>();
        readonly Dictionary<string, Control[]> pages = new Dictionary<string, Control[]>();
        readonly Dictionary<string, string> pageTitles = new Dictionary<string, string>();
        Label pageTitle, resultTitle;
        StackPanel stack;
        Card resultCard;
        Panel content;
        Card updateCard;
        TextLabel updateText;
        readonly bool justUpdated;

        // «Главное»: плитки разделов
        TileGrid hub;
        readonly Dictionary<string, HubTile> tiles = new Dictionary<string, HubTile>();
        Timer hubTimer;
        DateTime hubSlowAt = DateTime.MinValue;
        bool hubSlowBusy;

        // «Сообщить о проблеме» над «Результатом» — появляется, если что-то не получилось
        RoundButton reportBtn;
        bool resultHasErrors;

        // «Результат» появляется, только когда в нём что-то есть, и только на той странице, где появился.
        // Его можно свернуть в полоску или очистить (тогда он прячется совсем).
        RoundButton resultFoldBtn, resultClearBtn;
        bool resultCollapsed;
        string resultPage;

        // «Главное»: итог проверки компьютера; подробности — по кнопке в «Результат»
        SettingRow checkRow;
        RoundButton checkMoreBtn;
        List<KeyValuePair<string, string>> lastCheck;
        const string CheckIdleText = "Видеокарта, процессор, память, питание, сеть и фоновые программы — что мешает играм. Ничего не меняет.";

        ProgressSweep checkBar;
        RoundButton checkStartBtn;
        System.Threading.Thread checkWorker;

        // Проверка: toResult — сразу печатать в «Результат» (нажали «Проверить»), иначе тихо — только итог в карточке.
        // Сама проверка идёт в фоновом потоке, а окно каждые 40 мс двигает полоску и показывает текущий шаг.
        void RunHomeCheck(bool toResult)
        {
            if (checkWorker != null) return;
            var queue = new Queue<KeyValuePair<string, string>>();
            var lines = new List<KeyValuePair<string, string>>();
            var gate = new object();
            bool done = false;
            var old = Log.Sink;
            Log.Sink = delegate(string text, string kind) { lock (gate) queue.Enqueue(new KeyValuePair<string, string>(text, kind)); };
            if (checkRow != null) { checkMoreBtn.Enabled = false; checkStartBtn.Enabled = false; checkBar.Visible = true; checkRow.PerformLayout(); }
            string lastStep = null;
            int ticks = 0;
            checkWorker = new System.Threading.Thread(delegate ()
            {
                try { Checks.Run(); }
                catch (Exception ex) { ErrorLog.Write("проверка компьютера", ex); }
                finally { lock (gate) done = true; }
            });
            checkWorker.IsBackground = true;
            checkWorker.Start();
            var anim = new Timer { Interval = 40 };
            anim.Tick += delegate
            {
                List<KeyValuePair<string, string>> batch;
                lock (gate) { batch = queue.ToList(); queue.Clear(); }
                foreach (var l in batch)
                {
                    lines.Add(l);
                    if (toResult) WriteLine(l.Key, l.Value);
                    if (!string.IsNullOrEmpty(l.Key)) lastStep = l.Key;
                }
                ticks++;
                if (checkRow != null)
                {
                    checkBar.Step();
                    string dots = new string('.', 1 + (ticks / 8) % 3);
                    checkRow.Description = Lang.T("Проверяю компьютер") + dots + (lastStep != null ? "\n" + ShortStep(lastStep) : "");
                    checkRow.Invalidate();
                }
                bool finished;
                lock (gate) finished = done;
                if (!finished) return;
                anim.Stop();
                anim.Dispose();
                Log.Sink = old;
                checkWorker = null;
                lastCheck = lines;
                if (checkRow != null) { checkBar.Visible = false; checkStartBtn.Enabled = true; checkRow.PerformLayout(); }
                UpdateCheckRow();
            };
            anim.Start();
        }

        static string ShortStep(string s)
        {
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length > 90 ? s.Substring(0, 90) + "…" : s;
        }

        void UpdateCheckRow()
        {
            if (checkRow == null) return;
            checkMoreBtn.Enabled = lastCheck != null;
            if (lastCheck == null) { checkRow.Description = CheckIdleText; }
            else
            {
                var issues = lastCheck.Where(l => l.Value == "bad" || l.Value == "warn").ToList();
                string when = DateTime.Now.ToString("HH:mm");
                checkRow.Description = issues.Count == 0
                    ? "✔ Всё в порядке — ничего не мешает играм. Проверено в " + when + "."
                    : "Найдено замечаний: " + issues.Count + " — нажми «Подробнее». Проверено в " + when + ".\n" + (issues[0].Value == "bad" ? "✖  " : "⚠  ") + issues[0].Key;
            }
            checkRow.Invalidate();
            if (currentPage == "home") content.PerformLayout();
        }

        void ShowLastCheck()
        {
            if (lastCheck == null) return;
            ClearOut();
            foreach (var l in lastCheck) WriteLine(l.Key, l.Value);
        }

        // Окно «Что нового»: новости и все обновления; если есть новая версия — кнопка «Обновить»
        void ShowNews()
        {
            string newer = pendingOnline != null ? pendingOnline.Version : pendingLocal;
            using (var w = new NewsWindow(newer, newer != null ? (Action)OnUpdateButton : null)) w.ShowDialog(this);
        }

        // «Настройки»: состояние обновлений прямо в карточке
        Panel updPair;
        SettingRow updRow;
        RoundButton updBtn;
        string updChecked;   // когда последний раз проверяли и что вышло

        // «Профили игр» прямо в окне
        List<GameInfo> shownGames;
        PcTier foundTier;
        SettingRow sessionRow, pcRow;
        ToggleSwitch tgAuto;
        readonly List<Control> gameControls = new List<Control>();

        ProcessTable procTable;

        public MainForm(bool justUpdated = false, bool hidden = false)
        {
            this.justUpdated = justUpdated;
            startHidden = hidden;
            Text = Lang.T("Игровой оптимизатор");
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            Icon appIcon = AppIcon.Load(0);   // все размеры — чёткий значок в заголовке и на панели задач
            if (appIcon != null) Icon = appIcon;
            var wa = Screen.PrimaryScreen.WorkingArea;
            int w = Math.Min(Ui.Px(1120), wa.Width - 40);
            int h = Math.Min(Ui.Px(800), wa.Height - 40);
            Size = new Size(w, h);
            MinimumSize = new Size(Math.Min(Ui.Px(880), w), Math.Min(Ui.Px(560), h));
            fontBody = Theme.Body;
            fontHead = new Font(Theme.FontSemi, 12f);

            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 2;
            root.RowCount = 1;
            root.BackColor = Theme.Bg;
            root.Padding = new Padding(Ui.Px(8), Ui.Px(8), Ui.Px(24), Ui.Px(20));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.Px(276)));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            // ---- меню слева
            var side = new FlowLayoutPanel();
            side.Dock = DockStyle.Fill;
            side.FlowDirection = FlowDirection.TopDown;
            side.WrapContents = false;
            side.AutoScroll = true;
            side.BackColor = Theme.Bg;
            side.Margin = new Padding(0);
            side.Padding = new Padding(Ui.Px(6), Ui.Px(6), Ui.Px(12), 0);
            root.Controls.Add(side, 0, 0);

            var head = new Panel();
            head.Size = new Size(Ui.Px(248), Ui.Px(66));
            head.Margin = new Padding(0, 0, 0, Ui.Px(14));
            head.BackColor = Theme.Bg;
            if (appIcon != null)
            {
                var pic = new PictureBox();
                pic.Image = new Icon(appIcon, Ui.Px(32), Ui.Px(32)).ToBitmap();
                pic.SizeMode = PictureBoxSizeMode.Zoom;
                pic.Bounds = new Rectangle(Ui.Px(8), Ui.Px(15), Ui.Px(36), Ui.Px(36));
                head.Controls.Add(pic);
            }
            var t1 = new Label { Text = Lang.T("Игровой оптимизатор"), Font = new Font(Theme.FontSemi, 11.5f), ForeColor = Theme.Text, AutoSize = true, Location = new Point(Ui.Px(52), Ui.Px(14)) };
            var t2 = new Label { Text = Lang.T("Ускорение ПК для игр и VR"), Font = Theme.Small, ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(Ui.Px(53), Ui.Px(38)) };
            head.Controls.Add(t1);
            head.Controls.Add(t2);
            side.Controls.Add(head);

            AddCaption(side, "Обзор");
            AddNav(side, Glyph.Home, "Главное", "home");
            AddNav(side, Glyph.Chart, "Датчики", "monitor");
            AddCaption(side, "Производительность");
            AddNav(side, Glyph.Speed, "Ускорение", "boost");
            AddNav(side, Glyph.List, "Профили игр", "profiles");
            AddNav(side, Glyph.Memory, "Память", "memory");
            if (GpuVendor.ShowNvidia) AddNav(side, Glyph.Display, "NVIDIA", "nvidia");   // у кого какая видеокарта — тот раздел и видно
            if (GpuVendor.IsAmd) AddNav(side, Glyph.Display, "AMD", "amd");
            if (!Laptop.IsLaptop) AddNav(side, Glyph.Power, "Разгон и охлаждение", "oc");   // на ноутбуке это внутри раздела «Ноутбук»
            if (Laptop.IsLaptop) AddNav(side, Glyph.Laptop, "Ноутбук", "laptop");
            AddCaption(side, "Устройства");
            AddNav(side, Glyph.View, "VR", "vr");
            AddCaption(side, "Программа");
            AddNav(side, "", "Настройки", "settings");

            bool admin = Util.IsAdmin();
            var adm = new TextLabel
            {
                Text = admin ? "Права администратора: есть" : "Без прав администратора —\nчасть функций не сработает",
                Font = Theme.Small,
                ForeColor = admin ? Theme.TextDim : Ui.Hex("#FCE100"),
                AutoSize = true,
                MaximumSize = new Size(Ui.Px(240), 0),
                Margin = new Padding(Ui.Px(12), Ui.Px(24), 0, 0)
            };
            side.Controls.Add(adm);
            side.Controls.Add(new TextLabel
            {
                Text = "Версия " + BuildInfo.Version + " · " + Updater.BuildDate,
                Font = Theme.Small,
                ForeColor = Theme.TextDim,
                AutoSize = true,
                MaximumSize = new Size(Ui.Px(240), 0),
                Margin = new Padding(Ui.Px(12), Ui.Px(6), 0, 0)
            });

            // Карточка «Вышла новая версия» (появляется сама)
            updateCard = new Card();
            updateCard.Size = new Size(Ui.Px(248), Ui.Px(118));
            updateCard.Margin = new Padding(0, Ui.Px(18), 0, 0);
            updateCard.Visible = false;
            updateText = new TextLabel { Font = Theme.Body, ForeColor = Theme.Text, BackColor = Theme.Card, AutoSize = true, MaximumSize = new Size(Ui.Px(220), 0), Location = new Point(Ui.Px(14), Ui.Px(12)) };
            var upBtn = new RoundButton { Accent = true, Text = "Обновить сейчас" };
            upBtn.Bounds = new Rectangle(Ui.Px(14), Ui.Px(70), Ui.Px(220), Ui.Px(34));
            upBtn.Click += delegate { OnUpdateButton(); };
            updateCard.Controls.Add(updateText);
            updateCard.Controls.Add(upBtn);
            side.Controls.Add(updateCard);

            var updTimer = new Timer();
            updTimer.Interval = 15000;
            updTimer.Tick += delegate { CheckForUpdate(); };
            updTimer.Start();

            // Обновления из интернета — при запуске и раз в 6 часов
            var onlineTimer = new Timer();
            onlineTimer.Interval = 6 * 60 * 60 * 1000;
            onlineTimer.Tick += delegate { CheckOnlineInBackground(); };
            onlineTimer.Start();

            // ---- справа: заголовок, карточки, результат (раскладка вручную — так надёжнее)
            content = new Panel();
            content.Dock = DockStyle.Fill;
            content.BackColor = Theme.Bg;
            content.Margin = new Padding(Ui.Px(16), 0, 0, 0);
            root.Controls.Add(content, 1, 0);

            pageTitle = new Label { Font = Theme.Title, ForeColor = Theme.Text, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, BackColor = Theme.Bg };
            stack = new StackPanel();
            Native.DarkControl(stack);   // тёмная полоса прокрутки
            resultTitle = new Label { Text = Lang.T("Результат"), Font = Theme.Semibold, ForeColor = Theme.Text, AutoSize = false, TextAlign = ContentAlignment.BottomLeft, BackColor = Theme.Bg };
            resultCard = new Card();
            resultCard.Padding = new Padding(Ui.Px(20), Ui.Px(14), Ui.Px(8), Ui.Px(14));
            rtb = new RichTextBox();
            rtb.Dock = DockStyle.Fill;
            rtb.ReadOnly = true;
            rtb.BorderStyle = BorderStyle.None;
            rtb.BackColor = Theme.Card;
            rtb.ForeColor = Theme.Text;
            rtb.Font = fontBody;
            rtb.DetectUrls = false;
            Native.DarkControl(rtb);
            resultCard.Controls.Add(rtb);
            reportBtn = new RoundButton { Accent = false, Text = "Сообщить о проблеме", Height = Ui.Px(32), Visible = false };
            reportBtn.FitWidth(150);
            reportBtn.Click += delegate { OpenReport(); };
            resultFoldBtn = new RoundButton { Accent = false, Text = "Свернуть", Height = Ui.Px(32), Visible = false };
            resultFoldBtn.FitWidth(100);
            resultFoldBtn.Click += delegate { resultCollapsed = !resultCollapsed; UpdateFoldText(); content.PerformLayout(); };
            resultClearBtn = new RoundButton { Accent = false, Text = "Очистить", Height = Ui.Px(32), Visible = false };
            resultClearBtn.FitWidth(100);
            resultClearBtn.Click += delegate { ClearOut(); };
            content.Controls.Add(pageTitle);
            content.Controls.Add(stack);
            content.Controls.Add(resultTitle);
            content.Controls.Add(reportBtn);
            content.Controls.Add(resultFoldBtn);
            content.Controls.Add(resultClearBtn);
            content.Controls.Add(resultCard);
            reportBtn.BringToFront();
            resultFoldBtn.BringToFront();
            resultClearBtn.BringToFront();
            content.Layout += delegate { LayoutContent(); };

            monTimer = new Timer();
            monTimer.Interval = 1000;
            monTimer.Tick += delegate { if (currentPage == "monitor" && !PausedForGame) { RefreshMonitor(); content.PerformLayout(); } };

            hubTimer = new Timer();
            hubTimer.Interval = 2000;
            hubTimer.Tick += delegate { if (currentPage == "home" && !PausedForGame) RefreshHubLive(); };

            tuneTimer = new Timer();
            tuneTimer.Interval = 2000;
            tuneTimer.Tick += delegate { if (currentPage == "oc" && WindowState != FormWindowState.Minimized && !PausedForGame) RefreshTuneLive(); };

            // Ноутбук: «Авто» от сети / от батареи (пока программа открыта) и живые цифры в разделе
            lapTimer = new Timer();
            lapTimer.Interval = 5000;
            lapTimer.Tick += delegate
            {
                if (noSideEffects) return;
                try { Laptop.Tick(WriteLine); } catch (Exception ex) { ErrorLog.Write("ноутбук", ex); }
                if (currentPage == "laptop" && WindowState != FormWindowState.Minimized && !PausedForGame) RefreshLaptop();
            };

            // Окно свёрнуто или спрятано у часов — показатели для экрана не собираем (меньше нагрузки во время игры)
            EventHandler away = delegate
            {
                bool min = WindowState == FormWindowState.Minimized || !Visible;
                bool needs = currentPage == "monitor" || currentPage == "home";
                if (min && needs && !monPaused) { SysMonitor.Release(); monPaused = true; }
                else if (!min && monPaused) { SysMonitor.Acquire(); monPaused = false; }
            };
            Resize += away;
            VisibleChanged += away;

            Profiles.LoadSettings();
            Profiles.RecoverAfterCrash();

            BuildPages();
            ShowPage("home");

            Log.Sink = WriteLine;
            Profiles.Notify = delegate(string text, string kind)
            {
                try { BeginInvoke(new Action(delegate { WriteLine(text, kind); RefreshSessionRow(); })); } catch { }
            };
            Profiles.ReportReady = delegate(GameReport r)
            {
                try { BeginInvoke(new Action(delegate { OnGameReport(r); })); } catch { }
            };
            InitTray();
            // Крестик при включённом «Значке у часов» — окно прячется, программа работает дальше
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (CloseToTray(e)) return;
                Profiles.ReportReady = null;
                Profiles.Shutdown(); Tuning.Shutdown();
            };

            // Второй запуск программы просит показать это окно
            try
            {
                var showEv = Program.CreateShowEvent();
                var waiter = new System.Threading.Thread(delegate ()
                {
                    while (true)
                    {
                        showEv.WaitOne();
                        try { BeginInvoke(new Action(ShowFromTray)); }   // и из-за часов тоже
                        catch { }
                    }
                });
                waiter.IsBackground = true;
                waiter.Start();
            }
            catch { }
            Load += delegate { Native.DarkTitle(Handle); Native.PlainCaption(Handle); };
            Shown += delegate { if (!startupDone) StartupWork(false); };
            if (Theme.WindowOpacity < 1 && !Program.TestRun) Opacity = Theme.WindowOpacity;   // «Прозрачность окна» из «Настроек»
        }

        // Запуск: при обычном старте — когда окно показалось; при старте вместе с Windows — сразу, без окна
        void StartupWork(bool inTray)
        {
            if (startupDone) return;
            startupDone = true;
            // после обновления — окно «Что нового» (когда окно программы уже на экране)
            if (justUpdated && !inTray && !noSideEffects) BeginInvoke(new Action(ShowNews));
            // безопасность: старая установка в папке пользователя — предложить переезд в Program Files (один раз)
            if (!noSideEffects && !inTray && Util.IsAdmin() && Install.NeedsMove()) BeginInvoke(new Action(OfferMove));
            // после обновления с версии, где папка называлась по-русски, — переезд в папку GameOptimizer (английское название)
            if (!noSideEffects && !inTray && Util.IsAdmin() && Install.NeedsFolderMove()) BeginInvoke(new Action(MoveFolder));
            // своя схема питания: одна и с названием на языке программы (старые версии называли её «VR Optimizer» и оставляли копии)
            if (!noSideEffects && Util.IsAdmin())
                try
                {
                    string note = Power.Tidy(Backup.Load());
                    if (note != null) WriteLine(note, "dim");
                    // лишние копии удаляем только с согласия: спросим, когда окно уже на экране
                    if (Power.ExtraPlans(Backup.Load()).Count > 0) BeginInvoke(new Action(OfferPowerCleanup));
                }
                catch (Exception ex) { ErrorLog.Write("схема питания", ex); }
            // режим работы (Тихий/Турбо/…) — как в прошлый раз; если программа закрылась аварийно — вентиляторы снова в авто
            if (!noSideEffects)
                try { string note = Tuning.Startup(); if (note != null) WriteLine(note, "dim"); }
                catch (Exception ex) { ErrorLog.Write("режим работы", ex); }
            if (!noSideEffects && Laptop.IsLaptop)
            {
                try { string note = Laptop.Startup(); if (note != null) WriteLine(note, "warn"); }
                catch (Exception ex) { ErrorLog.Write("ноутбук", ex); }
                lapTimer.Start();
            }
            // проверка файлов программы: ярлыки, запись в «Установленных приложениях», автозапуск — чиним тихо
            if (!noSideEffects)
            {
                var t = new System.Threading.Thread(delegate ()
                {
                    List<SelfCheck.Line> fixedLines = null;
                    try { fixedLines = SelfCheck.OnStartup(); } catch (Exception ex) { ErrorLog.Write("проверка файлов", ex); }
                    if (fixedLines != null && fixedLines.Count > 0)
                        try { BeginInvoke(new Action(delegate { foreach (var l in fixedLines) WriteLine(l.Text, "dim"); })); } catch { }
                });
                t.IsBackground = true;
                t.Priority = System.Threading.ThreadPriority.BelowNormal;
                t.Start();
            }
            CheckForUpdate();
            CheckOnlineInBackground();
            // заранее найти игры в фоне — тогда раздел «Профили игр» откроется сразу
            FindGamesInBackground(Profiles.AutoEnabled);
            if (!inTray) RunHomeCheck(false);
        }

        OnlineRelease pendingOnline;
        string pendingLocal;

        // Новая сборка в папке программы
        void CheckForUpdate()
        {
            if (updateCard.Visible) return;
            string v;
            if (!Updater.LocalAllowed || !Updater.NewerAvailable(out v)) return;
            pendingOnline = null;
            pendingLocal = v;
            updateText.Text = "Вышла новая версия " + v + ". Обновление займёт пару секунд.";
            updateCard.Visible = true;
            SetUpdateRow(null);
        }

        string UpdBase { get { return "Установлена версия " + BuildInfo.Version + " от " + Updater.BuildDate + "."; } }

        // «Что нового» из описания выпуска на GitHub — раздел на языке программы (см. ReleaseNotes)
        static List<string> WhatsNewLines(string notes) { return ReleaseNotes.Lines(notes, Lang.Code); }

        // Для самопроверки: строки «Что нового» для языка code (через « | »)
        public static string WhatsNewLinesForTest(string notes, string code) { return string.Join(" | ", ReleaseNotes.Lines(notes, code)); }
        // Карточка «Обновления» в разделе «Настройки»: версия, результат проверки, что нового и кнопка
        void SetUpdateRow(string note)
        {
            if (updRow == null) return;
            string desc = UpdBase;
            if (pendingOnline != null)
            {
                desc += " Вышла версия " + pendingOnline.Version + (pendingOnline.Size > 0 ? string.Format(" ({0:N1} МБ)", pendingOnline.Size / 1048576.0) : "") + ". Что нового:";
                var lines = WhatsNewLines(pendingOnline.Notes);
                foreach (var l in lines.Take(6)) desc += "\n•  " + l;
                if (lines.Count > 6) desc += "\n…и ещё " + (lines.Count - 6);
                SetUpdBtn("Обновить до " + pendingOnline.Version, true);
            }
            else if (pendingLocal != null)
            {
                desc += " Рядом с программой лежит новая сборка " + pendingLocal + " — обновление займёт пару секунд.";
                SetUpdBtn("Обновить до " + pendingLocal, true);
            }
            else
            {
                desc += " " + (note ?? updChecked ?? (Updater.OnlineConfigured
                    ? "Новые версии скачиваются с GitHub — программа сама проверяет их при запуске и раз в 6 часов."
                    : "Новые сборки в папке программы подхватываются сами."));
                SetUpdBtn("Проверить обновления", false);
            }
            updRow.Description = desc;
            updRow.Invalidate();
            if (currentPage == "settings") content.PerformLayout();
            if (currentPage == "home") RefreshHubSlow(true);
        }

        void SetUpdBtn(string text, bool accent)
        {
            if (updBtn.Text == text && updBtn.Accent == accent) return;
            updBtn.Text = text;
            updBtn.Accent = accent;
            updBtn.FitWidth(130);
            updBtn.Invalidate();
            RepackPair(updPair);
            updRow.PerformLayout();
        }

        void OnUpdateButton()
        {
            if (pendingOnline != null) { StartOnlineUpdate(pendingOnline); return; }
            if (pendingLocal != null)
            {
                try { Updater.StartNew("--updated"); ExitApp(); }
                catch (Exception ex) { ShowMsg("Не получилось запустить новую версию: " + ex.Message); }
                return;
            }
            CheckUpdatesNow();
        }

        // Новая версия на GitHub (проверка в фоне, окно не подвисает)
        void CheckOnlineInBackground()
        {
            if (!Updater.OnlineConfigured || !Updater.LocalAllowed || updateCard.Visible) return;   // из папки, куда пишут все, не обновляемся
            var t = new System.Threading.Thread(delegate ()
            {
                string err;
                var rel = Updater.CheckOnline(out err);
                if (rel == null || !Updater.IsNewerThanCurrent(rel.Version)) return;
                try { BeginInvoke(new Action(delegate { ShowOnlineUpdate(rel); })); } catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        void ShowOnlineUpdate(OnlineRelease rel)
        {
            if (pendingLocal != null) return;   // новая сборка рядом с программой — важнее
            pendingOnline = rel;
            updateText.Text = "Вышла версия " + rel.Version + (rel.Size > 0 ? string.Format(" ({0:N1} МБ)", rel.Size / 1048576.0) : "") + ". Скачать и обновить?";
            updateCard.Visible = true;
            SetUpdateRow(null);
            // окно спрятано у часов — сообщим там (по нажатию откроется окно с кнопкой «Обновить сейчас»)
            if (!Visible && tray != null && tray.Visible)
                tray.ShowBalloonTip(6000, Lang.T("Игровой оптимизатор"), Lang.F("Вышла версия {0}. Нажми, чтобы обновить.", rel.Version), ToolTipIcon.Info);
        }

        // Кнопка «Проверить обновления»: результат — прямо в карточке «Обновления», окно не подвисает
        void CheckUpdatesNow()
        {
            string v;
            if (Updater.LocalAllowed && Updater.NewerAvailable(out v)) { CheckForUpdate(); return; }
            if (!Updater.OnlineConfigured) { SetUpdateRow("Новые сборки в папке программы подхватываются сами."); return; }
            // Скачанная из интернета сборка запускается с правами администратора: из папки, куда пишут все, — нельзя
            if (!Updater.LocalAllowed) { SetUpdateRow("Обновление из интернета — только если программа стоит в Program Files. Перенеси её: «Настройки» → «Перенести в Program Files»."); return; }
            updBtn.Enabled = false;
            updRow.Description = UpdBase + " Проверяю, есть ли новая версия…";
            updRow.Invalidate();
            var t = new System.Threading.Thread(delegate ()
            {
                string err = null;
                OnlineRelease rel = null;
                try { rel = Updater.CheckOnline(out err); } catch (Exception ex) { err = ex.Message; }
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        updBtn.Enabled = true;
                        if (rel == null) { SetUpdateRow("✖ Не получилось проверить: " + err + ". Проверь интернет и нажми ещё раз."); return; }
                        if (Updater.IsNewerThanCurrent(rel.Version)) { ShowOnlineUpdate(rel); return; }
                        updChecked = "✔ Это последняя версия (проверено в " + DateTime.Now.ToString("HH:mm") + ").";
                        SetUpdateRow(null);
                    }));
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        // Скачать новую версию из интернета: окно «Идёт обновление» с мегабайтами и скоростью
        void StartOnlineUpdate(OnlineRelease rel)
        {
            var splash = new UpdateSplash(0, true, rel.Version);
            splash.Show();
            Hide();
            var t = new System.Threading.Thread(delegate ()
            {
                try
                {
                    Updater.DownloadAndInstall(rel, splash);
                    splash.SetStatus("Готово, запускаю новую версию…");
                    BeginInvoke(new Action(delegate
                    {
                        try { Updater.StartNew("--updated"); }
                        catch (Exception ex) { splash.Close(); Show(); ShowMsg("Не получилось запустить новую версию: " + ex.Message); return; }
                        splash.Close();
                        ExitApp();
                    }));
                }
                catch (Exception ex)
                {
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            splash.Close();
                            Show();
                            ShowMsg("Обновление не удалось: " + ex.Message + "\n\nПрограмма осталась прежней версии.");
                        }));
                    }
                    catch { }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        bool ResultShown { get { return currentPage != "monitor" && rtb.TextLength > 0 && resultPage == currentPage; } }

        void UpdateFoldText()
        {
            resultFoldBtn.Text = resultCollapsed ? "Развернуть" : "Свернуть";
            resultFoldBtn.FitWidth(100);
            resultFoldBtn.Invalidate();
        }

        void LayoutContent()
        {
            int w = content.ClientSize.Width, h = content.ClientSize.Height;
            int titleH = Ui.Px(58), rh = Ui.Px(40);
            pageTitle.SetBounds(0, 0, w, titleH);
            bool show = ResultShown;
            resultTitle.Visible = resultFoldBtn.Visible = resultClearBtn.Visible = show;
            resultCard.Visible = show && !resultCollapsed;
            reportBtn.Visible = show && resultHasErrors;
            if (!show || resultCollapsed)
            {
                // «Результата» нет (или он свёрнут в полоску) — карточки на всю высоту, с прокруткой, если не влезают
                int room = Math.Max(Ui.Px(100), h - titleH - (show ? rh + Ui.Px(4) : 0));
                int sw = w - SystemInformation.VerticalScrollBarWidth - Ui.Px(4);
                stack.AutoScroll = true;
                stack.AutoScrollMinSize = new Size(0, stack.Measure(sw));
                stack.SetBounds(0, titleH, w, room);
                if (show) LayoutResultHeader(w, h - rh);
            }
            else
            {
                // карточки сверху, «Результат» снизу; если карточки не влезают (маленький экран ноутбука,
                // длинная страница) — они прокручиваются, а «Результат» остаётся виден
                int sh = stack.Measure(w);
                int minResult = Math.Max(Ui.Px(210), (h - titleH) * 3 / 10);
                int room = Math.Max(Ui.Px(120), h - titleH - minResult);   // очень низкое окно — всё равно прокрутка
                if (sh > room)
                {
                    int sw = w - SystemInformation.VerticalScrollBarWidth - Ui.Px(4);
                    stack.AutoScroll = true;
                    stack.AutoScrollMinSize = new Size(0, stack.Measure(sw));
                    sh = room;
                }
                else
                {
                    stack.AutoScroll = false;
                    stack.AutoScrollMinSize = Size.Empty;
                }
                stack.SetBounds(0, titleH, w, sh);
                int y = titleH + sh;
                LayoutResultHeader(w, y);
                y += rh + Ui.Px(8);
                resultCard.SetBounds(0, y, w, Math.Max(Ui.Px(120), h - y));
            }
            stack.PerformLayout();
        }

        // Строка над «Результатом»: название слева, справа «Сообщить о проблеме» (если были ошибки), «Свернуть», «Очистить»
        void LayoutResultHeader(int w, int y)
        {
            int rh = Ui.Px(40), x = w;
            foreach (var b in new[] { resultClearBtn, resultFoldBtn, reportBtn })
            {
                if (!b.Visible) continue;
                b.Location = new Point(x - b.Width, y + rh - b.Height + Ui.Px(2));
                x = b.Left - Ui.Px(8);
            }
            resultTitle.SetBounds(Ui.Px(2), y, Math.Max(Ui.Px(60), x - Ui.Px(6)), rh);
        }
        // ---------- мониторинг
        string currentPage;
        SensorTable sensorTable;
        int cpuCores;
        Timer monTimer;

        static string N0(double v, string unit) { return double.IsNaN(v) ? "—" : v.ToString("0") + unit; }
        static string N1(double v, string unit) { return double.IsNaN(v) ? "—" : v.ToString("0.0") + unit; }

        void RefreshMonitor()
        {
            var s = SysMonitor.Latest;
            var g = s.Gpu;
            if (cpuCores == 0)
            {
                cpuCores = (int)Util.L(Util.P(Util.Wmi("SELECT NumberOfCores FROM Win32_Processor").FirstOrDefault(), "NumberOfCores"));
                if (cpuCores == 0) cpuCores = -1;
            }
            // датчики: минимум, максимум и график записываем, только когда снимок уже пришёл
            sensorTable.Feed(Sensors.Build(s, cpuCores), s.RamTotalGB > 0);

            string game = Profiles.ActiveGameName;
            procTable.Rows = s.Procs;
            procTable.TotCpu = s.CpuUsage;
            procTable.TotMem = s.RamPct;
            procTable.TotDisk = s.DiskPct;
            procTable.TotGpu = g.Ok ? g.Util : double.NaN;
            procTable.RamTotalMB = s.RamTotalGB * 1024;
            procTable.GamePids = Profiles.ActivePids();
            procTable.Sub = (game != null ? "Играешь: " + game + " — выделена цветом. " : "") +
                "Как в диспетчере задач: кто сейчас нагружает компьютер. Нажми на столбец, чтобы отсортировать.";
            procTable.Invalidate();
            RefreshMonitorExtras();
        }

        // Короткая подпись над группой пунктов в боковом меню
        void AddCaption(Control parent, string text)
        {
            parent.Controls.Add(new Label
            {
                Text = Lang.T(text),
                Font = Theme.Small,
                ForeColor = Theme.TextDim,
                BackColor = Theme.Bg,
                AutoSize = true,
                Margin = new Padding(Ui.Px(14), Ui.Px(12), 0, Ui.Px(2))
            });
        }

        void AddNav(Control parent, string icon, string text, string key)
        {
            var n = new NavItem(icon, text);
            n.Tag = key;
            n.Click += delegate { ShowPage(key); };
            nav.Add(n);
            buttons.Add(n);
            parent.Controls.Add(n);
        }

        // Результаты действий — в отдельном окне: всё, что действие пишет в вывод, показываем после него
        ResultCollector activeResults;   // сюда попадает вывод текущего действия
        int resultDepth;                 // вложенные действия пишут в тот же результат

        void RunWithResults(Action action)
        {
            if (resultDepth > 0) { action(); return; }
            var collector = new ResultCollector();
            var old = Log.Sink;
            Log.Sink = collector.Add;
            activeResults = collector;
            resultDepth++;
            try { action(); }
            finally
            {
                resultDepth--;
                activeResults = null;
                Log.Sink = old;
                if (collector.HasLines) ShowResultWindow(collector.Sections);
            }
        }

        void ShowResultWindow(List<CheckSection> sections)
        {
            string title = CheckReport.TakeTitle(sections, Lang.T("Результат"));
            using (var w = new CheckReportWindow(sections, title)) w.ShowDialog(this);
        }
        RoundButton Btn(string text, bool accent, Action onClick)
        {
            var b = new RoundButton();
            b.Accent = accent;
            b.Text = text;
            b.Height = Ui.Px(34);
            b.FitWidth(130);
            b.Click += delegate { RunWithResults(onClick); };
            buttons.Add(b);
            return b;
        }

        ToggleSwitch Toggle()
        {
            var t = new ToggleSwitch();
            t.Checked = true;
            buttons.Add(t);
            return t;
        }

        void BuildPages()
        {
            // Главное: все разделы плитками, с коротким состоянием каждого
            pageTitles["home"] = "Главное";
            hub = new TileGrid();
            AddTile("monitor", Glyph.Chart, "Датчики", "Температуры, нагрузка и частоты, как в GPU-Z");
            AddTile("boost", Glyph.Speed, "Ускорение", "Питание, игровой режим, запись Xbox");
            AddTile("profiles", Glyph.List, "Профили игр", "Настройки под каждую игру");
            AddTile("memory", Glyph.Memory, "Память", "Автозагрузка, фоновые службы, частота ОЗУ");
            if (GpuVendor.ShowNvidia) AddTile("nvidia", Glyph.Display, "NVIDIA", "Настройки драйвера и DLSS");
            if (GpuVendor.IsAmd) AddTile("amd", Glyph.Display, "AMD", "AMD Software, FSR и другие технологии");
            if (!Laptop.IsLaptop) AddTile("oc", Glyph.Power, "Разгон и охлаждение", "Режимы, разгон, вентиляторы");
            if (Laptop.IsLaptop) AddTile("laptop", Glyph.Laptop, "Ноутбук", "Режим, батарея, частота экрана");
            AddTile("vr", Glyph.View, "VR", "Шлем, сеть и VR-программы");
            AddTile("settings", Glyph.Settings, "Настройки", "Версия " + BuildInfo.Version);   // обновления и откат — там
            checkMoreBtn = Btn("Подробнее", false, ShowLastCheck);
            checkMoreBtn.Enabled = false;
            checkBar = new ProgressSweep { Visible = false };
            checkStartBtn = Btn("Проверить", true, delegate { ClearOut(); RunHomeCheck(true); });
            checkRow = new SettingRow(Glyph.Refresh, "Проверка компьютера", CheckIdleText,
                Pair(checkBar, checkMoreBtn, checkStartBtn));
            pages["home"] = new Control[] { new SectionLabel("Состояние"), checkRow }.Concat(BuildOverview()).Concat(new Control[] { new SectionLabel("Разделы"), hub }).ToArray();

            // Датчики (как GPU-Z и HWiNFO), плитки и процессы
            sensorTable = new SensorTable();
            procTable = new ProcessTable();
            pageTitles["monitor"] = "Датчики";
            var monExtra = BuildMonitorExtras();
            // В шапке таблицы датчиков: «В отдельном окне» (как GPU-Z) и «Сбросить» — минимум и максимум считаются с момента открытия раздела
            var sensorsBtn = Btn("В отдельном окне", false, OpenSensorsWindow);
            var resetMonBtn = Btn("Сбросить", false, delegate { SysMonitor.ResetPeaks(); sensorTable.ResetMinMax(); RefreshMonitor(); });
            var headBtns = new Panel { BackColor = Theme.Card, Size = new Size(sensorsBtn.Width + Ui.Px(8) + resetMonBtn.Width, Ui.Px(34)) };
            sensorsBtn.Location = new Point(0, 0);
            resetMonBtn.Location = new Point(sensorsBtn.Width + Ui.Px(8), 0);
            headBtns.Controls.Add(sensorsBtn);
            headBtns.Controls.Add(resetMonBtn);
            sensorTable.Action = headBtns;
            sensorTable.Controls.Add(headBtns);
            pages["monitor"] = new Control[] { monExtra[0], sensorTable, monExtra[1], procTable };

            // Профили игр — список игр прямо в окне
            tgAuto = Toggle();
            tgAuto.Checked = Profiles.AutoEnabled;
            tgAuto.CheckedChanged += delegate
            {
                Profiles.AutoEnabled = tgAuto.Checked;
                Profiles.SaveSettings();
                if (Profiles.AutoEnabled)
                {
                    if (foundGames != null) Profiles.StartWatcher(foundGames);
                    else FindGamesInBackground(true);
                }
                RefreshSessionRow();
            };
            pcRow = new SettingRow(Glyph.Chip, "Твой ПК", "Определяю класс компьютера…",
                Btn("Найти игры заново", false, delegate { FindGamesInBackground(Profiles.AutoEnabled); }));
            autoRow = new SettingRow(Glyph.Game, "Автоматически при запуске игры",
                "Пока программа работает (свёрнута или у часов): игре — повышенный приоритет, питание — на максимум, для VR — приоритет VR. После игры всё вернётся и появится отчёт.",
                tgAuto);
            sessionRow = new SettingRow(Glyph.Info, "Сейчас", "", null);
            sessionRow.Visible = false;
            histRow = new SettingRow(Glyph.Chart, "Отчёты после игры",
                "Сколько играл, температуры, загрузка и что мешало — после каждой игры с профилем. Хранятся последние 30.",
                Pair(Btn("Последний отчёт", false, OpenLastGameReport), Btn("Все игры", false, ShowGameHistory)));
            gamesRow = new SettingRow(Glyph.List, "Игры", "Ищу игры в Steam, Epic Games и по ярлыкам…", null);
            pageTitles["profiles"] = "Профили игр";
            pages["profiles"] = ProfilesPage();

            tgPower = Toggle(); tgGameMode = Toggle(); tgDvr = Toggle(); tgHags = Toggle();
            pageTitles["boost"] = "Ускорение ПК";
            pages["boost"] = new Control[] {
                new SectionLabel("Питание и игры"),
                new SettingRow(Glyph.Power, "Питание на максимум", "Создаёт схему «Игровой оптимизатор» с максимумом производительности и выключает экономию для USB, Wi-Fi и PCIe. Помогает, если Windows снижает частоты из-за экономии энергии. От перегрева и работы от батареи не спасает.", tgPower),
                new SettingRow(Glyph.Game, "Игровой режим Windows", "Во время игры Windows меньше отвлекает: не ставит обновления и не показывает напоминания о перезагрузке. Прирост FPS обычно небольшой.", tgGameMode),
                new SettingRow(Glyph.Video, "Выключить запись Xbox Game Bar", "Отключает фоновую запись Xbox Game Bar. Win+Alt+R перестанет записывать. Если записываешь игры этим способом — не выключай. FPS почти не меняет.", tgDvr),
                new SettingRow(Glyph.Speed, "Аппаратное планирование видеокарты", "Видеокарта сама управляет очередью кадров. Некоторым играм с Frame Generation это нужно, у других эффект разный: задержка то ниже, то выше. Вступит после перезагрузки; если видеокарта или драйвер не поддерживают, эффекта не будет.", tgHags),
                new SettingRow(null, "Применить включённое", "Всё можно вернуть в «Настройках» → «Вернуть как было»", Btn("Ускорить", true, StartOptimize)),
                new SectionLabel("Обслуживание"),
                new SettingRow(Glyph.Refresh, "Очистить кэш шейдеров",
                    "Старый кэш шейдеров видеокарты (NVIDIA, AMD, Intel, DirectX, Steam) бывает причиной фризов после обновления драйвера или игры. Плюс временные файлы. Игры создадут кэш заново.",
                    Btn("Выбрать, что очистить…", false, StartCleanup))
            };

            // «Подготовка к игре» — теперь вверху «Профилей игр» (см. ProfilesPage)
            prepLabel = new SectionLabel("Подготовка к игре");
            prepRow = new SettingRow(Glyph.Apps, "Закрыть лишнее перед игрой",
                "Выбираешь программы, которые закрыть, — освободятся память и процессор. VR-программы, если запущены, получат высокий приоритет.",
                Btn("Выбрать программы…", false, StartGamePrep));
            readyRow = new SettingRow(Glyph.Refresh, "Готов к игре?",
                "Быстрая проверка за пару секунд: батарея, свободная память и место на диске, загрузки и обновления, температура видеокарты. Ничего не меняет.",
                Btn("Проверить", true, delegate { Busy(delegate { ClearOut(); GameReady.Run(foundGames); }); RefreshInputRow(); }));
            inputRow = new SettingRow(Glyph.Game, InputTweaks.Title, "…", Btn("Настроить", false, StartInputTweaks));

            // бета: VR одной кнопкой и живая проверка Wi-Fi — видны, только если включены «Бета-функции»
            vrModeBetaRow = new SettingRow(Glyph.Speed, "Режим VR одной кнопкой (бета)",
                "Нажми, когда VR уже запущен: VR-программам — высокий приоритет, и сразу проверка VR и Wi-Fi. Ничего не меняется навсегда.",
                Btn("Запустить", true, StartVrMode)) { Visible = BetaFeatures.On };
            vrWifiBetaRow = new SettingRow(Glyph.Chart, "Живая проверка Wi-Fi для VR (бета)",
                "30 секунд измеряю связь ПК с роутером: пропадают ли пакеты и скачет ли задержка. Связь шлема по Wi-Fi этим не измерить.",
                Btn("Проверить", false, delegate { Busy(delegate { ClearOut(); WifiLive.Run(); }); })) { Visible = BetaFeatures.On };
            pageTitles["vr"] = "VR";
            pages["vr"] = BuildVrRows().Concat(new Control[] {
                new SectionLabel("Запуск VR"),
                new SettingRow(Glyph.View, "Проверка VR",
                    "VR-программы, сеть для беспроводного VR и советы для Quest Link, Virtual Desktop и SteamVR. Ничего не меняет.",
                    Btn("Проверить", true, delegate { OnVrCheckReport(); })),
                new SettingRow(Glyph.Display, "VR-программы на мощную видеокарту",
                    "Важно для ноутбуков с двумя видеокартами: SteamVR, Quest Link и Virtual Desktop будут работать на дискретной.",
                    Btn("Включить", true, StartVrGpu)),
                new SettingRow(Glyph.Speed, "Высокий приоритет для VR",
                    "Поднимает приоритет SteamVR, Quest Link и Virtual Desktop. Нажимай, когда VR уже запущен.",
                    Btn("Поднять", true, delegate { Busy(delegate { ClearOut(); Actions.GamePrep(new List<AppUsage>()); }); })),
                new SectionLabel("Бета"),
                vrModeBetaRow,
                vrWifiBetaRow
            }).ToArray();

            // Разгон и охлаждение: режимы как в G-Helper, разгон автоматически или ползунками
            modeSeg = new Segmented(Tuning.ModeNames);
            modeSeg.ItemClicked += delegate { OnModeClicked(modeSeg.Clicked); };
            buttons.Add(modeSeg);
            modeRow = new SettingRow(Glyph.Speed, "Режим работы", "…", modeSeg);
            ocRow = new SettingRow(Glyph.Power, "Разгон видеокарты", "…",
                Pair(Btn("Разогнать автоматически", true, StartAutoOc), Btn("Вручную…", false, delegate { StartManualTune(); })));
            cpuRow = new SettingRow(Glyph.Chip, "Процессор", "…", null);
            pageTitles["oc"] = "Разгон и охлаждение";
            pages["oc"] = new Control[] {
                modeRow,
                ocRow,
                new SettingRow(Glyph.Info, "Сколько можно разогнать",
                    "Пределы драйвера, запас по мощности и температуре. Ничего не меняет.",
                    Pair(Btn("Показать", false, delegate { Busy(delegate { ClearOut(); Overclock.ShowStatus(); }); }),
                         Btn("Безопасно ли?", false, delegate { MessageBox.Show(this, Lang.T(Overclock.HowItWorks), Lang.T("Разгон видеокарты"), MessageBoxButtons.OK, MessageBoxIcon.Information); }))),
                cpuRow,
                new SettingRow(Glyph.History, "Сбросить к заводским",
                    "Разгон 0, мощность и вентиляторы — заводские, турбобуст — как был. Разгон сбрасывает и перезагрузка.",
                    Btn("Сбросить", false, StartTuneReset))
            };

            BuildLaptopPage();

            pageTitles["memory"] = "Память";
            pages["memory"] = new Control[] {
                new SettingRow(Glyph.Memory, "Автозагрузка и фоновые службы",
                    "Убирает из автозапуска то, что зря занимает оперативную память: телеметрию Intel, лаунчеры, Copilot. Программы не удаляются.",
                    Btn("Выбрать, что выключить…", true, StartFreeMemory)),
                new SettingRow(Glyph.Chip, "Частота оперативной памяти",
                    "Текущая и заявленная частота планок, включён ли XMP/EXPO. Менять частоту можно только в BIOS — программа подскажет где.",
                    Btn("Проверить", false, delegate { Busy(delegate { ClearOut(); Ram.ShowInfo(); }); })),
                new SettingRow(Glyph.Restart, "Перезагрузить в BIOS",
                    "Компьютер перезагрузится сразу в настройки BIOS — там включается профиль XMP/EXPO для памяти.",
                    Btn("Перезагрузить в BIOS", false, StartRebootToBios))
            };

            // бета: «Проверка DLSS в игре» — видна, только если включены «Бета-функции»
            dlssBetaRow = new SettingRow(Glyph.View, "Проверка DLSS-модов в игре (бета)",
                "Проверяет, есть ли в игре DLSS 5 официально или только фанатские моды, и показывает версии файлов DLSS. Список игр берётся с GitHub, файлы игр не меняются. «Установить нашу сборку» скачивает OptiScaler с GitHub и проверяет его подпись. Установка мода ничего не запускает, старые файлы сохраняются как .bak. Мод может снизить FPS и вызвать артефакты или вылеты — зависит от игры, разрешения и версии модели. Гарантий нет: перед установкой сохрани копию файлов игры.",
                Pair(Btn("Выбрать игру…", false, StartDlssCheck), Btn("Установить нашу сборку…", false, InstallOurDlssBuild), Btn("Установить из папки…", false, InstallDlssModFromFolder))) { Visible = BetaFeatures.On };
            pageTitles["nvidia"] = "NVIDIA";
            pages["nvidia"] = new Control[] {
                new SettingRow(Glyph.Display, "Настройки видеокарты",
                    "Электропитание, задержка, качество текстур, V-Sync и DLSS 4.5 — каждая настройка отдельно, с подсказками и готовыми профилями.",
                    Btn("Открыть настройки…", true, StartNvidia)),
                new SettingRow(Glyph.Speed, "Возможности видеокарты",
                    "DLSS 5, DLSS 4.5, генерация кадров, Reflex, RTX HDR, G-SYNC — что есть у твоей видеокарты и где включается. Для DLSS 5 покажу, в каких твоих играх он есть. Ничего не меняет.",
                    Btn("Показать", false, delegate { Busy(delegate { ClearOut(); NvTech.ShowTech(foundGames); }); })),
                dlssBetaRow
            };

            // AMD: показывается вместо NVIDIA, если главная видеокарта — Radeon
            if (GpuVendor.IsAmd)
            {
                pageTitles["amd"] = "AMD";
                pages["amd"] = new Control[] {
                    new SettingRow(Glyph.Display, AmdGpu.ShortName, AmdGpu.Summary(),
                        Btn("Открыть AMD Software", true, delegate { string e = AmdGpu.OpenSoftware(); if (e != null) ShowMsg(e); })),
                    new SettingRow(Glyph.Game, "Что включить в AMD Software",
                        "Anti-Lag, Chill, Boost, Image Sharpening, FreeSync и генерация кадров — что включить для обычных, соревновательных игр и VR. Ничего не меняет.",
                        Btn("Показать", false, delegate { Busy(delegate { ClearOut(); AmdGpu.ShowSettings(); }); })),
                    new SettingRow(Glyph.Speed, "Технологии AMD",
                        "FSR 4.1, FSR 3, Fluid Motion Frames, Super Resolution, HYPR-RX, Anti-Lag 2, Smart Access Memory — что есть у твоей видеокарты и где включается.",
                        Btn("Показать", false, delegate { Busy(delegate { ClearOut(); AmdGpu.ShowTech(); }); })),
                    new SettingRow(Glyph.Power, "Разгон и андервольтинг",
                        "У AMD это делает сам драйвер: AMD Software → «Производительность» → «Настройка» → «Автоматический разгон GPU» или «Андервольтинг GPU». Это безопасно и сбрасывается кнопкой «Сбросить».", null)
                };
            }

            // Настройки: язык интерфейса
            var langBox = new NoWheelCombo { DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Control, ForeColor = Theme.Text, Font = Theme.Body, Width = Ui.Px(200) };
            Native.DarkControl(langBox, "DarkMode_CFD");
            langBox.Items.AddRange(Lang.Names);
            langBox.SelectedIndex = Math.Max(0, Array.IndexOf(Lang.Codes, Lang.Code));
            langBox.SelectedIndexChanged += delegate { ChangeLanguage(Lang.Codes[Math.Max(0, langBox.SelectedIndex)]); };
            // Настройки: обновления, откат всех изменений, язык, сообщить о проблеме
            updBtn = Btn("Проверить обновления", false, OnUpdateButton);
            updPair = Pair(Btn("Что нового", false, ShowNews), updBtn);
            updRow = new SettingRow(Glyph.Download, "Обновления", UpdBase, updPair);
            pageTitles["settings"] = "Настройки";
            // Настройки разбиты на разделы: обновления, запуск и работа, оформление, возврат, бета, язык и помощь
            var settingsRows = new List<Control> { new SectionLabel("Обновления"), updRow };
            // Программа лежит там, куда может писать любая программа, — кнопка переезда в Program Files (пока не перенесена)
            if (Install.UsersCanWrite(Updater.Dir))
                settingsRows.Add(new SettingRow(Glyph.Shield, "Перенести в Program Files",
                    "Сейчас программа лежит в папке, куда может писать любая программа, — её файл можно незаметно подменить, а запускается она с правами администратора. В Program Files так нельзя. Ярлыки и настройки сохранятся.",
                    Btn("Перенести", true, delegate { if (TuneAllowed()) OfferMove(); })));
            // Значок у часов, запуск вместе с Windows, отчёт после игры
            settingsRows.Add(new SectionLabel("Запуск и работа"));
            tgTray = Toggle(); tgTray.Checked = AppSettings.Tray;
            tgAutostart = Toggle(); tgAutostart.Checked = false;
            tgReport = Toggle(); tgReport.Checked = AppSettings.GameReport;
            tgTray.CheckedChanged += delegate { if (!settingsFilling) OnTrayToggle(); };
            tgAutostart.CheckedChanged += delegate { if (!settingsFilling) OnAutostartToggle(); };
            tgReport.CheckedChanged += delegate { if (!settingsFilling) AppSettings.GameReport = tgReport.Checked; };
            autostartRow = new SettingRow(Glyph.Power, "Запускать вместе с Windows",
                "Программа сама запустится у часов после входа в Windows — без окна и без вопроса о правах. Профили игр и отчёты начнут работать сразу.", tgAutostart);
            settingsRows.Add(new SettingRow(Glyph.Apps, "Значок у часов",
                "Крестик прячет окно, а программа продолжает работать у часов: профили игр и отчёт после игры — даже когда окно закрыто. Закрыть совсем — правой кнопкой по значку → «Выход».", tgTray));
            settingsRows.Add(autostartRow);
            settingsRows.Add(new SettingRow(Glyph.Chart, "Отчёт после игры",
                "После игры с профилем показывать окно: сколько играл, температуры, загрузка и что мешало (перегрев, нехватка памяти, упор в процессор).", tgReport));
            // PawnIO читает температуру только у процессоров Intel: на AMD эта строка и её кнопка ни к чему
            if (Checks.IsIntelCpu(CpuInfo.Name))
                settingsRows.Add(new SettingRow(Glyph.Chart, "Температура процессора Intel",
                    "Читается через драйвер PawnIO при запуске с правами администратора. Почему её нет сейчас — написано в «Датчиках».",
                    Btn("Как включить", false, ShowCpuTempHelp)));
            settingsRows.Add(new SettingRow(Glyph.Shield, "Проверка программы",
                "Всё ли на месте: ярлыки, запись в «Установленных приложениях», автозапуск, файлы настроек, нужные службы Windows. Что сломано — исправит.",
                Btn("Проверить", false, delegate { Busy(delegate { ClearOut(); SelfCheck.Show(); }); RefreshAutostartRow(); })));
            pages["settings"] = settingsRows.Concat(new Control[] {
                new SectionLabel("Возврат"),
                new SettingRow(Glyph.History, "Вернуть как было",
                    "Всё, что меняла программа, можно вернуть целиком или по отдельным пунктам.",
                    Pair(Btn("Журнал изменений", false, ShowChangeJournal), Btn("Выбрать, что вернуть…", true, StartRestore))),
                new SectionLabel("Оформление")
            }).Concat(BuildStyleRows()).Concat(new Control[] {
                Model3DRow()
            }).Concat(ModelRows()).Concat(new Control[] {
                new SectionLabel("Бета"),
                BetaRow(),
                new SectionLabel("Язык и помощь"),
                new SettingRow("", "Язык", "Язык интерфейса программы. После выбора программа перезапустится.", langBox),
                new SettingRow(Glyph.Bug, "Сообщить о проблеме",
                    "Что-то не работает или выдаёт ошибку? Отправь отчёт разработчику — перед отправкой покажу, что в нём. Личных данных там нет.",
                    Btn("Сообщить…", false, OpenReport)),
                new SettingRow(Glyph.Info, "Перевод", "Основной интерфейс переведён. Подробные отчёты в «Результате» и подсказки к настройкам NVIDIA пока частично на русском — переведу в следующих версиях.", null),
                // Лицензия GPL-3.0 (файл LICENSE в репозитории) и ссылка на исходный код
                new SettingRow(Glyph.List, "О программе",
                    "Бесплатная программа с открытым исходным кодом, лицензия GPL-3.0. Её можно свободно использовать, изучать и менять. Изменённую версию можно выкладывать только тоже с открытым кодом и под той же лицензией. © 2026 hiand22.",
                    Pair(Btn("Конфиденциальность", false, delegate { Privacy.Show(this); }),
                         Btn("Открыть на GitHub", false, delegate { Util.OpenUrl("https://github.com/" + Updater.Repo); })))
            }).ToArray();
            SetUpdateRow(null);
        }

        // ---------- бета-функции
        SettingRow dlssBetaRow, vrModeBetaRow, vrWifiBetaRow;

        // «Режим VR одной кнопкой»: высокий приоритет VR-программам и проверка VR (Wi-Fi, советы)
        void StartVrMode()
        {
            Busy(delegate { ClearOut(); Actions.GamePrep(new List<AppUsage>()); Checks.RunVr(); });
        }

        // Свои модели шлемов: папка models и переключатель по каждой модели. Переключение перезапускает программу
        Control[] ModelRows()
        {
            var list = new List<Control>();
            list.Add(new SectionLabel("Свои модели"));
            list.Add(new SettingRow(Glyph.Apps, "Папка моделей",
                "Сюда кладутся файлы quest2.fbx, quest3.fbx и так далее, а также tower.fbx (системный блок) и gpu.fbx (видеокарта). Картинки — рядом. Программа подхватит их при следующем запуске.",
                Btn("Открыть папку", false, OpenModelsFolder)));
            foreach (var key in ModelFiles.Keys)
            {
                var k = key;
                var tg = Toggle();
                tg.Checked = ModelFiles.Enabled(k);
                tg.CheckedChanged += delegate
                {
                    if (noSideEffects) return;
                    ModelFiles.SetEnabled(k, tg.Checked);
                    RestartApp("модели");
                };
                string state = ModelFiles.Found(k)
                    ? Lang.F("Файл найден: {0}.fbx", k)
                    : Lang.F("Файла нет — показывается встроенная модель: {0}.fbx", k);
                list.Add(new SettingRow(Glyph.View, ModelFiles.Names[k], state, tg));
            }
            return list.ToArray();
        }

        void OpenModelsFolder()
        {
            try
            {
                Directory.CreateDirectory(ModelFiles.Dir);
                Process.Start("explorer.exe", "\"" + ModelFiles.Dir + "\"");
            }
            catch (Exception ex)
            {
                ShowMsg(Lang.F("Не получилось открыть папку: {0}", ex.Message));
            }
        }

        // «3D-модели»: объёмные модели или плоские картинки. Переключение перезапускает программу (как смена языка)
        SettingRow Model3DRow()
        {
            var tg = Toggle();
            tg.Checked = ThreeD.On;
            tg.CheckedChanged += delegate
            {
                if (noSideEffects) return;
                ThreeD.On = tg.Checked;
                RestartApp("3D-модели");
            };
            return new SettingRow(Glyph.View, "3D-модели",
                "Объёмные модели шлема, системного блока и видеокарты: тащи мышкой, чтобы повернуть. Выключи — останутся плоские картинки, и программа станет легче. После переключения программа перезапустится.", tg);
        }

        SettingRow BetaRow()
        {
            var tg = Toggle();
            tg.Checked = BetaFeatures.On;
            tg.CheckedChanged += delegate
            {
                if (noSideEffects) return;
                BetaFeatures.On = tg.Checked;
                if (dlssBetaRow != null) dlssBetaRow.Visible = tg.Checked;
                if (vrModeBetaRow != null) vrModeBetaRow.Visible = tg.Checked;
                if (vrWifiBetaRow != null) vrWifiBetaRow.Visible = tg.Checked;
                content.PerformLayout();
            };
            return new SettingRow(Glyph.Chip, "Бета-функции",
                "Новые функции, которые ещё проверяются. Сейчас в бете: «Проверка DLSS-модов в игре» (NVIDIA), «Режим VR одной кнопкой» и «Живая проверка Wi-Fi» (VR). Могут работать не идеально — пиши, если что-то не так.", tg);
        }

        void StartDlssCheck()
        {
            if (foundGames == null || foundGames.Count == 0) { ShowMsg("Игры ещё не найдены — открой «Профили игр» и нажми «Найти игры заново»."); return; }
            var games = foundGames.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var sel = GamePicker.ShowMany(this, "Проверка DLSS-модов в игре", "Отметь игры, которые проверить. Ничего не меняется.", games, "Проверить", "Игры не найдены", 520);
            if (sel == null || sel.Count == 0) return;
            bool latest = false, anyDlss = false;
            Busy(delegate
            {
                ClearOut();
                try { var nv = NvDrsSession.Available ? Nv.GetState() : null; latest = nv != null && Nv.CurrentIndex(Nv.Find("dlss"), nv) == 1; } catch { }
                var list = Dlss5List.Get();
                foreach (var i in sel) anyDlss |= DlssCheck.Run(games[i], list, latest);
            });
            if (anyDlss && !latest && NvDrsSession.Available &&
                AskYesNo("Включить в драйвере NVIDIA новейшую модель DLSS для всех игр с DLSS?\n\nЭто официальная настройка NVIDIA (как в NVIDIA App): игры будут использовать DLSS 4.5 или новее вместо своей старой версии. Вернуть — «Настройки» → «Вернуть как было»."))
            {
                var c = Nv.Find("dlss");
                Busy(delegate { Nv.Apply(new List<KeyValuePair<NvControl, NvChoice>> { new KeyValuePair<NvControl, NvChoice>(c, c.Choices[1]) }); });
            }
        }

        // Установка мода из папки: человек выбирает игру и папку с файлами мода, программа показывает список и копирует после подтверждения
        void InstallDlssModFromFolder()
        {
            if (foundGames == null || foundGames.Count == 0) { ShowMsg("Игры ещё не найдены — открой «Профили игр» и нажми «Найти игры заново»."); return; }
            var games = foundGames.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
            int gameIndex = GamePicker.Show(this, "Установить DLSS-мод в игру", "Выбери одну игру. Программа ничего не скачивает и не запускает — только копирует файлы, которые ты выберешь.",
                games, "Дальше", "Игры не найдены", 520);
            if (gameIndex < 0) return;
            var game = games[gameIndex];
            string target = DlssModInstall.FindGameFolder(game.Dir);
            if (target == null) { ShowMsg("Не нашёл главный файл игры (он кончается на Shipping.exe или лежит в Win64). Программа не знает, куда копировать мод."); return; }
            var exeNames = Directory.GetFiles(target, "*.exe").Select(f => Path.GetFileNameWithoutExtension(f)).ToArray();
            if (Util.Running(exeNames)) { ShowMsg("Игра запущена — закрой её и попробуй снова."); return; }
            // Программа сама берёт архив под видеокарту (RTX 20, 30, 40 или 50); человек выбирает только вариант мода
            int gen = NvTech.Generation(NvTech.Name);
            if (gen <= 1) { ShowMsg(Lang.F("Для DLSS-модов нужна видеокарта NVIDIA RTX 20, 30, 40 или 50 серии. У тебя: {0}.", NvTech.Name)); return; }
            int v = ButtonsDialog.Show(this, Lang.F("Какой мод ставить?"),
                Lang.F("Выбери вариант. Программа сама возьмёт архив под твою видеокарту (RTX {0}0 серии).\n\nOptiScaler — сборка OptiScaler с проходом DLSS Neural Rendering.\nRenoDx — готовая сборка RenoDx (файлы NVIDIA Streamline и DLSS).\n\nЭто неофициальные моды: NVIDIA и разработчики игр их не поддерживают.", gen),
                new[] { "OptiScaler", "RenoDx" }, 0);
            if (v < 0) return;
            string variant = v == 0 ? "OptiScaler" : "RenoDx";
            string source = PickModFolder();
            if (source == null) return;
            var items = DlssArchive.Scan(source);
            var pick = DlssArchive.Pick(items, variant, gen);
            if (pick == null)
            {
                ShowMsg(items.Count == 0
                    ? Lang.F("В папке нет архивов мода (zip). Скачай OptiScaler или RenoDx для своей видеокарты и положи архивы в эту папку. Программа ничего не скачивает — только берёт файлы из папки, которую ты выбрал.")
                    : Lang.F("В папке нет архива {0} для RTX {1}0 серии. Есть: {2}.", variant, gen, string.Join(", ", items.Select(i => i.Name))));
                return;
            }
            // Архив распаковываем во временную папку, копируем оттуда и потом удаляем
            string tempDir = Path.Combine(Path.GetTempPath(), "go-dlssmod-" + Guid.NewGuid().ToString("N"));
            string err = null;
            Busy(delegate { try { DlssArchive.Extract(pick.Path, tempDir); } catch (Exception ex) { err = ex.Message; } });
            try
            {
                if (err != null) { ShowMsg(Lang.F("Не получилось распаковать архив: {0}.", err)); return; }
                string root = DlssArchive.ModRoot(tempDir);
                var plan = DlssModInstall.Plan(root);
                if (plan.Count == 0 || !DlssModInstall.HasDll(plan)) { ShowMsg(Lang.F("В архиве нет DLL-файлов мода — копировать нечего.")); return; }
                int replaces = plan.Count(rel => File.Exists(Path.Combine(target, rel)));
                string shown = string.Join("\n", plan.Take(12)) + (plan.Count > 12 ? "\n…" : "");
                if (!AskYesNo(Lang.F("Установить архив «{0}» в папку игры «{1}»:\n{2}\n\n{3}\n\nЗаменит существующие файлы: {4} (их сохраню рядом с расширением .bak).\n\nПрограмма ничего не запускает и не скачивает. Продолжить?",
                                     pick.Name, game.Name, target, shown, replaces))) return;
                Busy(delegate
                {
                    ClearOut();
                    Log.Head(Lang.F("Установка DLSS-мода в «{0}»", game.Name));
                    Log.Ok(Lang.F("Выбран архив: {0} ({1}, RTX {2}0)", pick.Name, variant, gen));
                    foreach (var line in DlssModInstall.Copy(root, target, plan))
                        if (line.Error) Log.Bad(line.Text); else Log.Ok(line.Text);
                    Log.Info(Lang.T(variant == "RenoDx" ? "RenoDx — автор clshortfuse (Carlos Lopez Jr.), github.com/clshortfuse/renodx." : "Основа мода: OptiScaler (github.com/optiscaler/OptiScaler) и Dagherbou/OptiScaler_DLSSNR."));
                    Log.Tip(Lang.F("Проверить, что стоит, можно кнопкой «Выбрать игру…» — там же видно, какие файлы DLSS лежат в игре."));
                });
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        // Скачать нашу сборку с GitHub, сверить SHA256 и поставить только файлы мода (OptiScaler.ini не трогаем)
        void InstallOurDlssBuild()
        {
            if (!OurDlssBuild.Configured) { ShowMsg(Lang.F("Наша сборка пока не опубликована на GitHub. Её можно поставить из папки — кнопка «Установить из папки…».")); return; }
            if (foundGames == null || foundGames.Count == 0) { ShowMsg("Игры ещё не найдены — открой «Профили игр» и нажми «Найти игры заново»."); return; }
            var games = foundGames.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
            int gameIndex = GamePicker.Show(this, "Установить нашу сборку DLSS", "Выбери одну игру. Программа скачает архив с GitHub, проверит его и скопирует только файлы мода.",
                games, "Дальше", "Игры не найдены", 520);
            if (gameIndex < 0) return;
            var game = games[gameIndex];
            string target = DlssModInstall.FindGameFolder(game.Dir);
            if (target == null) { ShowMsg("Не нашёл главный файл игры (он кончается на Shipping.exe или лежит в Win64). Программа не знает, куда копировать мод."); return; }
            var exeNames = Directory.GetFiles(target, "*.exe").Select(f => Path.GetFileNameWithoutExtension(f)).ToArray();
            if (Util.Running(exeNames)) { ShowMsg("Игра запущена — закрой её и попробуй снова."); return; }
            int gen = NvTech.Generation(NvTech.Name);
            if (gen <= 1) { ShowMsg(Lang.F("Для DLSS-модов нужна видеокарта NVIDIA RTX 20, 30, 40 или 50 серии. У тебя: {0}.", NvTech.Name)); return; }
            if (!AskYesNo(Lang.F("Скачать нашу сборку OptiScaler с GitHub и поставить её в «{0}»?\n\nПрограмма проверит контрольную сумму, распакует архив во временную папку и скопирует только файлы мода. Старые файлы сохраню рядом с расширением .bak. Файл OptiScaler.ini не трогаю — это твои настройки.\n\nЗапускать ничего не будет. Продолжить?", game.Name))) return;

            OurDlssBuild.Release rel = null;
            string err = null;
            Busy(delegate { rel = OurDlssBuild.Fetch(out err); });
            if (rel == null) { ShowMsg(Lang.F("Не получилось получить сборку с GitHub: {0}.", err)); return; }

            string tempDir = Path.Combine(Path.GetTempPath(), "go-ourdlss-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                string zip = Path.Combine(tempDir, OurDlssBuild.AssetName);
                string saved = null;
                err = null;
                Busy(delegate { saved = OurDlssBuild.Download(rel, zip, out err); });
                if (saved == null) { ShowMsg(Lang.F("Не получилось скачать сборку: {0}.", err)); return; }
                string modDir = Path.Combine(tempDir, "mod");
                err = null;
                Busy(delegate { try { DlssArchive.Extract(zip, modDir); } catch (Exception ex) { err = ex.Message; } });
                if (err != null) { ShowMsg(Lang.F("Не получилось распаковать архив: {0}.", err)); return; }
                string root = DlssArchive.ModRoot(modDir);
                var plan = DlssModInstall.Plan(root);
                // настройки игрока (OptiScaler.ini) из сборки не ставим: они у человека свои
                plan.RemoveAll(p => string.Equals(Path.GetFileName(p), "OptiScaler.ini", StringComparison.OrdinalIgnoreCase));
                if (plan.Count == 0 || !DlssModInstall.HasDll(plan)) { ShowMsg(Lang.F("В архиве нет DLL-файлов мода — копировать нечего.")); return; }
                int replaces = plan.Count(rel2 => File.Exists(Path.Combine(target, rel2)));
                string shown = string.Join("\n", plan.Take(12)) + (plan.Count > 12 ? "\n…" : "");
                if (!AskYesNo(Lang.F("Установить сборку {0} в папку игры «{1}»:\n{2}\n\n{3}\n\nЗаменит существующие файлы: {4} (их сохраню рядом с расширением .bak).\n\nПрограмма ничего не запускает. Продолжить?",
                                     rel.Tag, game.Name, target, shown, replaces))) return;
                Busy(delegate
                {
                    ClearOut();
                    Log.Head(Lang.F("Установка DLSS-мода в «{0}»", game.Name));
                    Log.Ok(Lang.F("Скачана сборка {0} с GitHub, SHA256 совпала", rel.Tag));
                    foreach (var line in DlssModInstall.Copy(root, target, plan))
                        if (line.Error) Log.Bad(line.Text); else Log.Ok(line.Text);
                    Log.Info(Lang.T("Основа мода: OptiScaler (github.com/optiscaler/OptiScaler) и Dagherbou/OptiScaler_DLSSNR."));
                    Log.Tip(Lang.F("Проверить, что стоит, можно кнопкой «Выбрать игру…» — там же видно, какие файлы DLSS лежат в игре."));
                });
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        // Папка, которую выбрал человек с файлами мода
        string PickModFolder()
        {
            using (var fb = new FolderBrowserDialog { Description = Lang.T("Выбери папку, где лежат скачанные архивы мода (zip)") })
                return fb.ShowDialog(this) == DialogResult.OK ? fb.SelectedPath : null;
        }

        // ---------- «Главное»
        static readonly Color Good = ColorTranslator.FromHtml("#6CCB5F");
        string memNote;

        void AddTile(string key, string icon, string title, string status)
        {
            var t = new HubTile(icon, title, status);
            t.Click += delegate { ShowPage(key); };
            hub.Add(t);
            tiles[key] = t;
            buttons.Add(t);
        }

        void Tile(string key, string text, Color color)
        {
            HubTile t;
            if (tiles.TryGetValue(key, out t)) t.SetStatus(text, color);
        }

        static string ShortGpu(string name)
        {
            return System.Text.RegularExpressions.Regex.Replace(name ?? "", @"^(NVIDIA|AMD|Intel\(R\))\s+(GeForce\s+|Radeon\s+)?", "").Trim();
        }

        // То, что меняется каждую секунду: температуры, память, запущенная игра
        // Идёт игра, а окно программы не в фокусе (игра на весь экран, окно за ней или спрятано): живые цифры не перерисовываем
        bool PausedForGame { get { return Profiles.ActiveGameName != null && !ContainsFocus; } }

        void RefreshHubLive()
        {
            RefreshOverviewLive();
            var s = SysMonitor.Latest;
            var g = s.Gpu;
            if (s.RamTotalGB > 0)
            {
                var parts = new List<string>();
                if (g.Ok) parts.Add("Видеокарта " + N0(g.Temp, " °C") + ", " + N0(g.Util, " %"));
                parts.Add("Процессор " + N0(s.CpuUsage, " %") + (double.IsNaN(s.CpuWatts) ? "" : ", " + N0(s.CpuWatts, " Вт")));
                parts.Add("ОЗУ " + N0(s.RamPct, " %"));
                Tile("monitor", string.Join(" · ", parts), Theme.TextSecondary);
                Tile("memory", "Свободно " + N1(s.RamTotalGB - s.RamUsedGB, "") + " из " + N1(s.RamTotalGB, " ГБ") + (memNote ?? ""), Theme.TextSecondary);
            }
            if (Laptop.IsLaptop)
                Tile("laptop", Laptop.BatteryText() + (Laptop.Mode != null ? " · режим «" + Laptop.ModeName(Laptop.Mode) + "»" : "") + (Laptop.Auto ? " · авто" : ""),
                    Laptop.HasBattery && !Laptop.OnAc && Laptop.BatteryPct >= 0 && Laptop.BatteryPct < 20 ? Ui.Hex("#FCE100") : Theme.TextSecondary);
            string game = Profiles.ActiveGameName;
            if (game != null) Tile("profiles", "Играешь: " + game + " — профиль «" + Profiles.KindNames[Profiles.ActiveKind ?? "quality"] + "»", Good);
            else if (foundGames != null)
                Tile("profiles", "Игр найдено: " + foundGames.Count + " · автоматически при запуске: " + (Profiles.AutoEnabled ? "вкл" : "выкл"),
                    Profiles.AutoEnabled ? Good : Theme.TextDim);
            else Tile("profiles", "Ищу игры в Steam, Epic и ярлыках…", Theme.TextDim);
        }

        // То, что меняется редко (читается в фоне, не чаще раза в 20 секунд): что включено, разгон, VR, версия
        void RefreshHubSlow(bool force)
        {
            if (hubSlowBusy || (!force && (DateTime.Now - hubSlowAt).TotalSeconds < 20)) return;
            hubSlowBusy = true;
            string newVer = pendingOnline != null ? pendingOnline.Version : pendingLocal;
            bool latest = updChecked != null;
            var t = new System.Threading.Thread(delegate ()
            {
                var res = new Dictionary<string, KeyValuePair<string, Color>>();
                string mem = null;
                Action<string, string, Color> put = delegate(string k, string text, Color c) { res[k] = new KeyValuePair<string, Color>(text, c); };
                try
                {
                    var groups = Backup.Load().Groups();
                    var on = new List<string>();
                    if (groups.Contains("power")) on.Add("питание на максимум");
                    if (groups.Contains("gamemode")) on.Add("игровой режим");
                    if (groups.Contains("dvr")) on.Add("запись Xbox выключена");
                    if (groups.Contains("hags")) on.Add("аппаратное планирование");
                    if (on.Count > 0) put("boost", "Включено: " + string.Join(", ", on), Good);
                    else put("boost", "Ещё не включено: питание на максимум, игровой режим, запись Xbox", Theme.TextDim);
                    int memCount = groups.Count(x => x.StartsWith("run:") || x.StartsWith("store:") || x.StartsWith("svc:") || x == "copilot");
                    if (memCount > 0) mem = " · убрано из автозапуска: " + memCount;
                    int nvCount = groups.Count(x => x.StartsWith("nv:"));
                    string gpu = null;
                    try { gpu = Info.GetGpus().Where(x => !x.Integrated && !x.Basic).Select(x => x.Name).FirstOrDefault(); } catch { }
                    if (GpuVendor.IsAmd)
                    {
                        string av = AmdGpu.SoftwareVersion();
                        put("amd", ShortGpu(AmdGpu.Name) + " · " + (av != null ? "AMD Software " + av : AmdGpu.SoftwareInstalled ? "AMD Software" : "AMD Software не найден"),
                            av != null || AmdGpu.SoftwareInstalled ? Theme.TextSecondary : Ui.Hex("#FCE100"));
                    }
                    if (!NvDrsSession.Available) put("nvidia", "Видеокарта NVIDIA не найдена", Theme.TextDim);
                    else put("nvidia", (gpu != null ? ShortGpu(gpu) + " · " : "") + (nvCount > 0 ? "изменено настроек: " + nvCount : "всё по умолчанию драйвера"),
                        nvCount > 0 ? Good : Theme.TextDim);
                    put("settings", "Версия " + BuildInfo.Version + (newVer != null ? " · вышла " + newVer + "!" : latest ? " · последняя" : "") +
                        (groups.Count > 0 ? " · можно вернуть: " + groups.Count : " · возвращать нечего"), newVer != null ? Theme.Accent : Theme.TextDim);
                }
                catch (Exception ex) { ErrorLog.Write("главная", ex); }
                try
                {
                    var oc = Overclock.Read();
                    bool hasOc = oc.Ok && (Math.Abs(oc.CoreMHz) >= 1 || Math.Abs(oc.MemMHz) >= 1);
                    string mode = "Режим «" + Tuning.ModeName(Tuning.Mode) + "»";
                    put("oc", mode + (hasOc ?string.Format(" · разгон ядро {0:+0;-0;0}, память {1:+0;-0;0} МГц", oc.CoreMHz, oc.MemMHz) : " · без разгона"),
                        hasOc || Tuning.Mode != "balance" ? Good : Theme.TextDim);
                }
                catch { }
                try
                {
                    var vr = Info.GetVrSoftware();
                    put("vr", vr.Count > 0 ? "Найдено: " + string.Join(", ", vr.Select(x => x.Name)) : "VR-программы не найдены", vr.Count > 0 ? Theme.TextSecondary : Theme.TextDim);
                }
                catch { }
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        hubSlowBusy = false;
                        hubSlowAt = DateTime.Now;
                        memNote = mem;
                        foreach (var kv in res) Tile(kv.Key, kv.Value.Key, kv.Value.Value);
                        RefreshHubLive();
                    }));
                }
                catch { hubSlowBusy = false; }
            });
            t.IsBackground = true;
            t.Priority = System.Threading.ThreadPriority.BelowNormal;
            t.Start();
        }

        // ---------- «Профили игр»
        SettingRow autoRow, gamesRow, histRow;
        bool findingGames;

        void FindGamesInBackground(bool startWatcher)
        {
            if (findingGames) return;
            findingGames = true;
            gamesRow.Description = "Ищу игры в Steam, Epic Games и по ярлыкам…";
            gamesRow.Invalidate();
            var t = new System.Threading.Thread(delegate ()
            {
                List<GameInfo> games = null;
                PcTier tier = null;
                try { tier = Profiles.GetTier(); } catch (Exception ex) { ErrorLog.Write("класс ПК", ex); }
                try { games = Profiles.FindGames(); } catch (Exception ex) { ErrorLog.Write("поиск игр", ex); games = new List<GameInfo>(); }
                try { BeginInvoke(new Action(delegate { findingGames = false; GamesReady(games, tier, startWatcher); })); }
                catch { findingGames = false; }
            });
            t.IsBackground = true;
            t.Priority = System.Threading.ThreadPriority.BelowNormal;
            t.Start();
        }

        void GamesReady(List<GameInfo> games, PcTier tier, bool startWatcher)
        {
            foundGames = games;
            if (tier != null)
            {
                foundTier = tier;
                pcRow.Title = "Твой ПК: класс «" + tier.Name + "»";
                pcRow.Description = tier.Summary + ". Профиль каждой игры и советы по графике подобраны под это железо.";
                pcRow.Invalidate();
            }
            if (startWatcher || Profiles.AutoEnabled) Profiles.StartWatcher(games);
            if (currentPage == "profiles") ShowPage("profiles");
            if (currentPage == "home") RefreshHubLive();
        }

        SectionLabel prepLabel;
        SettingRow prepRow, readyRow, inputRow;

        void RefreshInputRow()
        {
            if (inputRow == null) return;
            string d;
            try { d = "Окно «Залипание клавиш» от 5 нажатий Shift выкидывает из игры, а ускорение мыши мешает целиться. " + InputTweaks.Status(); }
            catch { d = "Окно «Залипание клавиш» от 5 нажатий Shift выкидывает из игры, а ускорение мыши мешает целиться."; }
            if (inputRow.Description != d) { inputRow.Description = d; inputRow.Invalidate(); }
        }

        void StartInputTweaks()
        {
            bool hot = false, acc = false;
            try { hot = InputTweaks.HotkeysOn; acc = InputTweaks.AccelOn; } catch { }
            if (!hot && !acc) { ShowMsg("Уже настроено: окна залипания клавиш не всплывают, ускорения мыши нет."); return; }
            var items = new List<string>();
            if (hot) items.Add("•  окна «Залипание клавиш» (Shift ×5) и похожие перестанут всплывать посреди игры");
            if (acc) items.Add("•  ускорение мыши («повышенная точность указателя») — выключить: прицел двигается ровно");
            if (!AskYesNo("Будет изменено:\n\n" + string.Join("\n", items) + "\n\nВсё можно вернуть в «Настройках» → «Вернуть как было».\n\nПродолжить?")) return;
            Busy(delegate { ClearOut(); InputTweaks.Apply(); });
            RefreshInputRow();
            if (currentPage == "profiles") content.PerformLayout();
        }

        Control[] ProfilesPage()
        {
            RefreshInputRow();
            var list = new List<Control> { pcRow, new SectionLabel("Автоматика"), autoRow, sessionRow, histRow, prepLabel, prepRow, readyRow, inputRow, new SectionLabel("Твои игры"), gamesRow };
            if (foundGames == null) return list.ToArray();
            if (shownGames != foundGames)
            {
                foreach (var c in gameControls) c.Dispose();
                gameControls.Clear();
                foreach (var g in foundGames) gameControls.Add(GameRow(g));
                shownGames = foundGames;
            }
            gamesRow.Description = foundGames.Count == 0
                ? "Игры не найдены. Ищу в Steam, Epic Games и по ярлыкам — если игра стоит в другом месте, профиль для неё пока не включится."
                : "Нашёл " + foundGames.Count + " в Steam, Epic и ярлыках. Справа — профиль каждой игры: «Авто» — программа выбрала сама, можно поменять. «?» — советы по настройкам графики под твоё железо.";
            gamesRow.Invalidate();
            list.AddRange(gameControls);
            return list.ToArray();
        }

        static string GameDesc(GameInfo g)
        {
            string what;
            switch (g.Effective)
            {
                case "fps": what = "при запуске: высокий приоритет, питание на максимум"; break;
                case "vr": what = "при запуске: приоритет VR, питание на максимум"; break;
                case "off": what = "профиль выключен — программа эту игру не трогает"; break;
                case "balance": what = "при запуске: повышенный приоритет, схема питания — сбалансированная"; break;
                default: what = "при запуске: повышенный приоритет, питание на максимум"; break;
            }
            return Lang.T(g.Source) + (g.IsVr ? " · VR" : "") + " · " + what;
        }

        SettingRow GameRow(GameInfo g)
        {
            var panel = new Panel { Size = new Size(Ui.Px(300), Ui.Px(34)), BackColor = Theme.Card };
            var cb = new NoWheelCombo { DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Control, ForeColor = Theme.Text, Font = Theme.Body, Width = Ui.Px(170) };
            Native.DarkControl(cb, "DarkMode_CFD");
            cb.Items.Add(Lang.T("Авто — " + Profiles.KindNames[g.Kind]));
            cb.Items.Add(Lang.T("Качество")); cb.Items.Add(Lang.T("Баланс")); cb.Items.Add(Lang.T("Высокий приоритет")); cb.Items.Add("VR"); cb.Items.Add(Lang.T("Выключен"));
            int idx = Array.IndexOf(Profiles.ChoiceKeys, g.Profile ?? "auto");
            cb.SelectedIndex = idx < 0 ? 0 : idx;
            cb.Location = new Point(0, Math.Max(0, (panel.Height - cb.Height) / 2));
            var play = new RoundButton { Accent = true, Text = Lang.T("Играть"), Size = new Size(Ui.Px(74), Ui.Px(34)), Location = new Point(Ui.Px(178), 0), Visible = Profiles.LaunchTarget(g) != null };
            var help = new RoundButton { Accent = false, Text = "?", Size = new Size(Ui.Px(40), Ui.Px(34)), Location = new Point(Ui.Px(260), 0) };
            panel.Controls.Add(cb);
            panel.Controls.Add(play);
            panel.Controls.Add(help);
            var row = new SettingRow(g.IsVr ? Glyph.View : Glyph.Game, g.Name, GameDesc(g), panel);
            row.Picture = Profiles.LoadIcon(g);
            play.Click += delegate
            {
                string url = Profiles.LaunchTarget(g);
                if (url == null) return;
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch (Exception ex) { ShowMsg(Lang.F("Не получилось запустить игру: {0}", ex.Message)); }
            };
            cb.SelectedIndexChanged += delegate
            {
                g.Profile = Profiles.ChoiceKeys[cb.SelectedIndex];
                Profiles.SetChoice(g.Dir, g.Profile);
                Profiles.SaveSettings();
                if (Profiles.AutoEnabled && foundGames != null) Profiles.StartWatcher(foundGames);
                row.Description = GameDesc(g);
                row.Invalidate();
            };
            help.Click += delegate
            {
                MessageBox.Show(this, Lang.T(Profiles.AdviceText(g, foundTier)), Lang.T("Советы: " + g.Name), MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            return row;
        }

        // Карточка «Сейчас играешь» / «Последняя игра»
        void RefreshSessionRow()
        {
            if (sessionRow == null) return;
            string game = Profiles.ActiveGameName;
            if (game != null)
            {
                sessionRow.Title = "Сейчас играешь: " + game;
                sessionRow.Description = "Включён профиль «" + Profiles.KindNames[Profiles.ActiveKind ?? "quality"] + "». Когда закроешь игру, всё вернётся как было, а здесь появится сводка.";
            }
            else if (Profiles.LastSession != null)
            {
                sessionRow.Title = "Последняя игра";
                sessionRow.Description = Profiles.LastSession;
            }
            sessionRow.Visible = game != null || Profiles.LastSession != null;
            sessionRow.Invalidate();
            if (currentPage == "profiles") content.PerformLayout();
            if (currentPage == "home") RefreshHubLive();
        }

        void OpenReport() { Report.ShowDialog(this, rtb.Text); }

        bool noSideEffects;   // снимки окна для проверки — ничего не включать

        // Сменить язык: запоминаем и перезапускаем программу (так все надписи и размеры кнопок пересчитаются)
        void ChangeLanguage(string code)
        {
            if (code == Lang.Code || noSideEffects) return;
            Lang.Save(code);
            RestartApp("смена языка");
        }
        bool monPaused;       // окно свёрнуто — сбор показателей для экрана остановлен

        void OfferMove()
        {
            if (!AskYesNo("Безопасность: перенести программу в Program Files?\n\n" +
                          "Сейчас она лежит в папке пользователя — туда может писать любая программа без прав администратора, и её файл можно незаметно подменить. В Program Files так нельзя.\n\n" +
                          "Ярлыки (рабочий стол, «Пуск», панель задач) обновятся сами, настройки сохранятся. Программа перезапустится."))
            {
                Install.DeclineMove();
                return;
            }
            try { RestartAt(Install.MoveToProgramFiles()); }
            catch (Exception ex)
            {
                ErrorLog.Write("переезд в Program Files", ex);
                ShowMsg("Не получилось перенести: " + ex.Message + "\n\nПрограмма продолжит работать на старом месте.");
            }
        }

        // Лишние копии своей схемы питания (их оставляли старые версии): удаляем только с согласия пользователя
        void OfferPowerCleanup()
        {
            var b = Backup.Load();
            var extra = Power.ExtraPlans(b);
            if (extra.Count == 0) return;
            string names = string.Join("\n", extra.Select(p => "•  " + p.Value));
            string text = Lang.T("Найдены лишние копии схемы питания программы (остались от старых версий):") + "\n\n" + names + "\n\n" +
                          Lang.F("Оставим одну: «{0}». Удалить лишние копии?", Power.PlanName);
            if (MessageBox.Show(this, text, Lang.T("Игровой оптимизатор"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                int n = Power.DeletePlans(b);
                WriteLine(n > 0 ? "Лишние копии схемы питания удалены." : "Не удалось удалить лишние копии схемы питания.", n > 0 ? "ok" : "warn");
            }
            catch (Exception ex) { ErrorLog.Write("удаление схем питания", ex); }
        }

        // Программа из папки с русским названием в Program Files (после обновления) — переезжаем в GameOptimizer
        void MoveFolder()
        {
            ShowMsg("Программа переедет в папку GameOptimizer — так её теперь называют в Program Files. Ярлыки и настройки сохранятся, программа перезапустится.");
            try { RestartAt(Install.MoveToProgramFiles(Install.DefaultDir)); }
            catch (Exception ex)
            {
                ErrorLog.Write("переезд в папку GameOptimizer", ex);
                ShowMsg("Не получилось перенести: " + ex.Message + "\n\nПрограмма продолжит работать в старой папке.");
            }
        }

        // Запуск новой копии: она дождётся, пока эта закроется, и закрывает себя
        void RestartAt(string exe)
        {
            int pid;
            using (var me = Process.GetCurrentProcess()) pid = me.Id;
            Process.Start(new ProcessStartInfo(exe, "--elevated --wait-pid " + pid) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
            ExitApp();
        }

        // ---------- «Разгон и охлаждение»
        Segmented modeSeg;
        SettingRow modeRow, ocRow, cpuRow;
        Timer tuneTimer;
        GpuOcInfo tuneOc;
        int tuneCpuBoost = -1, tuneCpuFreq = -1;
        bool tuneSlowBusy;

        // После смены текста (и ширины) кнопки внутри Pair — разложить заново
        static void RepackPair(Panel p)
        {
            if (p == null) return;
            int x = 0, h = 0;
            foreach (Control c in p.Controls) { c.Location = new Point(x, 0); x += c.Width + Ui.Px(8); h = Math.Max(h, c.Height); }
            p.Size = new Size(Math.Max(0, x - Ui.Px(8)), h);
        }

        // Несколько кнопок в одной карточке
        Panel Pair(params Control[] cs)
        {
            var p = new Panel { BackColor = Theme.Card };
            int x = 0, h = 0;
            foreach (var c in cs) h = Math.Max(h, c.Height);
            // по центру по высоте: полоска и кнопки стоят на одной линии
            foreach (var c in cs)
            {
                c.Location = new Point(x, (h - c.Height) / 2);
                x += c.Width + Ui.Px(8);
                p.Controls.Add(c);
            }
            p.Size = new Size(Math.Max(0, x - Ui.Px(8)), h);
            return p;
        }

        // Медленное (в фоне): текущий разгон и турбобуст
        void RefreshTuneSlow()
        {
            if (tuneSlowBusy) return;
            tuneSlowBusy = true;
            var t = new System.Threading.Thread(delegate ()
            {
                GpuOcInfo oc = null;
                int boost = -1;
                try { oc = Overclock.Read(); } catch { }
                try { string s; int ac, dc; if (CpuBoost.Read(out s, out ac, out dc)) boost = ac; } catch { }
                int freq = -1;
                try { string s; int ac, dc; if (CpuBoost.ReadSetting(CpuBoost.FreqP, out s, out ac, out dc)) freq = ac; } catch { }
                string cpuName = CpuInfo.Name;
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        tuneSlowBusy = false;
                        tuneOc = oc;
                        tuneCpuBoost = boost;
                        tuneCpuFreq = freq;
                        RefreshTuneLive();
                    }));
                }
                catch { tuneSlowBusy = false; }
            });
            t.IsBackground = true;
            t.Start();
        }

        // Быстрое (раз в 2 секунды, пока открыт раздел): температура, вентилятор, мощность
        // Ноутбук: вместо разгона — температура видеокарты, обороты вентилятора, мощность и текущий режим
        void RefreshLaptopCooling()
        {
            if (lapCoolRow == null) return;
            if (!GpuVendor.ShowNvidia)
            {
                // у AMD и Intel цифры видеокарты здесь не читаем — они на странице «Датчики»
                lapCoolRow.Description = "Температуры и обороты — на странице «Датчики».";
                lapCoolRow.Invalidate();
                return;
            }
            double temp = Nvml.TempC();
            int fan = Nvml.FanPct();
            int cur = 0, mn, mx, df;
            bool hasPower = Nvml.PowerInfo(out cur, out mn, out mx, out df);
            lapCoolRow.Description = Lang.F("Сейчас: видеокарта {0} °C, вентилятор {1} %, до {2} Вт, режим «{3}».",
                double.IsNaN(temp) ? "—" : temp.ToString("0"),
                fan >= 0 ? fan.ToString() : "—",
                hasPower ? cur.ToString() : "—",
                Laptop.ModeName(Laptop.Mode ?? "balance"));   // null в Laptop.Mode означает «Баланс» (так сохраняем по умолчанию)
            lapCoolRow.Invalidate();
        }

        void RefreshTuneLive()
        {
            modeSeg.Selected = Array.IndexOf(Tuning.Modes, Tuning.Mode);
            var live = new List<string>();
            double temp = Nvml.TempC();
            if (!double.IsNaN(temp)) live.Add(temp.ToString("0") + " °C");
            int fan = Nvml.FanPct();
            if (fan >= 0) live.Add("вентилятор " + fan + " %" + (FanController.Kind == "auto" ? " (авто)" : " (программа)"));
            int cur, mn, mx, df;
            if (Nvml.PowerInfo(out cur, out mn, out mx, out df)) live.Add("до " + cur + " Вт");
            if (tuneCpuBoost >= 0) live.Add("CPU Boost " + CpuBoost.Name(tuneCpuBoost));
            modeRow.Description = Tuning.Describe(Tuning.Mode) +
                (live.Count > 0 ? "\nСейчас: " + string.Join(", ", live) + "." : "") +
                (Tuning.AfterburnerRunning && tuneOc != null && tuneOc.Ok && (Tuning.OcCore != 0 || Tuning.OcMem != 0) &&
                 (Math.Abs(tuneOc.CoreMHz - Tuning.OcCore) > 1 || Math.Abs(tuneOc.MemMHz - Tuning.OcMem) > 1)
                    ? "\n⚠ Похоже, MSI Afterburner перебивает разгон: сохранённые частоты не совпадают с текущими. Закрой его." : "");
            modeRow.Invalidate();

            var p = OcPresets.For(Nvml.Name);
            string now;
            if (GpuVendor.IsAmd)
            {
                ocRow.Description = AmdGpu.ShortName + ": разгон, андервольтинг, мощность и вентиляторы у AMD делает сам драйвер — AMD Software → «Производительность» → «Настройка». " +
                                    "«Разогнать автоматически» откроет его.";
                ocRow.Invalidate();
                now = null;
            }
            else if (!NvDrsSession.Available || GpuVendor.Main == "intel" || GpuVendor.Main == "")
            {
                // без NVIDIA: никаких «обычно держит…» — только понятное объяснение
                ocRow.Description = GpuVendor.Main == "intel"
                    ? "У встроенной графики Intel разгона нет. Для игр важнее играть от сети и включить режим «Турбо» выше."
                    : "Видеокарта NVIDIA не найдена — разгон недоступен.";
                ocRow.Invalidate();
                now = null;
            }
            else if (tuneOc == null) now = "Читаю текущий разгон…";
            else if (!tuneOc.Ok) now = "Не получилось прочитать разгон: " + tuneOc.Error + ".";
            else if (Math.Abs(tuneOc.CoreMHz) < 1 && Math.Abs(tuneOc.MemMHz) < 1) now = "Сейчас: заводские частоты, разгона нет.";
            else now = string.Format("Сейчас: ядро {0:+0;-0;0} МГц, память {1:+0;-0;0} МГц.", tuneOc.CoreMHz, tuneOc.MemMHz);
            string back = tuneOc != null && tuneOc.Ok && Math.Abs(tuneOc.CoreMHz) < 1 && Math.Abs(tuneOc.MemMHz) < 1 && (Tuning.OcCore != 0 || Tuning.OcMem != 0)
                ? string.Format("\nПосле перезагрузки разгон сбросился (был ядро {0:+0;-0;0}, память {1:+0;-0;0} МГц) — «Разогнать автоматически» вернёт его.", Tuning.OcCore, Tuning.OcMem) : "";
            if (now != null)
            {
                ocRow.Description = now + " " + p.Family + " обычно держит " + p.Typical + " (по отзывам владельцев)." + back;
                ocRow.Invalidate();
            }

            string cpu = CpuInfo.Name;
            cpuRow.Title = string.IsNullOrEmpty(cpu) ? "Процессор" : "Процессор: " + cpu.Replace("(R)", "").Replace("(TM)", "").Replace("  ", " ");
            var cpuNow = new List<string>();
            double watts = CpuPower.Watts();
            if (!double.IsNaN(watts)) cpuNow.Add(watts.ToString("0") + " Вт");
            if (tuneCpuBoost >= 0) cpuNow.Add("CPU Boost " + CpuBoost.Name(tuneCpuBoost));
            if (tuneCpuFreq >= 0) cpuNow.Add(tuneCpuFreq == 0 ? "частота без ограничения" : "частота не выше " + tuneCpuFreq + " МГц");
            cpuRow.Description = CpuInfo.OcNote(cpu) + (cpuNow.Count > 0 ? "\nСейчас: " + string.Join(", ", cpuNow) + ".\nТурбобуст (7 режимов) и ограничение частоты — в «Вручную»." : "");
            cpuRow.Invalidate();
            if (currentPage == "oc") content.PerformLayout();
        }

        bool TuneAllowed()
        {
            if (Util.IsAdmin()) return true;
            ShowMsg(Tuning.AdminNote);
            return false;
        }

        void OnModeClicked(int i)
        {
            if (i < 0) return;
            string key = Tuning.Modes[i];
            if (key == "manual") { StartManualTune(); return; }
            if (key == Tuning.Mode) return;
            if (!TuneAllowed()) return;
            if (!AskYesNo("Режим «" + Tuning.ModeNames[i] + "»\n\n" + Tuning.Describe(key) +
                          (key == "balance" ? "" : "\n\nВентиляторами программа управляет, пока она открыта (можно свернуть). Закроешь — снова автоматика производителя.") +
                          "\n\nВключить?")) return;
            Busy(delegate { ClearOut(); Log.Head("Режим «" + Tuning.ModeNames[i] + "»"); Tuning.ApplyMode(key, Log.Line); });
            RefreshTuneSlow();
            RefreshTuneLive();
        }

        void StartAutoOc()
        {
            if (GpuVendor.IsAmd)
            {
                if (AskYesNo(AmdGpu.ShortName + ": у AMD разгоном занимается сам драйвер.\n\nAMD Software → «Производительность» → «Настройка» → «Автоматический разгон GPU» (больше FPS) или «Андервольтинг GPU» (тише и холоднее). AMD проверяет стабильность сам, «Сбросить» вернёт заводское.\n\nОткрыть AMD Software?"))
                {
                    string e = AmdGpu.OpenSoftware();
                    if (e != null) ShowMsg(e);
                }
                return;
            }
            if (GpuVendor.Main == "intel") { ShowMsg("У встроенной графики Intel разгона нет. Для игр важнее играть от сети и включить режим «Турбо»."); return; }
            if (!NvDrsSession.Available) { ShowMsg("Видеокарта NVIDIA не найдена — разгонять нечего."); return; }
            if (!TuneAllowed()) return;
            GpuOcInfo oc = null;
            Busy(delegate { oc = Overclock.Read(); });
            if (oc == null || !oc.Ok) { ShowMsg("Не получилось прочитать разгон: " + (oc != null ? oc.Error : "ошибка") + "."); return; }
            var p = OcPresets.For(Nvml.Name);
            var options = new List<int[]> { new[] { p.AboveCore, p.AboveMem }, new[] { p.SafeCore, p.SafeMem } };
            var labels = new List<string> { string.Format("Выше среднего (+{0} / +{1})", p.AboveCore, p.AboveMem), string.Format("Осторожно (+{0} / +{1})", p.SafeCore, p.SafeMem) };
            bool prev = (Tuning.OcCore != 0 || Tuning.OcMem != 0) && (Tuning.OcCore != p.AboveCore || Tuning.OcMem != p.AboveMem) && (Tuning.OcCore != p.SafeCore || Tuning.OcMem != p.SafeMem);
            if (prev) { options.Add(new[] { Tuning.OcCore, Tuning.OcMem }); labels.Add(string.Format("Как было ({0:+0;-0;0} / {1:+0;-0;0})", Tuning.OcCore, Tuning.OcMem)); }
            string text = (Nvml.Name ?? "Видеокарта") + " — по отзывам владельцев (обзоры, Reddit, форумы) обычно держат " + p.Typical + ".\n\n" +
                string.Format("•  «Выше среднего» — ядро +{0}, память +{1} МГц. Так держат многие карты; прирост зависит от игры.\n", p.AboveCore, p.AboveMem) +
                string.Format("•  «Осторожно» — ядро +{0}, память +{1} МГц. Почти наверняка стабильно.\n\n", p.SafeCore, p.SafeMem) +
                "Напряжение не меняется, мощность — не выше заводской. Худшее, что бывает, — вылет игры или мерцание.\n" +
                "Разгон действует до перезагрузки. После включения поиграй 10–15 минут в тяжёлую игру. Вылетело или появились полосы — нажми «Сбросить к заводским» (или просто перезагрузи ПК).";
            int choice = ButtonsDialog.Show(this, "Разогнать автоматически", text, labels.ToArray(), 0);
            if (choice < 0) return;
            int core = options[choice][0], mem = options[choice][1];
            Busy(delegate
            {
                ClearOut();
                Log.Head("Разгон видеокарты");
                string err = Tuning.SetOc(core, mem);
                if (err != null) { Log.Bad("Не получилось: " + err + "."); return; }
                Log.Ok(string.Format("Разгон включён: ядро +{0}, память +{1} МГц.", core, mem));
                Log.Tip("Теперь поиграй 10–15 минут в тяжёлую игру. Всё ровно — оставляй.");
                Log.Tip("Вылет, зависание, полосы или мерцание — «Сбросить к заводским» и попробуй «Осторожно».");
                Log.Tip("После перезагрузки частоты снова заводские — включить разгон можно здесь же в один клик.");
            });
            RefreshTuneSlow();
        }

        void StartManualTune(bool laptop = false)
        {
            if (!laptop && !TuneAllowed()) { modeSeg.Selected = Array.IndexOf(Tuning.Modes, Tuning.Mode); return; }
            GpuOcInfo oc = null;
            if (!laptop) Busy(delegate { oc = Overclock.Read(); });
            TuneDialog d = null;
            try
            {
                d = new TuneDialog(oc, OcPresets.For(Nvml.Name), Nvml.Name, laptop);
                if (d.ShowDialog(this) != DialogResult.OK)
                {
                    if (laptop) RefreshLaptop(); else modeSeg.Selected = Array.IndexOf(Tuning.Modes, Tuning.Mode);
                    return;
                }
                int core = d.Core, mem = d.Mem;
                bool ocChanged = oc != null && oc.Ok && (Math.Abs(oc.CoreMHz - core) >= 1 || Math.Abs(oc.MemMHz - mem) >= 1);
                Tuning.ManPowerW = d.PowerW; Tuning.ManFan = d.Fan; Tuning.ManFanPct = d.FanPct; Tuning.ManCpu = d.Cpu; Tuning.ManCpuMHz = d.CpuMHz;
                Tuning.ManPowerMode = d.PowerMode;
                if (d.Curve != null) Tuning.ManCurve = d.Curve;
                Busy(delegate
                {
                    ClearOut();
                    Log.Head("Свои настройки");
                    if (ocChanged)
                    {
                        string err = Tuning.SetOc(core, mem);
                        if (err != null) Log.Bad("Разгон: не получилось — " + err + ".");
                        else Log.Ok(string.Format("Разгон: ядро {0:+0;-0;0}, память {1:+0;-0;0} МГц.", core, mem));
                    }
                    Tuning.ApplyMode("manual", Log.Line);
                    if (ocChanged && (core != 0 || mem != 0)) Log.Tip("Проверь 10–15 минут в тяжёлой игре. Вылетело — сделай шаг меньше или «Сбросить к заводским».");
                });
            }
            finally { if (d != null) d.Dispose(); }
            RefreshTuneSlow();
            RefreshTuneLive();
        }

        void StartTuneReset()
        {
            if (!TuneAllowed()) return;
            if (!AskYesNo("Вернуть заводские настройки?\n\n•  разгон видеокарты — 0\n•  мощность — заводская\n•  вентиляторы — автоматика производителя\n•  турбобуст процессора — как был до программы")) return;
            Busy(delegate { ClearOut(); Log.Head("Заводские настройки"); Tuning.ResetAll(true, Log.Line); });
            RefreshTuneSlow();
            RefreshTuneLive();
        }

        // ---------- «Ноутбук»
        Timer lapTimer;
        SettingRow lapInfoRow, lapModeRow, lapChargeRow, lapHealthRow, lapHzRow, lapCoolRow;
        Segmented lapModeSeg, lapChargeSeg, lapHzSeg;
        int lapLowHz, lapMaxHz;

        void BuildLaptopPage()
        {
            if (!Laptop.IsLaptop) return;
            Laptop.Load();
            lapInfoRow = new SettingRow(Glyph.Laptop, Laptop.Title, "…", null);

            lapModeSeg = new Segmented(Laptop.ModeNamesFor);
            lapModeSeg.ItemClicked += delegate { OnLaptopMode(lapModeSeg.Clicked); };
            buttons.Add(lapModeSeg);
            lapModeRow = new SettingRow(Glyph.Speed, "Режим ноутбука", Laptop.ModeHint(), lapModeSeg);
            var rows = new List<Control> { lapInfoRow, lapModeRow };

            if (Laptop.HasChargeLimit)
            {
                lapChargeSeg = new Segmented(Laptop.Limits.Select(x => x + " %").ToArray());
                lapChargeSeg.ItemClicked += delegate { OnChargeLimit(lapChargeSeg.Clicked); };
                buttons.Add(lapChargeSeg);
                lapChargeRow = new SettingRow(Glyph.Battery, "Лимит заряда батареи", "…", lapChargeSeg);
            }
            else lapChargeRow = new SettingRow(Glyph.Battery, "Лимит заряда батареи",
                "У " + Laptop.VendorName + " он включается в " + Laptop.VendorApp + ". Если ноутбук почти всегда в розетке — ставь 80 % (или 60 %): батарея прослужит дольше.", null);
            rows.Add(lapChargeRow);
            lapHealthRow = new SettingRow(Glyph.Battery, "Справность аккумулятора", "…", null);
            rows.Add(lapHealthRow);

            var rates = ScreenHz.Rates();
            lapLowHz = ScreenHz.Pick60(rates);
            lapMaxHz = rates.Count > 0 ? rates.Max() : 0;
            if (lapLowHz > 0 && lapMaxHz > lapLowHz)
            {
                lapHzSeg = new Segmented(new[] { lapLowHz + " Гц", lapMaxHz + " Гц" });
                lapHzSeg.ItemClicked += delegate { if (lapHzSeg.Clicked >= 0) OnLaptopHz(lapHzSeg.Clicked == 0 ? lapLowHz : lapMaxHz); };
                buttons.Add(lapHzSeg);
            }
            lapHzRow = new SettingRow(Glyph.Display, "Частота экрана", "…", lapHzSeg);
            rows.Add(lapHzRow);

            var tgAutoLap = new ToggleSwitch();
            tgAutoLap.Checked = Laptop.Auto;
            buttons.Add(tgAutoLap);
            tgAutoLap.CheckedChanged += delegate
            {
                Laptop.Auto = tgAutoLap.Checked;
                Laptop.Save();
                if (Laptop.Auto && !noSideEffects) { try { Laptop.Tick(WriteLine); } catch (Exception ex) { ErrorLog.Write("ноутбук", ex); } }
                RefreshLaptop();
            };
            rows.Add(new SettingRow(Glyph.Refresh, "Авто: от сети и от батареи",
                "От батареи — режим «Тихий»" + (lapHzSeg != null ? " и " + lapLowHz + " Гц" : "") + ", от сети — снова как выбрано. Работает, пока программа открыта (можно свернуть).", tgAutoLap));

            if (Laptop.Hybrid())
                rows.Add(new SettingRow(Glyph.Game, "Игры на мощной видеокарте",
                    "Бывает, что игра запускается на встроенной графике — FPS в разы ниже. Найденные игры и VR-программы будут всегда на " + (Laptop.DiscreteName() ?? "дискретной видеокарте") + ".",
                    Btn("Включить", true, StartLaptopGpu)));

            // Разгон и охлаждение — теперь здесь, в разделе «Ноутбук»: температура и вентилятор сейчас, пределы разгона, объяснение
            // Охлаждение есть у любого ноутбука; цифры видеокарты показываем только у NVIDIA, у AMD и Intel — ссылка на датчики
            lapCoolRow = new SettingRow(Glyph.Speed, "Охлаждение сейчас", "…", Btn("Открыть датчики", false, OpenSensorsWindow));
            rows.Add(lapCoolRow);
            // Пределы разгона читает драйвер NVIDIA; у AMD и Intel этой строки нет
            if (GpuVendor.ShowNvidia)
                rows.Add(new SettingRow(Glyph.Info, "Сколько можно разогнать",
                    "Пределы драйвера, запас по мощности и температуре. Ничего не меняет.",
                    Btn("Показать", false, delegate { Busy(delegate { ClearOut(); Overclock.ShowStatus(); }); })));
            // Общее для любого ноутбука: ни видеокарту, ни процессор программа не разгоняет
            rows.Add(new SettingRow(Glyph.Power, "Разгон на ноутбуке",
                "Программа не разгоняет видеокарту и процессор ноутбука: производитель ограничивает разгон, а перегрев быстро съедает батарею и железо. Пределы задаёт режим ноутбука.", null));
            rows.Add(new SettingRow(Glyph.History, "Вернуть как было",
                "Режим «Баланс», заряд до 100 %, частота экрана — максимум, «Авто» выключено.", Btn("Вернуть", false, StartLaptopReset)));
            pageTitles["laptop"] = "Ноутбук";
            pages["laptop"] = rows.ToArray();
        }

        void RefreshLaptop()
        {
            if (lapInfoRow == null) return;
            string via = Laptop.ModeVia == "asus" ? "режимы — через прошивку ASUS (как в G-Helper)"
                       : Laptop.ModeVia == "lenovo" ? "режимы — через прошивку Lenovo"
                       : "режимы — через режим питания Windows";
            lapInfoRow.Description = Laptop.BatteryText() + " · Windows Power Mode: " + WinPowerMode.CurrentName() + " · " + via;
            lapModeSeg.Selected = Laptop.CurrentModeIndex();
            RefreshLaptopCooling();
            if (lapChargeSeg != null)
            {
                int lim = Laptop.ChargeLimit > 0 ? Laptop.ChargeLimit : 100;
                lapChargeSeg.Selected = Array.IndexOf(Laptop.Limits, lim);
                lapChargeRow.Description = "Сейчас: до " + lim + " %. Ноутбук почти всегда в розетке — ставь 80 % (или 60 %): батарея прослужит дольше. " +
                                           "Программа ставит лимит заново при каждом запуске.";
            }
            var batInfo = BatteryHealth.Get();   // чтение в фоне: интерфейс не ждёт WMI
            lapHealthRow.Description = !Laptop.HasBattery ? Lang.T("Батарея не найдена")
                : (batInfo == null && BatteryHealth.Pending()) ? Lang.T("Читаю данные батареи…")
                : BatteryHealth.Describe(batInfo);
            int hz = ScreenHz.Current();
            if (lapHzSeg != null) lapHzSeg.Selected = hz == lapLowHz ? 0 : hz == lapMaxHz ? 1 : -1;
            lapHzRow.Description = (hz > 0 ? "Сейчас " + hz + " Гц. " : "") +
                (lapHzSeg != null ? "Меньше — дольше работает батарея, больше — плавнее в играх." : "У этого экрана одна частота — менять нечего.");
            foreach (var r in new Control[] { lapInfoRow, lapChargeRow, lapHealthRow, lapHzRow }) r.Invalidate();
            if (currentPage == "laptop") content.PerformLayout();
        }

        void OnLaptopMode(int i)
        {
            if (i < 0) return;
            string key = Laptop.ModeKeysFor[i];
            Busy(delegate
            {
                ClearOut();
                Log.Head("Режим ноутбука «" + Laptop.ModeNamesFor[i] + "»");
                string err = noSideEffects ? null : Laptop.ApplyMode(key, true);
                if (err != null) { Log.Warn("Не получилось: " + err + "."); return; }
                if (Laptop.ModeVia == "windows") Log.Ok("Windows Power Mode: " + WinPowerMode.Names[i == 0 ? 0 : i == 2 ? 2 : 1] + ".");
                else Log.Ok("Режим " + Laptop.VendorName + ": «" + Laptop.ModeNamesFor[i] + "». Windows Power Mode — вместе с ним.");
                if (Laptop.ModeVia == "asus") Log.Tip("Если открыт Armoury Crate, он может вернуть свой режим — тогда выбери режим ещё раз или закрой Armoury Crate.");
            });
            RefreshLaptop();
            // «Вручную»: сразу окно своих настроек (процессор); режим ноутбука уже включён
            if (key == "manual" && !noSideEffects) StartManualTune(true);
        }

        void OnChargeLimit(int i)
        {
            if (i < 0) return;
            int pct = Laptop.Limits[i];
            Busy(delegate
            {
                ClearOut();
                Log.Head("Лимит заряда батареи");
                string err = noSideEffects ? null : Laptop.SetChargeLimit(pct);
                if (err != null) { Log.Warn("Не получилось: " + err + "."); return; }
                Log.Ok(pct >= 100 ? "Батарея заряжается до 100 %." : "Батарея заряжается до " + pct + " % — так она прослужит дольше.");
                if (pct < 100) Log.Tip("Перед поездкой поставь 100 %, чтобы зарядить полностью.");
            });
            RefreshLaptop();
        }

        void OnLaptopHz(int hz)
        {
            Busy(delegate
            {
                ClearOut();
                Log.Head("Частота экрана");
                string err = noSideEffects ? null : ScreenHz.Set(hz);
                if (err != null) Log.Warn("Не получилось: " + err + ".");
                else Log.Ok("Экран: " + hz + " Гц.");
            });
            RefreshLaptop();
        }

        void StartLaptopGpu()
        {
            var games = foundGames ?? new List<GameInfo>();
            string dgpu = Laptop.DiscreteName() ?? "дискретной видеокарте";
            if (!AskYesNo("Найденные игры (" + games.Count + ") и VR-программы будут всегда запускаться на " + dgpu + ".\n\nВернуть можно в «Настройках» → «Вернуть как было».\n\nПродолжить?")) return;
            Busy(delegate { ClearOut(); Actions.GamesOnDgpu(games); });
        }

        void StartLaptopReset()
        {
            if (!AskYesNo("Вернуть ноутбук как было?\n\n•  режим — «Баланс»\n•  батарея заряжается до 100 %\n•  частота экрана — максимальная\n•  «Авто» от сети и батареи — выключить")) return;
            Busy(delegate { ClearOut(); Log.Head("Ноутбук — как было"); Laptop.Reset(Log.Line); });
            // переключатель «Авто» на странице — тоже выключить
            foreach (var c in pages["laptop"]) { var row = c as SettingRow; if (row != null && row.RightControl is ToggleSwitch) ((ToggleSwitch)row.RightControl).Checked = false; }
            RefreshLaptop();
        }

        void ShowPage(string key)
        {
            bool changed = key != currentPage;
            if (changed)
            {
                // показатели нужны «Мониторингу» (каждую секунду) и «Главному» (раз в 2 секунды)
                bool monNow = currentPage == "monitor" || currentPage == "home";
                bool monNext = key == "monitor" || key == "home";
                SysMonitor.WantProcs = key == "monitor";
                SysMonitor.Interval = key == "monitor" ? 1000 : 2000;
                if (monNow && !monNext) SysMonitor.Release();
                if (!monNow && monNext) SysMonitor.Acquire();
                if (currentPage == "monitor") monTimer.Stop();
                if (currentPage == "home") hubTimer.Stop();
                if (currentPage == "oc") tuneTimer.Stop();
                stack.AutoScrollPosition = Point.Empty;
            }
            currentPage = key;
            if (key == "oc") { RefreshTuneSlow(); RefreshTuneLive(); tuneTimer.Start(); }
            if (key == "laptop") RefreshLaptop();
            if (key == "monitor") { RefreshMonitor(); monTimer.Start(); }
            if (key == "home") { RefreshHubLive(); RefreshHubSlow(false); hubTimer.Start(); }
            if (key == "profiles") { pages[key] = ProfilesPage(); RefreshSessionRow(); }
            if (key == "vr") RefreshVrPage();
            if (key == "settings") RefreshAutostartRow();
            pageTitle.Text = Lang.T(pageTitles[key]);
            stack.SuspendLayout();
            stack.Controls.Clear();
            stack.Controls.AddRange(pages[key]);
            stack.ResumeLayout();
            foreach (var n in nav) n.Selected = (string)n.Tag == key;
            content.PerformLayout();
            content.Invalidate(true);
            // раздел плавно «встаёт на место» (≈ 180 мс, сдвиг 24 px); при обновлении той же страницы — без анимации
            if (changed) stack.PlaySlideIn(Ui.Px(24), 180);
        }

        // ---------- вывод в «Результат»
        void WriteLine(string text, string kind)
        {
            if (activeResults != null) { activeResults.Add(text, kind); Application.DoEvents(); return; }   // внутри действия вывод идёт в окно результата
            text = Lang.T(text);
            bool wasShown = ResultShown && !resultCollapsed;
            if (rtb.TextLength > 0 && resultPage != currentPage) { rtb.Clear(); resultHasErrors = false; }   // старый текст — с другой страницы
            resultPage = currentPage;
            if (resultCollapsed) { resultCollapsed = false; UpdateFoldText(); }
            if (kind == "head" && rtb.TextLength > 0) rtb.AppendText("\n");
            string prefix = kind == "ok" ? "✔  " : kind == "warn" ? "⚠  " : kind == "bad" ? "✖  " : kind == "tip" ? "→  " : "";
            Color color;
            switch (kind)
            {
                case "ok": color = Ui.Hex("#6CCB5F"); break;
                case "warn": color = Ui.Hex("#FCE100"); break;
                case "bad": color = Ui.Hex("#FF99A4"); break;
                case "head": color = Theme.Accent; break;
                case "tip": color = Theme.TextSecondary; break;
                case "dim": color = Theme.TextDim; break;
                default: color = Theme.Text; break;
            }
            rtb.SelectionStart = rtb.TextLength;
            rtb.SelectionLength = 0;
            rtb.SelectionColor = color;
            rtb.SelectionFont = kind == "head" ? fontHead : fontBody;
            rtb.AppendText(prefix + text + "\n");
            rtb.SelectionStart = rtb.TextLength;
            rtb.ScrollToCaret();
            if (!wasShown) content.PerformLayout();   // «Результат» только что появился
            if (kind == "bad" && !resultHasErrors)
            {
                resultHasErrors = true;   // покажем «Сообщить о проблеме» над «Результатом»
                content.PerformLayout();
            }
            Application.DoEvents();
        }

        void Busy(Action action)
        {
            RunWithResults(delegate { BusyRun(action); });
        }

        void BusyRun(Action action)
        {
            foreach (var b in buttons) b.Enabled = false;
            Cursor = Cursors.WaitCursor;
            try { action(); }
            catch (Exception ex)
            {
                ErrorLog.Write("действие", ex);
                Log.Bad("Ошибка: " + ex.Message + " Нажми «Сообщить о проблеме» в окне результата — отчёт уйдёт разработчику.");
            }
            finally
            {
                foreach (var b in buttons) b.Enabled = true;
                Cursor = Cursors.Default;
            }
        }

        void ClearOut()
        {
            rtb.Clear();
            resultHasErrors = false;
            resultCollapsed = false;
            UpdateFoldText();
            resultPage = currentPage;
            content.PerformLayout();
        }

        void ShowMsg(string text)
        {
            MessageBox.Show(this, Lang.T(text), Lang.T("Игровой оптимизатор"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        bool AskYesNo(string text)
        {
            return MessageBox.Show(this, Lang.T(text), Lang.T("Игровой оптимизатор"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        }

        // ---------- действия
        void StartOptimize()
        {
            var items = new List<string>();
            if (tgPower.Checked) items.Add("•  схема питания «Игровой оптимизатор» — максимальная производительность");
            if (tgGameMode.Checked) items.Add("•  игровой режим Windows — включить");
            if (tgDvr.Checked) items.Add("•  запись игр Xbox Game Bar — выключить");
            if (tgHags.Checked) items.Add("•  аппаратное планирование видеокарты — включить (после перезагрузки)");
            if (items.Count == 0) { ShowMsg("Включи хотя бы один пункт."); return; }
            if (!AskYesNo("Будет изменено:\n\n" + string.Join("\n", items) + "\n\nВсё можно вернуть в «Настройках» → «Вернуть как было».\n\nПродолжить?")) return;
            bool p = tgPower.Checked, g = tgGameMode.Checked, d = tgDvr.Checked, h = tgHags.Checked;
            Busy(delegate { ClearOut(); Actions.Optimize(p, g, d, false, h); });
        }

        void StartRebootToBios()
        {
            if (!AskYesNo("Компьютер перезагрузится прямо в BIOS через 5 секунд.\n\nСохрани всё открытое перед этим.\n\nПерезагрузить?")) return;
            if (!Util.IsAdmin())
            {
                // программа открыта без прав — права нужны только на перезагрузку: Windows спросит «Разрешить?», и всё
                try
                {
                    Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--reboot-bios") { UseShellExecute = true, Verb = "runas", WorkingDirectory = Updater.Dir });
                    ClearOut();
                    Log.Ok("После «Да» в окне Windows компьютер перезагрузится в BIOS через 5 секунд.");
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    ShowMsg("Без прав администратора Windows не даёт перезагрузить в BIOS. Нажми кнопку ещё раз и ответь «Да».");
                }
                return;
            }
            bool ok = false;
            Busy(delegate { ClearOut(); ok = Ram.RebootToBios(); });
            if (ok || !Util.IsAdmin()) return;
            if (AskYesNo("Напрямую в BIOS не получилось.\n\nМожно перезагрузить в меню «Особые варианты загрузки» Windows — оттуда тоже можно попасть в BIOS (подсказка будет в «Результате»).\n\nПерезагрузить через 5 секунд?"))
                Busy(delegate { Ram.RebootToAdvancedStartup(); });
        }

        List<GameInfo> foundGames;

        void StartVrGpu()
        {
            if (!AskYesNo("SteamVR, Quest Link и Virtual Desktop будут всегда запускаться на мощной видеокарте.\n\nВернуть можно в «Настройках» → «Вернуть как было».\n\nПродолжить?")) return;
            Busy(delegate { ClearOut(); Actions.Optimize(false, false, false, true); });
        }

        void StartGamePrep()
        {
            var apps = Info.GetHeavyApps(true, 0).Where(a => !Info.ProtectedNames.Contains(a.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            var items = apps.Select(a => new PickItem(a.Title, Util.FormatSize(a.MB), Glyph.Apps, false)).ToList();
            var sel = GamePicker.ShowItems(this, "Подготовка к игре",
                "Отметь программы, которые можно закрыть на время игры — они освободят память и процессор.\n" +
                "Они закроются как по крестику, так что несохранённое лучше сохранить заранее.\n" +
                "Даже если ничего не отмечать, VR-программы получат высокий приоритет.",
                items, "Закрыть отмеченные и ускорить VR", "accent", "Открытых программ нет — закрывать нечего", 640, true);
            if (sel == null) return;
            var chosen = sel.Select(i => apps[i]).ToList();
            Busy(delegate { ClearOut(); Actions.GamePrep(chosen); });
        }

        void StartFreeMemory()
        {
            List<MemItem> items = null;
            Busy(delegate { items = Memory.GetItems(); });
            if (items == null) return;
            if (items.Count == 0) { ShowMsg("Лишнего в автозагрузке и фоновых службах не нашлось — уже чисто."); return; }
            var pick = items.Select(it => new PickItem((it.Rec ? "★ " : "") + it.Title, it.MB > 0 ? Util.FormatSize(it.MB) : "сейчас не запущено", Glyph.Memory, it.Rec)).ToList();
            var sel = GamePicker.ShowItems(this, "Освободить память",
                "Это программы и службы, которые сами запускаются вместе с Windows и сидят в оперативной памяти.\n" +
                "★ — рекомендую выключить: для игр и VR не нужно, галочки уже стоят. Без звёздочки — по желанию.\n" +
                "Выключение — не навсегда: программы не удаляются (кроме Copilot), их просто убирают из автозапуска.\n" +
                "Любой пункт возвращается в «Настройках» → «Вернуть как было».",
                pick, "Выключить отмеченное", "accent", "Пусто", 900, false);
            if (sel == null) return;
            if (sel.Count == 0) { ShowMsg("Ничего не отмечено — ничего не меняю."); return; }
            var chosen = sel.Select(i => items[i]).ToList();
            Busy(delegate { ClearOut(); Memory.Free(chosen); });
        }

        void StartNvidia()
        {
            if (!NvDrsSession.Available) { ShowMsg("Видеокарта NVIDIA не найдена (или не установлен драйвер NVIDIA)."); return; }
            Dictionary<uint, NvValue> state = null;
            Busy(delegate { state = Nv.GetState(); });
            if (state == null) { ShowMsg("Не получилось прочитать настройки драйвера NVIDIA."); return; }
            List<KeyValuePair<NvControl, NvChoice>> changes;
            using (var dlg = new NvidiaDialog(state))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                changes = dlg.Changes.ToList();
            }
            if (changes.Count == 0) { ShowMsg("Ничего не изменено — в драйвере всё остаётся как есть."); return; }
            Busy(delegate { ClearOut(); Nv.Apply(changes); });
        }

        void StartRestore()
        {
            var b = Backup.Load();
            var groups = b.Groups();
            if (Tuning.FileHasChanges()) groups.Add("tune");
            if (SteamVrSettings.HasBackup) groups.Add("steamvr");
            if (groups.Count == 0) { ShowMsg("Возвращать нечего — программа ещё ничего не меняла (или всё уже возвращено)."); return; }
            // Права администратора нужны только там, где Windows без них не даст вернуть (см. Backup.GroupNeedsAdmin)
            bool admin = Util.IsAdmin();
            var pick = groups.Select(g => new PickItem(b.GroupTitle(g), !admin && b.GroupNeedsAdmin(g) ? "нужны права администратора" : "", Glyph.Restart, true)).ToList();
            var sel = GamePicker.ShowItems(this, "Вернуть как было",
                "Отметь, что вернуть как было до оптимизации. Неотмеченное останется как сейчас — его можно вернуть потом." +
                (admin ? "" : "\n\nПункты с пометкой «нужны права администратора» без них Windows не вернёт. Остальное вернётся сразу."),
                pick, "Вернуть отмеченное", "accent", "Пусто", 700, false);
            if (sel == null) return;
            if (sel.Count == 0) { ShowMsg("Ничего не отмечено — ничего не меняю."); return; }
            var chosen = sel.Select(i => groups[i]).ToList();
            RestoreChosen(b, chosen);
        }

        // Выбранные пункты: с правами администратора — сразу; без них — что можно сейчас, остальное — через перезапуск
        void RestoreChosen(Backup b, List<string> chosen)
        {
            if (Util.IsAdmin()) { Busy(delegate { ClearOut(); Actions.Restore(chosen); }); return; }

            // Без прав администратора: сразу возвращаем то, что Windows отдаёт обычной программе
            var now = chosen.Where(g => !b.GroupNeedsAdmin(g)).ToList();
            var later = chosen.Where(g => b.GroupNeedsAdmin(g)).ToList();
            if (now.Count > 0) Busy(delegate { ClearOut(); Actions.Restore(now); });
            if (later.Count == 0) return;
            var names = string.Join("\n", later.Select(g => "• " + Lang.T(b.GroupTitle(g))));
            if (AskYesNo(Lang.F("Для этих пунктов нужны права администратора:\n{0}\n\nПерезапустить программу с правами администратора и вернуть их?", names)))
                RestoreElevated(later);
        }

        // Пункты, которым нужны права администратора: открывается копия программы с ними — только ради этих пунктов
        // Журнал изменений: что программа поменяла и какими было. «Вернуть этот пункт» — тот же возврат, что и в «Вернуть как было»
        void ShowChangeJournal()
        {
            var b = Backup.Load();
            var groups = ChangeJournal.Build(b);   // только чтение: значения из Windows и из копии
            using (var w = new ChangeJournalWindow(groups))
            {
                if (w.ShowDialog(this) == DialogResult.OK && w.RestoreKey != null)
                    RestoreChosen(b, new List<string> { w.RestoreKey });
            }
        }

        // Подсказка для тех, у кого не показывается температура процессора: что сделать и где скачать драйвер
        void ShowCpuTempHelp()
        {
            if (AskYesNo("Температуру процессора Intel программа читает через драйвер PawnIO.\n\n1. Скачайте установщик PawnIO с pawnio.eu и установите его (нужны права администратора).\n2. Держите программу в папке Program Files: «Настройки» → «Перенести в Program Files».\n3. Перезапустите программу с правами администратора.\n\nМодуль для процессора Intel пока не входит в программу, поэтому без него температура не появится.\n\nОткрыть сайт pawnio.eu?"))
                Util.OpenUrl("https://pawnio.eu/");
        }

        void RestoreElevated(List<string> groups)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--restore-groups \"" + string.Join(",", groups) + "\"")
                    { UseShellExecute = true, Verb = "runas", WorkingDirectory = Updater.Dir });
            }
            catch (System.ComponentModel.Win32Exception) { ShowMsg("Без прав администратора эти пункты не вернуть. Нажми «Вернуть как было» ещё раз и ответь «Да» в окне Windows."); }
        }

        // ---------- самопроверка (без показа окна, ничего не меняет в системе)
        public void SelfTest(string outFile)
        {
            var sb = new StringBuilder();
            var h1 = Handle;
            var h2 = rtb.Handle;
            Checks.Run();
            string report = rtb.Text;
            sb.AppendLine(string.Format("SELFTEST scale={0} controls={1} warn={2} bad={3} admin={4}", Ui.Scale, buttons.Count, Log.WarnCount, Log.BadCount, Util.IsAdmin()));
            sb.AppendLine(string.Format("fonts: text='{0}' semi='{1}' title='{2}' icons='{3}' accent={4}", Theme.FontText, Theme.FontSemi, Theme.FontTitle, Theme.FontIcons, ColorTranslator.ToHtml(Theme.Accent)));
            string dv, ds, nv0;
            bool diskOk = Updater.ReadDiskVersion(out dv, out ds);
            sb.AppendLine(string.Format("version: {0} stamp={1} date={2} | disk read={3} {4}+{5} | newer={6}",
                BuildInfo.Version, BuildInfo.Stamp, Updater.BuildDate, diskOk, dv, ds, Updater.NewerAvailable(out nv0)));

            var oc = Overclock.Read();
            sb.AppendLine(string.Format("overclock read: ok={0} err={1} core={2:0} ({3:0}..{4:0}) mem={5:0} ({6:0}..{7:0}) afterburnerRunning={8}", oc.Ok, oc.Error, oc.CoreMHz, oc.CoreMinMHz, oc.CoreMaxMHz, oc.MemMHz, oc.MemMinMHz, oc.MemMaxMHz, Tuning.AfterburnerRunning));

            // Разгон и охлаждение — только чтение, ничего не меняется
            int pc, pmn, pmx, pdf;
            bool pwOk = Nvml.PowerInfo(out pc, out pmn, out pmx, out pdf);
            sb.AppendLine(string.Format("nvml: ready={0} name={1} temp={2} fans={3} fan%={4} min={5} | power ok={6} {7} W ({8}..{9}, default {10})",
                Nvml.Ready, Nvml.Name, Nvml.TempC(), Nvml.FanCount, Nvml.FanPct(), Nvml.FanMin(), pwOk, pc, pmn, pmx, pdf));
            string cs; int cac, cdc;
            bool cbOk = CpuBoost.Read(out cs, out cac, out cdc);
            CpuPower.Watts(); Util.Wait(1.1);
            string fs; int fac, fdc;
            bool fOk = CpuBoost.ReadSetting(CpuBoost.FreqP, out fs, out fac, out fdc);
            sb.AppendLine("cpu: " + CpuInfo.Name + " | boost read=" + cbOk + " ac=" + cac + " (" + CpuBoost.Name(cac) + ") dc=" + cdc +
                          " | freq cap read=" + fOk + " " + fac + "/" + fdc + " | watts=" + CpuPower.Watts().ToString("0.0"));
            sb.AppendLine("cpu note: " + CpuInfo.OcNote(CpuInfo.Name));
            sb.AppendLine("cpu note K: " + CpuInfo.OcNote("Intel(R) Core(TM) i7-14700KF CPU @ 3.40GHz").Substring(0, 40) + "… | AMD: " + CpuInfo.OcNote("AMD Ryzen 7 7800X3D").Substring(0, 40) + "…");
            var pr = OcPresets.For(Nvml.Name);
            sb.AppendLine("preset: " + pr.Family + " safe +" + pr.SafeCore + "/+" + pr.SafeMem + " above +" + pr.AboveCore + "/+" + pr.AboveMem + " | 5070 Ti → " + OcPresets.For("NVIDIA GeForce RTX 5070 Ti").Family + " | 4060 → " + OcPresets.For("NVIDIA GeForce RTX 4060").Family + " | GTX 1080 → " + OcPresets.For("NVIDIA GeForce GTX 1080").Family);
            Func<string, double, int> fanT = (k, t) => FanController.Target(k, 40, 30, t);
            sb.AppendLine(string.Format("fan curve quiet: 40→{0} 60→{1} 70→{2} 79→{3} 81→{4} 86→{5} | turbo: 40→{6} 65→{7} 76→{8} | fixed 40%: 60→{9} 82→{10} 90→{11} | no temp→{12}",
                fanT("quiet", 40), fanT("quiet", 60), fanT("quiet", 70), fanT("quiet", 79), fanT("quiet", 81), fanT("quiet", 86),
                fanT("turbo", 40), fanT("turbo", 65), fanT("turbo", 76), fanT("fixed", 60), fanT("fixed", 82), fanT("fixed", 90), fanT("quiet", double.NaN)));
            foreach (var m in Tuning.Modes) sb.AppendLine("mode " + m + ": " + Tuning.Describe(m));
            sb.AppendLine("folders writable without admin: program files install=" + (Directory.Exists(Install.DefaultDir) ? Install.UsersCanWrite(Install.DefaultDir).ToString() : "not installed") +
                          " | this copy=" + Install.UsersCanWrite(Updater.Dir) + " | local updates allowed=" + Updater.LocalAllowed);
            sb.AppendLine("gpu vendor: main=" + GpuVendor.Main + " (" + (GpuVendor.MainGpu != null ? GpuVendor.MainGpu.Name : "-") + ") showNvidia=" + GpuVendor.ShowNvidia + " isAmd=" + GpuVendor.IsAmd);
            GpuEngines.Sample(); Util.Wait(1.1); GpuEngines.Sample();
            var d3 = D3dGpu.Sample();
            sb.AppendLine(string.Format("gpu via windows: ok={0} name={1} temp={2} util={3:0.#} vram={4:0}/{5:0} MB memMHz={6:0} | adapters: {7}", d3.Ok, d3.Name, d3.Temp, d3.Util, d3.VramUsedMB, d3.VramTotalMB, d3.MemMHz,
                string.Join("; ", D3dGpu.Read().Select(x => x.Name + " " + x.Luid + " t=" + x.Temp + " fan=" + x.FanRpm))));
            sb.AppendLine(string.Format("laptop: isLaptop={0} vendor={1} title='{2}' battery={3} onAc={4} pct={5} modeVia={6} chargeLimit={7} hybrid={8} hz={9} rates=[{10}] asusAcpi={11}",
                Laptop.IsLaptop, Laptop.Vendor, Laptop.Title, Laptop.HasBattery, Laptop.OnAc, Laptop.BatteryPct, Laptop.IsLaptop ? Laptop.ModeVia : "-",
                Laptop.IsLaptop && Laptop.HasChargeLimit, Laptop.Hybrid(), ScreenHz.Current(), string.Join(",", ScreenHz.Rates()), AsusAcpi.Available));
            sb.AppendLine("tuning file present: " + Tuning.FileHasChanges());
            sb.AppendLine("online updates configured: " + Updater.OnlineConfigured + " repo=" + Updater.Repo + " | newer(1.10 vs current)=" + Updater.IsNewerThanCurrent("1.10") + " newer(0.9)=" + Updater.IsNewerThanCurrent("0.9"));
            Func<Action, string> capture = delegate(Action a)
            {
                var cap = new StringBuilder();
                var old = Log.Sink;
                Log.Sink = delegate(string t, string k) { cap.AppendLine("  [" + k + "] " + t); };
                try { a(); } catch (Exception ex) { cap.AppendLine("  EXCEPTION " + ex); }
                Log.Sink = old;
                return cap.ToString();
            };
            var tier = Profiles.GetTier();
            sb.AppendLine("tier: " + tier.Level + " " + tier.Name + " | " + tier.Summary);
            var games = Profiles.FindGames();
            sb.AppendLine("games: " + games.Count + " | " + string.Join("; ", games.Select(x => x.Name + "=" + x.Kind + (x.IsVr ? "(VR)" : ""))));
            if (games.Count > 0) sb.AppendLine("advice[0]: " + Profiles.AdviceText(games[0], tier).Replace("\r\n", " | "));
            GamesReady(games, tier, false);
            ShowPage("profiles");
            sb.AppendLine("profiles page controls: " + stack.Controls.Count + " (games " + games.Count + " + 4)");
            ShowPage("home");

            // Таблица процессов: свой процесс найден, память похожа на правду
            var gpu1 = GpuEngines.Sample();
            ProcSampler.Sample(gpu1);
            Util.Wait(1.5);
            var gpu2 = GpuEngines.Sample();
            var procs = ProcSampler.Sample(gpu2) ?? new List<ProcRow>();
            int myPid;
            using (var mp = Process.GetCurrentProcess()) myPid = mp.Id;
            var me = procs.FirstOrDefault(r => r.Pids.Contains(myPid));
            sb.AppendLine(string.Format("procs: groups={0} total={1} me={2} title='{3}' memMB={4:0.0} gpuEngines={5} | top cpu: {6} | top mem: {7} | top gpu: {8}",
                procs.Count, procs.Sum(r => r.Count), me != null ? me.Name : "-", me != null ? me.Title : "-", me != null ? me.MemMB : -1,
                gpu2 == null ? "null" : gpu2.Count.ToString(),
                string.Join(", ", procs.OrderByDescending(r => r.Cpu).Take(4).Select(r => r.Title + " " + r.Cpu.ToString("0.0") + "%")),
                string.Join(", ", procs.OrderByDescending(r => r.MemMB).Take(4).Select(r => r.Title + " " + r.MemMB.ToString("0") + "MB")),
                string.Join(", ", procs.Where(r => !double.IsNaN(r.Gpu)).OrderByDescending(r => r.Gpu).Take(3).Select(r => r.Title + " " + r.Gpu.ToString("0") + "%"))));

            // Отчёт для разработчика: без имени пользователя и компьютера
            var rep = Report.Build("проверка " + Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            sb.AppendLine("report: chars=" + rep.Length + " anonymized=" + (rep.IndexOf(Environment.UserName, StringComparison.OrdinalIgnoreCase) < 0 &&
                rep.IndexOf(Environment.MachineName, StringComparison.OrdinalIgnoreCase) < 0) + " issueUrl=" + Report.IssueUrl().Length + " chars");
            sb.AppendLine("whatsnew parse: " + string.Join(" / ", WhatsNewLines("## Как установить\n\nСкачай\n\n## Что нового\n\n- раз\n- два\n\nSHA256: x")));
            var gs = NvSmi.QueryOnce();
            sb.AppendLine(string.Format("nvidia-smi: ok={0} {1} temp={2} util={3} core={4}/{5} vram={6}/{7} power={8}/{9} (min {10} max {11} def {12}) fan={13} headroom={14} pcie={15}x{16} throttle=[{17}]",
                gs.Ok, gs.Name, gs.Temp, gs.Util, gs.CoreMHz, gs.MaxCoreMHz, gs.VramUsedMB, gs.VramTotalMB, gs.PowerW, gs.PowerLimitW, gs.PowerMinW, gs.PowerMaxW, gs.PowerDefaultW, gs.FanPct, gs.TempHeadroom, gs.PcieGen, gs.PcieWidth, string.Join(",", gs.Throttle)));
            sb.AppendLine("--- RAM ---"); sb.Append(capture(Ram.ShowInfo));
            sb.AppendLine("--- OC STATUS ---"); sb.Append(capture(Overclock.ShowStatus));
            sb.AppendLine("--- PROFILE ADVICE ---"); sb.Append(capture(Profiles.ShowAdvice));
            sb.AppendLine("--- AMD GUIDE (" + AmdGpu.Name + ", gen " + AmdGpu.Gen + ") ---"); sb.Append(capture(AmdGpu.ShowSettings)); sb.Append(capture(AmdGpu.ShowTech));
            sb.AppendLine("--- NVIDIA TECH (" + NvTech.Name + ", gen " + NvTech.Generation(NvTech.Name) + ") ---"); sb.Append(capture(delegate { NvTech.ShowTech(games); }));
            sb.AppendLine("--- REAL BACKUP (read-only) ---");
            var bk = Backup.Load();
            foreach (var g in bk.Groups()) sb.AppendLine(g + " = " + bk.GroupTitle(g));
            sb.AppendLine("registry entries: " + bk.Registry.Count + ", nvidia entries: " + bk.Nvidia.Count);

            var prep = Info.GetHeavyApps(true, 0).Where(a => !Info.ProtectedNames.Contains(a.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            sb.AppendLine("--- PREP APPS: " + prep.Count + " ---");
            foreach (var a in prep) sb.AppendLine(a.Name + " | " + a.Title + " | " + Util.FormatSize(a.MB));

            sb.AppendLine("--- MEMORY ITEMS ---");
            foreach (var it in Memory.GetItems())
                sb.AppendLine(string.Format("{0} | {1} | rec={2} | {3} MB | {4} | {5}", it.Kind, it.Group, it.Rec, it.MB, string.Join(",", it.Services), it.Path ?? ""));

            sb.AppendLine("--- NVIDIA (read-only) ---");
            var nv = Nv.GetState();
            if (nv == null) sb.AppendLine("not available");
            else
            {
                foreach (var c in Nv.Controls)
                {
                    int ci = Nv.CurrentIndex(c, nv);
                    sb.AppendLine(string.Format("{0,-9} choices={1} current={2} ({3})", c.Key, c.Choices.Count, ci, ci >= 0 ? c.Choices[ci].Text : "своё значение"));
                }
                bool presetsOk = Nv.Presets.Length == Nv.PresetNames.Length
                    && Nv.Presets.All(p => p.Length == Nv.Controls.Count && p.Select((x, i) => x >= 0 && x < Nv.Controls[i].Choices.Count).All(ok => ok));
                sb.AppendLine("presets consistent: " + presetsOk);
                using (var dlg = new NvidiaDialog(nv))
                {
                    var hd = dlg.Handle;
                    sb.AppendLine("dialog controls: " + dlg.ControlCount + ", no changes initially: " + (dlg.Changes.Count == 0));
                    for (int p = 0; p < Nv.PresetNames.Length; p++)
                        sb.AppendLine("  preset '" + Nv.PresetNames[p] + "' would change: " + dlg.SimulatePreset(p) + " settings");
                }
            }

            sb.AppendLine("--- ROLLBACK TEST ---");
            sb.Append(Tests.Rollback());
            sb.AppendLine("--- NEW FEATURES ---");
            sb.Append(FeatureTests.Run());
            Log.Sink = WriteLine;

            sb.AppendLine("--- REPORT TEXT ---");
            sb.AppendLine(report);
            File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(true));
        }

        // ---------- снимки окна для проверки внешнего вида (окно за пределами экрана)
        public void Screenshots(string dir)
        {
            Directory.CreateDirectory(dir);
            noSideEffects = true;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-30000, -30000);
            ShowInTaskbar = false;
            Show();
            Application.DoEvents();
            GamesReady(Profiles.FindGames(), Profiles.GetTier(), false);
            var shotKeys = new List<string> { "home", "monitor", "boost", "profiles", "memory", "oc", "vr", "settings" };
            if (GpuVendor.ShowNvidia) shotKeys.Insert(shotKeys.IndexOf("oc"), "nvidia");
            if (GpuVendor.IsAmd) shotKeys.Insert(shotKeys.IndexOf("oc"), "amd");
            if (Laptop.IsLaptop) shotKeys.Insert(shotKeys.IndexOf("oc") + 1, "laptop");
            foreach (var key in shotKeys)
            {
                ShowPage(key);
                Application.DoEvents();
                if (key == "monitor")
                {
                    Util.Wait(4.5);   // дать мониторингу собрать данные (процессы — со второго замера)
                    RefreshMonitor();
                    content.PerformLayout();
                    Application.DoEvents();
                }
                if (key == "home")
                {
                    RunHomeCheck(false);   // итог проверки в карточке, как после запуска
                    var animStart = DateTime.Now;
                    bool midShot = false;
                    while (checkWorker != null)   // дождаться конца, пока окно рисует анимацию
                    {
                        Application.DoEvents();
                        System.Threading.Thread.Sleep(20);
                        if (!midShot && (DateTime.Now - animStart).TotalSeconds > 1.2) { midShot = true; Snap(this, Path.Combine(dir, "home-check-running.png")); }
                    }
                    Snap(this, Path.Combine(dir, "home-check-done.png"));
                    Util.Wait(2.5);
                    for (int i = 0; i < 100 && hubSlowBusy; i++) Util.Wait(0.1);
                    RefreshHubLive();
                    Application.DoEvents();
                }
                if (key == "vr")
                {
                    Util.Wait(0.3);
                    for (int i = 0; i < 100 && vrDetecting; i++) Util.Wait(0.1);
                    content.PerformLayout();
                    Application.DoEvents();
                }
                Snap(this, Path.Combine(dir, "page-" + key + ".png"));
                if (key == "profiles" || key == "monitor" || key == "settings")
                {
                    var log = new StringBuilder();
                    log.AppendLine(key + ": vscroll=" + stack.VerticalScroll.Visible + " min=" + stack.AutoScrollMinSize + " client=" + stack.ClientSize + " pos=" + stack.AutoScrollPosition + " firstTop=" + stack.Controls[0].Top);
                    // «Настройки» — до самого низа (там «О программе»), остальные — на 700
                    stack.AutoScrollPosition = new Point(0, key == "settings" ? 100000 : Ui.Px(700));
                    log.AppendLine("  after set: pos=" + stack.AutoScrollPosition + " firstTop=" + stack.Controls[0].Top);
                    content.PerformLayout();
                    Application.DoEvents();
                    log.AppendLine("  after relayout: pos=" + stack.AutoScrollPosition + " firstTop=" + stack.Controls[0].Top);
                    File.AppendAllText(Path.Combine(dir, "scroll.txt"), log.ToString());
                    Snap(this, Path.Combine(dir, "page-" + key + "-scrolled.png"));
                    stack.AutoScrollPosition = Point.Empty;
                }
                // «Настройки» → «Оформление»: прокрутка к разделу, чтобы видеть палитру и ползунки
                if (key == "settings" && styleSeg != null)
                {
                    int sy = 0;
                    for (Control c = styleSeg; c != null && c != stack; c = c.Parent) sy += c.Top;
                    stack.AutoScrollPosition = new Point(0, Math.Max(0, sy - Ui.Px(60)));
                    content.PerformLayout();
                    Application.DoEvents();
                    Snap(this, Path.Combine(dir, "page-settings-look.png"));
                    stack.AutoScrollPosition = Point.Empty;
                }
                // «Датчики» → «В отдельном окне»: снимок окна датчиков
                if (key == "monitor")
                {
                    OpenSensorsWindow();
                    Util.Wait(1.5);
                    Application.DoEvents();
                    if (sensorsWin != null)
                    {
                        Snap(sensorsWin, Path.Combine(dir, "sensors-window.png"));
                        // прокрутили вниз, чтобы увидеть строки процессора и ядра
                        sensorsWin.ScrollSensorsForTest(900);
                        Application.DoEvents();
                        Snap(sensorsWin, Path.Combine(dir, "sensors-window-cores.png"));
                        sensorsWin.ShowTabForTest(0);   // «Видеокарта»: данные читаются в фоне — ждём
                        Util.Wait(2.5);
                        Application.DoEvents();
                        Snap(sensorsWin, Path.Combine(dir, "sensors-window-card.png"));
                        sensorsWin.ShowTabForTest(1);   // обратно на «Датчики», чтобы проверка не запомнила вкладку
                        sensorsWin.Close();
                    }
                    // окно, открытое сразу на «Видеокарте» (как после запоминания вкладки): данные приходят уже после показа
                    using (var live = new SensorsWindow(() => cpuCores) { StartTab = 0, NoSave = true, Size = new Size(560, 340) })
                    {
                        live.Show();
                        Util.Wait(2.5);
                        Application.DoEvents();
                        Snap(live, Path.Combine(dir, "sensors-window-live-card.png"));
                        // прокрутили вкладку «Видеокарта» вниз (как колесом), потом вернулись с другой вкладки
                        live.ScrollCardForTest(60);
                        Application.DoEvents();
                        Snap(live, Path.Combine(dir, "sensors-window-scrolled.png"));
                        live.ShowTabForTest(1);
                        live.ShowTabForTest(0);
                        Application.DoEvents();
                        Snap(live, Path.Combine(dir, "sensors-window-back.png"));
                        live.Close();
                    }
                }
            }
            // бета: строка «Проверка DLSS в игре» в разделе NVIDIA
            if (dlssBetaRow != null && GpuVendor.ShowNvidia)
            {
                bool was = dlssBetaRow.Visible;
                dlssBetaRow.Visible = true;
                ShowPage("nvidia");
                Application.DoEvents();
                Snap(this, Path.Combine(dir, "page-nvidia-beta.png"));
                dlssBetaRow.Visible = was;
            }
            // «Главное» с «Результатом»: подробности проверки, свёрнутый «Результат», пример ошибки
            ShowPage("home");
            ShowLastCheck();
            Application.DoEvents();
            Snap(this, Path.Combine(dir, "page-home-result.png"));
            resultCollapsed = true; UpdateFoldText(); content.PerformLayout();
            Application.DoEvents();
            Snap(this, Path.Combine(dir, "page-home-collapsed.png"));
            WriteLine("Пример ошибки для снимка", "bad");
            Application.DoEvents();
            Snap(this, Path.Combine(dir, "page-home-error.png"));
            ClearOut();
            using (var td = new TuneDialog(Overclock.Read(), OcPresets.For(Nvml.Name), Nvml.Name))
            {
                td.StartPosition = FormStartPosition.Manual;
                td.Location = new Point(-30000, -30000);
                td.Show();
                Application.DoEvents();
                Snap(td, Path.Combine(dir, "tune-dialog.png"));
                td.ShowCpuTab(false);
                Application.DoEvents();
                Snap(td, Path.Combine(dir, "tune-dialog-gpu.png"));
                td.Size = td.MinimumSize;
                Application.DoEvents();
                Snap(td, Path.Combine(dir, "tune-dialog-min-gpu.png"));
                td.ShowCpuTab(true);
                Application.DoEvents();
                Snap(td, Path.Combine(dir, "tune-dialog-min-cpu.png"));
                td.Close();
            }
            // окно «Вручную» на ноутбуке: только процессор, без вентиляторов и разгона видеокарты
            using (var tl = new TuneDialog(null, OcPresets.For(Nvml.Name), Nvml.Name, true))
            {
                tl.StartPosition = FormStartPosition.Manual;
                tl.Location = new Point(-30000, -30000);
                tl.Show();
                Application.DoEvents();
                Snap(tl, Path.Combine(dir, "tune-dialog-laptop.png"));
                tl.Close();
            }
            var pre = OcPresets.For(Nvml.Name);
            using (var bd = new ButtonsDialog("Разогнать автоматически", "RTX 5070 — по отзывам владельцев обычно держат " + pre.Typical + ".\n\n•  «Выше среднего» — …\n•  «Осторожно» — …\n\nНапряжение не меняется.",
                new[] { "Выше среднего (+300 / +2000)", "Осторожно (+200 / +1500)" }, 0))
            {
                bd.StartPosition = FormStartPosition.Manual;
                bd.Location = new Point(-30000, -30000);
                bd.Show();
                Application.DoEvents();
                Snap(bd, Path.Combine(dir, "auto-oc-dialog.png"));
                bd.Close();
            }
            using (var rd = new ReportDialog(Report.Build(rtb.Text)))
            {
                rd.StartPosition = FormStartPosition.Manual;
                rd.Location = new Point(-30000, -30000);
                rd.Show();
                Application.DoEvents();
                Snap(rd, Path.Combine(dir, "report-dialog.png"));
                rd.Close();
            }
            var st = Nv.GetState();
            if (st != null)
            {
                using (var d = new NvidiaDialog(st))
                {
                    d.StartPosition = FormStartPosition.Manual;
                    d.Location = new Point(-30000, -30000);
                    d.Show();
                    Application.DoEvents();
                    Snap(d, Path.Combine(dir, "nvidia-dialog.png"));
                    d.Close();
                }
            }
            // Окно «Отчёт об игре» (пример)
            {
                var demo = new SessionStats();
                for (int k = 0; k < 120; k++)
                {
                    var s = new MonSnapshot { CpuUsage = 48, RamPct = 64, Cores = new double[] { 97, 50, 40 } };
                    s.Gpu = new GpuSample { Ok = true, Temp = 66 + k / 6.0, Util = 70, VramUsedMB = 9800, VramTotalMB = 12288, PowerW = 210 };
                    demo.Add(s, false, k > 100);
                }
                demo.AvgFps = 96; demo.Low1Fps = 61; demo.FpsFrames = 9000;   // пример замера FPS (PresentMon) для снимка окна
                var demoHs = new Headset { Found = true, Name = "Meta Quest 2", Connection = "Steam Link (Wi-Fi)", WiFi = true };
                using (var gw = new GameReportWindow(GameReport.Build("Half-Life: Alyx", "vr", DateTime.Now.AddMinutes(-73), DateTime.Now, demo, demoHs)))
                {
                    gw.StartPosition = FormStartPosition.Manual;
                    gw.Location = new Point(-30000, -30000);
                    gw.Show();
                    Application.DoEvents();
                    Snap(gw, Path.Combine(dir, "game-report.png"));
                    gw.Close();
                }
            }
            // Окна 1.8.12: «Что нового» (сразу и после загрузки с GitHub), свой цвет, конфиденциальность
            using (var nw = new NewsWindow(null, null))
            {
                nw.StartPosition = FormStartPosition.Manual;
                nw.Location = new Point(-30000, -30000);
                nw.Show();
                Application.DoEvents();
                Snap(nw, Path.Combine(dir, "news-window.png"));
                for (int i = 0; i < 150 && !nw.Loaded; i++) Util.Wait(0.1);
                Application.DoEvents();
                Snap(nw, Path.Combine(dir, "news-window-loaded.png"));
                nw.Close();
            }
            using (var cp = new ColorPickerDialog(ColorTranslator.FromHtml("#2EC27E")))
            {
                cp.StartPosition = FormStartPosition.Manual;
                cp.Location = new Point(-30000, -30000);
                cp.Show();
                Application.DoEvents();
                Snap(cp, Path.Combine(dir, "color-picker.png"));
                cp.Close();
            }
            using (var pd = new TextDialog("Конфиденциальность", Privacy.Text, "Открыть на GitHub", Privacy.PageUrl))
            {
                pd.StartPosition = FormStartPosition.Manual;
                pd.Location = new Point(-30000, -30000);
                pd.Show();
                Application.DoEvents();
                Snap(pd, Path.Combine(dir, "privacy-dialog.png"));
                pd.Close();
            }
            // выбор игры для DLSS-мода (стиль «Твои игры»): список подставной, настоящие игры не нужны
            var demoGames = new List<GameInfo>
            {
                new GameInfo { Name = "Half-Life: Alyx", Dir = "", Source = "Steam", IsVr = true, Kind = "vr", Profile = "auto" },
                new GameInfo { Name = "Marvel's Spider-Man 2", Dir = "", Source = "Steam", Kind = "fps", Profile = "auto" },
                new GameInfo { Name = "S.T.A.L.K.E.R. 2: Heart of Chornobyl", Dir = "", Source = "Epic", Kind = "quality", Profile = "auto" },
                new GameInfo { Name = "Zenless Zone Zero", Dir = "", Source = "Steam", Kind = "fps", Profile = "auto" }
            };
            Func<int> pickChosen;
            using (var gp = GamePicker.Build("Установить нашу сборку DLSS", "Выбери одну игру. Программа скачает архив с GitHub, проверит его и скопирует только файлы мода.", demoGames, "Дальше", "Игры не найдены", 520, out pickChosen))
            {
                gp.StartPosition = FormStartPosition.Manual;
                gp.Location = new Point(-30000, -30000);
                gp.Show();
                Application.DoEvents();
                Snap(gp, Path.Combine(dir, "game-picker.png"));
                GamePicker.SelectForTest(gp, 1);
                Application.DoEvents();
                Snap(gp, Path.Combine(dir, "game-picker-selected.png"));
                gp.Close();
            }
            // проверка DLSS-модов: квадратики, две игры отмечены
            Func<List<int>> checkChosen;
            using (var cp = GamePicker.BuildMany("Проверка DLSS-модов в игре", "Отметь игры, которые проверить. Ничего не меняется.", demoGames, "Проверить", "Игры не найдены", 520, out checkChosen))
            {
                cp.StartPosition = FormStartPosition.Manual;
                cp.Location = new Point(-30000, -30000);
                cp.Show();
                Application.DoEvents();
                GamePicker.SelectForTest(cp, 0);
                GamePicker.SelectForTest(cp, 2);
                Application.DoEvents();
                Snap(cp, Path.Combine(dir, "game-picker-check.png"));
                cp.Close();
            }
            // проверка VR: вердикты на выдуманных значениях (для снимка)
            var vrShot = VrHealth.Evaluate(new VrState { HeadsetFound = true, HeadsetName = "Meta Quest 3", WirelessHeadset = true, WifiBand = "2,4 ГГц", OpenXrKnown = false,
                OpenXrPath = "x", PowerHigh = false, GpuLoad = 95, GpuPowerW = 245, GpuLimitW = 250, GpuMaxLimitW = 300, GpuTemp = 70, FreeRamGB = 12 });
            using (var vw = new VrHealthWindow(vrShot))
            {
                vw.StartPosition = FormStartPosition.Manual;
                vw.Location = new Point(-30000, -30000);
                vw.Show();
                Application.DoEvents();
                Snap(vw, Path.Combine(dir, "vr-health.png"));
                vw.Close();
            }
            // журнал изменений: пример с двумя группами (значения для снимка выдуманы)
            var jShot = new List<ChangeJournal.Group>
            {
                new ChangeJournal.Group { Key = "gamemode", Title = "Игровой режим Windows", Lines = new List<ChangeJournal.Line> {
                    new ChangeJournal.Line { Name = "HKCU\\Software\\Microsoft\\GameBar\\AutoGameModeEnabled", Was = "нет (значения не было)", Now = "1" },
                    new ChangeJournal.Line { Name = "HKCU\\Software\\Microsoft\\GameBar\\AllowAutoGameMode", Was = "0", Now = "1" } } },
                new ChangeJournal.Group { Key = "tune", Title = "Разгон и охлаждение", NeedsAdmin = true, Lines = new List<ChangeJournal.Line> {
                    new ChangeJournal.Line { Name = "Разгон видеокарты", Was = "заводские", Now = "ядро +150 МГц, память +800 МГц" },
                    new ChangeJournal.Line { Name = "Режим разгона и охлаждения", Was = "как было до программы", Now = "Турбо" } } }
            };
            using (var jw = new ChangeJournalWindow(jShot))
            {
                jw.StartPosition = FormStartPosition.Manual;
                jw.Location = new Point(-30000, -30000);
                jw.Show();
                Application.DoEvents();
                Snap(jw, Path.Combine(dir, "change-journal.png"));
                jw.Close();
            }
            // окно с карточками для любых пунктов (как «Вернуть как было»): у одного пункта есть пояснение
            var shotItems = new List<PickItem>
            {
                new PickItem("Энергосхема Windows", "", Glyph.Restart, true),
                new PickItem("Автозапуск программ", "нужны права администратора", Glyph.Restart, true),
                new PickItem("Настройки NVIDIA", "", Glyph.Restart, false)
            };
            Func<List<int>> itemsChosen;
            using (var ip = GamePicker.BuildItems("Вернуть как было", "Отметь, что вернуть как было до оптимизации. Неотмеченное останется как сейчас.", shotItems, "Вернуть отмеченное", "accent", "Пусто", 700, false, out itemsChosen))
            {
                ip.StartPosition = FormStartPosition.Manual;
                ip.Location = new Point(-30000, -30000);
                ip.Show();
                Application.DoEvents();
                Snap(ip, Path.Combine(dir, "game-picker-items.png"));
                ip.Close();
            }
            using (var sp = new UpdateSplash(0))
            {
                sp.StartPosition = FormStartPosition.Manual;
                sp.Location = new Point(-30000, -30000);
                sp.Show();
                sp.SetStatus("Скачиваю новую версию…");
                sp.SetProgress(0.42, "12,3 из 29,4 МБ · 5,1 МБ/с");
                Application.DoEvents();
                Snap(sp, Path.Combine(dir, "update-splash.png"));
                sp.Close();
            }
            Close();
        }

        static void Snap(Control c, string path)
        {
            using (var bmp = new Bitmap(c.Width, c.Height))
            {
                c.DrawToBitmap(bmp, new Rectangle(0, 0, c.Width, c.Height));
                bmp.Save(path, ImageFormat.Png);
            }
        }
    }

    // Проверка отката на отдельном тестовом разделе реестра (настоящие настройки не трогаются)
    static class Tests
    {
        public static string Rollback()
        {
            var sb = new StringBuilder();
            int fail = 0;
            Action<bool, string> check = delegate(bool ok, string msg)
            {
                sb.AppendLine((ok ? "PASS  " : "FAIL  ") + msg);
                if (!ok) fail++;
            };
            var log = new StringBuilder();
            Log.Sink = delegate(string t, string k) { log.AppendLine("    [" + k + "] " + t); };

            Backup.OverrideDir = Path.Combine(Path.GetTempPath(), "vropt-cs-test");
            const string K = @"HKCU:\Software\VR-Optimizer-SelfTest";
            try
            {
                try { Directory.Delete(Backup.OverrideDir, true); } catch { }
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\VR-Optimizer-SelfTest", false);
                Reg.Set(K, "A", 5, RegistryValueKind.DWord);

                var b = Backup.Load();
                b.SetReg(K, "A", 1, RegistryValueKind.DWord, "gamemode", "");
                b.SetReg(K, "B", 0, RegistryValueKind.DWord, "dvr", "");
                b.SetReg(K, @"C:\Games\x y\vr.exe", "GpuPreference=2;", RegistryValueKind.String, "gpu", "");
                var b2 = Backup.Load();
                b2.SetReg(K, "A", 1, RegistryValueKind.DWord, "gamemode", "");   // повторное ускорение не портит сохранённое

                check(Reg.GetInt(K, "A") == 1, "A changed to 1");

                // свои схемы питания узнаются по названию, даже если их несколько
                var own = Power.ParseOwnPlans("GUID: 381B4222-F694-41F0-9685-FF5BB260DF2E  (Balanced)\r\nGUID: 79345493-fbf8-456e-b222-f5b0cce09d1a  (VR Optimizer)\r\n" +
                                              "GUID: d06d3ebc-d69d-491f-83c9-63c011c2bea7  (VR Optimizer) *\r\nGUID: e20f8cab-f0f2-40cb-a318-87285f238bce  (VR Optimizer copy)");
                check(own.Count == 2 && own[0] == "79345493-fbf8-456e-b222-f5b0cce09d1a" && own[1] == "d06d3ebc-d69d-491f-83c9-63c011c2bea7", "own power plans found by name (duplicates too)");
                // новые названия (на языке программы) — тоже свои; похожие чужие — нет
                var own2 = Power.ParseOwnPlans("GUID: 11111111-1111-1111-1111-111111111111  (Ігровий оптимізатор)\r\nGUID: 22222222-2222-2222-2222-222222222222  (Game Optimizer) *\r\n" +
                                               "GUID: 33333333-3333-3333-3333-333333333333  (Игровой оптимизатор)\r\nGUID: 44444444-4444-4444-4444-444444444444  (Game Optimizer Pro)");
                check(own2.Count == 3 && !own2.Contains("44444444-4444-4444-4444-444444444444") && Power.IsOwnName(" game optimizer "),
                      "own power plans: old and new names in every language, not look-alikes");
                sb.AppendLine("power plans now: " + string.Join(" | ", Power.AllPlans().Select(p => p.Value + (Power.IsOwnName(p.Value) ? " [own]" : ""))) + " | name for this language: " + Power.PlanName);
                check(Power.IsHigh("e20f8cab-f0f2-40cb-a318-87285f238bce", "Максимальна продуктивність") && !Power.IsHigh("a1841308-3541-4fab-bc81-f71556f20b4a", "Економія енергії"),
                    "high-performance plan recognised by name");
                // ноутбук: марка, пакет для прошивки ASUS, режимы, частота для батареи, файлы игр
                check(Laptop.VendorOf("ASUSTeK COMPUTER INC.", "ROG Strix G614JV") == "asus" && Laptop.VendorOf("LENOVO", "82JW") == "lenovo" &&
                      Laptop.VendorOf("GIGABYTE", "AORUS 15 BKF") == "gigabyte" && Laptop.VendorOf("Micro-Star International Co., Ltd.", "Katana") == "msi" &&
                      Laptop.VendorOf("HP", "OMEN by HP Laptop 16") == "hp" && Laptop.VendorOf("Acer", "Predator PO3-665") == "acer" &&
                      Laptop.VendorOf("Alienware", "m16 R2") == "dell" && Laptop.VendorOf("Notebook", "N85_N87") == "other", "laptop vendors recognised");
                check(BitConverter.ToString(AsusAcpi.Packet(0x53564544, AsusAcpi.BatteryLimit, 80)) == "44-45-56-53-08-00-00-00-57-00-12-00-50-00-00-00", "ASUS packet: DEVS battery limit 80");
                check(AsusAcpi.ModeValue("balance", false) == 0 && AsusAcpi.ModeValue("turbo", false) == 1 && AsusAcpi.ModeValue("quiet", false) == 2 &&
                      AsusAcpi.ModeValue("turbo", true) == 2 && AsusAcpi.ModeValue("quiet", true) == 1 && AsusAcpi.ModeValue("balance", true) == 0, "ASUS mode values (ROG and Vivobook)");
                // папка, куда может писать любая программа: профиль пользователя — да, Windows\System32 — нет
                check(Install.UsersCanWrite(Path.GetTempPath()) && !Install.UsersCanWrite(Environment.SystemDirectory), "user-writable folder detection");
                // безопасность: обновления только с подписью разработчика, майнеры узнаются по имени
                check(UpdateSignature.Required && !UpdateSignature.Verify(new byte[32], "AAAA") && !UpdateSignature.Verify(new byte[32], null) &&
                      !UpdateSignature.Verify(new byte[32], Convert.ToBase64String(new byte[384])), "update signature required, fake signatures rejected");
                check(Checks.MinerNames.Contains("xmrig") && Checks.MinerNames.Contains("t-rex") && Checks.MinerNames.All(n => n == n.ToLowerInvariant()), "miner names");
                check(GpuVendor.Of("NVIDIA GeForce RTX 5070") == "nvidia" && GpuVendor.Of("AMD Radeon RX 7800 XT") == "amd" && GpuVendor.Of("AMD Radeon(TM) 780M Graphics") == "amd" &&
                      GpuVendor.Of("Intel(R) Arc(TM) B580 Graphics") == "intel" && GpuVendor.Of("Microsoft Basic Display Adapter") == "", "GPU vendor by name");
                Func<string, bool, double, GpuInfo> gi = (n, integ, vr) => new GpuInfo { Name = n, Integrated = integ, VramGB = vr, Basic = n.Contains("Basic Display") };
                Func<GpuInfo, string> vend = x => x == null ? "" : GpuVendor.Of(x.Name);
                check(vend(GpuVendor.Pick(new List<GpuInfo> { gi("AMD Radeon 780M Graphics", true, 0.5), gi("NVIDIA GeForce RTX 4060 Laptop GPU", false, 8) })) == "nvidia" &&
                      vend(GpuVendor.Pick(new List<GpuInfo> { gi("Intel(R) UHD Graphics 770", true, 0.1), gi("AMD Radeon RX 7800 XT", false, 16) })) == "amd" &&
                      vend(GpuVendor.Pick(new List<GpuInfo> { gi("AMD Radeon(TM) Graphics", true, 0.5) })) == "amd" &&
                      vend(GpuVendor.Pick(new List<GpuInfo> { gi("AMD Radeon 680M", true, 0.5), gi("Microsoft Basic Display Adapter", false, 0) })) == "amd",
                      "main GPU: discrete wins over built-in (AMD iGPU + NVIDIA → NVIDIA)");
                var d5 = NvTech.Dlss5Installed(new List<GameInfo> { new GameInfo { Name = "Hogwarts Legacy" }, new GameInfo { Name = "NARAKA: BLADEPOINT" },
                                                                    new GameInfo { Name = "Assassin’s Creed Shadows" }, new GameInfo { Name = "Half-Life: Alyx" } });
                check(d5.Count == 3 && !d5.Contains("Half-Life: Alyx"), "DLSS 5 games found among installed: " + string.Join(", ", d5));
                check(NvTech.Generation("NVIDIA GeForce RTX 5070") == 5 && NvTech.Generation("NVIDIA GeForce RTX 4060 Laptop GPU") == 4 &&
                      NvTech.Generation("NVIDIA GeForce RTX 3050") == 3 && NvTech.Generation("NVIDIA GeForce RTX 2080 SUPER") == 2 &&
                      NvTech.Generation("NVIDIA GeForce GTX 1660 Ti") == 1 && NvTech.Generation("AMD Radeon RX 7800 XT") == 0, "NVIDIA generation by name");
                check(AmdGpu.Fsr41("AMD Radeon RX 9070 XT") && AmdGpu.Fsr41("AMD Radeon RX 7800 XT") && AmdGpu.Fsr41("AMD Radeon RX 6700 XT") &&
                      !AmdGpu.Fsr41("AMD Radeon RX 5700 XT") && !AmdGpu.Fsr41("Radeon RX 580 Series") && AmdGpu.Fsr41("AMD Radeon 890M Graphics") &&
                      AmdGpu.Fsr41("AMD Radeon 8060S Graphics") && !AmdGpu.Fsr41("AMD Radeon 780M Graphics") && !AmdGpu.Fsr41("NVIDIA GeForce RTX 5070"), "FSR 4.1 support by GPU");
                check(AmdGpu.Fsr41NeedsNewDriver("AMD Radeon RX 6700 XT", "25.12.1") && AmdGpu.Fsr41NeedsNewDriver("AMD Radeon RX 6700 XT", "26.9.2") &&
                      !AmdGpu.Fsr41NeedsNewDriver("AMD Radeon RX 6700 XT", "26.10.1") && !AmdGpu.Fsr41NeedsNewDriver("AMD Radeon RX 6700 XT", "26.11.1") &&
                      AmdGpu.Fsr41NeedsNewDriver("AMD Radeon RX 7800 XT", "25.1.1") && !AmdGpu.Fsr41NeedsNewDriver("AMD Radeon RX 7800 XT", "26.10.1"), "FSR 4.1 on RX 6000 and RX 7000 needs AMD Software 26.10.1+");
                check(AmdGpu.Generation("AMD Radeon RX 9070 XT") == 4 && AmdGpu.Generation("AMD Radeon RX 7900 XTX") == 3 && AmdGpu.Generation("AMD Radeon RX 7600M XT") == 3 &&
                      AmdGpu.Generation("AMD Radeon RX 6700 XT") == 2 && AmdGpu.Generation("AMD Radeon RX 5700 XT") == 1 && AmdGpu.Generation("Radeon RX 580 Series") == 0 &&
                      AmdGpu.Generation("AMD Radeon 780M Graphics") == 3 && AmdGpu.Generation("AMD Radeon(TM) 680M") == 2 && AmdGpu.Generation("AMD Radeon 8060S Graphics") == 3, "AMD generation by name");
                check(ScreenHz.Pick60(new List<int> { 60, 120, 165 }) == 60 && ScreenHz.Pick60(new List<int> { 48, 144 }) == 48 && ScreenHz.Pick60(new List<int> { 40, 75, 144 }) == 75 &&
                      ScreenHz.Pick60(new List<int>()) == 0, "battery refresh rate pick");
                check(Laptop.IsGameExe("Cyberpunk2077.exe") && Laptop.IsGameExe("eldenring.exe") && !Laptop.IsGameExe("unins000.exe") && !Laptop.IsGameExe("UnityCrashHandler64.exe") &&
                      !Laptop.IsGameExe("EasyAntiCheat_EOS_Setup.exe") && !Laptop.IsGameExe("vc_redist.x64.exe") && !Laptop.IsGameExe("Game_BE.exe") && !Laptop.IsGameExe("CrashReportClient.exe"),
                      "game exe filter");
                string gdir = Path.Combine(Backup.OverrideDir, "game");
                Directory.CreateDirectory(Path.Combine(gdir, @"Binaries\Win64"));
                Directory.CreateDirectory(Path.Combine(gdir, "_CommonRedist"));
                File.WriteAllText(Path.Combine(gdir, @"Binaries\Win64\Game-Win64-Shipping.exe"), "");
                File.WriteAllText(Path.Combine(gdir, "Launcher.exe"), "");
                File.WriteAllText(Path.Combine(gdir, "unins000.exe"), "");
                File.WriteAllText(Path.Combine(gdir, @"_CommonRedist\dxsetup.exe"), "");
                var gex = Laptop.GameExes(gdir).Select(Path.GetFileName).OrderBy(x => x).ToList();
                check(string.Join(",", gex) == "Game-Win64-Shipping.exe,Launcher.exe", "game exes found: " + string.Join(",", gex));

                check(Reg.GetInt(K, "B") == 0, "B created = 0");
                check((Reg.Get(K, @"C:\Games\x y\vr.exe") as string) == "GpuPreference=2;", "exe-path value created");
                check(string.Join(",", Backup.Load().Groups()) == "gamemode,dvr,gpu", "groups: " + string.Join(",", Backup.Load().Groups()));
                check(Convert.ToInt64(Backup.Load().Registry.First(r => r.Name == "A").Value) == 5, "backup keeps original A=5 after second run");

                Actions.Restore(new List<string> { "gamemode" });
                check(Reg.GetInt(K, "A") == 5, "partial restore: A back to 5");
                check(Reg.GetInt(K, "B") == 0, "partial restore: B untouched");
                check(string.Join(",", Backup.Load().Groups()) == "dvr,gpu", "remaining groups: " + string.Join(",", Backup.Load().Groups()));

                Actions.Restore(new List<string> { "dvr", "gpu" });
                using (var k = Reg.OpenRead(K))
                    check(string.Join(",", k.GetValueNames()) == "A", "full restore: only A left (" + string.Join(",", k.GetValueNames()) + ")");
                check(!File.Exists(Backup.FilePath), "backup file removed after everything restored");

                // Автозагрузка: двоичное значение, как StartupApproved
                Reg.Set(K, "Existing", new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                var val = new byte[12];
                val[0] = 3;
                Array.Copy(BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()), 0, val, 4, 8);
                var b3 = Backup.Load();
                b3.SetReg(K, "Existing", val, RegistryValueKind.Binary, "run:Existing", "Автозапуск: Тест1");
                b3.SetReg(K, "New", val, RegistryValueKind.Binary, "run:New", "Автозапуск: Тест2");
                var cur = Reg.Get(K, "Existing") as byte[];
                check(cur != null && cur[0] == 3, "binary disabled (03..)");
                check(Backup.Load().GroupTitle("run:Existing") == "Автозапуск: Тест1", "dynamic group title stored");
                Actions.Restore(new List<string> { "run:Existing", "run:New" });
                var ex = Reg.Get(K, "Existing") as byte[];
                check(ex != null && ex.Length == 12 && ex[0] == 2, "binary restored to original 02.. (12 bytes)");
                check(Reg.Get(K, "New") == null, "new binary value removed");
                check(!File.Exists(Backup.FilePath), "backup removed again");

                // Файл в формате старой версии (PowerShell) читается и откатывается
                Directory.CreateDirectory(Backup.OverrideDir);
                File.WriteAllText(Backup.FilePath,
                    "{\r\n    \"PowerPlanOld\":  null,\r\n    \"PowerPlanNew\":  null,\r\n    \"CopilotRemoved\":  false,\r\n    \"Registry\":  [\r\n" +
                    "        { \"Path\": \"HKCU:\\\\Software\\\\VR-Optimizer-SelfTest\", \"Name\": \"Existing\", \"Existed\": true, \"Value\": [2,0,0,0,0,0,0,0,0,0,0,0], \"Kind\": \"Binary\", \"Group\": \"run:E\", \"Title\": \"t\" },\r\n" +
                    "        { \"Path\": \"HKCU:\\\\Software\\\\VR-Optimizer-SelfTest\", \"Name\": \"A\", \"Existed\": true, \"Value\": 7, \"Kind\": \"DWord\", \"Group\": \"gamemode\", \"Title\": \"\" }\r\n" +
                    "    ],\r\n    \"Nvidia\":  [ ]\r\n}", new UTF8Encoding(false));
                Reg.Set(K, "Existing", new byte[] { 9, 9 }, RegistryValueKind.Binary);
                Reg.Set(K, "A", 1, RegistryValueKind.DWord);
                check(string.Join(",", Backup.Load().Groups()) == "run:E,gamemode", "old PowerShell backup file is read");
                Actions.Restore(null);
                var ex2 = Reg.Get(K, "Existing") as byte[];
                check(ex2 != null && ex2.Length == 12 && ex2[0] == 2 && Reg.GetInt(K, "A") == 7, "old-format backup restored (binary + dword)");
            }
            catch (Exception e) { check(false, "EXCEPTION: " + e); }
            finally
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\VR-Optimizer-SelfTest", false); } catch { }
                try { Directory.Delete(Backup.OverrideDir, true); } catch { }
                Backup.OverrideDir = null;
            }
            sb.AppendLine("FAILED: " + fail);
            if (fail > 0) sb.Append(log);
            return sb.ToString();
        }
    }
}
