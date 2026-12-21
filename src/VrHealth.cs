using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Что видно о VR прямо сейчас. NaN и null означают «нет данных», а не ноль.
    class VrState
    {
        public bool HeadsetFound, WirelessHeadset, SteamVrRunning, StreamerInstalled, StreamerRunning;
        public string HeadsetName = "", WifiBand;      // WifiBand — null, если Wi-Fi не определён
        public string OpenXrPath;                      // null — среда OpenXR не определена
        public bool? OpenXrKnown;                      // null — не определено; true — известная среда (SteamVR, Meta, Virtual Desktop)
        public bool? PowerHigh;                        // null — схему питания не прочитали
        public bool? OnCharger;                        // null — не ноутбук или не удалось узнать
        public double GpuLoad = double.NaN, GpuTemp = double.NaN, GpuPowerW = double.NaN, GpuLimitW = double.NaN, GpuMaxLimitW = double.NaN;
        public List<string> GpuThrottle = new List<string>();
        public double FreeRamGB = double.NaN;
    }

    // Один вывод проверки: вердикт, что не так, почему и что сделать. Ничего не меняет.
    class VrFinding
    {
        public string Level;        // bad, warn, nodata, ok
        public string Title, Cause, Advice;

        public VrFinding(string level, string title, string cause, string advice)
        {
            Level = level; Title = title; Cause = cause; Advice = advice;
        }
    }

    static class VrHealth
    {
        // Правила: из снимка состояния — вердикты. Без обращений к системе, поэтому их проверяют тесты на выдуманных данных.
        public static List<VrFinding> Evaluate(VrState s)
        {
            var f = new List<VrFinding>();
            if (!s.HeadsetFound)
                f.Add(new VrFinding("nodata", "Шлем не найден",
                    "Программа не видит подключённый шлем: ни SteamVR, ни Meta, ни Virtual Desktop его не показывают.",
                    "Подключи шлем и нажми «Проверить VR» ещё раз. Остальные проверки всё равно покажут состояние ПК."));

            // Беспроводная связь: диапазон Wi-Fi
            if (s.HeadsetFound && s.WirelessHeadset)
            {
                if (s.WifiBand == null)
                    f.Add(new VrFinding("nodata", "Диапазон Wi-Fi не определён",
                        "Программа не смогла прочитать диапазон Wi-Fi адаптера.",
                        "Проверь вручную в «Параметрах» → «Сеть» → «Wi-Fi»: там видно частоту."));
                else if (s.WifiBand.StartsWith("2"))
                    f.Add(new VrFinding("bad", "Wi-Fi 2,4 ГГц — слишком медленно для VR",
                        "На этом диапазоне беспроводная картинка дёргается и задерживается.",
                        "Переведи ПК и шлем на 5 или 6 ГГц или подключи ПК к роутеру кабелем."));
                else
                    f.Add(new VrFinding("ok", "Диапазон Wi-Fi подходит",
                        "Диапазон подходит для беспроводного VR.",
                        "Если картинка всё равно дёргается, проверь соседние сети на том же канале."));
            }

            // Среда OpenXR: через неё запускаются VR-игры
            if (s.HeadsetFound || s.SteamVrRunning || s.StreamerRunning)
            {
                if (s.OpenXrKnown == false)
                    f.Add(new VrFinding("warn", "OpenXR указывает на другую среду",
                        "VR-игры запускаются через среду, которая не связана со стримером или SteamVR.",
                        "Открой «Через что запускаются VR-игры (OpenXR)» и выбери SteamVR, Meta Horizon Link или Virtual Desktop."));
                else if (s.OpenXrKnown == null)
                    f.Add(new VrFinding("nodata", "Среда OpenXR не определена",
                        "Windows не сообщает активную среду OpenXR.",
                        "Выбери её вручную в разделе «VR» → «Через что запускаются VR-игры»."));
            }

            // Стример беспроводного шлема
            if (s.HeadsetFound && s.WirelessHeadset && s.StreamerInstalled && !s.StreamerRunning)
                f.Add(new VrFinding("warn", "Стример не запущен",
                    "Беспроводной шлем без запущенного стримера не выводит картинку.",
                    "Запусти Virtual Desktop или Meta Horizon Link либо подключи шлем кабелем."));

            // Схема питания и батарея
            if (s.PowerHigh == null)
                f.Add(new VrFinding("nodata", "Схему питания не удалось прочитать",
                    "Программа не получила текущую схему Windows.",
                    "Проверь схему питания в «Параметрах» → «Система» → «Питание»."));
            else if (s.PowerHigh == false && s.OnCharger != false)
                f.Add(new VrFinding("warn", "Схема питания экономит энергию",
                    "Windows может снижать частоты процессора и видеокарты во время VR.",
                    "Выбери «Максимальная производительность» в «Ускорение» или нажми «Ускорить для VR»."));
            if (s.OnCharger == false)
                f.Add(new VrFinding("bad", "Ноутбук работает от батареи",
                    "От батареи видеокарта сильно режет мощность, VR дёргается.",
                    "Подключи зарядку."));

            // Видеокарта
            if (double.IsNaN(s.GpuLoad))
                f.Add(new VrFinding("nodata", "Видеокарта не опрошена",
                    "Программа не получила данные от видеокарты: нет ответа nvidia-smi или видеокарта не NVIDIA.",
                    "Для AMD и Intel эта проверка пока не работает."));
            else
            {
                if (s.GpuThrottle.Any(t => t.Contains("перегрев")))
                    f.Add(new VrFinding("bad", "Видеокарта перегревается",
                        "Из-за нагрева она снижает частоту, и картинка в шлеме дёргается.",
                        "Почисти радиатор и корпус от пыли. В «Разгон и охлаждение» можно поставить режим «Турбо»."));
                bool atLimit = s.GpuLoad >= 90 && !double.IsNaN(s.GpuPowerW) && !double.IsNaN(s.GpuLimitW) && s.GpuPowerW >= 0.95 * s.GpuLimitW;
                if (atLimit && !double.IsNaN(s.GpuMaxLimitW) && s.GpuMaxLimitW > s.GpuLimitW + 1)
                    f.Add(new VrFinding("warn", "Видеокарта упирается в лимит мощности",
                        "Лимит ниже максимума, который допускает карта.",
                        "Подними лимит в «Разгон и охлаждение» → «Видеокарта»."));
                else if (atLimit)
                    f.Add(new VrFinding("ok", "Видеокарта работает на полную",
                        "Для VR это нормально: карта занята картинкой.",
                        "Если картинка дёргается, снизь разрешение рендеринга в SteamVR."));
            }

            // Память
            if (double.IsNaN(s.FreeRamGB))
                f.Add(new VrFinding("nodata", "Память не измерена",
                    "Программа не смогла узнать свободную память.",
                    "Проверь её в диспетчере задач."));
            else if (s.FreeRamGB < 2)
                f.Add(new VrFinding("warn", "Мало свободной памяти",
                    "При нехватке памяти VR и игра подтормаживают.",
                    "Закрой лишнее: «Профили игр» → «Подготовка к игре»."));

            if (f.Count(x => x.Level == "bad" || x.Level == "warn") == 0)
                f.Add(new VrFinding("ok", "Серьёзных проблем не найдено",
                    "Проверенные показатели в порядке.", ""));
            return f.OrderBy(x => Rank(x.Level)).ToList();
        }

        static int Rank(string level)
        {
            switch (level)
            {
                case "bad": return 0;
                case "warn": return 1;
                case "nodata": return 2;
                default: return 3;
            }
        }

        // Сбор состояния с компьютера. Только чтение: ничего не меняет и не запускает.
        public static VrState Collect()
        {
            var s = new VrState();
            try
            {
                var hs = Headset.Detect();
                if (hs != null && hs.Found)
                {
                    s.HeadsetFound = true;
                    s.HeadsetName = hs.Name ?? "";
                    s.WirelessHeadset = hs.WiFi;
                }
            }
            catch (Exception ex) { ErrorLog.Write("проверка VR: шлем", ex); }

            s.SteamVrRunning = Vr.SteamVrRunning();
            s.StreamerRunning = Util.Running("VirtualDesktop.Streamer", "OVRServer_x64");
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string meta = Vr.MetaBase();
            s.StreamerInstalled = Directory.Exists(Path.Combine(pf, "Virtual Desktop Streamer")) || (!string.IsNullOrEmpty(meta) && Directory.Exists(meta));

            try { s.WifiBand = Info.WifiBand(); } catch { s.WifiBand = null; }

            try
            {
                s.OpenXrPath = OpenXr.Active();
                s.OpenXrKnown = string.IsNullOrEmpty(s.OpenXrPath) ? (bool?)null : OpenXr.IsKnownRuntime(s.OpenXrPath);
            }
            catch { s.OpenXrKnown = null; }

            try
            {
                string guid, name;
                Power.GetActive(out guid, out name);
                s.PowerHigh = string.IsNullOrEmpty(guid) ? (bool?)null : Power.IsHigh(guid, name);
            }
            catch { s.PowerHigh = null; }

            try
            {
                var bat = Util.Wmi("SELECT BatteryStatus FROM Win32_Battery").FirstOrDefault();
                if (bat != null)
                {
                    int st = (int)Util.L(Util.P(bat, "BatteryStatus"));
                    s.OnCharger = new[] { 2, 3, 6, 7, 8, 9 }.Contains(st);   // 2 и подобные — от сети
                }
            }
            catch { s.OnCharger = null; }

            try
            {
                var g = NvSmi.QueryOnce();
                if (g.Ok)
                {
                    s.GpuLoad = g.Util; s.GpuTemp = g.Temp; s.GpuPowerW = g.PowerW;
                    s.GpuLimitW = g.PowerLimitW; s.GpuMaxLimitW = g.PowerMaxW;
                    s.GpuThrottle = g.Throttle ?? new List<string>();
                }
            }
            catch { }

            try { s.FreeRamGB = Info.FreeRamGB(); } catch { s.FreeRamGB = double.NaN; }
            return s;
        }
    }

    // Строка с вердиктом: цветная полоса, вердикт, что не так, почему и что сделать
    class FindingCard : Control
    {
        readonly VrFinding f;
        public readonly int CardHeight;

        public FindingCard(VrFinding finding, int width)
        {
            f = finding;
            Width = width;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            int textW = width - Ui.Px(60);
            int h = Ui.Px(12) + Ui.Px(24);
            h += Measure(Lang.T(f.Cause), Theme.Body, textW);
            // высоту считаем по тому же тексту, что рисуем: «Что сделать: …» одной строкой-абзацем
            if (!string.IsNullOrEmpty(f.Advice)) h += Measure(Lang.T("Что сделать:") + " " + Lang.T(f.Advice), Theme.Body, textW);
            h += Ui.Px(14);
            CardHeight = h;
            Height = h;
        }

        // Перенос строк — через GDI+ (DrawString), и замер тоже через него: тогда высота карточки совпадает с тем, что нарисовано
        static readonly StringFormat Wrap = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near, FormatFlags = StringFormatFlags.LineLimit };

        static int Measure(string text, Font font, int width)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            using (var bmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(bmp))
            {
                SizeF sz = g.MeasureString(text, font, width, Wrap);
                return (int)Math.Ceiling(sz.Height) + Ui.Px(4);
            }
        }

        static void Draw(Graphics g, string text, Font font, Color color, Rectangle r)
        {
            using (var brush = new SolidBrush(color)) g.DrawString(text, font, brush, r, Wrap);
        }

        Color LevelColor()
        {
            switch (f.Level)
            {
                case "bad": return Ui.Hex("#F87171");
                case "warn": return Ui.Hex("#FACC15");
                case "nodata": return Ui.Hex("#9D9D9D");
                default: return Ui.Hex("#4CC38A");
            }
        }

        string LevelWord()
        {
            switch (f.Level)
            {
                case "bad": return Lang.T("Проблема");
                case "warn": return Lang.T("Внимание");
                case "nodata": return Lang.T("Нет данных");
                default: return Lang.T("В порядке");
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var b = new SolidBrush(Theme.Card)) g.FillRectangle(b, r);
            using (var b = new SolidBrush(LevelColor())) g.FillRectangle(b, new Rectangle(0, 0, Ui.Px(5), Height));
            int x = Ui.Px(18), w = Width - Ui.Px(60);
            int y = Ui.Px(10);
            Draw(g, LevelWord() + "  ·  " + Lang.T(f.Title), Theme.Semibold, LevelColor(), new Rectangle(x, y, w, Ui.Px(24)));
            y += Ui.Px(26);
            int ch = Measure(Lang.T(f.Cause), Theme.Body, w);
            Draw(g, Lang.T(f.Cause), Theme.Body, Theme.TextDim, new Rectangle(x, y, w, ch));
            y += ch;
            if (!string.IsNullOrEmpty(f.Advice))
                Draw(g, Lang.T("Что сделать:") + " " + Lang.T(f.Advice), Theme.Body, Theme.Text, new Rectangle(x, y, w, Height - y - Ui.Px(6)));
        }
    }

    // Окно проверки VR: сверху — сводка, ниже — вердикты
    class VrHealthWindow : Form
    {
        public VrHealthWindow(List<VrFinding> findings)
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = Lang.T("Проверка VR");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            Size = new Size(Ui.Px(780), Ui.Px(640));
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            Load += delegate { Native.DarkTitle(Handle); };

            int bad = findings.Count(x => x.Level == "bad"), warn = findings.Count(x => x.Level == "warn"), nodata = findings.Count(x => x.Level == "nodata");
            var head = Ui.NewLabel(Lang.F("Проверено правил: {0}. Проблем: {1}, внимания: {2}, нет данных: {3}.", findings.Count, bad, warn, nodata), 10f, "#C5C5C5", false, Ui.Px(20), Ui.Px(720));
            head.Location = new Point(Ui.Px(20), Ui.Px(16));
            Controls.Add(head);

            var list = new Panel();
            list.Location = new Point(Ui.Px(20), Ui.Px(56));
            list.Size = new Size(Ui.Px(720), Ui.Px(480));
            list.AutoScroll = true;
            list.BackColor = Theme.Bg;
            Native.DarkControl(list);
            Controls.Add(list);

            int y = 0;
            foreach (var fd in findings)
            {
                var card = new FindingCard(fd, Ui.Px(700));
                card.Location = new Point(Ui.Px(4), Ui.Px(4) + y);
                list.Controls.Add(card);
                y += card.CardHeight + Ui.Px(10);
            }

            var close = Ui.NewButton(Lang.T("Закрыть"), "#4B5563", 160, 10.5f);
            close.Location = new Point(Ui.Px(780 - 20 - 160) - 8, Ui.Px(640) - Ui.Px(88));
            close.DialogResult = DialogResult.Cancel;
            Controls.Add(close);
            CancelButton = close;
        }
    }
}
