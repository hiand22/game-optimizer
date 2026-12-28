using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace VrOptimizer
{
    // Что «Ускорение» спрашивает у Windows и меняет в ней. Этот класс — настоящий компьютер.
    // Самопроверка подставляет выдуманный (BoostTests.cs) и прогоняет на нём тот же код
    class BoostDevice
    {
        public virtual bool Admin { get { return Util.IsAdmin(); } }

        // Схемы питания. Через WMI — названия по-русски и по-украински читаются без искажений; пусто — Windows не ответила
        public virtual List<KeyValuePair<string, string>> Plans(bool activeOnly)
        {
            var r = new List<KeyValuePair<string, string>>();
            foreach (var p in Util.Wmi(@"root\cimv2\power", "SELECT InstanceID, ElementName FROM Win32_PowerPlan" + (activeOnly ? " WHERE IsActive = TRUE" : "")))
            {
                string g = Util.Guid(Util.S(Util.P(p, "InstanceID")));
                if (g != null && !r.Any(x => x.Key == g)) r.Add(new KeyValuePair<string, string>(g, Util.S(Util.P(p, "ElementName"))));
            }
            return r;
        }
        public virtual string PowerCfg(string args) { return Util.Run("powercfg.exe", args); }
        public virtual bool BestMode() { return WinPowerMode.Current() == 2; }   // «Сбалансированная» в режиме «Оптимальная производительность»
        public virtual void OpenPowerSettings() { try { Process.Start("ms-settings:powersleep"); } catch { } }

        // пока идёт игра с профилем: схема, которую выбрал сам человек, и отметка, что сейчас он выбрал её заново
        public virtual string UserPlan(string now) { return Profiles.UserPlan(now); }
        public virtual void PlanTaken() { Profiles.PlanTaken(); }

        public virtual int? Int(string path, string name) { return Reg.GetInt(path, name); }
        public virtual bool? Windowed() { return WindowedGames.Chosen; }
        public virtual GpuScheduler.State Scheduler() { return GpuScheduler.Read(); }
    }

    // Что из «Ускорения» включено прямо сейчас. Смотрим в саму Windows, а не в список того, что меняла программа:
    // настройку мог давно включить сам человек или Windows, а мог кто-то и выключить уже после программы.
    class BoostState
    {
        public static BoostDevice Device = new BoostDevice();

        public string Plan;        // название схемы питания, которую выбрал сам человек; null — узнать не вышло
        public bool PowerMax;      // она держит максимум
        public bool BestMode;      // обычная схема Windows, но в режиме «Оптимальная производительность»
        public bool GameMode;
        public bool Recording;     // Xbox Game Bar разрешено записывать игры
        public bool Background;    // и он пишет их всё время, а не только по кнопке
        public bool? Windowed;     // null — человек не выбирал, решает Windows
        public GpuScheduler.State Hags;
        public int HagsWanted;     // что записано в реестре: 2 — включить, 1 — выключить, 0 — ничего. Вступает после перезагрузки

        public const string GameBar = @"HKCU:\Software\Microsoft\GameBar", GameStore = @"HKCU:\System\GameConfigStore",
                            GameDvr = @"HKCU:\Software\Microsoft\Windows\CurrentVersion\GameDVR";

        public static BoostState Read(Backup b)
        {
            var d = Device;
            var s = new BoostState();
            string guid, name;
            Power.GetActive(out guid, out name);
            string mine = guid == null ? null : d.UserPlan(guid);
            if (mine != null)
            {
                if (!Power.Same(mine, guid)) name = Power.AllPlans().Where(p => Power.Same(p.Key, mine)).Select(p => p.Value).FirstOrDefault();
                s.Plan = string.IsNullOrEmpty(name) ? mine : name;
                s.PowerMax = Power.IsHigh(mine, name) || Power.Same(mine, b.PowerPlanNew);
                s.BestMode = !s.PowerMax && Power.Same(mine, guid) && d.BestMode();
            }
            s.GameMode = d.Int(GameBar, "AutoGameModeEnabled") != 0;   // значения нет — Windows держит его включённым
            s.Recording = d.Int(GameStore, "GameDVR_Enabled") != 0 && d.Int(GameDvr, "AppCaptureEnabled") != 0;
            s.Background = s.Recording && d.Int(GameDvr, "HistoricalCaptureEnabled") == 1;
            s.Windowed = d.Windowed();
            s.Hags = d.Scheduler();
            s.HagsWanted = d.Int(Info.GpuSchedKey, "HwSchMode") ?? 0;
            return s;
        }

        // Что из выбранного менять незачем: оно уже так
        public void Leave(ref bool gameMode, ref bool recordingOff, ref bool windowed, ref bool hags)
        {
            if (GameMode) gameMode = false;
            if (!Recording) recordingOff = false;
            if (Windowed == true) windowed = false;
            if (Hags == GpuScheduler.State.On && HagsWanted != 1) hags = false;
        }

        // Образец для снимков и проверки карточек: самые длинные строки или самые обычные
        public static BoostState Sample(bool longest)
        {
            return longest ? new BoostState { Plan = Lang.T("Сбалансированная"), BestMode = true, GameMode = true, Recording = true, HagsWanted = 2, Hags = GpuScheduler.State.Off }
                           : new BoostState { Plan = Power.PlanName, PowerMax = true, GameMode = true, Windowed = true, Hags = GpuScheduler.State.On };
        }

        // Строка под каждым переключателем раздела: как сейчас. Пусто — узнать не вышло, тогда молчим
        public string PowerNow()
        {
            return Plan == null ? "" : PowerMax ? Lang.F("Сейчас: схема «{0}» — на максимум.", Plan)
                 : BestMode ? Lang.F("Сейчас: схема «{0}», режим «Оптимальная производительность».", Plan) : Lang.F("Сейчас: схема «{0}».", Plan);
        }
        static string OnOff(bool on) { return Lang.T(on ? "Сейчас включено." : "Сейчас выключено."); }
        public string GameModeNow() { return OnOff(GameMode); }
        public string RecordingNow()
        {
            return Lang.T(!Recording ? "Сейчас запись выключена." : Background ? "Сейчас Windows записывает игры в фоне." : "Сейчас запись включается только вручную.");
        }
        public string WindowedNow() { return Windowed == null ? Lang.T("Сейчас не выбрано: решает Windows.") : OnOff(Windowed.Value); }
        public string HagsNow()
        {
            switch (Hags)
            {
                case GpuScheduler.State.On: return Lang.T(HagsWanted == 1 ? "Сейчас включено, после перезагрузки выключится." : "Сейчас включено.");
                case GpuScheduler.State.Off: return Lang.T(HagsWanted == 2 ? "Сейчас выключено, после перезагрузки включится." : "Сейчас выключено.");
                case GpuScheduler.State.None: return Lang.T("Видеокарта или её драйвер этого не умеют.");
                default: return "";
            }
        }

        // Плитка «Ускорение» на «Главном». byGames — питание на максимум ставят «Профили игр», на время игры
        public string Summary(bool byGames, out bool all)
        {
            var on = new List<string>();
            var left = new List<string>();
            if (PowerMax) on.Add("питание на максимум"); else if (Plan != null && !byGames) left.Add("питание на максимум");
            (GameMode ? on : left).Add("игровой режим");
            if (!Recording) on.Add("запись Xbox выключена");
            if (Windowed == true) on.Add("игры в окне");
            if (Hags == GpuScheduler.State.On) on.Add("аппаратное планирование");
            all = left.Count == 0 && !Background;
            var parts = new List<string>();
            if (left.Count > 0) parts.Add("Ещё не включено: " + string.Join(", ", left));
            if (Background) parts.Add("Windows записывает игры в фоне");
            return all ? "Включено: " + string.Join(", ", on) : string.Join(" · ", parts);
        }
    }

    // «Аппаратное планирование видеокарты»: включено ли оно, знает драйвер. По реестру этого не понять: пока человек
    // переключатель не трогал, значения там нет, а на новых видеокартах оно давно включено само
    static class GpuScheduler
    {
        public enum State { Unknown, None, Off, On }   // None — видеокарта или драйвер не умеют

        [StructLayout(LayoutKind.Sequential)] struct Luid { public uint Low; public int High; }
        [StructLayout(LayoutKind.Sequential)] struct AdapterInfo { public uint Handle; public Luid Id; public uint Sources; public int Precise; }
        [StructLayout(LayoutKind.Sequential)] struct EnumAdapters { public uint Count; public IntPtr Adapters; }
        [StructLayout(LayoutKind.Sequential)] struct Query { public uint Handle; public int Type; public IntPtr Data; public uint Size; }
        [StructLayout(LayoutKind.Sequential)] struct CloseAdapter { public uint Handle; }
        [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref EnumAdapters e);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref Query q);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref CloseAdapter c);
        const int Wddm27Caps = 70;   // KMTQAITYPE_WDDM_2_7_CAPS: бит 0 — умеет, бит 1 — включено

        public static State Read()
        {
            IntPtr list = IntPtr.Zero, answer = IntPtr.Zero;
            try
            {
                var e = new EnumAdapters();
                if (D3DKMTEnumAdapters2(ref e) != 0 || e.Count == 0) return State.Unknown;
                int one = Marshal.SizeOf(typeof(AdapterInfo));
                list = Marshal.AllocHGlobal(one * (int)e.Count);
                answer = Marshal.AllocHGlobal(4);
                e.Adapters = list;
                if (D3DKMTEnumAdapters2(ref e) != 0) return State.Unknown;
                var caps = new List<uint>();
                for (int i = 0; i < e.Count; i++)
                {
                    var a = (AdapterInfo)Marshal.PtrToStructure(new IntPtr(list.ToInt64() + (long)i * one), typeof(AdapterInfo));
                    Marshal.WriteInt32(answer, 0);
                    var q = new Query { Handle = a.Handle, Type = Wddm27Caps, Data = answer, Size = 4 };
                    if (D3DKMTQueryAdapterInfo(ref q) == 0) caps.Add((uint)Marshal.ReadInt32(answer));
                    var c = new CloseAdapter { Handle = a.Handle };
                    D3DKMTCloseAdapter(ref c);
                }
                return Of(caps);
            }
            catch { return State.Unknown; }   // старая Windows без этих функций
            finally
            {
                if (list != IntPtr.Zero) Marshal.FreeHGlobal(list);
                if (answer != IntPtr.Zero) Marshal.FreeHGlobal(answer);
            }
        }

        // Ответы всех видеокарт. Переключатель в Windows один на всех, поэтому хватает одной, у которой планирование включено
        public static State Of(List<uint> caps)
        {
            if (caps.Count == 0) return State.Unknown;
            var able = caps.Where(c => (c & 1) != 0).ToList();
            return able.Count == 0 ? State.None : able.Any(c => (c & 2) != 0) ? State.On : State.Off;
        }
    }
}
