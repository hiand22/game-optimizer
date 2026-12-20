using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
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
        public const string Laptop = "", Battery = "", Settings = "";
        public const string Chevron = "", Bug = "", Apps = "", Send = "";
        public const string Home = "", Speed = "", Game = "", Memory = "", Display = "",
                            History = "", Refresh = "", Copy = "", Power = "", Video = "", Shield = "",
                            View = "", Info = "", Help = "", Download = "",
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

    // Сетка плиток (3 в ряд, на узком окне — 2)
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

        int Cols(int width) { return width >= Ui.Px(620) ? 3 : 2; }

        public int HeightFor(int width)
        {
            int c = Cols(width), rows = (Tiles.Count + c - 1) / c;
            return rows == 0 ? 0 : rows * TileHeight + (rows - 1) * Gap;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            int c = Cols(Width);
            int w = (Width - (c - 1) * Gap) / c;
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
            int w = 0;
            foreach (var s in items) w = Math.Max(w, TextRenderer.MeasureText(Lang.T(s), Font).Width);
            Size = new Size((w + Ui.Px(26)) * items.Length + Ui.Px(8), Ui.Px(36));
        }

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

        public static string Wrap(string text, Font font, int width)
        {
            var lines = new List<string>();
            foreach (var para in (text ?? "").Replace("\r", "").Split('\n'))
            {
                string line = "";
                foreach (var w in para.Split(' '))
                {
                    string cand = line.Length == 0 ? w : line + " " + w;
                    if (line.Length > 0 && TextRenderer.MeasureText(cand, font, Inf, Flags | TextFormatFlags.SingleLine).Width > width)
                    {
                        lines.Add(line);
                        line = w;
                    }
                    else line = cand;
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

        public void FitWidth(int min)
        {
            Width = Math.Max(Ui.Px(min), TextRenderer.MeasureText(Lang.T(Text), Font).Width + Ui.Px(40));
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            Color bg, fg;
            if (!Enabled) { bg = Theme.Control; fg = Theme.TextDim; }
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
        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return on; }
            set
            {
                if (on == value) return;
                on = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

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
            using (var p = Theme.Round(tr, th / 2f))
            {
                if (on)
                {
                    using (var b = new SolidBrush(!Enabled ? Theme.TextDim : hover ? Theme.AccentHover : Theme.Accent)) g.FillPath(b, p);
                }
                else
                {
                    using (var b = new SolidBrush(hover && Enabled ? Theme.ControlHover : Theme.Control)) g.FillPath(b, p);
                    using (var pen = new Pen(Enabled ? Theme.TextSecondary : Theme.TextDim)) g.DrawPath(pen, p);
                }
            }
            float k = Ui.Px(on ? 14 : 12);
            float cx = on ? tr.Right - th / 2f : tr.Left + th / 2f;
            float cy = tr.Top + th / 2f;
            using (var b = new SolidBrush(on ? (Enabled ? Theme.AccentText : Color.Black) : (Enabled ? Theme.TextSecondary : Theme.TextDim)))
                g.FillEllipse(b, cx - k / 2, cy - k / 2, k, k);
        }
    }

    // Пункт бокового меню
    class NavItem : Control
    {
        public string Icon;
        bool selected, hover;

        public NavItem(string icon, string text)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Icon = icon;
            Text = text;
            Size = new Size(Ui.Px(248), Ui.Px(40));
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
                using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, p);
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
        public string Icon, Title, Description;
        public Control RightControl;
        public Image Picture;   // значок игры вместо значка-символа

        public SettingRow(string icon, string title, string description, Control right)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            Icon = icon;
            Title = title;
            Description = description;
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
            if (rightItems == null) return RightControl.Width;
            int w = 0;
            foreach (var c in rightItems.Where(x => x.Visible)) w += c.Width + Ui.Px(8);   // скрытые кнопки (например полоска проверки) место не занимают
            return Math.Max(0, w - Ui.Px(8));
        }

        // Раскладывает кнопки в ряды не шире maxWidth (apply = false — только посчитать). Возвращает высоту блока кнопок
        int WrapRight(int maxWidth, bool apply)
        {
            if (RightControl == null) return 0;
            if (rightItems == null) return RightControl.Height;
            int x = 0, y = 0, rowH = 0, w = 0;
            foreach (var c in rightItems.Where(ch => ch.Visible))
            {
                if (x > 0 && x + c.Width > maxWidth) { x = 0; y += rowH + Ui.Px(8); rowH = 0; }
                if (apply) c.Location = new Point(x, y);
                x += c.Width + Ui.Px(8);
                w = Math.Max(w, x - Ui.Px(8));
                rowH = Math.Max(rowH, c.Height);
            }
            if (apply) RightControl.Size = new Size(Math.Min(w, maxWidth), y + rowH);
            return y + rowH;
        }

        // Узкое окно: если справа не остаётся места под текст нормальной ширины, кнопки уходят под текст,
        // и при нехватке ширины переносятся на несколько рядов. Раньше текст сжимался в узкий столбик,
        // а кнопки налезали на него и вылезали за левый край карточки.
        bool Stacked(int width)
        {
            return RightControl != null && width - TextLeft - RightNaturalWidth() - Ui.Px(40) < Ui.Px(260);
        }

        int TextWidth(int width)
        {
            int reserved = RightControl == null || Stacked(width) ? Ui.Px(20) : RightNaturalWidth() + Ui.Px(40);
            return Math.Max(Ui.Px(120), width - TextLeft - reserved);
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
            return Math.Max(h, Ui.Px(68));
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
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
            int tw = TextWidth(Width);
            string title = TextWrap.Wrap(Lang.T(Title), Theme.Body, tw);
            string desc = string.IsNullOrEmpty(Description) ? "" : TextWrap.Wrap(Lang.T(Description), Theme.Small, tw);
            int th = TextWrap.Measure(title, Theme.Body).Height;
            int dh = desc.Length == 0 ? 0 : TextWrap.Measure(desc, Theme.Small).Height;
            int total = th + (dh > 0 ? Ui.Px(3) + dh : 0);
            // в обычном режиме текст по центру высоты; с кнопками под ним — прижат к верху
            int y = Stacked(Width) ? Ui.Px(14) : (Height - total) / 2;
            TextWrap.Draw(g, title, Theme.Body, new Rectangle(TextLeft, y, tw + Ui.Px(4), th), Theme.Text, Theme.Card);
            if (dh > 0)
                TextWrap.Draw(g, desc, Theme.Small, new Rectangle(TextLeft, y + th + Ui.Px(3), tw + Ui.Px(4), dh), Theme.TextDim, Theme.Card);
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

        // Сдвиг всей страницы по вертикали: при переходе между разделами страница плавно встаёт на место (см. PlaySlideIn)
        public int SlideOffset;
        System.Windows.Forms.Timer slideTimer;

        public void PlaySlideIn(int fromPx, int ms)
        {
            StopSlide();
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
