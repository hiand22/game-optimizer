using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace VrOptimizer
{
    // Температура процессора Intel через драйвер PawnIO (его ставит пользователь, нужны права администратора).
    // Читаем только два регистра: 0x1A2 (TjMax) и 0x1B1 (температура пакета процессора). Ничего не записываем.
    // Модуль IntelMSR.bin ищется в папке pawnio рядом с программой. Если драйвера или модуля нет — возвращаем NaN.
    static class PawnIoCpu
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetDllDirectory(string path);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_open(out IntPtr handle);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_load(IntPtr handle, byte[] blob, UIntPtr size);
        [DllImport("PawnIOLib.dll", CharSet = CharSet.Ansi)] static extern int pawnio_execute(IntPtr handle, string name, ulong[] inp, UIntPtr inSize, ulong[] outp, UIntPtr outSize, out UIntPtr returnSize);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_close(IntPtr handle);

        const uint MsrTjMax = 0x1A2, MsrPackageStatus = 0x1B1;
        const int Keep = 5;                       // среднее по последним замерам: соседние отличаются на ±5 °C
        static readonly Queue<double> recent = new Queue<double>();
        static IntPtr handle = IntPtr.Zero;
        static DateTime nextTry = DateTime.MinValue;

        public static string ModulePath { get { return Path.Combine(Updater.Dir, "pawnio", "IntelMSR.bin"); } }
        public static string LibraryDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO"); } }

        // Перевод двух регистров в градусы: TjMax (биты 23–16) минус показание пакета (биты 22–16); бит 31 — показание верное
        public static bool Decode(ulong tjMsr, ulong pkgMsr, out double temp)
        {
            temp = double.NaN;
            int tj = (int)((tjMsr >> 16) & 0xFF);
            bool valid = ((pkgMsr >> 31) & 1) == 1;
            int readout = (int)((pkgMsr >> 16) & 0x7F);
            if (!valid || tj < 60 || tj > 120) return false;
            temp = tj - readout;
            return temp > 0 && temp < 125;
        }

        // Текущая температура пакета процессора (среднее за последние замеры) или NaN, если прочитать нельзя
        public static double Sample()
        {
            if (handle == IntPtr.Zero && !Open()) return double.NaN;
            try
            {
                ulong tj = Read(MsrTjMax), pkg = Read(MsrPackageStatus);
                double t;
                if (tj != ulong.MaxValue && pkg != ulong.MaxValue && Decode(tj, pkg, out t))
                {
                    recent.Enqueue(t);
                    while (recent.Count > Keep) recent.Dequeue();
                }
                else recent.Clear();   // драйвер перестал отвечать — не показываем старые значения
            }
            catch { }
            return Averaged();
        }

        static double Averaged()
        {
            if (recent.Count == 0) return double.NaN;
            double sum = 0;
            foreach (double v in recent) sum += v;
            return sum / recent.Count;
        }

        // Известный модуль IntelMSR.bin (SHA-256). Чужой файл с таким именем драйверу не отдаём.
        const string ModuleSha256 = "ED41A0D0DE082F4668A9CACCB9681EBBAD97A8ED3452C41918DDA1EB454B77A9";

        // Открыть драйвер и загрузить модуль. Не чаще раза в 30 секунд, чтобы не дёргать систему на каждом замере.
        static bool Open()
        {
            if (DateTime.Now < nextTry) return false;
            nextTry = DateTime.Now.AddSeconds(30);
            // Программа с правами администратора не должна брать модуль из папки, куда может писать любая программа
            if (!Util.IsAdmin() || Install.UsersCanWrite(Updater.Dir)) return false;
            if (!File.Exists(ModulePath) || !File.Exists(Path.Combine(LibraryDir, "PawnIOLib.dll"))) return false;
            if (CpuInfo.Name == null || CpuInfo.Name.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) < 0) return false;
            try
            {
                byte[] blob = File.ReadAllBytes(ModulePath);
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    if (!string.Equals(BitConverter.ToString(sha.ComputeHash(blob)).Replace("-", ""), ModuleSha256, StringComparison.OrdinalIgnoreCase)) return false;
                SetDllDirectory(LibraryDir);
                IntPtr h;
                if (pawnio_open(out h) != 0) return false;
                if (pawnio_load(h, blob, (UIntPtr)(uint)blob.Length) != 0) { pawnio_close(h); return false; }
                handle = h;
                return true;
            }
            catch { return false; }
            finally { SetDllDirectory(null); }
        }

        static ulong Read(uint msr)
        {
            var inp = new ulong[] { msr };
            var outp = new ulong[1];
            UIntPtr ret;
            int rc = pawnio_execute(handle, "ioctl_read_msr", inp, (UIntPtr)1u, outp, (UIntPtr)1u, out ret);
            return rc == 0 ? outp[0] : ulong.MaxValue;
        }
    }
}
