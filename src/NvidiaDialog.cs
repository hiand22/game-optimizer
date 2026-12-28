using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Окно «NVIDIA: картинка и FPS»: каждая настройка отдельно, со списком вариантов и подсказкой «?»
    class NvidiaDialog : Form
    {
        readonly List<ComboBox> combos = new List<ComboBox>();
        readonly List<Label> titles = new List<Label>();
        readonly List<int> initial = new List<int>();
        readonly List<List<NvChoice>> options = new List<List<NvChoice>>();
        readonly Label changedLbl;
        public readonly List<KeyValuePair<NvControl, NvChoice>> Changes = new List<KeyValuePair<NvControl, NvChoice>>();

        public int ControlCount { get { return combos.Count; } }

        public NvidiaDialog(Dictionary<uint, NvValue> state)
        {
            Text = Lang.T("NVIDIA: картинка и FPS");
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            var wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(Ui.Px(960), wa.Width - 40), Math.Min(Ui.Px(820), wa.Height - 40));
            MinimumSize = new Size(Math.Min(Ui.Px(700), wa.Width - 40), Math.Min(Ui.Px(420), wa.Height - 40));
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            Load += delegate { Native.DarkTitle(Handle); };

            var outer = new TableLayoutPanel();
            outer.Dock = DockStyle.Fill;
            outer.ColumnCount = 1;
            outer.RowCount = 2;
            outer.Padding = new Padding(Ui.Px(16));
            outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(outer);

            var scroll = new Panel();
            scroll.Dock = DockStyle.Fill;
            scroll.AutoScroll = true;
            scroll.Margin = new Padding(0);
            Native.DarkControl(scroll);
            outer.Controls.Add(scroll, 0, 0);

            var grid = new TableLayoutPanel();
            grid.AutoSize = true;
            grid.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            grid.ColumnCount = 3;
            grid.Location = new Point(0, 0);
            grid.Margin = new Padding(0);
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.Px(320)));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.Px(490)));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.Px(50)));
            scroll.Controls.Add(grid);

            AddSpan(grid, Ui.NewLabel(
                "Это те же настройки, что в Панели управления NVIDIA → «Управление параметрами 3D» → «Глобальные параметры».\n" +
                "Они действуют на все игры, включая VR. Любой пункт возвращается кнопкой «Вернуть как было».",
                10f, "#C5C5C5", false, 0, 790));

            // Готовые профили
            var preset = NewCombo();
            preset.Items.Add(Lang.T("— выбери, чтобы заполнить всё сразу —"));
            foreach (var n in Nv.PresetNames) preset.Items.Add(Lang.T(n));
            preset.SelectedIndex = 0;
            // Строка под списком: что важно знать о выбранном профиле (выгода и цена); для остальных профилей пуста
            var presetHint = Ui.NewLabel("", 10f, "#C5C5C5", false, 4, 790);
            presetHint.Visible = false;
            preset.SelectedIndexChanged += delegate
            {
                int p = preset.SelectedIndex - 1;
                if (p < 0) { presetHint.Visible = false; return; }
                for (int i = 0; i < combos.Count && i < Nv.Presets[p].Length; i++) combos[i].SelectedIndex = Nv.Presets[p][i];
                presetHint.Text = Nv.PresetHints[p];
                presetHint.Visible = Nv.PresetHints[p].Length > 0;
            };
            AddRow(grid, Ui.NewLabel("Готовый профиль:", 11f, "#FFFFFF", true, 16), preset, null);
            AddSpan(grid, Ui.NewLabel(
                "В списках выбрано то, что уже стоит в драйвере («← сейчас»). Меняется только то, что ты переключишь. " +
                "Жёлтым подсвечено то, что изменится. «?» — что делает настройка и где её найти вручную.",
                9f, "#9096A0", false, 4, 790));
            AddSpan(grid, presetHint);

            string section = null;
            foreach (var c in Nv.Controls)
            {
                if (c.Section != section)
                {
                    section = c.Section;
                    AddSpan(grid, Ui.NewLabel(section, 13f, ColorTranslator.ToHtml(Theme.AccentInk), true, 18));
                }

                var opts = new List<NvChoice>(c.Choices);
                int cur = Nv.CurrentIndex(c, state);
                if (cur < 0)
                {
                    var own = new NvChoice { Text = "Своё значение — не менять" };
                    foreach (var id in c.Choices.SelectMany(ch => ch.Values.Keys).Distinct()) own.Values[id] = Nv.Effective(state, id);
                    opts.Add(own);
                    cur = opts.Count - 1;
                }

                var lbl = Ui.NewLabel(c.Title, 10.5f, "#F2F2F2", false, 10, 310);
                var cb = NewCombo();
                for (int i = 0; i < opts.Count; i++) cb.Items.Add(Lang.T(opts[i].Text) + (i == cur ? "   " + Lang.T("← сейчас") : ""));
                cb.SelectedIndex = cur;
                cb.SelectedIndexChanged += delegate { UpdateChanged(); };

                string help = c.Help, title = c.Title;
                var q = Ui.NewButton("?", "#3F4451", 36, 11f);
                q.Size = new Size(Ui.Px(34), Ui.Px(30));
                q.Padding = new Padding(0);
                q.TextAlign = ContentAlignment.MiddleCenter;
                q.Margin = new Padding(Ui.Px(8), Ui.Px(6), 0, 0);
                q.Click += delegate { MessageBox.Show(this, Lang.T(help), Lang.T(title), MessageBoxButtons.OK, MessageBoxIcon.Information); };

                combos.Add(cb);
                titles.Add(lbl);
                initial.Add(cur);
                options.Add(opts);
                AddRow(grid, lbl, cb, q);
            }

            // Кнопки внизу
            var bottom = new FlowLayoutPanel();
            bottom.FlowDirection = FlowDirection.RightToLeft;
            bottom.AutoSize = true;
            bottom.Dock = DockStyle.Fill;
            bottom.Margin = new Padding(0, Ui.Px(10), 0, 0);
            var cancel = Ui.NewButton("Отмена", "#4B5563", 120, 10.5f);
            var go = Ui.NewButton("Применить изменения", "#5E9400", 280, 10.5f);
            cancel.Margin = new Padding(Ui.Px(8), 0, 0, 0);
            go.Margin = new Padding(0);
            cancel.DialogResult = DialogResult.Cancel;
            go.Click += delegate { Collect(); DialogResult = DialogResult.OK; };
            changedLbl = Ui.NewLabel("Ничего не изменено", 10f, "#9096A0", false, 0, 320);
            changedLbl.Margin = new Padding(0, Ui.Px(12), Ui.Px(16), 0);
            bottom.Controls.Add(cancel);
            bottom.Controls.Add(go);
            bottom.Controls.Add(changedLbl);
            outer.Controls.Add(bottom, 0, 1);
            CancelButton = cancel;
        }

        void UpdateChanged()
        {
            int n = 0;
            for (int i = 0; i < combos.Count; i++)
            {
                bool ch = combos[i].SelectedIndex != initial[i];
                titles[i].ForeColor = Ui.Hex(ch ? "#FACC15" : "#F2F2F2");
                if (ch) n++;
            }
            if (changedLbl != null)
            {
                changedLbl.Text = n == 0 ? "Ничего не изменено" : "Будет изменено настроек: " + n;
                changedLbl.ForeColor = Ui.Hex(n == 0 ? "#9096A0" : "#FACC15");
            }
        }

        void Collect()
        {
            Changes.Clear();
            for (int i = 0; i < combos.Count; i++)
                if (combos[i].SelectedIndex != initial[i])
                    Changes.Add(new KeyValuePair<NvControl, NvChoice>(Nv.Controls[i], options[i][combos[i].SelectedIndex]));
        }

        // Для самопроверки: выбрать профиль и посчитать, что изменится
        public int SimulatePreset(int presetIndex)
        {
            for (int i = 0; i < combos.Count && i < Nv.Presets[presetIndex].Length; i++) combos[i].SelectedIndex = Nv.Presets[presetIndex][i];
            Collect();
            return Changes.Count;
        }

        static ComboBox NewCombo()
        {
            var cb = new ComboBox();
            cb.DropDownStyle = ComboBoxStyle.DropDownList;
            cb.FlatStyle = FlatStyle.Standard;
            cb.BackColor = Theme.Control;
            cb.ForeColor = Theme.Text;
            cb.Font = Theme.Body;
            cb.Width = Ui.Px(480);
            cb.DropDownWidth = Ui.Px(540);
            ComboFit.Attach(cb);
            Native.DarkControl(cb, "DarkMode_CFD");
            cb.Margin = new Padding(0, Ui.Px(8), 0, 0);
            return cb;
        }

        static void AddRow(TableLayoutPanel g, Control a, Control b, Control c)
        {
            int r = g.RowCount;
            g.RowCount = r + 1;
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            g.Controls.Add(a, 0, r);
            if (b != null) g.Controls.Add(b, 1, r);
            if (c != null) g.Controls.Add(c, 2, r);
        }

        static void AddSpan(TableLayoutPanel g, Control a)
        {
            int r = g.RowCount;
            g.RowCount = r + 1;
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            g.Controls.Add(a, 0, r);
            g.SetColumnSpan(a, 3);
        }
    }
}
