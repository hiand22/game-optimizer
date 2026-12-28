using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VrOptimizer
{
    // «Что нового» из описания выпуска (его собирает release-notes.ps1): раздел на языке программы,
    // нет такого — английский, нет и его — русский «Что нового» (он есть во всех выпусках)
    static class ReleaseNotes
    {
        public static string Marker(string code)
        {
            return code == "en" ? "What's new" : code == "de" ? "Was ist neu" : code == "uk" ? "Що змінилося" : "нового";
        }

        public static List<string> Lines(string notes, string code)
        {
            foreach (var marker in new[] { Marker(code), "What's new", "нового" })
            {
                var res = Section(notes, marker);
                if (res.Count > 0) return res;
            }
            return new List<string>();
        }

        public static List<string> Section(string notes, string marker)
        {
            var res = new List<string>();
            bool inNew = false;
            foreach (var raw in (notes ?? "").Replace("\r", "").Split('\n'))
            {
                string t = raw.Trim();
                if (t.StartsWith("#")) { inNew = t.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0; continue; }
                if (t.StartsWith("SHA256")) break;
                if (t.StartsWith("<")) continue;   // <details>, <summary> — разметка свёрнутых блоков
                if (inNew && t.Length > 0) res.Add(t.TrimStart('-', '*', ' '));
            }
            return res;
        }

        // «Что нового» этой версии — вшито при сборке (build.ps1), показывается и без интернета
        public static List<string> Embedded(string code)
        {
            string t = code == "uk" ? BuildInfo.WhatsNewUk : code == "en" ? BuildInfo.WhatsNewEn : code == "de" ? BuildInfo.WhatsNewDe : BuildInfo.WhatsNew;
            if (string.IsNullOrEmpty(t) && code != "ru") t = BuildInfo.WhatsNewEn;
            if (string.IsNullOrEmpty(t)) t = BuildInfo.WhatsNew;
            return (t ?? "").Replace("\r", "").Split('\n').Select(x => x.Trim().TrimStart('-', '*', ' ')).Where(x => x.Length > 0).ToList();
        }
    }

    class NewsItem
    {
        public string Title, Meta, Badge;
        public Color BadgeColor = Theme.Accent;
        public List<string> Lines = new List<string>();
        public string Version;
    }

    // Обновления — список выпусков на GitHub; новости — файл docs/news.json в репозитории программы.
    // Только чтение текста: ничего не скачивается и не запускается.
    static class News
    {
        const int MaxBytes = 2 * 1024 * 1024;

        internal static string Get(string url)
        {
            Updater.EnableTls();
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "GameOptimizer-Updater";
            req.Accept = "application/vnd.github+json";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            using (var resp = req.GetResponse())
            using (var s = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                var buf = new byte[65536];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > MaxBytes) throw new InvalidDataException("ответ слишком большой");
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        static string Str(IDictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }

        static string Cut(string s, int max) { s = (s ?? "").Trim(); return s.Length > max ? s.Substring(0, max) + "…" : s; }

        public static string FormatDate(DateTime d) { return d.ToString(Lang.Code == "en" ? "yyyy-MM-dd" : "dd.MM.yyyy"); }

        // Выпуски с GitHub (без черновиков и предварительных), новые сверху
        public static List<NewsItem> Releases(out string error)
        {
            error = null;
            var list = new List<NewsItem>();
            if (!Updater.OnlineConfigured) { error = Lang.T("источник обновлений в интернете ещё не настроен"); return list; }
            try
            {
                var arr = new JavaScriptSerializer { MaxJsonLength = MaxBytes }.DeserializeObject(Get("https://api.github.com/repos/" + Updater.Repo + "/releases?per_page=15")) as object[];
                foreach (var o in arr ?? new object[0])
                {
                    var d = o as IDictionary<string, object>;
                    if (d == null || Str(d, "draft") == "True" || Str(d, "prerelease") == "True") continue;
                    string v = Str(d, "tag_name").TrimStart('v', 'V');
                    if (v.Length == 0) continue;
                    var it = new NewsItem { Version = v, Title = Lang.F("Версия {0}", v) };
                    DateTime at;
                    if (DateTime.TryParse(Str(d, "published_at"), null, System.Globalization.DateTimeStyles.RoundtripKind, out at)) it.Meta = FormatDate(at.ToLocalTime());
                    it.Lines = ReleaseNotes.Lines(Str(d, "body"), Lang.Code).Take(20).Select(x => Cut(x, 400)).ToList();
                    if (v == BuildInfo.Version) { it.Badge = Lang.T("у тебя сейчас"); it.BadgeColor = Theme.TextSecondary; }
                    else if (Updater.IsNewerThanCurrent(v)) it.Badge = Lang.T("новая");
                    list.Add(it);
                }
            }
            catch (Exception ex) { error = ex.Message; }
            return list;
        }

        // Новости: {"news":[{"date":"2026-12-04","title":{"ru":"…","en":"…"},"text":{"ru":"…"}}]}
        public static List<NewsItem> Posts(out string error)
        {
            error = null;
            var list = new List<NewsItem>();
            if (!Updater.OnlineConfigured) return list;
            try { list = ParsePosts(Get("https://raw.githubusercontent.com/" + Updater.Repo + "/main/docs/news.json")); }
            catch (Exception ex) { error = ex.Message; }
            return list;
        }

        public static List<NewsItem> ParsePosts(string json)
        {
            var list = new List<NewsItem>();
            {
                var root = new JavaScriptSerializer { MaxJsonLength = MaxBytes }.DeserializeObject(json) as IDictionary<string, object>;
                object arrObj;
                var arr = root != null && root.TryGetValue("news", out arrObj) ? arrObj as object[] : null;
                foreach (var o in (arr ?? new object[0]).Take(10))
                {
                    var d = o as IDictionary<string, object>;
                    if (d == null) continue;
                    string title = Cut(Pick(d, "title"), 200), text = Cut(Pick(d, "text"), 2000);
                    if (title.Length == 0 && text.Length == 0) continue;
                    var it = new NewsItem { Title = title };
                    DateTime at;
                    if (DateTime.TryParse(Str(d, "date"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out at)) it.Meta = FormatDate(at);
                    it.Lines = text.Replace("\r", "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                    list.Add(it);
                }
            }
            return list;
        }

        // Текст на языке программы, нет его — английский, затем русский
        static string Pick(IDictionary<string, object> d, string key)
        {
            object v;
            var m = d.TryGetValue(key, out v) ? v as IDictionary<string, object> : null;
            if (m == null) return v as string ?? "";
            foreach (var code in new[] { Lang.Code, "en", "ru" })
            {
                string s = Str(m, code);
                if (s.Length > 0) return s;
            }
            return "";
        }
    }

    // Подзаголовок между карточками
    class SectionLabel : Control, IMeasured
    {
        public SectionLabel(string text)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Text = text;
            BackColor = Theme.Bg;
        }
        public int HeightFor(int width) { return Ui.Px(38); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Bg);
            TextRenderer.DrawText(e.Graphics, Lang.T(Text), Theme.Semibold, new Rectangle(Ui.Px(2), 0, Width, Height - Ui.Px(4)), Theme.Text, Theme.Bg,
                TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.SingleLine);
        }
    }

    // Карточка: заголовок, справа значок «новая» / «у тебя сейчас», дата, пункты списком
    class NewsCard : Control, IMeasured
    {
        readonly NewsItem item;

        public NewsCard(NewsItem item)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            this.item = item;
            BackColor = Theme.Card;
        }

        int Pad { get { return Ui.Px(18); } }
        int TextW(int width) { return Math.Max(Ui.Px(100), width - Pad * 2 - Ui.Px(18)); }
        string Bullets(int width)
        {
            int tw = TextW(width);
            var sb = new StringBuilder();
            foreach (var l in item.Lines) sb.Append(TextWrap.Wrap(l, Theme.Body, tw)).Append('\n');
            return sb.ToString().TrimEnd('\n');
        }

        int BadgeW { get { return string.IsNullOrEmpty(item.Badge) ? 0 : TextRenderer.MeasureText(item.Badge, Theme.Small).Width + Ui.Px(18); } }

        public int HeightFor(int width)
        {
            int h = Pad + TextWrap.Measure(TextWrap.Wrap(item.Title ?? "", Theme.Semibold, width - Pad * 2 - BadgeW), Theme.Semibold).Height;
            if (!string.IsNullOrEmpty(item.Meta)) h += Ui.Px(2) + TextRenderer.MeasureText("0", Theme.Small).Height;
            if (item.Lines.Count > 0)
            {
                // каждый пункт меряем отдельно: перенос внутри пункта — с отступом под «•»
                int tw = TextW(width);
                h += Ui.Px(8);
                foreach (var l in item.Lines) h += TextWrap.Measure(TextWrap.Wrap(l, Theme.Body, tw), Theme.Body).Height + Ui.Px(4);
            }
            return h + Pad - Ui.Px(4);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.FillCard(g, this, Theme.Card, Ui.Px(6));
            int x = Pad, y = Pad, w = Width - Pad * 2;
            string title = TextWrap.Wrap(item.Title ?? "", Theme.Semibold, w - BadgeW);
            int th = TextWrap.Measure(title, Theme.Semibold).Height;
            TextWrap.Draw(g, title, Theme.Semibold, new Rectangle(x, y, w - BadgeW + Ui.Px(4), th), Theme.Text, Theme.Card);
            if (BadgeW > 0)
            {
                var r = new RectangleF(Width - Pad - BadgeW + Ui.Px(6), y, BadgeW - Ui.Px(6), Ui.Px(22));
                using (var p = Theme.Round(r, Ui.Px(11)))
                using (var b = new SolidBrush(item.BadgeColor)) { g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; g.FillPath(b, p); }
                TextRenderer.DrawText(g, item.Badge, Theme.Small, Rectangle.Round(r), Theme.AccentTextFor(item.BadgeColor), item.BadgeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
            y += th;
            if (!string.IsNullOrEmpty(item.Meta))
            {
                int mh = TextRenderer.MeasureText("0", Theme.Small).Height;
                TextRenderer.DrawText(g, item.Meta, Theme.Small, new Rectangle(x, y + Ui.Px(2), w, mh), Theme.TextDim, Theme.Card, TextFormatFlags.Left | TextFormatFlags.SingleLine);
                y += Ui.Px(2) + mh;
            }
            if (item.Lines.Count > 0)
            {
                y += Ui.Px(8);
                int tw = TextW(Width);
                foreach (var l in item.Lines)
                {
                    string wrapped = TextWrap.Wrap(l, Theme.Body, tw);
                    int lh = TextWrap.Measure(wrapped, Theme.Body).Height;
                    TextRenderer.DrawText(g, "•", Theme.Body, new Rectangle(x, y, Ui.Px(18), lh), Theme.AccentInk, Theme.Card, TextFormatFlags.Left);
                    TextWrap.Draw(g, wrapped, Theme.Body, new Rectangle(x + Ui.Px(18), y, tw + Ui.Px(4), lh), Theme.TextSecondary, Theme.Card);
                    y += lh + Ui.Px(4);
                }
            }
        }
    }

    // Вверху окна «Что нового»: какая версия стоит сейчас, есть ли новее — и кнопка «Обновить» рядом
    class CurrentCard : Control, IMeasured
    {
        readonly Label title, meta, status;
        readonly RoundButton update;
        static readonly Color GoodColor = ColorTranslator.FromHtml("#6CCB5F");

        public CurrentCard(string newerVersion, Action onUpdate)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            title = new Label { Text = Lang.F("Твоя версия {0}", BuildInfo.Version), Font = Theme.Semibold, ForeColor = Theme.Text, BackColor = Theme.Card, AutoSize = true };
            meta = new Label { Text = Lang.F("Сборка от {0}", Updater.BuildDate ?? "—"), Font = Theme.Small, ForeColor = Theme.TextDim, BackColor = Theme.Card, AutoSize = true };
            status = new Label { Font = Theme.Small, BackColor = Theme.Card, AutoSize = true };
            if (newerVersion != null)
            {
                status.Text = Lang.F("Доступна новая версия {0}", newerVersion);
                status.ForeColor = Theme.AccentInk;
                if (onUpdate != null)
                {
                    update = new RoundButton { Accent = true, Text = Lang.F("Обновить до {0}", newerVersion), Height = Ui.Px(34) };
                    update.FitWidth(150);
                    update.Click += delegate { onUpdate(); };
                }
            }
            else
            {
                status.Text = Lang.T("Новых версий пока не найдено");
                status.ForeColor = GoodColor;
            }
            Controls.Add(title);
            Controls.Add(meta);
            Controls.Add(status);
            if (update != null) Controls.Add(update);
        }

        int Pad { get { return Ui.Px(18); } }
        public int HeightFor(int width) { return Ui.Px(104); }

        void Arrange()
        {
            title.Location = new Point(Pad, Ui.Px(14));
            meta.Location = new Point(Pad, title.Bottom + Ui.Px(2));
            int reserve = update != null ? update.Width + Ui.Px(12) : 0;
            status.MaximumSize = new Size(Math.Max(Ui.Px(120), Width - Pad * 2 - reserve), 0);
            status.Location = new Point(Pad, meta.Bottom + Ui.Px(8));
            if (update != null) update.Location = new Point(Width - Pad - update.Width, (Height - update.Height) / 2);
        }

        protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); Arrange(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }
        protected override void OnPaint(PaintEventArgs e) { Theme.FillCard(e.Graphics, this, Theme.Card, Ui.Px(6)); }
    }

    // Окно «Что нового»: новости и все обновления подробно. Открывается из «Настроек» и само — после обновления.
    class NewsWindow : Form
    {
        readonly StackPanel stack;
        readonly string newer;
        readonly Action onUpdate;
        readonly CurrentCard current;
        public bool Loaded;   // список с GitHub загружен (или не получилось) — для снимков окна

        public NewsWindow(string newerVersion, Action onUpdate)
        {
            newer = newerVersion;
            this.onUpdate = onUpdate;
            Action updateAndClose = onUpdate == null ? null : new Action(delegate { Close(); onUpdate(); });
            current = new CurrentCard(newer, updateAndClose);
            Text = Lang.T("Что нового");
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false; ShowIcon = false;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            var wa = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min(Ui.Px(700), wa.Width - 40), Math.Min(Ui.Px(640), wa.Height - 60));
            MinimumSize = new Size(Math.Min(Ui.Px(520), wa.Width - 40), Math.Min(Ui.Px(400), wa.Height - 60));
            Opacity = Theme.WindowOpacity;
            Load += delegate { Native.DarkTitle(Handle); Native.PlainCaption(Handle); };

            var head = new Panel { Dock = DockStyle.Top, Height = Ui.Px(78), BackColor = Theme.Bg };
            head.Controls.Add(new Label { Text = Lang.T("Что нового"), Font = Theme.Title, ForeColor = Theme.Text, AutoSize = true, Location = new Point(Ui.Px(22), Ui.Px(12)), BackColor = Theme.Bg });
            head.Controls.Add(new Label { Text = Lang.T("Новости и все обновления программы"), Font = Theme.Small, ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(Ui.Px(24), Ui.Px(52)), BackColor = Theme.Bg });

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(64), BackColor = Theme.Bg };
            var close = new RoundButton { Accent = true, Text = "Закрыть", Height = Ui.Px(34) };
            close.FitWidth(110);
            close.Click += delegate { Close(); };
            var all = new RoundButton { Accent = false, Text = "Все выпуски на GitHub", Height = Ui.Px(34) };
            all.FitWidth(130);
            all.Click += delegate { Util.OpenUrl("https://github.com/" + Updater.Repo + "/releases"); };
            bottom.Controls.Add(close);
            bottom.Controls.Add(all);
            bottom.Layout += delegate
            {
                int y = Ui.Px(12), r = bottom.Width - Ui.Px(22);
                close.Location = new Point(r - close.Width, y);
                all.Location = new Point(Ui.Px(22), y);
            };
            CancelButton = close;

            stack = new StackPanel { Dock = DockStyle.Fill, Padding = new Padding(Ui.Px(22), 0, Ui.Px(22), Ui.Px(8)) };
            Native.DarkControl(stack);
            stack.Layout += delegate { stack.AutoScrollMinSize = new Size(0, stack.Measure(stack.ClientSize.Width)); };
            Controls.Add(stack);
            Controls.Add(bottom);
            Controls.Add(head);

            // сразу — то, что есть без интернета: «Что нового» этой версии
            Fill(null, null, null, null);
            Shown += delegate { Load2(); };
        }

        NewsItem Current()
        {
            return new NewsItem { Version = BuildInfo.Version, Title = Lang.F("Версия {0}", BuildInfo.Version), Meta = Updater.BuildDate,
                                  Badge = Lang.T("у тебя сейчас"), BadgeColor = Theme.TextSecondary, Lines = ReleaseNotes.Embedded(Lang.Code) };
        }

        void Fill(List<NewsItem> posts, List<NewsItem> rels, string relError, string loading)
        {
            stack.SuspendLayout();
            stack.Controls.Clear();
            stack.Controls.Add(current);
            if (posts != null && posts.Count > 0)
            {
                stack.Controls.Add(new SectionLabel("Новости"));
                foreach (var p in posts) stack.Controls.Add(new NewsCard(p));
            }
            stack.Controls.Add(new SectionLabel("Обновления"));
            var list = new List<NewsItem>(rels ?? new List<NewsItem>());
            // своя версия — всегда, с текстом из самой программы, если на GitHub его нет (или нет интернета)
            int mine = list.FindIndex(x => x.Version == BuildInfo.Version);
            if (mine < 0) { int at = list.FindIndex(x => !Updater.IsNewerThanCurrent(x.Version)); list.Insert(at < 0 ? list.Count : at, Current()); }
            else if (list[mine].Lines.Count == 0) list[mine].Lines = ReleaseNotes.Embedded(Lang.Code);
            foreach (var r in list) stack.Controls.Add(new NewsCard(r));
            if (loading != null) stack.Controls.Add(new SectionLabel(loading));
            if (relError != null)
                stack.Controls.Add(new NewsCard(new NewsItem { Title = Lang.T("Не получилось загрузить список обновлений"), Lines = { relError, Lang.T("Проверь интернет и открой окно ещё раз.") } }));
            stack.ResumeLayout();
            stack.PerformLayout();
        }

        void Load2()
        {
            Fill(null, null, null, Lang.T("Загружаю новости и обновления…"));
            var t = new Thread(delegate ()
            {
                string e1, e2;
                var posts = News.Posts(out e1);
                var rels = News.Releases(out e2);
                try { BeginInvoke(new Action(delegate { if (!IsDisposed) Fill(posts, rels, rels.Count == 0 ? e2 : null, null); Loaded = true; })); } catch { }
            });
            t.IsBackground = true;
            t.Start();
        }
    }

    // Длинный текст с прокруткой. Переносит строго по словам (TextLabel) — обычный TextBox режет русские слова посередине.
    class ScrollText : Panel
    {
        readonly TextLabel label;
        public ScrollText(string text, Font font, Color fore, Color back)
        {
            AutoScroll = true;
            BackColor = back;
            label = new TextLabel { Text = text, Font = font, ForeColor = fore, BackColor = back, AutoSize = true, Location = new Point(0, 0) };
            Controls.Add(label);
            Native.DarkControl(this);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            int w = ClientSize.Width - SystemInformation.VerticalScrollBarWidth - Ui.Px(6);   // место под полосу прокрутки — всегда
            // label == null: AutoScroll в конструкторе вызывает раскладку раньше, чем создана надпись
            if (label != null && w > 0 && label.MaximumSize.Width != w) label.MaximumSize = new Size(w, 0);
            base.OnLayout(e);
        }
    }

    // Окно с длинным текстом (политика конфиденциальности и т. п.): прокрутка и «Закрыть»
    class TextDialog : Form
    {
        public TextDialog(string title, string text, string linkText, string url)
        {
            Text = Lang.T(title);
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false; ShowIcon = false;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            var wa = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min(Ui.Px(640), wa.Width - 40), Math.Min(Ui.Px(560), wa.Height - 60));
            MinimumSize = new Size(Math.Min(Ui.Px(460), wa.Width - 40), Math.Min(Ui.Px(360), wa.Height - 60));
            Load += delegate { Native.DarkTitle(Handle); };

            var head = new Label { Text = Lang.T(title), Font = Theme.Title, ForeColor = Theme.Text, AutoSize = false, Dock = DockStyle.Top, Height = Ui.Px(62),
                                   Padding = new Padding(Ui.Px(20), Ui.Px(8), 0, 0), TextAlign = ContentAlignment.MiddleLeft, BackColor = Theme.Bg };
            var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(Ui.Px(16), Ui.Px(12), Ui.Px(6), Ui.Px(12)) };
            var holder = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Ui.Px(20), 0, Ui.Px(20), 0), BackColor = Theme.Bg };
            var box = new ScrollText(text.Replace("\r\n", "\n"), Theme.Body, Theme.TextSecondary, Theme.Card) { Dock = DockStyle.Fill };
            card.Controls.Add(box);
            holder.Controls.Add(card);

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(62), BackColor = Theme.Bg };
            var close = new RoundButton { Accent = true, Text = "Закрыть", Height = Ui.Px(34) };
            close.FitWidth(110);
            close.Click += delegate { Close(); };
            bottom.Controls.Add(close);
            RoundButton link = null;
            if (linkText != null && url != null)
            {
                link = new RoundButton { Accent = false, Text = linkText, Height = Ui.Px(34) };
                link.FitWidth(130);
                link.Click += delegate { Util.OpenUrl(url); };
                bottom.Controls.Add(link);
            }
            bottom.Layout += delegate
            {
                close.Location = new Point(bottom.Width - Ui.Px(20) - close.Width, Ui.Px(14));
                if (link != null) link.Location = new Point(Ui.Px(20), Ui.Px(14));
            };
            CancelButton = close;
            Controls.Add(holder);
            Controls.Add(bottom);
            Controls.Add(head);
            Shown += delegate { close.Focus(); };
        }

        public static void Show(IWin32Window owner, string title, string text, string linkText, string url)
        {
            using (var d = new TextDialog(title, text, linkText, url)) d.ShowDialog(owner);
        }
    }

    // Политика конфиденциальности: в установщике её нужно прочитать и отметить галочкой; в «Настройках» → «О программе»
    static class Privacy
    {
        // Поменялся смысл текста — поднять номер: установщик снова попросит прочитать и отметить
        // 2 — драйвер PawnIO и мод DLSS 5 скачиваются по выбору человека; что остаётся после удаления
        public const string Version = "2";

        public static readonly string[] Lines = {
            "Программа не собирает данные о тебе: нет аккаунтов, рекламы и сбора статистики (телеметрии).",
            "Сведения о компьютере (железо, температуры, список игр, VR-шлем) программа читает и использует только на этом компьютере. Никуда они не отправляются.",
            "В интернет программа ходит только на GitHub (github.com) — сайт, где она выложена: проверить, вышла ли новая версия, скачать её, показать новости и список игр с DLSS 5. Драйвер PawnIO и мод DLSS 5 она скачает оттуда же, но только если ты сам(а) это выберешь. Как любой сайт, GitHub видит адрес подключения (IP). Его правила — GitHub Privacy Statement.",
            "Настройки, копия прежних настроек для «Вернуть как было», отчёты после игр и журнал ошибок хранятся только на этом компьютере: в папке %LOCALAPPDATA%\\VR-Optimizer и в реестре (HKCU\\Software\\GameOptimizer).",
            "Отчёт разработчику уходит, только если ты сам(а) нажмёшь «Сообщить о проблеме». Перед отправкой программа показывает его целиком, имя пользователя и компьютера из него убраны. Отправляешь ты сам(а): через GitHub (сообщение увидят все) или файлом.",
            "Ссылки (GitHub, сайты драйверов AMD и PawnIO, параметры Windows) открываются, только когда ты на них нажимаешь.",
            "При удалении программа возвращает изменённые настройки и стирает свои данные: настройки, журнал ошибок, отчёты после игр и профили игр (отчёты и профили можно оставить). Записи датчиков и свои модели остаются, драйвер PawnIO удаляется отдельно. Если вернулось не всё, остаются копия прежних настроек и журнал ошибок.",
            "Вопросы — на GitHub, в разделе Issues."
        };

        // Значки к тем же абзацам в установщике: щит, компьютер, глобус, папка, отправка, ссылка, корзина, вопрос
        public static readonly string[] Icons = { "\uEA18", "\uE977", "\uE774", "\uE8B7", "\uE724", "\uE71B", "\uE74D", "\uE8BD" };

        public static string Text { get { return string.Join("\n\n", Lines.Select(l => Lang.T(l))); } }
        public static string PageUrl { get { return "https://github.com/" + Updater.Repo + "/blob/main/PRIVACY.md"; } }

        public static bool Accepted { get { return AppSettings.GetString("PrivacyAccepted") == Version; } }
        public static void Accept() { AppSettings.SetString("PrivacyAccepted", Version); }

        public static void Show(IWin32Window owner)
        {
            TextDialog.Show(owner, "Конфиденциальность", Text, Updater.OnlineConfigured ? "Открыть на GitHub" : null, Updater.OnlineConfigured ? PageUrl : null);
        }
    }
}
