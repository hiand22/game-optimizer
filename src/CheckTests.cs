using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Самопроверка и снимки окна проверки компьютера
    static class CheckTests
    {
        // Выдуманный результат проверки: good — всё хорошо, warn — замечания, bad — проблемы; action — итог обычной кнопки
        public static void Write(string kind)
        {
            if (kind == "action")
            {
                Log.Head("Ускорение ПК");
                Log.Ok("Схема «Игровой оптимизатор» включена и активна.");
                Log.Ok("Игровой режим Windows включён — проверено.");
                Log.Head("Готово!");
                Log.Tip("Вернуть можно в «Настройках» → «Вернуть как было».");
                return;
            }
            Log.Head("Проверка компьютера для игр и VR");
            Log.Dim("Microsoft Windows 11 Home, " + Lang.F("сборка {0}", "26300") + " — " + Lang.T("ноутбук"));
            Log.Head("Видеокарта — самое важное для игр и VR");
            Log.Info("NVIDIA GeForce RTX 4060 Laptop GPU  ·  8 ГБ видеопамяти  ·  драйвер 621.47");
            Log.Ok(Lang.F("{0}: видеопамяти для игр и VR хватает.", "NVIDIA GeForce RTX 4060 Laptop GPU"));
            if (kind == "good") Log.Ok("Драйвер видеокарты свежий.");
            else Log.Warn(Lang.F("Драйвер видеокарты старый (около {0} мес.). Обнови его через NVIDIA App, AMD Adrenalin или Intel Graphics Software — новые драйверы часто убирают лаги в играх и VR.", 9));
            Log.Head("Процессор");
            Log.Info(Lang.F("{0} — ядер: {1}, потоков: {2}", "AMD Ryzen 7 7840HS", 8, 16));
            Log.Ok("Процессора для игр и VR хватает.");
            Log.Head("Оперативная память");
            Log.Info(Lang.F("Всего {0} ГБ", 16) + ", " + Lang.F("свободно сейчас {0} ГБ", "7,4") + ", " + Lang.F("планок: {0}", 2));
            Log.Ok("Памяти хватает.");
            Log.Head("Питание");
            if (kind == "good") Log.Ok("Ноутбук подключён к зарядке.");
            else Log.Warn(Lang.F("Схема питания «{0}» — Windows экономит энергию и может снижать частоты во время игры. Включи «Питание на максимум» в разделе «Ускорение».", Lang.T("Сбалансированная")));
            if (kind == "bad") Log.Bad("Ноутбук работает от батареи — подключи зарядку, иначе видеокарта сильно режет мощность.");
            Log.Head("Настройки Windows");
            if (kind == "good") Log.Ok("Игровой режим Windows включён."); else Log.Warn("Игровой режим Windows выключен. Включи его в разделе «Ускорение».");
            Log.Ok("Запись игр Xbox Game Bar выключена.");
            Log.Head("Что сейчас занимает память");
            Log.Dim("Google Chrome — 896 МБ");
            Log.Dim("Steam Client WebHelper — 703 МБ");
            Log.Head("Советы для игр");
            Log.Tip("В самих играх в первую очередь снижай тени, сглаживание (MSAA) и дальность прорисовки — они сильнее всего влияют на FPS.");
            Log.Tip("Перед игрой загляни в «Профили игр» — блок «Подготовка к игре» закроет лишнее и освободит память.");
            Log.Head("Итог");
            Log.Info("x");
        }

        internal static CheckReportWindow Window(string kind, Action again = null)
        {
            var found = CheckReport.Capture(delegate { Write(kind); });
            string title = CheckReport.TakeTitle(found, "Результат");
            return new CheckReportWindow(found, title, kind == "action" ? null : again ?? (Action)delegate { Write(kind); }, kind == "action" ? null : "home") { StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000) };
        }

        public static void Shots(string dir, Action<Control, string> snap)
        {
            foreach (var kind in new[] { "good", "bad", "warn", "action" })
                using (var w = Window(kind))
                {
                    w.Show();
                    Application.DoEvents();
                    snap(w, Path.Combine(dir, "check-" + kind + ".png"));
                    w.Close();
                }
            // проверяем ещё раз: часть разделов уже готова
            var gate = new ManualResetEvent(false);
            using (var w = Window("bad", delegate { Slow(gate); }))
            {
                w.Show();
                Application.DoEvents();
                w.AgainForTest();
                for (int i = 0; i < 200 && w.ListForTest.CountForTest < 4; i++) { Application.DoEvents(); Thread.Sleep(10); }
                snap(w, Path.Combine(dir, "check-again.png"));
                gate.Set();
                Finish(w);
                w.Close();
            }
            gate.Dispose();
        }

        // Проверка, которая после четвёртого раздела ждёт разрешения идти дальше
        static void Slow(WaitHandle gate)
        {
            var sink = Log.ThreadSink;
            int heads = 0;
            Log.ThreadSink = delegate(string text, string kind)
            {
                if (kind == "head" && ++heads == 7) gate.WaitOne(5000);
                sink(text, kind);
            };
            Write("good");
        }

        static void Finish(CheckReportWindow w)
        {
            for (int i = 0; i < 500 && w.WorkingForTest; i++) { Application.DoEvents(); Thread.Sleep(10); }
        }

        // Кнопка стоит под той строкой, где назван раздел, и ведёт именно в него — на любом языке
        static void Links(Action<bool, string> check)
        {
            string lang = Lang.Code;
            var bad = new List<string>();
            try
            {
                foreach (var code in Lang.Codes)
                {
                    Lang.UseForTest(code);
                    Action<string, string> says = (text, page) =>
                    {
                        // строки приходят и русскими, и уже переведёнными
                        foreach (var t in new[] { text, Lang.T(text) }) if (CheckReport.PageIn(t) != page) bad.Add(code + ": «" + t + "» → " + (CheckReport.PageIn(t) ?? "—"));
                    };
                    says("Для VR — отдельная проверка и советы в разделе «VR».", "vr");
                    says("Перед игрой загляни в «Профили игр» — блок «Подготовка к игре» закроет лишнее и освободит память.", "profiles");
                    says("Xbox Game Bar всё время записывает игру в фоне — это нагружает видеокарту. Не нужно — выключи в разделе «Ускорение».", "boost");
                    says("Проверь её в диспетчере задач.", null);
                    says("Windows не сообщил, какой здесь процессор. Посмотри его в диспетчере задач, на вкладке «Производительность».", null);
                    says("Steam Link: как и для Air Link, лучше подключить ПК к роутеру кабелем, а шлем держать на 5 или 6 ГГц рядом с роутером.", null);
                    if (GpuVendor.ShowNvidia && CheckReport.PageIn(Lang.F("NVIDIA: режим электропитания — «{0}». В разделе NVIDIA можно поставить «Максимальная производительность».", "x")) != "nvidia") bad.Add(code + ": NVIDIA");

                    var tips = new CheckSection { Title = "Советы для игр" };
                    foreach (var t in new[] { "В самих играх в первую очередь снижай тени, сглаживание (MSAA) и дальность прорисовки — они сильнее всего влияют на FPS.",
                                              "Перед игрой загляни в «Профили игр» — блок «Подготовка к игре» закроет лишнее и освободит память.", "Для VR — отдельная проверка и советы в разделе «VR»." }) tips.Lines.Add(new CheckLine("tip", t));
                    if (!CheckReport.Pages(tips, "home").SequenceEqual(new[] { null, "profiles", "vr" })) bad.Add(code + ": tips lead to " + string.Join(",", CheckReport.Pages(tips, "home").Select(p => p ?? "—")));
                    if (!CheckReport.Pages(tips, "vr").SequenceEqual(new[] { null, "profiles", null })) bad.Add(code + ": a button to the section we are in");
                    var power = new CheckSection { Title = "Питание" };
                    power.Lines.Add(new CheckLine("warn", Lang.F("Схема питания «{0}» — Windows экономит энергию и может снижать частоты во время игры. Включи «Питание на максимум» в разделе «Ускорение».", "x")));
                    power.Lines.Add(new CheckLine("warn", "Экономия энергии USB включена — кабель Link может отключаться или лагать. Её выключает «Питание на максимум» в разделе «Ускорение»."));
                    power.Lines.Add(new CheckLine("bad", "Ноутбук работает от батареи — подключи зарядку, иначе видеокарта сильно режет мощность."));
                    if (!CheckReport.Pages(power, "home").SequenceEqual(new[] { null, "boost", null })) bad.Add(code + ": one section must have one button, under the last line that names it");
                    var calm = new CheckSection { Title = "Настройки Windows" };
                    calm.Lines.Add(new CheckLine("tip", "Если FPS хватает, оставь её включённой: это защита, и некоторые античиты могут её требовать. Где она: «Безопасность Windows» → «Безопасность устройства»."));
                    if (CheckReport.Pages(calm, "home")[0] != null) bad.Add(code + ": advice about Windows itself leads into the program");
                }
            }
            finally { Lang.UseForTest(lang); }
            check(bad.Count == 0, "check window: a button stands under the line that names a section and leads right there, in every language" + Some(bad));
        }

        // ---------- самопроверка. pages — разделы программы, которые есть на этом компьютере
        public static void Run(ICollection<string> pages, List<KeyValuePair<string, string>> real, Action<bool, string> check)
        {
            Outcome? state;
            var good = CheckReport.Capture(delegate { Write("good"); });
            var bad = CheckReport.Capture(delegate { Write("bad"); });
            CheckReport.TakeTitle(good, ""); CheckReport.TakeTitle(bad, "");
            check(CheckReport.Subtitle(bad).Contains("26300") && CheckReport.Cards(bad).Count == 7 && CheckReport.Cards(bad).All(s => s.Title.Length > 0 && s.Title != "Итог") && CheckReport.Count(bad, "warn") == 3 && CheckReport.Count(bad, "bad") == 1,
                  "check window: the first grey line is the subtitle, «Итог» and empty sections are not cards");
            check(CheckReport.Verdict(good, true, out state) == "Всё в порядке" && state == Outcome.Good && CheckReport.Verdict(bad, true, out state) == "Нужно исправить" && state == Outcome.Failed
                  && CheckReport.Verdict(CheckReport.Capture(delegate { Write("warn"); }), true, out state) == "Можно лучше" && state == Outcome.Partly
                  && CheckReport.Verdict(CheckReport.Capture(delegate { Write("action"); }), false, out state) == "Готово!" && state == Outcome.Good
                  && CheckReport.Verdict(CheckReport.Capture(delegate { Log.Head("x"); Log.Ok("y"); Log.Head("Не получилось"); }), false, out state) == "Не получилось" && state == Outcome.Failed
                  && CheckReport.Verdict(CheckReport.Capture(delegate { Log.Head("x"); Log.Info("y"); }), false, out state) == "Сведения" && state == null,
                  "check window: the verdict follows the worst line, and the ending of an action has priority");
            var power = CheckReport.Cards(bad).Single(s => s.Title == "Питание");
            check(CheckReport.Brief(power) == Lang.T("Ноутбук работает от батареи — подключи зарядку, иначе видеокарта сильно режет мощность."), "check window: a folded card shows its worst line");
            // настоящая проверка этого компьютера и проверка VR: у каждого раздела свой значок, кнопка ведёт в раздел, который есть
            var titles = (real ?? new List<KeyValuePair<string, string>>()).Where(l => l.Value == "head").Select(l => l.Key).Skip(1).Concat(CheckReport.Capture(Checks.RunVr).Select(s => s.Title)).Concat(VrTitles()).Where(t => t != "" && t != "Итог" && t != "Проверка компьютера для игр и VR").Distinct().ToList();
            var plain = titles.Where(t => CheckReport.Icon(t) == Glyph.Info).ToList();
            var lost = new[] { "nvidia", "amd", "vr", "memory", "laptop", "boost", "profiles", "oc" }.Where(p => CheckReport.HasPage(p) != pages.Contains(p)).ToList();
            check(titles.Count > 15 && plain.Count == 0, "check window: every section has an icon of its own" + Some(plain));
            check(lost.Count == 0, "check window: its buttons lead to sections that exist on this PC" + Some(lost));
            Links(check);

            using (var w = Window("bad"))
            {
                w.Show();
                Application.DoEvents();
                var list = w.ListForTest;
                var hero = w.HeroForTest;
                check(list.CountForTest == 7 && list.OpenForTest == 3 && list.LinksForTest >= 3 && hero.CountsForTest.SequenceEqual(new[] { 4, 3, 1, 2 }) && Shown(w, "Сообщить о проблеме") && Shown(w, "Проверить ещё раз"),
                      "check window: only sections with a problem are open, the counters match (" + list.CountForTest + " " + list.OpenForTest + " " + list.LinksForTest + " " + string.Join(",", hero.CountsForTest) + ")");
                list.ToggleForTest(1);
                bool one = list.OpenForTest == 4;
                w.FoldForTest.PerformClick();
                bool all = list.AllOpen && w.FoldForTest.Text == "Свернуть всё";
                w.FoldForTest.PerformClick();
                check(one && all && list.OpenForTest == 0 && w.FoldForTest.Text == "Развернуть всё", "check window: a card opens by itself, the button opens and folds them all");
                hero.SetFilter("tip");
                bool tips = list.CountForTest == 1 && list.RowsForTest == 2 && w.FoldForTest.Text == "Показать всё";
                hero.SetFilter("bad");
                tips &= list.CountForTest == 1 && list.RowsForTest == 1;
                w.FoldForTest.PerformClick();
                check(tips && list.Filter == null && hero.Filter == null && list.CountForTest == 7 && list.OpenForTest == 0, "check window: a counter leaves only its lines, «Show all» brings the rest back");
                w.Close();
            }
            // проверить ещё раз: пока идёт проверка, старого итога нет, а кнопки ждут
            var gate = new ManualResetEvent(false);
            using (var w = Window("bad", delegate { Slow(gate); }))
            {
                List<KeyValuePair<string, string>> got = null;
                w.Rechecked += delegate(List<KeyValuePair<string, string>> lines) { got = lines; };
                w.Show();
                w.AgainForTest();
                w.AgainForTest();   // второе нажатие не запускает вторую проверку
                for (int i = 0; i < 300 && w.ListForTest.CountForTest < 4; i++) { Application.DoEvents(); Thread.Sleep(10); }
                bool busy = w.WorkingForTest && w.ListForTest.CountForTest == 4 && got == null && !Shown(w, "Сообщить о проблеме") && !Enabled(w, "Проверить ещё раз") && !Enabled(w, "Скопировать текст") && Enabled(w, "Закрыть") && w.HeroForTest.VerdictForTest == Lang.T("Проверяю…");
                gate.Set();
                Finish(w);
                check(busy && got != null && got[0].Value == "head" && got.Count(l => l.Value == "head") == 9 && w.ListForTest.CountForTest == 7 && w.HeroForTest.StateForTest == Outcome.Good && w.HeroForTest.CountsForTest.SequenceEqual(new[] { 7, 0, 0, 2 }) && Enabled(w, "Проверить ещё раз") && !Shown(w, "Сообщить о проблеме"),
                      "check window: «Check again» fills the list section by section and hands the new lines to the main page");
                w.Close();
            }
            // закрыли, не дождавшись: проверка сама закончится в фоне и ничего не тронет
            gate.Reset();
            using (var w = Window("bad", delegate { Slow(gate); }))
            {
                bool told = false;
                w.Rechecked += delegate { told = true; };
                w.Show();
                w.AgainForTest();
                w.Close();
                gate.Set();
                for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }
                check(!told && !w.Visible, "check window: it can be closed while the check is running");
            }
            gate.Dispose();

            // на четырёх языках ни одна строка не вылезает за карточку, и одна строка у каждой карточки — только название
            string code = Lang.Code;
            float scale = Ui.Scale;
            var cut = new List<string>();
            try
            {
                foreach (var lang in new[] { "ru", "uk", "en", "de" })
                    foreach (float s in new[] { scale, 1.5f })
                    {
                        Lang.UseForTest(lang);
                        Ui.Scale = s;
                        foreach (var kind in new[] { "bad", "action" })
                            using (var w = Window(kind)) { w.ListForTest.OpenAll(true); cut.AddRange(w.ListForTest.CutForTest().Select(x => lang + " " + s * 100 + " %: " + x)); }
                        var vr = VrHealth.Sections(VrHealth.Evaluate(new VrState { HeadsetFound = true, HeadsetName = "Meta Quest 3", WirelessHeadset = true, WifiBand = "2,4 ГГц", OpenXrKnown = false, OpenXrPath = "x", PowerHigh = false, GpuLoad = 95, GpuPowerW = 245, GpuLimitW = 250, GpuMaxLimitW = 300, GpuTemp = 70, FreeRamGB = 2 }));
                        using (var w = new CheckReportWindow(vr, "Проверка VR", VrHealth.Run, "vr")) cut.AddRange(w.ListForTest.CutForTest().Select(x => lang + " VR " + s * 100 + " %: " + x));
                    }
            }
            finally { Lang.UseForTest(code); Ui.Scale = scale; }
            check(cut.Count == 0, "check window: no line is cut in any language, also at 150 % scale" + Some(cut));
        }

        // Названия всех вердиктов проверки VR: исправный, неисправный и неизвестный компьютер
        static IEnumerable<string> VrTitles()
        {
            var states = new List<VrState> { new VrState(), new VrState { FreeRamGB = 2, OnCharger = false, PowerHigh = true, GpuLoad = 99, GpuTemp = 90 } };
            foreach (var band in new[] { null, "2,4 ГГц", "5 ГГц" })
                states.Add(new VrState { HeadsetFound = true, WirelessHeadset = true, WifiBand = band, StreamerRunning = false, OpenXrKnown = band == null ? (bool?)null : false, PowerHigh = false, GpuLoad = 95, GpuPowerW = 245, GpuLimitW = 250, GpuMaxLimitW = 300, GpuTemp = 70, FreeRamGB = 12 });
            states.Add(new VrState { HeadsetFound = true, WirelessHeadset = true, CableBps = 1e8, OpenXrKnown = true, PowerHigh = true, GpuLoad = 99, GpuTemp = 60, GpuPowerW = 200, GpuLimitW = 250, GpuMaxLimitW = 250, FreeRamGB = 12 });
            states.Add(new VrState { HeadsetFound = true, WirelessHeadset = true, CableBps = 1e9, OpenXrKnown = true, PowerHigh = true, GpuLoad = 40, GpuTemp = 60, GpuPowerW = 100, GpuLimitW = 250, GpuMaxLimitW = 250, FreeRamGB = 12 });
            return states.SelectMany(VrHealth.Evaluate).Select(f => f.Title);
        }

        static RoundButton Button(Control c, string text) { return SetupTests.All(c).OfType<RoundButton>().FirstOrDefault(b => b.Text == text); }
        static bool Shown(Control c, string text) { var b = Button(c, text); return b != null && b.Visible; }
        static bool Enabled(Control c, string text) { var b = Button(c, text); return b != null && b.Enabled; }
        static string Some(List<string> bad) { return bad.Count == 0 ? "" : " (" + bad.Count + "): " + string.Join(" | ", bad.Take(4)); }

        // Кадры движения: GameOptimizer.exe --check-shot папка вид
        public static void Frames(string dir, string kind)
        {
            using (var w = Window(kind))
                w.SaveFrames(dir, kind == "good" ? 4000 : 2400, delegate(int t)
                {
                    if (t == 1600) w.ListForTest.ToggleForTest(kind == "action" ? 1 : 0);
                    if (kind != "good") return;
                    if (t == 2000) w.HeroForTest.SetFilter("tip");
                    if (t == 2400) w.HeroForTest.SetFilter(null);
                    if (t == 2800) w.AgainForTest();
                    if (t >= 2800) { Thread.Sleep(20); Application.DoEvents(); }
                });
        }
    }
}
