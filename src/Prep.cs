using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VrOptimizer
{
    // «Клавиатура и мышь для игр»: убрать окна «Залипание / Фильтрация / Озвучивание переключения клавиш»,
    // которые всплывают от Shift ×5, долгого правого Shift или NumLock и выкидывают из игры, и выключить
    // «повышенную точность указателя» (ускорение мыши). Прежние значения — в копии для «Вернуть как было».
    static class InputTweaks
    {
        public const string Group = "input";
        public const string Title = "Клавиатура и мышь для игр";
        const string StickyKey = @"HKCU:\Control Panel\Accessibility\StickyKeys";
        const string FilterKey = @"HKCU:\Control Panel\Accessibility\Keyboard Response";
        const string ToggleKey = @"HKCU:\Control Panel\Accessibility\ToggleKeys";
        const string MouseKey = @"HKCU:\Control Panel\Mouse";
        const int HotkeyActive = 0x4;   // SKF_HOTKEYACTIVE / FKF_HOTKEYACTIVE / TKF_HOTKEYACTIVE

        // Только эти значения программа меняет и возвращает (проверка в Backup.IsAllowed)
        public static bool IsOwnValue(string path, string name)
        {
            path = (path ?? "").TrimEnd('\\');
            if (path.Equals(MouseKey, StringComparison.OrdinalIgnoreCase))
                return name == "MouseSpeed" || name == "MouseThreshold1" || name == "MouseThreshold2";
            return name == "Flags" && (path.Equals(StickyKey, StringComparison.OrdinalIgnoreCase) || path.Equals(FilterKey, StringComparison.OrdinalIgnoreCase)
                                       || path.Equals(ToggleKey, StringComparison.OrdinalIgnoreCase));
        }

        [StructLayout(LayoutKind.Sequential)] struct StickyKeys { public uint cbSize, dwFlags; }
        [StructLayout(LayoutKind.Sequential)] struct FilterKeys { public uint cbSize, dwFlags, iWaitMSec, iDelayMSec, iRepeatMSec, iBounceMSec; }
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint param, ref StickyKeys v, uint winIni);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint param, ref FilterKeys v, uint winIni);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint param, int[] v, uint winIni);
        const uint SPI_GETMOUSE = 0x3, SPI_SETMOUSE = 0x4, SPI_GETFILTERKEYS = 0x32, SPI_SETFILTERKEYS = 0x33,
                   SPI_GETTOGGLEKEYS = 0x34, SPI_SETTOGGLEKEYS = 0x35, SPI_GETSTICKYKEYS = 0x3A, SPI_SETSTICKYKEYS = 0x3B;
        const uint SPIF_UPDATEINIFILE = 1, SPIF_SENDCHANGE = 2;

        static uint GetFlags(uint get)
        {
            if (get == SPI_GETFILTERKEYS)
            {
                var f = new FilterKeys { cbSize = (uint)Marshal.SizeOf(typeof(FilterKeys)) };
                return SystemParametersInfo(get, f.cbSize, ref f, 0) ? f.dwFlags : 0;
            }
            var s = new StickyKeys { cbSize = (uint)Marshal.SizeOf(typeof(StickyKeys)) };   // TOGGLEKEYS устроен так же
            return SystemParametersInfo(get, s.cbSize, ref s, 0) ? s.dwFlags : 0;
        }

        static void SetFlags(uint get, uint set, uint flags)
        {
            if (get == SPI_GETFILTERKEYS)
            {
                var f = new FilterKeys { cbSize = (uint)Marshal.SizeOf(typeof(FilterKeys)) };
                if (!SystemParametersInfo(get, f.cbSize, ref f, 0)) return;
                f.dwFlags = flags;
                SystemParametersInfo(set, f.cbSize, ref f, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
                return;
            }
            var s = new StickyKeys { cbSize = (uint)Marshal.SizeOf(typeof(StickyKeys)), dwFlags = flags };
            SystemParametersInfo(set, s.cbSize, ref s, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        }

        public static bool HotkeysOn
        {
            get { return ((GetFlags(SPI_GETSTICKYKEYS) | GetFlags(SPI_GETFILTERKEYS) | GetFlags(SPI_GETTOGGLEKEYS)) & HotkeyActive) != 0; }
        }

        public static bool AccelOn
        {
            get { var m = new int[3]; return SystemParametersInfo(SPI_GETMOUSE, 0, m, 0) && m[2] != 0; }
        }

        public static string Status()
        {
            if (!HotkeysOn && !AccelOn) return "Уже настроено: окна залипания клавиш не всплывают, ускорения мыши нет.";
            var on = new List<string>();
            if (HotkeysOn) on.Add("окно «Залипание клавиш» от 5 нажатий Shift");
            if (AccelOn) on.Add("ускорение мыши («повышенная точность указателя»)");
            return "Сейчас включено: " + string.Join(", ", on) + ".";
        }

        public static void Apply()
        {
            Log.Head(Title);
            var b = Backup.Load();
            if (!b.Ready(Log.Warn)) return;
            int changed = 0;
            foreach (var p in new[] { new { Get = SPI_GETSTICKYKEYS, Set = SPI_SETSTICKYKEYS, Key = StickyKey },
                                      new { Get = SPI_GETFILTERKEYS, Set = SPI_SETFILTERKEYS, Key = FilterKey },
                                      new { Get = SPI_GETTOGGLEKEYS, Set = SPI_SETTOGGLEKEYS, Key = ToggleKey } })
            {
                uint flags = GetFlags(p.Get);
                if ((flags & HotkeyActive) == 0) continue;
                uint nf = flags & ~(uint)HotkeyActive;
                b.SetReg(p.Key, "Flags", nf.ToString(), RegistryValueKind.String, Group, Title);   // сначала запомнить, как было
                SetFlags(p.Get, p.Set, nf);
                changed++;
            }
            if (changed > 0) Log.Ok("Окна «Залипание клавиш» (Shift ×5) и похожие больше не всплывают посреди игры. Сами функции специальных возможностей работают, если включить их в параметрах Windows.");
            var m = new int[3];
            if (SystemParametersInfo(SPI_GETMOUSE, 0, m, 0) && m[2] != 0)
            {
                b.SetReg(MouseKey, "MouseSpeed", "0", RegistryValueKind.String, Group, Title);
                b.SetReg(MouseKey, "MouseThreshold1", "0", RegistryValueKind.String, Group, Title);
                b.SetReg(MouseKey, "MouseThreshold2", "0", RegistryValueKind.String, Group, Title);
                SystemParametersInfo(SPI_SETMOUSE, 0, new[] { 0, 0, 0 }, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
                Log.Ok("Ускорение мыши выключено: курсор и прицел двигаются ровно на столько, на сколько двинул мышь.");
                Log.Tip("Первые минуты курсор может казаться медленнее — чувствительность лучше настроить в самой игре.");
                changed++;
            }
            if (changed == 0) Log.Ok("Уже всё настроено — менять нечего.");
            else Log.Tip("Вернуть — «Настройки» → «Вернуть как было».");
        }

        // После «Вернуть как было»: значения в реестре уже прежние — применить их сразу, без выхода из Windows
        public static void ApplyFromRegistry()
        {
            try
            {
                foreach (var p in new[] { new { Get = SPI_GETSTICKYKEYS, Set = SPI_SETSTICKYKEYS, Key = StickyKey },
                                          new { Get = SPI_GETFILTERKEYS, Set = SPI_SETFILTERKEYS, Key = FilterKey },
                                          new { Get = SPI_GETTOGGLEKEYS, Set = SPI_SETTOGGLEKEYS, Key = ToggleKey } })
                {
                    uint v;
                    using (var k = Reg.OpenRead(p.Key))
                        if (k != null && uint.TryParse(Convert.ToString(k.GetValue("Flags")), out v)) SetFlags(p.Get, p.Set, v);
                }
                using (var k = Reg.OpenRead(MouseKey))
                {
                    int sp, t1, t2;
                    if (k != null && int.TryParse(Convert.ToString(k.GetValue("MouseSpeed")), out sp) && int.TryParse(Convert.ToString(k.GetValue("MouseThreshold1")), out t1)
                        && int.TryParse(Convert.ToString(k.GetValue("MouseThreshold2")), out t2))
                        SystemParametersInfo(SPI_SETMOUSE, 0, new[] { t1, t2, sp }, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
                }
            }
            catch (Exception ex) { ErrorLog.Write("клавиатура и мышь", ex); }
        }
    }

    // «Готов к игре?»: быстрая проверка за пару секунд. Ничего не меняет.
    static class GameReady
    {
        // Мало места на диске. Доля от размера важна только на небольших дисках: у диска на 4 ТБ 7 % — это 280 ГБ, их хватит любой игре
        public static bool LowSpace(double freeGb, double totalGb) { return freeGb < 15 || (freeGb < 50 && totalGb > 0 && freeGb * 100 / totalGb < 7); }

        // Советуем только то, чего сейчас правда нет. byGames — питание на время игры и так поднимет профиль игры
        internal static void Advice(BoostState s, bool byGames)
        {
            bool power = s.Plan != null && !s.PowerMax && !byGames;
            if (power && !s.GameMode) Log.Tip("Включи «Ускорение»: питание на максимум и игровой режим Windows.");
            else if (power) Log.Tip("Включи «Ускорение»: питание на максимум.");
            else if (!s.GameMode) Log.Tip("Включи «Ускорение»: игровой режим Windows.");
            if (s.Background) Log.Tip("Windows записывает игры в фоне. Не нужно — выключи запись Xbox Game Bar в «Ускорении».");
        }

        public static void Run(IEnumerable<GameInfo> games)
        {
            Log.Reset();
            Log.Head("Готов к игре?");

            // питание ноутбука
            if (Laptop.IsLaptop && Laptop.HasBattery)
            {
                if (!Laptop.OnAc) Log.Warn("Ноутбук работает от батареи — видеокарта и процессор урезаны. Подключи зарядку.");
                else Log.Ok("Ноутбук на зарядке.");
            }

            // свежие показатели: пара замеров мониторинга
            int oldInterval = SysMonitor.Interval;
            SysMonitor.Interval = 1000;
            SysMonitor.Acquire();
            try { Util.Wait(2.6); }
            finally { SysMonitor.Release(); SysMonitor.Interval = oldInterval; }
            var s = SysMonitor.Latest;

            if (s.RamTotalGB > 0)
            {
                double free = s.RamTotalGB - s.RamUsedGB;
                if (free < 3 || s.RamPct >= 85)
                    Log.Warn(string.Format("Свободной памяти мало: {0:0.0} ГБ из {1:0.0}. Закрой лишнее — кнопка «Выбрать программы…» выше.", free, s.RamTotalGB));
                else Log.Ok(string.Format("Свободно памяти: {0:0.0} ГБ из {1:0.0}.", free, s.RamTotalGB));
            }
            if (!double.IsNaN(s.CpuUsage))
            {
                if (s.CpuUsage >= 40) Log.Warn(string.Format("Процессор уже занят на {0:0}% ещё до игры — что-то работает в фоне. Посмотри «Датчики» → «Процессы».", s.CpuUsage));
                else Log.Ok(string.Format("Процессор свободен: загрузка {0:0}%.", s.CpuUsage));
            }
            var g = s.Gpu;
            if (g.Ok)
            {
                if (!double.IsNaN(g.Temp) && g.Temp >= 80) Log.Warn(string.Format("Видеокарта уже горячая: {0:0} °C ещё до игры. Проверь вентиляторы и пыль.", g.Temp));
                else if (!double.IsNaN(g.Util) && g.Util >= 40) Log.Warn(string.Format("Видеокарта уже загружена на {0:0}% — не открыта ли другая игра или видео?", g.Util));
                else if (!double.IsNaN(g.Temp)) Log.Ok(string.Format("Видеокарта: {0:0} °C, загрузка {1:0}%.", g.Temp, double.IsNaN(g.Util) ? 0 : g.Util));
            }
            if (s.NetDownMbit >= 20)
                Log.Warn("Интернет сейчас занят: скачивается " + PcLive.Speed(s.NetDownMbit) + ". В онлайн-играх может вырасти пинг — проверь загрузки Steam, Epic и браузера.");

            // Windows ставит обновления
            try
            {
                if (Process.GetProcessesByName("TiWorker").Length > 0)
                    Log.Warn("Windows сейчас устанавливает обновления — игра может подтормаживать. Лучше дождаться, пока закончит.");
            }
            catch { }

            // место на дисках: системный и те, где стоят игры
            try
            {
                var gameRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var gi in games ?? Enumerable.Empty<GameInfo>())
                    try { if (!string.IsNullOrEmpty(gi.Dir)) gameRoots.Add(Path.GetPathRoot(gi.Dir).TrimEnd('\\')); } catch { }
                foreach (var d in PcLive.Drives().Where(d => d.System || gameRoots.Contains(d.Name)))
                {
                    if (LowSpace(d.Free / 1073741824.0, d.Total / 1073741824.0))
                        Log.Warn(string.Format("На диске {0} мало места: свободно {1}. Играм нужно место под обновления и кэш шейдеров.", d.Name, PcSummary.Bytes(d.Free)));
                    else Log.Ok(string.Format("Диск {0} — свободно {1}.", d.Name, PcSummary.Bytes(d.Free)));
                }
            }
            catch { }

            // что ещё можно включить
            try { Advice(BoostState.Read(Backup.Load()), Profiles.AutoEnabled); } catch { }
            if (!Profiles.AutoEnabled) Log.Tip("Включи «Автоматически при запуске игры» — профиль сам поднимет приоритет игры.");
            try { if (InputTweaks.HotkeysOn) Log.Tip("Окно «Залипание клавиш» всплывает от 5 нажатий Shift — убери его кнопкой «Клавиатура и мышь для игр»."); } catch { }

            int issues = Log.WarnCount + Log.BadCount;
            if (issues == 0) Log.Ok("Готов к игре! Ничего не мешает.");
            else Log.Info(string.Format("Замечаний: {0}. Поправь их — и можно играть.", issues));
        }
    }
}
