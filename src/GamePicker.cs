using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Пункт окна с карточками: название, пояснение под ним, значок (настоящий или знак по умолчанию)
    class PickItem
    {
        public string Title, Sub, Symbol;   // Symbol — знак из Glyph, если настоящего значка нет
        public Image Icon;                  // настоящий значок (может быть null)
        public bool Checked;                // отмечен с самого начала

        public PickItem(string title, string sub, string symbol, bool isChecked)
        {
            Title = title ?? "";
            Sub = sub ?? "";
            Symbol = symbol ?? Glyph.Apps;
            Checked = isChecked;
        }
    }

    // Окна выбора в стиле списка «Твои игры»: на каждый пункт — карточка со значком, названием, пояснением
    // и отметкой справа. Кружок — когда выбирают одну игру, квадратик — когда можно отметить несколько.
    static class GamePicker
    {
        // Выбор одной игры. Возвращает номер выбранной игры в списке или -1, если «Отмена» или игру не выбрали
        public static int Show(IWin32Window owner, string title, string text, IList<GameInfo> games, string goText, string emptyText, int width)
        {
            Func<int> chosen;
            using (var dlg = Build(title, text, games, goText, emptyText, width, out chosen))
            {
                if (dlg.ShowDialog(owner) != DialogResult.OK) return -1;
                return chosen();
            }
        }

        // Выбор одного пункта с любым пояснением. Возвращает номер или -1
        public static int ShowOne(IWin32Window owner, string title, string text, IList<PickItem> items, string goText, string emptyText, int width)
        {
            Func<int> chosen;
            using (var dlg = BuildOne(title, text, items, goText, emptyText, width, out chosen))
                return dlg.ShowDialog(owner) == DialogResult.OK ? chosen() : -1;
        }

        public static Form BuildOne(string title, string text, IList<PickItem> items, string goText, string emptyText, int width, out Func<int> chosen)
        {
            Func<List<int>> all;
            var dlg = Make(title, text, items, goText, "accent", emptyText, width, false, false, out all);
            chosen = () => { var l = all(); return l.Count > 0 ? l[0] : -1; };
            return dlg;
        }

        // Выбор нескольких игр. Возвращает номера отмеченных или null при «Отмена»
        public static List<int> ShowMany(IWin32Window owner, string title, string text, IList<GameInfo> games, string goText, string emptyText, int width)
        {
            return ShowItems(owner, title, text, FromGames(games), goText, "accent", emptyText, width, false);
        }

        // Любые пункты с отметками (подготовка к игре, освободить память, вернуть, очистка кэша).
        // allowEmpty — главная кнопка работает и без отметок. Возвращает номера отмеченных или null при «Отмена»
        public static List<int> ShowItems(IWin32Window owner, string title, string text, IList<PickItem> items, string goText, string goColor, string emptyText, int width, bool allowEmpty)
        {
            Func<List<int>> chosen;
            using (var dlg = BuildItems(title, text, items, goText, goColor, emptyText, width, allowEmpty, out chosen))
            {
                if (dlg.ShowDialog(owner) != DialogResult.OK) return null;
                return chosen();
            }
        }

        // Само окно для одной игры. chosen — функция, которая отдаёт номер выбранной игры (-1, если не выбрано).
        // Отдельно от Show нужно для снимков экрана (--screenshots): окно можно показать без ожидания ответа.
        public static Form Build(string title, string text, IList<GameInfo> games, string goText, string emptyText, int width, out Func<int> chosen)
        {
            Func<List<int>> all;
            var dlg = Make(title, text, FromGames(games), goText, "accent", emptyText, width, false, false, out all);
            chosen = () => { var l = all(); return l.Count > 0 ? l[0] : -1; };
            return dlg;
        }

        // Окно с квадратиками для игр: chosen отдаёт номера отмеченных
        public static Form BuildMany(string title, string text, IList<GameInfo> games, string goText, string emptyText, int width, out Func<List<int>> chosen)
        {
            return Make(title, text, FromGames(games), goText, "accent", emptyText, width, true, false, out chosen);
        }

        // Окно с квадратиками для любых пунктов: chosen отдаёт номера отмеченных
        public static Form BuildItems(string title, string text, IList<PickItem> items, string goText, string goColor, string emptyText, int width, bool allowEmpty, out Func<List<int>> chosen)
        {
            return Make(title, text, items, goText, goColor, emptyText, width, true, allowEmpty, out chosen);
        }

        static List<PickItem> FromGames(IList<GameInfo> games)
        {
            var list = new List<PickItem>();
            foreach (var g in games)
            {
                Image icon = null;
                try { icon = Profiles.LoadIcon(g); } catch { icon = null; }
                list.Add(new PickItem(g.Name, g.Source + (g.IsVr ? " · VR" : ""), g.IsVr ? Glyph.View : Glyph.Game, false) { Icon = icon });
            }
            return list;
        }

        static Form Make(string title, string text, IList<PickItem> items, string goText, string goColor, string emptyText, int width,
                         bool multi, bool allowEmpty, out Func<List<int>> chosen)
        {
            title = Lang.T(title); text = Lang.T(text); goText = Lang.T(goText); emptyText = Lang.T(emptyText);
            var cards = new List<GameCard>();
            chosen = delegate
            {
                var r = new List<int>();
                for (int i = 0; i < cards.Count; i++) if (cards[i].Selected) r.Add(i);
                return r;
            };

            var dlg = new Form();
            dlg.Text = title;
            dlg.AutoScaleMode = AutoScaleMode.None;
            dlg.StartPosition = FormStartPosition.CenterParent;
            dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
            dlg.MaximizeBox = false;
            dlg.MinimizeBox = false;
            dlg.ShowInTaskbar = false;
            dlg.ShowIcon = false;
            dlg.Size = new Size(Ui.Px(width), Ui.Px(580));
            dlg.BackColor = Theme.Bg;
            dlg.ForeColor = Theme.Text;
            dlg.Font = Theme.Body;
            dlg.Load += delegate { Native.DarkTitle(dlg.Handle); };

            var layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 1;
            layout.RowCount = 3;
            layout.Padding = new Padding(Ui.Px(20));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dlg.Controls.Add(layout);

            var lbl = Ui.NewLabel(text, 10f, "#C5C5C5", false, 0, width - 60);
            lbl.Margin = new Padding(0, 0, 0, Ui.Px(12));
            layout.Controls.Add(lbl, 0, 0);

            // Список с прокруткой: карточки стоят друг под другом
            var list = new Panel();
            list.Dock = DockStyle.Fill;
            list.AutoScroll = true;
            list.BackColor = Theme.Bg;
            Native.DarkControl(list);
            layout.Controls.Add(list, 0, 1);

            // Главная кнопка включена, если что-то отмечено (или отметки не нужны вовсе)
            var go = Ui.NewButton(goText, goColor, 300, 10.5f);
            Action updateGo = delegate { go.Enabled = allowEmpty || cards.Any(c => c.Selected); };
            Action<int> choose = delegate (int idx)
            {
                for (int i = 0; i < cards.Count; i++) cards[i].Selected = i == idx;
                updateGo();
            };
            Action<int> toggle = delegate (int idx)
            {
                cards[idx].Selected = !cards[idx].Selected;
                updateGo();
            };

            if (items.Count == 0)
            {
                var empty = Ui.NewLabel(emptyText, 10f, "#9D9D9D", false, 0, width - 60);
                empty.Location = new Point(Ui.Px(8), Ui.Px(8));
                list.Controls.Add(empty);
            }
            for (int i = 0; i < items.Count; i++)
            {
                var card = new GameCard(items[i]) { Multi = multi, Selected = items[i].Checked };
                int index = i;   // своя копия номера для обработчика нажатия
                card.Clicked += delegate { if (multi) toggle(index); else choose(index); };
                cards.Add(card);
                list.Controls.Add(card);
            }
            updateGo();

            // Карточки заполняют ширину списка; высоту прокрутки задаём до расстановки, чтобы полоса не съела ширину
            Action relayout = delegate
            {
                int y = Ui.Px(2);
                foreach (var card in cards) y += GameCard.RowH + Ui.Px(8);
                list.AutoScrollMinSize = new Size(0, y + Ui.Px(2));
                int w = Math.Max(200, list.ClientSize.Width - Ui.Px(4));
                y = Ui.Px(2);
                foreach (var card in cards)
                {
                    card.SetBounds(Ui.Px(2), y, w, GameCard.RowH);
                    y += GameCard.RowH + Ui.Px(8);
                }
            };
            list.Resize += delegate { relayout(); };
            dlg.Shown += delegate { relayout(); };

            var row = new FlowLayoutPanel();
            row.FlowDirection = FlowDirection.RightToLeft;
            row.AutoSize = true;
            row.Dock = DockStyle.Fill;
            row.Margin = new Padding(0, Ui.Px(12), 0, 0);
            var cancel = Ui.NewButton("Отмена", "#4B5563", 120, 10.5f);
            cancel.Margin = new Padding(Ui.Px(8), 0, 0, 0);
            go.Margin = new Padding(0);
            cancel.DialogResult = DialogResult.Cancel;
            go.DialogResult = DialogResult.OK;
            row.Controls.Add(cancel);
            row.Controls.Add(go);
            layout.Controls.Add(row, 0, 2);
            dlg.AcceptButton = go;
            dlg.CancelButton = cancel;
            return dlg;
        }

        // Для снимков экрана и самопроверки: отметить пункт так же, как нажатие на его карточку
        public static void SelectForTest(Form dlg, int index)
        {
            var cards = new List<GameCard>();
            Collect(dlg, cards);
            if (index >= 0 && index < cards.Count) cards[index].Press();
        }

        // Для самопроверки: нажать клавишу на карточке (пробел отмечает, как мышь)
        public static void KeyForTest(Form dlg, int index, Keys key)
        {
            var cards = new List<GameCard>();
            Collect(dlg, cards);
            if (index >= 0 && index < cards.Count) cards[index].KeyForTest(key);
        }

        static void Collect(Control c, List<GameCard> acc)
        {
            foreach (Control k in c.Controls)
            {
                var gc = k as GameCard;
                if (gc != null) acc.Add(gc); else Collect(k, acc);
            }
        }
    }

    // Карточка одного пункта: значок (или знак по умолчанию), название, пояснение, отметка справа
    class GameCard : Control
    {
        public static int RowH { get { return Ui.Px(64); } }   // высота карточки, с учётом масштаба
        public event EventHandler Clicked;
        public bool Selected;
        public bool Multi;   // true — квадратик с галочкой (можно отметить несколько), false — кружок
        readonly string title, sub, symbol;
        readonly Image icon;
        bool hover;

        public GameCard(PickItem it)
        {
            title = Lang.T(it.Title);
            sub = Lang.T(it.Sub ?? "");
            symbol = it.Symbol;
            icon = it.Icon;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Bg;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            Press();
        }

        // Нажатие на карточку (мышью, клавишей или из снимков экрана)
        public void Press()
        {
            if (Clicked != null) Clicked(this, EventArgs.Empty);
        }

        // Пробел отмечает карточку — как мышь. Без клавиатуры список нельзя было пройти, только мышью
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space)
            {
                e.SuppressKeyPress = true;
                Press();
            }
        }

        // Для самопроверки: нажатие клавиши на этой карточке
        public void KeyForTest(Keys key)
        {
            OnKeyDown(new KeyEventArgs(key));
        }

        protected override void OnEnter(EventArgs e)
        {
            base.OnEnter(e);
            Invalidate();
        }

        protected override void OnLeave(EventArgs e)
        {
            base.OnLeave(e);
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hover = true;
            // Фокус нужен колёсику мыши (оно идёт в фокусный элемент), но фокус на частично видимой карточке
            // прокручивает список — из-за этого список прыгал под курсором. Поэтому берём фокус только у полностью видимой
            if (Parent != null && Parent.ClientRectangle.Contains(Bounds)) Focus();
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = false;
            Invalidate();
        }

        // Колёсико прокручивает список (как в остальных списках программы)
        protected override void OnMouseWheel(MouseEventArgs e)
        {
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

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            Color fill = hover ? Theme.Blend(Theme.Card, Color.White, 0.05f) : Theme.Card;
            var r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (var p = Theme.Round(r, Ui.Px(8)))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, p);
                if (Selected)
                    using (var pen = new Pen(Theme.AccentInk, 2f)) g.DrawPath(pen, p);
                else if (Focused)
                    using (var pen = new Pen(Theme.Text, 1f)) g.DrawPath(pen, p);   // рамка фокуса: видно, куда попадёт пробел
                else
                    using (var pen = new Pen(Theme.Stroke)) g.DrawPath(pen, p);
            }

            // значок: настоящий, а если его нет — знак по умолчанию (как в «Твоих играх»)
            int pad = Ui.Px(14), iconSize = Ui.Px(40);
            var iconRect = new Rectangle(pad, (Height - iconSize) / 2, iconSize, iconSize);
            if (icon != null) g.DrawImage(icon, iconRect);
            else TextRenderer.DrawText(g, symbol, Theme.Icons, iconRect, Theme.Text, fill, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            // текст: название сверху, пояснение под ним; без пояснения название стоит по центру. Справа — место под отметку
            int tx = iconRect.Right + Ui.Px(14);
            int tw = Math.Max(10, Width - Ui.Px(56) - tx);
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.Left | TextWrap.Flags;
            if (sub.Length == 0)
                TextRenderer.DrawText(g, title, Theme.Semibold, new Rectangle(tx, (Height - Ui.Px(22)) / 2, tw, Ui.Px(22)), Theme.Text, fill, flags);
            else
            {
                TextRenderer.DrawText(g, title, Theme.Semibold, new Rectangle(tx, Ui.Px(12), tw, Ui.Px(22)), Theme.Text, fill, flags);
                TextRenderer.DrawText(g, sub, Theme.Small, new Rectangle(tx, Ui.Px(34), tw, Ui.Px(18)), Theme.TextDim, fill, flags);
            }

            // отметка справа: в режиме одного пункта — кружок с точкой у выбранного, в режиме нескольких — квадратик с галочкой
            int d = Ui.Px(20);
            if (Multi)
            {
                var box = new RectangleF(Width - Ui.Px(20) - d + 0.5f, (Height - d) / 2 + 0.5f, d - 1f, d - 1f);
                using (var bp = Theme.Round(box, Ui.Px(4)))
                {
                    if (Selected)
                    {
                        using (var b = new SolidBrush(Theme.AccentInk)) g.FillPath(b, bp);
                        var pts = new[]
                        {
                            new PointF(box.X + box.Width * 0.24f, box.Y + box.Height * 0.52f),
                            new PointF(box.X + box.Width * 0.43f, box.Y + box.Height * 0.71f),
                            new PointF(box.X + box.Width * 0.76f, box.Y + box.Height * 0.31f)
                        };
                        using (var pen = new Pen(Theme.Bg, 2.2f)) g.DrawLines(pen, pts);
                    }
                    else
                    {
                        using (var pen = new Pen(Theme.TextDim, 2f)) g.DrawPath(pen, bp);
                    }
                }
            }
            else
            {
                var ring = new Rectangle(Width - Ui.Px(20) - d, (Height - d) / 2, d, d);
                using (var pen = new Pen(Selected ? Theme.AccentInk : Theme.TextDim, 2f)) g.DrawEllipse(pen, ring);
                if (Selected)
                {
                    var dot = new Rectangle(ring.X + ring.Width / 4, ring.Y + ring.Height / 4, ring.Width / 2, ring.Height / 2);
                    using (var b = new SolidBrush(Theme.AccentInk)) g.FillEllipse(b, dot);
                }
            }
        }
    }
}
