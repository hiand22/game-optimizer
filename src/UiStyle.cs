using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Кружки с цветами кнопок: «как в стиле» (Windows или Linux), готовые цвета и «свой» (палитра Windows)
    class ColorSwatches : Control
    {
        public static readonly Color[] Preset = {
            Color.Empty,                                   // по умолчанию для стиля
            ColorTranslator.FromHtml("#E95420"),           // оранжевый (как Ubuntu)
            ColorTranslator.FromHtml("#3584E4"),           // синий (как GNOME)
            ColorTranslator.FromHtml("#4CC2FF"),           // голубой
            ColorTranslator.FromHtml("#2EC27E"),           // зелёный
            ColorTranslator.FromHtml("#9141AC"),           // фиолетовый
            ColorTranslator.FromHtml("#E01B24"),           // красный
            ColorTranslator.FromHtml("#FF6FA8"),           // розовый
            ColorTranslator.FromHtml("#F6D32D")            // жёлтый
        };
        public Color Chosen = Color.Empty;                  // Empty — по умолчанию
        public event Action<Color> Picked;                  // Color.Empty — «по умолчанию»
        int hover = -1;
        int D { get { return Ui.Px(26); } }
        int Gap { get { return Ui.Px(8); } }

        public ColorSwatches()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            Cursor = Cursors.Hand;
            Size = new Size((Preset.Length + 1) * (D + Gap), D + Ui.Px(8));
        }

        Rectangle Cell(int i) { return new Rectangle(i * (D + Gap) + Ui.Px(3), Ui.Px(4), D, D); }
        int At(Point p) { for (int i = 0; i <= Preset.Length; i++) if (Cell(i).Contains(p)) return i; return -1; }

        protected override void OnMouseMove(MouseEventArgs e) { int h = At(e.Location); if (h != hover) { hover = h; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = At(e.Location);
            if (i < 0) return;
            Color c;
            if (i == Preset.Length)   // свой цвет — палитра Windows
            {
                using (var dlg = new ColorDialog { FullOpen = true, Color = Chosen.IsEmpty ? Theme.Accent : Chosen, AnyColor = true })
                {
                    if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
                    c = Color.FromArgb(dlg.Color.R, dlg.Color.G, dlg.Color.B);
                }
            }
            else c = Preset[i];
            Chosen = c;
            Invalidate();
            if (Picked != null) Picked(c);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            for (int i = 0; i <= Preset.Length; i++)
            {
                var r = Cell(i);
                bool custom = i == Preset.Length;
                Color c = custom ? (IsCustom ? Chosen : Theme.Control) : Preset[i].IsEmpty ? Theme.DefaultAccent : Preset[i];
                using (var b = new SolidBrush(c)) g.FillEllipse(b, r);
                if (custom)   // «+» — свой цвет
                    using (var pen = new Pen(IsCustom ? Theme.AccentText : Theme.TextSecondary, Ui.Px(2)))
                    {
                        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, k = r.Width * 0.22f;
                        g.DrawLine(pen, cx - k, cy, cx + k, cy); g.DrawLine(pen, cx, cy - k, cx, cy + k);
                    }
                if (i == 0)   // «по умолчанию» — буква A
                    TextRenderer.DrawText(g, "A", Theme.Small, r, Theme.AccentTextFor(c), c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                bool sel = custom ? IsCustom : (Preset[i].IsEmpty ? Chosen.IsEmpty : Preset[i].ToArgb() == Chosen.ToArgb());
                if (sel || i == hover)
                    using (var pen = new Pen(sel ? Theme.Text : Theme.TextDim, Ui.Px(2)))
                        g.DrawEllipse(pen, r.X - Ui.Px(3), r.Y - Ui.Px(3), r.Width + Ui.Px(6), r.Height + Ui.Px(6));
            }
        }

        bool IsCustom { get { return !Chosen.IsEmpty && !Preset.Any(p => !p.IsEmpty && p.ToArgb() == Chosen.ToArgb()); } }
    }

    // «Настройки» → «Оформление»: стиль, прозрачность окна, цвет кнопок
    partial class MainForm
    {
        Segmented styleSeg, glassSeg;
        ColorSwatches swatches;

        Control[] BuildStyleRows()
        {
            styleSeg = new Segmented(new[] { "Windows 11", "Linux" });
            styleSeg.Selected = Array.IndexOf(Theme.Styles, Theme.Style);
            styleSeg.ItemClicked += delegate
            {
                string s = Theme.Styles[styleSeg.Clicked];
                if (s == Theme.Style || noSideEffects) return;
                AppSettings.SetString("Style", s);
                AppSettings.SetString("Accent", "");          // у каждого стиля свой цвет по умолчанию
                RestartApp("смена стиля");
            };
            buttons.Add(styleSeg);

            glassSeg = new Segmented(new[] { "Выкл", "Лёгкая", "Сильная" });
            glassSeg.Selected = Math.Max(0, Array.IndexOf(Theme.Opacities, Theme.WindowOpacity));
            glassSeg.ItemClicked += delegate
            {
                int i = glassSeg.Clicked;
                glassSeg.Selected = i;
                AppSettings.SetString("Glass", i.ToString());
                Theme.WindowOpacity = Theme.Opacities[i];
                if (!noSideEffects) Opacity = Theme.WindowOpacity;   // сразу, без перезапуска
            };
            buttons.Add(glassSeg);

            swatches = new ColorSwatches();
            Color saved;
            if (Theme.TryParseColor(AppSettings.GetString("Accent"), out saved)) swatches.Chosen = saved;
            swatches.Picked += delegate(Color c)
            {
                AppSettings.SetString("Accent", c.IsEmpty ? "" : ColorTranslator.ToHtml(Color.FromArgb(c.R, c.G, c.B)));
                Theme.SetAccent(c.IsEmpty ? Theme.DefaultAccent : c);
                Invalidate(true);   // все кнопки и переключатели — новым цветом, сразу
            };

            return new Control[] {
                new SettingRow(Glyph.View, "Стиль оформления",
                    "«Windows 11» — как «Параметры» Windows. «Linux» — как окно Linux-версии: светлее карточки, круглее углы, оранжевые кнопки. Рамка окна остаётся от Windows. После выбора программа перезапустится.", styleSeg),
                new SettingRow(Glyph.Display, "Прозрачность окна",
                    "Сквозь окно немного видно то, что за ним. Меняется сразу.", glassSeg),
                new SettingRow(Glyph.Settings, "Цвет кнопок",
                    "«A» — по умолчанию для стиля (в «Windows 11» — цвет акцента Windows), «+» — любой свой цвет. Меняется сразу.", swatches)
            };
        }

        // Перезапуск программы (смена языка или стиля): все надписи, цвета и размеры пересчитаются
        void RestartApp(string why)
        {
            try
            {
                int pid;
                using (var me = Process.GetCurrentProcess()) pid = me.Id;
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, (Util.IsAdmin() ? "--elevated " : "") + "--wait-pid " + pid)
                    { UseShellExecute = true, WorkingDirectory = Updater.Dir });
                ExitApp();
            }
            catch (Exception ex) { ErrorLog.Write(why, ex); ShowMsg("Не получилось перезапустить: " + ex.Message); }
        }
    }
}
