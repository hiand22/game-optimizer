using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

namespace VrOptimizer
{
    // Встроенные модели: шлемы, системный блок, ноутбук, видеокарта и сцена «ПК и шлем».
    // Размеры условные: рост системного блока и ширина ноутбука — около полутора единиц
    static class Model3DFactory
    {
        static readonly Color Case = Color.FromArgb(70, 78, 94), CaseDark = Color.FromArgb(44, 49, 60), Inside = Color.FromArgb(31, 35, 44), Metal = Color.FromArgb(150, 158, 172), Black = Color.FromArgb(24, 27, 34);

        // Цвет подсветки: p от 0 до 1 — от бирюзового через синий к фиолетовому (цвета значка программы), ярче, чем на фоне
        static Color Light(double p)
        {
            Color a = Color.FromArgb(46, 230, 196), b = Color.FromArgb(76, 146, 255), c = Color.FromArgb(150, 112, 255);
            p = Math.Max(0, Math.Min(1, p));
            return p < 0.5 ? Theme.Blend(a, b, (float)(p * 2)) : Theme.Blend(b, c, (float)(p * 2 - 1));
        }

        // По кругу: туда и обратно, без шва
        static Color Around(double p) { return Light(1 - Math.Abs(p * 2 - 1)); }

        static double[] P(double x, double y, double z) { return new[] { x, y, z }; }

