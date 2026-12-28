using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;

namespace VrOptimizer
{
    // 1. Проверка компьютера
    static class Checks
    {
        static string S(ManagementBaseObject o, string p) { return Util.S(Util.P(o, p)); }

        // Сильная встроенная графика: Radeon 680M–890M и Ryzen AI Max (8050S/8060S), Intel Arc в процессорах Core Ultra.
        // Radeon 610M (Ryzen 7020 и 7045) — слабая: в ней всего два блока
        public static bool StrongIntegrated(string name)
        {
            name = name ?? "";
            if (Regex.IsMatch(name, @"Radeon\s*(\(TM\)\s*)?(6[2-9]0M|[7-9]\d0M|80[0-9]0S)\b", RegexOptions.IgnoreCase)) return true;
            return Regex.IsMatch(name, @"Intel.*Arc", RegexOptions.IgnoreCase);
        }
        static long L(ManagementBaseObject o, string p) { return Util.L(Util.P(o, p)); }

        // Минимум программы: Intel Core i5 3-го поколения (4 ядра) или AMD такой же скорости.
        // Ниже минимума: меньше 4 ядер; Intel старше 3-го поколения (i5-2xxx, i5-750 и т.п.); Pentium, Celeron, Core 2, Atom.
        public static bool IsIntelCpu(string name) { return Regex.IsMatch(name ?? "", "Intel", RegexOptions.IgnoreCase); }

        public static bool IsBelowCpuMinimum(string name, long cores)
        {
            name = name ?? "";
            if (cores < 4) return true;
            if (!IsIntelCpu(name)) return false;
            if (Regex.IsMatch(name, @"Pentium|Celeron|Core\(TM\)\s*2|Core\s*2\b|Atom", RegexOptions.IgnoreCase)) return true;
            var gen = Regex.Match(name, @"(\d{1,2})(st|nd|rd|th)\s+Gen", RegexOptions.IgnoreCase);
            if (gen.Success) return int.Parse(gen.Groups[1].Value) < 3;
            // 1-е поколение Intel писала без дефиса: «Core(TM) i5 CPU 750 @ 2.67GHz», «Core(TM) i7 CPU Q 720 @ 1.60GHz»
            if (Regex.IsMatch(name, @"i[3579]\s+CPU\s+([A-Z]{1,2}\s+)?\d{3}\b", RegexOptions.IgnoreCase)) return true;
            var model = Regex.Match(name, @"i[3579]-(\d{3,5})", RegexOptions.IgnoreCase);
            if (!model.Success) return false;
            string d = model.Groups[1].Value;
            // 3 цифры — 1-е поколение (i5-750), 4 цифры с двойки — 2-е поколение (i5-2400); 3-е и новее — не ниже минимума
            return d.Length == 3 || (d.Length == 4 && d[0] == '2');
        }

        // Хватит ли процессора. Без ответа Windows (служба WMI отключена или сломана) ядер 0 — это «неизвестно», а не «мало»
        internal static void CpuVerdict(string cpuName, long cores)
        {
            if (cores <= 0) { Log.Warn("Windows не сообщил, какой здесь процессор. Посмотри его в диспетчере задач, на вкладке «Производительность»."); return; }
            if (cores < 4) Log.Bad("Меньше 4 ядер — для современных игр и VR этого мало, игры могут дёргаться.");
            else if (cores < 6) Log.Warn("Процессор на минимуме для игр и VR — перед игрой обязательно закрывай лишние программы.");
            else Log.Ok("Процессора для игр и VR хватает.");
            if (IsBelowCpuMinimum(cpuName, cores)) Log.Warn("Процессор ниже минимума программы (Intel Core i5 3-го поколения) — в тяжёлых играх и VR ожидай просадки FPS.");
            else if (IsIntelCpu(cpuName) && cpuName.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0) Log.Info("Процессор не ниже минимума программы (Intel Core i5 3-го поколения).");
            else Log.Info("Минимум программы — Intel Core i5 3-го поколения (4 ядра). Свой процессор сравни с ним по скорости.");
        }

