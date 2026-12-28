using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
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
            // «[N/A]», «[Not Supported]» — драйвер значения не знает: такую строку не показываем
            var f = line.Split(',').Select(x => x.Trim()).Select(x => x.StartsWith("[") ? "" : x).ToArray();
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
                d.PcieMax = Pcie(Field(f, 7), Field(f, 5));
                string now = Pcie(Field(f, 8), Field(f, 6));
                d.PcieNow = now != null ? "PCIe " + now : null;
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

        // «x16 4.0» — ширина и поколение шины; null — драйвер их не сказал
        static string Pcie(string width, string gen) { return width.Length > 0 && gen.Length > 0 ? "x" + width + " " + gen + ".0" : null; }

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
            g.Add(Lang.T("Шина"), d.PcieNow != null ? d.PcieNow + (d.PcieMax != null ? " · " + Lang.T("максимум") + " " + d.PcieMax : "") : null);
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

        // Дополнение к карточке: лимит мощности. Версия BIOS и объём памяти уже есть в «Видеокарте», их не повторяем
        public static List<InfoGroup> AdvancedPage(GpuCardData d)
        {
            var list = new List<InfoGroup>();
            var power = new InfoGroup(Lang.T("Лимит мощности"));
            power.Add(Lang.T("Минимум"), Wt(d.PowerMin));
            power.Add(Lang.T("По умолчанию"), Wt(d.PowerDefault));
            power.Add(Lang.T("Максимум"), Wt(d.PowerMax));
            power.Add(Lang.T("Диапазон регулировки"), AdjustText(d.PowerMin, d.PowerDefault, d.PowerMax));
            list.Add(power);
            return list;
        }
    }

    // Сведения карточками, по группам. Группы без единой строки не показываем: на AMD и Intel от «Частот» и «Лимита мощности»
    // остались бы одни заголовки
    class CardFacts : ScrollView
    {
        List<InfoGroup> groups = new List<InfoGroup>();
        int full;

        public List<InfoGroup> Groups
        {
            get { return groups; }
            set { groups = value.Where(g => g.Rows.Count > 0).ToList(); full = HeightFor(Width); Rewind(); Invalidate(); }
        }

        protected override int Full { get { return full; } }
        public int HeightFor(int width) { return Walk(null, width, 0); }
        protected override void OnResize(EventArgs e) { full = HeightFor(Width); Clamp(); base.OnResize(e); }

        // Один и тот же проход считает высоту (g == null) и рисует
        int Walk(Graphics g, int width, int top)
        {
            int y = top, pad = Ui.Px(18), head = Ui.Px(46);
            foreach (var gr in groups)
            {
                var list = gr.Rows.Select(r => new Fact { Name = r.Key, Text = r.Value }).ToList();
                int h = head + FactGrid.Paint(null, list, pad, 0, width - pad * 2, Theme.Card) + Ui.Px(4);
                if (g != null)
                {
                    Draw.Box(g, new Rectangle(0, y, width, h), Theme.Card, Ui.Px(8), Theme.Stroke);
                    TextRenderer.DrawText(g, gr.Title, Theme.Semibold, new Rectangle(pad, y + Ui.Px(4), width - pad * 2, head - Ui.Px(8)), Theme.Text, Theme.Card, SensorLook.Line);
                    FactGrid.Paint(g, list, pad, y + head, width - pad * 2, Theme.Card);
                }
                y += h + Ui.Px(8);
            }
            return Math.Max(0, y - top - (groups.Count > 0 ? Ui.Px(8) : 0));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Bg);
            Walk(e.Graphics, Width, -(int)Math.Round(Offset));
            if (Most <= 0) return;
            PaintEdges(e.Graphics, ClientRectangle, Theme.Bg);
            PaintBar(e.Graphics);
        }
    }

    // Вкладка «Видеокарта»: сверху название и сама карта в 3D (тащи мышкой, чтобы повернуть), ниже сведения
    class CardView : Control
    {
        readonly CardFacts facts = new CardFacts();
        readonly HeroCard hero = new HeroCard(new Model3DView { Mesh = Model3DFactory.Gpu(), Pitch = 0.3, Entrance = 1 });

        public CardView()
        {
            BackColor = Theme.Bg;
            hero.Say(Lang.T("Видеокарта"), Lang.T("Читаю данные видеокарты…"));
            Controls.AddRange(new Control[] { hero, facts });
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            hero.SetBounds(0, 0, Width, hero.HeightFor(Width));
            facts.SetBounds(0, hero.Bottom + Ui.Px(8), Width, Math.Max(0, Height - hero.Bottom - Ui.Px(8)));
        }

        public void Rewind() { facts.Rewind(); }

        public void Show(GpuCardData d)
        {
            // коротко — самое нужное: память, драйвер, шина
            string memory = (double.IsNaN(d.VramMB) ? "" : Lang.F("{0} ГБ", Math.Round(d.VramMB / 1024).ToString("0"))) + " " + GpuCard.RamTypeName(d.RamTypeCode);
            hero.Say(Lang.T("Видеокарта"), d.Name ?? "—", memory.Trim(), d.NvDriver != null ? Lang.T("Драйвер") + " " + d.NvDriver : null, d.PcieNow);
            var all = GpuCard.CardPage(d);
            all.AddRange(GpuCard.AdvancedPage(d));
            foreach (var g in all) g.Rows.RemoveAll(r => r.Value == d.Name);   // название уже написано крупно
            facts.Groups = all;
        }

        // ---------- для проверки
        internal CardFacts FactsForTest { get { return facts; } }
        internal HeroCard HeroForTest { get { return hero; } }
    }
}
