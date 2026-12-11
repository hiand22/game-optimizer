using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace VrOptimizer
{
    // Чтение бинарного FBX (версии 7.x, файлы Blender и других программ): вершины и полигоны.
    // Сама модель в программу не входит: её кладёт пользователь в папку models рядом с программой.
    // Любой повреждённый или неизвестный файл — просто нет модели, и показывается встроенная.
    static class FbxReader
    {
        // Пределы: чужой файл не должен замедлять или ронять программу
        const long MaxFile = 60L * 1024 * 1024;
        const long MaxRaw = 64L * 1024 * 1024;
        const int MaxVerts = 300000;
        const int MaxFaces = 30000;          // больше — окно начнёт тормозить при повороте
        const long MaxTexFile = 40L * 1024 * 1024;
        const long MaxTexPixels = 4096L * 4096L;

        class Node
        {
            public string Name;
            public List<object> Props = new List<object>();
            public List<Node> Children = new List<Node>();
        }

        class Arr
        {
            public char T;
            public int Count;
            public byte[] Raw;
        }

        // Загрузить модель: размер нормирован (радиус около 0.7), центр — в начале координат.
        // texturePath — картинка с основным цветом (необязательно): цвет каждой грани берётся из неё по UV-координатам
        public static Mesh3D Load(string path, Color color, string texturePath = null)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length > MaxFile) return null;
                var top = new Parser(File.ReadAllBytes(path)).ReadAll();
                Node geo = null;
                foreach (var n in top) { geo = FindGeometry(n); if (geo != null) break; }
                if (geo == null) return null;
                // текстура необязательна: битая или огромная картинка — модель всё равно покажется, в один цвет
                Bitmap tex = LoadTexture(texturePath);
                try
                {
                    return Build(geo, color, tex);
                }
                finally
                {
                    if (tex != null) tex.Dispose();
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        static Bitmap LoadTexture(string path)
        {
            try
            {
                if (path == null || !File.Exists(path) || new FileInfo(path).Length > MaxTexFile) return null;
                var bmp = new Bitmap(path);
                if ((long)bmp.Width * bmp.Height > MaxTexPixels)
                {
                    bmp.Dispose();
                    return null;
                }
                return bmp;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Средний цвет грани: по вершинам и по её центру, из картинки (UV-координаты: v идёт снизу вверх)
        static Color FaceColor(Bitmap tex, List<double[]> uvs, Color fallback)
        {
            if (tex == null || uvs.Count == 0) return fallback;
            var pts = new List<double[]>(uvs);
            pts.Add(new[] { uvs.Average(q => q[0]), uvs.Average(q => q[1]) });
            double r = 0, g = 0, b = 0;
            foreach (var q in pts)
            {
                int x = Math.Max(0, Math.Min(tex.Width - 1, (int)(q[0] * (tex.Width - 1))));
                int y = Math.Max(0, Math.Min(tex.Height - 1, (int)((1 - q[1]) * (tex.Height - 1))));
                Color c = tex.GetPixel(x, y);
                r += c.R; g += c.G; b += c.B;
            }
            int n = pts.Count;
            return Color.FromArgb(255, (int)(r / n), (int)(g / n), (int)(b / n));
        }

        static Node FindGeometry(Node n)
        {
            if (n.Name == "Geometry" && n.Children.Any(c => c.Name == "Vertices") && n.Children.Any(c => c.Name == "PolygonVertexIndex")) return n;
            foreach (var c in n.Children)
            {
                var g = FindGeometry(c);
                if (g != null) return g;
            }
            return null;
        }

        static Mesh3D Build(Node geo, Color color, Bitmap tex)
        {
            var va = geo.Children.First(c => c.Name == "Vertices").Props.FirstOrDefault() as Arr;
            var ia = geo.Children.First(c => c.Name == "PolygonVertexIndex").Props.FirstOrDefault() as Arr;
            if (va == null || ia == null || va.Count < 9) return null;

            // UV-координаты (по вершинам полигонов): UV — пары u, v; UVIndex — номер пары для каждой позиции полигона
            Arr uv = null, uvIdx = null;
            var layer = geo.Children.FirstOrDefault(c => c.Name == "LayerElementUV");
            if (layer != null)
            {
                uv = layer.Children.Where(c => c.Name == "UV").Select(c => c.Props.FirstOrDefault() as Arr).FirstOrDefault();
                uvIdx = layer.Children.Where(c => c.Name == "UVIndex").Select(c => c.Props.FirstOrDefault() as Arr).FirstOrDefault();
            }

            int nv = va.Count / 3;
            if (nv > MaxVerts) return null;
            var p = new double[nv][];
            for (int i = 0; i < nv; i++)
            {
                p[i] = new[] { Num(va, i * 3), Num(va, i * 3 + 1), Num(va, i * 3 + 2) };
            }

            // центр по габаритам и масштаб до радиуса 0.7
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            foreach (var v in p)
            {
                minX = Math.Min(minX, v[0]); maxX = Math.Max(maxX, v[0]);
                minY = Math.Min(minY, v[1]); maxY = Math.Max(maxY, v[1]);
                minZ = Math.Min(minZ, v[2]); maxZ = Math.Max(maxZ, v[2]);
            }
            double cx = (minX + maxX) / 2, cy = (minY + maxY) / 2, cz = (minZ + maxZ) / 2;
            double radius = 0;
            foreach (var v in p)
                radius = Math.Max(radius, Math.Sqrt(Math.Pow(v[0] - cx, 2) + Math.Pow(v[1] - cy, 2) + Math.Pow(v[2] - cz, 2)));
            if (radius < 1e-9) return null;
            double k = 0.7 / radius;

            var m = new Mesh3D();
            foreach (var v in p)
                m.V.Add(new[] { (v[0] - cx) * k, (v[1] - cy) * k, (v[2] - cz) * k });
            foreach (var v in m.V)
                foreach (double c in v)
                    if (double.IsNaN(c) || double.IsInfinity(c)) return null;   // испорченные координаты — модели нет

            // полигоны: отрицательный индекс — последняя вершина полигона (индекс = ~значение)
            int nuv = uv == null ? 0 : uv.Count / 2;
            var poly = new List<int>();
            var uvs = new List<double[]>();
            for (int i = 0; i < ia.Count; i++)
            {
                int v = BitConverter.ToInt32(ia.Raw, i * 4);
                int vi = v < 0 ? ~v : v;
                if (nuv > 0)
                {
                    int ui = uvIdx != null && i < uvIdx.Count ? BitConverter.ToInt32(uvIdx.Raw, i * 4) : i;
                    if (ui >= 0 && ui < nuv) uvs.Add(new[] { Num(uv, ui * 2), Num(uv, ui * 2 + 1) });
                }
                poly.Add(vi);
                if (v < 0)
                {
                    if (poly.Count >= 3 && poly.All(x => x >= 0 && x < nv))
                    {
                        if (m.F.Count >= MaxFaces) return null;
                        m.F.Add(poly.ToArray());
                        m.C.Add(uvs.Count == poly.Count ? FaceColor(tex, uvs, color) : color);
                    }
                    poly.Clear();
                    uvs.Clear();
                }
            }
            m.Ambient = 0.66;   // модель с текстурой светлее: тени не делают белый корпус серым
            return m.F.Count > 0 ? m : null;
        }

        static double Num(Arr a, int i)
        {
            if (a.T == 'f') return BitConverter.ToSingle(a.Raw, i * 4);
            return BitConverter.ToDouble(a.Raw, i * 8);
        }

        // Разбор структуры файла. Все размеры проверяются: испорченный файл не должен ронять программу
        class Parser
        {
            readonly byte[] d;
            int pos, ver, count;

            public Parser(byte[] data)
            {
                if (data.Length < 27) throw new InvalidDataException("слишком короткий файл");
                d = data;
                ver = BitConverter.ToInt32(data, 23);
                pos = 27;
            }

            void Need(long n)
            {
                if (n < 0 || pos + n > d.Length) throw new InvalidDataException("файл обрезан");
            }

            long Off()
            {
                if (ver >= 7500)
                {
                    Need(8);
                    long v = BitConverter.ToInt64(d, pos);
                    pos += 8;
                    return v;
                }
                Need(4);
                int w = BitConverter.ToInt32(d, pos);
                pos += 4;
                return w;
            }

            public List<Node> ReadAll()
            {
                var top = new List<Node>();
                while (true)
                {
                    var n = ReadNode(0);
                    if (n == null) break;
                    top.Add(n);
                }
                return top;
            }

            Node ReadNode(int depth)
            {
                if (depth > 64 || ++count > 500000) throw new InvalidDataException("слишком сложный файл");
                long end = Off();
                long numProps = Off();
                long propLen = Off();
                Need(1);
                int nameLen = d[pos];
                pos++;
                if (end == 0) return null;   // пустая запись — конец списка
                if (end > d.Length || end < pos) throw new InvalidDataException("плохое смещение");
                Need(nameLen);
                var n = new Node { Name = Encoding.ASCII.GetString(d, pos, nameLen) };
                pos += nameLen;
                long start = pos;
                for (long i = 0; i < numProps; i++) n.Props.Add(Prop());
                if (start + propLen > end || start + propLen > d.Length) throw new InvalidDataException("плохая длина свойств");
                pos = (int)(start + propLen);
                while (pos < end)
                {
                    var c = ReadNode(depth + 1);
                    if (c == null) break;
                    n.Children.Add(c);
                }
                pos = (int)end;
                return n;
            }

            object Prop()
            {
                Need(1);
                char t = (char)d[pos];
                pos++;
                switch (t)
                {
                    case 'Y': { Need(2); short v = BitConverter.ToInt16(d, pos); pos += 2; return v; }
                    case 'C': { Need(1); bool v = d[pos] != 0; pos++; return v; }
                    case 'I': { Need(4); int v = BitConverter.ToInt32(d, pos); pos += 4; return v; }
                    case 'F': { Need(4); float v = BitConverter.ToSingle(d, pos); pos += 4; return v; }
                    case 'D': { Need(8); double v = BitConverter.ToDouble(d, pos); pos += 8; return v; }
                    case 'L': { Need(8); long v = BitConverter.ToInt64(d, pos); pos += 8; return v; }
                    case 'S':
                    case 'R':
                    {
                        Need(4);
                        int len = BitConverter.ToInt32(d, pos);
                        pos += 4;
                        Need(len);
                        if (len < 0) throw new InvalidDataException("плохая длина строки");
                        var b = new byte[len];
                        Buffer.BlockCopy(d, pos, b, 0, len);
                        pos += len;
                        return t == 'S' ? (object)Encoding.UTF8.GetString(b) : b;
                    }
                    case 'f':
                    case 'd':
                    case 'l':
                    case 'i':
                    case 'b':
                        return ReadArray(t);
                }
                throw new InvalidDataException("неизвестный тип свойства");
            }

            Arr ReadArray(char t)
            {
                Need(12);
                int cnt = BitConverter.ToInt32(d, pos);
                pos += 4;
                int enc = BitConverter.ToInt32(d, pos);
                pos += 4;
                int clen = BitConverter.ToInt32(d, pos);
                pos += 4;
                int elem = (t == 'f' || t == 'i') ? 4 : (t == 'b') ? 1 : 8;
                if (cnt < 0 || clen < 0) throw new InvalidDataException("плохой массив");
                long rawLen = (long)cnt * elem;
                if (rawLen > MaxRaw) throw new InvalidDataException("массив слишком большой");
                Need(clen);
                var raw = new byte[rawLen];
                if (enc == 1)
                {
                    // сжатие zlib: два байта заголовка пропускаем, дальше — deflate
                    if (clen < 2) throw new InvalidDataException("плохое сжатие");
                    using (var ms = new MemoryStream(d, pos + 2, clen - 2))
                    using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
                    {
                        int got = 0;
                        while (got < raw.Length)
                        {
                            int k = ds.Read(raw, got, raw.Length - got);
                            if (k <= 0) break;
                            got += k;
                        }
                        if (got != raw.Length) throw new InvalidDataException("сжатый блок короче ожидаемого");
                    }
                }
                else
                {
                    if (clen < rawLen) throw new InvalidDataException("несжатый блок короче ожидаемого");
                    Buffer.BlockCopy(d, pos, raw, 0, (int)rawLen);
                }
                pos += clen;
                return new Arr { T = t, Count = cnt, Raw = raw };
            }
        }
    }
}
