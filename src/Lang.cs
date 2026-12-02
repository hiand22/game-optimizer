using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace VrOptimizer
{
    // Язык интерфейса: русский (исходный), украинский, английский.
    // Тексты пишутся в программе по-русски, а при выводе на экран переводятся по словарю ниже.
    // Фразы с числами — шаблоны с {0}, {1}; длинные составные строки переводятся по частям (строки, предложения, « · », «, »).
    static class Lang
    {
        public static readonly string[] Codes = { "ru", "uk", "en" };
        public static readonly string[] Names = { "Русский", "Українська", "English" };
        public static string Code = "ru";
        const string RegKey = @"Software\GameOptimizer";

        public static void Load()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RegKey))
                {
                    string v = k == null ? null : k.GetValue("Language") as string;
                    if (v != null && Codes.Contains(v)) Code = v;
                }
            }
            catch { }
        }

        public static void Save(string code)
        {
            if (!Codes.Contains(code)) return;
            Code = code;
            lock (cache) cache.Clear();
            try { using (var k = Registry.CurrentUser.CreateSubKey(RegKey)) k.SetValue("Language", code); } catch { }
        }

        // ---------- перевод
        class Template { public Regex Rx; public string[] Tr; public int Literal; }
        static Dictionary<string, string[]> exact;
        static List<Template> templates;
        static readonly Dictionary<string, string> cache = new Dictionary<string, string>();

        static void Build()
        {
            if (exact != null) return;
            var ex = new Dictionary<string, string[]>();
            var tp = new List<Template>();
            foreach (var e in Data)
            {
                var tr = new[] { e[1], e[2] };
                if (e[0].Contains("{0}"))
                {
                    string pattern = Regex.Replace(Regex.Escape(e[0]), @"\\\{(\d)\}", m => "(?<p" + m.Groups[1].Value + ">.+?)");
                    tp.Add(new Template { Rx = new Regex("^" + pattern + "$", RegexOptions.Singleline), Tr = tr, Literal = Regex.Replace(e[0], @"\{\d\}", "").Length });
                }
                else ex[e[0]] = tr;
            }
            templates = tp.OrderByDescending(t => t.Literal).ToList();
            exact = ex;
        }

        public static string T(string ru)
        {
            if (Code == "ru" || string.IsNullOrEmpty(ru)) return ru;
            string r;
            lock (cache) { if (cache.TryGetValue(ru, out r)) return r; }
            Build();
            r = Tr(ru, 0);
            lock (cache) { if (cache.Count > 5000) cache.Clear(); cache[ru] = r; }
            return r;
        }

        public static string F(string ruFormat, params object[] args) { return string.Format(T(ruFormat), args); }

        static int Idx { get { return Code == "uk" ? 0 : 1; } }

        static string Tr(string s, int depth)
        {
            if (string.IsNullOrEmpty(s) || depth > 6) return s;
            string[] t;
            if (exact.TryGetValue(s, out t)) return t[Idx];
            string trimmed = s.Trim();
            if (trimmed.Length != s.Length && trimmed.Length > 0)
            {
                int lead = s.IndexOf(trimmed, StringComparison.Ordinal);
                return s.Substring(0, lead) + Tr(trimmed, depth + 1) + s.Substring(lead + trimmed.Length);
            }
            // по частям: строки и « · » — независимые куски
            if (s.Contains("\n")) return string.Join("\n", s.Split('\n').Select(x => Tr(x, depth + 1)));
            if (s.Contains(" · ")) return string.Join(" · ", s.Split(new[] { " · " }, StringSplitOptions.None).Select(x => Tr(x, depth + 1)));
            // «число из числа» (2505 МГц из 3090, 0 из 20) — только для чисел, чтобы не трогать обычные фразы
            var num = Regex.Match(s, @"^(\d[\d.,]*(?:\s?[^\s\d]+)?)\s+из\s+(\d.*)$");
            if (num.Success) return Tr(num.Groups[1].Value, depth + 1) + (Code == "uk" ? " з " : " of ") + Tr(num.Groups[2].Value, depth + 1);
            foreach (var tp in templates)
            {
                var m = tp.Rx.Match(s);
                if (!m.Success) continue;
                bool spans = false;   // подстановка не должна захватывать соседнее предложение
                for (int i = 0; i < 6; i++) { var g = m.Groups["p" + i]; if (g.Success && Regex.IsMatch(g.Value, @"[.!?…]\s")) spans = true; }
                if (spans) continue;
                string res = tp.Tr[Idx];
                for (int i = 0; i < 6; i++)
                {
                    var g = m.Groups["p" + i];
                    if (g.Success) res = res.Replace("{" + i + "}", Tr(g.Value, depth + 1));
                }
                return res;
            }
            var sentences = Regex.Split(s, @"(?<=[.!?…])\s+");
            if (sentences.Length > 1) return string.Join(" ", sentences.Select(x => Tr(x, depth + 1)));
            if (s.EndsWith(".") && !s.EndsWith("..") && !s.EndsWith("…"))
            {
                string body = s.Substring(0, s.Length - 1), tb = Tr(body, depth + 1);
                if (tb != body) return tb + ".";
            }
            if (s.Contains(", ")) return string.Join(", ", s.Split(new[] { ", " }, StringSplitOptions.None).Select(x => Tr(x, depth + 1)));
            return s;
        }

        // ---------- словарь: русский → украинский → английский
        static readonly string[][] Data = {
            // единицы и короткие шаблоны
            new[] { "{0} Вт", "{0} Вт", "{0} W" },
            new[] { "{0} МГц", "{0} МГц", "{0} MHz" },
            new[] { "{0} ГГц", "{0} ГГц", "{0} GHz" },
            new[] { "{0} ГБ", "{0} ГБ", "{0} GB" },
            new[] { "{0} МБ", "{0} МБ", "{0} MB" },
            new[] { "{0} МБ/с", "{0} МБ/с", "{0} MB/s" },
            new[] { "{0} Мбит/с", "{0} Мбіт/с", "{0} Mbit/s" },
            new[] { "до {0}", "до {0}", "up to {0}" },
            new[] { "Вкл", "Увімк", "On" },
            new[] { "Выкл", "Вимк", "Off" },
            new[] { "вкл", "увімк", "on" },
            new[] { "выкл", "вимк", "off" },
            new[] { "есть", "є", "yes" },
            new[] { "нет", "немає", "no" },
            new[] { "нет данных", "немає даних", "no data" },
            new[] { "ошибка", "помилка", "error" },

            // общее
            new[] { "Игровой оптимизатор", "Ігровий оптимізатор", "Game Optimizer" },
            new[] { "Ускорение ПК для игр и VR", "Прискорення ПК для ігор і VR", "PC speed-up for games and VR" },
            new[] { "Отмена", "Скасувати", "Cancel" },
            new[] { "Закрыть", "Закрити", "Close" },
            new[] { "Применить", "Застосувати", "Apply" },
            new[] { "Проверить", "Перевірити", "Check" },
            new[] { "Показать", "Показати", "Show" },
            new[] { "Сбросить", "Скинути", "Reset" },
            new[] { "Включить", "Увімкнути", "Turn on" },
            new[] { "Поднять", "Підняти", "Raise" },
            new[] { "Ускорить", "Прискорити", "Speed up" },
            new[] { "Пусто", "Порожньо", "Empty" },
            new[] { "Результат", "Результат", "Result" },
            new[] { "Права администратора: есть", "Права адміністратора: є", "Administrator rights: yes" },
            new[] { "Без прав администратора —\nчасть функций не сработает", "Без прав адміністратора —\nчастина функцій не спрацює", "No administrator rights —\nsome features won't work" },
            new[] { "Версия {0}", "Версія {0}", "Version {0}" },
            new[] { "Сообщить о проблеме", "Повідомити про проблему", "Report a problem" },
            new[] { "Сообщить…", "Повідомити…", "Report…" },
            new[] { "Привет! Сейчас проверю, что мешает играм на этом компьютере…", "Привіт! Зараз перевірю, що заважає іграм на цьому комп'ютері…", "Hi! Checking what slows games down on this PC…" },
            new[] { "Программа обновлена до версии {0}", "Програму оновлено до версії {0}", "Updated to version {0}" },
            new[] { "«Игровой оптимизатор» уже открыт — посмотри на панели задач.", "«Ігровий оптимізатор» уже відкрито — подивись на панелі завдань.", "Game Optimizer is already open — check the taskbar." },
            new[] { "Ничего не отмечено — ничего не меняю.", "Нічого не позначено — нічого не змінюю.", "Nothing selected — nothing changed." },

            // меню и разделы
            new[] { "Главное", "Головне", "Home" },
            new[] { "Мониторинг", "Моніторинг", "Monitoring" },
            new[] { "Ускорение", "Прискорення", "Boost" },
            new[] { "Ускорение ПК", "Прискорення ПК", "PC boost" },
            new[] { "Перед игрой", "Перед грою", "Before gaming" },
            new[] { "Профили игр", "Профілі ігор", "Game profiles" },
            new[] { "Память", "Пам'ять", "Memory" },
            new[] { "Разгон и охлаждение", "Розгін і охолодження", "Overclock and cooling" },
            new[] { "Откат и обновления", "Відкат і оновлення", "Restore and updates" },
            new[] { "Настройки", "Налаштування", "Settings" },

            // «Главное»
            new[] { "Температуры и загрузка в реальном времени", "Температури й навантаження в реальному часі", "Live temperatures and load" },
            new[] { "Питание, игровой режим, запись Xbox", "Живлення, ігровий режим, запис Xbox", "Power, Game Mode, Xbox recording" },
            new[] { "Закрыть лишнее и ускорить VR", "Закрити зайве й прискорити VR", "Close extra apps and boost VR" },
            new[] { "Настройки под каждую игру", "Налаштування під кожну гру", "Settings for each game" },
            new[] { "Автозагрузка, фоновые службы, частота ОЗУ", "Автозавантаження, фонові служби, частота ОЗП", "Startup apps, background services, RAM speed" },
            new[] { "Настройки драйвера и DLSS", "Налаштування драйвера і DLSS", "Driver settings and DLSS" },
            new[] { "Режимы, разгон, вентиляторы", "Режими, розгін, вентилятори", "Modes, overclock, fans" },
            new[] { "Шлем, сеть и VR-программы", "Шолом, мережа і VR-програми", "Headset, network and VR apps" },
            new[] { "Проверка компьютера", "Перевірка комп'ютера", "PC check" },
            new[] { "Видеокарта, процессор, память, питание, сеть и фоновые программы — что мешает играм. Ничего не меняет.", "Відеокарта, процесор, пам'ять, живлення, мережа і фонові програми — що заважає іграм. Нічого не змінює.", "GPU, CPU, memory, power, network and background apps — what slows games down. Changes nothing." },
            new[] { "Видеокарта {0}", "Відеокарта {0}", "GPU {0}" },
            new[] { "Процессор {0}", "Процесор {0}", "CPU {0}" },
            new[] { "ОЗУ {0}", "ОЗП {0}", "RAM {0}" },
            new[] { "Свободно {0}", "Вільно {0}", "Free {0}" },
            new[] { "убрано из автозапуска: {0}", "прибрано з автозапуску: {0}", "removed from startup: {0}" },
            new[] { "Играешь: {0} — профиль «{1}»", "Граєш: {0} — профіль «{1}»", "Playing: {0} — profile «{1}»" },
            new[] { "Игр найдено: {0}", "Знайдено ігор: {0}", "Games found: {0}" },
            new[] { "автоматически при запуске: {0}", "автоматично під час запуску: {0}", "auto on launch: {0}" },
            new[] { "Ищу игры в Steam и Epic…", "Шукаю ігри в Steam і Epic…", "Looking for games in Steam and Epic…" },
            new[] { "Включено: {0}", "Увімкнено: {0}", "On: {0}" },
            new[] { "питание на максимум", "живлення на максимум", "max power" },
            new[] { "игровой режим", "ігровий режим", "Game Mode" },
            new[] { "запись Xbox выключена", "запис Xbox вимкнено", "Xbox recording off" },
            new[] { "Ещё не включено: питание на максимум, игровой режим, запись Xbox", "Ще не ввімкнено: живлення на максимум, ігровий режим, запис Xbox", "Not on yet: max power, Game Mode, Xbox recording" },
            new[] { "Видеокарта NVIDIA не найдена", "Відеокарту NVIDIA не знайдено", "NVIDIA GPU not found" },
            new[] { "изменено настроек: {0}", "змінено налаштувань: {0}", "settings changed: {0}" },
            new[] { "всё по умолчанию драйвера", "усе за замовчуванням драйвера", "all driver defaults" },
            new[] { "вышла {0}!", "вийшла {0}!", "{0} is out!" },
            new[] { "последняя", "остання", "latest" },
            new[] { "можно вернуть: {0}", "можна повернути: {0}", "can restore: {0}" },
            new[] { "возвращать нечего", "повертати нічого", "nothing to restore" },
            new[] { "Режим «{0}»", "Режим «{0}»", "Mode «{0}»" },
            new[] { "без разгона", "без розгону", "no overclock" },
            new[] { "разгон ядро {0}, память {1}", "розгін ядро {0}, пам'ять {1}", "OC core {0}, memory {1}" },
            new[] { "Найдено: {0}", "Знайдено: {0}", "Found: {0}" },
            new[] { "VR-программы не найдены", "VR-програми не знайдено", "No VR apps found" },
            new[] { "Сейчас открыто программ: {0}, занимают {1}", "Зараз відкрито програм: {0}, займають {1}", "Apps open now: {0}, using {1}" },
            new[] { "Лишних программ не открыто", "Зайвих програм не відкрито", "No extra apps open" },

            // мониторинг
            new[] { "Видеокарта", "Відеокарта", "GPU" },
            new[] { "Процессор", "Процесор", "CPU" },
            new[] { "Память, диск и сеть", "Пам'ять, диск і мережа", "Memory, disk and network" },
            new[] { "Сбрасывает частоты: {0}", "Скидає частоти: {0}", "Throttling: {0}" },
            new[] { "Температура · загрузка. Частоты не ограничены.", "Температура · навантаження. Частоти не обмежені.", "Temperature · load. Clocks not limited." },
            new[] { "Подробности есть только для видеокарт NVIDIA (через утилиту nvidia-smi).", "Подробиці є лише для відеокарт NVIDIA (через утиліту nvidia-smi).", "Details are available only for NVIDIA GPUs (via nvidia-smi)." },
            new[] { "Ядро", "Ядро", "Core" },
            new[] { "Видеопамять", "Відеопам'ять", "VRAM" },
            new[] { "Мощность", "Потужність", "Power" },
            new[] { "Вентилятор", "Вентилятор", "Fan" },
            new[] { "Запас до перегрева", "Запас до перегріву", "Thermal headroom" },
            new[] { "Режим", "Режим", "Mode" },
            new[] { "Загрузка памяти", "Навантаження пам'яті", "Memory load" },
            new[] { "Максимум", "Максимум", "Peak" },
            new[] { "температура за минуту", "температура за хвилину", "temperature, last minute" },
            new[] { "загрузка за минуту", "навантаження за хвилину", "load, last minute" },
            new[] { "занятость ОЗУ за минуту", "зайнятість ОЗП за хвилину", "RAM use, last minute" },
            new[] { "Загрузка · частота", "Навантаження · частота", "Load · clock" },
            new[] { "Датчик ACPI (материнская плата): {0}", "Датчик ACPI (материнська плата): {0}", "ACPI sensor (motherboard): {0}" },
            new[] { "Температура процессора без драйвера недоступна (смотри в HWiNFO)", "Температура процесора без драйвера недоступна (дивись у HWiNFO)", "CPU temperature needs a driver (see HWiNFO)" },
            new[] { "Ядер / потоков", "Ядер / потоків", "Cores / threads" },
            new[] { "Базовая частота", "Базова частота", "Base clock" },
            new[] { "{0} (максимум {1})", "{0} (максимум {1})", "{0} (peak {1})" },
            new[] { "Самые загруженные", "Найзавантаженіші", "Busiest" },
            new[] { "Загружено больше 80%", "Завантажено понад 80%", "Above 80%" },
            new[] { "Простаивает", "Простоює", "Idle" },
            new[] { "Оперативная память · диск · сеть", "Оперативна пам'ять · диск · мережа", "RAM · disk · network" },
            new[] { "Свободно ОЗУ", "Вільно ОЗП", "Free RAM" },
            new[] { "Максимум ОЗУ", "Максимум ОЗП", "Peak RAM" },
            new[] { "Диск занят", "Диск зайнятий", "Disk busy" },
            new[] { "Чтение", "Читання", "Read" },
            new[] { "Запись", "Запис", "Write" },
            new[] { "Сеть: приём", "Мережа: прийом", "Network: down" },
            new[] { "Сеть: отдача", "Мережа: віддача", "Network: up" },
            new[] { "Максимальные значения", "Максимальні значення", "Peak values" },
            new[] { "Считаются с момента открытия этого раздела (или с начала игры, если работает профиль игры).", "Рахуються з моменту відкриття цього розділу (або з початку гри, якщо працює профіль гри).", "Counted since this page was opened (or since the game started, if a game profile is active)." },
            new[] { "лимит мощности", "ліміт потужності", "power limit" },
            new[] { "аппаратное снижение", "апаратне зниження", "hardware slowdown" },
            new[] { "перегрев (драйвер)", "перегрів (драйвер)", "overheat (driver)" },
            new[] { "перегрев (аппаратно)", "перегрів (апаратно)", "overheat (hardware)" },
            new[] { "Процессы", "Процеси", "Processes" },
            new[] { "Имя", "Ім'я", "Name" },
            new[] { "ЦП", "ЦП", "CPU" },
            new[] { "Диск", "Диск", "Disk" },
            new[] { "Собираю данные…", "Збираю дані…", "Collecting data…" },
            new[] { "Система", "Система", "System" },
            new[] { "Как в диспетчере задач: кто сейчас нагружает компьютер. Нажми на столбец, чтобы отсортировать.", "Як у диспетчері завдань: хто зараз навантажує комп'ютер. Натисни на стовпець, щоб відсортувати.", "Like Task Manager: what is loading the PC right now. Click a column to sort." },
            new[] { "Играешь: {0} — выделена цветом.", "Граєш: {0} — виділено кольором.", "Playing: {0} — highlighted." },

            // ускорение, перед игрой, VR, память, NVIDIA
            new[] { "Питание на максимум", "Живлення на максимум", "Max power" },
            new[] { "Без экономии энергии для процессора, USB, Wi-Fi и PCIe — без просадок частот в играх", "Без економії енергії для процесора, USB, Wi-Fi і PCIe — без просідань частот в іграх", "No power saving for CPU, USB, Wi-Fi and PCIe — no clock drops in games" },
            new[] { "Игровой режим Windows", "Ігровий режим Windows", "Windows Game Mode" },
            new[] { "Windows отдаёт игре приоритет и не мешает обновлениями", "Windows віддає грі пріоритет і не заважає оновленнями", "Windows gives the game priority and holds back updates" },
            new[] { "Выключить запись Xbox Game Bar", "Вимкнути запис Xbox Game Bar", "Turn off Xbox Game Bar recording" },
            new[] { "Меньше фоновой нагрузки. Win+Alt+R перестанет записывать видео", "Менше фонового навантаження. Win+Alt+R перестане записувати відео", "Less background load. Win+Alt+R will stop recording video" },
            new[] { "Применить включённое", "Застосувати ввімкнене", "Apply selected" },
            new[] { "Всё можно вернуть в «Настройках» → «Вернуть как было»", "Усе можна повернути в «Налаштуваннях» → «Повернути як було»", "Everything can be undone in «Settings» → «Restore»" },
            new[] { "Закрыть лишнее перед игрой", "Закрити зайве перед грою", "Close extra apps before gaming" },
            new[] { "Выбираешь программы, которые закрыть, — освободятся память и процессор. VR-программы, если запущены, получат высокий приоритет.", "Обираєш програми, які закрити, — звільняться пам'ять і процесор. VR-програми, якщо запущені, отримають високий пріоритет.", "Pick apps to close to free memory and CPU. Running VR apps get high priority." },
            new[] { "Выбрать программы…", "Вибрати програми…", "Choose apps…" },
            new[] { "Проверка VR", "Перевірка VR", "VR check" },
            new[] { "VR-программы, сеть для беспроводного VR и советы для Quest Link, Virtual Desktop и SteamVR. Ничего не меняет.", "VR-програми, мережа для бездротового VR і поради для Quest Link, Virtual Desktop і SteamVR. Нічого не змінює.", "VR apps, network for wireless VR and tips for Quest Link, Virtual Desktop and SteamVR. Changes nothing." },
            new[] { "VR-программы на мощную видеокарту", "VR-програми на потужну відеокарту", "VR apps on the powerful GPU" },
            new[] { "Важно для ноутбуков с двумя видеокартами: SteamVR, Quest Link и Virtual Desktop будут работать на дискретной.", "Важливо для ноутбуків із двома відеокартами: SteamVR, Quest Link і Virtual Desktop працюватимуть на дискретній.", "For laptops with two GPUs: SteamVR, Quest Link and Virtual Desktop will run on the dedicated GPU." },
            new[] { "Высокий приоритет для VR", "Високий пріоритет для VR", "High priority for VR" },
            new[] { "Поднимает приоритет SteamVR, Quest Link и Virtual Desktop. Нажимай, когда VR уже запущен.", "Піднімає пріоритет SteamVR, Quest Link і Virtual Desktop. Натискай, коли VR уже запущено.", "Raises priority of SteamVR, Quest Link and Virtual Desktop. Press when VR is already running." },
            new[] { "Автозагрузка и фоновые службы", "Автозавантаження і фонові служби", "Startup apps and background services" },
            new[] { "Убирает из автозапуска то, что зря занимает оперативную память: телеметрию Intel, лаунчеры, Copilot. Программы не удаляются.", "Прибирає з автозапуску те, що даремно займає оперативну пам'ять: телеметрію Intel, лаунчери, Copilot. Програми не видаляються.", "Removes from startup what wastes RAM: Intel telemetry, launchers, Copilot. Apps are not uninstalled." },
            new[] { "Выбрать, что выключить…", "Вибрати, що вимкнути…", "Choose what to turn off…" },
            new[] { "Частота оперативной памяти", "Частота оперативної пам'яті", "RAM speed" },
            new[] { "Текущая и заявленная частота планок, включён ли XMP/EXPO. Менять частоту можно только в BIOS — программа подскажет где.", "Поточна й заявлена частота планок, чи ввімкнено XMP/EXPO. Змінювати частоту можна лише в BIOS — програма підкаже де.", "Current and rated RAM speed, whether XMP/EXPO is on. Speed can only be changed in BIOS — the app shows where." },
            new[] { "Перезагрузить в BIOS", "Перезавантажити в BIOS", "Restart into BIOS" },
            new[] { "Компьютер перезагрузится сразу в настройки BIOS — там включается профиль XMP/EXPO для памяти.", "Комп'ютер перезавантажиться одразу в налаштування BIOS — там вмикається профіль XMP/EXPO для пам'яті.", "The PC restarts straight into BIOS — that's where the XMP/EXPO memory profile is enabled." },
            new[] { "Настройки видеокарты", "Налаштування відеокарти", "GPU settings" },
            new[] { "Электропитание, задержка, качество текстур, V-Sync и DLSS 4.5 — каждая настройка отдельно, с подсказками и готовыми профилями.", "Електроживлення, затримка, якість текстур, V-Sync і DLSS 4.5 — кожне налаштування окремо, з підказками й готовими профілями.", "Power, latency, texture quality, V-Sync and DLSS 4.5 — each setting separately, with tips and presets." },
            new[] { "Открыть настройки…", "Відкрити налаштування…", "Open settings…" },

            // профили игр
            new[] { "Твой ПК", "Твій ПК", "Your PC" },
            new[] { "Определяю класс компьютера…", "Визначаю клас комп'ютера…", "Detecting PC class…" },
            new[] { "Найти игры заново", "Знайти ігри заново", "Find games again" },
            new[] { "Автоматически при запуске игры", "Автоматично під час запуску гри", "Automatically when a game starts" },
            new[] { "Пока программа открыта (можно свернуть): игре — повышенный приоритет, питание — на максимум, для VR — приоритет VR. После игры всё вернётся и появится сводка.", "Поки програма відкрита (можна згорнути): грі — підвищений пріоритет, живлення — на максимум, для VR — пріоритет VR. Після гри все повернеться і з'явиться зведення.", "While the app is open (can be minimized): the game gets higher priority, power goes to max, VR apps get priority. Afterwards everything is restored and a summary appears." },
            new[] { "Сейчас", "Зараз", "Now" },
            new[] { "Игры", "Ігри", "Games" },
            new[] { "Ищу игры в Steam и Epic Games…", "Шукаю ігри в Steam і Epic Games…", "Looking for games in Steam and Epic Games…" },
            new[] { "Твой ПК: класс «{0}»", "Твій ПК: клас «{0}»", "Your PC: «{0}» class" },
            new[] { "Профиль каждой игры и советы по графике подобраны под это железо.", "Профіль кожної гри й поради щодо графіки підібрано під це залізо.", "Each game's profile and graphics tips are tuned for this hardware." },
            new[] { "Начальный", "Початковий", "Entry" },
            new[] { "Средний", "Середній", "Mid" },
            new[] { "Высокий", "Високий", "High" },
            new[] { "Топовый", "Топовий", "Top" },
            new[] { "{0} ядер", "{0} ядер", "{0} cores" },
            new[] { "{0} ГБ ОЗУ", "{0} ГБ ОЗП", "{0} GB RAM" },
            new[] { "Игры не найдены. Ищу в Steam и Epic Games — если игра стоит в другом месте, профиль для неё пока не включится.", "Ігор не знайдено. Шукаю в Steam і Epic Games — якщо гра встановлена деінде, профіль для неї поки не ввімкнеться.", "No games found. I look in Steam and Epic Games — games installed elsewhere won't get a profile yet." },
            new[] { "Нашёл {0} в Steam и Epic. Справа — профиль каждой игры: «Авто» — программа выбрала сама, можно поменять. «?» — советы по настройкам графики под твоё железо.", "Знайшов {0} у Steam і Epic. Праворуч — профіль кожної гри: «Авто» — програма обрала сама, можна змінити. «?» — поради щодо графіки під твоє залізо.", "Found {0} in Steam and Epic. On the right is each game's profile: «Auto» means the app chose it, you can change it. «?» — graphics tips for your hardware." },
            new[] { "при запуске: высокий приоритет, питание на максимум", "під час запуску: високий пріоритет, живлення на максимум", "on launch: high priority, max power" },
            new[] { "при запуске: приоритет VR, питание на максимум", "під час запуску: пріоритет VR, живлення на максимум", "on launch: VR priority, max power" },
            new[] { "профиль выключен — программа эту игру не трогает", "профіль вимкнено — програма цю гру не чіпає", "profile off — the app leaves this game alone" },
            new[] { "при запуске: повышенный приоритет, питание на максимум", "під час запуску: підвищений пріоритет, живлення на максимум", "on launch: above-normal priority, max power" },
            new[] { "Авто — {0}", "Авто — {0}", "Auto — {0}" },
            new[] { "Качество", "Якість", "Quality" },
            new[] { "Максимум FPS", "Максимум FPS", "Max FPS" },
            new[] { "Выключен", "Вимкнено", "Off" },
            new[] { "Советы: {0}", "Поради: {0}", "Tips: {0}" },
            new[] { "Сейчас играешь: {0}", "Зараз граєш: {0}", "Now playing: {0}" },
            new[] { "Включён профиль «{0}». Когда закроешь игру, всё вернётся как было, а здесь появится сводка.", "Увімкнено профіль «{0}». Коли закриєш гру, усе повернеться як було, а тут з'явиться зведення.", "Profile «{0}» is on. When you close the game everything is restored and a summary appears here." },
            new[] { "Последняя игра", "Остання гра", "Last game" },

            // разгон и охлаждение
            new[] { "Режим работы", "Режим роботи", "Performance mode" },
            new[] { "Тихий", "Тихий", "Silent" },
            new[] { "Баланс", "Баланс", "Balanced" },
            new[] { "Турбо", "Турбо", "Turbo" },
            new[] { "Вручную", "Вручну", "Manual" },
            new[] { "Разгон видеокарты", "Розгін відеокарти", "GPU overclock" },
            new[] { "Разогнать автоматически", "Розігнати автоматично", "Auto overclock" },
            new[] { "Вручную…", "Вручну…", "Manual…" },
            new[] { "Сколько можно разогнать", "Скільки можна розігнати", "Overclock headroom" },
            new[] { "Текущий разгон, пределы драйвера, запас по мощности и температуре и что держат такие же карты у других. Ничего не меняет.", "Поточний розгін, межі драйвера, запас за потужністю й температурою і що тримають такі самі карти в інших. Нічого не змінює.", "Current overclock, driver limits, power and thermal headroom, and what the same cards hold for others. Changes nothing." },
            new[] { "Безопасно ли?", "Чи безпечно?", "Is it safe?" },
            new[] { "Сбросить к заводским", "Скинути до заводських", "Reset to defaults" },
            new[] { "Разгон 0, мощность и вентиляторы — заводские, турбобуст — как был. Разгон сбрасывает и перезагрузка.", "Розгін 0, потужність і вентилятори — заводські, CPU Boost — як був. Розгін скидає й перезавантаження.", "Overclock 0, power and fans back to stock, CPU Boost as before. A restart also resets the overclock." },
            new[] { "Видеокарта: {0}", "Відеокарта: {0}", "GPU: {0}" },
            new[] { "Процессор: {0}", "Процесор: {0}", "CPU: {0}" },
            new[] { "{0} Вт (заводская)", "{0} Вт (заводська)", "{0} W (stock)" },
            new[] { "до {0} Вт (из {1})", "до {0} Вт (з {1})", "up to {0} W (of {1})" },
            new[] { "{0} Вт — это максимум для неё", "{0} Вт — це максимум для неї", "{0} W — the max for this card" },
            new[] { "тихая кривая вентиляторов", "тиха крива вентиляторів", "silent fan curve" },
            new[] { "турбо-кривая вентиляторов (громче, но холоднее)", "турбо-крива вентиляторів (гучніше, але холодніше)", "turbo fan curve (louder but cooler)" },
            new[] { "вентиляторы постоянно {0}", "вентилятори постійно {0}", "fans fixed at {0}" },
            new[] { "вентиляторы — автоматика", "вентилятори — автоматика", "fans on auto" },
            new[] { "Для работы и кино — в тяжёлых играх FPS ниже.", "Для роботи й кіно — у важких іграх FPS нижчий.", "For work and movies — lower FPS in heavy games." },
            new[] { "Для тяжёлых игр и VR.", "Для важких ігор і VR.", "For heavy games and VR." },
            new[] { "Как задумал производитель: {0}", "Як задумав виробник: {0}", "As the manufacturer intended: {0}" },
            new[] { "Сейчас: {0}", "Зараз: {0}", "Now: {0}" },
            new[] { "вентилятор {0} (авто)", "вентилятор {0} (авто)", "fan {0} (auto)" },
            new[] { "вентилятор {0} (программа)", "вентилятор {0} (програма)", "fan {0} (app)" },
            new[] { "⚠ Работает MSI Afterburner — он перебивает разгон и вентиляторы. Закрой его.", "⚠ Працює MSI Afterburner — він перебиває розгін і вентилятори. Закрий його.", "⚠ MSI Afterburner is running — it overrides overclock and fans. Close it." },
            new[] { "Видеокарта NVIDIA не найдена — разгон недоступен.", "Відеокарту NVIDIA не знайдено — розгін недоступний.", "No NVIDIA GPU — overclocking unavailable." },
            new[] { "Читаю текущий разгон…", "Читаю поточний розгін…", "Reading current overclock…" },
            new[] { "Сейчас: заводские частоты, разгона нет.", "Зараз: заводські частоти, розгону немає.", "Now: stock clocks, no overclock." },
            new[] { "Сейчас: ядро {0} МГц, память {1} МГц.", "Зараз: ядро {0} МГц, пам'ять {1} МГц.", "Now: core {0} MHz, memory {1} MHz." },
            new[] { "{0}: по отзывам владельцев (обзоры, Reddit, форумы) обычно держат {1}", "{0}: за відгуками власників (огляди, Reddit, форуми) зазвичай тримають {1}", "{0}: owners report (reviews, Reddit, forums) it usually holds {1}" },
            new[] { "ядро {0}, память {1}", "ядро {0}, пам'ять {1}", "core {0}, memory {1}" },
            new[] { "ядро {0}", "ядро {0}", "core {0}" },
            new[] { "память {0}", "пам'ять {0}", "memory {0}" },
            new[] { "память {0} (память GDDR6X сильно греется)", "пам'ять {0} (пам'ять GDDR6X сильно гріється)", "memory {0} (GDDR6X memory runs hot)" },
            new[] { "эта видеокарта", "ця відеокарта", "this GPU" },
            new[] { "сильно зависит от карты — начинай с ядра +50 МГц", "сильно залежить від карти — починай з ядра +50 МГц", "depends a lot on the card — start with core +50 MHz" },
            new[] { "После перезагрузки разгон сбросился (был ядро {0} МГц, память {1} МГц) — «Разогнать автоматически» вернёт его.", "Після перезавантаження розгін скинувся (було ядро {0} МГц, пам'ять {1} МГц) — «Розігнати автоматично» поверне його.", "The overclock was reset by a restart (was core {0} MHz, memory {1} MHz) — «Auto overclock» brings it back." },
            new[] { "Процессор: {0} Вт", "Процесор: {0} Вт", "CPU: {0} W" },
            new[] { "частота без ограничения", "частота без обмеження", "no frequency cap" },
            new[] { "частота не выше {0}", "частота не вище {0}", "max frequency {0}" },
            new[] { "не выше {0}", "не вище {0}", "max {0}" },
            new[] { "Турбобуст (7 режимов) и ограничение частоты — в «Вручную».", "CPU Boost (7 режимів) і обмеження частоти — у «Вручну».", "CPU Boost (7 modes) and frequency cap — in «Manual»." },
            new[] { "Множитель заблокирован (разгоняются только модели Intel с буквой K) — частоты не поднять.", "Множник заблоковано (розганяються лише моделі Intel з літерою K) — частоти не підняти.", "Multiplier is locked (only Intel K models overclock) — clocks can't be raised." },
            new[] { "Режим работы меняет турбобуст: «Тихий» выключает, «Турбо» делает агрессивным.", "Режим роботи змінює CPU Boost: «Тихий» вимикає, «Турбо» робить агресивним.", "The mode changes CPU Boost: «Silent» turns it off, «Turbo» makes it Aggressive." },
            new[] { "Разблокированная модель (K): настоящий разгон — в BIOS или официальной Intel XTU, программа его не трогает (для автоматики это рискованно).", "Розблокована модель (K): справжній розгін — у BIOS або офіційній Intel XTU, програма його не чіпає (для автоматики це ризиковано).", "Unlocked model (K): real overclocking is done in BIOS or official Intel XTU; the app doesn't touch it (too risky to automate)." },
            new[] { "Режим работы меняет только турбобуст.", "Режим роботи змінює лише CPU Boost.", "The mode only changes CPU Boost." },
            new[] { "Ryzen лучше всего ускоряется функцией Precision Boost Overdrive (PBO) в BIOS или в AMD Ryzen Master. Режим работы меняет только турбобуст.", "Ryzen найкраще прискорюється функцією Precision Boost Overdrive (PBO) у BIOS або в AMD Ryzen Master. Режим роботи змінює лише CPU Boost.", "Ryzen is best boosted with Precision Boost Overdrive (PBO) in BIOS or AMD Ryzen Master. The mode only changes CPU Boost." },
            new[] { "Режим работы меняет турбобуст процессора.", "Режим роботи змінює CPU Boost процесора.", "The mode changes CPU Boost." },
            new[] { "Для этого нужны права администратора: закрой программу, открой снова и нажми «Да» в окне Windows.", "Для цього потрібні права адміністратора: закрий програму, відкрий знову й натисни «Так» у вікні Windows.", "This needs administrator rights: close the app, open it again and click «Yes» in the Windows prompt." },
            new[] { "Вентиляторами программа управляет, пока она открыта (можно свернуть). Закроешь — снова автоматика производителя.", "Вентиляторами програма керує, поки вона відкрита (можна згорнути). Закриєш — знову автоматика виробника.", "The app controls the fans while it is open (can be minimized). Close it and the manufacturer's auto control returns." },
            new[] { "Включить?", "Увімкнути?", "Turn on?" },
            new[] { "Видеокарта NVIDIA не найдена — разгонять нечего.", "Відеокарту NVIDIA не знайдено — розганяти нічого.", "No NVIDIA GPU — nothing to overclock." },
            new[] { "Не получилось прочитать разгон: {0}", "Не вдалося прочитати розгін: {0}", "Couldn't read overclock: {0}" },
            new[] { "Выше среднего (+{0} / +{1})", "Вище середнього (+{0} / +{1})", "Above average (+{0} / +{1})" },
            new[] { "Осторожно (+{0} / +{1})", "Обережно (+{0} / +{1})", "Safe (+{0} / +{1})" },
            new[] { "Как было ({0} / {1})", "Як було ({0} / {1})", "As before ({0} / {1})" },
            new[] { "{0} — по отзывам владельцев (обзоры, Reddit, форумы) обычно держат {1}", "{0} — за відгуками власників (огляди, Reddit, форуми) зазвичай тримають {1}", "{0} — owners report (reviews, Reddit, forums) it usually holds {1}" },
            new[] { "•  «Выше среднего» — ядро +{0}, память +{1} МГц. Держит большинство карт, прирост обычно 4–8% FPS.", "•  «Вище середнього» — ядро +{0}, пам'ять +{1} МГц. Тримає більшість карт, приріст зазвичай 4–8% FPS.", "•  «Above average» — core +{0}, memory +{1} MHz. Most cards hold it, usually +4–8% FPS." },
            new[] { "•  «Осторожно» — ядро +{0}, память +{1} МГц. Почти наверняка стабильно.", "•  «Обережно» — ядро +{0}, пам'ять +{1} МГц. Майже напевно стабільно.", "•  «Safe» — core +{0}, memory +{1} MHz. Almost certainly stable." },
            new[] { "Напряжение не меняется, мощность — не выше заводской. Худшее, что бывает, — вылет игры или мерцание.", "Напруга не змінюється, потужність — не вище заводської. Найгірше, що буває, — виліт гри чи мерехтіння.", "Voltage is not changed, power stays within stock. Worst case: a game crash or flickering." },
            new[] { "Разгон действует до перезагрузки. После включения поиграй 10–15 минут в тяжёлую игру. Вылетело или появились полосы — нажми «Сбросить к заводским» (или просто перезагрузи ПК).", "Розгін діє до перезавантаження. Після ввімкнення пограй 10–15 хвилин у важку гру. Вилетіло або з'явилися смуги — натисни «Скинути до заводських» (або просто перезавантаж ПК).", "The overclock lasts until restart. After turning it on, play a heavy game for 10–15 minutes. Crash or artifacts — press «Reset to defaults» (or just restart the PC)." },
            new[] { "Не получилось: {0}", "Не вдалося: {0}", "Failed: {0}" },
            new[] { "Разгон включён: ядро +{0}, память +{1} МГц.", "Розгін увімкнено: ядро +{0}, пам'ять +{1} МГц.", "Overclock on: core +{0}, memory +{1} MHz." },
            new[] { "Теперь поиграй 10–15 минут в тяжёлую игру. Всё ровно — оставляй.", "Тепер пограй 10–15 хвилин у важку гру. Усе рівно — залишай.", "Now play a heavy game for 10–15 minutes. All smooth — keep it." },
            new[] { "Вылет, зависание, полосы или мерцание — «Сбросить к заводским» и попробуй «Осторожно».", "Виліт, зависання, смуги чи мерехтіння — «Скинути до заводських» і спробуй «Обережно».", "Crash, freeze, artifacts or flicker — «Reset to defaults» and try «Safe»." },
            new[] { "После перезагрузки частоты снова заводские — включить разгон можно здесь же в один клик.", "Після перезавантаження частоти знову заводські — увімкнути розгін можна тут же в один клік.", "After a restart clocks are stock again — turn the overclock back on here in one click." },
            new[] { "Свои настройки", "Свої налаштування", "Custom settings" },
            new[] { "Разгон: не получилось — {0}", "Розгін: не вдалося — {0}", "Overclock failed — {0}" },
            new[] { "Разгон: ядро {0}, память {1} МГц.", "Розгін: ядро {0}, пам'ять {1} МГц.", "Overclock: core {0}, memory {1} MHz." },
            new[] { "Проверь 10–15 минут в тяжёлой игре. Вылетело — сделай шаг меньше или «Сбросить к заводским».", "Перевір 10–15 хвилин у важкій грі. Вилетіло — зроби крок менше або «Скинути до заводських».", "Test for 10–15 minutes in a heavy game. Crashed — step down or «Reset to defaults»." },
            new[] { "Вернуть заводские настройки?\n\n•  разгон видеокарты — 0\n•  мощность — заводская\n•  вентиляторы — автоматика производителя\n•  турбобуст процессора — как был до программы", "Повернути заводські налаштування?\n\n•  розгін відеокарти — 0\n•  потужність — заводська\n•  вентилятори — автоматика виробника\n•  CPU Boost — як був до програми", "Restore defaults?\n\n•  GPU overclock — 0\n•  power — stock\n•  fans — manufacturer auto\n•  CPU Boost — as before the app" },
            new[] { "Заводские настройки", "Заводські налаштування", "Defaults" },
            new[] { "Мощность видеокарты: {0}", "Потужність відеокарти: {0}", "GPU power: {0}" },
            new[] { "до {0} Вт (заводская {1} Вт)", "до {0} Вт (заводська {1} Вт)", "up to {0} W (stock {1} W)" },
            new[] { "Мощность видеокарты не поменялась: {0}", "Потужність відеокарти не змінилася: {0}", "GPU power not changed: {0}" },
            new[] { "Вентиляторы: не получилось — {0}", "Вентилятори: не вдалося — {0}", "Fans: failed — {0}" },
            new[] { "Вентиляторы: {0}", "Вентилятори: {0}", "Fans: {0}" },
            new[] { "Работает, пока программа открыта (можно свернуть).", "Працює, поки програма відкрита (можна згорнути).", "Works while the app is open (can be minimized)." },
            new[] { "тихая кривая (при нагреве всё равно разгоняются)", "тиха крива (при нагріванні все одно розганяються)", "silent curve (still speeds up when hot)" },
            new[] { "турбо-кривая — громче, зато карта холоднее", "турбо-крива — гучніше, зате карта холодніша", "turbo curve — louder, but the card runs cooler" },
            new[] { "постоянно {0} (при 80 °C — не меньше 75 %, при 85 °C — 100 %)", "постійно {0} (при 80 °C — не менше 75 %, при 85 °C — 100 %)", "fixed {0} (at 80 °C at least 75 %, at 85 °C 100 %)" },
            new[] { "автоматика производителя", "автоматика виробника", "manufacturer auto" },
            new[] { "Процессор: не получилось — {0}", "Процесор: не вдалося — {0}", "CPU: failed — {0}" },
            new[] { "Windows не принял настройку", "Windows не прийняв налаштування", "Windows rejected the setting" },
            new[] { "не получилось прочитать схему питания", "не вдалося прочитати схему живлення", "couldn't read the power plan" },
            new[] { "Разгон видеокарты сброшен — заводские частоты.", "Розгін відеокарти скинуто — заводські частоти.", "GPU overclock reset — stock clocks." },
            new[] { "Разгон не сбросился: {0}. Перезагрузка компьютера тоже его сбросит.", "Розгін не скинувся: {0}. Перезавантаження комп'ютера теж його скине.", "Overclock not reset: {0}. Restarting the PC also resets it." },
            new[] { "Режим «{0}» включён, как в прошлый раз.", "Режим «{0}» увімкнено, як минулого разу.", "Mode «{0}» is on, as last time." },
            new[] { "драйвер этого не поддерживает", "драйвер цього не підтримує", "the driver doesn't support this" },
            new[] { "нужны права администратора", "потрібні права адміністратора", "administrator rights needed" },
            new[] { "видеокарта NVIDIA не найдена", "відеокарту NVIDIA не знайдено", "NVIDIA GPU not found" },
            new[] { "драйвер не принял значения", "драйвер не прийняв значення", "the driver rejected the values" },

            // окно «Вручную»
            new[] { "Разгон и охлаждение — вручную", "Розгін і охолодження — вручну", "Overclock and cooling — manual" },
            new[] { "Разгон видеокарты · {0}", "Розгін відеокарти · {0}", "GPU overclock · {0}" },
            new[] { "Напряжение программа не трогает. Разгон действует до перезагрузки.", "Напругу програма не чіпає. Розгін діє до перезавантаження.", "The app never touches voltage. The overclock lasts until restart." },
            new[] { "Мощность видеокарты (Power Limit)", "Потужність відеокарти (Power Limit)", "GPU Power Limit" },
            new[] { "Выше заводских {0} Вт эта карта не даёт — можно только снизить: тише и холоднее, FPS чуть ниже.", "Вище заводських {0} Вт ця карта не дає — можна лише знизити: тихіше й холодніше, FPS трохи нижчий.", "This card doesn't allow more than stock {0} W — you can only lower it: quieter and cooler, slightly lower FPS." },
            new[] { "Заводская — {0} Вт, можно от {1} до {2} Вт.", "Заводська — {0} Вт, можна від {1} до {2} Вт.", "Stock is {0} W, allowed {1} to {2} W." },
            new[] { "Недоступно для этой видеокарты.", "Недоступно для цієї відеокарти.", "Not available for this GPU." },
            new[] { "Вентиляторы видеокарты (Fan Control)", "Вентилятори відеокарти (Fan Control)", "GPU Fan Control" },
            new[] { "Кривая работает, пока программа открыта (можно свернуть). Страховка: при 80 °C — не меньше 75 %, при 85 °C — всегда 100 %.", "Крива працює, поки програма відкрита (можна згорнути). Страховка: при 80 °C — не менше 75 %, при 85 °C — завжди 100 %.", "The curve works while the app is open (can be minimized). Safety: at 80 °C at least 75 %, at 85 °C always 100 %." },
            new[] { "Auto — автоматика производителя", "Auto — автоматика виробника", "Auto — manufacturer control" },
            new[] { "Fan Curve: Silent — тихая", "Fan Curve: Silent — тиха", "Fan Curve: Silent" },
            new[] { "Fan Curve: Turbo — громче, холоднее", "Fan Curve: Turbo — гучніше, холодніше", "Fan Curve: Turbo — louder, cooler" },
            new[] { "Fixed Speed — постоянные обороты", "Fixed Speed — постійні оберти", "Fixed Speed" },
            new[] { "Процессор (CPU Boost)", "Процесор (CPU Boost)", "CPU Boost" },
            new[] { "Ватты процессора (PL1/PL2) у настольных Intel меняются только в BIOS или Intel XTU. Здесь можно ограничить частоту — это тоже снижает ватты, температуру и шум.", "Вати процесора (PL1/PL2) у настільних Intel змінюються лише в BIOS або Intel XTU. Тут можна обмежити частоту — це теж знижує вати, температуру й шум.", "CPU power limits (PL1/PL2) on desktop Intel can only be changed in BIOS or Intel XTU. Here you can cap the frequency — that also lowers watts, temperature and noise." },
            new[] { "Сейчас процессор берёт {0} Вт.", "Зараз процесор бере {0} Вт.", "The CPU draws {0} W now." },
            new[] { "без ограничения", "без обмеження", "no limit" },
            new[] { "Default — как в Windows (не менять)", "Default — як у Windows (не змінювати)", "Default — as in Windows (don't change)" },
            new[] { "Disabled — тихо и холодно, но медленнее", "Disabled — тихо й холодно, але повільніше", "Disabled — quiet and cool, but slower" },
            new[] { "Enabled — обычный", "Enabled — звичайний", "Enabled — normal" },
            new[] { "Aggressive — максимум частоты (для игр)", "Aggressive — максимум частоти (для ігор)", "Aggressive — max clocks (for games)" },
            new[] { "Efficient Enabled — включается реже", "Efficient Enabled — вмикається рідше", "Efficient Enabled — boosts less often" },
            new[] { "Efficient Aggressive — экономно, но быстро", "Efficient Aggressive — економно, але швидко", "Efficient Aggressive — efficient but fast" },
            new[] { "Aggressive at Guaranteed — агрессивный, если гарантирован", "Aggressive at Guaranteed — агресивний, якщо гарантовано", "Aggressive at Guaranteed" },
            new[] { "Efficient Aggressive at Guaranteed — экономный агрессивный, если гарантирован", "Efficient Aggressive at Guaranteed — економний агресивний, якщо гарантовано", "Efficient Aggressive at Guaranteed" },
            new[] { "(холоднее и тише, но медленнее)", "(холодніше й тихіше, але повільніше)", "(cooler and quieter, but slower)" },

            // откат и обновления
            new[] { "Вернуть как было", "Повернути як було", "Restore" },
            new[] { "Всё, что меняла программа, можно вернуть целиком или по отдельным пунктам.", "Усе, що змінювала програма, можна повернути цілком або окремими пунктами.", "Everything the app changed can be restored at once or item by item." },
            new[] { "Выбрать, что вернуть…", "Вибрати, що повернути…", "Choose what to restore…" },
            new[] { "Обновления", "Оновлення", "Updates" },
            new[] { "Проверить обновления", "Перевірити оновлення", "Check for updates" },
            new[] { "Обновить сейчас", "Оновити зараз", "Update now" },
            new[] { "Обновить до {0}", "Оновити до {0}", "Update to {0}" },
            new[] { "Установлена версия {0} от {1}.", "Встановлено версію {0} від {1}.", "Installed version {0} from {1}." },
            new[] { "Новые версии скачиваются с GitHub — программа сама проверяет их при запуске и раз в 6 часов.", "Нові версії завантажуються з GitHub — програма сама перевіряє їх під час запуску й раз на 6 годин.", "New versions come from GitHub — the app checks at start and every 6 hours." },
            new[] { "Новые сборки в папке программы подхватываются сами.", "Нові збірки в теці програми підхоплюються самі.", "New builds in the app folder are picked up automatically." },
            new[] { "Проверяю, есть ли новая версия…", "Перевіряю, чи є нова версія…", "Checking for a new version…" },
            new[] { "✔ Это последняя версия (проверено в {0}).", "✔ Це остання версія (перевірено о {0}).", "✔ This is the latest version (checked at {0})." },
            new[] { "✖ Не получилось проверить: {0}. Проверь интернет и нажми ещё раз.", "✖ Не вдалося перевірити: {0}. Перевір інтернет і натисни ще раз.", "✖ Couldn't check: {0}. Check your internet and try again." },
            new[] { "Вышла версия {0}. Что нового:", "Вийшла версія {0}. Що нового:", "Version {0} is out. What's new:" },
            new[] { "Вышла версия {0}. Скачать и обновить?", "Вийшла версія {0}. Завантажити й оновити?", "Version {0} is out. Download and update?" },
            new[] { "Вышла новая версия {0}. Обновление займёт пару секунд.", "Вийшла нова версія {0}. Оновлення займе кілька секунд.", "New version {0} is out. Updating takes a few seconds." },
            new[] { "Что-то не работает или выдаёт ошибку? Отправь отчёт разработчику — перед отправкой покажу, что в нём. Личных данных там нет.", "Щось не працює або видає помилку? Надішли звіт розробнику — перед надсиланням покажу, що в ньому. Особистих даних там немає.", "Something broken or showing an error? Send a report to the developer — you'll see its contents first. No personal data inside." },
            new[] { "Безопасность: перенести программу в Program Files?", "Безпека: перенести програму в Program Files?", "Security: move the app to Program Files?" },
            new[] { "Сейчас она лежит в папке пользователя — туда может писать любая программа без прав администратора, и её файл можно незаметно подменить. В Program Files так нельзя.", "Зараз вона лежить у теці користувача — туди може писати будь-яка програма без прав адміністратора, і її файл можна непомітно підмінити. У Program Files так не можна.", "It now sits in your user folder — any app without admin rights can write there and quietly replace it. That's not possible in Program Files." },
            new[] { "Ярлыки (рабочий стол, «Пуск», панель задач) обновятся сами, настройки сохранятся. Программа перезапустится.", "Ярлики (робочий стіл, «Пуск», панель завдань) оновляться самі, налаштування збережуться. Програма перезапуститься.", "Shortcuts (desktop, Start, taskbar) update automatically, settings are kept. The app will restart." },

            // настройки
            new[] { "Язык", "Мова", "Language" },
            new[] { "Язык интерфейса программы. После выбора программа перезапустится.", "Мова інтерфейсу програми. Після вибору програма перезапуститься.", "App interface language. The app restarts after you pick one." },
            new[] { "Перевод", "Переклад", "Translation" },
            new[] { "Основной интерфейс переведён. Подробные отчёты в «Результате» и подсказки к настройкам NVIDIA пока частично на русском — переведу в следующих версиях.", "Основний інтерфейс перекладено. Докладні звіти в «Результаті» і підказки до налаштувань NVIDIA поки частково російською — перекладу в наступних версіях.", "The main interface is translated. Detailed reports in «Result» and NVIDIA setting tips are partly in Russian for now — they'll be translated in later versions." },
            new[] { "Что-то пошло не так:", "Щось пішло не так:", "Something went wrong:" },
            new[] { "Отправить отчёт разработчику, чтобы ошибку исправили? Сначала покажу, что в нём (личных данных там нет).", "Надіслати звіт розробнику, щоб помилку виправили? Спершу покажу, що в ньому (особистих даних там немає).", "Send a report to the developer so the bug gets fixed? You'll see its contents first (no personal data)." },
            new[] { "Не получилось перезапустить: {0}", "Не вдалося перезапустити: {0}", "Couldn't restart: {0}" },
            new[] { "Напряжение программа не трогает.", "Напругу програма не чіпає.", "The app never touches voltage." },
            new[] { "Разгон действует до перезагрузки.", "Розгін діє до перезавантаження.", "The overclock lasts until restart." },
            new[] { "Ватты процессора (PL1/PL2) у настольных Intel меняются только в BIOS или Intel XTU.", "Вати процесора (PL1/PL2) у настільних Intel змінюються лише в BIOS або Intel XTU.", "CPU power limits (PL1/PL2) on desktop Intel can only be changed in BIOS or Intel XTU." },
            new[] { "Здесь можно ограничить частоту — это тоже снижает ватты, температуру и шум.", "Тут можна обмежити частоту — це теж знижує вати, температуру й шум.", "Here you can cap the frequency — that also lowers watts, temperature and noise." },
            new[] { "{0} Вт ({1})", "{0} Вт ({1})", "{0} W ({1})" },
            new[] { "установка", "встановлення", "setup" },
            new[] { "Рядом с программой лежит новая сборка {0} — обновление займёт пару секунд.", "Поруч із програмою лежить нова збірка {0} — оновлення займе кілька секунд.", "A new build {0} is next to the app — updating takes a few seconds." },
            new[] { "…и ещё {0}", "…і ще {0}", "…and {0} more" },            new[] { "Уже установлена версия {0} — установщик заменит её на {1}", "Уже встановлено версію {0} — інсталятор замінить її на {1}", "Version {0} is installed — setup will replace it with {1}" },
            new[] { "Настройки сохранятся.", "Налаштування збережуться.", "Settings are kept." },
            new[] { "Программа переедет в Program Files — там её файл нельзя подменить без прав администратора.", "Програма переїде в Program Files — там її файл не можна підмінити без прав адміністратора.", "The app moves to Program Files — its file can't be replaced there without admin rights." },
            new[] { "Ярлыки обновятся сами.", "Ярлики оновляться самі.", "Shortcuts update automatically." },
            new[] { "Программа сейчас открыта — после установки закрой её и открой снова из меню «Пуск».", "Програма зараз відкрита — після встановлення закрий її й відкрий знову з меню «Пуск».", "The app is open now — after setup close it and open it again from the Start menu." },
            new[] { "Программа сейчас открыта — после установки она сама предложит перезапуститься в новую версию.", "Програма зараз відкрита — після встановлення вона сама запропонує перезапуститися в нову версію.", "The app is open now — after setup it will offer to restart into the new version." },            new[] { "Default — не менять", "Default — не змінювати", "Default — don't change" },
            new[] { "Как в Windows: Параметры → Система → Питание.", "Як у Windows: Параметри → Система → Живлення.", "Same as in Windows: Settings → System → Power." },
            new[] { "Лимиты мощности", "Ліміти потужності", "Power limits" },
            new[] { "Профиль вентилятора видеокарты, % / °C", "Профіль вентилятора відеокарти, % / °C", "GPU fan curve, % / °C" },
            new[] { "К сетке", "До сітки", "Snap to grid" },
            new[] { "Тащи точки мышкой: сколько % вентилятора при какой температуре.", "Тягни точки мишкою: скільки % вентилятора за якої температури.", "Drag the points: fan % at each temperature." },
            new[] { "Красная зона — страховка от перегрева.", "Червона зона — страховка від перегріву.", "The red zone is overheating protection." },
            new[] { "Работает, пока программа открыта.", "Працює, поки програма відкрита.", "Works while the app is open." },
            new[] { "Кулерами процессора и корпуса управляет BIOS.", "Кулерами процесора й корпусу керує BIOS.", "CPU and case fans are controlled by the BIOS." },
            new[] { "Режим питания Windows. Сейчас: {0}.", "Режим живлення Windows. Зараз: {0}.", "Windows power mode. Now: {0}." },
            new[] { "Как процессор сам поднимает частоту.", "Як процесор сам піднімає частоту.", "How the CPU raises its own clocks." },
            new[] { "другая схема питания", "інша схема живлення", "another power plan" },
            new[] { "Windows Power Mode: как было до программы.", "Windows Power Mode: як було до програми.", "Windows Power Mode: back to how it was." },
            new[] { "PL1/PL2 на настольных Intel — только в BIOS.", "PL1/PL2 на настільних Intel — лише в BIOS.", "On desktop Intel, PL1/PL2 are set only in BIOS." },
            new[] { "Ограничь частоту — будет меньше ватт, тише и холоднее.", "Обмеж частоту — буде менше ват, тихіше й холодніше.", "Cap the clock — fewer watts, quieter and cooler." },
            new[] { "{0} обычно держит {1} (по отзывам владельцев).", "{0} зазвичай тримає {1} (за відгуками власників).", "{0} usually holds {1} (owner reports)." },
            new[] { "Напряжение не трогается, разгон сбрасывается перезагрузкой.", "Напруга не змінюється, розгін скидається перезавантаженням.", "Voltage is untouched; a restart resets the overclock." },
            new[] { "Прибавка к частоте ядра: больше FPS.", "Прибавка до частоти ядра: більше FPS.", "Extra core clock: more FPS." },
            new[] { "Слишком много — вылеты.", "Забагато — вильоти.", "Too much — crashes." },
            new[] { "Прибавка к частоте видеопамяти.", "Прибавка до частоти відеопам'яті.", "Extra video memory clock." },
            new[] { "Сколько ватт берёт видеокарта.", "Скільки ват бере відеокарта.", "How many watts the GPU may draw." },
            new[] { "Выше {0} Вт нельзя, ниже — тише и холоднее.", "Вище {0} Вт не можна, нижче — тихіше й холодніше.", "No more than {0} W; lower is quieter and cooler." },
            new[] { "Заводская — {0} Вт.", "Заводська — {0} Вт.", "Stock is {0} W." },
            new[] { "Сейчас: {0} Вт.", "Зараз: {0} Вт.", "Now: {0} W." },
            new[] { "Пределы драйвера, запас по мощности и температуре. Ничего не меняет.", "Межі драйвера, запас за потужністю й температурою. Нічого не змінює.", "Driver limits, power and thermal headroom. Changes nothing." },
            new[] { "Перетаскивай точки мышкой.", "Перетягуй точки мишкою.", "Drag the points with the mouse." },
            new[] { "Кривая работает, пока программа открыта (можно свернуть).", "Крива працює, поки програма відкрита (можна згорнути).", "The curve works while the app is open (can be minimized)." },
            new[] { "Красная зона — страховка: там программа всё равно поднимет обороты.", "Червона зона — страховка: там програма все одно підніме оберти.", "Red zone is the safety net: there the app raises the fan speed anyway." },
            new[] { "Кулеры процессора и корпуса управляет BIOS материнской платы.", "Кулерами процесора й корпусу керує BIOS материнської плати.", "CPU and case fans are controlled by the motherboard BIOS." },
            new[] { "Управление вентиляторами для этой видеокарты недоступно.", "Керування вентиляторами для цієї відеокарти недоступне.", "Fan control isn't available for this GPU." },
            new[] { "сейчас", "зараз", "now" },
            new[] { "не получилось", "не вдалося", "failed" },
            new[] { "своя кривая вентиляторов", "своя крива вентиляторів", "custom fan curve" },
            new[] { "своя кривая (при 80 °C — не меньше 75 %, при 85 °C — 100 %)", "своя крива (при 80 °C — не менше 75 %, при 85 °C — 100 %)", "custom curve (at 80 °C at least 75 %, at 85 °C 100 %)" },
            new[] { "схема «Высокая производительность» не найдена", "схему «Висока продуктивність» не знайдено", "High Performance plan not found" },
            new[] { "Обновление: Игровой оптимизатор", "Оновлення: Ігровий оптимізатор", "Updating: Game Optimizer" },
            new[] { "Удалить «Игровой оптимизатор»?", "Видалити «Ігровий оптимізатор»?", "Uninstall Game Optimizer?" },
            new[] { "Перед удалением программа вернёт настройки Windows и NVIDIA, которые она меняла.", "Перед видаленням програма поверне налаштування Windows і NVIDIA, які вона змінювала.", "Before uninstalling, the app restores the Windows and NVIDIA settings it changed." },
            new[] { "«Игровой оптимизатор» удалён.", "«Ігровий оптимізатор» видалено.", "Game Optimizer was uninstalled." },
            new[] { "Без прав администратора установить нельзя: программа ставится в Program Files, чтобы её файл нельзя было подменить.", "Без прав адміністратора встановити не можна: програма ставиться в Program Files, щоб її файл не можна було підмінити.", "Setup needs administrator rights: the app goes to Program Files so its file can't be replaced." },
            new[] { "Запусти установщик ещё раз и нажми «Да».", "Запусти інсталятор ще раз і натисни «Так».", "Run setup again and click «Yes»." },
            new[] { "Как программа разгоняет и почему это безопасно", "Як програма розганяє і чому це безпечно", "How the app overclocks and why it's safe" },
            new[] { "• Поднимается только частота ядра и памяти — так же, как в MSI Afterburner. Напряжение не меняется.", "• Піднімається лише частота ядра й пам'яті — так само, як у MSI Afterburner. Напруга не змінюється.", "• Only core and memory clocks are raised — same as in MSI Afterburner. Voltage is not changed." },
            new[] { "• Границы задаёт сам драйвер NVIDIA, мощность — не выше заводской. Перегреться карте не даст её собственная защита.", "• Межі задає сам драйвер NVIDIA, потужність — не вище заводської. Перегрітися карті не дасть її власний захист.", "• Limits come from the NVIDIA driver, power stays within stock. The card's own protection prevents overheating." },
            new[] { "• Худшее, что может случиться при слишком сильном разгоне, — вылет игры, мерцание или полосы на экране. Это лечится кнопкой «Сбросить к заводским» или перезагрузкой: после неё частоты снова заводские.", "• Найгірше, що може статися при надто сильному розгоні, — виліт гри, мерехтіння чи смуги на екрані. Це лікується кнопкою «Скинути до заводських» або перезавантаженням: після нього частоти знову заводські.", "• The worst a too-high overclock can do is a game crash, flicker or artifacts. Fix it with «Reset to defaults» or a restart: after it clocks are stock again." },
            new[] { "• Проверка: 10–15 минут в тяжёлой игре (или 3DMark). Всё ровно — оставляй; вылетело — сделай шаг меньше.", "• Перевірка: 10–15 хвилин у важкій грі (або 3DMark). Усе рівно — залишай; вилетіло — зроби крок менше.", "• Test: 10–15 minutes in a heavy game (or 3DMark). All smooth — keep it; crashed — step down." },
            new[] { "Режим «{0}»", "Режим «{0}»", "Mode «{0}»" },

            // отчёт и установщик, обновление
            new[] { "Сохранить в файл", "Зберегти у файл", "Save to file" },
            new[] { "Отправить через GitHub", "Надіслати через GitHub", "Send via GitHub" },
            new[] { "Если что-то не работает или выдаёт ошибку — отправь этот отчёт разработчику, так её быстрее исправят.", "Якщо щось не працює або видає помилку — надішли цей звіт розробнику, так її швидше виправлять.", "If something doesn't work or shows an error, send this report to the developer so it gets fixed faster." },
            new[] { "Ниже всё, что он увидит: версия программы, Windows, железо, текст из «Результата» и последние ошибки.", "Нижче все, що він побачить: версія програми, Windows, залізо, текст із «Результату» і останні помилки.", "Below is everything they'll see: app version, Windows, hardware, the «Result» text and recent errors." },
            new[] { "Имя пользователя и компьютера убраны, паролей и личных файлов тут нет.", "Ім'я користувача й комп'ютера прибрано, паролів і особистих файлів тут немає.", "User and computer names are removed; no passwords or personal files." },
            new[] { "«Отправить через GitHub»: отчёт скопируется, откроется страница — вставь его (Ctrl+V) и нажми «Create».", "«Надіслати через GitHub»: звіт скопіюється, відкриється сторінка — встав його (Ctrl+V) і натисни «Create».", "«Send via GitHub»: the report is copied and a page opens — paste it (Ctrl+V) and click «Create»." },
            new[] { "Нужен бесплатный аккаунт GitHub, и сообщение будет видно всем. Нет аккаунта — нажми «Сохранить в файл» и пришли файл разработчику любым способом.", "Потрібен безкоштовний акаунт GitHub, і повідомлення буде видно всім. Немає акаунта — натисни «Зберегти у файл» і надішли файл розробнику будь-яким способом.", "You need a free GitHub account, and the message will be public. No account — click «Save to file» and send the file any way you like." },
            new[] { "Установка: {0}", "Встановлення: {0}", "Setup: {0}" },
            new[] { "Версия {0} · установка", "Версія {0} · встановлення", "Version {0} · setup" },
            new[] { "Ускорение ПК для игр и VR: проверка компьютера, мониторинг, профили игр, настройки NVIDIA и разгон. Всё, что программа меняет, можно вернуть.", "Прискорення ПК для ігор і VR: перевірка комп'ютера, моніторинг, профілі ігор, налаштування NVIDIA і розгін. Усе, що програма змінює, можна повернути.", "PC speed-up for games and VR: PC check, monitoring, game profiles, NVIDIA settings and overclocking. Everything the app changes can be undone." },
            new[] { "Уже установлена версия {0} — установщик заменит её на {1}. Настройки сохранятся.", "Уже встановлено версію {0} — інсталятор замінить її на {1}. Налаштування збережуться.", "Version {0} is installed — setup will replace it with {1}. Settings are kept." },
            new[] { "Программа переедет в Program Files — там её файл нельзя подменить без прав администратора. Ярлыки обновятся сами.", "Програма переїде в Program Files — там її файл не можна підмінити без прав адміністратора. Ярлики оновляться самі.", "The app moves to Program Files — its file can't be replaced there without admin rights. Shortcuts update automatically." },
            new[] { "Папка установки", "Тека встановлення", "Install folder" },
            new[] { "Изменить…", "Змінити…", "Change…" },
            new[] { "Ярлык на рабочем столе", "Ярлик на робочому столі", "Desktop shortcut" },
            new[] { "Ярлык в меню «Пуск» создаётся всегда", "Ярлик у меню «Пуск» створюється завжди", "A Start menu shortcut is always created" },
            new[] { "Запустить после установки", "Запустити після встановлення", "Launch after install" },
            new[] { "Программа попросит права администратора — они нужны для её настроек", "Програма попросить права адміністратора — вони потрібні для її налаштувань", "The app asks for admin rights — they're needed for its settings" },
            new[] { "Установить", "Встановити", "Install" },
            new[] { "Обновить", "Оновити", "Update" },
            new[] { "Запустить", "Запустити", "Launch" },
            new[] { "Подготовка…", "Підготовка…", "Preparing…" },
            new[] { "Копирую программу…", "Копіюю програму…", "Copying the app…" },
            new[] { "Создаю ярлыки…", "Створюю ярлики…", "Creating shortcuts…" },
            new[] { "Добавляю в «Установленные приложения»…", "Додаю в «Інстальовані програми»…", "Adding to «Installed apps»…" },
            new[] { "Убираю старую копию…", "Прибираю стару копію…", "Removing the old copy…" },
            new[] { "Готово!", "Готово!", "Done!" },
            new[] { "Идёт обновление", "Триває оновлення", "Updating" },
            new[] { "Скачиваю версию {0}…", "Завантажую версію {0}…", "Downloading version {0}…" },
            new[] { "Устанавливаю новую версию…", "Встановлюю нову версію…", "Installing the new version…" },
            new[] { "Закрываю старую версию…", "Закриваю стару версію…", "Closing the old version…" },
            new[] { "Удаляю старые файлы…", "Видаляю старі файли…", "Removing old files…" },
            new[] { "Готово, запускаю новую версию…", "Готово, запускаю нову версію…", "Done, starting the new version…" },
            new[] { "пожалуйста, подождите", "будь ласка, зачекайте", "please wait" },
            new[] { "Скачиваю новую версию…", "Завантажую нову версію…", "Downloading the new version…" },

            // ---- Ноутбук
            new[] { "Ноутбук", "Ноутбук", "Laptop" },
            new[] { "Режим, батарея, частота экрана", "Режим, батарея, частота екрана", "Mode, battery, refresh rate" },
            new[] { "Режим ноутбука", "Режим ноутбука", "Laptop mode" },
            new[] { "Лимит заряда батареи", "Ліміт заряду батареї", "Battery charge limit" },
            new[] { "Частота экрана", "Частота екрана", "Screen refresh rate" },
            new[] { "Авто: от сети и от батареи", "Авто: від мережі та від батареї", "Auto: plugged in and on battery" },
            new[] { "Игры на мощной видеокарте", "Ігри на потужній відеокарті", "Games on the powerful GPU" },
            new[] { "Игры на мощной видеокарте (ноутбук)", "Ігри на потужній відеокарті (ноутбук)", "Games on the powerful GPU (laptop)" },
            new[] { "Вернуть", "Повернути", "Restore" },
            new[] { "Батарея не найдена", "Батарею не знайдено", "No battery found" },
            new[] { "Батарея {0}", "Батарея {0}", "Battery {0}" },
            new[] { "заряжается", "заряджається", "charging" },
            new[] { "от сети", "від мережі", "plugged in" },
            new[] { "от батареи", "від батареї", "on battery" },
            new[] { "авто", "авто", "auto" },
            new[] { "режим «{0}»", "режим «{0}»", "«{0}» mode" },
            new[] { "программе производителя", "програмі виробника", "the manufacturer's app" },
            new[] { "Ноутбук {0}: режим «{1}».", "Ноутбук {0}: режим «{1}».", "{0} laptop: «{1}» mode." },
            new[] { "Режим ноутбука {0}: «{1}».", "Режим ноутбука {0}: «{1}».", "{0} laptop mode: «{1}»." },
            new[] { "Режим ноутбука: «{0}».", "Режим ноутбука: «{0}».", "Laptop mode: «{0}»." },
            new[] { "Режим ноутбука: не получилось — {0}", "Режим ноутбука: не вдалося — {0}", "Laptop mode: failed — {0}" },
            new[] { "Режим ноутбука «{0}»", "Режим ноутбука «{0}»", "Laptop mode «{0}»" },
            new[] { "Режим {0}: «{1}».", "Режим {0}: «{1}».", "{0} mode: «{1}»." },
            new[] { "Windows Power Mode — вместе с ним.", "Windows Power Mode — разом із ним.", "Windows Power Mode switches with it." },
            new[] { "Lenovo включает «Турбо» только от сети", "Lenovo вмикає «Турбо» лише від мережі", "Lenovo allows «Turbo» only when plugged in" },
            new[] { "Тихий — тише и холоднее, Турбо — максимум FPS, вентиляторы громче.", "Тихий — тихіше й холодніше, Турбо — максимум FPS, вентилятори гучніші.", "Silent — quieter and cooler, Turbo — max FPS, louder fans." },
            new[] { "То же, что Fn+F5 в Armoury Crate; режим Windows переключается вместе с ним.", "Те саме, що Fn+F5 в Armoury Crate; режим Windows перемикається разом із ним.", "Same as Fn+F5 in Armoury Crate; the Windows power mode switches with it." },
            new[] { "То же, что Fn+Q: Quiet / Balance / Performance.", "Те саме, що Fn+Q: Quiet / Balance / Performance.", "Same as Fn+Q: Quiet / Balance / Performance." },
            new[] { "«Турбо» — только от сети.", "«Турбо» — лише від мережі.", "«Turbo» only when plugged in." },
            new[] { "Переключает режим питания Windows (Best Power Efficiency / Balanced / Best Performance) — многие ноутбуки сами подстраивают под него охлаждение.",
                    "Перемикає режим живлення Windows (Best Power Efficiency / Balanced / Best Performance) — багато ноутбуків самі підлаштовують під нього охолодження.",
                    "Switches the Windows power mode (Best Power Efficiency / Balanced / Best Performance) — many laptops adjust their cooling to it." },
            new[] { "Вентиляторы и свои режимы {0} — в {1}.", "Вентилятори та власні режими {0} — у {1}.", "Fans and {0}'s own modes are in {1}." },
            new[] { "лимит должен быть от 40 до 100 %", "ліміт має бути від 40 до 100 %", "the limit must be 40–100 %" },
            new[] { "прошивка не приняла команду", "прошивка не прийняла команду", "the firmware rejected the command" },
            new[] { "прошивка ASUS не приняла команду", "прошивка ASUS не прийняла команду", "the ASUS firmware rejected the command" },
            new[] { "на этой модели ASUS режимы недоступны", "на цій моделі ASUS режими недоступні", "modes are not available on this ASUS model" },
            new[] { "экран {0} Гц", "екран {0} Гц", "screen {0} Hz" },
            new[] { "От батареи: {0}.", "Від батареї: {0}.", "On battery: {0}." },
            new[] { "От сети: {0}.", "Від мережі: {0}.", "Plugged in: {0}." },
            new[] { "менять нечего", "змінювати нічого", "nothing to change" },
            new[] { "Лимит заряда {0} % не поставился — прошивка не приняла команду.", "Ліміт заряду {0} % не встановився — прошивка не прийняла команду.", "Charge limit {0} % was not set — the firmware rejected the command." },
            new[] { "Батарея заряжается до {0} %.", "Батарея заряджається до {0} %.", "The battery charges up to {0} %." },
            new[] { "Батарея заряжается до {0} % — так она прослужит дольше.", "Батарея заряджається до {0} % — так вона прослужить довше.", "The battery charges up to {0} % — it will last longer." },
            new[] { "Лимит заряда: не получилось — {0}", "Ліміт заряду: не вдалося — {0}", "Charge limit: failed — {0}" },
            new[] { "Экран: {0} Гц.", "Екран: {0} Гц.", "Screen: {0} Hz." },
            new[] { "Частота экрана: не получилось — {0}", "Частота екрана: не вдалося — {0}", "Refresh rate: failed — {0}" },
            new[] { "«Авто» от сети и батареи выключено.", "«Авто» від мережі та батареї вимкнено.", "«Auto» for plugged in / on battery is off." },
            new[] { "не получилось прочитать настройки экрана", "не вдалося прочитати налаштування екрана", "could not read the display settings" },
            new[] { "Windows не принял частоту (код {0})", "Windows не прийняв частоту (код {0})", "Windows rejected the refresh rate (code {0})" },
            new[] { "режимы Windows работают только со схемой «Сбалансированная», а сейчас включена {0}", "режими Windows працюють лише зі схемою «Збалансована», а зараз увімкнена {0}",
                    "Windows power modes work only with the «Balanced» plan, but the active one is {0}" },
            new[] { "{0} Гц", "{0} Гц", "{0} Hz" },
            new[] { "У {0} он включается в {1}.", "У {0} він вмикається в {1}.", "On {0} it is set in {1}." },
            new[] { "Если ноутбук почти всегда в розетке — ставь 80 % (или 60 %): батарея прослужит дольше.", "Якщо ноутбук майже завжди в розетці — став 80 % (або 60 %): батарея прослужить довше.",
                    "If the laptop is almost always plugged in, set 80 % (or 60 %): the battery will last longer." },
            new[] { "От батареи — режим «Тихий» и {0} Гц, от сети — снова как выбрано.", "Від батареї — режим «Тихий» і {0} Гц, від мережі — знову як вибрано.", "On battery — «Silent» mode and {0} Hz, plugged in — back to your choice." },
            new[] { "От батареи — режим «Тихий», от сети — снова как выбрано.", "Від батареї — режим «Тихий», від мережі — знову як вибрано.", "On battery — «Silent» mode, plugged in — back to your choice." },
            new[] { "Бывает, что игра запускается на встроенной графике — FPS в разы ниже.", "Буває, що гра запускається на вбудованій графіці — FPS у рази нижчий.", "Sometimes a game starts on the integrated graphics — FPS is many times lower." },
            new[] { "Найденные игры и VR-программы будут всегда на {0}.", "Знайдені ігри та VR-програми завжди будуть на {0}.", "Found games and VR apps will always run on the {0}." },
            new[] { "дискретной видеокарте", "дискретній відеокарті", "discrete GPU" },
            new[] { "Режим «Баланс», заряд до 100 %, частота экрана — максимум, «Авто» выключено.", "Режим «Баланс», заряд до 100 %, частота екрана — максимум, «Авто» вимкнено.", "«Balanced» mode, charge to 100 %, max refresh rate, «Auto» off." },
            new[] { "режимы — через прошивку ASUS (как в G-Helper)", "режими — через прошивку ASUS (як у G-Helper)", "modes via the ASUS firmware (like G-Helper)" },
            new[] { "режимы — через прошивку Lenovo (как Fn+Q)", "режими — через прошивку Lenovo (як Fn+Q)", "modes via the Lenovo firmware (like Fn+Q)" },
            new[] { "режимы — через режим питания Windows", "режими — через режим живлення Windows", "modes via the Windows power mode" },
            new[] { "Сейчас: до {0} %.", "Зараз: до {0} %.", "Now: up to {0} %." },
            new[] { "Ноутбук почти всегда в розетке — ставь 80 % (или 60 %): батарея прослужит дольше.", "Ноутбук майже завжди в розетці — став 80 % (або 60 %): батарея прослужить довше.",
                    "Almost always plugged in? Set 80 % (or 60 %): the battery will last longer." },
            new[] { "Программа ставит лимит заново при каждом запуске.", "Програма ставить ліміт заново під час кожного запуску.", "The app sets the limit again on every start." },
            new[] { "Сейчас {0} Гц.", "Зараз {0} Гц.", "Now {0} Hz." },
            new[] { "Меньше — дольше работает батарея, больше — плавнее в играх.", "Менше — довше працює батарея, більше — плавніше в іграх.", "Lower — longer battery life, higher — smoother in games." },
            new[] { "У этого экрана одна частота — менять нечего.", "У цього екрана одна частота — змінювати нічого.", "This screen has a single refresh rate — nothing to change." },
            new[] { "Если открыт Armoury Crate, он может вернуть свой режим — тогда выбери режим ещё раз или закрой Armoury Crate.",
                    "Якщо відкритий Armoury Crate, він може повернути свій режим — тоді вибери режим ще раз або закрий Armoury Crate.",
                    "If Armoury Crate is open, it may switch back to its own mode — pick the mode again or close Armoury Crate." },
            new[] { "Перед поездкой поставь 100 %, чтобы зарядить полностью.", "Перед поїздкою постав 100 %, щоб зарядити повністю.", "Before a trip, set 100 % to charge fully." },
            new[] { "Найденные игры ({0}) и VR-программы будут всегда запускаться на {1}.", "Знайдені ігри ({0}) та VR-програми завжди запускатимуться на {1}.", "Found games ({0}) and VR apps will always start on the {1}." },
            new[] { "Вернуть можно в «Настройках» → «Вернуть как было».", "Повернути можна в «Налаштуваннях» → «Повернути як було».", "You can undo it in «Settings» → «Restore»." },
            new[] { "Отменить всё можно в «Настройках» → «Вернуть как было».", "Скасувати все можна в «Налаштуваннях» → «Повернути як було».", "You can undo everything in «Settings» → «Restore»." },
            new[] { "Любой пункт возвращается в «Настройках» → «Вернуть как было».", "Будь-який пункт повертається в «Налаштуваннях» → «Повернути як було».", "Any item can be undone in «Settings» → «Restore»." },
            new[] { "Продолжить?", "Продовжити?", "Continue?" },
            new[] { "Вернуть ноутбук как было?", "Повернути ноутбук як було?", "Restore the laptop settings?" },
            new[] { "•  режим — «Баланс»", "•  режим — «Баланс»", "•  mode — «Balanced»" },
            new[] { "•  батарея заряжается до 100 %", "•  батарея заряджається до 100 %", "•  the battery charges to 100 %" },
            new[] { "•  частота экрана — максимальная", "•  частота екрана — максимальна", "•  maximum screen refresh rate" },
            new[] { "•  «Авто» от сети и батареи — выключить", "•  «Авто» від мережі та батареї — вимкнути", "•  turn off «Auto» for plugged in / on battery" },
            new[] { "Ноутбук — как было", "Ноутбук — як було", "Laptop — restored" },
            new[] { "{0}: не получилось — {1}", "{0}: не вдалося — {1}", "{0}: failed — {1}" },
            new[] { "VR-программы: не получилось — {0}", "VR-програми: не вдалося — {0}", "VR apps: failed — {0}" },
            new[] { "Игры не найдены — менять нечего.", "Ігор не знайдено — змінювати нічого.", "No games found — nothing to change." },
            new[] { "Нажми «Найти игры заново» в «Профилях игр».", "Натисни «Знайти ігри заново» в «Профілях ігор».", "Press «Find games again» in «Game profiles»." },
            new[] { "На мощной видеокарте теперь запускаются: {0}.", "На потужній відеокарті тепер запускаються: {0}.", "Now starting on the powerful GPU: {0}." },
            new[] { "Файлов игр: {0}.", "Файлів ігор: {0}.", "Game files: {0}." },
            new[] { "Это то же, что «Параметры → Дисплей → Графика → Высокая производительность».", "Це те саме, що «Параметри → Дисплей → Графіка → Висока продуктивність».",
                    "Same as «Settings → Display → Graphics → High performance»." },
            new[] { "Перезапусти игры, чтобы это подхватилось.", "Перезапусти ігри, щоб це підхопилося.", "Restart your games for this to apply." },

            // ---- AMD
            new[] { "AMD Software, FSR и другие технологии", "AMD Software, FSR та інші технології", "AMD Software, FSR and other tech" },
            new[] { "Открыть AMD Software", "Відкрити AMD Software", "Open AMD Software" },
            new[] { "Что включить в AMD Software", "Що ввімкнути в AMD Software", "What to turn on in AMD Software" },
            new[] { "Anti-Lag, Chill, Boost, Image Sharpening, FreeSync и генерация кадров — что включить для обычных, соревновательных игр и VR.",
                    "Anti-Lag, Chill, Boost, Image Sharpening, FreeSync і генерація кадрів — що ввімкнути для звичайних, змагальних ігор і VR.",
                    "Anti-Lag, Chill, Boost, Image Sharpening, FreeSync and frame generation — what to turn on for regular games, competitive games and VR." },
            new[] { "Ничего не меняет.", "Нічого не змінює.", "Changes nothing." },
            new[] { "Технологии AMD", "Технології AMD", "AMD technologies" },
            new[] { "FSR 4, FSR 3, Fluid Motion Frames, Super Resolution, HYPR-RX, Anti-Lag 2, Smart Access Memory — что есть у твоей видеокарты и где включается.",
                    "FSR 4, FSR 3, Fluid Motion Frames, Super Resolution, HYPR-RX, Anti-Lag 2, Smart Access Memory — що є у твоєї відеокарти і де вмикається.",
                    "FSR 4, FSR 3, Fluid Motion Frames, Super Resolution, HYPR-RX, Anti-Lag 2, Smart Access Memory — what your GPU has and where to turn it on." },
            new[] { "Разгон и андервольтинг", "Розгін і андервольтинг", "Overclocking and undervolting" },
            new[] { "У AMD это делает сам драйвер: AMD Software → «Производительность» → «Настройка» → «Автоматический разгон GPU» или «Андервольтинг GPU».",
                    "У AMD це робить сам драйвер: AMD Software → «Продуктивність» → «Налаштування» → «Автоматичний розгін GPU» або «Андервольтинг GPU».",
                    "On AMD the driver does it: AMD Software → «Performance» → «Tuning» → «Auto Overclock GPU» or «Undervolt GPU»." },
            new[] { "Это безопасно и сбрасывается кнопкой «Сбросить».", "Це безпечно і скидається кнопкою «Скинути».", "It's safe and undone with «Reset»." },
            new[] { "от {0}", "від {0}", "from {0}" },
            new[] { "драйвер {0}", "драйвер {0}", "driver {0}" },
            new[] { "AMD Software не найден", "AMD Software не знайдено", "AMD Software not found" },
            new[] { "{0}: разгон, андервольтинг, мощность и вентиляторы у AMD делает сам драйвер — AMD Software → «Производительность» → «Настройка».",
                    "{0}: розгін, андервольтинг, потужність і вентилятори в AMD робить сам драйвер — AMD Software → «Продуктивність» → «Налаштування».",
                    "{0}: on AMD the driver handles overclocking, undervolting, power and fans — AMD Software → «Performance» → «Tuning»." },
            new[] { "«Разогнать автоматически» откроет его.", "«Розігнати автоматично» відкриє його.", "«Auto overclock» opens it." },
            new[] { "{0}: у AMD разгоном занимается сам драйвер.", "{0}: в AMD розгоном займається сам драйвер.", "{0}: on AMD the driver handles overclocking." },
            new[] { "AMD Software → «Производительность» → «Настройка» → «Автоматический разгон GPU» (больше FPS) или «Андервольтинг GPU» (тише и холоднее).",
                    "AMD Software → «Продуктивність» → «Налаштування» → «Автоматичний розгін GPU» (більше FPS) або «Андервольтинг GPU» (тихіше й холодніше).",
                    "AMD Software → «Performance» → «Tuning» → «Auto Overclock GPU» (more FPS) or «Undervolt GPU» (quieter and cooler)." },
            new[] { "AMD проверяет стабильность сам, «Сбросить» вернёт заводское.", "AMD перевіряє стабільність сам, «Скинути» поверне заводське.", "AMD checks stability itself; «Reset» brings back stock settings." },
            new[] { "Открыть AMD Software?", "Відкрити AMD Software?", "Open AMD Software?" },
            new[] { "AMD Software не найден — открыл страницу драйверов AMD: скачай «AMD Software: Adrenalin Edition».",
                    "AMD Software не знайдено — відкрив сторінку драйверів AMD: завантаж «AMD Software: Adrenalin Edition».",
                    "AMD Software not found — opened the AMD driver page: download «AMD Software: Adrenalin Edition»." },
            new[] { "Windows не отдаёт данные видеокарты — обнови драйвер AMD.", "Windows не віддає дані відеокарти — онови драйвер AMD.", "Windows gives no GPU data — update the AMD driver." },
            new[] { "Данные Windows.", "Дані Windows.", "Data from Windows." },
            new[] { "Подробнее — оверлей AMD: Ctrl+Shift+O.", "Детальніше — оверлей AMD: Ctrl+Shift+O.", "More — AMD overlay: Ctrl+Shift+O." },
            new[] { "Данные Windows, как в Диспетчере задач.", "Дані Windows, як у Диспетчері завдань.", "Data from Windows, as in Task Manager." },
            new[] { "Частота памяти", "Частота пам'яті", "Memory clock" },
            new[] { "{0} об/мин", "{0} об/хв", "{0} RPM" },

            // отчёты раздела AMD
            new[] { "AMD Software: что включить для игр", "AMD Software: що ввімкнути для ігор", "AMD Software: what to turn on for games" },
            new[] { "AMD Software → «Игры» → «Графика» (глобальные настройки).", "AMD Software → «Ігри» → «Графіка» (глобальні налаштування).", "AMD Software → «Gaming» → «Graphics» (global settings)." },
            new[] { "Для отдельной игры — там же, выбрав игру.", "Для окремої гри — там само, вибравши гру.", "For a single game — same place, after picking the game." },
            new[] { "Radeon Anti-Lag — вкл: меньше задержка между мышью и экраном.", "Radeon Anti-Lag — увімк: менша затримка між мишею та екраном.", "Radeon Anti-Lag — on: less delay between mouse and screen." },
            new[] { "Radeon Chill — выкл: он ограничивает FPS ради тишины.", "Radeon Chill — вимк: він обмежує FPS заради тиші.", "Radeon Chill — off: it limits FPS to stay quiet." },
            new[] { "Radeon Boost — выкл: в движении снижает разрешение, картинка мылится.", "Radeon Boost — вимк: у русі знижує роздільність, картинка розмивається.", "Radeon Boost — off: it lowers resolution in motion, the image gets blurry." },
            new[] { "Radeon Image Sharpening — вкл, 50–80 %: картинка чётче, особенно с FSR.", "Radeon Image Sharpening — увімк, 50–80 %: картинка чіткіша, особливо з FSR.", "Radeon Image Sharpening — on, 50–80 %: sharper image, especially with FSR." },
            new[] { "Enhanced Sync — выкл. Ожидание вертикальной синхронизации — «Выкл, если не указано приложением».",
                    "Enhanced Sync — вимк. Очікування вертикальної синхронізації — «Вимк, якщо не вказано застосунком».",
                    "Enhanced Sync — off. Wait for Vertical Refresh — «Off, unless application specifies»." },
            new[] { "AMD FreeSync — вкл (AMD Software → «Дисплей»), если монитор его поддерживает.", "AMD FreeSync — увімк (AMD Software → «Дисплей»), якщо монітор його підтримує.", "AMD FreeSync — on (AMD Software → «Display») if your monitor supports it." },
            new[] { "Качество фильтрации текстур — «Стандартное», режим тесселяции — «Оптимизировано AMD».", "Якість фільтрації текстур — «Стандартна», режим тесселяції — «Оптимізовано AMD».", "Texture filtering quality — «Standard», tessellation mode — «AMD optimized»." },
            new[] { "Для соревновательных игр (CS2, Valorant, Fortnite)", "Для змагальних ігор (CS2, Valorant, Fortnite)", "For competitive games (CS2, Valorant, Fortnite)" },
            new[] { "Anti-Lag 2 — вкл в самой игре, если он там есть.", "Anti-Lag 2 — увімк у самій грі, якщо він там є.", "Anti-Lag 2 — on in the game itself, if it has it." },
            new[] { "AMD Fluid Motion Frames — выкл: генерация кадров добавляет задержку.", "AMD Fluid Motion Frames — вимк: генерація кадрів додає затримку.", "AMD Fluid Motion Frames — off: frame generation adds delay." },
            new[] { "FSR — «Качество» или выкл.", "FSR — «Якість» або вимк.", "FSR — «Quality» or off." },
            new[] { "Ограничь FPS чуть ниже частоты монитора (например 141 для 144 Гц).", "Обмеж FPS трохи нижче частоти монітора (наприклад 141 для 144 Гц).", "Cap FPS a bit below the monitor's refresh rate (e.g. 141 for 144 Hz)." },
            new[] { "Для красивых одиночных игр", "Для гарних одиночних ігор", "For good-looking single-player games" },
            new[] { "FSR 4 «Качество» — на RX 9000 он заметно чище FSR 3.", "FSR 4 «Якість» — на RX 9000 він помітно чистіший за FSR 3.", "FSR 4 «Quality» — on RX 9000 it's noticeably cleaner than FSR 3." },
            new[] { "Трассировка лучей — по вкусу, с FSR «Баланс».", "Трасування променів — на смак, з FSR «Баланс».", "Ray tracing — to taste, with FSR «Balanced»." },
            new[] { "FSR «Качество».", "FSR «Якість».", "FSR «Quality»." },
            new[] { "Трассировка лучей — только с FSR «Баланс» или «Производительность».", "Трасування променів — лише з FSR «Баланс» або «Продуктивність».", "Ray tracing — only with FSR «Balanced» or «Performance»." },
            new[] { "AMD Fluid Motion Frames 2 — вкл, если FPS ниже 60: драйвер дорисует кадры почти в любой игре.", "AMD Fluid Motion Frames 2 — увімк, якщо FPS нижче 60: драйвер домалює кадри майже в будь-якій грі.", "AMD Fluid Motion Frames 2 — on if FPS is below 60: the driver adds frames in almost any game." },
            new[] { "Для VR", "Для VR", "For VR" },
            new[] { "Radeon Chill, Boost, Fluid Motion Frames и Super Resolution — выкл: в VR они дают рывки и мыло.", "Radeon Chill, Boost, Fluid Motion Frames і Super Resolution — вимк: у VR вони дають ривки й розмиття.", "Radeon Chill, Boost, Fluid Motion Frames and Super Resolution — off: in VR they cause stutter and blur." },
            new[] { "Virtual Desktop: кодек AV1 — на RX 7000/9000 меньше артефактов при том же битрейте.", "Virtual Desktop: кодек AV1 — на RX 7000/9000 менше артефактів за того самого бітрейту.", "Virtual Desktop: AV1 codec — on RX 7000/9000 fewer artifacts at the same bitrate." },
            new[] { "Virtual Desktop: кодек HEVC (H.265).", "Virtual Desktop: кодек HEVC (H.265).", "Virtual Desktop: HEVC (H.265) codec." },
            new[] { "Нажми «Открыть AMD Software» в разделе AMD, чтобы сразу перейти к настройкам.", "Натисни «Відкрити AMD Software» в розділі AMD, щоб одразу перейти до налаштувань.", "Press «Open AMD Software» in the AMD section to go straight to the settings." },
            new[] { "Технологии AMD для {0}", "Технології AMD для {0}", "AMD technologies for {0}" },
            new[] { "FSR 4 — апскейлер на нейросети, только для RX 9000: картинка заметно чище, чем у FSR 3.", "FSR 4 — апскейлер на нейромережі, лише для RX 9000: картинка помітно чистіша, ніж у FSR 3.", "FSR 4 — an AI upscaler, RX 9000 only: noticeably cleaner image than FSR 3." },
            new[] { "В играх с FSR 3.1 включается в AMD Software для этой игры.", "В іграх з FSR 3.1 вмикається в AMD Software для цієї гри.", "In games with FSR 3.1 it's turned on in AMD Software for that game." },
            new[] { "FSR 3 / 3.1 — в настройках игры: «Качество» даёт больше FPS почти без потери картинки, Frame Generation — ещё больше, если FPS ниже 60.",
                    "FSR 3 / 3.1 — у налаштуваннях гри: «Якість» дає більше FPS майже без втрати картинки, Frame Generation — ще більше, якщо FPS нижче 60.",
                    "FSR 3 / 3.1 — in game settings: «Quality» gives more FPS with almost no loss in image, Frame Generation even more if FPS is below 60." },
            new[] { "AMD Fluid Motion Frames 2 (AFMF) — генерация кадров драйвером почти в любой игре DX11/DX12/Vulkan.", "AMD Fluid Motion Frames 2 (AFMF) — генерація кадрів драйвером майже в будь-якій грі DX11/DX12/Vulkan.", "AMD Fluid Motion Frames 2 (AFMF) — driver frame generation in almost any DX11/DX12/Vulkan game." },
            new[] { "Для одиночных игр — да, для соревновательных и VR — нет.", "Для одиночних ігор — так, для змагальних і VR — ні.", "Yes for single-player games, no for competitive games and VR." },
            new[] { "Radeon Super Resolution (RSR) — для игр без FSR: поставь в игре разрешение ниже, драйвер растянет его до экрана.", "Radeon Super Resolution (RSR) — для ігор без FSR: постав у грі нижчу роздільність, драйвер розтягне її до екрана.", "Radeon Super Resolution (RSR) — for games without FSR: set a lower resolution in the game, the driver upscales it to the screen." },
            new[] { "HYPR-RX — одна кнопка в AMD Software: включает Anti-Lag, Boost и генерацию кадров.", "HYPR-RX — одна кнопка в AMD Software: вмикає Anti-Lag, Boost і генерацію кадрів.", "HYPR-RX — one button in AMD Software: turns on Anti-Lag, Boost and frame generation." },
            new[] { "Удобно для одиночных игр, для VR — выкл.", "Зручно для одиночних ігор, для VR — вимк.", "Handy for single-player games; off for VR." },
            new[] { "Radeon Anti-Lag — меньше задержка во всех играх; Anti-Lag 2 — ещё меньше, в играх, где он встроен (например CS2).", "Radeon Anti-Lag — менша затримка в усіх іграх; Anti-Lag 2 — ще менша, в іграх, де він вбудований (наприклад CS2).", "Radeon Anti-Lag — less delay in all games; Anti-Lag 2 — even less, in games that build it in (e.g. CS2)." },
            new[] { "Radeon Image Sharpening — повышает чёткость, хорошо дополняет FSR.", "Radeon Image Sharpening — підвищує чіткість, добре доповнює FSR.", "Radeon Image Sharpening — boosts sharpness, pairs well with FSR." },
            new[] { "Smart Access Memory (Resizable BAR) — процессор видит всю видеопамять, в части игр FPS выше.", "Smart Access Memory (Resizable BAR) — процесор бачить усю відеопам'ять, у частині ігор FPS вищий.", "Smart Access Memory (Resizable BAR) — the CPU sees all VRAM, higher FPS in some games." },
            new[] { "Включается в BIOS: «Above 4G Decoding» и «Re-Size BAR Support».", "Вмикається в BIOS: «Above 4G Decoding» і «Re-Size BAR Support».", "Turned on in BIOS: «Above 4G Decoding» and «Re-Size BAR Support»." },
            new[] { "У видеокарт до RX 5000 нет AFMF, HYPR-RX и Smart Access Memory — но FSR в играх и Anti-Lag работают.", "У відеокарт до RX 5000 немає AFMF, HYPR-RX і Smart Access Memory — але FSR в іграх і Anti-Lag працюють.", "GPUs older than RX 5000 have no AFMF, HYPR-RX or Smart Access Memory — but FSR in games and Anti-Lag work." },
        };
    }
}
