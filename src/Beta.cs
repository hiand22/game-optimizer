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
        // Адаптер, за которым стоит роутер. Real — настоящий (кабель или Wi-Fi), а не VPN и не виртуальная машина
        public class Link
        {
            public string Gateway;
            public int Index = -1;
            public bool Real, Wifi, Cable;
            public double Bps;
        }

        [System.Runtime.InteropServices.DllImport("iphlpapi.dll")] static extern int GetBestInterface(uint address, out uint index);

        // Через какой адаптер Windows отправит пакет на этот адрес (сам пакет не отправляется); -1 — не узнали
        static int BestIndex(string address)
        {
            uint index;
            return GetBestInterface(BitConverter.ToUInt32(System.Net.IPAddress.Parse(address).GetAddressBytes(), 0), out index) == 0 ? (int)index : -1;
        }

        static List<Link> Links()
        {
            var real = Info.UpAdapters();
            var list = new List<Link>();
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback ||
                    ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) continue;
                var ip = ni.GetIPProperties();
                var gw = ip.GatewayAddresses.Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Equals(System.Net.IPAddress.Any));
                if (gw == null) continue;
                var own = real.FirstOrDefault(r => r.Name == ni.Name);
                var via = own ?? (real.Count == 1 ? real[0] : null);   // мост Hyper-V: шлюз у виртуального адаптера, а сеть идёт через настоящий
                var link = new Link { Gateway = gw.ToString(), Real = own != null, Wifi = via != null && via.Wifi, Cable = via != null && via.Ethernet, Bps = via == null ? 0 : via.Bps };
                try { link.Index = ip.GetIPv4Properties().Index; } catch { }
                list.Add(link);
            }
            return list;
        }

        // Чем ПК подключён к роутеру: настоящий адаптер важнее VPN и виртуальных машин, а из двух настоящих (кабель и Wi-Fi) нужен
        // тот, через который Windows ходит в сеть
        public static Link Pick(List<Link> links, Func<string, int> best)
        {
            var from = links.Any(l => l.Real) ? links.Where(l => l.Real).ToList() : links;
            if (from.Count < 2) return from.FirstOrDefault();
            int net = best("1.1.1.1");
            return from.FirstOrDefault(l => l.Index == net) ?? from.FirstOrDefault(l => l.Index == best(l.Gateway)) ?? from[0];
        }

        // Что сказать о самом подключении: вид строки и текст. Диапазон не узнали — так и пишем: это не значит «кабель»
        public static KeyValuePair<string, string> Verdict(Link link, string band)
        {
            if (link.Cable && link.Bps > 0 && link.Bps < 1e9)
                return new KeyValuePair<string, string>("warn", Lang.F("ПК подключён кабелем, но скорость порта всего {0}. Для беспроводного VR нужен 1 Гбит/с — проверь кабель (Cat5e/Cat6) и порт роутера.", Info.SpeedText(link.Bps)));
            if (link.Cable) return new KeyValuePair<string, string>("ok", "ПК подключён кабелем — это лучший вариант для Air Link и Virtual Desktop.");
            if (!link.Wifi) return new KeyValuePair<string, string>("dim", "Чем ПК подключён к роутеру, кабелем или по Wi-Fi, узнать не удалось.");
            if (band == null) return new KeyValuePair<string, string>("warn", "ПК на Wi-Fi, но диапазон Windows не сообщила. Посмотри сам: «Параметры» → «Сеть и Интернет» → «Wi-Fi» → свойства сети. Для VR нужно 5 или 6 ГГц.");
            if (band.StartsWith("2")) return new KeyValuePair<string, string>("bad", "ПК на Wi-Fi 2,4 ГГц — для VR это слишком медленно. Переключи на 5 или 6 ГГц.");
            return new KeyValuePair<string, string>("ok", Lang.F("ПК на Wi-Fi ({0}): для VR подходит. С кабелем до роутера было бы ещё надёжнее.", Lang.T(band)));
        }

        // Ждать, не подвешивая окно. false — программу тем временем закрыли
        static bool Wait(Func<bool> done)
        {
            var main = System.Windows.Forms.Application.OpenForms.Count > 0 ? System.Windows.Forms.Application.OpenForms[0] : null;
            while (!done())
            {
                System.Windows.Forms.Application.DoEvents();
                if (main != null && main.IsDisposed) return false;
                System.Threading.Thread.Sleep(15);
            }
            return true;
        }

        public static void Run()
        {
            Log.Head("Живая проверка Wi-Fi для VR (30 секунд)");
            var link = Pick(Links(), BestIndex);
            if (link == null) { Log.Bad("Не нашёл роутер. Проверь, что ПК подключён к сети, и повтори."); return; }
            string gw = link.Gateway, band = link.Wifi ? Info.WifiBand() : null;
            Log.Dim(Lang.F("Измеряю связь ПК с роутером ({0}). Шлем — отдельная связь, её этим тестом не измерить.", gw));
            Log.Dim("Как проверяю: шлю роутеру короткий пакет (ping) каждую секунду, 30 раз, и жду ответ до 1 секунды.");
            Log.Dim("Задержка — время, за которое пакет доходит до роутера и возвращается. Скачки — насколько задержка меняется от пакета к пакету. Потеря — пакет, на который роутер не ответил за секунду.");

            int sent = 0, lost = 0;
            var times = new List<double>();
            var seq = new List<string>();   // время ответа по порядку; «—», если ответа не было
            var ip = System.Net.IPAddress.Parse(gw);
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 30; i++)
                using (var ping = new System.Net.NetworkInformation.Ping())
                {
                    // ответ ждём в фоне: потерянный пакет — это целая секунда, и окно на неё замирало бы
                    System.Net.NetworkInformation.PingReply reply = null;
                    bool answered = false;
                    ping.PingCompleted += (s, e) => { if (e.Error == null && !e.Cancelled) reply = e.Reply; answered = true; };
                    try { ping.SendAsync(ip, 1000, null); } catch { answered = true; }
                    long next = (i + 1) * 1000L;
                    if (!Wait(() => sw.ElapsedMilliseconds >= next && (answered || sw.ElapsedMilliseconds > next + 2000))) return;
                    sent++;
                    if (reply != null && reply.Status == System.Net.NetworkInformation.IPStatus.Success) { times.Add(reply.RoundtripTime); seq.Add(reply.RoundtripTime.ToString()); }
                    else { lost++; seq.Add("—"); }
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

            var verdict = Verdict(link, band);
            Log.Line(verdict.Value, verdict.Key);
            Log.Tip("Шлем по Wi-Fi: держи роутер в одной комнате с местом игры, без стен между ними, и используй 5 или 6 ГГц.");
            Log.Dim("Не проверяется: связь шлема с роутером по Wi-Fi, скорость передачи, интернет и серверы игр.");
        }
    }

    // Игры с официальным DLSS 5: где он уже включается и где только объявлен. Встроенный список и свежий с GitHub
    // (docs/dlss5-games.json), чтобы новые игры появлялись без обновления программы. Скачиваются только названия.
    static class Dlss5List
    {
        public static List<string> BuiltIn { get { return new List<string>(NvTech.Dlss5Games); } }

        static List<string> freshLive, freshSoon;
        static DateTime freshAt = DateTime.MinValue;

        static void Refresh()
        {
            if (freshLive != null && (DateTime.Now - freshAt).TotalHours <= 6) return;
            if ((DateTime.Now - freshAt).TotalMinutes < 2) return;   // только что не вышло — не ждём сеть на каждом шаге
            freshAt = DateTime.Now;
            try
            {
                if (!Updater.OnlineConfigured) return;
                string json = News.Get("https://raw.githubusercontent.com/" + Updater.Repo + "/main/docs/dlss5-games.json");
                // старый файл без «announced» смешивал вышедшие игры с объявленными, поэтому такому списку не верим
                var soon = Parse(json, "announced");
                if (soon.Count > 0) { freshLive = Parse(json, "games"); freshSoon = soon; }
            }
            catch { }
        }

        // Игры, где DLSS 5 уже включается в настройках. online = false — не ходить в сеть (вызов из потока окна)
        public static List<string> Get(bool online = true)
        {
            if (online) Refresh();
            return freshLive != null && freshLive.Count > 0 ? new List<string>(freshLive) : BuiltIn;
        }

        // Игры, где он объявлен, но ещё не вышел
        public static List<string> Announced(bool online = true)
        {
            if (online) Refresh();
            var live = Get(false);
            return (freshSoon ?? new List<string>(NvTech.Dlss5Announced)).Where(g => !live.Any(l => Key(l) == Key(g))).ToList();
        }

        // {"games": ["NBA 2K27", "..."], "announced": ["..."]}
        public static List<string> Parse(string json, string key = "games")
        {
            var res = new List<string>();
            var root = new JavaScriptSerializer().DeserializeObject(json) as IDictionary<string, object>;
            object arr;
            if (root != null && root.TryGetValue(key, out arr) && arr is object[])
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

        // Файлы в папке игры: не глубже 10 уровней и не больше 60 000 файлов — большие игры не должны «вешать» проверку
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
                    if (cur.Value >= 10) continue;   // плагины Unreal Engine лежат на восьмом уровне (S.T.A.L.K.E.R. 2)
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

        // Видеокарта, для которой проверяем; пусто — главная видеокарта не NVIDIA
        static string Card { get { return NvTech.NameForTest ?? (GpuVendor.Main == "nvidia" ? NvTech.Name : ""); } }

        // Предлагать ли новейшую модель DLSS из драйвера: в играх есть DLSS, видеокарта его умеет, а модель ещё не включена
        public static bool OfferLatest(bool anyDlss, bool latest) { return anyDlss && !latest && NvTech.HasDlss(Card); }

        // Отчёт по одной игре. Возвращает true, если в игре есть DLSS
        public static bool Run(GameInfo g, List<string> live, List<string> soon, bool driverLatest)
        {
            Log.Head(Lang.F("DLSS в игре «{0}»", g.Name));
            bool rtx = NvTech.HasDlss(Card);
            int gen = NvTech.Generation(Card);
            if (!rtx) Log.Warn("DLSS работает только на видеокартах NVIDIA RTX — у тебя другая видеокарта. В игре можно включить FSR или XeSS.");

            var look = DlssLook.Do(g, null, live);
            var st = look.State;
            bool modded = st != null && (st.OptiScaler.Count > 0 || st.RenoDx != null || st.Record != null);

            // 1. DLSS 5: официальный, мод или ничего
            if (look.Official != null)
            {
                Log.Ok(Lang.F(look.ByFile ? "Похоже, DLSS 5 в игре официальный: {0}. Поищи в настройках графики пункт «Neural Rendering»."
                                          : "DLSS 5 в игре официальный: {0}. Включается в настройках графики, пункт обычно называется «Neural Rendering».", look.Official));
                if (gen > 0 && gen < 5) Log.Warn("Официально DLSS 5 работает только на RTX 50, на твоей видеокарте этого пункта не будет.");
            }
            else if (modded && !look.Only32) ShowMod(look, gen);
            else if (Dlss5List.Has(soon, g.Name)) Log.Info("DLSS 5 для этой игры объявлен, но ещё не вышел. Появится с обновлением игры.");
            else if (look.Only32) Log.Info("Официального DLSS 5 в игре нет. Мод тоже не подойдёт: игра 32-битная, а он есть только для 64-битных.");
            else if (gen < 2) Log.Info("Официального DLSS 5 в игре нет.");   // мод на такую видеокарту программа не ставит, поэтому и не советует
            else if (!look.Upscaler) Log.Info("Официального DLSS 5 в игре нет. Мод вряд ли заработает: он встраивается через DLSS, FSR или XeSS, а в папке игры их нет.");
            else Log.Info("Официального DLSS 5 в игре нет. Его можно добавить модом: кнопка «Поставить…».");
            if (look.Cheat != null) Log.Warn(Lang.F("В игре есть античит ({0}): за мод могут забанить.", look.Cheat));

            // 2. Обычный DLSS
            var found = Scan(g.Dir);
            if (found.Mods.Count > 0 && look.Official == null && !modded)
                Log.Warn(Lang.F("Похоже, в игре стоит чужой мод DLSS 5: {0}. Если игра вылетает или мерцает, убери его.", string.Join(", ", found.Mods)));
            if (found.Dlss.Count > 0)
            {
                Log.Ok(Lang.F("DLSS в игре есть: {0}.", string.Join(", ", found.Dlss)));
                if (rtx)
                {
                    if (driverLatest) Log.Ok("В драйвере NVIDIA включена новейшая модель DLSS — игра использует её вместо своей версии.");
                    else Log.Tip("Новейшая модель DLSS в драйвере выключена — игра работает со своей версией DLSS.");
                }
            }
            else Log.Info("В папке игры нет файлов DLSS — значит, DLSS в этой игре нет и драйвер его не добавит. Если в настройках графики есть FSR или XeSS, попробуй их.");
            return found.Dlss.Count > 0;
        }

        // Мод: что стоит, чего не хватает и работал ли DLSS 5 в последней игре (по журналу мода, а не по наличию файлов)
        static void ShowMod(DlssLook look, int gen)
        {
            var st = look.State;
            if (st.RenoDx != null) Log.Info(Lang.F("Стоит мод RenoDx: {0}.", st.RenoDx));
            if (st.OptiScaler.Count > 0)
            {
                string by = st.Record != null ? Lang.F("поставила эта программа {0}, сборка {1}", st.Record.When, st.Record.Version) : Lang.T("поставлен не этой программой");
                Log.Info(Lang.F("Стоит мод OptiScaler ({0}): {1}.", string.Join(", ", st.OptiScaler), by));
                if (st.OptiScaler.Count > 1 || st.RenoDx != null) Log.Bad("Стоят две копии мода сразу. Они мешают друг другу: оставь одну.");
            }

            bool ready = true;
            if (st.Model == null) { ready = false; Log.Bad(Lang.F("Нет файла модели {0}: без него DLSS 5 не работает. Нажми «Поставить…» — программа поищет его на компьютере.", Dlss5Model.FileName)); }
            else
            {
                var i = Dlss5Model.Check(st.Model);
                if (i.Fits(gen)) Log.Ok(Lang.F(i.Nvidia ? "Файл модели на месте: версия {0}, подпись NVIDIA настоящая." : "Файл модели на месте: версия {0}, переделанный для старых RTX (подписи NVIDIA у него нет).", i.Version));
                else { ready = false; Log.Bad(Lang.F("Файл модели не подходит: {0}.", Dlss5Model.WhyNot(i, gen))); }
            }
            if (st.OptiScaler.Count > 0)
            {
                if (!st.NrOn) { ready = false; Log.Warn("DLSS 5 в настройках мода выключен. В игре нажми Insert и включи «DLSS Neural Rendering»."); }
                if (st.Translation) Log.Ok("Русское, украинское и немецкое меню мода на месте.");
                else Log.Info("Перевода меню нет, меню мода будет на английском.");
            }

            if (st.Log == null) { if (st.OptiScaler.Count > 0 && ready) Log.Info("Журнала мода ещё нет. Запусти игру и проверь ещё раз: будет видно, заработал ли DLSS 5."); }
            else if (st.Log.Samples > 0)
                Log.Ok(Lang.F("DLSS 5 в последней игре работал ({0}): около {1} мс на кадр.", st.Log.When.ToString("dd.MM HH:mm"), st.Log.AvgMs.ToString("0.0")));
            else if (st.Log.Error != null)
            {
                Log.Bad(Lang.F("В последней игре ({0}) DLSS 5 не заработал. Журнал мода пишет: «{1}».", st.Log.When.ToString("dd.MM HH:mm"), st.Log.Error));
                Log.Tip("Чаще всего помогает: свежий драйвер NVIDIA, файл модели для своей серии RTX и включённый DLSS, FSR или XeSS в настройках графики игры.");
            }
            else if (ready) Log.Info(Lang.F("В последней игре ({0}) DLSS 5 не запускался. Включи в настройках графики игры DLSS, FSR или XeSS: мод встраивается через них.", st.Log.When.ToString("dd.MM HH:mm")));
        }
    }

    // Какие файлы мода ставить и в какую папку игры. Программы и скрипты из мода не переносятся; копирует ModInstaller.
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

        // Папка с главным exe игры. У Unreal Engine она видна по имени файла, у остальных — по приметам: рядом лежат библиотеки
        // апскейлеров или движка, имя похоже на название игры. По размеру судить нельзя: в Cyberpunk 2077 больше всех весит
        // инструмент для модов, в ULTRAKILL — шахматный движок.
        public static string GameFolder(GameInfo g)
        {
            string ue = FindGameFolder(g.Dir);
            if (ue != null) return ue;
            string best = null;
            double top = double.MinValue;
            foreach (var exe in Exes(g.Dir))
            {
                double s = Score(g, exe);
                if (s > top) { top = s; best = exe; }
            }
            return best == null ? null : Path.GetDirectoryName(best);
        }

        // Главный exe именно в этой папке: рядом с ним могут лежать лаунчер и служебные программы
        public static string MainExeIn(GameInfo g, string folder)
        {
            try
            {
                return Directory.GetFiles(folder, "*.exe").Where(f => Profiles.LooksLikeMainExe(Path.GetFileName(f)) && Laptop.IsGameExe(Path.GetFileName(f)))
                                .OrderByDescending(f => Score(g, f)).FirstOrDefault();
            }
            catch { return null; }
        }

        static IEnumerable<string> Exes(string root)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return list;
            var queue = new Queue<KeyValuePair<string, int>>();
            queue.Enqueue(new KeyValuePair<string, int>(root, 0));
            var sw = Stopwatch.StartNew();
            while (queue.Count > 0 && sw.ElapsedMilliseconds < 4000)
            {
                var cur = queue.Dequeue();
                try
                {
                    list.AddRange(Directory.GetFiles(cur.Key, "*.exe").Where(f => Profiles.LooksLikeMainExe(Path.GetFileName(f)) && Laptop.IsGameExe(Path.GetFileName(f))));
                    if (cur.Value < 5)
                        foreach (var sub in Directory.EnumerateDirectories(cur.Key))
                            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0) queue.Enqueue(new KeyValuePair<string, int>(sub, cur.Value + 1));
                }
                catch { }
            }
            return list;
        }

        static readonly string[] NotGameParts = { "tool", "redmod", "streamingassets", "editor", "sandbox", "support", "redist", "benchmark", "server", "crash", "mods", "plugin", "launcher", "dotnet", "python", "jre", "sdk" };

        static double Score(GameInfo g, string exe)
        {
            string dir = Path.GetDirectoryName(exe), name = Path.GetFileNameWithoutExtension(exe);
            double s = 0;
            if (DlssLook.UpscalerFiles.Concat(new[] { "sl.interposer.dll", "nvngx_dlssg.dll" }).Any(f => File.Exists(Path.Combine(dir, f)))) s += 60;
            if (File.Exists(Path.Combine(dir, "UnityPlayer.dll")) || Directory.Exists(Path.Combine(dir, name + "_Data"))) s += 80;
            if (new[] { "steam_api64.dll", "galaxy64.dll", "EOSSDK-Win64-Shipping.dll", "bink2w64.dll" }.Any(f => File.Exists(Path.Combine(dir, f))) || Directory.Exists(Path.Combine(dir, "D3D12"))) s += 15;
            string key = Dlss5List.Key(name), game = Dlss5List.Key(g.Name), folder = Dlss5List.Key(Path.GetFileName(g.Dir.TrimEnd('\\')));
            if (key.Length >= 3 && (game.Contains(key) || folder.Contains(key) || key.Contains(folder))) s += 40;
            else if (key.Length >= 4 && game.Length >= 4 && key.Substring(0, 4) == game.Substring(0, 4)) s += 25;
            if (!string.IsNullOrEmpty(g.LaunchExe) && exe.EndsWith(g.LaunchExe.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase)) s += 50;
            var parts = dir.Substring(Math.Min(dir.Length, g.Dir.TrimEnd('\\').Length)).ToLowerInvariant().Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                if (NotGameParts.Any(x => part.Contains(x)) || part.EndsWith("_data")) s -= 60;
                if (part == "x64" || part == "win64" || part == "bin" || part == "binaries" || part == "retail") s += 5;
            }
            try { s += Math.Min(10, 3 * Math.Log10(1 + new FileInfo(exe).Length / 1048576.0)); } catch { }
            return s - 4 * parts.Length;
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
        public static string Download(Release rel, string file, out string error, Action<long, long> progress = null)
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
                        if (progress != null) progress(done, rel.Size);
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
                if (ex is OperationCanceledException) throw;
                error = ex.Message;
                return null;
            }
        }

        // Тот же архив уже скачан раньше и лежит в «Загрузках»: хеш и подпись должны совпасть, тогда качать не нужно
        public static string LocalCopy(Release rel, string folder)
        {
            try
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
                foreach (var f in Directory.GetFiles(folder, Path.GetFileNameWithoutExtension(AssetName) + "*.zip"))
                    if (new FileInfo(f).Length == rel.Size && ModFiles.Sha(f).Equals(rel.Sha256, StringComparison.OrdinalIgnoreCase) && SignatureOk(rel.Sha256, rel.Signature)) return f;
            }
            catch { }
            return null;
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
            public bool Ours;          // наша сборка (OptiScaler-NR-RU.zip): без файла модели, зато с переводом
            public string Name { get { return System.IO.Path.GetFileName(Path); } }
        }

        // Разбор имени: вариант и серии RTX. Архив без серии в названии пропускаем (например, v0.1.1: там нет DLSS-NR от NVIDIA)
        public static Item Parse(string file)
        {
            string name = System.IO.Path.GetFileName(file);
            string variant = Regex.IsMatch(name, "renodx", RegexOptions.IgnoreCase) ? "RenoDx"
                           : Regex.IsMatch(name, "optiscaler", RegexOptions.IgnoreCase) ? "OptiScaler" : null;
            if (variant == null) return null;
            // наша сборка: одна на все серии, модель к ней подбирает программа
            if (Regex.IsMatch(name, @"^OptiScaler-NR-RU( \(\d+\))?\.zip$", RegexOptions.IgnoreCase)) return new Item { Path = file, Variant = variant, Gens = new HashSet<int> { 2, 3, 4, 5 }, Ours = true };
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
                        .OrderByDescending(i => i.Ours).ThenBy(i => i.Gens.Count).ThenBy(i => i.PreSR ? 1 : 0).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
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
