using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VrOptimizer
{
    // Отчёт для разработчика: что за компьютер, что было в «Результате» и последние ошибки.
    // Имя пользователя и компьютера убираются — отчёт может оказаться в открытом доступе (GitHub).
    static class Report
    {
        public static string Build(string resultText)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Игровой оптимизатор " + BuildInfo.Version + " (сборка " + BuildInfo.Stamp + ")");
            sb.AppendLine("Windows: " + WindowsVersion());
            try
            {
                var cpu = Util.Wmi("SELECT Name FROM Win32_Processor").FirstOrDefault();
                if (cpu != null) sb.AppendLine("Процессор: " + Util.S(Util.P(cpu, "Name")).Trim());
            }
            catch { }
            try
            {
                foreach (var g in Info.GetGpus())
                    sb.AppendLine("Видеокарта: " + g.Name + (string.IsNullOrEmpty(g.Driver) ? "" : " · драйвер " + g.Driver));
            }
            catch { }
            try
            {
                double ram = Util.L(Util.P(Util.Wmi("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault(), "TotalPhysicalMemory")) / 1073741824.0;
                if (ram > 0) sb.AppendLine(string.Format("Оперативная память: {0:0.0} ГБ", ram));
            }
            catch { }
            sb.AppendLine("Права администратора: " + (Util.IsAdmin() ? "есть" : "нет"));
            if (!string.IsNullOrWhiteSpace(resultText))
            {
                sb.AppendLine();
                sb.AppendLine("=== Что было в «Результате» ===");
                sb.AppendLine(resultText.Trim());
            }
            string errs = RecentErrors(12000);
            sb.AppendLine();
            sb.AppendLine("=== Последние ошибки программы (errors.log) ===");
            sb.AppendLine(errs.Length > 0 ? errs : "нет");
            return Anonymize(sb.ToString());
        }

        static string WindowsVersion()
        {
            try
            {
                const string k = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
                string name = Registry.GetValue(k, "ProductName", "Windows") as string ?? "Windows";
                string disp = Registry.GetValue(k, "DisplayVersion", "") as string ?? "";
                string build = Registry.GetValue(k, "CurrentBuild", "") as string ?? "";
                object ubr = Registry.GetValue(k, "UBR", null);
                int b;
                if (int.TryParse(build, out b) && b >= 22000) name = name.Replace("Windows 10", "Windows 11");   // в реестре Windows 11 до сих пор пишет «10»
                return (name + " " + disp).Trim() + " (сборка " + build + (ubr != null ? "." + ubr : "") + ")";
            }
            catch { return Environment.OSVersion.VersionString; }
        }

        static string RecentErrors(int maxChars)
        {
            try
            {
                if (!File.Exists(ErrorLog.FilePath)) return "";
                string t;
                using (var fs = new FileStream(ErrorLog.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs, Encoding.UTF8)) t = r.ReadToEnd();
                t = t.Trim();
                if (t.Length > maxChars) t = "…" + t.Substring(t.Length - maxChars);
                return t;
            }
            catch { return ""; }
        }

        static string ReplaceIgnoreCase(string s, string what, string with)
        {
            return Regex.Replace(s, Regex.Escape(what), with.Replace("$", "$$"), RegexOptions.IgnoreCase);
        }

        public static string Anonymize(string s)
        {
            try
            {
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(profile)) s = ReplaceIgnoreCase(s, profile.TrimEnd('\\'), @"C:\Users\<имя>");
                string user = Environment.UserName, pc = Environment.MachineName;
                if (!string.IsNullOrEmpty(user) && user.Length >= 3) s = ReplaceIgnoreCase(s, user, "<имя>");
                if (!string.IsNullOrEmpty(pc) && pc.Length >= 3) s = ReplaceIgnoreCase(s, pc, "<компьютер>");
            }
            catch { }
            return s;
        }

        public static bool CanSendOnline { get { return Updater.OnlineConfigured; } }

        // Страница «Новое обращение» на GitHub. В адресе — только заголовок и подсказка, сам отчёт вставляется из буфера обмена
        // Форма «Ошибка» на GitHub (.github/ISSUE_TEMPLATE/bug_report.yml): версия, система и железо уже заполнены,
        // сам отчёт программа копирует — человек вставляет его в поле «Текст из «Результата»»
        public static string IssueUrl()
        {
            string sys = Environment.OSVersion.Version.Build >= 22000 ? "Windows 11" : "Windows 10";
            var gpu = GpuVendor.MainGpu;
            string hw = string.Join(" · ", new[] { gpu != null ? gpu.Name : "", CpuInfo.Name, Laptop.IsLaptop ? "laptop" : "desktop" }.Where(s => !string.IsNullOrEmpty(s)));
            return "https://github.com/" + Updater.Repo + "/issues/new?template=bug_report.yml" +
                   "&title=" + Uri.EscapeDataString("[Bug] " + BuildInfo.Version + ": ") +
                   "&version=" + Uri.EscapeDataString(BuildInfo.Version) +
                   "&system=" + Uri.EscapeDataString(sys) +
                   "&hardware=" + Uri.EscapeDataString(hw);
        }

        public static void ShowDialog(IWin32Window owner, string resultText)
        {
            string text;
            var old = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try { text = Build(resultText); }
            finally { Cursor.Current = old; }
            using (var d = new ReportDialog(text))
            {
                if (owner == null) d.StartPosition = FormStartPosition.CenterScreen;
                d.ShowDialog(owner);
            }
        }
    }

    // Окно «Сообщить о проблеме»: показывает отчёт целиком и даёт отправить его через GitHub или сохранить в файл
    class ReportDialog : Form
    {
        readonly string report;

        public ReportDialog(string reportText)
        {
            report = reportText;
            Text = Lang.T("Сообщить о проблеме");
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false; ShowIcon = false;
            var wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(Ui.Px(820), wa.Width - 40), Math.Min(Ui.Px(640), wa.Height - 40));
            MinimumSize = new Size(Math.Min(Ui.Px(560), wa.Width - 40), Math.Min(Ui.Px(420), wa.Height - 40));
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            Load += delegate { Native.DarkTitle(Handle); };

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(Ui.Px(20)) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            var intro = Ui.NewLabel("Если что-то не работает или выдаёт ошибку — отправь этот отчёт разработчику, так её быстрее исправят. " +
                "Ниже всё, что он увидит: версия программы, Windows, железо, текст из «Результата» и последние ошибки. " +
                "Имя пользователя и компьютера убраны, паролей и личных файлов тут нет.", 10f, "#C5C5C5", false, 0, 760);
            intro.Margin = new Padding(0, 0, 0, Ui.Px(12));
            layout.Controls.Add(intro, 0, 0);

            var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(Ui.Px(12)), Margin = new Padding(0) };
            var box = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true,
                Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text,
                Font = new Font("Consolas", 9.5f), Text = report.Replace("\r\n", "\n").Replace("\n", "\r\n")
            };
            Native.DarkControl(box);
            card.Controls.Add(box);
            layout.Controls.Add(card, 0, 1);

            bool online = Report.CanSendOnline;
            var how = Ui.NewLabel(online
                ? "«Отправить через GitHub»: отчёт скопируется, и откроется форма, где версия и железо уже заполнены. Вставь отчёт (Ctrl+V), коротко напиши, что случилось, и нажми «Create». " +
                  "Нужен бесплатный аккаунт GitHub, и сообщение будет видно всем. Нет аккаунта — нажми «Сохранить в файл» и пришли файл разработчику любым способом."
                : "Нажми «Сохранить в файл» и пришли файл разработчику любым способом.", 9.5f, "#9D9D9D", false, 0, 760);
            how.Margin = new Padding(0, Ui.Px(10), 0, 0);
            layout.Controls.Add(how, 0, 2);

            var row = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, Ui.Px(12), 0, 0) };
            var close = Ui.NewButton("Закрыть", "#4B5563", 120, 10.5f);
            close.Margin = new Padding(Ui.Px(8), 0, 0, 0);
            close.DialogResult = DialogResult.Cancel;
            var save = Ui.NewButton("Сохранить в файл", "#4B5563", 190, 10.5f);
            save.Margin = new Padding(Ui.Px(8), 0, 0, 0);
            save.Click += delegate { SaveToFile(); };
            row.Controls.Add(close);
            row.Controls.Add(save);
            if (online)
            {
                var send = Ui.NewButton("Отправить через GitHub", "accent", 240, 10.5f);
                send.Margin = new Padding(0);
                send.Click += delegate { SendOnline(); };
                row.Controls.Add(send);
            }
            layout.Controls.Add(row, 0, 3);
            CancelButton = close;
            // текст отчёта не выделять целиком при открытии
            Shown += delegate { box.SelectionStart = 0; box.SelectionLength = 0; ActiveControl = close; };
        }

        void Say(string text, MessageBoxIcon icon) { MessageBox.Show(this, Lang.T(text), Text, MessageBoxButtons.OK, icon); }

        void SendOnline()
        {
            try { Clipboard.SetText(report); }
            catch { Say("Не получилось скопировать отчёт. Нажми «Сохранить в файл».", MessageBoxIcon.Warning); return; }
            if (Util.OpenUrl(Report.IssueUrl()))
                Say("Отчёт скопирован. В открывшейся форме версия и железо уже заполнены. Вставь отчёт (Ctrl+V), коротко напиши, что случилось, и нажми «Create».", MessageBoxIcon.Information);
            else
                Say("Отчёт скопирован, но браузер не открылся. Открой вручную: https://github.com/" + Updater.Repo + "/issues", MessageBoxIcon.Warning);
        }

        void SaveToFile()
        {
            using (var d = new SaveFileDialog())
            {
                d.Title = Lang.T("Сохранить отчёт");
                d.Filter = Lang.T("Текст (*.txt)|*.txt");
                d.FileName = "Отчёт — Игровой оптимизатор " + BuildInfo.Version + ".txt";
                d.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    File.WriteAllText(d.FileName, report, new UTF8Encoding(true));
                    Say("Сохранено: " + d.FileName, MessageBoxIcon.Information);
                }
                catch (Exception ex) { Say("Не получилось сохранить: " + ex.Message, MessageBoxIcon.Warning); }
            }
        }
    }
}
