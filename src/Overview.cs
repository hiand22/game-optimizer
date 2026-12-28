using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VrOptimizer
{
    // Значки для сводки о компьютере (шрифт Segoe Fluent Icons / Segoe MDL2 Assets)
    static class Glyph2
    {
        public const string Pc = "", Windows = "", Drive = "", Clock = "", Process = "", Bulb = "\uE82F", Service = "";
    }

    // Сведения о компьютере, которые не меняются (читаются один раз, в фоне)
    class PcSummary
    {
        public string Platform = "—", Cpu = "—", Gpu = "—", Ram = "—", Storage = "—", Windows = "—";
        public int Apps = -1;

        static readonly string[] Generic = { "system product name", "to be filled by o.e.m.", "default string", "system manufacturer", "not applicable", "x.x", "o.e.m.", "none" };
        static bool IsGeneric(string s) { s = (s ?? "").Trim().ToLowerInvariant(); return s.Length == 0 || Generic.Contains(s); }

        public static string ShortMaker(string m)
        {
            m = (m ?? "").Trim();
            if (Regex.IsMatch(m, "ASUSTeK|^ASUS", RegexOptions.IgnoreCase)) return "ASUS";
            if (Regex.IsMatch(m, "Micro-Star|^MSI", RegexOptions.IgnoreCase)) return "MSI";
            if (Regex.IsMatch(m, "Gigabyte", RegexOptions.IgnoreCase)) return "Gigabyte";
            if (Regex.IsMatch(m, "ASRock", RegexOptions.IgnoreCase)) return "ASRock";
            if (Regex.IsMatch(m, "Hewlett|^HP", RegexOptions.IgnoreCase)) return "HP";
            if (Regex.IsMatch(m, "^Dell", RegexOptions.IgnoreCase)) return "Dell";
            if (Regex.IsMatch(m, "^Lenovo", RegexOptions.IgnoreCase)) return "Lenovo";
            if (Regex.IsMatch(m, "^Acer", RegexOptions.IgnoreCase)) return "Acer";
            return Regex.Replace(m, @"\s*(Co\.,?\s*Ltd\.?|Inc\.?|Corporation|Corp\.?|Technology|International|COMPUTER)\s*", " ", RegexOptions.IgnoreCase).Trim();
        }

        public static string CleanCpu(string n)
        {
            n = Regex.Replace(n ?? "", @"\((R|TM|tm|r)\)|®|™", "");
            n = Regex.Replace(n, @"\s+CPU\s*@.*$|\s+CPU$|\s+with Radeon.*$|\s+\d+-Core Processor$", "", RegexOptions.IgnoreCase);
            return Regex.Replace(n, @"\s{2,}", " ").Trim();
        }

        public static string Bytes(double b)
        {
            if (b >= 1099511627776.0) return string.Format("{0:0.00} ТБ", b / 1099511627776.0);
            if (b >= 1073741824.0) return string.Format("{0:0.#} ГБ", b / 1073741824.0);
            if (b >= 1048576.0) return string.Format("{0:0} МБ", b / 1048576.0);
            return string.Format("{0:0} КБ", b / 1024.0);
        }

        public static PcSummary Read()
        {
            var p = new PcSummary();
            try
            {
                var cs = Util.Wmi("SELECT Manufacturer, Model FROM Win32_ComputerSystem").FirstOrDefault();
                string maker = ShortMaker(Util.S(Util.P(cs, "Manufacturer"))), model = Util.S(Util.P(cs, "Model")).Trim();
                if (!IsGeneric(model)) p.Platform = (IsGeneric(maker) || model.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? "" : maker + " ") + model;
                else
                {
                    var bb = Util.Wmi("SELECT Manufacturer, Product FROM Win32_BaseBoard").FirstOrDefault();
                    string bm = ShortMaker(Util.S(Util.P(bb, "Manufacturer"))), bp = Util.S(Util.P(bb, "Product")).Trim();
                    if (!IsGeneric(bp)) p.Platform = (IsGeneric(bm) ? "" : bm + " ") + bp;
                }
            }
            catch { }
            try { p.Cpu = CleanCpu(CpuInfo.Name); } catch { }
            try
            {
                var g = GpuVendor.MainGpu;
                if (g != null) p.Gpu = Regex.Replace(g.Name, @"^(NVIDIA|AMD|Intel\(R\)|Intel)\s+", "").Trim() + (g.VramGB >= 1 ? string.Format(" · {0:0} ГБ", g.VramGB) : "");
            }
            catch { }
            try
            {
                double total = 0; int type = 0; long speed = 0;
                foreach (var o in Util.Wmi("SELECT Capacity, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory"))
                {
                    total += Util.L(Util.P(o, "Capacity"));
                    int ty = (int)Util.L(Util.P(o, "SMBIOSMemoryType")); if (VrOptimizer.Ram.TypeName(ty).Length > 0) type = ty;
                    long sp = Util.L(Util.P(o, "ConfiguredClockSpeed"));
                    if (sp > 0) speed = speed == 0 ? sp : Math.Min(speed, sp);
                }
                string tn = VrOptimizer.Ram.TypeName(type);
                if (total > 0) p.Ram = string.Format("{0:0} ГБ", total / 1073741824.0) + (tn.Length > 0 ? " · " + tn : "") + (speed > 0 ? " · " + speed + " МГц" : "");
            }
            catch { }
            try
            {
                double size = 0; int n = 0;
                foreach (var o in Util.Wmi("SELECT Size, MediaType FROM Win32_DiskDrive"))
                {
                    string mt = Util.S(Util.P(o, "MediaType"));
                    if (mt.Length > 0 && mt.IndexOf("Fixed", StringComparison.OrdinalIgnoreCase) < 0) continue;   // флешки и внешние диски не считаем
                    double s = Util.L(Util.P(o, "Size"));
                    if (s <= 0) continue;
                    size += s; n++;
                }
                if (n > 0) p.Storage = Bytes(size) + (n > 1 ? " · " + string.Format("дисков: {0}", n) : "");
            }
            catch { }
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    string name = Util.S(k.GetValue("ProductName")), ver = Util.S(k.GetValue("DisplayVersion")), build = Util.S(k.GetValue("CurrentBuild"));
                    object ubr = k.GetValue("UBR");
                    int b; int.TryParse(build, out b);
                    if (b >= 22000) name = name.Replace("Windows 10", "Windows 11");   // у Windows 11 в реестре до сих пор «Windows 10»
                    // «Windows» уже написано в названии карточки: «11 Home · 26H2 · сборка 26300.7623»
                    name = Regex.Replace(name, @"^Windows\s+", "");
                    p.Windows = name + (ver.Length > 0 ? " · " + ver : "") + (build.Length > 0 ? " · " + string.Format("сборка {0}", build + (ubr is int ? "." + ubr : "")) : "");
                }
            }
            catch { }
            try { p.Apps = InstalledApps(); } catch { }
            return p;
        }

        // Установленные программы — как в «Параметры → Приложения» (без обновлений и системных частей)
        public static int InstalledApps()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var roots = new[] {
                new KeyValuePair<RegistryKey, string>(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                new KeyValuePair<RegistryKey, string>(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
                new KeyValuePair<RegistryKey, string>(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall")
            };
            foreach (var r in roots)
            {
                using (var k = r.Key.OpenSubKey(r.Value))
                {
                    if (k == null) continue;
                    foreach (var sub in k.GetSubKeyNames())
                    {
                        try
                        {
                            using (var a = k.OpenSubKey(sub))
                            {
                                string dn = a == null ? null : a.GetValue("DisplayName") as string;
                                if (string.IsNullOrWhiteSpace(dn)) continue;
                                if (Convert.ToInt32(a.GetValue("SystemComponent", 0)) == 1) continue;
                                if (a.GetValue("ParentKeyName") != null) continue;
                                string rt = a.GetValue("ReleaseType") as string ?? "";
                                if (rt.IndexOf("Update", StringComparison.OrdinalIgnoreCase) >= 0 || rt.IndexOf("Hotfix", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                names.Add(dn.Trim());
                            }
                        }
                        catch { }
                    }
                }
            }
            return names.Count;
        }
    }

    // Живые цифры: время работы, процессы, службы, трафик
    static class PcLive
    {
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

        public static TimeSpan Uptime { get { return TimeSpan.FromMilliseconds(GetTickCount64()); } }

        public static string UptimeText
        {
            get
            {
                var u = Uptime;
                string hm = string.Format("{0}:{1:00}", u.Hours, u.Minutes);
                return u.Days > 0 ? string.Format("{0} дн {1}", u.Days, hm) : hm;
            }
        }

        public static int Processes()
        {
            var ps = Process.GetProcesses();
            foreach (var p in ps) p.Dispose();
            return ps.Length;
        }

        public static int RunningServices()
        {
            int n = 0;
            foreach (var s in ServiceController.GetServices())
            {
                try { if (s.Status == ServiceControllerStatus.Running) n++; } catch { }
                s.Dispose();
            }
            return n;
        }

        // Сколько скачано и отправлено с включения Windows (настоящие сетевые карты, без виртуальных)
        public static bool NetTotals(out long rx, out long tx)
        {
            rx = 0; tx = 0;
            bool any = false;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType != NetworkInterfaceType.Ethernet && ni.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 &&
                    ni.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet && ni.NetworkInterfaceType != NetworkInterfaceType.FastEthernetT) continue;
                if (Regex.IsMatch(ni.Description + " " + ni.Name, "Virtual|Hyper-V|vEthernet|VMware|VirtualBox|TAP-|Loopback|Pseudo|WAN Miniport|Bluetooth", RegexOptions.IgnoreCase)) continue;
                try { var st = ni.GetIPStatistics(); rx += st.BytesReceived; tx += st.BytesSent; any = true; } catch { }
            }
            return any;
        }

        // Мбит/с → «28 КБ/с», «1,19 МБ/с»
        public static string Speed(double mbit)
        {
            if (double.IsNaN(mbit)) return "—";
            double b = mbit * 1e6 / 8;
            if (b >= 1048576) return string.Format("{0:0.##} МБ/с", b / 1048576);
            return string.Format("{0:0} КБ/с", b / 1024);
        }

        public class DriveRow { public string Name, Label; public long Total, Free; public bool System; }

        public static List<DriveRow> Drives()
        {
            var list = new List<DriveRow>();
            string sys = Path.GetPathRoot(Environment.SystemDirectory);
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize <= 0) continue;
                    list.Add(new DriveRow { Name = d.Name.TrimEnd('\\'), Label = d.VolumeLabel, Total = d.TotalSize, Free = d.TotalFreeSpace,
                                            System = string.Equals(d.Name, sys, StringComparison.OrdinalIgnoreCase) });
                }
                catch { }
            }
            return list.OrderByDescending(x => x.System).ThenBy(x => x.Name).ToList();
        }
    }

    // «Твой компьютер» на «Главном»: одна карточка, «название — значение» в две колонки (как в окне Linux)
    class PcCard : Control, IMeasured
    {
        readonly string title;
        readonly List<string> keys = new List<string>();
        readonly Dictionary<string, string> values = new Dictionary<string, string>();
        public PcCard(string title)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            this.title = title;
            BackColor = Theme.Card;
        }

        public void Add(string key) { keys.Add(key); values[key] = "—"; }
        public bool Has(string key) { return values.ContainsKey(key); }
        public void Set(string key, string value)
        {
            value = string.IsNullOrEmpty(value) ? "—" : value;
            string old;
            if (!values.TryGetValue(key, out old) || old == value) return;
            values[key] = value;
            Invalidate();
        }

        int Pad { get { return Ui.Px(18); } }
        int RowH { get { return Ui.Px(27); } }
        int TitleH { get { return Ui.Px(30); } }
        int Cols(int width) { return width >= Ui.Px(600) ? 2 : 1; }   // уже — в два столбца значения не помещаются

        // 3D-модель справа (если задана): текст занимает оставшуюся ширину
        public Control Side;
        int SideW { get { return Side == null || !Side.Visible ? 0 : Ui.Px(158); } }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Side != null) Side.Bounds = new Rectangle(Width - SideW + Ui.Px(4), Ui.Px(10), SideW - Ui.Px(14), Height - Ui.Px(20));
        }

        public int HeightFor(int width)
        {
            int c = Cols(width - SideW), rows = (keys.Count + c - 1) / c;
            return Math.Max(Pad + TitleH + rows * RowH + Pad - Ui.Px(6), SideW > 0 ? Ui.Px(200) : 0);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.FillCard(g, this, Theme.Card, Ui.Px(6));
            TextRenderer.DrawText(g, Lang.T(title), Theme.Semibold, new Rectangle(Pad, Pad - Ui.Px(4), Width - SideW - Pad * 2, TitleH), Theme.Text, Theme.Card,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.SingleLine);
            foreach (var cell in Cells(Width))
            {
                TextRenderer.DrawText(g, cell.Name, Theme.Body, cell.NameAt, Theme.TextDim, Theme.Card,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                TextRenderer.DrawText(g, cell.Value, Theme.Body, cell.ValueAt, Theme.Text, Theme.Card,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            }
        }

        internal class Cell { public string Name, Value; public Rectangle NameAt, ValueAt; }

        // Где что стоит при ширине width. Столбцы равные, пока текст помещается; иначе место делится по тексту
        internal List<Cell> Cells(int width)
        {
            int c = Cols(width - SideW), rows = (keys.Count + c - 1) / c, gap = Ui.Px(24);
            int all = width - SideW - Pad * 2 - (c - 1) * gap;
            int[] names = new int[c], need = new int[c], least = new int[c], at = new int[c], wide = new int[c];
            for (int i = 0; i < keys.Count; i++)
            {
                int col = i / rows;
                // названия по столбцу — одной ширины, чтобы значения стояли ровно (столбец сверху вниз)
                names[col] = Math.Max(names[col], TextRenderer.MeasureText(Lang.T(keys[i]), Theme.Body).Width + Ui.Px(14));
                string value = Lang.T(values[keys[i]]);
                need[col] = Math.Max(need[col], TextRenderer.MeasureText(value, Theme.Body).Width);
                least[col] = Math.Max(least[col], TextRenderer.MeasureText(value.Split(new[] { " · " }, StringSplitOptions.None)[0], Theme.Body).Width);
            }
            wide[0] = all;
            if (c == 2)
            {
                int half = all / 2, left = names[0] + need[0], right = names[1] + need[1];
                wide[0] = left > half ? Math.Min(left, all - names[1] - least[1]) : right > half ? Math.Max(left, all - right) : half;
                wide[1] = all - wide[0];
                at[1] = wide[0] + gap;
            }
            var res = new List<Cell>();
            for (int i = 0; i < keys.Count; i++)
            {
                int col = i / rows, x = Pad + at[col], y = Pad + TitleH + i % rows * RowH, w = Math.Max(0, wide[col] - names[col]);
                res.Add(new Cell { Name = Lang.T(keys[i]), Value = Fit(Lang.T(values[keys[i]]), w), NameAt = new Rectangle(x, y, names[col], RowH), ValueAt = new Rectangle(x + names[col], y, w, RowH) });
            }
            return res;
        }

        // «11 Home · 26H2 · сборка 26300» не помещается — без последней части, а не «11 Home · 26H2 · сбор…»
        static string Fit(string text, int width)
        {
            for (int cut; TextRenderer.MeasureText(text, Theme.Body).Width > width && (cut = text.LastIndexOf(" · ", StringComparison.Ordinal)) > 0; ) text = text.Substring(0, cut);
            return text;
        }
    }

    // Плитка с живой цифрой: значок, подпись, крупное значение, справа сверху — подробность
    class StatTile : Control
    {
        public string Icon, Title, Value = "—", Corner = "";
        public Color ValueColor = Theme.Text;
        bool hover, down;

        public StatTile(string icon, string title, Action onClick)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Icon = icon; Title = title;
            BackColor = Theme.Card;
            if (onClick != null) { Cursor = Cursors.Hand; Click += delegate { onClick(); }; }
        }

        public void Set(string value, string corner, Color color)
        {
            if (value == Value && corner == Corner && color == ValueColor) return;
            Value = value ?? "—"; Corner = corner ?? ""; ValueColor = color;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

        static Font big;
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            bool click = Cursor == Cursors.Hand;
            Color fill = click && down ? Theme.Blend(Theme.Card, Theme.Bg, 0.6f) : click && hover ? Theme.Blend(Theme.Card, Color.White, 0.05f) : Theme.Card;
            Theme.FillCard(g, this, fill, Ui.Px(6));
            int pad = Ui.Px(14);
            TextRenderer.DrawText(g, Icon, Theme.Icons, new Rectangle(pad - Ui.Px(2), pad - Ui.Px(2), Ui.Px(26), Ui.Px(26)), Theme.Text, fill,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (Corner.Length > 0)
                TextRenderer.DrawText(g, Lang.T(Corner), Theme.Small, new Rectangle(pad + Ui.Px(30), pad, Width - pad * 2 - Ui.Px(30), Ui.Px(22)), Theme.TextDim, fill,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            if (big == null) big = new Font(Theme.FontSemi, 17f);
            // снизу: подпись, под ней крупное число — каждому вся ширина плитки, ничего не обрезается
            int w = Width - pad * 2;
            int vh = TextRenderer.MeasureText("0", big).Height;
            int vy = Height - pad - vh + Ui.Px(4);
            TextRenderer.DrawText(g, Lang.T(Value), big, new Rectangle(pad - Ui.Px(2), vy, w + Ui.Px(2), vh), ValueColor, fill,
                TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, Lang.T(Title), Theme.Small, new Rectangle(pad, vy - Ui.Px(20), w, Ui.Px(20)), Theme.TextSecondary, fill,
                TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    // Сетка плиток: 4 в ряд (на узком окне — 2)
    class StatGrid : Control, IMeasured
    {
        public readonly List<StatTile> Tiles = new List<StatTile>();
        public int TileH = Ui.Px(96), Gap = Ui.Px(6);

        public StatGrid()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Theme.Bg;
        }

        public StatTile Add(StatTile t) { Tiles.Add(t); Controls.Add(t); return t; }
        int Cols(int width) { return width >= Ui.Px(700) ? 4 : 2; }

        public int HeightFor(int width)
        {
            int c = Cols(width), rows = (Tiles.Count + c - 1) / c;
            return rows == 0 ? 0 : rows * TileH + (rows - 1) * Gap;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            int c = Cols(Width), w = (Width - (c - 1) * Gap) / c;
            for (int i = 0; i < Tiles.Count; i++) Tiles[i].SetBounds((i % c) * (w + Gap), (i / c) * (TileH + Gap), w, TileH);
        }

        protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(Theme.Bg); }
    }

    // Карточка «Диски»: каждый диск — занято из сколько и полоска
    class DrivesCard : Control, IMeasured
    {
        public List<PcLive.DriveRow> Rows = new List<PcLive.DriveRow>();

        public DrivesCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
        }

        int RowH { get { return Ui.Px(40); } }
        int Head { get { return Ui.Px(50); } }

        public int HeightFor(int width) { return Head + Math.Max(1, Rows.Count) * RowH + Ui.Px(12); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.FillCard(g, this, Theme.Card, Ui.Px(8));
            int pad = Ui.Px(18);
            TextRenderer.DrawText(g, Glyph2.Drive, Theme.Icons, new Rectangle(pad - Ui.Px(4), Ui.Px(12), Ui.Px(28), Ui.Px(28)), Theme.Text, Theme.Card,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Lang.T("Диски"), Theme.Semibold, new Rectangle(pad + Ui.Px(30), Ui.Px(12), Width, Ui.Px(28)), Theme.Text, Theme.Card,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            if (Rows.Count == 0)
            {
                TextRenderer.DrawText(g, Lang.T("Нет данных о дисках"), Theme.Small, new Rectangle(pad, Head, Width - pad * 2, RowH), Theme.TextDim, Theme.Card, TextFormatFlags.VerticalCenter);
                return;
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int y = Head, nameW = Ui.Px(220), barX = pad + nameW, numW = Ui.Px(190);
            int barW = Math.Max(Ui.Px(60), Width - barX - numW - pad);
            foreach (var d in Rows)
            {
                double used = d.Total - d.Free, pct = d.Total > 0 ? used * 100.0 / d.Total : 0;
                string name = d.Name + (string.IsNullOrEmpty(d.Label) ? "" : "  " + d.Label) + (d.System ? " · " + Lang.T("система") : "");
                TextRenderer.DrawText(g, name, Theme.Body, new Rectangle(pad, y, nameW - Ui.Px(10), RowH), Theme.Text, Theme.Card,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                var bar = new RectangleF(barX, y + RowH / 2f - Ui.Px(4), barW, Ui.Px(8));
                using (var p = Theme.Round(bar, Ui.Px(4))) using (var b = new SolidBrush(Theme.Control)) g.FillPath(b, p);
                // мало ли места — решают свободные гигабайты, как в «Готов к игре?»: у диска на 4 ТБ занятые 85 % — ещё 600 ГБ свободных
                bool low = d.Total > 0 && GameReady.LowSpace(d.Free / 1073741824.0, d.Total / 1073741824.0);
                Color c = !low ? SensorLook.For("disk") : d.Free < 5 * 1073741824L ? Draw.Red : Draw.Yellow;   // цвет — как у плитки «Диск»
                if (pct > 0)
                    using (var p = Theme.Round(new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, (float)(bar.Width * pct / 100)), bar.Height), Ui.Px(4))) using (var b = new SolidBrush(c)) g.FillPath(b, p);
                string nums = (low ? "⚠ " : "") + Lang.T(PcSummary.Bytes(used)) + " / " + Lang.T(PcSummary.Bytes(d.Total)) + "  ·  " + pct.ToString("0") + "%";
                TextRenderer.DrawText(g, nums, Theme.Small, new Rectangle(Width - pad - numW, y, numW, RowH), low ? c : Theme.TextSecondary, Theme.Card,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                y += RowH;
            }
        }
    }
}
