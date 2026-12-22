using System;
using System.Collections.Generic;
using System.Drawing;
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
            pic = new Model3DView { Mesh = Model3DFactory.Headset(""), Yaw = -0.2, Pitch = -0.2, Size = new Size(Ui.Px(176), Ui.Px(112)) };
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
                title.Text = hs.Name;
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

        public int HeightFor(int width)
        {
            int textBottom = Ui.Px(48) + InfoH(width) + Ui.Px(14) + buttons.Height + Ui.Px(18);
            return Math.Max(Ui.Px(144), textBottom);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            pic.Location = new Point(Ui.Px(18), Ui.Px(16));
            title.Location = new Point(X0, Ui.Px(14));
            info.Bounds = new Rectangle(X0, Ui.Px(48), InfoW(Width), InfoH(Width));
            buttons.Location = new Point(X0, info.Bottom + Ui.Px(14));
        }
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

        Model3DView vrScene;   // 3D-сцена: ПК и шлем рядом

        Control[] BuildVrRows()
        {
            hsCard = new HeadsetCard(Pair(Btn("Подобрать настройки", true, OnVrRecommend),
                                          Btn("Проверить VR", false, OnVrHealth),
                                          Btn("Подробнее", false, delegate { Busy(delegate { ClearOut(); VrInfo.Show(vrHs); }); }),
                                          Btn("Найти заново", false, RefreshVrPage)));
            svrSeg = new Segmented(SteamVrSettings.PresetNames);
            svrSeg.ItemClicked += delegate { OnSteamVrPreset(SteamVrSettings.Presets[svrSeg.Clicked]); };
            buttons.Add(svrSeg);
            svrRow = new SettingRow(Glyph.Settings, "Настройки SteamVR", "Читаю настройки SteamVR…", svrSeg);
            oxrBox = new NoWheelCombo { DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Control, ForeColor = Theme.Text, Font = Theme.Body, Width = Ui.Px(260) };
            Native.DarkControl(oxrBox, "DarkMode_CFD");
            oxrBox.SelectedIndexChanged += delegate { OnOpenXrChosen(); };
            oxrRow = new SettingRow(Glyph.Apps, "Через что запускаются VR-игры (OpenXR)",
                "Если игра не видит шлем или запускается не там — обычно дело в этом. SteamVR — для Steam Link и шлемов SteamVR, Meta Horizon Link — для Link и Air Link, Virtual Desktop — для его режима VDXR.", oxrBox);
            vrScene = new Model3DView { Mesh = Model3DFactory.VrScene(""), Fill = 0.62, Height = Ui.Px(230), Visible = ThreeD.On, Yaw = -0.4, Pitch = -0.18 };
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
            if (vrScene != null) { vrScene.Mesh = Model3DFactory.VrScene(hs != null && hs.Found ? hs.Family : ""); vrScene.Invalidate(); }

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
            VrState st = null;
            Busy(delegate { st = VrHealth.Collect(); });
            if (st == null) return;
            using (var w = new VrHealthWindow(VrHealth.Evaluate(st))) w.ShowDialog(this);
        }

        // Проверка VR из «Запуск VR»: результат — в отдельном окне (его можно сфотографировать или скопировать)
        void OnVrCheckReport()
        {
            List<CheckSection> found = null;
            Busy(delegate { ClearOut(); found = CheckReport.Capture(Checks.RunVr); });
            if (found != null) using (var w = new CheckReportWindow(found, Lang.T("Проверка VR"))) w.ShowDialog(this);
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
