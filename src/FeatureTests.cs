using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Xml;

namespace VrOptimizer
{
    // Самопроверка новых функций: значок, автозапуск, отчёт после игры, очистка кэша, VR, проверка файлов.
    // Настоящие настройки не меняются: всё, что пишет, — во временной папке.
    static class FeatureTests
    {
        public static string Run()
        {
            var sb = new StringBuilder();
            int fail = 0;
            Action<bool, string> check = (ok, msg) => { sb.AppendLine((ok ? "PASS " : "FAIL ") + msg); if (!ok) fail++; };
            string tmp = Path.Combine(Path.GetTempPath(), "game-optimizer-feature-test-" + Process.GetCurrentProcess().Id);
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
            Directory.CreateDirectory(tmp);
            string oldBackupDir = Backup.OverrideDir;
            try
            {
                // --- значок
                var i16 = AppIcon.Load(16); var i0 = AppIcon.Load(0);
                check(i16 != null && i16.Width == 16 && i0 != null, "app icon from resource: 16px=" + (i16 != null ? i16.Width.ToString() : "null") + " all=" + (i0 != null));

                // --- автозапуск: описание задачи (без регистрации) и текущее состояние
                var xml = new XmlDocument();
                xml.LoadXml(Autostart.BuildXml(@"C:\Program Files\Игровой оптимизатор\GameOptimizer.exe", "S-1-5-21-1-2-3-1001"));
                var ns = new XmlNamespaceManager(xml.NameTable); ns.AddNamespace("t", "http://schemas.microsoft.com/windows/2004/02/mit/task");
                string cmd = xml.SelectSingleNode("//t:Command", ns).InnerText, lvl = xml.SelectSingleNode("//t:RunLevel", ns).InnerText, arg = xml.SelectSingleNode("//t:Arguments", ns).InnerText;
                check(cmd == "\"C:\\Program Files\\Игровой оптимизатор\\GameOptimizer.exe\"" && lvl == "HighestAvailable" && arg == "--tray", "autostart task xml: cmd=" + cmd + " level=" + lvl + " args=" + arg);
                sb.AppendLine("autostart now: " + (Autostart.TaskCommand() ?? "off") + " | why not: " + (Autostart.WhyNot() ?? "-"));

                // --- отчёт после игры: искусственная игра — горячо, видеопамять кончилась, упор в процессор
                var st = new SessionStats();
                for (int k = 0; k < 60; k++)
                {
                    var s = new MonSnapshot { CpuUsage = 55, RamPct = 70, RamTotalGB = 32, Cores = new double[] { 99, 40, 30, 20 } };
                    s.Gpu = new GpuSample { Ok = true, Temp = 70 + k / 3.0, Util = 60, VramUsedMB = 7900, VramTotalMB = 8192, PowerW = 150 };
                    if (k > 40) s.Gpu.Throttle.Add("перегрев (аппаратно)");
                    st.Add(s, false, false);
                }
                var rep = GameReport.Build("Test Game", "fps", DateTime.Now.AddMinutes(-42), DateTime.Now, st, null);
                var kinds = string.Join(",", rep.Notes.Select(n => n[0]));
                check(rep.Notes.Any(n => n[0] == "warn" && n[1].Contains("грелась")) && rep.Notes.Any(n => n[1].Contains("Видеопамяти не хватало")) &&
                      rep.Notes.Any(n => n[1].Contains("сбрасывала частоты")) && rep.Notes.Any(n => n[1].Contains("упиралось в процессор")),
                      "game report notes: " + kinds + " | " + rep.Line);
                var round = GameReport.FromDict((IDictionary<string, object>)new JavaScriptSerializer().DeserializeObject(new JavaScriptSerializer().Serialize(rep.ToDict())));
                check(round.Game == rep.Game && round.Notes.Count == rep.Notes.Count && Math.Abs(round.MaxGpuTemp - rep.MaxGpuTemp) < 0.2 && round.Minutes == rep.Minutes,
                      "game report save/load: " + round.Line);
                var calm = new SessionStats();
                for (int k = 0; k < 40; k++) calm.Add(new MonSnapshot { CpuUsage = 20, RamPct = 40, Cores = new double[] { 30 }, Gpu = new GpuSample { Temp = 60, Util = 40 } }, false, false);
                var rep2 = GameReport.Build("Calm", "quality", DateTime.Now.AddMinutes(-5), DateTime.Now, calm, null);
                check(rep2.Notes.All(n => n[0] != "warn"), "calm game has no warnings: " + string.Join(" | ", rep2.Notes.Select(n => n[1])));

                // --- очистка кэша: удаляет только своё, по ссылке наружу не ходит
                string cache = Path.Combine(tmp, "cache"), outside = Path.Combine(tmp, "outside");
                Directory.CreateDirectory(Path.Combine(cache, "sub")); Directory.CreateDirectory(outside);
                File.WriteAllText(Path.Combine(cache, "a.bin"), new string('x', 1000));
                File.WriteAllText(Path.Combine(cache, @"sub\b.bin"), new string('y', 500));
                File.WriteAllText(Path.Combine(outside, "victim.txt"), "must stay");
                string junction = Path.Combine(cache, "link");
                string o;
                Util.Run(Util.SysPath("cmd.exe"), "/c mklink /J \"" + junction + "\" \"" + outside + "\"", out o);
                bool hasJunction = Directory.Exists(junction);
                var item = new CleanItem { Key = "test", Title = "test" };
                item.Dirs.Add(cache);
                int failed;
                long freed = Cleanup.Clean(item, out failed);
                check(!File.Exists(Path.Combine(cache, "a.bin")) && !File.Exists(Path.Combine(cache, @"sub\b.bin")) && File.Exists(Path.Combine(outside, "victim.txt")) && freed == 1500,
                      "cleanup: freed=" + freed + " failed=" + failed + " junction made=" + hasJunction + " victim kept=" + File.Exists(Path.Combine(outside, "victim.txt")));
                check(!Cleanup.SafeRoot(junction) || !hasJunction, "cleanup refuses a folder that is a link: " + !Cleanup.SafeRoot(junction));
                try { if (hasJunction) Directory.Delete(junction); } catch { }
                var items = Cleanup.Items();
                sb.AppendLine("cleanup items (read-only): " + string.Join("; ", items.Select(x => x.Key + "=" + Util.FormatSize(x.Bytes / 1048576.0) + " in " + x.Dirs.Count + " dirs")));

                // --- VR: модели шлемов
                var fams = new[] { "Oculus Quest2", "Meta Quest 3", "Meta Quest 3S", "eureka", "panther", "seacliff", "Valve Index", "Vive Pro 2", "quest2", "" };
                var want = new[] { "quest2", "quest3", "quest3s", "quest3", "quest3s", "questpro", "index", "vivepro2", "quest2", "" };
                var got = fams.Select(Headset.FamilyOf).ToArray();
                check(got.SequenceEqual(want), "headset families: " + string.Join(",", got));
                var hs = Headset.Detect();
                sb.AppendLine(string.Format("headset (real, read-only): found={0} family={1} name={2} conn={3} driver={4} hzNow={5} cableNow={6} seen={7} sources={8} battery={9}/{10} ctrls={11}",
                    hs.Found, hs.Family, hs.Name, hs.Connection, hs.Driver, hs.HzNow, hs.CableNow, hs.Seen, string.Join("+", hs.Sources), hs.BatteryL, hs.BatteryR, string.Join("+", hs.Controllers)));
                using (var art = HeadsetArt.Draw(hs.Family, 176, 112, !hs.Found)) check(art.Width == 176, "headset picture drawn");

                // --- OpenXR (только чтение)
                var rts = OpenXr.Runtimes();
                string act = OpenXr.Active();
                sb.AppendLine("openxr runtimes: " + string.Join("; ", rts.Select(r => r.Name + " = " + r.Path)) + " | active=" + act + " (" + (act == null ? "-" : OpenXr.FriendlyName(act)) + ")");
                check(string.IsNullOrEmpty(act) || OpenXr.IsKnownRuntime(act), "active openxr runtime is in the list");
                check(!OpenXr.IsKnownRuntime(@"C:\Windows\System32\drivers\etc\hosts") && !OpenXr.IsKnownRuntime(""), "unknown file is not accepted as openxr runtime");
                check(!Backup.IsAllowed(new RegEntry { Path = OpenXr.KeyPath, Name = "ActiveRuntime", Existed = true, Value = Path.Combine(tmp, "evil.json") }) &&
                      !Backup.IsAllowed(new RegEntry { Path = OpenXr.KeyPath, Name = "Other", Existed = false }),
                      "rollback will not set openxr to a planted file");

                // --- SteamVR: наборы и запись настроек на копии файла
                string real = Vr.VrSettingsPath();
                var all = SteamVrSettings.Load();
                double r0 = SteamVrSettings.Recommended(all, 2);
                sb.AppendLine("steamvr: file=" + (real ?? "-") + " now: " + (all == null ? "-" : SteamVrSettings.Current(all)) + " | recommended scale=" + r0 + " preset=" + SteamVrSettings.RecommendedPreset(r0));
                foreach (var p in SteamVrSettings.Presets)
                    sb.AppendLine("  plan " + p + ": " + string.Join(", ", SteamVrSettings.Plan(p, hs, r0).Select(kv => kv.Key + "=" + kv.Value)));
                string copy = Path.Combine(tmp, "steamvr.vrsettings");
                if (real != null && File.Exists(real)) File.Copy(real, copy);
                else File.WriteAllText(copy, "{\n   \"steamvr\" : {\n      \"supersampleScale\" : 1.2,\n      \"supersampleManualOverride\" : true\n   }\n}\n");
                string before = File.ReadAllText(copy);
                Vr.SettingsOverride = copy;
                Backup.OverrideDir = Path.Combine(tmp, "backup");
                if (Vr.SteamVrRunning()) sb.AppendLine("SKIP steamvr write test: SteamVR is running");
                else
                {
                    string e1 = SteamVrSettings.Apply(SteamVrSettings.Plan("smooth", hs, 1.5));
                    var after = SteamVrSettings.Section(SteamVrSettings.Load());
                    check(e1 == null && Vr.Val(after, "supersampleManualOverride") is bool && (bool)Vr.Val(after, "supersampleManualOverride") &&
                          Math.Abs(Convert.ToDouble(Vr.Val(after, "supersampleScale")) - 0.8) < 0.001 && Vr.Val(after, "enableHomeApp") is bool && !(bool)Vr.Val(after, "enableHomeApp"),
                          "steamvr preset written: " + (e1 ?? "ok") + " now " + SteamVrSettings.Current(SteamVrSettings.Load()));
                    string e2 = SteamVrSettings.Apply(SteamVrSettings.Plan("quality", hs, 1.5));   // второй раз — копия «как было» не перезаписывается
                    string e3 = SteamVrSettings.Restore();
                    var a = new JavaScriptSerializer().Serialize(new JavaScriptSerializer().DeserializeObject(before));
                    var b = new JavaScriptSerializer().Serialize(new JavaScriptSerializer().DeserializeObject(File.ReadAllText(copy)));
                    check(e2 == null && e3 == null && a == b && !SteamVrSettings.HasBackup, "steamvr restore gives the original settings back (" + (e2 ?? "ok") + "/" + (e3 ?? "ok") + ")");
                    check(File.ReadAllText(copy).Contains("\n   \"steamvr\" : {"), "steamvr file keeps its 3-space format");
                }

                // --- сводка о компьютере («Главное», «Мониторинг»)
                check(PcSummary.CleanCpu("Intel(R) Core(TM) Ultra 7 265F") == "Intel Core Ultra 7 265F" &&
                      PcSummary.CleanCpu("AMD Ryzen 7 7800X3D 8-Core Processor") == "AMD Ryzen 7 7800X3D" &&
                      PcSummary.CleanCpu("Intel(R) Core(TM) i5-8250U CPU @ 1.60GHz") == "Intel Core i5-8250U", "cpu names cleaned");
                check(PcSummary.ShortMaker("ASUSTeK COMPUTER INC.") == "ASUS" && PcSummary.ShortMaker("Micro-Star International Co., Ltd.") == "MSI" &&
                      PcSummary.ShortMaker("Acer") == "Acer", "maker names shortened");
                check(PcSummary.Bytes(2000398934016) == string.Format("{0:0.00} ТБ", 1.82) && PcSummary.Bytes(729.7 * 1073741824.0) == string.Format("{0:0.#} ГБ", 729.7),
                      "sizes: " + PcSummary.Bytes(2000398934016) + ", " + PcSummary.Bytes(729.7 * 1073741824.0));
                var pcs = PcSummary.Read();
                sb.AppendLine("pc summary: " + pcs.Platform + " | " + pcs.Cpu + " | " + pcs.Gpu + " | " + pcs.Ram + " | " + pcs.Storage + " | " + pcs.Windows + " | apps " + pcs.Apps);
                check(pcs.Cpu != "—" && pcs.Ram != "—" && pcs.Windows != "—" && pcs.Apps > 0, "pc summary read");
                long nrx, ntx;
                bool net = PcLive.NetTotals(out nrx, out ntx);
                var drv = PcLive.Drives();
                sb.AppendLine("live: uptime " + PcLive.UptimeText + " | processes " + PcLive.Processes() + " | services " + PcLive.RunningServices() +
                              " | net " + net + " " + PcSummary.Bytes(nrx) + "/" + PcSummary.Bytes(ntx) + " | drives " + string.Join(", ", drv.Select(d => d.Name + (d.System ? "*" : "") + " " + PcSummary.Bytes(d.Total - d.Free) + "/" + PcSummary.Bytes(d.Total))));
                check(PcLive.Uptime.TotalSeconds > 0 && PcLive.Processes() > 10 && PcLive.RunningServices() > 10 && drv.Any(d => d.System), "live counters work");

                // --- проверка файлов программы (только чтение)
                foreach (var l in SelfCheck.Run(false)) sb.AppendLine("  selfcheck [" + l.Kind + "] " + l.Text);
            }
            catch (Exception ex) { check(false, "EXCEPTION " + ex); }
            finally
            {
                Vr.SettingsOverride = null;
                Backup.OverrideDir = oldBackupDir;
                try { Directory.Delete(tmp, true); } catch { }
            }
            sb.AppendLine(fail == 0 ? "FEATURES: PASS" : "FEATURES: FAIL (" + fail + ")");
            return sb.ToString();
        }
    }
}
