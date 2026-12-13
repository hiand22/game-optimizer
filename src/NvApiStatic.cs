using System;
using System.Runtime.InteropServices;

namespace VrOptimizer
{
    // Сведения о видеокарте прямо от драйвера NVIDIA (NvAPI). Так же их читает GPU-Z. Только чтение, ничего не меняется.
    // Если драйвера нет или он не отвечает — возвращается null.
    static class NvApiStatic
    {
        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr QueryInterface(uint id);

        // Номера функций NvAPI (их отдаёт nvapi_QueryInterface)
        const uint IdInitialize = 0x0150E828, IdEnumGpus = 0xE5AC921F, IdRamType = 0x57F7CAAC, IdRamMaker = 0x42AEA16A, IdCoreCount = 0xC7026A87;

        delegate int FInit();
        delegate int FEnum(IntPtr handles, IntPtr count);
        delegate int FGet(IntPtr gpu, IntPtr value);

        public class Info
        {
            public int RamType = -1, RamMaker = -1, Shaders = -1;   // -1 — драйвер не сказал
        }

        static T Fn<T>(uint id) where T : class
        {
            IntPtr p = QueryInterface(id);
            return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        // Значение одной функции драйвера для видеокарты: число или -1
        static int Get(IntPtr gpu, uint id)
        {
            var f = Fn<FGet>(id);
            if (f == null) return -1;
            IntPtr v = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(v, -1);
                return f(gpu, v) == 0 ? Marshal.ReadInt32(v) : -1;
            }
            finally { Marshal.FreeHGlobal(v); }
        }

        // Первая видеокарта NVIDIA
        public static Info Read()
        {
            try
            {
                var init = Fn<FInit>(IdInitialize);
                var enumGpus = Fn<FEnum>(IdEnumGpus);
                if (init == null || enumGpus == null || init() != 0) return null;
                IntPtr handles = Marshal.AllocHGlobal(64 * IntPtr.Size);
                IntPtr count = Marshal.AllocHGlobal(4);
                try
                {
                    Marshal.WriteInt32(count, 0);
                    if (enumGpus(handles, count) != 0 || Marshal.ReadInt32(count) < 1) return null;
                    IntPtr gpu = Marshal.ReadIntPtr(handles, 0);
                    var info = new Info();
                    info.RamType = Get(gpu, IdRamType);
                    info.RamMaker = Get(gpu, IdRamMaker);
                    info.Shaders = Get(gpu, IdCoreCount);
                    return info;
                }
                finally
                {
                    Marshal.FreeHGlobal(handles);
                    Marshal.FreeHGlobal(count);
                }
            }
            catch { return null; }
        }
    }
}
