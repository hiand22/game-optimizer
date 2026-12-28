using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace VrOptimizer
{
    // Оперативная память: текущая и заявленная частота, XMP/EXPO.
    // Частоту памяти выставляет BIOS при включении компьютера — из Windows её поменять нельзя.
    static class Ram
    {
        class Module { public string Maker, Part, Slot; public double GB; public long Speed, Configured, Rated; public int Type; }

        // Заявленная частота по маркировке модуля (Corsair …5600C36, G.Skill F5-6000J…, Kingston KF560C…)
        public static long RatedFromPart(string part)
        {
            part = (part ?? "").Trim().ToUpperInvariant();
            var m = Regex.Match(part, @"^KF[45]?(\d{2})C");
            if (m.Success) return long.Parse(m.Groups[1].Value) * 100;
            // Номер модели из четырёх цифр — не частота: Kingston 99U5700-…, Crucial CT8G4DFS8266 (это 2666), Ramaxel RMSA3300…-2666
            if (Regex.IsMatch(part, @"^(99[UP]|CT\d)")) return 0;
            part = Regex.Replace(part, @"^RM[A-Z]{1,2}\d{4}", "");
            foreach (Match x in Regex.Matches(part, @"(?<!\d)(\d{4})(?!\d)"))
            {
                // Частоты памяти кончаются на 00, 33, 66 или 67. Остальное — номер микросхемы, как в Samsung M378A5244CB0
                long v = long.Parse(x.Groups[1].Value), end = v % 100;
                if (v >= 2133 && v <= 10000 && (end == 0 || end == 33 || end == 66 || end == 67)) return v;
            }
            return 0;
        }

        // Что обещают все планки вместе: разные работают на частоте самой медленной
        public static long RatedTogether(IEnumerable<long> rated) { return rated.Where(v => v > 0).DefaultIfEmpty(0).Min(); }

        // Тип памяти по SMBIOS: обычные планки и распаянная ноутбучная LPDDR
        public static string TypeName(int t)
        {
            switch (t)
            {
                case 35: return "LPDDR5"; case 34: return "DDR5"; case 30: return "LPDDR4"; case 29: return "LPDDR3";
                case 26: return "DDR4"; case 24: return "DDR3"; default: return "";
            }
        }
        public static bool IsLp(int t) { return t == 29 || t == 30 || t == 35; }   // распаяна на плате — ни XMP, ни второй планки

        // Некоторые BIOS отдают в Windows реальную частоту (половину), а не «эффективную» — 1600 вместо DDR4-3200
        public static long Effective(long configured, long rated)
        {
            if (configured > 0 && rated > 0 && Math.Abs(configured * 2 - rated) <= rated * 0.05) return configured * 2;
            return configured;
        }

        // Совет включить XMP/EXPO — только для настольного ПК с обычными планками и когда частота точно известна
        public static bool XmpLooksOff(long cur, long rated, bool laptop, bool lp)
        {
            return !laptop && !lp && cur > 0 && rated > cur + 100;
        }

        public static void ShowInfo()
        {
            Log.Head("Оперативная память");
            var mods = new List<Module>();
            foreach (var o in Util.Wmi("SELECT Manufacturer, PartNumber, DeviceLocator, Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory"))
            {
                var m = new Module
                {
                    Maker = Util.S(Util.P(o, "Manufacturer")).Trim(),
                    Part = Util.S(Util.P(o, "PartNumber")).Trim(),
                    Slot = Util.S(Util.P(o, "DeviceLocator")).Trim(),
                    GB = Util.L(Util.P(o, "Capacity")) / 1073741824.0,
                    Speed = Util.L(Util.P(o, "Speed")),
                    Configured = Util.L(Util.P(o, "ConfiguredClockSpeed")),
                    Type = (int)Util.L(Util.P(o, "SMBIOSMemoryType"))
                };
                m.Rated = Math.Max(m.Speed, RatedFromPart(m.Part));
                mods.Add(m);
            }
            if (mods.Count == 0) { Log.Warn("Windows не отдал данные о планках памяти."); return; }

            foreach (var m in mods)
                Log.Info(string.Format("{0}: {1:0} ГБ {2} · {3} {4} · работает на {5} МГц{6}",
                    m.Slot, m.GB, TypeName(m.Type), m.Maker, m.Part, m.Configured,
                    m.Rated > 0 ? " (заявлено до " + m.Rated + " МГц)" : ""));

            long rated = RatedTogether(mods.Select(x => x.Rated));
            long cur = Effective(mods.Min(x => x.Configured), rated);
            bool lp = mods.Any(x => IsLp(x.Type)), laptop = Laptop.IsLaptop;
            if (lp) Log.Info("Память распаяна на плате (LPDDR) — её не добавить и не заменить, а частоту задаёт производитель ноутбука.");
            else if (mods.Count == 1) Log.Warn("Стоит одна планка — память работает в одноканальном режиме. Вторая такая же планка заметно ускорит игры.");
            else if (mods.Count % 2 == 0) Log.Ok("Планки стоят парами — двухканальный режим.");

            if (cur <= 0) Log.Dim("Windows не сообщил текущую частоту памяти.");
            else if (XmpLooksOff(cur, rated, laptop, lp))
            {
                Log.Warn(string.Format("Память работает на {0} МГц, а может на {1} МГц. Похоже, профиль XMP/EXPO в BIOS выключен.", cur, rated));
                Log.Tip("Это бесплатная скорость: включи профиль в BIOS — программа может перезагрузить компьютер сразу в BIOS (кнопка «Перезагрузить в BIOS»).");
            }
            else if (laptop || lp) Log.Ok(string.Format("Память работает на {0} МГц — на ноутбуках частоту задаёт производитель, XMP в BIOS обычно нет.", cur));
            else Log.Ok(string.Format("Память работает на своей заявленной частоте ({0} МГц).", cur));
            if (laptop || lp) return;   // советы про BIOS ниже — для настольных ПК

            Log.Head("Как поменять частоту памяти");
            Log.Info("Частоту выставляет BIOS при включении — из Windows её не может поменять ни одна программа.");
            var bb = Util.Wmi("SELECT Manufacturer, Product FROM Win32_BaseBoard").FirstOrDefault();
            string maker = Util.S(Util.P(bb, "Manufacturer"));
            string board = (maker + " " + Util.S(Util.P(bb, "Product"))).Trim();
            if (board.Length > 0) Log.Dim("Материнская плата: " + board);
            string cpu = Util.S(Util.P(Util.Wmi("SELECT Manufacturer FROM Win32_Processor").FirstOrDefault(), "Manufacturer"));
            string profile = cpu.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0 ? "EXPO (или XMP)" : "XMP";
            string where;
            if (Regex.IsMatch(maker, "ASUS", RegexOptions.IgnoreCase)) where = "ASUS: F7 (Advanced Mode) → Ai Tweaker → Ai Overclock Tuner → " + profile + " I.";
            else if (Regex.IsMatch(maker, "Micro-Star|MSI", RegexOptions.IgnoreCase)) where = "MSI: на главном экране BIOS переключатель «XMP» / «EXPO» → Profile 1.";
            else if (Regex.IsMatch(maker, "Gigabyte", RegexOptions.IgnoreCase)) where = "Gigabyte: Tweaker → Extreme Memory Profile (" + profile + ") → Profile 1.";
            else if (Regex.IsMatch(maker, "ASRock", RegexOptions.IgnoreCase)) where = "ASRock: OC Tweaker → DRAM Configuration → Load XMP/EXPO Setting → Profile 1.";
            else where = "В BIOS найди пункт " + profile + " (обычно в разделе разгона / Tweaker / OC) и выбери Profile 1.";
            Log.Tip(where);
            Log.Tip("Сохрани настройки (обычно F10) и перезагрузись. Если компьютер не запустится — BIOS сам вернёт прежние настройки через 2–3 попытки.");
        }

        // ---------- проверка UEFI: умеет ли плата открываться в BIOS по запросу из Windows
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint GetFirmwareEnvironmentVariableExW(string name, string guid, byte[] buffer, uint size, out uint attributes);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValue(string system, string name, out long luid);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivilege newState, int len, IntPtr prev, IntPtr prevLen);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [StructLayout(LayoutKind.Sequential, Pack = 4)] struct TokenPrivilege { public int Count; public long Luid; public int Attr; }

        // true / false — поддерживает или нет; null — узнать не получилось
        static bool? BootToFirmwareSupported(out string why)
        {
            why = null;
            try
            {
                IntPtr token;
                if (OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008, out token))   // TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY
                {
                    long luid;
                    if (LookupPrivilegeValue(null, "SeSystemEnvironmentPrivilege", out luid))
                    {
                        var tp = new TokenPrivilege { Count = 1, Luid = luid, Attr = 2 };   // SE_PRIVILEGE_ENABLED
                        AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
                    }
                    CloseHandle(token);
                }
                var buf = new byte[8];
                uint attr;
                uint n = GetFirmwareEnvironmentVariableExW("OsIndicationsSupported", "{8BE4DF61-93CA-11D2-AA0D-00E098032B8C}", buf, (uint)buf.Length, out attr);
                if (n == 0) { why = "код " + Marshal.GetLastWin32Error(); return null; }
                return (buf[0] & 1) != 0;   // EFI_OS_INDICATIONS_BOOT_TO_FW_UI
            }
            catch (Exception ex) { why = ex.Message; return null; }
        }

        static int RunShutdown(string args, out string output)
        {
            // через cmd, чтобы поймать и текст ошибки (shutdown пишет его в поток ошибок)
            int code = Util.Run("cmd.exe", "/c shutdown.exe " + args + " 2>&1", out output);
            output = (output ?? "").Trim();
            return code;
        }

        // Перезагрузка сразу в настройки BIOS/UEFI (официальная команда Windows). true — запланирована.
        public static bool RebootToBios()
        {
            Log.Head("Перезагрузка в BIOS");
            if (!Util.IsAdmin()) { Log.Bad("Нужны права администратора: перезапусти программу и нажми «Да»."); return false; }

            string why;
            bool? supported = BootToFirmwareSupported(out why);
            if (supported == false)
            {
                Log.Warn("Материнская плата не поддерживает вход в BIOS по команде из Windows — это ограничение самой платы, не программы.");
                return false;
            }

            string o;
            int code = RunShutdown("/r /fw /t 5", out o);
            if (code == 0) { Log.Ok("Через 5 секунд компьютер перезагрузится прямо в BIOS."); return true; }
            Log.Bad("Windows не смог перезагрузить в BIOS: " + (o.Length > 0 ? o : "код " + code) + ".");
            if (supported == null && why != null) Log.Dim("Проверка поддержки в UEFI не удалась (" + why + ").");
            return false;
        }

        // Запасной путь: меню «Особые варианты загрузки» Windows
        public static void RebootToAdvancedStartup()
        {
            Log.Head("Перезагрузка в особые варианты загрузки");
            string o;
            int code = RunShutdown("/r /o /t 5", out o);
            if (code == 0)
            {
                Log.Ok("Через 5 секунд компьютер перезагрузится в синее меню Windows.");
                Log.Tip("Там: «Поиск и устранение неисправностей» → «Дополнительные параметры» → «Параметры встроенного ПО UEFI» → «Перезагрузить».");
                Log.Tip("Если такого пункта нет — выбери «Выключить» и при включении жми F2 или Del (у Acer обычно F2).");
            }
            else Log.Bad("Не получилось: " + (o.Length > 0 ? o : "код " + code) + ". Перезагрузись сам и при включении жми F2 или Del.");
        }
    }
}
