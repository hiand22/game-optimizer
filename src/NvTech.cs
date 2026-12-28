using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace VrOptimizer
{
    // Технологии NVIDIA: что есть у этой видеокарты и где включается (так же, как «Технологии AMD»)
    static class NvTech
    {
        // DLSS 5 (с 3 сентября 2026, официально только RTX 50): нейросеть дорисовывает реалистичный свет и материалы.
        // Включается в настройках графики самой игры — общего переключателя в драйвере нет.
        // Здесь только игры, про которые об этом написала NVIDIA или сам разработчик (проверено 27.12.2026).
        public static readonly string[] Dlss5Games = {
            "NBA 2K27", "Hogwarts Legacy", "War Thunder", "Where Winds Meet", "Assetto Corsa Rally", "Assetto Corsa EVO"
        };
        // Объявлен, но ещё не вышел: называть такие игры готовыми нельзя
        public static readonly string[] Dlss5Announced = {
            "Resident Evil Requiem", "Starfield", "Assassin's Creed Shadows", "Delta Force", "NARAKA: BLADEPOINT"
        };

        static string Key(string s) { return Regex.Replace((s ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]", ""); }

        // Какие из найденных игр поддерживают DLSS 5
        public static List<string> Dlss5Installed(IEnumerable<GameInfo> games)
        {
            var res = new List<string>();
            if (games == null) return res;
            foreach (var g in games)
            {
                string k = Key(g.Name);
                if (k.Length > 0 && Dlss5List.Get(false).Any(d => k.Contains(Key(d))) && !res.Contains(g.Name)) res.Add(g.Name);
            }
            return res;
        }

        public static bool HasDlss5 { get { return Generation(Name) >= 5; } }

        // DLSS есть у всех видеокарт RTX, в том числе у рабочих (TITAN RTX, Quadro RTX, RTX A2000), а у GTX его нет
        public static bool HasDlss(string name) { return GpuVendor.Of(name) == "nvidia" && Regex.IsMatch(name, "RTX", RegexOptions.IgnoreCase); }

        [System.ThreadStatic] public static string NameForTest;   // самопроверка: другая видеокарта вместо настоящей

        // Раздел «DLSS 5» внутри отчёта о возможностях видеокарты (раньше был отдельной карточкой)
        static void ShowDlss5Part(IEnumerable<GameInfo> games)
        {
            Log.Head("DLSS 5");
            Log.Info("DLSS 5 — нейросеть дорисовывает поверх картинки игры реалистичный свет и материалы. Вышел 3 сентября 2026 года.");
            if (HasDlss5) Log.Ok("Твоя видеокарта (RTX 50) его поддерживает.");
            else Log.Warn("DLSS 5 работает только на RTX 50 (в том числе в ноутбуках) — у этой видеокарты его нет.");
            Log.Tip("Включается в настройках графики самой игры, пункт обычно называется «Neural Rendering». Общего переключателя в драйвере нет, поэтому программа не включает его сама.");
            Log.Tip("Он заметно съедает FPS: включай вместе с DLSS Super Resolution и генерацией кадров. Картинка выглядит по-другому — сравни с ним и без него и оставь, как больше нравится.");
            var mine = Dlss5Installed(games);
            if (mine.Count > 0) Log.Ok("Игры с DLSS 5 у тебя: " + string.Join(", ", mine) + ".");
            else Log.Dim("Среди найденных у тебя игр с DLSS 5 пока нет.");
            Log.Dim(Lang.F("Уже включается в: {0}.", string.Join(", ", Dlss5List.Get(false))));
            Log.Dim(Lang.F("Объявлен, но ещё не вышел: {0}.", string.Join(", ", Dlss5List.Announced(false))));
            // Другие игры: официально нельзя; мод — на свой риск, его ставит карточка «DLSS 5 в играх» (бета)
            Log.Info("В другие игры DLSS 5 можно добавить модом: «NVIDIA» → «DLSS 5 в играх (бета)». Карточка появляется, если в «Настройках» включены бета-функции.");
            Log.Warn("Мод неофициальный: только для одиночных игр. В сетевых играх с античитом (Easy Anti-Cheat, BattlEye) за него могут забанить.");
        }

        // 5 — RTX 50, 4 — RTX 40, 3 — RTX 30, 2 — RTX 20, 1 — GTX и прочие NVIDIA, 0 — не NVIDIA
        public static int Generation(string name)
        {
            if (string.IsNullOrEmpty(name) || GpuVendor.Of(name) != "nvidia") return 0;
            var m = Regex.Match(name, @"RTX\s*([2-5])0[5-9]0", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value[0] - '0' : 1;
        }

        public static string Name
        {
            get
            {
                if (NameForTest != null) return NameForTest;
                var g = GpuVendor.MainGpu;
                string n = g != null && GpuVendor.Of(g.Name) == "nvidia" ? g.Name : Nvml.Name;
                return string.IsNullOrEmpty(n) ? "NVIDIA GeForce" : n;
            }
        }

        public static void ShowTech(IEnumerable<GameInfo> games)
        {
            string name = Name;
            int g = Generation(name);
            Log.Head("Технологии NVIDIA для " + Regex.Replace(name, @"^NVIDIA\s+(GeForce\s+)?", "").Trim());
            if (!HasDlss(name))
            {
                Log.Dim("У видеокарт GTX нет DLSS и генерации кадров — это технологии RTX.");
                Log.Ok("В играх включай FSR или XeSS — они работают и на GTX.");
                Log.Ok("NVIDIA Reflex — меньше задержка между мышью и экраном, в играх, где он есть.");
                Log.Ok("NVIDIA Image Scaling — апскейл для любой игры: Панель управления NVIDIA → «Управление параметрами 3D» → «Масштабирование изображения».");
                Log.Ok("G-SYNC — без разрывов и рывков: Панель управления NVIDIA → «Настройка G-SYNC». Ограничь FPS на 3 ниже частоты монитора.");
                return;
            }
            Log.Ok("DLSS 4.5 Super Resolution — апскейлер на нейросети второго поколения: больше FPS почти без потери картинки. Новейшую модель во всех играх включает раздел NVIDIA → «Открыть настройки…» → DLSS.");
            if (g <= 3) Log.Dim("На RTX 20 и 30 новая модель DLSS тяжелее, чем на RTX 40 и 50: если FPS просел, ставь режим «Баланс» вместо «Качество».");
            if (g >= 5) Log.Ok("DLSS 5 — реалистичный свет и материалы от нейросети, в поддерживаемых играх. Подробнее — ниже, в разделе «DLSS 5».");
            Log.Ok("DLAA — то же сглаживание нейросетью, но без снижения разрешения: самая чёткая картинка, если FPS и так хватает.");
            Log.Ok("Ray Reconstruction — чище трассировка лучей в играх, где она есть (например Cyberpunk 2077, Alan Wake 2).");
            if (g >= 5)
            {
                Log.Ok("Multi Frame Generation до 6x — только RTX 50: на каждый настоящий кадр видеокарта дорисовывает до пяти. Включается в игре или в NVIDIA App.");
                Log.Ok("Dynamic Multi Frame Generation — сам подбирает множитель под частоту монитора. Пока не работает вместе с ограничителем FPS и V-Sync.");
            }
            else if (g == 4) Log.Ok("Frame Generation — RTX 40: видеокарта дорисовывает каждый второй кадр, FPS почти вдвое выше. Включается в игре.");
            else Log.Dim("Генерация кадров DLSS есть только у RTX 40 и 50. На RTX 20 и 30 в играх можно включить FSR Frame Generation.");
            if (g >= 4) Log.Ok("NVIDIA Smooth Motion — генерация кадров драйвером для игр DX11/DX12 без DLSS Frame Generation: NVIDIA App → «Графика» → игра → Smooth Motion. Для соревновательных игр и VR — выкл.");
            Log.Ok("NVIDIA Reflex — меньше задержка между мышью и экраном. В игре — «Вкл + ускорение»; с генерацией кадров он включается сам.");
            Log.Ok("RTX HDR — HDR для игр, где его нет (нужен HDR-монитор): NVIDIA App → «Графика» → RTX HDR.");
            Log.Ok("DLDSR — для лёгких игр: игра рисуется в большем разрешении и сжимается до экрана, картинка чище. Панель управления NVIDIA → «Управление параметрами 3D» → «Коэффициенты DSR».");
            Log.Ok("G-SYNC — без разрывов и рывков: Панель управления NVIDIA → «Настройка G-SYNC». Ограничь FPS на 3 ниже частоты монитора.");
            if (g >= 2) ShowDlss5Part(games);
            if (g >= 3) Log.Tip("Resizable BAR — процессор видит всю видеопамять, в части игр FPS выше. Включается в BIOS: «Above 4G Decoding» и «Re-Size BAR Support».");
        }
    }
}