        // ---------- системный блок: стеклянная боковина справа, внутри — плата, процессор с водянкой, память, видеокарта, блок питания
        public static Mesh3D Tower()
        {
            var own = ModelFiles.Load("tower");   // свой системный блок из models\tower.fbx, если он там есть и включён
            if (own != null) return own;
            var m = new Mesh3D { Ambient = 0.5 };
            const double X = 0.30, Y = 0.68, Z = 0.63;
            // корпус: стенки по отдельности, чтобы внутри было пусто
            m.Box(-X + 0.015, 0, 0, 0.03, Y * 2, Z * 2, Case);
            m.Box(0, Y - 0.02, 0, X * 2, 0.04, Z * 2, Case);
            m.Box(0, -Y + 0.02, 0, X * 2, 0.04, Z * 2, Case);
            m.Box(0, 0, -Z + 0.015, X * 2, Y * 2, 0.03, Case);
            m.Box(X - 0.015, 0, Z - 0.03, 0.03, Y * 2, 0.06, Case);
            m.Box(X - 0.015, 0, -Z + 0.02, 0.03, Y * 2, 0.04, Case);
            // сзади: разъёмы платы, решётка вентилятора, заглушки слотов, блок питания; слева — крышка на двух винтах
            const double back = -Z - 0.002;
            m.Box(-0.17, 0.33, back, 0.13, 0.46, 0.008, Color.FromArgb(108, 118, 136));
            for (int i = 0; i < 6; i++) m.Box(-0.17 + (i % 2 == 0 ? -0.028 : 0.026), 0.50 - i * 0.066, back - 0.004, i % 3 == 0 ? 0.034 : 0.044, 0.036, 0.006, Black);
            m.Ring(P(0.06, 0.38, back), P(0, 0, -1), 0, 0.165, 32, p => Black, false);
            for (int i = 1; i < 5; i++) m.Ring(P(0.06, 0.38, back - 0.003), P(0, 0, -1), i * 0.034, i * 0.034 + 0.010, 32, p => Case, false);
            for (int i = 0; i < 5; i++) m.Box(-0.04, 0.03 - i * 0.062, back, 0.36, 0.040, 0.008, i == 1 ? Metal : CaseDark);
            m.Box(0, -0.50, back, 0.50, 0.24, 0.008, CaseDark);
            for (int i = 0; i < 9; i++) m.Box(0.08, -0.42 - i * 0.021, back - 0.004, 0.26, 0.009, 0.004, Black);
            m.Box(-0.16, -0.50, back - 0.004, 0.09, 0.07, 0.006, Black);
            m.Box(-X - 0.001, 0, -0.02, 0.006, Y * 2 - 0.12, Z * 2 - 0.16, Color.FromArgb(76, 85, 102));
            foreach (int s in new[] { -1, 1 }) m.Cylinder(-X - 0.006, s * 0.52, -Z + 0.10, 0.018, 0.012, 1, 0, 0, 14, Metal, Metal);
            // решётка на крыше и кнопка питания
            for (int i = 0; i < 9; i++) m.Box(0, Y + 0.002, -0.44 + i * 0.085, 0.42, 0.004, 0.04, CaseDark);
            m.Cylinder(0.12, Y + 0.004, Z - 0.13, 0.026, 0.012, 0, 1, 0, 18, CaseDark, Light(0));
            foreach (int s in new[] { -1, 1 }) m.Box(s * 0.2, -Y - 0.02, 0, 0.07, 0.04, Z * 1.8, Black);

            // лицевая панель: рамка и три вентилятора за ней
            m.Box(0, 0, Z - 0.09, X * 2 - 0.06, Y * 2 - 0.08, 0.01, Black);
            foreach (int s in new[] { -1, 1 }) m.Box(s * (X - 0.03), 0, Z - 0.02, 0.06, Y * 2, 0.04, Case);
            foreach (int s in new[] { -1, 1 }) m.Box(0, s * (Y - 0.035), Z - 0.02, X * 2, 0.07, 0.04, Case);
            for (int i = 0; i < 3; i++)
            {
                double y = 0.405 - i * 0.405, p = i / 2.0;
                m.Fan(P(0, y, Z - 0.055), P(0, 0, 1), 0.195, 9, Color.FromArgb(74, 82, 98), Light(p));
                m.Ring(P(0, y, Z - 0.1), P(0, 0, -1), 0.165, 0.19, 32, q => Light(p), true);   // тот же свет изнутри
            }

            // материнская плата
            m.Box(-X + 0.045, 0.13, -0.17, 0.02, 0.92, 0.80, Color.FromArgb(28, 38, 50));
            m.Box(-X + 0.075, 0.53, -0.24, 0.05, 0.07, 0.36, Color.FromArgb(96, 106, 124));
            m.Box(-X + 0.075, 0.33, -0.49, 0.06, 0.36, 0.08, Color.FromArgb(96, 106, 124));
            m.Box(-X + 0.065, -0.20, 0.06, 0.03, 0.16, 0.16, Color.FromArgb(84, 94, 112));
            m.Box(-X + 0.066, 0.055, -0.20, 0.022, 0.05, 0.40, Color.FromArgb(84, 94, 112));

            // процессор: помпа водяного охлаждения со светящимся кольцом, две трубки к радиатору под крышей
            m.Cylinder(-0.17, 0.31, -0.25, 0.115, 0.13, 1, 0, 0, 32, Color.FromArgb(52, 58, 72), Color.FromArgb(24, 28, 36));
            m.Ring(P(-0.103, 0.31, -0.25), P(1, 0, 0), 0.082, 0.108, 36, Around, true);
            m.Ring(P(-0.103, 0.31, -0.25), P(1, 0, 0), 0.05, 0.082, 30, p => Color.FromArgb(60, Around(p)), true);
            m.Tube(Mesh3D.Curve(P(-0.12, 0.35, -0.17), P(-0.04, 0.40, -0.10), P(0.0, 0.50, -0.02), P(0.0, 0.575, 0.05)), 0.020, Black);
            m.Tube(Mesh3D.Curve(P(-0.12, 0.29, -0.16), P(0.0, 0.33, -0.04), P(0.05, 0.47, 0.06), P(0.05, 0.575, 0.12)), 0.020, Black);
            m.Box(0, 0.60, 0.02, 0.40, 0.05, 0.92, Color.FromArgb(46, 52, 64));
            m.Box(0.195, 0.572, 0.02, 0.012, 0.012, 0.90, Light(0.5), true);

            // память: четыре планки со светящимся верхом
            for (int i = 0; i < 4; i++)
            {
                double z = -0.055 + i * 0.042;
                m.Box(-0.175, 0.31, z, 0.12, 0.34, 0.018, Color.FromArgb(58, 64, 78));
                for (int k = 0; k < 6; k++) m.Box(-0.108, 0.31 + (2.5 - k) * 0.0567, z, 0.018, 0.0567, 0.020, Light(k / 5.0), true);
            }

            // видеокарта: лежит на плате поперёк, к стеклу — боком с подсветкой
            m.Box(0.0, -0.045, -0.15, 0.40, 0.022, 0.84, Color.FromArgb(118, 128, 146));
            m.Box(0.0, -0.115, -0.15, 0.40, 0.115, 0.84, Color.FromArgb(56, 63, 78));
            m.Box(0.202, -0.088, -0.17, 0.008, 0.026, 0.52, Light(0.35), true);
            m.Box(0.202, -0.145, -0.15, 0.006, 0.012, 0.80, Color.FromArgb(92, 102, 120));
            m.Box(0.12, -0.03, 0.08, 0.07, 0.03, 0.09, Black);
            m.Tube(Mesh3D.Curve(P(0.12, -0.02, 0.08), P(0.15, 0.08, 0.17), P(0.08, 0.02, 0.33), P(0.0, -0.20, 0.38), P(0.0, -0.42, 0.36)), 0.018, Color.FromArgb(196, 202, 214));

            // кожух блока питания снизу
            m.Box(0, -0.52, -0.03, X * 2 - 0.07, 0.24, 1.10, Color.FromArgb(52, 58, 72));
            m.Box(X - 0.034, -0.402, -0.03, 0.006, 0.010, 1.08, Light(0.9), true);
            for (int i = 0; i < 7; i++) m.Box(X - 0.034, -0.53, 0.16 + i * 0.045, 0.006, 0.12, 0.018, Black);

            // задний вентилятор на выдув
            m.Fan(P(0.03, 0.36, -Z + 0.05), P(0, 0, 1), 0.17, 7, Color.FromArgb(74, 82, 98), Light(1));

            // стекло: синеватое, с двумя полосами отражения
            double gx = X + 0.002;
            m.Quad(P(gx, Y - 0.05, Z - 0.065), P(gx, Y - 0.05, -Z + 0.045), P(gx, -Y + 0.05, -Z + 0.045), P(gx, -Y + 0.05, Z - 0.065), Color.FromArgb(26, 150, 186, 236), true);
            m.Quad(P(gx + 0.001, Y - 0.05, 0.42), P(gx + 0.001, Y - 0.05, 0.10), P(gx + 0.001, -Y + 0.05, -0.36), P(gx + 0.001, -Y + 0.05, -0.04), Color.FromArgb(16, 255, 255, 255), true);
            m.Quad(P(gx + 0.001, Y - 0.05, 0.03), P(gx + 0.001, Y - 0.05, -0.05), P(gx + 0.001, -Y + 0.05, -0.51), P(gx + 0.001, -Y + 0.05, -0.43), Color.FromArgb(16, 255, 255, 255), true);
            return m;
        }

