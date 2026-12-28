using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace VrOptimizer
{
    // Очистка кэша шейдеров и временных файлов.
    // Кэш шейдеров — скомпилированные под видеокарту «кусочки» графики. После обновления драйвера или игры старый кэш
    // бывает причиной фризов и вылетов; игры и драйвер создадут его заново (первые минуты игры — возможны подгрузки).
    class CleanItem
    {
        public string Key, Title;
        public bool Recommended, OnlyOld;      // OnlyOld — только файлы старше 2 дней (временные файлы)
        public List<string> Dirs = new List<string>();
        public long Bytes;
        public int Files;
    }

    static class Cleanup
    {
        static string Local { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }
        static string LocalLow { get { return Path.Combine(Path.GetDirectoryName(Local) ?? "", "LocalLow"); } }

        public static List<CleanItem> Items()
        {
            string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var list = new List<CleanItem> {
                Item("nvidia", "Кэш шейдеров NVIDIA", true, false,
                    Path.Combine(Local, @"NVIDIA\DXCache"), Path.Combine(Local, @"NVIDIA\GLCache"),
                    Path.Combine(LocalLow, @"NVIDIA\PerDriverVersion\DXCache"), Path.Combine(LocalLow, @"NVIDIA\PerDriverVersion\GLCache"),
                    Path.Combine(Local, @"NVIDIA Corporation\NV_Cache"), Path.Combine(pd, @"NVIDIA Corporation\NV_Cache")),
                Item("amd", "Кэш шейдеров AMD", true, false,
                    Path.Combine(Local, @"AMD\DxCache"), Path.Combine(Local, @"AMD\DxcCache"), Path.Combine(Local, @"AMD\DX9Cache"),
                    Path.Combine(Local, @"AMD\GLCache"), Path.Combine(Local, @"AMD\VkCache"),
                    Path.Combine(LocalLow, @"AMD\DxCache"), Path.Combine(LocalLow, @"AMD\DxcCache"), Path.Combine(LocalLow, @"AMD\VkCache")),
                Item("intel", "Кэш шейдеров Intel", true, false,
                    Path.Combine(LocalLow, @"Intel\ShaderCache"), Path.Combine(Local, @"Intel\ShaderCache")),
                Item("d3d", "Кэш шейдеров DirectX (Windows)", true, false, Path.Combine(Local, "D3DSCache")),
                Item("steam", "Кэш шейдеров Steam (для каждой игры; Steam скачает его заново)", false, false, SteamShaderCaches().ToArray()),
                Item("temp", "Временные файлы старше 2 дней", true, true,
                    Path.GetTempPath(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"))
            };
            foreach (var it in list) Measure(it);
            return list.Where(it => it.Bytes > 0).ToList();
        }

        static CleanItem Item(string key, string title, bool rec, bool onlyOld, params string[] dirs)
        {
            var it = new CleanItem { Key = key, Title = title, Recommended = rec, OnlyOld = onlyOld };
            foreach (var d in dirs.Where(d => !string.IsNullOrEmpty(d)).Select(d => d.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase))
                if (Directory.Exists(d) && SafeRoot(d)) it.Dirs.Add(d);
            return it;
        }

        static IEnumerable<string> SteamShaderCaches()
        {
            string steam = Vr.SteamPath();
            if (steam == null) yield break;
            foreach (var lib in Vr.SteamLibraries(steam))
                yield return Path.Combine(lib, @"steamapps\shadercache");
        }

        // Папка не подменена ссылкой: ни она, ни папки над ней (до корня диска) не должны быть ссылками на другое место.
        // Программа работает с правами администратора — иначе подставная ссылка увела бы удаление в системные файлы.
        public static bool SafeRoot(string dir)
        {
            try
            {
                var di = new DirectoryInfo(Path.GetFullPath(dir));
                for (var d = di; d != null && d.Parent != null; d = d.Parent)
                    if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        // %TEMP% и профиль иногда лежат на другом диске через ссылку, которую сделал сам человек, — такую не трогаем вовсе
                        return false;
                    }
                return true;
            }
            catch { return false; }
        }

        // Не трогаем то, что появилось недавно. Одной даты изменения мало: распакованный файл хранит дату из архива, ей может быть много
        // лет, а установщику он нужен прямо сейчас
        internal static bool Old(FileSystemInfo f, bool onlyOld)
        {
            var edge = DateTime.Now.AddDays(-2);
            return !onlyOld || (f.LastWriteTime < edge && f.CreationTime < edge);
        }

        // Обход без перехода по ссылкам (папкам-ссылкам и «точкам соединения»)
        static IEnumerable<FileInfo> Files(string root)
        {
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(root));
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                FileSystemInfo[] entries;
                try { entries = d.GetFileSystemInfos(); } catch { continue; }
                foreach (var e in entries)
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    var sub = e as DirectoryInfo;
                    if (sub != null) stack.Push(sub);
                    else yield return (FileInfo)e;
                }
            }
        }

        static void Measure(CleanItem it)
        {
            it.Bytes = 0; it.Files = 0;
            foreach (var d in it.Dirs)
                foreach (var f in Files(d))
                {
                    try { if (!Old(f, it.OnlyOld)) continue; it.Bytes += f.Length; it.Files++; } catch { }
                }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder path, uint size, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle h, int infoClass, ref byte deleteFile, uint size);

        const uint DELETE = 0x00010000, READ_ATTR = 0x80, SHARE_ALL = 7, OPEN_EXISTING = 3, OPEN_REPARSE = 0x00200000, BACKUP = 0x02000000;

        static string FinalPath(SafeFileHandle h)
        {
            var sb = new StringBuilder(1024);
            uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            return n > 0 && n < sb.Capacity ? sb.ToString() : null;
        }

        // Настоящий путь папки (ссылки раскрыты) — с ним сверяем каждый удаляемый файл
        public static string RealDir(string dir)
        {
            using (var h = CreateFileW(dir, READ_ATTR, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, BACKUP, IntPtr.Zero))
                return h.IsInvalid ? null : FinalPath(h);
        }

        // Удаление через открытый файл: сначала открываем (саму ссылку, не то, куда она ведёт), проверяем, что файл
        // действительно лежит внутри папки кэша, и удаляем именно его. Если папку подменили ссылкой прямо во время
        // очистки — настоящий путь окажется другим, и файл не тронем.
        static bool DeleteInside(string file, string realRoot)
        {
            using (var h = CreateFileW(file, DELETE | READ_ATTR, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, OPEN_REPARSE, IntPtr.Zero))
            {
                if (h.IsInvalid) return false;
                string real = FinalPath(h);
                if (real == null || !real.StartsWith(realRoot.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return false;
                byte yes = 1;
                return SetFileInformationByHandle(h, 4, ref yes, 1);   // FileDispositionInfo: удалить при закрытии
            }
        }

        // Удаляет файлы (занятые — пропускает) и пустые вложенные папки; саму папку кэша оставляет
        public static long Clean(CleanItem it, out int failed)
        {
            long freed = 0; failed = 0;
            foreach (var root in it.Dirs)
            {
                if (!SafeRoot(root)) continue;
                string realRoot = RealDir(root);
                if (realRoot == null) continue;
                var fresh = it.OnlyOld ? FreshDirs(new DirectoryInfo(root)) : null;   // до удаления файлов: после него дата папки — «только что»
                foreach (var f in Files(root).ToList())
                {
                    try
                    {
                        if (!Old(f, it.OnlyOld)) continue;
                        long len = f.Length;
                        if (DeleteInside(f.FullName, realRoot)) freed += len; else failed++;
                    }
                    catch { failed++; }
                }
                RemoveEmptyDirs(new DirectoryInfo(root), true, fresh);
            }
            return freed;
        }

        // Папки, которыми пользовались за последние 2 дня: установщик или игра могли создать пустую и ещё не успеть положить в неё файлы
        static HashSet<string> FreshDirs(DirectoryInfo root)
        {
            var fresh = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<DirectoryInfo>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                DirectoryInfo[] subs;
                try { subs = stack.Pop().GetDirectories(); } catch { continue; }
                foreach (var s in subs)
                {
                    if ((s.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (!Old(s, true)) fresh.Add(s.FullName);
                    stack.Push(s);
                }
            }
            return fresh;
        }

        // fresh — какие папки оставить, даже если они пустые; null — убираем любые
        static void RemoveEmptyDirs(DirectoryInfo d, bool isRoot, HashSet<string> fresh)
        {
            DirectoryInfo[] subs;
            try { subs = d.GetDirectories(); } catch { return; }
            foreach (var s in subs)
            {
                if ((s.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                RemoveEmptyDirs(s, false, fresh);
            }
            if (isRoot || (fresh != null && (fresh.Contains(d.FullName) || d.CreationTime > DateTime.Now.AddDays(-2)))) return;
            try { if (!d.EnumerateFileSystemInfos().Any()) d.Delete(); } catch { }
        }

        public static void Run(List<CleanItem> chosen)
        {
            Log.Head("Очистка кэша шейдеров и временных файлов");
            if (Profiles.ActiveGameName != null || Vr.InVr())
                Log.Warn("Сейчас запущена игра или VR — их файлы заняты и останутся. Лучше чистить, когда игры закрыты.");
            long total = 0; int busy = 0;
            foreach (var it in chosen)
            {
                int failed;
                long freed = Clean(it, out failed);
                total += freed; busy += failed;
                Log.Ok(Lang.T(it.Title) + ": " + Lang.F("освобождено {0}", Lang.T(Util.FormatSize(freed / 1048576.0))) + (failed > 0 ? " · " + Lang.F("занято файлов: {0}", failed) : ""));
            }
            Log.Info(Lang.F("Всего освобождено: {0}.", Lang.T(Util.FormatSize(total / 1048576.0))));
            if (busy > 0) Log.Dim("Часть файлов сейчас используется (открытой игрой, драйвером или Windows) — они останутся, это нормально.");
            if (chosen.Any(c => c.Key != "temp"))
                Log.Tip("Первый запуск игр после очистки может быть чуть дольше, а в первые минуты возможны подгрузки — кэш создаётся заново. Потом станет как раньше или лучше.");
        }
    }
}
