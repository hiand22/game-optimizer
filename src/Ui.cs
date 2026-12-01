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
        [STAThread]
        static int Main(string[] args)
        {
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
            }
            bool elevated = args.Contains("--elevated");
            bool updated = args.Contains("--updated");
            bool testMode = selfTestOut != null || shotsDir != null || updateTest != null || onlineTest != null || args.Contains("--instance-test");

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

            // Программа уже открыта — просто показываем её окно (и не спрашиваем права администратора ещё раз)
            if (!testMode && !elevated && !updated && waitPid == 0 && OtherInstanceRunning())
            {
                Application.EnableVisualStyles();
                ShowExistingWindow();
                return 0;
            }

            // Просим права администратора (нужны для схемы питания, служб и NVIDIA). Если отказаться — работаем без них.
            if (!testMode && !elevated && !Util.IsAdmin())
            {
                try
                {
                    var psi = new ProcessStartInfo(Application.ExecutablePath, "--elevated");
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
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { ErrorLog.Write("фон", e.ExceptionObject as Exception); };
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

            // Самопроверка «одной копии» без окон: первый ждёт сигнал, второй его подаёт
            int it = Array.IndexOf(args, "--instance-test");
            if (it >= 0 && it + 1 < args.Length)
            {
                string log = args[it + 1];
                NameSuffix = "-SelfTest";
                File.AppendAllText(log, "start: other running=" + OtherInstanceRunning() + "\r\n");
                if (TakeInstance(false))
                {
                    using (var ev = CreateShowEvent())
                        File.AppendAllText(log, "first: got instance, signalled=" + ev.WaitOne(15000) + "\r\n");
                }
                else
                {
                    System.Threading.EventWaitHandle ev;
                    bool opened = System.Threading.EventWaitHandle.TryOpenExisting(ShowEvent, out ev);
                    if (opened) { ev.Set(); ev.Dispose(); }
                    File.AppendAllText(log, "second: instance busy, signalled first=" + opened + "\r\n");
                }
                return 0;
            }

            if (!testMode && !TakeInstance(updated || waitPid > 0))
            {
                ShowExistingWindow();
                return 0;
            }

            try
            {
                using (var form = new MainForm(updated))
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
            MessageBox.Show("Что-то пошло не так: " + ex.Message + "\n\nПодробности записаны в файл:\n" + ErrorLog.FilePath +
                "\n\nЕго можно прислать в чат — так проще найти и исправить ошибку.", "Игровой оптимизатор", MessageBoxButtons.OK, MessageBoxIcon.Error);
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
            MessageBox.Show("«Игровой оптимизатор» уже открыт — посмотри на панели задач.", "Игровой оптимизатор", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    static class Native
    {
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        public static void DarkTitle(IntPtr hwnd)
        {
            try { int v = 1; DwmSetWindowAttribute(hwnd, 20, ref v, 4); } catch { }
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

    // Окно со списком галочек (для «Перед игрой», «Освободить память», «Вернуть как было»)
    static class ChoiceDialog
    {
        // Возвращает номера отмеченных пунктов или null, если нажали «Отмена»
        public static List<int> Show(IWin32Window owner, string title, string text, IList<string> items, IList<bool> checks,
                                     string goText, string goColor, string emptyText, int width)
        {
            using (var dlg = new Form())
            {
                dlg.Text = title;
                dlg.AutoScaleMode = AutoScaleMode.None;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.ShowIcon = false;
                dlg.Size = new Size(Ui.Px(width), Ui.Px(560));
                dlg.BackColor = Theme.Bg;
                dlg.ForeColor = Theme.Text;
                dlg.Font = Theme.Body;
                dlg.Load += delegate { Native.DarkTitle(dlg.Handle); };

                var layout = new TableLayoutPanel();
                layout.Dock = DockStyle.Fill;
                layout.ColumnCount = 1;
                layout.RowCount = 3;
                layout.Padding = new Padding(Ui.Px(20));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                dlg.Controls.Add(layout);

                var lbl = Ui.NewLabel(text, 10f, "#C5C5C5", false, 0, width - 60);
                lbl.Margin = new Padding(0, 0, 0, Ui.Px(12));
                layout.Controls.Add(lbl, 0, 0);

                var card = new Card();
                card.Dock = DockStyle.Fill;
                card.Padding = new Padding(Ui.Px(10));
                card.Margin = new Padding(0);
                var clb = new CheckedListBox();
                clb.Dock = DockStyle.Fill;
                clb.CheckOnClick = true;
                clb.IntegralHeight = false;
                clb.HorizontalScrollbar = true;
                clb.BorderStyle = BorderStyle.None;
                clb.BackColor = Theme.Card;
                clb.ForeColor = Theme.Text;
                clb.Font = new Font(Theme.FontText, 11f);
                Native.DarkControl(clb);
                for (int i = 0; i < items.Count; i++)
                    clb.Items.Add(items[i], checks != null && i < checks.Count && checks[i]);
                if (items.Count == 0) { clb.Items.Add(emptyText); clb.Enabled = false; }
                card.Controls.Add(clb);
                layout.Controls.Add(card, 0, 1);

                var row = new FlowLayoutPanel();
                row.FlowDirection = FlowDirection.RightToLeft;
                row.AutoSize = true;
                row.Dock = DockStyle.Fill;
                row.Margin = new Padding(0, Ui.Px(12), 0, 0);
                var cancel = Ui.NewButton("Отмена", "#4B5563", 120, 10.5f);
                var go = Ui.NewButton(goText, goColor, 300, 10.5f);
                cancel.Margin = new Padding(Ui.Px(8), 0, 0, 0);
                go.Margin = new Padding(0);
                cancel.DialogResult = DialogResult.Cancel;
                go.DialogResult = DialogResult.OK;
                row.Controls.Add(cancel);
                row.Controls.Add(go);
                layout.Controls.Add(row, 0, 2);
                dlg.AcceptButton = go;
                dlg.CancelButton = cancel;

                if (dlg.ShowDialog(owner) != DialogResult.OK) return null;
                var sel = new List<int>();
                if (items.Count > 0) foreach (int i in clb.CheckedIndices) sel.Add(i);
                return sel;
            }
        }
    }

    // Главное окно в стиле «Параметров» Windows 11: меню слева, карточки справа, ниже — результат
    class MainForm : Form
    {
        RichTextBox rtb;
        Font fontBody, fontHead;
        ToggleSwitch tgPower, tgGameMode, tgDvr;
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

        public MainForm(bool justUpdated = false)
        {
            this.justUpdated = justUpdated;
            Text = "Игровой оптимизатор";
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            Icon appIcon = null;
            try { appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); Icon = appIcon; } catch { }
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
            var t1 = new Label { Text = "Игровой оптимизатор", Font = new Font(Theme.FontSemi, 11.5f), ForeColor = Theme.Text, AutoSize = true, Location = new Point(Ui.Px(52), Ui.Px(14)) };
            var t2 = new Label { Text = "Ускорение ПК для игр и VR", Font = Theme.Small, ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(Ui.Px(53), Ui.Px(38)) };
            head.Controls.Add(t1);
            head.Controls.Add(t2);
            side.Controls.Add(head);

            AddNav(side, Glyph.Home, "Обзор", "home");
            AddNav(side, Glyph.Chart, "Мониторинг", "monitor");
            AddNav(side, Glyph.Speed, "Ускорение", "boost");
            AddNav(side, Glyph.Game, "Перед игрой", "prep");
            AddNav(side, Glyph.List, "Профили игр", "profiles");
            AddNav(side, Glyph.Memory, "Память", "memory");
            AddNav(side, Glyph.Display, "NVIDIA", "nvidia");
            AddNav(side, Glyph.Power, "Разгон", "oc");
            AddNav(side, Glyph.View, "VR", "vr");
            AddNav(side, Glyph.History, "Откат и обновления", "restore");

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
            upBtn.Click += delegate
            {
                if (pendingOnline != null) { StartOnlineUpdate(pendingOnline); return; }
                try { Updater.StartNew("--updated"); Close(); }
                catch (Exception ex) { ShowMsg("Не получилось запустить новую версию: " + ex.Message); }
            };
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
            resultTitle = new Label { Text = "Результат", Font = Theme.Semibold, ForeColor = Theme.Text, AutoSize = false, TextAlign = ContentAlignment.BottomLeft, BackColor = Theme.Bg };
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
            content.Controls.Add(pageTitle);
            content.Controls.Add(stack);
            content.Controls.Add(resultTitle);
            content.Controls.Add(resultCard);
            content.Layout += delegate { LayoutContent(); };

            monTimer = new Timer();
            monTimer.Interval = 1000;
            monTimer.Tick += delegate { if (currentPage == "monitor") { RefreshMonitor(); content.PerformLayout(); } };

            Profiles.LoadSettings();
            Profiles.RecoverAfterCrash();

            BuildPages();
            ShowPage("home");

            Log.Sink = WriteLine;
            Profiles.Notify = delegate(string text, string kind)
            {
                try { BeginInvoke(new Action(delegate { WriteLine(text, kind); })); } catch { }
            };
            FormClosing += delegate { Profiles.Shutdown(); };

            // Второй запуск программы просит показать это окно
            try
            {
                var showEv = Program.CreateShowEvent();
                var waiter = new System.Threading.Thread(delegate ()
                {
                    while (true)
                    {
                        showEv.WaitOne();
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                                Show();
                                TopMost = true; TopMost = false;   // поднять поверх других окон
                                Activate();
                            }));
                        }
                        catch { }
                    }
                });
                waiter.IsBackground = true;
                waiter.Start();
            }
            catch { }
            Load += delegate { Native.DarkTitle(Handle); };
            Shown += delegate
            {
                if (justUpdated)
                {
                    WriteLine("Программа обновлена до версии " + BuildInfo.Version, "head");
                    foreach (var line in BuildInfo.WhatsNew.Replace("\r", "").Split('\n'))
                        if (line.Trim().Length > 0) WriteLine(line.Trim(), "ok");
                }
                else WriteLine("Привет! Сейчас проверю, что мешает играм на этом компьютере…", "dim");
                CheckForUpdate();
                CheckOnlineInBackground();
                if (Profiles.AutoEnabled) StartProfilesWatcher();
                else
                {
                    // заранее найти игры в фоне — тогда раздел «Профили игр» откроется без задержки
                    var warm = new System.Threading.Thread(delegate () { try { foundGames = Profiles.FindGames(); } catch (Exception ex) { ErrorLog.Write("поиск игр", ex); } });
                    warm.IsBackground = true;
                    warm.Priority = System.Threading.ThreadPriority.BelowNormal;
                    warm.Start();
                }
                Busy(Checks.Run);
            };
        }

        OnlineRelease pendingOnline;

        // Новая сборка в папке программы
        void CheckForUpdate()
        {
            if (updateCard.Visible) return;
            string v;
            if (!Updater.NewerAvailable(out v)) return;
            pendingOnline = null;
            updateText.Text = "Вышла новая версия " + v + ". Обновление займёт пару секунд.";
            updateCard.Visible = true;
        }

        // Новая версия на GitHub (проверка в фоне, окно не подвисает)
        void CheckOnlineInBackground()
        {
            if (!Updater.OnlineConfigured || updateCard.Visible) return;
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
            if (updateCard.Visible) return;
            pendingOnline = rel;
            updateText.Text = "Вышла версия " + rel.Version + (rel.Size > 0 ? string.Format(" ({0:N1} МБ)", rel.Size / 1048576.0) : "") + ". Скачать и обновить?";
            updateCard.Visible = true;
        }

        // Кнопка «Проверить обновления»
        void CheckUpdatesNow()
        {
            Log.Head("Обновления");
            Log.Info("Сейчас установлена версия " + BuildInfo.Version + " от " + Updater.BuildDate + ".");
            string v;
            if (Updater.NewerAvailable(out v))
            {
                CheckForUpdate();
                Log.Ok("В папке программы есть новая сборка " + v + " — нажми «Обновить сейчас» слева.");
                return;
            }
            if (!Updater.OnlineConfigured)
            {
                Log.Dim("Обновления через интернет ещё не настроены. Новые сборки в папке программы подхватываются сами.");
                return;
            }
            string err;
            var rel = Updater.CheckOnline(out err);
            if (rel == null) { Log.Warn("Не получилось проверить обновления: " + err + "."); return; }
            if (Updater.IsNewerThanCurrent(rel.Version))
            {
                ShowOnlineUpdate(rel);
                Log.Ok("Вышла версия " + rel.Version + " — нажми «Обновить сейчас» слева.");
                foreach (var line in (rel.Notes ?? "").Replace("\r", "").Split('\n'))
                    if (line.Trim().Length > 0 && !line.StartsWith("SHA256")) Log.Tip(line.Trim());
            }
            else Log.Ok("У тебя последняя версия.");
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
                        Close();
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

        void LayoutContent()
        {
            int w = content.ClientSize.Width, h = content.ClientSize.Height;
            int titleH = Ui.Px(58);
            pageTitle.SetBounds(0, 0, w, titleH);
            bool noResult = currentPage == "monitor";
            resultTitle.Visible = !noResult;
            resultCard.Visible = !noResult;
            if (noResult)
            {
                // мониторинг — карточки на всю высоту, с прокруткой если не влезают
                int sw = w - SystemInformation.VerticalScrollBarWidth - Ui.Px(4);
                stack.AutoScroll = true;
                stack.AutoScrollMinSize = new Size(0, stack.Measure(sw));
                stack.SetBounds(0, titleH, w, Math.Max(Ui.Px(100), h - titleH));
            }
            else
            {
                stack.AutoScroll = false;
                stack.AutoScrollMinSize = Size.Empty;
                int sh = stack.Measure(w);
                stack.SetBounds(0, titleH, w, sh);
                int y = titleH + sh;
                int rh = Ui.Px(40);
                resultTitle.SetBounds(Ui.Px(2), y, w, rh);
                y += rh + Ui.Px(8);
                resultCard.SetBounds(0, y, w, Math.Max(Ui.Px(120), h - y));
            }
            stack.PerformLayout();
        }

        // ---------- мониторинг
        string currentPage;
        MetricCard gpuCard, cpuCard, memCard, procCard;
        int cpuCores;
        Timer monTimer;

        static string N0(double v, string unit) { return double.IsNaN(v) ? "—" : v.ToString("0") + unit; }
        static string N1(double v, string unit) { return double.IsNaN(v) ? "—" : v.ToString("0.0") + unit; }

        void RefreshMonitor()
        {
            var s = SysMonitor.Latest;
            var g = s.Gpu;
            gpuCard.Title = g.Ok ? g.Name : "Видеокарта";
            gpuCard.Value = g.Ok ? N0(g.Temp, " °C") + "   ·   " + N0(g.Util, " %") : "нет данных";
            gpuCard.Sub = g.Ok ? (g.Throttle.Count > 0 ? "Сбрасывает частоты: " + string.Join(", ", g.Throttle) : "Температура · загрузка. Частоты не ограничены.") : "Подробности есть только для видеокарт NVIDIA (через утилиту nvidia-smi).";
            gpuCard.Details = new List<string[]> {
                new[] { "Ядро", N0(g.CoreMHz, " МГц") + " из " + N0(g.MaxCoreMHz, "") },
                new[] { "Память", N0(g.MemMHz, " МГц") },
                new[] { "Видеопамять", N1(g.VramUsedMB / 1024, "") + " из " + N1(g.VramTotalMB / 1024, " ГБ") },
                new[] { "Мощность", N0(g.PowerW, " Вт") + " из " + N0(g.PowerLimitW, " Вт") },
                new[] { "Вентилятор", N0(g.FanPct, " %") },
                new[] { "Запас до перегрева", N0(g.TempHeadroom, " °C") },
                new[] { "Режим", g.PState + (double.IsNaN(g.PcieGen) ? "" : string.Format(" · PCIe {0:0}.0 x{1:0}", g.PcieGen, g.PcieWidth)) },
                new[] { "Загрузка памяти", N0(g.MemUtil, " %") },
                new[] { "Максимум", N0(SysMonitor.PeakGpuTemp, " °C") + " · " + N0(SysMonitor.PeakGpuUtil, " %") + " · " + N0(SysMonitor.PeakGpuPower, " Вт") }
            };
            gpuCard.Graph = SysMonitor.Hist(SysMonitor.HistGpuTemp);
            gpuCard.GraphMax = 100;
            gpuCard.GraphLabel = "температура за минуту";

            cpuCard.Value = N0(s.CpuUsage, " %") + "   ·   " + (double.IsNaN(s.CpuMHz) ? "—" : (s.CpuMHz / 1000).ToString("0.00") + " ГГц");
            cpuCard.Sub = double.IsNaN(s.CpuTemp) ? (SysMonitor.CpuTempNote ?? "Загрузка · частота") : "Датчик ACPI (материнская плата): " + N0(s.CpuTemp, " °C");
            if (cpuCores == 0)
            {
                cpuCores = (int)Util.L(Util.P(Util.Wmi("SELECT NumberOfCores FROM Win32_Processor").FirstOrDefault(), "NumberOfCores"));
                if (cpuCores == 0) cpuCores = -1;
            }
            var cd = new List<string[]>();
            cd.Add(new[] { "Ядер / потоков", (cpuCores > 0 ? cpuCores + " / " : "") + Environment.ProcessorCount });
            cd.Add(new[] { "Базовая частота", N0(s.CpuBaseMHz, " МГц") });
            cd.Add(new[] { "Максимум", N0(SysMonitor.PeakCpu, " %") });
            if (s.Cores.Length > 0)
            {
                var busiest = s.Cores.Select((v, i) => new { v, i }).OrderByDescending(x => x.v).Take(3).ToList();
                cd.Add(new[] { "Самые загруженные", string.Join(", ", busiest.Select(x => "№" + (x.i + 1) + " " + x.v.ToString("0") + "%")) });
                cd.Add(new[] { "Загружено больше 80%", s.Cores.Count(v => v > 80) + " из " + s.Cores.Length });
                cd.Add(new[] { "Простаивает", s.Cores.Count(v => v < 5) + " из " + s.Cores.Length });
            }
            cpuCard.Details = cd;
            cpuCard.Graph = SysMonitor.Hist(SysMonitor.HistCpu);
            cpuCard.GraphLabel = "загрузка за минуту";

            memCard.Value = N1(s.RamUsedGB, "") + " из " + N1(s.RamTotalGB, " ГБ") + "   ·   " + N0(s.RamPct, " %");
            memCard.Sub = "Оперативная память · диск · сеть";
            memCard.Details = new List<string[]> {
                new[] { "Свободно ОЗУ", N1(s.RamTotalGB - s.RamUsedGB, " ГБ") },
                new[] { "Максимум ОЗУ", N0(SysMonitor.PeakRam, " %") },
                new[] { "Диск занят", N0(s.DiskPct, " %") },
                new[] { "Чтение", N1(s.DiskReadMBs, " МБ/с") },
                new[] { "Запись", N1(s.DiskWriteMBs, " МБ/с") },
                new[] { "Сеть: приём", N1(s.NetDownMbit, " Мбит/с") },
                new[] { "Сеть: отдача", N1(s.NetUpMbit, " Мбит/с") }
            };
            memCard.Graph = SysMonitor.Hist(SysMonitor.HistRam);
            memCard.GraphLabel = "занятость ОЗУ за минуту";

            string game = Profiles.ActiveGameName;
            procCard.Value = game != null ? "Играешь: " + game : (s.TopCpu.Count > 0 ? s.TopCpu[0].Key : "—");
            procCard.Sub = "Кто сейчас больше всех грузит процессор";
            procCard.Details = s.TopCpu.Select(kv => new[] { kv.Key, kv.Value.ToString("0.0") + " %" }).ToList();
            procCard.Graph = new double[0];
            procCard.GraphLabel = "";
            foreach (var c in new Control[] { gpuCard, cpuCard, memCard, procCard }) c.Invalidate();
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

        RoundButton Btn(string text, bool accent, Action onClick)
        {
            var b = new RoundButton();
            b.Accent = accent;
            b.Text = text;
            b.Height = Ui.Px(34);
            b.FitWidth(130);
            b.Click += delegate { onClick(); };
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
            pageTitles["home"] = "Обзор";
            pages["home"] = new Control[] {
                new SettingRow(Glyph.Refresh, "Проверка компьютера",
                    "Видеокарта, процессор, память, питание, сеть и фоновые программы — что мешает играм. Ничего не меняет.",
                    Btn("Проверить", true, delegate { Busy(delegate { ClearOut(); Checks.Run(); }); }))
            };

            // Мониторинг
            gpuCard = new MetricCard(Glyph.Display, "Видеокарта");
            cpuCard = new MetricCard(Glyph.Chip, "Процессор");
            memCard = new MetricCard(Glyph.Memory, "Память, диск и сеть");
            procCard = new MetricCard(Glyph.Chart, "Нагрузка");
            procCard.Columns = 2;
            pageTitles["monitor"] = "Мониторинг";
            pages["monitor"] = new Control[] {
                gpuCard, cpuCard, memCard, procCard,
                new SettingRow(Glyph.Refresh, "Максимальные значения",
                    "Считаются с момента открытия этого раздела (или с начала игры, если работает профиль игры).",
                    Btn("Сбросить", false, delegate { SysMonitor.ResetPeaks(); RefreshMonitor(); }))
            };

            // Профили игр
            var tgAuto = Toggle();
            tgAuto.Checked = Profiles.AutoEnabled;
            tgAuto.CheckedChanged += delegate
            {
                Profiles.AutoEnabled = tgAuto.Checked;
                Profiles.SaveSettings();
                if (Profiles.AutoEnabled) StartProfilesWatcher();
            };
            pageTitles["profiles"] = "Профили игр";
            pages["profiles"] = new Control[] {
                new SettingRow(Glyph.Chip, "Твой ПК и советы по настройкам",
                    "Программа определяет класс компьютера и подсказывает настройки графики для каждой игры — под твоё железо.",
                    Btn("Советы", true, delegate { Busy(delegate { ClearOut(); Profiles.ShowAdvice(); }); })),
                new SettingRow(Glyph.Game, "Автоматически при запуске игры",
                    "Пока программа открыта (можно свернуть): игре — повышенный приоритет, питание — на максимум, для VR — приоритет VR. После игры всё вернётся и появится сводка.",
                    tgAuto),
                new SettingRow(Glyph.List, "Игры и профили",
                    "Нашёл игры в Steam и Epic. У каждой — профиль «Качество», «Максимум FPS» или «VR»; можно поменять.",
                    Btn("Настроить…", false, StartProfilesDialog))
            };

            tgPower = Toggle(); tgGameMode = Toggle(); tgDvr = Toggle();
            pageTitles["boost"] = "Ускорение ПК";
            pages["boost"] = new Control[] {
                new SettingRow(Glyph.Power, "Питание на максимум", "Без экономии энергии для процессора, USB, Wi-Fi и PCIe — без просадок частот в играх", tgPower),
                new SettingRow(Glyph.Game, "Игровой режим Windows", "Windows отдаёт игре приоритет и не мешает обновлениями", tgGameMode),
                new SettingRow(Glyph.Video, "Выключить запись Xbox Game Bar", "Меньше фоновой нагрузки. Win+Alt+R перестанет записывать видео", tgDvr),
                new SettingRow(null, "Применить включённое", "Всё можно вернуть в разделе «Откат и обновления»", Btn("Ускорить", true, StartOptimize))
            };

            pageTitles["prep"] = "Перед игрой";
            pages["prep"] = new Control[] {
                new SettingRow(Glyph.Game, "Закрыть лишнее перед игрой",
                    "Выбираешь программы, которые закрыть, — освободятся память и процессор. VR-программы, если запущены, получат высокий приоритет.",
                    Btn("Выбрать программы…", true, StartGamePrep))
            };

            pageTitles["vr"] = "VR";
            pages["vr"] = new Control[] {
                new SettingRow(Glyph.View, "Проверка VR",
                    "VR-программы, сеть для беспроводного VR и советы для Quest Link, Virtual Desktop и SteamVR. Ничего не меняет.",
                    Btn("Проверить", true, delegate { Busy(delegate { ClearOut(); Checks.RunVr(); }); })),
                new SettingRow(Glyph.Display, "VR-программы на мощную видеокарту",
                    "Важно для ноутбуков с двумя видеокартами: SteamVR, Quest Link и Virtual Desktop будут работать на дискретной.",
                    Btn("Включить", true, StartVrGpu)),
                new SettingRow(Glyph.Speed, "Высокий приоритет для VR",
                    "Поднимает приоритет SteamVR, Quest Link и Virtual Desktop. Нажимай, когда VR уже запущен.",
                    Btn("Поднять", true, delegate { Busy(delegate { ClearOut(); Actions.GamePrep(new List<AppUsage>()); }); }))
            };

            string ab = Overclock.AfterburnerPath;
            pageTitles["oc"] = "Разгон видеокарты";
            pages["oc"] = new Control[] {
                new SettingRow(Glyph.Info, "Текущий разгон и сколько можно",
                    "Насколько сейчас подняты частоты, пределы драйвера, запас по мощности и температуре и сколько обычно держит твоя модель. Ничего не меняет.",
                    Btn("Показать", true, delegate { Busy(delegate { ClearOut(); Overclock.ShowStatus(); }); })),
                new SettingRow(Glyph.Power, "Автонастройка NVIDIA — рекомендую",
                    "NVIDIA сама подберёт и проверит стабильный разгон именно для твоей видеокарты. Безопасно, отключается в один клик.",
                    Btn("Открыть NVIDIA App", true, delegate { Busy(delegate { ClearOut(); Overclock.OpenNvidiaApp(); }); })),
                new SettingRow(Glyph.Speed, "MSI Afterburner — вручную или OC Scanner",
                    ab != null ? "Ручной разгон ползунками и автоматический подбор частот (OC Scanner)."
                               : "Ручной разгон и автоматический подбор частот (OC Scanner). Не установлен — откроется официальный сайт MSI.",
                    Btn(ab != null ? "Открыть" : "Скачать с сайта MSI", false, delegate { Busy(delegate { ClearOut(); Overclock.OpenAfterburner(); }); })),
                new SettingRow(Glyph.Help, "Почему программа не разгоняет сама?",
                    "Коротко о том, как устроен разгон и почему так безопаснее.",
                    Btn("Подробнее", false, delegate { MessageBox.Show(this, Overclock.WhyHelp, "Разгон видеокарты", MessageBoxButtons.OK, MessageBoxIcon.Information); }))
            };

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

            pageTitles["nvidia"] = "NVIDIA";
            pages["nvidia"] = new Control[] {
                new SettingRow(Glyph.Display, "Настройки видеокарты",
                    "Электропитание, задержка, качество текстур, V-Sync и DLSS 4.5 — каждая настройка отдельно, с подсказками и готовыми профилями.",
                    Btn("Открыть настройки…", true, StartNvidia))
            };

            pageTitles["restore"] = "Откат и обновления";
            pages["restore"] = new Control[] {
                new SettingRow(Glyph.History, "Вернуть как было",
                    "Всё, что меняла программа, можно вернуть целиком или по отдельным пунктам.",
                    Btn("Выбрать, что вернуть…", true, StartRestore)),
                new SettingRow(Glyph.Download, "Обновления",
                    "Версия " + BuildInfo.Version + " от " + Updater.BuildDate + ". " +
                    (Updater.OnlineConfigured ? "Новые версии скачиваются с GitHub." : "Новые сборки в папке программы подхватываются сами."),
                    Btn("Проверить обновления", false, delegate { Busy(delegate { ClearOut(); CheckUpdatesNow(); }); })),
                new SettingRow(Glyph.Copy, "Скопировать отчёт",
                    "Текст из блока «Результат» — чтобы отправить в чат, если нужна помощь.",
                    Btn("Скопировать", false, CopyReport))
            };
        }

        void ShowPage(string key)
        {
            if (key != currentPage)
            {
                if (currentPage == "monitor") { SysMonitor.Release(); monTimer.Stop(); }
                if (key == "monitor") { SysMonitor.Acquire(); RefreshMonitor(); monTimer.Start(); }
            }
            currentPage = key;
            pageTitle.Text = pageTitles[key];
            stack.SuspendLayout();
            stack.Controls.Clear();
            stack.Controls.AddRange(pages[key]);
            stack.ResumeLayout();
            foreach (var n in nav) n.Selected = (string)n.Tag == key;
            content.PerformLayout();
            content.Invalidate(true);
        }

        // ---------- вывод в «Результат»
        void WriteLine(string text, string kind)
        {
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
            Application.DoEvents();
        }

        void Busy(Action action)
        {
            foreach (var b in buttons) b.Enabled = false;
            Cursor = Cursors.WaitCursor;
            try { action(); }
            catch (Exception ex) { ErrorLog.Write("действие", ex); Log.Bad("Ошибка: " + ex.Message + " (подробности — в " + ErrorLog.FilePath + ")"); }
            finally
            {
                foreach (var b in buttons) b.Enabled = true;
                Cursor = Cursors.Default;
            }
        }

        void ClearOut() { rtb.Clear(); }

        void ShowMsg(string text)
        {
            MessageBox.Show(this, text, "Игровой оптимизатор", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        bool AskYesNo(string text)
        {
            return MessageBox.Show(this, text, "Игровой оптимизатор", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        }

        // ---------- действия
        void StartOptimize()
        {
            var items = new List<string>();
            if (tgPower.Checked) items.Add("•  схема питания «VR Optimizer» — максимальная производительность");
            if (tgGameMode.Checked) items.Add("•  игровой режим Windows — включить");
            if (tgDvr.Checked) items.Add("•  запись игр Xbox Game Bar — выключить");
            if (items.Count == 0) { ShowMsg("Включи хотя бы один пункт."); return; }
            if (!AskYesNo("Будет изменено:\n\n" + string.Join("\n", items) + "\n\nВсё можно вернуть в разделе «Откат и обновления».\n\nПродолжить?")) return;
            bool p = tgPower.Checked, g = tgGameMode.Checked, d = tgDvr.Checked;
            Busy(delegate { ClearOut(); Actions.Optimize(p, g, d, false); });
        }

        void StartRebootToBios()
        {
            if (!AskYesNo("Компьютер перезагрузится прямо в BIOS через 5 секунд.\n\nСохрани всё открытое перед этим.\n\nПерезагрузить?")) return;
            bool ok = false;
            Busy(delegate { ClearOut(); ok = Ram.RebootToBios(); });
            if (ok || !Util.IsAdmin()) return;
            if (AskYesNo("Напрямую в BIOS не получилось.\n\nМожно перезагрузить в меню «Особые варианты загрузки» Windows — оттуда тоже можно попасть в BIOS (подсказка будет в «Результате»).\n\nПерезагрузить через 5 секунд?"))
                Busy(delegate { Ram.RebootToAdvancedStartup(); });
        }

        List<GameInfo> foundGames;

        void StartProfilesWatcher()
        {
            var t = new System.Threading.Thread(delegate ()
            {
                try { foundGames = Profiles.FindGames(); Profiles.StartWatcher(foundGames); } catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        void StartProfilesDialog()
        {
            List<GameInfo> games = null;
            PcTier tier = null;
            Busy(delegate { games = Profiles.FindGames(); tier = Profiles.GetTier(); });
            if (games == null) return;
            using (var d = new ProfilesDialog(games, tier))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
            }
            foundGames = games;
            Profiles.StartWatcher(games);
            ClearOut();
            WriteLine("Профили сохранены", "head");
            foreach (var k in new[] { "quality", "fps", "vr" })
            {
                var names = games.Where(g => g.Effective == k).Select(g => g.Name).ToList();
                if (names.Count > 0) WriteLine("«" + Profiles.KindNames[k] + "»: " + string.Join(", ", names), "ok");
            }
            if (!Profiles.AutoEnabled) WriteLine("Чтобы профили включались сами при запуске игры — включи «Автоматически при запуске игры».", "tip");
        }

        void StartVrGpu()
        {
            if (!AskYesNo("SteamVR, Quest Link и Virtual Desktop будут всегда запускаться на мощной видеокарте.\n\nВернуть можно в разделе «Откат и обновления».\n\nПродолжить?")) return;
            Busy(delegate { ClearOut(); Actions.Optimize(false, false, false, true); });
        }

        void StartGamePrep()
        {
            var apps = Info.GetHeavyApps(true, 0).Where(a => !Info.ProtectedNames.Contains(a.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            var labels = apps.Select(a => a.Title + "   ·   " + Util.FormatSize(a.MB)).ToList();
            var sel = ChoiceDialog.Show(this, "Перед игрой",
                "Отметь программы, которые можно закрыть на время игры — они освободят память и процессор.\n" +
                "Они закроются как по крестику, так что несохранённое лучше сохранить заранее.\n" +
                "Даже если ничего не отмечать, VR-программы получат высокий приоритет.",
                labels, null, "Закрыть отмеченные и ускорить VR", "accent", "Открытых программ нет — закрывать нечего", 640);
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
            var labels = items.Select(it => (it.Rec ? "★   " : "      ") + it.Title + "   ·   " + (it.MB > 0 ? Util.FormatSize(it.MB) : "сейчас не запущено")).ToList();
            var checks = items.Select(it => it.Rec).ToList();
            var sel = ChoiceDialog.Show(this, "Освободить память",
                "Это программы и службы, которые сами запускаются вместе с Windows и сидят в оперативной памяти.\n" +
                "★ — рекомендую выключить: для игр и VR не нужно, галочки уже стоят. Без звёздочки — по желанию.\n" +
                "Выключение — не навсегда: программы не удаляются (кроме Copilot), их просто убирают из автозапуска.\n" +
                "Любой пункт возвращается в разделе «Откат и отчёт».",
                labels, checks, "Выключить отмеченное", "accent", "Пусто", 900);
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
            if (groups.Count == 0) { ShowMsg("Возвращать нечего — программа ещё ничего не меняла (или всё уже возвращено)."); return; }
            var titles = groups.Select(g => b.GroupTitle(g)).ToList();
            var sel = ChoiceDialog.Show(this, "Вернуть как было",
                "Отметь, что вернуть как было до оптимизации. Неотмеченное останется как сейчас — его можно вернуть потом.",
                titles, groups.Select(g => true).ToList(), "Вернуть отмеченное", "accent", "Пусто", 700);
            if (sel == null) return;
            if (sel.Count == 0) { ShowMsg("Ничего не отмечено — ничего не меняю."); return; }
            var chosen = sel.Select(i => groups[i]).ToList();
            Busy(delegate { ClearOut(); Actions.Restore(chosen); });
        }

        void CopyReport()
        {
            if (rtb.TextLength == 0) return;
            try
            {
                Clipboard.SetText(rtb.Text);
                ShowMsg("Отчёт скопирован. Если нужна помощь — вставь его в чат (Ctrl+V).");
            }
            catch { ShowMsg("Не получилось скопировать отчёт."); }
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
            sb.AppendLine(string.Format("overclock read: ok={0} err={1} core={2:0} ({3:0}..{4:0}) mem={5:0} ({6:0}..{7:0}) afterburner={8} nvidiaApp={9}", oc.Ok, oc.Error, oc.CoreMHz, oc.CoreMinMHz, oc.CoreMaxMHz, oc.MemMHz, oc.MemMinMHz, oc.MemMaxMHz, Overclock.AfterburnerPath ?? "-", File.Exists(Overclock.NvidiaAppPath)));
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
            var gs = NvSmi.QueryOnce();
            sb.AppendLine(string.Format("nvidia-smi: ok={0} {1} temp={2} util={3} core={4}/{5} vram={6}/{7} power={8}/{9} (min {10} max {11} def {12}) fan={13} headroom={14} pcie={15}x{16} throttle=[{17}]",
                gs.Ok, gs.Name, gs.Temp, gs.Util, gs.CoreMHz, gs.MaxCoreMHz, gs.VramUsedMB, gs.VramTotalMB, gs.PowerW, gs.PowerLimitW, gs.PowerMinW, gs.PowerMaxW, gs.PowerDefaultW, gs.FanPct, gs.TempHeadroom, gs.PcieGen, gs.PcieWidth, string.Join(",", gs.Throttle)));
            sb.AppendLine("--- RAM ---"); sb.Append(capture(Ram.ShowInfo));
            sb.AppendLine("--- OC STATUS ---"); sb.Append(capture(Overclock.ShowStatus));
            sb.AppendLine("--- PROFILE ADVICE ---"); sb.Append(capture(Profiles.ShowAdvice));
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
            Log.Sink = WriteLine;

            sb.AppendLine("--- REPORT TEXT ---");
            sb.AppendLine(report);
            File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(true));
        }

        // ---------- снимки окна для проверки внешнего вида (окно за пределами экрана)
        public void Screenshots(string dir)
        {
            Directory.CreateDirectory(dir);
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-30000, -30000);
            ShowInTaskbar = false;
            Show();
            Application.DoEvents();
            foreach (var key in new[] { "home", "monitor", "boost", "prep", "profiles", "memory", "nvidia", "oc", "vr", "restore" })
            {
                ShowPage(key);
                Application.DoEvents();
                if (key == "monitor")
                {
                    Util.Wait(3.5);   // дать мониторингу собрать данные
                    RefreshMonitor();
                    content.PerformLayout();
                    Application.DoEvents();
                }
                Snap(this, Path.Combine(dir, "page-" + key + ".png"));
            }
            using (var pd = new ProfilesDialog(Profiles.FindGames(), Profiles.GetTier()))
            {
                pd.StartPosition = FormStartPosition.Manual;
                pd.Location = new Point(-30000, -30000);
                pd.Show();
                Application.DoEvents();
                Snap(pd, Path.Combine(dir, "profiles-dialog.png"));
                pd.Close();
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
