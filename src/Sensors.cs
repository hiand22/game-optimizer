using System;
using System.Collections.Generic;
using System.Linq;

namespace VrOptimizer
{
    // «Датчики»: что показывать. Устройства и их показатели собираются из последнего замера (Sensors.Build), минимум, максимум,
    // среднее и график хранит SensorStats. Как это нарисовано — в SensorBoard.cs. Нет данных — «—».

    // Один показатель: число с единицей
    class Sensor
    {
        public string Key;              // по нему хранятся минимум, максимум и график
        public string Name, Unit = "";
        public double Value = double.NaN;
        public int Decimals;
        public double Mark = double.NaN;   // с чем сравнить на графике: вся память, лимит мощности; NaN — не с чем
        public string MarkName;            // «лимит: {0}»
    }

    // Сведение без графика: «Режим — P0 · PCIe 4.0 x16». Good или Partly — поставить рядом знак
    class Fact
    {
        public string Name, Text;
        public Outcome? State;
    }

    class SensorGroup
    {
        public string Kind = "";        // game, gpu, cpu, ram, disk, net
        public string Title;            // название устройства; в файле записи с него начинается заголовок столбца
        public string Name;             // что это за устройство: «Видеокарта»
        public string Model;            // какое именно: «Core Ultra 7 265F». null — показывать Title
        public readonly List<Sensor> Items = new List<Sensor>();
        public readonly List<Fact> Facts = new List<Fact>();
        public readonly List<string> Notes = new List<string>();   // почему какого-то показателя нет

        public Sensor Add(string key, string name, string unit, double value, int decimals, double mark = double.NaN, string markName = null)
        {
            var s = new Sensor { Key = key, Name = name, Unit = unit, Value = value, Decimals = decimals, Mark = mark, MarkName = markName };
            Items.Add(s);
            return s;
        }

        public void Fact(string name, string text, Outcome? state = null) { if (!string.IsNullOrEmpty(text)) Facts.Add(new Fact { Name = name, Text = text, State = state }); }
        public void Note(string text) { if (!string.IsNullOrEmpty(text)) Notes.Add(text); }

        // Всё это одной строкой на языке программы
        public string NotesLine() { string all = ""; foreach (var n in Notes) all += (all.Length > 0 ? " " : "") + Lang.T(n); return all; }
        public Sensor Find(string key) { return Items.FirstOrDefault(i => i.Key == key); }
    }

    // Минимум, максимум и среднее со сброса и замеры за последние минуты. Замер помнит своё время: в игре датчики опрашиваются реже,
    // и по номерам точек график растягивался бы
    class SensorStat
    {
        public struct Point { public int At; public double V; }

        public double Min = double.NaN, Max = double.NaN, Sum;
        public long Count;
        public readonly Queue<Point> Hist = new Queue<Point>();

        public void Add(double v, int at)
        {
            if (Count == 0 || v < Min) Min = v;
            if (Count == 0 || v > Max) Max = v;
            Sum += v;
            Count++;
            Hist.Enqueue(new Point { At = at, V = v });
            while (unchecked(at - Hist.Peek().At) > SensorStats.KeepMs) Hist.Dequeue();
        }

        public void ResetMinMax() { Min = Max = double.NaN; Sum = 0; Count = 0; }

        public double Avg { get { return Count > 0 ? Sum / Count : double.NaN; } }
    }

    // Копия для рисования: её не трогает поток, который собирает замеры
    class SensorView
    {
        public double Min = double.NaN, Max = double.NaN, Avg = double.NaN;
        public SensorStat.Point[] Points = new SensorStat.Point[0];
    }

    // Все датчики. Раздел «Датчики» и отдельное окно показывают одни и те же минимум, максимум и график
    class SensorStats
    {
        public const int KeepMs = 10 * 60000;   // сколько помнить график
        readonly Dictionary<string, SensorStat> all = new Dictionary<string, SensorStat>();
        DateTime since = DateTime.Now;

        public DateTime Since { get { lock (all) return since; } }   // с какого времени идут минимум и максимум

