using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace VrOptimizer
{
    // Запись датчиков в CSV-файл: одна строка в секунду, пока запись включена (кнопка в окне «Датчики»).
    // Файлы лежат в «Документах» → «Игровой оптимизатор». Разделитель — точка с запятой, открывается в Excel.
    class SensorLog : IDisposable
    {
        public static string FolderOverride;   // для самопроверки: писать во временную папку

        public static string Folder
        {
            get
            {
                if (!string.IsNullOrEmpty(FolderOverride)) return FolderOverride;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Игровой оптимизатор");
            }
        }

        bool enabled;
        StreamWriter writer;
        string[] keys;                                    // столбцы по ключу датчика, в порядке первой строки
        public string FilePath { get; private set; }
        public bool Active { get { return enabled; } }

        // Включить запись. Файл откроется, как только придут первые замеры.
        public void Begin() { enabled = true; }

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
                    if (i.Key != null && i.Text == null && !values.ContainsKey(i.Key)) values[i.Key] = i.Value;
            var cells = new List<string> { DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) };
            foreach (var k in keys)
            {
                double v;
                cells.Add(values.TryGetValue(k, out v) && !double.IsNaN(v) ? v.ToString("0.###", CultureInfo.InvariantCulture) : "");
            }
            writer.WriteLine(string.Join(";", cells));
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
            return groups.Any(g => g.Items.Any(i => i.Key != null && i.Text == null && !double.IsNaN(i.Value)));
        }

        // Открыть новый файл и записать заголовок: время и все числовые датчики
        void Open(List<SensorGroup> groups)
        {
            Directory.CreateDirectory(Folder);
            FilePath = Path.Combine(Folder, "датчики-" + DateTime.Now.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture) + ".csv");
            var seen = new HashSet<string>();
            var keyList = new List<string>();
            var cols = new List<string>();
            foreach (var g in groups)
                foreach (var i in g.Items)
                {
                    if (i.Key == null || i.Text != null || !seen.Add(i.Key)) continue;
                    keyList.Add(i.Key);
                    cols.Add(g.Title + " / " + i.Name + (i.Unit.Length > 0 ? " (" + i.Unit + ")" : ""));
                }
            keys = keyList.ToArray();
            writer = new StreamWriter(FilePath, false, new UTF8Encoding(true));
            writer.WriteLine("time;" + string.Join(";", cols.Select(Quote)));
            writer.Flush();
        }

        // Название с точкой с запятой или кавычкой — в кавычках
        static string Quote(string s)
        {
            return s.IndexOfAny(new[] { ';', '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }
    }
}
