using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace VrOptimizer
{
    // «Оптимизация для игр в оконном режиме» Windows 11 («Параметры» → «Система» → «Дисплей» → «Графика»): игры на DirectX 10 и 11
    // в окне и в окне без рамки выводят кадр напрямую, и задержка меньше. Полный экран и DirectX 12 это не меняет.
    // Windows хранит переключатель в одной строке с другими: «VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;»,
    // поэтому меняем и возвращаем только свою часть этой строки.
    static class WindowedGames
    {
        public const string Group = "windowed", ValueName = "DirectXUserGlobalSettings";
        const string Own = "SwapEffectUpgradeEnable", AutoHdr = "AutoHDREnable";
        public static string KeyPath = Info.GpuPrefKey;   // самопроверка подставляет свой раздел

        // Переключатель появился в Windows 11 22H2
        public static bool Supported { get { return Environment.OSVersion.Version.Build >= 22621; } }

        static string Now { get { return Reg.Get(KeyPath, ValueName) as string; } }
        public static bool On { get { return Part(Now, Own) == "1"; } }
        // null — ни человек, ни программа не выбирали: на одних компьютерах Windows держит её включённой, на других — нет
        public static bool? Chosen { get { string v = Part(Now, Own); return v == null ? (bool?)null : v == "1"; } }

        public static List<KeyValuePair<string, string>> Split(string all)
        {
            var res = new List<KeyValuePair<string, string>>();
            foreach (var s in (all ?? "").Split(';'))
            {
                int i = s.IndexOf('=');
                if (i > 0) res.Add(new KeyValuePair<string, string>(s.Substring(0, i).Trim(), s.Substring(i + 1).Trim()));
            }
            return res;
        }

        public static string Part(string all, string key)
        {
            foreach (var p in Split(all)) if (p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) return p.Value;
            return null;
        }

        // value == null — убрать эту часть; остальные части и их порядок не меняются
        public static string With(string all, string key, string value)
        {
            var parts = Split(all);
            int at = parts.FindIndex(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (at >= 0 && value == null) parts.RemoveAt(at);
            else if (at >= 0) parts[at] = new KeyValuePair<string, string>(parts[at].Key, value);
            else if (value != null) parts.Add(new KeyValuePair<string, string>(key, value));
            return string.Concat(parts.Select(p => p.Key + "=" + p.Value + ";"));
        }

        public static void Enable(Backup b)
        {
            b.SetReg(KeyPath, ValueName, With(Now, Own, "1"), RegistryValueKind.String, Group, "");
        }

        public static bool IsOwn(string path, string name)
        {
            return name == ValueName && (path ?? "").TrimEnd('\\').Equals(KeyPath, StringComparison.OrdinalIgnoreCase);
        }

        // Файл с копией доступен обычным программам: возвращаем только строку такого же вида
        public static bool GoodValue(RegEntry e)
        {
            return !e.Existed || Regex.IsMatch(e.Value as string ?? "", @"^(\w+=\d+(;|$))*$");
        }

        // Вернуть как было — только свой переключатель: остальное человек мог поменять уже после программы
        public static void Restore(RegEntry e)
        {
            string now = Now;
            if (Part(now, AutoHdr) == "1") return;   // с Auto HDR Windows держит эту оптимизацию включённой сама
            string next = With(now, Own, e.Existed ? Part(e.Value as string, Own) : null);
            if (next.Length == 0 && !e.Existed) Reg.Delete(KeyPath, ValueName);
            else Reg.Set(KeyPath, ValueName, next, RegistryValueKind.String);
        }
    }

    // Видеокарта для одной программы — там же, «Параметры» → «Система» → «Дисплей» → «Графика». Windows держит её в одной строке с другими
    // настройками этой программы: «AutoHDREnable=1;GpuPreference=2;», «AppStatus=0;», поэтому меняем и возвращаем только свою часть.
    static class GpuChoice
    {
        const string Own = "GpuPreference", Fast = "2";   // 0 — решает Windows, 1 — экономия энергии, 2 — высокая производительность
        public static string KeyPath = Info.GpuPrefKey;   // самопроверка подставляет свой раздел

        static string Now(string exe) { return Reg.Get(KeyPath, exe) as string; }

        public static bool IsFast(string exe) { return WindowedGames.Part(Now(exe), Own) == Fast; }

        // Запускать программу на мощной видеокарте. Если так уже стоит — не трогаем: возвращать будет нечего
        public static bool UseFast(Backup b, string exe, string group)
        {
            if (!IsFast(exe)) b.SetReg(KeyPath, exe, WindowedGames.With(Now(exe), Own, Fast), RegistryValueKind.String, group, "");
            return IsFast(exe);
        }

        public static bool IsOwn(string path, string name)
        {
            return (name ?? "").EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && (path ?? "").TrimEnd('\\').Equals(KeyPath, StringComparison.OrdinalIgnoreCase);
        }

        // Файл с копией доступен обычным программам: возвращаем только строку вида «имя=значение;имя=значение;»
        public static bool GoodValue(RegEntry e)
        {
            return !e.Existed || Regex.IsMatch(e.Value as string ?? "", @"^(\w+=[\w&.:{}\-]*(;|$))*$");
        }

        // Вернуть как было: видеокарта — прежняя, остальные части — какие сейчас. Версии до 1.8.42 писали поверх всей строки,
        // поэтому части, которых сейчас нет, берутся из копии.
        public static void Restore(RegEntry e)
        {
            string old = e.Existed ? e.Value as string ?? "" : "", now = Now(e.Name);
            string next = old;
            foreach (var p in WindowedGames.Split(now))
                if (!p.Key.Equals(Own, StringComparison.OrdinalIgnoreCase)) next = WindowedGames.With(next, p.Key, p.Value);
            if (next.Length > 0 || e.Existed) Reg.Set(KeyPath, e.Name, next, RegistryValueKind.String);
            else Reg.Delete(KeyPath, e.Name);
        }
    }

    // «Целостность памяти» (HVCI) — защита Windows от вредоносных драйверов. Программа её только показывает, а не выключает.
    static class MemoryIntegrity
    {
        public static bool Running()
        {
            foreach (var o in Util.Wmi(@"root\Microsoft\Windows\DeviceGuard", "SELECT SecurityServicesRunning FROM Win32_DeviceGuard"))
            {
                var on = Util.P(o, "SecurityServicesRunning") as System.Collections.IEnumerable;
                if (on != null && on.Cast<object>().Any(x => Util.L(x) == 2)) return true;
            }
            return false;
        }
    }

    // Монитор: разрешение, частота сейчас и наибольшая при этом разрешении
    class MonitorRate
    {
        public int Width, Height, Now, Max;

        // Заметно ниже возможного: 60 из 75, 60 из 165, 120 из 144. Разница в пару герц (143 и 144, 144 и 165) не в счёт
        public bool Low { get { return Max * 5 >= Now * 6; } }
    }
}
