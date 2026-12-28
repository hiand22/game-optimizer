using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace VrOptimizer
{
    // Запись датчиков в CSV-файл: строка на каждый замер, пока запись включена (кнопка в окне «Датчики»).
    // Замер идёт раз в секунду, во время игры — раз в три, чтобы не отнимать у неё кадры.
    // Файлы лежат в «Документах» → «GameOptimizer». Разделители — как в региональных настройках Windows: по ним Excel делит строку
    // на столбцы и отличает числа от текста (в русских, украинских и немецких — «;» и запятая в дробях).
    class SensorLog : IDisposable
    {
        public static string FolderOverride;   // для самопроверки: писать во временную папку

        public static string Folder
        {
            get
            {
                if (!string.IsNullOrEmpty(FolderOverride)) return FolderOverride;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "GameOptimizer");
            }
        }

        // Эти датчики бывают не сразу: FPS — когда запустится игра, температура и мощность процессора — после первых замеров.
        // Добавить столбец в начатый файл нельзя, поэтому место под них есть всегда: ключ, группа, название, единица
        static readonly string[][] Late = {
            new[] { "game.fps", "Игра", "FPS сейчас", "FPS" },
            new[] { "cpu.temp", "Процессор", "Температура процессора", "°C" },
            new[] { "cpu.power", "Процессор", "Мощность процессора", "Вт" }
        };

        readonly NumberFormatInfo numbers;
        readonly string sep;
        bool enabled;
        StreamWriter writer;
        string[] keys;                                    // столбцы по ключу датчика
        public string FilePath { get; private set; }
        public bool Active { get { return enabled; } }

        public SensorLog() : this(CultureInfo.CurrentCulture) { }

        public SensorLog(CultureInfo region)
        {
            numbers = region.NumberFormat;
            sep = region.TextInfo.ListSeparator;
            if (string.IsNullOrWhiteSpace(sep) || sep == numbers.NumberDecimalSeparator) sep = ";";   // одинаковые разделители слили бы числа
        }

        // Включить запись. Файл откроется, как только придут первые замеры.
        public void Begin() { enabled = true; FilePath = null; }

        // Одна строка: время и значения (пусто там, где датчика сейчас нет). Файл создаётся при первой строке.
        public void Write(List<SensorGroup> groups)
        {
            if (!enabled) return;
            if (writer == null)
            {
                if (!HasNumbers(groups)) return;
                Open(groups);
            }
            var values = new Dictionary<string, double>();
            foreach (var g in groups)
                foreach (var i in g.Items)
                    values[i.Key] = i.Value;
            var cells = new List<string> { DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) };
            foreach (var k in keys)
            {
                double v;
                cells.Add(values.TryGetValue(k, out v) && !double.IsNaN(v) ? v.ToString("0.###", numbers) : "");
            }
            writer.WriteLine(string.Join(sep, cells));
            writer.Flush();
        }

        public void Stop()
        {
            enabled = false;
            if (writer == null) return;
            writer.Dispose();
            writer = null;
        }

        public void Dispose() { Stop(); }

        static bool HasNumbers(List<SensorGroup> groups)
        {
            return groups.Any(g => g.Items.Any(i => !double.IsNaN(i.Value)));
        }

        // Открыть новый файл и записать заголовок: время, FPS и все числовые датчики
        void Open(List<SensorGroup> groups)
        {
            Directory.CreateDirectory(Folder);
            FilePath = Path.Combine(Folder, "sensors-" + DateTime.Now.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture) + ".csv");
            var seen = new HashSet<string>();
            var keyList = new List<string>();
            var cols = new List<string> { Lang.T("Время") };
            Action<string, string, string, string> column = (key, group, name, unit) =>
            {
                if (!seen.Add(key)) return;
                keyList.Add(key);
                cols.Add(Lang.T(group) + " / " + Lang.T(name) + (unit.Length > 0 ? " (" + SensorFmt.Unit(unit) + ")" : ""));
            };
            column(Late[0][0], Late[0][1], Late[0][2], Late[0][3]);   // FPS — первым: его ищут в первую очередь
            foreach (var g in groups)
                foreach (var i in g.Items)
                    column(i.Key, g.Title, i.Name, i.Unit);
            foreach (var l in Late) column(l[0], l[1], l[2], l[3]);
            keys = keyList.ToArray();
            writer = new StreamWriter(FilePath, false, new UTF8Encoding(true));
            writer.WriteLine(string.Join(sep, cols.Select(Quote)));
            writer.Flush();
        }

        // Название с разделителем или кавычкой внутри — в кавычках
        string Quote(string s)
        {
            return s.Contains(sep) || s.IndexOfAny(new[] { '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }
    }
}
