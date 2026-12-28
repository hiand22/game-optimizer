using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace VrOptimizer
{
    // Самопроверка: «Игры в окне», частота мониторов и перенос чисел с единицами. Настоящие настройки не меняются.
    static class WindowsGamesTests
    {
        public static void Run(Action<bool, string> check)
        {
            Text(check);
            Monitors(check);
            Settings(check);
        }

        static void Text(Action<bool, string> check)
        {
            using (var f = new Font("Segoe UI", 9f))
            {
                Func<string, string, string> wrap = (text, fits) => TextWrap.Wrap(text, f, TextWrap.Measure(fits, f).Width + 1);
                string a = wrap("от 45 до 65 Вт.", "от 45 до 65"), b = wrap("etwa 150 % Auflösung", "etwa 150"), c = wrap("за 2 игры", "за 2");
                check(a == "от 45 до\n65 Вт." && b == "etwa\n150 %\nAuflösung" && c == "за 2\nигры",
                      "wrap: a number stays with its unit — " + (a + " | " + b + " | " + c).Replace("\n", "/"));

                // длинный путь без пробелов не должен обрезаться у края окна
                int width = TextWrap.Measure(@"• папка: C:\Users\someone\AppData\Local", f).Width;
                Func<string, string[]> cut = s => TextWrap.Wrap(s, f, width).Split('\n');
                Func<string[], bool> allFit = l => l.All(x => TextWrap.Measure(x, f).Width <= width);
                const string path = @"• папка: C:\Users\someone\AppData\Local\Temp\go-dlss-ui-51f2ba10eba647f08dde489fe5589561\Demo\Binaries\Win64";
                var p = cut(path);
                var solid = cut(new string('ж', 200));
                check(p.Length > 1 && allFit(p) && string.Concat(p) == path && p[0].EndsWith("\\") && solid.Length == 1,
                      "wrap: a long path is broken after a backslash and nothing is lost — " + string.Join(" / ", p));
            }
        }

        static void Monitors(Action<bool, string> check)
        {
            Func<int, int, bool> low = (now, max) => new MonitorRate { Now = now, Max = max }.Low;
            check(low(60, 165) && low(60, 75) && low(120, 144) && !low(59, 60) && !low(143, 144) && !low(144, 165) && !low(60, 60),
                  "monitor: a lower refresh rate is noticed, a difference of a few hertz is not");

            var real = ScreenHz.All();
            check(real.All(m => m.Width > 0 && m.Height > 0 && m.Now >= 24 && m.Max >= m.Now),
                  "monitor: real ones — " + string.Join(", ", real.Select(m => m.Width + "×" + m.Height + " " + m.Now + "/" + m.Max + " Hz")));

            var said = new List<string>();
            var old = Log.Sink;
            try
            {
                Log.Sink = (t, k) => said.Add(k + ": " + t);
                var m = new[] { new MonitorRate { Width = 2560, Height = 1440, Now = 60, Max = 165 }, new MonitorRate { Width = 1920, Height = 1080, Now = 120, Max = 144 },
                                new MonitorRate { Width = 1920, Height = 1080, Now = 60, Max = 60 } };
                Checks.Monitors(m, false);
                Checks.Monitors(m.Take(1), true);
            }
            finally { Log.Sink = old; }
            check(said.Count == 4 && said[0].StartsWith("warn: ") && said[0].Contains("165") && said[1].StartsWith("tip: ") && said[2].StartsWith("ok: ") && said[3].StartsWith("ok: "),
                  "monitor: 60 of 165 Hz — warning, 120 of 144 — tip, full rate and a laptop on battery — fine (" + string.Join(" | ", said.Select(x => x.Split(':')[0])) + ")");
        }

        static void Settings(Action<bool, string> check)
        {
            const string swap = "SwapEffectUpgradeEnable";
            check(WindowedGames.With(null, swap, "1") == "SwapEffectUpgradeEnable=1;" &&
                  WindowedGames.With("VRROptimizeEnable=0;SwapEffectUpgradeEnable=0;", swap, "1") == "VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;" &&
                  WindowedGames.With("SwapEffectUpgradeEnable=1", swap, null) == "" && WindowedGames.Part("a=1;SwapEffectUpgradeEnable=1", swap) == "1",
                  "windowed games: only our part of the line changes");

            string oldPath = WindowedGames.KeyPath, oldDir = Backup.OverrideDir, dir = Path.Combine(Path.GetTempPath(), "go-windowed-" + Guid.NewGuid().ToString("N"));
            string own = Backup.TestKey.Substring(Backup.TestKey.IndexOf('\\') + 1);   // раздел этой самопроверки; настоящая строка Windows — не в нём
            string K = Backup.TestKey + @"\Windowed", V = WindowedGames.ValueName;
            Action<string> set = v => Reg.Set(K, V, v, RegistryValueKind.String);
            Func<string> get = () => Reg.Get(K, V) as string;
            Func<Backup> enable = delegate { var b = Backup.Load(); WindowedGames.Enable(b); b.Save(); return Backup.Load(); };
            var log = Log.Sink;
            try
            {
                Log.Sink = delegate { };
                WindowedGames.KeyPath = K;
                Backup.OverrideDir = dir;
                try { Directory.Delete(dir, true); } catch { }
                Registry.CurrentUser.DeleteSubKeyTree(own, false);

                // было выключено; после программы человек сам включил VRR — возврат его не трогает
                set("VRROptimizeEnable=0;SwapEffectUpgradeEnable=0;");
                var b1 = enable();
                bool on = WindowedGames.On;
                string changed = get();
                set("VRROptimizeEnable=1;SwapEffectUpgradeEnable=1;");
                Actions.Restore(new List<string> { WindowedGames.Group });
                check(on && changed == "VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;" && b1.Groups().Contains(WindowedGames.Group) && get() == "VRROptimizeEnable=1;SwapEffectUpgradeEnable=0;",
                      "windowed games: on → back, other switches stay as the person left them (" + get() + ")");

                // значения не было — после возврата его снова нет
                Reg.Delete(K, V);
                enable();
                string made = get();
                Actions.Restore(new List<string> { WindowedGames.Group });
                check(made == "SwapEffectUpgradeEnable=1;" && get() == null, "windowed games: a value that wasn't there is removed again");

                // включили Auto HDR — ему нужна эта оптимизация
                set("SwapEffectUpgradeEnable=0;");
                enable();
                set("SwapEffectUpgradeEnable=1;AutoHDREnable=1;");
                Actions.Restore(new List<string> { WindowedGames.Group });
                check(get() == "SwapEffectUpgradeEnable=1;AutoHDREnable=1;", "windowed games: Auto HDR keeps it on");

                // подложенная в файл копии строка не проходит
                check(!Backup.IsAllowed(new RegEntry { Path = K, Name = V, Existed = true, Value = "cmd /c calc", Kind = "String", Group = WindowedGames.Group }) &&
                      Backup.IsAllowed(new RegEntry { Path = K, Name = V, Existed = true, Value = "SwapEffectUpgradeEnable=1", Kind = "String", Group = WindowedGames.Group }),
                      "windowed games: a planted value in the backup is refused");

                GpuCard(check, K);
            }
            finally
            {
                WindowedGames.KeyPath = oldPath;
                Backup.OverrideDir = oldDir;
                Log.Sink = log;
                try { Registry.CurrentUser.DeleteSubKeyTree(own, false); } catch { }
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        // Видеокарта для одной программы: в строке Windows есть и другие её настройки, они должны уцелеть
        static void GpuCard(Action<bool, string> check, string key)
        {
            const string Exe = @"C:\Games\x y\Game.exe", Hdr = "AutoHDREnable";
            string oldPath = GpuChoice.KeyPath;
            Action<string> set = v => { if (v == null) Reg.Delete(key, Exe); else Reg.Set(key, Exe, v, RegistryValueKind.String); };
            Func<string> get = () => Reg.Get(key, Exe) as string;
            // было → программа → что поменялось потом (null — ничего) → вернуть как было
            Func<string, string, string> round = delegate(string was, string later)
            {
                set(was);
                var b = Backup.Load();
                bool ok = GpuChoice.UseFast(b, Exe, "gpugames");
                b.Save();
                string mine = get();
                if (later != null) set(later);
                Actions.Restore(new List<string> { "gpugames" });
                return (ok ? "" : "not saved: ") + mine + " > " + (get() ?? "-");
            };
            try
            {
                GpuChoice.KeyPath = key;
                string a = round("AppStatus=4096;", null), b1 = round("AutoHDREnable=1;GpuPreference=1;", null), c = round(null, null);
                check(a == "AppStatus=4096;GpuPreference=2; > AppStatus=4096;" && b1 == "AutoHDREnable=1;GpuPreference=2; > AutoHDREnable=1;GpuPreference=1;" && c == "GpuPreference=2; > -",
                      "graphics card for a game: only our part of the line changes and goes back (" + a + " | " + b1 + " | " + c + ")");
                string later1 = round("AutoHDREnable=0;", "AutoHDREnable=1;GpuPreference=2;"), later2 = round(null, "GpuPreference=2;AppStatus=0;"), reset = round(null, "");
                check(later1.EndsWith(" > AutoHDREnable=1;") && later2.EndsWith(" > AppStatus=0;") && reset.EndsWith(" > -"), "graphics card for a game: what changed later stays (" + later1 + " | " + later2 + " | " + reset + ")");
                string erased = round("AppStatus=0;SpecificAdapter=4318&9861&1;GpuPreference=1073741824;", "GpuPreference=2;");
                check(erased.EndsWith(" > AppStatus=0;SpecificAdapter=4318&9861&1;GpuPreference=1073741824;"), "graphics card for a game: parts erased by older versions come back (" + erased + ")");

                set("AutoHDREnable=1;GpuPreference=2;");
                var again = Backup.Load();
                check(GpuChoice.UseFast(again, Exe, "gpugames") && again.Registry.Count == 0 && WindowedGames.Part(get(), Hdr) == "1", "graphics card for a game: already set — nothing to change or to bring back");
                Func<string, string, bool> allowed = (name, v) => Backup.IsAllowed(new RegEntry { Path = key, Name = name, Existed = true, Value = v, Kind = "String", Group = "gpugames" });
                check(allowed(Exe, "AppStatus=0;") && allowed(Exe, "GpuPreference=2;") && !allowed(Exe, "cmd /c calc") && !allowed(Exe, @"a=C:\x\y.exe") && !allowed(@"C:\Games\x y\Game", "GpuPreference=2;"),
                      "graphics card for a game: only lines of this kind are taken from the backup");
            }
            finally { GpuChoice.KeyPath = oldPath; }
        }
    }
}
