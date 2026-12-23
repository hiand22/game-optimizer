using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VrOptimizer
{
    // Установка и удаление программы.
    // Ставим в Program Files: программа работает с правами администратора, и её файл не должен лежать там,
    // куда может писать любая программа без прав (иначе его можно незаметно подменить). Поэтому установщику нужны права администратора.
    static class Install
    {
        public const string AppName = "Игровой оптимизатор";
        const string RealKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer";

        public static string TestRoot;   // самопроверка: всё (ярлыки, запись в реестре) — в отдельное тестовое место

        public static string UninstallKey { get { return TestRoot == null ? RealKey : RealKey + "-SelfTest"; } }
        public const string FolderName = "GameOptimizer";   // папка в Program Files: английское название, как у программы
        public static string DefaultDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), FolderName); }
        }
        // Папка с русским названием в Program Files (версии до 1.8.37): при запуске программа переезжает в DefaultDir
        public static string LegacyPfDir
        {
            get { return TestRoot != null ? Path.Combine(TestRoot, "pf-legacy") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppName); }
        }
        public static bool IsLegacyPfDir(string dir) { return dir != null && SameDir(dir, LegacyPfDir); }
        // Где программа лежала до версии 1.5.1
        public static string LegacyDir
        {
            get { return TestRoot != null ? Path.Combine(TestRoot, "legacy") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName); }
        }

        public static bool SameDir(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        // Папка внутри профиля пользователя — туда может писать любая программа без прав администратора
        public static bool IsUserLocation(string dir)
        {
            try
            {
                string full = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
                string prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\') + "\\";
                return full.StartsWith(prof, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // Может ли в эту папку писать программа без прав администратора: сам пользователь (его профиль), «Пользователи»,
        // «Прошедшие проверку», «Все» или «Интерактивные». Так бывает не только в профиле, но и, например, в D:\Games.
        public static bool UsersCanWrite(string dir)
        {
            try
            {
                var weak = new List<System.Security.Principal.SecurityIdentifier>();
                foreach (var t in new[] { System.Security.Principal.WellKnownSidType.BuiltinUsersSid, System.Security.Principal.WellKnownSidType.AuthenticatedUserSid,
                                          System.Security.Principal.WellKnownSidType.WorldSid, System.Security.Principal.WellKnownSidType.InteractiveSid })
                    weak.Add(new System.Security.Principal.SecurityIdentifier(t, null));
                var me = System.Security.Principal.WindowsIdentity.GetCurrent().User;
                if (me != null && !me.IsWellKnown(System.Security.Principal.WellKnownSidType.LocalSystemSid)) weak.Add(me);
                const System.Security.AccessControl.FileSystemRights write =
                    System.Security.AccessControl.FileSystemRights.WriteData | System.Security.AccessControl.FileSystemRights.AppendData |
                    System.Security.AccessControl.FileSystemRights.Delete | System.Security.AccessControl.FileSystemRights.ChangePermissions |
                    System.Security.AccessControl.FileSystemRights.TakeOwnership;
                var rules = Directory.GetAccessControl(dir).GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier));
                foreach (System.Security.AccessControl.FileSystemAccessRule r in rules)
                {
                    if (r.AccessControlType != System.Security.AccessControl.AccessControlType.Allow) continue;
                    if ((r.PropagationFlags & System.Security.AccessControl.PropagationFlags.InheritOnly) != 0) continue;   // только для вложенных
                    if (!weak.Contains((System.Security.Principal.SecurityIdentifier)r.IdentityReference)) continue;
                    if ((r.FileSystemRights & write) != 0) return true;
                }
                return false;
            }
            catch { return IsUserLocation(dir); }
        }

        // Установленная копия лежит в папке пользователя — предложить переезд в Program Files (один раз)
        public static bool NeedsMove()
        {
            if (TestRoot != null) return false;
            string reg = InstalledDir();
            if (reg == null || !SameDir(reg, Updater.Dir) || !UsersCanWrite(Updater.Dir)) return false;   // профиль пользователя, D:\Games и т. п.
            try { using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey)) if (k != null && Convert.ToInt32(k.GetValue("MoveDeclined", 0)) == 1) return false; }
            catch { }
            return true;
        }

        public static void DeclineMove()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey, true)) if (k != null) k.SetValue("MoveDeclined", 1, RegistryValueKind.DWord); }
            catch { }
        }

        // Переезд в Program Files: копия программы, ярлыки (рабочий стол, «Пуск», панель задач) и запись в «Установленных приложениях»
        public static string MoveToProgramFiles(string to = null)
        {
            return MoveInstall(Updater.Dir, to ?? DefaultDir);
        }

        // Переезд копии из from в to: все файлы и папки программы (models, pawnio), ярлыки и запись в «Установленных приложениях»
        public static string MoveInstall(string from, string to)
        {
            Directory.CreateDirectory(to);
            CopyTree(from, to);
            string newExe = Path.Combine(to, Updater.ExeName), oldExe = Path.Combine(from, Updater.ExeName);
            File.Copy(Application.ExecutablePath, newExe, true);   // exe — тот, что сейчас запущен
            RepointShortcuts(oldExe, newExe, to);
            bool registered;
            using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey, true))
            {
                registered = k != null;
                if (k != null)
                {
                    k.SetValue("DisplayIcon", newExe + ",0");
                    k.SetValue("InstallLocation", to);
                    k.SetValue("UninstallString", "\"" + newExe + "\" --uninstall");
                }
            }
            // программу просто скачали и запустили (без установщика) — после переезда нужны ярлыки и запись
            // в «Установленных приложениях», иначе новую копию не найти и человек будет запускать старую
            if (!registered)
            {
                Register(to, newExe);
                if (!string.Equals(ShortcutTarget(StartLnk), newExe, StringComparison.OrdinalIgnoreCase)) CreateShortcut(StartLnk, newExe, to);
                if (!string.Equals(ShortcutTarget(DesktopLnk), newExe, StringComparison.OrdinalIgnoreCase)) CreateShortcut(DesktopLnk, newExe, to);
            }
            return newExe;
        }

        // Проверка файлов программы: запись вела на удалённую папку — переписать на эту копию
        public static void Reregister(string dir, string exe) { Register(dir, exe); }

        // Запись в «Параметры → Приложения → Установленные приложения»
        static void Register(string dir, string exe)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", AppName);
                k.SetValue("DisplayVersion", BuildInfo.Version);
                k.SetValue("Publisher", Owner);
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                if (!string.IsNullOrEmpty(BuildInfo.UpdateRepo)) k.SetValue("URLInfoAbout", "https://github.com/" + BuildInfo.UpdateRepo);
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        static void RepointShortcuts(string oldExe, string newExe, string dir)
        {
            var lnks = new List<string> { DesktopLnk, StartLnk };
            try
            {
                string pins = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
                if (TestRoot == null && Directory.Exists(pins)) lnks.AddRange(Directory.GetFiles(pins, "*.lnk"));
            }
            catch { }
            foreach (var l in lnks.Distinct(StringComparer.OrdinalIgnoreCase))
                try { if (string.Equals(ShortcutTarget(l), oldExe, StringComparison.OrdinalIgnoreCase)) CreateShortcut(l, newExe, dir); } catch { }
        }

        // Старые копии в корне папки (GameOptimizer.old.exe и т. п.) не переносим: нужна только текущая сборка
        static bool IsOldExe(string rel)
        {
            return rel.IndexOf('\\') < 0 && rel.StartsWith("GameOptimizer", StringComparison.OrdinalIgnoreCase) && rel.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        }

        // Копирует все файлы и папки программы из from в to. true — всё скопировалось без ошибок
        public static bool CopyTree(string from, string to)
        {
            if (!Directory.Exists(from)) return true;
            bool ok = true;
            string root = Path.GetFullPath(from).TrimEnd('\\');
            foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetFullPath(f).Substring(root.Length + 1);
                if (IsOldExe(rel)) continue;
                try
                {
                    string dst = Path.Combine(to, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(f, dst, true);
                }
                catch { ok = false; }
            }
            return ok;
        }

        // Всё из from лежит в to с тем же размером — тогда старую папку можно убрать
        public static bool CopiedAll(string from, string to)
        {
            if (!Directory.Exists(from)) return true;
            string root = Path.GetFullPath(from).TrimEnd('\\');
            foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetFullPath(f).Substring(root.Length + 1);
                if (IsOldExe(rel)) continue;
                string dst = Path.Combine(to, rel);
                if (!File.Exists(dst) || new FileInfo(dst).Length != new FileInfo(f).Length) return false;
            }
            return true;
        }

        // Программа работает из старой папки с русским названием — переехать в папку GameOptimizer
        public static bool NeedsFolderMove()
        {
            return TestRoot == null && SameDir(Updater.Dir, LegacyPfDir) && !SameDir(DefaultDir, Updater.Dir);
        }

        // После переезда: убрать старую копию (папка пользователя или старое название в Program Files), когда она уже закрыта
        public static void CleanupLegacy()
        {
            try
            {
                string reg = InstalledDir();
                if (reg == null) return;
                string legacy = LegacyDir;
                if (!SameDir(reg, legacy) && !SameDir(Updater.Dir, legacy) && Directory.Exists(legacy))
                {
                    foreach (var f in Directory.GetFiles(legacy, "GameOptimizer*.exe")) { try { File.Delete(f); } catch { } }
                    if (!Directory.EnumerateFileSystemEntries(legacy).Any()) Directory.Delete(legacy);
                }
                // старое название в Program Files: удаляем, только если каждый файл уже лежит в новой папке
                string pf = LegacyPfDir;
                if (!SameDir(reg, pf) && !SameDir(Updater.Dir, pf) && Directory.Exists(pf) && CopiedAll(pf, reg))
                    Directory.Delete(pf, true);
            }
            catch { }
        }
        public static string DesktopLnk
        {
            get { return Path.Combine(TestRoot != null ? Path.Combine(TestRoot, "desktop") : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"); }
        }
        public static string StartLnk
        {
            get { return Path.Combine(TestRoot != null ? Path.Combine(TestRoot, "start") : Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"); }
        }

        static string Owner { get { var r = BuildInfo.UpdateRepo ?? ""; int i = r.IndexOf('/'); return i > 0 ? r.Substring(0, i) : AppName; } }

        public static string InstalledVersion()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey)) return k == null ? null : k.GetValue("DisplayVersion") as string; }
            catch { return null; }
        }

        public static string InstalledDir()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey)) return k == null ? null : k.GetValue("InstallLocation") as string; }
            catch { return null; }
        }

        // ---------- ярлыки (через стандартный объект Windows WScript.Shell)
        static object Com(object o, string name, BindingFlags kind, params object[] args)
        {
            return o.GetType().InvokeMember(name, kind, null, o, args);
        }

        public static void CreateShortcut(string lnk, string target, string dir)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnk));
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            try
            {
                object sc = Com(shell, "CreateShortcut", BindingFlags.InvokeMethod, lnk);
                Com(sc, "TargetPath", BindingFlags.SetProperty, target);
                Com(sc, "WorkingDirectory", BindingFlags.SetProperty, dir);
                Com(sc, "IconLocation", BindingFlags.SetProperty, target + ",0");
                Com(sc, "Description", BindingFlags.SetProperty, "Игровой оптимизатор: ускорение ПК для игр и VR");
                Com(sc, "Save", BindingFlags.InvokeMethod);
                Marshal.ReleaseComObject(sc);
            }
            finally { Marshal.ReleaseComObject(shell); }
        }

        public static string ShortcutTarget(string lnk)
        {
            if (!File.Exists(lnk)) return null;
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            try
            {
                object sc = Com(shell, "CreateShortcut", BindingFlags.InvokeMethod, lnk);
                string t = Com(sc, "TargetPath", BindingFlags.GetProperty) as string;
                Marshal.ReleaseComObject(sc);
                return t;
            }
            catch { return null; }
            finally { Marshal.ReleaseComObject(shell); }
        }

        // ---------- установка
        // Причина, почему PawnIO не поставился (null — всё хорошо или не ставили). Программа от этого не падает.
        public static string LastPawnIoError;

        public static string Run(string dir, bool desktop, Action<string, double> progress, bool pawnIo = false)
        {
            LastPawnIoError = null;
            progress("Подготовка…", 0.05);
            string oldDir = InstalledDir();
            Directory.CreateDirectory(dir);
            string exe = Path.Combine(dir, Updater.ExeName);

            // Если установленная программа сейчас открыта — её файл переименовываем (Windows это разрешает),
            // при следующем запуске она сама удалит старую копию
            if (File.Exists(exe))
            {
                try { File.Delete(exe); }
                catch
                {
                    int n = 1;
                    string old;
                    do { old = Path.Combine(dir, n == 1 ? "GameOptimizer.old.exe" : "GameOptimizer.old" + n + ".exe"); n++; } while (File.Exists(old));
                    File.Move(exe, old);
                }
            }

            progress("Копирую программу…", 0.25);
            using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(Updater.ExeName))
            {
                if (res == null) throw new InvalidOperationException("внутри установщика нет программы — скачай установщик заново");
                using (var f = File.Create(exe)) res.CopyTo(f);
            }

            // старая копия в Program Files с русским названием: переносим её папки (models, pawnio); саму старую папку уберёт программа при запуске
            if (oldDir != null && IsLegacyPfDir(oldDir) && !SameDir(oldDir, dir)) CopyTree(oldDir, dir);
            progress("Создаю ярлыки…", 0.6);
            CreateShortcut(StartLnk, exe, dir);
            if (desktop) CreateShortcut(DesktopLnk, exe, dir);

            progress("Добавляю в «Установленные приложения»…", 0.8);
            Register(dir, exe);

            // Переезд из старой папки: ярлыки на панели задач — на новое место, старую копию — удалить (если не открыта)
            if (oldDir != null && !SameDir(oldDir, dir))
            {
                progress("Убираю старую копию…", 0.9);
                RepointShortcuts(Path.Combine(oldDir, Updater.ExeName), exe, dir);
                if (IsUserLocation(oldDir))
                    try
                    {
                        foreach (var f in Directory.GetFiles(oldDir, "GameOptimizer*.exe")) { try { File.Delete(f); } catch { } }
                        if (!Directory.EnumerateFileSystemEntries(oldDir).Any()) Directory.Delete(oldDir);
                    }
                    catch { }
            }
            if (pawnIo)
            {
                progress("Ставлю драйвер PawnIO для температуры процессора…", 0.93);
                LastPawnIoError = PawnIoInstaller.Install(dir, s => progress(s, 0.95));
            }
            progress("Готово!", 1);
            return exe;
        }

        // После автообновления — обновить номер версии в «Установленных приложениях»
        public static void SyncRegisteredVersion()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey, true))
                {
                    if (k == null) return;
                    var loc = k.GetValue("InstallLocation") as string;
                    if (string.IsNullOrEmpty(loc)) return;
                    if (!string.Equals(Path.GetFullPath(loc).TrimEnd('\\'), Path.GetFullPath(Updater.Dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
                    if ((k.GetValue("DisplayVersion") as string) == BuildInfo.Version) return;
                    k.SetValue("DisplayVersion", BuildInfo.Version);
                    k.SetValue("EstimatedSize", (int)(new FileInfo(Application.ExecutablePath).Length / 1024), RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        // ---------- удаление (запускается из «Установленных приложений»: GameOptimizer.exe --uninstall)
        public static void UninstallInteractive()
        {
            // Окно показывает, что будет удалено и что останется; галочка — оставить историю игр и отчёты
            bool keepHistory;
            using (var form = new UninstallForm(Path.GetDirectoryName(Application.ExecutablePath)))
            {
                if (form.ShowDialog() != DialogResult.OK) return;
                keepHistory = form.KeepHistory;
            }
            string note = UninstallCore(Application.ExecutablePath, true, keepHistory);
            MessageBox.Show(Lang.T("«Игровой оптимизатор» удалён.") + Lang.T(note), Lang.T(AppName), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Возвращает примечание для человека (пусто — всё хорошо)
        public static string UninstallCore(string exe, bool restoreSettings, bool keepHistory = false)
        {
            string note = "";
            string dir = Path.GetDirectoryName(exe);
            Profiles.Shutdown();

            if (restoreSettings && !Backup.Load().IsEmpty)
            {
                var old = Log.Sink;
                Log.Sink = null;
                try { Actions.Restore(null); } catch { }
                Log.Sink = old;
                if (!Backup.Load().IsEmpty) note = "\n\nЧасть настроек вернуть не удалось (нужны права администратора). Их можно вернуть вручную — список в файле backup.json в папке %LOCALAPPDATA%\\VR-Optimizer.";
            }
            try { Autostart.Disable(); } catch { }   // запуск вместе с Windows — убрать
            if (restoreSettings)
            {
                Laptop.Uninstall();   // ASUS: батарея снова заряжается до 100 %
                if (!keepHistory)
                {
                    try { File.Delete(GameHistory.FilePath); } catch { }
                    try { File.Delete(Path.Combine(Backup.DirPath, "profiles.json")); } catch { }
                    try { if (Backup.Load().IsEmpty && Directory.Exists(Backup.DirPath) && !Directory.EnumerateFileSystemEntries(Backup.DirPath).Any()) Directory.Delete(Backup.DirPath); } catch { }
                }
            }

            // Ярлыки — только наши (те, что ведут на эту программу)
            foreach (var lnk in new[] { DesktopLnk, StartLnk })
            {
                try { if (string.Equals(ShortcutTarget(lnk), exe, StringComparison.OrdinalIgnoreCase)) File.Delete(lnk); } catch { }
            }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }

            // Файлы: только GameOptimizer*.exe, а папку — только если она осталась пустой
            if (string.Equals(Path.GetFullPath(exe), Path.GetFullPath(Application.ExecutablePath), StringComparison.OrdinalIgnoreCase))
            {
                // удаляем сами себя: после выхода программы
                string cmd = "/c ping 127.0.0.1 -n 3 > nul & del /f /q \"" + Path.Combine(dir, "GameOptimizer*.exe") + "\" & rmdir \"" + dir + "\"";
                var psi = new ProcessStartInfo(Util.SysPath("cmd.exe"), cmd) { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Environment.SystemDirectory };
                Process.Start(psi);
            }
            else
            {
                foreach (var f in Directory.GetFiles(dir, "GameOptimizer*.exe")) { try { File.Delete(f); } catch { } }
                try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
            }
            return note;
        }
    }

    // Окно установщика (GameOptimizer-Setup.exe)
    class SetupForm : Form
    {
        string dir;
        readonly TextLabel pathLabel, statusLabel, noteLabel;
        readonly ToggleSwitch tgDesktop, tgLaunch, tgPawnIo;
        readonly CheckBox chkPrivacy;   // политика конфиденциальности: без галочки «Установить» недоступна
        readonly ProgressLine progress;
        readonly RoundButton btnMain, btnCancel, btnChange;
        string installedExe;
        bool done, busy, appRunning, moving;

        public SetupForm()
        {
            Text = Lang.T("Установка: " + Install.AppName);
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            ClientSize = new Size(Ui.Px(600), Ui.Px(520));
            Icon appIcon = null;
            try { appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); Icon = appIcon; } catch { }
            Load += delegate { Native.DarkTitle(Handle); };

            string reg = Install.InstalledDir();
            moving = reg != null && (Install.IsUserLocation(reg) || Install.IsLegacyPfDir(reg));   // старая установка в папке пользователя или с русским названием — переезжаем в GameOptimizer
            dir = reg != null && !moving ? reg : Install.DefaultDir;
            int pad = Ui.Px(28), w = ClientSize.Width - pad * 2;

            if (appIcon != null)
                Controls.Add(new PictureBox { Image = new Icon(appIcon, Ui.Px(48), Ui.Px(48)).ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(pad, Ui.Px(26), Ui.Px(52), Ui.Px(52)) });
            Controls.Add(new Label { Text = Lang.T(Install.AppName), Font = Theme.Title, ForeColor = Theme.Text, AutoSize = true, Location = new Point(pad + Ui.Px(66), Ui.Px(24)), BackColor = Theme.Bg });
            Controls.Add(new Label { Text = Lang.T("Версия " + BuildInfo.Version + " · установка"), Font = Theme.Small, ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(pad + Ui.Px(68), Ui.Px(62)), BackColor = Theme.Bg });

            var desc = new TextLabel
            {
                Text = "Ускорение ПК для игр и VR: проверка компьютера, мониторинг, профили игр, настройки NVIDIA и разгон. Всё, что программа меняет, можно вернуть.",
                Font = Theme.Body, ForeColor = Theme.TextSecondary, AutoSize = true, MaximumSize = new Size(w, 0), Location = new Point(pad, Ui.Px(100)), BackColor = Theme.Bg
            };
            Controls.Add(desc);

            string installed = Install.InstalledVersion();
            appRunning = Process.GetProcessesByName("GameOptimizer").Length > 0;
            string note = installed != null ? "Уже установлена версия " + installed + " — установщик заменит её на " + BuildInfo.Version + ". Настройки сохранятся." : "";
            if (moving && Install.IsLegacyPfDir(reg)) note += " Папка программы станет GameOptimizer — ярлыки обновятся сами, настройки сохранятся.";
            else if (moving) note += " Программа переедет в Program Files — там её файл нельзя подменить без прав администратора. Ярлыки обновятся сами.";
            if (appRunning) note = (note + (moving ? " Программа сейчас открыта — после установки закрой её и открой снова из меню «Пуск»."
                                                   : " Программа сейчас открыта — после установки она сама предложит перезапуститься в новую версию.")).Trim();
            noteLabel = new TextLabel
            {
                Text = note,
                Font = Theme.Small, ForeColor = Theme.Accent, AutoSize = true, MaximumSize = new Size(w, 0), Location = new Point(pad, Ui.Px(152)), BackColor = Theme.Bg
            };
            Controls.Add(noteLabel);

            // папка установки
            var folder = new Card { Bounds = new Rectangle(pad, Ui.Px(178), w, Ui.Px(74)) };
            folder.Controls.Add(new Label { Text = Lang.T("Папка установки"), Font = Theme.Body, ForeColor = Theme.Text, AutoSize = true, Location = new Point(Ui.Px(18), Ui.Px(14)), BackColor = Theme.Card });
            pathLabel = new TextLabel { Text = dir, Font = Theme.Small, ForeColor = Theme.TextDim, AutoSize = false, Bounds = new Rectangle(Ui.Px(18), Ui.Px(40), w - Ui.Px(170), Ui.Px(20)), BackColor = Theme.Card };
            folder.Controls.Add(pathLabel);
            btnChange = new RoundButton { Accent = false, Text = "Изменить…", Bounds = new Rectangle(w - Ui.Px(140), Ui.Px(20), Ui.Px(122), Ui.Px(34)) };
            btnChange.Click += delegate { ChooseFolder(); };
            folder.Controls.Add(btnChange);
            Controls.Add(folder);

            tgDesktop = new ToggleSwitch { Checked = true };
            tgLaunch = new ToggleSwitch { Checked = true };
            tgPawnIo = new ToggleSwitch { Checked = false };   // по умолчанию не ставим: это драйвер ядра
            var stack = new StackPanel { Bounds = new Rectangle(pad, Ui.Px(260), w, Ui.Px(150)) };
            stack.Controls.Add(new SettingRow(Glyph.Display, "Ярлык на рабочем столе", "Ярлык в меню «Пуск» создаётся всегда", tgDesktop));
            stack.Controls.Add(new SettingRow(Glyph.Power, "Запустить после установки", "Программа попросит права администратора — они нужны для её настроек", tgLaunch));
            // PawnIO нужен только для температуры процессора Intel: на других процессорах пункт не показываем
            if (Checks.IsIntelCpu(CpuInfo.Name))
                stack.Controls.Add(new SettingRow(Glyph.Chart, "Температура процессора Intel",
                    "Ставит драйвер PawnIO и модуль с официальных страниц GitHub; файлы проверяются по контрольной сумме. Нужен интернет. Без галочки не ставится.", tgPawnIo));
            stack.Height = stack.Measure(w);
            Controls.Add(stack);

            // конфиденциальность: текст целиком здесь же; установить можно, только отметив, что прочитал(а)
            int py = stack.Bottom + Ui.Px(12);
            Controls.Add(new Label { Text = Lang.T("Конфиденциальность"), Font = Theme.Semibold, ForeColor = Theme.Text, AutoSize = true, Location = new Point(pad, py), BackColor = Theme.Bg });
            var pcard = new Card { Bounds = new Rectangle(pad, py + Ui.Px(28), w, Ui.Px(150)), Padding = new Padding(Ui.Px(14), Ui.Px(10), Ui.Px(4), Ui.Px(10)) };
            pcard.Controls.Add(new ScrollText(Privacy.Text, Theme.Small, Theme.TextSecondary, Theme.Card) { Dock = DockStyle.Fill });
            Controls.Add(pcard);
            chkPrivacy = new CheckBox
            {
                Text = Lang.T("Я прочитал(а) политику конфиденциальности и согласен(на) с ней"), Checked = Privacy.Accepted,
                ForeColor = Theme.Text, BackColor = Theme.Bg, AutoSize = true, Font = Theme.Body, Location = new Point(pad, pcard.Bottom + Ui.Px(10))
            };
            Controls.Add(chkPrivacy);
            int shift = chkPrivacy.Bottom + Ui.Px(14) - Ui.Px(424);   // всё ниже (полоска, статус, кнопки) — под галочку

            progress = new ProgressLine { Bounds = new Rectangle(pad, Ui.Px(424), w, Ui.Px(4)), Visible = false };
            Controls.Add(progress);
            statusLabel = new TextLabel { Text = "", Font = Theme.Small, ForeColor = Theme.TextDim, AutoSize = false, Bounds = new Rectangle(pad, Ui.Px(438), w, Ui.Px(20)), BackColor = Theme.Bg };
            Controls.Add(statusLabel);

            btnCancel = new RoundButton { Accent = false, Text = "Отмена", Bounds = new Rectangle(ClientSize.Width - pad - Ui.Px(120), Ui.Px(466), Ui.Px(120), Ui.Px(36)) };
            btnMain = new RoundButton { Accent = true, Text = installed != null ? "Обновить" : "Установить", Bounds = new Rectangle(ClientSize.Width - pad - Ui.Px(120) - Ui.Px(8) - Ui.Px(170), Ui.Px(466), Ui.Px(170), Ui.Px(36)) };
            btnCancel.Click += delegate { if (!busy) Close(); };
            btnMain.Click += delegate { if (done) LaunchAndClose(); else StartInstall(); };
            Controls.Add(btnMain);
            Controls.Add(btnCancel);
            AcceptButton = btnMain;
            if (shift > 0)
            {
                foreach (var c in new Control[] { progress, statusLabel, btnMain, btnCancel }) c.Top += shift;
                ClientSize = new Size(ClientSize.Width, ClientSize.Height + shift);
            }
            btnMain.Enabled = chkPrivacy.Checked;
            chkPrivacy.CheckedChanged += delegate { if (!busy && !done) btnMain.Enabled = chkPrivacy.Checked; };

            // длинная надпись (например, про переезд) — сдвигаем всё ниже и растягиваем окно, чтобы ничего не наезжало
            int noteH = string.IsNullOrEmpty(note) ? 0 : noteLabel.GetPreferredSize(new Size(w, 0)).Height;
            int extra = Math.Max(0, noteLabel.Top + noteH + Ui.Px(10) - Ui.Px(178));
            if (extra > 0)
            {
                foreach (Control c in Controls) if (c.Top >= Ui.Px(178)) c.Top += extra;
                ClientSize = new Size(ClientSize.Width, ClientSize.Height + extra);
            }
            // невысокий экран ноутбука: окно должно влезть целиком — уменьшаем окошко с текстом (прокрутка в нём есть)
            int over = Height - Screen.PrimaryScreen.WorkingArea.Height + Ui.Px(20);
            if (over > 0)
            {
                int cut = Math.Min(over, pcard.Height - Ui.Px(64));
                pcard.Height -= cut;
                foreach (Control c in Controls) if (c.Top > pcard.Top) c.Top -= cut;
                ClientSize = new Size(ClientSize.Width, ClientSize.Height - cut);
            }
        }

        void ChooseFolder()
        {
            using (var fb = new FolderBrowserDialog { Description = "Куда установить «" + Install.AppName + "»?", SelectedPath = Path.GetDirectoryName(dir) })
            {
                if (fb.ShowDialog(this) != DialogResult.OK) return;
                string p = fb.SelectedPath;
                if (!p.TrimEnd('\\').EndsWith(Install.AppName, StringComparison.OrdinalIgnoreCase)) p = Path.Combine(p, Install.AppName);
                dir = p;
                pathLabel.Text = dir;
                pathLabel.Invalidate();
            }
        }

        void SetStatus(string text, double value)
        {
            if (InvokeRequired) { try { BeginInvoke(new Action<string, double>(SetStatus), text, value); } catch { } return; }
            statusLabel.Text = text;
            statusLabel.Invalidate();
            progress.Value = value;
        }

        void StartInstall()
        {
            if (!chkPrivacy.Checked) return;
            Privacy.Accept();
            busy = true;
            btnMain.Enabled = btnCancel.Enabled = btnChange.Enabled = tgDesktop.Enabled = tgLaunch.Enabled = tgPawnIo.Enabled = chkPrivacy.Enabled = false;
            progress.Visible = true;
            bool desktop = tgDesktop.Checked;
            bool pawnIo = tgPawnIo.Checked;
            string target = dir;
            var t = new Thread(delegate ()
            {
                try
                {
                    string exe = Install.Run(target, desktop, SetStatus, pawnIo);
                    BeginInvoke(new Action(delegate { Finished(exe, null); }));
                }
                catch (Exception ex) { BeginInvoke(new Action(delegate { Finished(null, ex.Message); })); }
            });
            t.IsBackground = true;
            t.Start();
        }

        void Finished(string exe, string error)
        {
            busy = false;
            btnCancel.Enabled = true;
            if (error != null)
            {
                SetStatus("Не получилось установить: " + error, 0);
                statusLabel.ForeColor = Ui.Hex("#FF99A4");
                btnMain.Enabled = btnChange.Enabled = tgDesktop.Enabled = tgLaunch.Enabled = tgPawnIo.Enabled = chkPrivacy.Enabled = true;
                return;
            }
            installedExe = exe;
            done = true;
            statusLabel.ForeColor = Ui.Hex("#6CCB5F");
            if (appRunning)
            {
                // вторую копию не запускаем: открытая программа сама предложит перезапуститься
                SetStatus(moving ? "Готово! Закрой открытую программу и открой её снова из меню «Пуск» — теперь она в Program Files."
                                 : "Готово! В открытой программе слева появится «Вышла новая версия» — нажми «Обновить сейчас».", 1);
                btnMain.Visible = false;
                btnCancel.Text = "Закрыть";
                btnCancel.Invalidate();
                return;
            }
            SetStatus("Готово! «" + Install.AppName + "» установлен. Его можно найти в меню «Пуск».", 1);
            if (Install.LastPawnIoError != null)   // программа установилась, а драйвер температуры — нет: сказать честно
                SetStatus(Lang.F("Программа установлена, но PawnIO не поставился: {0}. Температура процессора пока не будет показываться.", Install.LastPawnIoError), 1);
            if (tgLaunch.Checked) { LaunchAndClose(); return; }
            btnMain.Text = "Запустить";
            btnMain.Enabled = true;
            btnCancel.Text = "Закрыть";
            btnMain.Invalidate(); btnCancel.Invalidate();
        }

        void LaunchAndClose()
        {
            try { Process.Start(new ProcessStartInfo(installedExe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(installedExe) }); } catch { }
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy) e.Cancel = true;
            base.OnFormClosing(e);
        }

        public void Snap(string file)
        {
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-30000, -30000);
            Show();
            Application.DoEvents();
            using (var bmp = new Bitmap(Width, Height))
            {
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                bmp.Save(file, ImageFormat.Png);
            }
            Close();
        }
    }

    static class SetupProgram
    {
        [STAThread]
        static int Main(string[] args)
        {
            Native.HardenDllSearch();
            Lang.Load();
            int li = Array.IndexOf(args, "--lang");
            if (li >= 0 && li + 1 < args.Length && Lang.Codes.Contains(args[li + 1])) Lang.Code = args[li + 1];
            try { Native.SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Ui.InitScale();
            Theme.Init();

            // Самопроверка: установить в тестовую папку, проверить, удалить (настоящие ярлыки и реестр не трогаются)
            if (args.Length >= 3 && args[0] == "--selftest")
            {
                var log = new StringBuilder();
                try
                {
                    Install.TestRoot = args[1];
                    string dir = Path.Combine(args[1], "app");
                    string exe = Install.Run(dir, true, delegate(string s, double v) { log.AppendLine("  progress " + v.ToString("0.00") + " " + s); });
                    log.AppendLine("installed exe: " + File.Exists(exe) + " size=" + new FileInfo(exe).Length + " version=" + FileVersionInfo.GetVersionInfo(exe).ProductVersion);
                    log.AppendLine("start shortcut -> " + Install.ShortcutTarget(Install.StartLnk));
                    log.AppendLine("desktop shortcut -> " + Install.ShortcutTarget(Install.DesktopLnk));
                    using (var k = Registry.CurrentUser.OpenSubKey(Install.UninstallKey))
                        log.AppendLine("registry: " + (k == null ? "MISSING" : string.Join(" | ", k.GetValueNames().Select(n => n + "=" + k.GetValue(n)))));
                    log.AppendLine("installed version (read back): " + Install.InstalledVersion());
                    // повторная установка поверх (обновление)
                    Install.Run(dir, false, delegate { });
                    log.AppendLine("reinstall ok: " + File.Exists(exe));
                    Install.UninstallCore(exe, false);
                    log.AppendLine("after uninstall: exe=" + File.Exists(exe) + " dir=" + Directory.Exists(dir) + " startLnk=" + File.Exists(Install.StartLnk) + " desktopLnk=" + File.Exists(Install.DesktopLnk));
                    using (var k = Registry.CurrentUser.OpenSubKey(Install.UninstallKey)) log.AppendLine("registry after uninstall: " + (k == null ? "removed" : "STILL THERE"));
                }
                catch (Exception ex) { log.AppendLine("EXCEPTION " + ex); }
                File.WriteAllText(args[2], log.ToString(), new UTF8Encoding(true));
                return 0;
            }
            if (args.Length >= 2 && args[0] == "--screenshot")
            {
                using (var f = new SetupForm()) f.Snap(args[1]);
                return 0;
            }

            // Ставим в Program Files — нужны права администратора
            if (!Util.IsAdmin())
            {
                try { Process.Start(new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = true, Verb = "runas" }); }
                catch
                {
                    MessageBox.Show(Lang.T("Без прав администратора установить нельзя: программа ставится в Program Files, чтобы её файл нельзя было подменить.\n\nЗапусти установщик ещё раз и нажми «Да»."),
                        "Установка: " + Install.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return 0;
            }

            using (var f = new SetupForm()) Application.Run(f);
            return 0;
        }
    }
}
