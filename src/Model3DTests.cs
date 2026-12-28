using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Проверка 3D: модели целые, помещаются в окно при любом повороте, стекло и глубина рисуются верно,
    // на ноутбуке показывается ноутбук, а карточка «ПК и шлем» говорит правду о том, что найдено
    static class Model3DTests
    {
        class Portable : LaptopDevice { public override bool IsLaptop { get { return true; } } }
        class Desk : LaptopDevice { public override bool IsLaptop { get { return false; } } }

        // Готовая картинка: пиксели и помощники
        class Shot
        {
            public int W, H;
            public Color[] Px;
            public Color At(int x, int y) { return Px[y * W + x]; }
            public int Filled { get { return Px.Count(c => c.A > 0); } }
            // Рамка вокруг всего нарисованного
            public Rectangle Bounds()
            {
                int l = W, t = H, r = -1, b = -1;
                for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) if (At(x, y).A > 0) { l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); b = Math.Max(b, y); }
                return r < 0 ? Rectangle.Empty : Rectangle.FromLTRB(l, t, r + 1, b + 1);
            }
        }

        static Shot Take(Model3DView v, Mesh3D m, int w, int h)
        {
            using (var bmp = v.Render(m, w, h))
            {
                var s = new Shot { W = w, H = h, Px = new Color[w * h] };
                var data = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                var raw = new int[w * h];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0, raw, 0, raw.Length);
                bmp.UnlockBits(data);
                for (int i = 0; i < raw.Length; i++) s.Px[i] = Color.FromArgb(raw[i]);
                return s;
            }
        }

        static Shot Take(Mesh3D m, int w, int h, double yaw, double pitch, double spin = 0)
        {
            using (var v = new Model3DView { Yaw = yaw, Pitch = pitch }) { v.SpinForTest(spin); return Take(v, m, w, h); }
        }

        public static void Run(Action<bool, string> check)
        {
            var clock = Stopwatch.StartNew();
            var device = Laptop.Device;
            string pretend = Laptop.Pretend;
            try
            {
                Laptop.Pretend = null;
                Laptop.Device = new Desk();
                Models(check);
                Picture(check);
                Views(check);
                Cards(check);
            }
            finally { Laptop.Device = device; Laptop.Pretend = pretend; }
            check(clock.ElapsedMilliseconds < 20000, "3D: checks are quick");
        }

        // ---------- сами модели
        static void Models(Action<bool, string> check)
        {
            var all = new Dictionary<string, Mesh3D> { { "tower", Model3DFactory.Tower() }, { "laptop", Model3DFactory.Notebook() }, { "gpu", Model3DFactory.Gpu() } };
            foreach (var f in new[] { "", "quest2", "quest3", "questpro", "pico4", "index", "vive", "reverb", "beyond" }) all["headset " + f] = Model3DFactory.Headset(f);
            foreach (var link in new[] { "", "wifi", "cable", "none" }) all["scene " + link] = Model3DFactory.VrScene("quest2", link);
            var bad = new List<string>();
            foreach (var x in all)
            {
                var m = x.Value;
                int n = m.F.Count;
                if (n < 20 || n > 9000 || m.C.Count != n || m.UV.Count != n || m.Tex.Count != n || m.Lit.Any(i => i < 0 || i >= n)) bad.Add(x.Key + ": lists differ, " + n + " faces");
                if (m.F.Any(f => f.Length < 3 || f.Any(i => i < 0 || i >= m.V.Count))) bad.Add(x.Key + ": a face without a vertex");
                if (m.V.Any(p => p.Length != 3 || p.Any(c => double.IsNaN(c) || Math.Abs(c) > 10))) bad.Add(x.Key + ": a lost vertex");
                if (m.Spins.Any(s => s.From >= s.To || s.To > m.V.Count)) bad.Add(x.Key + ": a fan without blades");
                var normals = m.Normals();
                for (int i = 0; i < n; i++)
                    for (int k = 0; k < m.F[i].Length; k++)
                    {
                        double a = normals[i][k * 3], b = normals[i][k * 3 + 1], c = normals[i][k * 3 + 2];
                        if (!(Math.Abs(a * a + b * b + c * c - 1) < 1e-3)) { bad.Add(x.Key + ": face " + i + " has no direction"); i = n - 1; break; }
                    }
            }
            check(bad.Count == 0, "3D models: every face is whole and knows its direction" + (bad.Count == 0 ? " (" + string.Join(", ", all.Take(3).Select(x => x.Key + " " + x.Value.F.Count)) + ")" : ": " + string.Join("; ", bad.Take(5))));

            Laptop.Device = new Portable();
            bool notebook = Model3DFactory.Computer().Lit.Count == all["laptop"].Lit.Count && Model3DFactory.Computer().Spins.Count == 0;
            int inScene = Model3DFactory.VrScene("quest2", "").Spins.Count;
            Laptop.Device = new Desk();
            check(notebook && inScene == 0 && Model3DFactory.Computer().Spins.Count == 4 && all["scene "].Spins.Count == 4, "3D models: a laptop is shown as a laptop, a PC as a tower with fans, in the VR scene too");
            check(all["scene none"].C.Count(c => c.A < 60) > all["scene "].C.Count(c => c.A < 60) + 50 && all["scene wifi"].F.Count > all["scene "].F.Count && all["scene cable"].F.Count > all["scene "].F.Count,
                "3D scene: waves for Wi-Fi, a cord for the cable, a see-through headset when none is found");
        }

        // ---------- рисование
        static void Picture(Action<bool, string> check)
        {
            // модель видна целиком при любом повороте, и окно не пустует
            var bad = new List<string>();
            var list = new[] {
                new { Name = "tower", Mesh = Model3DFactory.Tower(), Size = new Size(144, 180), Pitch = 0.2 }, new { Name = "laptop", Mesh = Model3DFactory.Notebook(), Size = new Size(144, 180), Pitch = 0.35 },
                new { Name = "gpu", Mesh = Model3DFactory.Gpu(), Size = new Size(300, 148), Pitch = 0.3 }, new { Name = "gpu", Mesh = Model3DFactory.Gpu(), Size = new Size(420, 150), Pitch = 0.22 },
                new { Name = "headset", Mesh = Model3DFactory.Headset("quest2"), Size = new Size(176, 112), Pitch = 0.18 }, new { Name = "scene", Mesh = Model3DFactory.VrScene("quest2", "wifi"), Size = new Size(440, 234), Pitch = 0.3 } };
            foreach (var x in list)
            {
                double widest = 0, tallest = 0;
                for (int k = 0; k < 8; k++)
                {
                    var s = Take(x.Mesh, x.Size.Width, x.Size.Height, k * Math.PI / 4 + 0.2, x.Pitch);
                    var b = s.Bounds();
                    if (b.Left < 1 || b.Top < 1 || b.Right > s.W - 1 || b.Bottom > s.H - 1) bad.Add(x.Name + " " + x.Size + " turn " + k + ": cut " + b);
                    widest = Math.Max(widest, b.Width / (double)s.W);
                    tallest = Math.Max(tallest, b.Height / (double)s.H);
                }
                if (widest < 0.8 && tallest < 0.8) bad.Add(x.Name + " " + x.Size + ": too small, " + widest.ToString("0.00") + " × " + tallest.ToString("0.00"));
            }
            check(bad.Count == 0, "3D: every model fits its window at any turn and fills it" + (bad.Count == 0 ? "" : " — " + string.Join("; ", bad.Take(4))));

            // ближняя грань закрывает дальнюю, в каком бы порядке их ни добавили; сквозь стекло дальняя видна
            Func<bool, int, Shot> pair = (nearFirst, alpha) =>
            {
                var m = new Mesh3D { Ambient = 1 };
                Action near = () => m.Quad(new[] { -1.0, 1, 0.5 }, new[] { 1.0, 1, 0.5 }, new[] { 1.0, -1, 0.5 }, new[] { -1.0, -1, 0.5 }, Color.FromArgb(alpha, 255, 0, 0), true);
                if (nearFirst) near();
                m.Quad(new[] { -1.0, 1, -0.5 }, new[] { 1.0, 1, -0.5 }, new[] { 1.0, -1, -0.5 }, new[] { -1.0, -1, -0.5 }, Color.FromArgb(0, 0, 255), true);
                if (!nearFirst) near();
                return Take(m, 100, 100, 0, 0);
            };
            Color a1 = pair(true, 255).At(50, 50), a2 = pair(false, 255).At(50, 50), g1 = pair(true, 128).At(50, 50), g2 = pair(false, 128).At(50, 50);
            check(a1 == a2 && a1.R == 255 && a1.B == 0 && g1 == g2 && Math.Abs(g1.R - 128) < 3 && Math.Abs(g1.B - 127) < 3 && g1.A == 255, "3D: the nearer face wins in any order, glass lets the far one through (" + g1 + ")");
            var lone = new Mesh3D();
            lone.Quad(new[] { -1.0, 1, 0 }, new[] { 1.0, 1, 0 }, new[] { 1.0, -1, 0 }, new[] { -1.0, -1, 0 }, Color.FromArgb(100, 200, 200, 200), true);
            var over = Take(lone, 60, 60, 0, 0);
            check(Math.Abs(over.At(30, 30).A - 100) < 3 && over.At(0, 0).A == 0, "3D: glass over nothing stays see-through, empty places are transparent");

            // края сглажены: у повёрнутого квадрата есть полупрозрачные точки по краю
            var turned = new Mesh3D();
            turned.Quad(new[] { 0.0, 1, 0 }, new[] { 0.9, 0.1, 0 }, new[] { 0.0, -1, 0 }, new[] { -0.9, -0.1, 0 }, Color.White, true);
            check(Take(turned, 80, 80, 0, 0).Px.Count(c => c.A > 30 && c.A < 225) > 60, "3D: edges are smooth");

            // камера смотрит сверху: ближний предмет на полу ниже дальнего
            var floor = new Mesh3D { Ambient = 1 };
            floor.Box(0, 0, 1, 0.3, 0.1, 0.3, Color.FromArgb(255, 0, 0), true);
            floor.Box(0, 0, -1, 0.3, 0.1, 0.3, Color.FromArgb(0, 0, 255), true);
            var seen = Take(floor, 120, 120, 0, 0.4);
            Func<Func<Color, bool>, double> middle = f => { var at = Enumerable.Range(0, seen.Px.Length).Where(i => f(seen.Px[i])).ToList(); return at.Count == 0 ? double.NaN : at.Average(i => i / seen.W); };
            check(middle(c => c.R > 200) > middle(c => c.B > 200) + 10, "3D: the model is seen from above, like a thing on a turntable");

            // лопасти крутятся, корпус стоит
            var tower = Model3DFactory.Tower();
            var still = Take(tower, 160, 180, -0.9, 0.2);
            var spun = Take(tower, 160, 180, -0.9, 0.2, 0.35);
            int moved = Enumerable.Range(0, still.Px.Length).Count(i => Math.Abs(still.Px[i].R - spun.Px[i].R) + Math.Abs(still.Px[i].G - spun.Px[i].G) > 6);
            check(moved > 60 && moved < still.Filled / 4, "3D: only the fans turn (" + moved + " of " + still.Filled + " pixels)");

            // испорченная модель (не числа вместо вершин) ничего не ломает
            var broken = new Mesh3D();
            broken.Quad(new[] { double.NaN, 1, 0 }, new[] { 1.0, double.PositiveInfinity, 0 }, new[] { 1.0, -1, 0 }, new[] { -1.0, -1, 0 }, Color.White);
            bool ok = true;
            try { using (var v = new Model3DView { Size = new Size(50, 50), Mesh = broken }) using (var bmp = new Bitmap(50, 50)) v.DrawToBitmap(bmp, v.ClientRectangle); } catch (Exception) { ok = false; }
            check(ok, "3D: a broken model does not break the window");
        }

        // ---------- окно с моделью: рисует только когда надо и не держит лишнюю память
        static void Views(Action<bool, string> check)
        {
            using (var v = new Model3DView { Size = new Size(440, 234), Mesh = Model3DFactory.VrScene("quest2", "wifi"), Pitch = 0.3 })
            using (var bmp = new Bitmap(440, 234))
            {
                Action paint = () => v.DrawToBitmap(bmp, v.ClientRectangle);
                paint();
                int once = v.RendersForTest;
                for (int i = 0; i < 5; i++) paint();
                bool same = v.RendersForTest == once;
                v.Yaw += 0.1;
                paint();
                check(once == 1 && same && v.RendersForTest == 2 && !v.HoldsBuffers, "3D: a model at rest is not drawn again when the page scrolls, big buffers are let go (" + v.RendersForTest + ")");
                var clock = Stopwatch.StartNew();
                for (int i = 0; i < 10; i++) { v.Yaw += 0.1; paint(); }
                double ms = clock.ElapsedMilliseconds / 10.0;
                check(ms < 120, "3D: one frame of the VR scene takes " + ms.ToString("0.0") + " ms");
            }
        }

        // ---------- карточки
        static void Cards(Action<bool, string> check)
        {
            string old = Lang.Code;
            var bad = new List<string>();
            try
            {
                foreach (var code in Lang.Codes)
                {
                    Lang.UseForTest(code);
                    using (var f = new Form())
                    using (var c = new VrSceneCard())
                    {
                        f.Controls.Add(c);
                        if (ThreeD.On && c.ShownForTest != "/none") bad.Add(code + ": before the headset is found the scene shows " + c.ShownForTest);
                        c.SetPc(new PcSummary { Platform = "Acer Predator PO3-665_H810", Gpu = "GeForce RTX 5070 · 12 ГБ" });
                        foreach (var hs in new[] { new Headset { Found = true, Family = "quest2", Name = "Meta Quest 2", Connection = "Air Link (Wi-Fi)", WiFi = true }, new Headset { Found = true, Family = "index", Name = "Valve Index", Connection = "SteamVR (базовые станции)" },
                                                   new Headset { Found = true, Family = "quest3", Name = "Meta Quest 3", Connection = "Link (кабель)" }, new Headset(), null })
                        {
                            c.SetHeadset(hs);
                            string want = hs == null || !hs.Found ? "/none" : hs.Family + "/" + (hs.WiFi ? "wifi" : hs.Family == "quest3" ? "cable" : "");
                            if (c.ShownForTest != want) bad.Add(code + ": " + c.ShownForTest + " instead of " + want);
                            if (code != "ru" && LangTests.HasRussian(c.AccessibleName) && code != "uk") bad.Add(code + ": " + c.AccessibleName);
                            foreach (int w in new[] { 420, 619, 620, 760, 1500 })
                            {
                                c.Width = Ui.Px(w);
                                c.Height = c.HeightFor(c.Width);
                                c.PerformLayout();
                                if (ThreeD.On && !c.ClientRectangle.Contains(c.SceneForTest.Bounds)) bad.Add(code + " " + w + ": the scene leaves the card");
                                foreach (var t in c.TextsForTest())
                                    if (!c.ClientRectangle.Contains(t) || ThreeD.On && t.IntersectsWith(c.SceneForTest.Bounds)) bad.Add(code + " " + w + ": text at " + t);
                            }
                        }
                    }
                    using (var f = new Form())
                    using (var h = new HeroCard(new Model3DView { Mesh = Model3DFactory.Notebook() }))
                    {
                        f.Controls.Add(h);
                        h.Say(Lang.T("Ноутбук"), "ASUS ROG Strix G16 G614JV", Lang.T("Батарея 76 %, заряжается"), "", null, "Windows Power Mode: High Performance Plan", Lang.T("режимы — через прошивку ASUS (как в G-Helper)"));
                        foreach (int w in new[] { 420, 600, 760, 1400 })
                        {
                            h.Width = Ui.Px(w);
                            h.Height = h.HeightFor(h.Width);
                            h.PerformLayout();
                            var tags = h.TagsForTest;
                            if (tags.Count != 3) bad.Add(code + ": " + tags.Count + " tags instead of 3");
                            for (int i = 0; i < tags.Count; i++)
                                if (tags[i].Right > (h.Model.Visible || ThreeD.On ? h.Model.Left : h.Width) || tags.Skip(i + 1).Any(o => o.IntersectsWith(tags[i]))) bad.Add(code + " " + w + ": tag " + tags[i]);
                            if (tags.Last().Bottom + Ui.Px(60) > h.Height) bad.Add(code + " " + w + ": tags do not fit the height " + h.Height);
                        }
                    }
                }
            }
            finally { Lang.UseForTest(old); }
            check(bad.Count == 0, "3D cards: names, link and tags fit at any width in every language" + (bad.Count == 0 ? "" : " — " + string.Join("; ", bad.Take(5))));
        }
    }
}