        public static void Run()
        {
            Log.Reset();
            var os = Util.Wmi("SELECT Caption, BuildNumber FROM Win32_OperatingSystem").FirstOrDefault();
            var cpu = Util.Wmi("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, LoadPercentage FROM Win32_Processor").FirstOrDefault();
            bool laptop = Laptop.IsLaptop;   // батарею Windows показывает и на обычном ПК с бесперебойником
            var soft = Info.GetVrSoftware();
            var softNames = soft.Select(s => s.Name).ToList();

            Log.Head("Проверка компьютера для игр и VR");
            Log.Dim(S(os, "Caption") + ", " + Lang.F("сборка {0}", S(os, "BuildNumber")) + " — " + Lang.T(laptop ? "ноутбук" : "компьютер"));

            // --- Видеокарта
            Log.Head("Видеокарта — самое важное для игр и VR");
            var gpus = Info.GetGpus();
            var dgpus = gpus.Where(g => !g.Integrated && !g.Basic).ToList();
            var igpus = gpus.Where(g => g.Integrated).ToList();
            foreach (var g in gpus)
            {
                var parts = new List<string> { g.Name };
                if (g.VramGB > 0) parts.Add(string.Format("{0:0.#} ГБ видеопамяти", g.VramGB));
                if (!string.IsNullOrEmpty(g.Driver)) parts.Add(g.DriverDate.HasValue ? Lang.F("драйвер {0} от {1}", g.Driver, g.DriverDate.Value.ToString("dd.MM.yyyy")) : Lang.F("драйвер {0}", g.Driver));
                Log.Info(string.Join("  ·  ", parts));
            }
            if (gpus.Count == 0)
            {
                // так бывает в виртуальной машине или когда сломан драйвер — не «встроенная», а просто неизвестно
                Log.Warn("Windows не сообщил, какая здесь видеокарта (так бывает в виртуальной машине или при сбое драйвера). Советы по графике — общие.");
            }
            else if (dgpus.Count == 0 && igpus.Count == 0 && gpus.Any(g => g.Basic))
            {
                Log.Bad("Драйвер видеокарты не установлен! Скачай его с сайта NVIDIA, AMD или Intel — без него игры и VR работать нормально не будут.");
            }
            else if (dgpus.Count == 0)
            {
                // Только встроенная графика — это не ошибка, а такой компьютер. Новая встроенная (Radeon 780M–890M, Ryzen AI Max, Intel Arc) тянет многие игры.
                var ig = igpus.FirstOrDefault() ?? gpus.First(g => !g.Basic);
                if (StrongIntegrated(ig.Name))
                    Log.Info(ig.Name + ": сильная встроенная графика — многие игры пойдут в 1080p на низких–средних настройках" +
                             (GpuVendor.IsAmd ? " с FSR." : " с XeSS или FSR.") + " Для тяжёлых новинок и ПК-VR нужна отдельная видеокарта.");
                else
                    Log.Warn(ig.Name + ": встроенная графика — для лёгких и не новых игр (CS2, Dota 2, Minecraft, Valorant) на низких настройках. " +
                             "Для современных игр и ПК-VR нужна отдельная видеокарта уровня GTX 1660 / RX 6600 или лучше.");
                if (gpus.Any(g => g.Basic)) Log.Warn("Одна из видеокарт без драйвера — поставь драйвер с сайта производителя.");
            }
            else
            {
                var main = dgpus.OrderByDescending(g => g.VramGB).First();
                double v = main.VramGB;
                if (v >= 8) Log.Ok(Lang.F("{0}: видеопамяти для игр и VR хватает.", main.Name));
                else if (v >= 6) Log.Ok(Lang.F("{0}: для игр и VR нормально. В тяжёлых играх ставь средние настройки.", main.Name));
                else if (v >= 4) Log.Warn(Lang.F("{0}: это минимум — в играх ставь средние настройки, в VR — низкое разрешение и 72 Гц.", main.Name));
                else if (v > 0) Log.Bad(Lang.F("{0}: мало видеопамяти — современные игры и VR будут тормозить.", main.Name));

                if (main.AgeDays.HasValue && main.AgeDays.Value > 180)
                    Log.Warn(Lang.F("Драйвер видеокарты старый (около {0} мес.). Обнови его через NVIDIA App, AMD Adrenalin или Intel Graphics Software — новые драйверы часто убирают лаги в играх и VR.", main.AgeDays.Value / 30));
                else if (main.AgeDays.HasValue)
                    Log.Ok("Драйвер видеокарты свежий.");

                if (main.Name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var nv = Nv.GetState();
                    if (nv != null)
                    {
                        Func<string, string> now = delegate(string key)
                        {
                            var c = Nv.Find(key);
                            int i = Nv.CurrentIndex(c, nv);
                            return i >= 0 ? Nv.Short(Lang.T(c.Choices[i].Text)) : Lang.T("своё значение");
                        };
                        var power = Nv.Find("power");
                        if (Nv.CurrentIndex(power, nv) == 2) Log.Ok("NVIDIA: режим электропитания — максимальная производительность.");
                        else Log.Tip(Lang.F("NVIDIA: режим электропитания — «{0}». В разделе NVIDIA можно поставить «Максимальная производительность».", Lang.T(now("power"))));
                        Log.Dim(Lang.F("NVIDIA сейчас: фильтрация текстур — {0}, анизотропная — {1}, низкая задержка — {2}.", Lang.T(now("texq")), Lang.T(now("aniso")), Lang.T(now("lowlat"))));
                        if (Nv.CurrentIndex(Nv.Find("dlss"), nv) == 1) Log.Ok("DLSS: во всех играх включена самая новая модель.");
                        else Log.Tip("DLSS: модель выбирает сама игра. Раздел NVIDIA → DLSS → «Вкл» включит новейшую модель DLSS, которую поддерживает видеокарта, во всех играх с DLSS. Версию DLSS 5 добавляет разработчик игры.");
                    }
                }

                else if (GpuVendor.Of(main.Name) == "amd")
                {
                    string av = AmdGpu.SoftwareVersion();
                    if (av != null) Log.Ok("AMD Software " + av + " установлен.");
                    else if (!AmdGpu.SoftwareInstalled) Log.Warn("AMD Software (Adrenalin) не найден — без него нет Anti-Lag, FSR 4.1, Fluid Motion Frames и автоматического разгона. Скачай драйвер с сайта AMD.");
                    if (av != null && AmdGpu.Fsr41NeedsNewDriver(AmdGpu.Name, av)) Log.Warn("Для FSR 4.1 на RX 6000 и RX 7000 нужен AMD Software 26.10.1 или новее — обнови драйвер.");
                    Log.Tip("Раздел AMD подскажет, что включить в AMD Software для игр и VR, и какие технологии есть у " + AmdGpu.ShortName + ".");
                }

                if (igpus.Count > 0)
                {
                    var vrExes = soft.SelectMany(s => s.Exes).ToList();
                    int onDgpu = vrExes.Count(GpuChoice.IsFast);
                    if (vrExes.Count > 0 && onDgpu < vrExes.Count)
                        Log.Warn("Две видеокарты (встроенная + мощная). VR-программы могут запускаться на слабой встроенной — включи это в разделе VR.");
                    else if (vrExes.Count > 0)
                        Log.Ok("VR-программы привязаны к мощной видеокарте.");
                }
            }

            // --- Процессор
            Log.Head("Процессор");
            long cores = L(cpu, "NumberOfCores");
            string cpuName = Regex.Replace(S(cpu, "Name"), @"\s+", " ").Trim();
            if (cores > 0) Log.Info(Lang.F("{0} — ядер: {1}, потоков: {2}", cpuName, cores, L(cpu, "NumberOfLogicalProcessors")));
            CpuVerdict(cpuName, cores);
            object loadObj = Util.P(cpu, "LoadPercentage");
            if (loadObj != null)
            {
                long load = Util.L(loadObj);
                if (load >= 50) Log.Warn(Lang.F("Процессор уже загружен на {0}% без игры — что-то тяжёлое работает в фоне (смотри список ниже).", load));
                else Log.Dim(Lang.F("Загрузка процессора сейчас: {0}%", load));
            }

            // --- Память
            Log.Head("Оперативная память");
            double totalGb = Info.TotalRamGB(), freeGb = Info.FreeRamGB();
            var sticks = Util.Wmi("SELECT ConfiguredClockSpeed FROM Win32_PhysicalMemory");
            long speed = sticks.Count > 0 ? sticks.Max(s => Util.L(Util.P(s, "ConfiguredClockSpeed"))) : 0;
            string line = Lang.F("Всего {0} ГБ", totalGb.ToString("0.#")) + ", " + Lang.F("свободно сейчас {0} ГБ", freeGb.ToString("0.#"));
            if (sticks.Count > 0) line += ", " + Lang.F("планок: {0}", sticks.Count);
            if (speed > 0) line += ", " + Lang.F("частота {0} МГц", speed);
            Log.Info(line);
            if (totalGb < 7.5) Log.Bad("Меньше 8 ГБ — для игр и VR очень мало, всё будет тормозить.");
            else if (totalGb < 15) Log.Warn("8 ГБ — минимум. Перед игрой закрывай браузер и лишние программы: «Профили игр» → «Подготовка к игре».");
            else Log.Ok("Памяти хватает.");
            if (freeGb < 3 && totalGb >= 7.5) Log.Warn("Сейчас свободно мало памяти — загляни в «Профили игр», блок «Подготовка к игре».");
            if (sticks.Count == 1) Log.Tip("Стоит одна планка памяти (одноканальный режим) — это может снижать FPS. Две одинаковые планки обычно быстрее.");

            var boost = BoostState.Read(Backup.Load());
            PowerSection(boost);
            WindowsSection(boost);
            Monitors(ScreenHz.All(), Laptop.OnBattery);
            if (MemoryIntegrity.Running())
            {
                Log.Info("«Целостность памяти» включена: она защищает Windows от вредоносных драйверов. В играх это обычно минус несколько процентов FPS, на старых процессорах — больше. С октября 2026 года Windows может включить её сама при обновлении.");
                Log.Tip("Если FPS хватает, оставь её включённой: это защита, и некоторые античиты могут её требовать. Где она: «Безопасность Windows» → «Безопасность устройства».");
            }
            try
            {
                var c = new DriveInfo("C");
                long freeC = c.AvailableFreeSpace / 1073741824L;
                if (freeC < 15) Log.Warn(string.Format("На диске C: свободно всего {0} ГБ — Windows и игры могут подтормаживать. Освободи место: временные файлы можно удалить в разделе «Ускорение».", freeC));
                else Log.Ok(string.Format("На диске C: свободно {0} ГБ.", freeC));
            }
            catch { }

            // --- Сеть
            NetworkSection();

            // --- Фоновые программы
            Log.Head("Что сейчас занимает память");
            foreach (var a in Info.GetHeavyApps(false, 6)) Log.Dim(a.Title + " — " + Util.FormatSize(a.MB));
            if (Util.Running("wallpaper32", "wallpaper64")) Log.Tip("Работает Wallpaper Engine — он немного нагружает видеокарту. Совет: ставь его на паузу во время игры.");
            if (Util.Running("obs64", "obs32")) Log.Warn("Работает OBS — запись/стрим занимает видеокарту и её кодировщик (он нужен и для записи, и для беспроводного VR).");

            // --- Безопасность: антивирус, майнеры, где лежит сама программа
            SecuritySection();

            // --- Советы
            Log.Head("Советы для игр");
            Log.Tip("В самих играх в первую очередь снижай тени, сглаживание (MSAA) и дальность прорисовки — они сильнее всего влияют на FPS.");
            Log.Tip(GpuVendor.V("Если в игре есть DLSS — включай его в режиме «Качество»: FPS выше, картинка почти не хуже.",
                                AmdGpu.HasFsr41 ? "Если в игре есть FSR — включай FSR 4.1 в режиме «Качество»: FPS выше, картинка почти не хуже."
                                                : "Если в игре есть FSR — включай его в режиме «Качество»: FPS выше, картинка почти не хуже."));
            Log.Tip("Перед игрой загляни в «Профили игр» — блок «Подготовка к игре» закроет лишнее и освободит память.");
            if (soft.Count > 0) Log.Tip("Для VR — отдельная проверка и советы в разделе «VR».");

            // --- Итог
            Log.Head("Итог");
            if (Log.BadCount == 0 && Log.WarnCount == 0) Log.Ok("Серьёзных проблем не найдено!");
            else
            {
                Log.Info(string.Format("Серьёзных проблем: {0}, замечаний: {1}.", Log.BadCount, Log.WarnCount));
                Log.Tip("В разделе «Ускорение» программа исправит то, что можно исправить автоматически. Остальное — по подсказкам выше.");
            }
        }

