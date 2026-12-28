using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace VrOptimizer
{
    // Проверка игровых режимов, возврата режима ноутбука и обновления. Работает тот же код, что и в программе, но компьютер,
    // ноутбук и сервер обновлений здесь выдуманные: в системе ничего не меняется, настройки — во временной папке.
    //
    // Проверки с пометкой «modes:» повторяют tools\profile-check (Python и Rust): там модель тех же правил, написанная отдельно.
    // Сверить: profile_check.py --compare файл_самопроверки
    static class SessionTests
    {
        const ProcessPriorityClass Normal = ProcessPriorityClass.Normal, Above = ProcessPriorityClass.AboveNormal,
                                   High = ProcessPriorityClass.High, Below = ProcessPriorityClass.BelowNormal;
        const string AllBack = "Всё вернул как было", NotAll = "Вернул не всё";
        const string Own = "11111111-2222-3333-4444-555555555555";   // своя схема из «Ускорения»

        internal class FakeProc
        {
            public string Name;
            public ProcessPriorityClass Prio;
            public long Start;
            public bool Window, Locked;   // есть окно; Windows или античит не дают менять приоритет
            public long Memory;
        }

        // Выдуманный компьютер
        internal class FakePc : GameSystem
        {
            public readonly Dictionary<int, FakeProc> Procs = new Dictionary<int, FakeProc>();
            public readonly List<string> Plans = new List<string> { Power.Balanced, Power.High, Power.Ultimate };
            public string Active = Power.Balanced;
            public bool PlanLocked;   // Windows не переключает схему (бывает при запрете администратора)
            public int Switches;      // сколько раз программа переключала схему
            public int Front;         // чьё окно впереди
            int nextPid = 100;
            long clock = 1000;

            public int Add(string name, ProcessPriorityClass prio = Normal, bool window = false, bool locked = false)
            {
                nextPid += 4;
                Put(nextPid, name, prio, window, locked);
                return nextPid;
            }

            // Процесс с заданным номером: так Windows отдаёт номер закрытого процесса новому
            public void Put(int pid, string name, ProcessPriorityClass prio = Normal, bool window = false, bool locked = false)
            {
                clock += 10;
                Procs[pid] = new FakeProc { Name = name, Prio = prio, Start = clock, Window = window, Locked = locked };
            }

            FakeProc Get(int pid)
            {
                FakeProc p;
                if (!Procs.TryGetValue(pid, out p)) throw new ArgumentException("процесса нет");
                return p;
            }

            public ProcessPriorityClass Prio(int pid) { return Get(pid).Prio; }

            public override ProcessPriorityClass Read(int pid, out long start) { var p = Get(pid); start = p.Start; return p.Prio; }

            public override void SetPriority(int pid, ProcessPriorityClass prio)
            {
                var p = Get(pid);
                if (p.Locked) throw new System.ComponentModel.Win32Exception(5);
                p.Prio = prio;
            }

            public override List<int> ByName(string name) { return Procs.Where(kv => kv.Value.Name == name).Select(kv => kv.Key).ToList(); }

            public override int MainPid(IEnumerable<int> pids)
            {
                return PickMain(pids.Where(p => Procs.ContainsKey(p)).OrderBy(p => p).Select(p => new Seen { Pid = p, Window = Procs[p].Window, Memory = Procs[p].Memory }));
            }

            public override int FrontPid() { return Front; }
            public override string ActivePlan() { return Active; }
            public override bool PlanExists(string guid) { return Plans.Contains(guid); }
            public override bool SetPlan(string guid)
            {
                if (PlanLocked || !Plans.Contains(guid)) return false;
                Active = guid;
                Switches++;
                return true;
            }
        }

        // Один сеанс игры на выдуманном компьютере: что поменялось и что программа об этом написала
        class Play
        {
            public readonly FakePc Pc;
            public readonly GameSession S;
            public List<string> Problems;
            public string End = "";

            public Play(FakePc pc, string profile, bool vrGame, params int[] pids) : this(pc, profile, vrGame, null, pids) { }
            public Play(FakePc pc, string profile, bool vrGame, string userPlan, int[] pids, Action<GameSession> changed = null)
            {
                Pc = pc;
                S = new GameSession(Game(profile, vrGame), pc) { Changed = changed };
                S.Begin(pids, userPlan);
            }

            public string Said { get { return string.Join(" ", Profiles.StartLines(S).Select(l => l[0])); } }
            public string Now { get { return string.Join(" ", Profiles.ChangeLines(S).Select(l => l[0])); } }   // то же после смены профиля
            public Play Change(string profile, bool vrGame, params int[] pids) { S.Change(Game(profile, vrGame), pids.Length > 0 ? pids : S.Pids.ToArray(), null); return this; }
            public Play Finish() { Problems = S.Finish(); End = Profiles.EndLine("Тест", "10 мин", Problems, true); return this; }
        }

        static GameInfo Game(string profile, bool vrGame)
        {
            return new GameInfo { Name = "Тест", Dir = @"C:\Games\Test", Source = "Steam", Kind = profile, Profile = profile, IsVr = vrGame };
        }

        public static void Run(Action<bool, string> check)
        {
            string oldDir = Backup.OverrideDir, oldLang = Lang.Code;
            var oldDevice = Laptop.Device;
            string oldPretend = Laptop.Pretend;
            bool oldAuto = Profiles.AutoEnabled;
            string dir = Path.Combine(Path.GetTempPath(), "go-session-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                Backup.OverrideDir = dir;
                Laptop.Pretend = null;
                Lang.UseForTest("ru");
                Modes((ok, name) => check(ok, "modes: " + name));
                Messages(check);
                RealWindows(check);
                Watch(check, dir);
                Settings(check, dir);
                Laptops(check, dir);
                Download(check, dir);
            }
            catch (Exception ex) { check(false, "session tests: EXCEPTION " + ex); }
            finally
            {
                Backup.OverrideDir = oldDir;
                Laptop.Device = oldDevice;
                Laptop.Pretend = oldPretend;
                Lang.UseForTest(oldLang);
                Profiles.LoadSettings();   // настройки в памяти — снова настоящие
                Profiles.AutoEnabled = oldAuto;
                Laptop.Load();
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        // ---------- игровые режимы

        static void Modes(Action<bool, string> check)
        {
            foreach (var m in new[] {
                new { Name = "Качество", Kind = "quality", Prio = Above, Plan = Power.Ultimate, Word = "повышенный", PlanWord = "питание на максимуме", Start = Power.Balanced },
                new { Name = "Высокий приоритет", Kind = "fps", Prio = High, Plan = Power.Ultimate, Word = "высокий", PlanWord = "питание на максимуме", Start = Power.Balanced },
                new { Name = "Баланс", Kind = "balance", Prio = Above, Plan = Power.Balanced, Word = "повышенный", PlanWord = "схема питания — сбалансированная", Start = Power.Ultimate } })
            {
                var pc = new FakePc { Active = m.Start };
                int game = pc.Add("game", window: true), helper = pc.Add("helper"), steamVr = pc.Add("vrserver");
                var p = new Play(pc, m.Kind, false, game, helper);
                check(pc.Prio(game) == m.Prio && pc.Prio(helper) == m.Prio, m.Name + ": игра и помощник получили приоритет «" + m.Word + "»");
                check(pc.Active == m.Plan, m.Name + ": схема питания на время игры");
                check(p.Said.Contains("Приоритет игры: " + m.Word + ".") && p.Said.Contains(m.PlanWord), m.Name + ": программа так и пишет");
                check(pc.Prio(steamVr) == Normal, m.Name + ": у обычной игры SteamVR не трогаем");
                p.Finish();
                check(pc.Prio(game) == Normal && pc.Prio(helper) == Normal && pc.Active == m.Start, m.Name + ": после игры приоритеты и схема как были");
                check(p.Problems.Count == 0 && p.End.Contains(AllBack), m.Name + ": после игры программа пишет «Всё вернул как было»");
            }

            // VR: SteamVR поднимается у VR-игры в любом профиле и у любой игры в профиле «VR»
            foreach (var m in new[] {
                new { Name = "VR", Kind = "vr", Vr = true, Prio = Above, Plan = Power.Ultimate },
                new { Name = "VR-игра в «Балансе»", Kind = "balance", Vr = true, Prio = Above, Plan = Power.Balanced },
                new { Name = "VR-игра в «Качестве»", Kind = "quality", Vr = true, Prio = Above, Plan = Power.Ultimate },
                new { Name = "VR-игра в «Высоком приоритете»", Kind = "fps", Vr = true, Prio = High, Plan = Power.Ultimate },
                new { Name = "Обычная игра в профиле «VR»", Kind = "vr", Vr = false, Prio = Above, Plan = Power.Ultimate } })
            {
                var pc = new FakePc { Active = Power.High };
                int game = pc.Add("game", window: true), server = pc.Add("vrserver"), compositor = pc.Add("vrcompositor");
                var p = new Play(pc, m.Kind, m.Vr, game);
                check(pc.Prio(game) == m.Prio && pc.Active == m.Plan, m.Name + ": приоритет игры и схема питания");
                check(pc.Prio(server) == High && pc.Prio(compositor) == High, m.Name + ": SteamVR — высокий приоритет");
                p.Finish();
                check(pc.Prio(game) == Normal && pc.Prio(server) == Normal && pc.Prio(compositor) == Normal && pc.Active == Power.High && p.End.Contains(AllBack), m.Name + ": после игры всё как было");
            }
            foreach (var vr in new[] { new[] { "Quest Link", "OVRServer_x64" }, new[] { "Virtual Desktop", "VirtualDesktop.Streamer" } })
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true);
                var p = new Play(pc, "vr", true, game);
                int late = pc.Add(vr[1]);
                p.S.Update(new[] { game });
                bool raised = pc.Prio(late) == High;
                p.Finish();
                check(raised && pc.Prio(late) == Normal, vr[0] + " запустили во время игры: поднят, после игры как был");
            }
            check(!Profiles.WantsVrBoost(Game("off", true)), "Профиль «Выключен»: VR-программы не трогаем");

            // чужой приоритет
            {
                var pc = new FakePc();
                int game = pc.Add("game", Above, true);
                var p = new Play(pc, "fps", false, game);
                check(pc.Prio(game) == Above && p.Said.Contains("уже был выше обычного, не менял"), "Приоритет уже выше обычного: не меняем и так и пишем");
                p.Finish();
                check(pc.Prio(game) == Above, "Приоритет уже выше обычного: после игры не сброшен");
            }
            {
                var pc = new FakePc();
                int game = pc.Add("game", Below, true);
                var p = new Play(pc, "fps", false, game);
                check(pc.Prio(game) == Below && p.Said.Contains("ниже обычного, не менял"), "Приоритет ниже обычного: не меняем и так и пишем");
            }
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true);
                var p = new Play(pc, "fps", false, game);
                pc.Procs[game].Prio = Below;   // человек поменял сам
                p.S.Update(new[] { game });
                p.Finish();
                check(pc.Prio(game) == Below, "Приоритет сменили во время игры: чужой выбор не трогаем");
            }

            // античит и лаунчер
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true, locked: true), helper = pc.Add("helper");
                var p = new Play(pc, "fps", false, game, helper);
                check(pc.Prio(game) == Normal && pc.Prio(helper) == High && p.Said.Contains("Windows или античит не дали поменять"),
                      "Античит: игра не поднята, и программа пишет об этом, хотя помощник поднят");
            }
            {
                var pc = new FakePc();
                int launcher = pc.Add("launcher", window: true);
                var p = new Play(pc, "fps", false, launcher);
                bool first = p.Said.Contains("Приоритет игры: высокий.");
                int game = pc.Add("game", window: true, locked: true);
                pc.Procs.Remove(launcher);
                bool told = p.S.Update(new[] { game });
                check(first && told && p.Said.Contains("Windows или античит не дали поменять"), "Лаунчер поднялся, а игру античит не дал: программа поправляет сообщение");
                check(!p.S.Update(new[] { game }), "Лаунчер поднялся, а игру античит не дал: пишет один раз");
            }
            {
                var pc = new FakePc();
                int launcher = pc.Add("launcher", window: true);
                var p = new Play(pc, "quality", false, launcher);
                int game = pc.Add("game", window: true);
                bool told = p.S.Update(new[] { launcher, game });
                check(pc.Prio(game) == Above && !told, "Новый процесс игры во время игры: тоже поднят");
            }
            {
                var pc = new FakePc();
                int launcher = pc.Add("launcher", window: true);
                pc.Procs[launcher].Memory = 300;
                var p = new Play(pc, "fps", false, launcher);
                int game = pc.Add("game", window: true, locked: true);
                pc.Procs[game].Memory = 5000;
                check(p.S.Update(new[] { launcher, game }) && p.Said.Contains("Windows или античит не дали поменять"), "Лаунчер остался открытым рядом с игрой: сообщение всё равно про игру");
            }

            // профиль поменяли прямо во время игры
            {
                var pc = new FakePc { Active = Power.High };
                int game = pc.Add("game", window: true), helper = pc.Add("helper");
                var p = new Play(pc, "quality", false, game, helper).Change("fps", false);
                check(pc.Prio(game) == High && pc.Prio(helper) == High && pc.Active == Power.Ultimate && p.Now.Contains("Приоритет игры: высокий."),
                      "Профиль поменяли во время игры: приоритет сразу по новому, и программа так и пишет");
                p.Change("balance", false);
                check(pc.Prio(game) == Above && pc.Prio(helper) == Above && pc.Active == Power.Balanced && p.Now.Contains("Приоритет игры: повышенный.") && p.Now.Contains("переключил на сбалансированную"),
                      "Профиль поменяли ещё раз: приоритет и схема питания — по последнему");
                p.Finish();
                check(pc.Prio(game) == Normal && pc.Prio(helper) == Normal && pc.Active == Power.High && p.End.Contains(AllBack), "Профиль меняли во время игры: после неё всё как было до неё");
            }
            {
                var pc = new FakePc();
                var p = new Play(pc, "quality", false, pc.Add("game", window: true)).Change("balance", false);
                bool back = pc.Active == Power.Balanced && p.Now.Contains("переключил на сбалансированную");
                pc.Active = Power.High;   // человек выбрал схему сам, уже после этого
                p.Finish();
                check(back && pc.Active == Power.High && p.End.Contains(AllBack), "Новому профилю подошла схема, которая была до игры: возвращать после игры нечего");
            }
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true), server = pc.Add("vrserver");
                var p = new Play(pc, "quality", false, game).Change("vr", false);
                bool up = pc.Prio(server) == High && pc.Prio(game) == Above;
                p.Change("quality", false);
                bool down = pc.Prio(server) == Normal && pc.Prio(game) == Above;
                p.Change("vr", false).Finish();
                check(up && down && pc.Prio(server) == Normal && p.End.Contains(AllBack), "Профиль сменили на «VR» и обратно: SteamVR поднят только на это время");
            }
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true), server = pc.Add("vrserver");
                var p = new Play(pc, "vr", true, game, server);
                p.S.Update(new[] { game, server });
                check(pc.Prio(game) == Above && pc.Prio(server) == Above, "VR-программа среди процессов самой игры: приоритет у неё один, по профилю игры");
            }
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true), server = pc.Add("vrserver");
                var p = new Play(pc, "vr", true, game).Change("fps", true);
                check(pc.Prio(game) == High && pc.Prio(server) == High, "Профиль сменили у VR-игры: SteamVR остаётся поднятым");
            }
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true);
                var p = new Play(pc, "quality", false, game);
                pc.Procs[game].Prio = Normal;   // человек вернул обычный сам
                p.Change("fps", false);
                bool kept = pc.Prio(game) == Normal && p.Now.Contains("поменяли во время игры, не трогал");
                p.Finish();
                check(kept && pc.Prio(game) == Normal, "Приоритет сменили во время игры, а потом профиль: чужой выбор не трогаем и так и пишем");
            }
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true);
                var p = new Play(pc, "quality", false, game);
                pc.Procs[game].Locked = true;
                p.Change("fps", false);
                bool said = pc.Prio(game) == Above && p.Now.Contains("Windows или античит не дали поменять");
                pc.Procs[game].Locked = false;
                p.Finish();
                check(said && pc.Prio(game) == Normal && p.End.Contains(AllBack), "Античит не дал поменять приоритет под новый профиль: так и пишем, а после игры он как был");
            }
            {
                var pc = new FakePc();
                var p = new Play(pc, "quality", false, pc.Add("game", window: true));
                pc.Active = Power.High;   // человек выбрал третью схему
                p.Change("balance", false);
                bool switched = pc.Active == Power.Balanced;
                p.Finish();
                check(switched && pc.Active == Power.High && p.End.Contains(AllBack), "Схему сменили во время игры, а потом профиль: после игры вернулась та, что выбрал человек");
            }
            {
                var pc = new FakePc();
                pc.Plans.Add(Own);
                pc.Active = Own;
                var p = new Play(pc, "quality", false, pc.Add("game", window: true));
                pc.PlanLocked = true;
                p.Change("balance", false);
                bool said = pc.Active == Power.Ultimate && p.Now.Contains("не удалось переключить");
                pc.PlanLocked = false;
                p.Finish();
                check(said && pc.Active == Own && p.End.Contains(AllBack), "Windows не переключил схему под новый профиль: так и пишем, а после игры она как была");
            }
            {
                var pc = new FakePc();
                int launcher = pc.Add("launcher"), game = pc.Add("game", window: true);
                var p = new Play(pc, "quality", false, launcher, game);
                pc.Put(launcher, "browser", Normal, true, false);   // лаунчер закрылся, его номер тут же занял браузер
                p.Change("fps", false, game);
                check(pc.Prio(game) == High && pc.Prio(launcher) == Normal, "Номер закрытого процесса игры заняла другая программа, и тут сменили профиль: её приоритет не тронут");
            }
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true);
                var p = new Play(pc, "quality", false, game).Finish().Change("fps", false);
                check(pc.Prio(game) == Normal && pc.Active == Power.Balanced, "Игра закончилась: смена профиля уже ничего не меняет");
            }

            // две игры сразу: профиль один, и он у той, в которую играют
            {
                var pc = new FakePc();
                int launcher = pc.Add("launcher", window: true), game = pc.Add("game", window: true);
                pc.Procs[launcher].Memory = 300;
                pc.Procs[game].Memory = 5000;
                GameInfo first = new GameInfo { Dir = @"C:\Games\First" }, second = new GameInfo { Dir = @"C:\Games\Second" };
                var running = new Dictionary<int, GameInfo> { { launcher, first }, { game, second } };
                var who = new WhoPlays();
                Func<int, bool> stays = n => Enumerable.Range(0, n).All(i => who.Pick(pc, running, first) == first);
                pc.Front = launcher;
                check(who.Pick(pc, running, null) == first, "Запущены две игры: профиль у той, чьё окно впереди");
                pc.Front = 0;
                check(who.Pick(pc, running, null) == second, "Впереди не игра: профиль у той, у которой самый тяжёлый процесс с окном");
                pc.Front = game;
                bool shortly = stays(9);
                pc.Front = 0;
                shortly &= stays(1);
                pc.Front = game;
                check(shortly && stays(9), "Другая игра впереди меньше полминуты подряд: профиль остаётся на месте");
                check(who.Pick(pc, running, first) == second, "Другая игра впереди полминуты подряд: профиль переходит к ней");
                pc.Front = 0;
                running.Remove(launcher);
                check(who.Pick(pc, running, first) == second, "Игру закрыли, а другая открыта: профиль сразу у другой");
                running.Clear();
                check(who.Pick(pc, running, second) == null, "Открытых игр нет: профиль ничей");
            }

            // конец игры: вернуть дали не всё; опоздавший процесс
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true), server = pc.Add("vrserver"), compositor = pc.Add("vrcompositor");
                var p = new Play(pc, "vr", true, game);
                pc.Procs[server].Locked = true;
                p.Finish();
                check(pc.Prio(server) == High && pc.Prio(compositor) == Normal && pc.Active == Power.Balanced && p.End.Contains(NotAll) && p.End.Contains("приоритет не вернулся у 1 "),
                      "Windows не дал вернуть приоритет: остальное вернулось, а программа пишет «Вернул не всё»");
            }
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true);
                var p = new Play(pc, "fps", false, game).Finish();
                int late = pc.Add("game", window: true);
                check(!p.S.Update(new[] { game, late }) && pc.Prio(late) == Normal && p.S.Finish().Count == 0, "Игра закончилась: опоздавший процесс уже не поднимаем");
            }

            // номер закрытого процесса Windows отдаёт другому
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true), helper = pc.Add("helper");
                var p = new Play(pc, "quality", false, game, helper);
                pc.Put(helper, "чужая программа", Above);
                p.Finish();
                check(pc.Prio(helper) == Above && pc.Prio(game) == Normal, "Номер закрытого процесса достался другому: чужой приоритет не трогаем");
            }

            // схема питания
            {
                var pc = new FakePc { Active = Power.Ultimate };
                var p = new Play(pc, "fps", false, pc.Add("game", window: true));
                check(pc.Switches == 0 && p.Said.Contains("уже такая, не менял"), "Нужная схема уже включена: не переключаем и так и пишем");
                p.Finish();
                check(pc.Switches == 0 && pc.Active == Power.Ultimate && p.End.Contains(AllBack), "Нужная схема уже включена: после игры не тронута");
            }
            {
                var pc = new FakePc();
                var p = new Play(pc, "quality", false, pc.Add("game", window: true));
                pc.Active = Power.High;   // человек выбрал третью схему
                p.Finish();
                check(pc.Active == Power.High && p.End.Contains(NotAll) && p.End.Contains("схему питания поменяли во время игры"), "Схему сменили во время игры: чужой выбор не трогаем и пишем об этом");
            }
            {
                var pc = new FakePc();
                var p = new Play(pc, "quality", false, pc.Add("game", window: true));
                pc.Active = Power.Balanced;   // прежнюю схему вернул сам человек
                p.Finish();
                check(pc.Active == Power.Balanced && p.End.Contains(AllBack), "Прежнюю схему вернул сам человек: всё как было, так и пишем");
            }
            {
                var pc = new FakePc();
                pc.Plans.Remove(Power.Ultimate);
                var p = new Play(pc, "quality", false, pc.Add("game", window: true));
                bool high = pc.Active == Power.High;
                p.Finish();
                check(high && pc.Active == Power.Balanced && p.End.Contains(AllBack), "Нет «Максимальной производительности»: берём «Высокую», после игры вернули");
            }
            {
                var pc = new FakePc();
                pc.Plans.Add(Own);
                var p = new Play(pc, "quality", false, Own, new[] { pc.Add("game", window: true) });
                bool own = pc.Active == Own;
                p.Finish();
                check(own && pc.Active == Power.Balanced && p.End.Contains(AllBack), "Схема из «Ускорения»: включена на время игры, после игры вернули прежнюю");
            }
            {
                var pc = new FakePc { PlanLocked = true };
                var p = new Play(pc, "quality", false, pc.Add("game", window: true));
                bool said = p.Said.Contains("не удалось переключить") && !p.Said.Contains("питание на максимуме");
                p.Finish();
                check(said && pc.Active == Power.Balanced && p.End.Contains(AllBack), "Windows не переключил схему: так и пишем, возвращать нечего");
            }
            {
                var pc = new FakePc();
                var p = new Play(pc, "quality", false, pc.Add("game", window: true));
                pc.PlanLocked = true;
                p.Finish();
                check(p.End.Contains(NotAll) && p.End.Contains("не удалось вернуть схему питания"), "Windows не вернул схему: программа пишет «Вернул не всё»");
            }
            {
                var pc = new FakePc();
                var p = new Play(pc, "quality", false, pc.Add("game", window: true));
                pc.Plans.Remove(Power.Balanced);
                p.Finish();
                check(p.End.Contains(NotAll) && p.End.Contains("не удалось вернуть схему питания"), "Прежнюю схему удалили во время игры: программа пишет «Вернул не всё»");
            }

            // человек сам включил режим работы или «Ускорение» прямо во время игры
            {
                var pc = new FakePc();
                var p = new Play(pc, "quality", false, pc.Add("game", window: true));
                check(p.S.UserPlan(pc.Active) == Power.Balanced && p.S.UserPlan(Power.High) == Power.High, "Идёт игра: выбором человека считается схема, которая была до неё, а не схема профиля");
                p.Finish();
                check(p.S.UserPlan(Power.Ultimate) == Power.Ultimate, "Игра закончилась: выбором человека снова считается включённая схема");
            }
            {
                var pc = new FakePc();
                var p = new Play(pc, "quality", false, pc.Add("game", window: true));
                pc.Active = Power.High;
                p.S.PlanTaken();
                p.Finish();
                check(pc.Active == Power.High && p.End.Contains(AllBack), "Режим работы включили во время игры: после неё остаётся его схема питания");
            }
            {
                var pc = new FakePc();
                var p = new Play(pc, "quality", false, pc.Add("game", window: true));
                p.S.PlanTaken();
                p.Finish();
                check(pc.Active == Power.Ultimate && p.End.Contains(AllBack), "Режиму работы нужна та же схема, что и профилю: после игры она остаётся");
            }
            {
                var pc = new FakePc();
                var p = new Play(pc, "quality", false, pc.Add("game", window: true));
                pc.Active = Power.High;
                p.S.PlanTaken();
                p.Change("balance", false);
                bool switched = pc.Active == Power.Balanced;
                p.Finish();
                check(switched && pc.Active == Power.High && p.End.Contains(AllBack), "Режим работы включили во время игры, а потом сменили профиль: после игры вернулась схема режима");
            }

            // программа закрылась посреди игры, при следующем запуске читает запись из profiles.json
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true), server = pc.Add("vrserver");
                new Play(pc, "vr", true, null, new[] { game }, Profiles.Remember);
                bool changed = pc.Prio(game) == Above && pc.Prio(server) == High && pc.Active == Power.Ultimate;
                Profiles.LoadSettings();
                Profiles.RecoverAfterCrash(pc);
                check(changed && pc.Prio(game) == Normal && pc.Prio(server) == Normal && pc.Active == Power.Balanced, "Программа закрылась посреди игры: при запуске приоритеты и схема вернулись");
                int switches = pc.Switches;
                pc.Active = Power.Ultimate;
                Profiles.LoadSettings();
                Profiles.RecoverAfterCrash(pc);
                check(pc.Switches == switches && pc.Active == Power.Ultimate, "Программа закрылась посреди игры: возвращает один раз");
            }
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true);
                new Play(pc, "quality", false, null, new[] { game }, Profiles.Remember);
                pc.Active = Power.High;                  // пока программы не было, человек выбрал другую схему,
                pc.Put(game, "чужая программа", Above);   // а номер процесса достался другому
                Profiles.LoadSettings();
                Profiles.RecoverAfterCrash(pc);
                check(pc.Active == Power.High && pc.Prio(game) == Above, "После сбоя чужую схему и чужой процесс не трогаем");
            }
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true);
                new Play(pc, "quality", false, null, new[] { game }, Profiles.Remember).Change("fps", false);
                bool changed = pc.Prio(game) == High && pc.Active == Power.Ultimate;
                Profiles.LoadSettings();
                Profiles.RecoverAfterCrash(pc);
                check(changed && pc.Prio(game) == Normal && pc.Active == Power.Balanced, "Новый профиль сменил только приоритет, и программа закрылась: при запуске он тоже вернулся");
            }
            {
                var pc = new FakePc { Active = Power.High };
                int game = pc.Add("game", window: true), server = pc.Add("vrserver");
                new Play(pc, "vr", true, null, new[] { game }, Profiles.Remember).Change("balance", true);
                bool changed = pc.Prio(game) == Above && pc.Prio(server) == High && pc.Active == Power.Balanced;
                Profiles.LoadSettings();
                Profiles.RecoverAfterCrash(pc);
                check(changed && pc.Prio(game) == Normal && pc.Prio(server) == Normal && pc.Active == Power.High, "Программа закрылась после смены профиля: при запуске приоритеты и схема вернулись");
            }
            {
                var pc = new FakePc();
                int game = pc.Add("game", window: true);
                pc.Procs[game].Start = 0;   // время запуска не прочиталось
                new Play(pc, "quality", false, null, new[] { game }, Profiles.Remember);
                Profiles.LoadSettings();
                Profiles.RecoverAfterCrash(pc);
                check(pc.Prio(game) == Above, "После сбоя процесс без времени запуска не трогаем: он может быть чужим");
            }
        }

        // Все сообщения о сеансе — на всех языках: без русских слов в английском и немецком
        static void Messages(Action<bool, string> check)
        {
            var bad = new List<string>();
            foreach (string code in new[] { "en", "de", "uk" })
            {
                Lang.UseForTest(code);
                var texts = new List<string>();
                foreach (string kind in new[] { "quality", "balance", "fps", "vr" })
                {
                    var pc = new FakePc { Active = Power.High };
                    var p = new Play(pc, kind, false, pc.Add("game", window: true));
                    texts.AddRange(Profiles.StartLines(p.S).Select(l => l[0]));
                }
                foreach (var pc in new[] { new FakePc { PlanLocked = true }, new FakePc { Active = Power.Ultimate } })
                    foreach (var prio in new[] { Normal, Above, Below })
                        texts.AddRange(Profiles.StartLines(new Play(pc, "fps", false, pc.Add("game", prio, true, prio == Normal)).S).Select(l => l[0]));
                var lost = new FakePc();
                texts.AddRange(Profiles.StartLines(new Play(lost, "fps", false, 7).S).Select(l => l[0]));
                foreach (string kind in new[] { "quality", "balance", "fps", "vr" })
                    foreach (var spoil in new Action<FakePc, int>[] { (a, b) => { }, (a, b) => a.PlanLocked = a.Procs[b].Locked = true, (a, b) => a.Procs[b].Prio = Normal })
                    {
                        var pc = new FakePc { Active = Power.High };
                        int game = pc.Add("game", window: true);
                        var p = new Play(pc, kind == "fps" ? "quality" : "fps", false, game);
                        spoil(pc, game);
                        texts.AddRange(Profiles.ChangeLines(p.Change(kind, false).S).Select(l => l[0]));
                    }
                texts.Add(Profiles.EndLine("X", "10", new List<string>(), true));
                texts.Add(Profiles.EndLine("X", "10", new List<string>(), false));
                texts.Add("«X» — 10 мин · профиль действовал до 23:15");
                texts.Add(Lang.F("Теперь ты играешь в «{0}»: профиль переходит к этой игре.", "X"));
                foreach (var spoil in new Action<FakePc, int>[] { (a, b) => a.PlanLocked = true, (a, b) => a.Active = Power.High, (a, b) => a.Procs[b].Locked = true })
                {
                    var pc = new FakePc();
                    int game = pc.Add("game", window: true);
                    var p = new Play(pc, "quality", false, game);
                    spoil(pc, game);
                    texts.Add(p.Finish().End);
                    texts.Add(Profiles.EndLine("X", "10", p.Problems, false));
                }
                foreach (string t in texts)
                {
                    string shown = Lang.T(t).Replace("Тест", "X");
                    // в украинском ищем буквы, которых в нём нет: ы, э, ъ, ё
                    if (Regex.IsMatch(shown, code == "uk" ? "[ыэъёЫЭЪЁ]" : "[а-яёА-ЯЁ]")) bad.Add(code + ": " + shown);
                }
            }
            Lang.UseForTest("ru");
            check(bad.Count == 0, "session messages are translated" + (bad.Count > 0 ? ": " + string.Join(" | ", bad.Distinct().Take(4)) : ""));
        }

        // Настоящий Windows: приоритет меняем только своему дочернему процессу, схему питания только читаем
        static void RealWindows(Action<bool, string> check)
        {
            var pc = new GameSystem();
            using (var child = Process.Start(new ProcessStartInfo(Util.SysPath("ping.exe"), "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
            {
                int pid = child.Id;
                try
                {
                    child.PriorityClass = Normal;
                    var s = new GameSession(Game("fps", false), new RealProcesses());   // процессы настоящие, а схема питания — выдуманная
                    s.Begin(new[] { pid }, null);
                    long start;
                    var during = pc.Read(pid, out start);
                    var problems = s.Finish();
                    var after = pc.Read(pid, out start);
                    check(during == High && after == Normal && start != 0 && problems.Count == 0 && s.Prio == "high", "real Windows: a child process is raised to high priority and put back");
                    check(pc.ByName("ping").Contains(pid) && pc.MainPid(new[] { pid }) == pid, "real Windows: a process is found by name and by number");
                }
                finally { try { child.Kill(); child.WaitForExit(5000); } catch { } }
                string gone;
                try { long st; pc.Read(pid, out st); gone = "читается"; } catch (ArgumentException) { gone = "закрыт"; } catch (InvalidOperationException) { gone = "закрыт"; }
                check(gone == "закрыт", "real Windows: a closed process is reported as closed, not as blocked");
            }
            int front = pc.FrontPid();
            check(front == 0 || Process.GetProcesses().Any(p => p.Id == front), "real Windows: the window in front belongs to a running process");
            string plan = pc.ActivePlan();
            check(plan != null && pc.PlanExists(plan) && !pc.PlanExists(Own) && !pc.SetPlan(Own) && pc.ActivePlan() == plan, "real Windows: a missing power plan is refused and the active one stays");
        }

        // Вся цепочка, как в жизни: программа сама замечает запущенную игру, ведёт сеанс, пишет сообщения и отчёт. Игры — свои дочерние
        // процессы, схема питания — выдуманная. С правами администратора не запускаем: замер FPS остановил бы замер в настоящей программе
        static void Watch(Action<bool, string> check, string dir)
        {
            if (Util.IsAdmin()) return;
            var games = new List<GameInfo>();
            foreach (string name in new[] { "Тест", "Вторая" })
            {
                string gameDir = Path.Combine(dir, "Fake Game " + games.Count);
                Directory.CreateDirectory(gameDir);
                File.Copy(Util.SysPath("ping.exe"), Path.Combine(gameDir, "game.exe"));
                games.Add(new GameInfo { Name = name, Dir = gameDir, Source = "Steam", Kind = "fps", Profile = "auto" });
            }
            var oldNotify = Profiles.Notify;
            var oldReport = Profiles.ReportReady;
            var oldComputer = Profiles.Computer;
            string oldLast = Profiles.LastSession;
            var said = new List<string>();
            var reports = new List<string>();
            var real = new GameSystem();
            var pc = new RealProcesses();
            var started = new List<Process>();
            Func<int, Process> run = i =>
            {
                var p = Process.Start(new ProcessStartInfo(Path.Combine(games[i].Dir, "game.exe"), "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
                started.Add(p);
                p.PriorityClass = Normal;
                return p;
            };
            Func<Process, ProcessPriorityClass> prio = p => { long start; return real.Read(p.Id, out start); };
            Action<Process> close = p => { p.Kill(); p.WaitForExit(5000); };
            Func<string, string, bool> idle = (inLast, inSaid) => Profiles.ActiveGameName == null && pc.ActivePlan() == Power.Balanced && said.Any(t => t.Contains(AllBack) && t.Contains(inSaid)) &&
                                                                  !said.Any(t => t.Contains(NotAll)) && Profiles.LastSession.Contains(inLast) && GameHistory.Last() != null && GameHistory.Last().Game == "Тест";
            try
            {
                Profiles.Notify = (t, k) => said.Add(t);
                Profiles.ReportReady = r => reports.Add(r.Game);
                Profiles.Computer = pc;
                Profiles.Closing = null;
                Profiles.AutoEnabled = true;
                var first = run(0);
                Profiles.Watch(games);
                Profiles.Tick();
                check(Profiles.ActiveGameName == "Тест" && prio(first) == High && pc.ActivePlan() == Power.Ultimate &&
                      said.Any(t => t.StartsWith("Запущена игра «Тест»")) && said.Contains("Приоритет игры: высокий."), "watching: a started game is noticed, raised and announced");
                int lines = said.Count;
                Profiles.Watch(games.Select(g => g.Copy()).ToList());   // «Найти игры заново» во время игры
                Profiles.Tick();
                check(Profiles.ActiveGameName == "Тест" && said.Count == lines, "watching: searching for games again does not end the session");

                games[0].Profile = "balance";   // так профиль меняет список в окне: в том же объекте
                Profiles.Watch(games);
                string kind = Profiles.ActiveKind;
                Profiles.Tick();
                check(kind == "fps" && Profiles.ActiveKind == "balance" && prio(first) == Above && pc.ActivePlan() == Power.Balanced && said.Contains("Профиль игры «Тест» теперь «Баланс».") &&
                      said.Contains("Приоритет игры: повышенный.") && !said.Any(t => t.Contains("закрыта")), "watching: a new profile chosen during the game works at once and is announced");
                lines = said.Count;
                Profiles.Tick();
                check(said.Count == lines, "watching: a new profile is announced once");

                games[0].Profile = "off";
                Profiles.Watch(games);
                Profiles.Tick();
                check(idle("профиль действовал до", "больше не действует") && prio(first) == Normal && !said.Any(t => t.Contains("закрыта")) && reports.Count == 0,
                      "watching: turning the profile off during the game puts everything back at once and does not say that the game was closed");

                // вторая игра: профиль переходит к ней, когда она впереди полминуты, и возвращается, когда её закрыли
                games[0].Profile = "auto";
                said.Clear();
                Profiles.Watch(games);
                Profiles.Tick();
                var second = run(1);
                pc.Front = second.Id;
                for (int i = 1; i < WhoPlays.Patience; i++) Profiles.Tick();
                bool stayed = Profiles.ActiveGameName == "Тест" && prio(second) == Normal;
                Profiles.Tick();
                check(stayed && Profiles.ActiveGameName == "Вторая" && prio(first) == Normal && prio(second) == High && pc.ActivePlan() == Power.Ultimate &&
                      said.Any(t => t.StartsWith("Теперь ты играешь в «Вторая»")) && !said.Any(t => t.Contains("закрыта")) && reports.Count == 0, "watching: with two games open the profile goes to the one being played");
                pc.Front = 0;
                close(second);
                Profiles.Tick();
                check(Profiles.ActiveGameName == "Тест" && prio(first) == High && reports.SequenceEqual(new[] { "Вторая" }) && said.Any(t => t.StartsWith("Игра «Вторая» закрыта")),
                      "watching: when that game closes, the profile goes back to the first one");

                // программу закрыли посреди игры: всё вернулось, и проверка, которая успела пройти до выхода, ничего не меняет
                Profiles.Shutdown();
                Profiles.Tick();
                check(idle("профиль действовал до", "больше не действует") && prio(first) == Normal, "watching: closing the program during a game puts everything back for good");

                Profiles.Closing = null;
                said.Clear();
                Profiles.Tick();
                bool again = Profiles.ActiveGameName == "Тест";
                close(first);
                Profiles.Tick();
                check(again && idle("закрыта в", "закрыта") && reports.Last() == "Тест", "watching: when the game closes, everything is back, the message says so and the report is saved");
            }
            finally
            {
                foreach (var p in started) { try { if (!p.HasExited) p.Kill(); } catch { } p.Dispose(); }
                Profiles.Shutdown();
                Profiles.Closing = null;
                Profiles.Watch(new List<GameInfo>());
                Profiles.Notify = oldNotify;
                Profiles.ReportReady = oldReport;
                Profiles.Computer = oldComputer;
                Profiles.LastSession = oldLast;
            }
        }

        internal class RealProcesses : GameSystem
        {
            string active = Power.Balanced;
            public int Front;
            public override int FrontPid() { return Front; }
            public override string ActivePlan() { return active; }
            public override bool PlanExists(string guid) { return true; }
            public override bool SetPlan(string guid) { active = guid; return true; }
        }

        // ---------- profiles.json

        static void Settings(Action<bool, string> check, string dir)
        {
            string file = Path.Combine(dir, "profiles.json");
            Action<object> write = o => File.WriteAllText(file, new JavaScriptSerializer().Serialize(o), new UTF8Encoding(false));
            string today = DateTime.Today.ToString("yyyy-MM-dd"), old = DateTime.Today.AddDays(-8).ToString("yyyy-MM-dd"), future = DateTime.Today.AddDays(3).ToString("yyyy-MM-dd");

            // Ответы прежних версий не берём: в «не VR» попадали и поиски, которые не успели закончиться, а в «VR» — обычные игры на Unreal
            write(new Dictionary<string, object> { { "VrCache", new Dictionary<string, object> { { @"C:\a", true }, { @"C:\b", false } } }, { "NotVr", new Dictionary<string, object> { { @"C:\c", today } } } });
            Profiles.LoadSettings();
            check(Profiles.VrKnown(@"C:\a") == null && Profiles.VrKnown(@"C:\b") == null && Profiles.VrKnown(@"C:\c") == false, "vr search: «VR» answers of older versions are checked again");
            write(new Dictionary<string, object> { { "VrRule", 1 }, { "VrCache", new Dictionary<string, object> { { @"C:\a", true } } } });
            Profiles.LoadSettings();
            check(Profiles.VrKnown(@"C:\a") == null, "vr search: ...and so are the answers of any other rule");
            write(new Dictionary<string, object> { { "VrRule", 2 },
                { "VrCache", new Dictionary<string, object> { { @"C:\a", true }, { @"C:\b", false } } },
                { "NotVr", new Dictionary<string, object> { { @"C:\c", today }, { @"C:\d", old }, { @"C:\e", future }, { @"C:\f", "мусор" } } } });
            Profiles.LoadSettings();
            check(Profiles.VrKnown(@"c:\A") == true && Profiles.VrKnown(@"C:\b") == null, "vr search: «VR» answers are kept, «not VR» without a date is checked again");
            check(Profiles.VrKnown(@"C:\c") == false && Profiles.VrKnown(@"C:\d") == null && Profiles.VrKnown(@"C:\e") == null && Profiles.VrKnown(@"C:\f") == null,
                  "vr search: «not VR» is trusted for a week");
            Profiles.SaveSettings();
            Profiles.LoadSettings();
            check(Profiles.VrKnown(@"C:\a") == true && Profiles.VrKnown(@"C:\c") == false, "vr search: answers survive a restart");

            string game = Path.Combine(dir, "game"), deep = Path.Combine(game, "Game_Data", "Plugins", "x86_64");
            Directory.CreateDirectory(deep);
            Directory.CreateDirectory(Path.Combine(game, "Content"));
            bool complete;
            bool found = Profiles.HasVrFiles(game, 3000, out complete);
            check(!found && complete, "vr search: a game without VR files is a definite «no»");
            found = Profiles.HasVrFiles(game, 0, out complete);
            check(!found && !complete, "vr search: out of time is not an answer");
            File.WriteAllText(Path.Combine(deep, "openvr_api.dll"), "x");
            check(Profiles.HasVrFiles(game, 3000, out complete) && complete, "vr search: finds openvr_api.dll in a nested folder");

            // запись о поднятых процессах: только то, что программа делает сама
            var pc = new FakePc();
            int victim = pc.Add("чужая программа");
            write(new Dictionary<string, object> { { "BoostedPids", new object[] {
                new Dictionary<string, object> { { "Pid", victim }, { "Start", pc.Procs[victim].Start }, { "Set", "Normal" }, { "Prior", "RealTime" } },
                new Dictionary<string, object> { { "Pid", "x" } }, 5 } },
                { "Games", new Dictionary<string, object> { { @"C:\Games\Test", "нет такого профиля" } } } });
            Profiles.LoadSettings();
            Profiles.RecoverAfterCrash(pc);
            check(pc.Prio(victim) == Normal, "crash record: forged entries are ignored");

            // файл, который не прочитался, не затираем: в нём выбор профилей
            string kept = "{\"AutoEnabled\":true,\"Games\":{\"C:\\\\g\":\"fps\"}}";
            File.WriteAllText(file, kept);
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) { Profiles.LoadSettings(); Profiles.SaveSettings(); }
            check(File.ReadAllText(file) == kept, "settings: a file that is busy at startup is not overwritten");
            Profiles.AutoEnabled = false;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) Profiles.LoadSettings();
            Profiles.SetChoice(@"C:\h", "vr");   // человек успел поменять профиль, а файл к этому времени отпустили
            Profiles.SaveSettings();
            string merged = File.ReadAllText(file);
            check(merged.Contains("\"fps\"") && merged.Contains("\"vr\"") && Profiles.AutoEnabled && !File.Exists(file + ".broken"), "settings: a file released before saving keeps the old choices and gets the new one");
            File.WriteAllText(file, kept);
            Profiles.AutoEnabled = false;
            var free = new System.Threading.Thread(delegate () { using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) System.Threading.Thread.Sleep(150); });
            free.Start();
            System.Threading.Thread.Sleep(50);
            Profiles.LoadSettings();
            free.Join();
            check(Profiles.AutoEnabled, "settings: a file that is busy for a moment is read a little later");
            File.WriteAllText(file, kept.Substring(0, 30));   // оборванный файл
            Profiles.LoadSettings();
            Profiles.SaveSettings();
            check(File.Exists(file + ".broken") && File.ReadAllText(file + ".broken") == kept.Substring(0, 30) && File.ReadAllText(file).Contains("\"VrCache\""), "settings: a damaged file is kept next to the new one");

            check(Profiles.SameGame(new GameInfo { Dir = @"C:\Games\Test" }, new GameInfo { Dir = @"c:\games\test" }) && !Profiles.SameGame(new GameInfo { Dir = @"C:\Games\Test" }, new GameInfo { Dir = @"C:\Games\Test2" }),
                  "game session: a refreshed game list keeps the running session");
            File.Delete(file);
        }

        // ---------- режим ноутбука

        // Выдуманный ноутбук: прошивка ASUS или Lenovo (или без неё) и режим питания Windows от сети и от батареи
        internal class FakeLaptop : LaptopDevice
        {
            public string Maker = "lenovo";
            public List<int> Screen = new List<int> { 60, 120, 165 };
            public int Hertz = 165;
            public bool Ac = true, Windows10, Broken;
            public int Mode = 3;   // 1 — тихий, 2 — баланс, 3 — турбо
            public string WinAc = Fast, WinDc = Balanced;
            public int Calls;
            public const string Quiet = "961cc777-2547-4f9d-8174-7d86181b8a7a", Balanced = "00000000-0000-0000-0000-000000000000", Fast = "ded574b5-45a0-4f42-8737-46345c09c238";

            public override bool IsLaptop { get { return true; } }
            public override string Via { get { return Maker; } }
            public override bool OnAc { get { return Ac; } }
            public override List<int> Rates() { return Screen; }
            public override int Hz() { return Hertz; }
            public override string SetHz(int hz) { if (!Screen.Contains(hz)) return "экран не поддерживает эту частоту"; Hertz = hz; return null; }
            public override int WindowsModeNow() { string m = Ac ? WinAc : WinDc; return m == Quiet ? 0 : m == Fast ? 2 : 1; }
            public override int Firmware() { return Maker == "lenovo" ? Mode : -1; }
            public override string SetFirmware(string key)
            {
                Calls++;
                if (Broken) return "прошивка ноутбука не отвечает";
                Mode = Array.IndexOf(Laptop.ModeKeys, key) + 1;
                return null;
            }
            public override string ApplyWindowsMode(int mode)
            {
                string m = mode == 0 ? Quiet : mode == 2 ? Fast : Balanced;
                if (Ac) WinAc = m; else WinDc = m;
                return null;
            }
            public override string WindowsMode(bool ac) { return Windows10 && ac != Ac ? null : ac ? WinAc : WinDc; }
            public override bool RestoreWindowsMode(bool ac, string mode)
            {
                if (Windows10 && ac != Ac) return false;
                if (ac) WinAc = mode; else WinDc = mode;
                return true;
            }
        }

        static void Laptops(Action<bool, string> check, string dir)
        {
            string file = Path.Combine(dir, "laptop.json");
            var said = new List<string>();
            Action<string, string> say = (t, k) => said.Add(k + ": " + t);
            Func<string, bool> heard = part => said.Any(x => x.Contains(part));
            // новый ноутбук и пустые настройки
            Func<FakeLaptop, FakeLaptop> plug = l => { try { File.Delete(file); } catch { } Laptop.Device = l; Laptop.Load(); said.Clear(); return l; };
            // «Вернуть как было» в отдельной копии программы: в памяти ничего нет, всё — из файла
            Action restore = delegate
            {
                Laptop.Mode = null; Laptop.FirmwareTouched = false; Laptop.FirmwareBefore = -1; Laptop.WindowsBeforeAc = Laptop.WindowsBeforeDc = null;
                said.Clear();
                Laptop.RestoreFirmware(say);
                Laptop.RestoreWindowsMode(say);
            };

            var lap = plug(new FakeLaptop());
            check(!Tuning.FileHasChanges(), "laptop: nothing to restore before the first change");
            restore();
            check(lap.Calls == 0 && said.Count == 0 && lap.Mode == 3 && lap.WinAc == FakeLaptop.Fast, "laptop: «restore» does not touch what the app never changed");

            Laptop.ApplyMode("quiet", true);
            Laptop.ApplyMode("balance", true);
            bool applied = lap.Mode == 2 && lap.WinAc == FakeLaptop.Balanced && Tuning.FileHasChanges();
            restore();
            check(applied && lap.Mode == 3 && lap.WinAc == FakeLaptop.Fast && heard("ok: Режим ноутбука: возвращён."), "laptop: Lenovo gets back its own mode and Windows mode after two changes, in a separate admin copy too");
            check(!File.Exists(file) && !Tuning.FileHasChanges(), "laptop: nothing is left to restore afterwards");

            lap = plug(new FakeLaptop { Maker = "asus", Mode = 1 });
            Laptop.ApplyMode("turbo", true);
            restore();
            check(lap.Mode == 2 && heard("note: ") && heard("неизвестно") && !heard("возвращён"), "laptop: ASUS does not report its old mode, so the app sets Balanced and says so");

            // от сети и от батареи Windows хранит режим раздельно
            lap = plug(new FakeLaptop { WinAc = FakeLaptop.Fast, WinDc = FakeLaptop.Balanced });
            lap.Ac = false; Laptop.ApplyMode("quiet", false);
            lap.Ac = true; Laptop.ApplyMode("quiet", false);
            applied = lap.WinAc == FakeLaptop.Quiet && lap.WinDc == FakeLaptop.Quiet;
            restore();
            check(applied && lap.WinAc == FakeLaptop.Fast && lap.WinDc == FakeLaptop.Balanced, "laptop: Windows modes for mains and battery come back separately");

            // Windows 10 меняет только режим того питания, от которого ноутбук работает сейчас
            lap = plug(new FakeLaptop { Maker = "windows", Windows10 = true });
            lap.Ac = false; Laptop.ApplyMode("quiet", true);
            lap.Ac = true; Laptop.ApplyMode("quiet", true);
            restore();
            bool hint = lap.WinAc == FakeLaptop.Fast && lap.WinDc == FakeLaptop.Quiet && heard("warn: ") && heard("Отключи зарядку") && Tuning.FileHasChanges();
            lap.Ac = false;
            restore();
            check(hint && lap.WinDc == FakeLaptop.Balanced && said.Count == 0 && !Tuning.FileHasChanges(), "laptop: on Windows 10 the other power source waits, with a hint what to do");

            // отказ прошивки: ничего не поменялось — и запоминать нечего
            lap = plug(new FakeLaptop { Ac = false, Mode = 2, WinDc = FakeLaptop.Balanced });
            string refused = Laptop.ApplyMode("turbo", true);
            check(refused != null && lap.Calls == 0 && lap.WinDc == FakeLaptop.Balanced && !Laptop.FirmwareTouched && !File.Exists(file), "laptop: Lenovo refuses Turbo on battery, nothing changes and nothing is remembered");
            lap = plug(new FakeLaptop { Broken = true });
            refused = Laptop.ApplyMode("quiet", true);
            check(refused != null && lap.WinAc == FakeLaptop.Fast && !File.Exists(file), "laptop: when the firmware refuses, the Windows mode stays too");
            lap = plug(new FakeLaptop());
            Laptop.ApplyMode("quiet", true);
            lap.Broken = true;
            restore();
            check(heard("warn: ") && Tuning.FileHasChanges(), "laptop: a failed restore is reported and can be repeated");

            // файл прежней версии: режим она меняла, но каким он был, не записала
            lap = plug(new FakeLaptop { Maker = "asus", Mode = 3 });
            File.WriteAllText(file, "{\"Mode\":\"turbo\",\"ChargeLimit\":80,\"Auto\":false}");
            bool offered = Tuning.FileHasChanges();
            restore();
            check(offered && lap.Mode == 2 && lap.WinAc == FakeLaptop.Balanced && Laptop.ChargeLimit == 80, "laptop: settings of an older version can be restored too, the charge limit stays");

            // «Вручную» поменяло режим Windows раньше ноутбука: прежним остаётся тот, что был до обоих
            lap = plug(new FakeLaptop { Maker = "asus", WinAc = FakeLaptop.Quiet });
            string scheme = Tuning.PlanScheme, overlay = Tuning.PlanOverlay;
            Tuning.PlanScheme = Power.Balanced; Tuning.PlanOverlay = FakeLaptop.Fast;
            Laptop.ApplyMode("balance", true);
            Tuning.PlanScheme = scheme; Tuning.PlanOverlay = overlay;
            restore();
            check(lap.WinAc == FakeLaptop.Fast, "laptop: the mode from before «Manual» is the one that comes back");

            // «Вручную» на ASUS — свои настройки поверх выбранного режима: в прошивку уходит только обычный режим
            lap = plug(new FakeLaptop { Maker = "asus" });
            Laptop.ApplyMode("turbo", true);
            Laptop.ApplyMode("manual", true);
            bool over = lap.Mode == 3 && lap.WinAc == FakeLaptop.Fast && Laptop.Mode == "manual";
            lap.Ac = false; Laptop.ApplyMode("quiet", false);
            bool quiet = lap.Mode == 1;
            lap.Ac = true; Laptop.Load(); Laptop.ApplyMode(Laptop.Mode, false);   // снова от сети, программа за это время перезапускалась
            check(over && quiet && lap.Mode == 3 && Laptop.Mode == "manual", "laptop: ASUS «Manual» keeps the mode chosen before it, also after battery and a restart");
            lap = plug(new FakeLaptop { Maker = "asus", Mode = 1 });
            Laptop.ApplyMode("manual", true);
            check(lap.Mode == 2 && AsusAcpi.ModeValue("manual", false) == 0, "laptop: ASUS «Manual» on its own is Balanced, no made-up number goes to the firmware");

            // удаление программы не оставляет её файл настроек
            plug(new FakeLaptop());
            Laptop.ApplyMode("quiet", true);
            Laptop.Uninstall();
            check(!File.Exists(file), "laptop: uninstall leaves no settings behind");
        }

        // ---------- обновление: сервер — на этом же компьютере

        static void Download(Action<bool, string> check, string dir)
        {
            byte[] body = Encoding.ASCII.GetBytes(new string('x', 200000));
            string hash;
            using (var sha = System.Security.Cryptography.SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(body)).Replace("-", "").ToLowerInvariant();
            string target = Path.Combine(dir, "GameOptimizer.new.exe");
            Func<string, string, int, string> attempt = delegate(string sha, string signature, int promised)
            {
                var server = new TcpListener(IPAddress.Loopback, 0);
                server.Start();
                var t = new System.Threading.Thread(delegate ()
                {
                    try
                    {
                        using (var c = server.AcceptTcpClient())
                        using (var s = c.GetStream())
                        {
                            s.Read(new byte[4096], 0, 4096);
                            byte[] headers = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: " + promised + "\r\nConnection: close\r\n\r\n");
                            s.Write(headers, 0, headers.Length);
                            s.Write(body, 0, body.Length);
                        }
                    }
                    catch { }
                });
                t.IsBackground = true;
                t.Start();
                try
                {
                    Updater.Download(new OnlineRelease { Version = "9.9", Sha256 = sha, Signature = signature, Url = "http://127.0.0.1:" + ((IPEndPoint)server.LocalEndpoint).Port + "/f" }, target, delegate { });
                    return "принят";
                }
                catch (Exception ex) { return ex.Message; }
                finally { server.Stop(); }
            };
            string fake = Convert.ToBase64String(new byte[384]);
            string wrongHash = attempt(new string('0', 64), fake, body.Length);
            check(wrongHash.Contains("контрольная сумма") && !File.Exists(target), "update: a damaged file is refused and deleted (" + wrongHash + ")");
            string wrongSign = attempt(hash, fake, body.Length);
            check(wrongSign.Contains("подпись разработчика") && !File.Exists(target), "update: a file without the developer's signature is refused and deleted (" + wrongSign + ")");
            string cut = attempt(hash, fake, body.Length * 2);
            check(cut != "принят" && !File.Exists(target), "update: a cut-off download is refused and deleted (" + cut + ")");
        }
    }
}
