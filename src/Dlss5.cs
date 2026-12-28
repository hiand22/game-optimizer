using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace VrOptimizer
{
    // Подпись файла (Authenticode). Проверяет сама Windows: файл подписан и после подписи не менялся
    static class FileSignature
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        class TrustFile
        {
            public uint Size = (uint)Marshal.SizeOf(typeof(TrustFile));
            [MarshalAs(UnmanagedType.LPWStr)] public string Path;
            public IntPtr Handle = IntPtr.Zero, KnownSubject = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        class TrustData
        {
            public uint Size = (uint)Marshal.SizeOf(typeof(TrustData));
            public IntPtr PolicyCallback = IntPtr.Zero, SipClient = IntPtr.Zero;
            public uint UiChoice = 2;        // без окон
            public uint Revocation = 0;
            public uint UnionChoice = 1;     // проверяем файл
            public IntPtr File = IntPtr.Zero;
            public uint StateAction = 1;     // проверить
            public IntPtr StateData = IntPtr.Zero, UrlReference = IntPtr.Zero;
            public uint ProvFlags = 0x1000;  // в интернет за списками отзыва не ходить
            public uint UiContext = 0;
            public IntPtr SignatureSettings = IntPtr.Zero;
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        static extern int WinVerifyTrust(IntPtr hwnd, [In] ref Guid action, [In, Out] TrustData data);

        // Кто подписал файл. null — подписи нет, она поддельная или файл после неё изменили
        public static string Signer(string path)
        {
            IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(TrustFile)));
            bool filled = false;
            try
            {
                Marshal.StructureToPtr(new TrustFile { Path = path }, pFile, false);
                filled = true;
                var data = new TrustData { File = pFile };
                var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
                int rc = WinVerifyTrust(new IntPtr(-1), ref action, data);
                data.StateAction = 2;   // освободить то, что Windows запомнила при проверке
                WinVerifyTrust(new IntPtr(-1), ref action, data);
                if (rc != 0) return null;
                return new X509Certificate2(X509Certificate.CreateFromSignedFile(path)).GetNameInfo(X509NameType.SimpleName, false);
            }
            catch { return null; }
            finally
            {
                if (filled) Marshal.DestroyStructure(pFile, typeof(TrustFile));
                Marshal.FreeHGlobal(pFile);
            }
        }
    }

    // Файл нейросети DLSS 5. Отдельно NVIDIA его не раздаёт: он лежит в папках игр с официальным DLSS 5 и в архивах модов.
    // Программа его не скачивает: ищет на этом компьютере и проверяет, чей он и для каких видеокарт.
    static class Dlss5Model
    {
        public const string FileName = "nvngx_dlssnr.dll";

        // Переделанные файлы для RTX 20, 30 и 40. Подписи NVIDIA у них нет, поэтому знаем их только по SHA-256
        static readonly Dictionary<string, int[]> Patched = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase) {
            { "E67DEE209320CDAFE0E93E45675D7AA34323A53ACC57A72B2E40A181581C989A", new[] { 2, 3, 4, 5 } },   // ShortFuse, из инструкции форка
            { "4B8D19BC3EFF58A084F5ECA7489C921501C203450169FB82FF4F649A4482BA05", new[] { 4 } }              // из архивов мода для RTX 40 (Nexus Mods)
        };

        public class Info
        {
            public bool Nvidia;                 // подпись NVIDIA настоящая
            public string Version = "", Sha256 = "";
            public int[] Gens;                  // для каких серий RTX: 2 — RTX 20 … 5 — RTX 50; null — файл незнакомый
            public bool Fits(int gen) { return Gens != null && Gens.Contains(gen); }
        }

        public static Info Check(string path)
        {
            var r = new Info { Version = VersionOf(path), Sha256 = ModFiles.Sha(path) };
            int[] gens;
            if (Patched.TryGetValue(r.Sha256, out gens)) { r.Gens = gens; return r; }
            string product = "";
            try { product = FileVersionInfo.GetVersionInfo(path).ProductName ?? ""; } catch { }
            r.Nvidia = product.IndexOf("DLSS", StringComparison.OrdinalIgnoreCase) >= 0 &&
                       string.Equals(FileSignature.Signer(path), "NVIDIA Corporation", StringComparison.OrdinalIgnoreCase);
            if (r.Nvidia) r.Gens = new[] { 5 };   // официально DLSS 5 работает только на RTX 50
            return r;
        }

        public static string VersionOf(string path)
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                return v.FileMajorPart == 0 ? "" : v.FileMajorPart + "." + v.FileMinorPart + "." + v.FileBuildPart + (v.FilePrivatePart > 0 ? "." + v.FilePrivatePart : "");
            }
            catch { return ""; }
        }

        // Где файл уже есть на этом компьютере
        public class Place
        {
            public string Path, Entry, Where;   // Entry — имя внутри zip-архива; null — обычный файл
            public long Size;
        }

        // Папка этой игры, другие игры, архивы модов в «Загрузках» (верхний уровень и только с похожим названием)
        public static List<Place> Find(string target, IEnumerable<GameInfo> games, string downloads)
        {
            var res = new List<Place>();
            if (target != null) AddFile(res, Path.Combine(target, FileName), Lang.T("в папке этой игры"));
            foreach (var g in games ?? new GameInfo[0])
            {
                try
                {
                    string dir = DlssModInstall.GameFolder(g);
                    if (dir == null || (target != null && ModFiles.Same(dir, target))) continue;
                    if (!AddFile(res, Path.Combine(dir, FileName), Lang.F("в игре «{0}»", g.Name)) && Dlss5List.Has(Dlss5List.BuiltIn, g.Name))
                    {
                        string deep = ModFiles.FindFile(g.Dir, FileName, 10);   // у официальных игр файл бывает глубже, в папке движка
                        if (deep != null) AddFile(res, deep, Lang.F("в игре «{0}»", g.Name));
                    }
                }
                catch { }
            }
            if (!string.IsNullOrEmpty(downloads) && Directory.Exists(downloads))
            {
                AddFile(res, Path.Combine(downloads, FileName), Lang.T("в «Загрузках»"));
                foreach (var zip in Directory.GetFiles(downloads, "*.zip"))
                    if (Regex.IsMatch(Path.GetFileName(zip), "dlss|optiscaler|renodx|nvngx", RegexOptions.IgnoreCase)) AddZip(res, zip);
            }
            return res;
        }

        static bool AddFile(List<Place> res, string path, string where)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length < 1024 * 1024 || res.Any(x => x.Entry == null && ModFiles.Same(x.Path, path))) return false;
            res.Add(new Place { Path = path, Where = where, Size = fi.Length });
            return true;
        }

        public static bool AddZip(List<Place> res, string zip)
        {
            try
            {
                using (var a = new ZipArchive(File.OpenRead(zip), ZipArchiveMode.Read))
                {
                    var e = a.Entries.FirstOrDefault(x => string.Equals(x.Name, FileName, StringComparison.OrdinalIgnoreCase));
                    if (e == null) return false;
                    res.Add(new Place { Path = zip, Entry = e.FullName, Size = e.Length, Where = Lang.F("в архиве «{0}»", Path.GetFileName(zip)) });
                    return true;
                }
            }
            catch { return false; }
        }

        // Подходящий файл для этой видеокарты. Архивы распаковываются во временную папку tempDir. rejected — что нашли, но не взяли, и почему
        public static string Pick(List<Place> places, int gen, string tempDir, Action<string> status, List<string> rejected, out Info info, out Place from)
        {
            info = null; from = null;
            // сначала обычные файлы, новее — раньше: в них видно версию без распаковки
            var order = places.Where(p => p.Entry == null).OrderByDescending(p => Ver(VersionOf(p.Path))).Concat(places.Where(p => p.Entry != null)).ToList();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in order)
            {
                if (status != null) status(Lang.F("Проверяю файл модели {0}…", p.Where));
                string path = p.Path;
                try
                {
                    if (p.Entry != null)
                    {
                        path = Path.Combine(tempDir, "model-" + seen.Count + ".dll");
                        ModFiles.ExtractOne(p.Path, p.Entry, path);
                    }
                    var i = Check(path);
                    bool again = !seen.Add(i.Sha256);
                    if (i.Fits(gen)) { info = i; from = p; return path; }
                    if (!again) rejected.Add(p.Where + " — " + WhyNot(i, gen));
                }
                catch (Exception ex) { rejected.Add(p.Where + " — " + ex.Message); }
                if (p.Entry != null) { try { File.Delete(path); } catch { } }
            }
            return null;
        }

        public static string WhyNot(Info i, int gen)
        {
            if (i.Gens == null) return Lang.T("файл незнакомый: подписи NVIDIA нет, такой ставить нельзя");
            if (i.Nvidia) return Lang.T("файл NVIDIA настоящий, но работает только на RTX 50");
            return gen < 2 ? Lang.T("файл не для твоей видеокарты") : Lang.F("файл не для RTX {0}0", gen);
        }

        static Version Ver(string s) { Version v; return Version.TryParse(s, out v) ? v : new Version(0, 0); }

        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        public static string DownloadsDir()
        {
            IntPtr p = IntPtr.Zero;
            try { return SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0 ? Marshal.PtrToStringUni(p) : null; }
            catch { return null; }
            finally { if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p); }
        }
    }

    // Античит в папке игры: за мод в такой игре могут забанить. Ищем по именам файлов и папок
    static class AntiCheat
    {
        static readonly string[][] Marks = {
            new[] { "easyanticheat", "Easy Anti-Cheat" }, new[] { "start_protected_game.exe", "Easy Anti-Cheat" },
            new[] { "battleye", "BattlEye" }, new[] { "beservice", "BattlEye" }, new[] { "beclient", "BattlEye" },
            new[] { "gameguard", "nProtect GameGuard" }, new[] { "anticheatexpert", "Anti-Cheat Expert" }, new[] { "ace-base", "Anti-Cheat Expert" },
            new[] { "eaanticheat", "EA AntiCheat" }, new[] { "xigncode", "XIGNCODE3" }, new[] { "equ8", "EQU8" }, new[] { "punkbuster", "PunkBuster" },
            new[] { "mhyprot", "HoYoverse" }, new[] { "hoyokprotect", "HoYoverse" }, new[] { "denuvo-anti-cheat", "Denuvo Anti-Cheat" }
        };
        // Сетевые игры, где защита не видна по файлам
        static readonly string[] Online = { "Counter-Strike", "Dota 2", "Team Fortress 2", "Overwatch", "Call of Duty", "VALORANT", "League of Legends", "Destiny 2" };

        public static string Find(GameInfo g)
        {
            if (Online.Any(o => (g.Name ?? "").IndexOf(o, StringComparison.OrdinalIgnoreCase) >= 0)) return Lang.T("защита сетевой игры");
            return FindIn(g.Dir);
        }

        // Верхние четыре уровня папки игры и не больше 4000 записей
        public static string FindIn(string gameDir)
        {
            if (string.IsNullOrEmpty(gameDir) || !Directory.Exists(gameDir)) return null;
            var queue = new Queue<KeyValuePair<string, int>>();
            queue.Enqueue(new KeyValuePair<string, int>(gameDir, 0));
            int seen = 0;
            while (queue.Count > 0 && seen < 4000)
            {
                var cur = queue.Dequeue();
                try
                {
                    foreach (var path in Directory.EnumerateFileSystemEntries(cur.Key))
                    {
                        seen++;
                        string name = Path.GetFileName(path).ToLowerInvariant();
                        var m = Marks.FirstOrDefault(x => name.StartsWith(x[0], StringComparison.Ordinal));
                        if (m != null) return m[1];
                        if (cur.Value < 3 && (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory)
                            queue.Enqueue(new KeyValuePair<string, int>(path, cur.Value + 1));
                    }
                }
                catch { }
            }
            return null;
        }
    }

    // Работа с файлами мода: хеш, копирование с проверкой, защита от выхода за папку игры
    static class ModFiles
    {
        public static string Sha(string path)
        {
            using (var sha = SHA256.Create())
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "");
        }

        public static bool Same(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        // Копирует и сверяет: на диске должно лежать ровно то, что копировали. Возвращает SHA-256
        public static string CopyChecked(string src, string dst)
        {
            string want;
            using (var sha = SHA256.Create())
            {
                using (var i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                using (var o = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    var buf = new byte[1 << 20];
                    int n;
                    while ((n = i.Read(buf, 0, buf.Length)) > 0) { o.Write(buf, 0, n); sha.TransformBlock(buf, 0, n, null, 0); }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                }
                want = BitConverter.ToString(sha.Hash).Replace("-", "");
            }
            if (Sha(dst) != want) throw new IOException(Lang.F("{0}: копия не совпала с оригиналом", Path.GetFileName(dst)));
            return want;
        }

        public static void ExtractOne(string zip, string entry, string dst)
        {
            using (var a = new ZipArchive(File.OpenRead(zip), ZipArchiveMode.Read))
            {
                var e = a.GetEntry(entry);
                if (e == null) throw new IOException(Lang.F("в архиве нет файла {0}", entry));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                using (var i = e.Open()) using (var o = File.Create(dst)) i.CopyTo(o, 1 << 20);
            }
        }

        // Путь остаётся внутри папки игры: без «..», дисков и потоков
        public static bool SafeRel(string dir, string rel)
        {
            if (string.IsNullOrEmpty(rel) || rel.IndexOf(':') >= 0) return false;
            try
            {
                string root = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
                return !Path.IsPathRooted(rel) && Path.GetFullPath(Path.Combine(root, rel)).StartsWith(root, StringComparison.OrdinalIgnoreCase) && !rel.Split('\\', '/').Contains("..");
            }
            catch { return false; }
        }

        // Программа бывает запущена с правами администратора: сквозь папку-ссылку писать нельзя, она может вести в системную папку
        public static bool ThroughLink(string dir, string rel)
        {
            string cur = Path.GetFullPath(dir).TrimEnd('\\');
            var parts = rel.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                cur = Path.Combine(cur, parts[i]);
                if (!File.Exists(cur) && !Directory.Exists(cur)) return false;
                if ((File.GetAttributes(cur) & FileAttributes.ReparsePoint) != 0) return true;
            }
            return false;
        }

        public static string FindFile(string root, string name, int depth)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return null;
            var queue = new Queue<KeyValuePair<string, int>>();
            queue.Enqueue(new KeyValuePair<string, int>(root, 0));
            var sw = Stopwatch.StartNew();
            while (queue.Count > 0 && sw.ElapsedMilliseconds < 6000)
            {
                var cur = queue.Dequeue();
                try
                {
                    string p = Path.Combine(cur.Key, name);
                    if (File.Exists(p)) return p;
                    if (cur.Value >= depth) continue;
                    foreach (var sub in Directory.EnumerateDirectories(cur.Key))
                        if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0) queue.Enqueue(new KeyValuePair<string, int>(sub, cur.Value + 1));
                }
                catch { }
            }
            return null;
        }

        // Можно ли писать в папку игры: пробуем, а не гадаем по правам
        public static bool CanWrite(string dir)
        {
            string probe = Path.Combine(dir, "go-write-test-" + Guid.NewGuid().ToString("N") + ".tmp");
            try { using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { } return true; }
            catch { return false; }
        }
    }

    // Один файл в записи об установке: что поставили (Sha) и куда убрали прежний (Bak). Sha == null — файл только убрали в сторону
    class ModFile { public string Rel, Sha, Bak; }

    // Запись об установке мода. Лежит в самой папке игры: по ней мод убирается полностью, даже если программу переустановили.
    // Действует только внутри своей папки, поэтому подменить её и навредить другой папке нельзя.
    class ModRecord
    {
        public const string FileName = "GameOptimizer-mod.json";
        public string Dir, Mod = "", Version = "", When = "";
        public List<ModFile> Files = new List<ModFile>();
        public List<string> Dirs = new List<string>();   // папки, которые создала установка

        public static ModRecord Load(string dir)
        {
            try
            {
                string path = Path.Combine(dir, FileName);
                if (!File.Exists(path) || new FileInfo(path).Length > 1024 * 1024) return null;
                var d = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
                if (d == null) return null;
                Func<IDictionary<string, object>, string, string> s = (o, k) => { object v; return o.TryGetValue(k, out v) ? v as string : null; };
                var r = new ModRecord { Dir = dir, Mod = s(d, "Mod") ?? "", Version = s(d, "Version") ?? "", When = s(d, "When") ?? "" };
                object arr;
                if (d.TryGetValue("Files", out arr) && arr is object[])
                    foreach (var o in (object[])arr)
                    {
                        var f = o as Dictionary<string, object>;
                        if (f == null) continue;
                        var m = new ModFile { Rel = s(f, "Rel"), Sha = s(f, "Sha"), Bak = s(f, "Bak") };
                        // имя копии — рядом с файлом и только наше: «файл.bak-дата»
                        if (!ModFiles.SafeRel(dir, m.Rel) || (m.Bak != null && !IsBackup(m.Rel, m.Bak))) continue;
                        r.Files.Add(m);
                    }
                if (d.TryGetValue("Dirs", out arr) && arr is object[])
                    foreach (var o in (object[])arr) if (ModFiles.SafeRel(dir, o as string)) r.Dirs.Add((string)o);
                return r.Files.Count > 0 ? r : null;
            }
            catch { return null; }
        }

        static bool IsBackup(string rel, string bak)
        {
            return Regex.IsMatch(bak, "^" + Regex.Escape(Path.GetFileName(rel)) + @"\.bak-\d{8}-\d{6}$", RegexOptions.IgnoreCase);
        }

        public void Save()
        {
            var d = new Dictionary<string, object> {
                { "About", "GameOptimizer: DLSS mod installed here. Remove it with the button in the app, this file tells it what to restore." },
                { "Mod", Mod }, { "Version", Version }, { "When", When },
                { "Files", Files.Select(f => (object)new Dictionary<string, object> { { "Rel", f.Rel }, { "Sha", f.Sha }, { "Bak", f.Bak } }).ToArray() },
                { "Dirs", Dirs.ToArray() }
            };
            Util.WriteAllTextSafe(Path.Combine(Dir, FileName), new JavaScriptSerializer().Serialize(d));
        }

        public void Delete() { File.Delete(Path.Combine(Dir, FileName)); }
    }

    // Установка и удаление мода. Установка — «всё или ничего»: при любой ошибке игра возвращается в прежнее состояние.
    static class ModInstaller
    {
        public const string Ini = "OptiScaler.ini";

        // files: путь внутри папки игры → откуда взять. aside: что убрать в сторону без замены
        public static bool Install(string dir, string mod, string version, IList<KeyValuePair<string, string>> files, IList<string> aside,
                                   Action<string, string> say, out string error)
        {
            error = null;
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            string stamp = FreeStamp(dir, files.Select(f => f.Key).Concat(aside ?? new string[0]));
            var old = ModRecord.Load(dir);
            if (old != null) stamp = FreeStamp(dir, files.Select(f => f.Key).Concat(aside ?? new string[0]).Concat(old.Files.Select(f => f.Rel)));
            var rec = new ModRecord { Dir = dir, Mod = mod, Version = version, When = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) };
            if (old != null) rec.Dirs.AddRange(old.Dirs);
            var undo = new Stack<Action>();
            var ours = new List<string>();   // прежние версии наших же файлов: когда всё получится, они не нужны
            try
            {
                if (!ModFiles.CanWrite(dir)) throw new IOException(Lang.T("Windows не даёт писать в папку игры. Запусти программу от имени администратора"));
                long need = files.Sum(f => new FileInfo(f.Value).Length) + 64L * 1024 * 1024;
                long free = new DriveInfo(Path.GetPathRoot(dir)).AvailableFreeSpace;
                if (free < need) throw new IOException(Lang.F("мало места на диске: нужно {0}, свободно {1}", Util.FormatSize(need / 1048576.0), Util.FormatSize(free / 1048576.0)));

                foreach (var f in files) Put(dir, f.Key, f.Value, stamp, old, rec, undo, ours, say);
                foreach (var rel in aside ?? new string[0])
                {
                    string path = Path.Combine(dir, rel);
                    if (rec.Files.Any(x => Eq(x.Rel, rel)) || !File.Exists(path) || !ModFiles.SafeRel(dir, rel) || ModFiles.ThroughLink(dir, rel)) continue;
                    string bak = path + ".bak-" + stamp;
                    File.Move(path, bak);
                    undo.Push(delegate { File.Move(bak, path); });
                    // файл убирали и раньше, а он появился снова: вернём самый первый, он и был в игре до мода
                    var before = old == null ? null : old.Files.FirstOrDefault(x => Eq(x.Rel, rel) && x.Bak != null);
                    rec.Files.Add(new ModFile { Rel = rel, Bak = before != null ? before.Bak : Path.GetFileName(bak) });
                    say(Lang.F("убрал в сторону: {0}", rel), "dim");
                }
                if (old != null) CarryOver(dir, stamp, old, rec, undo, ours, say);
                rec.Save();
            }
            catch (Exception ex)
            {
                error = ex is OperationCanceledException ? Lang.T("установка отменена") : ex.Message.TrimEnd('.');
                bool clean = true;
                while (undo.Count > 0) { try { undo.Pop()(); } catch (Exception ux) { clean = false; ErrorLog.Write("откат установки мода", ux); } }
                try { if (old != null) old.Save(); else if (File.Exists(Path.Combine(dir, ModRecord.FileName))) rec.Delete(); } catch { }
                error += ". " + (clean ? Lang.T("Всё вернул как было") : Lang.T("Часть файлов вернуть не вышло: рядом с ними лежат копии .bak"));
                return false;
            }
            foreach (var g in ours) { try { File.Delete(g); } catch { } }
            return true;
        }

        // Время для имён копий «файл.bak-дата». Если такая копия уже есть (две установки за одну секунду), берём следующую секунду
        static string FreeStamp(string dir, IEnumerable<string> rels)
        {
            var list = rels.ToList();
            for (var t = DateTime.Now; ; t = t.AddSeconds(1))
            {
                string stamp = t.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                if (!list.Any(r => ModFiles.SafeRel(dir, r) && File.Exists(Path.Combine(dir, r) + ".bak-" + stamp))) return stamp;
            }
        }

        static void Put(string dir, string rel, string src, string stamp, ModRecord old, ModRecord rec, Stack<Action> undo, List<string> ours, Action<string, string> say)
        {
            if (!ModFiles.SafeRel(dir, rel)) throw new IOException(Lang.F("{0}: путь ведёт за пределы папки игры", rel));
            if (ModFiles.ThroughLink(dir, rel)) throw new IOException(Lang.F("{0}: на этом месте ссылка на другую папку, писать туда нельзя", rel));
            MakeDirs(dir, Path.GetDirectoryName(rel), rec, undo);
            string dst = Path.Combine(dir, rel);
            var prev = old == null ? null : old.Files.FirstOrDefault(x => Eq(x.Rel, rel));
            string bak = prev == null ? null : prev.Bak;
            string moved = dst + ".bak-" + stamp;
            // откат записываем сразу после каждого действия: ошибка или «Отмена» возможны на любом шаге
            if (File.Exists(dst))
            {
                bool mine = prev != null && prev.Sha != null && ModFiles.Sha(dst) == prev.Sha;
                File.Move(dst, moved);
                undo.Push(delegate { File.Move(moved, dst); });
                if (mine) ours.Add(moved);
                else if (bak == null) bak = Path.GetFileName(moved);
                if (!mine) say(Lang.F("сохранил старый: {0} → {1}", rel, Path.GetFileName(moved)), "dim");
            }
            undo.Push(delegate { if (File.Exists(dst)) File.Delete(dst); });
            rec.Files.Add(new ModFile { Rel = rel, Sha = ModFiles.CopyChecked(src, dst), Bak = bak });
            say(Lang.F("скопировал: {0}", rel), "ok");
        }

        // Обновление мода: файлы прошлой установки, которых в новой нет
        static void CarryOver(string dir, string stamp, ModRecord old, ModRecord rec, Stack<Action> undo, List<string> ours, Action<string, string> say)
        {
            foreach (var f in old.Files)
            {
                if (rec.Files.Any(x => Eq(x.Rel, f.Rel))) continue;
                string path = Path.Combine(dir, f.Rel);
                bool unchanged = f.Sha != null && File.Exists(path) && !ModFiles.ThroughLink(dir, f.Rel) && ModFiles.Sha(path) == f.Sha;
                if (!unchanged || IsIni(f.Rel)) { rec.Files.Add(f); continue; }   // настройки и чужие правки не трогаем, но помним о них
                string moved = path + ".bak-" + stamp;
                File.Move(path, moved);
                undo.Push(delegate { File.Move(moved, path); });
                ours.Add(moved);
                string bak = f.Bak == null ? null : Path.Combine(Path.GetDirectoryName(path), f.Bak);
                if (bak != null && File.Exists(bak)) { File.Move(bak, path); undo.Push(delegate { File.Move(path, bak); }); }
                say(Lang.F("больше не нужен: {0}", f.Rel), "dim");
            }
        }

        static void MakeDirs(string dir, string relDir, ModRecord rec, Stack<Action> undo)
        {
            string cur = "";
            foreach (var part in (relDir ?? "").Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                cur = cur.Length == 0 ? part : cur + "\\" + part;
                string full = Path.Combine(dir, cur);
                if (Directory.Exists(full)) continue;
                Directory.CreateDirectory(full);
                undo.Push(delegate { Directory.Delete(full); });
                if (!rec.Dirs.Any(d => Eq(d, cur))) rec.Dirs.Add(cur);
            }
        }

        // Убрать мод: свои файлы удаляются, прежние возвращаются. Файл, который изменили после установки, остаётся. true — убралось всё
        public static bool Remove(string dir, Action<string, string> say)
        {
            var rec = ModRecord.Load(dir);
            if (rec == null) return false;
            var left = new List<ModFile>();
            foreach (var f in rec.Files)
            {
                string path = Path.Combine(dir, f.Rel);
                try
                {
                    if (ModFiles.ThroughLink(dir, f.Rel)) { left.Add(f); say(Lang.F("{0}: теперь это ссылка, не трогаю", f.Rel), "warn"); continue; }
                    if (f.Sha != null && File.Exists(path))
                    {
                        if (ModFiles.Sha(path) == f.Sha) { File.Delete(path); if (f.Bak == null) say(Lang.F("удалил: {0}", f.Rel), "ok"); }
                        else if (IsIni(f.Rel)) { say(Lang.F("оставил твои настройки мода: {0}", f.Rel), "dim"); continue; }
                        else { left.Add(f); say(Lang.F("{0}: файл изменили после установки, оставил его", f.Rel), "warn"); continue; }
                    }
                    string bak = f.Bak == null ? null : Path.Combine(Path.GetDirectoryName(path), f.Bak);
                    if (bak == null) continue;
                    if (!File.Exists(bak)) say(Lang.F("{0}: прежнего файла уже нет, вернуть нечего", f.Rel), "warn");
                    else if (!File.Exists(path)) { File.Move(bak, path); say(Lang.F("вернул прежний: {0}", f.Rel), "ok"); }
                }
                catch (Exception ex) { left.Add(f); say(Lang.F("ошибка: {0} — {1}", f.Rel, ex.Message), "bad"); }
            }
            foreach (var d in rec.Dirs.OrderByDescending(x => x.Length))
            {
                string full = Path.Combine(dir, d);
                try { if (Directory.Exists(full) && !ModFiles.ThroughLink(dir, d) && !Directory.EnumerateFileSystemEntries(full).Any()) Directory.Delete(full); } catch { }
            }
            rec.Files = left;
            try { if (left.Count == 0) rec.Delete(); else rec.Save(); } catch (Exception ex) { say(Lang.F("ошибка: {0} — {1}", ModRecord.FileName, ex.Message), "bad"); return false; }
            return left.Count == 0;
        }

        static bool Eq(string a, string b) { return string.Equals((a ?? "").Replace('/', '\\'), (b ?? "").Replace('/', '\\'), StringComparison.OrdinalIgnoreCase); }
        static bool IsIni(string rel) { return Eq(Path.GetFileName(rel), Ini); }
    }

    // Что говорит журнал мода (OptiScaler.log) о последнем запуске игры: работала ли нейросеть и что ей помешало
    class NrLog
    {
        public DateTime When;
        public int Samples;
        public double AvgMs;
        public string Error, Build = "";

        static readonly Regex Elapsed = new Regex(@"DLSS-NR elapsed:\s*([0-9.]+)\s*ms total", RegexOptions.CultureInvariant);
        static readonly Regex Failed = new Regex(@"\[E\].*?((?:DLSS-NR|NR compatibility)[^\r\n]*)", RegexOptions.CultureInvariant);
        static readonly Regex Loaded = new Regex(@"OptiScaler v\S+ \(([0-9a-f]{6,})\)", RegexOptions.CultureInvariant);

        public static NrLog Read(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length > 256L * 1024 * 1024) return null;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8)) return Parse(Lines(sr), fi.LastWriteTime);
            }
            catch { return null; }
        }

        static IEnumerable<string> Lines(StreamReader sr) { string l; while ((l = sr.ReadLine()) != null) yield return l; }

        public static NrLog Parse(IEnumerable<string> lines, DateTime when)
        {
            var r = new NrLog { When = when };
            double sum = 0;
            foreach (var l in lines)
            {
                if (l.IndexOf("NR", StringComparison.Ordinal) < 0 && l.IndexOf("OptiScaler v", StringComparison.Ordinal) < 0) continue;
                var m = Loaded.Match(l);
                if (m.Success) { r.Build = m.Groups[1].Value; r.Samples = 0; sum = 0; r.Error = null; continue; }   // новый запуск: прошлый не считаем
                m = Elapsed.Match(l);
                double ms;
                if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out ms)) { r.Samples++; sum += ms; continue; }
                m = Failed.Match(l);
                if (m.Success && r.Error == null) r.Error = m.Groups[1].Value.Trim();
            }
            if (r.Samples > 0) r.AvgMs = sum / r.Samples;
            return r;
        }
    }

    // Что сейчас стоит в папке игры
    class ModState
    {
        public string Dir;
        public List<string> OptiScaler = new List<string>();   // под какими именами стоит OptiScaler
        public string RenoDx, OtherDxgi;                       // аддон RenoDx; чужой dxgi.dll (ReShade и подобные)
        public bool Translation, Streamline, OldHelper, HasIni;
        public bool NrOn;                                      // в OptiScaler.ini включён DLSS 5
        public string Model;                                   // путь к файлу модели или null
        public ModRecord Record;
        public NrLog Log;

        // Имена, под которыми игра загружает OptiScaler
        static readonly string[] ProxyNames = { "dxgi.dll", "winmm.dll", "version.dll", "dbghelp.dll", "d3d12.dll", "wininet.dll", "winhttp.dll", "nvngx.dll", "OptiScaler.dll", "OptiScaler.asi" };

        public static ModState Read(string dir)
        {
            var s = new ModState { Dir = dir };
            foreach (var n in ProxyNames)
            {
                string p = Path.Combine(dir, n);
                if (!File.Exists(p)) continue;
                string product = "";
                try { product = (FileVersionInfo.GetVersionInfo(p).ProductName ?? "").Trim(); } catch { }
                if (product.Equals("OptiScaler", StringComparison.OrdinalIgnoreCase)) s.OptiScaler.Add(n);
                else if (n == "dxgi.dll") s.OtherDxgi = product.Length > 0 ? product : "dxgi.dll";
            }
            try { s.RenoDx = Directory.GetFiles(dir, "renodx*.addon*").Select(Path.GetFileName).FirstOrDefault(); } catch { }
            string model = Path.Combine(dir, Dlss5Model.FileName);
            if (File.Exists(model)) s.Model = model;
            s.Translation = File.Exists(Path.Combine(dir, "menu-strings.csv"));
            s.Streamline = File.Exists(Path.Combine(dir, "streamline", "sl.interposer.dll"));
            s.OldHelper = File.Exists(Path.Combine(dir, "nvngx.dll_dlssnr.dll"));
            string ini = Path.Combine(dir, ModInstaller.Ini);
            s.HasIni = File.Exists(ini);
            if (s.HasIni) s.NrOn = IniOn(ini);
            s.Record = ModRecord.Load(dir);
            s.Log = NrLog.Read(Path.Combine(dir, "OptiScaler.log"));
            return s;
        }

        // [DlssNr] Enabled = true
        static bool IniOn(string path)
        {
            try
            {
                string section = "";
                foreach (var raw in File.ReadLines(path))
                {
                    string l = raw.Trim();
                    if (l.StartsWith("[") && l.EndsWith("]")) { section = l; continue; }
                    if (section.Equals("[DlssNr]", StringComparison.OrdinalIgnoreCase))
                    {
                        var m = Regex.Match(l, @"^Enabled\s*=\s*(\S+)", RegexOptions.IgnoreCase);
                        if (m.Success) return m.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase) || m.Groups[1].Value == "1";
                    }
                }
            }
            catch { }
            return false;
        }
    }

    // Разрядность программы по её файлу: 64, 32 или 0 — не понять
    static class ExeBits
    {
        public static int Of(string path)
        {
            if (string.IsNullOrEmpty(path)) return 0;
            try
            {
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new BinaryReader(f))
                {
                    if (r.ReadUInt16() != 0x5A4D) return 0;      // MZ
                    f.Position = 0x3C;
                    uint pe = r.ReadUInt32();
                    f.Position = pe;
                    if (r.ReadUInt32() != 0x4550) return 0;      // PE
                    int machine = r.ReadUInt16();
                    if (machine == 0x8664) return 64;
                    if (machine != 0x14C) return 0;
                    // программа на .NET с отметкой «32 бита» в 64-битной Windows может работать и как 64-битная
                    f.Position = pe + 24 + 208;
                    return r.ReadUInt32() != 0 ? 0 : 32;
                }
            }
            catch { return 0; }
        }
    }

    // Всё, что нужно знать перед установкой: куда ставить, что мешает, о чём предупредить
    class DlssLook
    {
        public GameInfo Game;
        public string Folder, Cheat, Official, Block;   // Official — почему DLSS 5 в игре уже есть; Block — почему ставить нельзя
        public ModState State;
        public bool ByFile;                             // Official — только догадка по файлу: он мог остаться и от убранного мода
        public bool Upscaler;                           // в игре нашлись DLSS, FSR или XeSS: мод встраивается через них
        public bool Only32;                             // игра 32-битная, а мод бывает только 64-битный: рядом с такой игрой он мешает ей запускаться

        public static DlssLook Do(GameInfo g, string folder, List<string> live)
        {
            var r = new DlssLook { Game = g, Folder = folder ?? DlssModInstall.GameFolder(g) };
            r.Cheat = AntiCheat.Find(g);
            r.Upscaler = HasUpscaler(g.Dir);
            if (r.Folder == null) return r;
            r.State = ModState.Read(r.Folder);
            r.Only32 = ExeBits.Of(DlssModInstall.MainExeIn(g, r.Folder)) == 32;
            bool modded = r.State.OptiScaler.Count > 0 || r.State.RenoDx != null || r.State.Record != null;
            if (Dlss5List.Has(live, g.Name)) r.Official = Lang.T("его добавил разработчик игры");
            else if (!modded)
            {
                string own = ModFiles.FindFile(g.Dir, Dlss5Model.FileName, 10);
                if (own != null && string.Equals(FileSignature.Signer(own), "NVIDIA Corporation", StringComparison.OrdinalIgnoreCase)) { r.Official = Lang.T("в папке игры лежит файл DLSS 5 от NVIDIA"); r.ByFile = true; }
            }
            if (r.Only32) r.Block = Lang.F("«{0}» — 32-битная игра, а мод DLSS 5 есть только для 64-битных. Он не заработает, а игра может перестать запускаться.", g.Name);
            else if (r.State.RenoDx != null) r.Block = Lang.F("В игре стоит RenoDx ({0}). Два мода DLSS 5 сразу мешают друг другу: сначала убери RenoDx.", r.State.RenoDx);
            else
            {
                var other = r.State.OptiScaler.Where(n => n != "dxgi.dll").ToList();
                if (other.Count > 0) r.Block = Lang.F("В игре уже стоит OptiScaler под именем {0}. Две копии сразу работать не будут: сначала убери его.", string.Join(", ", other));
            }
            return r;
        }

        public static readonly string[] UpscalerFiles = { "nvngx_dlss.dll", "sl.dlss.dll", "libxess.dll", "libxess_dx11.dll", "amd_fidelityfx_dx12.dll", "amd_fidelityfx_upscaler_dx12.dll",
            "amd_fidelityfx_loader_dx12.dll", "ffx_fsr2_api_x64.dll", "ffx_fsr2_api_dx12_x64.dll", "ffx_fsr3_x64.dll", "ffx_fsr3upscaler_x64.dll" };

        static bool HasUpscaler(string dir)
        {
            var queue = new Queue<KeyValuePair<string, int>>();
            queue.Enqueue(new KeyValuePair<string, int>(dir, 0));
            var sw = Stopwatch.StartNew();
            while (queue.Count > 0 && sw.ElapsedMilliseconds < 6000)
            {
                var cur = queue.Dequeue();
                try
                {
                    if (UpscalerFiles.Any(f => File.Exists(Path.Combine(cur.Key, f)))) return true;
                    if (cur.Value < 8) foreach (var sub in Directory.EnumerateDirectories(cur.Key)) queue.Enqueue(new KeyValuePair<string, int>(sub, cur.Value + 1));
                }
                catch { }
            }
            return false;
        }
    }

    // Из чего складывается установка нашей сборки
    static class DlssPlan
    {
        // Файлы сборки + модель + начальные настройки (если своих ещё нет). Настройки игрока не перезаписываем никогда
        public static List<KeyValuePair<string, string>> Files(string modRoot, string model, ModState state, string tempDir, string lang)
        {
            var list = new List<KeyValuePair<string, string>>();
            foreach (var rel in DlssModInstall.Plan(modRoot))
            {
                if (string.Equals(rel, ModInstaller.Ini, StringComparison.OrdinalIgnoreCase) && state.HasIni) continue;
                if (model != null && string.Equals(rel, Dlss5Model.FileName, StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new KeyValuePair<string, string>(rel, Path.Combine(modRoot, rel)));
            }
            // модель, которая уже лежит в папке игры, на месте и остаётся
            if (model != null && !ModFiles.Same(model, Path.Combine(state.Dir, Dlss5Model.FileName)))
                list.Add(new KeyValuePair<string, string>(Dlss5Model.FileName, model));
            if (!state.HasIni && !list.Any(f => string.Equals(f.Key, ModInstaller.Ini, StringComparison.OrdinalIgnoreCase)))
            {
                string ini = Path.Combine(tempDir, "start-" + ModInstaller.Ini);
                File.WriteAllText(ini, StartIni(lang), new UTF8Encoding(false));
                list.Add(new KeyValuePair<string, string>(ModInstaller.Ini, ini));
            }
            return list;
        }

        // Начальные настройки: DLSS 5 включён, меню на языке программы, журнал пишется (по нему видно, заработало ли).
        // Остальное мод берёт по умолчанию. Комментарии латиницей: файл читает мод, а не человек
        public static string StartIni(string lang)
        {
            int menu = lang == "ru" ? 2 : lang == "uk" ? 3 : lang == "de" ? 4 : 1;
            return "; Created by GameOptimizer. Everything else uses the mod's defaults; change it in the in-game menu (Insert key).\r\n" +
                   "[DlssNr]\r\nEnabled=true\r\n\r\n[Menu]\r\nLanguage=" + menu + "\r\n\r\n[Log]\r\nLogToFile=true\r\nLogLevel=2\r\n";
        }
    }
}
