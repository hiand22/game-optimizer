using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // «Главное»: «Твой компьютер» и режим работы. «Мониторинг»: живые плитки и диски.
    // Живые плитки на «Главном» не повторяем — они в «Мониторинге».
    partial class MainForm
    {
        PcCard pcCard;
        Model3DView pcModel;
        SettingRow homeModeRow;
        Segmented homeModeSeg;
        StatGrid monStats;
        StatTile msUptime, msProcs, msSvcs, msNet;
        DrivesCard drivesCard;
        PcSummary pcInfo;
        bool pcReading, batTile;
        int procCount = -1, svcCount = -1;
        DateTime countsAt = DateTime.MinValue, drivesAt = DateTime.MinValue;
        List<PcLive.DriveRow> drives = new List<PcLive.DriveRow>();

        // «Главное»: что за компьютер (одной карточкой) и переключатель режима работы
        Control[] BuildOverview()
        {
            pcCard = new PcCard("Твой компьютер");
            // справа от характеристик — системный блок или ноутбук в 3D: тащи мышкой, чтобы повернуть
            pcModel = new Model3DView { Mesh = Model3DFactory.Computer(), Visible = ThreeD.On, Yaw = Laptop.IsLaptop ? -0.45 : -0.9, Pitch = Laptop.IsLaptop ? 0.35 : 0.2, Entrance = 0.8 };
            pcCard.Side = pcModel;
            pcCard.Controls.Add(pcModel);
            foreach (var k in new[] { "Компьютер", "Процессор", "Видеокарта", "Память", "Накопители", "Windows", "Время работы", "Класс ПК" }) pcCard.Add(k);
            batTile = Laptop.IsLaptop && Laptop.HasBattery;
            if (batTile) pcCard.Add("Батарея");
            // три главных режима: у ПК — из «Разгона и охлаждения», у ноутбука — его собственные; «Вручную» — там же
            if (Laptop.IsLaptop) Laptop.Load();
            homeModeSeg = new Segmented(Laptop.IsLaptop ? Laptop.ModeNames : Tuning.ModeNames.Take(3).ToArray());
            homeModeSeg.ItemClicked += delegate
            {
                if (Laptop.IsLaptop) OnLaptopMode(homeModeSeg.Clicked); else OnModeClicked(homeModeSeg.Clicked);
                RefreshHomeMode();
            };
            buttons.Add(homeModeSeg);
            homeModeRow = new SettingRow(Glyph.Speed, "Режим работы", "", homeModeSeg);
            RefreshHomeMode();
            return new Control[] { pcCard, homeModeRow };
        }

        void RefreshHomeMode()
        {
            if (homeModeSeg == null) return;
            int i = Laptop.IsLaptop ? LaptopModeNow(false) : Array.IndexOf(Tuning.Modes, Tuning.Mode);
            homeModeSeg.Selected = i < 3 ? i : -1;
            string d = i == 3
                ? (Laptop.IsLaptop ? "Сейчас — свои настройки («Вручную» в «Ноутбуке»)." : "Сейчас — свои настройки («Вручную» в «Разгоне и охлаждении»).") + " Тихий — тише и холоднее, Турбо — больше FPS."
                : "Тихий — тише и холоднее, Баланс — как задумал производитель, Турбо — больше FPS в тяжёлых играх и VR.";
            if (homeModeRow.Description != d) { homeModeRow.Description = d; homeModeRow.Invalidate(); }
        }
        // Для «Мониторинга»: время работы, процессы, службы, интернет — и диски
        Control[] BuildMonitorExtras()
        {
            monStats = new StatGrid();
            msUptime = monStats.Add(new StatTile(Glyph2.Clock, "Время работы", null));
            msProcs = monStats.Add(new StatTile(Glyph.List, "Процессы", null));
            msSvcs = monStats.Add(new StatTile(Glyph2.Service, "Службы", null));
            msNet = monStats.Add(new StatTile(Glyph.Network, "Интернет", null));
            drivesCard = new DrivesCard();
            return new Control[] { monStats, drivesCard };
        }

        // Неизменное (модель, процессор, Windows, число программ) — один раз, в фоне
        void LoadPcSummary()
        {
            if (pcInfo != null || pcReading) return;
            pcReading = true;
            var t = new System.Threading.Thread(delegate ()
            {
                PcSummary p = null;
                try { p = PcSummary.Read(); } catch (Exception ex) { ErrorLog.Write("сводка о ПК", ex); p = new PcSummary(); }
                try { BeginInvoke(new Action(delegate { pcReading = false; pcInfo = p; ShowPcSummary(); })); } catch { pcReading = false; }
            });
            t.IsBackground = true;
            t.Priority = System.Threading.ThreadPriority.BelowNormal;
            t.Start();
        }

        void ShowPcSummary()
        {
            if (pcInfo == null || pcCard == null) return;
            pcCard.Set("Компьютер", pcInfo.Platform); pcCard.Set("Процессор", pcInfo.Cpu); pcCard.Set("Видеокарта", pcInfo.Gpu);
            pcCard.Set("Память", pcInfo.Ram); pcCard.Set("Накопители", pcInfo.Storage); pcCard.Set("Windows", pcInfo.Windows);
            if (vrScene != null) vrScene.SetPc(pcInfo);
        }

        // Процессы и службы считаем не чаще раза в 3 секунды
        void RefreshCounts()
        {
            if ((DateTime.Now - countsAt).TotalSeconds < 3) return;
            countsAt = DateTime.Now;
            try { procCount = PcLive.Processes(); } catch { }
            try { svcCount = PcLive.RunningServices(); } catch { }
        }

        string NetValue(out string corner)
        {
            var s = SysMonitor.Latest;
            corner = "↑ " + Lang.T(PcLive.Speed(s.NetUpMbit)) + "   ↓ " + Lang.T(PcLive.Speed(s.NetDownMbit));
            long rx, tx;
            try { return PcLive.NetTotals(out rx, out tx) ? PcSummary.Bytes(rx + tx) : "—"; }
            catch { return "—"; }   // Windows на миг не отдал сеть (смена адаптера, VPN) — не беда
        }

        // «Главное»: каждые 2 секунды. Ошибка одного датчика не должна выдавать окно ошибки каждые 2 секунды.
        bool overviewErrorLogged;
        void RefreshOverviewLive()
        {
            try { RefreshOverviewLiveCore(); }
            catch (Exception ex) { if (!overviewErrorLogged) { overviewErrorLogged = true; ErrorLog.Write("сводка «Главного»", ex); } }
        }

        void RefreshOverviewLiveCore()
        {
            if (pcCard == null) return;
            LoadPcSummary();
            pcCard.Set("Время работы", PcLive.UptimeText);
            pcCard.Set("Класс ПК", foundTier != null ? foundTier.Name : "определяю…");
            if (batTile)
            {
                int pct = Laptop.BatteryPct;
                pcCard.Set("Батарея", pct >= 0 ? pct + "% · " + (Laptop.OnAc ? "от сети" : "от батареи") : "—");
            }
            RefreshHomeMode();
        }
        // «Мониторинг»: каждую секунду
        void RefreshMonitorExtras()
        {
            try { RefreshMonitorExtrasCore(); }
            catch (Exception ex) { if (!overviewErrorLogged) { overviewErrorLogged = true; ErrorLog.Write("плитки «Мониторинга»", ex); } }
        }

        void RefreshMonitorExtrasCore()
        {
            if (monStats == null) return;
            RefreshCounts();
            msUptime.Set(PcLive.UptimeText, "", Theme.Text);
            msProcs.Set(procCount >= 0 ? procCount.ToString() : "—", "", Theme.Text);
            msSvcs.Set(svcCount >= 0 ? svcCount.ToString() : "—", "работают", Theme.Text);
            string nc; string nv = NetValue(out nc);
            msNet.Set(nv, nc, Theme.Text);
            if ((DateTime.Now - drivesAt).TotalSeconds > 10 || drivesCard.Rows.Count == 0)
            {
                drivesAt = DateTime.Now;
                try { drives = PcLive.Drives(); } catch { }
                drivesCard.Rows = drives;
                drivesCard.Invalidate();
            }
        }
    }
}
