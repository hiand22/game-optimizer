using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // «Датчики» — как GPU-Z и HWiNFO: по каждому показателю сейчас, минимум, максимум, среднее и график за минуту.
    // Строки собираются заново при каждом обновлении (Sensors.Build). Нет данных — «—».

    // Одна строка таблицы: число с единицей или текст (состояние, причина снижения частоты)
    class Sensor
    {
        public string Key;              // ключ для минимума, максимума и графика; у текстовых строк его нет
        public string Name, Unit = "";
        public double Value = double.NaN;
        public int Decimals;
        public string Text;             // если не null — показываем текст вместо числа
    }

    class SensorGroup
    {
        public string Title;
        public readonly List<Sensor> Items = new List<Sensor>();

        public void Add(string key, string name, string unit, double value, int decimals)
        {
            Items.Add(new Sensor { Key = key, Name = name, Unit = unit, Value = value, Decimals = decimals });
        }

        public void Info(string name, string text)
        {
            if (string.IsNullOrEmpty(text)) return;   // пустая строка без смысла (например, состояние до первого замера)
            Items.Add(new Sensor { Name = name, Text = text });
        }
    }

    // Минимум, максимум, среднее и последние замеры одного датчика
    class SensorStat
    {
        public double Min = double.NaN, Max = double.NaN, Sum;
        public long Count;
        public readonly Queue<double> Hist = new Queue<double>();

        public void Add(double v)
        {
            if (Count == 0 || v < Min) Min = v;
            if (Count == 0 || v > Max) Max = v;
            Sum += v;
            Count++;
            Hist.Enqueue(v);
            while (Hist.Count > SysMonitor.HistoryLen) Hist.Dequeue();
        }

        public void ResetMinMax() { Min = Max = double.NaN; Sum = 0; Count = 0; }

        public double Avg { get { return Count > 0 ? Sum / Count : double.NaN; } }
    }

    static class SensorFmt
    {
        // 62 °C, 1500 МГц, 3.25 ГБ; нет числа — «—»
        public static string Num(double v, int decimals, string unit)
        {
            if (double.IsNaN(v)) return "—";
            string s = decimals == 0 ? v.ToString("0") : decimals == 1 ? v.ToString("0.0") : v.ToString("0.00");
            return unit.Length > 0 ? s + " " + unit : s;
        }
    }

    // Какие датчики есть на этом компьютере — из последнего замера
    static class Sensors
    {
        public static List<SensorGroup> Build(MonSnapshot s, int cpuCores)
        {
            // первый замер ещё не пришёл: не пугаем «нет данных», а честно говорим, что ждём
            if (s.RamTotalGB <= 0)
            {
                var wait = new SensorGroup { Title = "Датчики" };
                wait.Info("Состояние", "Собираю данные…");
                return new List<SensorGroup> { wait };
            }
            var list = new List<SensorGroup>();
            if (!double.IsNaN(s.GameFps) || s.GameFpsNote != null) list.Add(Game(s));   // идёт игра с замером FPS — первой группой
            list.AddRange(new[] { Gpu(s.Gpu), Cpu(s, cpuCores), Memory(s), Disk(s), Network(s) });
            return list;
        }

        // Игра: FPS сейчас (минимум, максимум и среднее — как у остальных датчиков). Если замера нет — причина в строке «Состояние»
        static SensorGroup Game(MonSnapshot s)
        {
            var g = new SensorGroup { Title = "Игра" };
            if (!double.IsNaN(s.GameFps)) g.Add("game.fps", "FPS сейчас", "FPS", s.GameFps, 0);
            g.Info("Состояние", s.GameFpsNote);
            return g;
        }

        static SensorGroup Gpu(GpuSample g)
        {
            var gr = new SensorGroup { Title = g.Ok && !string.IsNullOrEmpty(g.Name) ? g.Name : "Видеокарта" };
            if (!g.Ok)
            {
                gr.Info("Состояние", GpuVendor.IsAmd ? "Windows не отдаёт данные видеокарты — обнови драйвер AMD." : "Подробности есть только для видеокарт NVIDIA (через утилиту nvidia-smi).");
                return gr;
            }
            // NVIDIA — всё, что отдаёт nvidia-smi; AMD и Intel — только то, что отдаёт сама Windows
            bool nv = g.Source != "windows";
            gr.Add("gpu.temp", "Температура ядра", "°C", g.Temp, 0);
            if (nv) gr.Add("gpu.headroom", "Запас до перегрева", "°C", g.TempHeadroom, 0);
            gr.Add("gpu.util", "Загрузка ядра", "%", g.Util, 0);
            if (nv) gr.Add("gpu.core", "Частота ядра", "МГц", g.CoreMHz, 0);
            gr.Add("gpu.mem", "Частота памяти", "МГц", g.MemMHz, 0);
            if (nv) gr.Add("gpu.memutil", "Загрузка памяти", "%", g.MemUtil, 0);
            gr.Add("gpu.vram", "Видеопамять занята", "ГБ", g.VramUsedMB / 1024, 2);
            if (nv)
            {
                gr.Add("gpu.power", "Мощность", "Вт", g.PowerW, 0);
                gr.Add("gpu.fan", "Вентилятор", "%", g.FanPct, 0);
                // Прочерк без объяснения непонятен: пишем, почему значения нет
                if (double.IsNaN(g.FanPct)) gr.Info("Почему нет оборотов", "nvidia-smi не отдаёт обороты вентилятора. На ноутбуке вентилятором видеокарты обычно управляет сам ноутбук.");
                if (double.IsNaN(g.TempHeadroom)) gr.Info("Почему нет запаса до перегрева", "nvidia-smi не сообщает запас до перегрева для этой видеокарты.");
            }
            else gr.Add("gpu.fanrpm", "Обороты вентилятора", "об/мин", g.FanRpm, 0);
            if (!double.IsNaN(g.VramTotalMB)) gr.Info("Видеопамять всего", SensorFmt.Num(g.VramTotalMB / 1024, 1, "ГБ"));
            if (nv)
            {
                if (!double.IsNaN(g.MaxCoreMHz)) gr.Info("Макс. частота ядра", SensorFmt.Num(g.MaxCoreMHz, 0, "МГц"));
                if (!double.IsNaN(g.MaxMemMHz)) gr.Info("Макс. частота памяти", SensorFmt.Num(g.MaxMemMHz, 0, "МГц"));
                if (!double.IsNaN(g.PowerLimitW)) gr.Info("Лимит мощности", SensorFmt.Num(g.PowerLimitW, 0, "Вт"));
                // диапазон, в котором можно двигать лимит мощности (драйвер отдаёт его для карты целиком)
                if (!double.IsNaN(g.PowerMinW) && !double.IsNaN(g.PowerMaxW) && !double.IsNaN(g.PowerDefaultW))
                    gr.Info("Диапазон мощности", Lang.F("{0}–{1} Вт, по умолчанию {2} Вт", SensorFmt.Num(g.PowerMinW, 0, ""), SensorFmt.Num(g.PowerMaxW, 0, ""), SensorFmt.Num(g.PowerDefaultW, 0, "")));
                string mode = g.PState + (double.IsNaN(g.PcieGen) ? "" : string.Format(" · PCIe {0:0}.0 x{1:0}", g.PcieGen, g.PcieWidth));
                gr.Info("Режим", mode.Trim());
                gr.Info("Снижение частоты", g.Throttle.Count > 0 ? string.Join(", ", g.Throttle) : "нет");
            }
            return gr;
        }

        static SensorGroup Cpu(MonSnapshot s, int cores)
        {
            var c = new SensorGroup { Title = "Процессор" };
            c.Add("cpu.load", "Загрузка процессора", "%", s.CpuUsage, 0);
            c.Add("cpu.clock", "Частота процессора", "МГц", s.CpuMHz, 0);
            // датчика нет и причина известна — пишем причину вместо пустой строки
            if (!double.IsNaN(s.CpuTemp) || SysMonitor.CpuTempNote == null) c.Add("cpu.temp", "Температура процессора", "°C", s.CpuTemp, 0);
            else c.Info("Температура процессора", SysMonitor.CpuTempNote);
            // счётчик мощности (RAPL) есть не у всех процессоров: если его нет совсем — строку не показываем
            if (!double.IsNaN(s.CpuWatts) || !CpuPower.Broken) c.Add("cpu.power", "Мощность процессора", "Вт", s.CpuWatts, 0);
            c.Info("Ядер / потоков", (cores > 0 ? cores + " / " : "") + Environment.ProcessorCount);
            c.Info("Базовая частота", SensorFmt.Num(s.CpuBaseMHz, 0, "МГц"));
            if (s.Cores.Length > 0)
            {
                var busiest = s.Cores.Select((v, i) => new { v, i }).OrderByDescending(x => x.v).Take(3);
                c.Info("Самые загруженные", string.Join(", ", busiest.Select(x => "№" + (x.i + 1) + " " + x.v.ToString("0") + "%")));
                c.Info("Загружено больше 80%", s.Cores.Count(v => v > 80) + " из " + s.Cores.Length);
                c.Info("Простаивает", s.Cores.Count(v => v < 5) + " из " + s.Cores.Length);
                // каждое ядро — отдельной строкой: загрузка сейчас, минимум, максимум, среднее и график за минуту
                for (int ci = 0; ci < s.Cores.Length; ci++) c.Add("cpu.core" + ci, "Ядро " + (ci + 1), "%", s.Cores[ci], 0);
            }
            return c;
        }

        static SensorGroup Memory(MonSnapshot s)
        {
            var m = new SensorGroup { Title = "Память" };
            bool ok = s.RamTotalGB > 0;   // до первого замера память не известна
            m.Add("ram.used", "ОЗУ занято", "ГБ", ok ? s.RamUsedGB : double.NaN, 1);
            m.Add("ram.pct", "Занятость ОЗУ", "%", ok ? s.RamPct : double.NaN, 0);
            m.Add("ram.free", "Свободно ОЗУ", "ГБ", ok ? s.RamTotalGB - s.RamUsedGB : double.NaN, 1);
            m.Info("Всего ОЗУ", ok ? SensorFmt.Num(s.RamTotalGB, 1, "ГБ") : "—");
            return m;
        }

        static SensorGroup Disk(MonSnapshot s)
        {
            var d = new SensorGroup { Title = "Диск" };
            d.Add("disk.busy", "Диск занят", "%", s.DiskPct, 0);
            d.Add("disk.read", "Чтение", "МБ/с", s.DiskReadMBs, 1);
            d.Add("disk.write", "Запись", "МБ/с", s.DiskWriteMBs, 1);
            return d;
        }

        static SensorGroup Network(MonSnapshot s)
        {
            var n = new SensorGroup { Title = "Сеть" };
            n.Add("net.down", "Приём", "Мбит/с", s.NetDownMbit, 1);
            n.Add("net.up", "Отдача", "Мбит/с", s.NetUpMbit, 1);
            return n;
        }
    }

    // Таблица датчиков: заголовки групп; в строке — название, сейчас, минимум, максимум, среднее и график
    class SensorTable : Control, IMeasured
    {
        public Control Action;   // кнопка в шапке справа (сейчас — «Сбросить»)
        List<SensorGroup> groups = new List<SensorGroup>();
        readonly Dictionary<string, SensorStat> stats = new Dictionary<string, SensorStat>();

        public SensorTable()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
        }

        // Стиль Windows 11 (только в отдельном окне «Датчики»): каждая группа — своя скруглённая карточка на сером фоне.
        // На главной странице «Датчики» остаётся прежний вид.
        bool cards;
        public bool Cards
        {
            get { return cards; }
            set { cards = value; BackColor = value ? Theme.Bg : Theme.Card; Invalidate(); }
        }
        int Side { get { return cards ? Ui.Px(12) : 0; } }      // поля между карточками и краем окна
        int Pad { get { return Side + Ui.Px(18); } }            // отступ текста от края (внутри карточки — от её края)
        DateTime since = DateTime.Now;                           // с какого времени идут минимум и максимум

        int HeadTop { get { return Ui.Px(48); } }
        int ColH { get { return Ui.Px(22); } }
        int RowsTop { get { return HeadTop + ColH + Ui.Px(8); } }
        int GroupH { get { return Ui.Px(30); } }
        int RowH { get { return Ui.Px(24); } }
        int CardH { get { return Ui.Px(84); } }      // плитка одного ядра
        int CardGap { get { return Ui.Px(8); } }

        // Ядра идут плитками с графиками: 5 в ряд на широком окне, 2 — на узком
        static bool IsCore(Sensor it) { return it.Key != null && it.Key.StartsWith("cpu.core", StringComparison.Ordinal); }
        static int CoreCols(int width) { return width >= Ui.Px(640) ? 5 : 2; }
        static int CoreRows(int n, int width) { int cols = CoreCols(width); return (n + cols - 1) / cols; }
        static int CoreRun(List<Sensor> items, int from)
        {
            int n = 0;
            while (from + n < items.Count && IsCore(items[from + n])) n++;
            return n;
        }

        // Высота одной группы: заголовок, строки и плитки ядер (в карточке — с отступами сверху и снизу)
        int GroupHeight(SensorGroup g, int width)
        {
            int h = GroupH + (cards ? Ui.Px(4) : 0);
            int k = 0;
            while (k < g.Items.Count)
            {
                if (IsCore(g.Items[k])) { int n = CoreRun(g.Items, k); h += CoreRows(n, width) * (CardH + CardGap); k += n; }
                else { h += RowH; k++; }
            }
            return cards ? h + Ui.Px(8) : h;
        }

        public int HeightFor(int width)
        {
            int h = RowsTop;
            foreach (var g in groups)
            {
                if (g.Items.Count == 0) continue;
                h += GroupHeight(g, width) + (cards ? Ui.Px(10) : 0);
            }
            return h + (cards ? Side + Ui.Px(8) : Ui.Px(14));
        }

        // record: писать замер в минимум, максимум и график (до первого замера памяти — нет)
        public void Feed(List<SensorGroup> list, bool record)
        {
            groups = list;
            if (record)
                foreach (var g in list)
                    foreach (var it in g.Items)
                    {
                        if (it.Key == null || double.IsNaN(it.Value)) continue;
                        SensorStat st;
                        if (!stats.TryGetValue(it.Key, out st)) stats[it.Key] = st = new SensorStat();
                        st.Add(it.Value);
                    }
            Invalidate();
        }

        public void ResetMinMax()
        {
            foreach (var st in stats.Values) st.ResetMinMax();
            since = DateTime.Now;
            Invalidate();
        }

        // Столбцы: название слева; справа — сейчас, минимум, максимум, среднее и график.
        // Окно может быть самым узким (880 px — минимум программы): тогда график прячется, числа сжимаются, название остаётся.
        internal class Cols { public int NameX, NameW, GraphX, GraphW, NumW; public int[] NumX = new int[4]; }

        internal static Cols MakeCols(int width, int margin = 0)
        {
            var c = new Cols();
            int pad = margin + Ui.Px(18), gap = Ui.Px(8), nameMin = Ui.Px(150);
            int avail = Math.Max(0, width - pad * 2);
            c.GraphW = avail >= Ui.Px(620) ? Ui.Px(130) : 0;
            int gaps = gap * (c.GraphW > 0 ? 5 : 4);
            c.NumW = Math.Max(Ui.Px(56), Math.Min(Ui.Px(84), (avail - nameMin - c.GraphW - gaps) / 4));
            c.GraphX = width - pad - c.GraphW;
            int x = c.GraphX - (c.GraphW > 0 ? gap : 0);
            for (int i = 3; i >= 0; i--) { c.NumX[i] = x - c.NumW; x = c.NumX[i]; }
            c.NameX = pad;
            c.NameW = Math.Max(Ui.Px(60), c.NumX[0] - gap - pad);
            return c;
        }

        // Цвет для температуры, как на дисках: от 85 °C жёлтый, от 95 °C красный
        static Color HeatColor(Sensor it, Color normal)
        {
            if (it.Unit != "°C" || double.IsNaN(it.Value)) return normal;
            if (it.Value >= 95) return Ui.Hex("#FF99A4");
            if (it.Value >= 85) return Ui.Hex("#FCE100");
            return normal;
        }

        // Кнопка в шапке стоит справа, на одной линии с названием
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Action == null) return;
            Action.SetBounds(Width - Pad - Action.Width, Ui.Px(12), Action.Width, Action.Height);
        }

        // Карточка группы в стиле Windows 11: скруглённые углы и тонкая рамка
        void DrawCard(Graphics g, Rectangle r)
        {
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = Theme.Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f), Ui.Px(8)))
            {
                using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
                using (var pen = new Pen(Theme.Stroke)) g.DrawPath(pen, p);
            }
            g.SmoothingMode = mode;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int pad = Pad;
            Color surface = cards ? Theme.Bg : Theme.Card;   // фон, на котором стоят заголовки
            if (cards) g.Clear(Theme.Bg);
            else Theme.FillCard(g, this, Theme.Card, Ui.Px(6));
            TextRenderer.DrawText(g, Glyph.Chart, Theme.Icons, new Rectangle(pad - Ui.Px(2), Ui.Px(14), Ui.Px(28), Ui.Px(28)), Theme.Text, surface, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Lang.T("Датчики"), Theme.Semibold, new Point(pad + Ui.Px(34), Ui.Px(18)), Theme.TextSecondary, surface, TextWrap.Flags);
            if (cards)
            {
                // подпись справа от заголовка: с какого времени считаются минимум и максимум (место — до кнопки «Сбросить»)
                int tx = pad + Ui.Px(34) + TextRenderer.MeasureText(Lang.T("Датчики"), Theme.Semibold).Width + Ui.Px(14);
                int right = Width - pad - (Action != null ? Action.Width + Ui.Px(12) : 0);
                if (right > tx + Ui.Px(40))
                    TextRenderer.DrawText(g, Lang.F("Минимум и максимум — с {0}. Обновляется каждую секунду.", since.ToString("HH:mm:ss")), Theme.Small,
                        new Rectangle(tx, Ui.Px(18), right - tx, Ui.Px(22)), Theme.TextDim, surface,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.Left | TextWrap.Flags);
            }

            var c = MakeCols(Width, Side);
            var head = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextWrap.Flags;
            TextRenderer.DrawText(g, Lang.T("Датчик"), Theme.Small, new Rectangle(c.NameX + Ui.Px(8), HeadTop, c.NameW, ColH), Theme.TextDim, surface, head | TextFormatFlags.Left);
            string[] heads = { "Сейчас", "Минимум", "Максимум", "Среднее" };
            for (int i = 0; i < heads.Length; i++)
                TextRenderer.DrawText(g, Lang.T(heads[i]), Theme.Small, new Rectangle(c.NumX[i], HeadTop, c.NumW - Ui.Px(8), ColH), Theme.TextDim, surface, head | TextFormatFlags.Right);
            if (c.GraphW > 0)
                TextRenderer.DrawText(g, Lang.T("За минуту"), Theme.Small, new Rectangle(c.GraphX, HeadTop, c.GraphW, ColH), Theme.TextDim, surface, head | TextFormatFlags.Right);
            if (!cards)
                using (var pen = new Pen(Color.FromArgb(40, 255, 255, 255))) g.DrawLine(pen, pad, RowsTop - Ui.Px(3), Width - pad, RowsTop - Ui.Px(3));

            int y = RowsTop;
            foreach (var grp in groups)
            {
                if (grp.Items.Count == 0) continue;
                if (cards)
                {
                    y += Ui.Px(10);
                    DrawCard(g, new Rectangle(Side, y, Width - Side * 2, GroupHeight(grp, Width)));
                }
                int inset = cards ? Ui.Px(4) : 0;
                TextRenderer.DrawText(g, Lang.T(grp.Title), Theme.Semibold, new Rectangle(c.NameX, y + inset, Width - pad * 2, GroupH), Theme.Accent, Theme.Card,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextWrap.Flags);
                y += GroupH + inset;
                int k = 0;
                while (k < grp.Items.Count)
                {
                    if (IsCore(grp.Items[k]))
                    {
                        int n = CoreRun(grp.Items, k);
                        y = DrawCores(g, grp.Items, k, n, y);
                        k += n;
                    }
                    else
                    {
                        DrawItem(g, c, grp.Items[k], y);
                        // тонкая линия между строками внутри карточки (после последней строки и перед плитками ядер — нет)
                        if (cards && k + 1 < grp.Items.Count && !IsCore(grp.Items[k + 1]))
                            using (var pen = new Pen(Color.FromArgb(22, 255, 255, 255))) g.DrawLine(pen, c.NameX, y + RowH - 1, Width - pad, y + RowH - 1);
                        y += RowH;
                        k++;
                    }
                }
                if (cards) y += Ui.Px(8);
            }
        }

        // Карточки ядер подряд: сетка, как на фото
        int DrawCores(Graphics g, List<Sensor> items, int from, int n, int y)
        {
            int cols = CoreCols(Width), pad = Pad, gap = Ui.Px(8);
            int cardW = (Width - pad * 2 - gap * (cols - 1)) / cols;
            for (int i = 0; i < n; i++)
                DrawCore(g, items[from + i], new Rectangle(pad + (i % cols) * (cardW + gap), y + (i / cols) * (CardH + CardGap), cardW, CardH));
            return y + CoreRows(n, Width) * (CardH + CardGap);
        }

        // Плитка ядра, как на образце: название и текущая загрузка сверху, график за минуту снизу
        void DrawCore(Graphics g, Sensor it, Rectangle r)
        {
            Color card = Theme.Blend(Theme.Card, Color.White, 0.05f);
            using (var p = Theme.Round(r, Ui.Px(6)))
            using (var b = new SolidBrush(card)) g.FillPath(b, p);
            SensorStat st = null;
            if (it.Key != null) stats.TryGetValue(it.Key, out st);
            int pad = Ui.Px(8), inner = r.Width - pad * 2;
            var left = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.Left | TextWrap.Flags;
            TextRenderer.DrawText(g, Lang.T(it.Name), Theme.Small, new Rectangle(r.X + pad, r.Y + Ui.Px(4), inner, Ui.Px(16)), Theme.TextSecondary, card, left);
            TextRenderer.DrawText(g, Lang.T(SensorFmt.Num(it.Value, it.Decimals, it.Unit)), Theme.Semibold, new Rectangle(r.X + pad, r.Y + Ui.Px(19), inner, Ui.Px(20)), Theme.Text, card, left);
            Spark(g, new Rectangle(r.X + pad, r.Y + Ui.Px(42), inner, r.Height - Ui.Px(48)), st, it.Unit);
        }

        void DrawItem(Graphics g, Cols c, Sensor it, int y)
        {
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextWrap.Flags;
            TextRenderer.DrawText(g, Lang.T(it.Name), Theme.Small, new Rectangle(c.NameX + Ui.Px(8), y, c.NameW - Ui.Px(8), RowH), Theme.TextSecondary, Theme.Card, flags | TextFormatFlags.Left);
            if (it.Text != null)
            {
                // строка без числа: текст занимает всё место справа от названия
                TextRenderer.DrawText(g, Lang.T(it.Text), Theme.Small, new Rectangle(c.NumX[0], y, c.GraphX + c.GraphW - c.NumX[0], RowH), Theme.Text, Theme.Card, flags | TextFormatFlags.Left);
                return;
            }

            SensorStat st = null;
            if (it.Key != null) stats.TryGetValue(it.Key, out st);
            var right = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.Right | TextWrap.Flags;
            string cur = Lang.T(SensorFmt.Num(it.Value, it.Decimals, it.Unit));
            string mn = "—", mx = "—", av = "—";
            if (st != null)
            {
                mn = Lang.T(SensorFmt.Num(st.Min, it.Decimals, it.Unit));
                mx = Lang.T(SensorFmt.Num(st.Max, it.Decimals, it.Unit));
                av = Lang.T(SensorFmt.Num(st.Avg, it.Decimals, it.Unit));
            }
            int w = c.NumW - Ui.Px(8);
            TextRenderer.DrawText(g, cur, Theme.Body, new Rectangle(c.NumX[0], y, w, RowH), HeatColor(it, Theme.Text), Theme.Card, right);
            TextRenderer.DrawText(g, mn, Theme.Small, new Rectangle(c.NumX[1], y, w, RowH), Theme.TextSecondary, Theme.Card, right);
            TextRenderer.DrawText(g, mx, Theme.Small, new Rectangle(c.NumX[2], y, w, RowH), Theme.TextSecondary, Theme.Card, right);
            TextRenderer.DrawText(g, av, Theme.Small, new Rectangle(c.NumX[3], y, w, RowH), Theme.TextSecondary, Theme.Card, right);
            if (c.GraphW > 0) Spark(g, new Rectangle(c.GraphX, y + Ui.Px(4), c.GraphW, RowH - Ui.Px(8)), st, it.Unit);
        }

        // Мини-график за минуту. Проценты — от 0 до 100, остальное — от наименьшего замера до наибольшего
        static void Spark(Graphics g, Rectangle r, SensorStat st, string unit)
        {
            if (st == null || st.Hist.Count < 2) return;
            double[] v = st.Hist.ToArray();
            double lo = 0, hi = 100;
            if (unit != "%") { lo = v.Min(); hi = v.Max(); if (hi - lo < 1e-6) hi = lo + 1; }
            var pts = new PointF[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                float x = r.Left + r.Width * (i + SysMonitor.HistoryLen - v.Length) / (float)(SysMonitor.HistoryLen - 1);
                double t = Math.Max(0, Math.Min(1, (v[i] - lo) / (hi - lo)));
                pts[i] = new PointF(x, r.Bottom - 2 - (float)t * (r.Height - 4));
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = Theme.Round(r, Ui.Px(4)))
            using (var b = new SolidBrush(Theme.Blend(Theme.Card, Color.Black, 0.25f))) g.FillPath(b, p);
            var fill = new List<PointF>(pts) { new PointF(pts[pts.Length - 1].X, r.Bottom), new PointF(pts[0].X, r.Bottom) };
            using (var b = new SolidBrush(Color.FromArgb(50, Theme.Accent))) g.FillPolygon(b, fill.ToArray());
            using (var pen = new Pen(Theme.Accent, Math.Max(1.5f, Ui.Scale * 1.5f))) g.DrawLines(pen, pts);
            g.SmoothingMode = SmoothingMode.Default;
        }
    }
}
