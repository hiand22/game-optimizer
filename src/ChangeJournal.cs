using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Журнал изменений: что программа поменяла в системе, какими были значения и что стоит в Windows сейчас.
    // Всё берётся из копии (backup.json, tuning.json) и из Windows в момент открытия. Журнал ничего не меняет.
    static class ChangeJournal
    {
        public class Line { public string Name, Was, Now; }
        public class Group { public string Key, Title; public bool NeedsAdmin; public List<Line> Lines = new List<Line>(); }

        public static List<Group> Build(Backup b)
        {
            var keys = b.Groups();
            if (Tuning.FileHasChanges() && !keys.Contains("tune")) keys.Add("tune");
            if (SteamVrSettings.HasBackup && !keys.Contains("steamvr")) keys.Add("steamvr");
            if (b.PowerPlansRemoved.Count > 0 && !keys.Contains("power")) keys.Add("power");
            var res = new List<Group>();
            foreach (var key in keys)
            {
                var g = new Group { Key = key, Title = b.GroupTitle(key), NeedsAdmin = b.GroupNeedsAdmin(key) };
                foreach (var r in b.Registry.Where(x => x.Group == key))
                {
                    object now = Reg.Get(r.Path, r.Name);
                    g.Lines.Add(new Line
                    {
                        Name = Short(r.Path) + "\\" + r.Name,
                        Was = r.Existed ? Show(r.Value, r.Kind) : Lang.T("нет (значения не было)"),
                        Now = now == null ? Lang.T("нет") : Show(now, r.Kind)
                    });
                }
                // Одна настройка драйвера может занимать несколько ID: показываем её одной строкой
                foreach (var nv in b.Nvidia.Where(x => x.Group == key).GroupBy(x => x.Name))
                    g.Lines.Add(new Line { Name = "NVIDIA: " + Lang.T(nv.Key), Was = string.Join(", ", nv.Select(n => n.Had ? n.Value.ToString() : Lang.T("нет (значения не было)")).Distinct()), Now = Lang.T("смотри в панели NVIDIA") });
                if (key == "power") AddPower(b, g);
                if (key == "copilot" && b.CopilotRemoved) g.Lines.Add(new Line { Name = Lang.T("Приложение Copilot"), Was = Lang.T("было установлено"), Now = Lang.T("удалено") });
                if (key == "tune") AddTune(g);
                if (key == "steamvr") g.Lines.Add(new Line { Name = Lang.T("Файл настроек SteamVR"), Was = Lang.T("копия сохранена"), Now = "—" });
                if (g.Lines.Count > 0) res.Add(g);
            }
            return res;
        }

        static void AddPower(Backup b, Group g)
        {
            string guid, name;
            Power.GetActive(out guid, out name);
            string was = string.IsNullOrEmpty(b.PowerPlanOld) ? "—" : PlanName(b.PowerPlanOld);
            g.Lines.Add(new Line { Name = Lang.T("Схема питания"), Was = was, Now = name == null ? "—" : PlanShow(guid, name) });
            if (b.PowerPlansRemoved.Count > 0)
                g.Lines.Add(new Line { Name = Lang.T("Лишние копии схемы питания"), Was = string.Join(", ", b.PowerPlansRemoved), Now = Lang.T("удалены") });
        }

        static string PlanName(string guid)
        {
            var p = Power.AllPlans().FirstOrDefault(x => string.Equals(x.Key, guid, StringComparison.OrdinalIgnoreCase));
            return PlanShow(guid, string.IsNullOrEmpty(p.Value) ? guid : p.Value);
        }

        // Стандартные схемы показываем по-русски, как весь интерфейс (в Windows их имена на языке установки);
        // своя схема и чужие — с тем именем, что у них в Windows
        static string PlanShow(string guid, string windowsName)
        {
            switch ((guid ?? "").ToLowerInvariant())
            {
                case Power.High: return Lang.T("Высокая производительность");
                case Power.Balanced: return Lang.T("Сбалансированная");
                case "a1841308-3541-4fab-bc81-f71556f20b4a": return Lang.T("Экономия энергии");
                case Power.Ultimate: return Lang.T("Максимальная производительность");
                default: return windowsName;
            }
        }

        // Разгон и охлаждение: что программа ставит сейчас (от заводского)
        static void AddTune(Group g)
        {
            var oc = Overclock.Read();   // только чтение
            string ocNow = oc.Ok ? Lang.F("ядро {0}, память {1} МГц", Signed(oc.CoreMHz), Signed(oc.MemMHz)) : Lang.T("не читается");
            g.Lines.Add(new Line { Name = Lang.T("Разгон видеокарты"), Was = Lang.T("заводские"), Now = ocNow });
            g.Lines.Add(new Line { Name = Lang.T("Режим разгона и охлаждения"), Was = Lang.T("как было до программы"), Now = Lang.T(Tuning.ModeName(Tuning.Mode)) });
            int cur, mn, mx, df;
            if (Nvml.PowerInfo(out cur, out mn, out mx, out df))
                g.Lines.Add(new Line { Name = Lang.T("Мощность видеокарты"), Was = Lang.F("{0} Вт", df), Now = Lang.F("{0} Вт", cur) });
            // Турбобуст процессора: программа его тоже меняет и возвращает; Tuning.CpuAc — значение «до программы»
            if (Tuning.CpuScheme != null)
            {
                string bscheme; int bac, bdc;
                bool bok = CpuBoost.Read(out bscheme, out bac, out bdc);
                g.Lines.Add(new Line { Name = "CPU Boost", Was = BoostName(Tuning.CpuAc), Now = bok ? BoostName(bac) : Lang.T("не читается") });
            }
            // Ноутбук: режим прошивки и режим питания Windows, если программа их меняла
            if (Laptop.FirmwareTouched)
            {
                int fi = Laptop.CurrentModeIndex();
                g.Lines.Add(new Line { Name = Lang.T("Режим ноутбука"),
                    Was = Lang.T(Laptop.FirmwareBefore >= 1 && Laptop.FirmwareBefore <= 3 ? Laptop.ModeNames[Laptop.FirmwareBefore - 1] : "не читается"),
                    Now = Lang.T(fi >= 0 ? Laptop.ModeNamesFor[fi] : "не читается") });
            }
            if (Laptop.WindowsBeforeAc != null) g.Lines.Add(WindowsMode(true, Laptop.WindowsBeforeAc));
            if (Laptop.WindowsBeforeDc != null) g.Lines.Add(WindowsMode(false, Laptop.WindowsBeforeDc));
            bool auto = FanController.Kind == "auto";
            g.Lines.Add(new Line { Name = Lang.T("Вентиляторы"), Was = Lang.T("автоматика"), Now = auto ? Lang.T("автоматика") : Lang.T("программа") });
        }

        static Line WindowsMode(bool ac, string was)
        {
            return new Line { Name = "Windows Power Mode, " + Lang.T(ac ? "от сети" : "от батареи"), Was = WinPowerMode.ModeName(was), Now = WinPowerMode.ModeName(Laptop.Device.WindowsMode(ac)) };
        }

        // Режим турбобуста: -1 — не задан (Default), иначе название из списка CpuBoost
        static string BoostName(int v) { return v < 0 ? "Default" : CpuBoost.Name(v); }

        static string Signed(double v) { return (v > 0.5 ? "+" : v < -0.5 ? "−" : "") + Math.Abs(Math.Round(v)).ToString("0"); }

        // Значение для показа: двоичное — hex, список — через запятую, остальное — как есть
        static string Show(object v, string kind)
        {
            if (v == null) return "—";
            var e = v as IEnumerable;
            if (e != null && !(v is string) && string.Equals(kind, "Binary", StringComparison.OrdinalIgnoreCase))
            {
                var hex = new List<string>();
                foreach (var x in e) { try { hex.Add(Convert.ToByte(x).ToString("X2")); } catch { } }
                return string.Join(" ", hex.Take(12)) + (hex.Count > 12 ? " …" : "");
            }
            if (e != null && !(v is string)) return string.Join(", ", e.Cast<object>().Select(x => Convert.ToString(x)));
            return Convert.ToString(v);
        }

        static string Short(string path)
        {
            string p = (path ?? "").Replace(":\\", "\\");
            return p.Length > 70 ? "…" + p.Substring(p.Length - 69) : p;
        }
    }

    // Окно журнала: по каждой группе — что менялось, «было» → «сейчас», и кнопка «Вернуть этот пункт»
    class ChangeJournalWindow : Form
    {
        public string RestoreKey;   // какую группу вернуть (null — ничего не выбрано)

        public ChangeJournalWindow(List<ChangeJournal.Group> groups)
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = Lang.T("Журнал изменений");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            Size = new Size(Ui.Px(820), Ui.Px(620));
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            Load += delegate { Native.DarkTitle(Handle); };
            if (Theme.WindowOpacity < 1 && !Program.TestRun) Opacity = Theme.WindowOpacity;   // прозрачность — как у главного окна

            var head = Ui.NewLabel(Lang.T("Программа меняла эти пункты. «Было» — значение до программы, «Сейчас» — что стоит в Windows сейчас."), 10f, ColorTranslator.ToHtml(Theme.TextSecondary), false, 20, 780);
            head.Location = new Point(Ui.Px(20), Ui.Px(16));
            Controls.Add(head);

            var list = new Panel();
            list.Location = new Point(Ui.Px(20), Ui.Px(56));
            list.Size = new Size(Ui.Px(780), Ui.Px(440));
            list.AutoScroll = true;
            list.BackColor = Theme.Bg;
            Native.DarkControl(list);
            Controls.Add(list);

            if (groups.Count == 0)
            {
                var empty = Ui.NewLabel(Lang.T("Изменений нет — программа ещё ничего не меняла."), 10.5f, ColorTranslator.ToHtml(Theme.TextDim), false, 8, 740);
                empty.Location = new Point(Ui.Px(8), Ui.Px(8));
                list.Controls.Add(empty);
            }

            // Шрифты — те же, что у надписей (см. Ui.NewLabel): высота строк считается по тому же тексту
            var titleFont = new Font(Theme.FontSemi, 11f);
            var nameFont = new Font(Theme.FontText, 9.5f);
            var detailFont = new Font(Theme.FontText, 9.5f);

            int y = Ui.Px(4);
            foreach (var g in groups)
            {
                // Высота карточки — по тексту: заголовок и строки могут переноситься и не должны налезать друг на друга
                string titleText = Lang.T(g.Title) + (g.NeedsAdmin ? "   ·   " + Lang.T("нужны права администратора") : "");
                int titleH = TextH(titleText, titleFont, Ui.Px(720));
                int linesTop = Ui.Px(12) + titleH + Ui.Px(10);
                var itemH = new List<int>();
                foreach (var l in g.Lines)
                    itemH.Add(TextH(l.Name, nameFont, Ui.Px(720)) + TextH(DetailText(l), detailFont, Ui.Px(700)) + Ui.Px(10));
                int h = linesTop + itemH.Sum() + Ui.Px(52);

                var card = new Card();
                card.Location = new Point(Ui.Px(4), y);
                card.Size = new Size(Ui.Px(750), h);

                var title = Ui.NewLabel(titleText, 11f, ColorTranslator.ToHtml(Theme.Text), true, 14, 720);
                title.Location = new Point(Ui.Px(14), Ui.Px(12));
                card.Controls.Add(title);

                int ly = linesTop;
                for (int i = 0; i < g.Lines.Count; i++)
                {
                    var l = g.Lines[i];
                    int nameH = TextH(l.Name, nameFont, Ui.Px(720));
                    var name = Ui.NewLabel(l.Name, 9.5f, ColorTranslator.ToHtml(Theme.Text), false, 14, 720);
                    name.Location = new Point(Ui.Px(14), ly);
                    var detail = Ui.NewLabel(DetailText(l), 9.5f, ColorTranslator.ToHtml(Theme.TextDim), false, 30, 700);
                    detail.Location = new Point(Ui.Px(30), ly + nameH);
                    card.Controls.Add(name);
                    card.Controls.Add(detail);
                    ly += itemH[i];
                }

                var undo = Ui.NewButton(Lang.T("Вернуть этот пункт"), "accent", 220, 10f);
                undo.Location = new Point(card.Width - Ui.Px(14) - undo.Width, h - Ui.Px(44));
                string key = g.Key;
                undo.Click += delegate { RestoreKey = key; DialogResult = DialogResult.OK; Close(); };
                card.Controls.Add(undo);
                list.Controls.Add(card);
                y += h + Ui.Px(12);
            }

            var close = Ui.NewButton(Lang.T("Закрыть"), "#4B5563", 160, 10.5f);
            close.Location = new Point(Ui.Px(820 - 20 - 160) - 8, Ui.Px(620) - Ui.Px(96));
            close.DialogResult = DialogResult.Cancel;
            Controls.Add(close);
            CancelButton = close;
        }

        // «Было: … Сейчас: …» одной строкой
        static string DetailText(ChangeJournal.Line l)
        {
            return Lang.T("Было") + ": " + l.Was + "      " + Lang.T("Сейчас") + ": " + l.Now;
        }

        // Высота текста с переносами — тем же способом, каким рисуется надпись
        static int TextH(string text, Font font, int width)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak).Height + Ui.Px(4);
        }
    }
}