        public void Add(IEnumerable<SensorGroup> groups, int at)
        {
            lock (all)
                foreach (var it in groups.SelectMany(g => g.Items))
                {
                    if (double.IsNaN(it.Value)) continue;
                    SensorStat st;
                    if (!all.TryGetValue(it.Key, out st)) all[it.Key] = st = new SensorStat();
                    st.Add(it.Value, at);
                }
        }

        // ms — за сколько последних миллисекунд нужны точки. С запасом: линия должна начинаться левее края графика
        public SensorView Read(string key, int ms)
        {
            int now = Environment.TickCount;
            lock (all)
            {
                SensorStat st;
                if (!all.TryGetValue(key, out st)) return new SensorView();
                return new SensorView { Min = st.Min, Max = st.Max, Avg = st.Avg, Points = st.Hist.Where(p => unchecked(now - p.At) <= ms + 8000).ToArray() };
            }
        }

        public void Reset()
        {
            lock (all) { foreach (var st in all.Values) st.ResetMinMax(); since = DateTime.Now; }
        }
    }

    static class SensorFmt
    {
        // 62 °C, 1500 МГц, 3.25 ГБ; нет числа — «—»
        public static string Num(double v, int decimals, string unit)
        {
            if (double.IsNaN(v)) return "—";
            if (decimals == 1 && Math.Abs(v) >= 100) decimals = 0;   // 950 Мбит/с: десятые у больших чисел ничего не говорят
            string s = decimals == 0 ? v.ToString("0") : decimals == 1 ? v.ToString("0.0") : v.ToString("0.00");
            return unit.Length > 0 ? s + " " + unit : s;
        }

        public static string Show(Sensor s) { return s == null ? "—" : Lang.T(Num(s.Value, s.Decimals, s.Unit)); }

        // Единица на языке программы. В словаре единицы записаны вместе с числом («{0} МГц»), поэтому переводим с числом и отбрасываем его
        public static string Unit(string unit) { return unit.Length == 0 ? "" : Lang.T("1 " + unit).Substring(2); }
    }

    // Какие датчики есть на этом компьютере — из последнего замера
    static class Sensors
    {
        public static readonly SensorStats Live = new SensorStats();
        static volatile string cpuModel;

        // Название процессора спрашиваем у Windows один раз и в фоне: ответ идёт заметную долю секунды
        public static void Learn()
        {
            if (cpuModel != null) return;
            string name = PcSummary.CleanCpu(CpuInfo.Name);
            if (name.Length > 0) cpuModel = name;
        }

        public static List<SensorGroup> Build(MonSnapshot s, int cpuCores)
        {
            bool wait = s.RamTotalGB <= 0;   // первый замер ещё не пришёл: устройства те же, вместо чисел «—»
            var list = new List<SensorGroup>();
            if (!double.IsNaN(s.GameFps) || s.GameFpsNote != null) list.Add(Game(s));   // идёт игра с замером FPS — первой
            list.AddRange(new[] { Gpu(s.Gpu, wait), Cpu(s, cpuCores, wait), Memory(s, wait), Disk(s), Network(s) });
            if (wait) foreach (var g in list) g.Note("Собираю данные…");
            return list;
        }

        // Игра: FPS сейчас. Если замера нет — причина
        static SensorGroup Game(MonSnapshot s)
        {
            var g = new SensorGroup { Kind = "game", Title = "Игра", Name = "Игра", Model = Profiles.ActiveGameName };
            g.Add("game.fps", "FPS сейчас", "FPS", s.GameFps, 0);
            g.Note(s.GameFpsNote);
            return g;
        }