        public static void PowerSection(BoostState s)
        {
            Log.Head("Питание");
            if (s.PowerMax) Log.Ok(Lang.F("Схема питания «{0}» — работает на максимум.", s.Plan));
            else if (s.BestMode)
                Log.Tip(Lang.F("Схема питания «{0}» с режимом «Оптимальная производительность» — неплохо, но «Питание на максимум» в разделе «Ускорение» ещё уберёт экономию энергии USB и Wi-Fi.", s.Plan));
            else if (s.Plan != null)
                Log.Warn(Lang.F("Схема питания «{0}» — Windows экономит энергию и может снижать частоты во время игры. Включи «Питание на максимум» в разделе «Ускорение».", s.Plan));
            int? usb = Power.SettingAc(Power.Tweaks[0][0], Power.Tweaks[0][1]);
            if (usb == 1) Log.Warn("Экономия энергии USB включена — кабель Link может отключаться или лагать. Её выключает «Питание на максимум» в разделе «Ускорение».");
            else if (usb == 0) Log.Ok("Экономия энергии USB выключена.");
            if (!Laptop.IsLaptop || !Laptop.HasBattery) return;
            if (Laptop.OnAc) Log.Ok("Ноутбук подключён к зарядке.");
            else Log.Bad("Ноутбук работает от батареи — подключи зарядку, иначе видеокарта сильно режет мощность.");
        }

