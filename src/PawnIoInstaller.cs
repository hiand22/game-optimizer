using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;

namespace VrOptimizer
{
    // Установка PawnIO из установщика программы (только по галочке, по умолчанию выключена).
    // Файлы берём с официальных страниц GitHub (namazso/PawnIO.Setup и namazso/PawnIO.Modules) и сверяем SHA-256
    // с закреплёнными значениями. Без совпадения ничего не запускаем и не копируем.
    static class PawnIoInstaller
    {
        public const string SetupUrl = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";
        public const string SetupSha256 = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";
        public const string ModulesUrl = "https://github.com/namazso/PawnIO.Modules/releases/download/0.2.12/release_0_2_12.zip";
        public const string ModulesZipSha256 = "09698897CE19B92F1043A2E322CFCF0B1FE823E0B576971B178A65244FB0AF9D";
        public const string ModuleName = "IntelMSR.bin";

        // Установить драйвер (если его нет) и положить модуль рядом с программой. Возвращает null при успехе, иначе текст причины.
        public static string Install(string appDir, Action<string> say)
        {
            try
            {
                if (!File.Exists(Path.Combine(PawnIoCpu.LibraryDir, "PawnIOLib.dll")))
                {
                    say("Скачиваю PawnIO…");
                    byte[] setup = Download(SetupUrl, SetupSha256);
                    string path = Path.Combine(Path.GetTempPath(), "GameOptimizer-PawnIO_setup.exe");
                    File.WriteAllBytes(path, setup);
                    say("Ставлю PawnIO…");
                    var psi = new ProcessStartInfo(path, "-install -silent") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() };
                    using (var p = Process.Start(psi))
                    {
                        if (!p.WaitForExit(300000)) return "установка PawnIO заняла слишком долго";
                        // 3010 — установлено, нужна перезагрузка
                        if (p.ExitCode != 0 && p.ExitCode != 3010) return "PawnIO не установился (код " + p.ExitCode + ")";
                    }
                    try { File.Delete(path); } catch { }
                }

                say("Скачиваю модуль…");
                byte[] zip = Download(ModulesUrl, ModulesZipSha256);
                byte[] module = ReadEntry(zip, ModuleName);
                if (module == null) return "в архиве модуля нет " + ModuleName;
                if (!string.Equals(Hash(module), PawnIoCpu.ModuleSha256, StringComparison.OrdinalIgnoreCase)) return "модуль не совпал с проверенным";
                string dir = Path.Combine(appDir, "pawnio");
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, ModuleName), module);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        // Скачать файл по https с официального адреса и проверить SHA-256
        static byte[] Download(string url, string expectedSha256)
        {
            if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("адрес не официальный");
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
                if (!string.Equals(Hash(data), expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("файл с сайта не совпал с проверенным — установка отменена");
                return data;
            }
        }

        static byte[] ReadEntry(byte[] zip, string name)
        {
            using (var ms = new MemoryStream(zip))
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Read))
            {
                var entry = archive.Entries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
                if (entry == null) return null;
                using (var s = entry.Open())
                using (var outMs = new MemoryStream())
                {
                    s.CopyTo(outMs);
                    return outMs.ToArray();
                }
            }
        }

        static string Hash(byte[] data)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
        }
    }
}
