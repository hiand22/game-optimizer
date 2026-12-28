using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Таблица процессов как в диспетчере задач: сверху общая загрузка, по нажатию на столбец — сортировка
    class ProcessTable : Control, IMeasured
    {
        public List<ProcRow> Rows = new List<ProcRow>();
        public string Sort = "cpu";
        public double TotCpu = double.NaN, TotMem = double.NaN, TotDisk = double.NaN, TotGpu = double.NaN, RamTotalMB;
        public HashSet<int> GamePids = new HashSet<int>();
        public string Sub = "";
        public int MaxRows = 12;
        static readonly string[] Keys = { "name", "cpu", "mem", "disk", "gpu" };
        static readonly string[] Heads = { "Имя", "ЦП", "Память", "Диск", "Видеокарта" };
        readonly Rectangle[] heads = new Rectangle[5];

        public ProcessTable()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
        }

        int RowH { get { return Ui.Px(27); } }
        int HeadTop { get { return Ui.Px(72); } }
        int HeadH { get { return Ui.Px(46); } }

        public int HeightFor(int width) { return HeadTop + HeadH + Ui.Px(4) + Math.Max(1, Math.Min(MaxRows, Rows.Count)) * RowH + Ui.Px(14); }

        // Столбцы с цифрами: в узком окне уже, чтобы имени программы осталось хотя бы 170 точек
        internal static int NumW(int width) { return Math.Max(Ui.Px(78), Math.Min(Ui.Px(108), (width - Ui.Px(36) - Ui.Px(170)) / 4)); }

        List<ProcRow> Sorted()
        {
            IEnumerable<ProcRow> q;
            switch (Sort)
            {
                case "name": q = Rows.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase); break;
                case "mem": q = Rows.OrderByDescending(r => r.MemMB); break;
                case "disk": q = Rows.OrderByDescending(r => r.DiskMBs).ThenByDescending(r => r.Cpu); break;
                case "gpu": q = Rows.OrderByDescending(r => double.IsNaN(r.Gpu) ? -1 : r.Gpu).ThenByDescending(r => r.Cpu); break;
                default: q = Rows.OrderByDescending(r => r.Cpu).ThenByDescending(r => r.MemMB); break;
            }
            return q.Take(MaxRows).ToList();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            for (int i = 0; i < heads.Length; i++)
                if (heads[i].Contains(e.Location)) { Sort = Keys[i]; Invalidate(); }
            base.OnMouseClick(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = heads.Any(h => h.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        static string Pct(double v) { return double.IsNaN(v) ? "—" : Math.Round(v).ToString("0") + "%"; }
        static string Mem(double mb) { return mb >= 1024 ? (mb / 1024).ToString("0.00") + " ГБ" : mb.ToString("0.0") + " МБ"; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.FillCard(g, this, Theme.Card, Ui.Px(6));
            int pad = Ui.Px(18);
            TextRenderer.DrawText(g, Glyph.Apps, Theme.Icons, new Rectangle(pad - Ui.Px(2), Ui.Px(14), Ui.Px(28), Ui.Px(28)), Theme.Text, Theme.Card, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Lang.T("Процессы"), Theme.Semibold, new Point(pad + Ui.Px(34), Ui.Px(18)), Theme.TextSecondary, Theme.Card, TextWrap.Flags);
            TextRenderer.DrawText(g, Lang.T(Sub), Theme.Small, new Rectangle(pad, Ui.Px(46), Width - pad * 2, Ui.Px(18)), Theme.TextDim, Theme.Card, TextWrap.Flags | TextFormatFlags.EndEllipsis);

            int numW = NumW(Width), nameW = Width - pad * 2 - numW * 4;
            int[] xs = { pad, pad + nameW, pad + nameW + numW, pad + nameW + numW * 2, pad + nameW + numW * 3 };
            int[] ws = { nameW, numW, numW, numW, numW };
            string[] tots = { "", Pct(TotCpu), Pct(TotMem), Pct(TotDisk), Pct(TotGpu) };
            using (var big = new Font(Theme.FontSemi, 12f))
                for (int i = 0; i < 5; i++)
                {
                    heads[i] = new Rectangle(xs[i], HeadTop, ws[i], HeadH);
                    bool sel = Sort == Keys[i];
                    var align = i == 0 ? TextFormatFlags.Left : TextFormatFlags.Right;
                    int tx = xs[i] + Ui.Px(6), tw = ws[i] - Ui.Px(12);
                    if (tots[i].Length > 0)
                        TextRenderer.DrawText(g, tots[i], big, new Rectangle(tx, HeadTop, tw, Ui.Px(24)), Theme.Text, Theme.Card, align | TextWrap.Flags);
                    TextRenderer.DrawText(g, Lang.T(Heads[i]) + (sel ? (i == 0 ? "  ▲" : "  ▼") : ""), Theme.Small, new Rectangle(i == 0 ? tx : tx - Ui.Px(24), HeadTop + Ui.Px(25), i == 0 ? tw : tw + Ui.Px(24), Ui.Px(18)),
                        sel ? Theme.BrandAccent : Theme.TextDim, Theme.Card, align | TextWrap.Flags);
                }
            int y = HeadTop + HeadH + Ui.Px(2);
            using (var pen = new Pen(Color.FromArgb(40, 255, 255, 255))) g.DrawLine(pen, pad, y - 1, Width - pad, y - 1);
            y += Ui.Px(2);

            var rows = Sorted();
            if (rows.Count == 0)
                TextRenderer.DrawText(g, Lang.T("Собираю данные…"), Theme.Small, new Rectangle(pad + Ui.Px(6), y, Width - pad * 2, RowH), Theme.TextDim, Theme.Card, TextFormatFlags.VerticalCenter | TextWrap.Flags);
            foreach (var row in rows)
            {
                bool game = GamePids.Count > 0 && row.Pids.Any(GamePids.Contains);
                string name = row.Title + (row.Count > 1 ? "  (" + row.Count + ")" : "");
                TextRenderer.DrawText(g, name, Theme.Small, new Rectangle(xs[0] + Ui.Px(6), y, ws[0] - Ui.Px(12), RowH), game ? Theme.BrandAccent : Theme.Text, Theme.Card,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextWrap.Flags);
                Cell(g, xs[1], y, ws[1], row.Cpu / 50, row.Cpu < 0.05 ? "0%" : row.Cpu.ToString("0.0") + "%");
                Cell(g, xs[2], y, ws[2], RamTotalMB > 0 ? row.MemMB / RamTotalMB * 5 : 0, Mem(row.MemMB));
                Cell(g, xs[3], y, ws[3], row.DiskMBs / 50, row.DiskMBs < 0.05 ? "0 МБ/с" : row.DiskMBs.ToString("0.0") + " МБ/с");
                Cell(g, xs[4], y, ws[4], double.IsNaN(row.Gpu) ? 0 : row.Gpu / 60, double.IsNaN(row.Gpu) ? "—" : row.Gpu.ToString("0") + "%");
                y += RowH;
            }
        }

        // Ячейка с подсветкой: чем больше нагрузка, тем ярче (как в диспетчере задач)
        void Cell(Graphics g, int x, int y, int w, double heat, string text)
        {
            heat = Math.Max(0, Math.Min(1, heat));
            bool lit = heat > 0.01;
            Color bg = lit ? Theme.Blend(Theme.Card, Theme.BrandAccent, (float)(0.10 + 0.35 * heat)) : Theme.Card;
            var r = new Rectangle(x + Ui.Px(2), y + Ui.Px(1), w - Ui.Px(4), RowH - Ui.Px(2));
            if (lit) using (var b = new SolidBrush(bg)) g.FillRectangle(b, r);
            TextRenderer.DrawText(g, Lang.T(text), Theme.Small, new Rectangle(r.X + Ui.Px(4), r.Y, r.Width - Ui.Px(8), r.Height), Theme.Text, bg,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextWrap.Flags);
        }
    }
}
