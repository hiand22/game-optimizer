using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VrOptimizer
{
    // Проверка файлов программы: всё ли на месте и ведёт куда надо — ярлыки, запись в «Установленных приложениях»,
    // автозапуск, файлы настроек. Что можно — чинит сам (без вопросов: это только файлы самой программы).
    static class SelfCheck
    {
        public class Line { public string Kind, Text; public Line(string k, string t) { Kind = k; Text = t; } }

        // fix — чинить; quiet — вернуть только то, что починено или сломано (для проверки при запуске)
        public static List<Line> Run(bool fix)
        {
            var res = new List<Line>();
            Action<string, string> add = (k, t) => res.Add(new Line(k, t));
            string exe = Application.ExecutablePath, dir = Updater.Dir;

            // 1. Где лежит программа
            if (Install.UsersCanWrite(dir))
                add("warn", "Программа лежит в папке, куда может писать любая программа, — её файл можно подменить. Перенеси её в Program Files («Настройки» → «Перенести в Program Files»).");
            else add("ok", "Программа лежит в защищённой папке: " + dir);

            // 2. Запись в «Установленных приложениях»
            string reg = Install.InstalledDir();
            if (reg == null) add("info", "Программа запущена без установщика — в «Установленных приложениях» её нет (это нормально для переносной копии).");
            else if (Install.SameDir(reg, dir))
            {
                if (Install.InstalledVersion() != BuildInfo.Version)
                {
                    if (fix) { Install.SyncRegisteredVersion(); add("fixed", "Номер версии в «Установленных приложениях» исправлен на " + BuildInfo.Version + "."); }
                    else add("warn", "В «Установленных приложениях» указана старая версия.");
                }
                else add("ok", "Запись в «Установленных приложениях» в порядке (версия " + BuildInfo.Version + ").");
            }
            else if (!File.Exists(Path.Combine(reg, Updater.ExeName)) && !Install.UsersCanWrite(dir))
            {
                // запись ведёт туда, где программы уже нет, а эта копия лежит в защищённой папке — запись на неё
                if (fix) { Install.Reregister(dir, exe); add("fixed", "Запись в «Установленных приложениях» вела на удалённую папку — исправлена."); }
                else add("warn", "Запись в «Установленных приложениях» ведёт на папку, где программы уже нет.");
            }
            else add("info", "В «Установленных приложениях» записана другая копия программы: " + reg);
            bool installedHere = reg != null && Install.SameDir(reg, dir);

            // 3. Ярлыки: «Пуск» и рабочий стол, если ведут на несуществующий файл программы — на эту
            foreach (var lnk in new[] { Install.StartLnk, Install.DesktopLnk })
            {
                string where = lnk == Install.StartLnk ? "«Пуск»" : "рабочий стол";
                string target = Install.ShortcutTarget(lnk);
                if (target == null)
                {
                    if (lnk == Install.StartLnk && installedHere)
                    {
                        if (fix) { try { Install.CreateShortcut(lnk, exe, dir); add("fixed", "Ярлык в «Пуске» был удалён — создан заново."); } catch { add("warn", "Нет ярлыка в «Пуске»."); } }
                        else add("warn", "Нет ярлыка в «Пуске».");
                    }
                    continue;
                }
                if (Install.SameDir(target, exe)) { add("ok", "Ярлык (" + where + ") ведёт на эту программу."); continue; }
                bool ours = string.Equals(Path.GetFileName(target), Updater.ExeName, StringComparison.OrdinalIgnoreCase);
                if (ours && !File.Exists(target) && installedHere)
                {
                    if (fix) { try { Install.CreateShortcut(lnk, exe, dir); add("fixed", "Ярлык (" + where + ") вёл на удалённую копию — исправлен."); } catch { add("warn", "Ярлык (" + where + ") ведёт на удалённую копию."); } }
                    else add("warn", "Ярлык (" + where + ") ведёт на удалённую копию.");
                }
                else if (ours) add("info", "Ярлык (" + where + ") ведёт на другую копию: " + target);
            }

            // 4. Автозапуск
            try
            {
                string cmd = Autostart.TaskCommand();
                if (cmd != null)
                {
                    string note = fix ? Autostart.Repair() : null;
                    if (note != null) add("fixed", note);
                    else if (Install.SameDir(cmd, exe)) add("ok", "Автозапуск вместе с Windows включён и ведёт на эту программу.");
                    else add("warn", "Автозапуск ведёт на другую копию программы: " + cmd);
                }
            }
            catch { }

            // 5. Файлы настроек: испорченный файл (обрыв питания посреди записи) мешает запуску функций — откладываем в сторону
            try
            {
                bool anyBroken = false;
                if (Directory.Exists(Backup.DirPath))
                    foreach (var f in Directory.GetFiles(Backup.DirPath, "*.json"))
                    {
                        bool ok;
                        string text;
                        try { text = Util.ReadAllTextSafe(f); }
                        catch { anyBroken = true; add("warn", Lang.F("Файл настроек {0} занят другой программой — проверить его не вышло.", Path.GetFileName(f))); continue; }   // занят — не значит повреждён
                        if (text == null) continue;
                        try { new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 }.DeserializeObject(text); ok = true; }
                        catch { ok = false; }
                        if (ok) continue;
                        anyBroken = true;
                        string name = Path.GetFileName(f);
                        if (name.Equals("backup.json", StringComparison.OrdinalIgnoreCase))
                        {
                            add("warn", "Файл с копией прежних настроек (backup.json) повреждён — «Вернуть как было» может вернуть не всё.");
                            continue;
                        }
                        if (fix)
                        {
                            try { string broken = f + ".broken"; if (File.Exists(broken)) File.Delete(broken); File.Move(f, broken); add("fixed", "Файл настроек " + name + " был повреждён — убран (настройки этого раздела начнутся заново)."); }
                            catch { add("warn", "Файл настроек " + name + " повреждён."); }
                        }
                        else add("warn", "Файл настроек " + name + " повреждён.");
                    }
                if (!anyBroken) add("ok", "Файлы настроек читаются.");
            }
            catch { }

            // 6. Остатки после обновления
            try
            {
                var olds = Directory.GetFiles(dir, "GameOptimizer.old*.exe");
                if (olds.Length > 0)
                {
                    int left = 0;
                    if (fix) foreach (var o in olds) { try { File.Delete(o); } catch { left++; } }
                    if (fix && left == 0) add("fixed", "Удалены старые копии после обновления.");
                    else if (left > 0 || !fix) add("info", "Есть старые копии после обновления — удалятся при следующем запуске.");
                }
            }
            catch { }

            // 7. Что нужно программе от Windows
            int net = Convert.ToInt32(Reg.Get(@"HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", "Release") ?? 0);
            if (net >= 461808) add("ok", ".NET Framework 4.7.2 или новее — есть.");
            else if (net > 0) add("warn", "Старый .NET Framework — обнови Windows (Центр обновления), иначе часть функций может не работать.");
            bool wmi = false;
            try { wmi = Util.Wmi("SELECT Caption FROM Win32_OperatingSystem").Count > 0; } catch { }
            if (wmi) add("ok", "Служба WMI работает (нужна для температур и сведений о железе).");
            else add("warn", "Служба WMI не отвечает — температуры и сведения о железе могут не показываться. Помогает перезагрузка.");
            if (!File.Exists(Path.Combine(Environment.SystemDirectory, "powercfg.exe"))) add("warn", "Нет powercfg.exe — схемы питания менять не получится.");
            return res;
        }

        // При запуске: тихо чиним, в «Результат» — только если что-то исправили
        public static List<Line> OnStartup()
        {
            // новая версия (после обновления) — Windows должна перерисовать значок программы на ярлыках
            if (AppSettings.GetString("LastRunVersion") != BuildInfo.Version)
            {
                AppSettings.SetString("LastRunVersion", BuildInfo.Version);
                AppIcon.RefreshShellIcons();
            }
            return Run(true).Where(l => l.Kind == "fixed").ToList();
        }

        public static void Show()
        {
            Log.Head("Проверка файлов программы");
            var lines = Run(true);
            foreach (var l in lines) Log.Line(l.Text, l.Kind == "fixed" ? "ok" : l.Kind);
            int bad = lines.Count(l => l.Kind == "warn"), fixedN = lines.Count(l => l.Kind == "fixed");
            if (bad == 0) Log.Ok(fixedN > 0 ? "Готово: всё исправлено, программа в порядке." : "Всё в порядке.");
        }
    }
}
