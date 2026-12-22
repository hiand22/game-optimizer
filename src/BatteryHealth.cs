using System;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Text;

namespace VrOptimizer
{
    // Справность аккумулятора ноутбука: сколько ёмкости осталось от заводской, как в батарейном отчёте Windows.
    // Данные из WMI (пространство root\WMI): заводская ёмкость — BatteryStaticData.DesignedCapacity, полная ёмкость
    // сейчас — BatteryFullChargedCapacity.FullChargedCapacity, циклы — BatteryCycleCount.CycleCount.
    // Единицы — мВт·ч (BATTERY_INFORMATION). Если драйвер ставит флаг BATTERY_CAPACITY_RELATIVE, единицы не заданы,
    // но проценты от заводской ёмкости всё равно верны, потому что обе величины в одних единицах.
    // Только чтение. На ПК без батареи этих классов нет: Get() возвращает null.
    static class BatteryHealth
    {
        public sealed class Info
        {
            public double Design;   // заводская ёмкость
            public double Full;     // полная ёмкость сейчас
            public long Cycles;     // циклы заряда; -1 — драйвер не сообщает
            public string Name;     // производитель и модель, может быть пустым
            public int Pct;         // справность, 0..100
        }

        static readonly object sync = new object();
        static Info cached;
        static bool haveCache;
        static bool reading;
        static int cachedTick;

        // Главный поток интерфейса WMI не ждёт: чтение идёт в фоне, не чаще раза в минуту.
        // Пока первое чтение не закончилось, Get() возвращает null, а Pending() — true.
        public static Info Get()
        {
            lock (sync)
            {
                bool stale = !haveCache || unchecked(Environment.TickCount - cachedTick) > 60000;
                if (stale && !reading)
                {
                    reading = true;
                    var t = new System.Threading.Thread(Refresh);
                    t.IsBackground = true;
                    t.Start();
                }
                return cached;
            }
        }

        public static bool Pending()
        {
            lock (sync) { return !haveCache; }
        }

        static void Refresh()
        {
            Info fresh = Read();
            lock (sync)
            {
                cached = fresh;
                cachedTick = Environment.TickCount;
                haveCache = true;
                reading = false;
            }
        }

        public static Info Read()
        {
            try
            {
                var statics = Util.Wmi(@"root\WMI", "SELECT * FROM BatteryStaticData");
                var fulls = Util.Wmi(@"root\WMI", "SELECT * FROM BatteryFullChargedCapacity");
                var cycles = Util.Wmi(@"root\WMI", "SELECT * FROM BatteryCycleCount");
                if (statics.Count == 0 || fulls.Count == 0) return null;

                // Батарея обычно одна; если их несколько, пара — та, у которой совпало имя экземпляра
                ManagementBaseObject st = statics[0], fu = fulls[0];
                foreach (var s in statics)
                {
                    object inst = Util.P(s, "InstanceName");
                    if (inst == null) continue;
                    var same = fulls.FirstOrDefault(f => object.Equals(Util.P(f, "InstanceName"), inst));
                    if (same != null) { st = s; fu = same; break; }
                }

                double design = Num(Util.P(st, "DesignedCapacity"));
                double full = Num(Util.P(fu, "FullChargedCapacity"));
                if (Compute(design, full) < 0) return null;

                // 0 у части драйверов означает «счётчика нет», а не ноль циклов, поэтому такой случай не показываем
                double cc = cycles.Count > 0 ? Num(Util.P(cycles[0], "CycleCount")) : 0;
                long cyc = cc > 0 ? (long)cc : -1;

                string name = (Text(Util.P(st, "ManufactureName")) + " " + Text(Util.P(st, "DeviceName"))).Trim();
                return Make(design, full, cyc, name);
            }
            catch { return null; }
        }

        // Собирает данные и сразу считает справность (нужно и для чтения из WMI, и для самопроверки)
        public static Info Make(double design, double full, long cycles, string name)
        {
            return new Info { Design = design, Full = full, Cycles = cycles, Name = name ?? "", Pct = Compute(design, full) };
        }

        // Справность в процентах от заводской ёмкости; -1 — посчитать нельзя
        public static int Compute(double design, double full)
        {
            if (design <= 0 || full <= 0) return -1;
            double p = Math.Round(full * 100.0 / design, MidpointRounding.AwayFromZero);
            return (int)Math.Min(100.0, p);   // полная ёмкость бывает чуть больше заводской: показываем 100 %
        }

        // Что это значит для владельца. Строки — ключи перевода (по-русски).
        public static string Advice(int pct)
        {
            if (pct >= 90) return "Батарея в отличном состоянии.";
            if (pct >= 80) return "Батарея в хорошем состоянии.";
            if (pct >= 60) return "Заметный износ: батарея держит заряд хуже, чем раньше. Если ноутбук почти всегда в розетке, лимит заряда 80 % (где он есть) продлит её жизнь.";
            return "Сильный износ: батарея держит заряд заметно меньше заводского. Работай от сети и подумай о замене батареи.";
        }

        // Текст строки «Справность аккумулятора» в разделе «Ноутбук»
        public static string Describe(Info i)
        {
            if (i == null || i.Pct < 0) return Lang.T("Данных о ёмкости нет: ноутбук не сообщает заводскую и полную ёмкость батареи.");
            var sb = new StringBuilder();
            sb.Append(Lang.F("{0} % от заводской ёмкости: сейчас полная ёмкость {1} из {2} мВт·ч.", i.Pct, Fmt(i.Full), Fmt(i.Design)));
            sb.Append(' ');
            sb.Append(i.Cycles > 0 ? Lang.F("Циклов заряда: {0}.", i.Cycles) : Lang.T("Циклов заряда драйвер не сообщает."));
            sb.Append(' ');
            sb.Append(Lang.T(Advice(i.Pct)));
            if (!string.IsNullOrEmpty(i.Name)) { sb.Append(' '); sb.Append(Lang.F("Батарея: {0}.", i.Name)); }
            return sb.ToString();
        }

        // Пробел вместо разделителя разрядов одинаковый в любом языке (его видно в самопроверке)
        static string Fmt(double mwh) { return ((long)Math.Round(mwh)).ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' '); }
        static double Num(object o) { if (o == null) return 0; try { return Convert.ToDouble(o, CultureInfo.InvariantCulture); } catch { return 0; } }
        static string Text(object o) { return o == null ? "" : Convert.ToString(o, CultureInfo.InvariantCulture).Trim(); }
    }
}
