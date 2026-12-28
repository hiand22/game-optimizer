using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Карточка «Твой шлем»: рисунок, характеристики, подключение и кнопки
    class HeadsetCard : Card, IMeasured
    {
        readonly Model3DView pic;   // шлем в 3D: тащи мышкой, чтобы повернуть
        readonly Label title;
        readonly TextLabel info;
        readonly Control buttons;
        string family = "";
        bool found;

        public HeadsetCard(Control buttons)
        {
            this.buttons = buttons;
            pic = new Model3DView { Mesh = Model3DFactory.Headset(""), Yaw = -0.35, Pitch = 0.18, Entrance = 0.6, Size = new Size(Ui.Px(176), Ui.Px(112)) };
            title = new Label { Font = new Font(Theme.FontSemi, 13.5f), ForeColor = Theme.Text, BackColor = Theme.Card, AutoSize = true };
            info = new TextLabel { Font = Theme.Body, ForeColor = Theme.TextSecondary, BackColor = Theme.Card, AutoSize = false };
            Controls.Add(pic); Controls.Add(title); Controls.Add(info); Controls.Add(buttons);
            buttons.BackColor = Theme.Card;
            SetData(null);
        }

        int X0 { get { return Ui.Px(212); } }
        int InfoW(int width) { return Math.Max(Ui.Px(160), width - X0 - Ui.Px(18)); }
        int InfoH(int width) { return TextWrap.Measure(TextWrap.Wrap(Lang.T(info.Text), info.Font, InfoW(width)), info.Font).Height; }

        public void SetData(Headset hs)
        {
            found = hs != null && hs.Found;
            if (found)
            {
                title.Text = Lang.T(hs.Name);   // «VR-шлем», если модель не узнали
                var lines = new List<string>();
                if (hs.ResW > 0) lines.Add(Lang.F("Экран: {0}×{1} на каждый глаз", hs.ResW, hs.ResH) + " · " + Lang.T(hs.RatesText));
                if (hs.Connection.Length > 0) lines.Add(Lang.T("Подключение:") + " " + Lang.T(hs.Connection) + (double.IsNaN(hs.HzNow) ? "" : " · " + Lang.F("в последний раз {0} Гц", Math.Round(hs.HzNow))));
                if (hs.BatteryL >= 0 || hs.BatteryR >= 0)
                    lines.Add(Lang.F("Контроллеры: {0}% и {1}% заряда", hs.BatteryL >= 0 ? hs.BatteryL.ToString() : "—", hs.BatteryR >= 0 ? hs.BatteryR.ToString() : "—"));
                if (hs.Seen > DateTime.MinValue) lines.Add(Lang.F("Последний раз: {0}", hs.Seen.ToString("dd.MM HH:mm")) + " · " + string.Join(", ", hs.Sources));
                info.Text = string.Join("\n", lines);
                family = hs.Family;
            }
            else
            {
                title.Text = Lang.T(hs == null ? "Ищу шлем…" : "Шлем не найден");
                info.Text = Lang.T("Подключи шлем и запусти SteamVR или Meta Horizon Link — программа узнает модель, покажет её характеристики и подберёт настройки.");
                family = "";
            }
            var oldFlat = pic.Flat;
            pic.Flat = HeadsetArt.Draw(family, pic.Width, pic.Height, !found);   // плоская картинка — если 3D выключено
            if (oldFlat != null) oldFlat.Dispose();
            pic.Mesh = Model3DFactory.Headset(family);   // модель — по семейству найденного шлема
            PerformLayout();
            Invalidate(true);
        }

        // Кнопки в ряд; что не влезло по ширине (длинные немецкие подписи, узкое окно) — на следующую строку
        int ButtonsH(int width, bool place)
        {
            int x = 0, y = 0, right = 0, gap = Ui.Px(8), h = 0;
            foreach (Control c in buttons.Controls)
            {
                h = Math.Max(h, c.Height);
                if (x > 0 && x + c.Width > width) { x = 0; y += h + gap; }
                if (place) c.Location = new Point(x, y);
                right = Math.Max(right, x + c.Width);
                x += c.Width + gap;
            }
            if (place) buttons.Size = new Size(right, y + h);
            return y + h;
        }

        public int HeightFor(int width)
        {
            int textBottom = Ui.Px(48) + InfoH(width) + Ui.Px(14) + ButtonsH(InfoW(width), false) + Ui.Px(18);
            return Math.Max(Ui.Px(144), textBottom);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            pic.Location = new Point(Ui.Px(18), Ui.Px(16));
            title.Location = new Point(X0, Ui.Px(14));
            info.Bounds = new Rectangle(X0, Ui.Px(48), InfoW(Width), InfoH(Width));
            ButtonsH(InfoW(Width), true);
            buttons.Location = new Point(X0, info.Bottom + Ui.Px(14));
        }
    }

    // Карточка «ПК и шлем»: на подставке — этот компьютер (или ноутбук) и найденный шлем в 3D, по бокам — что это и как они соединены
    class VrSceneCard : Control, IMeasured
    {
        readonly Model3DView scene = new Model3DView { Yaw = -0.35, Pitch = 0.3, Entrance = 0.9, Visible = ThreeD.On };
        readonly Glow glow = new Glow();
        readonly Font big = new Font(Theme.FontTitle, 13.5f);
        string shown;                                                  // что стоит на подставке
        string[] pc = { "Компьютер", "", "" }, headset = { "Шлем", "", "" };   // подпись, название, подробность
        string linkIcon;

        public VrSceneCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            scene.Under = g => { var was = g.Save(); g.TranslateTransform(-scene.Left, -scene.Top); PaintBack(g); g.Restore(was); };
            Controls.Add(scene);
            SetHeadset(null);
        }

        protected override void Dispose(bool disposing) { if (disposing) { glow.Dispose(); big.Dispose(); } base.Dispose(disposing); }

        public void SetPc(PcSummary p)
        {
            if (p == null) return;
            pc = new[] { Laptop.IsLaptop ? "Ноутбук" : "Компьютер", p.Platform == "—" ? "" : p.Platform.Replace('_', ' '), p.Gpu == "—" ? "" : p.Gpu };
            Say();
        }

        // null — ещё ищу
        public void SetHeadset(Headset hs)
        {
            bool found = hs != null && hs.Found;
            string link = !found ? "none" : hs.WiFi ? "wifi" : hs.Connection.Contains("кабель") ? "cable" : "";
            headset = new[] { "Шлем", hs == null ? "Ищу шлем…" : found ? hs.Name : "Шлем не найден", found ? hs.Connection : "" };
            linkIcon = link == "wifi" ? Glyph.WiFi : link == "cable" ? Glyph.Cable : null;
            string now = (found ? hs.Family : "") + "/" + link;
            if (now != shown) { shown = now; if (ThreeD.On) scene.Mesh = Model3DFactory.VrScene(found ? hs.Family : "", link); }
            Say();
        }

        void Say()
        {
            AccessibleName = string.Join(", ", pc.Concat(headset).Where(x => x.Length > 0).Select(x => Lang.T(x)));
            Invalidate();
        }

        // Узкое окно: сцена сверху, подписи под ней двумя столбцами
        static bool Wide(int width) { return width >= Ui.Px(620); }
        int TextH { get { return Ui.Px(96); } }
        public int HeightFor(int width) { return !ThreeD.On ? TextH + Ui.Px(24) : Wide(width) ? Ui.Px(250) : Ui.Px(230) + TextH; }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int w = Wide(Width) ? Math.Min(Ui.Px(440), Width - Ui.Px(170) * 2) : Width - Ui.Px(24);
            scene.SetBounds((Width - w) / 2, Ui.Px(8), Math.Max(1, w), Math.Max(1, (Wide(Width) ? Height : Height - TextH) - Ui.Px(16)));
        }

        void PaintBack(Graphics g) { glow.Fill(g, ClientRectangle, 2.6f, 0.5f); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            PaintBack(g);
            var at = Sides();
            Block(g, pc, Laptop.IsLaptop ? Glyph.Laptop : Glyph2.Pc, null, at[0]);
            Block(g, headset, Glyph.View, linkIcon, at[1]);
        }

        // Место для подписей: по бокам от сцены или под ней
        Rectangle[] Sides()
        {
            int pad = Ui.Px(22), half = (Width - pad * 3) / 2;
            bool side = ThreeD.On && Wide(Width);
            int w = side ? scene.Left - pad - Ui.Px(4) : half, top = side || !ThreeD.On ? 0 : scene.Bottom, h = Height - top;
            return new[] { new Rectangle(pad, top, w, h), new Rectangle(side ? scene.Right + Ui.Px(4) : pad * 2 + half, top, w, h) };
        }

        // Значок, подпись, название и подробность — по центру высоты. g == null — только посчитать, сколько места они займут
        Rectangle Block(Graphics g, string[] text, string icon, string detailIcon, Rectangle r)
        {
            Color dim = Color.FromArgb(200, 210, 226);
            string name = TextWrap.Wrap(Lang.T(text[1]), big, r.Width), more = Lang.T(text[2]);
            int nh = name.Length > 0 ? TextWrap.Measure(name, big).Height : 0, dx = detailIcon != null ? Ui.Px(22) : 0;
            more = TextWrap.Wrap(more, Theme.Small, r.Width - dx);
            int mh = more.Length > 0 ? TextWrap.Measure(more, Theme.Small).Height : 0, chip = Ui.Px(34), gap = Ui.Px(6);
            bool tall = r.Height >= chip + gap * 3 + Theme.Small.Height + nh + mh;
            int all = (tall ? chip + gap * 2 : 0) + Theme.Small.Height + nh + (mh > 0 ? mh + gap : 0), y = r.Y + (r.Height - all) / 2;
            var place = new Rectangle(r.X, y, Math.Max(Math.Max(TextWrap.Measure(name, big).Width, dx + TextWrap.Measure(more, Theme.Small).Width), SensorLook.Width(Lang.T(text[0]), Theme.Small)), all);
            if (g == null) return place;
            if (tall)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(Color.FromArgb(34, 255, 255, 255))) g.FillEllipse(b, r.X, y, chip, chip);
                Draw.Glyph(g, icon, Theme.Icons, new Rectangle(r.X, y, chip, chip), Color.White, Color.Transparent);
                y += chip + gap * 2;
            }
            TextRenderer.DrawText(g, Lang.T(text[0]), Theme.Small, new Rectangle(r.X, y, r.Width, Theme.Small.Height), dim, SensorLook.Line);
            y += Theme.Small.Height;
            TextRenderer.DrawText(g, name, big, new Rectangle(r.X, y, r.Width + Ui.Px(4), nh), Color.White, TextWrap.Flags);
            y += nh + gap;
            if (detailIcon != null) Draw.Glyph(g, detailIcon, Theme.IconsSmall, new Rectangle(r.X, y, Ui.Px(16), Theme.Small.Height), dim, Color.Transparent);
            TextRenderer.DrawText(g, more, Theme.Small, new Rectangle(r.X + dx, y, r.Width - dx + Ui.Px(4), mh), dim, TextWrap.Flags);
            return place;
        }

        // ---------- для проверки
        internal Model3DView SceneForTest { get { return scene; } }
        internal string ShownForTest { get { return shown; } }
        internal Rectangle[] TextsForTest() { var at = Sides(); return new[] { Block(null, pc, "", null, at[0]), Block(null, headset, "", linkIcon, at[1]) }; }
    }

    // Раздел «VR»
    partial class MainForm
    {
        HeadsetCard hsCard;
        SettingRow svrRow, oxrRow;
        Segmented svrSeg;
        NoWheelCombo oxrBox;
        List<OpenXr.Runtime> oxrList = new List<OpenXr.Runtime>();
        bool oxrFilling, vrDetecting;
        Headset vrHs;
        double vrR = 1.0;

        VrSceneCard vrScene;   // 3D-сцена: ПК и шлем рядом

        Control[] BuildVrRows()
        {
            hsCard = new HeadsetCard(Pair(Btn("Подобрать настройки", true, OnVrRecommend),
                                          Btn("Проверить VR", false, OnVrHealth),
                                          Btn("Подробнее", false, delegate { Busy(delegate { ClearOut(); VrInfo.Show(vrHs); }); }),
                                          Btn("Найти заново", false, RefreshVrPage)));
            svrSeg = new Segmented(SteamVrSettings.PresetNames);
            svrSeg.ItemClicked += delegate { OnSteamVrPreset(SteamVrSettings.Presets[svrSeg.Clicked]); };
            buttons.Add(svrSeg);
            svrRow = new SettingRow(Glyph.Settings, "Настройки SteamVR", "Читаю настройки SteamVR…", svrSeg) { Below = true };
            oxrBox = new NoWheelCombo { DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Control, ForeColor = Theme.Text, Font = Theme.Body, Width = Ui.Px(260) };
            Native.DarkControl(oxrBox, "DarkMode_CFD");
            oxrBox.SelectedIndexChanged += delegate { OnOpenXrChosen(); };
            oxrRow = new SettingRow(Glyph.Apps, "Через что запускаются VR-игры (OpenXR)",
                "Если игра не видит шлем или запускается не там — обычно дело в этом. SteamVR — для Steam Link и шлемов SteamVR, Meta Horizon Link — для Link и Air Link, Virtual Desktop — для его режима VDXR.", oxrBox) { Below = true };
            vrScene = new VrSceneCard();
            vrScene.SetPc(pcInfo);
            return new Control[] { new SectionLabel("ПК и шлем"), vrScene, new SectionLabel("Шлем и SteamVR"), hsCard, svrRow, oxrRow };
        }

        // Шлем и настройки — в фоне (файлы SteamVR и Meta, список USB-устройств)
        void RefreshVrPage()
        {
            if (vrDetecting || hsCard == null) return;
            vrDetecting = true;
            var t = new System.Threading.Thread(delegate ()
            {
                Headset hs = null; Dictionary<string, object> all = null; List<OpenXr.Runtime> rts = null; string active = null; PcTier tier = foundTier;
                try { hs = Headset.Detect(); } catch (Exception ex) { ErrorLog.Write("VR-шлем", ex); hs = new Headset(); }
                try { all = SteamVrSettings.Load(); } catch { }
                try { rts = OpenXr.Runtimes(); active = OpenXr.Active(); } catch { rts = new List<OpenXr.Runtime>(); }
                try { if (tier == null) tier = Profiles.GetTier(); } catch { }
                try { BeginInvoke(new Action(delegate { vrDetecting = false; VrReady(hs, all, rts, active, tier); })); }
                catch { vrDetecting = false; }
            });
            t.IsBackground = true;
            t.Start();
        }

        void VrReady(Headset hs, Dictionary<string, object> all, List<OpenXr.Runtime> rts, string active, PcTier tier)
        {
            vrHs = hs;
            if (tier != null) foundTier = tier;
            hsCard.SetData(hs);
            if (vrScene != null) vrScene.SetHeadset(hs);

            // SteamVR
            bool hasSvr = Vr.SteamVrDir() != null && all != null;
            vrR = SteamVrSettings.Recommended(all, tier != null ? tier.Level : 1);
            string rec = SteamVrSettings.RecommendedPreset(vrR);
            svrSeg.Enabled = hasSvr;
            svrSeg.Selected = -1;
            svrRow.Description = !hasSvr ? "SteamVR не найден (или ещё ни разу не запускался)."
                : Lang.T("Сейчас:") + " " + SteamVrSettings.Current(all) + ".\n" +
                  Lang.F("Рекомендую «{0}»: видеокарта тянет разрешение примерно до {1}%.", Lang.T(SteamVrSettings.PresetNames[Array.IndexOf(SteamVrSettings.Presets, rec)]), Math.Round(vrR * 100)) + " " +
                  Lang.T("«Плавность» — больше FPS, «Качество» — чётче картинка. Вернуть — «Настройки» → «Вернуть как было».");
            svrRow.Invalidate();

            // OpenXR
            oxrFilling = true;
            oxrList = rts ?? new List<OpenXr.Runtime>();
            oxrBox.Items.Clear();
            foreach (var r in oxrList) oxrBox.Items.Add(r.Name);
            int ai = oxrList.FindIndex(r => string.Equals(r.Path, active, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(active) || ai < 0) { oxrBox.Items.Add(Lang.T("— не выбрано —")); ai = oxrBox.Items.Count - 1; }
            oxrBox.SelectedIndex = ai;
            oxrBox.Enabled = Util.IsAdmin() && oxrList.Count > 0;
            oxrFilling = false;
            if (currentPage == "vr") content.PerformLayout();
        }

        void OnOpenXrChosen()
        {
            if (oxrFilling || oxrBox.SelectedIndex < 0 || oxrBox.SelectedIndex >= oxrList.Count) return;
            var r = oxrList[oxrBox.SelectedIndex];
            string cur = OpenXr.Active();
            if (string.Equals(cur, r.Path, StringComparison.OrdinalIgnoreCase)) return;
            if (!AskYesNo(Lang.F("VR-игры на OpenXR будут запускаться через «{0}».", r.Name) + "\n\n" +
                          Lang.T("То же самое меняют настройки OpenXR в самих SteamVR и Meta Horizon Link. Вернуть можно здесь же или в «Настройках» → «Вернуть как было».") + "\n\n" + Lang.T("Переключить?")))
            {
                RefreshVrPage();
                return;
            }
            string err = OpenXr.Set(r.Path);
            ClearOut();
            if (err != null) Log.Bad(err); else Log.Ok(Lang.F("OpenXR: теперь VR-игры запускаются через «{0}». Перезапусти игру, если она уже открыта.", r.Name));
            RefreshVrPage();
        }

        void OnSteamVrPreset(string preset)
        {
            var plan = SteamVrSettings.Plan(preset, vrHs, vrR);
            var lines = plan.Select(kv => SteamVrSettings.Describe(kv)).Where(x => x != null).Select(x => "•  " + Lang.T(x)).ToList();
            string name = Lang.T(SteamVrSettings.PresetNames[Array.IndexOf(SteamVrSettings.Presets, preset)]);
            if (!AskYesNo(Lang.F("Набор «{0}» для SteamVR:", name) + "\n\n" + string.Join("\n", lines) + "\n\n" +
                          Lang.T("SteamVR должен быть закрыт. Вернуть можно в «Настройках» → «Вернуть как было».") + "\n\n" + Lang.T("Применить?"))) return;
            string err = null;
            Busy(delegate { ClearOut(); err = SteamVrSettings.Apply(plan); });
            if (err != null) { ShowMsg(err); return; }
            Log.Ok(Lang.F("SteamVR: включён набор «{0}». Запусти SteamVR — настройки уже на месте.", name));
            foreach (var l in lines) Log.Dim(l);
            svrSeg.Selected = Array.IndexOf(SteamVrSettings.Presets, preset);
            RefreshVrPage();
        }

        // Проверка VR: читает состояние (ничего не меняет) и показывает вердикты с причинами и советами
        void OnVrHealth()
        {
            List<CheckSection> found = null;
            Busy(delegate { found = CheckReport.Capture(VrHealth.Run); });
            if (found != null) ShowCheckWindow(found, "Проверка VR", VrHealth.Run, "vr");
        }

        // Проверка VR из «Запуск VR»: результат — в отдельном окне (его можно сфотографировать или скопировать)
        void OnVrCheckReport()
        {
            List<CheckSection> found = null;
            Busy(delegate { ClearOut(); found = CheckReport.Capture(Checks.RunVr); });
            if (found != null) ShowCheckWindow(found, "Проверка VR", Checks.RunVr, "vr");
        }

        void OnVrRecommend()
        {
            Busy(delegate
            {
                ClearOut();
                var hs = vrHs ?? Headset.Detect();
                VrInfo.Recommend(hs, foundTier, vrR);
            });
            if (Vr.SteamVrDir() == null || SteamVrSettings.Load() == null) return;
            string rec = SteamVrSettings.RecommendedPreset(vrR);
            OnSteamVrPreset(rec);
        }
    }
}
