using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace VrOptimizer
{
    // Компьютер глазами сеанса игры: процессы, их приоритеты и схема питания. Этот класс — настоящий Windows.
    // Самопроверка подставляет выдуманный компьютер (SessionTests.cs) и прогоняет на нём тот же код сеанса, что работает в игре.
    class GameSystem
    {
        // Приоритет процесса и время его запуска (0 — не прочиталось). Процесса уже нет — ArgumentException
        public virtual ProcessPriorityClass Read(int pid, out long start)
        {
            using (var p = Process.GetProcessById(pid))
            {
                try { start = p.StartTime.Ticks; } catch { start = 0; }
                return p.PriorityClass;
            }
        }

        // Ошибка — Windows или античит не дали поменять
        public virtual void SetPriority(int pid, ProcessPriorityClass prio)
        {
            using (var p = Process.GetProcessById(pid)) p.PriorityClass = prio;
        }

        public virtual List<int> ByName(string name)
        {
            var list = new List<int>();
            try { foreach (var p in Process.GetProcessesByName(name)) { list.Add(p.Id); p.Dispose(); } }
            catch { }
            return list;
        }

        // Процесс, каким его видно снаружи: есть ли окно и сколько занимает памяти
        public struct Seen { public int Pid; public bool Window; public long Memory; }

        // Главный процесс игры — самый «тяжёлый» по памяти из тех, у кого есть окно; окна нет ни у кого — просто самый тяжёлый. 0 — никого.
        // «Первый с окном» не годится: у многих игр рядом с самой игрой остаётся открытым лаунчер, и главным оказывался он
        public static int PickMain(IEnumerable<Seen> all)
        {
            var best = new Seen();
            foreach (var p in all)
                if (best.Pid == 0 || (p.Window && !best.Window) || (p.Window == best.Window && p.Memory > best.Memory)) best = p;
            return best.Pid;
        }

        public virtual int MainPid(IEnumerable<int> pids)
        {
            var seen = new List<Seen>();
            foreach (int pid in pids)
            {
                try { using (var p = Process.GetProcessById(pid)) seen.Add(new Seen { Pid = pid, Window = p.MainWindowHandle != IntPtr.Zero, Memory = p.WorkingSet64 }); }
                catch { }
            }
            return PickMain(seen);
        }

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);

        // Чьё окно сейчас впереди; 0 — ничьё
        public virtual int FrontPid()
        {
            var window = GetForegroundWindow();
            int pid;
            return window != IntPtr.Zero && GetWindowThreadProcessId(window, out pid) != 0 ? pid : 0;
        }

        public virtual string ActivePlan() { return Power.ActiveGuid(); }
        public virtual bool PlanExists(string guid) { return Power.Exists(guid); }

        // true — Windows переключил схему (судим по ответу powercfg, а не по тому, что команду запустили)
        public virtual bool SetPlan(string guid)
        {
            string output;
            return Util.Run("powercfg.exe", "/setactive " + guid, out output) == 0;
        }
    }

    // Какой игре достаётся профиль, когда запущено несколько. Он один на компьютер (схема питания общая), поэтому должен быть у той,
    // в которую играют: лаунчер другой игры, забытый открытым, не должен держать его у себя
    class WhoPlays
    {
        // Столько проверок подряд другая игра должна быть впереди, чтобы профиль перешёл к ней (проверка раз в 3 секунды — это полминуты).
        // Заглянуть в чужой лаунчер на минутку — ещё не повод обрывать сеанс
        public const int Patience = 10;

        GameInfo rival;   // игра, чьё окно впереди, пока профиль у другой
        int checks;

        // running — процессы всех запущенных игр, current — у кого профиль сейчас (null — ни у кого). Ответ — у кого он должен быть; null — игр нет
        public GameInfo Pick(GameSystem sys, IDictionary<int, GameInfo> running, GameInfo current)
        {
            GameInfo front, main;
            running.TryGetValue(sys.FrontPid(), out front);
            if (current == null || !running.Values.Any(g => Profiles.SameGame(g, current)))
            {
                rival = null;
                if (front != null || running.Count == 0) return front;
                // впереди не игра (рабочий стол, браузер): берём ту, у которой самый тяжёлый процесс с окном
                return running.TryGetValue(sys.MainPid(running.Keys), out main) ? main : running.Values.First();
            }
            if (front == null || Profiles.SameGame(front, current)) { rival = null; return current; }
            if (rival == null || !Profiles.SameGame(front, rival)) { rival = front; checks = 0; }
            if (++checks < Patience) return current;
            rival = null;
            return front;
        }
    }

    // Что программа поменяла на время игры и как это вернула: приоритеты процессов и схема питания.
    // Окно, датчики, замер FPS и отчёт — в Profiles. Здесь только решения, поэтому весь сеанс проверяется без игры и без Windows.
    class GameSession
    {
        // Процесс, которому программа подняла приоритет. Номер — вместе со временем запуска: закрытый процесс
        // отдаёт свой номер другому, и без времени программа вернула бы приоритет чужому процессу
        public class Raised
        {
            public int Pid;
            public long Start;
            public ProcessPriorityClass Was, Set;
        }

        const string PlanNotBack = "не удалось вернуть схему питания";

        readonly GameSystem sys;
        readonly object gate = new object();   // таймер ведёт сеанс, а закрыть его может и окно программы
        readonly Dictionary<int, string> game = new Dictionary<int, string>();   // процессы игры и чем кончилась попытка поднять каждый (см. Raise)
        readonly List<Raised> raises = new List<Raised>();
        bool ended;

        public GameInfo Game { get; private set; }   // игра и профиль, который действует сейчас
        public readonly DateTime Start = DateTime.Now;
        public string PlanBefore { get; private set; }   // схема до игры
        public string PlanOurs { get; private set; }     // схема, которую включила программа; null — схему не меняли
        // Чем кончилось начало сеанса или смена профиля — для сообщений (Profiles.PrioText и PlanText)
        public string Prio { get; private set; }
        public string Plan { get; private set; }

        public Action<GameSession> Changed;   // что-то поменяли: Profiles записывает это на случай, если программа закроется посреди игры

        public GameSession(GameInfo game, GameSystem system)
        {
            Game = game;
            sys = system;
            Prio = "gone";
            Plan = "failed";
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        void Save() { var c = Changed; if (c != null) c(this); }

        public List<Raised> Raises { get { lock (gate) return raises.ToList(); } }
        public HashSet<int> Pids { get { lock (game) return new HashSet<int>(game.Keys); } }

        // «Высокий приоритет» — высокий, остальные профили — повышенный
        ProcessPriorityClass GamePriority { get { return Game.Effective == "fps" ? ProcessPriorityClass.High : ProcessPriorityClass.AboveNormal; } }

        // Начало игры. userPlan — схема из «Ускорения», если она есть
        public void Begin(IEnumerable<int> gamePids, string userPlan)
        {
            lock (gate)
            {
                foreach (int pid in gamePids.ToList()) RaiseGame(pid);
                Prio = MainStatus();
                BoostVr();
                Save();
                Plan = SwitchPlan(userPlan);
            }
        }

        // Профиль поменяли прямо во время игры: приоритеты и схема питания сразу переходят на новый. Что было до игры, сеанс помнит
        // с самого начала, поэтому после неё вернётся именно это, сколько бы раз профиль ни меняли
        public void Change(GameInfo next, IEnumerable<int> gamePids, string userPlan)
        {
            lock (gate)
            {
                if (ended) return;
                Game = next;
                var now = new HashSet<int>(gamePids);
                Forget(now);
                foreach (int pid in now) RaiseGame(pid);
                if (!Profiles.WantsVrBoost(Game)) LowerVr();
                BoostVr();
                Prio = MainStatus();
                Save();
                Plan = SwitchPlan(userPlan);
            }
        }

        // Раз в несколько секунд, пока идёт игра: её новые процессы и VR-программы, которые запустили уже во время игры.
        // true — главный процесс сменился, и с его приоритетом вышло иначе (лаунчер поднялся, а саму игру античит не дал):
        // человеку надо сказать правду про игру, а не про лаунчер
        public bool Update(IEnumerable<int> gamePids)
        {
            lock (gate)
            {
                if (ended) return false;
                var now = new HashSet<int>(gamePids);
                bool gone = Forget(now);
                List<int> fresh;
                lock (game) fresh = now.Where(p => !game.ContainsKey(p)).ToList();
                int before = raises.Count;
                foreach (int pid in fresh) RaiseGame(pid);
                BoostVr();
                if (raises.Count != before) Save();
                if (!gone && fresh.Count == 0) return false;
                string prio = MainStatus();
                if (prio == "gone" || prio == Prio) return false;
                Prio = prio;
                return true;
            }
        }

        // Закрытые процессы игры забываем: их номера Windows отдаст другим программам. true — такие были
        bool Forget(HashSet<int> now)
        {
            lock (game)
            {
                var gone = game.Keys.Where(p => !now.Contains(p)).ToList();
                foreach (int pid in gone) game.Remove(pid);
                return gone.Count > 0;
            }
        }

        void RaiseGame(int pid)
        {
            string st = Raise(pid, GamePriority);
            lock (game) game[pid] = st;
        }

        // Сообщение — про главный процесс игры: если поднялся только помощник, сама игра не поднята
        string MainStatus()
        {
            var all = Pids;
            lock (game) return Profiles.MainPrio(game, sys.MainPid(all));
        }

        // Конец игры: вернуть всё, как было. Ответ — что вернуть не вышло (пусто — вернули всё)
        public List<string> Finish()
        {
            lock (gate)
            {
                var problems = new List<string>();
                if (ended) return problems;
                ended = true;
                string plan;
                try { plan = PlanBack(); } catch { plan = PlanNotBack; }
                if (plan != null) problems.Add(Lang.T(plan));
                int left = 0;
                foreach (var r in raises)
                {
                    try { GiveBack(sys, r); }
                    catch (ArgumentException) { }           // процесс уже закрыт — возвращать нечего
                    catch (InvalidOperationException) { }
                    catch { left++; }
                }
                if (left > 0) problems.Add(Lang.F("приоритет не вернулся у {0} процесс(ов)", left));
                return problems;
            }
        }

        // Поднять приоритет, если он обычный, и запомнить это. Ответ: "high" или "above" — подняли; "kept" — уже был выше обычного;
        // "low" — ниже обычного: так решила сама программа, не трогаем; "changed" — мы его поднимали, а потом его поменял кто-то другой:
        // это его выбор; "blocked" — не дали; "gone" — процесс уже закрылся
        string Raise(int pid, ProcessPriorityClass want)
        {
            try
            {
                long start;
                var now = sys.Read(pid, out start);
                var ours = raises.FirstOrDefault(r => r.Pid == pid && r.Start == start);
                if (ours != null && now != ours.Set) return "changed";
                if (ours == null && (now == ProcessPriorityClass.Idle || now == ProcessPriorityClass.BelowNormal)) return "low";
                if (ours == null && now != ProcessPriorityClass.Normal) return "kept";
                if (now != want)
                {
                    sys.SetPriority(pid, want);
                    if (ours != null) ours.Set = want;   // подняли раньше, под другой профиль: каким он был до игры, уже записано
                    else raises.Add(new Raised { Pid = pid, Start = start, Was = now, Set = want });
                }
                return want == ProcessPriorityClass.High ? "high" : "above";
            }
            catch (ArgumentException) { return "gone"; }
            catch (InvalidOperationException) { return "gone"; }
            catch { return "blocked"; }   // некоторые игры с античитом не дают менять приоритет — программа так и пишет
        }

        // VR-программы (SteamVR, Quest Link, Virtual Desktop) — высокий приоритет у любой VR-игры и в профиле «VR»
        void BoostVr()
        {
            if (!Profiles.WantsVrBoost(Game)) return;
            foreach (string name in Info.BoostNames)
                foreach (int pid in sys.ByName(name)) if (!game.ContainsKey(pid)) Raise(pid, ProcessPriorityClass.High);
        }

        // Новому профилю VR-программы не нужны: возвращаем им обычный приоритет. Не дали — запись остаётся, после игры попробуем ещё раз
        void LowerVr()
        {
            foreach (var r in raises.Where(r => !game.ContainsKey(r.Pid)).ToList())
            {
                try { if (GiveBack(sys, r)) raises.Remove(r); }
                catch { }
            }
        }

        // Схема питания на время игры. Ответ: "max", "balanced" — переключили; "already" — и так нужная; "failed" — не вышло
        string SwitchPlan(string userPlan)
        {
            string was = PlanBefore, ours = PlanOurs;   // не пусто, если профиль меняют посреди игры, а схему программа уже переключала
            try
            {
                string now = sys.ActivePlan();
                string target = Profiles.GamePlanFor(Game.Effective, userPlan, sys.PlanExists);
                if (now == null || !sys.PlanExists(target)) return "failed";
                if (Same(now, target)) return "already";
                // сначала записываем, потом переключаем: если программа упадёт между этими шагами, схема всё равно вернётся
                PlanBefore = ours != null && Same(now, ours) ? was : now;   // не наша — её выбрал человек уже во время игры: к ней и вернёмся
                PlanOurs = target;
                Save();
                if (sys.SetPlan(target))
                {
                    if (Same(PlanBefore, target)) { PlanBefore = PlanOurs = null; Save(); }   // эта схема и была до игры: возвращать нечего
                    return Game.Effective == "balance" ? "balanced" : "max";
                }
            }
            catch { }
            if (PlanOurs != ours || PlanBefore != was) { PlanBefore = was; PlanOurs = ours; Save(); }
            return "failed";
        }

        // Какую схему выбрал сам человек. Пока идёт игра, включена может быть схема профиля, а его — та, к которой сеанс потом вернётся
        public string UserPlan(string now)
        {
            lock (gate) return !ended && PlanOurs != null && Same(now, PlanOurs) ? PlanBefore : now;
        }

        // Человек сам выбрал схему прямо во время игры (режим работы, «Ускорение»): теперь она его, и после игры её не трогаем
        public void PlanTaken()
        {
            lock (gate)
            {
                if (ended || PlanOurs == null) return;
                PlanBefore = PlanOurs = null;
                Save();
            }
        }

        // null — схема такая же, как до игры; иначе — что написать человеку
        string PlanBack()
        {
            if (PlanOurs == null) return null;
            string now = sys.ActivePlan();
            if (now == null) return PlanNotBack;
            if (Same(now, PlanBefore)) return null;   // прежнюю схему уже вернул сам человек
            if (!Same(now, PlanOurs)) return "схему питания поменяли во время игры, её не трогал";
            return sys.PlanExists(PlanBefore) && sys.SetPlan(PlanBefore) ? null : PlanNotBack;
        }

        // Вернуть приоритет, только если это тот же процесс и у него ещё тот приоритет, что поставила программа. false — возвращать нечего
        static bool GiveBack(GameSystem sys, Raised r)
        {
            long start;
            var now = sys.Read(r.Pid, out start);
            if (start != r.Start || now != r.Set) return false;
            sys.SetPriority(r.Pid, r.Was);
            return true;
        }

        // В прошлый раз программа закрылась посреди игры: вернуть схему питания и приоритеты по записи из profiles.json
        public static void Recover(GameSystem sys, string planBefore, string planOurs, IEnumerable<Raised> raised)
        {
            try
            {
                // Сейчас включена не та схема, что ставила программа, — её уже выбрал человек, не перебиваем.
                // В записях прежних версий схемы программы нет (planOurs == null): тогда возвращаем, как и раньше
                if (planBefore != null && (planOurs == null || Same(sys.ActivePlan(), planOurs)) && sys.PlanExists(planBefore)) sys.SetPlan(planBefore);
            }
            catch { }
            foreach (var r in raised)
            {
                if (r.Start == 0) continue;   // не узнать, тот ли это процесс: после перезагрузки номер мог достаться другому
                try { GiveBack(sys, r); } catch { }
            }
        }
    }
}