        public static void WindowsSection(BoostState s)
        {
            Log.Head("Настройки Windows");
            if (s.GameMode) Log.Ok("Игровой режим Windows включён."); else Log.Warn("Игровой режим Windows выключен. Включи его в разделе «Ускорение».");
            if (!s.Recording) Log.Ok("Запись игр Xbox Game Bar выключена.");
            else if (s.Background) Log.Warn("Xbox Game Bar всё время записывает игру в фоне — это нагружает видеокарту. Не нужно — выключи в разделе «Ускорение».");
            else Log.Ok("Xbox Game Bar записывает игру только по кнопке: в фоне записи нет.");
        }

        // Монитор на 144 Гц часто так и остаётся на 60. От батареи низкая частота — нормально: ноутбук бережёт заряд
        public static void Monitors(IEnumerable<MonitorRate> all, bool onBattery)
        {
            foreach (var m in all)
            {
                if (onBattery || !m.Low) { Log.Ok(Lang.F("Монитор {0}×{1}: {2} Гц.", m.Width, m.Height, m.Now)); continue; }
                string t = Lang.F("Монитор {0}×{1} работает на {2} Гц, а умеет {3} Гц. Включи: «Параметры» → «Система» → «Дисплей» → «Расширенные настройки дисплея» → «Выберите частоту обновления».", m.Width, m.Height, m.Now, m.Max);
                if (m.Now < 100) Log.Warn(t); else Log.Tip(t);
            }
        }

