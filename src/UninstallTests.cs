using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Самопроверка удаления: файлы — во временной папке, окно — за краем экрана и с выдуманным удалением
    static class UninstallTests
    {
        public static void Run(Action<bool, string> check)
        {
            Files(check);
            Window(check);
            LastStep(check);
        }

        static void Files(Action<bool, string> check)
        {
            string root = Path.Combine(Path.GetTempPath(), "go-uninstall-" + Guid.NewGuid().ToString("N")), all = Path.Combine(root, "all"), own = Path.Combine(root, "own");
            Func<string[]> aside = () => Directory.GetFiles(Path.GetTempPath(), "GameOptimizer-removed-*.exe");
            var before = aside();
            Process running = null;
            try
            {
                foreach (var dir in new[] { all, own })
                    foreach (var f in new[] { "GameOptimizer.exe", "GameOptimizer.old.exe", @"presentmon\PresentMon.exe", @"presentmon\LICENSE.txt", @"presentmon\THIRD_PARTY.txt", @"pawnio\IntelMSR.bin", @"pawnio\AMDFamily17.bin", @"pawnio\COPYING.txt" })
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, f)));
                        File.WriteAllText(Path.Combine(dir, f), "x");
                    }
                Directory.CreateDirectory(Path.Combine(own, "models"));
                File.WriteAllText(Path.Combine(own, "models", "quest2.fbx"), "x");
                File.WriteAllText(Path.Combine(own, "pawnio", "my.txt"), "x");
                Install.DeleteOwnFiles(all);
                Install.DeleteOwnFiles(own);
                check(!Directory.Exists(all), "uninstall: the program's folder goes away together with presentmon and pawnio");
                var left = Directory.GetFiles(own, "*", SearchOption.AllDirectories).Select(f => f.Substring(own.Length + 1)).OrderBy(f => f).ToArray();
                check(string.Join(" ", left) == @"models\quest2.fbx pawnio\my.txt", "uninstall: the person's own files stay (" + string.Join(" ", left) + ")");

                // работающая программа: файл уходит из папки, хотя процесс ещё жив
                string busy = Path.Combine(root, "busy"), exe = Path.Combine(busy, "GameOptimizer.exe");
                Directory.CreateDirectory(busy);
                File.Copy(Util.SysPath("ping.exe"), exe);
                running = Process.Start(new ProcessStartInfo(exe, "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
                Thread.Sleep(200);
                Install.DeleteOwnFiles(busy);
                check(!running.HasExited && !Directory.Exists(busy), "uninstall: the running program's file leaves the folder, and the folder is removed");
            }
            catch (Exception ex) { check(false, "uninstall files: " + ex.Message); }
            finally
            {
                try { if (running != null) { running.Kill(); running.WaitForExit(3000); running.Dispose(); } } catch { }
                foreach (var f in aside().Except(before)) { try { File.Delete(f); } catch { } }   // только то, что появилось сейчас
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static void Window(Action<bool, string> check)
        {
            bool motion = Motion.On, open = true;
            bool? keptHistory = null;
            var steps = new List<int>();
            Motion.On = true;   // настоящее движение и настоящий таймер
            try
            {
                using (var f = new UninstallForm(new List<UninstallItem> { new UninstallItem("\uE71D", "Программа", folder: @"C:\Test") }, new List<UninstallItem>(), () => open,
                    delegate(bool keep, Action<int> step) { keptHistory = keep; for (int i = 0; i < 3; i++) { step(i); lock (steps) steps.Add(i); } return ""; }))
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new System.Drawing.Point(-30000, -30000);
                    f.ShowInTaskbar = false;
                    f.Show();
                    var all = All(f).ToList();
                    var toggle = all.OfType<ToggleSwitch>().Single();
                    var remove = all.OfType<RoundButton>().Single(b => b.Text == "Удалить");
                    var close = all.OfType<RoundButton>().Single(b => b.Text == "Отмена");
                    var warn = all.OfType<TextLabel>().Single();
                    check(Wait(() => toggle.Visible && !f.Moving, 2000), "uninstall window: opens, the switch is there, and the animation stops");
                    toggle.Checked = true;
                    bool moved = f.Moving;
                    check(moved && Wait(() => !f.Moving, 2000), "uninstall window: the history row moves to the other card and stops");
                    remove.PerformClick();
                    Wait(() => warn.Visible, 1000);
                    check(warn.Visible && keptHistory == null && remove.Enabled, "uninstall window: while the app is open nothing is removed, the window says to close it");
                    open = false;
                    remove.PerformClick();
                    bool locked = !close.Enabled;
                    f.Close();   // во время удаления окно не закрывается
                    bool stays = f.Visible;
                    bool finished = Wait(() => close.Text == "Закрыть" && close.Enabled && !f.Moving, 6000);
                    check(locked && stays && finished && keptHistory == true && steps.Count == 3 && !remove.Visible, "uninstall window: goes through three steps, can't be closed meanwhile, ends with the result and rests");
                    close.PerformClick();
                    check(!f.Visible, "uninstall window: closes with its button");
                }
            }
            catch (Exception ex) { check(false, "uninstall window: " + ex); }
            finally { Motion.On = motion; }
        }

        // Движение может закончиться посреди шага. Страница и тогда должна дойти до конца: переключатель на месте, таймер стоит.
        // Время идёт с каждым обращением к часам, а первый шаг опаздывает по-разному — конец движения попадает в разные места шага
        static void LastStep(Action<bool, string> check)
        {
            bool motion = Motion.On;
            int stuck = 0, most = 0;
            Motion.On = true;
            try
            {
                using (var f = new UninstallForm(new List<UninstallItem> { new UninstallItem("\uE71D", "Программа", folder: @"C:\Test") }, new List<UninstallItem>(), null, (keep, step) => ""))
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new System.Drawing.Point(-30000, -30000);
                    f.ShowInTaskbar = false;
                    f.Show();
                    var toggle = All(f).OfType<ToggleSwitch>().Single();
                    Motion.FakeDrift = 1;
                    for (int i = 0; i < 12; i++)
                    {
                        Motion.FakeNow = 1000;
                        most = Math.Max(most, f.Replay(i));
                        if (!toggle.Visible || f.Moving) stuck++;
                    }
                }
                check(stuck == 0 && most > 10 && most < 5000, "uninstall window: the last step is never skipped, whenever the movement ends (" + stuck + " of 12 stuck, " + most + " steps)");
            }
            catch (Exception ex) { check(false, "uninstall window, last step: " + ex); }
            finally { Motion.FakeNow = -1; Motion.FakeDrift = 0; Motion.On = motion; }
        }

        static IEnumerable<Control> All(Control c) { return c.Controls.Cast<Control>().SelectMany(x => new[] { x }.Concat(All(x))); }

        static bool Wait(Func<bool> done, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { Application.DoEvents(); if (done()) return true; Thread.Sleep(5); }
            return false;
        }
    }
}
