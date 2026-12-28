using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;

namespace VrOptimizer
{
    // Установка драйвера PawnIO из установщика программы (только если включили переключатель, по умолчанию выключен).
    // Файл берём с официальной страницы GitHub (namazso/PawnIO.Setup) и сверяем SHA-256 с закреплённым значением:
    // без совпадения ничего не запускаем. Модули для Intel и AMD не скачиваем: они вшиты в программу (PawnIoCpu.EnsureModule).
    static class PawnIoInstaller
    {
        public const string SetupUrl = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";
        public const string SetupSha256 = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";

        // Установить драйвер, если его нет. Возвращает null при успехе, иначе текст причины.
        public static string Install(Action<string> say)
        {
            string dir = null;
            try
            {
                if (File.Exists(Path.Combine(PawnIoCpu.LibraryDir, "PawnIOLib.dll"))) return null;
                say("Скачиваю PawnIO…");
                byte[] setup = Download(SetupUrl, SetupSha256);
                // Установщик драйвера работает с правами администратора. Запускаем его из новой папки в Program Files: из временной
                // папки его или библиотеку рядом с ним могла бы подменить любая программа
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GameOptimizer-PawnIO-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "PawnIO_setup.exe");
                File.WriteAllBytes(path, setup);
                say("Ставлю PawnIO…");
                using (var p = Process.Start(new ProcessStartInfo(path, "-install -silent") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir }))
                {
                    if (!p.WaitForExit(300000)) return "установка PawnIO заняла слишком долго";
                    // 3010 — установлено, нужна перезагрузка
                    if (p.ExitCode != 0 && p.ExitCode != 3010) return "PawnIO не установился (код " + p.ExitCode + ")";
                }
                return null;
            }
            catch (Exception ex) { return ex.Message; }
            finally { try { if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }
        }

        // Скачать файл по https с официального адреса и проверить SHA-256
        static byte[] Download(string url, string expectedSha256)
        {
            Updater.EnableTls();
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "GameOptimizer-Installer";
            req.Timeout = 60000;
            req.ReadWriteTimeout = 60000;
            using (var resp = req.GetResponse())
            using (var input = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                input.CopyTo(ms);
                byte[] data = ms.ToArray();
                string hash;
                using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
                if (!string.Equals(hash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("файл с сайта не совпал с проверенным — установка отменена");
                return data;
            }
        }
    }
}
