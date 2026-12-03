using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace VrOptimizer
{
    // «Главное» и «Мониторинг»: сводка о компьютере и живые плитки
    partial class MainForm
    {
        InfoGrid pcGrid;
        InfoCard icPlatform, icCpu, icGpu, icRam, icStorage, icWindows, icUptime, icTier;
        StatGrid homeStats, monStats;
        StatTile stApps, stProcs, stSvcs, stNet, stCpu, stGpu, stRam, stDisk;
        StatTile msUptime, msProcs, msSvcs, msNet;
        DrivesCard drivesCard;
        PcSummary pcInfo;
        bool pcReading, batTile;
        int procCount = -1, svcCount = -1;
        DateTime countsAt = DateTime.MinValue, drivesAt = DateTime.MinValue;
        List<PcLive.DriveRow> drives = new List<PcLive.DriveRow>();

        // Сводка для «Главного»: что за компьютер и что с ним сейчас
        Control[] BuildOverview()
        {
            pcGrid = new InfoGrid();
            icPlatform = pcGrid.Add(new InfoCard(Glyph2.Pc, "Компьютер"));
            icCpu = pcGrid.Add(new InfoCard(Glyph.Chip, "Процессор"));
            icGpu = pcGrid.Add(new InfoCard(Glyph.Display, "Видеокарта"));
            icRam = pcGrid.Add(new InfoCard(Glyph.Memory, "Память"));
            icStorage = pcGrid.Add(new InfoCard(Glyph2.Drive, "Накопители"));
            icWindows = pcGrid.Add(new InfoCard(Glyph2.Windows, "Windows"));
            icUptime = pcGrid.Add(new InfoCard(Glyph2.Clock, "Время работы"));
            var boostBtn = Btn("Ускорить", false, delegate { ShowPage("boost"); });
            boostBtn.Height = Ui.Px(30);
            boostBtn.FitWidth(70);
            icTier = pcGrid.Add(new InfoCard(Glyph.Speed, "Класс ПК", boostBtn));

            homeStats = new StatGrid();
            // на ноутбуке первая плитка — батарея (важнее, чем число программ)
            batTile = Laptop.IsLaptop && Laptop.HasBattery;
            stApps = homeStats.Add(batTile ? new StatTile(Glyph.Battery, "Батарея", delegate { ShowPage("laptop"); })
                                           : new StatTile(Glyph.Apps, "Программы", delegate { Util.OpenUrl("ms-settings:appsfeatures"); }));
            stProcs = homeStats.Add(new StatTile(Glyph.List, "Процессы", delegate { ShowPage("monitor"); }));
            stSvcs = homeStats.Add(new StatTile(Glyph2.Service, "Службы", delegate { ShowPage("memory"); }));
            stNet = homeStats.Add(new StatTile(Glyph.Network, "Интернет", delegate { ShowPage("monitor"); }));
            stCpu = homeStats.Add(new StatTile(Glyph.Chip, "Процессор", delegate { ShowPage("monitor"); }));
            stGpu = homeStats.Add(new StatTile(Glyph.Display, "Видеокарта", delegate { ShowPage("monitor"); }));
            stRam = homeStats.Add(new StatTile(Glyph.Memory, "Память", delegate { ShowPage("memory"); }));
            stDisk = homeStats.Add(new StatTile(Glyph2.Drive, "Системный диск", delegate { ShowPage("boost"); }));
            foreach (var t in homeStats.Tiles) buttons.Add(t);
            return new Control[] { pcGrid, homeStats };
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
            if (pcInfo == null || pcGrid == null) return;
            icPlatform.Set(pcInfo.Platform); icCpu.Set(pcInfo.Cpu); icGpu.Set(pcInfo.Gpu);
            icRam.Set(pcInfo.Ram); icStorage.Set(pcInfo.Storage); icWindows.Set(pcInfo.Windows);
            if (!batTile) stApps.Set(pcInfo.Apps >= 0 ? pcInfo.Apps.ToString() : "—", "установлено", Theme.Text);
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
            if (pcGrid == null) return;
            LoadPcSummary();
            var s = SysMonitor.Latest;
            var g = s.Gpu;
            RefreshCounts();
            icUptime.Set(PcLive.UptimeText);
            icTier.Set(foundTier != null ? foundTier.Name : "определяю…");
            if (batTile)
            {
                int pct = Laptop.BatteryPct;
                bool low = !Laptop.OnAc && pct >= 0 && pct < 20;
                stApps.Set(pct >= 0 ? pct + "%" : "—", Laptop.OnAc ? "от сети" : "от батареи", low ? Ui.Hex("#FCE100") : Theme.Text);
            }
            stProcs.Set(procCount >= 0 ? procCount.ToString() : "—", "", Theme.Text);
            stSvcs.Set(svcCount >= 0 ? svcCount.ToString() : "—", "работают", Theme.Text);
            string nc; string nv = NetValue(out nc);
            stNet.Set(nv, nc, Theme.Text);
            stCpu.Set(N0(s.CpuUsage, "%"), double.IsNaN(s.CpuMHz) ? "" : (s.CpuMHz / 1000).ToString("0.00") + " ГГц", Theme.Text);
            stGpu.Set(g.Ok ? N0(g.Util, "%") : "—", g.Ok && !double.IsNaN(g.Temp) ? N0(g.Temp, " °C") : "",
                g.Ok && !double.IsNaN(g.Temp) && g.Temp >= 85 ? Ui.Hex("#FCE100") : Theme.Text);
            stRam.Set(s.RamTotalGB > 0 ? N0(s.RamPct, "%") : "—", s.RamTotalGB > 0 ? N1(s.RamUsedGB, "") + " / " + N1(s.RamTotalGB, " ГБ") : "",
                s.RamPct >= 90 ? Ui.Hex("#FCE100") : Theme.Text);
            if ((DateTime.Now - drivesAt).TotalSeconds > 10) { drivesAt = DateTime.Now; try { drives = PcLive.Drives(); } catch { } }
            var sys = drives.FirstOrDefault(d => d.System);
            if (sys != null)
            {
                double pct = (sys.Total - sys.Free) * 100.0 / sys.Total;
                stDisk.Title = Lang.F("Диск {0}", sys.Name);
                stDisk.Set(pct.ToString("0") + "%", Lang.T(PcSummary.Bytes(sys.Total - sys.Free)) + " / " + Lang.T(PcSummary.Bytes(sys.Total)),
                    pct >= 95 ? Ui.Hex("#FF99A4") : pct >= 85 ? Ui.Hex("#FCE100") : Theme.Text);
            }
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
