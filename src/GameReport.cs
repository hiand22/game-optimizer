using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Что происходило с компьютером за игру: копится каждую секунду, пока работает профиль игры
    class SessionStats
    {
        public int Samples, GpuSamples, GpuTempSamples, CpuSamples;
        public double SumGpuUtil, SumGpuTemp, SumCpu;
        public double MaxGpuTemp = double.NaN, MaxGpuUtil = double.NaN, MaxGpuPower = double.NaN, MaxCpu = double.NaN, MaxCpuTemp = double.NaN;
        public double MaxVramMB = double.NaN, VramTotalMB = double.NaN, MaxRamPct = double.NaN, RamTotalGB;
        public int ThermalSamples, SlowdownSamples, CpuBoundSamples, GpuBoundSamples, BatterySamples;   // Slowdown — резко сбросила частоты, но не от перегрева
        public bool VrSeen;
        public readonly HashSet<string> ThrottleReasons = new HashSet<string>();
        public int LoadSamples, ClockDropSamples, PowerDropSamples;   // под нагрузкой; из них ниже пика частоты; из этих — в лимите мощности
        public double PeakCoreMHz = double.NaN;
        public double AvgFps = double.NaN, Low1Fps = double.NaN;   // замер FPS (PresentMon): средний и самые тяжёлые 1% кадров
        public long FpsFrames;
        public string FpsNote;                                     // почему FPS не измерен (null — измерен или не пробовали)

        static double Max(double a, double b) { return double.IsNaN(b) ? a : double.IsNaN(a) ? b : Math.Max(a, b); }

        public void Add(MonSnapshot s, bool onBattery, bool vr)
        {
            Samples++;
            var g = s.Gpu;
            if (!double.IsNaN(g.Util)) { GpuSamples++; SumGpuUtil += g.Util; }
            if (!double.IsNaN(g.Temp)) { GpuTempSamples++; SumGpuTemp += g.Temp; }
            if (!double.IsNaN(s.CpuUsage)) { CpuSamples++; SumCpu += s.CpuUsage; }
            MaxGpuTemp = Max(MaxGpuTemp, g.Temp); MaxGpuUtil = Max(MaxGpuUtil, g.Util); MaxGpuPower = Max(MaxGpuPower, g.PowerW);
            MaxCpu = Max(MaxCpu, s.CpuUsage); MaxCpuTemp = Max(MaxCpuTemp, s.CpuTemp);
            MaxVramMB = Max(MaxVramMB, g.VramUsedMB);
            if (!double.IsNaN(g.VramTotalMB) && g.VramTotalMB > 0) VramTotalMB = g.VramTotalMB;
            MaxRamPct = Max(MaxRamPct, s.RamPct);
            if (s.RamTotalGB > 0) RamTotalGB = s.RamTotalGB;
            // «лимит мощности» под нагрузкой — норма. «Аппаратное снижение» NVIDIA показывает и при перегреве, и когда сработала защита
            // по питанию, поэтому перегревом считаем только то, что карта сама так называет
            var heat = g.Throttle.Where(t => t.Contains("перегрев")).ToList();
            if (heat.Count > 0) { ThermalSamples++; foreach (var t in heat) ThrottleReasons.Add(t); }
            else if (g.Throttle.Contains("аппаратное снижение")) SlowdownSamples++;
            // Просадка частоты: под нагрузкой карта заметно ниже своего пика за игру — это и есть падение FPS
            if (!double.IsNaN(g.CoreMHz) && g.CoreMHz > 0) PeakCoreMHz = Max(PeakCoreMHz, g.CoreMHz);
            if (!double.IsNaN(g.Util) && g.Util >= 80)
            {
                LoadSamples++;
                if (!double.IsNaN(g.CoreMHz) && g.CoreMHz > 0 && !double.IsNaN(PeakCoreMHz) && g.CoreMHz < PeakCoreMHz * 0.85)
                {
                    ClockDropSamples++;
                    if (g.Throttle.Contains("лимит мощности")) PowerDropSamples++;   // причина — только если совпало по времени
                }
            }
            // Во что упирается игра: видеокарта не загружена, а одно из ядер процессора — на пределе
            double topCore = s.Cores.Length > 0 ? s.Cores.Max() : double.NaN;
            if (!double.IsNaN(g.Util) && g.Util >= 95) GpuBoundSamples++;
            else if (!double.IsNaN(g.Util) && g.Util < 75 && !double.IsNaN(topCore) && topCore >= 95) CpuBoundSamples++;
            if (onBattery) BatterySamples++;
            if (vr) VrSeen = true;
        }

        public double AvgGpuUtil { get { return GpuSamples > 0 ? SumGpuUtil / GpuSamples : double.NaN; } }
        public double AvgCpu { get { return CpuSamples > 0 ? SumCpu / CpuSamples : double.NaN; } }
    }

    // Отчёт об одной игре
    class GameReport
    {
        public string Game, Kind;
        public DateTime Start, End;
        public double AvgGpu = double.NaN, MaxGpuTemp = double.NaN, MaxGpuPower = double.NaN, MaxVramGB = double.NaN, VramTotalGB = double.NaN;
        public double AvgCpu = double.NaN, MaxCpu = double.NaN, MaxCpuTemp = double.NaN, MaxRamPct = double.NaN;
        public double AvgFps = double.NaN, Low1Fps = double.NaN;   // FPS за игру (PresentMon); NaN — не измерен
        public string Headset;                         // VR: шлем и подключение
        public List<string[]> Notes = new List<string[]>();   // { вид, текст }: ok / warn / tip / info

        public int Minutes { get { return (int)Math.Round((End - Start).TotalMinutes); } }
        public string Played { get { return Minutes < 1 ? "меньше минуты" : Minutes < 60 ? Minutes + " мин" : (Minutes / 60) + " ч " + (Minutes % 60) + " мин"; } }

        static string N(double v, string fmt) { return double.IsNaN(v) ? "—" : v.ToString(fmt); }

        // Что посоветовать от нагрева. На ноутбуке режимы — в разделе «Ноутбук», а видеокарте, которой программа не управляет (AMD, Intel),
        // «Тихий» мощность не снизит
        static string HotText()
        {
            if (Laptop.IsLaptop) return "Видеокарта сильно грелась — до {0:0} °C. Почисти вентиляторы ноутбука от пыли и приподними его сзади, чтобы снизу проходил воздух; прохладнее и в режиме «Тихий» (раздел «Ноутбук»).";
            int cur, min, max, factory;
            return Tuning.Device.PowerInfo(out cur, out min, out max, out factory)
                ? "Видеокарта сильно грелась — до {0:0} °C. Почисти её и корпус от пыли, проверь, что корпус продувается; можно включить режим «Тихий» в «Разгоне и охлаждении»."
                : "Видеокарта сильно грелась — до {0:0} °C. Почисти её и корпус от пыли, проверь, что корпус продувается.";
        }

        public static GameReport Build(string game, string kind, DateTime start, DateTime end, SessionStats st, Headset hs)
        {
            var r = new GameReport { Game = game, Kind = kind, Start = start, End = end };
            if (st == null) st = new SessionStats();
            r.AvgGpu = st.AvgGpuUtil; r.MaxGpuTemp = st.MaxGpuTemp; r.MaxGpuPower = st.MaxGpuPower;
            r.MaxVramGB = st.MaxVramMB / 1024; r.VramTotalGB = st.VramTotalMB / 1024;
            r.AvgCpu = st.AvgCpu; r.MaxCpu = st.MaxCpu; r.MaxCpuTemp = st.MaxCpuTemp; r.MaxRamPct = st.MaxRamPct;
            r.AvgFps = st.AvgFps; r.Low1Fps = st.Low1Fps;
            bool vr = kind == "vr" || st.VrSeen;
            if (vr && hs != null && hs.Found) r.Headset = hs.Name + (string.IsNullOrEmpty(hs.Connection) ? "" : " · " + hs.Connection);
            int n = Math.Max(1, st.Samples);

            // Температура видеокарты
            if (!double.IsNaN(st.MaxGpuTemp))
            {
                if (st.MaxGpuTemp >= 87) r.Add("warn", string.Format(HotText(), st.MaxGpuTemp));
                else if (st.MaxGpuTemp >= 80) r.Add("info", string.Format("Видеокарта горячая, но в пределах нормы — до {0:0} °C.", st.MaxGpuTemp));
                else r.Add("ok", string.Format("Температура видеокарты в норме — до {0:0} °C.", st.MaxGpuTemp));
            }
            if (st.ThermalSamples >= 5)
                r.Add("warn", "Видеокарта сбрасывала частоты от перегрева (" + string.Join(", ", st.ThrottleReasons) + ") — из-за этого FPS проседал.");
            if (st.SlowdownSamples >= 5)
                r.Add("warn", "Видеокарта резко сбрасывала частоты, хотя не перегревалась. Обычно это защита по питанию: проверь, что кабель питания видеокарты вставлен до щелчка и что блока питания хватает. На ноутбуке — играй с родной зарядкой.");
            // Просадка частоты под нагрузкой: сколько времени и почему (лимит мощности или причина не видна)
            if (st.LoadSamples >= 30 && st.ClockDropSamples >= 10)
            {
                int pct = (int)Math.Round(100.0 * st.ClockDropSamples / st.LoadSamples);
                if (st.PowerDropSamples * 2 >= st.ClockDropSamples)
                    r.Add("tip", Laptop.IsLaptop
                        ? Lang.F("Под нагрузкой видеокарта была ниже пика частоты {0}% времени, чаще всего из-за лимита мощности. Его задаёт сам ноутбук: играй с родной зарядкой и в режиме «Турбо» (раздел «Ноутбук»).", pct)
                        : Lang.F("Под нагрузкой видеокарта была ниже пика частоты {0}% времени, чаще всего из-за лимита мощности. Если лимит ниже максимума, его можно поднять в «Разгоне и охлаждении».", pct));
                else
                    r.Add("info", Lang.F("Под нагрузкой видеокарта была ниже пика частоты {0}% времени. Явной причины программа не увидела: обычно это смена сцены или нагрев без предупреждения драйвера.", pct));
            }
            if (!double.IsNaN(st.MaxCpuTemp) && st.MaxCpuTemp >= 95)
                r.Add("warn", string.Format("Процессор нагревался до {0:0} °C — проверь его кулер и термопасту.", st.MaxCpuTemp));

            // Память. Игры занимают видеопамять и про запас, поэтому «почти вся занята» — ещё не «не хватило»
            if (!double.IsNaN(st.MaxVramMB) && !double.IsNaN(st.VramTotalMB) && st.VramTotalMB > 0 && st.MaxVramMB >= st.VramTotalMB * 0.95)
                r.Add("tip", Lang.F(vr ? "Видеопамять была почти вся занята — до {0} ГБ из {1}. Если игра дёргалась, снизь качество текстур (в меню графики игры) или разрешение в SteamVR." : "Видеопамять была почти вся занята — до {0} ГБ из {1}. Если игра дёргалась, снизь качество текстур (в меню графики игры).", (st.MaxVramMB / 1024).ToString("0.0"), (st.VramTotalMB / 1024).ToString("0.0")));
            if (!double.IsNaN(st.MaxRamPct) && st.MaxRamPct >= 90)
                r.Add("warn", string.Format("Оперативная память почти закончилась — до {0:0}%. Перед игрой закрой лишние программы (блок «Подготовка к игре» в «Профилях игр»).", st.MaxRamPct));

            // Во что упиралось
            if (st.Samples >= 30)
            {
                double cpuShare = (double)st.CpuBoundSamples / n, gpuShare = (double)st.GpuBoundSamples / n;
                if (cpuShare >= 0.3)
                    r.Add("tip", string.Format("Часто упиралось в процессор: видеокарта в среднем загружена на {0:0}%. Помогут: закрыть фоновые программы, в игре — меньше дальность прорисовки и толпы, ограничить FPS.", st.AvgGpuUtil));
                else if (gpuShare >= 0.6)
                    r.Add("tip", vr ? "Видеокарта работала на пределе. Для запаса снизь разрешение рендеринга в SteamVR (раздел «VR» → «Настройки SteamVR») или включи Motion Smoothing / ASW."
                                    : "Видеокарта работала на полную — это нормально. Нужно больше FPS — включи " + (GpuVendor.IsAmd ? "FSR" : "DLSS") + " или снизь качество теней.");
                else if (!double.IsNaN(st.AvgGpuUtil) && st.AvgGpuUtil < 60 && cpuShare < 0.1)
                    r.Add("ok", "Запас есть: видеокарта и процессор работали не на пределе — можно поднять качество графики.");
            }
            if (st.BatterySamples > n / 5)
                r.Add("warn", "Играл от батареи — видеокарта и процессор работают медленнее. Подключи зарядку для полной скорости.");
            if (vr && hs != null && hs.Found && hs.WiFi && !double.IsNaN(st.AvgGpuUtil) && st.AvgGpuUtil < 70)
                r.Add("tip", "VR по Wi-Fi: если картинка дёргалась при запасе по видеокарте — дело, скорее всего, в сети. Компьютер — кабелем к роутеру, шлем — в одной комнате с роутером на 5 ГГц.");
            // FPS (PresentMon): средний и самые тяжёлые 1% кадров. Если тяжёлые кадры сильно медленнее — подтормаживания
            if (!double.IsNaN(st.AvgFps))
            {
                if (!double.IsNaN(st.Low1Fps) && st.Low1Fps < st.AvgFps * 0.6)
                    r.Add("tip", Lang.F("FPS в среднем {0}, но самые тяжёлые 1% кадров — всего {1} FPS. Такие провалы чаще всего из-за загрузки текстур, шейдеров или фоновых программ: помогут «Подготовка к игре» и меньшие текстуры.", st.AvgFps.ToString("0"), st.Low1Fps.ToString("0")));
                else if (!double.IsNaN(st.Low1Fps))
                    r.Add("ok", Lang.F("FPS в среднем {0}, самые тяжёлые 1% кадров — {1} FPS.", st.AvgFps.ToString("0"), st.Low1Fps.ToString("0")));
                else
                    r.Add("ok", Lang.F("FPS в среднем {0}.", st.AvgFps.ToString("0")));
            }
            else if (st.FpsNote != null) r.Add("info", st.FpsNote);
            if (r.Notes.Count == 0) r.Add("ok", "Ничего подозрительного не заметил.");
            return r;
        }

        void Add(string kind, string text) { Notes.Add(new[] { kind, text }); }

        // Одна строка для списка и карточки «Последняя игра» (части через « · » переводятся по отдельности)
        public string Line
        {
            get
            {
                return "«" + Game + "» — " + Played + " · " + string.Format("видеокарта до {0} °C, в среднем {1}%", N(MaxGpuTemp, "0"), N(AvgGpu, "0")) +
                       " · " + string.Format("процессор в среднем {0}%", N(AvgCpu, "0")) + " · " + string.Format("ОЗУ до {0}%", N(MaxRamPct, "0")) +
                       (double.IsNaN(AvgFps) ? "" : " · " + string.Format("FPS в среднем {0}", N(AvgFps, "0")));
            }
        }

        // ---------- хранение (последние 30 игр)
        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object> {
                { "Game", Game }, { "Kind", Kind }, { "Start", Start.ToString("o") }, { "End", End.ToString("o") },
                { "AvgGpu", Num(AvgGpu) }, { "MaxGpuTemp", Num(MaxGpuTemp) }, { "MaxGpuPower", Num(MaxGpuPower) }, { "MaxVramGB", Num(MaxVramGB) }, { "VramTotalGB", Num(VramTotalGB) },
                { "AvgCpu", Num(AvgCpu) }, { "MaxCpu", Num(MaxCpu) }, { "MaxCpuTemp", Num(MaxCpuTemp) }, { "MaxRamPct", Num(MaxRamPct) },
                { "AvgFps", Num(AvgFps) }, { "Low1Fps", Num(Low1Fps) },
                { "Headset", Headset }, { "Notes", Notes.Select(x => x[0] + "|" + x[1]).ToArray() }
            };
        }

        static object Num(double v) { return double.IsNaN(v) || double.IsInfinity(v) ? null : (object)Math.Round(v, 1); }

        public static GameReport FromDict(IDictionary<string, object> d)
        {
            Func<string, string> s = k => { object v; return d.TryGetValue(k, out v) && v != null ? v.ToString() : null; };
            Func<string, double> num = k => { object v; if (d.TryGetValue(k, out v) && v != null) { try { return Convert.ToDouble(v); } catch { } } return double.NaN; };
            DateTime a, b;
            var r = new GameReport { Game = s("Game") ?? "?", Kind = s("Kind") ?? "", Headset = s("Headset") };
            r.Start = DateTime.TryParse(s("Start"), null, System.Globalization.DateTimeStyles.RoundtripKind, out a) ? a : DateTime.MinValue;
            r.End = DateTime.TryParse(s("End"), null, System.Globalization.DateTimeStyles.RoundtripKind, out b) ? b : r.Start;
            r.AvgGpu = num("AvgGpu"); r.MaxGpuTemp = num("MaxGpuTemp"); r.MaxGpuPower = num("MaxGpuPower"); r.MaxVramGB = num("MaxVramGB"); r.VramTotalGB = num("VramTotalGB");
            r.AvgCpu = num("AvgCpu"); r.MaxCpu = num("MaxCpu"); r.MaxCpuTemp = num("MaxCpuTemp"); r.MaxRamPct = num("MaxRamPct");
            r.AvgFps = num("AvgFps"); r.Low1Fps = num("Low1Fps");
            object notes;
            if (d.TryGetValue("Notes", out notes) && notes is IEnumerable && !(notes is string))
                foreach (var x in (IEnumerable)notes)
                {
                    string t = x as string;
                    int i = t == null ? -1 : t.IndexOf('|');
                    if (i > 0) r.Notes.Add(new[] { t.Substring(0, i), t.Substring(i + 1) });
                }
            return r;
        }
    }

    static class GameHistory
    {
        public static string FilePath { get { return Path.Combine(Backup.DirPath, "game-history.json"); } }
        static readonly object sync = new object();

        public static List<GameReport> Load() { bool read; return Load(out read); }

        // read: false — файл есть, но занят другой программой
        static List<GameReport> Load(out bool read)
        {
            lock (sync)
            {
                var list = new List<GameReport>();
                string text;
                try { text = Util.ReadAllTextSafe(FilePath); read = true; }
                catch (Exception ex) { read = false; ErrorLog.Write("история игр", ex); return list; }
                try
                {
                    if (text == null) return list;
                    var arr = new JavaScriptSerializer().DeserializeObject(text) as object[];
                    if (arr != null) foreach (var o in arr) { var d = o as IDictionary<string, object>; if (d != null) list.Add(GameReport.FromDict(d)); }
                }
                catch { }
                return list;
            }
        }

        public static void Add(GameReport r)
        {
            lock (sync)
            {
                bool read;
                var list = Load(out read);
                if (!read) return;   // один отчёт не попадёт в историю, зато прежние не затрутся
                list.Add(r);
                if (list.Count > 30) list = list.Skip(list.Count - 30).ToList();
                try { Util.WriteAllTextSafe(FilePath, new JavaScriptSerializer().Serialize(list.Select(x => x.ToDict()).ToArray())); }
                catch (Exception ex) { ErrorLog.Write("история игр", ex); }
            }
        }

        public static GameReport Last() { var l = Load(); return l.Count > 0 ? l[l.Count - 1] : null; }
    }

    // Окно «Отчёт об игре»
    class GameReportWindow : Form
    {
        public GameReportWindow(GameReport r)
        {
            Text = Lang.T("Отчёт об игре");
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            var ic = AppIcon.Load(0); if (ic != null) Icon = ic;
            Load += delegate { Native.DarkTitle(Handle); };
            int W = Ui.Px(660);

            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                             Padding = new Padding(Ui.Px(22), Ui.Px(18), Ui.Px(22), Ui.Px(18)), BackColor = Theme.Bg, Location = Point.Empty };
            Controls.Add(flow);
            flow.Controls.Add(new TextLabel { Text = r.Game, Font = new Font(Theme.FontTitle, 17f), ForeColor = Theme.Text, AutoSize = true, MaximumSize = new Size(W - Ui.Px(44), 0), Margin = new Padding(0) });
            string when = r.Start == DateTime.MinValue ? "" : r.Start.ToString("dd.MM HH:mm") + "–" + r.End.ToString("HH:mm") + " · ";
            flow.Controls.Add(new TextLabel { Text = when + Lang.T("сыграно:") + " " + Lang.T(r.Played) + (r.Headset != null ? " · VR: " + r.Headset : ""),
                                              Font = Theme.Small, ForeColor = Theme.TextDim, AutoSize = true, MaximumSize = new Size(W - Ui.Px(44), 0), Margin = new Padding(0, Ui.Px(2), 0, Ui.Px(12)) });

            // FPS (PresentMon) — широкой плиткой над остальными цифрами: средний и самые тяжёлые 1% кадров
            if (!double.IsNaN(r.AvgFps))
            {
                var fpsCard = new Card { Size = new Size(W - Ui.Px(44), Ui.Px(66)), Margin = new Padding(0, 0, 0, Ui.Px(6)) };
                fpsCard.Controls.Add(new Label { Text = Lang.T("FPS в среднем · самые тяжёлые 1% кадров"), Font = Theme.Small, ForeColor = Theme.TextDim, BackColor = Theme.Card, AutoSize = true, Location = new Point(Ui.Px(12), Ui.Px(9)) });
                fpsCard.Controls.Add(new Label { Text = r.AvgFps.ToString("0") + " · " + (double.IsNaN(r.Low1Fps) ? "—" : r.Low1Fps.ToString("0")), Font = new Font(Theme.FontSemi, 14f), ForeColor = Theme.Text, BackColor = Theme.Card, AutoSize = true, Location = new Point(Ui.Px(11), Ui.Px(28)) });
                flow.Controls.Add(fpsCard);
            }

            // Цифры — плитками
            var grid = new TableLayoutPanel { ColumnCount = 3, RowCount = 2, AutoSize = true, BackColor = Theme.Bg, Margin = new Padding(0, 0, 0, Ui.Px(10)) };
            for (int i = 0; i < 3; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, (W - Ui.Px(44)) / 3));
            for (int i = 0; i < 2; i++) grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Func<double, string, string> f = (v, fmt) => double.IsNaN(v) ? "—" : v.ToString(fmt);
            var tiles = new List<string[]> {
                new[] { "Температура видеокарты (пик)", f(r.MaxGpuTemp, "0") + " °C" },
                new[] { "Загрузка видеокарты (средняя)", f(r.AvgGpu, "0") + "%" },
                new[] { "Видеопамять (пик)", double.IsNaN(r.MaxVramGB) ? "—" : f(r.MaxVramGB, "0.0") + (double.IsNaN(r.VramTotalGB) ? "" : " / " + f(r.VramTotalGB, "0")) + " ГБ" },
                new[] { "Загрузка процессора (средняя)", f(r.AvgCpu, "0") + "%" },
                new[] { "Загрузка процессора (пик)", f(r.MaxCpu, "0") + "%" + (double.IsNaN(r.MaxCpuTemp) ? "" : " · " + f(r.MaxCpuTemp, "0") + " °C") },
                new[] { "Оперативная память (пик)", f(r.MaxRamPct, "0") + "%" }
            };
            // подпись длиннее плитки (так бывает по-немецки и по-украински) переносится, и весь её ряд становится выше
            int tileW = (W - Ui.Px(44)) / 3 - Ui.Px(6), nameW = tileW - Ui.Px(24);
            for (int i = 0; i < tiles.Count; i++)
            {
                int extra = tiles.Skip(i / 3 * 3).Take(3).Max(t => TextWrap.Measure(TextWrap.Wrap(Lang.T(t[0]), Theme.Small, nameW), Theme.Small).Height) - TextWrap.Measure("0", Theme.Small).Height;
                var card = new Card { Size = new Size(tileW, Ui.Px(66) + extra), Margin = new Padding(0, 0, Ui.Px(6), Ui.Px(6)) };
                card.Controls.Add(new TextLabel { Text = tiles[i][0], Font = Theme.Small, ForeColor = Theme.TextDim, BackColor = Theme.Card, AutoSize = true, MaximumSize = new Size(nameW, 0), Location = new Point(Ui.Px(14), Ui.Px(9)) });
                card.Controls.Add(new Label { Text = Lang.T(tiles[i][1]), Font = new Font(Theme.FontSemi, 14f), ForeColor = Theme.Text, BackColor = Theme.Card, AutoSize = true, Location = new Point(Ui.Px(11), Ui.Px(28) + extra) });
                grid.Controls.Add(card, i % 3, i / 3);
            }
            flow.Controls.Add(grid);

            // Выводы и советы
            foreach (var n in r.Notes)
            {
                string mark = n[0] == "ok" ? "✔" : n[0] == "warn" ? "⚠" : n[0] == "tip" ? "→" : "•";
                Color c = n[0] == "ok" ? Ui.Hex("#6CCB5F") : n[0] == "warn" ? Ui.Hex("#FCE100") : Theme.TextSecondary;
                var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, BackColor = Theme.Bg, Margin = new Padding(0, 0, 0, Ui.Px(6)) };
                row.Controls.Add(new Label { Text = mark, ForeColor = c, Font = Theme.Body, AutoSize = true, Margin = new Padding(0, 0, Ui.Px(4), 0) });
                row.Controls.Add(new TextLabel { Text = n[1], ForeColor = n[0] == "warn" ? Theme.Text : Theme.TextSecondary, Font = Theme.Body, AutoSize = true, MaximumSize = new Size(W - Ui.Px(80), 0), Margin = new Padding(0) });
                flow.Controls.Add(row);
            }

            var close = new RoundButton { Accent = true, Text = "Понятно", Height = Ui.Px(34), Margin = new Padding(0, Ui.Px(12), 0, 0) };
            close.FitWidth(120);
            close.Click += delegate { Close(); };
            flow.Controls.Add(close);
            AcceptButton = close; CancelButton = close;

            flow.PerformLayout();
            var pref = flow.GetPreferredSize(new Size(W, 0));
            ClientSize = new Size(Math.Max(W, pref.Width), pref.Height);
        }
    }

    // Отчёт после игры в главном окне
    partial class MainForm
    {
        GameReportWindow reportWin;

        void ShowGameReport(GameReport r)
        {
            if (r == null || IsDisposed || exiting) return;
            try { if (reportWin != null && !reportWin.IsDisposed) reportWin.Close(); } catch { }
            reportWin = new GameReportWindow(r);
            reportWin.Show();
            reportWin.TopMost = true; reportWin.TopMost = false;
            reportWin.Activate();
        }

        void OpenLastGameReport()
        {
            var r = GameHistory.Last();
            if (r == null) { ShowMsg("Отчётов пока нет: они появляются после игры, если включено «Автоматически при запуске игры»."); return; }
            ShowGameReport(r);
        }

        void ShowGameHistory()
        {
            ClearOut();
            var list = GameHistory.Load();
            Log.Head("Последние игры");
            if (list.Count == 0) { Log.Info("Пока пусто: отчёт появляется после игры, если включено «Автоматически при запуске игры»."); return; }
            foreach (var r in Enumerable.Reverse(list).Take(15))
            {
                bool bad = r.Notes.Any(n => n[0] == "warn");
                Log.Line((r.Start == DateTime.MinValue ? "" : r.Start.ToString("dd.MM HH:mm") + " · ") + r.Line, bad ? "warn" : "info");
                foreach (var n in r.Notes.Where(n => n[0] == "warn")) Log.Dim("    " + n[1]);
            }
        }

        // Профиль игры закончился — сохраняем отчёт и показываем окно (если включено)
        void OnGameReport(GameReport r)
        {
            RefreshSessionRow();
            if (r.Minutes >= 1 && AppSettings.GameReport) ShowGameReport(r);
        }
    }
}
