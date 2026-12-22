using System;
using System.Runtime.InteropServices;

namespace VrOptimizer
{
    // Частота процессора от самой Windows (CallNtPowerInformation, уровень ProcessorInformation):
    // текущая и номинальная частота каждого логического процессора. Прямой ответ Windows, а не расчёт по счётчикам.
    static class PowerFreq
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct PPI { public uint Number, MaxMhz, CurrentMhz, MhzLimit, MaxIdleState, CurrentIdleState; }

        [DllImport("powrprof.dll")]
        static extern uint CallNtPowerInformation(int informationLevel, IntPtr inBuffer, uint inSize, IntPtr outBuffer, uint outSize);

        const int ProcessorInformation = 11;
        static readonly object sync = new object();
        static IntPtr buf = IntPtr.Zero;
        static int bufSize;

        // avgMhz — средняя текущая частота по логическим процессорам, maxMhz — самая высокая сейчас,
        // nominalMhz — номинальная (без турбо), та же, что MaxClockSpeed в Win32_Processor
        public static bool TryRead(out double avgMhz, out double maxMhz, out double nominalMhz)
        {
            avgMhz = maxMhz = nominalMhz = double.NaN;
            lock (sync)
            {
                try
                {
                    int n = Environment.ProcessorCount;
                    int structSize = Marshal.SizeOf(typeof(PPI));
                    int need = structSize * n;
                    if (buf == IntPtr.Zero || bufSize < need)
                    {
                        if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                        buf = Marshal.AllocHGlobal(need);
                        bufSize = need;
                    }
                    if (CallNtPowerInformation(ProcessorInformation, IntPtr.Zero, 0, buf, (uint)need) != 0) return false;
                    double sum = 0, max = 0, nom = 0;
                    int cnt = 0;
                    for (int i = 0; i < n; i++)
                    {
                        var p = (PPI)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + (long)i * structSize), typeof(PPI));
                        if (p.CurrentMhz == 0) continue;
                        sum += p.CurrentMhz;
                        cnt++;
                        if (p.CurrentMhz > max) max = p.CurrentMhz;
                        if (p.MaxMhz > nom) nom = p.MaxMhz;
                    }
                    if (cnt == 0) return false;
                    avgMhz = sum / cnt;
                    maxMhz = max;
                    nominalMhz = nom;
                    return true;
                }
                catch { return false; }
            }
        }
    }
}