        // ---------- игровой ноутбук: клавиатура с подсветкой, тачпад, светящаяся полоса спереди, на экране — рабочий стол
        public static Mesh3D Notebook()
        {
            var own = ModelFiles.Load("laptop");   // свой ноутбук из models\laptop.fbx, если он там есть и включён
            if (own != null) return own;
            var m = new Mesh3D { Ambient = 0.5 };
            const double W = 1.70, D = 1.16, H = 0.07;
            Color body = Color.FromArgb(78, 86, 102), deck = Color.FromArgb(58, 65, 78);
            // корпус: скруглённая плита, чуть уже книзу
            int from = m.V.Count;
            m.Loft(new List<List<double[]>> { Mesh3D.RoundedOutline(0, 0, W - 0.05, D - 0.05, 0.06, 1), Mesh3D.RoundedOutline(0, 0, W, D, 0.07, 1), Mesh3D.RoundedOutline(0, 0, W, D, 0.07, 1) }, new[] { 0, 0.03, H }, body, deck);
            m.Tilt(from, -Math.PI / 2, 0, 0);
            m.Box(0, H * 0.55, -D / 2 - 0.035, W * 0.86, H * 0.85, 0.10, Color.FromArgb(48, 54, 66));   // решётка охлаждения за экраном
            for (int i = 0; i < 22; i++) if (i < 8 || i > 13) m.Box(-0.66 + i * 0.0629, H * 0.55, -D / 2 - 0.087, 0.032, H * 0.5, 0.004, Black);
            foreach (int s in new[] { -1, 1 })
            {
                for (int i = 0; i < 6; i++) m.Box(s * W / 2, 0.042, -0.40 + i * 0.05, 0.006, 0.026, 0.028, Black);   // решётка сбоку
                m.Box(s * W / 2, 0.042, 0.02, 0.006, 0.020, 0.07, Black);   // разъёмы
                m.Box(s * W / 2, 0.042, 0.14, 0.006, 0.020, 0.05, Black);
                m.Box(s * 0.62, -0.012, 0.45, 0.22, 0.024, 0.05, Black);    // ножки
                m.Box(s * 0.62, -0.012, -0.45, 0.22, 0.024, 0.05, Black);
            }

            // клавиатура: между клавишами виден свет, WASD — ярче
            const double kw = 1.44, z0 = -0.40, step = 0.0905;
            const int cols = 16;
            for (int i = 0; i < 24; i++) m.Quad(P(-kw / 2 + kw * i / 24, H + 0.002, z0 - 0.045), P(-kw / 2 + kw * (i + 1) / 24, H + 0.002, z0 - 0.045), P(-kw / 2 + kw * (i + 1) / 24, H + 0.002, z0 + step * 5.52), P(-kw / 2 + kw * i / 24, H + 0.002, z0 + step * 5.52), Theme.Blend(Light(i / 23.0), Black, 0.1f), true);
            for (int row = 0; row < 6; row++)
                for (int k = 0; k < cols; k++)
                {
                    if (row == 5 && k > 3 && k < 10) continue;   // здесь пробел
                    double x = -kw / 2 + kw * (k + 0.5) / cols, z = z0 + row * step;
                    bool wasd = row == 2 && k == 2 || row == 3 && k > 0 && k < 4;
                    m.Box(x, H + 0.010, z, kw / cols - 0.020, 0.014, step - (row == 0 ? 0.036 : 0.020), wasd ? Color.FromArgb(214, 226, 240) : Color.FromArgb(40, 45, 56));
                }
            m.Box(-kw / 2 + kw * 7 / cols, H + 0.010, z0 + 5 * step, kw / cols * 6 - 0.020, 0.014, step - 0.020, Color.FromArgb(40, 45, 56));
            // тачпад
            m.Box(-0.06, H + 0.001, 0.36, 0.58, 0.004, 0.32, Color.FromArgb(88, 97, 114));
            m.Box(-0.06, H + 0.002, 0.36, 0.565, 0.004, 0.305, Color.FromArgb(64, 71, 86));
            // светящаяся полоса по переднему краю
            for (int i = 0; i < 28; i++) m.Box(-0.756 + i * 0.056, 0.018, D / 2 - 0.004, 0.056, 0.014, 0.016, Light(i / 27.0), true);

            // крышка с экраном: наклонена назад на 18°
            from = m.V.Count;
            const double lidH = 1.06, zl = -D / 2 + 0.03;
            double yc = H + 0.02 + lidH / 2;
            m.Extrude(Mesh3D.RoundedOutline(0, yc, W - 0.02, lidH, 0.05, 1), zl - 0.018, zl + 0.012, body, body);
            m.Extrude(Mesh3D.RoundedOutline(0, yc, W - 0.05, lidH - 0.03, 0.04, 1), zl + 0.010, zl + 0.015, Black, Black);
            double sw = 0.79, sh = 0.485, sz = zl + 0.0165, sy = yc + 0.012;
            m.Picture(P(-sw, sy + sh, sz), P(sw, sy + sh, sz), P(sw, sy - sh, sz), P(-sw, sy - sh, sz), Desktop());
            m.Quad(P(-0.05, sy + sh, sz + 0.001), P(0.32, sy + sh, sz + 0.001), P(-0.28, sy - sh, sz + 0.001), P(-0.65, sy - sh, sz + 0.001), Color.FromArgb(12, 255, 255, 255), true);
            m.Cylinder(0, yc + lidH / 2 - 0.024, zl + 0.016, 0.007, 0.002, 0, 0, 1, 10, Metal, Color.FromArgb(70, 90, 120));   // камера
            m.Ring(P(0, yc + 0.02, zl - 0.020), P(0, 0, -1), 0.075, 0.10, 32, Around, true);                                     // знак на крышке
            m.Tilt(from, -0.32, H, zl);
            foreach (int s in new[] { -1, 1 }) m.Cylinder(s * 0.52, H + 0.008, zl, 0.024, 0.30, 1, 0, 0, 14, Black, Black);       // петли
            return m;
        }

