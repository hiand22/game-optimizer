using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Проверка датчиков на выдуманных замерах: порядок ядер, скорость сети, графики, плитки, вкладка «Видеокарта» и окно «Датчики»
    static class SensorTests
    {
        // ---------- выдуманный компьютер: sec секунд работы, в последние минуты нагрузка растёт
        static MonSnapshot Demo(int sec, bool game, int cores)
        {
            Func<double, double, double> wave = (speed, high) => (Math.Sin(sec / speed) + Math.Sin(sec / speed * 2.7 + 1) * 0.5 + 1.5) / 3 * high;
            double heat = Math.Max(0, Math.Min(1, (sec - 240) / 200.0));
            return new MonSnapshot
            {
                RamTotalGB = 31.8, RamUsedGB = 12.4 + wave(60, 2), RamPct = (12.4 + wave(60, 2)) / 31.8 * 100, CpuUsage = 12 + wave(14, 40) * (0.4 + heat), CpuMHz = 3300 + wave(9, 1900), CpuBaseMHz = 2400,
                CpuTemp = 46 + heat * 24 + wave(20, 5), CpuWatts = 28 + heat * 60 + wave(11, 14), Cores = Enumerable.Range(0, cores).Select(i => Math.Max(0, Math.Min(100, Math.Pow(Math.Sin(sec / (5.0 + i) + i), 2) * (30 + heat * 60)))).ToArray(),
                DiskPct = wave(6, 18), DiskReadMBs = wave(5, 220), DiskWriteMBs = wave(8, 60), NetDownMbit = 8 + wave(12, 90), NetUpMbit = 1 + wave(10, 6),
                GameFps = game ? 118 + wave(4, 34) : double.NaN,
                Gpu = new GpuSample { Ok = true, Name = "NVIDIA GeForce RTX 5070", Source = "nvidia-smi", Temp = game ? 62 + heat * 26 : 34 + heat * 30 + wave(25, 4), TempHeadroom = game ? 3 : 40, Util = Math.Min(100, 8 + heat * 78 + wave(7, 16)),
                    CoreMHz = 400 + heat * 2200 + wave(6, 120), MemMHz = 14001, MaxCoreMHz = 3090, MaxMemMHz = 14001, VramUsedMB = 2100 + heat * 6000, VramTotalMB = 12227, PowerW = 24 + heat * 170 + wave(8, 20), PowerLimitW = 250,
                    MemUtil = 4 + heat * 50, FanPct = Math.Round(heat * 52), PcieGen = 4, PcieWidth = 16, PState = "P0", PowerMinW = 175, PowerMaxW = 250, PowerDefaultW = 250, Throttle = game ? new List<string> { "лимит мощности" } : new List<string>() }
            };
        }

        // Десять минут работы такого компьютера
        static List<SensorGroup> Fill(SensorStats stats, bool game, int cores)
        {
            List<SensorGroup> last = null;
            for (int sec = 0; sec <= 600; sec++) stats.Add(last = Sensors.Build(Demo(sec, game, cores), cores), unchecked(Environment.TickCount - (600 - sec) * 1000));
            return last;
        }

        static Form Host(int width, SensorBoard board)
        {
            var f = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000), ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, BackColor = Theme.Bg, Width = width };
            f.Controls.Add(board.Tiles);
            f.Controls.Add(board.Details);
            Action place = delegate
            {
                int pad = Ui.Px(12), w = f.Width - pad * 2, h = board.Tiles.HeightFor(w);
                board.Tiles.SetBounds(pad, pad, w, h);
                board.Details.SetBounds(pad, pad + h + Ui.Px(4), w, board.Details.HeightFor(w));
                f.Height = board.Details.Bottom + pad;
            };
            board.Changed = place;
            f.Shown += delegate { place(); };
            return f;
        }

        // ---------- снимки: раздел «Датчики» разной ширины и окно. Вызов: GameOptimizer.exe --sensor-shot папка
        public static void Shots(string dir, Action<Control, string> snap)
        {
            SensorStats calm = new SensorStats(), hot = new SensorStats();
            var idle = Fill(calm, false, 20);
            var game = Fill(hot, true, 20);
            foreach (int width in new[] { 600, 900, 1260 })
            {
                var board = new SensorBoard(false);
                using (var f = Host(Ui.Px(width), board))
                {
                    board.Feed(width == 900 ? game : idle, width == 900 ? hot : calm);
                    f.Show();
                    foreach (var kind in width == 900 ? new[] { "game", "gpu", "cpu", "ram", "disk", "net" } : new[] { "gpu", "cpu" })
                    {
                        board.Tiles.PickForTest(kind);
                        Application.DoEvents();
                        snap(f, Path.Combine(dir, "page-" + width + "-" + kind + ".png"));
                    }
                    f.Close();
                }
            }
            foreach (var kind in new[] { "gpu", "cpu", "smallest", "wait", "card", "card-amd" })
                using (var w = new SensorsWindow(() => 20) { NoSave = true, StartTab = kind.StartsWith("card") ? 0 : 1, HoldForTest = true })
                {
                    if (kind == "smallest") w.Size = w.MinimumSize;
                    w.Show();
                    var b = w.BoardForTest;
                    if (kind == "wait") b.Feed(Sensors.Build(new MonSnapshot(), 20), new SensorStats());
                    else b.Feed(kind == "smallest" ? game : idle, kind == "smallest" ? hot : calm);
                    b.Tiles.PickForTest(kind == "cpu" ? "cpu" : "gpu");
                    if (kind == "cpu") b.Details.SpanForTest(SensorStats.KeepMs);
                    if (kind == "card" || kind == "card-amd") w.CardForTest.Show(kind == "card" ? DemoCard() : new GpuCardData { Name = "AMD Radeon RX 7800 XT", WinDriver = "32.0.21025.1024", WinDriverDate = "14.11.2026", VramMB = 16384 });
                    Application.DoEvents();
                    if (kind == "gpu") { snap(w, Path.Combine(dir, "win-gpu.png")); var c = b.Details.ChartForTest; b.Details.MouseForTest(c.X + c.Width * 3 / 5, c.Y + c.Height / 2); Application.DoEvents(); }
                    snap(w, Path.Combine(dir, "win-" + (kind == "gpu" ? "hover" : kind) + ".png"));
                    w.Close();
                }
        }

        static GpuCardData DemoCard()
        {
            var d = new GpuCardData();
            GpuCard.ParseNvidia("NVIDIA GeForce RTX 5070, 621.47, 98.05.36.40.18, 0x2F0410DE, 0xA7631025, 4, 4, 16, 16, 3090, 14001, 175.00, 250.00, 250.00, 12227, 12.0", d);
            d.WinDriverDate = "10.12.2026"; d.RamTypeCode = 16; d.RamMakerCode = 1; d.Shaders = 6144;
            return d;
        }

        static KeyValuePair<string, double> Core(string name, double load) { return new KeyValuePair<string, double>(name, load); }

        static Dictionary<string, long[]> Net(params object[] list)   // адаптер, принято, отправлено, адаптер…
        {
            var d = new Dictionary<string, long[]>();
            for (int i = 0; i < list.Length; i += 3) d[(string)list[i]] = new[] { Convert.ToInt64(list[i + 1]), Convert.ToInt64(list[i + 2]) };
            return d;
        }

        static bool Near(double[] v, double a, double b) { return v != null && Math.Abs(v[0] - a) < 1e-6 && Math.Abs(v[1] - b) < 1e-6; }

        public static void Run(Action<bool, string> check)
        {
            // ядра — по номерам, а не по алфавиту: третьим идёт «0,2», а не «0,10»
            var cores = PerfCounters.InOrder(new[] { Core("_Total", 50), Core("0,0", 1), Core("0,1", 2), Core("0,10", 11), Core("0,2", 3), Core("0,_Total", 50), Core("1,0", 130) });
            check(cores.SequenceEqual(new double[] { 1, 2, 3, 11, 100 }), "sensors: cores go by number, not by alphabet (" + string.Join(", ", cores) + ")");

            // сеть: мегабайт за полсекунды — 16 Мбит/с; кабель вернулся вместе со своими 12 ГБ — это не скорость
            var net = new NetMeter();
            bool first = net.Add(Net("wifi", 1000, 500, "cable", 12000000000, 7), 10) == null;
            bool speed = Near(net.Add(Net("wifi", 1001000, 500, "cable", 12000000000, 125007), 10.5), 16, 2);
            bool gone = Near(net.Add(Net("wifi", 1001000, 500), 11.5), 0, 0);
            bool back = Near(net.Add(Net("wifi", 2001000, 500, "cable", 12000000000, 125007), 12.5), 8, 0);
            bool reset = Near(net.Add(Net("wifi", 10, 0, "cable", 12001000000, 125007), 13.5), 8, 0);   // счётчик адаптера начался с нуля
            bool none = net.Add(Net(), 14.5) == null && net.Add(Net("wifi", 5000000, 0), 15.5) != null;
            check(first && speed && gone && back && reset && none,
                  "sensors: network speed is counted per adapter, a reconnected one adds no spike (" + first + speed + gone + back + reset + none + ")");

            // окно «Датчики» открыто — замер раз в секунду с любой страницы; идёт игра — всё равно не чаще раза в три
            int interval0 = SysMonitor.Interval;
            bool quiet0 = SysMonitor.Quiet, every0 = SysMonitor.EverySecond;
            try
            {
                SysMonitor.Interval = 2000; SysMonitor.Quiet = false; SysMonitor.EverySecond = false;
                int page = SysMonitor.EffectiveInterval;
                SysMonitor.EverySecond = true;
                int window = SysMonitor.EffectiveInterval;
                SysMonitor.Quiet = true;
                int game = SysMonitor.EffectiveInterval;
                check(page == 2000 && window == 1000 && game == SysMonitor.QuietIntervalMs, "sensors: the window samples every second, a game slows it down (" + page + ", " + window + ", " + game + ")");
            }
            finally { SysMonitor.Interval = interval0; SysMonitor.Quiet = quiet0; SysMonitor.EverySecond = every0; }

            // старый снимок не попадает в минимум и максимум, а после перерыва график за минуту начинается заново
            Func<int, MonSnapshot> shot = ago => new MonSnapshot { RamTotalGB = 32, RamUsedGB = 12, RamPct = 37, CpuUsage = 20, At = unchecked(Environment.TickCount - ago) };
            check(SysMonitor.Fresh(shot(0)) && !SysMonitor.Fresh(shot(60000)) && !SysMonitor.Fresh(new MonSnapshot { At = Environment.TickCount }), "sensors: an old snapshot is not a new sample");
            // история: график за минуту берёт только последнюю минуту, минимум и максимум помнят всё, что было до сброса; старше десяти минут — забывается
            var st = new SensorStats();
            int tick = Environment.TickCount;
            Action<double, int> add = (v, ago) => { var g = new SensorGroup(); g.Add("t", "t", "", v, 0); st.Add(new[] { g }, unchecked(tick - ago * 1000)); };
            add(5, 700); add(90, 300); add(40, 2); add(double.NaN, 1); add(50, 0);
            var minute = st.Read("t", 60000);
            var all = st.Read("t", SensorStats.KeepMs);
            check(minute.Points.Length == 2 && all.Points.Length == 3 && all.Min == 5 && all.Max == 90 && Math.Abs(all.Avg - 46.25) < 1e-9 && st.Read("none", 60000).Points.Length == 0,
                  "sensors: the minute graph holds one minute, ten minutes are kept, minimum and maximum remember more (" + minute.Points.Length + ", " + all.Points.Length + ")");
            st.Reset();
            add(60, 0);
            var after = st.Read("t", 60000);
            check(after.Min == 60 && after.Max == 60 && after.Avg == 60 && after.Points.Length == 3 && (DateTime.Now - st.Since).TotalSeconds < 5, "sensors: reset restarts minimum, maximum and average, the graph stays");

            // шкала графика: проценты — до 100, температура — 20–100, остальное — от нуля до круглого числа, в которое помещается и линия сравнения
            Func<string, double, double, string> scale = (unit, max, mark) => { double lo, hi; SensorChart.Scale(new Sensor { Key = "x", Unit = unit, Mark = mark }, max, out lo, out hi); return lo + "–" + hi; };
            check(scale("%", 7, double.NaN) == "0–100" && scale("°C", 60, double.NaN) == "20–100" && scale("°C", 104, double.NaN) == "20–120" && scale("Вт", 40, 250) == "0–300" && scale("МБ/с", 0, double.NaN) == "0–1" && scale("МГц", 5300, 2400) == "0–6000",
                  "sensors: the chart scale is round and holds the reference line (" + scale("Вт", 40, 250) + ", " + scale("МБ/с", 0, double.NaN) + ", " + scale("МГц", 5300, 2400) + ")");

            // горячо — от 85 °C, перегрев — от 95 °C; запас до перегрева — не температура
            Func<string, double, Outcome?> heat = (key, v) => SensorLook.Heat(new Sensor { Key = key, Unit = "°C", Value = v });
            check(heat("cpu.temp", 84) == null && heat("cpu.temp", 85) == Outcome.Partly && heat("gpu.temp", 95) == Outcome.Failed && heat("gpu.headroom", 90) == null && heat("cpu.temp", double.NaN) == null, "sensors: 85 °C is hot, 95 °C is overheating, headroom is not a temperature");

            // плитки: выбор показывает это устройство; игра закрылась, пока смотрели на её FPS, — открывается видеокарта; плитки не налезают друг на друга
            using (var f = new Form())
            {
                var stats = new SensorStats();
                var with = Fill(stats, true, 16);
                var without = Sensors.Build(Demo(600, false, 16), 16);
                var b = new SensorBoard(false);
                f.Controls.Add(b.Tiles); f.Controls.Add(b.Details);
                b.Tiles.Width = b.Details.Width = Ui.Px(900);
                b.Feed(with, stats);
                b.Tiles.PickForTest("game");
                bool onGame = b.Details.Kind == "game" && b.Details.ChartedForTest == "game.fps" && b.Tiles.KindsForTest.First() == "game";
                b.Feed(without, stats);
                bool closed = b.Tiles.Selected == "gpu" && b.Details.Kind == "gpu" && !b.Tiles.KindsForTest.Contains("game");
                b.Details.Chart("gpu.power");
                b.Tiles.PickForTest("cpu");
                b.Tiles.PickForTest("gpu");
                check(onGame && closed && b.Details.ChartedForTest == "gpu.power", "sensors: a tile opens its device, a closed game gives way to the graphics card, the chosen chart is remembered (" + onGame + closed + b.Details.ChartedForTest + ")");
                var lay = new List<string>();
                foreach (int wd in new[] { 480, 600, 760, 900, 1199, 1200, 1700, 2600 })
                {
                    b.Feed(with, stats);
                    b.Tiles.SetBounds(0, 0, Ui.Px(wd), b.Tiles.HeightFor(Ui.Px(wd)));
                    var at = b.Tiles.KindsForTest.Select(k => b.Tiles.PlaceForTest(k)).ToList();
                    for (int i = 0; i < at.Count; i++)
                        if (at[i].Width < Ui.Px(90) || !b.Tiles.ClientRectangle.Contains(at[i]) || at.Skip(i + 1).Any(o => o.IntersectsWith(at[i]))) lay.Add(wd + ": " + at[i]);
                }
                check(lay.Count == 0, "sensors: tiles never overlap or leave the page at 480-2600 px" + (lay.Count == 0 ? "" : " (" + string.Join("; ", lay.Take(4)) + ")"));
            }

            // датчики собирает фоновый поток, а рисует окно: одновременно это не ломается
            var busy = new SensorStats();
            Exception broke = null;
            var writer = new System.Threading.Thread(delegate () { try { for (int i = 0; i < 400; i++) busy.Add(Sensors.Build(Demo(i, false, 16), 16), Environment.TickCount); } catch (Exception ex) { broke = ex; } });
            writer.Start();
            int reads = 0;
            while (writer.IsAlive) { var v = busy.Read("cpu.load", 60000); if (v.Points.Length > 0 && (v.Min > v.Max || v.Points.Any(p => double.IsNaN(p.V)))) broke = new Exception("bad copy"); reads++; }
            check(broke == null && reads > 0, "sensors: reading while samples arrive (" + reads + " reads" + (broke == null ? "" : ", " + broke.Message) + ")");

            check(SensorFmt.Num(950.3, 1, "Мбит/с") == "950 Мбит/с" && SensorFmt.Num(9.94, 1, "ГБ") == 9.9.ToString("0.0") + " ГБ" && SensorFmt.Num(3.254, 2, "ГБ") == 3.25.ToString("0.00") + " ГБ",
                  "sensors: tenths are shown only where they say something");

            string lang = Lang.Code;
            try
            {
                // длинная причина переносится: в таблице она видна целиком
                using (var table = new SensorDetails())
                {
                    Func<string, int> height = note => { table.Feed(Sensors.Build(new MonSnapshot { RamTotalGB = 32, GameFpsNote = note }, 4)[0], new SensorStats()); return table.HeightFor(Ui.Px(420)); };
                    int one = height("Жду первые кадры игры…"), more = height(FpsMeter.Blocker(true, true, true));
                    check(more > one, "sensors: a long reason wraps instead of being cut (" + one + " → " + more + " px)");
                }

                // причин снижения частоты бывает две сразу — переводится каждая
                Lang.UseForTest("en");
                var nv = new MonSnapshot { RamTotalGB = 32, Gpu = new GpuSample { Ok = true, Name = "NVIDIA", Temp = 88, Util = 99, PcieGen = 4, PcieWidth = 16, Throttle = { "лимит мощности", "перегрев (драйвер)" } } };
                var rows = Sensors.Build(nv, 4)[0].Facts;
                string why = Lang.T(rows.First(i => i.Name == "Снижение частоты").Text), mode = rows.First(i => i.Name == "Режим").Text;
                check(why == "power limit, overheat (driver)" && mode == "PCIe 4.0 x16", "sensors: two throttle reasons are both translated (" + why + "; " + mode + ")");
            }
            finally { Lang.UseForTest(lang); }

            // вкладка «Видеокарта»: чего драйвер не знает, того в таблице нет — ни «[N/A]», ни пустых заголовков
            var na = new GpuCardData();
            bool parsed = GpuCard.ParseNvidia("NVIDIA GeForce, 610.10, [N/A], 0x2F0410DE, 0xA7631025, [N/A], 4, [N/A], 16, 3090, [N/A], [N/A], [N/A], [N/A], 12227, 12.0", na);
            var naText = GpuCard.CardPage(na).Concat(GpuCard.AdvancedPage(na)).SelectMany(g => g.Rows).Select(r => r.Value).ToList();
            check(parsed && naText.Contains("PCIe x16 4.0") && naText.All(t => !t.Contains("[")), "card page: values the driver does not know are left out (" + string.Join(" | ", naText) + ")");
            var amd = new GpuCardData { Name = "AMD Radeon RX 7800 XT", WinDriver = "32.0" };
            using (var full = new CardFacts { Groups = GpuCard.CardPage(amd).Concat(GpuCard.AdvancedPage(amd)).ToList() })
                check(full.Groups.Count == 1 && full.HeightFor(600) > Ui.Px(80), "card page: a group without rows shows no empty heading");

            // самое узкое окно «Датчики»: кнопки не налезают друг на друга и на строку с файлом, самые длинные числа видны целиком
            var bad = new List<string>();
            try
            {
                foreach (var code in new[] { "ru", "uk", "en", "de" })
                {
                    Lang.UseForTest(code);
                    using (var w = new SensorsWindow(() => 4) { NoSave = true })
                    {
                        w.Size = w.MinimumSize;
                        for (int pass = 0; pass < 2; pass++)
                        {
                            if (pass == 1) w.LogNote(Lang.T("Записываю в файл:") + @" C:\Users\someone\OneDrive\Документы\GameOptimizer\sensors-2026-12-27-182519.csv");
                            w.PerformLayout();
                            var foot = w.FootForTest;
                            var parts = foot.Controls.Cast<Control>().Where(c => c.Text.Length > 0 || c is ToggleSwitch).ToList();
                            foreach (var a in parts)
                            {
                                if (a.Left < 0 || a.Right > foot.ClientSize.Width || a.Bottom > foot.ClientSize.Height) bad.Add(code + ": «" + a.Text + "» is outside");
                                foreach (var b in parts.SkipWhile(x => x != a).Skip(1)) if (a.Bounds.IntersectsWith(b.Bounds)) bad.Add(code + ": «" + a.Text + "» over «" + b.Text + "»");
                            }
                            foreach (var b in parts.OfType<RoundButton>()) if (TextRenderer.MeasureText(b.Text, b.Font).Width > b.Width - Ui.Px(12)) bad.Add(code + ": «" + b.Text + "» does not fit");
                        }
                        // самые длинные числа видны целиком: в таблице, а названия датчиков — без многоточия
                        w.ShowInTaskbar = false;
                        int need = Sensors.Build(Demo(600, true, 8), 8).SelectMany(g => g.Items).Where(i => !Sensors.IsCore(i)).Max(i => SensorLook.Width(Lang.T(i.Name), Theme.Body));
                        var cols = SensorDetails.MakeCols(w.BoardForTest.Details.Width, need);
                        foreach (var n in new[] { new[] { "21000", "МГц" }, new[] { "4500", "об/мин" }, new[] { "2500", "Мбит/с" }, new[] { 99.9.ToString("0.0"), "Мбит/с" }, new[] { "14000", "МБ/с" }, new[] { 127.9.ToString("0.0"), "ГБ" } })
                        {
                            if (SensorLook.Width(n[0], Theme.Semibold) + SensorLook.Width(" " + SensorFmt.Unit(n[1]), Theme.Small) > cols.NowW - Ui.Px(2)) bad.Add(code + ": " + n[0] + " " + n[1] + " is cut");
                            if (SensorLook.Width(n[0], Theme.Body) > cols.NumW - Ui.Px(2)) bad.Add(code + ": " + n[0] + " is cut");
                        }
                        foreach (var it in Sensors.Build(Demo(600, true, 8), 8).SelectMany(g => g.Items).Where(i => !Sensors.IsCore(i)))
                            if (SensorLook.Width(Lang.T(it.Name), Theme.Body) > cols.NameW) bad.Add(code + ": «" + Lang.T(it.Name) + "» is cut");
                        foreach (var head in new[] { "Сейчас", "Минимум", "Максимум", "Среднее" })
                            if (SensorLook.Width(Lang.T(head), Theme.Small) > cols.NumW - Ui.Px(2)) bad.Add(code + ": «" + Lang.T(head) + "» is cut");
                    }
                }
            }
            finally { Lang.UseForTest(lang); }
            // и при любой другой ширине, пока место есть: график рядом не отбирает его у названий
            try
            {
                foreach (var code in Lang.Codes)
                {
                    Lang.UseForTest(code);
                    foreach (var g in Sensors.Build(Demo(600, true, 8), 8))
                    {
                        var names = g.Items.Where(i => !Sensors.IsCore(i)).Select(i => Lang.T(i.Name)).ToList();
                        if (names.Count == 0) continue;
                        int longest = names.Max(n => SensorLook.Width(n, Theme.Body));
                        for (int wide = 540; wide <= 1600; wide += 20)
                            if (longest > SensorDetails.MakeCols(Ui.Px(wide), longest).NameW) { bad.Add(code + ": «" + names.First(n => SensorLook.Width(n, Theme.Body) == longest) + "» is cut at " + wide); break; }
                    }
                }
            }
            finally { Lang.UseForTest(lang); }
            check(bad.Count == 0, "sensors window: at its narrowest nothing overlaps or is cut" + (bad.Count == 0 ? "" : " (" + string.Join("; ", bad.Take(6)) + ")"));
        }
    }
}