        static SensorGroup Gpu(GpuSample g, bool wait)
        {
            var gr = new SensorGroup { Kind = "gpu", Title = g.Ok && !string.IsNullOrEmpty(g.Name) ? g.Name : "Видеокарта", Name = "Видеокарта" };
            // NVIDIA — всё, что отдаёт nvidia-smi; AMD и Intel — только то, что отдаёт сама Windows
            bool nv = g.Source != "windows";
            gr.Add("gpu.temp", "Температура ядра", "°C", g.Temp, 0, g.Temp + g.TempHeadroom, "предел: {0}");
            gr.Add("gpu.util", "Загрузка ядра", "%", g.Util, 0);
            if (!g.Ok)
            {
                if (!wait) gr.Note(GpuVendor.IsAmd ? "Windows не отдаёт данные видеокарты — обнови драйвер AMD." : "Подробности есть только для видеокарт NVIDIA (через утилиту nvidia-smi).");
                return gr;
            }
            if (nv) gr.Add("gpu.power", "Мощность", "Вт", g.PowerW, 0, g.PowerLimitW, "лимит: {0}");
            if (nv) gr.Add("gpu.core", "Частота ядра", "МГц", g.CoreMHz, 0, g.MaxCoreMHz, "максимум: {0}");
            gr.Add("gpu.mem", "Частота памяти", "МГц", g.MemMHz, 0, g.MaxMemMHz, "максимум: {0}");
            gr.Add("gpu.vram", "Видеопамять занята", "ГБ", g.VramUsedMB / 1024, 2, g.VramTotalMB / 1024, "всего: {0}");
            if (nv) gr.Add("gpu.memutil", "Загрузка памяти", "%", g.MemUtil, 0);
            if (nv)
            {
                gr.Add("gpu.fan", "Вентилятор", "%", g.FanPct, 0);
                gr.Add("gpu.headroom", "Запас до перегрева", "°C", g.TempHeadroom, 0);
                // Прочерк без объяснения непонятен: пишем, почему значения нет
                if (double.IsNaN(g.FanPct)) gr.Note("nvidia-smi не отдаёт обороты вентилятора. На ноутбуке вентилятором видеокарты обычно управляет сам ноутбук.");
                if (double.IsNaN(g.TempHeadroom)) gr.Note("nvidia-smi не сообщает запас до перегрева для этой видеокарты.");
            }
            else gr.Add("gpu.fanrpm", "Обороты вентилятора", "об/мин", g.FanRpm, 0);
            if (nv) gr.Fact("Снижение частоты", g.Throttle.Count > 0 ? string.Join(", ", g.Throttle) : "нет", g.Throttle.Count > 0 ? Outcome.Partly : Outcome.Good);
            if (!double.IsNaN(g.VramTotalMB)) gr.Fact("Видеопамять всего", SensorFmt.Num(g.VramTotalMB / 1024, 1, "ГБ"));
            if (nv)
            {
                string pcie = double.IsNaN(g.PcieGen) || double.IsNaN(g.PcieWidth) ? "" : string.Format("PCIe {0:0}.0 x{1:0}", g.PcieGen, g.PcieWidth);
                gr.Fact("Режим", g.PState.Length > 0 && pcie.Length > 0 ? g.PState + " · " + pcie : g.PState + pcie);
                if (!double.IsNaN(g.PowerLimitW)) gr.Fact("Лимит мощности", SensorFmt.Num(g.PowerLimitW, 0, "Вт"));
                if (!double.IsNaN(g.MaxCoreMHz)) gr.Fact("Макс. частота ядра", SensorFmt.Num(g.MaxCoreMHz, 0, "МГц"));
                if (!double.IsNaN(g.MaxMemMHz)) gr.Fact("Макс. частота памяти", SensorFmt.Num(g.MaxMemMHz, 0, "МГц"));
                // диапазон, в котором можно двигать лимит мощности (драйвер отдаёт его для карты целиком)
                if (!double.IsNaN(g.PowerMinW) && !double.IsNaN(g.PowerMaxW) && !double.IsNaN(g.PowerDefaultW))
                    gr.Fact("Диапазон мощности", Lang.F("{0}–{1} Вт, по умолчанию {2} Вт", SensorFmt.Num(g.PowerMinW, 0, ""), SensorFmt.Num(g.PowerMaxW, 0, ""), SensorFmt.Num(g.PowerDefaultW, 0, "")));
            }
            return gr;
        }

