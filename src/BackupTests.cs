using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace VrOptimizer
{
    // Копия прежних настроек (backup.json) не должна пропасть, если файл на миг занят другой программой или другим потоком.
    // Всё во временной папке и в своём разделе реестра; настоящую копию проверка не трогает
    static class BackupTests
    {
        public static void Run(Action<bool, string> check)
        {
            int tries = Util.BusyTries;
            string old = Backup.OverrideDir, dir = Path.Combine(Path.GetTempPath(), "go-backup-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                Backup.OverrideDir = dir;
                Reg.Set(Backup.TestKey, "First", 1, RegistryValueKind.DWord);    // программа уже поменяла: было 5, стало 1
                Reg.Set(Backup.TestKey, "Second", 7, RegistryValueKind.DWord);

                // обычный файл проверка на подмену не трогает, жёсткую ссылку на чужой файл убирает, а сам чужой файл остаётся
                string plain = Path.Combine(dir, "plain.txt"), alien = Path.Combine(dir, "alien.txt"), linked = Path.Combine(dir, "linked.txt");
                File.WriteAllText(plain, "plain");
                File.WriteAllText(alien, "alien");
                bool made = CreateHardLink(linked, alien, IntPtr.Zero);
                bool safe = Util.SafeToWrite(plain) && Util.SafeToWrite(linked);
                check(safe && File.Exists(plain) && File.ReadAllText(plain) == "plain", "write check: an ordinary file is left alone, not deleted before every write");
                check(!made || (!File.Exists(linked) && File.ReadAllText(alien) == "alien"), "write check: a hard link to someone else's file is removed, that file stays" + (made ? "" : " (no hard links here)"));
                for (int i = 1; i <= 3; i++) ErrorLog.Write("test error " + i, new Exception("x"));
                string log = File.ReadAllText(ErrorLog.FilePath);
                check(log.Contains("test error 1") && log.Contains("test error 3"), "error log keeps earlier errors, not only the last one");

                // файл занят на треть секунды: дождаться и прочитать, а не начинать копию заново
                Fresh();
                Backup b;
                using (Hold(Backup.FilePath, 300)) b = Backup.Load();
                Try(() => b.SetReg(Backup.TestKey, "Second", 1, RegistryValueKind.DWord, "gamemode", ""));
                check(Kept() && Reg.GetInt(Backup.TestKey, "Second") == 1, "backup: a file that is busy for a moment is waited for, the previous values stay in it (" + Text() + ")");

                // так же ждём настройки ноутбука, разгона и историю игр: иначе они сбросились бы или затёрлись
                string laptop = Path.Combine(dir, "laptop.json"), tuning = Path.Combine(dir, "tuning.json");
                File.WriteAllText(laptop, "{\"ChargeLimit\":80}");
                File.WriteAllText(tuning, "{\"Mode\":\"turbo\",\"FanTaken\":true}");
                GameHistory.Add(new GameReport { Game = "Old" });
                using (Hold(laptop, 200)) Laptop.Load();
                using (Hold(tuning, 200)) Tuning.Load();
                using (Hold(GameHistory.FilePath, 200)) GameHistory.Add(new GameReport { Game = "New" });
                string games = string.Join(",", GameHistory.Load().Select(g => g.Game));
                check(Laptop.ChargeLimit == 80 && Tuning.Mode == "turbo" && Tuning.FanTaken && games == "Old,New",
                      "settings files that are busy for a moment are waited for: laptop, tuning, game history (" + Laptop.ChargeLimit + ", " + Tuning.Mode + ", " + games + ")");

                // файл занят надолго: ничего не меняем и поверх него не пишем
                Util.BusyTries = 3;
                using (Hold(GameHistory.FilePath, -1)) GameHistory.Add(new GameReport { Game = "Lost" });
                check(GameHistory.Load().Count == 2, "game history: earlier reports stay when the file can't be read");
                Fresh();
                Reg.Set(Backup.TestKey, "Second", 7, RegistryValueKind.DWord);
                using (Hold(Backup.FilePath, -1)) b = Backup.Load();
                bool refused = !Try(() => b.SetReg(Backup.TestKey, "Second", 1, RegistryValueKind.DWord, "gamemode", ""));
                bool again = !Try(() => b.SetReg(Backup.TestKey, "Second", 1, RegistryValueKind.DWord, "gamemode", ""));
                check(refused && again && Kept() && Reg.GetInt(Backup.TestKey, "Second") == 7, "backup: while the file can't be read nothing is changed and it is not overwritten (" + Text() + ")");
                check(!b.IsEmpty, "backup: a file that can't be read is not taken for \"nothing to restore\"");

                // прежнее значение не записалось — и сама настройка не меняется, даже со второй попытки
                Fresh();
                b = Backup.Load();
                bool first, second;
                using (Hold(Backup.FilePath, -1))
                {
                    first = Try(() => b.SetReg(Backup.TestKey, "Second", 1, RegistryValueKind.DWord, "gamemode", ""));
                    second = Try(() => b.SetReg(Backup.TestKey, "Second", 1, RegistryValueKind.DWord, "gamemode", ""));
                }
                check(!first && !second && Reg.GetInt(Backup.TestKey, "Second") == 7, "backup: a setting is not changed until its previous value is saved");

                // человеку говорим правду, а не «возвращать нечего» и не «готово»; ждём только один раз, чтобы окно не подвисало
                Fresh();
                Util.BusyTries = 10;
                foreach (var act in new Dictionary<string, Action> { { "restore", () => Actions.Restore(null) }, { "boost", () => Actions.Optimize(false, false, false, false) },
                                                                     { "free memory", () => Memory.Free(new List<MemItem>()) } })
                {
                    var said = new List<string>();
                    var sink = Log.Sink;
                    Log.Sink = (t, k) => { if (k != "head") said.Add(Lang.T(t)); };
                    try { using (Hold(Backup.FilePath, -1)) act.Value(); }
                    finally { Log.Sink = sink; }
                    check(said.Count == 1 && said[0] == Lang.T(Backup.UnreadText), "backup can't be read, " + act.Key + ": says so and stops (" + string.Join(" | ", said) + ")");
                }
                var sw = System.Diagnostics.Stopwatch.StartNew();
                using (Hold(Backup.FilePath, -1)) for (int i = 0; i < 5; i++) Backup.Load();
                check(sw.ElapsedMilliseconds < 400, "backup: a file that stays busy doesn't hold the window up every time (" + sw.ElapsedMilliseconds + " ms for five reads)");
                check(Kept(), "backup: it is read again as soon as the file is free");

                // повреждённую копию не удалось отложить рядом: тоже не затираем
                File.WriteAllText(Backup.FilePath, "{ not json");
                Directory.CreateDirectory(Backup.FilePath + ".broken");
                b = Backup.Load();
                check(b.Damaged && !Try(b.Save) && File.ReadAllText(Backup.FilePath) == "{ not json", "damaged backup: not overwritten when it couldn't be kept aside");
                Directory.Delete(Backup.FilePath + ".broken");

                // «Проверка программы»: занятый файл — не повреждённый
                File.WriteAllText(laptop, "{}");
                using (Hold(laptop, -1))
                {
                    var lines = SelfCheck.Run(false).Where(l => l.Text.Contains("laptop.json")).Select(l => l.Text).ToList();
                    check(lines.Count == 1 && lines[0] == Lang.F("Файл настроек {0} занят другой программой — проверить его не вышло.", "laptop.json"), "app check: a busy settings file is not called damaged (" + string.Join(" | ", lines) + ")");
                }

                // одни потоки читают копию, другой в это время пишет: чтение не видит пустоты, запись не срывается,
                // а чужая программа (последний поток) ни разу не застаёт папку без файла
                Fresh();
                int empty = 0, failed = 0, reads = 0, missing = 0;
                bool stop = false;
                var readers = Enumerable.Range(0, 3).Select(i => new Thread(() =>
                {
                    while (!stop) { var x = Backup.Load(); Interlocked.Increment(ref reads); if (x.Registry.Count == 0) Interlocked.Increment(ref empty); }
                }) { IsBackground = true }).ToList();
                string file = Backup.FilePath;
                readers.Add(new Thread(() => { while (!stop) if (!File.Exists(file)) missing++; }) { IsBackground = true });
                foreach (var t in readers) t.Start();
                b = Backup.Load();
                var until = DateTime.UtcNow.AddSeconds(0.7);
                int writes = 0;
                while (DateTime.UtcNow < until) { writes++; if (!Try(b.Save)) failed++; }
                stop = true;
                foreach (var t in readers) t.Join(3000);
                check(empty == 0 && failed == 0 && missing == 0 && reads > 20 && writes > 5,
                      "backup: reading and writing at the same time (" + reads + " reads, " + empty + " empty; " + writes + " writes, " + failed + " failed; missing " + missing + " times)");
            }
            catch (Exception ex) { check(false, "backup tests: " + ex); }
            finally
            {
                Util.BusyTries = tries;
                Backup.OverrideDir = old;
                Backup.DamagedCopy = null;
                Laptop.Load();
                Tuning.Load();
                try { Registry.CurrentUser.DeleteSubKeyTree(Backup.TestKey.Substring(@"HKCU:\".Length), false); } catch { }
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern bool CreateHardLink(string link, string existing, IntPtr security);

        // Копия с одной записью: «First» до программы было 5
        static void Fresh()
        {
            foreach (var f in Directory.GetFiles(Backup.DirPath)) File.Delete(f);
            var b = new Backup();
            b.Registry.Add(new RegEntry { Path = Backup.TestKey, Name = "First", Existed = true, Value = 5, Kind = "DWord", Group = "gamemode", Title = "" });
            b.Save();
        }

        static bool Kept()
        {
            var e = Backup.Load().Registry.FirstOrDefault(r => r.Name == "First");
            return e != null && Convert.ToInt32(e.Value) == 5;
        }

        static string Text() { return string.Join(",", Backup.Load().Registry.Select(r => r.Name + "=" + r.Value)); }

        static bool Try(Action a) { try { a(); return true; } catch (Exception) { return false; } }

        // Держит файл, как это делает чужая программа: ms миллисекунд или, если -1, до Dispose
        static IDisposable Hold(string file, int ms)
        {
            var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            if (ms >= 0) new Timer(delegate { fs.Dispose(); }, null, ms, Timeout.Infinite);
            return fs;
        }
    }
}
