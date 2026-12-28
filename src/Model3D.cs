using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Простая 3D-модель из многоугольников. Без внешних файлов и библиотек: модели строятся в коде (Models3D.cs)
    // или читаются из папки models (Fbx.cs). Рисует их Raster3D
    class Mesh3D
    {
        public readonly List<double[]> V = new List<double[]>();   // вершины: x — вправо, y — вверх, z — к зрителю
        public readonly List<int[]> F = new List<int[]>();          // грани: номера вершин
        public readonly List<Color> C = new List<Color>();          // цвет каждой грани; A меньше 255 — стекло
        public readonly List<double[][]> UV = new List<double[][]>();   // координаты текстуры вершин грани (null — без текстуры)
        public readonly List<Bitmap> Tex = new List<Bitmap>();          // текстура грани (null — грань одного цвета C)
        public readonly HashSet<int> Lit = new HashSet<int>();          // грани, которые светятся сами: экран, подсветка
        public readonly List<Spin> Spins = new List<Spin>();            // что крутится: лопасти вентиляторов
        public double Ambient = 0.42;                               // минимальная яркость граней в тени (светлые модели — больше)

        // Вершины From..To крутятся вокруг оси Axis, проходящей через Center
        public class Spin { public int From, To; public double[] Center, Axis; public double Speed = 1; }

        public int Add(double x, double y, double z) { V.Add(new[] { x, y, z }); return V.Count - 1; }

        public void Face(int[] idx, Color c, bool lit = false)
        {
            if (lit) Lit.Add(F.Count);
            F.Add(idx); C.Add(c); UV.Add(null); Tex.Add(null);
        }

        // Четырёхугольник по четырём точкам
        public void Quad(double[] a, double[] b, double[] c, double[] d, Color color, bool lit = false)
        {
            int n = V.Count;
            foreach (var p in new[] { a, b, c, d }) Add(p[0], p[1], p[2]);
            Face(new[] { n, n + 1, n + 2, n + 3 }, color, lit);
        }

        // То же с картинкой: a — левый верхний угол, b — правый верхний, c — правый нижний, d — левый нижний
        public void Picture(double[] a, double[] b, double[] c, double[] d, Bitmap bmp)
        {
            Quad(a, b, c, d, Color.Black, true);
            UV[UV.Count - 1] = new[] { new double[] { 0, 1 }, new double[] { 1, 1 }, new double[] { 1, 0 }, new double[] { 0, 0 } };
            Tex[Tex.Count - 1] = bmp;
        }

        // Прямоугольный брусок: центр (cx, cy, cz) и размеры по осям
        public void Box(double cx, double cy, double cz, double sx, double sy, double sz, Color c, bool lit = false)
        {
            double hx = sx / 2, hy = sy / 2, hz = sz / 2;
            int b = V.Count;
            Add(cx - hx, cy - hy, cz - hz); Add(cx + hx, cy - hy, cz - hz); Add(cx + hx, cy + hy, cz - hz); Add(cx - hx, cy + hy, cz - hz);
            Add(cx - hx, cy - hy, cz + hz); Add(cx + hx, cy - hy, cz + hz); Add(cx + hx, cy + hy, cz + hz); Add(cx - hx, cy + hy, cz + hz);
            Face(new[] { b + 4, b + 5, b + 6, b + 7 }, c, lit);   // перед
            Face(new[] { b + 1, b + 0, b + 3, b + 2 }, c, lit);   // зад
            Face(new[] { b + 0, b + 4, b + 7, b + 3 }, c, lit);   // левая
            Face(new[] { b + 5, b + 1, b + 2, b + 6 }, c, lit);   // правая
            Face(new[] { b + 3, b + 7, b + 6, b + 2 }, c, lit);   // верх
            Face(new[] { b + 0, b + 1, b + 5, b + 4 }, c, lit);   // низ
        }

        // Два направления поперёк оси n: в этой плоскости лежат круги
        static void Across(double[] n, out double[] u, out double[] v)
        {
            u = Norm(Cross(n, Math.Abs(n[1]) < 0.9 ? new double[] { 0, 1, 0 } : new double[] { 1, 0, 0 }));
            v = Cross(n, u);
        }

        static double[] At(double[] o, double[] n, double[] u, double[] v, double r, double a, double up)
        {
            double c = Math.Cos(a) * r, s = Math.Sin(a) * r;
            return new[] { o[0] + n[0] * up + u[0] * c + v[0] * s, o[1] + n[1] * up + u[1] * c + v[1] * s, o[2] + n[2] * up + u[2] * c + v[2] * s };
        }

        // Цилиндр (вентилятор, линза): центр, радиус, высота и направление оси (ax, ay, az)
        public void Cylinder(double cx, double cy, double cz, double r, double h, double ax, double ay, double az, int seg, Color side, Color cap)
        {
            double[] n = Norm(new[] { ax, ay, az }), o = { cx, cy, cz }, u, v;
            Across(n, out u, out v);
            int b = V.Count;
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < seg; i++) V.Add(At(o, n, u, v, r, 2 * Math.PI * i / seg, pass == 0 ? -h / 2 : h / 2));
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

        // Плоское кольцо вокруг оси n: цвет может меняться по кругу (part — от 0 до 1)
        public void Ring(double[] o, double[] n, double r0, double r1, int seg, Func<double, Color> color, bool lit)
        {
            double[] u, v;
            n = Norm(n);
            Across(n, out u, out v);
            int b = V.Count;
            for (int i = 0; i < seg; i++) { V.Add(At(o, n, u, v, r0, 2 * Math.PI * i / seg, 0)); V.Add(At(o, n, u, v, r1, 2 * Math.PI * i / seg, 0)); }
            for (int i = 0; i < seg; i++)
            {
                int j = (i + 1) % seg;
                Face(new[] { b + i * 2, b + i * 2 + 1, b + j * 2 + 1, b + j * 2 }, color((i + 0.5) / seg), lit);
            }
        }

        // Вентилятор: тёмный круг, светящееся кольцо, лопасти и втулка. n — куда дует. Лопасти крутятся
        public void Fan(double[] o, double[] n, double r, int blades, Color blade, Color light)
        {
            double[] u, v;
            n = Norm(n);
            Across(n, out u, out v);
            Func<double, double[]> up = h => new[] { o[0] + n[0] * h * r, o[1] + n[1] * h * r, o[2] + n[2] * h * r };
            Ring(up(0), n, 0, r * 0.9, 28, p => Color.FromArgb(20, 23, 29), false);
            Ring(up(0.02), n, r * 0.9, r, 36, p => light, true);
            Ring(up(0.02), n, r * 0.78, r * 0.9, 28, p => Color.FromArgb(70, light), true);   // отсвет кольца внутрь
            Ring(up(0.02), n, r * 0.6, r * 0.78, 28, p => Color.FromArgb(30, light), true);
            int from = V.Count;
            for (int i = 0; i < blades; i++)
            {
                // лопасть загнута и повёрнута к потоку: передний край выше заднего
                double a = 2 * Math.PI * i / blades, w = 2 * Math.PI / blades * 0.72;
                int b = V.Count;
                for (int k = 0; k <= 3; k++)
                {
                    double t = k / 3.0, rr = r * (0.26 + 0.6 * t), turn = a + t * t * 0.55;
                    V.Add(At(o, n, u, v, rr, turn, r * 0.17));
                    V.Add(At(o, n, u, v, rr, turn + w * (1 - 0.15 * t), r * 0.05));
                }
                for (int k = 0; k < 3; k++) Face(new[] { b + k * 2, b + k * 2 + 2, b + k * 2 + 3, b + k * 2 + 1 }, blade);
            }
            var hub = up(0.11);
            Cylinder(hub[0], hub[1], hub[2], r * 0.28, r * 0.2, n[0], n[1], n[2], 18, Theme.Blend(blade, Color.Black, 0.35f), Theme.Blend(blade, Color.Black, 0.2f));
            Spins.Add(new Spin { From = from, To = V.Count, Center = (double[])o.Clone(), Axis = n });
        }

        // Добавить другую модель: уменьшить в sc раз, повернуть вокруг вертикальной оси на turn и сдвинуть на (dx, dy, dz)
        public void Merge(Mesh3D o, double sc, double dx, double dy, double dz, double turn = 0)
        {
            int b = V.Count, faces = F.Count;
            double c = Math.Cos(turn), s = Math.Sin(turn);
            Func<double[], double, double[]> move = (p, k) => new[] { (p[0] * c + p[2] * s) * k, p[1] * k, (p[2] * c - p[0] * s) * k };
            foreach (var p in o.V) { var q = move(p, sc); Add(q[0] + dx, q[1] + dy, q[2] + dz); }
            for (int i = 0; i < o.F.Count; i++)
            {
                Face(o.F[i].Select(k => b + k).ToArray(), o.C[i], o.Lit.Contains(i));
                UV[UV.Count - 1] = o.UV[i];
                Tex[Tex.Count - 1] = o.Tex[i];
            }
            foreach (var x in o.Spins)
            {
                var q = move(x.Center, sc);
                Spins.Add(new Spin { From = b + x.From, To = b + x.To, Center = new[] { q[0] + dx, q[1] + dy, q[2] + dz }, Axis = move(x.Axis, 1), Speed = x.Speed });
            }
            if (o.Ambient > Ambient) for (int i = faces; i < F.Count; i++) own[i] = o.Ambient;   // светлая модель остаётся светлой и в сцене
        }

        // Повернуть всё, что добавлено после вершины from, вокруг горизонтальной оси, проходящей через (y, z)
        public void Tilt(int from, double angle, double y, double z)
        {
            double c = Math.Cos(angle), s = Math.Sin(angle);
            for (int i = from; i < V.Count; i++)
            {
                double py = V[i][1] - y, pz = V[i][2] - z;
                V[i] = new[] { V[i][0], y + py * c - pz * s, z + py * s + pz * c };
            }
        }

        readonly Dictionary<int, double> own = new Dictionary<int, double>();   // своя Ambient у части граней
        public double AmbientOf(int face) { double a; return own.TryGetValue(face, out a) ? a : Ambient; }

        // Мягкая тень на полу под моделью
        public void Shadow(double cx, double y, double cz, double rx, double rz, int strength)
        {
            const int layers = 7, seg = 32;
            for (int k = 0; k < layers; k++)
            {
                double part = 1 - k / (double)layers * 0.62;
                int b = V.Count;
                for (int i = 0; i < seg; i++) Add(cx + Math.Cos(2 * Math.PI * i / seg) * rx * part, y + k * 0.0004, cz + Math.Sin(2 * Math.PI * i / seg) * rz * part);
                Face(Enumerable.Range(b, seg).ToArray(), Color.FromArgb(strength, 0, 0, 0), true);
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
            Face(Enumerable.Range(b, n).ToArray(), cap);
            Face(Enumerable.Range(b + n, n).ToArray(), cap);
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
            Face(Enumerable.Range(b, n).ToArray(), cap);
            Face(Enumerable.Range(b + (k - 1) * n, n).ToArray(), cap);
        }

        // Трубка (ремень, кабель) вдоль пути: круглая и без щелей на изгибах
        public void Tube(List<double[]> path, double radius, Color c, bool lit = false)
        {
            const int seg = 10;
            int b = V.Count, n = path.Count;
            double[] u = null;
            for (int i = 0; i < n; i++)
            {
                double[] p = path[Math.Max(0, i - 1)], q = path[Math.Min(n - 1, i + 1)], d = Norm(new[] { q[0] - p[0], q[1] - p[1], q[2] - p[2] }), w;
                // поперечник переносим от точки к точке, иначе трубка перекручивается
                if (u == null) Across(d, out u, out w);
                else
                {
                    double k = u[0] * d[0] + u[1] * d[1] + u[2] * d[2];
                    u = Norm(new[] { u[0] - k * d[0], u[1] - k * d[1], u[2] - k * d[2] });
                    w = Cross(d, u);
                }
                for (int s = 0; s < seg; s++) V.Add(At(path[i], d, u, w, radius, 2 * Math.PI * s / seg, 0));
            }
            for (int i = 0; i + 1 < n; i++)
                for (int s = 0; s < seg; s++)
                {
                    int t = (s + 1) % seg;
                    Face(new[] { b + i * seg + s, b + i * seg + t, b + (i + 1) * seg + t, b + (i + 1) * seg + s }, c, lit);
                }
            Face(Enumerable.Range(b, seg).ToArray(), c, lit);
            Face(Enumerable.Range(b + (n - 1) * seg, seg).ToArray(), c, lit);
        }

        // Плоская лента вдоль пути (ремень шлема): side — куда смотрит её ширина
        public void Band(List<double[]> path, double[] side, double width, double thick, Color c)
        {
            int b = V.Count, n = path.Count;
            for (int i = 0; i < n; i++)
            {
                double[] p = path[Math.Max(0, i - 1)], q = path[Math.Min(n - 1, i + 1)], d = Norm(new[] { q[0] - p[0], q[1] - p[1], q[2] - p[2] });
                double k = side[0] * d[0] + side[1] * d[1] + side[2] * d[2];
                double[] s = Norm(new[] { side[0] - k * d[0], side[1] - k * d[1], side[2] - k * d[2] }), t = Cross(d, s), o = path[i];
                foreach (var x in new[] { new[] { 1, 1 }, new[] { -1, 1 }, new[] { -1, -1 }, new[] { 1, -1 } })
                    Add(o[0] + (s[0] * x[0] * width + t[0] * x[1] * thick) / 2, o[1] + (s[1] * x[0] * width + t[1] * x[1] * thick) / 2, o[2] + (s[2] * x[0] * width + t[2] * x[1] * thick) / 2);
            }
            for (int i = 0; i + 1 < n; i++)
                for (int k = 0; k < 4; k++) Face(new[] { b + i * 4 + k, b + i * 4 + (k + 1) % 4, b + (i + 1) * 4 + (k + 1) % 4, b + (i + 1) * 4 + k }, c);
            Face(new[] { b, b + 1, b + 2, b + 3 }, c);
            Face(new[] { b + (n - 1) * 4, b + (n - 1) * 4 + 1, b + (n - 1) * 4 + 2, b + (n - 1) * 4 + 3 }, c);
        }

        // Плавная линия через точки: для кабелей
        public static List<double[]> Curve(params double[][] pts)
        {
            var list = new List<double[]>();
            for (int i = 0; i + 1 < pts.Length; i++)
            {
                double[] a = pts[Math.Max(0, i - 1)], b = pts[i], c = pts[i + 1], d = pts[Math.Min(pts.Length - 1, i + 2)];
                for (int k = 0; k < 8; k++)
                {
                    double t = k / 8.0;
                    list.Add(Enumerable.Range(0, 3).Select(j => 0.5 * (2 * b[j] + (c[j] - a[j]) * t + (2 * a[j] - 5 * b[j] + 4 * c[j] - d[j]) * t * t + (3 * b[j] - a[j] - 3 * c[j] + d[j]) * t * t * t)).ToArray());
                }
            }
            list.Add(pts[pts.Length - 1]);
            return list;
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
                    x *= 1 + (topScale - 1) * (y / h + 0.5);
                    pts.Add(new[] { cx + x, cy + y, 0.0 });
                }
            return pts;
        }

        // Самая нижняя точка модели: по ней ставят модель на пол
        public double MinY { get { return V.Count == 0 ? 0 : V.Min(p => p[1]); } }

        // Радиус описанной сферы
        public double Radius { get { return V.Count == 0 ? 0 : V.Max(p => Math.Sqrt(p[0] * p[0] + p[1] * p[1] + p[2] * p[2])); } }

        // ---------- направления вершин для света: у соседних граней одной поверхности — общие, поэтому корпус выглядит гладким, а не гранёным
        float[][] smooth;

        // Для каждой грани — по три числа на вершину. Считается один раз
        public float[][] Normals()
        {
            if (smooth != null && smooth.Length == F.Count) return smooth;
            var flat = new double[F.Count][];
            var around = new List<int>[V.Count];
            for (int i = 0; i < F.Count; i++)
            {
                // сумма по всем сторонам: работает и у многоугольника, где три первые точки почти на одной прямой
                double x = 0, y = 0, z = 0;
                int[] f = F[i];
                for (int k = 0; k < f.Length; k++)
                {
                    double[] a = V[f[k]], b = V[f[(k + 1) % f.Length]];
                    x += (a[1] - b[1]) * (a[2] + b[2]);
                    y += (a[2] - b[2]) * (a[0] + b[0]);
                    z += (a[0] - b[0]) * (a[1] + b[1]);
                    (around[f[k]] ?? (around[f[k]] = new List<int>())).Add(i);
                }
                flat[i] = Norm(new[] { x, y, z });
            }
            var res = new float[F.Count][];
            for (int i = 0; i < F.Count; i++)
            {
                int[] f = F[i];
                double[] n = flat[i];
                res[i] = new float[f.Length * 3];
                for (int k = 0; k < f.Length; k++)
                {
                    double x = 0, y = 0, z = 0;
                    foreach (int j in around[f[k]])
                    {
                        double[] m = flat[j];
                        if (n[0] * m[0] + n[1] * m[1] + n[2] * m[2] < 0.64) continue;   // угол больше 50° — это ребро, его не сглаживаем
                        x += m[0]; y += m[1]; z += m[2];
                    }
                    double[] s = Norm(new[] { x, y, z });
                    for (int c = 0; c < 3; c++) res[i][k * 3 + c] = (float)s[c];
                }
            }
            return smooth = res;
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

    // Окно с 3D-моделью: тащишь мышкой — модель поворачивается. Навёл мышь — крутятся вентиляторы.
    // Пока ничего не движется, модель не рисуется заново: показывается готовая картинка
    class Model3DView : Control
    {
        Mesh3D mesh;
        public Mesh3D Mesh { get { return mesh; } set { mesh = value; fit = null; Invalidate(); } }
        public double Fill = 0.94;          // какую долю окна занимает модель
        public Image Flat;                  // плоская картинка — показывается, если 3D выключено
        public double Yaw = -0.5, Pitch = 0.22;   // поворот в радианах вокруг вертикали и наклон: больше нуля — смотрим сверху
        public double Entrance;                // на сколько модель доворачивается, когда страница открылась
        public Action<Graphics> Under;      // нарисовать то, что под моделью; null — просто BackColor

        readonly Tween turn = new Tween(0);
        System.Windows.Forms.Timer anim;    // работает, только пока что-то движется
        bool drag, over, swinging;
        Point last;
        double home = double.NaN;           // угол, к которому модель возвращается при открытии страницы
        double phase, speed;                // угол и скорость вентиляторов
        int tickAt;

        Raster3D.Canvas canvas;             // большие буферы держим только на время движения
        Bitmap frame;
        object[] drawn;                     // при каких условиях нарисована frame
        double[] fit;                       // масштаб и сдвиг, чтобы модель помещалась целиком при любом повороте
        Size fitSize;

        static readonly double[] Key = Mesh3D.Norm(new[] { 0.42, 0.72, 0.62 }), Fill2 = Mesh3D.Norm(new[] { -0.75, 0.1, 0.5 });
        static readonly double[] Half = Mesh3D.Norm(new[] { Key[0], Key[1], Key[2] + 1 });

        public Model3DView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            Cursor = Cursors.Hand;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { if (anim != null) anim.Dispose(); if (frame != null) frame.Dispose(); frame = null; canvas = null; }
            base.Dispose(disposing);
        }

        // ---------- движение
        void Animate()
        {
            if (!ThreeD.On || !Motion.On) return;
            if (anim == null)
            {
                anim = new System.Windows.Forms.Timer { Interval = 15 };
                anim.Tick += delegate { Step(); };
            }
            if (!anim.Enabled) { tickAt = Environment.TickCount; anim.Start(); }
        }

        void Step()
        {
            int now = Environment.TickCount;
            double dt = Math.Min(0.1, unchecked(now - tickAt) / 1000.0);
            tickAt = now;
            if (swinging) { Yaw = turn.Value; swinging = turn.Running; }
            // вентиляторы разгоняются и останавливаются плавно
            double want = over && mesh != null && mesh.Spins.Count > 0 ? 9 : 0;
            speed += (want - speed) * Math.Min(1, dt * 4);
            if (want == 0 && speed < 0.15) speed = 0;
            phase += speed * dt;
            if (!swinging && speed == 0) { anim.Stop(); canvas = null; }
            Invalidate();
        }

        // Плавно повернуться: видно, что модель объёмная и её можно крутить
        public void Swing(double from, double to)
        {
            Yaw = to;
            Invalidate();
            if (!Motion.On || !ThreeD.On || !IsHandleCreated) return;
            turn.To((float)from, 0);
            turn.To((float)to, 1100);
            Yaw = from;
            swinging = true;
            Animate();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) { over = drag = swinging = false; speed = 0; if (anim != null) anim.Stop(); canvas = null; return; }
            if (Entrance == 0) return;
            if (double.IsNaN(home)) home = Yaw;
            Swing(home - Entrance, home);
        }

        protected override void OnMouseEnter(EventArgs e) { over = true; if (mesh != null && mesh.Spins.Count > 0) Animate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = false; base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && ThreeD.On) { drag = true; swinging = false; last = e.Location; }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { drag = false; if (anim == null || !anim.Enabled) canvas = null; base.OnMouseUp(e); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (drag)
            {
                Yaw += (e.X - last.X) * 0.012;
                Pitch = Math.Max(-0.5, Math.Min(1.3, Pitch + (e.Y - last.Y) * 0.012));
                last = e.Location;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        // ---------- рисование
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (Under != null) Under(g); else g.Clear(BackColor);
            if (!ThreeD.On)
            {
                if (Flat != null) g.DrawImage(Flat, 0, 0, Width, Height);
                return;
            }
            try
            {
                var now = new object[] { mesh, Width, Height, Yaw, Pitch, phase, Fill };
                if (frame == null || drawn == null || !now.SequenceEqual(drawn))
                {
                    if (frame != null) frame.Dispose();
                    frame = Render(mesh, Width, Height);
                    drawn = now;
                }
                if (frame == null) return;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(frame, new Rectangle(0, 0, Width, Height), new Rectangle(0, 0, frame.Width, frame.Height), GraphicsUnit.Pixel);
            }
            catch (Exception) { }   // испорченная модель не должна ронять окно — просто не рисуется
        }

        // Точка модели после поворота: сначала вокруг вертикали, потом наклон — как предмет на вращающейся подставке
        static void Turn(double x, double y, double z, double cy, double sy, double cp, double sp, out double rx, out double ry, out double rz)
        {
            double z1 = z * cy - x * sy;
            rx = x * cy + z * sy;
            ry = y * cp - z1 * sp;
            rz = y * sp + z1 * cp;
        }

        // Масштаб и сдвиг: модель при любом повороте вокруг вертикали помещается в окно и не меняет размер
        double[] Fit(Mesh3D m, int w, int h)
        {
            if (fit != null && fitSize.Width == w && fitSize.Height == h) return fit;
            double far = Math.Max(0.3, m.Radius) * 5.5, side = 1e-6, low = double.MaxValue, high = double.MinValue;
            double cp = Math.Cos(Pitch), sp = Math.Sin(Pitch);
            for (int k = 0; k < 24; k++)
            {
                double a = Math.PI * 2 * k / 24, cy = Math.Cos(a), sy = Math.Sin(a);
                foreach (var p in m.V)
                {
                    double x, y, z;
                    Turn(p[0], p[1], p[2], cy, sy, cp, sp, out x, out y, out z);
                    double s = far / (far - z);
                    side = Math.Max(side, Math.Abs(x * s));
                    low = Math.Min(low, y * s);
                    high = Math.Max(high, y * s);
                }
            }
            fitSize = new Size(w, h);
            return fit = new[] { Math.Min(w * 0.5 * Fill / side, h * Fill / Math.Max(1e-6, high - low)), (low + high) / 2, far };
        }

        internal Bitmap Render(Mesh3D m, int w, int h)
        {
            if (m == null || m.V.Count == 0 || m.F.Count == 0 || w < 2 || h < 2) return null;
            var f3 = Fit(m, w, h);
            double scale = f3[0], middle = f3[1], far = f3[2];
            double cp = Math.Cos(Pitch), sp = Math.Sin(Pitch), cy = Math.Cos(Yaw), sy = Math.Sin(Yaw);
            var pts = new float[m.V.Count * 3];
            var spun = Spun(m);
            for (int i = 0; i < m.V.Count; i++)
            {
                double x, y, z;
                double[] p = spun != null && spun[i] != null ? spun[i] : m.V[i];
                Turn(p[0], p[1], p[2], cy, sy, cp, sp, out x, out y, out z);
                double s = far / Math.Max(far * 0.05, far - z);
                pts[i * 3] = (float)(w / 2.0 + x * s * scale);
                pts[i * 3 + 1] = (float)(h / 2.0 - (y * s - middle) * scale);
                pts[i * 3 + 2] = (float)(s / far);
            }

            var normals = m.Normals();
            if (canvas == null || canvas.Width != w || canvas.Height != h) canvas = new Raster3D.Canvas(w, h);
            canvas.Clear();
            RendersForTest++;
            var glass = new List<Raster3D.Tri>();
            var light = new float[64];
            for (int fi = 0; fi < m.F.Count; fi++)
            {
                int[] f = m.F[fi];
                if (f.Length < 3) continue;
                Color c = m.C[fi];
                bool lit = m.Lit.Contains(fi);
                double[][] uv = m.UV[fi];
                Bitmap tex = m.Tex[fi];
                bool textured = uv != null && uv.Length == f.Length && tex != null;
                if (light.Length < f.Length * 3) light = new float[f.Length * 3];
                double amb = m.AmbientOf(fi);
                // к зрителю повёрнута та сторона грани, которую он видит: у замкнутых корпусов это всегда наружная
                bool flip = Away(pts, f);
                for (int k = 0; k < f.Length; k++)
                {
                    if (lit) { light[k * 3] = textured ? 1 : c.R; light[k * 3 + 1] = textured ? 0 : c.G; light[k * 3 + 2] = c.B; continue; }
                    double nx, ny, nz;
                    Turn(normals[fi][k * 3], normals[fi][k * 3 + 1], normals[fi][k * 3 + 2], cy, sy, cp, sp, out nx, out ny, out nz);
                    if (flip) { nx = -nx; ny = -ny; nz = -nz; }
                    double shade = amb + (1 - amb) * (0.9 * Math.Max(0, nx * Key[0] + ny * Key[1] + nz * Key[2]) + 0.4 * Math.Max(0, nx * Fill2[0] + ny * Fill2[1] + nz * Fill2[2]));
                    double shine = Math.Max(0, nx * Half[0] + ny * Half[1] + nz * Half[2]);
                    shine *= shine; shine *= shine; shine *= shine; shine *= shine * shine;   // блик: только там, где свет отражается прямо в глаза
                    double rim = 1 - Math.Max(0, nz);
                    rim = rim * rim * rim * 30;                                                // холодный контур по краям: тёмный корпус не сливается с фоном
                    if (textured) { light[k * 3] = (float)shade; light[k * 3 + 1] = (float)(shine * 40); }
                    else
                    {
                        light[k * 3] = (float)(c.R * shade + shine * 46 + rim * 0.45);
                        light[k * 3 + 1] = (float)(c.G * shade + shine * 46 + rim * 0.7);
                        light[k * 3 + 2] = (float)(c.B * shade + shine * 46 + rim);
                    }
                }
                int[] px = textured ? Raster3D.PixelsOf(tex) : null;
                float distance = 0;
                foreach (int v in f) distance += pts[v * 3 + 2] / f.Length;
                for (int k = 1; k + 1 < f.Length; k++)
                {
                    int a = f[0] * 3, b = f[k] * 3, d = f[k + 1] * 3, lb = k * 3, ld = lb + 3;
                    var t = new Raster3D.Tri
                    {
                        X0 = pts[a], Y0 = pts[a + 1], Z0 = pts[a + 2], X1 = pts[b], Y1 = pts[b + 1], Z1 = pts[b + 2], X2 = pts[d], Y2 = pts[d + 1], Z2 = pts[d + 2],
                        R0 = light[0], G0 = light[1], B0 = light[2], R1 = light[lb], G1 = light[lb + 1], B1 = light[lb + 2], R2 = light[ld], G2 = light[ld + 1], B2 = light[ld + 2],
                        Alpha = textured ? 255 : c.A, Face = fi + 1, Far = distance
                    };
                    if (textured)
                    {
                        t.Tex = px; t.TexW = tex.Width; t.TexH = tex.Height;
                        t.U0 = (float)uv[0][0]; t.V0 = (float)uv[0][1];
                        t.U1 = (float)uv[k][0]; t.V1 = (float)uv[k][1];
                        t.U2 = (float)uv[k + 1][0]; t.V2 = (float)uv[k + 1][1];
                    }
                    if (t.Alpha < 255) glass.Add(t); else canvas.Draw(ref t);
                }
            }
            // стекло — после всего остального, от дальнего к ближнему (треугольники одной грани идут подряд)
            foreach (var x in glass.OrderBy(q => q.Far)) { var t = x; canvas.Draw(ref t); }
            var res = canvas.ToBitmap();
            if (!drag && (anim == null || !anim.Enabled)) canvas = null;
            return res;
        }

        // Смотрит ли грань от зрителя: видно по направлению обхода её вершин на экране
        static bool Away(float[] pts, int[] f)
        {
            double area = 0;
            for (int k = 0; k < f.Length; k++)
            {
                int a = f[k] * 3, b = f[(k + 1) % f.Length] * 3;
                area += (double)pts[a] * pts[b + 1] - (double)pts[b] * pts[a + 1];
            }
            // на экране y направлен вниз, поэтому обход против часовой стрелки (лицом к зрителю) даёт отрицательную площадь
            return area > 0;
        }

        // Вершины, которые повернулись вместе с вентиляторами (null — никто не крутился)
        double[][] Spun(Mesh3D m)
        {
            if (phase == 0 || m.Spins.Count == 0) return null;
            var res = new double[m.V.Count][];
            foreach (var x in m.Spins)
            {
                double a = phase * x.Speed, c = Math.Cos(a), s = Math.Sin(a);
                double[] n = x.Axis;
                for (int i = x.From; i < x.To; i++)
                {
                    double[] p = { m.V[i][0] - x.Center[0], m.V[i][1] - x.Center[1], m.V[i][2] - x.Center[2] }, q = Mesh3D.Cross(n, p);
                    double k = (n[0] * p[0] + n[1] * p[1] + n[2] * p[2]) * (1 - c);
                    res[i] = new[] { x.Center[0] + p[0] * c + q[0] * s + n[0] * k, x.Center[1] + p[1] * c + q[1] * s + n[1] * k, x.Center[2] + p[2] * c + q[2] * s + n[2] * k };
                }
            }
            return res;
        }

        // ---------- для проверки
        internal bool HoldsBuffers { get { return canvas != null; } }
        internal int RendersForTest;
        internal void SpinForTest(double angle) { phase = angle; Invalidate(); }
    }
}