        static SensorGroup Cpu(MonSnapshot s, int cores, bool wait)
        {
            var c = new SensorGroup { Kind = "cpu", Title = "Процессор", Name = "Процессор", Model = cpuModel };
            c.Add("cpu.load", "Загрузка процессора", "%", s.CpuUsage, 0);
            // датчика нет и причина известна — пишем её вместо пустой строки
            if (!double.IsNaN(s.CpuTemp) || SysMonitor.CpuTempNote == null) c.Add("cpu.temp", "Температура процессора", "°C", s.CpuTemp, 0);
            else if (!wait) c.Note(Lang.F("Температура процессора: {0}", Lang.T(SysMonitor.CpuTempNote)));
            c.Add("cpu.clock", "Частота процессора", "МГц", s.CpuMHz, 0, s.CpuBaseMHz, "базовая: {0}");
            // счётчик мощности (RAPL) есть не у всех процессоров: если его нет совсем — строку не показываем
            if (!double.IsNaN(s.CpuWatts) || !CpuPower.Broken) c.Add("cpu.power", "Мощность процессора", "Вт", s.CpuWatts, 0);
            c.Fact("Ядер / потоков", (cores > 0 ? cores + " / " : "") + Environment.ProcessorCount);
            if (!double.IsNaN(s.CpuBaseMHz)) c.Fact("Базовая частота", SensorFmt.Num(s.CpuBaseMHz, 0, "МГц"));
            if (s.Cores.Length > 0)
            {
                c.Fact("Загружено больше 80%", s.Cores.Count(v => v > 80) + " из " + s.Cores.Length);
                c.Fact("Простаивает", s.Cores.Count(v => v < 5) + " из " + s.Cores.Length);
                // каждое ядро — отдельной плиткой. Windows считает загрузку по потокам: если их больше, чем ядер (Hyper-Threading, SMT),
                // «Ядро 12» у 8-ядерного процессора было бы неправдой
                string one = Threads(cores, s.Cores.Length) ? "Поток " : "Ядро ";
                for (int ci = 0; ci < s.Cores.Length; ci++) c.Add("cpu.core" + ci, one + (ci + 1), "%", s.Cores[ci], 0);
            }
            return c;
        }

        static bool Threads(int cores, int shown) { return cores > 0 && shown > cores; }
        public static bool IsCore(Sensor it) { return it.Key.StartsWith("cpu.core", StringComparison.Ordinal); }

        static SensorGroup Memory(MonSnapshot s, bool wait)
        {
            var m = new SensorGroup { Kind = "ram", Title = "Память", Name = "Память" };
            m.Add("ram.pct", "Занятость ОЗУ", "%", wait ? double.NaN : s.RamPct, 0);
            m.Add("ram.used", "ОЗУ занято", "ГБ", wait ? double.NaN : s.RamUsedGB, 1, s.RamTotalGB, "всего: {0}");
            m.Add("ram.free", "Свободно ОЗУ", "ГБ", wait ? double.NaN : s.RamTotalGB - s.RamUsedGB, 1, s.RamTotalGB, "всего: {0}");
            if (!wait) m.Fact("Всего ОЗУ", SensorFmt.Num(s.RamTotalGB, 1, "ГБ"));
            return m;
        }

        static SensorGroup Disk(MonSnapshot s)
        {
            var d = new SensorGroup { Kind = "disk", Title = "Диск", Name = "Диск" };
            d.Add("disk.busy", "Диск занят", "%", s.DiskPct, 0);
            d.Add("disk.read", "Чтение", "МБ/с", s.DiskReadMBs, 1);
            d.Add("disk.write", "Запись", "МБ/с", s.DiskWriteMBs, 1);
            return d;
        }

        static SensorGroup Network(MonSnapshot s)
        {
            var n = new SensorGroup { Kind = "net", Title = "Сеть", Name = "Сеть" };
            n.Add("net.down", "Приём", "Мбит/с", s.NetDownMbit, 1);
            n.Add("net.up", "Отдача", "Мбит/с", s.NetUpMbit, 1);
            return n;
        }
    }
}
