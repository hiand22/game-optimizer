using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VrOptimizer
{
    // Вывод текста: в окно программы (или в файл при самопроверке)
    static class Log
    {
        public static Action<string, string> Sink;   // текст, вид: info / ok / warn / bad / tip / dim / head
        // Свой вывод для фонового потока (проверка компьютера): его строки не попадают в окно из чужого потока
        // и не путаются с выводом кнопок, которые нажали в это время
        [ThreadStatic] public static Action<string, string> ThreadSink;
        public static int WarnCount, BadCount;
        // То же, но только строки своего потока: проверка компьютера идёт в фоне и пишет свои в то же время
        [ThreadStatic] static int good, wrong;

        public static void Reset() { WarnCount = 0; BadCount = 0; }

        // Действие началось и закончилось. «Готово!» — только если всё получилось. false — ничего не сделано
        public static int[] Begin() { return new[] { good, wrong }; }
        public static bool Finish(int[] begin)
        {
            bool any = good > begin[0], all = wrong == begin[1];
            Head(any ? (all ? "Готово!" : "Готово, но не всё получилось") : all ? "Менять нечего" : "Не получилось");
            return any;
        }

        public static void Line(string text, string kind)
        {
            if (kind == "warn") WarnCount++;
            if (kind == "bad") BadCount++;
            if (kind == "ok") good++;
            if (kind == "warn" || kind == "bad") wrong++;
            var sink = ThreadSink ?? Sink;
            if (sink != null) sink(text ?? "", kind ?? "info");
        }
        public static void Info(string t) { Line(t, "info"); }
        public static void Ok(string t) { Line(t, "ok"); }
        public static void Warn(string t) { Line(t, "warn"); }
        public static void Bad(string t) { Line(t, "bad"); }
        public static void Tip(string t) { Line(t, "tip"); }
        public static void Dim(string t) { Line(t, "dim"); }
        public static void Head(string t) { Line(t, "head"); }
    }

    // Журнал ошибок: %LOCALAPPDATA%\VR-Optimizer\errors.log — чтобы можно было понять, что сломалось
    static class ErrorLog
    {
        public static string FilePath { get { return System.IO.Path.Combine(Backup.DirPath, "errors.log"); } }

        public static void Write(string where, Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Backup.DirPath);
                if (!Util.SafeToWrite(FilePath)) return;
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 1024 * 1024) fi.Delete();   // не даём файлу разрастаться
                File.AppendAllText(FilePath, string.Format("{0:yyyy-MM-dd HH:mm:ss}  версия {1}  {2}\r\n{3}\r\n\r\n",
                    DateTime.Now, BuildInfo.Version, where, ex), new UTF8Encoding(false));
            }
            catch { }
        }
    }

    static class Util
    {
        public static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        // Системная программа — только из папки Windows\System32 (а не «первая попавшаяся» рядом с программой)
        public static string SysPath(string exe)
        {
            if (string.IsNullOrEmpty(exe) || exe.IndexOfAny(new[] { '\\', '/' }) >= 0) return exe;
            string p = Path.Combine(Environment.SystemDirectory, exe);
            if (File.Exists(p)) return p;
            p = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0", exe);
            if (File.Exists(p)) return p;
            p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), exe);
            return File.Exists(p) ? p : exe;
        }

        // Запуск консольной программы без окна, с чтением вывода. Зависшую программу останавливаем через timeoutMs
        public static int Run(string exe, string args, out string output) { return Run(exe, args, out output, 120000); }

        public static int Run(string exe, string args, out string output, int timeoutMs)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo(SysPath(exe), args);
                psi.WorkingDirectory = Environment.SystemDirectory;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (var p = Process.Start(psi))
                {
                    p.ErrorDataReceived += delegate { };
                    p.BeginErrorReadLine();
                    var ms = new MemoryStream();
                    // Вывод читаем в отдельном потоке: чтение само ждёт конца вывода, и таймаут без потока не сработал бы
                    var reader = new System.Threading.Thread(() => { try { p.StandardOutput.BaseStream.CopyTo(ms); } catch { } });
                    reader.IsBackground = true;
                    reader.Start();
                    bool done = p.WaitForExit(timeoutMs);
                    if (!done) { try { p.Kill(); } catch { } p.WaitForExit(5000); }   // зависшую программу, которую запустили сами, останавливаем
                    reader.Join(5000);
                    output = Decode(ms.ToArray());
                    return done ? p.ExitCode : -1;
                }
            }
            catch { return -1; }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern uint GetOEMCP();

        // Консольные программы пишут то в UTF-8 (если он включён в Windows), то в старой кодировке консоли
        static string Decode(byte[] data)
        {
            try { return new UTF8Encoding(false, true).GetString(data); } catch (DecoderFallbackException) { }
            try { return Encoding.GetEncoding((int)GetOEMCP()).GetString(data); } catch { }
            try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage).GetString(data); } catch { }
            return Encoding.Default.GetString(data);
        }

        public static string Run(string exe, string args)
        {
            string o;
            Run(exe, args, out o);
            return o ?? "";
        }

        // Команда PowerShell (нужна только для приложений из Microsoft Store)
        public static string PowerShell(string command)
        {
            string enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
            return Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + enc);
        }

        public static string Guid(string text)
        {
            var m = Regex.Match(text ?? "", "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
            return m.Success ? m.Value.ToLowerInvariant() : null;
        }

        public static string FormatSize(double mb)
        {
            if (mb >= 1024) return Lang.F("{0} ГБ", (mb / 1024).ToString("N1"));
            return Lang.F("{0} МБ", mb.ToString("N0"));
        }

        public static List<ManagementBaseObject> Wmi(string scope, string query)
        {
            var list = new List<ManagementBaseObject>();
            try
            {
                using (var s = new ManagementObjectSearcher(scope, query))
                    foreach (ManagementBaseObject o in s.Get()) list.Add(o);
            }
            catch { }
            return list;
        }

        public static List<ManagementBaseObject> Wmi(string query) { return Wmi(@"root\cimv2", query); }

        public static object P(ManagementBaseObject o, string name)
        {
            if (o == null) return null;
            try { return o[name]; } catch { return null; }
        }

        public static long L(object v)
        {
            if (v == null) return 0;
            try { return Convert.ToInt64(v); } catch { return 0; }
        }

        public static string S(object v) { return v == null ? "" : v.ToString(); }

        // Открыть ссылку в браузере. Через explorer.exe — чтобы браузер не запустился с правами администратора
        public static bool OpenUrl(string url)
        {
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
            try { Process.Start(new ProcessStartInfo(SysPath("explorer.exe"), "\"" + url + "\"") { UseShellExecute = false }); return true; }
            catch
            {
                try { Process.Start(url); return true; }
                catch { return false; }
            }
        }

        public static bool Running(params string[] names)
        {
            foreach (var n in names)
            {
                var ps = Process.GetProcessesByName(n);
                bool any = ps.Length > 0;
                foreach (var p in ps) p.Dispose();
                if (any) return true;
            }
            return false;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);
        // Pack = 4: время в этой структуре — пары по 4 байта. Без него поля сдвигались, вместо числа ссылок читалась часть
        // номера файла, и обычный файл перед каждой записью удалялся как подменённый
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 4)]
        struct BY_HANDLE_FILE_INFORMATION
        {
            public uint Attributes; public long Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        // Папка и файл не подменены ссылкой на чужой файл (программа работает с правами администратора,
        // а папка настроек доступна обычным программам — нельзя дать ей писать «сквозь» ссылку в системные файлы)
        public static bool SafeToWrite(string path)
        {
            try { return NotLink(path); }
            catch { return false; }
        }

        static bool NotLink(string path)
        {
            string dir = Path.GetDirectoryName(path);
            if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return false;
            if (!File.Exists(path)) return true;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) { File.Delete(path); return true; }
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                BY_HANDLE_FILE_INFORMATION fi;
                if (GetFileInformationByHandle(fs.SafeFileHandle, out fi) && fi.Links > 1) { fs.Dispose(); File.Delete(path); }
            }
            return true;
        }

        // Файлы настроек читают и пишут и окно, и фоновые потоки: по одному, чтобы не мешать друг другу. Файл, занятый
        // другой программой (антивирус, резервное копирование), обычно отпускают за доли секунды — ждём до полусекунды
        static readonly object fileGate = new object();
        public static int BusyTries = 10;   // по 50 мс
        static string stuck;                // файл, которого только что не дождались: следующие десять секунд пробуем по разу, иначе окно подвисало бы
        static int stuckAt;

        static void Patiently(string path, Action job)
        {
            lock (fileGate)
                for (int i = path == stuck && unchecked(Environment.TickCount - stuckAt) < 10000 ? BusyTries : 0; ; i++)
                {
                    Exception busy;
                    try { job(); if (path == stuck) stuck = null; return; }
                    catch (IOException ex) { busy = ex; }
                    catch (UnauthorizedAccessException ex) { busy = ex; }
                    if (i >= BusyTries) { stuck = path; stuckAt = Environment.TickCount; throw new IOException(busy.Message, busy); }
                    System.Threading.Thread.Sleep(50);
                }
        }

        // Текст файла настроек; null — файла нет. Не прочитался и после ожидания — исключение: «не прочитался» не значит «пустой»
        public static string ReadAllTextSafe(string path)
        {
            string text = null;
            Patiently(path, delegate
            {
                if (!File.Exists(path)) return;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs, Encoding.UTF8)) text = r.ReadToEnd();
            });
            return text;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string from, string to, int flags);

        // Записать файл целиком и надёжно: сначала во временный, потом заменить одним переименованием. Сбой посередине не испортит
        // старый, и никто не застанет момент, когда файла нет (File.Replace на миг его убирает)
        public static void WriteAllTextSafe(string path, string text)
        {
            bool link = false;
            Patiently(path, delegate
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                link = !NotLink(path);
                if (link) return;
                string tmp = path + ".tmp";
                if (File.Exists(tmp)) File.Delete(tmp);
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var data = new UTF8Encoding(false).GetBytes(text);
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);   // на диск, а не в кэш: иначе после зависания или обрыва питания файл окажется пустым
                }
                if (!MoveFileEx(tmp, path, 1 | 8)) throw new IOException(new System.ComponentModel.Win32Exception().Message);   // заменить старый, дождаться записи
            });
            if (link) throw new IOException("папка настроек подменена ссылкой — запись отменена");
        }

        // Пауза, во время которой окно продолжает отвечать
        public static void Wait(double seconds)
        {
            var end = DateTime.Now.AddSeconds(seconds);
            while (DateTime.Now < end)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(100);
            }
        }
    }

    // Реестр. Пути в виде "HKCU:\..." / "HKLM:\..." (как в старой версии на PowerShell)
    static class Reg
    {
        public static RegistryKey Root(string path, out string sub)
        {
            string p = path ?? "";
            int i = p.IndexOf("::", StringComparison.Ordinal);
            if (i >= 0) p = p.Substring(i + 2);
            var prefixes = new[] {
                new KeyValuePair<string, RegistryKey>("HKCU:\\", Registry.CurrentUser),
                new KeyValuePair<string, RegistryKey>("HKEY_CURRENT_USER\\", Registry.CurrentUser),
                new KeyValuePair<string, RegistryKey>("HKLM:\\", Registry.LocalMachine),
                new KeyValuePair<string, RegistryKey>("HKEY_LOCAL_MACHINE\\", Registry.LocalMachine)
            };
            foreach (var kv in prefixes)
            {
                if (p.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase))
                {
                    sub = p.Substring(kv.Key.Length);
                    return kv.Value;
                }
            }
            throw new ArgumentException("Непонятный путь реестра: " + path);
        }

        public static RegistryKey OpenRead(string path)
        {
            string sub;
            var root = Root(path, out sub);
            return root.OpenSubKey(sub, false);
        }

        public static object Get(string path, string name)
        {
            try
            {
                using (var k = OpenRead(path))
                    return k == null ? null : k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            }
            catch { return null; }
        }

        public static int? GetInt(string path, string name)
        {
            object v = Get(path, name);
            if (v is int) return (int)v;
            return null;
        }

        public static void Set(string path, string name, object value, RegistryValueKind kind)
        {
            string sub;
            var root = Root(path, out sub);
            using (var k = root.CreateSubKey(sub))
            {
                if (k == null) throw new UnauthorizedAccessException("Нет доступа: " + path);
                k.SetValue(name, value, kind);
            }
        }

        public static void Delete(string path, string name)
        {
            string sub;
            var root = Root(path, out sub);
            using (var k = root.OpenSubKey(sub, true))
                if (k != null) k.DeleteValue(name, false);
        }
    }

    class RegEntry
    {
        public string Path, Name, Kind, Group, Title;
        public bool Existed;
        public object Value;
    }

    class NvEntry
    {
        public string Group, Name;
        public long Id, Value;
        public bool Had;
    }

    // Резервная копия всего, что меняет программа (тот же файл, что у версии на PowerShell)
    class Backup
    {
        public string PowerPlanOld, PowerPlanNew;
        public bool CopilotRemoved;
        public bool Damaged;                  // файл был повреждён: старая копия сохранена рядом (см. DamagedCopy)
        public static string DamagedCopy;     // где лежит повреждённая копия
        public bool Unread;                   // файл есть, но прочитать или отложить его не вышло: писать поверх него нельзя
        public List<RegEntry> Registry = new List<RegEntry>();
        public List<NvEntry> Nvidia = new List<NvEntry>();
        public List<string> PowerPlansRemoved = new List<string>();   // лишние копии схемы питания, которые удалили (для журнала)

        public static string OverrideDir;   // для самопроверки

        // Проверочный запуск (самопроверка, снимки окна) работает с копией настроек во временной папке: настоящие файлы
        // он не меняет и не удаляет. Если программу запустили из приложения-контейнера (MSIX), обычное сохранение удаляет
        // настоящий файл, а новый кладёт в скрытую папку контейнера: так терялись выбор профилей и копия для «Вернуть как было»
        public static void UseCopyForTest()
        {
            string real = DirPath;
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "game-optimizer-test-settings-" + System.Diagnostics.Process.GetCurrentProcess().Id);
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);
                if (Directory.Exists(real))
                    foreach (var f in Directory.GetFiles(real)) File.Copy(f, System.IO.Path.Combine(dir, System.IO.Path.GetFileName(f)), true);
            }
            catch { }
            OverrideDir = dir;
            AppDomain.CurrentDomain.ProcessExit += delegate { try { Directory.Delete(dir, true); } catch { } };
        }

        public static string DirPath
        {
            get
            {
                if (!string.IsNullOrEmpty(OverrideDir)) return OverrideDir;
                return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VR-Optimizer");
            }
        }
        public static string FilePath { get { return System.IO.Path.Combine(DirPath, "backup.json"); } }

        public static readonly Dictionary<string, string> Titles = new Dictionary<string, string> {
            { "power",      "Схема питания (вернуть прежнюю, удалить «Игровой оптимизатор»)" },
            { "gamemode",   "Игровой режим Windows" },
            { "dvr",        "Запись игр Xbox Game Bar" },
            { "hags",       "Аппаратное планирование видеокарты" },
            { WindowedGames.Group, "Оптимизация для игр в оконном режиме" },
            { "gpu",        "Выбор видеокарты для VR-программ" },
            { "gpugames",   "Игры на мощной видеокарте (ноутбук)" },
            { "copilot",    "Запрет Microsoft Copilot" },
            { "nv:perf",    "NVIDIA: производительность как у профи" },
            { "nv:picture", "NVIDIA: качество картинки" },
            { "nv:dlss",    "NVIDIA: новейший DLSS во всех играх" },
            { "nv:power",    "NVIDIA: режим электропитания" },
            { "nv:lowlat",   "NVIDIA: режим низкой задержки" },
            { "nv:shader",   "NVIDIA: размер кэша шейдеров" },
            { "nv:threaded", "NVIDIA: потоковая оптимизация" },
            { "nv:texq",     "NVIDIA: фильтрация текстур — качество" },
            { "nv:aniso",    "NVIDIA: анизотропная фильтрация" },
            { "nv:vsync",    "NVIDIA: вертикальная синхронизация" },
            { "nv:dlaa",     "NVIDIA: DLAA вместо DLSS" },
            { "tune",        "Разгон и охлаждение: разгон 0, мощность и вентиляторы — заводские, турбобуст — как был" },
            { "openxr",      "OpenXR: прежний способ запуска VR-игр" },
            { "steamvr",     "Настройки SteamVR (разрешение, частота, Motion Smoothing, SteamVR Home)" }
        };

        static string Str(IDictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? v.ToString() : null;
        }
        static bool Bool(IDictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v is bool && (bool)v;
        }
        static long Lng(IDictionary<string, object> d, string k)
        {
            object v;
            if (d.TryGetValue(k, out v) && v != null) { try { return Convert.ToInt64(v); } catch { } }
            return 0;
        }
        static IEnumerable<IDictionary<string, object>> Items(IDictionary<string, object> d, string k)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) yield break;
            var single = v as IDictionary<string, object>;
            if (single != null) { yield return single; yield break; }
            var e = v as IEnumerable;
            if (e == null || v is string) yield break;
            foreach (var x in e)
            {
                var dd = x as IDictionary<string, object>;
                if (dd != null) yield return dd;
            }
        }

        public static Backup Load()
        {
            var b = new Backup();
            string text;
            try { text = Util.ReadAllTextSafe(FilePath); }
            catch (Exception ex) { b.Unread = true; ErrorLog.Write("копия прежних настроек", ex); return b; }
            if (text == null) return b;
            try
            {
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
                if (d == null) return b;
                b.PowerPlanOld = Util.Guid(Str(d, "PowerPlanOld"));   // только настоящий GUID схемы питания
                b.PowerPlanNew = Util.Guid(Str(d, "PowerPlanNew"));
                b.CopilotRemoved = Bool(d, "CopilotRemoved");
                object removedPlans;
                if (d.TryGetValue("PowerPlansRemoved", out removedPlans) && removedPlans is System.Collections.IEnumerable && !(removedPlans is string))
                    foreach (var x in (System.Collections.IEnumerable)removedPlans) { var s = x as string; if (!string.IsNullOrEmpty(s)) b.PowerPlansRemoved.Add(s); }
                foreach (var r in Items(d, "Registry"))
                {
                    object val;
                    r.TryGetValue("Value", out val);
                    b.Registry.Add(new RegEntry {
                        Path = Str(r, "Path"), Name = Str(r, "Name") ?? "", Existed = Bool(r, "Existed"), Value = val,
                        Kind = Str(r, "Kind") ?? "DWord", Group = Str(r, "Group") ?? "", Title = Str(r, "Title") ?? ""
                    });
                }
                foreach (var n in Items(d, "Nvidia"))
                {
                    b.Nvidia.Add(new NvEntry {
                        Group = Str(n, "Group") ?? "", Id = Lng(n, "Id"), Name = Str(n, "Name") ?? "", Had = Bool(n, "Had"), Value = Lng(n, "Value")
                    });
                }
            }
            catch { b.Damaged = true; b.Unread = !KeepDamaged(); }
            return b;
        }

        // Повреждённую копию не затираем: переносим рядом (backup.json.broken), иначе следующее сохранение
        // запишет поверх неё новые значения, и прежние значения из реестра уже не вернуть. false — отложить не вышло
        static bool KeepDamaged()
        {
            try
            {
                byte[] cur = File.ReadAllBytes(FilePath);
                string copy = FilePath + ".broken";
                if (File.Exists(copy) && File.ReadAllBytes(copy).SequenceEqual(cur)) { DamagedCopy = copy; return true; }
                if (File.Exists(copy)) copy += "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.WriteAllBytes(copy, cur);
                DamagedCopy = copy;
                return true;
            }
            catch { return false; }
        }

        public const string UnreadText = "Не получилось прочитать файл с копией прежних настроек (backup.json): возможно, он занят другой программой. Ничего не меняю, чтобы прежние значения не потерялись. Попробуй ещё раз.";

        // Можно ли менять настройки. false — копия не прочиталась; что сказать человеку, уже сказано
        public bool Ready(Action<string> warn)
        {
            if (Unread) warn(Lang.T(UnreadText)); else WarnDamaged(warn);
            return !Unread;
        }

        // Что сказать человеку, если копия была повреждена (вызывается в начале «Ускорение», «Вернуть», «Освободить»)
        void WarnDamaged(Action<string> warn)
        {
            if (!Damaged || warn == null) return;
            warn(Lang.T("Файл с копией прежних настроек (backup.json) повреждён — «Вернуть как было» может вернуть не всё.") +
                 (DamagedCopy != null ? " " + Lang.F("Старая копия сохранена рядом: {0}.", DamagedCopy) : ""));
        }

        static object JsonValue(object v)
        {
            var bytes = v as byte[];
            if (bytes != null) return bytes.Select(x => (int)x).ToArray();
            return v;
        }

        public void Save()
        {
            if (Unread) throw new IOException(Lang.T(UnreadText));
            var regs = new List<object>();
            foreach (var r in Registry)
            {
                regs.Add(new Dictionary<string, object> {
                    { "Path", r.Path }, { "Name", r.Name }, { "Existed", r.Existed }, { "Value", JsonValue(r.Value) },
                    { "Kind", r.Kind }, { "Group", r.Group }, { "Title", r.Title }
                });
            }
            var nvs = new List<object>();
            foreach (var n in Nvidia)
            {
                nvs.Add(new Dictionary<string, object> {
                    { "Group", n.Group }, { "Id", n.Id }, { "Name", n.Name }, { "Had", n.Had }, { "Value", n.Value }
                });
            }
            var root = new Dictionary<string, object> {
                { "PowerPlanOld", PowerPlanOld }, { "PowerPlanNew", PowerPlanNew }, { "CopilotRemoved", CopilotRemoved },
                { "Registry", regs }, { "Nvidia", nvs }, { "PowerPlansRemoved", PowerPlansRemoved }
            };
            Util.WriteAllTextSafe(FilePath, new JavaScriptSerializer().Serialize(root));
        }

        public bool IsEmpty
        {
            get { return !Unread && string.IsNullOrEmpty(PowerPlanNew) && Registry.Count == 0 && Nvidia.Count == 0 && !CopilotRemoved; }
        }

        public void DeleteFile()
        {
            try { File.Delete(FilePath); } catch { }
        }

        // Раздел на «Вернуть как было» требует прав администратора, если Windows без них не даст его вернуть:
        // запись в HKEY_LOCAL_MACHINE (службы, политики, драйверы), драйвер NVIDIA, разгон и вентиляторы, схема питания.
        // Раздел только в HKEY_CURRENT_USER (свой профиль) и файл SteamVR — без прав.
        public bool GroupNeedsAdmin(string group)
        {
            if (group == "steamvr") return false;
            if (group == "tune" || group == "power" || group.StartsWith("nv:", StringComparison.Ordinal)) return true;
            return this.Registry.Any(r => r.Group == group && IsMachineKey(r.Path));
        }

        public static bool IsMachineKey(string path)
        {
            return !string.IsNullOrEmpty(path) && (path.StartsWith("HKLM:", StringComparison.OrdinalIgnoreCase) || path.StartsWith("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase));
        }

        public List<string> Groups()
        {
            var g = new List<string>();
            if (!string.IsNullOrEmpty(PowerPlanNew)) g.Add("power");
            foreach (var r in Registry) if (!string.IsNullOrEmpty(r.Group) && !g.Contains(r.Group)) g.Add(r.Group);
            foreach (var n in Nvidia) if (!string.IsNullOrEmpty(n.Group) && !g.Contains(n.Group)) g.Add(n.Group);
            return g;
        }

        public string GroupTitle(string group)
        {
            string t;
            if (Titles.TryGetValue(group, out t)) return t;
            var e = Registry.FirstOrDefault(r => r.Group == group && !string.IsNullOrEmpty(r.Title));
            if (e != null) return e.Title;
            return group;
        }

        public static RegistryValueKind ParseKind(string kind)
        {
            try { return (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), kind ?? "DWord", true); }
            catch { return RegistryValueKind.DWord; }
        }

        public static object ToRegValue(object v, RegistryValueKind kind)
        {
            switch (kind)
            {
                case RegistryValueKind.DWord:
                    return unchecked((int)Convert.ToInt64(v ?? 0));
                case RegistryValueKind.QWord:
                    return Convert.ToInt64(v ?? 0);
                case RegistryValueKind.Binary:
                    {
                        var b = v as byte[];
                        if (b != null) return b;
                        var list = new List<byte>();
                        var e = v as IEnumerable;
                        if (e != null && !(v is string)) foreach (var x in e) list.Add(Convert.ToByte(x));
                        return list.ToArray();
                    }
                case RegistryValueKind.MultiString:
                    {
                        var s = v as string[];
                        if (s != null) return s;
                        var list = new List<string>();
                        var e = v as IEnumerable;
                        if (e != null && !(v is string)) foreach (var x in e) list.Add(Convert.ToString(x));
                        else if (v != null) list.Add(v.ToString());
                        return list.ToArray();
                    }
                default:
                    return v == null ? "" : v.ToString();
            }
        }

        // Меняет значение в реестре, а старое значение сначала запоминает (один раз)
        public void SetReg(string path, string name, object value, RegistryValueKind kind, string group, string title)
        {
            bool known = Registry.Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)
                                        && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
            if (!known)
            {
                var e = new RegEntry { Path = path, Name = name, Existed = false, Value = null, Kind = kind.ToString(), Group = group ?? "", Title = title ?? "" };
                try
                {
                    using (var k = Reg.OpenRead(path))
                    {
                        if (k != null && k.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
                        {
                            e.Existed = true;
                            e.Value = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                            e.Kind = k.GetValueKind(name).ToString();
                        }
                    }
                }
                catch { }
                Registry.Add(e);
                try { Save(); } catch { Registry.Remove(e); throw; }   // прежнее значение не записалось — настройку не меняем
            }
            Reg.Set(path, name, value, kind);
        }

        // Раздел реестра для самопроверки. У каждого запуска он свой, поэтому проверки на разных языках можно вести одновременно
        public static readonly string TestKey = @"HKCU:\Software\VR-Optimizer-SelfTest-" + System.Diagnostics.Process.GetCurrentProcess().Id;

        const string StorePrefix = @"HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\";
        const string SvcPrefix = @"HKLM:\SYSTEM\CurrentControlSet\Services\";

        public static bool IsAllowed(RegEntry e)
        {
            string p = (e.Path ?? "").TrimEnd('\\');
            if (p.Contains("..")) return false;
            if (OverrideDir != null && p.Equals(TestKey, StringComparison.OrdinalIgnoreCase)) return true;   // самопроверка
            if (InputTweaks.IsOwnValue(p, e.Name)) return true;   // «Клавиатура и мышь для игр»: только свои значения
            if (p.Equals(Info.GpuSchedKey, StringComparison.OrdinalIgnoreCase)) return e.Name == "HwSchMode";   // аппаратное планирование: одно значение
            if (WindowedGames.IsOwn(p, e.Name)) return WindowedGames.GoodValue(e);
            if (GpuChoice.IsOwn(p, e.Name)) return GpuChoice.GoodValue(e);
            if (p.Equals(OpenXr.KeyPath, StringComparison.OrdinalIgnoreCase))   // только на настоящий файл OpenXR из известных мест
                return e.Name == "ActiveRuntime" && (!e.Existed || OpenXr.IsKnownRuntime(e.Value as string));
            if (p.StartsWith(StorePrefix, StringComparison.OrdinalIgnoreCase)) return e.Name == "State";
            if (p.StartsWith(SvcPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string svc = p.Substring(SvcPrefix.Length);
                long v = 0;
                try { v = Convert.ToInt64(e.Value); } catch { }
                return e.Name == "Start" && svc.IndexOf('\\') < 0 && Memory.IsKnownService(svc) && v >= 2 && v <= 4;
            }
            return AllowedValue(p, e.Name ?? "", e);
        }

        // Возвращать можно только то, что программа сама меняет, и только по именам значений. Файл с копией лежит
        // в папке, доступной обычным программам: подложенная запись (например, автозапуск в HKCU\...\Run) не пройдёт.
        static bool AllowedValue(string p, string name, RegEntry e)
        {
            if (p.Equals(@"HKCU:\Software\Microsoft\GameBar", StringComparison.OrdinalIgnoreCase))
                return name == "AutoGameModeEnabled" || name == "AllowAutoGameMode";
            if (p.Equals(@"HKCU:\System\GameConfigStore", StringComparison.OrdinalIgnoreCase)) return name == "GameDVR_Enabled";
            if (p.Equals(@"HKCU:\Software\Microsoft\Windows\CurrentVersion\GameDVR", StringComparison.OrdinalIgnoreCase)) return name == "AppCaptureEnabled";
            if (p.Equals(@"HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", StringComparison.OrdinalIgnoreCase))
                return string.Equals(e.Kind, "Binary", StringComparison.OrdinalIgnoreCase) && name.Length > 0;   // отметка «выключено» — двоичное значение
            if (p.Equals(@"HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", StringComparison.OrdinalIgnoreCase)) return name == "ShowCopilotButton";
            if (p.Equals(@"HKCU:\Software\Policies\Microsoft\Windows\WindowsCopilot", StringComparison.OrdinalIgnoreCase) ||
                p.Equals(@"HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", StringComparison.OrdinalIgnoreCase))
                return name == "TurnOffWindowsCopilot";
            return false;
        }

        public static void RestoreEntry(RegEntry e)
        {
            if (!IsAllowed(e)) throw new InvalidOperationException("этот раздел реестра программа не меняет — пропущено");
            if (WindowedGames.IsOwn(e.Path, e.Name)) { WindowedGames.Restore(e); return; }   // только своя часть строки
            if (GpuChoice.IsOwn(e.Path, e.Name)) { GpuChoice.Restore(e); return; }
            if (e.Existed)
            {
                var kind = ParseKind(e.Kind);
                Reg.Set(e.Path, e.Name, ToRegValue(e.Value, kind), kind);
            }
            else
            {
                Reg.Delete(e.Path, e.Name);
            }
        }
    }
}
