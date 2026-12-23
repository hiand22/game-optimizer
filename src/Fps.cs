using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;

namespace VrOptimizer
{
    // Счётчик FPS. PresentMon (Intel, лицензия MIT) читает время кадров из журнала событий Windows (ETW):
    // в игру он не заходит, ничего в ней не меняет и поверх неё ничего не рисует. Нужны права администратора.
    // PresentMon вшит в программу (ресурс PresentMon.exe, исходники — папка src\presentmon). Перед запуском сверяем SHA-256
    // и кладём его в папку presentmon рядом с программой — только если туда не могут писать все
    // (то же правило, что у модуля PawnIO для температуры процессора Intel).

    // Итог замера за одну игру
    class FpsResult
    {
        public double Avg = double.NaN, Low1 = double.NaN;   // средний FPS; FPS самых тяжёлых 1% кадров
        public long Frames, Pauses;                          // сколько кадров учли; сколько пауз (загрузка, меню) отбросили
        public string Note;                                  // почему FPS не измерен (null — измерен)
    }

    // Накопитель кадров: средний FPS, 1% low и живой FPS за последние две секунды. Память не растёт с длиной игры.
    class FpsStats
    {
        public const double PauseMs = 1000;   // кадр дольше секунды — загрузка или меню: в FPS не входит
        const int Buckets = 10000;            // гистограмма времени кадров с шагом 0,1 мс до 1000 мс
        const double LiveWindowMs = 2000;     // живой FPS — по последним двум секундам

        readonly int[] hist = new int[Buckets];
        readonly Queue<double> window = new Queue<double>();
        double windowMs, sumMs;
        long frames, pauses;

        public long Frames { get { return frames; } }
        public long Pauses { get { return pauses; } }

        public void Add(double ms)
        {
            if (double.IsNaN(ms) || ms <= 0) return;
            if (ms > PauseMs) { pauses++; return; }
            frames++;
            sumMs += ms;
            hist[Math.Min((int)(ms * 10), Buckets - 1)]++;
            window.Enqueue(ms);
            windowMs += ms;
            while (window.Count > 1 && windowMs > LiveWindowMs) windowMs -= window.Dequeue();
        }

        // Средний FPS за всю игру (паузы не считаются)
        public double Average { get { return frames > 0 && sumMs > 0 ? 1000.0 * frames / sumMs : double.NaN; } }

        // FPS самых тяжёлых 1% кадров: среднее их времени, переведённое в FPS. Меньше 100 кадров — мало данных, не считаем
        public double OnePercentLow
        {
            get
            {
                if (frames < 100) return double.NaN;
                long need = (long)Math.Ceiling(frames * 0.01), taken = 0;
                double slowMs = 0;
                for (int b = Buckets - 1; b >= 0 && taken < need; b--)
                {
                    if (hist[b] == 0) continue;
                    long take = Math.Min(hist[b], need - taken);
                    slowMs += take * ((b + 0.5) * 0.1);   // середина корзины
                    taken += take;
                }
                return taken > 0 && slowMs > 0 ? 1000.0 * taken / slowMs : double.NaN;
            }
        }

        // Живой FPS: сколько кадров за последние две секунды
        public double Live { get { return windowMs > 0 ? 1000.0 * window.Count / windowMs : double.NaN; } }
    }

    // Разбор CSV, который PresentMon пишет в stdout: колонку времени кадра ищем по заголовку, а не по номеру
    static class FpsParse
    {
        public const string FrameColumn = "MsBetweenPresents";   // время между двумя Present() — это и есть время кадра

        // Номер колонки с таким именем в строке заголовка; -1, если строка — не заголовок
        public static int ColumnOf(string line, string name)
        {
            if (string.IsNullOrEmpty(line)) return -1;
            string[] cols = line.TrimStart('\uFEFF').Split(',');
            for (int i = 0; i < cols.Length; i++)
                if (cols[i].Trim() == name) return i;
            return -1;
        }

        // Время кадра (мс) из строки данных. Строку с другим числом колонок пропускаем: так бывает, если имя процесса содержит запятую
        public static bool FrameMs(string line, int col, int columns, out double ms)
        {
            ms = double.NaN;
            if (col < 0 || string.IsNullOrEmpty(line)) return false;
            string[] f = line.Split(',');
            return f.Length == columns && col < f.Length &&
                   double.TryParse(f[col], NumberStyles.Float, CultureInfo.InvariantCulture, out ms);
        }
    }

