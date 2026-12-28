using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Программа днями живёт у часов. Окно, которое открыли и закрыли много раз, не должно оставлять после себя картинки, кисти, шрифты
    // (Windows даёт программе не больше 10 000) и самого себя в памяти
    static class LeakTests
    {
        [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr process, int kind);   // 0 — картинки, кисти и шрифты, 1 — окна
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);

        const int Times = 10;

        public static void Run(Action<bool, string> check)
        {
            // сначала — что проверка вообще видит утечку: окно, которое кто-то запомнил, и картинка, которую забыли удалить
            string kept, lost;
            var list = new List<Form>();
            var handles = new List<IntPtr>();
            bool one = Clear(() => { var f = new Form(); list.Add(f); return f; }, out kept);
            bool two = Clear(() => { using (var b = new Bitmap(4, 4)) handles.Add(b.GetHbitmap()); return new Form(); }, out lost);
            foreach (var h in handles) DeleteObject(h);
            check(!one && !two, "windows leave nothing behind: a kept window and a lost picture are noticed — " + kept + "; " + lost);
            list.Clear();

            Repeat(check, "PC check", () => CheckTests.Window("bad"));
            Repeat(check, "sensors", () => new SensorsWindow(() => 20) { NoSave = true, StartTab = 1, HoldForTest = true });
            Repeat(check, "graphics card", () => new SensorsWindow(() => 20) { NoSave = true, StartTab = 0, HoldForTest = true });
            Repeat(check, "3D", Scene);
            Repeat(check, "update", () => new UpdateForm(new OnlineRelease { Version = "99.1", Size = 3460301, Notes = "- x" }, null, null));
            Repeat(check, "uninstall", () => new UninstallForm(new List<UninstallItem> { new UninstallItem("\uE71D", "Программа", folder: @"C:\Test") }, new List<UninstallItem>(), () => false, (keep, step) => ""));
        }

        public static void Dialogs(Action<bool, string> check)
        {
            Repeat(check, "game report", () => new GameReportWindow(GameReport.Build("x", "quality", DateTime.Now.AddMinutes(-73), DateTime.Now, new SessionStats(), null)));
            Repeat(check, "change journal", () => new ChangeJournalWindow(ChangeJournal.Build(new Backup { PowerPlanNew = "x" })));
            Repeat(check, "manual tuning", () => new TuneDialog(null, OcPresets.For("RTX 5070"), "RTX 5070", true));
            Repeat(check, "color", () => new ColorPickerDialog(Color.SeaGreen));
            Repeat(check, "text", () => new TextDialog("Конфиденциальность", Privacy.Text, "Открыть на GitHub", Privacy.PageUrl));
            Repeat(check, "report a problem", () => new ReportDialog("x"));
            Repeat(check, "buttons", () => new ButtonsDialog("Разогнать автоматически", "x", new[] { "Отмена" }, 0));
        }

        // Всё трёхмерное сразу: компьютер, ноутбук, шлем и сцена раздела «VR»
        static Form Scene()
        {
            var f = new Form { ClientSize = new Size(Ui.Px(900), Ui.Px(700)), BackColor = Theme.Bg };
            var vr = new VrSceneCard { Dock = DockStyle.Top, Height = Ui.Px(260) };
            vr.SetPc(new PcSummary { Platform = "x", Gpu = "RTX 5070" });
            var hero = new HeroCard(new Model3DView { Mesh = Model3DFactory.Notebook() }) { Dock = DockStyle.Top, Height = Ui.Px(200) };
            hero.Say("x", "x", "x");
            f.Controls.Add(hero);
            f.Controls.Add(vr);
            return f;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference Once(Func<Form> make)
        {
            using (var f = make())
            {
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(-30000, -30000);
                f.ShowInTaskbar = false;
                f.Show();
                for (int i = 0; i < 3; i++) { Application.DoEvents(); Thread.Sleep(10); }
                f.Close();
                Application.DoEvents();
                return new WeakReference(f);
            }
        }

        static void Repeat(Action<bool, string> check, string name, Func<Form> make)
        {
            string found;
            check(Clear(make, out found), "windows leave nothing behind: " + name + ", " + Times + " times — " + found);
        }

        static bool Clear(Func<Form> make, out string found)
        {
            for (int i = 0; i < 2; i++) Once(make);   // шрифты, значки и модели запоминаются один раз на всю программу — это не утечка
            Clean();
            int gdi = GetGuiResources(GetCurrentProcess(), 0), user = GetGuiResources(GetCurrentProcess(), 1);
            var seen = new List<WeakReference>();
            for (int i = 0; i < Times; i++) seen.Add(Once(make));
            int rough = GetGuiResources(GetCurrentProcess(), 0) - gdi;
            Clean();
            gdi = GetGuiResources(GetCurrentProcess(), 0) - gdi;
            user = GetGuiResources(GetCurrentProcess(), 1) - user;
            int alive = seen.Count(w => w.IsAlive);
            found = "pictures " + gdi + " (" + rough + " before cleaning), windows " + user + ", still in memory " + alive;
            return gdi < Times / 2 && user < Times / 2 && alive <= 1;
        }

        static void Clean()
        {
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); Application.DoEvents(); }
        }
    }
}