        static Bitmap desktop;

        // Что на экране ноутбука: обои в цветах программы, её значок и панель задач
        static Bitmap Desktop()
        {
            if (desktop != null) return desktop;
            const int w = 640, h = 392;
            var bmp = new Bitmap(w, h);
            using (var g = Graphics.FromImage(bmp))
            using (var glow = new Glow { One = Light(0), Two = Light(0.5), Three = Light(1) })
            {
                glow.Fill(g, new Rectangle(-12, -12, w + 24, h + 24), 2.3f, 1f);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                try { using (var i = AppIcon.Load(256)) using (var b = i.ToBitmap()) g.DrawImage(b, new Rectangle(w / 2 - 74, h / 2 - 92, 148, 148)); } catch (Exception) { }
                using (var bar = new SolidBrush(Color.FromArgb(150, 14, 18, 26))) g.FillRectangle(bar, 0, h - 34, w, 34);
                for (int i = 0; i < 6; i++)
                    using (var b = new SolidBrush(i == 0 ? Color.FromArgb(120, 190, 255) : Color.FromArgb(120, 220, 230, 245)))
                    using (var p = Theme.Round(new RectangleF(w / 2 - 99 + i * 34, h - 27, 20, 20), 5)) g.FillPath(b, p);
                using (var b = new SolidBrush(Color.FromArgb(150, 230, 236, 246))) { g.FillRectangle(b, w - 62, h - 24, 44, 5); g.FillRectangle(b, w - 52, h - 14, 34, 4); }
            }
            return desktop = bmp;
        }

        // Компьютер, на котором запущена программа
        public static Mesh3D Computer() { return Laptop.IsLaptop ? Notebook() : Tower(); }

