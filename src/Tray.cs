using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VrOptimizer
{
    // Настройки самой программы (не Windows): HKCU\Software\GameOptimizer
    static class AppSettings
    {
        const string Key = @"Software\GameOptimizer";

        public static bool GetBool(string name, bool def)
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(Key)) { object v = k == null ? null : k.GetValue(name); return v is int ? (int)v != 0 : def; } }
            catch { return def; }
        }

        public static void SetBool(string name, bool value)
        {
            try { using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue(name, value ? 1 : 0, RegistryValueKind.DWord); } catch { }
        }

        public static string GetString(string name)
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(Key)) return k == null ? null : k.GetValue(name) as string; }
            catch { return null; }
        }

        public static void SetString(string name, string value)
        {
            try { using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue(name, value ?? ""); } catch { }
        }

        // Удаление программы: стереть все её настройки
        public static void DeleteAll() { try { Registry.CurrentUser.DeleteSubKeyTree(Key, false); } catch { } }

        // Значок у часов: окно закрывается, а программа продолжает работать (профили игр, отчёт после игры)
        public static bool Tray { get { return GetBool("TrayIcon", false); } set { SetBool("TrayIcon", value); } }
        // Окно с отчётом после игры
        public static bool GameReport { get { return GetBool("GameReport", true); } set { SetBool("GameReport", value); } }
    }

    // Значок программы из её же файла — все размеры (16…256), чтобы и в окне, и у часов он был чётким
    static class AppIcon
    {
        public static Icon Load(int size)
        {
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("GameOptimizer.ico"))
                    if (s != null) return size > 0 ? new Icon(s, size, size) : new Icon(s);
            }
            catch { }
            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { return null; }
        }

        [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        // После обновления: Windows запоминает значки ярлыков — просим перерисовать (новый значок появится сразу)
        public static void RefreshShellIcons()
        {
            try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch { }   // SHCNE_ASSOCCHANGED
        }
    }

    // Запуск вместе с Windows: задача в «Планировщике заданий» с наивысшими правами — так программа стартует у часов
    // без вопроса «Разрешить изменения?». Только для программы в Program Files: файл, который может подменить
    // любая программа, нельзя запускать с правами администратора при каждом входе.
    static class Autostart
    {
        public const string TaskName = "GameOptimizer-Autostart";

        static object Com(object o, string name, BindingFlags kind, params object[] args)
        {
            return o.GetType().InvokeMember(name, kind, null, o, args);
        }

        static object Folder(out object service)
        {
            service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
            Com(service, "Connect", BindingFlags.InvokeMethod);
            return Com(service, "GetFolder", BindingFlags.InvokeMethod, "\\");
        }

        static void Release(params object[] os) { foreach (var o in os) if (o != null && Marshal.IsComObject(o)) try { Marshal.ReleaseComObject(o); } catch { } }

        // Какую программу запускает задача (null — задачи нет)
        public static string TaskCommand()
        {
            object service = null, folder = null, task = null;
            try
            {
                folder = Folder(out service);
                task = Com(folder, "GetTask", BindingFlags.InvokeMethod, TaskName);
                string xml = Com(task, "Xml", BindingFlags.GetProperty) as string ?? "";
                var m = Regex.Match(xml, "<Command>(.*?)</Command>", RegexOptions.Singleline);
                return m.Success ? SecurityElement.FromString("<x>" + m.Groups[1].Value + "</x>").Text.Trim('"') : "";
            }
            catch { return null; }
            finally { Release(task, folder, service); }
        }

        public static bool Enabled { get { return TaskCommand() != null; } }

        // Можно ли включить: программа с правами администратора и лежит там, куда обычные программы писать не могут
        public static string WhyNot()
        {
            if (!Util.IsAdmin()) return "Нужны права администратора: перезапусти программу и нажми «Да».";
            if (Install.UsersCanWrite(Updater.Dir)) return "Сначала перенеси программу в Program Files («Настройки» → «Перенести в Program Files»): из этой папки запускать её с правами администратора при каждом входе небезопасно.";
            return null;
        }

        public static string BuildXml(string exe, string userSid)
        {
            string e = SecurityElement.Escape("\"" + exe + "\""), dir = SecurityElement.Escape(Path.GetDirectoryName(exe)), sid = SecurityElement.Escape(userSid);
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Description>Game Optimizer: start with Windows in the notification area</Description></RegistrationInfo>\r\n" +
                "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + sid + "</UserId><Delay>PT20S</Delay></LogonTrigger></Triggers>\r\n" +
                "  <Principals><Principal id=\"Author\"><UserId>" + sid + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>false</StartWhenAvailable>" +
                "<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable><IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>" +
                "<AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden><RunOnlyIfIdle>false</RunOnlyIfIdle>" +
                "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>5</Priority></Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" + e + "</Command><Arguments>--tray</Arguments><WorkingDirectory>" + dir + "</WorkingDirectory></Exec></Actions>\r\n" +
                "</Task>\r\n";
        }

        // Включить (или обновить путь). Возвращает текст ошибки или null.
        public static string Enable()
        {
            string why = WhyNot();
            if (why != null) return why;
            object service = null, folder = null, task = null;
            try
            {
                string sid;
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent()) sid = id.User.Value;
                folder = Folder(out service);
                // описание задачи передаём строкой (не через файл): файл во временной папке могла бы подменить другая программа
                task = Com(folder, "RegisterTask", BindingFlags.InvokeMethod, TaskName, BuildXml(Application.ExecutablePath, sid), 6, null, null, 3, null);   // CREATE_OR_UPDATE, INTERACTIVE_TOKEN
                return null;
            }
            catch (Exception ex) { return (ex.InnerException ?? ex).Message; }
            finally { Release(task, folder, service); }
        }

        public static string Disable()
        {
            object service = null, folder = null;
            try
            {
                folder = Folder(out service);
                Com(folder, "DeleteTask", BindingFlags.InvokeMethod, TaskName, 0);
                return null;
            }
            catch (Exception ex)
            {
                if (TaskCommand() == null) return null;   // и так нет
                return (ex.InnerException ?? ex).Message;
            }
            finally { Release(folder, service); }
        }

        // Задача есть, но ведёт не туда (программу переустановили в другую папку) — поправить; из небезопасной папки — убрать
        public static string Repair()
        {
            string cmd = TaskCommand();
            if (cmd == null) return null;
            if (Install.UsersCanWrite(Updater.Dir) && Install.SameDir(Path.GetDirectoryName(cmd), Updater.Dir))
                return Disable() == null ? "Автозапуск выключен: программа лежит в папке, куда может писать любая программа." : null;
            if (string.Equals(cmd, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) || File.Exists(cmd)) return null;
            if (WhyNot() != null) return null;
            return Enable() == null ? "Автозапуск вёл на старое место программы — исправлено." : null;
        }
    }

    // Значок у часов в главном окне
    partial class MainForm
    {
        NotifyIcon tray;
        bool exiting;        // «Выход» из меню значка или перезапуск — окно действительно закрывается
        bool restarting;     // именно перезапуск
        bool startHidden;    // запуск вместе с Windows (--tray): сразу у часов, без окна
        bool startupDone;
        ToolStripMenuItem trayAuto, trayLastReport;

        void InitTray()
        {
            tray = new NotifyIcon();
            tray.Icon = AppIcon.Load(SystemInformation.SmallIconSize.Width) ?? Icon;
            tray.Text = Lang.T("Игровой оптимизатор");
            var menu = new ContextMenuStrip();
            menu.Items.Add(Lang.T("Открыть"), null, delegate { ShowFromTray(); });
            trayLastReport = new ToolStripMenuItem(Lang.T("Отчёт о последней игре"), null, delegate { ShowFromTray(); OpenLastGameReport(); });
            menu.Items.Add(trayLastReport);
            trayAuto = new ToolStripMenuItem(Lang.T("Автоматически при запуске игры")) { CheckOnClick = true };
            trayAuto.Click += delegate { if (tgAuto != null) tgAuto.Checked = trayAuto.Checked; };
            menu.Items.Add(trayAuto);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Lang.T("Выход"), null, delegate { ExitApp(); });
            menu.Opening += delegate
            {
                trayAuto.Checked = Profiles.AutoEnabled;
                trayLastReport.Enabled = GameHistory.Last() != null;
            };
            tray.ContextMenuStrip = menu;
            tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowFromTray(); };
            tray.BalloonTipClicked += delegate { ShowFromTray(); };
            if (startHidden && !AppSettings.Tray) AppSettings.Tray = true;   // запущена вместе с Windows — без значка её было бы не видно
            tray.Visible = AppSettings.Tray && !Program.TestRun;
            Disposed += delegate { try { tray.Visible = false; tray.Dispose(); } catch { } };
        }

        void ShowFromTray()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            TopMost = true; TopMost = false;
            Activate();
        }

        // true — окно не закрываем, а прячем к часам
        bool CloseToTray(FormClosingEventArgs e)
        {
            if (exiting || !AppSettings.Tray || e.CloseReason != CloseReason.UserClosing) return false;
            e.Cancel = true;
            Hide();
            if (!AppSettings.GetBool("TrayHintShown", false))
            {
                AppSettings.SetBool("TrayHintShown", true);
                tray.ShowBalloonTip(5000, Lang.T("Игровой оптимизатор работает здесь"),
                    Lang.T("Профили игр и отчёт после игры продолжают работать. Закрыть совсем — правой кнопкой по значку → «Выход»."), ToolTipIcon.Info);
            }
            return true;
        }

        // restart — сразу за этой копией откроется новая: то, что включило «Авто» ноутбука, она подхватит из файла
        void ExitApp(bool restart = false)
        {
            exiting = true;
            restarting = restart;
            Close();
        }

        // Окно спрятано у часов: не запрашиваем показатели для экрана
        protected override void SetVisibleCore(bool value)
        {
            if (startHidden && value)
            {
                startHidden = false;
                if (!IsHandleCreated) CreateHandle();
                value = false;
                BeginInvoke(new Action(delegate { StartupWork(true); }));
            }
            base.SetVisibleCore(value);
        }

        void SetTray(bool on)
        {
            AppSettings.Tray = on;
            if (tray != null) tray.Visible = on && !Program.TestRun;
        }

        // ---------- «Настройки»: значок у часов, автозапуск, отчёт после игры
        ToggleSwitch tgTray, tgAutostart, tgReport;
        SettingRow autostartRow;
        bool settingsFilling;
        const string AutostartDesc = "Программа сама запустится у часов после входа в Windows — без окна и без вопроса о правах. Профили игр и отчёты начнут работать сразу.";

        void RefreshAutostartRow()
        {
            if (autostartRow == null) return;
            bool on = false; string why = null;
            try { on = Autostart.Enabled; why = Autostart.WhyNot(); } catch { }
            settingsFilling = true;
            tgAutostart.Checked = on;
            tgTray.Checked = AppSettings.Tray;
            settingsFilling = false;
            tgAutostart.Enabled = on || why == null;
            autostartRow.Description = why == null || on ? AutostartDesc : AutostartDesc + "\n" + Lang.T(why);
            autostartRow.Invalidate();
            if (currentPage == "settings") content.PerformLayout();
        }

        void OnTrayToggle()
        {
            SetTray(tgTray.Checked);
            if (!tgTray.Checked && Autostart.Enabled)
            {
                // без значка у часов программа, запущенная вместе с Windows, была бы невидимой — автозапуск выключаем
                string err = Autostart.Disable();
                ClearOut();
                if (err == null) Log.Info("Запуск вместе с Windows тоже выключен: без значка у часов программу было бы не видно.");
                else Log.Bad("Не получилось выключить запуск вместе с Windows: " + err);
            }
            RefreshAutostartRow();
        }

        void OnAutostartToggle()
        {
            ClearOut();
            if (tgAutostart.Checked)
            {
                string err = Autostart.Enable();
                if (err != null) { ShowMsg(err); RefreshAutostartRow(); return; }
                if (!AppSettings.Tray) SetTray(true);   // запуск вместе с Windows — значит, у часов
                Log.Ok("Запуск вместе с Windows включён: программа будет появляться у часов через 20 секунд после входа.");
                Log.Dim("Это задача «" + Autostart.TaskName + "» в Планировщике заданий Windows. Выключить — здесь же.");
            }
            else
            {
                string err = Autostart.Disable();
                if (err != null) Log.Bad("Не получилось выключить запуск вместе с Windows: " + err);
                else Log.Ok("Запуск вместе с Windows выключен.");
            }
            RefreshAutostartRow();
        }

        // ---------- «Ускорение»: очистка кэша шейдеров
        void StartCleanup()
        {
            List<CleanItem> items = null;
            Busy(delegate { items = Cleanup.Items(); });
            if (items == null) return;
            if (items.Count == 0) { ShowMsg("Чистить нечего — кэш шейдеров и временные файлы уже пустые."); return; }
            var pick = items.Select(it => new PickItem(it.Title, Util.FormatSize(it.Bytes / 1048576.0), Glyph.Video, it.Recommended)).ToList();
            var sel = GamePicker.ShowItems(this, "Очистить кэш шейдеров",
                "Кэш шейдеров — заранее подготовленная под видеокарту графика игр. После обновления драйвера или игры старый кэш может вызывать фризы и вылеты.\n" +
                "Удаление безопасно: игры и драйвер создадут кэш заново (первые минуты в игре возможны подгрузки).\n" +
                "Галочки уже стоят на рекомендуемом. Кэш Steam — по желанию: Steam скачает его заново.",
                pick, "Очистить отмеченное", "accent", "Пусто", 760, false);
            if (sel == null) return;
            if (sel.Count == 0) { ShowMsg("Ничего не отмечено — ничего не удаляю."); return; }
            var chosen = sel.Select(i => items[i]).ToList();
            Busy(delegate { ClearOut(); Cleanup.Run(chosen); });
        }
    }
}
