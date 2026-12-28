using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace VrOptimizer
{
    // Температура процессора через драйвер PawnIO (его ставит пользователь, нужны права администратора). Только чтение:
    //  • Intel — регистры 0x1A2 (TjMax) и 0x1B1 (температура пакета процессора);
    //  • AMD на ядрах Zen (Ryzen, Threadripper, новые Athlon) — датчик процессора 0x59800, как в ядре Linux (драйвер k10temp).
    // Для каждого — свой модуль драйвера, он лежит в папке pawnio рядом с программой. Если драйвера или модуля нет — возвращаем NaN.
    static class PawnIoCpu
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetDllDirectory(string path);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_open(out IntPtr handle);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_load(IntPtr handle, byte[] blob, UIntPtr size);
        [DllImport("PawnIOLib.dll", CharSet = CharSet.Ansi)] static extern int pawnio_execute(IntPtr handle, string name, ulong[] inp, UIntPtr inSize, ulong[] outp, UIntPtr outSize, out UIntPtr returnSize);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_close(IntPtr handle);

        // Модуль драйвера, вшитый в программу (папка src\pawnio), и его SHA-256. Чужой файл с таким именем драйверу не отдаём
        public sealed class Module
        {
            public readonly string Name, Sha256;
            public Module(string name, string sha256) { Name = name; Sha256 = sha256; }
        }

        // Оба — из PawnIO.Modules 0.2.12
        public static readonly Module Intel = new Module("IntelMSR.bin", "30A5A302283DE1E080DFEE99E686ECA91D7E53E911095CB91A320FB961F1CE12"),
                                      Amd = new Module("AMDFamily17.bin", "DAE74615761B78BDF064DFB3E136252DDCC6FC727D88F14738D0E5800D427A91");
        static readonly Module mine = Find();     // null — у этого процессора температуру не прочитать

        const uint MsrTjMax = 0x1A2, MsrPackageStatus = 0x1B1, AmdSensor = 0x59800;
        const int Keep = 5;                       // среднее по последним замерам: соседние отличаются на ±5 °C
        static readonly Queue<double> recent = new Queue<double>();
        static IntPtr handle = IntPtr.Zero;
        static DateTime nextTry = DateTime.MinValue;
        static Mutex pci;

        // Почему температуры нет — показываем в «Датчиках» (текст на русском, переводится в окне). null — всё работает.
        public static string Reason = "не установлен драйвер PawnIO";

        static string ModulePath { get { return Path.Combine(Updater.Dir, "pawnio", mine.Name); } }
        public static string LibraryDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO"); } }

        // ---------- какой процессор
        public static bool Supported { get { return mine != null; } }

        static Module Find()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                    return ModuleFor(k.GetValue("VendorIdentifier") as string, k.GetValue("Identifier") as string);
            }
            catch { return null; }
        }

        // Windows описывает процессор так: «GenuineIntel» и «Intel64 Family 6 Model 198 Stepping 2», «AuthenticAMD» и «AMD64 Family 25 Model 33 Stepping 2».
        // Модуль для AMD знает семейства 17h–1Ah (23–26): это все процессоры на ядрах Zen
        public static Module ModuleFor(string vendor, string id)
        {
            if (vendor == "GenuineIntel") return Intel;
            var m = Regex.Match(id ?? "", @"Family (\d{1,3})\b");
            int family = m.Success ? int.Parse(m.Groups[1].Value) : 0;
            return vendor == "AuthenticAMD" && family >= 0x17 && family <= 0x1A ? Amd : null;
        }

        // ---------- перевод в градусы
        // Intel: TjMax (биты 23–16) минус показание пакета (биты 22–16); бит 31 — показание верное
        public static bool DecodeIntel(ulong tjMsr, ulong pkgMsr, out double temp)
        {
            temp = double.NaN;
            int tj = (int)((tjMsr >> 16) & 0xFF);
            bool valid = ((pkgMsr >> 31) & 1) == 1;
            int readout = (int)((pkgMsr >> 16) & 0x7F);
            if (!valid || tj < 60 || tj > 120) return false;
            temp = tj - readout;
            return temp > 0 && temp < 125;
        }

        // Эти процессоры нарочно показывают больше, чем есть, чтобы кулер крутился быстрее. На сколько — из ядра Linux (k10temp)
        static readonly Dictionary<string, int> Higher = new Dictionary<string, int>
        {
            { "Ryzen 5 1600X", 20 }, { "Ryzen 7 1700X", 20 }, { "Ryzen 7 1800X", 20 }, { "Ryzen 7 2700X", 10 }, { "Ryzen Threadripper 19", 27 }, { "Ryzen Threadripper 29", 27 }
        };

        // AMD: биты 31–21 — температура, шаг 0,125 °C; если стоит бит 19 или оба бита 17–16, шкала начинается с −49 °C
        public static bool DecodeAmd(uint value, string cpu, out double temp)
        {
            temp = (value >> 21) * 0.125;
            if ((value & 0x80000) != 0 || (value & 0x30000) == 0x30000) temp -= 49;
            foreach (var h in Higher) if ((cpu ?? "").Contains(h.Key)) temp -= h.Value;
            return temp > 0 && temp < 125;
        }

        // ---------- чтение
        // Температура процессора сейчас (среднее за последние замеры) или NaN, если прочитать нельзя
        public static double Sample()
        {
            if (handle == IntPtr.Zero && !Open()) return double.NaN;
            try
            {
                double t;
                if (mine == Amd ? ReadAmd(out t) : ReadIntel(out t))
                {
                    recent.Enqueue(t);
                    while (recent.Count > Keep) recent.Dequeue();
                }
                else recent.Clear();   // драйвер перестал отвечать — не показываем старые значения
            }
            catch { recent.Clear(); }
            return Averaged();
        }

        static double Averaged()
        {
            if (recent.Count == 0) return double.NaN;
            double sum = 0;
            foreach (double v in recent) sum += v;
            return sum / recent.Count;
        }

        static bool ReadIntel(out double temp)
        {
            ulong tj = Execute("ioctl_read_msr", MsrTjMax), pkg = Execute("ioctl_read_msr", MsrPackageStatus);
            temp = double.NaN;
            return tj != ulong.MaxValue && pkg != ulong.MaxValue && DecodeIntel(tj, pkg, out temp);
        }

        // Вопрос датчику и его ответ идут через одну пару регистров, общую для всех программ. Поэтому автор модуля просит сначала взять
        // общий замок Access_PCI: иначе две программы мониторинга перепутали бы ответы друг друга
        static bool ReadAmd(out double temp)
        {
            temp = double.NaN;
            if (pci == null) pci = OpenPci();
            bool ours;
            try { ours = pci.WaitOne(200); } catch (AbandonedMutexException) { ours = true; }   // прежний хозяин закрылся, не отпустив замок
            if (!ours) return false;
            ulong v;
            try { v = Execute("ioctl_read_smn", AmdSensor); } finally { pci.ReleaseMutex(); }
            return v <= uint.MaxValue && DecodeAmd((uint)v, CpuInfo.Name, out temp);
        }

        // Замок открыт для всех: программа работает с правами администратора, а остальные могут быть и без них
        static Mutex OpenPci()
        {
            const string name = @"Global\Access_PCI";
            var everyone = new MutexSecurity();
            everyone.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), MutexRights.FullControl, AccessControlType.Allow));
            bool created;
            try { return new Mutex(false, name, out created, everyone); }
            catch (UnauthorizedAccessException) { return Mutex.OpenExisting(name); }
        }

        static ulong Execute(string what, uint address)
        {
            var inp = new ulong[] { address };
            var outp = new ulong[1];
            UIntPtr ret;
            int rc = pawnio_execute(handle, what, inp, (UIntPtr)1u, outp, (UIntPtr)1u, out ret);
            return rc == 0 ? outp[0] : ulong.MaxValue;
        }

        // ---------- драйвер и модуль
        public static byte[] Embedded(Module m)
        {
            using (var s = typeof(PawnIoCpu).Assembly.GetManifestResourceStream(m.Name))
            {
                if (s == null) return null;
                using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
            }
        }

        // Тот ли это модуль, чей SHA-256 закреплён выше
        public static bool Genuine(Module m, byte[] data)
        {
            if (data == null) return false;
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return string.Equals(BitConverter.ToString(sha.ComputeHash(data)).Replace("-", ""), m.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        // Лицензия модулей (LGPL 2.1) с указанием, откуда они; null — программа собрана без модулей
        public static string License()
        {
            using (var s = typeof(PawnIoCpu).Assembly.GetManifestResourceStream("PawnIO-COPYING.txt"))
            {
                if (s == null) return null;
                using (var r = new StreamReader(s, System.Text.Encoding.UTF8))
                    return Intel.Name + " and " + Amd.Name + " are modules of PawnIO.Modules 0.2.12 by namazso.\r\n" +
                           "Source code: https://github.com/namazso/PawnIO.Modules/tree/0.2.12\r\n" +
                           "License: GNU Lesser General Public License 2.1, full text below.\r\n\r\n" + r.ReadToEnd();
            }
        }

        // Кладёт вшитый модуль и его лицензию в папку pawnio, если там нет нужного файла (программа в это время работает с правами администратора)
        static void EnsureModule()
        {
            try
            {
                byte[] own = Embedded(mine);
                if (!Genuine(mine, own)) return;
                string dir = Path.GetDirectoryName(ModulePath), copying = Path.Combine(dir, "COPYING.txt"), license = License();
                Directory.CreateDirectory(dir);
                if (license != null && (!File.Exists(copying) || File.ReadAllText(copying) != license)) File.WriteAllText(copying, license, new System.Text.UTF8Encoding(false));
                if (File.Exists(ModulePath) && Genuine(mine, File.ReadAllBytes(ModulePath))) return;
                File.WriteAllBytes(ModulePath, own);
            }
            catch { }
        }

        // Чего не хватает, чтобы читать температуру (null — всё на месте). Только смотрит, драйвер не трогает
        public static string Missing()
        {
            if (!Supported) return "этот процессор не поддерживается";
            if (!DriverInstalled) return "не установлен драйвер PawnIO";
            if (!Util.IsAdmin()) return "нужны права администратора";
            // Программа с правами администратора не берёт модуль из папки, куда может писать любая программа
            if (Install.UsersCanWrite(Updater.Dir)) return "программа в папке, куда пишут все";
            return null;
        }

        public static bool DriverInstalled { get { return File.Exists(Path.Combine(LibraryDir, "PawnIOLib.dll")); } }

        // Открыть драйвер и загрузить модуль. Не чаще раза в 30 секунд, чтобы не дёргать систему на каждом замере.
        static bool Open()
        {
            if (DateTime.Now < nextTry) return false;
            nextTry = DateTime.Now.AddSeconds(30);
            string missing = Missing();
            if (missing != null) { Reason = missing; return false; }
            EnsureModule();   // старый или отсутствующий модуль заменяем своим, проверенным
            if (!File.Exists(ModulePath)) { Reason = "нет модуля драйвера в папке pawnio"; return false; }
            try
            {
                byte[] blob = File.ReadAllBytes(ModulePath);
                if (!Genuine(mine, blob)) { Reason = "модуль не прошёл проверку"; return false; }
                SetDllDirectory(LibraryDir);
                IntPtr h;
                if (pawnio_open(out h) != 0) { Reason = "драйвер PawnIO не отвечает"; return false; }
                if (pawnio_load(h, blob, (UIntPtr)(uint)blob.Length) != 0) { pawnio_close(h); Reason = "драйвер PawnIO не отвечает"; return false; }
                handle = h;
                Reason = null;
                return true;
            }
            catch { Reason = "драйвер PawnIO не отвечает"; return false; }
            finally { SetDllDirectory(null); }
        }
    }
}