        // ---------- видеокарта: кожух, три вентилятора, рёбра радиатора, планка с разъёмами
        public static Mesh3D Gpu()
        {
            var own = ModelFiles.Load("gpu");   // своя видеокарта из models\gpu.fbx, если она там есть и включена
            if (own != null) return own;
            var m = new Mesh3D { Ambient = 0.5 };
            // рёбра радиатора видны сверху и снизу между кожухом и задней пластиной
            for (int i = 0; i < 44; i++) m.Box(-0.90 + i * 0.0419, 0, -0.02, 0.014, 0.66, 0.15, Color.FromArgb(132, 142, 160));
            m.Extrude(Mesh3D.RoundedOutline(0, 0, 1.92, 0.70, 0.02, 1), -0.115, -0.095, Color.FromArgb(118, 128, 146), Color.FromArgb(104, 114, 132));
            m.Loft(new List<List<double[]>> { Mesh3D.RoundedOutline(0, 0, 1.94, 0.72, 0.07, 1), Mesh3D.RoundedOutline(0, 0, 1.94, 0.72, 0.07, 1), Mesh3D.RoundedOutline(0, 0, 1.90, 0.68, 0.06, 1) }, new[] { 0.045, 0.13, 0.155 }, Color.FromArgb(66, 74, 90), Color.FromArgb(54, 61, 75));
            for (int i = 0; i < 3; i++) m.Fan(P(-0.62 + i * 0.62, 0, 0.157), P(0, 0, 1), 0.285, 11, Color.FromArgb(84, 93, 111), Light(i / 2.0));
            foreach (int s in new[] { -1, 1 })
            {
                m.Box(s * 0.31, 0.29, 0.158, 0.14, 0.012, 0.008, Light(s < 0 ? 0.2 : 0.8), true);
                m.Box(s * 0.31, -0.29, 0.158, 0.14, 0.012, 0.008, Light(s < 0 ? 0.2 : 0.8), true);
            }
            m.Box(-0.985, -0.02, 0.02, 0.014, 0.86, 0.32, Metal);
            for (int i = 0; i < 4; i++) m.Box(-0.994, -0.27 + i * 0.16, 0.06, 0.006, 0.10, 0.055, Black);
            m.Box(-0.42, -0.375, -0.07, 0.56, 0.05, 0.016, Color.FromArgb(206, 170, 92));   // контакты
            m.Box(0.42, 0.355, -0.01, 0.16, 0.03, 0.07, Black);                                // питание
            m.Box(-0.35, 0.361, 0.088, 0.56, 0.006, 0.030, Light(0.35), true);                // светящаяся надпись сверху
            return m;
        }

