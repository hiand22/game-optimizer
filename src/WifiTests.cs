using System;
using System.Collections.Generic;
using System.Linq;

namespace VrOptimizer
{
    // Самопроверка: диапазон Wi-Fi, живая проверка Wi-Fi и подсказка про температуру процессора. Настоящие настройки не трогает
    static class WifiTests
    {
        public static void Run(Action<bool, string> check)
        {
            Band(check);
            Route(check);
            Words(check);
            PcTests.Run(check);
        }

        // Ответ Windows о качестве связи: частоты линий, как их кладёт WLAN_REALTIME_CONNECTION_QUALITY
        static byte[] Quality(params int[] freqs)
        {
            var b = new byte[24 + 272 * freqs.Length];
            BitConverter.GetBytes(freqs.Length).CopyTo(b, 20);
            for (int i = 0; i < freqs.Length; i++) BitConverter.GetBytes(freqs[i]).CopyTo(b, 24 + 272 * i + 4);
            return b;
        }

        static void Band(Action<bool, string> check)
        {
            string mhz = WlanBand.RealtimeBand(Quality(5500)), khz = WlanBand.RealtimeBand(Quality(2437000)), six = WlanBand.RealtimeBand(Quality(6135));
            check(mhz == "5 ГГц" && khz == "2,4 ГГц" && six == "6 ГГц", "wifi: the band comes from the link itself, in MHz or kHz (" + mhz + ", " + khz + ", " + six + ")");

            string two = WlanBand.RealtimeBand(Quality(2437, 6135)), back = WlanBand.RealtimeBand(Quality(6135, 2437)), odd = WlanBand.RealtimeBand(Quality(5500, 0));
            check(two == "6 ГГц" && back == "6 ГГц" && odd == "5 ГГц", "wifi: Wi-Fi 7 with two links is judged by the faster one, in any order (" + two + ", " + back + ")");

            var cut = Quality(2437, 5500).Take(300).ToArray();   // обещаны две линии, а место есть только для одной
            var many = Quality(5500);
            BitConverter.GetBytes(int.MaxValue).CopyTo(many, 20);
            check(WlanBand.RealtimeBand(cut) == "2,4 ГГц" && WlanBand.RealtimeBand(many) == "5 ГГц" && WlanBand.RealtimeBand(new byte[10]) == null &&
                  WlanBand.RealtimeBand(null) == null && WlanBand.RealtimeBand(Quality()) == null && WlanBand.RealtimeBand(Quality(int.MinValue, -1, 7)) == null,
                  "wifi: a short or broken answer never crashes and gives no band");

            bool? on;
            string now = WlanBand.Connected(out on);
            check(now == null || on == true, "wifi: a band is reported only when Wi-Fi is connected (" + (now ?? "none") + ", " + (on.HasValue ? on.Value.ToString() : "unknown") + ")");
        }

        static WifiLive.Link L(int index, bool real, bool wifi, string gateway)
        {
            return new WifiLive.Link { Index = index, Real = real, Wifi = wifi, Cable = !wifi, Bps = 1e9, Gateway = gateway };
        }

        static void Route(Action<bool, string> check)
        {
            var vpn = L(5, false, false, "10.8.0.1");
            var cable = L(7, true, false, "192.168.1.1");
            var wifi = L(9, true, true, "192.168.1.1");
            Func<int, int, Func<string, int>> goes = (net, router) => a => a == "1.1.1.1" ? net : router;
            Func<WifiLive.Link[], Func<string, int>, WifiLive.Link> pick = (l, b) => WifiLive.Pick(l.ToList(), b);
            check(pick(new[] { vpn, wifi }, goes(5, 9)) == wifi && pick(new[] { vpn }, goes(5, 5)) == vpn && pick(new WifiLive.Link[0], goes(1, 1)) == null,
                  "wifi check: a VPN is not taken for the router");
            check(pick(new[] { cable, wifi }, goes(9, 9)) == wifi && pick(new[] { wifi, cable }, goes(7, 7)) == cable && pick(new[] { vpn, cable, wifi }, goes(5, 9)) == wifi &&
                  pick(new[] { cable, wifi }, goes(-1, -1)) == cable,
                  "wifi check: with both a cable and Wi-Fi the one Windows uses is measured");
        }

        static void Words(Action<bool, string> check)
        {
            var wifi = L(1, true, true, "x");
            var cable = L(1, true, false, "x");
            var slow = L(1, true, false, "x");
            slow.Bps = 1e8;
            var unknown = new WifiLive.Link { Gateway = "x" };
            var bad = new List<string>();
            Action<string, WifiLive.Link, string, string, string> says = (what, l, band, kind, word) =>
            {
                var v = WifiLive.Verdict(l, band);
                if (v.Key != kind || v.Value.IndexOf(word, StringComparison.Ordinal) < 0) bad.Add(what + ": " + v.Key + " " + v.Value);
            };
            string lang = Lang.Code;
            try
            {
                Lang.Code = "ru";
                says("Wi-Fi, диапазон неизвестен", wifi, null, "warn", "диапазон Windows не сообщила");
                says("Wi-Fi 2,4", wifi, "2,4 ГГц", "bad", "слишком медленно");
                says("Wi-Fi 6", wifi, "6 ГГц", "ok", "(6 ГГц)");
                says("кабель", cable, null, "ok", "подключён кабелем");
                says("кабель 100 Мбит/с", slow, null, "warn", "100 Мбит/с");
                says("неизвестно", unknown, null, "dim", "узнать не удалось");
            }
            finally { Lang.Code = lang; }
            check(bad.Count == 0, "wifi check: Wi-Fi with an unknown band is never called a cable" + (bad.Count == 0 ? "" : " (" + string.Join("; ", bad) + ")"));

            string missing = PawnIoCpu.Missing();
            check(missing == null || Lang.T(missing).Length > 0, "cpu temperature help: the reason comes from this PC (" + (missing ?? "nothing is missing") + ")");
        }
    }
}
