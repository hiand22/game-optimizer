using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VrOptimizer
{
    // Цвета и шрифты. Стиль «Windows 11» — как «Параметры» Windows 11 (тёмная тема);
    // стиль «Linux» — как окно Linux-версии (GNOME / libadwaita): светлее карточки, круглее углы, оранжевые кнопки.
    // Рамка окна (заголовок и кнопки «свернуть / развернуть / закрыть») в обоих стилях — родная, от Windows.
    static class Theme
    {
        public static Color Bg = ColorTranslator.FromHtml("#202020");
        public static Color Card = ColorTranslator.FromHtml("#2B2B2B");
        public static Color Stroke = ColorTranslator.FromHtml("#1C1C1C");
        public static Color Control = ColorTranslator.FromHtml("#2D2D2D");
        public static Color ControlHover = ColorTranslator.FromHtml("#383838");
        public static Color NavHover = ColorTranslator.FromHtml("#2A2A2A");
        public static Color NavSelected = ColorTranslator.FromHtml("#2D2D2D");
        public static Color Text = Color.White;          // свой цвет текста — в «Настройках» → «Оформление»
        public static readonly Color TextSecondary = ColorTranslator.FromHtml("#C5C5C5");
        public static readonly Color TextDim = ColorTranslator.FromHtml("#9D9D9D");
        public static Color Accent = ColorTranslator.FromHtml("#4CC2FF");
        public static Color AccentHover, AccentPressed;
        // Акцент для текста, тонких линий и мелких значков. Тёмный акцент Windows (серый, тёмно-синий) на тёмной карточке почти
        // не виден, поэтому здесь он светлее — ровно настолько, чтобы читался. Кнопки красятся самим Accent
        public static Color AccentInk = Accent;
        public static Color AccentText = Color.Black;   // текст на акцентной кнопке: тёмный на светлом цвете, белый на тёмном
        public static Color SystemAccent;                // цвет акцента Windows (для «Как в Windows»)

        public static string Style = "windows";          // windows | linux
        public static string ForceStyle;                  // для проверки: --style linux (настройку не меняет)
        public static float Corner = 1f;                  // во сколько раз круглее углы (Linux — заметно круглее)
        public static double WindowOpacity = 1.0;         // прозрачность окна: 1 — выкл, 0.93 — лёгкая, 0.85 — сильная
        public static readonly string[] Styles = { "windows", "linux" };
        public static readonly double[] Opacities = { 1.0, 0.93, 0.85 };
        public static readonly Color LinuxOrange = ColorTranslator.FromHtml("#E95420");
        public static int GlassPct = 100;                 // прозрачность окна в процентах: 100 — непрозрачно, 70 — сильно прозрачно (ползунок)
        public static int CornerPct = 100;                // скругление углов в процентах от стиля: 100 — как есть, 0 — прямые

        // Готовые палитры (тёмные): фон и карточки. «Стандарт» — цвета стиля, без палитры
        public static readonly string[] PaletteNames = { "", "graphite", "night", "ocean" };
        static readonly Dictionary<string, Color[]> PaletteColors = new Dictionary<string, Color[]> {
            { "graphite", new[] { ColorTranslator.FromHtml("#2A2A2E"), ColorTranslator.FromHtml("#36363C") } },
            { "night",    new[] { ColorTranslator.FromHtml("#0C0F14"), ColorTranslator.FromHtml("#151A22") } },
            { "ocean",    new[] { ColorTranslator.FromHtml("#0A1E2E"), ColorTranslator.FromHtml("#113049") } }
        };

        // Из фона и карточек — остальные цвета (рамки, кнопки, боковая панель)
        public static void DeriveFromBase(Color bg, Color card)
        {
            Bg = bg; Card = card;
            Stroke = Blend(bg, Color.Black, 0.3f);
            Control = Blend(card, Color.White, 0.06f);
            ControlHover = Blend(card, Color.White, 0.13f);
            NavHover = Blend(bg, card, 0.5f);
            NavSelected = Control;
        }

        public static int ReadPct(string s, int def, int min, int max)
        {
            int v;
            if (!int.TryParse(s ?? "", out v)) v = def;
            return Math.Max(min, Math.Min(max, v));
        }

        // Старая настройка «Выкл / Лёгкая / Сильная» (0, 1, 2) → проценты
        public static int LegacyGlassPct(int option) { return option == 2 ? 85 : option == 1 ? 93 : 100; }

        public static string FontText = "Segoe UI", FontSemi = "Segoe UI Semibold", FontTitle = "Segoe UI Semibold", FontIcons = "Segoe MDL2 Assets";
        public static Font Body, Small, Semibold, Title, Icons, IconsSmall;

        public static void Init()
        {
            try
            {
                var names = new HashSet<string>(FontFamily.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
                if (names.Contains("Segoe UI Variable Text")) FontText = "Segoe UI Variable Text";
                FontSemi = names.FirstOrDefault(n => n.StartsWith("Segoe UI Variable Text Semib", StringComparison.OrdinalIgnoreCase)) ?? "Segoe UI Semibold";
                FontTitle = names.FirstOrDefault(n => n.StartsWith("Segoe UI Variable Display Semib", StringComparison.OrdinalIgnoreCase)) ?? "Segoe UI Semibold";
                if (names.Contains("Segoe Fluent Icons")) FontIcons = "Segoe Fluent Icons";
            }
            catch { }

            // Цвет акцента — как выбран в Windows (Параметры → Персонализация → Цвета).
            // Для кнопок в тёмной теме Windows берёт светлый оттенок из палитры акцента (№ 1) — делаем так же.
            try
            {
                var pal = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", null) as byte[];
                if (pal != null && pal.Length >= 8) Accent = Color.FromArgb(pal[4], pal[5], pal[6]);
                else
                {
                    object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null);
                    if (v is int)
                    {
                        int c = (int)v;   // ABGR
                        Accent = Blend(Color.FromArgb(c & 0xFF, (c >> 8) & 0xFF, (c >> 16) & 0xFF), Color.White, 0.45f);
                    }
                }
            }
            catch { }
            SystemAccent = Accent;

            // Оформление из «Настроек»: стиль, палитра, свои цвета, прозрачность, скругление углов, свой цвет кнопок
            Style = (ForceStyle ?? AppSettings.GetString("Style")) == "linux" ? "linux" : "windows";
            GlassPct = ReadPct(AppSettings.GetString("GlassPct"), LegacyGlassPct(ReadPct(AppSettings.GetString("Glass"), 0, 0, 2)), 70, 100);
            WindowOpacity = GlassPct / 100.0;
            CornerPct = ReadPct(AppSettings.GetString("CornerPct"), 100, 0, 100);
            if (Style == "linux")
            {
                Bg = ColorTranslator.FromHtml("#242424"); Card = ColorTranslator.FromHtml("#363636"); Stroke = ColorTranslator.FromHtml("#2B2B2B");
                Control = ColorTranslator.FromHtml("#404040"); ControlHover = ColorTranslator.FromHtml("#4B4B4B");
                NavHover = ColorTranslator.FromHtml("#303030"); NavSelected = ColorTranslator.FromHtml("#393939");
                Accent = LinuxOrange;
            }
            Corner = (Style == "linux" ? 1.9f : 1f) * CornerPct / 100f;
            Color[] palette;
            if (PaletteColors.TryGetValue(AppSettings.GetString("Palette") ?? "", out palette)) DeriveFromBase(palette[0], palette[1]);
            // Свой фон и свои карточки — поверх палитры (если не заданы, остаётся как было)
            Color userBg, userCard, userText;
            bool hasBg = TryParseColor(AppSettings.GetString("BgColor"), out userBg), hasCard = TryParseColor(AppSettings.GetString("CardColor"), out userCard);
            if (hasBg || hasCard) DeriveFromBase(hasBg ? userBg : Bg, hasCard ? userCard : Card);
            if (TryParseColor(AppSettings.GetString("TextColor"), out userText)) Text = userText;
            Color custom;
            if (TryParseColor(AppSettings.GetString("Accent"), out custom)) Accent = custom;
            SetAccent(Accent);

            Body = new Font(FontText, 10.5f);
            Small = new Font(FontText, 9f);
            Semibold = new Font(FontSemi, 10.5f);
            Title = new Font(FontTitle, Style == "linux" ? 21f : 20f, Style == "linux" ? FontStyle.Bold : FontStyle.Regular);
            Icons = new Font(FontIcons, 14f);
            IconsSmall = new Font(FontIcons, 11f);
        }

        // Цвет кнопок можно менять на ходу: кнопки берут его при каждой перерисовке
        public static void SetAccent(Color c)
        {
            Accent = c;
            AccentHover = Blend(Accent, Bg, 0.12f);
            AccentPressed = Blend(Accent, Bg, 0.25f);
            AccentText = AccentTextFor(c);
            AccentInk = InkFor(c, Card, Text);
        }

        // Цвет окон установки и обновления — как у значка программы. Акцент Windows бывает серым, и главная кнопка с ним выглядит
        // выключенной. Свой цвет из «Настроек» важнее
        public static Color BrandAccent
        {
            get
            {
                Color own;
                return Style != "windows" || TryParseColor(AppSettings.GetString("Accent"), out own) ? Accent : Glow.Blue;
            }
        }

        // Цвет, который читается на фоне back: сам accent или он же, но ближе к цвету текста. Порог 4,5 к 1 — из правил доступности WCAG
        public static Color InkFor(Color accent, Color back, Color text)
        {
            for (int i = 0; i < 20; i++)
            {
                Color c = Blend(accent, text, i / 20f);
                if (Contrast(c, back) >= 4.5) return c;
            }
            return text;
        }

        // Контраст двух цветов по WCAG: от 1 (одинаковые) до 21 (чёрный и белый)
        public static double Contrast(Color a, Color b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        static double Luminance(Color c) { return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B); }

        static double Linear(byte v)
        {
            double s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        public static Color AccentTextFor(Color c)
        {
            double lum = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
            return lum > 0.55 ? Color.FromArgb(16, 16, 16) : Color.White;
        }

        // Цвет для стиля «по умолчанию» (без своего цвета): Windows — акцент системы, Linux — оранжевый
        public static Color DefaultAccent { get { return Style == "linux" ? LinuxOrange : SystemAccent; } }

        public static bool TryParseColor(string s, out Color c)
        {
            c = Color.Empty;
            if (string.IsNullOrEmpty(s) || !System.Text.RegularExpressions.Regex.IsMatch(s, "^#[0-9A-Fa-f]{6}$")) return false;
            try { c = ColorTranslator.FromHtml(s); return true; } catch { return false; }
        }

        public static Color Blend(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * Corner * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillCard(Graphics g, Control c, Color fill, float radius)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(c.Parent != null ? c.Parent.BackColor : Bg);
            var r = new RectangleF(0.5f, 0.5f, c.Width - 1.5f, c.Height - 1.5f);
            using (var p = Round(r, radius))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, p);
                using (var pen = new Pen(Stroke)) g.DrawPath(pen, p);
            }
        }
    }

    static class Glyph
    {
        public const string WiFi = "\uE701", Cable = "\uE88E";
        // Планка памяти есть только в шрифте значков Windows 11; в Windows 10 — микросхема
        public static string Memory { get { return Theme.FontIcons.StartsWith("Segoe Fluent", StringComparison.Ordinal) ? "\uEEA0" : "\uE964"; } }
        public const string Laptop = "", Battery = "", Settings = "";
        public const string Chevron = "", Bug = "", Apps = "", Send = "";
        public const string Home = "", Speed = "", Game = "", Display = "",
                            History = "", Refresh = "", Copy = "", Power = "", Video = "", Shield = "",
                            Window = "\uE73F", View = "", Info = "", Help = "", Download = "",
                            Chart = "", List = "", Chip = "", Restart = "", Network = "";
    }

    // Элемент, высота которого зависит от ширины (для столбика карточек)
    interface IMeasured
    {
        int HeightFor(int width);
    }

    // Плитка раздела на странице «Главное»: значок, название, короткое состояние; по нажатию — переход в раздел
    class HubTile : Control
    {
        public string Icon, Title, Status = "";
        public Color StatusColor = Theme.TextDim;
        bool hover, down;

        public HubTile(string icon, string title, string status)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Icon = icon; Title = title; Status = status ?? "";
            Cursor = Cursors.Hand;
            BackColor = Theme.Card;
            Font = Theme.Body;
        }

        public void SetStatus(string text, Color color)
        {
            if (text == Status && color == StatusColor) return;
            Status = text ?? ""; StatusColor = color;
            Invalidate();
        }

        // Самая узкая плитка, на которой название видно целиком (на языке программы)
        internal int LeastWidth { get { return TextWrap.Measure(Lang.T(Title), Theme.Semibold).Width + Ui.Px(16) * 2 + Ui.Px(52); } }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color fill = !Enabled ? Theme.Card : down ? Theme.Blend(Theme.Card, Theme.Bg, 0.6f) : hover ? Theme.Blend(Theme.Card, Color.White, 0.05f) : Theme.Card;
            Theme.FillCard(g, this, fill, Ui.Px(6));
            int pad = Ui.Px(16);
            Color fg = Enabled ? Theme.Text : Theme.TextDim;
            TextRenderer.DrawText(g, Icon, Theme.Icons, new Rectangle(pad - Ui.Px(4), Ui.Px(12), Ui.Px(30), Ui.Px(30)), fg, fill,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Glyph.Chevron, Theme.IconsSmall, new Rectangle(Width - pad - Ui.Px(16), Ui.Px(12), Ui.Px(16), Ui.Px(30)), Theme.TextDim, fill,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Lang.T(Title), Theme.Semibold, new Rectangle(pad + Ui.Px(32), Ui.Px(12), Width - pad * 2 - Ui.Px(52), Ui.Px(30)), fg, fill,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextWrap.Flags);
            if (Status.Length > 0)
            {
                int tw = Width - pad * 2;
                var lines = TextWrap.Wrap(Lang.T(Status), Theme.Small, tw).Split('\n');
                string two = string.Join("\n", lines.Take(2));
                if (lines.Length > 2) two = two.TrimEnd('.', ',', ' ') + "…";
                TextWrap.Draw(g, two, Theme.Small, new Rectangle(pad, Ui.Px(48), tw + Ui.Px(4), Height - Ui.Px(52)), Enabled ? StatusColor : Theme.TextDim, fill);
            }
        }
    }

    // Сетка плиток (3 в ряд; на узком окне или с длинными названиями — 2)
    class TileGrid : Control, IMeasured
    {
        public readonly List<HubTile> Tiles = new List<HubTile>();
        public int TileHeight, Gap;

        public TileGrid()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Theme.Bg;
            TileHeight = Ui.Px(90);
            Gap = Ui.Px(6);
        }

        public void Add(HubTile t) { Tiles.Add(t); Controls.Add(t); }

        int Cols(int width)
        {
            int least = Tiles.Count == 0 ? 0 : Tiles.Max(t => t.LeastWidth);
            return width >= Math.Max(Ui.Px(620), least * 3 + Gap * 2) ? 3 : 2;
        }

        internal int TileWidth(int width) { int c = Cols(width); return (width - (c - 1) * Gap) / c; }

        public int HeightFor(int width)
        {
            int c = Cols(width), rows = (Tiles.Count + c - 1) / c;
            return rows == 0 ? 0 : rows * TileHeight + (rows - 1) * Gap;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            int c = Cols(Width);
            int w = TileWidth(Width);
            for (int i = 0; i < Tiles.Count; i++)
                Tiles[i].SetBounds((i % c) * (w + Gap), (i / c) * (TileHeight + Gap), w, TileHeight);
        }

        protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(Theme.Bg); }
    }

    // Раскрытый список делаем по ширине самого длинного пункта, чтобы текст не обрезался (но не уходим за край экрана)
    static class ComboFit
    {
        public static void Attach(ComboBox cb) { cb.DropDown += delegate { Fit(cb); }; }

        public static void Fit(ComboBox cb)
        {
            try
            {
                int w = cb.Width;
                int extra = SystemInformation.VerticalScrollBarWidth + Ui.Px(16);
                foreach (var it in cb.Items)
                    w = Math.Max(w, TextRenderer.MeasureText(cb.GetItemText(it), cb.Font).Width + extra);
                var area = Screen.FromControl(cb).WorkingArea;
                int left = cb.PointToScreen(Point.Empty).X;
                w = Math.Min(w, Math.Max(cb.Width, area.Right - left - Ui.Px(4)));
                if (cb.DropDownWidth != w) cb.DropDownWidth = w;
            }
            catch { }
        }
    }

    // Выпадающий список, который не меняет значение от колёсика мыши — колёсико прокручивает страницу
    class NoWheelCombo : ComboBox
    {
        public NoWheelCombo() { ComboFit.Attach(this); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (DroppedDown) { base.OnMouseWheel(e); return; }
            var he = e as HandledMouseEventArgs;
            if (he != null) he.Handled = true;
            for (Control p = Parent; p != null; p = p.Parent)
            {
                var sc = p as ScrollableControl;
                if (sc != null && sc.AutoScroll)
                {
                    sc.AutoScrollPosition = new Point(0, Math.Max(0, -sc.AutoScrollPosition.Y - e.Delta));
                    break;
                }
            }
        }
    }

    // Переключатель из нескольких вариантов в одну строку (как режимы в G-Helper)
    class Segmented : Control
    {
        readonly string[] items;
        int sel = -1, hover = -1;
        public int Clicked = -1;
        public event EventHandler ItemClicked;

        public Segmented(string[] items)
        {
            this.items = items;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Theme.Body;
            BackColor = Theme.Card;
            Cursor = Cursors.Hand;
            FitAgain();
        }

        public void FitAgain()
        {
            int w = 0;
            foreach (var s in items) w = Math.Max(w, TextRenderer.MeasureText(Lang.T(s), Font).Width);
            Natural = (w + Ui.Px(26)) * items.Length + Ui.Px(8);
            Tightest = (w + Ui.Px(4)) * items.Length + Ui.Px(8);
            Size = new Size(Natural, Ui.Px(36));
        }

        public int Natural;    // ширина со свободными полями; в узком окне карточка делает переключатель уже
        public int Tightest;   // уже нельзя: надписи не поместятся

        public int Selected { get { return sel; } set { if (sel != value) { sel = value; Invalidate(); } } }

        int ItemW { get { return (Width - Ui.Px(8)) / items.Length; } }
        int IndexAt(int x) { int i = (x - Ui.Px(4)) / Math.Max(1, ItemW); return x < Ui.Px(4) || i >= items.Length ? -1 : i; }

        protected override void OnMouseMove(MouseEventArgs e) { int h = IndexAt(e.X); if (h != hover) { hover = h; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            Clicked = IndexAt(e.X);
            if (Clicked >= 0 && ItemClicked != null) ItemClicked(this, EventArgs.Empty);
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            using (var p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Ui.Px(5)))
            {
                using (var b = new SolidBrush(Theme.Control)) g.FillPath(b, p);
                using (var pen = new Pen(Color.FromArgb(28, 255, 255, 255))) g.DrawPath(pen, p);
            }
            int iw = ItemW;
            for (int i = 0; i < items.Length; i++)
            {
                var r = new Rectangle(Ui.Px(4) + i * iw, Ui.Px(4), iw, Height - Ui.Px(8));
                Color bg = Theme.Control, fg = Enabled ? Theme.Text : Theme.TextDim;
                if (i == sel) { bg = Enabled ? Theme.Accent : Theme.TextDim; fg = Enabled ? Theme.AccentText : Color.Black; }
                else if (i == hover && Enabled) bg = Theme.ControlHover;
                if (bg != Theme.Control)
                    using (var p = Theme.Round(new RectangleF(r.X + 1, r.Y, r.Width - 2, r.Height), Ui.Px(4))) using (var b = new SolidBrush(bg)) g.FillPath(b, p);
                TextRenderer.DrawText(g, Lang.T(items[i]), Font, r, fg, bg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }
    }

    // Перенос строк строго по словам. Перенос Windows (DrawText) иногда режет русские слова посередине,
    // поэтому строки разбиваем сами, а Windows только рисует готовые строки.
    static class TextWrap
    {
        public const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        static readonly Size Inf = new Size(int.MaxValue, int.MaxValue);
        static readonly Regex Unit = new Regex(@"^(%|°[CF]?|Вт|W|[КМГТ]?Б|[KMGT]?B|[КМГ]?Гц|[KMG]?Hz|м?В|m?V|мс|ms|FPS|мин|хв|[Mm]in|сек|Sek|sec|с|s)[.,;:!?)»”“]*$");

        // Слова строки. Число и его единица («65 Вт», «150 %») — одно слово, чтобы не разорвать их между строками.
        // Тире и точка-разделитель держатся за слово перед ними: строка с них не начинается
        static List<string> Words(string line)
        {
            var res = new List<string>();
            foreach (var w in line.Split(' '))
            {
                string last = res.Count > 0 ? res[res.Count - 1] : "";
                if (last.Length > 0 && (w == "—" || w == "·" || (char.IsDigit(last[last.Length - 1]) && Unit.IsMatch(w)))) res[res.Count - 1] = last + " " + w;
                else res.Add(w);
            }
            return res;
        }

        static bool Fits(string s, Font font, int width)
        {
            return TextRenderer.MeasureText(s, font, Inf, Flags | TextFormatFlags.SingleLine).Width <= width;
        }

        // Где разорвать слово, которое длиннее строки: путь к папке — после «\», имя файла — после «-», «_», «.». Обычное слово не рвём.
        // from — знаки, которые уже стоят на этой строке; вернёт from, если на ней разорвать негде
        static int Cut(string s, int from, Font font, int width)
        {
            int lo = from, hi = s.Length;
            while (lo < hi) { int mid = (lo + hi + 1) / 2; if (Fits(s.Substring(0, mid), font, width)) lo = mid; else hi = mid - 1; }
            foreach (var marks in new[] { "\\/", "-_." })
                for (int i = lo; i > from; i--) if (marks.IndexOf(s[i - 1]) >= 0) return i;
            if (from > 0) return from;
            int next = s.IndexOfAny(new[] { '\\', '/', '-', '_', '.' }, lo);   // не помещается и первый кусок: он займёт строку один
            return next < 0 ? s.Length : next + 1;
        }

        public static string Wrap(string text, Font font, int width)
        {
            var lines = new List<string>();
            foreach (var para in (text ?? "").Replace("\r", "").Split('\n'))
            {
                string line = "";
                foreach (var w in Words(para))
                {
                    string cand = line.Length == 0 ? w : line + " " + w;
                    if (Fits(cand, font, width)) { line = cand; continue; }
                    if (line.Length > 0)
                    {
                        int at = Fits(w, font, width) ? line.Length + 1 : Cut(cand, line.Length + 1, font, width);
                        if (at > line.Length + 1) { lines.Add(cand.Substring(0, at)); line = cand.Substring(at); }
                        else { lines.Add(line); line = w; }
                    }
                    else line = w;
                    while (!Fits(line, font, width))
                    {
                        int at = Cut(line, 0, font, width);
                        if (at >= line.Length) break;
                        lines.Add(line.Substring(0, at));
                        line = line.Substring(at);
                    }
                }
                lines.Add(line);
            }
            return string.Join("\n", lines);
        }

        public static Size Measure(string wrapped, Font font)
        {
            return string.IsNullOrEmpty(wrapped) ? Size.Empty : TextRenderer.MeasureText(wrapped, font, Inf, Flags);
        }

        public static void Draw(Graphics g, string wrapped, Font font, Rectangle r, Color fg, Color bg)
        {
            TextRenderer.DrawText(g, wrapped, font, r, fg, bg, Flags);
        }
    }

    // Надпись с переносом только по словам
    class TextLabel : Label
    {
        int MaxTextWidth(Size proposed)
        {
            if (MaximumSize.Width > 0) return MaximumSize.Width - Padding.Horizontal;
            if (proposed.Width > 1 && proposed.Width < 100000) return proposed.Width - Padding.Horizontal;
            return int.MaxValue / 4;
        }

        public override Size GetPreferredSize(Size proposed)
        {
            var s = TextWrap.Measure(TextWrap.Wrap(Lang.T(Text), Font, MaxTextWidth(proposed)), Font);
            return new Size(s.Width + Padding.Horizontal + 2, s.Height + Padding.Vertical);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            string wrapped = TextWrap.Wrap(Lang.T(Text), Font, Width - Padding.Horizontal);
            TextRenderer.DrawText(e.Graphics, wrapped, Font,
                new Rectangle(Padding.Left, Padding.Top, Width - Padding.Horizontal, Height - Padding.Vertical), ForeColor, TextWrap.Flags);
        }
    }

    // Кнопка: акцентная (цвет Windows) или обычная
    class RoundButton : Button
    {
        public bool Accent = true;
        public Color? Under;   // цвет под кнопкой, если она лежит на карточке, а не прямо на окне: им закрашены уголки
        public Color? Fill;    // свой цвет главной кнопки вместо общего
        bool hover, pressed;

        public RoundButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
            Font = Theme.Body;
        }

        int fitMin = -1;

        public void FitWidth(int min)
        {
            fitMin = min;
            Width = Math.Max(Ui.Px(min), TextRenderer.MeasureText(Lang.T(Text), Font).Width + Ui.Px(40));
        }

        // Ширина под язык, который выбран сейчас (самопроверка смотрит карточки на всех языках)
        public void FitAgain() { if (fitMin >= 0) FitWidth(fitMin); }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Under ?? (Parent != null ? Parent.BackColor : Theme.Bg));
            Color bg, fg;
            if (!Enabled) { bg = Theme.Control; fg = Theme.TextDim; }
            else if (Accent && Fill.HasValue) { bg = Theme.Blend(Fill.Value, Theme.Bg, pressed ? 0.25f : hover ? 0.12f : 0); fg = Theme.AccentTextFor(Fill.Value); }
            else if (Accent) { bg = pressed ? Theme.AccentPressed : hover ? Theme.AccentHover : Theme.Accent; fg = Theme.AccentText; }
            else { bg = pressed ? Theme.Card : hover ? Theme.ControlHover : Theme.Control; fg = Theme.Text; }
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var p = Theme.Round(r, Ui.Px(4)))
            {
                using (var b = new SolidBrush(bg)) g.FillPath(b, p);
                if (!Accent || !Enabled) using (var pen = new Pen(Color.FromArgb(28, 255, 255, 255))) g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, Lang.T(Text), Font, ClientRectangle, fg, bg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            if (!Focused || !ShowFocusCues) return;   // рамка видна, только когда ходят по окну с клавиатуры
            using (var p = Theme.Round(new RectangleF(2.5f, 2.5f, Width - 5.5f, Height - 5.5f), Ui.Px(3)))
            using (var pen = new Pen(fg, Ui.Px(1.5))) g.DrawPath(pen, p);
        }
    }

    // Карточка со скруглёнными углами
    class Card : Panel
    {
        public Card()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
        }
        protected override void OnPaint(PaintEventArgs e) { Theme.FillCard(e.Graphics, this, Theme.Card, Ui.Px(8)); }
    }

    // Переключатель «Вкл / Выкл», как в Параметрах Windows
    class ToggleSwitch : Control
    {
        bool on, hover;
        readonly Tween knob = new Tween(0);   // где сейчас кружок: 0 — выключено, 1 — включено
        System.Windows.Forms.Timer anim;      // работает, только пока кружок едет
        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return on; }
            set
            {
                if (on == value) return;
                on = value;
                knob.To(on ? 1 : 0, IsHandleCreated && Visible ? 170 : 0);   // окна ещё нет — сразу на месте
                if (knob.Running)
                {
                    if (anim == null)
                    {
                        anim = new System.Windows.Forms.Timer { Interval = 15 };
                        anim.Tick += delegate { Invalidate(); if (!knob.Running) anim.Stop(); };
                    }
                    anim.Start();
                }
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        // Для галочки, которая движется так же: насколько она уже включена и наведена ли мышь
        protected float Part { get { return knob.Value; } }
        protected bool Hovered { get { return hover && Enabled; } }

        protected override void Dispose(bool disposing) { if (disposing && anim != null) anim.Dispose(); base.Dispose(disposing); }

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(Ui.Px(96), Ui.Px(28));
            Cursor = Cursors.Hand;
            Font = Theme.Body;
            BackColor = Theme.Card;
        }

        protected override void OnClick(EventArgs e) { if (Enabled) Checked = !Checked; base.OnClick(e); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            float tw = Ui.Px(40), th = Ui.Px(20);
            var tr = new RectangleF(Width - tw - 1.5f, (Height - th) / 2f, tw, th);
            TextRenderer.DrawText(g, Lang.T(on ? "Вкл" : "Выкл"), Font, new Rectangle(0, 0, (int)tr.X - Ui.Px(10), Height),
                Enabled ? Theme.Text : Theme.TextDim, BackColor, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            float v = knob.Value;   // пока кружок едет, цвета и размер тоже между «выключено» и «включено»
            Color fillOn = !Enabled ? Theme.TextDim : hover ? Theme.AccentHover : Theme.Accent, fillOff = hover && Enabled ? Theme.ControlHover : Theme.Control;
            Color edge = Enabled ? Theme.TextSecondary : Theme.TextDim, fill = Theme.Blend(fillOff, fillOn, v);
            using (var p = Theme.Round(tr, th / 2f))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, p);
                if (v < 1) using (var pen = new Pen(Theme.Blend(edge, fill, v))) g.DrawPath(pen, p);
            }
            float k = Ui.Px(12) + (Ui.Px(14) - Ui.Px(12)) * v;
            float cx = tr.Left + th / 2f + (tr.Width - th) * v;
            float cy = tr.Top + th / 2f;
            using (var b = new SolidBrush(Theme.Blend(edge, Enabled ? Theme.AccentText : Color.Black, v)))
                g.FillEllipse(b, cx - k / 2, cy - k / 2, k, k);
        }
    }

    // Меню слева. В невысоком окне (ноутбук с масштабом 150 %) пункты стоят плотнее, чтобы низ меню было видно без прокрутки
    class MenuPanel : FlowLayoutPanel
    {
        readonly Dictionary<Control, Padding> margins = new Dictionary<Control, Padding>();   // отступы, с которыми элементы добавили
        bool fitting;
        public bool Tight { get; private set; }

        public MenuPanel()
        {
            FlowDirection = FlowDirection.TopDown;
            WrapContents = false;
            AutoScroll = true;
        }

        // Windows раскладывает элемент раньше, чем сообщает, что его добавили, поэтому отступ запоминается при первой встрече
        Padding Own(Control c)
        {
            Padding m;
            if (!margins.TryGetValue(c, out m)) margins[c] = m = c.Margin;
            return m;
        }

        protected override void OnControlRemoved(ControlEventArgs e) { margins.Remove(e.Control); base.OnControlRemoved(e); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) PerformLayout(); }

        protected override void OnLayout(LayoutEventArgs e)
        {
            if (!fitting)
            {
                fitting = true;
                try { Fit(); } finally { fitting = false; }
            }
            base.OnLayout(e);
        }

        void Fit()
        {
            int need = Padding.Vertical;
            foreach (Control c in Controls) if (c.Visible) need += (c is NavItem ? Ui.Px(NavItem.Tall) : c.Height) + Own(c).Vertical;
            bool tight = need > ClientSize.Height;
            if (tight == Tight) return;
            Tight = tight;
            foreach (Control c in Controls)
            {
                Padding m = Own(c);
                c.Margin = tight ? new Padding(m.Left, m.Top / 2, m.Right, m.Bottom / 3) : m;
                if (c is NavItem) c.Height = Ui.Px(tight ? NavItem.Low : NavItem.Tall);
            }
        }
    }

    // Пункт бокового меню
    class NavItem : Control
    {
        public const int Tall = 40, Low = 35;   // высота обычная и в невысоком окне

        public string Icon;
        bool selected, hover;

        public NavItem(string icon, string text)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Icon = icon;
            Text = text;
            Size = new Size(Ui.Px(248), Ui.Px(Tall));
            Margin = new Padding(0, 0, 0, Ui.Px(3));
            Cursor = Cursors.Hand;
            Font = Theme.Body;
            BackColor = Theme.Bg;
        }

        public bool Selected { get { return selected; } set { selected = value; Invalidate(); } }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            Color bg = BackColor;
            if (selected || (hover && Enabled))
            {
                bg = selected ? Theme.NavSelected : Theme.NavHover;
                using (var p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Ui.Px(5)))
                using (var b = new SolidBrush(bg)) g.FillPath(b, p);
            }
            if (selected)
            {
                using (var p = Theme.Round(new RectangleF(Ui.Px(1), Height / 2f - Ui.Px(8), Ui.Px(3), Ui.Px(16)), Ui.Px(2)))
                using (var b = new SolidBrush(Theme.AccentInk)) g.FillPath(b, p);
            }
            Color fg = Enabled ? Theme.Text : Theme.TextDim;
            TextRenderer.DrawText(g, Icon, Theme.IconsSmall, new Rectangle(Ui.Px(12), 0, Ui.Px(28), Height), fg, bg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Lang.T(Text), Font, new Rectangle(Ui.Px(48), 0, Width - Ui.Px(52), Height), fg, bg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    // Строка-карточка: иконка, название, пояснение и справа переключатель или кнопка
    class SettingRow : Control, IMeasured
    {
        public string Icon, Title;
        public Control RightControl;
        public Image Picture;   // значок игры вместо значка-символа
        public int MinHeight;   // пока идёт проверка, карточка не становится ниже — иначе страница под ней прыгает
        public bool Below;      // кнопки всегда под текстом: у карточки длинное пояснение, рядом с кнопками оно сжалось бы в узкий столбик
        bool live;              // пояснение меняется на ходу: где стоят кнопки, от его длины не зависит, иначе они прыгали бы

        // Полоска «идёт работа» под текстом. Места не занимает: появилась или пропала — текст и кнопки не сдвигаются
        Control bottomBar;
        public Control BottomBar
        {
            get { return bottomBar; }
            set { bottomBar = value; if (value != null) Controls.Add(value); }
        }

        string description;
        // Пояснение меняется на ходу (проверка, обновления, игра): строка сама пересчитывает высоту,
        // иначе длинный текст обрезается и налезает на кнопки
        public string Description
        {
            get { return description; }
            set
            {
                if (description == value) return;
                description = value;
                live = true;
                Refit();
            }
        }

        public SettingRow(string icon, string title, string description, Control right)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            Icon = icon;
            Title = title;
            this.description = description;
            RightControl = right;
            if (right != null) Controls.Add(right);
            if (right is Panel && right.Controls.Count > 0)
                rightItems = right.Controls.Cast<Control>().OrderBy(c => c.Location.X).ThenBy(c => c.Location.Y).ToList();
            Height = Ui.Px(68);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Picture != null) { Picture.Dispose(); Picture = null; }
            base.Dispose(disposing);
        }

        int TextLeft { get { return Ui.Px(Icon == null && Picture == null ? 20 : 58); } }

        // Кнопки справа: если это панель с кнопками (Pair), запоминаем их в исходном порядке — для переноса на ряды
        readonly List<Control> rightItems;

        // Ширина кнопок в один ряд (не зависит от того, как их сейчас переставили)
        int RightNaturalWidth()
        {
            if (RightControl == null) return 0;
            var seg = RightControl as Segmented;
            if (seg != null) return seg.Natural;
            if (rightItems == null) return RightControl.Width;
            int w = 0;
            foreach (var c in rightItems.Where(x => x.Visible)) w += c.Width + Ui.Px(8);   // скрытые кнопки (например полоска проверки) место не занимают
            return Math.Max(0, w - Ui.Px(8));
        }

        // Раскладывает кнопки в ряды не шире maxWidth (apply = false — только посчитать). Возвращает высоту блока кнопок
        int WrapRight(int maxWidth, bool apply)
        {
            if (RightControl == null) return 0;
            var seg = RightControl as Segmented;
            if (seg != null && apply) seg.Width = Math.Min(seg.Natural, maxWidth);   // длинные названия режимов в узком окне: поля меньше, за край карточки не выходит
            if (rightItems == null) return RightControl.Height;
            int x = 0, y = 0, rowH = 0, w = 0;
            var line = new List<Control>();
            foreach (var c in rightItems.Where(ch => ch.Visible))
            {
                if (x > 0 && x + c.Width > maxWidth)
                {
                    if (apply) CenterLine(line, y, rowH);
                    line.Clear();
                    x = 0; y += rowH + Ui.Px(8); rowH = 0;
                }
                if (apply) c.Left = x;
                line.Add(c);
                x += c.Width + Ui.Px(8);
                w = Math.Max(w, x - Ui.Px(8));
                rowH = Math.Max(rowH, c.Height);
            }
            if (apply)
            {
                CenterLine(line, y, rowH);
                RightControl.Size = new Size(Math.Min(w, maxWidth), y + rowH);
            }
            return y + rowH;
        }

        // Список, переключатель и кнопка разной высоты стоят по одной линии, а не по верхнему краю
        static void CenterLine(List<Control> line, int y, int rowH)
        {
            foreach (var c in line) c.Top = y + (rowH - c.Height) / 2;
        }

        // Узкое окно: если справа не остаётся места под текст нормальной ширины, кнопки уходят под текст,
        // и при нехватке ширины переносятся на несколько рядов. Раньше текст сжимался в узкий столбик,
        // а кнопки налезали на него и вылезали за левый край карточки.
        // То же, если столбик нормальной ширины, но текст в нём растягивается вниз, а во всю карточку он был бы заметно короче.
        internal bool Stacked(int width)
        {
            if (RightControl == null) return false;
            return Below || SideWidth(width) < Ui.Px(260) || (!live && Squeezed(width));
        }

        // Ширина текста рядом с кнопками и во всю карточку
        int SideWidth(int width) { return width - TextLeft - RightNaturalWidth() - Ui.Px(40); }
        int FullWidth(int width) { return width - TextLeft - Ui.Px(20); }

        // Рядом с кнопками тексту тесно: от четырёх строк, а во всю ширину было бы хотя бы на две меньше
        internal bool Squeezed(int width)
        {
            if (RightControl == null || string.IsNullOrEmpty(description)) return false;
            string key = width + "|" + RightNaturalWidth() + "|" + Lang.Code + "|" + description;
            if (key != squeezedKey)
            {
                int side = SideWidth(width), full = FullWidth(width);
                // переключатель и короткую кнопку не трогаем: места они почти не отнимают, а под текстом выглядели бы потерянными
                int lines = side * 10 < full * 7 ? Lines(side) : 0;
                squeezed = lines > 3 && Lines(full) <= lines - 2;
                squeezedKey = key;
            }
            return squeezed;
        }

        string squeezedKey;   // раскладку спрашивают по нескольку раз за одну отрисовку, а перенос слов — работа небыстрая
        bool squeezed;

        int Lines(int width) { return TextWrap.Wrap(Lang.T(description), Theme.Small, Math.Max(Ui.Px(120), width)).Split('\n').Length; }

        internal int TextWidth(int width)
        {
            return Math.Max(Ui.Px(120), RightControl == null || Stacked(width) ? FullWidth(width) : SideWidth(width));
        }

        public int HeightFor(int width)
        {
            int tw = TextWidth(width);
            int th = TextWrap.Measure(TextWrap.Wrap(Lang.T(Title), Theme.Body, tw), Theme.Body).Height;
            int dh = string.IsNullOrEmpty(Description) ? 0 : TextWrap.Measure(TextWrap.Wrap(Lang.T(Description), Theme.Small, tw), Theme.Small).Height;
            int text = th + (dh > 0 ? Ui.Px(3) + dh : 0);
            int h = Ui.Px(16) + text + Ui.Px(16);
            if (RightControl != null)
            {
                if (Stacked(width)) h = Ui.Px(14) + text + Ui.Px(12) + WrapRight(width - TextLeft - Ui.Px(16), false) + Ui.Px(14);
                else h = Math.Max(h, WrapRight(int.MaxValue, false) + Ui.Px(24));
            }
            return Math.Max(Math.Max(h, Ui.Px(68)), MinHeight);
        }

        // Пересчитать высоту строки и раскладку кнопок после смены текста или кнопок. Высоту строке задаёт страница,
        // поэтому, если нужна другая, страница раскладывает карточки заново.
        public void Refit()
        {
            var page = Parent as StackPanel;
            if (page != null && Width > 0 && HeightFor(Width) != Height) page.Relayout();
            PerformLayout();
            Invalidate();
        }

        // Текст в одну строку пояснения: не влезает по ширине — обрезан с «…». Для текста, который часто меняется
        public string OneLine(string text)
        {
            text = (text ?? "").Replace("\r", " ").Replace("\n", " ");
            int room = TextWidth(Width);
            if (TextWrap.Measure(text, Theme.Small).Width <= room) return text;
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (TextWrap.Measure(text.Substring(0, mid).TrimEnd() + "…", Theme.Small).Width <= room) lo = mid; else hi = mid - 1;
            }
            return text.Substring(0, lo).TrimEnd() + "…";
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (bottomBar != null) bottomBar.SetBounds(TextLeft, Height - Ui.Px(9), Math.Max(0, Width - TextLeft - Ui.Px(16)), Ui.Px(3));
            if (RightControl == null) return;
            if (Stacked(Width))
            {
                int blockH = WrapRight(Width - TextLeft - Ui.Px(16), true);
                RightControl.Location = new Point(TextLeft, Height - blockH - Ui.Px(14));
            }
            else
            {
                WrapRight(int.MaxValue, true);
                RightControl.Location = new Point(Math.Max(TextLeft, Width - RightControl.Width - Ui.Px(16)), (Height - RightControl.Height) / 2);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.FillCard(g, this, Theme.Card, Ui.Px(6));
            if (Picture != null)
            {
                int s = Ui.Px(32);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(Picture, new Rectangle(Ui.Px(14), (Height - s) / 2, s, s));
            }
            else if (Icon != null)
                TextRenderer.DrawText(g, Icon, Theme.Icons, new Rectangle(Ui.Px(14), 0, Ui.Px(32), Height), Theme.Text, Theme.Card,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            string title, desc;
            Rectangle titleAt, descAt;
            PlaceText(out title, out titleAt, out desc, out descAt);
            TextWrap.Draw(g, title, Theme.Body, titleAt, Theme.Text, Theme.Card);
            if (desc.Length > 0) TextWrap.Draw(g, desc, Theme.Small, descAt, Theme.TextDim, Theme.Card);
        }

        // Готовые строки и место для них: по нему рисуем, и его же проверяет самопроверка
        internal void PlaceText(out string title, out Rectangle titleAt, out string desc, out Rectangle descAt)
        {
            int tw = TextWidth(Width);
            title = TextWrap.Wrap(Lang.T(Title), Theme.Body, tw);
            desc = string.IsNullOrEmpty(Description) ? "" : TextWrap.Wrap(Lang.T(Description), Theme.Small, tw);
            int th = TextWrap.Measure(title, Theme.Body).Height;
            int dh = desc.Length == 0 ? 0 : TextWrap.Measure(desc, Theme.Small).Height;
            int total = th + (dh > 0 ? Ui.Px(3) + dh : 0);
            // в обычном режиме текст по центру высоты; с кнопками под ним — прижат к верху
            int y = Stacked(Width) ? Ui.Px(14) : (Height - total) / 2;
            titleAt = new Rectangle(TextLeft, y, tw + Ui.Px(4), th);
            descAt = new Rectangle(TextLeft, y + th + Ui.Px(3), tw + Ui.Px(4), dh);
        }
    }

    // Столбик карточек на всю ширину
    class StackPanel : Panel
    {
        public int Gap = 4;

        public StackPanel()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            BackColor = Theme.Bg;
            Gap = Ui.Px(4);
        }

        // При прокрутке карточки перерисовывались по одной и значки «дёргались». Составной вывод рисует всю страницу одним кадром.
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x02000000;   // WS_EX_COMPOSITED
                return cp;
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetKeyState(int key);

        // Страницу к выбранной карточке двигает только клавиша Tab. По щелчку мышью и при возврате в окно она остаётся, где её оставили
        protected override Point ScrollToControl(Control c) { return GetKeyState((int)Keys.Tab) < 0 ? base.ScrollToControl(c) : DisplayRectangle.Location; }

        static int ChildHeight(Control c, int width)
        {
            var m = c as IMeasured;
            return m != null ? m.HeightFor(width) : c.Height;
        }

        public int Measure(int width)
        {
            int y = Padding.Top, n = 0;
            int inner = width - Padding.Horizontal;
            foreach (Control c in Controls)
            {
                if (!c.Visible) continue;
                y += ChildHeight(c, inner) + Gap;
                n++;
            }
            return (n > 0 ? y - Gap : y) + Padding.Bottom;
        }

        // Карточка стала выше или ниже: сначала окно пересчитывает место и прокрутку, потом карточки встают по местам
        public void Relayout()
        {
            if (Parent != null) Parent.PerformLayout();
            PerformLayout();
        }

        // Сдвиг всей страницы по вертикали: при переходе между разделами страница плавно встаёт на место (см. PlaySlideIn)
        public int SlideOffset;
        System.Windows.Forms.Timer slideTimer;

        public void PlaySlideIn(int fromPx, int ms)
        {
            StopSlide();
            if (!Motion.On) { PerformLayout(); return; }   // в Windows выключены «Эффекты анимации» — сразу на месте
            SlideOffset = fromPx;
            PerformLayout();
            int started = Environment.TickCount;
            slideTimer = new System.Windows.Forms.Timer { Interval = 15 };
            slideTimer.Tick += delegate
            {
                double t = Math.Min(1.0, (Environment.TickCount - started) / (double)ms);
                double eased = 1 - Math.Pow(1 - t, 3);   // сначала быстро, к концу медленнее
                SlideOffset = t >= 1 ? 0 : (int)Math.Round(fromPx * (1 - eased));
                PerformLayout();
                if (t >= 1) StopSlide();
            };
            slideTimer.Start();
        }

        void StopSlide()
        {
            if (slideTimer == null) return;
            slideTimer.Stop();
            slideTimer.Dispose();
            slideTimer = null;
            SlideOffset = 0;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);   // без этого Windows не показывает полосу прокрутки на длинных страницах
            int y = Padding.Top + AutoScrollPosition.Y + SlideOffset;   // с учётом прокрутки — иначе при обновлении страница прыгает наверх
            int inner = ClientSize.Width - Padding.Horizontal;
            foreach (Control c in Controls)
            {
                if (!c.Visible) continue;
                int h = ChildHeight(c, inner);
                c.SetBounds(Padding.Left, y, inner, h);
                y += h + Gap;
            }
        }
    }

    // Плавное появление отдельного контрола: съезжает на своё место (вкладки в окнах, режимы CPU / GPU).
    // Сдвиг считается от текущего положения, поэтому если раскладка поменялась во время анимации — ничего не ломается.
    static class Slide
    {
        // Base — место, куда контрол стоит по раскладке; Last — куда мы его поставили в последний раз.
        // Если раскладка переставила контрол во время анимации (Top != Last), она становится новым Base.
        sealed class Run { public System.Windows.Forms.Timer Timer; public int Base, Last; }
        static readonly Dictionary<Control, Run> runs = new Dictionary<Control, Run>();

        public static void In(Control c, int fromPx, int ms)
        {
            if (c == null || c.IsDisposed) return;
            Run old;
            if (runs.TryGetValue(c, out old)) Finish(c, old);   // прерываем предыдущую анимацию этого контрола
            if (!Motion.On) return;
            var run = new Run { Base = c.Top };
            int started = Environment.TickCount;
            run.Last = run.Base + fromPx;
            c.Top = run.Last;
            run.Timer = new System.Windows.Forms.Timer { Interval = 15 };
            run.Timer.Tick += delegate
            {
                if (c.IsDisposed) { Finish(c, run); return; }
                if (c.Top != run.Last) run.Base = c.Top;   // раскладка сдвинула контрол — считаем это новым местом
                double t = Math.Min(1.0, (Environment.TickCount - started) / (double)ms);
                double eased = 1 - Math.Pow(1 - t, 3);   // сначала быстро, к концу медленнее
                int offset = t >= 1 ? 0 : (int)Math.Round(fromPx * (1 - eased));
                run.Last = run.Base + offset;
                c.Top = run.Last;
                if (t >= 1) Finish(c, run);
            };
            runs[c] = run;
            run.Timer.Start();
        }

        static void Finish(Control c, Run run)
        {
            run.Timer.Stop();
            run.Timer.Dispose();
            runs.Remove(c);
            if (!c.IsDisposed && c.Top == run.Last) c.Top = run.Base;   // если раскладка уже поставила его сама — не трогаем
        }
    }
}
