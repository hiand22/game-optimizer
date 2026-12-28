using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Самопроверка обновления: окно — за краем экрана, скачивание и новая версия — выдуманные, файлы — во временной папке.
    // Проверку скачанного файла (контрольная сумма, подпись) смотрит SessionTests, обмен файлов — SetupTests
    static class UpdateTests
    {
        public static void Run(Action<bool, string> check)
        {
            Window(check);
            Cancel(check);
            Fail(check);
            AfterRestart(check);
            Rollback(check);
            StopDownload(check);
            Card(check);
        }

        static OnlineRelease Release(string notes = "## Что нового\n- Первое\n- Второе") { return new OnlineRelease { Version = "99.1", Size = 3460301, Notes = notes }; }

        // Полный путь: что нового → скачивание → проверка → обмен → новая версия открыта, это окно закрылось само
        static void Window(Action<bool, string> check)
        {
            bool motion = Motion.On;
            Motion.On = true;   // настоящее движение и настоящий таймер
            var order = new List<string>();
            string place = null;
            var gate = new ManualResetEvent(false);
            try
            {
                using (var f = Offscreen(new UpdateForm(Release(), delegate(Action<int> step, Action<double, string> progress, CancellationToken stop)
                {
                    step(0); order.Add("0");
                    progress(0.5, "1,7 из 3,3 МБ");
                    gate.WaitOne(5000);
                    step(1); order.Add("1");
                    step(2); order.Add("2");
                }, p => { place = p; order.Add("open"); })))
                {
                    var news = SetupTests.All(f).OfType<ScrollCard>().Single();
                    RoundButton main = SetupTests.Button(f, "Обновить"), second = SetupTests.Button(f, "Позже");
                    check(SetupTests.Wait(() => news.Visible && !f.Moving, 3500) && news.AccessibleName.Contains("Второе") && news.Bottom <= news.Parent.Height && order.Count == 0,
                          "update window: opens with what's new, nothing is downloaded until the button is pressed");
                    main.PerformClick();
                    bool began = SetupTests.Wait(() => order.Count == 1, 2000) && !news.Visible && !main.Visible && second.Visible && second.Enabled && second.Text == "Отмена";
                    gate.Set();
                    bool locked = SetupTests.Wait(() => !second.Enabled, 3000);   // дальше отменять поздно
                    bool closed = SetupTests.Wait(() => !f.Visible, 6000);
                    check(began && locked && closed && f.DialogResult == DialogResult.OK && string.Join(" ", order) == "0 1 2 open",
                          "update window: download, check, exchange, then the new version opens and this window closes (" + string.Join(" ", order) + ")");
                    int[] n = place == null ? new int[0] : place.Split(',').Select(int.Parse).ToArray();
                    check(n.Length == 5 && n[2] == f.ClientSize.Width && n[3] == f.ClientSize.Height && n[4] > 0, "update window: the new version is told where this window is (" + place + ")");
                }
            }
            catch (Exception ex) { check(false, "update window: " + ex); }
            finally { Motion.On = motion; gate.Dispose(); }
        }

        // Передумать можно, пока идёт скачивание: кнопкой и крестиком. Окно возвращается к началу, и обновить можно снова
        static void Cancel(Action<bool, string> check)
        {
            bool motion = Motion.On;
            Motion.On = false;
            int stepMs = FlowForm.StepMs, tries = 0, opened = 0;
            FlowForm.StepMs = 20;
            try
            {
                using (var f = Offscreen(new UpdateForm(Release(), delegate(Action<int> step, Action<double, string> progress, CancellationToken stop)
                {
                    step(0); tries++;
                    if (tries < 3) { stop.WaitHandle.WaitOne(5000); throw new WebException("aborted"); }
                    step(1); step(2);
                }, p => opened++)))
                {
                    RoundButton main = SetupTests.Button(f, "Обновить"), second = SetupTests.Button(f, "Позже");
                    var news = SetupTests.All(f).OfType<ScrollCard>().Single();
                    Func<bool> back = () => main.Visible && main.Enabled && main.Text == "Обновить" && second.Text == "Позже" && news.Visible;
                    main.PerformClick();
                    SetupTests.Wait(() => tries == 1, 1000);
                    second.PerformClick();
                    bool byButton = SetupTests.Wait(back, 2000);
                    main.PerformClick();
                    SetupTests.Wait(() => tries == 2, 1000);
                    f.Close();
                    bool byCross = SetupTests.Wait(back, 2000) && f.Visible;
                    check(byButton && byCross && opened == 0, "update window: the download can be cancelled with the button or the cross, then the window is back at the start");
                    main.PerformClick();
                    check(SetupTests.Wait(() => !f.Visible, 3000) && opened == 1 && tries == 3, "update window: after a cancel one can still update");
                }
            }
            catch (Exception ex) { check(false, "update window, cancel: " + ex); }
            finally { Motion.On = motion; FlowForm.StepMs = stepMs; }
        }

        static void Fail(Action<bool, string> check)
        {
            bool motion = Motion.On;
            Motion.On = false;
            int stepMs = FlowForm.StepMs, tries = 0;
            FlowForm.StepMs = 20;
            try
            {
                using (var f = Offscreen(new UpdateForm(Release(""), delegate(Action<int> step, Action<double, string> progress, CancellationToken stop) { step(0); tries++; throw new IOException("файл скачался не полностью"); }, delegate { })))
                {
                    RoundButton main = SetupTests.Button(f, "Обновить"), second = SetupTests.Button(f, "Позже");
                    check(!SetupTests.All(f).OfType<ScrollCard>().Any(), "update window: a release without a description has no empty list");
                    main.PerformClick();
                    bool failed = SetupTests.Wait(() => main.Text == "Ещё раз" && main.Enabled && second.Text == "Закрыть", 2000);
                    main.PerformClick();
                    failed &= SetupTests.Wait(() => tries == 2 && main.Text == "Ещё раз" && second.Text == "Закрыть", 2000);
                    second.PerformClick();
                    check(failed && !f.Visible && f.DialogResult != DialogResult.OK, "update window: after an error one can try again or close it, the program stays open");
                }
            }
            catch (Exception ex) { check(false, "update window, error: " + ex); }
            finally { Motion.On = motion; FlowForm.StepMs = stepMs; }
        }

        // Новая версия: окно встаёт на место прежнего, доделывает два шага и остаётся на экране, пока программа не откроется
        static void AfterRestart(Action<bool, string> check)
        {
            bool motion = Motion.On;
            int stepMs = FlowForm.StepMs, stayMs = FlowForm.StayMs;
            Motion.On = false;
            FlowForm.StepMs = 20;
            FlowForm.StayMs = 200;
            try
            {
                var at = Screen.PrimaryScreen.WorkingArea;
                Size old;
                using (var f = new UpdateForm(Release(), null, null)) old = f.ClientSize;
                string place = (at.X + 40) + "," + (at.Y + 30) + "," + old.Width + "," + old.Height + ",1500";
                using (var f = new UpdateForm(place, step => { }))
                    check(f.Location == new Point(at.X + 40, at.Y + 30) && f.ClientSize == old && f.StartPosition == FormStartPosition.Manual && f.TopMost, "update window: the new version puts its window exactly over the previous one");
                int bad = 0;
                foreach (var p in new[] { "", "1,2,3", "x,y,z,q,w", "-30000,-30000," + old.Width + "," + old.Height + ",0", "40,40,100,100,0", "40,40," + old.Width + ",99999,0" })
                    using (var f = new UpdateForm(p, step => { })) if (f.StartPosition != FormStartPosition.CenterScreen || f.ClientSize.Height < Ui.Px(300)) bad++;
                check(bad == 0, "update window: a wrong place is ignored, the window opens in the middle (" + bad + " bad)");

                var order = new List<int>();
                using (var f = new UpdateForm((string)null, delegate(Action<int> step) { step(0); order.Add(0); step(1); order.Add(1); throw new IOException("файл занят"); }))
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(-30000, -30000);
                    f.ShowInTaskbar = false;
                    var sw = Stopwatch.StartNew();
                    f.RunToEnd();
                    check(order.Count == 2 && f.Visible && sw.ElapsedMilliseconds < 4000, "update window: after the restart it finishes and stays until the program opens, even if an old file could not be removed (" + sw.ElapsedMilliseconds + " ms)");
                    f.Close();
                    check(!f.Visible, "update window: it can be closed when the program is open");
                }
            }
            catch (Exception ex) { check(false, "update window, restart: " + ex); }
            finally { Motion.On = motion; FlowForm.StepMs = stepMs; FlowForm.StayMs = stayMs; }
        }

        // Новая версия закрылась сразу после запуска — прежний файл возвращается; работает, но окна ещё нет — всё в порядке
        static void Rollback(Action<bool, string> check)
        {
            string dir = Path.Combine(Path.GetTempPath(), "go-open-" + Guid.NewGuid().ToString("N")), exe = Path.Combine(dir, "GameOptimizer.exe"), aside = Path.Combine(dir, "GameOptimizer.old.exe");
            Process alive = null;
            Func<string, string, Process> run = (file, args) => Process.Start(new ProcessStartInfo(Util.SysPath(file), args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            try
            {
                Directory.CreateDirectory(dir);
                Action files = delegate { File.WriteAllText(exe, "new"); File.WriteAllText(aside, "old"); };
                string why = null;
                files();
                try { Updater.OpenNew(() => run("cmd.exe", "/c exit 1"), exe, aside, 5000); } catch (IOException ex) { why = ex.Message; }
                check(why != null && File.ReadAllText(exe) == "old" && !File.Exists(aside), "update: the new version closed at once — the previous file is back");
                files();
                why = null;
                try { Updater.OpenNew(delegate { throw new System.ComponentModel.Win32Exception(225); }, exe, aside, 5000); } catch (IOException ex) { why = ex.Message; }
                check(why != null && File.ReadAllText(exe) == "old", "update: the new version was not allowed to start — the previous file is back");
                files();
                Updater.OpenNew(() => alive = run("ping.exe", "-n 30 127.0.0.1"), exe, aside, 300);
                check(File.ReadAllText(exe) == "new" && File.Exists(aside), "update: a slow start is not taken for a failure");
            }
            catch (Exception ex) { check(false, "update, opening: " + ex); }
            finally
            {
                try { if (alive != null) alive.Kill(); } catch { }
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        // Отмена обрывает скачивание сразу, даже если сервер замолчал, и ничего не оставляет рядом с программой
        static void StopDownload(Action<bool, string> check)
        {
            string dir = Path.Combine(Path.GetTempPath(), "go-stop-" + Guid.NewGuid().ToString("N")), file = Path.Combine(dir, "GameOptimizer.new.exe");
            var server = new TcpListener(IPAddress.Loopback, 0);
            var done = new ManualResetEvent(false);
            try
            {
                Directory.CreateDirectory(dir);
                server.Start();
                var t = new Thread(delegate ()
                {
                    foreach (bool whole in new[] { true, false })   // первый раз отдаёт файл целиком, второй — начало и молчит
                        try
                        {
                            using (var c = server.AcceptTcpClient())
                            using (var s = c.GetStream())
                            {
                                s.Read(new byte[4096], 0, 4096);
                                byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: " + (whole ? 5 : 1000000) + "\r\nConnection: close\r\n\r\nstart");
                                s.Write(head, 0, head.Length);
                                if (!whole) done.WaitOne(8000);
                            }
                        }
                        catch { }
                }) { IsBackground = true };
                t.Start();
                var rel = new OnlineRelease { Version = "99.1", Url = "http://127.0.0.1:" + ((IPEndPoint)server.LocalEndpoint).Port + "/f" };
                using (var stop = new CancellationTokenSource())
                {
                    bool asked = false;
                    string got = "nothing";
                    try { Updater.Download(rel, file, delegate { }, stop.Token, delegate { asked = true; stop.Cancel(); }); }
                    catch (Exception ex) { got = ex.GetType().Name; }
                    check(asked && got == "OperationCanceledException" && !File.Exists(file), "update: «Cancel» works even at the last moment, when the file has just been downloaded (" + got + ")");
                }
                using (var stop = new CancellationTokenSource())
                {
                    bool checking = false, threw = false;
                    var sw = Stopwatch.StartNew();
                    using (new System.Threading.Timer(delegate { stop.Cancel(); }, null, 400, Timeout.Infinite))
                        try { Updater.Download(rel, file, delegate { }, stop.Token, delegate { checking = true; }); }
                        catch { threw = true; }
                    check(threw && !checking && sw.ElapsedMilliseconds < 3000 && !File.Exists(file), "update: a cancelled download stops at once and leaves no file (" + sw.ElapsedMilliseconds + " ms)");
                }
            }
            catch (Exception ex) { check(false, "update, cancelled download: " + ex); }
            finally { done.Set(); server.Stop(); try { Directory.Delete(dir, true); } catch { } }
        }

        // Карточка в меню: встаёт на место шапки, вырастает до нужной высоты и замирает, когда бы ни закончилось движение
        static void Card(Action<bool, string> check)
        {
            bool motion = Motion.On;
            Motion.On = true;
            try
            {
                using (var form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000), ShowInTaskbar = false })
                using (var head = new Panel { Size = new Size(Ui.Px(248), Ui.Px(66)) })
                using (var card = new UpdateCard(head))
                {
                    form.Controls.Add(head);
                    form.Controls.Add(card);
                    form.Show();
                    bool hidden = !card.Visible && head.Visible;
                    card.Announce("Вышла версия 99.1", "3,3 МБ, скачается с GitHub");
                    bool grows = card.Visible && !head.Visible && !card.Button.Visible && card.Height < Ui.Px(90);
                    bool stands = SetupTests.Wait(() => !card.Moving, 6000);
                    int full = card.Height;
                    check(hidden && grows && stands && card.Button.Visible && card.Button.Bottom < full && full < Ui.Px(140), "update card: takes the place of the menu header, grows and stops (" + full + " px)");
                    card.Announce("Вышла версия 99.2", "Обновление займёт пару секунд. " + new string('w', 30));
                    check(card.Height > full && card.Button.Visible && card.AccessibleName.Contains("99.2"), "update card: a newer version replaces the text at once");
                    // мышь пришла, а ушла незаметно: соскочила прямо с кнопки или поверх открыли игру
                    int now = Motion.FakeNow = Motion.Now;
                    typeof(Control).GetMethod("OnMouseEnter", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(card, new object[] { EventArgs.Empty });
                    bool alive = card.Moving;
                    SetupTests.Wait(() => false, 100);
                    Motion.FakeNow = now + 10000;
                    check(alive && SetupTests.Wait(() => !card.Moving, 1500), "update card: the glow stops even if the mouse left unnoticed");
                }
            }
            catch (Exception ex) { check(false, "update card: " + ex); }
            finally { Motion.On = motion; Motion.FakeNow = -1; }
        }

        static UpdateForm Offscreen(UpdateForm f)
        {
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-30000, -30000);
            f.ShowInTaskbar = false;
            f.Show();
            return f;
        }
    }
}
