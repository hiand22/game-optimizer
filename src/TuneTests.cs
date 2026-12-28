using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VrOptimizer
{
    // Проверка «Разгона и охлаждения» и «Ноутбука»: работает тот же код, что и в программе, но драйвер видеокарты,
    // схемы питания и ноутбук выдуманные. В системе ничего не меняется, настройки — во временной папке.
    static class TuneTests
    {
        const string Saver = "a1841308-3541-4fab-bc81-f71556f20b4a", Mine = "11111111-2222-3333-4444-555555555555";
        const string Calm = "00000000-0000-0000-0000-000000000000", Fast = "ded574b5-45a0-4f42-8737-46345c09c238";

        class FakeTune : TuneDevice
        {
            public bool Rights = true, NoCard, Silent;
            // разгон: что стоит, до скольки драйвер даёт поднять, что он не принимает и что тут же ставит другая программа
            public double Core, Mem, CoreTop = 1000, MemTop = 6000, Round = 1;
            public string CoreRefuses, MemRefuses;
            public bool Deaf;
            public double? Other;
            public int Writes;
            // мощность и вентиляторы
            public int Watts = 250, Lowest = 175, Highest = 300, Factory = 250, PowerCalls;
            public int Fans = 2, Speed = -1, FanCalls;   // Speed: -1 — автоматика карты
            public bool FansRefuse, FansUnknown;
            // питание Windows
            public string Plan = Power.Balanced, Over = Calm;
            public List<string> Plans = new List<string> { Power.Balanced, Power.High, Saver, Mine };
            public bool OverRefuses;
            public string Game;                          // идёт игра с профилем: схема, которая вернётся после неё
            public int Taken;
            public Dictionary<string, int[]> Cpu = new Dictionary<string, int[]>();
            public string Crash;
            public DateTime CrashAfter;

            public override bool Admin { get { return Rights; } }
            public override GpuOcInfo ReadOc()
            {
                if (NoCard) return new GpuOcInfo { NoCard = true, Error = "видеокарта NVIDIA не найдена" };
                if (Silent) return new GpuOcInfo { Error = "драйвер не отдал данные (код -1)" };
                return new GpuOcInfo { Ok = true, HasCore = true, HasMem = true, CoreMHz = Core, MemMHz = Mem, CoreMinMHz = -500, CoreMaxMHz = CoreTop, MemMinMHz = -1000, MemMaxMHz = MemTop };
            }
            public override string WriteOc(bool memory, double mhz)
            {
                Writes++;
                if (!Rights) return "нужны права администратора";
                string no = memory ? MemRefuses : CoreRefuses;
                if (no != null) return no;
                if (Deaf) return null;
                if (memory) Mem = Math.Floor(mhz / Round) * Round; else Core = Other ?? Math.Floor(mhz / Round) * Round;
                return null;
            }
            public override bool PowerInfo(out int cur, out int min, out int max, out int factory) { cur = Watts; min = Lowest; max = Highest; factory = Factory; return !NoCard; }
            public override int SetPowerW(int w) { PowerCalls++; if (!Rights) return 4; Watts = w; return 0; }
            public override double TempC() { return 50; }
            public override int FanCount { get { return NoCard ? 0 : Fans; } }
            public override int FanMin() { return 30; }
            public override int SetFans(int pct) { FanCalls++; if (Fans == 0 || FansRefuse) return 3; if (!Rights) return 4; Speed = pct; return 0; }
            public override int FansAuto() { FanCalls++; if (Fans == 0) return 3; if (!Rights) return 4; Speed = -1; return 0; }
            public override bool? FansManual() { return FansUnknown ? (bool?)null : Speed >= 0; }

            public override string ActivePlan() { return Plan; }
            public override bool PlanExists(string guid) { return Plans.Contains(guid); }
            public override string Overlay() { return Over; }
            public override string SetPowerMode(int mode)
            {
                Plan = mode == 3 ? Power.High : Power.Balanced;
                if (mode != 3 && OverRefuses) return "Windows не принял настройку";
                if (mode != 3) Over = mode == 2 ? Fast : Calm;
                return null;
            }
            public override string RestorePowerMode(string scheme, string overlay) { Plan = scheme; if (overlay != null) Over = overlay; return null; }
            public override string UserPlan(string now) { return Game ?? now; }
            public override void PlanTaken() { Taken++; if (Game != null) Game = Plan; }

            public int[] Of(string scheme, string setting)
            {
                int[] v;
                if (!Cpu.TryGetValue(scheme + setting, out v)) Cpu[scheme + setting] = v = setting == CpuBoost.Boost ? new[] { 2, 1 } : new[] { 0, 0 };
                return v;
            }
            public override bool ReadCpu(string setting, out string scheme, out int ac, out int dc) { scheme = Plan; var v = Of(Plan, setting); ac = v[0]; dc = v[1]; return true; }
            public override bool WriteCpu(string scheme, string setting, int ac, int dc) { Cpu[scheme + setting] = new[] { ac, dc }; return true; }
            public bool CpuOwn { get { return Cpu.All(x => x.Key.EndsWith(CpuBoost.Boost) ? x.Value[0] == 2 && x.Value[1] == 1 : x.Value[0] == 0 && x.Value[1] == 0); } }   // всё как в Windows
            public override string CrashSince(DateTime sinceUtc) { CrashAfter = sinceUtc; return Crash; }
        }

        static List<string> said = new List<string>();
        static void Say(string text, string kind) { said.Add(kind + ": " + text); }
        static bool Heard(string part) { return said.Any(x => x.Contains(part)); }

        static string file, lapFile;

        // Новый компьютер и пустые настройки
        static FakeTune Fresh(FakeTune pc = null)
        {
            FanController.Set("auto", 0);
            foreach (string f in new[] { file, lapFile }) if (File.Exists(f)) File.Delete(f);
            pc = pc ?? new FakeTune();
            Tuning.Device = pc;
            Tuning.Load();
            said.Clear();
            return pc;
        }

        // Программа закрылась и открылась снова; reboot — вместе с компьютером: драйвер вернул заводское
        static string Again(FakeTune pc, bool reboot)
        {
            if (reboot) { pc.Core = pc.Mem = 0; pc.Watts = pc.Factory; pc.Speed = -1; }
            said.Clear();
            pc.Writes = pc.PowerCalls = pc.FanCalls = 0;
            return Tuning.Startup() ?? "";
        }

        public static void Run(Action<bool, string> check)
        {
            string oldDir = Backup.OverrideDir, oldLang = Lang.Code;
            var oldTune = Tuning.Device;
            var oldLaptop = Laptop.Device;
            string oldPretend = Laptop.Pretend;
            string dir = Path.Combine(Path.GetTempPath(), "go-tune-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                Backup.OverrideDir = dir;
                file = Path.Combine(dir, "tuning.json");
                lapFile = Path.Combine(dir, "laptop.json");
                Tuning.Device = new FakeTune();
                Laptop.Pretend = null;
                Laptop.Device = new Desktop();
                Lang.UseForTest("ru");
                Overclocking(check);
                AfterReboot(check);
                Cooling(check);
                OwnSettings(check);
                PowerPlans(check);
                NoRights(check);
                LaptopModes(check);
                LaptopAuto(check);
            }
            catch (Exception ex) { check(false, "tune tests: EXCEPTION " + ex); }
            finally
            {
                FanController.Set("auto", 0);   // пока видеокарта ещё выдуманная
                Backup.OverrideDir = oldDir;
                Tuning.Device = oldTune;
                Laptop.Device = oldLaptop;
                Laptop.Pretend = oldPretend;
                Lang.UseForTest(oldLang);
                Tuning.Load();   // настройки в памяти — снова настоящие
                Laptop.Load();
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        class Desktop : LaptopDevice { public override bool IsLaptop { get { return false; } } }

        // ---------- разгон

        static void Overclocking(Action<bool, string> check)
        {
            var pc = Fresh();
            string err = Tuning.SetOc(200, 1500);
            Tuning.Load();
            check(err == null && pc.Core == 200 && pc.Mem == 1500 && Tuning.OcCore == 200 && Tuning.OcMem == 1500 && Tuning.OcAt != null && Tuning.OcLimit(200, 1500) == null,
                "tune: the overclock is set and remembered");
            err = Tuning.SetOc(0, 0);
            check(err == null && pc.Core == 0 && pc.Mem == 0 && !File.Exists(file), "tune: 0/0 is a reset, nothing is left in the settings");

            pc = Fresh(new FakeTune { CoreTop = 150, MemTop = 1000 });
            err = Tuning.SetOc(300, 2000);
            string limit = Tuning.OcLimit(300, 2000) ?? "";
            check(err == null && pc.Core == 150 && Tuning.OcCore == 150 && Tuning.OcMem == 1000 && limit.Contains("+300") && limit.Contains("+2000"),
                "tune: above the driver's limit the app remembers and shows what was really set");

            pc = Fresh(new FakeTune { Round = 15 });
            check(Tuning.SetOc(200, 1500) == null && Tuning.OcCore == 195 && Tuning.OcLimit(200, 1500) == null, "tune: small rounding by the driver is not an error and not a limit");

            pc = Fresh();
            Tuning.SetOc(100, 500);
            pc.MemRefuses = "драйвер этого не поддерживает";
            err = Tuning.SetOc(200, 1500);
            check(err == pc.MemRefuses && pc.Core == 100 && pc.Mem == 500 && Tuning.OcCore == 100 && Tuning.OcMem == 500, "tune: memory refused — the core goes back too, no half of an overclock stays");
            pc.CoreRefuses = "драйвер не принял значения";
            pc.Writes = 0;
            check(Tuning.SetOc(200, 1500) == pc.CoreRefuses && pc.Writes == 1 && pc.Mem == 500, "tune: core refused — memory is not touched");

            pc = Fresh(new FakeTune { Deaf = true });
            check(Tuning.SetOc(200, 1500) == "драйвер не принял значения" && Tuning.OcCore == 0 && !File.Exists(file), "tune: the driver said yes but changed nothing — that is an error");
            pc = Fresh(new FakeTune { Other = 90 });
            err = Tuning.SetOc(200, 1500);
            check(err != null && err.Contains("+90") && Tuning.OcCore == 0, "tune: another program changed the clocks at once — the app says so");
        }

        static void AfterReboot(Action<bool, string> check)
        {
            var pc = Fresh();
            Tuning.SetOc(200, 1500);
            string note = Again(pc, true);
            check(pc.Core == 200 && pc.Mem == 1500 && note.Contains("вернул: ядро +200 МГц, память +1500 МГц"), "tune: after a restart the overclock comes back, and the app says it");
            check(Again(pc, false) == "" && pc.Writes == 0, "tune: the overclock is still there — nothing is written and nothing is said");

            DateTime set = DateTime.Parse(Tuning.OcAt, null, System.Globalization.DateTimeStyles.RoundtripKind);
            pc.Crash = "был синий экран";
            note = Again(pc, true);
            check(pc.Core == 0 && pc.Writes == 0 && note.Contains("был синий экран") && Math.Abs((pc.CrashAfter - set).TotalSeconds) < 1 && Tuning.OcCore == 0, "tune: a crash after the overclock — it is not brought back");
            pc.Crash = null;
            check(Again(pc, true) == "" && pc.Core == 0, "tune: ...and not on the next start either");

            pc = Fresh();
            Tuning.SetOc(200, 1500);
            pc.Rights = false;
            note = Again(pc, true);
            check(pc.Writes == 0 && note.Contains("+200") && note.Contains("прав администратора") && note.Contains("нажми «Да»") && Tuning.OcCore == 200, "tune: no admin rights — the app says the overclock is off and how to turn it on");
            pc.Rights = true;
            Again(pc, false);
            check(pc.Core == 200, "tune: ...and with admin rights it comes back");

            pc = Fresh();
            Tuning.SetOc(200, 1500);
            pc.Silent = true;
            note = Again(pc, true);
            check(note.Contains("драйвер пока не отвечает") && Tuning.OcCore == 200, "tune: the driver is silent — the overclock is kept for the next start");
            pc.Silent = false; pc.NoCard = true;
            check(Again(pc, true) == "" && Tuning.OcCore == 200, "tune: another card in the PC — nothing to do and nothing to say");
            pc.NoCard = false;
            pc.Core = 0; pc.Mem = 300;
            check(Again(pc, false) == "" && pc.Writes == 0 && pc.Mem == 300, "tune: somebody else's overclock is not touched");

            // после перезагрузки разгон сбросил драйвер, а без прав администратора его не вернуть: MSI Afterburner тут ни при чём, даже если он запущен
            pc = Fresh();
            Tuning.SetOc(200, 1500);
            pc.Rights = false;
            Again(pc, true);
            bool afterReboot = Tuning.Overridden(pc.ReadOc());
            pc.Core = 100;
            bool foreign = Tuning.Overridden(pc.ReadOc());
            pc.Rights = true;
            pc.Core = 0;
            Again(pc, false);
            bool ours = Tuning.Overridden(pc.ReadOc());
            pc.Core = pc.Mem = 0;
            bool resetNow = Tuning.Overridden(pc.ReadOc());
            pc.Core = 200; pc.Mem = 1500;
            Again(pc, false);
            pc.Core = pc.Mem = 0;
            bool resetLater = Tuning.Overridden(pc.ReadOc());
            check(!afterReboot && foreign && !ours && resetNow && resetLater && !Tuning.Overridden(null) && !Tuning.Overridden(new GpuOcInfo { Error = "x" }),
                  "tune: another program is blamed only when it did change our overclock, not after a restart (" + afterReboot + " " + foreign + " " + ours + " " + resetNow + " " + resetLater + ")");
        }

        // ---------- мощность и вентиляторы

        static void Cooling(Action<bool, string> check)
        {
            var pc = Fresh();
            Tuning.ApplyMode("quiet", Say);
            check(pc.Watts == 200 && pc.Speed >= 30 && Tuning.PowerChanged && Tuning.FanTaken && pc.Of(pc.Plan, CpuBoost.Boost)[0] == 0 && Tuning.FileHasChanges(), "tune: «Quiet» — 80 % of power, own fan curve, CPU Boost off");
            Tuning.ApplyMode("turbo", Say);
            check(pc.Watts == 300 && pc.Of(pc.Plan, CpuBoost.Boost)[0] == 2, "tune: «Turbo» — all the driver allows");
            Tuning.ApplyMode("balance", Say);
            check(pc.Watts == 250 && pc.Speed == -1 && !Tuning.PowerChanged && !Tuning.FanTaken && pc.CpuOwn && !File.Exists(file) && !Tuning.FileHasChanges(), "tune: «Balanced» returns everything and leaves no settings");

            Tuning.ApplyMode("turbo", Say);
            Tuning.Shutdown();
            check(pc.Speed == -1 && !Tuning.FanTaken && pc.Watts == 300, "tune: the app closes — the fans are automatic again");
            string note = Again(pc, false);
            check(pc.Speed >= 30 && Tuning.Mode == "turbo" && note.Contains("«Турбо» включён, как в прошлый раз"), "tune: the app opens — the mode is on again");

            // программу убили: вентиляторы остались на ручном режиме
            pc = Fresh(new FakeTune { Speed = 40 });
            Tuning.FanTaken = true; Tuning.Save();
            note = Again(pc, false);
            check(pc.Speed == -1 && !Tuning.FanTaken && note == "" && !File.Exists(file), "tune: after a crash the fans are automatic again");
            pc = Fresh(new FakeTune { Speed = 40, Rights = false });
            Tuning.FanTaken = true; Tuning.Save();
            note = Again(pc, false);
            check(note.Contains("остались на ручном режиме") && Tuning.FanTaken && File.Exists(file), "tune: after a crash, a start without admin rights says so and keeps the flag");
            pc.FansUnknown = true;
            check(Again(pc, false).Contains("остались на ручном режиме") && Tuning.FanTaken, "tune: ...also when an old driver does not tell the state of the fans");
            pc.FansUnknown = false;
            note = Again(pc, true);
            check(note == "" && !Tuning.FanTaken && !File.Exists(file), "tune: ...but after a restart the driver has already returned them — no false alarm");
            pc = Fresh(new FakeTune { Fans = 0 });
            Tuning.FanTaken = true; Tuning.Save();
            check(Again(pc, false) == "" && !Tuning.FanTaken, "tune: a card without fans of its own — nothing to return, no error");

            pc = Fresh(new FakeTune { FansRefuse = true });
            Tuning.ApplyMode("turbo", Say);
            check(Heard("warn: Вентиляторы: не получилось") && pc.Speed == -1 && !Tuning.FanTaken && FanController.Kind == "auto", "tune: the curve did not start — the fans stay automatic, and the app says it");

            pc = Fresh();
            Tuning.SetOc(200, 1500);
            Tuning.ApplyMode("turbo", Say);
            Tuning.ResetAll(true, Say);
            check(pc.Core == 0 && pc.Mem == 0 && pc.Watts == 250 && pc.Speed == -1 && !File.Exists(file), "tune: «Reset to defaults» — clocks, power and fans");
            pc.Core = 90;
            Tuning.ResetAll(false, Say);
            bool kept = pc.Core == 90;
            Tuning.ResetAll(true, Say);
            check(kept && pc.Core == 0, "tune: somebody else's overclock is reset only by its own button, not by «Restore»");
        }

        // ---------- «Вручную»: свои настройки

        static void OwnSettings(Action<bool, string> check)
        {
            var pc = Fresh();
            Tuning.ManPowerW = 220; Tuning.ManFan = "custom"; Tuning.ManCpu = "0"; Tuning.ManCpuMHz = 4000; Tuning.ManCurve = new[] { 30, 40, 50, 60, 70, 80, 90, 100 };
            Tuning.ApplyMode("manual", Say);
            bool on = pc.Watts == 220 && pc.Speed == 50 && pc.Of(pc.Plan, CpuBoost.Boost)[0] == 0 && pc.Of(pc.Plan, CpuBoost.FreqP)[0] == 4000 && Tuning.FileHasChanges();
            Tuning.ApplyMode("balance", Say);
            check(on && pc.Watts == 250 && pc.Speed == -1 && pc.CpuOwn, "tune: «Manual» is applied and taken back completely");
            Tuning.Load();
            check(!Tuning.FileHasChanges() && Tuning.ManPowerW == 220 && Tuning.ManCpuMHz == 4000 && Tuning.ManCurve[1] == 40, "tune: own settings survive «Balanced», but there is nothing to restore");
            Tuning.Uninstall();
            check(!File.Exists(file), "tune: uninstall removes them");

            pc = Fresh(new FakeTune { Watts = 200 });
            File.WriteAllText(file, "{\"Mode\":\"quiet\",\"PowerChanged\":true}");
            check(Tuning.FileHasChanges(), "tune: a file of an older version means there is something to restore");
            Tuning.Uninstall();
            check(File.Exists(file), "tune: uninstall keeps the file while something is not returned");
            Tuning.ResetAll(false, Say);
            check(pc.Watts == 250 && !File.Exists(file), "tune: ...and «Restore» works with it");
            File.WriteAllText(file, "{\"Mode\":\"tur");
            bool offered = Tuning.FileHasChanges();
            Tuning.ResetAll(false, Say);
            check(offered && !File.Exists(file), "tune: a damaged file is offered to restore and then goes away");
        }

        // ---------- питание Windows

        static void PowerPlans(Action<bool, string> check)
        {
            var pc = Fresh(new FakeTune { Plan = Mine });
            Tuning.ManPowerMode = 2;
            Tuning.ApplyMode("manual", Say);
            bool on = pc.Plan == Power.Balanced && pc.Over == Fast;
            Tuning.ApplyMode("manual", Say);   // второй раз: прежней остаётся схема человека, а не наша
            Tuning.ApplyMode("balance", Say);
            check(on && pc.Plan == Mine && pc.Over == Calm && Tuning.PlanScheme == null, "tune: the power plan from before «Manual» comes back");

            Tuning.ApplyMode("manual", Say);
            pc.Plan = Saver;
            Tuning.ApplyMode("balance", Say);
            check(pc.Plan == Saver && Tuning.PlanScheme == null, "tune: a plan chosen by hand after that is not replaced");
            pc.Plan = Mine;
            Tuning.ApplyMode("manual", Say);
            pc.Plan = Saver;
            Tuning.ApplyMode("manual", Say);
            Tuning.ApplyMode("balance", Say);
            check(pc.Plan == Saver, "tune: ...and becomes the one to return to");

            // идёт игра: включена схема её профиля, а человек выбирал другую
            pc = Fresh(new FakeTune { Plan = Power.High, Game = Mine });
            Tuning.ManPowerMode = 2;
            Tuning.ApplyMode("manual", Say);
            check(Tuning.PlanScheme == Mine && pc.Taken == 1 && pc.Game == Power.Balanced, "tune: during a game the plan to return to is the user's own, not the one of the game");
            pc.Plan = Power.High;              // профиль включил свою схему снова
            Tuning.ApplyMode("balance", Say);
            check(pc.Plan == Mine && pc.Game == Mine, "tune: ...and it comes back, for the end of the game too");

            pc = Fresh(new FakeTune { Plan = Mine, OverRefuses = true });
            Tuning.ManPowerMode = 2;
            Tuning.ApplyMode("manual", Say);
            check(Heard("warn: Windows Power Mode") && pc.Plan == Mine && Tuning.PlanScheme == null, "tune: Windows refused the mode — the plan is back at once, and the app says it");
        }

        // ---------- без прав администратора

        static void NoRights(Action<bool, string> check)
        {
            var pc = Fresh();
            Tuning.ApplyMode("turbo", Say);
            Tuning.Shutdown();
            pc.Rights = false;
            string note = Again(pc, true);
            check(note.Contains("«Турбо»") && note.Contains("не полностью") && pc.PowerCalls == 0 && pc.FanCalls == 0 && Tuning.Mode == "turbo", "tune: no admin rights — the app says that the mode works only partly");

            pc = Fresh();
            Tuning.ManCpu = "0";
            Tuning.ApplyMode("manual", Say);
            pc.Rights = false;
            check(Again(pc, true) == "", "tune: ...but not when only the CPU settings were changed: Windows keeps them itself");
            check(Again(Fresh(new FakeTune { Rights = false }), true) == "", "tune: ...and not when nothing was changed");
        }

        // ---------- ноутбук

        static SessionTests.FakeLaptop Plug(SessionTests.FakeLaptop l, FakeTune pc = null)
        {
            Laptop.Device = l;
            Fresh(pc);
            Laptop.Startup();
            return l;
        }

        static void LaptopModes(Action<bool, string> check)
        {
            var pc = new FakeTune { Watts = 280 };   // столько видеокарте дала прошивка ноутбука
            var lap = Plug(new SessionTests.FakeLaptop { Maker = "asus" }, pc);
            check(Laptop.CurrentModeIndex() == -1, "laptop: ASUS does not tell its mode — nothing is highlighted until one is chosen");
            Laptop.Choose("turbo", Say);
            Tuning.ManCpu = "0"; Tuning.ManPowerW = 180; Tuning.ManFan = "turbo";
            Laptop.Choose("manual", Say);
            check(lap.Mode == 3 && Laptop.CurrentModeIndex() == 3 && Tuning.Mode == "manual" && pc.Of(pc.Plan, CpuBoost.Boost)[0] == 0, "laptop: «Manual» — the chosen mode and own CPU settings");
            check(pc.PowerCalls == 0 && pc.FanCalls == 0 && pc.Watts == 280, "laptop: the graphics card of a laptop is not touched");
            lap.Broken = true;
            string err = Laptop.Choose("quiet", Say);
            check(err != null && Laptop.Mode == "manual" && Tuning.Mode == "manual" && pc.Of(pc.Plan, CpuBoost.Boost)[0] == 0, "laptop: the firmware refused another mode — «Manual» stays whole");
            lap.Broken = false;
            Laptop.Choose("balance", Say);
            check(lap.Mode == 2 && Laptop.CurrentModeIndex() == 1 && Tuning.Mode == "balance" && pc.CpuOwn, "laptop: «Balanced» after «Manual» — own CPU settings are off, the mode is highlighted");

            // прежняя версия на ноутбуке включала «Турбо» как на обычном компьютере
            pc = new FakeTune { Watts = 300, Speed = 60 };
            lap = Plug(new SessionTests.FakeLaptop { Maker = "asus", Mode = 2 }, pc);
            File.WriteAllText(file, "{\"Mode\":\"turbo\",\"PowerChanged\":true,\"FanTaken\":true}");
            Tuning.Startup();
            check(Tuning.Mode == "balance" && pc.Watts == 250 && pc.Speed == -1 && Laptop.Mode == "turbo" && lap.Mode == 3, "laptop: a mode turned on by an older version becomes the mode of the laptop itself");
            Tuning.ManPowerW = 180; Tuning.PowerChanged = true; pc.Watts = 300;
            Tuning.ApplyMode("manual", Say);
            check(pc.Watts == 250 && !Tuning.PowerChanged, "laptop: the card's power changed by an older version goes back to factory, «Manual» does not set its own");

            lap = Plug(new SessionTests.FakeLaptop());
            Laptop.Choose("quiet", Say);
            lap.Mode = 255;
            check(Laptop.CurrentModeIndex() == -1, "laptop: a custom mode of Lenovo's own app is not shown as one of ours");
        }

        // «Авто»: от батареи — «Тихий» и 60 Гц, от сети — как было
        static void LaptopAuto(Action<bool, string> check)
        {
            Func<string, SessionTests.FakeLaptop> start = delegate(string maker)
            {
                var l = Plug(new SessionTests.FakeLaptop { Maker = maker });
                Laptop.Choose("turbo", Say);
                said.Clear();
                Laptop.SetAuto(true, Say);
                return l;
            };
            Action<SessionTests.FakeLaptop, bool> power = (l, ac) => { l.Ac = ac; said.Clear(); Laptop.Tick(Say); };

            foreach (string maker in new[] { "asus", "lenovo", "windows" })
            {
                var l = start(maker);
                bool idle = said.Count == 0 && l.Hertz == 165;
                power(l, false);
                bool quiet = l.Hertz == 60 && l.WinDc == SessionTests.FakeLaptop.Quiet && (maker == "windows" || l.Mode == 1) && Heard("От батареи: экран 60 Гц, режим «Тихий».") && Laptop.CurrentModeIndex() == 0;
                said.Clear();
                Laptop.Tick(Say);
                bool once = said.Count == 0;
                power(l, true);
                check(idle && quiet && once && l.Hertz == 165 && l.Mode == 3 && l.WinAc == SessionTests.FakeLaptop.Fast && l.WinDc == SessionTests.FakeLaptop.Balanced && Heard("От сети: экран 165 Гц, режим «Турбо».") && Laptop.CurrentModeIndex() == 2,
                    "auto: " + maker + " — quiet and 60 Hz on battery, everything back on mains");
            }

            var lap = start("asus");
            power(lap, false);
            Laptop.Startup();                 // программа перезапустилась от батареи
            power(lap, false);
            power(lap, true);
            check(lap.Hertz == 165 && lap.Mode == 3 && lap.WinDc == SessionTests.FakeLaptop.Balanced, "auto: ...also when the app was restarted on battery");
            power(lap, false);
            Laptop.Startup();                 // закрыли от батареи, открыли уже от сети
            power(lap, true);
            check(lap.Hertz == 165 && lap.Mode == 3 && Heard("От сети: "), "auto: ...and when it was opened again already on mains");
            Laptop.Startup();
            power(lap, true);
            check(said.Count == 0, "auto: opened on mains with nothing to return — silence");

            // режим выбран кнопкой Fn+Q, в программе — ничего
            lap = Plug(new SessionTests.FakeLaptop());
            Laptop.SetAuto(true, Say);
            power(lap, false);
            bool left = Laptop.FileHasChanges();
            power(lap, true);
            check(left && lap.Mode == 3 && !Laptop.FileHasChanges(), "auto: a mode chosen with Fn+Q comes back, and then there is nothing to restore");
            power(lap, false);
            lap.Mode = 2;                     // компьютер выключили и включили: прошивка начала с «Баланса»
            Laptop.Startup();
            power(lap, false);
            power(lap, true);
            check(lap.Mode == 3, "auto: ...also when the firmware forgot its mode while the laptop was off");

            lap = start("lenovo");
            power(lap, false);
            lap.Mode = 2;                     // Fn+Q
            Laptop.SetHz(120);
            power(lap, true);
            check(lap.Hertz == 120 && lap.Mode == 2, "auto: what the user chose on battery stays");
            lap = start("asus");
            power(lap, false);
            lap.Hertz = 120;                  // частоту сменили в самой Windows
            Laptop.Choose("balance", Say);
            power(lap, true);
            check(lap.Hertz == 120 && lap.Mode == 2, "auto: ...in Windows and in the app too");
            power(lap, false);
            Laptop.Choose("turbo", Say);
            Laptop.SetHz(60);
            power(lap, true);
            check(lap.Hertz == 60 && lap.Mode == 3 && lap.WinDc == SessionTests.FakeLaptop.Fast, "auto: ...even when it is the same 60 Hz, and the Windows mode for battery stays with the chosen one");

            lap = start("asus");
            power(lap, false);
            said.Clear();
            Laptop.SetAuto(false, Say);
            check(lap.Hertz == 165 && lap.Mode == 3 && lap.WinDc == SessionTests.FakeLaptop.Balanced && Heard("«Авто» выключено: экран 165 Гц, режим «Турбо»."), "auto: turned off on battery — everything is back at once");
            power(lap, true);
            check(said.Count == 0 && lap.Mode == 3, "auto: ...and it does nothing any more");

            lap = start("lenovo");
            power(lap, false);
            Laptop.SetAuto(false, Say);
            bool later = lap.Mode == 1 && lap.Hertz == 165 && Heard("Lenovo включает «Турбо» только от сети");
            Laptop.Startup();
            power(lap, true);
            check(later && lap.Mode == 3 && Heard("От сети: режим «Турбо»."), "auto: Lenovo gives Turbo only on mains — it comes back when the charger is plugged in, even if «Auto» is off");

            lap = start("asus");
            Laptop.Choose("manual", Say);
            power(lap, false);
            bool own = lap.Mode == 1;
            Laptop.SetAuto(false, Say);
            check(own && lap.Mode == 3 && Laptop.CurrentModeIndex() == 3, "auto: after «Manual» its own base mode comes back, on battery too");

            lap = Plug(new SessionTests.FakeLaptop { Maker = "windows", Windows10 = true });
            Laptop.SetAuto(true, Say);
            power(lap, false);
            power(lap, true);
            bool waits = lap.WinDc == SessionTests.FakeLaptop.Quiet;
            Laptop.SetAuto(false, Say);
            Laptop.Startup();
            power(lap, false);
            check(waits && lap.WinDc == SessionTests.FakeLaptop.Balanced && !File.Exists(lapFile), "auto: Windows 10 returns the battery mode only on battery — the app waits for it");

            lap = start("asus");
            power(lap, false);
            Laptop.Shutdown();
            bool back = lap.Hertz == 165 && lap.Mode == 3 && Laptop.Auto;
            Laptop.Startup();
            power(lap, false);
            check(back && lap.Hertz == 60 && lap.Mode == 1, "auto: the app closes — everything is back, opens — quiet again");

            lap = start("asus");
            power(lap, false);
            lap.Screen = new List<int> { 60, 75 }; lap.Hertz = 75;   // главным стал другой монитор
            power(lap, true);
            bool other = lap.Hertz == 75 && lap.Mode == 3;
            lap.Screen = new List<int> { 60, 120, 165 }; lap.Hertz = 60;
            Laptop.Startup();
            power(lap, true);
            check(other && lap.Hertz == 165, "auto: a frequency the current screen does not have waits for the old screen");

            lap = Plug(new SessionTests.FakeLaptop { Mode = 255 });
            Laptop.SetAuto(true, Say);
            power(lap, false);
            check(lap.Mode == 255 && lap.Hertz == 60 && lap.Calls == 0 && Heard("От батареи: экран 60 Гц."), "auto: a custom mode of Lenovo's own app is left alone");
            bool listed = Tuning.FileHasChanges();
            Laptop.RestoreFirmware(Say);
            check(listed && lap.Hertz == 165 && lap.Mode == 255 && !Tuning.FileHasChanges(), "auto: ...and «Restore» returns the screen frequency alone");

            lap = Plug(new SessionTests.FakeLaptop { Maker = "asus", Mode = 1, Hertz = 60, Ac = false });
            File.WriteAllText(lapFile, "{\"Mode\":\"turbo\",\"ChargeLimit\":0,\"Auto\":true,\"FirmwareTouched\":true,\"FirmwareBefore\":-1}");
            Laptop.Startup();
            power(lap, false);
            power(lap, true);
            check(lap.Hertz == 165 && lap.Mode == 3, "auto: updated from an older version on battery — mains still brings back the mode and the frequency");

            lap = start("lenovo");
            power(lap, false);
            Laptop.Load();
            Laptop.RestoreFirmware(Say);
            Laptop.RestoreWindowsMode(Say);
            check(lap.Hertz == 165 && lap.Mode == 1 && Heard("«Авто» от сети и батареи выключено") && Heard("Lenovo включает «Турбо» только от сети"), "auto: «Restore» on battery — «Auto» is off, the screen is back, Turbo is said to need mains");
            lap.Ac = true;
            Laptop.RestoreFirmware(Say);
            Laptop.RestoreWindowsMode(Say);
            check(lap.Mode == 3 && lap.WinAc == SessionTests.FakeLaptop.Fast && lap.WinDc == SessionTests.FakeLaptop.Balanced && !Laptop.FileHasChanges(), "auto: ...and on mains the rest");
        }
    }
}