    // Замер FPS на время игры с профилем: PresentMon для главного процесса игры и сбор кадров
    static class FpsMeter
    {
        // SHA-256 файла PresentMon-2.6.1-x64.exe (релиз GameTechDev/PresentMon v2.6.1, подпись Intel Corporation). Другой файл не берём.
        public const string ExeSha256 = "809C339627136CB618B1C702A330045614D90BED42A9A4C74F0D817D8142845A";
        const string Session = "GameOptimizerFps";   // имя ETW-сессии: своё, чтобы не мешать чужим замерам
        const int NoFramesAfterMs = 30000;           // через столько без кадров говорим, почему их нет

        static readonly object sync = new object();
        static Process proc;              // PresentMon, которого запустила программа
        static FpsStats stats;            // null — замера сейчас нет
        static int colMs = -1, columns;   // колонка времени кадра и число колонок в заголовке CSV
        static DateTime startedAt;
        static string blocked;            // почему не запустили (null — запустили)
        static string lastError;          // последняя строка ошибки PresentMon
        static bool exited;

        public static string ExePath { get { return Path.Combine(Updater.Dir, "presentmon", "PresentMon.exe"); } }

        // Что мешает запустить замер (null — можно). Чистая проверка без системных вызовов, поэтому её видно в самопроверке
        public static string Blocker(bool admin, bool userWritable, bool ready)
        {
            if (!admin) return "Замер FPS работает только с правами администратора: перезапусти программу и нажми «Да».";
            if (userWritable) return "Программа лежит в папке, куда пишут все: замер FPS не запускаю, чтобы PresentMon не подменили. Установи программу через GameOptimizer-Setup.exe.";
            if (!ready) return "Не удалось подготовить PresentMon: файл внутри программы не прошёл проверку.";
            return null;
        }

        // Начать замер для игры (pid — процесс, который рисует картинку). Возвращает причину, если замер не запущен; null — идёт
        public static string Begin(int pid)
        {
            End();
            lock (sync) { stats = new FpsStats(); colMs = -1; columns = 0; startedAt = DateTime.Now; lastError = null; exited = false; }
            bool admin = Util.IsAdmin();
            bool writable = admin && Install.UsersCanWrite(Updater.Dir);
            bool ready = admin && !writable && Prepare();
            string why = Blocker(admin, writable, ready);
            if (why == null) why = Launch(pid);
            lock (sync) blocked = why;
            return why;
        }