        // Проверка для раздела «VR»
        public static void RunVr()
        {
            Log.Reset();
            var soft = Info.GetVrSoftware();
            var softNames = soft.Select(s => s.Name).ToList();

            Log.Head("VR-программы");
            if (soft.Count == 0) Log.Dim("Не нашёл SteamVR, Meta Quest Link или Virtual Desktop Streamer.");
            foreach (var s in soft) Log.Ok("Установлено: " + s.Name);
            var running = Info.BoostNames.Where(n => Util.Running(n)).ToList();
            if (running.Count > 0) Log.Dim("Сейчас запущено: " + string.Join(", ", running));

            var gpus = Info.GetGpus();
            if (gpus.Any(g => g.Integrated) && gpus.Any(g => !g.Integrated && !g.Basic))
            {
                var vrExes = soft.SelectMany(s => s.Exes).ToList();
                int onDgpu = vrExes.Count(GpuChoice.IsFast);
                if (vrExes.Count > 0 && onDgpu < vrExes.Count) Log.Warn("Две видеокарты: VR-программы могут запускаться на слабой встроенной — нажми «VR-программы на мощную видеокарту» выше.");
                else if (vrExes.Count > 0) Log.Ok("VR-программы привязаны к мощной видеокарте.");
            }

            NetworkSection();

            Log.Head("Советы для VR");
            if (softNames.Contains("Meta Quest Link"))
            {
                Log.Tip("Quest Link: в приложении Meta на ПК (Meta Quest Link / Meta Horizon) → Устройства → шлем → Настройки графики. Если лагает — поставь 72 Гц и разрешение на шаг ниже.");
                Log.Tip("Кабель Link: вставляй в USB 3 порт (синий или с пометкой SS) прямо на компьютере, без удлинителей и хабов.");
                Log.Tip("Air Link: роутер 5 или 6 ГГц в той же комнате, что и ты; ПК подключён к роутеру кабелем.");
            }
            if (softNames.Contains("Virtual Desktop"))
                Log.Tip("Virtual Desktop: в шлеме Settings → Streaming. Если лагает — VR Graphics Quality «Medium» или «Low», частота 72 Гц, кодек H.264+.");
            if (softNames.Contains("SteamVR"))
                Log.Tip("SteamVR: Настройки → Графика → разрешение рендеринга «Вручную», 70–100%. На слабом ПК — меньше.");
            if (softNames.Contains("SteamVR")) Log.Tip("Steam Link: как и для Air Link, лучше подключить ПК к роутеру кабелем, а шлем держать на 5 или 6 ГГц рядом с роутером.");
            Log.Tip("Перед VR закрой лишнее в блоке «Подготовка к игре» («Профили игр») — VR-программы получат высокий приоритет.");
        }

