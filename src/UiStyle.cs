using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Кружки с цветами кнопок: «как в стиле» (Windows или Linux), готовые цвета и «свой» (своё окно выбора цвета)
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
            if (i == Preset.Length)   // свой цвет — своё окно выбора (ColorPicker.cs)
            {
                Color picked;
                if (!ColorPickerDialog.Pick(FindForm(), Chosen.IsEmpty ? Theme.Accent : Chosen, out picked)) return;
                c = Color.FromArgb(picked.R, picked.G, picked.B);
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

    // Кружок с цветом фона, карточек или текста: нажал — выбираешь свой цвет (то же окно выбора, что у кнопок)
    class ColorButton : Control
    {
        public Color Shown = Color.Gray;                       // какой цвет сейчас
        public event Action<Color> Picked;

        public ColorButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            Cursor = Cursors.Hand;
            Size = new Size(Ui.Px(26) + Ui.Px(6), Ui.Px(26) + Ui.Px(8));
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            Color picked;
            if (!ColorPickerDialog.Pick(FindForm(), Shown, out picked)) return;
            Shown = Color.FromArgb(picked.R, picked.G, picked.B);
            Invalidate();
            if (Picked != null) Picked(Shown);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            var r = new Rectangle(Ui.Px(3), Ui.Px(4), Ui.Px(26), Ui.Px(26));
            using (var b = new SolidBrush(Shown)) g.FillEllipse(b, r);
            using (var pen = new Pen(Theme.TextDim, Ui.Px(1))) g.DrawEllipse(pen, r);
        }
    }

    // «Настройки» → «Оформление»: стиль, палитра, свои цвета, прозрачность и углы, цвет кнопок
    partial class MainForm
    {
        Segmented styleSeg, paletteSeg;
        FluentSlider glassSlider, cornerSlider;
        Label glassLabel, cornerLabel;
        ColorButton bgBtn, cardBtn, textBtn;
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

            // Палитра: готовые тёмные фоны (после выбора программа спросит, перезапустить ли её)
            paletteSeg = new Segmented(new[] { "Стандарт", "Графит", "Ночь", "Океан" });
            paletteSeg.Selected = Math.Max(0, Array.IndexOf(Theme.PaletteNames, AppSettings.GetString("Palette") ?? ""));
            paletteSeg.ItemClicked += delegate
            {
                if (noSideEffects) return;
                AppSettings.SetString("Palette", Theme.PaletteNames[paletteSeg.Clicked]);
                AskRestartForLook();
            };
            buttons.Add(paletteSeg);

            // Свои цвета: фон, карточки, текст (показываем текущие)
            bgBtn = new ColorButton { Shown = Theme.Bg };
            bgBtn.Picked += delegate(Color c) { if (noSideEffects) return; AppSettings.SetString("BgColor", ColorTranslator.ToHtml(c)); AskRestartForLook(); };
            cardBtn = new ColorButton { Shown = Theme.Card };
            cardBtn.Picked += delegate(Color c) { if (noSideEffects) return; AppSettings.SetString("CardColor", ColorTranslator.ToHtml(c)); AskRestartForLook(); };
            textBtn = new ColorButton { Shown = Theme.Text };
            textBtn.Picked += delegate(Color c) { if (noSideEffects) return; AppSettings.SetString("TextColor", ColorTranslator.ToHtml(c)); AskRestartForLook(); };

            // Прозрачность ползунком: от 70 % до 100 %, меняется сразу
            glassSlider = new FluentSlider { Width = Ui.Px(200), BackColor = Theme.Card };
            glassSlider.Setup(70, 100, 1, Theme.GlassPct);
            glassLabel = new Label { Text = Theme.GlassPct + " %", Font = Theme.Semibold, ForeColor = Theme.Text, AutoSize = true };
            glassSlider.ValueChanged += delegate
            {
                glassLabel.Text = glassSlider.Value + " %";
                if (noSideEffects) return;
                AppSettings.SetString("GlassPct", glassSlider.Value.ToString());
                Theme.GlassPct = glassSlider.Value;
                Theme.WindowOpacity = glassSlider.Value / 100.0;
                Opacity = Theme.WindowOpacity;   // сразу, без перезапуска
            };

            // Скругление углов: 0 — прямые, 100 — как сейчас; меняется сразу
            cornerSlider = new FluentSlider { Width = Ui.Px(200), BackColor = Theme.Card };
            cornerSlider.Setup(0, 100, 5, Theme.CornerPct);
            cornerLabel = new Label { Text = Theme.CornerPct + " %", Font = Theme.Semibold, ForeColor = Theme.Text, AutoSize = true };
            cornerSlider.ValueChanged += delegate
            {
                cornerLabel.Text = cornerSlider.Value + " %";
                if (noSideEffects) return;
                AppSettings.SetString("CornerPct", cornerSlider.Value.ToString());
                Theme.CornerPct = cornerSlider.Value;
                Theme.Corner = (Theme.Style == "linux" ? 1.9f : 1f) * cornerSlider.Value / 100f;
                Invalidate(true);
            };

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
                    "«Windows 11» — как «Параметры» Windows. «Linux» — как окно Linux-версии: светлее карточки, круглее углы, оранжевые кнопки. Рамка окна остаётся от Windows. После выбора программа перезапустится.", styleSeg) { Below = true },
                new SettingRow(Glyph.View, "Палитра",
                    "Готовые тёмные фоны: «Графит», «Ночь», «Океан». «Стандарт» — как было. После выбора программа спросит, перезапустить ли её, чтобы всё перекрасилось.", paletteSeg),
                new SettingRow(Glyph.Settings, "Фон окна",
                    "Свой цвет фона. Применяется после перезапуска программы.", bgBtn),
                new SettingRow(Glyph.Settings, "Карточки",
                    "Свой цвет карточек и разделов. Применяется после перезапуска программы.", cardBtn),
                new SettingRow(Glyph.Settings, "Текст",
                    "Свой цвет надписей. Применяется после перезапуска программы.", textBtn),
                new SettingRow(Glyph.Display, "Прозрачность окна",
                    "Сквозь окно немного видно то, что за ним. Ползунок: от 70 % (сильно прозрачно) до 100 % (непрозрачно). Меняется сразу.", Pair(glassSlider, glassLabel)),
                new SettingRow(Glyph.Settings, "Скругление углов",
                    "Насколько закруглены углы карточек и кнопок: 0 % — прямые, 100 % — как сейчас. Меняется сразу.", Pair(cornerSlider, cornerLabel)),
                new SettingRow(Glyph.Settings, "Цвет кнопок",
                    "«A» — по умолчанию для стиля (в «Windows 11» — цвет акцента Windows), «+» — любой свой цвет. Меняется сразу.", swatches),
                new SettingRow(Glyph.Refresh, "Вернуть оформление",
                    "Палитра, свои цвета, прозрачность и углы — как при установке. Стиль и цвет кнопок не трогаются.",
                    Btn("Сбросить", false, ResetLook))
            };
        }

        // Оформление, которое нельзя поменять на ходу (цвета фона и карточек), — после перезапуска программы
        void AskRestartForLook()
        {
            if (noSideEffects) return;
            if (AskYesNo("Оформление изменилось. Перезапустить программу, чтобы оно применилось везде?")) RestartApp("оформление");
        }

        void ResetLook()
        {
            if (noSideEffects) return;
            AppSettings.SetString("Palette", "");
            AppSettings.SetString("BgColor", "");
            AppSettings.SetString("CardColor", "");
            AppSettings.SetString("TextColor", "");
            AppSettings.SetString("GlassPct", "100");
            AppSettings.SetString("CornerPct", "100");
            AppSettings.SetString("Glass", "0");
            paletteSeg.Selected = 0;
            glassSlider.Value = 100;
            cornerSlider.Value = 100;
            AskRestartForLook();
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
                ExitApp(true);
            }
            catch (Exception ex) { ErrorLog.Write(why, ex); ShowMsg("Не получилось перезапустить: " + ex.Message); }
        }
    }
}
