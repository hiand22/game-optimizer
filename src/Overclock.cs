using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace VrOptimizer
{
    class GpuOcInfo
    {
        public bool Ok;
        public string Error;
        public double CoreMHz, CoreMinMHz, CoreMaxMHz, MemMHz, MemMinMHz, MemMaxMHz;
        public bool HasCore, HasMem;
    }

    // Разгон видеокарты: смещение частот ядра и памяти в режиме P0 — так же, как это делают MSI Afterburner и NVIDIA Inspector
    // (функции драйвера NvAPI_GPU_GetPstates20 / NvAPI_GPU_SetPstates20). Напряжение не меняется, границы задаёт сам драйвер,
    // после перезагрузки компьютера частоты снова заводские.
    static class Overclock
    {
        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr QueryInterface(uint id);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnVoid();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnEnumGpus(IntPtr handles, out int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnGetPstates(IntPtr gpu, IntPtr info);

        static string NvErr(int st)
        {
            switch (st)
            {
                case -137: return "нужны права администратора";
                case -104: return "драйвер этого не поддерживает";
                case -5: return "драйвер не принял значения";
                default: return "ошибка драйвера (код " + st + ")";
            }
        }

        // Поставить смещение частот (МГц, как в MSI Afterburner). Значения ограничиваются пределами драйвера.
        public static string SetOffsets(double coreMHz, double memMHz)
        {
            var r = Read();
            if (!r.Ok) return r.Error;
            if (r.HasCore) coreMHz = Math.Max(r.CoreMinMHz, Math.Min(r.CoreMaxMHz, coreMHz));
            if (r.HasMem) memMHz = Math.Max(r.MemMinMHz, Math.Min(r.MemMaxMHz, memMHz));
            IntPtr handles = IntPtr.Zero, buf = IntPtr.Zero;
            try
            {
                Fn<FnVoid>(0x0150E828)();
                handles = Marshal.AllocHGlobal(IntPtr.Size * 64);
                int count;
                int st = Fn<FnEnumGpus>(0xE5AC921F)(handles, out count);
                if (st != 0 || count < 1) return "видеокарта не найдена";
                IntPtr gpu = Marshal.ReadIntPtr(handles, 0);
                buf = Marshal.AllocHGlobal(InfoSize);
                var set = Fn<FnGetPstates>(0x0F4DAE6B);                                    // NvAPI_GPU_SetPstates20
                foreach (var c in new[] { new[] { ClockGraphics, (int)Math.Round(coreMHz * 1000) }, new[] { ClockMemory, (int)Math.Round(memMHz * 1000) } })
                {
                    if ((c[0] == ClockGraphics && !r.HasCore) || (c[0] == ClockMemory && !r.HasMem)) continue;
                    Marshal.Copy(new byte[InfoSize], 0, buf, InfoSize);
                    Marshal.WriteInt32(buf, 0, unchecked((int)InfoVer));
                    Marshal.WriteInt32(buf, OffNumPstates, 1);
                    Marshal.WriteInt32(buf, OffNumClocks, 1);
                    Marshal.WriteInt32(buf, OffPstates, 0);                                  // P0
                    int cb = OffPstates + OffClocks;
                    Marshal.WriteInt32(buf, cb, c[0]);                                       // частота: ядро или память
                    Marshal.WriteInt32(buf, cb + 4, 0);                                      // тип «одно значение»
                    Marshal.WriteInt32(buf, cb + 12, c[1]);                                  // смещение, кГц
                    st = set(gpu, buf);
                    if (st != 0) return NvErr(st);
                }
            }
            catch (Exception ex) { return ex.Message; }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                if (handles != IntPtr.Zero) Marshal.FreeHGlobal(handles);
            }
            var after = Read();
            if (after.Ok && (Math.Abs(after.CoreMHz - coreMHz) > 1 || Math.Abs(after.MemMHz - memMHz) > 1))
                return string.Format("драйвер поставил другие значения (ядро {0:+0;-0;0}, память {1:+0;-0;0} МГц)", after.CoreMHz, after.MemMHz);
            return null;
        }

        // NV_GPU_PERF_PSTATES20_INFO_V2 (nvapi.h): 20 байт заголовка + 16 P-state по 456 байт + блок ov (100 байт)
        // P-state: id (4) + флаги (4) + 8 частот по 44 байта + 4 напряжения по 24 байта
        // частота: domainId (4) + typeId (4) + флаги (4) + delta {value, min, max} (12) + data (20)
        const int InfoSize = 7416;
        const uint InfoVer = 7416u | (3u << 16);   // NV_GPU_PERF_PSTATES20_INFO_VER3 = MAKE_NVAPI_VERSION(V2, 3)
        const int OffNumPstates = 8, OffNumClocks = 12, OffPstates = 20, PstateSize = 456, OffClocks = 8, ClockSize = 44;
        const int ClockGraphics = 0, ClockMemory = 4;   // NVAPI_GPU_PUBLIC_CLOCK_GRAPHICS / _MEMORY

        static T Fn<T>(uint id) where T : class
        {
            IntPtr p = QueryInterface(id);
            if (p == IntPtr.Zero) throw new InvalidOperationException("NVAPI: функция 0x" + id.ToString("X8") + " не найдена");
            return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }

        public static GpuOcInfo Read()
        {
            var r = new GpuOcInfo();
            if (!NvDrsSession.Available) { r.Error = "видеокарта NVIDIA не найдена"; return r; }
            IntPtr handles = IntPtr.Zero, buf = IntPtr.Zero;
            try
            {
                int st = Fn<FnVoid>(0x0150E828)();                                    // NvAPI_Initialize
                if (st != 0) { r.Error = "NVAPI не запустился (код " + st + ")"; return r; }
                handles = Marshal.AllocHGlobal(IntPtr.Size * 64);
                int count;
                st = Fn<FnEnumGpus>(0xE5AC921F)(handles, out count);                  // NvAPI_EnumPhysicalGPUs
                if (st != 0 || count < 1) { r.Error = "видеокарта не найдена (код " + st + ")"; return r; }
                IntPtr gpu = Marshal.ReadIntPtr(handles, 0);

                buf = Marshal.AllocHGlobal(InfoSize);
                Marshal.Copy(new byte[InfoSize], 0, buf, InfoSize);
                Marshal.WriteInt32(buf, 0, unchecked((int)InfoVer));
                st = Fn<FnGetPstates>(0x6FF81213)(gpu, buf);                           // NvAPI_GPU_GetPstates20
                if (st != 0) { r.Error = "драйвер не отдал данные (код " + st + ")"; return r; }

                int np = Math.Min(16, Marshal.ReadInt32(buf, OffNumPstates));
                int nc = Math.Min(8, Marshal.ReadInt32(buf, OffNumClocks));
                for (int p = 0; p < np; p++)
                {
                    int pb = OffPstates + p * PstateSize;
                    if (Marshal.ReadInt32(buf, pb) != 0) continue;                    // нужен P0 — режим максимальной производительности
                    for (int c = 0; c < nc; c++)
                    {
                        int cb = pb + OffClocks + c * ClockSize;
                        int domain = Marshal.ReadInt32(buf, cb);
                        double val = Marshal.ReadInt32(buf, cb + 12) / 1000.0;
                        double min = Marshal.ReadInt32(buf, cb + 16) / 1000.0;
                        double max = Marshal.ReadInt32(buf, cb + 20) / 1000.0;
                        if (domain == ClockGraphics) { r.HasCore = true; r.CoreMHz = val; r.CoreMinMHz = min; r.CoreMaxMHz = max; }
                        if (domain == ClockMemory) { r.HasMem = true; r.MemMHz = val; r.MemMinMHz = min; r.MemMaxMHz = max; }
                    }
                    r.Ok = r.HasCore || r.HasMem;
                    if (!r.Ok) r.Error = "в данных драйвера нет частот";
                    break;
                }
                if (!r.Ok && r.Error == null) r.Error = "в данных драйвера нет режима P0";
            }
            catch (Exception ex) { r.Error = ex.Message; }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                if (handles != IntPtr.Zero) Marshal.FreeHGlobal(handles);
            }
            return r;
        }

        static string Signed(double mhz) { return (mhz > 0 ? "+" : mhz < 0 ? "−" : "") + Math.Abs(Math.Round(mhz)).ToString("0") + " МГц"; }

        public static void ShowStatus()
        {
            Log.Head("Разгон видеокарты сейчас");
            if (GpuVendor.Main == "intel") { Log.Dim("У встроенной графики Intel разгона нет — показывать нечего."); return; }
            if (GpuVendor.IsAmd) { Log.Dim("У AMD частоты и разгон видны в AMD Software → «Производительность» → «Настройка»."); return; }
            var r = Read();
            if (!r.Ok) { Log.Warn("Не получилось прочитать: " + r.Error + "."); return; }
            if (r.HasCore) Log.Info("Ядро: " + Signed(r.CoreMHz) + (r.CoreMaxMHz > r.CoreMinMHz ? string.Format("   (драйвер допускает от {0} до {1})", Signed(r.CoreMinMHz), Signed(r.CoreMaxMHz)) : ""));
            if (r.HasMem) Log.Info("Память: " + Signed(r.MemMHz) + (r.MemMaxMHz > r.MemMinMHz ? string.Format("   (драйвер допускает от {0} до {1})", Signed(r.MemMinMHz), Signed(r.MemMaxMHz)) : ""));
            if (Math.Abs(r.CoreMHz) < 1 && Math.Abs(r.MemMHz) < 1) Log.Ok("Видеокарта работает на заводских частотах — разгона нет.");
            else Log.Ok("Видеокарта разогнана. Если игры вылетают или зависают — нажми «Сбросить к заводским» (или перезагрузи компьютер).");
            // Afterburner предупреждаем только тогда, когда видно, что он перебивает наш разгон (а не потому, что он просто запущен)
            if (Tuning.AfterburnerRunning && (Tuning.OcCore != 0 || Tuning.OcMem != 0) && (Math.Abs(r.CoreMHz - Tuning.OcCore) > 1 || Math.Abs(r.MemMHz - Tuning.OcMem) > 1))
                Log.Warn("Похоже, MSI Afterburner перебивает разгон: сохранённые частоты не совпадают с текущими. Закрой его.");
            ShowHeadroom(r);
        }

        // Сколько ещё можно разогнать: пределы драйвера, мощность, температура и данные обзоров
        static void ShowHeadroom(GpuOcInfo r)
        {
            Log.Head("Сколько можно разогнать");
            var g = NvSmi.QueryOnce();
            if (r.HasCore && r.CoreMaxMHz > 0)
                Log.Info(string.Format("Пределы драйвера: ядро до {0}, память до {1}. Это границы ползунков, а не безопасный разгон.", Signed(r.CoreMaxMHz), Signed(r.MemMaxMHz)));
            if (g.Ok)
            {
                if (!double.IsNaN(g.MaxCoreMHz)) Log.Info(string.Format("Максимальная частота сейчас: ядро {0:0} МГц, память {1:0} МГц.", g.MaxCoreMHz, g.MaxMemMHz));
                if (!double.IsNaN(g.PowerMaxW) && !double.IsNaN(g.PowerDefaultW))
                {
                    if (g.PowerMaxW > g.PowerDefaultW + 1)
                        Log.Ok(string.Format("Лимит мощности можно поднять: с {0:0} до {1:0} Вт — это даёт запас для разгона.", g.PowerDefaultW, g.PowerMaxW));
                    else
                        Log.Info(string.Format("Лимит мощности {0:0} Вт — уже максимальный для этой карты, поднять нельзя. Разгон упрётся в него раньше, чем в частоты.", g.PowerDefaultW));
                }
                if (!double.IsNaN(g.TempHeadroom))
                    Log.Info(string.Format("Запас по температуре: {0:0} °C до того, как карта начнёт сбрасывать частоты (сейчас {1:0} °C).", g.TempHeadroom, g.Temp));
            }

            var p = OcPresets.For(g.Ok ? g.Name : Nvml.Name);
            Log.Tip(p.Family + ": ориентир, который часто называют владельцы такой карты (без гарантий): " + p.Typical + ".");
            Log.Tip(string.Format("Программа предложит «Выше среднего» — ядро +{0}, память +{1} МГц, или «Осторожно» — ядро +{2}, память +{3} МГц.", p.AboveCore, p.AboveMem, p.SafeCore, p.SafeMem));
            Log.Tip("Прирост от разгона зависит от игры. Если игра вылетает, мерцает или появляются артефакты — сбрось разгон или сделай шаг меньше.");
            Log.Head("Что дальше");
            Log.Info("Выше есть кнопки: «Разогнать автоматически» (значения выше) или «Вручную…» — ползунками.");
        }

        public const string HowItWorks =
            "Как программа разгоняет и почему это безопасно\n\n" +
            "• Поднимается только частота ядра и памяти — так же, как в MSI Afterburner. Напряжение не меняется.\n" +
            "• Границы задаёт сам драйвер NVIDIA. Мощность не выше максимума, который он допускает: режим «Турбо» ставит этот максимум, он может быть выше заводского. Перегреться карте не даст её собственная защита.\n" +
            "• Худшее, что может случиться при слишком сильном разгоне, — вылет игры, мерцание или полосы на экране. Это лечится кнопкой «Сбросить к заводским» или перезагрузкой: после неё частоты снова заводские.\n" +
            "• Проверка: 10–15 минут в тяжёлой игре (или 3DMark). Всё ровно — оставляй; вылетело — сделай шаг меньше.";
    }
}
