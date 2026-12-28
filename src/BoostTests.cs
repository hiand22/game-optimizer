using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace VrOptimizer
{
    // Проверка «Ускорения ПК»: работает тот же код, что и в программе, но схемы питания, видеокарта и настройки Windows выдуманные.
    // В системе ничего не меняется, записи программы — во временной папке.
    static class BoostTests
    {
        const string Ours = "aaaaaaaa-1111-2222-3333-444444444444", Mine = "bbbbbbbb-1111-2222-3333-444444444444";
        static readonly string Usb = Power.Tweaks[0][1], Wifi = Power.Tweaks[1][1], Pci = Power.Tweaks[2][1];

        class FakeWindows : BoostDevice
        {
            public bool Rights = true, Wmi, Best;
            public string Active = Power.Balanced;
            public readonly Dictionary<string, string> Named = new Dictionary<string, string> { { Power.Balanced, "Сбалансированная" }, { Power.High, "Высокая производительность" } };
            public readonly Dictionary<string, int[]> Values = new Dictionary<string, int[]>();   // схема|настройка → от сети и от батареи
            public readonly HashSet<string> Absent = new HashSet<string>(), Stubborn = new HashSet<string>();
            public bool NoCopies, Locked, NoDelete, Dumb;   // Windows не создаёт схему, не переключает, не удаляет; не говорит, какая включена
            public int Opened, Made, Taken;
            public string Game;          // идёт игра с профилем: схема, которую до неё выбрал сам человек
            public Dictionary<string, int> Registry = new Dictionary<string, int>();
            public bool? InWindow;
            public GpuScheduler.State Gpu = GpuScheduler.State.On;

            public override bool Admin { get { return Rights; } }
            public override List<KeyValuePair<string, string>> Plans(bool activeOnly)
            {
                return Wmi && !(activeOnly && Dumb) ? Named.Where(p => !activeOnly || p.Key == Active).ToList() : new List<KeyValuePair<string, string>>();
            }
            public override bool BestMode() { return Best && Active == Power.Balanced; }
            public override void OpenPowerSettings() { Opened++; }
            public override string UserPlan(string now) { return Game ?? now; }
            public override void PlanTaken() { Taken++; Game = null; }
            public override int? Int(string path, string name) { int v; return Registry.TryGetValue(name, out v) ? v : (int?)null; }
            public override bool? Windowed() { return InWindow; }
            public override GpuScheduler.State Scheduler() { return Gpu; }

            int[] Of(string plan, string setting)
            {
                int[] v;
                if (!Values.TryGetValue(plan + "|" + setting, out v)) Values[plan + "|" + setting] = v = new[] { 1, 1 };
                return v;
            }

            // Отвечает так же, как настоящая powercfg: и словами на языке Windows, и числами
            public override string PowerCfg(string args)
            {
                var a = Regex.Matches(args, "\"[^\"]*\"|\\S+").Cast<Match>().Select(m => m.Value.Trim('"')).ToList();
                Func<string, string> name = g => Wmi ? new string('?', Named[g].Length) : Named[g];
                switch (a[0])
                {
                    case "/getactivescheme": return Dumb ? "" : "GUID схемы питания: " + Active + "  (" + name(Active) + ")";
                    case "/list": return "Существующие схемы управления питанием (* активные)\r\n-----\r\n" + string.Join("\r\n", Named.Select(p => "GUID схемы питания: " + p.Key + "  (" + name(p.Key) + ")" + (p.Key == Active ? " *" : "")));
                    case "/duplicatescheme":
                        if (NoCopies || !Named.ContainsKey(a[1])) return "Указанная схема управления питанием не существует.";
                        string made = Made++ == 0 ? Ours : Guid.NewGuid().ToString();
                        Named[made] = Named[a[1]];
                        return "GUID схемы питания: " + made + "  (" + name(made) + ")";
                    case "/changename": Named[a[1]] = a[2]; return "";
                    case "/setacvalueindex":
                    case "/setdcvalueindex":
                        if (!Absent.Contains(a[3]) && !Stubborn.Contains(a[3])) Of(a[1], a[3])[a[0] == "/setacvalueindex" ? 0 : 1] = int.Parse(a[4]);
                        return "";
                    case "/setactive": if (!Locked && Named.ContainsKey(a[1])) Active = a[1]; return "";
                    case "/delete": if (!NoDelete && a[1] != Active) Named.Remove(a[1]); return "";
                    case "/query":
                        if (Absent.Contains(a[3])) return "Недопустимые параметры — попробуйте \"/?\", чтобы вывести справку";
                        var v = Of(Active, a[3]);
                        return "    Текущий индекс настройки питания от сети: 0x" + v[0].ToString("x8") + "\r\n    Текущий индекс настройки питания от батарей: 0x" + v[1].ToString("x8") + "\r\n";
                }
                throw new InvalidOperationException("powercfg " + args);
            }
        }

        class Desk : LaptopDevice { public override bool IsLaptop { get { return false; } } public override bool OnAc { get { return true; } } }

        static readonly List<string> said = new List<string>();
        static bool Heard(string kind, string part) { return said.Any(s => s.StartsWith(kind + ": ", StringComparison.Ordinal) && s.Contains(part)); }
        static int Count(string kind) { return said.Count(s => s.StartsWith(kind + ": ", StringComparison.Ordinal)); }
        static string All { get { return string.Join(" | ", said); } }

        public static void Run(Action<bool, string> check)
        {
            string oldDir = Backup.OverrideDir, oldLang = Lang.Code, oldPretend = Laptop.Pretend;
            var oldDevice = BoostState.Device;
            var oldLaptop = Laptop.Device;
            var oldPc = Profiles.Computer;
            var oldSink = Log.ThreadSink;
            string dir = Path.Combine(Path.GetTempPath(), "go-boost-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Backup.OverrideDir = dir;
                Laptop.Pretend = null;
                Laptop.Device = new Desk();
                Lang.UseForTest("ru");
                Log.ThreadSink = (t, k) => said.Add(k + ": " + t);
                Plan(check, dir);
                Back(check, dir);
                Now(check);
                Advice(check);
                Ends(check);
                Vr(check);
                Files(check, dir);
            }
            catch (Exception ex) { check(false, "boost tests: EXCEPTION " + ex); }
            finally
            {
                Log.ThreadSink = oldSink;
                BoostState.Device = oldDevice;
                Laptop.Device = oldLaptop;
                Laptop.Pretend = oldPretend;
                Profiles.Computer = oldPc;
                Backup.OverrideDir = oldDir;
                Lang.UseForTest(oldLang);
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        static FakeWindows Fresh(string dir)
        {
            try { Directory.Delete(dir, true); } catch { }
            Directory.CreateDirectory(dir);
            said.Clear();
            var w = new FakeWindows();
            BoostState.Device = w;
            return w;
        }

        static void Boost() { said.Clear(); Actions.Optimize(true, false, false, false); }
        static void Undo() { said.Clear(); Actions.Restore(new List<string> { "power" }); }

        // «Питание на максимум»
        static void Plan(Action<bool, string> check, string dir)
        {
            foreach (bool wmi in new[] { false, true })
            {
                var w = Fresh(dir);
                w.Wmi = wmi;
                w.Named[Power.Ultimate] = "Максимальная производительность";
                Boost();
                var b = Backup.Load();
                check(w.Active == Ours && w.Named[Ours] == "Игровой оптимизатор" && b.PowerPlanNew == Ours && b.PowerPlanOld == Power.Balanced && Count("ok") == 4 && Heard("head", "Готово!") && Count("warn") + Count("bad") == 0 &&
                      new[] { Usb, Wifi, Pci }.All(s => w.Values[Ours + "|" + s].Sum() == 0), "boost: own power plan is created, on, and saves nothing on USB, Wi-Fi and PCIe" + (wmi ? " (WMI)" : "") + " — " + All);
                Boost();
                check(w.Active == Ours && w.Made == 1 && w.Named.Count(p => Power.IsOwnName(p.Value)) == 1 && Backup.Load().PowerPlanOld == Power.Balanced, "boost: the second time no extra plan appears and the previous plan is still remembered");
                string g, n;
                Power.GetActive(out g, out n);
                check(g == Ours && n == "Игровой оптимизатор" && Power.AllPlans().Any(p => p.Key == Power.Balanced && p.Value == "Сбалансированная") && Power.OwnPlans().Single() == Ours, "power plans: names are read without damage — " + n);
                w.Active = Power.High;
                Boost();
                check(w.Active == Ours && Backup.Load().PowerPlanOld == Power.Balanced, "boost: after switching plans by hand «Restore» still leads to the very first one");
            }

            // настройки нет (компьютер без Wi-Fi) — это не ошибка; Windows не приняла значение — ошибка
            var x = Fresh(dir);
            x.Absent.Add(Wifi);
            Boost();
            check(Heard("dim", "Wi-Fi: такой настройки питания на этом компьютере нет") && !Heard("warn", "Wi-Fi") && Heard("head", "Готово!"), "boost: a PC without Wi-Fi gets no warning about its power saving — " + All);
            x = Fresh(dir);
            x.Stubborn.Add(Pci);
            Boost();
            check(Heard("warn", "PCI Express: экономия энергии не выключилась") && !Heard("ok", "PCI Express") && Heard("head", "Готово, но не всё получилось") && !said.Contains("head: Готово!"), "boost: a value Windows didn't accept is not called done — " + All);

            // схема не создаётся
            x = Fresh(dir);
            x.NoCopies = true;
            Boost();
            check(x.Active == Power.Balanced && x.Opened == 1 && Heard("warn", "Windows не дал создать схему питания") && Heard("head", "Не получилось") && Count("tip") == 0 && Backup.Load().PowerPlanNew == null, "boost: when Windows can't create a plan, its own settings open and nothing is called done — " + All);
            x = Fresh(dir);
            x.NoCopies = true; x.Rights = false;
            Boost();
            check(x.Opened == 0 && Heard("bad", "нужны права администратора") && Heard("head", "Не получилось"), "boost: without administrator rights it says so — " + All);
            x = Fresh(dir);
            x.Locked = true;
            Boost();
            check(!Heard("ok", "Схема") && Heard("warn", "Схема питания создана, но Windows её не включила") && x.Opened == 1 && Heard("head", "Не получилось"), "boost: a plan that didn't switch on is not called active — " + All);

            // ноутбук — это ноутбук, а не «есть батарея»: её показывает и бесперебойник обычного ПК
            x = Fresh(dir);
            Boost();
            bool desk = !Heard("tip", "Ноутбук");
            Laptop.Device = new SessionTests.FakeLaptop();
            x = Fresh(dir);
            Boost();
            check(desk && Heard("tip", "Ноутбук: играй с подключённой зарядкой"), "boost: the charger advice is for laptops only");
            Laptop.Device = new Desk();

            // идёт игра: включена схема профиля, а прежняя — та, что была до игры
            x = Fresh(dir);
            x.Named[Mine] = "Моя схема"; x.Active = Power.High; x.Game = Mine;
            Boost();
            check(Backup.Load().PowerPlanOld == Mine && x.Taken == 1 && x.Active == Ours, "boost during a game: the plan to go back to is the person's own, not the game profile's");
            x = Fresh(dir);
            x.Locked = true; x.Active = Power.High; x.Game = Mine;
            Boost();
            check(x.Taken == 0, "boost during a game: a plan that didn't switch on is not taken for the person's choice");
        }

        // «Вернуть как было» — питание
        static void Back(Action<bool, string> check, string dir)
        {
            Func<FakeWindows> boosted = delegate
            {
                var w = Fresh(dir);
                w.Named[Mine] = "Моя схема"; w.Active = Mine;
                Boost();
                return w;
            };
            var x = boosted();
            Undo();
            check(x.Active == Mine && !x.Named.ContainsKey(Ours) && Backup.Load().PowerPlanNew == null && Heard("ok", "Схема питания возвращена") && Heard("ok", "Всё вернулось как было") && Count("warn") == 0, "power plan: back to the previous one, ours is deleted — " + All);

            x = boosted();
            x.Active = Power.High;   // человек уже сам переключил схему
            Undo();
            check(x.Active == Power.High && !x.Named.ContainsKey(Ours) && Heard("ok", "Включена другая схема питания — её не трогал"), "power plan: one the person chose after us stays on — " + All);

            // Windows не переключила: ничего не забываем, со второго раза выходит
            x = boosted();
            x.Locked = true;
            Undo();
            bool kept = !Heard("tip", "Оставлено") && x.Active == Ours && x.Named.ContainsKey(Ours) && Backup.Load().PowerPlanNew == Ours && Heard("warn", "Windows не вернула прежнюю схему питания") && Count("ok") == 0;
            string first = All;
            x.Locked = false;
            Undo();
            check(kept && x.Active == Mine && Backup.Load().PowerPlanNew == null && Heard("ok", "Схема питания возвращена"), "power plan: a failed return is reported and can be repeated — " + first);

            x = boosted();
            x.NoDelete = true;
            Undo();
            check(x.Active == Mine && Heard("warn", "удалить не дала") && Backup.Load().PowerPlanNew == Ours && !Heard("ok", "Всё вернулось"), "power plan: ours that couldn't be deleted is not called deleted — " + All);

            x = boosted();
            x.Dumb = true;           // Windows не говорит, какая схема включена: удалять наугад нельзя
            Undo();
            check(x.Named.ContainsKey(Ours) && Count("ok") == 0 && Backup.Load().PowerPlanNew == Ours, "power plan: nothing is deleted while the active plan is unknown — " + All);

            // идёт игра: профиль включил нашу схему, а до игры была своя у человека
            x = boosted();
            x.Active = Ours; x.Game = Power.Balanced; x.Taken = 0;
            Undo();
            check(x.Active == Power.Balanced && x.Taken == 1 && !x.Named.ContainsKey(Ours), "restore during a game: back to the plan the person had before the game — " + x.Named[x.Active]);

            // вернули не всё — «всё как было» не пишем
            x = boosted();
            var b = Backup.Load();
            b.SetReg(Backup.TestKey, "Boost", 1, Microsoft.Win32.RegistryValueKind.DWord, "gamemode", "");
            b.Save();
            Undo();
            check(Heard("tip", "Оставлено ускоренным: ") && !Heard("ok", "Всё вернулось"), "restore: what stays changed is named — " + All);
            try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(Backup.TestKey.Substring(@"HKCU:\".Length), false); } catch { }
        }

        // «Как сейчас»: по самой Windows
        static void Now(Action<bool, string> check)
        {
            var w = new FakeWindows { Gpu = GpuScheduler.State.Off };
            BoostState.Device = w;
            var none = new Backup();
            Func<BoostState> now = () => BoostState.Read(none);
            var s = now();
            bool all;
            check(s.GameMode && s.Recording && !s.Background && s.Windowed == null && !s.PowerMax && s.PowerNow() == "Сейчас: схема «Сбалансированная»." && s.GameModeNow() == "Сейчас включено." &&
                  s.RecordingNow() == "Сейчас запись включается только вручную." && s.WindowedNow() == "Сейчас не выбрано: решает Windows." && s.HagsNow() == "Сейчас выключено.", "boost now: an untouched Windows — " + s.PowerNow());
            check(s.Summary(false, out all) == "Ещё не включено: питание на максимум" && !all && s.Summary(true, out all) == "Включено: игровой режим" && all, "boost tile: Game Mode that Windows keeps on is not listed as missing, and game profiles count as power — " + s.Summary(false, out all));

            w.Best = true;
            check(now().BestMode && now().PowerNow() == "Сейчас: схема «Сбалансированная», режим «Оптимальная производительность»." && !now().PowerMax, "boost now: «Best performance» over the balanced plan");
            w.Active = Power.High;
            check(now().PowerMax && !now().BestMode && now().PowerNow() == "Сейчас: схема «Высокая производительность» — на максимум.", "boost now: a maximum plan the person turned on without the app counts");
            w.Named[Mine] = "Turbo"; w.Active = Mine;
            check(!now().PowerMax && BoostState.Read(new Backup { PowerPlanNew = Mine }).PowerMax, "boost now: our plan is known even under another name");
            w.Active = Power.High; w.Game = Power.Balanced;
            check(!now().PowerMax && now().Plan == "Сбалансированная" && !now().BestMode, "boost now: during a game it's the person's plan, not the profile's");
            w.Game = null; w.Dumb = true;
            s = now();
            check(s.Plan == null && s.PowerNow() == "" && s.Summary(false, out all) == "Включено: игровой режим", "boost now: an unknown plan is not reported as missing");
            w.Dumb = false; w.Active = Power.Balanced; w.Best = false;

            w.Registry["AutoGameModeEnabled"] = 0;
            check(!now().GameMode && now().GameModeNow() == "Сейчас выключено." && now().Summary(true, out all) == "Ещё не включено: игровой режим", "boost now: Game Mode turned off");
            w.Registry["AutoGameModeEnabled"] = 1;
            w.Registry["HistoricalCaptureEnabled"] = 1;
            s = now();
            check(s.Background && s.RecordingNow() == "Сейчас Windows записывает игры в фоне." && s.Summary(true, out all) == "Windows записывает игры в фоне" && !all, "boost now: background recording — " + s.Summary(true, out all));
            foreach (var off in new[] { "GameDVR_Enabled", "AppCaptureEnabled" })
            {
                w.Registry[off] = 0;
                s = now();
                check(!s.Recording && !s.Background && s.RecordingNow() == "Сейчас запись выключена." && s.Summary(true, out all) == "Включено: игровой режим, запись Xbox выключена", "boost now: recording is off (" + off + ")");
                w.Registry.Remove(off);
            }

            w.InWindow = true; w.Gpu = GpuScheduler.State.On; w.Active = Power.High; w.Registry["AppCaptureEnabled"] = 0;
            s = now();
            check(s.Summary(false, out all) == "Включено: питание на максимум, игровой режим, запись Xbox выключена, игры в окне, аппаратное планирование" && all, "boost tile: everything on — " + s.Summary(false, out all));
            bool g = true, d = true, i = true, h = true;
            s.Leave(ref g, ref d, ref i, ref h);
            check(!g && !d && !i && !h, "boost: what is already on is not changed again");
            w.Registry["HwSchMode"] = 1;
            h = true;
            now().Leave(ref g, ref d, ref i, ref h);
            i = true;
            w.InWindow = null;
            now().Leave(ref g, ref d, ref i, ref h);
            check(i, "boost: a windowed-games switch nobody has chosen gets turned on");
            check(h && now().HagsNow() == "Сейчас включено, после перезагрузки выключится.", "boost: GPU scheduling that is about to turn off can be turned on");
            w.Registry.Clear(); w.InWindow = false; w.Gpu = GpuScheduler.State.Off;
            w.Registry["AutoGameModeEnabled"] = 0; w.Registry["HwSchMode"] = 2;
            g = d = i = h = true;
            now().Leave(ref g, ref d, ref i, ref h);
            check(g && d && i && h && now().WindowedNow() == "Сейчас выключено." && now().HagsNow() == "Сейчас выключено, после перезагрузки включится.", "boost: what is off gets changed");

            check(GpuScheduler.Of(new List<uint>()) == GpuScheduler.State.Unknown && GpuScheduler.Of(new List<uint> { 0, 0 }) == GpuScheduler.State.None && GpuScheduler.Of(new List<uint> { 0, 1 }) == GpuScheduler.State.Off &&
                  GpuScheduler.Of(new List<uint> { 1, 3, 0 }) == GpuScheduler.State.On && GpuScheduler.Of(new List<uint> { 2 }) == GpuScheduler.State.None, "GPU scheduling: answers of several cards");
            w.Gpu = GpuScheduler.State.Unknown; w.Registry.Clear();
            check(now().HagsNow() == "", "GPU scheduling: when Windows doesn't answer, nothing is claimed");
            var real = GpuScheduler.Read();
            check(real == GpuScheduler.Read(), "GPU scheduling: this computer answers " + real);

            // менять нечего или нельзя — в реестр не пишем
            foreach (var st in new[] { GpuScheduler.State.On, GpuScheduler.State.None })
            {
                w.Gpu = st;
                said.Clear();
                Actions.Optimize(false, false, false, false, true);
                check(!Backup.Load().Groups().Contains("hags") && (st == GpuScheduler.State.On ? Heard("ok", "уже включено") && Heard("head", "Готово!") : Heard("warn", "этого не умеют") && Heard("head", "Не получилось")), "GPU scheduling " + st + ": nothing is written — " + All);
            }
        }

        // Советы и проверка компьютера
        static void Advice(Action<bool, string> check)
        {
            Func<bool, bool, bool, string> tip = delegate(bool power, bool mode, bool byGames)
            {
                said.Clear();
                GameReady.Advice(new BoostState { Plan = "x", PowerMax = power, GameMode = mode }, byGames);
                return All;
            };
            check(tip(true, true, false) == "" && tip(false, true, true) == "" && tip(false, true, false) == "tip: Включи «Ускорение»: питание на максимум." && tip(true, false, false) == "tip: Включи «Ускорение»: игровой режим Windows." &&
                  tip(false, false, true) == "tip: Включи «Ускорение»: игровой режим Windows." && tip(false, false, false) == "tip: Включи «Ускорение»: питание на максимум и игровой режим Windows.", "ready to play: advises only what is really off");
            said.Clear();
            GameReady.Advice(new BoostState { GameMode = true }, false);
            check(said.Count == 0, "ready to play: an unknown power plan gives no advice — " + All);

            var w = new FakeWindows();
            BoostState.Device = w;
            Action<BoostState> look = delegate(BoostState s) { said.Clear(); Checks.PowerSection(s); Checks.WindowsSection(s); };
            look(new BoostState { Plan = "Сбалансированная", GameMode = true, Recording = true });
            check(Heard("warn", "Схема питания «Сбалансированная» — Windows экономит энергию") && Heard("warn", "Экономия энергии USB включена") && Heard("ok", "в фоне записи нет") && Heard("ok", "Игровой режим Windows включён") && Count("warn") == 2 && !said.Any(s => s.Contains("Ноутбук")), "PC check: recording only by the button is not a problem, and a PC is not a laptop — " + All);
            look(new BoostState { Plan = "Сбалансированная", BestMode = true, Recording = true, Background = true });
            check(Heard("tip", "с режимом «Оптимальная производительность»") && Heard("warn", "записывает игру в фоне") && Heard("warn", "Игровой режим Windows выключен"), "PC check: background recording and Game Mode off are named — " + All);
            w.Absent.Add(Usb);
            look(new BoostState { Plan = "Своя", PowerMax = true, GameMode = true });
            check(Heard("ok", "Схема питания «Своя» — работает на максимум") && Heard("ok", "Запись игр Xbox Game Bar выключена") && Count("warn") + Count("bad") == 0 && !Heard("ok", "USB"), "PC check: nothing to complain about — " + All);
            look(new BoostState { GameMode = true });
            check(!Heard("warn", "Схема питания"), "PC check: an unknown power plan is not called slow");
        }

        // Чем кончилось: «Готово!», «не всё», «не получилось», «менять нечего»
        static void Ends(Action<bool, string> check)
        {
            Func<string[], string> end = delegate(string[] lines)
            {
                said.Clear();
                var begin = Log.Begin();
                foreach (var l in lines) Log.Line("x", l);
                bool any = Log.Finish(begin);
                return said.Last().Substring(6) + (any ? "+" : "-");
            };
            check(end(new[] { "ok", "tip" }) == "Готово!+" && end(new[] { "ok", "warn" }) == "Готово, но не всё получилось+" && end(new[] { "ok", "bad", "ok" }) == "Готово, но не всё получилось+" &&
                  end(new[] { "bad" }) == "Не получилось-" && end(new[] { "dim" }) == "Менять нечего-", "the last line tells how it really went");
            // проверка компьютера идёт в фоне в то же время: её замечания — не ошибки кнопки
            said.Clear();
            var b2 = Log.Begin();
            var t = new System.Threading.Thread(delegate() { Log.ThreadSink = delegate { }; Log.Warn("x"); Log.Bad("x"); });
            t.Start(); t.Join();
            Log.Ok("x");
            Log.Finish(b2);
            check(said.Last() == "head: Готово!", "warnings of the background PC check don't count — " + said.Last());

            // освобождение памяти: служба без прав администратора
            BoostState.Device = new FakeWindows { Rights = false };
            said.Clear();
            Memory.Free(new List<MemItem> { new MemItem { Kind = "svc", Group = "svc:x", Name = "x", Title = "Служба: x", MB = 100 } });
            check(Heard("bad", "нужны права администратора") && Heard("head", "Не получилось") && Count("ok") + Count("tip") == 0, "free memory: a service that couldn't be stopped is not called stopped — " + All);
            BoostState.Device = new FakeWindows();
            said.Clear();
            Memory.Free(new List<MemItem> { new MemItem { Kind = "svc", Group = "svc:x", Name = "x", Title = "Служба: x", MB = 100 } });   // служб внутри нет — в системе ничего не меняется
            check(Heard("ok", "остановлена") && Heard("ok", "Это примерно 100 МБ") && Heard("tip", "Службы уже остановлены.") && !Heard("tip", "автозагрузк") && Heard("tip", "не удалены"), "free memory: a stopped service — " + All);
            said.Clear();
            Memory.Freed(new List<string> { "copilot" }, 0);
            check(!Heard("tip", "не удалены") && !Heard("tip", "Службы") && Heard("tip", "Вернуть"), "free memory: after removing Copilot it doesn't say that nothing was removed — " + All);
            said.Clear();
            Memory.Freed(new List<string> { "run", "store" }, 50);
            check(Heard("tip", "со следующего включения") && !Heard("tip", "Службы"), "free memory: startup apps are freed after a restart — " + All);
        }

        // «Высокий приоритет для VR»
        static void Vr(Action<bool, string> check)
        {
            var pc = new SessionTests.FakePc();
            Profiles.Computer = pc;
            var none = new List<AppUsage>();
            said.Clear();
            Actions.GamePrep(none);
            check(Heard("tip", "VR-программы не запущены") && !Heard("ok", "Высокий приоритет"), "VR priority: nothing is running");
            int a = pc.Add("vrserver"), b = pc.Add("vrcompositor", ProcessPriorityClass.RealTime);
            said.Clear();
            Actions.GamePrep(none);
            check(pc.Prio(a) == ProcessPriorityClass.High && pc.Prio(b) == ProcessPriorityClass.RealTime && Heard("ok", "Высокий приоритет у VR: vrserver, vrcompositor") && !Heard("tip", "не запущены"), "VR priority: raised, and a higher one is left alone — " + All);
            pc = new SessionTests.FakePc();
            Profiles.Computer = pc;
            BoostState.Device = new FakeWindows { Rights = false };
            pc.Add("OVRServer_x64", ProcessPriorityClass.Normal, false, true);
            said.Clear();
            Actions.GamePrep(none);
            check(Heard("warn", "Windows не дала поднять приоритет: OVRServer_x64. Запусти программу с правами администратора") && !Heard("tip", "не запущены") && !Heard("ok", "Высокий приоритет"), "VR priority: a refusal is not «not running» — " + All);
        }

        // Временные файлы: распакованный только что файл хранит старую дату из архива
        static void Files(Action<bool, string> check, string dir)
        {
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "setup.tmp");
            File.WriteAllText(file, "x");
            File.SetLastWriteTime(file, DateTime.Now.AddYears(-5));
            bool fresh = Cleanup.Old(new FileInfo(file), true);
            File.SetCreationTime(file, DateTime.Now.AddDays(-3));
            bool old = Cleanup.Old(new FileInfo(file), true);
            File.SetLastWriteTime(file, DateTime.Now);
            check(!fresh && old && !Cleanup.Old(new FileInfo(file), true) && Cleanup.Old(new FileInfo(file), false), "temporary files: one unpacked just now is kept even if its date is old");

            // Пустые папки — по тому же правилу: установщик создал папку и вот-вот положит в неё файлы
            string temp = Path.Combine(dir, "temp");
            Func<string, string> make = name =>
            {
                string d = Path.Combine(temp, name);
                Directory.CreateDirectory(d);
                return d;
            };
            string now = make("installer"), used = make("used"), empty = make("empty"), full = make("full"), inner = make(@"full\inner");
            string stale = Path.Combine(inner, "stale.tmp"), kept = Path.Combine(now, "deep");
            Directory.CreateDirectory(kept);
            File.WriteAllText(stale, "x");
            var past = DateTime.Now.AddDays(-9);
            File.SetCreationTime(stale, past);
            File.SetLastWriteTime(stale, past);
            foreach (var d in new[] { inner, full, empty }) { Directory.SetCreationTime(d, past); Directory.SetLastWriteTime(d, past); }
            Directory.SetCreationTime(used, past);   // папка давняя, но сегодня в ней что-то меняли
            var item = new CleanItem { Key = "temp", Title = "test", OnlyOld = true };
            item.Dirs.Add(temp);
            int failed;
            long freed = Cleanup.Clean(item, out failed);
            check(freed == 1 && failed == 0 && Directory.Exists(kept) && Directory.Exists(used) && !Directory.Exists(empty) && !Directory.Exists(full),
                  "temporary files: an empty folder made or used just now is kept, old empty ones go (" + string.Join(", ", Directory.GetDirectories(temp).Select(Path.GetFileName)) + ")");
            item.OnlyOld = false;
            Cleanup.Clean(item, out failed);
            check(Directory.Exists(temp) && !Directory.EnumerateFileSystemEntries(temp).Any(), "shader cache: empty folders go whatever their age, the cache folder itself stays");
        }
    }
}