        // ---------- шлем по семейству из Vr.cs: Meta Quest (белый или двухцветный), Pico, Valve Index, HTC Vive, Reverb, Beyond
        public static Mesh3D Headset(string family)
        {
            // своя модель из папки models (включается и выключается в «Настройках»)
            string key = KeyFor(family);
            if (key != null)
            {
                var own = ModelFiles.Load(key);
                if (own != null) return own;
            }
            Color white = Color.FromArgb(232, 233, 237), cloth = Color.FromArgb(150, 154, 164), black = Color.FromArgb(30, 34, 43), graphite = Color.FromArgb(62, 68, 82), gloss = Color.FromArgb(17, 20, 27);
            Mesh3D m;
            switch (family ?? "")
            {
                case "quest3":      // три вертикальных окошка с камерами
                    m = Visor(1.00, 0.52, white, white, cloth, false);
                    foreach (int i in new[] { -1, 0, 1 }) { Pill(m, i * 0.235, 0, 0.115, 0.27, gloss); if (i != 0) foreach (int k in new[] { -1, 1 }) Cam(m, i * 0.235, k * 0.065, 0.036); else Cam(m, 0, 0.0, 0.026); }
                    break;
                case "quest3s":     // по три камеры треугольником с каждой стороны
                    m = Visor(1.00, 0.54, white, white, cloth, false);
                    foreach (int i in new[] { -1, 1 }) { Cam(m, i * 0.27, 0.075, 0.036); Cam(m, i * 0.27, -0.045, 0.036); Cam(m, i * 0.175, 0.015, 0.024); }
                    break;
                case "questpro":    // чёрное зеркальное лицо, жёсткий обруч
                    m = Visor(0.98, 0.44, black, gloss, graphite, true);
                    foreach (int i in new[] { -1, 0, 1 }) Cam(m, i * 0.12, 0.02, 0.028);
                    break;
                case "pico4":       // тёмное стекло, посередине столбик камер, жёсткий обруч
                    m = Visor(1.00, 0.50, Color.FromArgb(206, 208, 214), Color.FromArgb(34, 38, 48), Color.FromArgb(196, 198, 205), true);
                    Pill(m, 0, 0, 0.105, 0.25, gloss);
                    Cam(m, 0, 0.06, 0.034); Cam(m, 0, -0.06, 0.034);
                    foreach (int i in new[] { -1, 1 }) foreach (int k in new[] { -1, 1 }) Cam(m, i * 0.31, k * 0.12, 0.022);
                    break;
                case "index":       // две камеры внизу лица, динамики на дужках
                    m = Visor(1.02, 0.52, black, gloss, Color.FromArgb(132, 138, 150), true);
                    foreach (int i in new[] { -1, 1 })
                    {
                        Cam(m, i * 0.16, -0.06, 0.046);
                        m.Box(i * 0.545, -0.10, -0.16, 0.05, 0.16, 0.07, graphite);
                        m.Cylinder(i * 0.55, -0.23, -0.16, 0.10, 0.05, 1, 0, 0, 28, graphite, black);
                    }
                    break;
                case "vive":
                case "vivepro":
                case "vivepro2":    // ямки датчиков по всему лицу
                    m = Visor(1.02, 0.54, Color.FromArgb(44, 52, 74), Color.FromArgb(38, 45, 65), graphite, true);
                    foreach (var d in new[] { P(-0.29, 0.10, 0), P(0, 0.13, 0), P(0.29, 0.10, 0), P(-0.16, 0.02, 0), P(0.16, 0.02, 0), P(-0.31, -0.06, 0), P(0.31, -0.06, 0), P(0, -0.04, 0) })
                    {
                        m.Cylinder(d[0], d[1], FaceZ, 0.040, 0.010, 0, 0, 1, 22, black, black);
                        m.Ring(P(d[0], d[1], FaceZ + 0.006), P(0, 0, 1), 0, 0.022, 16, p => Color.FromArgb(70, 82, 110), false);
                    }
                    foreach (int i in new[] { -1, 1 }) Cam(m, i * 0.13, -0.135, 0.030);
                    break;
                case "reverb":      // камеры спереди и по бокам, наушники на обруче
                    m = Visor(1.02, 0.50, graphite, gloss, black, true);
                    foreach (int i in new[] { -1, 1 })
                    {
                        Cam(m, i * 0.24, -0.02, 0.044);
                        m.Cylinder(i * 0.515, 0.03, 0.02, 0.040, 0.012, 1, 0, 0, 20, gloss, Color.FromArgb(44, 58, 88));
                        m.Cylinder(i * 0.55, -0.20, -0.16, 0.10, 0.05, 1, 0, 0, 28, graphite, black);
                    }
                    break;
                case "beyond":      // маленький и лёгкий
                    m = Visor(0.84, 0.36, black, gloss, graphite, false);
                    break;
                default:            // Quest 1 и 2 и всё неизвестное: белый, четыре камеры по углам
                    m = Visor(1.00, 0.52, white, white, cloth, false);
                    foreach (int i in new[] { -1, 1 }) foreach (int k in new[] { -1, 1 }) Cam(m, i * (0.335 - k * 0.015), k * 0.130, 0.028);
                    break;
            }
            // крутится вокруг середины головы, а не вокруг лица
            var all = new Mesh3D { Ambient = m.Ambient };
            all.Merge(m, 1, 0, 0, 0.34);
            return all;
        }

        // Какой файл из папки models относится к семейству шлема (null — своей модели для него нет)
        static string KeyFor(string family)
        {
            switch (family ?? "")
            {
                case "quest2": return "quest2";
                case "quest3":
                case "quest3s": return "quest3";
                case "questpro": return "questpro";
                case "pico4": return "pico4";
                case "index": return "index";
                case "vive":
                case "vivepro":
                case "vivepro2": return "vive";
                case "reverb": return "reverb";
                case "beyond": return "beyond";
                default: return null;
            }
        }

        const double FaceZ = 0.24;   // где у шлема лицевая панель

