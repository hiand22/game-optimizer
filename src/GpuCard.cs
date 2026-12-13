using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Строка «название — значение» и группа строк (как в GPU-Z: «General», «Power Limit» и т. д.)
    class InfoRow { public string Key, Value; }

    class InfoGroup
    {
        public string Title;
        public List<InfoRow> Rows = new List<InfoRow>();
        public InfoGroup(string title) { Title = title; }
        public void Add(string key, string value) { if (!string.IsNullOrEmpty(value)) Rows.Add(new InfoRow { Key = key, Value = value }); }
    }

    // Что программа знает о видеокарте: только то, что отдают nvidia-smi (для NVIDIA) и Windows
    class GpuCardData
    {
        public string Name, WinDriver, WinDriverDate, NvDriver, Vbios, PciId, PcieNow, PcieMax, ComputeCap;
        public double VramMB = double.NaN, MaxCoreMHz = double.NaN, MaxMemMHz = double.NaN;
        public double PowerMin = double.NaN, PowerDefault = double.NaN, PowerMax = double.NaN;
        public bool FromNvidia;
        public int RamTypeCode = -1, RamMakerCode = -1, Shaders = -1;   // из NvAPI (драйвер NVIDIA); -1 — не сказал
    }

    static class GpuCard
    {
        // Поля nvidia-smi для окна: всё статичное (меняется только при смене драйвера или видеокарты)
        const string NvFields = "name,driver_version,vbios_version,pci.device_id,pci.sub_device_id,pcie.link.gen.max,pcie.link.gen.current," +
                                "pcie.link.width.max,pcie.link.width.current,clocks.max.graphics,clocks.max.memory,power.min_limit," +
                                "power.default_limit,power.max_limit,memory.total,compute_cap";
        // Запасной набор для старых драйверов, где нет части полей
        const string NvBasicFields = "name,driver_version,vbios_version,pci.device_id,pci.sub_device_id,power.min_limit,power.default_limit,power.max_limit,memory.total";

        static double Num(string s)
        {
            double v;
            s = (s ?? "").Trim();
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : double.NaN;
        }

        // «0x2F0410DE» (ид. устройства: низкие 16 бит — производитель, высокие — модель) и «0xA7631025» (производитель платы — 1025, модель — A763)
        public static string PciText(string devId, string subId)
        {
            try
            {
                uint dev = Convert.ToUInt32(devId.Trim().Replace("0x", "").Replace("0X", ""), 16);
                uint sub = Convert.ToUInt32(subId.Trim().Replace("0x", "").Replace("0X", ""), 16);
                return string.Format("{0:X4} {1:X4} - {2:X4} {3:X4}", dev & 0xFFFF, dev >> 16, sub & 0xFFFF, sub >> 16);
            }
            catch { return null; }
        }

        // Разбор строки nvidia-smi (--format=csv,noheader,nounits). Возвращает false, если строка пустая или непонятная.
        public static bool ParseNvidia(string line, GpuCardData d)
        {
            if (string.IsNullOrWhiteSpace(line) || line.IndexOf("not a valid field", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            var f = line.Split(',').Select(x => x.Trim()).ToArray();
            // полный набор (NvFields): 0 имя, 1 драйвер, 2 BIOS, 3 ид. устройства, 4 ид. платы, 5–8 шина (макс. поколение, текущее, макс. ширина, текущая),
            // 9–10 макс. частоты ядра и памяти, 11–13 лимит мощности (мин, по умолчанию, макс), 14 память, 15 CUDA
            // запасной набор (NvBasicFields): 0–4 то же, 5–7 лимит мощности, 8 память
            if (f.Length < 9) return false;
            d.FromNvidia = true;
            d.Name = f[0];
            d.NvDriver = f[1];
            d.Vbios = f[2];
            d.PciId = PciText(f[3], f[4]);
            if (f.Length >= 16)
            {
                d.PcieMax = "x" + Field(f, 7) + " " + Field(f, 5) + ".0";
                d.PcieNow = "PCIe x" + Field(f, 8) + " " + Field(f, 6) + ".0";
                d.MaxCoreMHz = Num(Field(f, 9)); d.MaxMemMHz = Num(Field(f, 10));
                d.PowerMin = Num(Field(f, 11)); d.PowerDefault = Num(Field(f, 12)); d.PowerMax = Num(Field(f, 13));
                d.VramMB = Num(Field(f, 14));
                d.ComputeCap = Field(f, 15);
            }
            else
            {
                d.PowerMin = Num(Field(f, 5)); d.PowerDefault = Num(Field(f, 6)); d.PowerMax = Num(Field(f, 7));
                d.VramMB = Num(Field(f, 8));
            }
            return true;
        }

        static string Field(string[] f, int i) { return i < f.Length ? f[i] : ""; }

        // Данные для окна: один раз, в фоне (nvidia-smi и Windows отвечают за сотни миллисекунд)
        public static GpuCardData Read()
        {
            var d = new GpuCardData();
            try
            {
                var main = GpuVendor.MainGpu;
                if (main != null)
                {
                    d.Name = main.Name;
                    d.WinDriver = main.Driver;
                    if (main.DriverDate.HasValue) d.WinDriverDate = main.DriverDate.Value.ToString("dd.MM.yyyy");
                    if (main.VramGB > 0) d.VramMB = main.VramGB * 1024;
                }
            }
            catch { }
            try
            {
                if (NvSmi.Available)
                {
                    string line = Util.Run(NvSmi.ExePath, "--query-gpu=" + NvFields + " --format=csv,noheader,nounits")
                        .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    if (!ParseNvidia(line, d))
                    {
                        line = Util.Run(NvSmi.ExePath, "--query-gpu=" + NvBasicFields + " --format=csv,noheader,nounits")
                            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                        ParseNvidia(line, d);
                    }
                }
            }
            catch { }
            try
            {
                if (d.FromNvidia)
                {
                    var nv = NvApiStatic.Read();
                    if (nv != null) { d.RamTypeCode = nv.RamType; d.RamMakerCode = nv.RamMaker; d.Shaders = nv.Shaders; }
                }
            }
            catch { }
            return d;
        }

        // Коды NvAPI: тип памяти 16 — GDDR7 (проверено на RTX 5070, где GPU-Z показывает GDDR7); производители — по порядку перечисления NvAPI
        public static string RamTypeName(int code) { return code == 16 ? "GDDR7" : null; }
        static readonly string[] RamMakers = { null, "Samsung", "Qimonda", "Elpida", "Etron", "Nanya", "Hynix", "Mosel", "Winbond", "Elite", "Micron" };
        public static string RamMakerName(int code) { return code > 0 && code < RamMakers.Length ? RamMakers[code] : null; }

        // Ползунок «лимита» в процентах от заводского: «−30 % … +0 %»
        public static string AdjustText(double min, double def, double max)
        {
            if (double.IsNaN(min) || double.IsNaN(def) || double.IsNaN(max) || def <= 0) return null;
            Func<double, string> pct = x => (x >= 0 ? "+" : "−") + Math.Abs(Math.Round(x)).ToString("0") + " %";
            return pct((min - def) / def * 100) + " … " + pct((max - def) / def * 100);
        }

        static string Mhz(double v) { return double.IsNaN(v) ? null : Lang.F("{0} МГц", (int)Math.Round(v)); }
        static string Mb(double v) { return double.IsNaN(v) || v <= 0 ? null : Lang.F("{0} МБ", (int)Math.Round(v)); }
        static string Wt(double v) { return double.IsNaN(v) ? null : Lang.F("{0} Вт", (int)Math.Round(v)); }

        // Вкладка «Видеокарта»
        public static List<InfoGroup> CardPage(GpuCardData d)
        {
            var list = new List<InfoGroup>();
            var g = new InfoGroup(Lang.T("Видеокарта"));
            g.Add(Lang.T("Название"), d.Name);
            // версия драйвера NVIDIA из nvidia-smi («621.47»); если её нет — то, что показывает Windows
            g.Add(Lang.T("Драйвер"), d.NvDriver != null ? "NVIDIA " + d.NvDriver : d.WinDriver);
            g.Add(Lang.T("Дата драйвера"), d.WinDriverDate);
            g.Add(Lang.T("Версия BIOS"), d.Vbios);
            g.Add(Lang.T("Шина"), d.PcieNow != null ? d.PcieNow + " · " + Lang.T("максимум") + " " + d.PcieMax : null);
            g.Add(Lang.T("PCI-ID"), d.PciId);
            g.Add(Lang.T("Видеопамять"), Mb(d.VramMB));
            g.Add(Lang.T("Тип памяти"), RamTypeName(d.RamTypeCode));
            g.Add(Lang.T("Производитель памяти"), RamMakerName(d.RamMakerCode));
            g.Add(Lang.T("Шейдеры"), d.Shaders > 0 ? d.Shaders.ToString(CultureInfo.InvariantCulture) : null);
            g.Add(Lang.T("Вычисления CUDA"), d.ComputeCap);
            list.Add(g);
            var clk = new InfoGroup(Lang.T("Частоты"));
            clk.Add(Lang.T("Максимальная частота ядра"), Mhz(d.MaxCoreMHz));
            clk.Add(Lang.T("Максимальная частота памяти"), Mhz(d.MaxMemMHz));
            list.Add(clk);
            return list;
        }

        // Вкладка «Расширенно»
        public static List<InfoGroup> AdvancedPage(GpuCardData d)
        {
            var list = new List<InfoGroup>();
            var bios = new InfoGroup("BIOS");
            bios.Add(Lang.T("Версия"), d.Vbios);
            list.Add(bios);
            var power = new InfoGroup(Lang.T("Лимит мощности"));
            power.Add(Lang.T("Минимум"), Wt(d.PowerMin));
            power.Add(Lang.T("По умолчанию"), Wt(d.PowerDefault));
            power.Add(Lang.T("Максимум"), Wt(d.PowerMax));
            power.Add(Lang.T("Диапазон регулировки"), AdjustText(d.PowerMin, d.PowerDefault, d.PowerMax));
            list.Add(power);
            var mem = new InfoGroup(Lang.T("Видеопамять"));
            mem.Add(Lang.T("Всего"), Mb(d.VramMB));
            list.Add(mem);
            return list;
        }
    }

    // Таблица «название — значение» по группам, в стиле GPU-Z. Высота — по числу строк.
    class InfoTable : Control
    {
        public List<InfoGroup> Groups = new List<InfoGroup>();

        public InfoTable()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
        }

        int RowH { get { return Ui.Px(24); } }
        int HeadH { get { return Ui.Px(30); } }
        int Pad { get { return Ui.Px(16); } }
        int KeyW(int width) { return Math.Max(Ui.Px(150), width * 42 / 100); }

        public int HeightFor(int width)
        {
            int h = Ui.Px(8);
            foreach (var g in Groups)
            {
                h += HeadH + g.Rows.Count * RowH;
                h += Ui.Px(8);
            }
            return h + Ui.Px(8);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var gr = e.Graphics;
            gr.Clear(BackColor);
            int y = Ui.Px(8);
            int kw = KeyW(Width);
            int vx = Pad + kw;
            int inner = Width - Pad * 2;
            foreach (var g in Groups)
            {
                TextRenderer.DrawText(gr, g.Title, Theme.Semibold, new Rectangle(Pad, y, inner, HeadH), Theme.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                y += HeadH;
                foreach (var r in g.Rows)
                {
                    TextRenderer.DrawText(gr, r.Key, Theme.Body, new Rectangle(Pad, y, kw - Ui.Px(8), RowH), Theme.TextSecondary,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                    TextRenderer.DrawText(gr, r.Value, Theme.Body, new Rectangle(vx, y, Math.Max(0, Width - vx - Pad), RowH), Theme.Text,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                    y += RowH;
                }
                y += Ui.Px(8);
            }
        }
    }
}
