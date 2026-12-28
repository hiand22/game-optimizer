using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;

namespace VrOptimizer
{
    // Свои модели шлемов: файлы models\<ключ>.fbx рядом с программой. Их кладёт сам пользователь.
    // Каждую модель можно включить или выключить в «Настройках». Если файла нет или модель выключена —
    // показывается встроенная.
    static class ModelFiles
    {
        public static readonly string[] Keys = { "quest2", "quest3", "questpro", "pico4", "index", "vive", "reverb", "beyond", "tower", "laptop", "gpu" };

        public static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            { "quest2", "Meta Quest 2" }, { "quest3", "Meta Quest 3" }, { "questpro", "Meta Quest Pro" }, { "pico4", "Pico 4" },
            { "index", "Valve Index" }, { "vive", "HTC Vive" }, { "reverb", "HP Reverb G2" }, { "beyond", "Bigscreen Beyond" },
            { "tower", "Системный блок (tower)" }, { "laptop", "Ноутбук (laptop)" }, { "gpu", "Видеокарта (gpu)" }
        };

        static readonly Dictionary<string, Mesh3D> cache = new Dictionary<string, Mesh3D>();

        public static string Dir { get { return Path.Combine(Updater.Dir, "models"); } }

        public static string FbxPath(string key) { return Path.Combine(Dir, key + ".fbx"); }

        public static bool Found(string key) { return File.Exists(FbxPath(key)); }

        public static bool Enabled(string key) { return AppSettings.GetBool("Model_" + key, true); }

        public static void SetEnabled(string key, bool on) { AppSettings.SetBool("Model_" + key, on); }

        // Файлы из папки программы appDir, которые программа показывает как свои модели (пути от appDir). Остальное в models — чужое
        public static List<string> FilesOf(string appDir)
        {
            var list = new List<string>();
            string dir = Path.Combine(appDir, "models");
            foreach (var key in Keys)
            {
                if (!File.Exists(Path.Combine(dir, key + ".fbx"))) continue;
                list.Add(Path.Combine("models", key + ".fbx"));
                string picture = TexturePath(key, dir);
                if (picture != null) list.Add(Path.Combine("models", Path.GetFileName(Path.GetDirectoryName(picture)), Path.GetFileName(picture)));
            }
            return list;
        }

        // Картинка основного цвета: файл base_color / diffuse / albedo в подпапке, в названии которой есть ключ модели
        // (например, «Quest2 Textures» для quest2)
        static string TexturePath(string key, string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return null;
                foreach (var sub in Directory.GetDirectories(dir))
                {
                    if (Path.GetFileName(sub).IndexOf(key, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    foreach (var f in Directory.GetFiles(sub))
                    {
                        string n = Path.GetFileName(f).ToLowerInvariant();
                        bool picture = n.EndsWith(".png") || n.EndsWith(".jpg") || n.EndsWith(".jpeg");
                        bool color = n.Contains("base_color") || n.Contains("basecolor") || n.Contains("diffuse") || n.Contains("albedo");
                        if (picture && color) return f;
                    }
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        // Модель из файла: читается один раз за запуск. null — модель выключена, файла нет или он не читается
        public static Mesh3D Load(string key)
        {
            if (!Enabled(key)) return null;
            Mesh3D m;
            if (!cache.TryGetValue(key, out m))
            {
                m = FbxReader.Load(FbxPath(key), Color.FromArgb(230, 230, 232), TexturePath(key, Dir));
                cache[key] = m;
            }
            return m;
        }
    }
}
