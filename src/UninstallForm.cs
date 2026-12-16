using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Окно удаления: что будет удалено и что останется. Галочка — оставить историю игр и отчёты.
    class UninstallForm : Form
    {
        readonly Label removeText, keepText;
        readonly CheckBox keepHistory;

        public bool KeepHistory { get { return keepHistory.Checked; } }

        public UninstallForm(string dir)
        {
            Text = Lang.T("Удалить «Игровой оптимизатор»?");
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Ui.Px(580), Ui.Px(560));
            try { Icon = AppIcon.Load(32); } catch { }

            int pad = Ui.Px(20), w = ClientSize.Width - pad * 2;
            var intro = new Label
            {
                Text = Lang.T("Перед удалением программа вернёт настройки Windows и NVIDIA, которые она меняла."),
                Font = Theme.Body, ForeColor = Theme.TextSecondary, Location = new Point(pad, Ui.Px(16)), Size = new Size(w, Ui.Px(40))
            };
            var removeHead = new Label { Text = Lang.T("Будет удалено"), Font = Theme.Semibold, ForeColor = Theme.Text, Location = new Point(pad, Ui.Px(66)), AutoSize = true };
            removeText = new Label { Font = Theme.Body, ForeColor = Theme.Text, Location = new Point(pad, Ui.Px(92)), Size = new Size(w, Ui.Px(170)) };
            var keepHead = new Label { Text = Lang.T("Останется"), Font = Theme.Semibold, ForeColor = Theme.Text, Location = new Point(pad, Ui.Px(282)), AutoSize = true };
            keepText = new Label { Font = Theme.Body, ForeColor = Theme.Text, Location = new Point(pad, Ui.Px(308)), Size = new Size(w, Ui.Px(120)) };
            keepHistory = new CheckBox
            {
                Text = Lang.T("Оставить историю игр, отчёты и профили игр"),
                Font = Theme.Body, ForeColor = Theme.Text, Location = new Point(pad, Ui.Px(440)), AutoSize = true
            };
            keepHistory.CheckedChanged += delegate { UpdateLists(dir); };

            var ok = new RoundButton { Text = Lang.T("Удалить"), Accent = true, Height = Ui.Px(34) };
            ok.FitWidth(140);
            ok.Location = new Point(ClientSize.Width - pad - Ui.Px(300), Ui.Px(500));
            ok.Click += delegate { DialogResult = DialogResult.OK; Close(); };
            var cancel = new RoundButton { Text = Lang.T("Отмена"), Accent = false, Height = Ui.Px(34) };
            cancel.FitWidth(140);
            cancel.Location = new Point(ClientSize.Width - pad - Ui.Px(150), Ui.Px(500));
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };

            Controls.Add(intro);
            Controls.Add(removeHead);
            Controls.Add(removeText);
            Controls.Add(keepHead);
            Controls.Add(keepText);
            Controls.Add(keepHistory);
            Controls.Add(ok);
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
            UpdateLists(dir);
        }

        // Списки меняются вместе с галочкой: что удалится и что останется
        void UpdateLists(string dir)
        {
            var remove = new System.Collections.Generic.List<string>
            {
                Lang.F("Программа: {0} (файлы GameOptimizer*.exe)", dir),
                Lang.T("Ярлыки на рабочем столе и в меню «Пуск»"),
                Lang.T("Запись в «Установленных приложениях»"),
                Lang.T("Настройки программы в реестре (HKCU\\Software\\GameOptimizer)"),
                Lang.T("Автозапуск вместе с Windows, если был включён"),
            };
            var keep = new System.Collections.Generic.List<string>
            {
                Lang.T("Записи датчиков (CSV) в папке Documents\\GameOptimizer — это ваши файлы, программа их не трогает"),
                Lang.T("Журнал ошибок в %LOCALAPPDATA%\\VR-Optimizer"),
                Lang.T("Драйвер PawnIO (если ставили вместе с программой) — удаляется отдельно"),
            };
            if (KeepHistory)
                keep.Insert(1, Lang.T("История игр, отчёты и профили игр в %LOCALAPPDATA%\\VR-Optimizer"));
            else
                remove.Insert(remove.Count, Lang.T("История игр, отчёты и профили игр"));
            removeText.Text = "• " + string.Join("\n• ", remove.ToArray());
            keepText.Text = "• " + string.Join("\n• ", keep.ToArray());
        }
    }
}
