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
using System.Text.RegularExpressions;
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

        // У каждой самопроверки своя запись: несколько проверок могут идти одновременно
        public static string UninstallKey { get { return TestRoot == null ? RealKey : RealKey + "-SelfTest-" + Process.GetCurrentProcess().Id; } }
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

        // Переезд копии из from в to: программа и модели человека, ярлыки и запись в «Установленных приложениях»
        public static string MoveInstall(string from, string to)
        {
            Directory.CreateDirectory(to);
            CopyTree(from, to, Belongings(from));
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
                k.SetValue("Publisher", BuildInfo.Company);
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

        // Что из папки from переезжает вместе с программой (пути от неё); null — всё: старая папка в Program Files целиком своя.
        // Из любой другой папки берём только модели, которые программа показывает: её часто запускают прямо из «Загрузок»
        // или с рабочего стола, и остальные файлы там чужие. Свои остальные файлы программа достаёт из себя сама
        static List<string> Belongings(string from) { return IsLegacyPfDir(from) ? null : ModelFiles.FilesOf(from); }

        // Копирует файлы программы из from в to: only — пути от from, null — вся папка. true — всё скопировалось без ошибок
        public static bool CopyTree(string from, string to, List<string> only = null)
        {
            if (!Directory.Exists(from)) return true;
            bool ok = true;
            string root = Path.GetFullPath(from).TrimEnd('\\');
            foreach (var rel in only ?? Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => f.Substring(root.Length + 1)).ToList())
            {
                if (IsOldExe(rel)) continue;
                try
                {
                    string dst = Path.Combine(to, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(Path.Combine(root, rel), dst, true);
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

        public static string InstalledVersion()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey)) return k == null ? null : k.GetValue("DisplayVersion") as string; }
            catch { return null; }
        }

        // Версия самого установленного файла. Номер в «Установленных приложениях» отстаёт, если программу заменили, а открыть ещё не успели
        public static string InstalledFileVersion()
        {
            try
            {
                string exe = Path.Combine(InstalledDir() ?? "", Updater.ExeName);
                string pv = File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "" : "";
                int plus = pv.IndexOf('+');
                return plus > 0 ? pv.Substring(0, plus) : null;
            }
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
                Com(sc, "Description", BindingFlags.SetProperty, Lang.T("Игровой оптимизатор: ускорение ПК для игр и VR"));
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
        // Шаги по порядку. Старая копия и драйвер — только если до них дойдёт дело
        public static string[] Steps(string oldDir, string dir, bool driver)
        {
            var l = new List<string> { "Копирую программу", "Создаю ярлыки", "Добавляю в «Установленные приложения»" };
            if (oldDir != null && !SameDir(oldDir, dir)) l.Add("Убираю старую копию");
            if (driver) l.Add("Ставлю драйвер PawnIO");
            return l.ToArray();
        }

        // Ставит программу в dir. step — какой по счёту шаг из Steps начался (-1 — текущий закончился с ошибкой), say — подробность шага.
        // Возвращает, почему не поставился драйвер PawnIO (null — всё хорошо или его не просили): программа работает и без него
        public static string Run(string dir, bool desktop, bool driver, Action<int> step, Action<string> say)
        {
            int n = 0;
            string oldDir = InstalledDir(), exe = Path.Combine(dir, Updater.ExeName);
            if (oldDir != null && SameDir(oldDir, dir)) oldDir = null;   // ставим на то же место
            step(n++);
            Directory.CreateDirectory(dir);
            PutProgram(exe);
            // прежняя копия лежала в другой папке: забираем из неё модели человека
            if (oldDir != null) CopyTree(oldDir, dir, Belongings(oldDir));

            step(n++);
            CreateShortcut(StartLnk, exe, dir);
            if (desktop) CreateShortcut(DesktopLnk, exe, dir);

            step(n++);
            Register(dir, exe);

            // Переезд из старой папки: ярлыки на панели задач — на новое место, старую копию — убрать
            if (oldDir != null)
            {
                step(n++);
                RepointShortcuts(Path.Combine(oldDir, Updater.ExeName), exe, dir);
                try { if (Directory.Exists(oldDir)) DeleteOwnFiles(oldDir, false); } catch { }
            }
            if (!driver) return null;
            step(n++);
            string why = PawnIoInstaller.Install(say);
            if (why != null) step(-1);
            return why;
        }

        // Новый файл сначала целиком ложится рядом и только потом меняется местами с прежним. Кончится место на диске или файл не даст
        // записать антивирус — прежняя программа останется цела, а открытая увидит обновление, когда файл уже готов
        static void PutProgram(string exe)
        {
            string fresh = Path.Combine(Path.GetDirectoryName(exe), "GameOptimizer.new.exe");
            try
            {
                using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(Updater.ExeName))
                {
                    if (res == null) throw new InvalidOperationException("внутри установщика нет программы — скачай установщик заново");
                    using (var f = File.Create(fresh)) { res.CopyTo(f); f.Flush(true); }
                }
                string aside = Updater.Swap(fresh, exe);
                if (aside != null) try { File.Delete(aside); } catch { }   // программа открыта: она уберёт этот файл сама, когда её запустят снова
            }
            catch
            {
                try { File.Delete(fresh); } catch { }
                throw;
            }
        }

        // После автообновления — обновить номер версии и издателя в «Установленных приложениях»
        public static void SyncRegisteredVersion() { SyncRegisteredVersion(Updater.Dir); }

        internal static void SyncRegisteredVersion(string dir)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey, true))
                {
                    if (k == null) return;
                    var loc = k.GetValue("InstallLocation") as string;
                    if (string.IsNullOrEmpty(loc)) return;
                    if (!string.Equals(Path.GetFullPath(loc).TrimEnd('\\'), Path.GetFullPath(dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
                    if ((k.GetValue("DisplayVersion") as string) == BuildInfo.Version && (k.GetValue("Publisher") as string) == BuildInfo.Company) return;
                    k.SetValue("DisplayVersion", BuildInfo.Version);
                    k.SetValue("Publisher", BuildInfo.Company);
                    k.SetValue("EstimatedSize", (int)(new FileInfo(Application.ExecutablePath).Length / 1024), RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        // ---------- удаление (запускается из «Установленных приложений»: GameOptimizer.exe --uninstall)
        public static void UninstallInteractive()
        {
            string exe = Application.ExecutablePath, dir = Path.GetDirectoryName(exe);
            using (var form = new UninstallForm(UninstallForm.Gone(dir), UninstallForm.Kept(dir), Program.OtherInstanceRunning,
                                                delegate(bool keepHistory, Action<int> step) { return UninstallCore(exe, true, keepHistory, step); }))
                Application.Run(form);
        }

        // Что сказать, если вернулось не всё (пусто — всё хорошо)
        public static string NotRestored(bool settings, bool tuning)
        {
            string note = settings ? "Часть настроек вернуть не удалось. Их можно вернуть вручную — список в файле backup.json в папке %LOCALAPPDATA%\\VR-Optimizer."
                        : tuning ? "Разгон и охлаждение вернуть не удалось. Разгон, мощность и вентиляторы сбросит перезагрузка." : "";
            return note.Length > 0 && !Util.IsAdmin() ? note + "\nДля этого нужны права администратора." : note;
        }

        // Файлы, которые программа сама кладёт в свою папку. В models — модели, которые положил человек: их не трогаем
        static readonly string[] OwnFiles = { @"presentmon\PresentMon.exe", @"presentmon\LICENSE.txt", @"presentmon\THIRD_PARTY.txt", @"pawnio\IntelMSR.bin", @"pawnio\AMDFamily17.bin", @"pawnio\COPYING.txt" };

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool MoveFileEx(string from, string to, int flags);
        const int AtReboot = 4;   // MOVEFILE_DELAY_UNTIL_REBOOT

        // Программа и её прежние файлы после обновлений. Установщик, который мог лежать рядом, — не она
        static bool IsProgramExe(string file) { return Regex.IsMatch(Path.GetFileName(file), @"^GameOptimizer(\.old\d*|\.new)?\.exe$", RegexOptions.IgnoreCase); }

        // Удаляет из папки программы всё своё; папки — только если они остались пустыми.
        // evenOpen — и файл, который сейчас занят открытой программой; false — оставить его, как есть
        public static void DeleteOwnFiles(string dir, bool evenOpen = true)
        {
            foreach (var f in OwnFiles.Select(x => Path.Combine(dir, x)).Concat(Directory.GetFiles(dir, "GameOptimizer*.exe").Where(IsProgramExe)))
            {
                try { File.Delete(f); continue; } catch { }
                if (!evenOpen) continue;
                // Свой файл программа удалить не может, пока работает, а убрать из папки — может: с новым именем он уходит
                // во временную папку, и Windows удалит его при перезагрузке. На другом диске остаётся на месте, тоже до перезагрузки
                if (!File.Exists(f)) continue;
                foreach (var place in new[] { Path.GetTempPath(), dir })
                {
                    string away = Path.Combine(place, "GameOptimizer-removed-" + Guid.NewGuid().ToString("N") + ".exe");
                    if (!string.Equals(Path.GetPathRoot(Path.GetFullPath(f)), Path.GetPathRoot(Path.GetFullPath(away)), StringComparison.OrdinalIgnoreCase)) continue;
                    try { File.Move(f, away); } catch { continue; }
                    MoveFileEx(away, null, AtReboot);
                    if (place == dir) MoveFileEx(dir, null, AtReboot);   // папку — только если к тому времени она пустая
                    break;
                }
            }
            foreach (var d in OwnFiles.Select(x => Path.Combine(dir, Path.GetDirectoryName(x))).Distinct().Concat(new[] { dir }))
                try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
        }

        // Возвращает примечание для человека (пусто — всё хорошо).
        // step — какой шаг начался: 0 — настройки, 1 — ярлыки и автозапуск, 2 — файлы; -1 — текущий закончился с ошибкой
        public static string UninstallCore(string exe, bool restoreSettings, bool keepHistory = false, Action<int> step = null)
        {
            if (step == null) step = delegate { };
            string note = "";
            string dir = Path.GetDirectoryName(exe);
            step(0);
            Profiles.Shutdown();

            if (restoreSettings && (!Backup.Load().IsEmpty || Tuning.FileHasChanges() || SteamVrSettings.HasBackup))   // разгон, режим ноутбука и SteamVR лежат в своих файлах
            {
                var old = Log.Sink;
                Log.Sink = null;
                try { Actions.Restore(null); } catch { }
                Log.Sink = old;
                note = NotRestored(!Backup.Load().IsEmpty, Tuning.FileHasChanges());
            }
            if (restoreSettings) { Laptop.Uninstall(); Tuning.Uninstall(); }   // ASUS: батарея снова заряжается до 100 %; свои настройки «Вручную» больше не нужны
            if (note.Length > 0) step(-1);

            step(1);
            if (TestRoot == null) try { Autostart.Disable(); } catch { }   // запуск вместе с Windows — убрать (самопроверка настоящий не трогает)

            // Ярлыки — только наши (те, что ведут на эту программу)
            foreach (var lnk in new[] { DesktopLnk, StartLnk })
            {
                try { if (string.Equals(ShortcutTarget(lnk), exe, StringComparison.OrdinalIgnoreCase)) File.Delete(lnk); } catch { }
            }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }

            step(2);
            if (restoreSettings)
            {
                if (!keepHistory)
                {
                    try { File.Delete(GameHistory.FilePath); } catch { }
                    try { File.Delete(Path.Combine(Backup.DirPath, "profiles.json")); } catch { }
                }
                if (note.Length == 0) try { File.Delete(ErrorLog.FilePath); } catch { }   // вернулось не всё — журнал ещё пригодится
                try { if (Directory.Exists(Backup.DirPath) && !Directory.EnumerateFileSystemEntries(Backup.DirPath).Any()) Directory.Delete(Backup.DirPath); } catch { }
                AppSettings.DeleteAll();
            }
            DeleteOwnFiles(dir);
            return note;
        }
    }

    // Что выбрал человек в окне установки
    class SetupChoice { public string Dir; public bool Desktop, Launch, Driver; }

    // Окно установщика (GameOptimizer-Setup.exe) в стиле Windows 11: настройки, политика конфиденциальности, ход установки и итог.
    // Само оно ничего не ставит и не запускает: что стоит на компьютере и что делать, ему передают снаружи
    class SetupForm : FlowForm
    {
        readonly SetupView view;
        readonly SetupState state;
        readonly Func<SetupChoice, Action<int>, Action<string>, string> install;
        readonly Action<string> launch;
        readonly System.Windows.Forms.Timer leave = new System.Windows.Forms.Timer { Interval = StayMs };
        SetupChoice choice;
        Outcome outcome;

        // install — установка: что выбрано, какой шаг начался, подробность шага; возвращает, почему не поставился драйвер (null — всё хорошо),
        // а если не получилось совсем — бросает исключение. launch — открыть установленную программу
        public SetupForm(SetupState state, Func<SetupChoice, Action<int>, Action<string>, string> install, Action<string> launch)
            : this(new SetupView(state), state, install, launch) { }

        SetupForm(SetupView view, SetupState state, Func<SetupChoice, Action<int>, Action<string>, string> install, Action<string> launch)
            : base("Установка: Игровой оптимизатор", view, 800)
        {
            this.view = view;
            this.state = state;
            this.install = install;
            this.launch = launch;
            Buttons(state.Button, "Отмена");
            ok.Click += delegate { First(); };
            cancel.Click += delegate { Second(); };
            view.Change.Click += delegate { ChooseFolder(); };
            view.Read.Click += delegate { ShowPolicy(); };
            view.Agree.CheckedChanged += delegate { if (view.Agree.Checked) Hint(null); };
            leave.Tick += delegate { leave.Stop(); Open(); };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) leave.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ok.Focus();
        }

        // ---------- кнопки: что они делают, зависит от страницы
        void First()
        {
            if (busy) return;
            if (view.Now == SetupView.Page.Policy) { view.Agree.Checked = true; ShowSettings(); }
            else if (view.Now == SetupView.Page.Ask || outcome == Outcome.Failed) Start();
            else Open();
        }

        void Second()
        {
            if (busy) return;
            if (view.Now == SetupView.Page.Policy || (view.Now == SetupView.Page.Work && outcome == Outcome.Failed)) ShowSettings(); else Close();
        }

        void ShowPolicy()
        {
            view.Go(SetupView.Page.Policy);
            Buttons(view.Agree.Checked ? null : "Принимаю", "Назад");
        }

        void ShowSettings()
        {
            view.Go(SetupView.Page.Ask);
            Buttons(state.Button, "Отмена");
            ok.Focus();
        }

        void ChooseFolder()
        {
            string p = FolderPicker.Pick(this, Lang.F("Куда установить «{0}»?", Lang.T(Install.AppName)), Path.GetDirectoryName(state.Dir));
            if (p != null) TakeFolder(p);
        }

        internal void TakeFolder(string p)
        {
            // папка программы всегда GameOptimizer: с русским названием программа после установки просила бы переехать
            if (!string.Equals(Path.GetFileName(p.TrimEnd('\\')), Install.FolderName, StringComparison.OrdinalIgnoreCase)) p = Path.Combine(p, Install.FolderName);
            state.Dir = p;
            view.ShowFolder(p);
            // программа работает с правами администратора, поэтому её файл не должен лежать там, где его может подменить любая другая
            string near = p;
            while (near != null && !Directory.Exists(near)) near = Path.GetDirectoryName(near);
            Hint(near != null && Install.UsersCanWrite(near) ? "В этой папке программу может подменить любая другая. Надёжнее оставить Program Files." : null);
        }

        void Start()
        {
            if (!view.Agree.Checked) { view.Alarm(); Hint("Сначала прими политику конфиденциальности."); view.Agree.Focus(); return; }
            choice = new SetupChoice { Dir = state.Dir, Desktop = view.Desktop.Checked, Launch = !state.AppOpen && view.Launch.Checked, Driver = state.Driver && view.Driver.Checked };
            view.ShowWork(Install.Steps(state.OldDir, choice.Dir, choice.Driver));
            Work(delegate(Action<int> step)
            {
                try { string why = install(choice, step, Say); return new KeyValuePair<Outcome, string>(why == null ? Outcome.Good : Outcome.Partly, why); }
                catch (Exception ex) { return new KeyValuePair<Outcome, string>(Outcome.Failed, ex.Message); }
            }, r => Finish(r.Key, r.Value));
        }

        void Say(string text) { Post(delegate { view.StepStatus(text); }); }

        void Finish(Outcome o, string why)
        {
            outcome = o;
            if (o == Outcome.Failed)
            {
                view.Finish(o, "Не получилось установить", choice.Dir, why);
                Buttons("Ещё раз", "Назад");
            }
            else
            {
                bool open = choice.Launch && o == Outcome.Good;   // драйвер не поставился — окно остаётся: иначе причину не успеть прочитать
                view.Finish(o, "Готово!", state.AppOpen ? AfterOpen() : open ? "Открываю программу…" : "Программа есть в меню «Пуск».",
                    why == null ? null : Lang.F("PawnIO не поставился: {0}. Температура процессора пока не будет показываться.", Lang.T(why)));
                Buttons(state.AppOpen ? null : "Запустить", "Закрыть");
                if (open) { HideButtons(); leave.Start(); }
            }
            (ok.Visible ? ok : cancel).Focus();
        }

        // Вторую копию не запускаем. Открытая программа сама предложит перезапуститься, если рядом с ней лёг более новый файл
        string AfterOpen()
        {
            return state.Update && Install.SameDir(state.OldDir, choice.Dir) && !Install.UsersCanWrite(choice.Dir)
                ? Lang.T("В открытой программе слева появится сообщение о новой версии — нажми в нём «Обновить сейчас».")
                : Lang.T("Закрой открытую программу и открой её снова из меню «Пуск».");
        }

        void Open()
        {
            launch(Path.Combine(choice.Dir, Updater.ExeName));
            Close();
        }

        // ---------- для проверки: ничего не ставят
        const string SampleError = "внутри установщика нет программы — скачай установщик заново", SampleWhy = "установка PawnIO заняла слишком долго";

        public static SetupForm Preview(string kind)
        {
            var s = new SetupState { Dir = Install.DefaultDir, Driver = true };
            if (kind != "fresh") { s.Old = kind == "same" ? BuildInfo.Version : kind == "older" ? "9.9.9" : "1.8.40"; s.OldDir = s.Dir; s.Accepted = true; }
            if (kind == "open") s.AppOpen = true;
            if (kind == "move") { s.OldDir = Install.LegacyDir; s.Moving = s.AppOpen = true; }
            return new SetupForm(s, delegate(SetupChoice c, Action<int> step, Action<string> say)
            {
                int all = Install.Steps(s.OldDir, c.Dir, c.Driver).Length;
                for (int i = 0; i < all; i++)
                {
                    step(i);
                    if (c.Driver && i == all - 1) say("Скачиваю PawnIO…");
                    Thread.Sleep(600);
                    if (kind == "error" && i == 1) throw new IOException(SampleError);
                }
                if (kind != "driver") return null;
                step(-1);
                return SampleWhy;
            }, delegate { });
        }

        // Кадры окна: появление, политика и возврат, установка и итог
        public static void SaveFrames(string dir, string kind)
        {
            using (var f = Preview(kind))
            {
                bool policy = kind == "fresh", error = kind == "error", driver = kind == "driver";
                string[] names = null;
                if (kind == "folder") { f.SaveFrames(dir, 2400, t => { if (t == 1400) f.TakeFolder(Path.GetTempPath()); }); return; }
                f.view.Driver.Checked = driver;
                f.SaveFrames(dir, policy ? 9600 : 6400, delegate(int t)
                {
                    if (policy)
                    {
                        if (t == 1400) f.First();   // без галочки: строка загорается, установка не начинается
                        if (t == 2400) f.ShowPolicy();
                        if (t == 3200 || t == 3600) f.view.Wheel(-240);
                        if (t == 4400) f.First();
                        t -= 3200;
                    }
                    if (t == 2000)
                    {
                        f.choice = new SetupChoice { Dir = f.state.Dir, Launch = policy, Driver = driver };
                        names = Install.Steps(f.state.OldDir, f.choice.Dir, driver);
                        f.view.ShowWork(names);
                        f.BeginWork();
                    }
                    if (names == null) return;
                    int step = (t - 2000) / 600;
                    if (t >= 2000 && (t - 2000) % 600 == 0 && step < names.Length && !(error && step > 1)) f.view.StepBegan(step);
                    if (driver && t == 2000 + 600 * (names.Length - 1) + 40) f.view.StepStatus("Скачиваю PawnIO…");
                    if (driver && t == 2000 + 600 * names.Length - 40) f.view.StepBegan(-1);
                    if (t == 2000 + 600 * (error ? 2 : names.Length)) { f.EndWork(); f.Finish(error ? Outcome.Failed : driver ? Outcome.Partly : Outcome.Good, error ? SampleError : driver ? SampleWhy : null); f.leave.Stop(); }
                });
            }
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

            Theme.SetAccent(Theme.BrandAccent);   // переключатели и кнопки — цвета значка

            // Самопроверка: установить в тестовую папку, проверить, удалить (настоящие ярлыки и реестр не трогаются)
            if (args.Length >= 3 && args[0] == "--selftest")
            {
                var log = new StringBuilder();
                try
                {
                    Install.TestRoot = args[1];
                    string dir = Path.Combine(args[1], "app"), exe = Path.Combine(dir, Updater.ExeName);
                    var names = Install.Steps(null, dir, false);
                    Install.Run(dir, true, false, i => log.AppendLine("  step " + i + " " + names[i]), null);
                    log.AppendLine("installed exe: " + File.Exists(exe) + " size=" + new FileInfo(exe).Length + " version=" + FileVersionInfo.GetVersionInfo(exe).ProductVersion);
                    log.AppendLine("start shortcut -> " + Install.ShortcutTarget(Install.StartLnk));
                    log.AppendLine("desktop shortcut -> " + Install.ShortcutTarget(Install.DesktopLnk));
                    using (var k = Registry.CurrentUser.OpenSubKey(Install.UninstallKey))
                        log.AppendLine("registry: " + (k == null ? "MISSING" : string.Join(" | ", k.GetValueNames().Select(n => n + "=" + k.GetValue(n)))));
                    log.AppendLine("installed version (read back): " + Install.InstalledVersion());
                    // повторная установка поверх (обновление)
                    Install.Run(dir, false, false, delegate { }, null);
                    log.AppendLine("reinstall ok: " + File.Exists(exe) + " files=" + string.Join(",", Directory.GetFiles(dir).Select(Path.GetFileName)));
                    // новый файл не записать — прежняя программа остаётся
                    string blocked = Path.Combine(dir, "GameOptimizer.new.exe"), why = "no error";
                    long size = new FileInfo(exe).Length;
                    Directory.CreateDirectory(blocked);
                    try { Install.Run(dir, false, false, delegate { }, null); } catch (Exception ex) { why = ex.GetType().Name; }
                    Directory.Delete(blocked);
                    log.AppendLine("failed copy: " + why + ", old program kept=" + (File.Exists(exe) && new FileInfo(exe).Length == size));
                    // установка в другую папку: программа переезжает, старая копия уходит
                    string moved = Path.Combine(args[1], "moved");
                    names = Install.Steps(dir, moved, false);
                    int last = -1;
                    Install.Run(moved, false, false, i => last = i, null);
                    log.AppendLine("move ok: " + (File.Exists(Path.Combine(moved, Updater.ExeName)) && !Directory.Exists(dir) && last == names.Length - 1) + " shortcut -> " + Install.ShortcutTarget(Install.StartLnk));
                    exe = Path.Combine(moved, Updater.ExeName);
                    Install.UninstallCore(exe, false);
                    log.AppendLine("after uninstall: exe=" + File.Exists(exe) + " dir=" + Directory.Exists(moved) + " startLnk=" + File.Exists(Install.StartLnk) + " desktopLnk=" + File.Exists(Install.DesktopLnk));
                    using (var k = Registry.CurrentUser.OpenSubKey(Install.UninstallKey)) log.AppendLine("registry after uninstall: " + (k == null ? "removed" : "STILL THERE"));
                }
                catch (Exception ex) { log.AppendLine("EXCEPTION " + ex); }
                File.WriteAllText(args[2], log.ToString(), new UTF8Encoding(true));
                return 0;
            }
            // Для проверки вида, ничего не ставят: показать окно (--preview [состояние]) или сохранить его кадрами (--shot папка [состояние])
            if (args.Length >= 1 && args[0] == "--preview")
            {
                using (var f = SetupForm.Preview(args.Length > 1 && !args[1].StartsWith("--") ? args[1] : "fresh")) Application.Run(f);
                return 0;
            }
            if (args.Length >= 3 && args[0] == "--shot")
            {
                SetupForm.SaveFrames(args[1], args[2]);
                return 0;
            }

            // Ставим в Program Files — нужны права администратора
            while (!Util.IsAdmin())
            {
                try { Process.Start(new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = true, Verb = "runas" }); return 0; }
                catch { }
                using (var d = new ButtonsDialog("Установка: Игровой оптимизатор", "Без прав администратора установить нельзя: программа ставится в Program Files, чтобы её файл нельзя было подменить.\n\nНажми «Ещё раз» и разреши изменения.", new[] { "Ещё раз" }, 0) { StartPosition = FormStartPosition.CenterScreen, ShowInTaskbar = true })
                    if (d.ShowDialog() != DialogResult.OK) return 0;
            }

            using (var f = new SetupForm(SetupState.Now(), delegate(SetupChoice c, Action<int> step, Action<string> say)
            {
                Privacy.Accept();
                return Install.Run(c.Dir, c.Desktop, c.Driver, step, say);
            }, delegate(string exe)
            {
                try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) }); } catch { }
            })) Application.Run(f);
            return 0;
        }
    }
}
