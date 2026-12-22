using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Результаты действий показываем в отдельном окне, а не в строке «Результат».
    // Строки берутся из того же Log, что и раньше: текст не меняется, меняется только показ.

    // Одна строка результата: вид (ok, warn, bad, tip, dim, info) и текст
    class CheckLine
    {
        public readonly string Kind, Text;
        public CheckLine(string kind, string text) { Kind = kind; Text = text; }
    }

    // Раздел результата: заголовок и его строки
    class CheckSection
    {
        public string Title = "";
        public readonly List<CheckLine> Lines = new List<CheckLine>();
    }

    // Собирает строки вывода по разделам: заголовок (head) начинает новый раздел
    class ResultCollector
    {
        public readonly List<CheckSection> Sections = new List<CheckSection>();
        CheckSection current;

        public void Add(string text, string kind)
        {
            lock (Sections)
            {
                if (kind == "head")
                {
                    current = new CheckSection { Title = text ?? "" };
                    Sections.Add(current);
                    return;
                }
                if (current == null) { current = new CheckSection(); Sections.Add(current); }
                current.Lines.Add(new CheckLine(kind ?? "info", text ?? ""));
            }
        }

        public bool HasLines
        {
            get
            {
                lock (Sections)
                {
                    foreach (var s in Sections) if (s.Lines.Count > 0) return true;
                    return false;
                }
            }
        }
    }

    static class CheckReport
    {
        // Запускает проверку и собирает её строки по разделам
        public static List<CheckSection> Capture(Action run)
        {
            var c = new ResultCollector();
            var old = Log.Sink;
            Log.Sink = c.Add;
            try { run(); }
            finally { Log.Sink = old; }
            return c.Sections;
        }

        // Заголовок окна — первый раздел вывода: его убираем из карточек, чтобы не повторялся
        public static string TakeTitle(List<CheckSection> sections, string fallback)
        {
            if (sections.Count > 0 && !string.IsNullOrEmpty(sections[0].Title))
            {
                string t = sections[0].Title;
                sections[0].Title = "";
                return t;
            }
            return fallback;
        }

        // Цвета точек — как в окне вывода программы
        public static Color DotColor(string kind)
        {
            switch (kind)
            {
                case "ok": return Ui.Hex("#6CCB5F");
                case "warn": return Ui.Hex("#FCE100");
                case "bad": return Ui.Hex("#FF99A4");
                case "tip": return Theme.Accent;
                case "dim": return Theme.TextDim;
                default: return Theme.Text;
            }
        }

        // Полоса карточки — самый важный вид строк в разделе; у раздела только с советами — цвет акцента
        public static Color BarColor(CheckSection s)
        {
            bool bad = false, warn = false, ok = false;
            foreach (var l in s.Lines)
            {
                if (l.Kind == "bad") bad = true;
                else if (l.Kind == "warn") warn = true;
                else if (l.Kind == "ok") ok = true;
            }
            if (bad) return Ui.Hex("#FF99A4");
            if (warn) return Ui.Hex("#FCE100");
            if (ok) return Ui.Hex("#6CCB5F");
            return Theme.Accent;
        }

        // Цвет сводки: красный, если есть проблемы; жёлтый, если есть внимание; иначе зелёный
        public static string SummaryHex(int bad, int warn)
        {
            if (bad > 0) return "#FF99A4";
            if (warn > 0) return "#FCE100";
            return "#6CCB5F";
        }

        // Значки для копирования текста — те же, что в окне вывода программы
        public static string Prefix(string kind)
        {
            switch (kind)
            {
                case "ok": return "✔  ";
                case "warn": return "⚠  ";
                case "bad": return "✖  ";
                case "tip": return "→  ";
                default: return "";
            }
        }
    }

    // Карточка раздела: цветная полоса слева, заголовок и строки с цветными точками
    class CheckSectionCard : Control
    {
        static readonly StringFormat Wrap = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near, FormatFlags = StringFormatFlags.LineLimit };

        readonly CheckSection sec;
        readonly Color bar;
        readonly int[] lineH;
        readonly int titleH, textX, textW;
        public readonly int CardHeight;

        public CheckSectionCard(CheckSection section, int width)
        {
            sec = section;
            bar = CheckReport.BarColor(sec);
            Width = width;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            titleH = string.IsNullOrEmpty(sec.Title) ? 0 : Ui.Px(36);
            textX = Ui.Px(44);
            textW = width - textX - Ui.Px(22);
            int h = Ui.Px(10) + titleH;
            lineH = new int[sec.Lines.Count];
            for (int i = 0; i < lineH.Length; i++)
            {
                lineH[i] = Measure(Lang.T(sec.Lines[i].Text), Theme.Body, textW);
                h += lineH[i];
            }
            h += Ui.Px(12);
            CardHeight = h;
            Height = h;
        }

        // Высота текста — тем же путём, что и при рисовании (GDI+), чтобы карточка точно вмещала строки
        static int Measure(string text, Font font, int width)
        {
            if (string.IsNullOrEmpty(text)) return Ui.Px(22);
            using (var bmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(bmp))
            {
                SizeF sz = g.MeasureString(text, font, width, Wrap);
                return Math.Max(Ui.Px(22), (int)Math.Ceiling(sz.Height) + Ui.Px(6));
            }
        }

        static void Draw(Graphics g, string text, Font font, Color color, Rectangle r)
        {
            using (var brush = new SolidBrush(color)) g.DrawString(text, font, brush, r, Wrap);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Theme.Card)) g.FillRectangle(b, new Rectangle(0, 0, Width, Height));
            using (var b = new SolidBrush(bar)) g.FillRectangle(b, new Rectangle(0, 0, Ui.Px(5), Height));
            int y = Ui.Px(10);
            if (titleH > 0)
            {
                Draw(g, Lang.T(sec.Title), Theme.Semibold, Theme.Text, new Rectangle(Ui.Px(22), y, Width - Ui.Px(44), titleH));
                y += titleH;
            }
            int d = Ui.Px(9);
            for (int i = 0; i < sec.Lines.Count; i++)
            {
                var line = sec.Lines[i];
                using (var b = new SolidBrush(CheckReport.DotColor(line.Kind))) g.FillEllipse(b, Ui.Px(22), y + Ui.Px(5), d, d);
                Draw(g, Lang.T(line.Text), Theme.Body, line.Kind == "dim" ? Theme.TextDim : Theme.Text, new Rectangle(textX, y, textW, lineH[i]));
                y += lineH[i];
            }
        }
    }

    // Окно результата: сверху — заголовок, ниже — разделы карточками, внизу — сводка и кнопки
    class CheckReportWindow : Form
    {
        readonly List<CheckSection> sections;
        readonly Button copy;

        public CheckReportWindow(List<CheckSection> found, string title)
        {
            sections = found;
            AutoScaleMode = AutoScaleMode.None;
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            Load += delegate { Native.DarkTitle(Handle); };
            if (Theme.WindowOpacity < 1 && !Program.TestRun) Opacity = Theme.WindowOpacity;   // прозрачность — как у главного окна

            int bad = 0, warn = 0, ok = 0;
            foreach (var s in sections)
                foreach (var l in s.Lines)
                {
                    if (l.Kind == "bad") bad++;
                    else if (l.Kind == "warn") warn++;
                    else if (l.Kind == "ok") ok++;
                }
            int width = Ui.Px(780);

            // Заголовок окна — крупно, сверху
            var titleLbl = Ui.NewLabel(title, 16f, ColorTranslator.ToHtml(Theme.Text), true, Ui.Px(20), width - Ui.Px(40));
            titleLbl.Location = new Point(Ui.Px(20), Ui.Px(14));
            Controls.Add(titleLbl);

            // Разделы карточками
            int top = Ui.Px(58);
            int cardW = width - Ui.Px(60);
            var cards = new List<CheckSectionCard>();
            int total = Ui.Px(8);
            foreach (var s in sections)
            {
                var card = new CheckSectionCard(s, cardW);
                cards.Add(card);
                total += card.CardHeight + Ui.Px(10);
            }
            int listH = Math.Max(Ui.Px(120), Math.Min(total, Screen.PrimaryScreen.WorkingArea.Height - Ui.Px(300)));
            var list = new Panel();
            list.Location = new Point(Ui.Px(20), top);
            list.Size = new Size(width - Ui.Px(40), listH);
            list.AutoScroll = true;
            list.BackColor = Theme.Bg;
            Native.DarkControl(list);
            Controls.Add(list);
            int y = Ui.Px(4);
            foreach (var card in cards)
            {
                card.Location = new Point(0, y);
                list.Controls.Add(card);
                y += card.CardHeight + Ui.Px(10);
            }

            // Внизу: строка сводки, ниже — кнопки справа
            int formH = top + listH + Ui.Px(124);
            ClientSize = new Size(width, formH);
            if (bad + warn + ok > 0)
            {
                var summary = Ui.NewLabel(Lang.F("Проблем: {0}, внимания: {1}, в порядке: {2}.", bad, warn, ok), 10.5f, CheckReport.SummaryHex(bad, warn), true, Ui.Px(20), width - Ui.Px(40));
                summary.Location = new Point(Ui.Px(20), formH - Ui.Px(104));
                Controls.Add(summary);
            }

            int btnY = formH - Ui.Px(64);
            var close = Ui.NewButton(Lang.T("Закрыть"), "#4B5563", 160, 10.5f);
            close.Location = new Point(width - Ui.Px(20) - Ui.Px(160), btnY);
            close.DialogResult = DialogResult.Cancel;
            Controls.Add(close);
            CancelButton = close;

            copy = Ui.NewButton(Lang.T("Скопировать текст"), "#4B5563", 220, 10.5f);
            copy.Location = new Point(close.Left - Ui.Px(12) - Ui.Px(220), btnY);
            copy.Click += delegate
            {
                Clipboard.SetText(PlainText());
                copy.Text = Lang.T("Скопировано");
            };
            Controls.Add(copy);

            if (bad > 0)
            {
                // При ошибках — кнопка отчёта разработчику рядом с результатом
                var report = Ui.NewButton(Lang.T("Сообщить о проблеме"), "#4B5563", 220, 10.5f);
                report.Location = new Point(copy.Left - Ui.Px(12) - Ui.Px(220), btnY);
                report.Click += delegate { Report.ShowDialog(this, PlainText()); };
                Controls.Add(report);
            }
        }

        // Текст для копирования: заголовки разделов и строки со значками, как в окне вывода
        string PlainText()
        {
            var sb = new StringBuilder();
            foreach (var s in sections)
            {
                if (!string.IsNullOrEmpty(s.Title)) sb.AppendLine(Lang.T(s.Title));
                foreach (var l in s.Lines) sb.AppendLine(CheckReport.Prefix(l.Kind) + Lang.T(l.Text));
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }
    }
}
