using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace VrOptimizer
{
    // Какая видеокарта главная: от этого зависит, какой раздел показывать — «NVIDIA» или «AMD»
    static class GpuVendor
    {
        public static string Pretend;   // для снимков экрана: "amd", "nvidia", "intel", "none" — без настоящей видеокарты
        static bool done;
        static string main = "";
        static GpuInfo mainGpu;

        public static string Of(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            if (Regex.IsMatch(name, @"NVIDIA|GeForce|Quadro|\bRTX\b|\bGTX\b", RegexOptions.IgnoreCase)) return "nvidia";
            if (Regex.IsMatch(name, @"\bAMD\b|Radeon|FirePro|\bATI\b", RegexOptions.IgnoreCase)) return "amd";
            if (Regex.IsMatch(name, @"Intel", RegexOptions.IgnoreCase)) return "intel";
            return "";
        }

        static readonly object gate = new object();

        // Один раз; из окна и из фонового мониторинга одновременно — поэтому под замком
        static void Detect()
        {
            if (done) return;
            lock (gate)
            {
                if (done) return;
                if (Pretend != null)
                {
                    main = Pretend == "none" ? "" : Pretend;
                    if (Pretend == "amd") mainGpu = new GpuInfo { Name = "AMD Radeon RX 7800 XT", VramGB = 16, Driver = "32.0.21030.2001", DriverDate = DateTime.Today.AddDays(-40), AgeDays = 40 };
                    else if (Pretend == "nvidia") mainGpu = new GpuInfo { Name = "NVIDIA GeForce RTX 5070", VramGB = 12 };
                }
                else
                {
                    try { mainGpu = Pick(Info.GetGpus()); } catch { }
                    main = mainGpu == null ? "" : Of(mainGpu.Name);
                }
                done = true;
            }
        }

        // Главная — отдельная (игровая) видеокарта; встроенная (Radeon в Ryzen, Intel) — только если отдельной нет
        public static GpuInfo Pick(List<GpuInfo> g)
        {
            if (g == null) return null;
            return g.Where(x => !x.Integrated && !x.Basic).OrderByDescending(x => x.VramGB).FirstOrDefault() ?? g.FirstOrDefault(x => !x.Basic);
        }

        public static string Main { get { Detect(); return main; } }
        public static GpuInfo MainGpu { get { Detect(); return mainGpu; } }
        public static bool IsAmd { get { return Main == "amd"; } }

        // Раздел «NVIDIA»: видеокарта NVIDIA главная (или драйвер NVIDIA есть, а AMD — нет)
        public static bool ShowNvidia { get { return Main == "nvidia" || (Main != "amd" && Pretend == null && NvDrsSession.Available); } }

        // Текст в советах: для NVIDIA одно, для AMD другое
        public static string V(string nvidia, string amd) { return IsAmd ? amd : nvidia; }
    }

    // Видеокарты AMD Radeon: поколение, версия AMD Software, подсказки по настройкам и технологиям
    static class AmdGpu
    {
        // 4 — RX 9000 (RDNA 4), 3 — RX 7000 и Radeon 7xxM–8xxM (RDNA 3), 2 — RX 6000 и 6xxM (RDNA 2), 1 — RX 5000 (RDNA), 0 — старше
        public static int Generation(string name)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            var m = Regex.Match(name, @"RX\s*(\d)\d{3}", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                int s = m.Groups[1].Value[0] - '0';
                return s == 9 ? 4 : s == 7 ? 3 : s == 6 ? 2 : s == 5 ? 1 : 0;
            }
            m = Regex.Match(name, @"Radeon\s*(?:\(TM\)\s*)?(\d)\d{2}M\b", RegexOptions.IgnoreCase);   // встроенные в Ryzen: 680M, 780M, 890M
            if (m.Success) { int s = m.Groups[1].Value[0] - '0'; return s == 6 ? 2 : s >= 7 ? 3 : 0; }
            if (Regex.IsMatch(name, @"Radeon\s*(?:\(TM\)\s*)?80[0-9]0S", RegexOptions.IgnoreCase)) return 3;   // Ryzen AI Max
            return 0;
        }

        public static string GenerationName(int g)
        {
            switch (g)
            {
                case 4: return "RDNA 4 (RX 9000)";
                case 3: return "RDNA 3";
                case 2: return "RDNA 2";
                case 1: return "RDNA (RX 5000)";
                default: return "GCN";
            }
        }

        // FSR 4.1 — апскейлер на нейросети. Есть у RX 9000, RX 7000 и RX 6000 (на RX 6000 и RX 7000 нужен AMD Software 26.10.1, как на странице AMD)
        // и встроенной графики Ryzen AI 9 (880M/890M) и Ryzen AI Max (8050S/8060S). У RX 5000 и старше — нет (только FSR 3.1).
        public static bool Fsr41(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            var m = Regex.Match(name, @"RX\s*(\d)\d{3}", RegexOptions.IgnoreCase);
            if (m.Success) return "679".IndexOf(m.Groups[1].Value[0]) >= 0;
            return Regex.IsMatch(name, @"Radeon\s*(?:\(TM\)\s*)?(8[89]0M|80[56]0S)\b", RegexOptions.IgnoreCase);
        }

        // RX 6000 и RX 7000: FSR 4.1 — с AMD Software 26.10.1 (как написано на странице AMD)
        public static bool Fsr41NeedsNewDriver(string name, string softwareVersion)
        {
            if (!Regex.IsMatch(name ?? "", @"RX\s*[67]\d{3}", RegexOptions.IgnoreCase) || string.IsNullOrEmpty(softwareVersion)) return false;
            var m = Regex.Match(softwareVersion, @"(\d+)\.(\d+)(?:\.(\d+))?");   // «26.10.1», «26.10.1 WHQL», «Adrenalin 26.10»
            if (!m.Success) return false;
            int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value), c = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
            return a < 26 || (a == 26 && (b < 10 || (b == 10 && c < 1)));
        }

        public static bool HasFsr41 { get { return Fsr41(Name); } }

        public static string Name { get { var g = GpuVendor.MainGpu; return g != null ? g.Name : "AMD Radeon"; } }
        public static string ShortName { get { return Regex.Replace(Name, @"^AMD\s+|\(TM\)|\(R\)", "").Trim(); } }
        public static int Gen { get { return Generation(Name); } }

        static string Exe { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"AMD\CNext\CNext\RadeonSoftware.exe"); } }
        public static bool SoftwareInstalled { get { return GpuVendor.Pretend != null || File.Exists(Exe); } }

        // Версия AMD Software (Adrenalin), например «25.10.2» — её пишет драйвер в свою ветку реестра
        public static string SoftwareVersion()
        {
            if (GpuVendor.Pretend != null) return "25.10.2";
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (cls == null) return null;
                    foreach (var sn in cls.GetSubKeyNames())
                    {
                        if (!Regex.IsMatch(sn, @"^\d{4}$")) continue;
                        try
                        {
                            using (var k = cls.OpenSubKey(sn))
                            {
                                if (k == null || GpuVendor.Of(k.GetValue("DriverDesc") as string) != "amd") continue;
                                var v = k.GetValue("RadeonSoftwareVersion") as string;
                                if (!string.IsNullOrEmpty(v) && Regex.IsMatch(v, @"^\d+\.\d+")) return v.Trim();
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return null;
        }

        public static string Summary()
        {
            var g = GpuVendor.MainGpu;
            var parts = new List<string>();
            if (g != null && g.VramGB > 0) parts.Add(g.VramGB.ToString("0") + " ГБ");
            parts.Add(GenerationName(Gen));
            string ver = SoftwareVersion();
            if (ver != null) parts.Add("AMD Software " + ver);
            else if (g != null && !string.IsNullOrEmpty(g.Driver)) parts.Add("драйвер " + g.Driver);
            if (g != null && g.DriverDate.HasValue) parts.Add("от " + g.DriverDate.Value.ToString("dd.MM.yyyy"));
            return string.Join(" · ", parts);
        }

        // Открыть AMD Software, а если его нет — страницу драйверов AMD
        public static string OpenSoftware()
        {
            try
            {
                if (File.Exists(Exe)) { Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = true }); return null; }
                Process.Start(new ProcessStartInfo("https://www.amd.com/en/support/download/drivers.html") { UseShellExecute = true });
                return "AMD Software не найден — открыл страницу драйверов AMD: скачай «AMD Software: Adrenalin Edition».";
            }
            catch (Exception ex) { return ex.Message; }
        }

        // Что включить в AMD Software → «Игры» → «Графика» (общее для всех игр)
        public static void ShowSettings()
        {
            int g = Gen;
            Log.Head("AMD Software: что включить для игр");
            Log.Dim("AMD Software → «Игры» → «Графика» (глобальные настройки). Для отдельной игры — там же, выбрав игру.");
            Log.Ok("Radeon Anti-Lag — вкл: меньше задержка между мышью и экраном.");
            Log.Ok("Radeon Chill — выкл: он ограничивает FPS ради тишины.");
            Log.Ok("Radeon Boost — выкл: в движении снижает разрешение, картинка мылится.");
            Log.Ok("Radeon Image Sharpening — вкл, 50–80 %: картинка чётче, особенно с FSR.");
            Log.Ok("Enhanced Sync — выкл. Ожидание вертикальной синхронизации — «Выкл, если не указано приложением».");
            Log.Ok("AMD FreeSync — вкл (AMD Software → «Дисплей»), если монитор его поддерживает.");
            Log.Ok("Качество фильтрации текстур — «Стандартное», режим тесселяции — «Оптимизировано AMD».");
            Log.Head("Для соревновательных игр (CS2, Valorant, Fortnite)");
            Log.Tip("Anti-Lag 2 — вкл в самой игре, если он там есть. AMD Fluid Motion Frames — выкл: генерация кадров добавляет задержку.");
            Log.Tip("FSR — «Качество» или выкл. Ограничь FPS чуть ниже частоты монитора (например 141 для 144 Гц).");
            Log.Head("Для красивых одиночных игр");
            Log.Tip(HasFsr41 ? "FSR 4.1 «Качество» — он заметно чище FSR 3. Трассировка лучей — по вкусу, с FSR «Баланс»."
                             : "FSR «Качество». Трассировка лучей — только с FSR «Баланс» или «Производительность».");
            if (g >= 2) Log.Tip("AMD Fluid Motion Frames 2 — вкл, если FPS ниже 60: драйвер дорисует кадры почти в любой игре.");
            Log.Head("Для VR");
            Log.Tip("Radeon Chill, Boost, Fluid Motion Frames и Super Resolution — выкл: в VR они дают рывки и мыло.");
            Log.Tip(g >= 3 ? "Virtual Desktop: кодек AV1 — на RX 7000/9000 меньше артефактов при том же битрейте."
                           : "Virtual Desktop: кодек HEVC (H.265).");
            Log.Tip("Нажми «Открыть AMD Software» в разделе AMD, чтобы сразу перейти к настройкам.");
        }

        // Технологии AMD: что есть у этой видеокарты и где включается
        public static void ShowTech()
        {
            int g = Gen;
            Log.Head("Технологии AMD для " + ShortName);
            if (HasFsr41)
            {
                Log.Ok("FSR 4.1 — апскейлер на нейросети: картинка заметно чище, чем у FSR 3. Работает на RX 9000, RX 7000, RX 6000 и встроенной графике Ryzen AI. В играх с FSR 3.1 включается в AMD Software для этой игры.");
                if (Fsr41NeedsNewDriver(Name, SoftwareVersion()))
                    Log.Warn("Для FSR 4.1 на RX 6000 и RX 7000 нужен AMD Software 26.10.1 или новее — обнови драйвер.");
            }
            else Log.Dim("FSR 4.1 (апскейлер на нейросети) есть у RX 6000 и новее и у встроенной графики Ryzen AI — у этой видеокарты его нет.");
            Log.Ok("FSR 3 / 3.1 — в настройках игры: «Качество» даёт больше FPS почти без потери картинки, Frame Generation — ещё больше, если FPS ниже 60.");
            if (g >= 2) Log.Ok("AMD Fluid Motion Frames 2 (AFMF) — генерация кадров драйвером почти в любой игре DX11/DX12/Vulkan. Для одиночных игр — да, для соревновательных и VR — нет.");
            if (g >= 1) Log.Ok("Radeon Super Resolution (RSR) — для игр без FSR: поставь в игре разрешение ниже, драйвер растянет его до экрана.");
            if (g >= 2) Log.Ok("HYPR-RX — одна кнопка в AMD Software: включает Anti-Lag, Boost и генерацию кадров. Удобно для одиночных игр, для VR — выкл.");
            Log.Ok("Radeon Anti-Lag — меньше задержка во всех играх; Anti-Lag 2 — ещё меньше, в играх, где он встроен (например CS2).");
            Log.Ok("Radeon Image Sharpening — повышает чёткость, хорошо дополняет FSR.");
            if (g >= 2) Log.Tip("Smart Access Memory (Resizable BAR) — процессор видит всю видеопамять, в части игр FPS выше. Включается в BIOS: «Above 4G Decoding» и «Re-Size BAR Support».");
            if (g == 0) Log.Dim("У видеокарт до RX 5000 нет AFMF, HYPR-RX и Smart Access Memory — но FSR в играх и Anti-Lag работают.");
        }
    }
}
