using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Самопроверка карточек: на любом из четырёх языков и при любой ширине окна текст не сжат в узкий столбик,
    // не обрезан и не налезает на кнопки, а карточка выглядит на всех языках одинаково
    static class CardTests
    {
        // Ширина карточки: самое узкое окно, обычное (третья) и дальше до окна во весь экран 1920 и 2560
        static readonly int[] Widths = { 519, 640, 759, 900, 1100, 1559, 2199 };
        const int Usual = 2;

        // fill — поставить в карточки образец того, что меняется на ходу (на языке, который выбран сейчас)
        public static void Run(Dictionary<string, Control[]> pages, Action fill, Action<bool, string> check)
        {
            var rows = pages.SelectMany(p => p.Value.OfType<SettingRow>().Select(r => new { Page = p.Key, Row = r })).ToList();
            string code = Lang.Code;
            var squeezed = new List<string>();
            var broken = new List<string>();
            var names = new List<string>();
            var beside = new Dictionary<string, List<string>>();   // карточка и ширина → на каких языках кнопки сбоку
            foreach (var p in rows.Select(x => x.Row.Parent).Where(x => x != null).Distinct().ToList()) p.SuspendLayout();
            try
            {
                foreach (var lang in Lang.Codes)
                {
                    Lang.UseForTest(lang);
                    fill();
                    foreach (var grid in pages.SelectMany(p => p.Value.OfType<TileGrid>()))
                        foreach (int width in Widths)
                            foreach (var t in grid.Tiles)
                                if (t.LeastWidth > grid.TileWidth(Ui.Px(width))) names.Add(lang + " " + width + ": " + Lang.T(t.Title));
                    foreach (var x in rows)
                    {
                        FitAgain(x.Row);
                        for (int i = 0; i < Widths.Length; i++)
                        {
                            int w = Ui.Px(Widths[i]);
                            string name = lang + " " + x.Page + " «" + x.Row.Title + "» " + Widths[i];
                            if (!x.Row.Stacked(w) && x.Row.Squeezed(w)) squeezed.Add(name);
                            string why = Broken(x.Row, w);
                            if (why != null) broken.Add(name + ": " + why);
                            if (i < Usual || x.Row.RightControl == null) continue;
                            string key = x.Page + " «" + x.Row.Title + "» " + Widths[i];
                            if (!beside.ContainsKey(key)) beside[key] = new List<string>();
                            if (!x.Row.Stacked(w)) beside[key].Add(lang);
                        }
                    }
                }
            }
            finally
            {
                Lang.UseForTest(code);
                fill();
                foreach (var x in rows) FitAgain(x.Row);
                foreach (var p in rows.Select(x => x.Row.Parent).Where(x => x != null).Distinct().ToList()) p.ResumeLayout(true);
            }
            var uneven = beside.Where(b => b.Value.Count > 0 && b.Value.Count < Lang.Codes.Length).Select(b => b.Key + " (" + string.Join(", ", b.Value) + ")").ToList();
            check(rows.Count > 30 && squeezed.Count == 0, "cards: text is never squeezed into a narrow column next to the buttons — " + rows.Count + " cards, 4 languages, " + Widths.Length + " widths" + Some(squeezed));
            check(broken.Count == 0, "cards: text is not cut and does not run into the buttons" + Some(broken));
            check(names.Count == 0, "cards: section names on the Home tiles are never cut" + Some(names));
            check(beside.Count > 30 && uneven.Count == 0, "cards: the same card looks the same in every language" + Some(uneven));
        }

        // Длинный текст рядом с широкой кнопкой сам уходит во всю ширину, короткий остаётся сбоку, а подпись, которая меняется каждую секунду, не прыгает
        public static void Narrow(Action<bool, string> check)
        {
            Func<int, bool, bool> under = delegate(int words, bool live)
            {
                var wide = Ui.NewButton("Проверить обновления", "#4B5563", 300);
                string text = string.Join(" ", Enumerable.Repeat("слово", words));
                using (var row = new SettingRow(Glyph.Settings, "x", live ? "…" : text, wide)) { row.Description = text; return row.Stacked(Ui.Px(Widths[Usual])); }
            };
            check(under(60, false) && !under(12, false) && !under(60, true), "cards: long text next to a wide button moves above it");
        }

        // Окна с карточками внутри и таблицы: подписи не выходят за свою карточку, имена и значения можно прочитать
        public static void Windows(Action<bool, string> check)
        {
            string code = Lang.Code;
            float scale = Ui.Scale;
            var bad = new List<string>();
            var foreign = new List<string>();
            var cut = new List<string>();
            var dialogs = new List<string>();
            try
            {
                foreach (var lang in Lang.Codes)
                {
                    Lang.UseForTest(lang);
                    var st = new SessionStats();
                    for (int k = 0; k < 30; k++) st.Add(new MonSnapshot { CpuUsage = 48, RamPct = 64, Cores = new double[] { 97, 50 }, Gpu = new GpuSample { Ok = true, Temp = 80, Util = 70, VramUsedMB = 9800, VramTotalMB = 12288, PowerW = 210 } }, false, false);
                    st.AvgFps = 96; st.Low1Fps = 61; st.FpsFrames = 9000;
                    // журнал: у настроек драйвера NVIDIA названия хранятся по-русски, а показаны должны быть на языке программы
                    var b = new Backup();
                    foreach (var n in Nv.Controls) b.Nvidia.Add(new NvEntry { Group = n.Group, Id = (uint)b.Nvidia.Count, Name = n.Title, Had = b.Nvidia.Count % 2 == 0, Value = 1 });
                    var groups = ChangeJournal.Build(b);
                    foreach (var x in groups.Where(x => x.Lines.Any(l => l.Name.StartsWith("NVIDIA: ", StringComparison.Ordinal))))
                        foreach (var l in x.Lines) if (Lang.Foreign(l.Name + l.Was + l.Now)) foreign.Add(lang + " " + l.Name);
                    // и при масштабе экрана 150 %, как на ноутбуках: размер, по ошибке умноженный на масштаб дважды, при 100 % не виден
                    var pcCheck = new CheckSection { Title = "Видеокарта — самое важное для игр и VR" };
                    pcCheck.Lines.Add(new CheckLine("bad", "x"));
                    foreach (float s in new[] { scale, 1.5f })
                    {
                        Ui.Scale = s;
                        string at = lang + " " + s * 100 + " % ";
                        using (var w = new GameReportWindow(GameReport.Build("S.T.A.L.K.E.R. 2: Heart of Chornobyl", "quality", DateTime.Now.AddMinutes(-73), DateTime.Now, st, null))) Outside(w, at + "game report", bad);
                        using (var w = new ChangeJournalWindow(groups)) Outside(w, at + "change journal", bad);
                        using (var w = new CheckReportWindow(new List<CheckSection> { pcCheck }, "Проверка компьютера для игр и VR", Checks.Run, "home")) Outside(w, at + "PC check", bad);
                        using (var w = new CheckReportWindow(VrHealth.Sections(VrHealth.Evaluate(new VrState { HeadsetFound = true, HeadsetName = "Meta Quest 3", WirelessHeadset = true, WifiBand = "2,4 ГГц" })), "Проверка VR", VrHealth.Run, "vr")) Outside(w, at + "VR check", bad);
                    }
                    Ui.Scale = scale;
                    // отчёт для разработчика человек читает перед отправкой, текст про разгон — перед тем, как согласиться
                    var texts = new List<string> { Report.Compose("Windows 11", "Ryzen 7", new List<GpuInfo> { new GpuInfo { Name = "RTX 5070", Driver = "621.47" } }, 31.6, false, "x", ""), Report.Anonymize(Environment.MachineName) };
                    foreach (var card in new[] { "RTX 5090", "RTX 5080", "RTX 5070 Ti", "RTX 5070", "RTX 5060", "RTX 5050", "RTX 4070", "RTX 3080", "RTX 3060", "RTX 2060", "GTX 1080" }) texts.Add(Lang.T(MainForm.AutoOcText(OcPresets.For(card))));
                    foreach (var t in texts.SelectMany(t => t.Split('\n')).Where(Lang.Foreign)) dialogs.Add(lang + " " + t.Trim());
                    // «Твой компьютер» с длинными названиями
                    var pc = new PcCard("Твой компьютер");
                    var values = new[] { "Acer Predator PO3-665_H810", "AMD Ryzen 9 9950X3D", "GeForce RTX 4070 Ti SUPER · 16 ГБ", "32 ГБ · DDR5 · 5600 МГц", "1,86 ТБ", "11 Home · 26H2 · сборка 26300.10253", "12 дн 17:46", "определяю…", "76% · от батареи" };
                    var names = new[] { "Компьютер", "Процессор", "Видеокарта", "Память", "Накопители", "Windows", "Время работы", "Класс ПК", "Батарея" };
                    for (int i = 0; i < names.Length; i++) { pc.Add(names[i]); pc.Set(names[i], values[i]); }
                    foreach (int width in Widths)
                        foreach (var x in pc.Cells(Ui.Px(width)))
                            if (TextRenderer.MeasureText(x.Value, Theme.Body).Width > x.ValueAt.Width || x.ValueAt.Right > Ui.Px(width)) cut.Add(lang + " " + width + ": " + x.Value);
                    pc.Dispose();
                }
            }
            finally { Lang.UseForTest(code); Ui.Scale = scale; }
            check(bad.Count == 0, "cards: captions in the game report, the change journal and the check windows stay inside, also at 150 % scale" + Some(bad));
            check(dialogs.Count == 0, "problem report and automatic overclock: the text a person agrees to is in the chosen language" + Some(dialogs));
            check(foreign.Count == 0, "change journal: names of NVIDIA settings are in the chosen language" + Some(foreign));
            check(cut.Count == 0, "cards: values in «Your PC» are readable at any window width" + Some(cut));
            check(Ui.Px(519) - Ui.Px(36) - ProcessTable.NumW(Ui.Px(519)) * 4 >= Ui.Px(170) && ProcessTable.NumW(Ui.Px(759)) == Ui.Px(108), "processes: the program name stays readable in the narrowest window");
        }

        // Меню слева: в невысоком окне пункты стоят плотнее и низ виден, в высоком — просторно, как обычно
        public static void Menu(Action<bool, string> check)
        {
            using (var f = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000), FormBorderStyle = FormBorderStyle.None })
            {
                var menu = new MenuPanel { Dock = DockStyle.Fill, Padding = new Padding(6, 6, 12, 0) };
                menu.Controls.Add(new Panel { Size = new Size(Ui.Px(248), Ui.Px(66)), Margin = new Padding(0, 0, 0, Ui.Px(14)) });
                for (int i = 0; i < 4; i++) menu.Controls.Add(new Label { Text = "x", AutoSize = false, Height = Ui.Px(16), Margin = new Padding(0, Ui.Px(12), 0, Ui.Px(2)) });
                for (int i = 0; i < 9; i++) menu.Controls.Add(new NavItem(Glyph.Home, "x"));
                var last = new Label { Text = "x", AutoSize = false, Height = Ui.Px(48), Margin = new Padding(0, Ui.Px(24), 0, 0) };
                menu.Controls.Add(last);
                f.Controls.Add(menu);
                f.ClientSize = new Size(Ui.Px(300), Ui.Px(800));
                f.Show();
                int tall = last.Bottom;
                bool loose = !menu.Tight;
                f.ClientSize = new Size(Ui.Px(300), tall - Ui.Px(60));
                Application.DoEvents();
                bool fits = menu.Tight && last.Bottom <= menu.ClientSize.Height && !menu.VerticalScroll.Visible;
                f.ClientSize = new Size(Ui.Px(300), Ui.Px(800));
                Application.DoEvents();
                check(loose && fits && !menu.Tight && last.Bottom == tall, "menu: in a low window its items stand closer and the bottom stays in sight (" + tall + " px, tight " + fits + ")");
            }
        }

        // Элементы, которые вылезли за край того, на чём лежат (там, где нет прокрутки), и надписи, которым разрешено туда вылезти
        static void Outside(Control c, string where, List<string> bad)
        {
            var scroll = c as ScrollableControl;
            foreach (Control k in c.Controls)
            {
                if ((scroll == null || !scroll.AutoScroll) && k.Dock == DockStyle.None && (k.Right > c.ClientSize.Width + 1 || k.Bottom > c.ClientSize.Height + 1 || !c.AutoSize && k.MaximumSize.Width > 0 && k.Left + k.MaximumSize.Width > c.ClientSize.Width + 1)) bad.Add(where + " «" + Lang.T(k.Text) + "» " + k.Bounds + " in " + c.ClientSize);
                Outside(k, where, bad);
            }
        }

        // Каждый элемент рисует себя на пустом листе: так видны и тексты, которые сейчас прокручены за край или на закрытой странице
        class Painter : Control { public void Do(Control c, PaintEventArgs e) { InvokePaint(c, e); } }

        // Тексты, которые человек видит на страницах: ни одного куска на другом языке
        public static void Texts(Control form, IEnumerable<Control> pages, List<string> games, Action<bool, string> check)
        {
            Lang.Shown = new HashSet<string>();
            var failed = new List<string>();
            try
            {
                using (var painter = new Painter())
                using (var bmp = new Bitmap(1, 1))
                using (var g = Graphics.FromImage(bmp))
                    foreach (var c in new[] { form }.Concat(pages.Where(p => p != null))) Paint(painter, g, c, failed);   // пустое место — пункт, которого на этом компьютере нет
                List<string> bad;
                int all;
                lock (Lang.Shown)
                {
                    all = Lang.Shown.Count;
                    bad = Lang.Shown.Where(x => Lang.Foreign(x) && !Lang.Names.Contains(x) && !games.Any(n => !string.IsNullOrEmpty(n) && x.Contains(n))).ToList();
                }
                check(all > 200 && bad.Count == 0, "cards: every text on the pages is in the chosen language — " + all + " texts" + Some(bad));
                check(failed.Count == 0, "cards: everything on the pages can be drawn" + Some(failed));
            }
            finally { Lang.Shown = null; }
        }

        static void Paint(Painter painter, Graphics g, Control c, List<string> failed)
        {
            try { if (c.GetType().Namespace == typeof(CardTests).Namespace && !(c is Form)) painter.Do(c, new PaintEventArgs(g, new Rectangle(Point.Empty, c.Size))); }
            catch (Exception ex) { failed.Add(c.GetType().Name + " «" + c.Text + "» " + c.Size + ": " + ex.GetType().Name + " " + ex.StackTrace.Split('\n')[0].Trim()); }
            if (c is Label && !(c is TextLabel) || c is ComboBox) SeeControls(c);
            foreach (Control k in c.Controls) Paint(painter, g, k, failed);
        }

        // Текст элементов окна, который рисует сама Windows: через Lang.T он не проходит.
        // Свои кнопки и карточки хранят русский исходник, а переводят его, когда рисуют, — они уже в списке
        public static void SeeControls(Control c)
        {
            if (c is Label && !(c is TextLabel) || c.GetType().Namespace != typeof(CardTests).Namespace) Lang.See(c.Text);
            var list = c as ComboBox;
            if (list != null) foreach (var o in list.Items) Lang.See(Convert.ToString(o));
            foreach (Control k in c.Controls) SeeControls(k);
        }

        static string Some(List<string> bad) { return bad.Count == 0 ? "" : ": " + bad.Count + " — " + string.Join(" | ", bad.Take(6)); }

        static void FitAgain(Control c)
        {
            var b = c as RoundButton;
            if (b != null) b.FitAgain();
            var s = c as Segmented;
            if (s != null) s.FitAgain();
            foreach (Control k in c.Controls) FitAgain(k);
        }

        // Ставит карточку на ширину w по-настоящему и смотрит, что где оказалось. null — всё на месте
        static string Broken(SettingRow row, int w)
        {
            row.SetBounds(0, 0, w, row.HeightFor(w));
            row.PerformLayout();
            string title, desc;
            Rectangle titleAt, descAt;
            row.PlaceText(out title, out titleAt, out desc, out descAt);
            var text = desc.Length == 0 ? titleAt : Rectangle.Union(titleAt, descAt);
            if (text.Top < Ui.Px(6) || text.Bottom > row.Height - Ui.Px(6)) return "text " + text + " is higher than the card " + row.Height;
            if (TextWrap.Measure(title, Theme.Body).Width > titleAt.Width || TextWrap.Measure(desc, Theme.Small).Width > descAt.Width || text.Right > w) return "text is wider than its place " + text.Width;
            var right = row.RightControl;
            if (right == null) return null;
            if (right.Left < 0 || right.Top < Ui.Px(6) || right.Right > w || right.Bottom > row.Height - Ui.Px(6)) return "buttons " + right.Bounds + " are outside the card " + row.Size;
            if (text.IntersectsWith(right.Bounds)) return "text " + text + " runs into the buttons " + right.Bounds;
            var seg = right as Segmented;
            if (seg != null && seg.Width < seg.Tightest) return "mode names do not fit: " + seg.Width + " < " + seg.Tightest;
            foreach (var b in new[] { right }.Concat(right.Controls.Cast<Control>()).OfType<RoundButton>())
                if (TextRenderer.MeasureText(Lang.T(b.Text), b.Font).Width > b.Width) return "button text is cut: " + Lang.T(b.Text);
            return null;
        }
    }
}
