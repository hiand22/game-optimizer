using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Простая 3D-модель из многоугольников. Без внешних файлов и библиотек: модели строятся в коде.
    // Рисуется через GDI+: перспектива, освещение по направлению граней, сортировка от дальних к ближним.
    class Mesh3D
    {
        public readonly List<double[]> V = new List<double[]>();   // вершины: x, y, z
        public readonly List<int[]> F = new List<int[]>();          // грани: номера вершин
        public readonly List<Color> C = new List<Color>();          // цвет каждой грани
        public readonly List<double[][]> UV = new List<double[][]>();   // координаты текстуры вершин грани (null — без текстуры)
        public readonly List<Bitmap> Tex = new List<Bitmap>();          // текстура грани (null — грань одного цвета C)
        public double Ambient = 0.42;                               // минимальная яркость граней в тени (светлые модели — больше)

        int Add(double x, double y, double z) { V.Add(new[] { x, y, z }); return V.Count - 1; }

        void Face(int[] idx, Color c) { F.Add(idx); C.Add(c); UV.Add(null); Tex.Add(null); }

        // Прямоугольный брусок: центр (cx, cy, cz) и размеры по осям
        public void Box(double cx, double cy, double cz, double sx, double sy, double sz, Color c)
        {
            double hx = sx / 2, hy = sy / 2, hz = sz / 2;
            int b = V.Count;
            Add(cx - hx, cy - hy, cz - hz); Add(cx + hx, cy - hy, cz - hz); Add(cx + hx, cy + hy, cz - hz); Add(cx - hx, cy + hy, cz - hz);
            Add(cx - hx, cy - hy, cz + hz); Add(cx + hx, cy - hy, cz + hz); Add(cx + hx, cy + hy, cz + hz); Add(cx - hx, cy + hy, cz + hz);
            Face(new[] { b + 4, b + 5, b + 6, b + 7 }, c);   // перед
            Face(new[] { b + 1, b + 0, b + 3, b + 2 }, c);   // зад
            Face(new[] { b + 0, b + 4, b + 7, b + 3 }, c);   // левая
            Face(new[] { b + 5, b + 1, b + 2, b + 6 }, c);   // правая
            Face(new[] { b + 3, b + 7, b + 6, b + 2 }, c);   // верх
            Face(new[] { b + 0, b + 1, b + 5, b + 4 }, c);   // низ
        }

        // Цилиндр (вентилятор, линза): центр, радиус, высота и направление оси (ax, ay, az)
        public void Cylinder(double cx, double cy, double cz, double r, double h, double ax, double ay, double az, int seg, Color side, Color cap)
        {
            double[] n = Norm(new[] { ax, ay, az });
            double[] t = Math.Abs(n[1]) < 0.9 ? new double[] { 0, 1, 0 } : new double[] { 1, 0, 0 };
            double[] u = Norm(Cross(n, t));
            double[] v = Cross(n, u);
            int b = V.Count;
            for (int pass = 0; pass < 2; pass++)
            {
                double off = pass == 0 ? -h / 2 : h / 2;
                for (int i = 0; i < seg; i++)
                {
                    double a = 2 * Math.PI * i / seg, ca = Math.Cos(a) * r, sa = Math.Sin(a) * r;
                    Add(cx + n[0] * off + ca * u[0] + sa * v[0],
                        cy + n[1] * off + ca * u[1] + sa * v[1],
                        cz + n[2] * off + ca * u[2] + sa * v[2]);
                }
            }
            for (int i = 0; i < seg; i++)
            {
                int j = (i + 1) % seg;
                Face(new[] { b + i, b + j, b + seg + j, b + seg + i }, side);
            }
            var back = new int[seg];
            var front = new int[seg];
            for (int i = 0; i < seg; i++) { back[i] = b + i; front[i] = b + seg + i; }
            Face(back, cap);
            Face(front, cap);
        }

        // Добавить другую модель: уменьшить в sc раз и сдвинуть на (dx, dy, dz)
        public void Merge(Mesh3D o, double sc, double dx, double dy, double dz)
        {
            int b = V.Count;
            foreach (var p in o.V) Add(p[0] * sc + dx, p[1] * sc + dy, p[2] * sc + dz);
            for (int i = 0; i < o.F.Count; i++)
            {
                int[] f = o.F[i];
                var nf = new int[f.Length];
                for (int k = 0; k < f.Length; k++) nf[k] = b + f[k];
                Face(nf, o.C[i]);
                UV[UV.Count - 1] = o.UV[i];
                Tex[Tex.Count - 1] = o.Tex[i];
            }
        }

        // Выдавленная фигура: контур в плоскости XY, выдавлен по оси Z от z0 до z1 (скруглённые корпуса)
        public void Extrude(List<double[]> outline, double z0, double z1, Color side, Color cap)
        {
            int n = outline.Count, b = V.Count;
            for (int i = 0; i < n; i++) Add(outline[i][0], outline[i][1], z0);
            for (int i = 0; i < n; i++) Add(outline[i][0], outline[i][1], z1);
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                Face(new[] { b + i, b + j, b + n + j, b + n + i }, side);
            }
            var f0 = new int[n];
            var f1 = new int[n];
            for (int i = 0; i < n; i++) { f0[i] = b + i; f1[i] = b + n + i; }
            Face(f0, cap);
            Face(f1, cap);
        }

        // Лофт: несколько контуров на разных z, соединённых гранями. Так корпус получается с округлёнными краями.
        // Все контуры должны иметь одинаковое число точек.
        public void Loft(List<List<double[]>> rings, double[] zs, Color side, Color cap)
        {
            int k = rings.Count, n = rings[0].Count, b = V.Count;
            for (int r = 0; r < k; r++)
                for (int i = 0; i < n; i++) Add(rings[r][i][0], rings[r][i][1], zs[r]);
            for (int r = 0; r + 1 < k; r++)
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    Face(new[] { b + r * n + i, b + r * n + j, b + (r + 1) * n + j, b + (r + 1) * n + i }, side);
                }
            var c0 = new int[n];
            var c1 = new int[n];
            for (int i = 0; i < n; i++) { c0[i] = b + i; c1[i] = b + (k - 1) * n + i; }
            Face(c0, cap);
            Face(c1, cap);
        }

        // Трубка (ремень): короткие цилиндры между соседними точками пути
        public void Tube(List<double[]> path, double radius, Color c)
        {
            for (int i = 0; i + 1 < path.Count; i++)
            {
                double[] a = path[i], q = path[i + 1];
                double dx = q[0] - a[0], dy = q[1] - a[1], dz = q[2] - a[2];
                double len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (len < 1e-6) continue;
                Cylinder((a[0] + q[0]) / 2, (a[1] + q[1]) / 2, (a[2] + q[2]) / 2, radius, len * 1.05, dx / len, dy / len, dz / len, 8, c, c);
            }
        }

        // Скруглённый прямоугольник в плоскости XY. topScale меньше 1 — верх уже низа (как у шлема)
        public static List<double[]> RoundedOutline(double cx, double cy, double w, double h, double r, double topScale)
        {
            var pts = new List<double[]>();
            double[][] centers = {
                new[] { w / 2 - r, h / 2 - r }, new[] { -w / 2 + r, h / 2 - r },
                new[] { -w / 2 + r, -h / 2 + r }, new[] { w / 2 - r, -h / 2 + r }
            };
            for (int k = 0; k < 4; k++)
                for (int s = 0; s <= 6; s++)
                {
                    double a = k * Math.PI / 2 + Math.PI / 2 * s / 6.0;
                    double x = centers[k][0] + r * Math.Cos(a), y = centers[k][1] + r * Math.Sin(a);
                    if (y > 0) x *= topScale;
                    pts.Add(new[] { cx + x, cy + y, 0.0 });
                }
            return pts;
        }

        // Самая нижняя точка модели: по ней ставят модель на пол
        public double MinY
        {
            get
            {
                double y = 0;
                bool any = false;
                foreach (var p in V) { if (!any || p[1] < y) y = p[1]; any = true; }
                return y;
            }
        }

        // Радиус описанной сферы: по нему подбирается масштаб, чтобы модель помещалась в окне и не менялась при повороте
        public double Radius
        {
            get
            {
                double r = 0;
                foreach (var p in V) r = Math.Max(r, Math.Sqrt(p[0] * p[0] + p[1] * p[1] + p[2] * p[2]));
                return r;
            }
        }

        internal static double[] Norm(double[] a)
        {
            double l = Math.Sqrt(a[0] * a[0] + a[1] * a[1] + a[2] * a[2]);
            if (l < 1e-9) return new double[] { 0, 0, 1 };
            return new[] { a[0] / l, a[1] / l, a[2] / l };
        }

        internal static double[] Cross(double[] a, double[] b)
        {
            return new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        }
    }

    // Настройка «3D-модели» (в «Настройках»): выключена — вместо объёмных моделей показываются плоские картинки
    static class ThreeD
    {
        public static bool On { get { return AppSettings.GetBool("Model3D", true); } set { AppSettings.SetBool("Model3D", value); } }
    }

    // Окно с 3D-моделью: тащишь мышкой — модель поворачивается
    class Model3DView : Control
    {
        public Mesh3D Mesh;
        public double Fill = 0.46;   // какую долю окна занимает модель (сцене нужно меньше места внутри)
        public Image Flat;   // плоская картинка — показывается, если 3D выключено
        public double Yaw = -0.5, Pitch = -0.2;   // поворот в радианах: вокруг вертикали и горизонтали
        bool drag;
        Point last;
        static readonly double[] Light = Mesh3D.Norm(new[] { 0.35, 0.55, 0.75 });

        public Model3DView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { drag = true; last = e.Location; }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { drag = false; base.OnMouseUp(e); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (drag)
            {
                Yaw += (e.X - last.X) * 0.012;
                Pitch = Math.Max(-1.2, Math.Min(1.2, Pitch + (e.Y - last.Y) * 0.012));
                last = e.Location;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        static Color Shade(Color c, double t)
        {
            return Color.FromArgb(c.A, (int)Math.Min(255, c.R * t), (int)Math.Min(255, c.G * t), (int)Math.Min(255, c.B * t));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            try { DrawModel(e); }
            catch (Exception) { }   // испорченная модель не должна ронять окно — просто не рисуется
        }

        // Углы треугольника чуть раздвигаем от его центра на px пикселей
        static PointF[] Grow(PointF[] p, float px)
        {
            float cx = (p[0].X + p[1].X + p[2].X) / 3, cy = (p[0].Y + p[1].Y + p[2].Y) / 3;
            var r = new PointF[p.Length];
            for (int i = 0; i < p.Length; i++)
            {
                float dx = p[i].X - cx, dy = p[i].Y - cy;
                float len = (float)Math.Sqrt(dx * dx + dy * dy);
                r[i] = len < 1e-3f ? p[i] : new PointF(p[i].X + dx / len * px, p[i].Y + dy / len * px);
            }
            return r;
        }

        // Матрица, которая переводит картинку на треугольник: точки картинки (пиксели) → точки треугольника на экране.
        // null — треугольник вырожденный, тогда грань рисуется одним цветом
        static Matrix TextureMatrix(PointF[] p, double[][] uv, Bitmap tex)
        {
            if (p.Length != 3 || uv.Length != 3 || uv[0] == null || uv[1] == null || uv[2] == null) return null;
            double w = tex.Width - 1, h = tex.Height - 1;
            double t0x = uv[0][0] * w, t0y = (1 - uv[0][1]) * h;
            double d1x = uv[1][0] * w - t0x, d1y = (1 - uv[1][1]) * h - t0y;
            double d2x = uv[2][0] * w - t0x, d2y = (1 - uv[2][1]) * h - t0y;
            double det = d1x * d2y - d2x * d1y;
            if (Math.Abs(det) < 1e-9) return null;
            double e1x = p[1].X - p[0].X, e1y = p[1].Y - p[0].Y, e2x = p[2].X - p[0].X, e2y = p[2].Y - p[0].Y;
            double a00 = (e1x * d2y - e2x * d1y) / det, a01 = (e2x * d1x - e1x * d2x) / det;
            double a10 = (e1y * d2y - e2y * d1y) / det, a11 = (e2y * d1x - e1y * d2x) / det;
            double tx = p[0].X - (a00 * t0x + a01 * t0y), ty = p[0].Y - (a10 * t0x + a11 * t0y);
            return new Matrix((float)a00, (float)a10, (float)a01, (float)a11, (float)tx, (float)ty);
        }

        void DrawModel(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (!ThreeD.On)
            {
                if (Flat != null) g.DrawImage(Flat, 0, 0, Width, Height);
                return;
            }
            if (Mesh == null || Mesh.V.Count == 0 || Mesh.F.Count == 0) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // поворот: сначала вокруг горизонтальной оси, потом вокруг вертикальной
            double cp = Math.Cos(Pitch), sp = Math.Sin(Pitch), cy = Math.Cos(Yaw), sy = Math.Sin(Yaw);
            var r = new double[Mesh.V.Count][];
            for (int i = 0; i < r.Length; i++)
            {
                double[] p = Mesh.V[i];
                double y1 = p[1] * cp - p[2] * sp, z1 = p[1] * sp + p[2] * cp;
                r[i] = new[] { p[0] * cy + z1 * sy, y1, -p[0] * sy + z1 * cy };
            }

            double scale = Math.Min(Width, Height) * Fill / Math.Max(0.3, Mesh.Radius), d = 7.0;   // d — дальность камеры: больше — меньше перспективы
            var pts = new PointF[r.Length];
            for (int i = 0; i < r.Length; i++)
            {
                double s = scale * d / (d - r[i][2]);
                pts[i] = new PointF((float)(Width / 2.0 + r[i][0] * s), (float)(Height / 2.0 - r[i][1] * s));
            }

            // дальние грани рисуем первыми, ближние — поверх
            var order = Enumerable.Range(0, Mesh.F.Count)
                .OrderBy(fi => Mesh.F[fi].Average(vi => r[vi][2]))
                .ToList();
            var brushes = new Dictionary<Bitmap, TextureBrush>();
            foreach (int fi in order)
            {
                int[] f = Mesh.F[fi];
                var poly = new PointF[f.Length];
                for (int k = 0; k < f.Length; k++) poly[k] = pts[f[k]];
                double[] nrm = Mesh3D.Norm(Mesh3D.Cross(
                    new[] { r[f[1]][0] - r[f[0]][0], r[f[1]][1] - r[f[0]][1], r[f[1]][2] - r[f[0]][2] },
                    new[] { r[f[2]][0] - r[f[0]][0], r[f[2]][1] - r[f[0]][1], r[f[2]][2] - r[f[0]][2] }));
                double lit = Math.Abs(nrm[0] * Light[0] + nrm[1] * Light[1] + nrm[2] * Light[2]);   // обе стороны граней
                double shade = Mesh.Ambient + (1 - Mesh.Ambient) * lit;
                Color col = Shade(Mesh.C[fi], shade);
                Matrix tm = Mesh.UV[fi] != null && Mesh.Tex[fi] != null ? TextureMatrix(poly, Mesh.UV[fi], Mesh.Tex[fi]) : null;
                if (tm != null)
                {
                    // грань с картинкой: треугольник заливается кусочком текстуры, сверху — затенение
                    TextureBrush tb;
                    if (!brushes.TryGetValue(Mesh.Tex[fi], out tb))
                    {
                        tb = new TextureBrush(Mesh.Tex[fi], WrapMode.Clamp);
                        brushes[Mesh.Tex[fi]] = tb;
                    }
                    tb.Transform = tm;
                    PointF[] grown = Grow(poly, 0.8f);   // чуть шире — чтобы между треугольниками не просвечивали швы
                    g.FillPolygon(tb, grown);
                    tm.Dispose();
                    int dark = (int)((1 - shade) * 255);
                    if (dark > 0) using (var sh = new SolidBrush(Color.FromArgb(Math.Min(255, dark), 0, 0, 0))) g.FillPolygon(sh, grown);
                    continue;
                }
                using (var b = new SolidBrush(col)) g.FillPolygon(b, poly);
                using (var pen = new Pen(col, 1f)) g.DrawPolygon(pen, poly);   // без щелей между гранями
            }
            foreach (var tb in brushes.Values) tb.Dispose();
        }
    }

    // Три модели для интерфейса: шлем (раздел VR), системный блок (главная) и видеокарта (разгон)
    static class Model3DFactory
    {
        // Шлем по семейству из Vr.cs: Meta Quest (белый или двухцветный), Pico, Valve Index, HTC Vive, Reverb, Beyond
        public static Mesh3D Headset(string family)
        {
            // своя модель из папки models (включается и выключается в «Настройках»)
            string key = KeyFor(family);
            if (key != null)
            {
                var own = ModelFiles.Load(key);
                if (own != null) return own;
            }
            switch (family ?? "")
            {
                case "quest3":
                case "quest3s":
                    return QuestLike(true, Color.FromArgb(30, 30, 34), true);
                case "questpro":
                    return QuestLike(true, Color.FromArgb(96, 100, 110), true);
                case "pico4":
                    return QuestLike(true, Color.FromArgb(26, 26, 30), false);
                case "index":
                    return ShellLike(Color.FromArgb(28, 28, 32), Color.FromArgb(120, 124, 132), 0.07, false);
                case "vive":
                case "vivepro":
                case "vivepro2":
                    return ShellLike(Color.FromArgb(34, 34, 38), Color.FromArgb(30, 30, 34), 0.06, false);
                case "reverb":
                    return ShellLike(Color.FromArgb(40, 40, 46), Color.FromArgb(190, 194, 200), 0.06, false);
                case "beyond":
                    return ShellLike(Color.FromArgb(44, 44, 50), Color.FromArgb(40, 40, 46), 0.035, true);
                default:   // quest1, quest2 и всё неизвестное
                    return QuestLike(false, Color.FromArgb(214, 215, 220), false);
            }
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

        // Шлем Meta: белый скруглённый корпус, лицевая панель, две линзы, камеры по углам, ремень (верхняя дуга и задняя)
        static Mesh3D QuestLike(bool twoTone, Color front, bool pancake)
        {
            var m = new Mesh3D();
            Color white = Color.FromArgb(236, 236, 238), shade = Color.FromArgb(204, 205, 210);
            Color strap = Color.FromArgb(52, 52, 56), rim = Color.FromArgb(22, 22, 26), glass = Color.FromArgb(40, 58, 84);
            Color cam = Color.FromArgb(26, 26, 30);
            // корпус из нескольких сечений: края закруглены, как у настоящего шлема
            var rings = new List<List<double[]>>
            {
                Mesh3D.RoundedOutline(0, 0.02, 0.84, 0.44, 0.13, 0.86),
                Mesh3D.RoundedOutline(0, 0.02, 0.96, 0.52, 0.16, 0.86),
                Mesh3D.RoundedOutline(0, 0.02, 1.02, 0.56, 0.17, 0.86),
                Mesh3D.RoundedOutline(0, 0.02, 1.00, 0.55, 0.17, 0.86),
                Mesh3D.RoundedOutline(0, 0.02, 0.92, 0.50, 0.16, 0.87)
            };
            m.Loft(rings, new[] { -0.30, -0.22, 0.10, 0.18, 0.23 }, white, shade);
            m.Extrude(Mesh3D.RoundedOutline(0, 0.02, 0.84, 0.44, 0.12, 0.9), 0.20, 0.26, front, front);
            foreach (int sx in new[] { -1, 1 })
            {
                m.Cylinder(sx * 0.24, 0.0, 0.25, pancake ? 0.17 : 0.15, 0.10, 0, 0, 1, 28, rim, Color.FromArgb(56, 60, 70));
                m.Cylinder(sx * 0.24, 0.0, 0.31, 0.12, 0.02, 0, 0, 1, 20, glass, glass);
            }
            foreach (int sx in new[] { -1, 1 })
                foreach (double cy in new[] { 0.18, -0.14 })
                    m.Box(sx * 0.40, cy, 0.28, 0.07, 0.05, 0.02, cam);
            var top = new List<double[]>();
            var back = new List<double[]>();
            for (int i = 0; i <= 16; i++)
            {
                double t = Math.PI * i / 16;
                top.Add(new[] { -0.52 * Math.Cos(t), 0.05 + 0.42 * Math.Sin(t), -0.02 });
                back.Add(new[] { -0.52 * Math.Cos(t), 0.02, -0.02 - 0.62 * Math.Sin(t) });
            }
            m.Tube(top, 0.05, strap);
            m.Tube(back, 0.05, strap);
            return m;
        }

        // Шлем с тёмной оболочкой: Index, Vive, Reverb, Beyond — широкий корпус, две линзы, ремень-лента
        static Mesh3D ShellLike(Color shell, Color strap, double strapR, bool slim)
        {
            var m = new Mesh3D();
            Color face = Color.FromArgb(30, 30, 36), lens = Color.FromArgb(18, 18, 22), lensCap = Color.FromArgb(48, 54, 66);
            double h = slim ? 0.36 : 0.44;
            m.Extrude(Mesh3D.RoundedOutline(0, 0.0, 1.0, h, 0.18, 0.92), -0.22, 0.20, shell, shell);
            m.Extrude(Mesh3D.RoundedOutline(0, 0.0, 0.78, h - 0.1, 0.15, 0.95), 0.18, 0.25, face, face);
            foreach (int sx in new[] { -1, 1 })
                m.Cylinder(sx * 0.2, 0.0, 0.25, 0.16, 0.08, 0, 0, 1, 28, lens, lensCap);
            var top = new List<double[]>();
            var back = new List<double[]>();
            for (int i = 0; i <= 16; i++)
            {
                double t = Math.PI * i / 16;
                top.Add(new[] { -0.5 * Math.Cos(t), 0.0 + 0.4 * Math.Sin(t), -0.02 });
                back.Add(new[] { -0.5 * Math.Cos(t), 0.0, -0.02 - 0.6 * Math.Sin(t) });
            }
            m.Tube(top, strapR, strap);
            m.Tube(back, strapR, strap);
            return m;
        }

        // Сцена для раздела VR: пол, системный блок и шлем рядом с ним (шлем — той модели, что найдена)
        public static Mesh3D VrScene(string family)
        {
            var m = new Mesh3D();
            m.Box(0, -0.6, 0, 2.7, 0.04, 1.3, Color.FromArgb(38, 42, 50));   // пол, на котором всё стоит
            // системный блок ставится на пол по самой нижней точке; масштаб — чтобы его размер совпадал с встроенным
            var tw = Tower();
            double ts = 0.7 * (0.97 / Math.Max(0.3, tw.Radius));
            m.Merge(tw, ts, -0.95, -0.58 - ts * tw.MinY, 0.0);
            // шлем ставится на пол по самой нижней точке модели (у своей модели она может быть в другом месте)
            var hs = Headset(family);
            m.Merge(hs, 0.8, 0.85, -0.58 - 0.8 * hs.MinY, 0.1);
            return m;
        }

        // Для проверки: каждая модель шлема в картинку. Запуск: GameOptimizer.exe --3d-shots папка
        public static void SaveShots(string dir)
        {
            System.IO.Directory.CreateDirectory(dir);
            // Quest 2 со всех четырёх сторон: видно, где у модели лицо
            for (int q = 0; q < 4; q++)
                using (var v = new Model3DView { Mesh = Headset("quest2"), Size = new Size(240, 180), Yaw = q * Math.PI / 2, Pitch = 0 })
                using (var bmp = new Bitmap(240, 180))
                {
                    v.DrawToBitmap(bmp, new Rectangle(0, 0, 240, 180));
                    bmp.Save(System.IO.Path.Combine(dir, "quest2_side" + q + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            foreach (var fam in new[] { "quest2", "quest3", "questpro", "pico4", "index", "vive", "vivepro2", "reverb", "beyond" })
                using (var v = new Model3DView { Mesh = Headset(fam), Size = new Size(360, 240), Yaw = -0.45, Pitch = -0.25 })
                using (var bmp = new Bitmap(360, 240))
                {
                    v.DrawToBitmap(bmp, new Rectangle(0, 0, 360, 240));
                    bmp.Save(System.IO.Path.Combine(dir, fam + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
        }

        // Системный блок: корпус, передняя панель с тремя вентиляторами, стеклянная боковина
        public static Mesh3D Tower()
        {
            var own = ModelFiles.Load("tower");   // свой системный блок из models\tower.fbx, если он там есть и включён
            if (own != null) return own;
            var m = new Mesh3D();
            Color body = Color.FromArgb(34, 36, 42), front = Color.FromArgb(48, 51, 60), glass = Color.FromArgb(78, 96, 120);
            Color fan = Color.FromArgb(24, 24, 28), fanCap = Color.FromArgb(62, 64, 72), led = Theme.Accent;
            m.Box(0, 0, 0, 0.9, 1.5, 0.95, body);
            m.Box(0, 0, 0.485, 0.84, 1.44, 0.04, front);
            m.Cylinder(0, 0.5, 0.52, 0.2, 0.04, 0, 0, 1, 24, fan, fanCap);
            m.Cylinder(0, 0.0, 0.52, 0.2, 0.04, 0, 0, 1, 24, fan, fanCap);
            m.Cylinder(0, -0.5, 0.52, 0.2, 0.04, 0, 0, 1, 24, fan, fanCap);
            m.Box(0.46, 0, 0, 0.03, 1.4, 0.9, glass);
            m.Box(0, -0.66, 0.5, 0.5, 0.02, 0.02, led);
            return m;
        }

        // Видеокарта: кожух, два вентилятора, металлическая планка с портами, подсветка
        public static Mesh3D Gpu()
        {
            var own = ModelFiles.Load("gpu");   // своя видеокарта из models\gpu.fbx, если она там есть и включена
            if (own != null) return own;
            var m = new Mesh3D();
            Color shroud = Color.FromArgb(28, 28, 32), fan = Color.FromArgb(22, 22, 26), fanCap = Color.FromArgb(58, 60, 68);
            Color bracket = Color.FromArgb(150, 156, 166), led = Theme.Accent;
            m.Box(0, 0, 0, 1.7, 0.62, 0.26, shroud);
            m.Box(-0.9, 0, 0, 0.1, 0.66, 0.28, bracket);
            m.Cylinder(-0.5, 0, 0.14, 0.24, 0.03, 0, 0, 1, 28, fan, fanCap);
            m.Cylinder(0.5, 0, 0.14, 0.24, 0.03, 0, 0, 1, 28, fan, fanCap);
            m.Box(0, -0.33, 0.14, 1.5, 0.02, 0.02, led);
            return m;
        }
    }
}
