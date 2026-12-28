using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Самопроверка установщика: файлы — во временной папке, окно — за краем экрана и с выдуманной установкой.
    // Настоящую установку (в тестовую папку) проверяет сам установщик: GameOptimizer-Setup.exe --selftest
    static class SetupTests
    {
        public static void Run(Action<bool, string> check)
        {
            Swap(check);
            State(check);
            Window(check);
            Endings(check);
            LastStep(check);
        }

        // Обмен файлов: прежняя программа не пропадает, даже если что-то сорвалось
        static void Swap(Action<bool, string> check)
        {
            string dir = Path.Combine(Path.GetTempPath(), "go-swap-" + Guid.NewGuid().ToString("N")), exe = Path.Combine(dir, "GameOptimizer.exe"), fresh = Path.Combine(dir, "GameOptimizer.new.exe");
            Process running = null;
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(fresh, "one");
                check(Updater.Swap(fresh, exe) == null && File.ReadAllText(exe) == "one" && !File.Exists(fresh), "setup: a new program file takes its place when there was none");
                File.WriteAllText(fresh, "two");
                string aside = Updater.Swap(fresh, exe);
                check(aside != null && File.ReadAllText(exe) == "two" && File.ReadAllText(aside) == "one", "setup: the previous file is kept aside until the new one is in place");
                bool threw = false;
                try { Updater.Swap(fresh, exe); } catch { threw = true; }   // нового файла нет
                check(threw && File.ReadAllText(exe) == "two", "setup: the exchange failed — the previous program is back in its place");

                // программа открыта: её файл уходит в сторону, новый встаёт на место; установщик рядом — не программа, его не трогаем
                File.Delete(exe);
                File.Copy(Util.SysPath("ping.exe"), exe);
                running = Process.Start(new ProcessStartInfo(exe, "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
                Thread.Sleep(200);
                File.WriteAllText(fresh, "three");
                Updater.Swap(fresh, exe);
                File.WriteAllText(Path.Combine(dir, "GameOptimizer-Setup.exe"), "x");
                File.WriteAllText(Path.Combine(dir, "GameOptimizer notes.exe"), "x");
                check(!running.HasExited && File.ReadAllText(exe) == "three", "setup: the open program does not get in the way of the new file");
                Install.DeleteOwnFiles(dir, false);
                var left = Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
                check(string.Join(" | ", left) == "GameOptimizer notes.exe | GameOptimizer-Setup.exe | GameOptimizer.old2.exe" && !running.HasExited,
                      "setup: only the program leaves the old folder, not the installer next to it or a file in use (" + string.Join(" | ", left) + ")");
            }
            catch (Exception ex) { check(false, "setup swap: " + ex); }
            finally
            {
                try { if (running != null) { running.Kill(); running.WaitForExit(3000); running.Dispose(); } } catch { }
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        static void State(Action<bool, string> check)
        {
            Func<string, SetupState> old = v => new SetupState { Dir = @"C:\Test", OldDir = v == null ? null : @"C:\Test", Old = v };
            check(old(null).Title == "Установка" && old("1.2").Title == "Обновление" && old(BuildInfo.Version).Title == "Переустановка" && old("99.1").Title == "Установка" && old("99.1").About.Contains("99.1"),
                  "setup: title for a new install, an update, the same version and a newer one");
            var s = old("1.2");
            bool quiet = s.Tip == null;
            s.AppOpen = true;
            string open = s.Tip;
            s.Moving = true;
            check(quiet && open != null && s.Tip != null && s.Tip.Contains("Program Files") && s.Tip != open, "setup: warns only when the program is open or moves");
            var steps = Install.Steps(null, @"C:\Test", false);
            check(steps.Length == 3 && Install.Steps(@"C:\test\", @"C:\Test", false).Length == 3 && Install.Steps(@"C:\Old", @"C:\Test", true).Length == 5, "setup: steps — the old copy and the driver only when they are there");
            check(Privacy.Icons.Length == Privacy.Lines.Length, "setup: every paragraph of the privacy policy has its icon");
            string from = null, sys = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            try { from = FolderPicker.Ready(sys); } catch (Exception ex) { from = ex.Message; }
            check(string.Equals(from, sys, StringComparison.OrdinalIgnoreCase), "setup: the folder window opens in the right folder (" + from + ")");
        }

        // Полный путь: без согласия не ставит, политика открывается и принимается, установка идёт по шагам, программа запускается
        static void Window(Action<bool, string> check)
        {
            bool motion = Motion.On;
            string launched = null;
            SetupChoice got = null;
            Motion.On = true;   // настоящее движение и настоящий таймер
            try
            {
                using (var f = Offscreen(new SetupState { Dir = @"C:\Test\GameOptimizer", Driver = true }, delegate(SetupChoice c, Action<int> step, Action<string> say) { got = c; for (int i = 0; i < 3; i++) step(i); return null; }, exe => launched = exe))
                {
                    var box = All(f).OfType<TickBox>().Single();
                    var policy = All(f).OfType<ScrollCard>().Single();
                    RoundButton main = Button(f, "Установить"), second = Button(f, "Отмена"), read = Button(f, "Прочитать");
                    var hint = All(f).OfType<TextLabel>().Single();
                    check(Wait(() => box.Visible && read.Visible && !f.Moving, 3500), "setup window: opens, the switches are there, and the animation stops");
                    main.PerformClick();
                    check(hint.Visible && got == null && Wait(() => !f.Moving, 1500), "setup window: without consent nothing starts, the window says why");
                    f.TakeFolder(Path.GetTempPath());   // сюда может писать любая программа
                    bool still = Wait(() => !f.Moving, 1500), warned = hint.Visible;
                    check(still && warned && hint.Top >= Ui.Px(6) && hint.Bottom <= hint.Parent.Height - Ui.Px(6) && hint.Right <= main.Left - Ui.Px(8),
                          "setup window: a folder anyone can write to — the warning fits beside the buttons (" + hint.Bounds + ")");
                    f.TakeFolder(Install.DefaultDir);
                    check(!hint.Visible, "setup window: a protected folder — no warning");
                    f.TakeFolder(@"C:\Test");   // к выбранной папке само добавится GameOptimizer
                    read.PerformClick();
                    check(Wait(() => policy.Visible && !read.Visible && !f.Moving, 1500) && main.Text == "Принимаю" && second.Text == "Назад", "setup window: the privacy policy opens in the same window");
                    second.PerformClick();
                    check(Wait(() => box.Visible && !policy.Visible && !f.Moving, 1500) && !box.Checked && main.Text == "Установить", "setup window: going back does not accept the policy");
                    read.PerformClick();
                    Wait(() => policy.Visible && !f.Moving, 1500);
                    main.PerformClick();
                    check(Wait(() => box.Visible && !f.Moving, 1500) && box.Checked && !hint.Visible, "setup window: «I agree» goes back with the box ticked");
                    main.PerformClick();
                    f.Close();   // во время установки окно не закрывается
                    bool stays = f.Visible && !main.Enabled;
                    bool finished = Wait(() => launched != null, 6000);
                    check(stays && finished && launched == @"C:\Test\GameOptimizer\GameOptimizer.exe" && !f.Visible && got != null && got.Desktop && got.Launch && !got.Driver && got.Dir == @"C:\Test\GameOptimizer",
                          "setup window: installs step by step, can't be closed meanwhile, then opens the program and closes itself");
                }
            }
            catch (Exception ex) { check(false, "setup window: " + ex); }
            finally { Motion.On = motion; }
        }

        // Чем ещё может кончиться: ошибка и вторая попытка, драйвер не поставился, программа уже открыта
        static void Endings(Action<bool, string> check)
        {
            bool motion = Motion.On;
            int stepMs = FlowForm.StepMs, stayMs = FlowForm.StayMs, tries = 0;
            string launched = null;
            Motion.On = false;
            FlowForm.StepMs = 20;
            FlowForm.StayMs = 200;
            try
            {
                using (var f = Offscreen(new SetupState { Dir = @"C:\Test", Accepted = true }, delegate(SetupChoice c, Action<int> step, Action<string> say) { step(0); if (++tries < 3) throw new IOException("диск"); step(1); step(2); return null; }, exe => launched = exe))
                {
                    var toggles = All(f).OfType<KeySwitch>().Where(t => !(t is TickBox)).ToArray();
                    RoundButton main = Button(f, "Установить"), second = Button(f, "Отмена");
                    Wait(() => toggles[0].Visible, 1000);
                    toggles[1].Checked = false;   // не запускать
                    main.PerformClick();
                    bool failed = Wait(() => main.Text == "Ещё раз" && main.Enabled, 2000);
                    main.PerformClick();
                    failed &= Wait(() => tries == 2 && main.Text == "Ещё раз" && main.Enabled, 2000);
                    second.PerformClick();
                    bool back = Wait(() => toggles[0].Visible, 1000) && main.Text == "Установить" && second.Text == "Отмена";
                    main.PerformClick();
                    bool good = Wait(() => main.Text == "Запустить" && main.Enabled, 2000);
                    check(failed && back && good && tries == 3 && launched == null, "setup window: after an error one can try again or go back and change the settings");
                    main.PerformClick();
                    check(launched == @"C:\Test\GameOptimizer.exe" && !f.Visible, "setup window: without the launch switch the program opens only by the button");
                }

                launched = null;
                using (var f = Offscreen(new SetupState { Dir = @"C:\Test", Accepted = true, Driver = true }, delegate(SetupChoice c, Action<int> step, Action<string> say) { for (int i = 0; i < 4; i++) step(i); say("Скачиваю PawnIO…"); step(-1); return "нет связи"; }, exe => launched = exe))
                {
                    RoundButton main = Button(f, "Установить");
                    All(f).OfType<KeySwitch>().Last(t => !(t is TickBox)).Checked = true;   // переключатель драйвера — последний
                    main.PerformClick();
                    bool stays = Wait(() => main.Text == "Запустить" && main.Enabled, 2000);
                    Wait(() => launched != null, 500);   // дольше, чем ждёт окно перед запуском
                    check(stays && launched == null && f.Visible, "setup window: the driver did not install — the window stays, so the reason can be read");
                }

                using (var f = Offscreen(new SetupState { Dir = @"C:\Test", OldDir = @"C:\Test", Old = "1.2", Accepted = true, AppOpen = true }, delegate(SetupChoice c, Action<int> step, Action<string> say) { step(0); return null; }, exe => launched = exe))
                {
                    RoundButton main = Button(f, "Обновить"), second = Button(f, "Отмена");
                    main.PerformClick();
                    bool done = Wait(() => second.Text == "Закрыть" && second.Enabled, 2000);
                    Wait(() => launched != null, 500);
                    check(done && !main.Visible && launched == null, "setup window: the program is open — no second copy is started");
                }
            }
            catch (Exception ex) { check(false, "setup window, endings: " + ex); }
            finally { Motion.On = motion; FlowForm.StepMs = stepMs; FlowForm.StayMs = stayMs; }
        }

        // Движение может закончиться посреди шага: переключатели всё равно должны появиться, а таймер — остановиться (как у окна удаления)
        static void LastStep(Action<bool, string> check)
        {
            bool motion = Motion.On;
            int stuck = 0, most = 0;
            Motion.On = true;
            try
            {
                using (var f = Offscreen(new SetupState { Dir = @"C:\Test" }, (c, step, say) => null, delegate { }))
                {
                    var box = All(f).OfType<TickBox>().Single();
                    Motion.FakeDrift = 1;
                    for (int i = 0; i < 12; i++)
                    {
                        Motion.FakeNow = 1000;
                        most = Math.Max(most, f.Replay(i));
                        if (!box.Visible || f.Moving) stuck++;
                    }
                }
                check(stuck == 0 && most > 10 && most < 5000, "setup window: the last step is never skipped, whenever the movement ends (" + stuck + " of 12 stuck, " + most + " steps)");
            }
            catch (Exception ex) { check(false, "setup window, last step: " + ex); }
            finally { Motion.FakeNow = -1; Motion.FakeDrift = 0; Motion.On = motion; }
        }

        static SetupForm Offscreen(SetupState s, Func<SetupChoice, Action<int>, Action<string>, string> install, Action<string> launch)
        {
            var f = new SetupForm(s, install, launch) { StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(-30000, -30000), ShowInTaskbar = false };
            f.Show();
            return f;
        }

        internal static RoundButton Button(Control f, string text) { return All(f).OfType<RoundButton>().Single(b => b.Text == text); }
        internal static IEnumerable<Control> All(Control c) { return c.Controls.Cast<Control>().SelectMany(x => new[] { x }.Concat(All(x))); }

        internal static bool Wait(Func<bool> done, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { Application.DoEvents(); if (done()) return true; Thread.Sleep(5); }
            return false;
        }
    }
}