        // Запуск PresentMon: только главный процесс игры, кадры в stdout (CSV), без записи файлов на диск и без лишней трассировки
        static string Launch(int pid)
        {
            if (pid <= 0) return "Не нашёл процесс игры для замера.";
            try
            {
                var p = new Process();
                p.StartInfo = new ProcessStartInfo(ExePath,
                    "--process_id " + pid + " --output_stdout --terminate_on_proc_exit --stop_existing_session --session_name " + Session + " --no_track_gpu --no_track_input")
                {
                    WorkingDirectory = Path.GetDirectoryName(ExePath), UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                p.EnableRaisingEvents = true;
                p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { if (e.Data != null) OnLine(e.Data); };
                p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { if (e.Data != null) OnError(e.Data); };
                p.Exited += delegate { lock (sync) exited = true; };
                if (!p.Start()) return "PresentMon не запустился.";
                lock (sync) proc = p;
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                return null;
            }
            catch (Exception ex) { return "PresentMon не запустился: " + ex.Message; }
        }

        // Почему FPS сейчас не показываем: null — есть число или замера нет
        public static string Note { get { lock (sync) return NoteLocked(); } }

        static string NoteLocked()
        {
            if (stats == null) return null;
            if (blocked != null) return blocked;
            if (stats.Frames > 0) return null;
            if (exited) return ExplainError(lastError);
            if ((DateTime.Now - startedAt).TotalMilliseconds > NoFramesAfterMs) return "Кадров не видно: игра ещё грузится или рисует через API, который PresentMon не читает.";
            return "Жду первые кадры игры…";
        }

        // Живой FPS игры за последние две секунды; NaN — пока не известен
        public static double LiveFps()
        {
            lock (sync) return stats != null && blocked == null ? stats.Live : double.NaN;
        }

        // Закончить замер: закрыть PresentMon (если он ещё работает, только его) и отдать итог; null — замера не было
        public static FpsResult End()
        {
            Process p;
            lock (sync) p = proc;
            if (p != null)
            {
                try { if (!p.HasExited) p.Kill(); } catch { }
                try { if (p.WaitForExit(3000)) p.WaitForExit(); } catch { }   // дождаться последних строк из stdout
                try { p.Dispose(); } catch { }
            }
            lock (sync)
            {
                proc = null;
                if (stats == null) return null;
                var r = new FpsResult { Avg = stats.Average, Low1 = stats.OnePercentLow, Frames = stats.Frames, Pauses = stats.Pauses, Note = NoteLocked() };
                stats = null; blocked = null;
                return r;
            }
        }

        // Кладёт PresentMon и его лицензии в папку presentmon рядом с программой, если их там нет или они другие. Затем сверяет хеш
        static bool Prepare()
        {
            try
            {
                byte[] exe = Embedded("PresentMon.exe");
                if (exe == null || !SameHash(exe, ExeSha256)) return false;   // вшитый файл не тот: в сборке что-то не так
                string dir = Path.GetDirectoryName(ExePath);
                Directory.CreateDirectory(dir);
                if (!File.Exists(ExePath) || !SameHash(File.ReadAllBytes(ExePath), ExeSha256)) File.WriteAllBytes(ExePath, exe);
                WriteIfPresent("PresentMon-LICENSE.txt", "LICENSE.txt", dir);
                WriteIfPresent("PresentMon-THIRD_PARTY.txt", "THIRD_PARTY.txt", dir);
                return SameHash(File.ReadAllBytes(ExePath), ExeSha256);
            }
            catch { return false; }
        }

        // Лицензии PresentMon (MIT) должны лежать рядом с ним: их не трогаем, если не получилось записать
        static void WriteIfPresent(string resource, string fileName, string dir)
        {
            try
            {
                byte[] data = Embedded(resource);
                if (data != null) File.WriteAllBytes(Path.Combine(dir, fileName), data);
            }
            catch { }
        }

        // Файл, вшитый в программу (ресурс сборки); null, если его нет
        public static byte[] Embedded(string resource)
        {
            using (var s = typeof(FpsMeter).Assembly.GetManifestResourceStream(resource))
            {
                if (s == null) return null;
                using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
            }
        }

        public static bool SameHash(byte[] data, string sha256)
        {
            using (var sha = SHA256.Create())
                return string.Equals(BitConverter.ToString(sha.ComputeHash(data)).Replace("-", ""), sha256, StringComparison.OrdinalIgnoreCase);
        }

        // Строка из stdout: до заголовка CSV ищем его, после — читаем время кадров
        static void OnLine(string line)
        {
            lock (sync)
            {
                if (stats == null) return;
                if (colMs < 0)
                {
                    int c = FpsParse.ColumnOf(line, FpsParse.FrameColumn);
                    if (c >= 0) { colMs = c; columns = line.Split(',').Length; }
                    return;
                }
                double ms;
                if (FpsParse.FrameMs(line, colMs, columns, out ms)) stats.Add(ms);
            }
        }

        // Строка из stderr: запоминаем только «error: …» — по ней объясним, почему PresentMon не заработал (предупреждения и баннер пропускаем)
        static void OnError(string line)
        {
            string t = line.Trim();
            if (t.StartsWith("error:", StringComparison.OrdinalIgnoreCase)) lock (sync) lastError = t.Substring(6).Trim();
        }

        // Понятная причина по тексту ошибки PresentMon (без ошибки — PresentMon просто закрылся без кадров)
        public static string ExplainError(string error)
        {
            if (string.IsNullOrEmpty(error)) return "PresentMon закрылся, кадров не было.";
            if (error.IndexOf("access denied", StringComparison.OrdinalIgnoreCase) >= 0)
                return "PresentMon не получил доступ к журналу Windows: нужны права администратора или группа «Performance Log Users».";
            return "PresentMon не запустился: " + error;
        }
    }
}
