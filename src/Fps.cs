using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace VrOptimizer
{
    // Счётчик FPS. PresentMon (Intel, лицензия MIT) читает время кадров из журнала событий Windows (ETW):
    // в игру он не заходит, ничего в ней не меняет и поверх неё ничего не рисует. Нужны права администратора.
    // PresentMon вшит в программу (ресурс PresentMon.exe, исходники — папка src\presentmon). Перед запуском сверяем SHA-256
    // и кладём его в папку presentmon рядом с программой — только если туда не могут писать все
    // (то же правило, что у модулей PawnIO для температуры процессора).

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
            if (ms > PauseMs) { pauses++; window.Clear(); windowMs = 0; return; }   // после паузы живой FPS считаем заново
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
        public const string ChainColumn = "SwapChainAddress";    // какое окно (swap chain) нарисовало кадр
        public const string TimeColumn = "TimeInMs";             // когда: миллисекунды от начала замера

        // Номер колонки с таким именем в строке заголовка; -1, если строка — не заголовок
        public static int ColumnOf(string line, string name)
        {
            if (string.IsNullOrEmpty(line)) return -1;
            string[] cols = line.TrimStart('\uFEFF').Split(',');
            for (int i = 0; i < cols.Length; i++)
                if (cols[i].Trim() == name) return i;
            return -1;
        }

        // Значение колонки из строки данных; null — такой колонки нет или это не строка данных.
        // PresentMon не берёт имя игры в кавычки. Запятая в имени («Rock, Paper.exe») сдвигает всё вправо, поэтому считаем колонки с конца
        public static string Field(string line, int col, int columns)
        {
            if (col < 0 || string.IsNullOrEmpty(line)) return null;
            string[] f = line.Split(',');
            int shift = f.Length - columns;
            return shift < 0 ? null : f[col == 0 ? 0 : col + shift];
        }

        // Число из колонки; false — колонки нет или там «NA»
        public static bool Number(string line, int col, int columns, out double value)
        {
            value = double.NaN;
            string s = Field(line, col, columns);
            return s != null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }

    // Читает CSV от PresentMon строка за строкой: по заголовку находит колонки, дальше считает кадры.
    // Одна игра может рисовать сразу в несколько окон: сама картинка, встроенный браузер, второй экран. Сложить их кадры —
    // выйдет FPS больше настоящего. Поэтому считаем одно окно: то, где за последнюю секунду кадров было больше всего.
    class FpsReader
    {
        readonly FpsStats stats;
        readonly Dictionary<string, int> seen = new Dictionary<string, int>();   // кадры за текущую секунду, по окнам
        int colMs = -1, colChain = -1, colTime = -1, columns;
        string chain;        // чьи кадры считаем сейчас
        long second = -1;    // какая секунда замера идёт

        public FpsReader(FpsStats target) { stats = target; }

        // true — это кадр, и он попал в счёт. clockMs — часы программы: на случай, если колонки времени нет
        public bool Line(string line, double clockMs)
        {
            if (colMs < 0)
            {
                colMs = FpsParse.ColumnOf(line, FpsParse.FrameColumn);
                if (colMs < 0) return false;
                colChain = FpsParse.ColumnOf(line, FpsParse.ChainColumn);
                colTime = FpsParse.ColumnOf(line, FpsParse.TimeColumn);
                columns = line.Split(',').Length;
                return false;
            }
            double ms, at;
            if (!FpsParse.Number(line, colMs, columns, out ms)) return false;
            if (!FpsParse.Number(line, colTime, columns, out at)) at = clockMs;
            if (!Mine(FpsParse.Field(line, colChain, columns) ?? "", at)) return false;
            stats.Add(ms);
            return true;
        }

        bool Mine(string from, double atMs)
        {
            long now = (long)(atMs / 1000);
            if (now > second)   // секунда кончилась: дальше — окно, где кадров было больше; поровну — прежнее
            {
                int most = 0;
                if (chain != null) seen.TryGetValue(chain, out most);
                foreach (var kv in seen) if (kv.Value > most) { most = kv.Value; chain = kv.Key; }
                seen.Clear();
                second = now;
            }
            if (chain == null) chain = from;
            int n;
            seen.TryGetValue(from, out n);
            seen[from] = n + 1;
            return from == chain;
        }
    }

    // Процесс игры, у которого считали кадры. Их бывает два: сначала лаунчер, потом сама игра
    class FpsTarget
    {
        public int Pid;
        public long Memory;   // сколько памяти он занимал самое большее
        public readonly FpsStats Stats = new FpsStats();
    }

    // Один запуск PresentMon и всё, что он прислал. Состояние у каждого запуска своё: запоздалая строка от закрытого PresentMon
    // не попадёт в замер следующей игры
    class FpsRun
    {
        public const int SilentMs = 3000;          // кадров нет дольше — показывать «сейчас» нечего
        public const int NoFramesAfterMs = 30000;  // через столько без единого кадра говорим, почему их нет

        public readonly FpsTarget Target;
        public Process Proc;
        public string Error;       // последняя строка «error: …» от PresentMon
        public bool Exited;        // PresentMon закрылся
        readonly FpsReader reader;
        readonly long started;
        long lastFrame = -1;       // когда пришёл последний кадр (часы программы, мс); -1 — ни одного

        public FpsRun(FpsTarget target, long nowMs)
        {
            Target = target;
            reader = new FpsReader(target.Stats);
            started = nowMs;
        }

        public void Line(string line, long nowMs) { if (reader.Line(line, nowMs)) lastFrame = nowMs; }

        bool Drawing(long nowMs) { return lastFrame >= 0 && nowMs - lastFrame <= SilentMs; }

        // Живой FPS; NaN — кадров сейчас нет (загрузка, свёрнутое окно), последнее число уже неправда
        public double Live(long nowMs) { return Drawing(nowMs) ? Target.Stats.Live : double.NaN; }

        // Почему FPS сейчас не показываем; null — показываем
        public string Note(long nowMs)
        {
            if (Drawing(nowMs)) return null;
            if (Exited) return lastFrame >= 0 ? "PresentMon закрылся: дальше FPS не считаю." : FpsMeter.ExplainError(Error);
            if (lastFrame >= 0) return "Игра сейчас не рисует: идёт загрузка или её окно свёрнуто.";
            if (nowMs - started > NoFramesAfterMs) return "Кадров не видно: игра ещё грузится или рисует через API, который PresentMon не читает.";
            return "Жду первые кадры игры…";
        }
    }

    // Сессия трассировки Windows (ETW). Открывает её PresentMon, а закрывать лучше отсюда: тогда он дочитывает последние кадры
    // и выходит сам. Если завершить PresentMon силой, его сессия остаётся работать в Windows
    static class EtwSession
    {
        public const int NotFound = 4201;   // ERROR_WMI_INSTANCE_NOT_FOUND: такой сессии нет
        const uint ControlStop = 1;         // EVENT_TRACE_CONTROL_STOP
        const int NameBytes = 2048;         // место под имя сессии и имя файла: Windows записывает их следом за структурой

        // EVENT_TRACE_PROPERTIES; первые шесть полей — вложенная WNODE_HEADER
        [StructLayout(LayoutKind.Sequential)]
        struct Properties
        {
            public uint WnodeSize, ProviderId;
            public ulong HistoricalContext;
            public long TimeStamp;
            public Guid Guid;
            public uint ClientContext, WnodeFlags;
            public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
            public int AgeLimit;
            public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
            public IntPtr LoggerThreadId;
            public uint LogFileNameOffset, LoggerNameOffset;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int ControlTraceW(ulong session, string name, IntPtr properties, uint code);

        // Закрыть сессию по имени. Ответ Windows: 0 — закрыл, NotFound — её и не было, 5 — не хватает прав
        public static int Stop(string name)
        {
            int size = Marshal.SizeOf(typeof(Properties));
            IntPtr mem = Marshal.AllocHGlobal(size + 2 * NameBytes);
            try
            {
                for (int i = 0; i < size + 2 * NameBytes; i++) Marshal.WriteByte(mem, i, 0);
                var p = new Properties { WnodeSize = (uint)(size + 2 * NameBytes), LoggerNameOffset = (uint)size, LogFileNameOffset = (uint)(size + NameBytes) };
                Marshal.StructureToPtr(p, mem, false);
                return ControlTraceW(0, name, mem, ControlStop);
            }
            finally { Marshal.FreeHGlobal(mem); }
        }
    }

    // Замер FPS на время игры с профилем: PresentMon для главного процесса игры и сбор кадров
    static class FpsMeter
    {
        // SHA-256 файла PresentMon-2.6.1-x64.exe (релиз GameTechDev/PresentMon v2.6.1, подпись Intel Corporation). Другой файл не берём.
        public const string ExeSha256 = "809C339627136CB618B1C702A330045614D90BED42A9A4C74F0D817D8142845A";
        const string Session = "GameOptimizerFps";   // имя ETW-сессии: своё, чтобы не мешать чужим замерам

        static readonly object gate = new object();   // начать, перейти на другой процесс и закончить — строго по очереди: таймер и окно работают в разных потоках
        static readonly object sync = new object();   // числа замера: их пишет поток PresentMon, а читают датчики
        static readonly Stopwatch clock = Stopwatch.StartNew();
        static List<FpsTarget> targets;   // null — замера сейчас нет
        static FpsRun run;                // PresentMon, который работает сейчас
        static int candidate;             // процесс, который только что стал главным: ждём, что он останется им и в следующий раз
        static string blocked;            // почему не запустили (null — запустили)
        static string lastError;          // последняя ошибка PresentMon за эту игру

        public static string ExePath { get { return Path.Combine(Updater.Dir, "presentmon", "PresentMon.exe"); } }

        // Что мешает запустить замер (null — можно). Чистая проверка без системных вызовов, поэтому её видно в самопроверке
        public static string Blocker(bool admin, bool userWritable, bool ready)
        {
            if (!admin) return "Замер FPS работает только с правами администратора: перезапусти программу и нажми «Да».";
            if (userWritable) return "Программа лежит в папке, куда пишут все: замер FPS не запускаю, чтобы PresentMon не подменили. Установи программу через GameOptimizer-Setup.exe.";
            if (!ready) return "Не удалось подготовить PresentMon: файл внутри программы не прошёл проверку.";
            return null;
        }

        // Начать замер для игры (pid — процесс, который рисует картинку; 0 — его ещё не видно). Возвращает причину, если замер не запущен; null — идёт
        public static string Begin(int pid)
        {
            lock (gate)
            {
                End();
                bool admin = Util.IsAdmin();
                bool writable = admin && Install.UsersCanWrite(Updater.Dir);
                bool ready = admin && !writable && Prepare();
                string why = Blocker(admin, writable, ready);
                lock (sync) { targets = new List<FpsTarget>(); blocked = why; lastError = null; candidate = 0; }
                return why ?? (pid > 0 ? Launch(pid) : null);
            }
        }

        // Раз в несколько секунд, пока идёт игра: pid — её главный процесс сейчас. Лаунчер запустил саму игру — считаем кадры уже у неё.
        // Переходим, когда новый процесс главный два раза подряд: заставка на пару секунд замер не собьёт
        public static void Follow(int pid)
        {
            lock (gate)
            {
                FpsRun now;
                bool closed;
                lock (sync)
                {
                    if (targets == null || blocked != null || pid <= 0) return;
                    now = run;
                    closed = now != null && now.Exited;
                }
                if (now != null && now.Target.Pid == pid) { candidate = 0; Weigh(now.Target); return; }
                if (now != null && !closed && MemoryOf(now.Target.Pid) >= 0 && candidate != pid) { candidate = pid; return; }
                candidate = 0;
                Stop();
                Launch(pid);
            }
        }

        // Запуск PresentMon: только один процесс игры, кадры в stdout (CSV), без записи файлов на диск и без лишней трассировки
        static string Launch(int pid)
        {
            FpsRun r;
            lock (sync)
            {
                var t = targets.FirstOrDefault(x => x.Pid == pid);   // вернулись к прежнему процессу — его кадры продолжаем, а не считаем заново
                if (t == null) { t = new FpsTarget { Pid = pid }; targets.Add(t); }
                r = new FpsRun(t, clock.ElapsedMilliseconds);
            }
            Weigh(r.Target);
            string why;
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
                p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { if (e.Data != null) lock (sync) r.Line(e.Data, clock.ElapsedMilliseconds); };
                p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { if (e.Data != null) OnError(r, e.Data); };
                p.Exited += delegate { lock (sync) r.Exited = true; };
                if (p.Start())
                {
                    r.Proc = p;
                    lock (sync) run = r;
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    return null;
                }
                why = "PresentMon не запустился.";
            }
            catch (Exception ex) { why = "PresentMon не запустился: " + ex.Message; }
            lock (sync) blocked = why;
            return why;
        }

        // Закрыть PresentMon (только свой): закрываем его сессию в Windows — он дочитывает последние кадры и выходит сам
        static void Stop()
        {
            FpsRun r;
            lock (sync) r = run;
            if (r == null) return;
            var p = r.Proc;
            try
            {
                if (!p.HasExited) EtwSession.Stop(Session);
                if (!p.WaitForExit(3000))
                {
                    p.Kill();
                    EtwSession.Stop(Session);   // раз не вышел сам — сессия могла остаться
                }
            }
            catch { }
            try { if (p.WaitForExit(3000)) p.WaitForExit(); } catch { }   // дождаться последних строк из stdout
            try { p.Dispose(); } catch { }
            lock (sync) { run = null; if (r.Error != null) lastError = r.Error; }
        }

        // Закончить замер и отдать итог; null — замера не было
        public static FpsResult End()
        {
            lock (gate)
            {
                Stop();
                lock (sync)
                {
                    if (targets == null) return null;
                    var r = new FpsResult();
                    var t = Pick(targets);
                    if (t == null) r.Note = blocked ?? (lastError != null ? ExplainError(lastError) : "FPS не измерен: PresentMon не увидел ни одного кадра игры.");
                    else { r.Avg = t.Stats.Average; r.Low1 = t.Stats.OnePercentLow; r.Frames = t.Stats.Frames; r.Pauses = t.Stats.Pauses; }
                    targets = null; blocked = null;
                    return r;
                }
            }
        }

        // Чей замер идёт в отчёт. Лаунчер тоже рисует кадры, но памяти занимает меньше, чем игра: берём самый тяжёлый процесс,
        // у которого набралось хотя бы 100 кадров. Таких нет — тот, у кого кадров больше; null — кадров не было ни у кого
        public static FpsTarget Pick(IEnumerable<FpsTarget> all)
        {
            var drew = all.Where(t => t.Stats.Frames > 0).ToList();
            return drew.Where(t => t.Stats.Frames >= 100).OrderByDescending(t => t.Memory).FirstOrDefault()
                   ?? drew.OrderByDescending(t => t.Stats.Frames).FirstOrDefault();
        }

        // Сколько памяти занимает процесс сейчас; -1 — он уже закрылся
        static long MemoryOf(int pid)
        {
            try { using (var p = Process.GetProcessById(pid)) return p.WorkingSet64; }
            catch { return -1; }
        }

        static void Weigh(FpsTarget t) { t.Memory = Math.Max(t.Memory, MemoryOf(t.Pid)); }

        // Почему FPS сейчас не показываем: null — есть число или замера нет
        public static string Note
        {
            get
            {
                lock (sync)
                {
                    if (targets == null) return null;
                    return blocked ?? (run == null ? "Жду первые кадры игры…" : run.Note(clock.ElapsedMilliseconds));
                }
            }
        }

        // Живой FPS игры за последние две секунды; NaN — пока не известен
        public static double LiveFps()
        {
            lock (sync) return run != null ? run.Live(clock.ElapsedMilliseconds) : double.NaN;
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

        // Строка из stderr: запоминаем только «error: …» — по ней объясним, почему PresentMon не заработал (предупреждения и баннер пропускаем)
        static void OnError(FpsRun r, string line)
        {
            string t = line.Trim();
            if (t.StartsWith("error:", StringComparison.OrdinalIgnoreCase)) lock (sync) r.Error = t.Substring(6).Trim();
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
