using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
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

    // Живая проверка Wi-Fi для VR (бета): 30 секунд пингуем роутер — пропадают ли пакеты и скачет ли задержка.
    // Измеряется связь ПК с роутером. Связь шлема с роутером по Wi-Fi этим тестом не измерить — это честно пишем в отчёте.
    static class WifiLive
    {
        public static string Gateway()
        {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback ||
                    ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) continue;
                foreach (var gw in ni.GetIPProperties().GatewayAddresses)
                    if (gw.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !gw.Address.Equals(System.Net.IPAddress.Any))
                        return gw.Address.ToString();
            }
            return null;
        }

        public static void Run()
        {
            Log.Head("Живая проверка Wi-Fi для VR (30 секунд)");
            string gw = Gateway();
            if (gw == null) { Log.Bad("Не нашёл роутер. Проверь, что ПК подключён к сети, и повтори."); return; }
            string band = Info.WifiBand();
            Log.Dim(Lang.F("Измеряю связь ПК с роутером ({0}). Шлем — отдельная связь, её этим тестом не измерить.", gw));
            Log.Dim("Как проверяю: шлю роутеру короткий пакет (ping) каждую секунду, 30 раз, и жду ответ до 1 секунды.");
            Log.Dim("Задержка — время, за которое пакет доходит до роутера и возвращается. Скачки — насколько задержка меняется от пакета к пакету. Потеря — пакет, на который роутер не ответил за секунду.");

            int sent = 0, lost = 0;
            var times = new List<double>();
            var seq = new List<string>();   // время ответа по порядку; «—», если ответа не было
            var ip = System.Net.IPAddress.Parse(gw);
            using (var ping = new System.Net.NetworkInformation.Ping())
            {
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < 30; i++)
                {
                    try
                    {
                        var r = ping.Send(ip, 1000);
                        sent++;
                        if (r.Status == System.Net.NetworkInformation.IPStatus.Success) { times.Add(r.RoundtripTime); seq.Add(r.RoundtripTime.ToString()); }
                        else { lost++; seq.Add("—"); }
                    }
                    catch { sent++; lost++; seq.Add("—"); }
                    // ждать до конца секунды, но не замирать: окно программы продолжает отвечать
                    while (sw.ElapsedMilliseconds < (i + 1) * 1000L)
                    {
                        System.Windows.Forms.Application.DoEvents();
                        System.Threading.Thread.Sleep(20);
                    }
                }
            }

            Log.Info(Lang.F("Отправлено: {0}, ответов: {1}, потеряно: {2}.", sent, sent - lost, lost));
            Log.Dim(Lang.F("Время ответа по пакетам, мс (— = нет ответа): {0}", string.Join(", ", seq)));

            if (times.Count > 0)
            {
                double avg = times.Average(), max = times.Max(), jump = 0;
                for (int i = 1; i < times.Count; i++) jump += Math.Abs(times[i] - times[i - 1]);
                jump = times.Count > 1 ? jump / (times.Count - 1) : 0;
                Log.Info(Lang.F("Задержка до роутера: в среднем {0} мс, максимум {1} мс, скачки около {2} мс.",
                    avg.ToString("0"), max.ToString("0"), jump.ToString("0")));
                Log.Dim("Правила: есть потерянные пакеты — плохо. Без потерь, средняя задержка до 5 мс и скачки до 3 мс — стабильно. Средняя задержка и скачки до 10 мс — терпимо. Иначе — нестабильно.");
                if (lost > 0) Log.Bad(Lang.F("Потеряно пакетов: {0} из {1}. В VR это даёт подёргивания и рывки картинки.", lost, sent));
                else if (jump <= 3 && avg <= 5) Log.Ok("Связь стабильная — для беспроводного VR хорошо.");
                else if (jump <= 10 && avg <= 10) Log.Warn("Связь терпимая: мелкие скачки задержки могут давать подёргивания в VR.");
                else Log.Bad("Связь нестабильная: беспроводной VR будет дёргаться. Поставь роутер ближе к ПК, отключи тяжёлые загрузки в сети.");
            }
            else Log.Bad("Роутер не ответил ни на один пакет. Некоторые роутеры не отвечают на эту проверку — тогда тест ничего не говорит о Wi-Fi.");

            if (band != null && band.StartsWith("2")) Log.Bad("ПК на Wi-Fi 2,4 ГГц — для VR это слишком медленно. Переключи на 5 или 6 ГГц.");
            else if (band == null) Log.Dim("ПК подключён кабелем — это лучший вариант для Air Link и Virtual Desktop.");
            Log.Tip("Шлем по Wi-Fi: держи роутер в одной комнате с местом игры, без стен между ними, и используй 5 или 6 ГГц.");
            Log.Dim("Не проверяется: связь шлема с роутером по Wi-Fi, скорость передачи, интернет и серверы игр.");
        }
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
                Log.Ok("DLSS 5 — официально: его добавил разработчик игры. Включается в настройках графики игры (пункт может называться «DLSS Neural Rendering»).");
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

    // Установка мода из папки, которую выбрал человек. Ничего не скачивает и не запускает: только копирует файлы.
    // Исполняемые файлы и скрипты из папки мода не переносятся; существующие файлы сохраняются рядом как .bak-<время>.
    static class DlssModInstall
    {
        static readonly HashSet<string> Blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".exe", ".bat", ".cmd", ".ps1", ".msi", ".vbs", ".js", ".lnk", ".scr", ".com", ".reg", ".hta" };

        public static bool IsBlocked(string path) { return Blocked.Contains(Path.GetExtension(path)); }

        // Файлы мода (пути относительно папки), без исполняемых и скриптов и без ссылок
        public static List<string> Plan(string source)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(source) || !Directory.Exists(source)) return list;
            string root = Path.GetFullPath(source).TrimEnd('\\');
            foreach (var f in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                if (Blocked.Contains(Path.GetExtension(f))) continue;
                try { if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                list.Add(Path.GetFullPath(f).Substring(root.Length + 1));
            }
            return list;
        }

        public static bool HasDll(List<string> plan)
        {
            return plan.Any(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        }

        // Папка, где лежит главный exe игры: сначала «…-Win64-Shipping.exe», иначе крупный exe в папке Win64 (без CrashReport)
        public static string FindGameFolder(string gameDir)
        {
            if (string.IsNullOrEmpty(gameDir) || !Directory.Exists(gameDir)) return null;
            string byShipping = Search(gameDir, delegate(string dir)
            {
                return Directory.EnumerateFiles(dir, "*Win64-Shipping.exe").Any();
            });
            if (byShipping != null) return byShipping;
            return Search(gameDir, delegate(string dir)
            {
                if (!string.Equals(Path.GetFileName(dir), "Win64", StringComparison.OrdinalIgnoreCase)) return false;
                return Directory.EnumerateFiles(dir, "*.exe").Any(f => !Path.GetFileName(f).StartsWith("CrashReport", StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length > 20L * 1024 * 1024);
            });
        }

        // Поиск в ширину, не глубже 4 уровней и не больше 3000 папок
        static string Search(string root, Func<string, bool> matches)
        {
            var queue = new Queue<KeyValuePair<string, int>>();
            queue.Enqueue(new KeyValuePair<string, int>(root, 0));
            int visited = 0;
            while (queue.Count > 0 && visited < 3000)
            {
                var cur = queue.Dequeue();
                visited++;
                try
                {
                    if (matches(cur.Key)) return cur.Key;
                    if (cur.Value >= 4) continue;
                    foreach (var sub in Directory.EnumerateDirectories(cur.Key))
                    {
                        try { if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                        queue.Enqueue(new KeyValuePair<string, int>(sub, cur.Value + 1));
                    }
                }
                catch { }
            }
            return null;
        }

        // Строка журнала установки. Error = true — не получилось (в журнале красным). Текст уже на языке программы
        public class CopyLine
        {
            public bool Error;
            public string Text;
        }

        // Копирует план в папку игры. Существующий файл сначала переименовывается в .bak-<время>. Возвращает строки для журнала
        public static List<CopyLine> Copy(string source, string target, List<string> plan)
        {
            var log = new List<CopyLine>();
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            foreach (var rel in plan)
            {
                string src = Path.Combine(source, rel), dst = Path.Combine(target, rel);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    if (File.Exists(dst))
                    {
                        string bak = dst + ".bak-" + stamp;
                        File.Move(dst, bak);
                        log.Add(new CopyLine { Text = Lang.F("сохранил старый: {0} → {1}", rel, Path.GetFileName(bak)) });
                    }
                    File.Copy(src, dst, false);
                    if (new FileInfo(dst).Length != new FileInfo(src).Length) throw new IOException(Lang.T("размер не совпал"));
                    log.Add(new CopyLine { Text = Lang.F("скопировал: {0}", rel) });
                }
                catch (Exception ex) { log.Add(new CopyLine { Error = true, Text = Lang.F("ошибка: {0} — {1}", rel, ex.Message) }); }
            }
            return log;
        }
    }

    // Наша сборка OptiScaler (NR и перевод) с GitHub. Программа берёт архив из последнего выпуска репозитория Repo,
    // сверяет SHA256 из описания выпуска (строка «NR-SHA256: …») и потом ставит только файлы мода, без запуска.
    // Пока Repo пустой, программа ничего не скачивает и говорит, что сборка ещё не опубликована.
    static class OurDlssBuild
    {
        public const string Repo = "hiand22/game-optimizer";     // репозиторий, куда выкладывается сборка (предварительный выпуск, не «последний»)
        public const string AssetName = "OptiScaler-NR-RU.zip";  // имя архива в выпуске
        public const long MaxBytes = 300L * 1024 * 1024;

        public static bool Configured { get { return !string.IsNullOrEmpty(Repo); } }

        // Подписывается не сам архив, а строка «GO-DLSS-BUILD-v1» + перевод строки + SHA256 архива (ключ обновлений).
        // Префикс отделяет эту подпись от подписи обновлений программы: одна подпись не годится для другой.
        const string SigPrefix = "GO-DLSS-BUILD-v1\n";

        // Подпись ключом обновлений. Без ключа в программе такую сборку не принимаем (в отличие от обновлений).
        public static bool SignatureOk(string sha256, string signature)
        {
            if (!UpdateSignature.Required) return false;
            if (string.IsNullOrEmpty(sha256) || string.IsNullOrEmpty(signature)) return false;
            byte[] msg = System.Text.Encoding.UTF8.GetBytes(SigPrefix + sha256.ToLowerInvariant());
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return UpdateSignature.Verify(sha.ComputeHash(msg), signature);
        }

        public class Release
        {
            public string Tag, Url, Sha256, Signature;
            public long Size;
        }

        // Последний выпуск с архивом. Если что-то не так, возвращает null и причину в error
        public static Release Fetch(out string error)
        {
            error = null;
            if (!Configured) { error = Lang.T("сборка ещё не опубликована"); return null; }
            try
            {
                Updater.EnableTls();
                var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create("https://api.github.com/repos/" + Repo + "/releases?per_page=20&t=" + DateTime.UtcNow.Ticks);
                req.UserAgent = "GameOptimizer-DlssBuild";
                req.Accept = "application/vnd.github+json";
                req.Headers["Cache-Control"] = "no-cache";
                req.Timeout = 15000;
                string json;
                using (var resp = req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), System.Text.Encoding.UTF8))
                    json = sr.ReadToEnd();
                // список выпусков: берём первый не черновик, в котором есть наш архив (предварительные выпуски тоже подходят)
                Dictionary<string, object> d = null;
                foreach (var o in (new JavaScriptSerializer { MaxJsonLength = 50 * 1024 * 1024 }.DeserializeObject(json) as object[]) ?? new object[0])
                {
                    var cand = o as Dictionary<string, object>;
                    if (cand == null) continue;
                    object draft;
                    if (cand.TryGetValue("draft", out draft) && draft is bool && (bool)draft) continue;
                    if (!HasAsset(cand)) continue;
                    d = cand;
                    break;
                }
                if (d == null) { error = Lang.F("на GitHub нет выпуска с файлом {0}", AssetName); return null; }
                var rel = new Release();
                object tag, body, assets;
                rel.Tag = d.TryGetValue("tag_name", out tag) ? tag as string : null;
                string notes = d.TryGetValue("body", out body) ? (body as string ?? "") : "";
                var m = Regex.Match(notes, @"NR-SHA256:\s*([0-9a-fA-F]{64})");
                if (m.Success) rel.Sha256 = m.Groups[1].Value.ToLowerInvariant();
                var sm = Regex.Match(notes, @"NR-SIGNATURE:\s*([A-Za-z0-9+/=]{100,})");
                if (sm.Success) rel.Signature = sm.Groups[1].Value;
                if (d.TryGetValue("assets", out assets) && assets is System.Collections.IEnumerable)
                {
                    foreach (var a in (System.Collections.IEnumerable)assets)
                    {
                        var ad = a as IDictionary<string, object>;
                        if (ad == null) continue;
                        object name, url, size;
                        if (!ad.TryGetValue("name", out name) || !string.Equals(name as string, AssetName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (ad.TryGetValue("browser_download_url", out url)) rel.Url = url as string;
                        if (ad.TryGetValue("size", out size)) { try { rel.Size = Convert.ToInt64(size); } catch { } }
                    }
                }
                if (rel.Tag == null || rel.Url == null) { error = Lang.F("в последнем выпуске нет файла {0}", AssetName); return null; }
                // качаем только с GitHub этого репозитория и только с контрольной суммой
                Uri u;
                if (!Uri.TryCreate(rel.Url, UriKind.Absolute, out u) || u.Scheme != Uri.UriSchemeHttps ||
                    !u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                    !u.AbsolutePath.StartsWith("/" + Repo + "/releases/download/", StringComparison.OrdinalIgnoreCase))
                { error = Lang.T("ссылка на архив ведёт не туда"); return null; }
                if (rel.Sha256 == null) { error = Lang.T("в описании выпуска нет строки «NR-SHA256»"); return null; }
                if (!UpdateSignature.Required) { error = Lang.T("в программе нет ключа проверки подписи — сборка не ставится"); return null; }
                if (rel.Signature == null) { error = Lang.T("в описании выпуска нет строки «NR-SIGNATURE» — без подписи сборка не ставится"); return null; }
                if (rel.Size <= 0 || rel.Size > MaxBytes) { error = Lang.T("размер архива подозрительный"); return null; }
                return rel;
            }
            catch (System.Net.WebException ex)
            {
                var hr = ex.Response as System.Net.HttpWebResponse;
                error = hr != null && hr.StatusCode == System.Net.HttpStatusCode.NotFound ? Lang.T("на GitHub пока нет выпусков") : Lang.F("нет связи с GitHub ({0})", ex.Message);
                return null;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        static bool HasAsset(Dictionary<string, object> release)
        {
            object assets;
            if (!release.TryGetValue("assets", out assets) || !(assets is System.Collections.IEnumerable)) return false;
            foreach (var a in (System.Collections.IEnumerable)assets)
            {
                var ad = a as IDictionary<string, object>;
                object name;
                if (ad != null && ad.TryGetValue("name", out name) && string.Equals(name as string, AssetName, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // Скачивает архив в файл и сверяет SHA256. Возвращает путь к файлу или null (причина в error)
        public static string Download(Release rel, string file, out string error)
        {
            error = null;
            try
            {
                Updater.EnableTls();
                var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(rel.Url);
                req.UserAgent = "GameOptimizer-DlssBuild";
                req.Timeout = 30000;
                req.ReadWriteTimeout = 30000;
                using (var resp = req.GetResponse())
                using (var input = resp.GetResponseStream())
                using (var output = File.Create(file))
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    var buf = new byte[65536];
                    long done = 0;
                    int n;
                    while ((n = input.Read(buf, 0, buf.Length)) > 0)
                    {
                        done += n;
                        if (done > MaxBytes) throw new IOException(Lang.T("архив подозрительно большой"));
                        output.Write(buf, 0, n);
                        sha.TransformBlock(buf, 0, n, null, 0);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    string got = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                    if (got != rel.Sha256) throw new IOException(Lang.T("контрольная сумма не совпала"));
                    if (!SignatureOk(got, rel.Signature)) throw new IOException(Lang.T("подпись сборки не совпала — это не наша сборка, ставить нельзя"));
                }
                return file;
            }
            catch (Exception ex)
            {
                try { File.Delete(file); } catch { }
                error = ex.Message;
                return null;
            }
        }
    }

    // Архивы мода в папке: программа сама выбирает архив под видеокарту (RTX 20, 30, 40 или 50),
    // человек выбирает только вариант мода (OptiScaler или RenoDx). Архивы узнаём по имени файла.
    static class DlssArchive
    {
        public class Item
        {
            public string Path;        // полный путь к zip-архиву
            public string Variant;     // "OptiScaler" или "RenoDx"
            public HashSet<int> Gens;  // поколения RTX: 2 — RTX 20, 3 — RTX 30, 4 — RTX 40, 5 — RTX 50
            public bool PreSR;         // «PreSR Multipass» — отдельная сборка; берём её, только если обычной нет
            public string Name { get { return System.IO.Path.GetFileName(Path); } }
        }

        // Разбор имени: вариант и серии RTX. Архив без серии в названии пропускаем (например, v0.1.1: там нет DLSS-NR от NVIDIA)
        public static Item Parse(string file)
        {
            string name = System.IO.Path.GetFileName(file);
            string variant = Regex.IsMatch(name, "renodx", RegexOptions.IgnoreCase) ? "RenoDx"
                           : Regex.IsMatch(name, "optiscaler", RegexOptions.IgnoreCase) ? "OptiScaler" : null;
            if (variant == null) return null;
            var m = Regex.Match(name, @"RTX\s*((?:[2-5]0)(?:-[2-5]0)*)", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            var gens = new HashSet<int>();
            foreach (var part in m.Groups[1].Value.Split('-')) gens.Add(part[0] - '0');
            return new Item { Path = file, Variant = variant, Gens = gens, PreSR = Regex.IsMatch(name, "presr", RegexOptions.IgnoreCase) };
        }

        // Все архивы мода в папке (только верхний уровень, без вложенных папок)
        public static List<Item> Scan(string folder)
        {
            var list = new List<Item>();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return list;
            foreach (var f in Directory.GetFiles(folder, "*.zip"))
            {
                var it = Parse(f);
                if (it != null) list.Add(it);
            }
            return list;
        }

        // Архив нужного варианта для поколения карты: сначала тот, что только для этой серии, потом общий (20-30-40);
        // обычная сборка важнее PreSR. Возвращает null, если такого архива нет
        public static Item Pick(IEnumerable<Item> items, string variant, int gen)
        {
            return items.Where(i => i.Variant == variant && i.Gens.Contains(gen))
                        .OrderBy(i => i.Gens.Count).ThenBy(i => i.PreSR ? 1 : 0).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();
        }

        // Распаковка zip в папку dir. Пути, которые уходят за её пределы, и исполняемые файлы пропускаются
        // Предел распаковки: защита от архива-бомбы (сама сборка ~130 МБ, распакованная около 175 МБ)
        const long MaxUnpackedBytes = 2L * 1024 * 1024 * 1024;

        public static void Extract(string zipPath, string dir)
        {
            string full = System.IO.Path.GetFullPath(dir).TrimEnd('\\') + "\\";
            long unpacked = 0;
            using (var zip = new System.IO.Compression.ZipArchive(File.OpenRead(zipPath), System.IO.Compression.ZipArchiveMode.Read))
            {
                foreach (var e in zip.Entries)
                {
                    if (e.FullName.EndsWith("/", StringComparison.Ordinal) || e.FullName.EndsWith("\\", StringComparison.Ordinal)) continue;
                    string dst;
                    try { dst = System.IO.Path.GetFullPath(System.IO.Path.Combine(full, e.FullName)); }
                    catch (ArgumentException) { continue; }
                    if (!dst.StartsWith(full, StringComparison.OrdinalIgnoreCase)) continue;   // «../» или абсолютный путь — пропускаем
                    if (DlssModInstall.IsBlocked(dst)) continue;
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dst));
                    using (var src = e.Open())
                    using (var outFs = File.Create(dst))
                    {
                        var buf = new byte[65536];
                        int n;
                        while ((n = src.Read(buf, 0, buf.Length)) > 0)
                        {
                            unpacked += n;
                            if (unpacked > MaxUnpackedBytes) throw new IOException(Lang.T("архив распаковывается слишком большим"));
                            outFs.Write(buf, 0, n);
                        }
                    }
                }
            }
        }

        // Архив мог распаковаться в одну вложенную папку (так устроен RenoDx): берём её, пока в текущей папке нет файлов
        public static string ModRoot(string dir)
        {
            string cur = dir;
            while (Directory.GetFiles(cur).Length == 0)
            {
                var subs = Directory.GetDirectories(cur);
                if (subs.Length != 1) break;
                cur = subs[0];
            }
            return cur;
        }
    }
}
