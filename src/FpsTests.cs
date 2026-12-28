using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace VrOptimizer
{
    // Проверка счётчика FPS без игры: вместо PresentMon — строки CSV в том виде, как их пишет PresentMon 2.6.1
    static class FpsTests
    {
        const string Head = "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,TimeInMs,MsBetweenSimulationStart," +
            "MsBetweenPresents,MsBetweenDisplayChange,MsInPresentAPI,MsRenderPresentLatency,MsUntilDisplayed,CPUStartTimeInMs,MsBetweenAppStart,MsCPUBusy,MsCPUWait,MsAnimationError,AnimationTime,MsFlipDelay";

        static string Row(string game, string chain, double atMs, double frameMs)
        {
            Func<double, string> n = v => v.ToString("0.0000", CultureInfo.InvariantCulture);
            return game + ",4321," + chain + ",DXGI,0,512,1,Hardware: Independent Flip," + n(atMs) + ",NA," + n(frameMs) + "," + n(frameMs) + ",0.1000,1.0000,8.0000," + n(atMs) + "," + n(frameMs) + ",5.0000,1.0000,NA,NA,NA";
        }

        // Кадры одного окна: с какого времени, сколько миллисекунд идут и сколько длится каждый
        static IEnumerable<KeyValuePair<double, string>> Frames(string chain, double fromMs, double forMs, double frameMs)
        {
            for (double t = fromMs; t < fromMs + forMs; t += frameMs) yield return new KeyValuePair<double, string>(t, Row("Rock, Paper.exe", chain, t, frameMs));
        }

        static void Feed(FpsRun run, params IEnumerable<KeyValuePair<double, string>>[] windows)
        {
            foreach (var f in windows.SelectMany(w => w).OrderBy(f => f.Key)) run.Line(f.Value, (long)f.Key);
        }

        static FpsRun NewRun(long nowMs = 0)
        {
            var run = new FpsRun(new FpsTarget { Pid = 4321 }, nowMs);
            run.Line("PresentMon 2.6.1", nowMs);
            run.Line(Head, nowMs);
            return run;
        }

        static FpsTarget Target(int pid, long memoryMb, int frames)
        {
            var t = new FpsTarget { Pid = pid, Memory = memoryMb << 20 };
            for (int i = 0; i < frames; i++) t.Stats.Add(16);
            return t;
        }

        public static void Run(Action<bool, string> check)
        {
            // одно окно, 100 кадров в секунду; в имени игры — запятая
            var one = NewRun();
            Feed(one, Frames("0xA", 0, 10000, 10));
            check(one.Target.Stats.Frames == 1000 && Math.Abs(one.Target.Stats.Average - 100) < 0.01, "fps rows of PresentMon 2.6.1: 1000 frames, average 100 (" + one.Target.Stats.Frames + ", " + one.Target.Stats.Average.ToString("0.0") + ")");

            // игра рисует 100 кадров в секунду, а её встроенный браузер — 60, и начал он раньше: должно выйти 100, а не 160 и не 60
            var two = NewRun();
            Feed(two, Frames("0xBROWSER", 0, 20000, 1000.0 / 60), Frames("0xGAME", 300, 19700, 10));
            check(Math.Abs(two.Target.Stats.Average - 100) < 3 && Math.Abs(two.Live(20000) - 100) < 0.5,   // первая секунда уходит на то, чтобы понять, какое окно — игра
                  "fps: a second window of the same game is not added up (" + two.Target.Stats.Average.ToString("0.0") + ")");

            // игра пересоздала окно (сменили разрешение): счёт продолжается
            var again = NewRun();
            Feed(again, Frames("0xA", 0, 5500, 10), Frames("0xB", 5600, 5400, 10));
            check(again.Target.Stats.Frames > 850 && Math.Abs(again.Live(11000) - 100) < 0.5, "fps: a recreated window goes on counting (" + again.Target.Stats.Frames + " of 1090 frames)");

            // загрузка: старое число не висит, после паузы живой FPS считается заново
            var load = NewRun();
            Feed(load, Frames("0xA", 0, 5000, 10));
            bool shown = Math.Abs(load.Live(5500) - 100) < 0.5 && load.Note(5500) == null;
            bool hidden = double.IsNaN(load.Live(9000)) && load.Note(9000) == "Игра сейчас не рисует: идёт загрузка или её окно свёрнуто.";
            load.Line(Row("Rock, Paper.exe", "0xA", 25000, 20000), 25000);
            Feed(load, Frames("0xA", 25020, 600, 20));
            check(shown && hidden && Math.Abs(load.Live(25620) - 50) < 0.5 && load.Target.Stats.Pauses == 1,
                  "fps: no frames for 3 s hides the old number; after loading the live value starts afresh (" + load.Live(25620).ToString("0.0") + ")");

            // причины, почему числа нет
            var wait = NewRun(1000);
            bool waits = wait.Note(2000) == "Жду первые кадры игры…" && wait.Note(40000).StartsWith("Кадров не видно");
            wait.Exited = true;
            wait.Error = "failed to start trace session: access denied.";
            check(waits && wait.Note(41000).Contains("Performance Log Users"), "fps: waiting, no frames and an error each have their own reason");
            one.Exited = true;
            check(one.Note(10100) == null && one.Note(20000) == "PresentMon закрылся: дальше FPS не считаю.", "fps: PresentMon closed in the middle of a game is reported once the frames stop");

            // чей замер идёт в отчёт: игры, а не лаунчера, даже если лаунчер нарисовал больше кадров
            var launcher = Target(1, 300, 5000);
            check(FpsMeter.Pick(new[] { launcher, Target(2, 6000, 2000) }).Pid == 2 && FpsMeter.Pick(new[] { launcher, Target(2, 6000, 20) }).Pid == 1 &&
                  FpsMeter.Pick(new[] { Target(3, 100, 5), Target(4, 50, 40) }).Pid == 4 && FpsMeter.Pick(new[] { Target(5, 100, 0) }) == null && FpsMeter.Pick(new FpsTarget[0]) == null,
                  "fps: the report takes the game, not its launcher; no frames at all gives nothing");

            // главный процесс: игра, а не лаунчер рядом с ней
            Func<int, bool, long, GameSystem.Seen> p = (pid, window, mb) => new GameSystem.Seen { Pid = pid, Window = window, Memory = mb << 20 };
            check(GameSystem.PickMain(new[] { p(10, true, 300), p(20, true, 5000), p(30, false, 9000) }) == 20 && GameSystem.PickMain(new[] { p(10, true, 300), p(20, false, 5000) }) == 10 &&
                  GameSystem.PickMain(new[] { p(10, false, 300), p(20, false, 5000) }) == 20 && GameSystem.PickMain(new GameSystem.Seen[0]) == 0,
                  "main process: the heaviest one with a window; without windows the heaviest; nobody is 0");

            // Windows понимает запрос на закрытие сессии: такой нет (4201) или не хватает прав (5), но не «неверный параметр»
            int etw = EtwSession.Stop("GameOptimizerFps-selftest-" + Guid.NewGuid().ToString("N"));
            check(etw == EtwSession.NotFound || etw == 5, "fps: Windows accepts the request to close a trace session (answer " + etw + ")");
        }
    }
}
