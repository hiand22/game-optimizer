using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace VrOptimizer
{
    // Самопроверка «DLSS 5 в играх»: установка, обновление, сбой посередине и удаление на временной папке вместо игры
    static class Dlss5Tests
    {
        static string root;

        static string Write(string dir, string rel, string text)
        {
            string p = Path.Combine(dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, text);
            return p;
        }

        // Содержимое папки целиком: по нему видно, вернулось ли всё как было
        static string Snapshot(string dir)
        {
            var all = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).Select(f => f.Substring(dir.Length) + "=" + File.ReadAllText(f));
            var dirs = Directory.GetDirectories(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).Select(f => f.Substring(dir.Length) + "\\");
            return string.Join("|", dirs.Concat(all));
        }

        static KeyValuePair<string, string> F(string rel, string src) { return new KeyValuePair<string, string>(rel, src); }

        public static void Run(Action<bool, string> check)
        {
            root = Path.Combine(Path.GetTempPath(), "go-dlss5-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Lists(check);
                Files(check);
                Installer(check);
                Danger(check);
                Reports(check);
                Suitable(check);
                Cards(check);
            }
            finally { try { Directory.Delete(root, true); } catch { } }
        }

        static void Lists(Action<bool, string> check)
        {
            const string json = "{\"games\":[\"Hogwarts Legacy\",\"  \",\"Cyber Test Game\"],\"announced\":[\"Starfield\"]}";
            var live = Dlss5List.Parse(json);
            check(live.Count == 2 && Dlss5List.Has(live, "Hogwarts Legacy Deluxe Edition") && !Dlss5List.Has(live, "Cyberpunk 2077"), "dlss5 list: parse and match by name");
            check(Dlss5List.Parse(json, "announced").SequenceEqual(new[] { "Starfield" }), "dlss5 list: announced games are kept apart");
            check(NvTech.Dlss5Games.Contains("NBA 2K27") && !NvTech.Dlss5Games.Intersect(NvTech.Dlss5Announced).Any() && !Dlss5List.Has(Dlss5List.BuiltIn, "Starfield"),
                  "dlss5 list: an announced game is not called ready");
        }

        static void Files(Action<bool, string> check)
        {
            string d = Path.Combine(root, "sig");
            // настоящая подпись: explorer.exe подписан Microsoft; один изменённый байт — и подписи больше нет
            string signed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            string who = FileSignature.Signer(signed) ?? "";
            Directory.CreateDirectory(d);
            string broken = Path.Combine(d, "broken.exe");
            var bytes = File.ReadAllBytes(signed);
            bytes[bytes.Length / 2] ^= 1;
            File.WriteAllBytes(broken, bytes);
            check(who.StartsWith("Microsoft") && FileSignature.Signer(broken) == null, "file signature: a real one is read (" + who + "), a changed file is refused");
            string fake = Write(d, Dlss5Model.FileName, "not a model");
            var i = Dlss5Model.Check(fake);
            check(i.Gens == null && !i.Nvidia && !i.Fits(5), "dlss5 model: an unknown file does not fit any card");

            // файл модели находится в папке игры, в другой игре и в архиве; незнакомый не берётся
            string game = Path.Combine(root, "find", "Game"), other = Path.Combine(root, "find", "Other"), dl = Path.Combine(root, "find", "Downloads");
            Write(other, "Other-Win64-Shipping.exe", "x");
            Directory.CreateDirectory(game); Directory.CreateDirectory(dl);
            File.WriteAllBytes(Path.Combine(other, Dlss5Model.FileName), new byte[2 * 1024 * 1024]);
            using (var z = new ZipArchive(File.Create(Path.Combine(dl, "OptiScaler DLSS 5 test.zip")), ZipArchiveMode.Create))
            using (var s = z.CreateEntry("sub/" + Dlss5Model.FileName).Open()) s.Write(new byte[2000], 0, 2000);
            using (var z = new ZipArchive(File.Create(Path.Combine(dl, "holiday photos.zip")), ZipArchiveMode.Create))
            using (var s = z.CreateEntry(Dlss5Model.FileName).Open()) s.Write(new byte[2000], 0, 2000);
            var places = Dlss5Model.Find(game, new[] { new GameInfo { Name = "Other", Dir = other } }, dl);
            check(places.Count == 2 && places[0].Entry == null && places[1].Entry == "sub/" + Dlss5Model.FileName, "dlss5 model: searched in games and mod archives, other archives are not opened (" + places.Count + ")");
            var no = new List<string>(); Dlss5Model.Info info; Dlss5Model.Place from;
            check(Dlss5Model.Pick(places, 5, Path.Combine(root, "tmp"), null, no, out info, out from) == null && no.Count == 2, "dlss5 model: unknown files are not used, the reason is told");

            // своя сборка узнаётся по имени и подходит всем RTX; чужой архив берётся, только если своего нет
            var ours = DlssArchive.Parse("C:\\d\\OptiScaler-NR-RU.zip");
            var nexus = DlssArchive.Parse("C:\\d\\OptiScaler DLSS 5 NR for RTX 50 series 2533.zip");
            check(ours != null && ours.Ours && DlssArchive.Pick(new[] { nexus, ours }, "OptiScaler", 5) == ours && DlssArchive.Pick(new[] { nexus }, "OptiScaler", 5) == nexus &&
                  DlssArchive.Pick(new[] { nexus }, "OptiScaler", 4) == null, "mod archives: our build is recognised and preferred");
        }

        static void Installer(Action<bool, string> check)
        {
            string dir = Path.Combine(root, "inst", "Win64"), src = Path.Combine(root, "inst", "mod");
            Write(dir, "Game-Win64-Shipping.exe", "game"); Write(dir, "dxgi.dll", "reshade"); Write(dir, "nvngx.dll_dlssnr.dll", "old helper");
            string v1 = Write(src, "v1.dll", "mod-1"), v2 = Write(src, "v2.dll", "mod-2"), csv = Write(src, "menu.csv", "id;en;ru;uk;de"), x = Write(src, "x.dll", "xess"), y = Write(src, "y.dll", "new part"), ini = Write(src, "i.ini", "[DlssNr]\r\nEnabled=true");
            string before = Snapshot(dir);
            var said = new List<string>();
            Action<string, string> say = (t, k) => said.Add(k + ": " + t);
            string err;

            var set1 = new[] { F("dxgi.dll", v1), F("menu-strings.csv", csv), F("OptiScaler\\deep\\x.dll", x), F(ModInstaller.Ini, ini) };
            bool ok = ModInstaller.Install(dir, "OptiScaler", "v1", set1, new[] { "nvngx.dll_dlssnr.dll" }, say, out err);
            var rec = ModRecord.Load(dir);
            check(ok && File.ReadAllText(Path.Combine(dir, "dxgi.dll")) == "mod-1" && File.Exists(Path.Combine(dir, "OptiScaler", "deep", "x.dll")) && File.Exists(Path.Combine(dir, "menu-strings.csv")) &&
                  !File.Exists(Path.Combine(dir, "nvngx.dll_dlssnr.dll")) && rec != null && rec.Files.Count == 5 && rec.Version == "v1", "mod install: files, translation and the record are in place (" + err + ")");

            // обновление: новая версия dll, одного файла больше нет, один добавился; копия родного файла игры остаётся одна
            ok = ModInstaller.Install(dir, "OptiScaler", "v2", new[] { F("dxgi.dll", v2), F("menu-strings.csv", csv), F("new\\y.dll", y) }, new string[0], say, out err);
            rec = ModRecord.Load(dir);
            var baks = Directory.GetFiles(dir, "dxgi.dll.bak-*");
            check(ok && File.ReadAllText(Path.Combine(dir, "dxgi.dll")) == "mod-2" && baks.Length == 1 && File.ReadAllText(baks[0]) == "reshade" &&
                  !File.Exists(Path.Combine(dir, "OptiScaler", "deep", "x.dll")) && File.Exists(Path.Combine(dir, ModInstaller.Ini)) && rec.Version == "v2",
                  "mod update: old parts go away, the game's own file is still the backup (" + err + ")");

            // сбой посередине: на месте папки стоит файл — всё возвращается к версии 2
            Write(dir, "blocked", "a file, not a folder");
            string mid = Snapshot(dir);
            ok = ModInstaller.Install(dir, "OptiScaler", "v3", new[] { F("dxgi.dll", v1), F("fresh\\a.dll", x), F("blocked\\b.dll", y) }, new string[0], say, out err);
            check(!ok && Snapshot(dir) == mid && err.Contains(Lang.T("Всё вернул как было")), "mod install: a failure half-way puts everything back");
            File.Delete(Path.Combine(dir, "blocked"));
            // «Отмена» на каждом шаге по очереди, на обновлении, где человек сам правил файлы: всегда полный откат
            string cd = Path.Combine(root, "cancel", "Win64");
            Write(cd, "Game-Win64-Shipping.exe", "game"); Write(cd, "dxgi.dll", "reshade"); Write(cd, "nvngx.dll_dlssnr.dll", "old helper");
            string first = Snapshot(cd);
            ModInstaller.Install(cd, "OptiScaler", "v1", new[] { F("dxgi.dll", v1), F("OptiScaler\\x.dll", x) }, new[] { "nvngx.dll_dlssnr.dll" }, say, out err);
            Write(cd, "nvngx.dll_dlssnr.dll", "helper came back");
            mid = Snapshot(cd);
            int stops = 0;
            bool clean = true;
            for (int stop = 1; stop < 40; stop++)
            {
                int step = 0;
                ok = ModInstaller.Install(cd, "OptiScaler", "v2", new[] { F("dxgi.dll", v2), F("menu-strings.csv", csv), F("fresh\\y.dll", y) }, new[] { "nvngx.dll_dlssnr.dll" }, (t, k) => { if (++step == stop) throw new OperationCanceledException(); }, out err);
                if (ok) break;
                stops++;
                clean &= Snapshot(cd) == mid && err.StartsWith(Lang.T("установка отменена")) && err.Contains(Lang.T("Всё вернул как было"));
            }
            check(ok && clean && stops == 5, "mod install: cancelling at any step puts everything back (" + stops + " steps tried)");
            ModInstaller.Remove(cd, say);
            foreach (var extra in Directory.GetFiles(cd, "*.bak-*")) File.Delete(extra);   // копия вернувшегося помощника: её человек видит рядом с игрой
            check(Snapshot(cd) == first, "mod removal after an update: the very first files come back");

            bool all = ModInstaller.Remove(dir, say);
            check(all && Snapshot(dir) == before && !File.Exists(Path.Combine(dir, ModRecord.FileName)), "mod removal: the folder is exactly as before the first install");

            // настройки, которые человек поменял, остаются; изменённая dll не удаляется, и об этом сказано
            ModInstaller.Install(dir, "OptiScaler", "v1", set1, new string[0], say, out err);
            File.AppendAllText(Path.Combine(dir, ModInstaller.Ini), "\r\n; mine");
            File.WriteAllText(Path.Combine(dir, "dxgi.dll"), "changed by hand");
            said.Clear();
            all = ModInstaller.Remove(dir, say);
            rec = ModRecord.Load(dir);
            check(!all && File.Exists(Path.Combine(dir, ModInstaller.Ini)) && File.ReadAllText(Path.Combine(dir, "dxgi.dll")) == "changed by hand" && rec != null && rec.Files.Count == 1 && said.Any(l => l.StartsWith("warn: dxgi.dll")),
                  "mod removal: a file changed later stays and is reported");
            File.Delete(Path.Combine(dir, "dxgi.dll"));
            check(ModInstaller.Remove(dir, say) && File.ReadAllText(Path.Combine(dir, "dxgi.dll")) == "reshade", "mod removal: the second try restores the original");
        }

        static void Danger(Action<bool, string> check)
        {
            check(ModFiles.SafeRel("C:\\g", "OptiScaler\\a.dll") && !ModFiles.SafeRel("C:\\g", "..\\a.dll") && !ModFiles.SafeRel("C:\\g", "x\\..\\..\\a.dll") && !ModFiles.SafeRel("C:\\g", "C:\\w\\a.dll") &&
                  !ModFiles.SafeRel("C:\\g", "\\a.dll") && !ModFiles.SafeRel("C:\\g", "a.dll:stream") && !ModFiles.SafeRel("C:\\g", ""), "mod paths stay inside the game folder");

            // подделанная запись: чужие пути и чужие имена копий не принимаются
            string dir = Path.Combine(root, "forged", "Win64"), victim = Write(Path.Combine(root, "forged"), "victim.dll", "important");
            Write(dir, "a.dll", "a");
            string sha = ModFiles.Sha(victim);
            Write(dir, ModRecord.FileName, "{\"Mod\":\"x\",\"Files\":[{\"Rel\":\"..\\\\victim.dll\",\"Sha\":\"" + sha + "\",\"Bak\":null},{\"Rel\":\"a.dll\",\"Sha\":null,\"Bak\":\"..\\\\victim.dll\"}]}");
            ModInstaller.Remove(dir, (t, k) => { });
            check(ModRecord.Load(dir) == null && File.ReadAllText(victim) == "important", "a forged mod record cannot touch files outside the game folder");

            // папка-ссылка внутри игры: программа с правами администратора не пишет сквозь неё
            string real = Path.Combine(root, "link-target"), game = Path.Combine(root, "linked", "Win64");
            Directory.CreateDirectory(real); Write(game, "g.exe", "x");
            string o;
            Util.Run("cmd.exe", "/c mklink /J \"" + Path.Combine(game, "OptiScaler") + "\" \"" + real + "\"", out o);
            string part = Write(Path.Combine(root, "linked"), "p.dll", "p"), err;
            bool linked = Directory.Exists(Path.Combine(game, "OptiScaler"));
            bool ok = ModInstaller.Install(game, "m", "1", new[] { F("OptiScaler\\p.dll", part) }, new string[0], (t, k) => { }, out err);
            check(linked && !ok && Directory.GetFiles(real).Length == 0, "mod install refuses to write through a folder link");
            try { Directory.Delete(Path.Combine(game, "OptiScaler")); } catch { }

            string ac = Path.Combine(root, "ac");
            Write(ac, "Game\\Binaries\\g.exe", "x");
            bool clean = AntiCheat.FindIn(ac) == null;
            Write(ac, "Game\\EasyAntiCheat\\EasyAntiCheat_Setup.exe", "x");
            string be = Path.Combine(root, "be"); Write(be, "BattlEye\\BEService_x64.exe", "x");
            check(clean && AntiCheat.FindIn(ac) == "Easy Anti-Cheat" && AntiCheat.FindIn(be) == "BattlEye" && AntiCheat.Find(new GameInfo { Name = "Counter-Strike 2", Dir = root + "-no" }) != null, "anti-cheat is found by its files and by online games' names");
        }

        // Заголовок exe нужной разрядности: по нему программа решает, подойдёт ли мод
        static string WriteExe(string dir, string name, bool x64, bool net, int size)
        {
            var b = new byte[size];
            b[0] = (byte)'M'; b[1] = (byte)'Z'; b[0x3C] = 0x80;
            b[0x80] = (byte)'P'; b[0x81] = (byte)'E';
            b[0x84] = (byte)(x64 ? 0x64 : 0x4C); b[0x85] = (byte)(x64 ? 0x86 : 0x01);
            if (net) b[0x80 + 24 + 208] = 1;
            Directory.CreateDirectory(dir);
            string p = Path.Combine(dir, name);
            File.WriteAllBytes(p, b);
            return p;
        }

        // Что проверка скажет про игру на компьютере с этой видеокартой (настоящая на ответ не влияет)
        static List<string> Said(GameInfo g, string card = "NVIDIA GeForce RTX 5070")
        {
            var lines = new List<string>();
            var old = Log.Sink;
            Log.Sink = (t, k) => lines.Add(k + ": " + t);
            NvTech.NameForTest = card;
            try { DlssCheck.Run(g, new List<string> { "Other" }, new List<string>(), false); }
            finally { Log.Sink = old; NvTech.NameForTest = null; }
            return lines;
        }

        // Видеокарты без DLSS: раньше на GTX программа писала «игра работает со своей версией DLSS» и советовала мод, который сама же не ставит
        static void Cards(Action<bool, string> check)
        {
            string dir = Path.Combine(root, "cards", "Some Game");
            WriteExe(dir, "SomeGame.exe", true, false, 4 * 1024 * 1024);
            Write(dir, "nvngx_dlss.dll", "x");
            var g = new GameInfo { Name = "Some Game", Dir = dir };
            Func<string, string, bool> says = (card, what) => Said(g, card).Any(l => l.Contains(what));
            const string noDlss = "у тебя другая видеокарта", own = "со своей версией DLSS", install = "«Поставить…»", none = "Официального DLSS 5 в игре нет";
            check(!says("NVIDIA GeForce RTX 3060", noDlss) && says("NVIDIA GeForce RTX 3060", own) && says("NVIDIA GeForce RTX 3060", install), "dlss check: an RTX card, the game uses DLSS and the mod is offered");
            check(new[] { "NVIDIA GeForce GTX 1660 SUPER", "NVIDIA GeForce GTX 1060 6GB", "" }.All(c => says(c, noDlss) && says(c, none) && !says(c, own) && !says(c, install)), "dlss check: GTX and other cards have no DLSS, the mod is not offered");
            check(new[] { "NVIDIA RTX A2000 Laptop GPU", "Quadro RTX 4000", "NVIDIA TITAN RTX" }.All(c => !says(c, noDlss) && says(c, none) && says(c, own) && !says(c, install)), "dlss check: workstation RTX cards have DLSS, the mod is not offered");

            Func<string, bool, bool, bool> offer = (card, any, latest) => { NvTech.NameForTest = card; try { return DlssCheck.OfferLatest(any, latest); } finally { NvTech.NameForTest = null; } };
            check(offer("NVIDIA GeForce RTX 2060", true, false) && offer("Quadro RTX 4000", true, false) && !offer("NVIDIA GeForce RTX 2060", true, true) && !offer("NVIDIA GeForce RTX 2060", false, false) &&
                  !offer("NVIDIA GeForce GTX 1080 Ti", true, false) && !offer("", true, false), "dlss check: the newest driver model is offered only where DLSS works");

            Func<string, string> tech = card =>
            {
                var lines = new List<string>();
                var old = Log.Sink;
                Log.Sink = (t, k) => lines.Add(t);
                NvTech.NameForTest = card;
                try { NvTech.ShowTech(null); }
                finally { Log.Sink = old; NvTech.NameForTest = null; }
                return string.Join("\n", lines);
            };
            const string gtx = "У видеокарт GTX нет DLSS";
            check(tech("NVIDIA GeForce GTX 1660 SUPER").Contains(gtx) && !tech("NVIDIA RTX A2000 Laptop GPU").Contains(gtx) && !tech("NVIDIA TITAN RTX").Contains(gtx) && !tech("NVIDIA GeForce RTX 2060").Contains(gtx),
                  "NVIDIA features: only GTX cards are told they have no DLSS");

            var patched = new Dlss5Model.Info { Gens = new[] { 2, 3, 4, 5 } };
            check(!Dlss5Model.WhyNot(patched, 1).Contains("RTX") && !Dlss5Model.WhyNot(patched, 0).Contains("RTX") && Dlss5Model.WhyNot(new Dlss5Model.Info { Gens = new[] { 4 } }, 3).Contains("RTX 30"), "model file: a card without DLSS 5 is not called «RTX 10»");
        }

        // Каким играм мод не подходит: раньше программа советовала его и 32-битным, и тем, где нет ни DLSS, ни FSR, ни XeSS
        static void Suitable(Action<bool, string> check)
        {
            string bits = Path.Combine(root, "bits"), text = Write(bits, "text.exe", "MZ, but not a program");
            check(ExeBits.Of(WriteExe(bits, "a.exe", true, false, 1024)) == 64 && ExeBits.Of(WriteExe(bits, "b.exe", false, false, 1024)) == 32 && ExeBits.Of(WriteExe(bits, "c.exe", false, true, 1024)) == 0 &&
                  ExeBits.Of(text) == 0 && ExeBits.Of(null) == 0 && ExeBits.Of(Path.Combine(bits, "missing.exe")) == 0 && ExeBits.Of(System.Windows.Forms.Application.ExecutablePath) == 64,
                  "exe bits: 64, 32 and «cannot tell» are told apart");

            // рядом со старой игрой лежит 64-битный лаунчер, как у GTA IV
            string dir = Path.Combine(root, "suit", "Old Game");
            WriteExe(dir, "OldGame.exe", false, false, 4 * 1024 * 1024); WriteExe(dir, "PlayOldGame.exe", true, false, 200 * 1024);
            var g = new GameInfo { Name = "Old Game", Dir = dir };
            var look = DlssLook.Do(g, null, new List<string>());
            var said = Said(g);
            check(look.Only32 && look.Block != null && look.Block.Contains("32") && said.Any(l => l.Contains("игра 32-битная")) && !said.Any(l => l.Contains("«Поставить…»")), "a 32-bit game: the mod is not offered (" + (look.Block ?? "no reason") + ")");

            WriteExe(dir, "OldGame.exe", true, false, 4 * 1024 * 1024);
            look = DlssLook.Do(g, null, new List<string>());
            said = Said(g);
            check(!look.Only32 && look.Block == null && !look.Upscaler && said.Any(l => l.Contains("Мод вряд ли заработает")) && !said.Any(l => l.Contains("«Поставить…»")), "a game without DLSS, FSR and XeSS: says the mod will hardly work");

            Write(dir, "libxess.dll", "x");
            said = Said(g);
            check(DlssLook.Do(g, null, new List<string>()).Upscaler && said.Any(l => l.Contains("«Поставить…»")), "a game with XeSS: the mod is offered");

            string empty = Path.Combine(root, "not-loaded-yet");
            Directory.CreateDirectory(empty);
            check(!Profiles.HasFiles(empty) && !Profiles.HasFiles(empty + "-no") && Profiles.HasFiles(dir), "game list: an empty folder of a game that is not downloaded yet does not count");
        }

        static void Reports(Action<bool, string> check)
        {
            var when = new DateTime(2026, 12, 20, 9, 14, 0);
            var good = NrLog.Parse(new[] {
                "[08:09:20.794123] [W] OptiScaler v10.0.0-dev (144cc9d0) (20261220_070015) loaded",
                "[08:10:01.000000] [I] DlssNr_Dx12::State::EndGpuTiming DLSS-NR elapsed: 6.20 ms total, 5.99 ms model, 0.21 ms surrounding work (3%; intervals may include other GPU work)",
                "[08:10:05.000000] [I] DlssNr_Dx12::State::EndGpuTiming DLSS-NR elapsed: 6.40 ms total, 6.16 ms model, 0.26 ms surrounding work (4%; intervals may include other GPU work)" }, when);
            var bad = NrLog.Parse(new[] {
                "[08:09:20.794123] [I] DLSS-NR elapsed: 9.99 ms total, from an older run",
                "[08:09:20.794123] [W] OptiScaler v10.0.0-dev (144cc9d0) (20261220_070015) loaded",
                "[08:10:01.000000] [E] DlssNr_Dx12::State::Run DLSS-NR unavailable: the NVIDIA NGX driver does not provide Neural Rendering" }, when);
            check(good.Samples == 2 && Math.Abs(good.AvgMs - 6.3) < 1e-6 && good.Error == null && good.Build == "144cc9d0" && bad.Samples == 0 && bad.Error == "DLSS-NR unavailable: the NVIDIA NGX driver does not provide Neural Rendering",
                  "mod log: tells whether DLSS 5 really ran in the last game");
            check(DlssPlan.StartIni("ru").Contains("Language=2") && DlssPlan.StartIni("uk").Contains("Language=3") && DlssPlan.StartIni("de").Contains("Language=4") && DlssPlan.StartIni("en").Contains("Language=1") &&
                  DlssPlan.StartIni("ru").Contains("[DlssNr]\r\nEnabled=true"), "first settings: DLSS 5 on, the mod menu speaks the app's language");

            // свои настройки игрока не попадают в список файлов; перевод и модель попадают
            string mod = Path.Combine(root, "plan", "mod"), game = Path.Combine(root, "plan", "Win64"), tmp = Path.Combine(root, "plan", "tmp");
            Write(mod, "dxgi.dll", "d"); Write(mod, "menu-strings.csv", "c"); Write(mod, ModInstaller.Ini, "from the archive"); Write(mod, "setup_windows.bat", "no"); Directory.CreateDirectory(tmp);
            string model = Write(tmp, "model-0.dll", "m");
            Write(game, "Plan-Win64-Shipping.exe", "x");
            var st = ModState.Read(game);
            var fresh = DlssPlan.Files(mod, model, st, tmp, "uk").Select(f => f.Key).ToList();
            Write(game, ModInstaller.Ini, "mine");
            var again = DlssPlan.Files(mod, model, ModState.Read(game), tmp, "uk").Select(f => f.Key).ToList();
            check(fresh.Count == 4 && fresh.Contains("menu-strings.csv") && fresh.Contains(Dlss5Model.FileName) && fresh.Contains(ModInstaller.Ini) && again.Count == 3 && !again.Contains(ModInstaller.Ini),
                  "install plan: translation and model included, the player's settings are never replaced");

            // отчёт по игре с модом, но без модели: чего не хватает и что нажать
            Write(game, "renodx-test.addon64", "a");
            var lines = new List<string>();
            var old = Log.Sink;
            Log.Sink = (t, k) => lines.Add(k + ": " + t);
            try { DlssCheck.Run(new GameInfo { Name = "Plan Game", Dir = Path.GetDirectoryName(game) }, new List<string> { "Other" }, new List<string>(), false); }
            finally { Log.Sink = old; }
            check(lines.Any(l => l.StartsWith("bad: ") && l.Contains(Dlss5Model.FileName)) && lines.Any(l => l.Contains("renodx-test.addon64")), "game check: says that the model file is missing (" + lines.Count + " lines)");
            var look = DlssLook.Do(new GameInfo { Name = "Plan Game", Dir = Path.GetDirectoryName(game) }, null, new List<string>());
            // файл модели без мода: это догадка, а не «игра официальная» — выбор остаётся за человеком
            string signedDir = Path.Combine(root, "byfile", "Win64");
            Write(signedDir, "Some-Win64-Shipping.exe", "x"); Write(signedDir, Dlss5Model.FileName, "left from an old mod");
            var guess = DlssLook.Do(new GameInfo { Name = "Some", Dir = Path.GetDirectoryName(signedDir) }, null, new List<string>());
            check(guess.Official == null && DlssLook.Do(new GameInfo { Name = "Some", Dir = Path.GetDirectoryName(signedDir) }, null, new List<string> { "Some" }).ByFile == false, "before install: an unsigned leftover file does not make the game official");
            check(look.Folder == game && look.Block != null && look.Block.Contains("RenoDx") && look.Official == null, "before install: RenoDx already in the game blocks a second mod");
        }
    }
}
