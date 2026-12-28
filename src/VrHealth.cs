using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Что видно о VR прямо сейчас. NaN и null означают «нет данных», а не ноль.
    class VrState
    {
        public bool HeadsetFound, WirelessHeadset, SteamVrRunning;
        public bool? StreamerRunning;                  // null — этому шлему стример на ПК не нужен (кабель, Steam Link)
        public string HeadsetName = "", WifiBand;      // WifiBand — null, если Wi-Fi не определён
        public double CableBps;                        // ПК подключён к роутеру кабелем: скорость порта, бит/с; 0 — кабеля нет
        public string OpenXrPath;                      // null — среда OpenXR не определена
        public bool? OpenXrKnown;                      // null — не определено; false — файла среды нет или он повреждён
        public bool? PowerHigh;                        // null — схему питания не прочитали
        public bool IsLaptop;
        public bool? OnCharger;                        // null — не ноутбук или не удалось узнать
        public double GpuLoad = double.NaN, GpuTemp = double.NaN, GpuPowerW = double.NaN, GpuLimitW = double.NaN, GpuMaxLimitW = double.NaN;
        public List<string> GpuThrottle = new List<string>();
        public double FreeRamGB = double.NaN;
    }

    // Один вывод проверки: вердикт, что не так, почему и что сделать. Ничего не меняет.
    class VrFinding
    {
        public string Level;        // bad, warn, nodata, ok
        public string Title, Cause, Advice;

        public VrFinding(string level, string title, string cause, string advice)
        {
            Level = level; Title = title; Cause = cause; Advice = advice;
        }
    }

    static class VrHealth
    {
        // Вердикты разделами окна проверки: что не так, почему и что сделать
        public static List<CheckSection> Sections(List<VrFinding> findings)
        {
            var list = new List<CheckSection>();
            foreach (var f in findings)
            {
                var s = new CheckSection { Title = f.Title };
                s.Lines.Add(new CheckLine(f.Level == "nodata" ? "dim" : f.Level, f.Cause));
                if (!string.IsNullOrEmpty(f.Advice)) s.Lines.Add(new CheckLine("tip", f.Advice));
                list.Add(s);
            }
            return list;
        }

        // Проверка целиком: строки идут в вывод, как у проверки компьютера
        public static void Run()
        {
            foreach (var s in Sections(Evaluate(Collect())))
            {
                Log.Head(s.Title);
                foreach (var l in s.Lines) Log.Line(l.Text, l.Kind);
            }
        }

        // Правила: из снимка состояния — вердикты. Без обращений к системе, поэтому их проверяют тесты на выдуманных данных.
        public static List<VrFinding> Evaluate(VrState s)
        {
            var f = new List<VrFinding>();
            if (!s.HeadsetFound)
                f.Add(new VrFinding("nodata", "Шлем не найден",
                    "Программа не видит подключённый шлем: ни SteamVR, ни Meta, ни Virtual Desktop его не показывают.",
                    "Подключи шлем и нажми «Проверить VR» ещё раз. Остальные проверки всё равно покажут состояние ПК."));

            // Беспроводная связь: кабель от ПК к роутеру или диапазон Wi-Fi
            if (s.HeadsetFound && s.WirelessHeadset)
            {
                if (s.CableBps > 0 && s.CableBps < 1e9)
                    f.Add(new VrFinding("warn", "Кабель к роутеру медленнее 1 Гбит/с",
                        "Беспроводному VR такой скорости может не хватить, и картинка будет дёргаться.",
                        "Проверь кабель (нужен Cat5e или Cat6) и порт роутера."));
                else if (s.CableBps > 0)
                    f.Add(new VrFinding("ok", "ПК подключён к роутеру кабелем",
                        "Для беспроводного VR это лучший вариант.",
                        "Шлем держи на 5 или 6 ГГц рядом с роутером."));
                else if (s.WifiBand == null)
                    f.Add(new VrFinding("nodata", "Диапазон Wi-Fi не определён",
                        "Программа не смогла прочитать диапазон Wi-Fi адаптера.",
                        "Проверь вручную в «Параметрах» → «Сеть и Интернет» → «Wi-Fi»: там видно частоту."));
                else if (s.WifiBand.StartsWith("2"))
                    f.Add(new VrFinding("bad", "Wi-Fi 2,4 ГГц — слишком медленно для VR",
                        "На этом диапазоне беспроводная картинка дёргается и задерживается.",
                        "Переведи ПК и шлем на 5 или 6 ГГц или подключи ПК к роутеру кабелем."));
                else
                    f.Add(new VrFinding("ok", "Диапазон Wi-Fi подходит",
                        "Диапазон подходит для беспроводного VR.",
                        "Если картинка всё равно дёргается, проверь соседние сети на том же канале."));
            }

            // Среда OpenXR: через неё запускаются VR-игры
            if (s.HeadsetFound || s.SteamVrRunning)
            {
                if (s.OpenXrKnown == false)
                    f.Add(new VrFinding("warn", "OpenXR",
                        "Файл среды, через которую запускаются VR-игры, удалён или повреждён: игры на OpenXR не запустятся.",
                        "Открой «Через что запускаются VR-игры (OpenXR)» и выбери SteamVR, Meta Horizon Link или Virtual Desktop."));
                else if (s.OpenXrKnown == null)
                    f.Add(new VrFinding("nodata", "Среда OpenXR не определена",
                        "Windows не сообщает активную среду OpenXR.",
                        "Выбери её вручную в разделе «VR» → «Через что запускаются VR-игры (OpenXR)»."));
            }

            // Стример беспроводного шлема
            if (s.HeadsetFound && s.WirelessHeadset && s.StreamerRunning == false)
                f.Add(new VrFinding("warn", "Стример не запущен",
                    "Беспроводной шлем без запущенного стримера не выводит картинку.",
                    "Запусти Virtual Desktop или Meta Horizon Link либо подключи шлем кабелем."));

            // Схема питания и батарея
            if (s.PowerHigh == null)
                f.Add(new VrFinding("nodata", "Схему питания не удалось прочитать",
                    "Программа не получила текущую схему Windows.",
                    "Проверь схему питания в «Параметрах» → «Система» → «Питание»."));
            else if (s.PowerHigh == false && s.OnCharger != false)
                f.Add(new VrFinding("warn", "Схема питания экономит энергию",
                    "Windows может снижать частоты процессора и видеокарты во время VR.",
                    "Включи «Питание на максимум» в разделе «Ускорение» и нажми «Ускорить»."));
            if (s.OnCharger == false)
                f.Add(new VrFinding("bad", "Ноутбук работает от батареи",
                    "От батареи видеокарта сильно режет мощность, VR дёргается.",
                    "Подключи зарядку."));

            // Видеокарта
            if (double.IsNaN(s.GpuLoad))
                f.Add(new VrFinding("nodata", "Видеокарта не опрошена",
                    "Программа не получила данные от видеокарты: нет ответа nvidia-smi или видеокарта не NVIDIA.",
                    "Для AMD и Intel эта проверка пока не работает."));
            else
            {
                if (s.GpuThrottle.Any(t => t.Contains("перегрев")))
                    f.Add(new VrFinding("bad", "Видеокарта перегревается",
                        "Из-за нагрева она снижает частоту, и картинка в шлеме дёргается.",
                        s.IsLaptop ? "Почисти вентиляторы ноутбука от пыли и приподними его сзади, чтобы снизу проходил воздух. Режим «Тихий» снизит нагрев, но и FPS."
                                   : "Почисти радиатор и корпус от пыли, проверь, что корпус продувается. Режим «Тихий» снизит нагрев, но и FPS."));
                bool atLimit = s.GpuLoad >= 90 && !double.IsNaN(s.GpuPowerW) && !double.IsNaN(s.GpuLimitW) && s.GpuPowerW >= 0.95 * s.GpuLimitW;
                if (atLimit && !double.IsNaN(s.GpuMaxLimitW) && s.GpuMaxLimitW > s.GpuLimitW + 1)
                    f.Add(new VrFinding("warn", "Видеокарта упирается в лимит мощности",
                        "Лимит ниже максимума, который допускает карта.",
                        s.IsLaptop ? "Лимит задаёт сам ноутбук: играй с родной зарядкой и в режиме «Турбо» (раздел «Ноутбук»)." : "Подними лимит в «Разгон и охлаждение» → «Видеокарта»."));
                else if (atLimit)
                    f.Add(new VrFinding("ok", "Видеокарта работает на полную",
                        "Для VR это нормально: карта занята картинкой.",
                        "Если картинка дёргается, снизь разрешение рендеринга в SteamVR."));
            }

            // Память
            if (double.IsNaN(s.FreeRamGB))
                f.Add(new VrFinding("nodata", "Память не измерена",
                    "Программа не смогла узнать свободную память.",
                    "Проверь её в диспетчере задач."));
            else if (s.FreeRamGB < 2)
                f.Add(new VrFinding("warn", "Мало свободной памяти",
                    "При нехватке памяти VR и игра подтормаживают.",
                    "Закрой лишнее: «Профили игр» → «Подготовка к игре»."));

            if (f.Count(x => x.Level == "bad" || x.Level == "warn") == 0)
                f.Add(new VrFinding("ok", "Серьёзных проблем не найдено",
                    "Проверенные показатели в порядке.",
                    s.GpuLoad < 50 ? "Перегрев и лимит мощности видны только под нагрузкой: проверь ещё раз во время VR-игры." : ""));
            return f.OrderBy(x => Rank(x.Level)).ToList();
        }

        static int Rank(string level)
        {
            switch (level)
            {
                case "bad": return 0;
                case "warn": return 1;
                case "nodata": return 2;
                default: return 3;
            }
        }

        // Какой процесс на ПК передаёт картинку в этот шлем; null — отдельная программа не нужна: шлем на кабеле или через Steam Link
        public static string StreamerOf(Headset h)
        {
            if (!h.WiFi) return null;
            if (h.Connection.StartsWith("Virtual Desktop")) return "VirtualDesktop.Streamer";
            return h.Connection.StartsWith("Air Link") ? "OVRServer_x64" : null;
        }

        // Сбор состояния с компьютера. Только чтение: ничего не меняет и не запускает.
        public static VrState Collect()
        {
            var s = new VrState();
            try
            {
                var hs = Headset.Detect();
                if (hs != null && hs.Found)
                {
                    s.HeadsetFound = true;
                    s.HeadsetName = hs.Name ?? "";
                    s.WirelessHeadset = hs.WiFi;
                    string streamer = StreamerOf(hs);
                    if (streamer != null) s.StreamerRunning = Util.Running(streamer);
                }
            }
            catch (Exception ex) { ErrorLog.Write("проверка VR: шлем", ex); }

            s.SteamVrRunning = Vr.SteamVrRunning();

            try
            {
                var cable = Info.UpAdapters().Where(a => a.Ethernet).ToList();
                if (cable.Count > 0) s.CableBps = cable.Max(a => a.Bps);
                if (s.CableBps <= 0) s.WifiBand = Info.WifiBand();
            }
            catch { s.WifiBand = null; }

            try
            {
                s.OpenXrPath = OpenXr.Active();
                s.OpenXrKnown = string.IsNullOrEmpty(s.OpenXrPath) ? (bool?)null : OpenXr.IsKnownRuntime(s.OpenXrPath);
            }
            catch { s.OpenXrKnown = null; }

            try
            {
                string guid, name;
                Power.GetActive(out guid, out name);
                s.PowerHigh = string.IsNullOrEmpty(guid) ? (bool?)null : WinPowerMode.Current() >= 2;   // схема на максимум или «Лучшая производительность»
            }
            catch { s.PowerHigh = null; }

            try
            {
                s.IsLaptop = Laptop.IsLaptop;
                if (s.IsLaptop) s.OnCharger = Laptop.OnAc;   // батарея бывает и у бесперебойника обычного ПК
            }
            catch { s.OnCharger = null; }

            try
            {
                var g = NvSmi.QueryOnce();
                if (g.Ok)
                {
                    s.GpuLoad = g.Util; s.GpuTemp = g.Temp; s.GpuPowerW = g.PowerW;
                    s.GpuLimitW = g.PowerLimitW; s.GpuMaxLimitW = g.PowerMaxW;
                    s.GpuThrottle = g.Throttle ?? new List<string>();
                }
            }
            catch { }

            try { s.FreeRamGB = Info.FreeRamGB(); } catch { s.FreeRamGB = double.NaN; }
            return s;
        }
    }
}
