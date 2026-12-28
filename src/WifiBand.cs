using System;
using System.Runtime.InteropServices;

namespace VrOptimizer
{
    // Диапазон Wi-Fi из Native Wi-Fi API (wlanapi.dll): читаем числа, а не текст netsh, поэтому язык Windows не мешает.
    // Сначала спрашиваем частоту самой связи. С осени 2024 года Windows 11 отдаёт BSSID и список сетей только с разрешением на
    // местоположение и сама показывает о нём вопрос, а этот запрос разрешения не требует. Старая Windows его не знает: там частоту
    // берём у той сети, чей BSSID совпал с подключённым. Не вышло — null, и Info.WifiBand спрашивает netsh.
    // Смещения полей — по описанию структур в wlanapi.h.
    static class WlanBand
    {
        [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern uint WlanQueryInterface(IntPtr handle, ref Guid guid, int opCode, IntPtr reserved, out uint dataSize, out IntPtr data, out int valueType);
        [DllImport("wlanapi.dll")] static extern uint WlanGetNetworkBssList(IntPtr handle, ref Guid guid, IntPtr ssid, int bssType, int securityEnabled, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr memory);

        const int StateConnected = 1;       // wlan_interface_state_connected (порядок в WLAN_INTERFACE_STATE)
        const int OpCurrentConnection = 7;  // wlan_intf_opcode_current_connection (у отключённого адаптера отвечает 5023)
        const int BssAnyType = 3;           // dot11_BSS_type_any
        const int InterfaceSize = 532;      // WLAN_INTERFACE_INFO: GUID 16 + описание WCHAR[256] 512 + состояние 4
        const int InterfaceState = 528;     // смещение состояния внутри WLAN_INTERFACE_INFO
        const int ListHeader = 8;           // WLAN_BSS_LIST и WLAN_INTERFACE_INFO_LIST: два DWORD до первой записи
        const int BssSize = 360;            // WLAN_BSS_ENTRY: 356 байт полей, выравнивание 8
        const int BssBssid = 40;            // dot11Bssid, 6 байт
        const int BssFreq = 92;             // ulChCenterFrequency, кГц
        const int ConnBssid = 560;          // WLAN_CONNECTION_ATTRIBUTES: 8 + имя профиля WCHAR[256] 512 + SSID 36 + тип BSS 4
        const int MaxItems = 512;
        const int OpRealtimeQuality = 19;   // wlan_intf_opcode_realtime_connection_quality
        const int QualityLinks = 20;        // WLAN_REALTIME_CONNECTION_QUALITY: число линий (у Wi-Fi 7 их бывает несколько)
        const int QualityFirst = 24;        // … и первая из них
        const int LinkSize = 272;           // WLAN_REALTIME_CONNECTION_QUALITY_LINK_INFO: 16 байт полей и WLAN_RATE_SET, 4 + 2 × 126
        const int LinkFreq = 4;             // ulChannelCenterFrequencyMhz

        // Диапазон подключённой сети («2,4 ГГц», «5 ГГц», «6 ГГц») или null.
        // connected: false — по Wi-Fi ПК не подключён, null — узнать не удалось
        public static string Connected(out bool? connected)
        {
            connected = null;
            IntPtr handle = IntPtr.Zero;
            try
            {
                uint negotiated;
                if (WlanOpenHandle(2, IntPtr.Zero, out negotiated, out handle) != 0 || handle == IntPtr.Zero) return null;
                IntPtr interfaces;
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out interfaces) != 0 || interfaces == IntPtr.Zero) return null;
                try
                {
                    connected = false;
                    int count = Math.Min(Marshal.ReadInt32(interfaces, 0), 64);
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr item = IntPtr.Add(interfaces, ListHeader + i * InterfaceSize);
                        if (Marshal.ReadInt32(item, InterfaceState) != StateConnected) continue;
                        connected = true;
                        Guid guid = new Guid(ReadBytes(item, 16));
                        string band = RealtimeBand(Query(handle, ref guid, OpRealtimeQuality)) ?? ConnectedBand(handle, ref guid);
                        if (band != null) return band;
                    }
                }
                finally { WlanFreeMemory(interfaces); }
            }
            catch { }
            finally { if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero); }
            return null;
        }

        // Ответ адаптера на запрос; null — адаптер не подключён, запрос не знаком или не разрешён
        static byte[] Query(IntPtr handle, ref Guid guid, int opCode)
        {
            uint size;
            IntPtr data;
            int valueType;
            if (WlanQueryInterface(handle, ref guid, opCode, IntPtr.Zero, out size, out data, out valueType) != 0 || data == IntPtr.Zero) return null;
            try { return ReadBytes(data, (int)Math.Min(size, 8192u)); }
            finally { WlanFreeMemory(data); }
        }

        // Диапазон из WLAN_REALTIME_CONNECTION_QUALITY. Линий может быть несколько — берём самую высокую частоту: по ней и идёт видео
        public static string RealtimeBand(byte[] quality)
        {
            if (quality == null || quality.Length < QualityFirst) return null;
            int links = Math.Min(BitConverter.ToInt32(quality, QualityLinks), 16), best = 0;
            for (int i = 0; i < links; i++)
            {
                int at = QualityFirst + i * LinkSize + LinkFreq;
                if (at + 4 > quality.Length) break;
                int f = BitConverter.ToInt32(quality, at);
                if (f > 0 && f < 100000) f *= 1000;   // поле названо «Mhz», а в описании — килогерцы: понимаем и то и другое
                if (BandFromKhz(f) != null) best = Math.Max(best, f);
            }
            return BandFromKhz(best);
        }

        static string ConnectedBand(IntPtr handle, ref Guid guid)
        {
            byte[] bssid = ConnectedBssid(Query(handle, ref guid, OpCurrentConnection));
            if (bssid == null) return null;

            IntPtr list;
            if (WlanGetNetworkBssList(handle, ref guid, IntPtr.Zero, BssAnyType, 0, IntPtr.Zero, out list) != 0 || list == IntPtr.Zero) return null;
            try
            {
                int n = Math.Min(Marshal.ReadInt32(list, 4), MaxItems);
                return BandFromKhz(CenterFreqKhz(ReadBytes(list, ListHeader + n * BssSize), bssid));
            }
            finally { WlanFreeMemory(list); }
        }

        // BSSID подключения из WLAN_CONNECTION_ATTRIBUTES; null — не подключено или данных мало
        public static byte[] ConnectedBssid(byte[] conn)
        {
            if (conn == null || conn.Length < ConnBssid + 6) return null;
            if (BitConverter.ToInt32(conn, 0) != StateConnected) return null;
            byte[] bssid = new byte[6];
            Array.Copy(conn, ConnBssid, bssid, 0, 6);
            return bssid;
        }

        // Частота центра канала (кГц) записи с этим BSSID в WLAN_BSS_LIST; 0 — такой записи нет
        public static int CenterFreqKhz(byte[] list, byte[] bssid)
        {
            if (list == null || bssid == null || bssid.Length != 6 || list.Length < ListHeader) return 0;
            int n = Math.Min(BitConverter.ToInt32(list, 4), MaxItems);
            for (int i = 0; i < n; i++)
            {
                int e = ListHeader + i * BssSize;
                if (e + BssFreq + 4 > list.Length) break;
                bool same = true;
                for (int k = 0; k < 6 && same; k++) same = list[e + BssBssid + k] == bssid[k];
                if (same) return BitConverter.ToInt32(list, e + BssFreq);
            }
            return 0;
        }

        // Диапазон по частоте центра канала (кГц): «2,4 ГГц», «5 ГГц», «6 ГГц»; вне диапазонов Wi-Fi — null
        public static string BandFromKhz(int khz)
        {
            if (khz >= 2400000 && khz <= 2500000) return "2,4 ГГц";
            if (khz >= 4900000 && khz <= 5900000) return "5 ГГц";
            if (khz >= 5925000 && khz <= 7125000) return "6 ГГц";
            return null;
        }

        static byte[] ReadBytes(IntPtr p, int count)
        {
            byte[] b = new byte[Math.Max(0, count)];
            if (b.Length > 0) Marshal.Copy(p, b, 0, b.Length);
            return b;
        }
    }
}
