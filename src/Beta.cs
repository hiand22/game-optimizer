using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace VrOptimizer
{
    // Бета-функции: включаются переключателем в «Настройках» (по умолчанию выключены)
    static class BetaFeatures
    {
        public static bool On { get { return AppSettings.GetBool("Beta", false); } set { AppSettings.SetBool("Beta", value); } }
    }

    // Список игр с официальным DLSS 5: встроенный + свежий с GitHub (docs/dlss5-games.json), чтобы новые игры
    // появлялись без обновления программы. Только список названий — ничего не скачивается в игры.
    static class Dlss5List
    {
        static List<string> fresh;
        static DateTime freshAt = DateTime.MinValue;

        public static List<string> Get()
        {
            var list = new List<string>(NvTech.Dlss5Games);
            if (fresh == null || (DateTime.Now - freshAt).TotalHours > 6)
            {
                freshAt = DateTime.Now;
                try { if (Updater.OnlineConfigured) fresh = Parse(News.Get("https://raw.githubusercontent.com/" + Updater.Repo + "/main/docs/dlss5-games.json")); }
                catch { }
            }
            if (fresh != null) foreach (var g in fresh) if (!list.Any(x => Key(x) == Key(g))) list.Add(g);
            return list;
        }

        // {"games": ["NBA 2K27", "..."]}
        public static List<string> Parse(string json)
        {
            var res = new List<string>();
            var root = new JavaScriptSerializer().DeserializeObject(json) as IDictionary<string, object>;
            object arr;
            if (root != null && root.TryGetValue("games", out arr) && arr is object[])
                foreach (var o in (object[])arr)
                {
                    string s = (o as string ?? "").Trim();
                    if (s.Length > 0 && s.Length <= 100 && res.Count < 500) res.Add(s);
                }
            return res;
        }

        public static string Key(string s) { return Regex.Replace((s ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]", ""); }

        public static bool Has(List<string> list, string game)
        {
            string k = Key(game);
            return k.Length > 0 && list.Any(d => Key(d).Length > 0 && k.Contains(Key(d)));
        }
    }

    // «Проверка DLSS в игре» (бета): официальный ли DLSS 5, не стоит ли уже фанатский мод, какие файлы DLSS
    // в папке игры и включена ли в драйвере новейшая модель DLSS. Только чтение.
    static class DlssCheck
    {
        static readonly Dictionary<string, string> Parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "nvngx_dlss.dll", "Super Resolution" }, { "nvngx_dlssg.dll", "Frame Generation" }, { "nvngx_dlssd.dll", "Ray Reconstruction" }
        };
        static readonly Regex FanMod = new Regex(@"dlss[\s_\-\.]?5", RegexOptions.IgnoreCase);

        public class Found { public List<string> Dlss = new List<string>(); public List<string> Mods = new List<string>(); }

        // Файлы в папке игры: не глубже 6 уровней и не больше 60 000 файлов — большие игры не должны «вешать» проверку
        public static Found Scan(string dir)
        {
            var f = new Found();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return f;
            var queue = new Queue<KeyValuePair<string, int>>();
            queue.Enqueue(new KeyValuePair<string, int>(dir, 0));
            int files = 0;
            var sw = Stopwatch.StartNew();
            while (queue.Count > 0 && files < 60000 && sw.ElapsedMilliseconds < 8000)
            {
                var cur = queue.Dequeue();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(cur.Key))
                    {
                        files++;
                        string name = Path.GetFileName(file);
                        string part;
                        if (Parts.TryGetValue(name, out part))
                        {
                            string ver = "";
                            try { ver = (FileVersionInfo.GetVersionInfo(file).FileVersion ?? "").Replace(',', '.').Replace(" ", ""); } catch { }
                            string line = part + (ver.Length > 0 ? " " + ver : "");
                            if (!f.Dlss.Contains(line)) f.Dlss.Add(line);
                        }
                        else if (FanMod.IsMatch(name) && f.Mods.Count < 5) f.Mods.Add(name);
                    }
                    if (cur.Value >= 6) continue;
                    foreach (var sub in Directory.EnumerateDirectories(cur.Key))
                    {
                        try { if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                        if (FanMod.IsMatch(Path.GetFileName(sub)) && f.Mods.Count < 5) f.Mods.Add(Path.GetFileName(sub) + "\\");
                        queue.Enqueue(new KeyValuePair<string, int>(sub, cur.Value + 1));
                    }
                }
                catch { }
            }
            return f;
        }

        // Возвращает true, если в игре есть DLSS (тогда имеет смысл новейшая модель из драйвера)
        public static bool Run(GameInfo g, List<string> dlss5Games, bool driverLatest)
        {
            Log.Head(string.Format("DLSS в игре «{0}»", g.Name));
            bool nvidia = GpuVendor.Main == "nvidia";
            if (!nvidia) Log.Warn("DLSS работает только на видеокартах NVIDIA RTX — у тебя другая видеокарта. В игре можно включить FSR или XeSS.");
            else if (!NvTech.HasDlss5) Log.Info("DLSS 5 есть только на RTX 50. У твоей видеокарты — обычный DLSS (апскейл, а на RTX 40 и 50 ещё и генерация кадров).");

            bool official = Dlss5List.Has(dlss5Games, g.Name);
            if (official)
                Log.Ok("DLSS 5 — официально: его добавил разработчик игры. Включается в игре: «Настройки» → «Графика» → DLSS 5.");
            else
            {
                Log.Info("DLSS 5 официально нет: разработчик игры его не добавил.");
                Log.Tip("Для неё бывают фанатские моды DLSS 5 — это не от NVIDIA и не от разработчика игры. Программа их не ставит: чужой код, бывают копии с вирусами, а в онлайн-играх с античитом за них банят.");
            }

            var found = Scan(g.Dir);
            if (found.Mods.Count > 0 && !official)   // у официальных игр файлы DLSS 5 — свои
                Log.Warn("Похоже, в игре уже стоит фанатский мод DLSS 5: " + string.Join(", ", found.Mods) + ". Если игра вылетает или мерцает — удали его. В онлайн-играх с античитом за него могут забанить.");
            if (found.Dlss.Count > 0)
            {
                Log.Ok("DLSS в игре есть: " + string.Join(", ", found.Dlss) + ".");
                if (nvidia)
                {
                    if (driverLatest) Log.Ok("В драйвере NVIDIA включена новейшая модель DLSS — игра использует её вместо своей версии.");
                    else Log.Tip("Новейшая модель DLSS в драйвере выключена — игра работает со своей версией DLSS.");
                }
            }
            else Log.Info("В папке игры нет файлов DLSS — значит, DLSS в этой игре нет и драйвер его не добавит. Попробуй FSR или XeSS в настройках графики игры.");
            return found.Dlss.Count > 0;
        }
    }
}
