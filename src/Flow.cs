using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Общее для окон установки, обновления и удаления в стиле Windows 11: страница, под ней полоса с кнопками, работа по шагам с галочками.

    // Чем закончилась работа: всё хорошо; сделано, но не всё; не получилось
    enum Outcome { Good, Partly, Failed }

    // Готовые куски рисунка
    static class Draw
    {
        // Цвета Windows 11 для опасного, успешного и для предупреждения (тёмная тема)
        public static readonly Color Red = Ui.Hex("#FF99A4"), RedBack = Ui.Hex("#442726"), Green = Ui.Hex("#6CCB5F"), GreenBack = Ui.Hex("#393D1B"),
                                     Yellow = Ui.Hex("#FCE100"), YellowBack = Ui.Hex("#433519");

        public static Color For(Outcome o) { return o == Outcome.Good ? Green : o == Outcome.Partly ? Yellow : Red; }

        // Кусок снимка r, сдвинутый на dx и dy и полупрозрачный: так части страницы появляются и уезжают
        public static void Faded(Graphics g, Bitmap src, Rectangle r, int dx, int dy, float alpha)
        {
            if (alpha <= 0) return;
            using (var ia = new ImageAttributes())
            {
                ia.SetColorMatrix(new ColorMatrix { Matrix33 = Math.Min(1, alpha) });
                g.DrawImage(src, new Rectangle(r.X + dx, r.Y + dy, r.Width, r.Height), r.X, r.Y, r.Width, r.Height, GraphicsUnit.Pixel, ia);
            }
        }

        public static void Box(Graphics g, RectangleF r, Color fill, float radius, Color? border = null)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = Theme.Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), radius))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, p);
                if (border.HasValue) using (var pen = new Pen(border.Value)) g.DrawPath(pen, p);
            }
        }

        public static void Card(Graphics g, RectangleF r) { Box(g, r, Theme.Card, Ui.Px(8), Theme.Stroke); }

        public static void Glyph(Graphics g, string glyph, Font font, Rectangle r, Color fg, Color bg)
        {
            TextRenderer.DrawText(g, glyph, font, r, fg, bg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        // Полоска с примечанием: значок и текст (уже разбитый на строки) на цветном фоне. seen — насколько она уже видна
        public static void Note(Graphics g, Rectangle r, string text, string glyph, Color color, Color fill, float seen = 1)
        {
            Color back = Theme.Blend(Theme.Bg, fill, seen);
            Box(g, r, back, Ui.Px(6));
            Glyph(g, glyph, Theme.IconsSmall, new Rectangle(r.X + Ui.Px(12), r.Y + Ui.Px(10), Ui.Px(24), Ui.Px(20)), Theme.Blend(back, color, seen), back);
            TextWrap.Draw(g, text, Theme.Small, new Rectangle(r.X + Ui.Px(46), r.Y + Ui.Px(12), r.Width, r.Height), Theme.Blend(back, Theme.Text, seen), back);
        }

        public static int NoteHeight(string text) { return TextWrap.Measure(text, Theme.Small).Height + Ui.Px(24); }

        // Причина приходит куском фразы («файл занят»), а в карточке она стоит сама по себе — с большой буквы
        public static string NoteText(string text, int width)
        {
            text = Lang.T(text);
            if (text.Length > 0) text = text.Substring(0, 1).ToUpper() + text.Substring(1);
            return TextWrap.Wrap(text, Theme.Small, width - Ui.Px(46 + 16));
        }

        // Итог: кружок вырастает чуть больше нужного и садится на место, потом на нём рисуется галочка, «!» или крестик
        public static void Result(Graphics g, RectangleF r, float v, Outcome o)
        {
            float t = Math.Min(1, v / 0.55f), u = t - 1, grow = 1 + 2.7f * u * u * u + 1.7f * u * u;
            float cut = r.Width / 2 * (1 - Math.Max(0, grow));
            var disc = RectangleF.Inflate(r, -cut, -cut);
            if (disc.Width <= 1) return;
            using (var b = new SolidBrush(For(o))) g.FillEllipse(b, disc);
            float draw = (v - 0.45f) / 0.55f;
            if (draw <= 0) return;
            Color ink = Ui.Hex("#1C1C1C");
            if (o == Outcome.Good) { Motion.DrawTick(g, disc, draw, ink, r.Width / 13f); return; }
            using (var pen = new Pen(ink, r.Width / 12f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                float x = r.X + r.Width / 2;
                if (o == Outcome.Failed)
                {
                    float y = r.Y + r.Height / 2, arm = r.Width * 0.17f, one = Math.Min(1, draw * 2) * 2 * arm, two = Math.Max(0, draw * 2 - 1) * 2 * arm;
                    g.DrawLine(pen, x - arm, y - arm, x - arm + one, y - arm + one);
                    if (two > 0) g.DrawLine(pen, x + arm, y - arm, x + arm - two, y - arm + two);
                    return;
                }
                float top = r.Y + r.Height * 0.27f;
                g.DrawLine(pen, x, top, x, top + r.Height * 0.27f * Math.Min(1, draw * 1.4f));
                if (draw > 0.7f) g.DrawLine(pen, x, r.Y + r.Height * 0.72f, x, r.Y + r.Height * 0.72f + 0.1f);
            }
        }
    }

    // Шаги работы в карточке: у текущего — кольцо, у готовых — галочка, у неудачного — знак
    class StepList
    {
        readonly string[] names;
        readonly Tween[] ticks;
        readonly bool[] failed;
        int step = -1;
        bool stopped;              // работа прервалась на текущем шаге: следующих не будет
        public string Status;      // подробность текущего шага, например «Скачиваю…»

        // done — столько первых шагов уже сделано: они сразу с галочками
        public StepList(string[] names, int done = 0)
        {
            this.names = names;
            ticks = names.Select((n, i) => new Tween(i < done ? 1 : 0)).ToArray();
            failed = new bool[names.Length];
            if (done > 0) step = done;
        }

        public int Count { get { return names.Length; } }
        public bool Running { get { return ticks.Any(t => t.Running); } }
        public int Height { get { return Ui.Px(38) * names.Length + Ui.Px(12); } }

        // i — какой шаг начался (число шагов — закончились все); -1 — текущий закончился с ошибкой, но работа идёт дальше
        public void Began(int i)
        {
            if (i < 0) { failed[Math.Max(0, step)] = true; return; }
            for (int k = 0; k < i; k++) if (ticks[k].Part >= 1 && ticks[k].Value < 1) ticks[k].To(1, 320);
            step = i;
            Status = null;
        }

        public void Stop()
        {
            if (step < 0 || step >= names.Length) return;
            failed[step] = stopped = true;
            Status = null;
            ticks[step].To(1, 320);
        }

        // ink — цвет кольца у текущего шага
        public void Paint(Graphics g, Rectangle card, Color ink)
        {
            int row = Ui.Px(38);
            Draw.Card(g, card);
            for (int i = 0; i < names.Length; i++)
            {
                int ry = card.Y + Ui.Px(6) + i * row;
                bool now = i == step && !stopped;
                var mark = new RectangleF(card.X + Ui.Px(16), ry + (row - Ui.Px(18)) / 2f, Ui.Px(18), Ui.Px(18));
                float tick = ticks[i].Value;
                if (now) Motion.DrawRing(g, mark, ink, Ui.Px(2));
                else if (i > step) using (var pen = new Pen(Theme.Blend(Theme.TextDim, Theme.Card, 0.45f), Ui.Px(1.5))) g.DrawEllipse(pen, RectangleF.Inflate(mark, -Ui.Px(2), -Ui.Px(2)));
                if (failed[i] && !now) Draw.Glyph(g, stopped ? "\uE711" : "\uE7BA", Theme.IconsSmall, new Rectangle(card.X + Ui.Px(12), ry, Ui.Px(26), row), Theme.Blend(Theme.Card, stopped ? Draw.Red : Draw.Yellow, tick), Theme.Card);
                else Motion.DrawTick(g, RectangleF.Inflate(mark, Ui.Px(2), Ui.Px(2)), tick, Draw.Green, Ui.Px(2));

                var text = new Rectangle(card.X + Ui.Px(48), ry, card.Width - Ui.Px(60), row);
                const TextFormatFlags line = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
                if (now && Status != null)
                {
                    string s = Lang.T(Status);
                    int w = TextWrap.Measure(s, Theme.Small).Width;
                    TextRenderer.DrawText(g, s, Theme.Small, new Rectangle(text.Right - w - Ui.Px(4), ry, w + Ui.Px(2), row), Theme.TextDim, Theme.Card, line);
                    text.Width -= w + Ui.Px(16);
                }
                TextRenderer.DrawText(g, Lang.T(names[i]), Theme.Body, text, i > step ? Theme.TextDim : Theme.Text, Theme.Card, line);
            }
        }
    }

    // Страница окна. Рисует себя целиком, поэтому её части могут плавно появляться и переезжать
    abstract class FlowView : Control
    {
        public event Action Woken;       // появилось движение — запустить таймер окна
        protected StepList steps;
        protected bool shown;            // до появления — пустой фон, чтобы готовая страница не мелькнула

        protected FlowView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Bg;
        }

        public abstract bool Moving { get; }

        // Цвет главной кнопки
        public virtual Color Accent { get { return Theme.Accent; } }

        // Раскладка по ширине (compact — для невысокого экрана); возвращает высоту страницы
        public abstract int Arrange(int width, bool compact);

        // Окно открылось: части страницы по очереди встают на свои места
        public abstract void Intro();

        // Очередной кадр. Если движение закончилось, вместо снимков — настоящая страница
        public abstract void Settle();

        public virtual void StepBegan(int i) { steps.Began(i); }
        public void StepStatus(string text) { steps.Status = text; }

        protected void Wake() { if (Woken != null) Woken(); }

        // Страница целиком в картинку вместе с переключателями и кнопками: её можно плавно показать или убрать всю сразу
        protected Bitmap Snapshot(Action<Graphics> draw, params Control[] with)
        {
            var bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(bmp)) { g.Clear(Theme.Bg); draw(g); }
            foreach (var c in with) c.DrawToBitmap(bmp, c.Bounds);
            return bmp;
        }
    }

    // Окно: страница, под ней полоса с двумя кнопками и местом для подсказки. Пока идёт работа, полосы нет и закрыть окно нельзя
    abstract class FlowForm : Form
    {
        // Шаг виден хотя бы StepMs: иначе галочки мелькают и не понять, что сделано. Итог — StayMs, если потом окно закрывается само. Проверка торопится
        public static int StepMs = 450, StayMs = 1200;

        protected readonly RoundButton ok, cancel;
        protected bool busy;
        readonly FlowView page;
        readonly Panel footer;
        readonly TextLabel hint;
        readonly Tween foot = new Tween(Ui.Px(72)), rise = new Tween(1);   // высота полосы; подсказка поднимается на место
        int hintTop;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15 };
        readonly Stopwatch stepTime = new Stopwatch();

        protected FlowForm(string title, FlowView page, int width)
        {
            this.page = page;
            Text = Lang.T(title);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = AppIcon.Load(0); } catch { }
            Load += delegate { Native.DarkTitle(Handle); Native.PlainCaption(Handle); };

            int w = Ui.Px(width), h = Ui.Px(72);
            Color strip = Theme.Blend(Theme.Bg, Color.Black, 0.14f);
            footer = new Panel { Dock = DockStyle.Bottom, Height = h, BackColor = strip };
            footer.Paint += delegate(object s, PaintEventArgs e) { using (var pen = new Pen(Theme.Blend(Theme.Bg, Color.Black, 0.45f))) e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0); };
            ok = new RoundButton { Accent = true, Fill = page.Accent, Height = Ui.Px(34), Top = (h - Ui.Px(34)) / 2 };
            cancel = new RoundButton { Accent = false, Fill = page.Accent, Height = Ui.Px(34), Top = (h - Ui.Px(34)) / 2 };
            hint = new TextLabel { Font = Theme.Small, ForeColor = Draw.Yellow, BackColor = strip, AutoSize = true, Left = Ui.Px(24), Visible = false };
            footer.Controls.Add(hint);
            footer.Controls.Add(ok);
            footer.Controls.Add(cancel);

            page.Dock = DockStyle.Fill;
            page.Woken += Wake;
            Controls.Add(page);
            Controls.Add(footer);
            int height = page.Arrange(w, false);
            // невысокий экран: строки без пояснений, чтобы кнопки не ушли за край
            if (height + h + SystemInformation.CaptionHeight + Ui.Px(20) > Screen.PrimaryScreen.WorkingArea.Height) height = page.Arrange(w, true);
            ClientSize = new Size(w, height + h);

            CancelButton = cancel;
            timer.Tick += delegate { Step(); };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            page.Intro();
            Wake();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy && e.CloseReason != CloseReason.WindowsShutDown) e.Cancel = true;   // работа уже идёт
            base.OnFormClosing(e);
        }

        // Кнопки справа: главная и вторая. Без главной её цвет достаётся второй
        protected void Buttons(string main, string second)
        {
            cancel.Text = second;
            cancel.Accent = main == null;
            cancel.FitWidth(150);
            cancel.Left = ClientSize.Width - Ui.Px(24) - cancel.Width;
            ok.Visible = main != null;
            if (main != null)
            {
                ok.Text = main;
                ok.FitWidth(150);
                ok.Left = cancel.Left - Ui.Px(8) - ok.Width;
            }
            ok.Enabled = cancel.Enabled = true;
            AcceptButton = main != null ? ok : cancel;
            hint.Visible = false;
            cancel.Invalidate();
        }

        // Подсказка слева от кнопок: почему сейчас нельзя или на что обратить внимание. null — убрать
        protected void Hint(string text)
        {
            hint.Visible = text != null;
            if (text == null) return;
            hint.Text = text;
            hint.MaximumSize = new Size((ok.Visible ? ok.Left : cancel.Left) - Ui.Px(24 + 16), 0);
            hintTop = (Ui.Px(72) - hint.GetPreferredSize(Size.Empty).Height) / 2;
            rise.To(0, 0);
            rise.To(1, 260);
            Wake();
        }

        // ---------- движение
        public bool Moving { get { return timer.Enabled; } }

        // Таймер работает, только пока что-то движется
        protected void Wake() { if (!timer.Enabled) timer.Start(); }

        void Step()
        {
            // Спрашиваем до работы, а не после: если движение закончится посреди шага, последний шаг сделает следующий тик.
            // Иначе таймер остановится раньше, чем на странице появятся переключатели
            bool moving = foot.Running || rise.Running || page.Moving;
            footer.Height = (int)Math.Round(foot.Value);
            hint.Top = hintTop + (int)Math.Round((1 - rise.Value) * Ui.Px(12));
            page.Settle();
            page.Invalidate();
            if (!moving) timer.Stop();
        }

        // ---------- работа
        // job делает её в своём потоке и сообщает, какой шаг начался (-1 — текущий закончился с ошибкой); done — снова в потоке окна
        protected void Work<T>(Func<Action<int>, T> job, Action<T> done)
        {
            BeginWork();
            stepTime.Restart();
            var t = new Thread(delegate ()
            {
                T result = job(StepBegan);
                WaitStep();
                Post(delegate { EndWork(); done(result); });
            });
            t.SetApartmentState(ApartmentState.STA);   // ярлыки и «Планировщик» — COM-объекты для одного потока
            t.Start();
        }

        protected void BeginWork()
        {
            busy = true;
            SlideButtons();
        }

        // Полоса с кнопками уезжает вниз
        protected void SlideButtons()
        {
            ok.Enabled = cancel.Enabled = false;
            foot.To(0, 260);
            Wake();
        }

        // Работа идёт, но её ещё можно остановить: на полосе остаётся одна кнопка
        protected void StopButton(string text)
        {
            Buttons(null, text);
            cancel.Accent = false;
            foot.To(Ui.Px(72), 0);
        }

        // Кнопки не нужны: окно закроется само
        protected void HideButtons() { foot.To(0, 0); footer.Height = 0; }

        // Полоса с кнопками возвращается; что на них — решает окно
        protected void EndWork()
        {
            busy = false;
            foot.To(Ui.Px(72), 300);
            Wake();
        }

        // Выполнить в потоке окна (если его ещё не закрыли)
        protected void Post(Action a) { try { BeginInvoke(a); } catch { } }

        void WaitStep()
        {
            int left = StepMs - (int)stepTime.ElapsedMilliseconds;
            if (left > 0) Thread.Sleep(left);
            stepTime.Restart();
        }

        void StepBegan(int i)
        {
            if (i > 0) WaitStep();
            Post(delegate { page.StepBegan(i); OnStep(i); Wake(); });
        }

        protected virtual void OnStep(int i) { }

        // ---------- для проверки вида
        // Показать появление ещё раз, без настоящего таймера. late — на сколько миллисекунд опоздал первый шаг. Возвращает, сколько было шагов
        public int Replay(int late)
        {
            page.Intro();
            Motion.FakeNow += late;
            int steps = 0;
            for (Wake(); timer.Enabled && steps < 5000; steps++) Step();
            return steps;
        }

        // Окно по кадрам: время выдуманное, имя кадра — миллисекунды; at — что происходит в этот момент
        protected void SaveFrames(string dir, int until, Action<int> at)
        {
            Directory.CreateDirectory(dir);
            Motion.On = true;
            Motion.FakeNow = 0;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-30000, -30000);
            ShowInTaskbar = false;
            Show();
            Application.DoEvents();   // событие «окно показано» запускает появление
            for (int t = 0; t <= until; t += 40)
            {
                timer.Stop();
                Motion.FakeNow = t;
                at(t);
                Snap(Path.Combine(dir, t.ToString("0000") + ".png"));
            }
            timer.Stop();
            busy = false;
            Close();
            Motion.FakeNow = -1;
        }

        void Snap(string file)
        {
            Step();
            using (var bmp = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppRgb))
            {
                page.DrawToBitmap(bmp, page.Bounds);
                if (footer.Height > 0) footer.DrawToBitmap(bmp, footer.Bounds);
                bmp.Save(file, ImageFormat.Png);
            }
        }
    }

    // Переключатель, который работает и с клавиатуры: Tab — выбрать, пробел — переключить
    class KeySwitch : ToggleSwitch
    {
        public KeySwitch()
        {
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.CheckButton;
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) { Checked = !Checked; e.Handled = true; }
            base.OnKeyDown(e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            DrawFocus(e.Graphics);
        }
        protected void DrawFocus(Graphics g)
        {
            if (!Focused || !ShowFocusCues) return;
            using (var p = Theme.Round(new RectangleF(1, 1, Width - 3, Height - 3), Ui.Px(5)))
            using (var pen = new Pen(Theme.Text, Ui.Px(1.5))) g.DrawPath(pen, p);
        }
    }
}
