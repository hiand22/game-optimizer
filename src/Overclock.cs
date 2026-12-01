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

    // Разгон: программа только ЧИТАЕТ текущий разгон (официальная функция NvAPI_GPU_GetPstates20).
    // Менять частоты официальный NVAPI не даёт — для этого открываем NVIDIA App или MSI Afterburner.
    static class Overclock
    {
        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr QueryInterface(uint id);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnVoid();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnEnumGpus(IntPtr handles, out int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnGetPstates(IntPtr gpu, IntPtr info);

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
            var r = Read();
            if (!r.Ok) { Log.Warn("Не получилось прочитать: " + r.Error + "."); return; }
            if (r.HasCore) Log.Info("Ядро: " + Signed(r.CoreMHz) + (r.CoreMaxMHz > r.CoreMinMHz ? string.Format("   (драйвер допускает от {0} до {1})", Signed(r.CoreMinMHz), Signed(r.CoreMaxMHz)) : ""));
            if (r.HasMem) Log.Info("Память: " + Signed(r.MemMHz) + (r.MemMaxMHz > r.MemMinMHz ? string.Format("   (драйвер допускает от {0} до {1})", Signed(r.MemMinMHz), Signed(r.MemMaxMHz)) : ""));
            if (Math.Abs(r.CoreMHz) < 1 && Math.Abs(r.MemMHz) < 1) Log.Ok("Видеокарта работает на заводских частотах — разгона нет.");
            else Log.Ok("Видеокарта разогнана. Если игры вылетают или зависают — сначала сбрось разгон в NVIDIA App или MSI Afterburner.");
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

            string name = g.Ok ? g.Name : "";
            if (name.IndexOf("RTX 5070", StringComparison.OrdinalIgnoreCase) >= 0 && name.IndexOf("Ti", StringComparison.OrdinalIgnoreCase) < 0)
            {
                Log.Tip("По обзорам (TechPowerUp, KitGuru, The FPS Review) RTX 5070 держала ядро +375…+430 МГц (часто с поднятым напряжением) и память +375…+2000 МГц.");
                Log.Tip("Каждая карта своя: точный стабильный разгон найдёт автонастройка NVIDIA или OC Scanner. Если разгоняешь вручную — начни с ядра +150 и памяти +500 МГц.");
            }
            else
            {
                Log.Tip("Безопасный старт ручного разгона: ядро +100…+150 МГц, память +300…+500 МГц, дальше шагами по +15…+25 МГц с проверкой в игре.");
                Log.Tip("Точный стабильный разгон для твоей карты найдёт автонастройка NVIDIA или OC Scanner в MSI Afterburner.");
            }
            Log.Tip("Прирост от разгона обычно 3–8% FPS. Если игра вылетает, мерцает или появляются артефакты — верни шаг назад.");
        }

        // ---------- программы для разгона
        public static string NvidiaAppPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVIDIA app\CEF\NVIDIA app.exe"); }
        }

        public static string AfterburnerPath
        {
            get
            {
                foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
                {
                    string p = Path.Combine(pf, @"MSI Afterburner\MSIAfterburner.exe");
                    if (File.Exists(p)) return p;
                }
                return null;
            }
        }

        public const string AfterburnerSite = "https://www.msi.com/Landing/afterburner/graphics-cards";

        public static void OpenNvidiaApp()
        {
            Log.Head("Автонастройка разгона NVIDIA");
            if (!File.Exists(NvidiaAppPath)) { Log.Warn("NVIDIA App не найден. Его можно скачать на официальном сайте NVIDIA (nvidia.com → NVIDIA App)."); return; }
            try { Process.Start(NvidiaAppPath); Log.Ok("Открываю NVIDIA App."); }
            catch (Exception ex) { Log.Bad("Не получилось открыть NVIDIA App: " + ex.Message); return; }
            Log.Tip("В NVIDIA App: «Система» → «Производительность» → включи «Автоматическая настройка» (Automatic Tuning).");
            Log.Tip("NVIDIA сама найдёт стабильный разгон именно для твоей видеокарты. Проверка займёт около 20 минут — не играй и не запускай тяжёлые программы в это время.");
            Log.Tip("Отменить разгон можно там же: выключи автоматическую настройку или нажми «Сбросить».");
        }

        public static void OpenAfterburner()
        {
            Log.Head("MSI Afterburner");
            string p = AfterburnerPath;
            if (p == null)
            {
                Log.Info("MSI Afterburner не установлен. Открываю официальный сайт MSI — скачивай только оттуда.");
                try { Process.Start(AfterburnerSite); } catch { Log.Info(AfterburnerSite); }
                return;
            }
            try { Process.Start(p); Log.Ok("Открываю MSI Afterburner."); }
            catch (Exception ex) { Log.Bad("Не получилось открыть MSI Afterburner: " + ex.Message); return; }
            Log.Tip("Автоматически: кнопка OC Scanner (значок с графиком) → Scan. Он сам подберёт стабильные частоты.");
            Log.Tip("Вручную: поднимай Core Clock шагами по +15…+25 МГц и проверяй в игре. Вылет или артефакты — шаг назад.");
            Log.Tip("Сбросить разгон: кнопка Reset (↺) в Afterburner.");
        }

        public const string WhyHelp =
            "Почему программа не разгоняет видеокарту сама?\n\n" +
            "В официальном наборе функций NVIDIA для программ (NVAPI) есть только чтение частот — менять их нельзя. " +
            "MSI Afterburner и NVIDIA App используют закрытые функции драйвера.\n\n" +
            "Менять частоты наугад, без официальной функции, — риск вылетов, зависаний и синих экранов, особенно в VR. " +
            "Поэтому программа показывает текущий разгон и открывает проверенные инструменты:\n\n" +
            "• Автонастройка NVIDIA — сама подбирает и проверяет стабильные частоты (рекомендую).\n" +
            "• MSI Afterburner — ручной разгон и OC Scanner.";
    }
}