        // Корпус шлема: лицо со скруглёнными краями, мягкая накладка сзади, ремень вокруг головы и через макушку.
        // halo — жёсткий обруч с подушкой и ручкой на затылке, иначе матерчатый ремень
        static Mesh3D Visor(double w, double h, Color body, Color front, Color strap, bool halo)
        {
            var m = new Mesh3D { Ambient = 0.52 };
            const double Edge = 0.11, Back = -0.20;
            Color foam = Color.FromArgb(44, 49, 60), foamDark = Color.FromArgb(28, 31, 39);
            var rings = new List<List<double[]>>();
            var zs = new List<double>();
            Action<double, double> ring = (cut, z) => { rings.Add(Mesh3D.RoundedOutline(0, 0, w - 2 * cut, h - 2 * cut, Math.Min(0.19 - cut * 0.75, h / 2 - cut - 0.01), 0.90)); zs.Add(z); };
            ring(0.035, Back); ring(0.010, Back + 0.03); ring(0, Back + 0.10);
            for (int i = 0; i <= 6; i++) { double a = Math.PI / 2 * i / 6; ring(Edge * (1 - Math.Cos(a)), FaceZ - Edge + Edge * Math.Sin(a)); }
            m.Loft(rings, zs.ToArray(), body, body);
            if (front != body)
            {
                m.Extrude(Mesh3D.RoundedOutline(0, 0, w - 2 * Edge + 0.04, h - 2 * Edge + 0.04, Math.Min(0.12, h / 2 - Edge), 0.90), FaceZ - 0.012, FaceZ + 0.003, front, front);
                // отблеск на гладком лице
                double x0 = -w * 0.16, y = h / 2 - Edge + 0.012, z = FaceZ + 0.0035;
                m.Quad(P(x0, y, z), P(x0 + 0.13, y, z), P(x0 + 0.13 - y * 1.0, -y, z), P(x0 - y * 1.0, -y, z), Color.FromArgb(16, 255, 255, 255), true);
                m.Quad(P(x0 + 0.17, y, z), P(x0 + 0.20, y, z), P(x0 + 0.20 - y * 1.0, -y, z), P(x0 + 0.17 - y * 1.0, -y, z), Color.FromArgb(16, 255, 255, 255), true);
            }
            m.Loft(new List<List<double[]>> { Mesh3D.RoundedOutline(0, 0, w * 0.86, h * 0.80, h * 0.30, 0.92), Mesh3D.RoundedOutline(0, 0, w * 0.92, h * 0.88, h * 0.34, 0.92), Mesh3D.RoundedOutline(0, 0, w * 0.90, h * 0.86, h * 0.33, 0.92) },
                new[] { Back - 0.13, Back - 0.09, Back + 0.02 }, foam, foamDark);
            double a0 = w / 2 - 0.012, top = h / 2 - 0.02;
            var around = Enumerable.Range(0, 33).Select(i => Math.PI * i / 32).Select(t => P(-a0 * Math.Cos(t), 0.03 * Math.Sin(t), -0.06 - 0.88 * Math.Sin(t))).ToList();
            var over = Enumerable.Range(0, 25).Select(i => Math.PI * i / 24).Select(t => P(0, top * (1 - t / Math.PI) + 0.02 + 0.34 * Math.Sin(t), -0.10 - 0.415 * (1 - Math.Cos(t)))).ToList();
            m.Band(around, P(0, 1, 0), halo ? 0.125 : 0.085, halo ? 0.040 : 0.018, strap);
            m.Band(over, P(1, 0, 0), halo ? 0.10 : 0.13, 0.016, halo ? foam : strap);
            // крепления ремня к корпусу
            foreach (int i in new[] { -1, 1 }) m.Cylinder(i * (w / 2 + 0.002), 0, -0.08, halo ? 0.085 : 0.060, 0.026, 1, 0, 0, 28, halo ? strap : body, halo ? foam : body);
            if (halo)
            {
                m.Extrude(Mesh3D.RoundedOutline(0, 0.03, 0.42, 0.22, 0.09, 1), -1.00, -0.88, strap, foam);
                m.Cylinder(0, 0.03, -1.02, 0.075, 0.05, 0, 0, 1, 24, foam, foamDark);
            }
            return m;
        }

        // Камера: чёрный глазок с бликом
        static void Cam(Mesh3D m, double x, double y, double r)
        {
            m.Cylinder(x, y, FaceZ + 0.006, r, 0.012, 0, 0, 1, 22, Color.FromArgb(18, 21, 28), Color.FromArgb(18, 21, 28));
            m.Ring(P(x, y, FaceZ + 0.0125), P(0, 0, 1), 0, r * 0.66, 20, p => Color.FromArgb(44, 60, 94), true);
            m.Ring(P(x - r * 0.22, y + r * 0.24, FaceZ + 0.013), P(0, 0, 1), 0, r * 0.20, 10, p => Color.FromArgb(190, 210, 240), true);
        }

        // Вытянутое окошко с круглыми концами
        static void Pill(Mesh3D m, double x, double y, double w, double h, Color c)
        {
            m.Extrude(Mesh3D.RoundedOutline(x, y, w, h, w / 2 - 0.001, 1), FaceZ - 0.012, FaceZ + 0.004, c, c);
        }

