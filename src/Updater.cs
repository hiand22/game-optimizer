using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VrOptimizer
{
    class OnlineRelease
    {
        public string Version, Notes, Url, Sha256, Signature;
        public long Size;
    }

    // Подпись обновлений. Закрытый ключ есть только на компьютере разработчика (publish.ps1), открытый — в программе.
    // Даже если кто-то получит доступ к GitHub и выложит «обновление» со своим файлом, подписать его он не сможет —
    // и программа его не поставит.
    static class UpdateSignature
    {
        public static bool Required { get { return !string.IsNullOrEmpty(BuildInfo.UpdateKey); } }

        // hash — SHA-256 файла, signature — подпись в base64 (RSA, PKCS#1 v1.5)
        public static bool Verify(byte[] hash, string signature)
        {
            if (!Required) return false;   // без ключа подпись не проверить, а непроверенному файлу не доверяем
            return VerifyWithKey(BuildInfo.UpdateKey, hash, signature);
        }

        // Проверка подписи данным открытым ключом (XML). Программа проверяет вшитым ключом; самопроверка — своим,
        // созданным на месте: так сам алгоритм проверяется без закрытого ключа разработчика
        public static bool VerifyWithKey(string keyXml, byte[] hash, string signature)
        {
            if (string.IsNullOrEmpty(keyXml) || hash == null || string.IsNullOrEmpty(signature)) return false;
            try
            {
                byte[] sig = Convert.FromBase64String(signature.Trim());
                using (var rsa = new RSACryptoServiceProvider())
                {
                    rsa.PersistKeyInCsp = false;
                    rsa.FromXmlString(keyXml);
                    if (rsa.KeySize < 2048) return false;
                    return rsa.VerifyHash(hash, CryptoConfig.MapNameToOID("SHA256"), sig);
                }
            }
            catch { return false; }
        }

        public static bool VerifyFile(string path, string signature)
        {
            try { using (var sha = SHA256.Create()) using (var f = File.OpenRead(path)) return Verify(sha.ComputeHash(f), signature); }
            catch { return false; }
        }
    }

    // Обновление программы:
    //  • из своей папки — открытая программа замечает, что рядом появилась более новая сборка;
    //  • из интернета — с GitHub (релизы репозитория из BuildInfo.UpdateRepo), со скачиванием и проверкой файла.
    static class Updater
    {
        public const string ExeName = "GameOptimizer.exe";

        public static string Dir { get { return Path.GetDirectoryName(Application.ExecutablePath); } }
        public static string ExeOnDisk { get { return Path.Combine(Dir, ExeName); } }

        public static string BuildDate
        {
            get
            {
                DateTime d;
                return DateTime.TryParseExact(BuildInfo.Stamp, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)
                    ? d.ToString("dd.MM.yyyy HH:mm") : BuildInfo.Stamp;
            }
        }

        // ---------- обновление из своей папки

        static DateTime lastSeenWrite = DateTime.MinValue;
        static string lastVersion, lastStamp;

        // Версия файла программы на диске: "1.2+20261201120000".
        // Важно: если программа с этим путём уже запущена, Windows отдаёт версию запущенной копии,
        // поэтому читаем версию из временной копии файла.
        public static bool ReadDiskVersion(out string version, out string stamp)
        {
            version = null; stamp = null;
            try
            {
                var fi = new FileInfo(ExeOnDisk);
                if (!fi.Exists) return false;
                if (fi.LastWriteTimeUtc == lastSeenWrite && lastStamp != null)
                {
                    version = lastVersion; stamp = lastStamp;
                    return true;
                }
                string tmp = Path.Combine(Path.GetTempPath(), "game-optimizer-version-check-" + Process.GetCurrentProcess().Id + ".exe");
                string pv;
                try
                {
                    File.Copy(ExeOnDisk, tmp, true);
                    pv = FileVersionInfo.GetVersionInfo(tmp).ProductVersion ?? "";
                }
                finally { try { File.Delete(tmp); } catch { } }
                int plus = pv.IndexOf('+');
                if (plus <= 0) return false;
                version = pv.Substring(0, plus);
                stamp = pv.Substring(plus + 1);
                lastSeenWrite = fi.LastWriteTimeUtc; lastVersion = version; lastStamp = stamp;
                return true;
            }
            catch { return false; }
        }

        // Новая сборка «рядом с программой» — только если папка защищена (Program Files). В папку пользователя файл может
        // подложить любая программа, а запустится он с правами администратора — такое обновление не предлагаем.
        public static bool LocalAllowed { get { return !Install.UsersCanWrite(Dir); } }

        public static bool NewerAvailable(out string version)
        {
            string v, s;
            version = null;
            if (!ReadDiskVersion(out v, out s)) return false;
            if (string.CompareOrdinal(s, BuildInfo.Stamp) <= 0) return false;
            version = v;
            return true;
        }

        // Запустить новую версию (права администратора передаются без нового вопроса)
        public static Process StartNew(string extraArgs)
        {
            var psi = new ProcessStartInfo(ExeOnDisk, "--elevated --wait-pid " + Process.GetCurrentProcess().Id + " " + extraArgs);
            psi.UseShellExecute = false;
            psi.WorkingDirectory = Dir;
            return Process.Start(psi);
        }

        // Открыть новую версию и дождаться её окна: прежняя закрывается уже за ним, и пустого рабочего стола между ними не видно.
        // Не открылась — прежний файл (aside, если его отодвинули) возвращается на место. Вызывать НЕ из потока окна
        public static void OpenNew(string extraArgs, string aside) { OpenNew(() => StartNew(extraArgs), ExeOnDisk, aside, 8000); }

        public static void OpenNew(Func<Process> start, string exe, string aside, int ms)
        {
            string why = null;
            try { using (var p = start()) if (!WaitWindow(p, ms)) why = "новая версия закрылась сразу после запуска"; }
            catch (Exception ex) { why = ex.Message; }
            if (why == null) return;
            if (aside != null)
                try { File.Delete(exe); File.Move(aside, exe); }
                catch (Exception ex) { ErrorLog.Write("возврат прежней версии", ex); }
            throw new IOException(why);
        }

        // Ждать, пока программа покажет окно. false — она закрылась, так его и не показав; время вышло, а она работает — значит, окно ещё будет
        public static bool WaitWindow(Process p, int ms)
        {
            for (var sw = Stopwatch.StartNew(); sw.ElapsedMilliseconds < ms; Thread.Sleep(40))
            {
                p.Refresh();
                if (p.HasExited) return false;
                if (p.MainWindowHandle == IntPtr.Zero) continue;
                Thread.Sleep(120);   // окну ещё нужно нарисоваться
                return true;
            }
            return true;
        }

        static string[] OldFiles()
        {
            var list = new List<string>();
            try
            {
                list.AddRange(Directory.GetFiles(Dir, "GameOptimizer.old*.exe"));
                list.AddRange(Directory.GetFiles(Dir, "GameOptimizer.new.exe"));
                list.AddRange(Directory.GetFiles(Dir, "VR-Optimizer*.exe"));   // файлы прошлого названия программы
            }
            catch { }
            return list.ToArray();
        }

        // Дождаться, пока закроется прежняя версия (0 — ждать некого)
        public static void WaitExit(int pid)
        {
            if (pid <= 0) return;
            try { using (var p = Process.GetProcessById(pid)) p.WaitForExit(15000); } catch { }
        }

        // Дождаться выхода старой версии и удалить её файлы
        public static void CleanupOld(int waitPid)
        {
            WaitExit(waitPid);
            for (int attempt = 0; attempt < 10; attempt++)
            {
                bool left = false;
                foreach (var f in OldFiles())
                {
                    try { File.Delete(f); } catch { left = true; }
                }
                if (!left || waitPid <= 0) break;
                Thread.Sleep(300);
            }
        }

        public static int OldFilesLeft() { return OldFiles().Length; }

        // Положить готовый файл fresh на место программы exe. Прежний файл не удаляем, а переименовываем: у открытой программы удалить
        // его Windows не даст, а если обмен сорвётся, он вернётся на место. Возвращает прежний файл с новым именем (null — его не было)
        public static string Swap(string fresh, string exe)
        {
            string aside = null, dir = Path.GetDirectoryName(exe);
            if (File.Exists(exe))
            {
                int n = 1;
                do { aside = Path.Combine(dir, n == 1 ? "GameOptimizer.old.exe" : "GameOptimizer.old" + n + ".exe"); n++; } while (File.Exists(aside));
                File.Move(exe, aside);
            }
            try { File.Move(fresh, exe); }
            catch
            {
                if (aside != null && !File.Exists(exe)) File.Move(aside, exe);
                throw;
            }
            return aside;
        }

        // ---------- обновление из интернета (GitHub)

        public static string Repo { get { return (BuildInfo.UpdateRepo ?? "").Trim(); } }
        public static bool OnlineConfigured { get { return Repo.Length > 0; } }

        public static void EnableTls()
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288; }
            catch { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; }
        }

        static string Normalize(string v)
        {
            var parts = new List<string>((v ?? "0").Trim().TrimStart('v', 'V').Split('.'));
            while (parts.Count < 2) parts.Add("0");
            return string.Join(".", parts.ToArray());
        }

        public static string VersionOverride;   // только для самопроверки обновления

        public static bool IsNewerThanCurrent(string v)
        {
            Version a, b;
            return Version.TryParse(Normalize(v), out a) && Version.TryParse(Normalize(VersionOverride ?? BuildInfo.Version), out b) && a > b;
        }

        // Последний релиз на GitHub; null — если нет или ошибка
        public static OnlineRelease CheckOnline(out string error)
        {
            error = null;
            if (!OnlineConfigured) { error = "источник обновлений в интернете ещё не настроен"; return null; }
            try
            {
                EnableTls();
                // метка времени в адресе — чтобы GitHub не отдал старый ответ из кэша сразу после нового выпуска
                var req = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/" + Repo + "/releases/latest?t=" + DateTime.UtcNow.Ticks);
                req.UserAgent = "GameOptimizer-Updater";
                req.Accept = "application/vnd.github+json";
                req.Headers["Cache-Control"] = "no-cache";
                req.Timeout = 15000;
                string json;
                using (var resp = req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    json = sr.ReadToEnd();
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                var rel = new OnlineRelease();
                object tag, body, assets;
                rel.Version = d.TryGetValue("tag_name", out tag) ? Normalize(tag as string) : null;
                rel.Notes = d.TryGetValue("body", out body) ? (body as string ?? "") : "";
                var m = Regex.Match(rel.Notes, @"SHA256:\s*([0-9a-fA-F]{64})");
                if (m.Success) rel.Sha256 = m.Groups[1].Value.ToLowerInvariant();
                var sm = Regex.Match(rel.Notes, @"Подпись обновления:\s*([A-Za-z0-9+/=]{100,})");
                if (sm.Success) rel.Signature = sm.Groups[1].Value;
                if (d.TryGetValue("assets", out assets) && assets is IEnumerable)
                {
                    foreach (var a in (IEnumerable)assets)
                    {
                        var ad = a as IDictionary<string, object>;
                        if (ad == null) continue;
                        object name, url, size;
                        if (!ad.TryGetValue("name", out name) || !string.Equals(name as string, ExeName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (ad.TryGetValue("browser_download_url", out url)) rel.Url = url as string;
                        if (ad.TryGetValue("size", out size)) { try { rel.Size = Convert.ToInt64(size); } catch { } }
                    }
                }
                if (rel.Version == null || rel.Url == null) { error = "в последнем выпуске нет файла " + ExeName; return null; }
                // скачиваем только с GitHub этого проекта и только с контрольной суммой
                Uri u;
                if (!Uri.TryCreate(rel.Url, UriKind.Absolute, out u) || u.Scheme != Uri.UriSchemeHttps ||
                    !u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                    !u.AbsolutePath.StartsWith("/" + Repo + "/releases/download/", StringComparison.OrdinalIgnoreCase))
                { error = "ссылка на файл обновления ведёт не туда — обновление отменено"; return null; }
                if (rel.Sha256 == null) { error = "в описании выпуска нет контрольной суммы — без неё обновлять небезопасно"; return null; }
                if (UpdateSignature.Required && rel.Signature == null) { error = "у выпуска нет подписи разработчика — это может быть подделка, обновление отменено"; return null; }
                if (rel.Size > 100L * 1024 * 1024) { error = "файл обновления подозрительно большой — обновление отменено"; return null; }
                return rel;
            }
            catch (WebException ex)
            {
                var hr = ex.Response as HttpWebResponse;
                error = hr != null && hr.StatusCode == HttpStatusCode.NotFound ? "на GitHub пока нет выпусков" : "нет связи с GitHub (" + ex.Message + ")";
                return null;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        // Скачать новую версию, проверить её и поставить на место текущей. Вызывать НЕ из потока окна.
        // step — какой шаг начался: 0 — скачивание, 1 — проверка, 2 — обмен файлов; progress — сколько скачано; stop — передумали.
        // Возвращает прежний файл программы: он отодвинут в сторону, и его ещё можно вернуть
        public static string DownloadAndInstall(OnlineRelease rel, Action<int> step, Action<double, string> progress, CancellationToken stop)
        {
            string fresh = Path.Combine(Dir, "GameOptimizer.new.exe");
            step(0);
            Download(rel, fresh, progress, stop, delegate { step(1); });
            step(2);
            try { stop.ThrowIfCancellationRequested(); return Swap(fresh, ExeOnDisk); }
            catch
            {
                try { File.Delete(fresh); } catch { }
                throw;
            }
        }

        // Скачать файл и проверить его: размер, контрольная сумма, подпись разработчика, версия внутри. downloaded — скачан, началась проверка.
        // Что-то не так, связь оборвалась или передумали — файл удаляется: непроверенное рядом с программой не остаётся
        public static void Download(OnlineRelease rel, string file, Action<double, string> progress, CancellationToken stop = default(CancellationToken), Action downloaded = null)
        {
            EnableTls();
            try { File.Delete(file); } catch { }
            try
            {
                byte[] hash = DownloadTo(rel, file, progress, stop);
                stop.ThrowIfCancellationRequested();
                if (downloaded != null) downloaded();
                stop.ThrowIfCancellationRequested();   // «Отмену» могли нажать в последний миг, пока шаг ждал своей галочки
                CheckFile(rel, file, hash);
            }
            catch
            {
                try { File.Delete(file); } catch { }
                throw;
            }
        }

        // Возвращает SHA-256 скачанного
        static byte[] DownloadTo(OnlineRelease rel, string file, Action<double, string> progress, CancellationToken stop)
        {
            var req = (HttpWebRequest)WebRequest.Create(rel.Url);
            req.UserAgent = "GameOptimizer-Updater";
            req.Timeout = 30000;
            req.ReadWriteTimeout = 30000;
            using (stop.Register(req.Abort))   // передумали — не ждём ответа сервера
            using (var resp = req.GetResponse())
            using (var input = resp.GetResponseStream())
            using (var output = File.Create(file))
            using (var sha = SHA256.Create())
            {
                long total = resp.ContentLength > 0 ? resp.ContentLength : rel.Size;
                long done = 0;
                var buf = new byte[65536];
                var sw = Stopwatch.StartNew();
                long lastReport = -1000;
                int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    if (done + n > 100L * 1024 * 1024) throw new IOException("файл обновления подозрительно большой — обновление отменено");
                    output.Write(buf, 0, n);
                    sha.TransformBlock(buf, 0, n, null, 0);
                    done += n;
                    if (sw.ElapsedMilliseconds - lastReport >= 200)
                    {
                        lastReport = sw.ElapsedMilliseconds;
                        double speed = done / 1048576.0 / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                        progress(total > 0 ? (double)done / total : -1,
                            total > 0 ? string.Format("{0:N1} из {1:N1} МБ · {2:N1} МБ/с", done / 1048576.0, total / 1048576.0, speed)
                                      : string.Format("{0:N1} МБ · {1:N1} МБ/с", done / 1048576.0, speed));
                    }
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                progress(1, string.Format("{0:N1} МБ", done / 1048576.0));
                if (total > 0 && done != total) throw new IOException("файл скачался не полностью");
                return sha.Hash;
            }
        }

        static void CheckFile(OnlineRelease rel, string file, byte[] hash)
        {
            if (rel.Sha256 == null) throw new IOException("нет контрольной суммы — обновление отменено");
            if (BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant() != rel.Sha256) throw new IOException("файл повреждён (контрольная сумма не совпала) — обновление отменено");
            // подпись разработчика: без неё файл не ставим (защита от подмены выпуска на GitHub)
            if (!UpdateSignature.Verify(hash, rel.Signature)) throw new IOException("подпись разработчика не совпала — это не официальная сборка, обновление отменено");
            // внутри файла — именно та версия, что объявлена (а не старая подписанная сборка под новым номером)
            string pv = "";
            try { pv = FileVersionInfo.GetVersionInfo(file).ProductVersion ?? ""; } catch { }
            int plus = pv.IndexOf('+');
            if (plus <= 0 || Normalize(pv.Substring(0, plus)) != Normalize(rel.Version))
                throw new IOException("внутри файла другая версия (" + (plus > 0 ? pv.Substring(0, plus) : "?") + ") — обновление отменено");
        }
    }

    // Полоса прогресса в стиле Windows 11: бегущая (пока ждём) или с процентами (при скачивании)
    class ProgressLine : Control
    {
        double value = -1;   // -1 — бегущая полоса
        float phase;
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer();

        public ProgressLine()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = Ui.Px(4);
            anim.Interval = 16;
            anim.Tick += delegate { phase = (phase + 0.012f) % 1.6f; if (value < 0) Invalidate(); };
            anim.Start();
        }

        public double Value { get { return value; } set { this.value = value; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            float h = Height;
            using (var track = Theme.Round(new RectangleF(0, h / 2 - 0.5f, Width, 1), 0.5f))
            using (var b = new SolidBrush(Color.FromArgb(70, 255, 255, 255))) g.FillPath(b, track);
            RectangleF bar;
            if (value < 0)
            {
                float w = Width * 0.4f;
                float x = (phase - 0.4f) * Width;
                bar = RectangleF.Intersect(new RectangleF(x, 0, w, h), new RectangleF(0, 0, Width, h));
            }
            else bar = new RectangleF(0, 0, (float)(Width * Math.Max(0, Math.Min(1, value))), h);
            if (bar.Width > 1)
                using (var p = Theme.Round(bar, h / 2))
                using (var b = new SolidBrush(Theme.AccentInk)) g.FillPath(b, p);
        }

        protected override void Dispose(bool disposing) { if (disposing) anim.Dispose(); base.Dispose(disposing); }
    }
}
