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
                foreach (var n in b.Nvidia.Where(x => x.Group == key))
                    g.Lines.Add(new Line { Name = "NVIDIA: " + n.Name, Was = n.Had ? n.Value.ToString() : Lang.T("нет (значения не было)"), Now = Lang.T("смотри в панели NVIDIA") });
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
            g.Lines.Add(new Line { Name = Lang.T("Схема питания"), Was = was, Now = name ?? "—" });
            if (b.PowerPlansRemoved.Count > 0)
                g.Lines.Add(new Line { Name = Lang.T("Лишние копии схемы питания"), Was = string.Join(", ", b.PowerPlansRemoved), Now = Lang.T("удалены") });
        }

        static string PlanName(string guid)
        {
            var p = Power.AllPlans().FirstOrDefault(x => string.Equals(x.Key, guid, StringComparison.OrdinalIgnoreCase));
            return string.IsNullOrEmpty(p.Value) ? guid : p.Value;
        }

        // Разгон и охлаждение: что программа ставит сейчас (от заводского)
        static void AddTune(Group g)
        {
            var oc = Overclock.Read();   // только чтение
            string ocNow = oc.Ok ? "ядро " + Signed(oc.CoreMHz) + ", память " + Signed(oc.MemMHz) + " МГц" : Lang.T("не читается");
            g.Lines.Add(new Line { Name = Lang.T("Разгон видеокарты"), Was = Lang.T("заводские"), Now = ocNow });
            g.Lines.Add(new Line { Name = Lang.T("Режим разгона и охлаждения"), Was = Lang.T("как было до программы"), Now = Tuning.ModeName(Tuning.Mode) });
            int cur, mn, mx, df;
            if (Nvml.PowerInfo(out cur, out mn, out mx, out df))
                g.Lines.Add(new Line { Name = Lang.T("Мощность видеокарты"), Was = df + " Вт", Now = cur + " Вт" });
            bool auto = FanController.Kind == "auto";
            g.Lines.Add(new Line { Name = Lang.T("Вентиляторы"), Was = Lang.T("автоматика"), Now = auto ? Lang.T("автоматика") : Lang.T("программа") });
        }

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

            var head = Ui.NewLabel(Lang.T("Программа меняла эти пункты. «Было» — значение до программы, «Сейчас» — что стоит в Windows сейчас."), 10f, "#C5C5C5", false, Ui.Px(20), Ui.Px(780));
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
                var empty = Ui.NewLabel(Lang.T("Изменений нет — программа ещё ничего не меняла."), 10.5f, "#9D9D9D", false, Ui.Px(8), Ui.Px(740));
                empty.Location = new Point(Ui.Px(8), Ui.Px(8));
                list.Controls.Add(empty);
            }

            int y = Ui.Px(4);
            foreach (var g in groups)
            {
                int lineH = Ui.Px(44);   // две строки на пункт: название, а под ним «Было / Сейчас»
                int h = Ui.Px(42) + g.Lines.Count * lineH + Ui.Px(52);
                var card = new Card();
                card.Location = new Point(Ui.Px(4), y);
                card.Size = new Size(Ui.Px(750), h);

                var title = Ui.NewLabel(Lang.T(g.Title) + (g.NeedsAdmin ? "   ·   " + Lang.T("нужны права администратора") : ""), 11f, "#F2F2F2", true, Ui.Px(14), Ui.Px(720));
                title.Location = new Point(Ui.Px(14), Ui.Px(10));
                card.Controls.Add(title);

                int ly = Ui.Px(42);
                foreach (var l in g.Lines)
                {
                    var name = Ui.NewLabel(l.Name, 9.5f, "#E5E5E5", false, Ui.Px(14), Ui.Px(720));
                    name.Location = new Point(Ui.Px(14), ly);
                    var detail = Ui.NewLabel(Lang.T("Было") + ": " + l.Was + "      " + Lang.T("Сейчас") + ": " + l.Now, 9.5f, "#9D9D9D", false, Ui.Px(30), Ui.Px(700));
                    detail.Location = new Point(Ui.Px(30), ly + Ui.Px(20));
                    card.Controls.Add(name);
                    card.Controls.Add(detail);
                    ly += lineH;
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
    }
}
