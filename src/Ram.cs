using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace VrOptimizer
{
    // Оперативная память: текущая и заявленная частота, XMP/EXPO.
    // Частоту памяти выставляет BIOS при включении компьютера — из Windows её поменять нельзя.
    static class Ram
    {
        class Module { public string Maker, Part, Slot; public double GB; public long Speed, Configured, Rated; public int Type; }

        // Заявленная частота по маркировке модуля (Corsair …5600C36, G.Skill F5-6000J…, Kingston KF560C…)
        static long RatedFromPart(string part)
        {
            part = (part ?? "").Trim().ToUpperInvariant();
            var m = Regex.Match(part, @"^KF[45]?(\d{2})C");
            if (m.Success) return long.Parse(m.Groups[1].Value) * 100;
            foreach (Match x in Regex.Matches(part, @"(?<!\d)(\d{4})(?!\d)"))
            {
                long v = long.Parse(x.Groups[1].Value);
                if (v >= 2133 && v <= 10000) return v;
            }
            return 0;
        }

        static string TypeName(int t)
        {
            switch (t) { case 34: return "DDR5"; case 26: return "DDR4"; case 24: return "DDR3"; default: return ""; }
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

            long cur = mods.Min(x => x.Configured), rated = mods.Max(x => x.Rated);
            if (mods.Count == 1) Log.Warn("Стоит одна планка — память работает в одноканальном режиме. Вторая такая же планка заметно ускорит игры.");
            else if (mods.Count % 2 == 0) Log.Ok("Планки стоят парами — двухканальный режим.");

            if (rated > cur + 100)
            {
                Log.Warn(string.Format("Память работает на {0} МГц, а может на {1} МГц. Похоже, профиль XMP/EXPO в BIOS выключен.", cur, rated));
                Log.Tip("Это бесплатная скорость: включи профиль в BIOS — программа может перезагрузить компьютер сразу в BIOS (кнопка «Перезагрузить в BIOS»).");
            }
            else Log.Ok(string.Format("Память работает на своей заявленной частоте ({0} МГц).", cur));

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

        // Перезагрузка сразу в настройки BIOS/UEFI (официальная команда Windows)
        public static void RebootToBios()
        {
            Log.Head("Перезагрузка в BIOS");
            string o;
            int code = Util.Run("shutdown.exe", "/r /fw /t 5", out o);
            if (code == 0) Log.Ok("Через 5 секунд компьютер перезагрузится прямо в BIOS.");
            else if (!Util.IsAdmin()) Log.Bad("Нужны права администратора: перезапусти программу и нажми «Да».");
            else Log.Bad("Windows не смог перезагрузить в BIOS (возможно, старый режим загрузки без UEFI). Перезагрузись и нажми Del или F2 при включении.");
        }
    }
}