        // Майнеры: известные программы для добычи криптовалюты (их часто прячут в «бесплатные» игры и читы)
        public static readonly string[] MinerNames = {
            "xmrig", "xmrig-nvidia", "xmrig-amd", "xmr-stak", "xmr-stak-rx", "nbminer", "t-rex", "lolminer", "teamredminer", "phoenixminer",
            "ethminer", "nicehashminer", "nicehashquickminer", "excavator", "cgminer", "bfgminer", "srbminer-multi", "cpuminer", "minerd",
            "nanominer", "ccminer", "ethdcrminer64", "rigel", "bzminer", "onezerominer", "wildrig", "kawpowminer"
        };

        public static List<string> RunningMiners()
        {
            var found = new List<string>();
            foreach (var p in System.Diagnostics.Process.GetProcesses())
            {
                try { if (MinerNames.Contains(p.ProcessName.ToLowerInvariant()) && !found.Contains(p.ProcessName)) found.Add(p.ProcessName); }
                catch { }
                finally { p.Dispose(); }
            }
            return found;
        }

        // Антивирус по данным «Безопасности Windows»: имя и включён ли он
        public static List<KeyValuePair<string, bool>> Antivirus()
        {
            var res = new List<KeyValuePair<string, bool>>();
            foreach (var o in Util.Wmi(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct"))
            {
                string name = S(o, "displayName");
                long state = L(o, "productState");
                if (name.Length > 0) res.Add(new KeyValuePair<string, bool>(name, (state & 0x1000) != 0));
            }
            return res;
        }

        static void SecuritySection()
        {
            Log.Head("Безопасность");
            var av = Antivirus();
            var on = av.Where(a => a.Value).Select(a => a.Key).Distinct().ToList();
            if (on.Count > 0) Log.Ok(Lang.F("Антивирус включён: {0}.", string.Join(", ", on)));
            else if (av.Count > 0) Log.Bad(Lang.F("Антивирус выключен ({0}) — включи его: «Безопасность Windows» → «Защита от вирусов и угроз».", string.Join(", ", av.Select(a => a.Key).Distinct())));
            else Log.Dim("Не получилось узнать, включён ли антивирус.");

            var miners = RunningMiners();
            if (miners.Count > 0)
            {
                Log.Bad(Lang.F("Работает майнер: {0} — он грузит видеокарту и процессор на 100 % и съедает FPS.", string.Join(", ", miners)));
                Log.Tip("Если ты его не ставил сам — это вирус: проверь компьютер антивирусом (полная проверка) и удали программу, с которой он пришёл.");
            }
            else Log.Ok("Майнеров не найдено.");

            if (Util.IsAdmin() && Install.UsersCanWrite(Updater.Dir))
            {
                Log.Warn("Эта программа запущена с правами администратора из папки, куда может писать любая программа. Её файл можно незаметно подменить — и подмена тоже получит права администратора.");
                Log.Tip("Установи её через GameOptimizer-Setup.exe: она переедет в Program Files, куда без прав администратора ничего не подложить.");
            }
        }

        static void NetworkSection()
        {
            Log.Head("Сеть — для онлайн-игр и беспроводного VR");
            var ads = Info.UpAdapters();
            var eth = ads.Where(a => a.Ethernet).ToList();
            var wifi = ads.Where(a => a.Wifi).ToList();
            if (eth.Count > 0)
            {
                var e = eth[0];
                if (e.Bps > 0 && e.Bps < 1e9)
                    Log.Warn(Lang.F("ПК подключён кабелем, но скорость порта всего {0}. Для беспроводного VR нужен 1 Гбит/с — проверь кабель (Cat5e/Cat6) и порт роутера.", Info.SpeedText(e.Bps)));
                else
                    Log.Ok(Lang.F("ПК подключён к роутеру кабелем ({0}) — отлично для беспроводного VR.", Info.SpeedText(e.Bps)));
            }
            else if (wifi.Count > 0)
            {
                string band = Info.WifiBand();
                string speed = Info.SpeedText(wifi[0].Bps);
                string txt = band != null ? Lang.F("ПК подключён по Wi-Fi ({0}, {1})", speed, Lang.T(band)) : Lang.F("ПК подключён по Wi-Fi ({0})", speed);
                Log.Info(txt);
                if (band != null && band.StartsWith("2")) Log.Bad("ПК на Wi-Fi 2,4 ГГц — для беспроводного VR это слишком медленно.");
                Log.Tip("Для Air Link и Virtual Desktop лучше подключить ПК к роутеру кабелем, а шлем — по Wi-Fi на 5 или 6 ГГц. Wi-Fi 7 — это стандарт, а не отдельный диапазон: он работает на тех же 2,4, 5 и 6 ГГц. Если играешь по кабелю Link, это неважно.");
            }
            else Log.Dim("Нет активного подключения к сети. Для кабеля Link это неважно.");
        }
    }
}