        // ---------- сцена для раздела VR: на круглой подставке компьютер и шлем — той модели, что найдена.
        // link: "wifi" — между ними волны, "cable" — кабель, "none" — шлем не найден (стоит прозрачный), иначе просто рядом
        public static Mesh3D VrScene(string family, string link)
        {
            var m = new Mesh3D { Ambient = 0.5 };
            const double R = 1.62;
            m.Cylinder(0, -0.05, 0, R, 0.10, 0, 1, 0, 72, Color.FromArgb(40, 47, 60), Color.FromArgb(33, 39, 51));
            m.Ring(P(0, 0.002, 0), P(0, 1, 0), R - 0.035, R - 0.012, 72, Around, true);
            m.Ring(P(0, 0.001, 0), P(0, 1, 0), R - 0.13, R - 0.035, 72, p => Color.FromArgb(34, Around(p)), true);
            bool laptop = Laptop.IsLaptop;
            var pc = Computer();
            var hs = Headset(family);
            // своя модель из файла может быть любого размера — подгоняем под размер встроенной
            double ps = laptop ? 1.40 / Math.Max(0.3, pc.Radius) : 0.90 / Math.Max(0.3, pc.Radius), px = laptop ? -0.46 : -0.72, pz = laptop ? -0.22 : -0.10;
            double ss = 0.66 / Math.Max(0.3, hs.Radius), sx = laptop ? 0.92 : 0.74, sz = laptop ? 0.50 : 0.36;
            if (laptop) m.Shadow(px, 0.003, pz, 1.05, 0.80, 20); else m.Shadow(px, 0.003, pz, 0.58, 0.82, 20);
            m.Shadow(sx, 0.003, sz - 0.12, 0.58, 0.50, 20);
            m.Merge(pc, ps, px, 0.004 - ps * pc.MinY, pz, laptop ? 0.45 : -0.42);
            int from = m.F.Count;
            m.Merge(hs, ss, sx, 0.004 - ss * hs.MinY, sz, 0.12);
            if (link == "none") for (int i = from; i < m.F.Count; i++) { m.C[i] = Color.FromArgb(m.C[i].A / 7, 170, 200, 240); m.Tex[i] = null; m.Lit.Add(i); }
            if (link == "wifi")
                // волны от компьютера к шлему
                for (int i = 0; i < 3; i++)
                {
                    double r = 0.16 + i * 0.13;
                    var arc = Enumerable.Range(0, 13).Select(k => -0.75 + 1.5 * k / 12).Select(a => P(sx - 0.02 + Math.Sin(a) * r, 0.80 + Math.Cos(a) * r, sz - 0.05)).ToList();
                    m.Tube(arc, 0.016, Light(i / 2.0), true);
                }
            else if (link == "cable")
                m.Tube(laptop
                    ? Mesh3D.Curve(P(px + 0.62, 0.05, pz + 0.10), P(px + 0.82, 0.02, pz + 0.62), P(0.30, 0.02, 1.02), P(sx - 0.30, 0.03, sz + 0.42), P(sx - 0.36, 0.22, sz + 0.02))
                    : Mesh3D.Curve(P(px + 0.05, 0.10, 0.48), P(px + 0.18, 0.02, 0.78), P(0.05, 0.02, 1.02), P(sx - 0.42, 0.03, sz + 0.30), P(sx - 0.38, 0.22, sz + 0.0)), 0.018, Color.FromArgb(205, 212, 224));
            return m;
        }

        // Для проверки: каждая модель в картинку. Запуск: GameOptimizer.exe --3d-shots папка
        public static void SaveShots(string dir)
        {
            System.IO.Directory.CreateDirectory(dir);
            Action<string, Mesh3D, int, int, double, double> shot = (name, mesh, w, h, yaw, pitch) =>
            {
                using (var v = new Model3DView { Mesh = mesh, Size = new Size(w, h), Yaw = yaw, Pitch = pitch })
                using (var bmp = new Bitmap(w, h))
                {
                    v.DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
                    bmp.Save(System.IO.Path.Combine(dir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            };
            // со всех сторон: видно, где у модели лицо и нет ли дыр
            for (int q = 0; q < 4; q++)
            {
                shot("quest2_side" + q, Headset("quest2"), 240, 180, q * Math.PI / 2, 0.1);
                shot("tower_side" + q, Tower(), 300, 300, q * Math.PI / 2 - 0.6, 0.25);
                shot("laptop_side" + q, Notebook(), 300, 220, q * Math.PI / 2 - 0.5, 0.35);
                shot("gpu_side" + q, Gpu(), 300, 160, q * Math.PI / 2 - 0.5, 0.3);
            }
            shot("tower", Tower(), 640, 560, -0.95, 0.2);
            shot("laptop", Notebook(), 640, 460, -0.45, 0.35);
            shot("gpu", Gpu(), 640, 300, -0.45, 0.25);
            shot("scene_wifi", VrScene("quest2", "wifi"), 640, 320, -0.35, 0.3);
            shot("scene_cable", VrScene("index", "cable"), 640, 320, -0.35, 0.3);
            shot("scene_none", VrScene("", "none"), 640, 320, -0.35, 0.3);
            foreach (var fam in new[] { "quest2", "quest3", "quest3s", "questpro", "pico4", "index", "vive", "reverb", "beyond" }) shot(fam, Headset(fam), 360, 240, -0.45, 0.2);
        }
    }
}
