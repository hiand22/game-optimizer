using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace VrOptimizer
{
    // Глобальные настройки драйвера NVIDIA (как в Панели управления NVIDIA → «Глобальные параметры»).
    // Коды — из официальных заголовков NVAPI: github.com/NVIDIA/nvapi (nvapi_interface.h, NvApiDriverSettings.h)
    class NvDrsSession : IDisposable
    {
        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr QueryInterface(uint id);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnVoid();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnOutHandle(out IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnHandle(IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnHandleOutHandle(IntPtr s, out IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnGetSetting(IntPtr s, IntPtr p, uint id, IntPtr setting);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnSetSetting(IntPtr s, IntPtr p, IntPtr setting);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnHandleHandleId(IntPtr s, IntPtr p, uint id);

        // NVDRS_SETTING_V1: version, settingName[2048 x u16], settingId, settingType, settingLocation,
        // isCurrentPredefined, isPredefinedValid, union predefined (4100 байт), union current (4100 байт)
        const int SettingSize = 12320;
        const uint SettingVer = 12320u | (1u << 16);   // MAKE_NVAPI_VERSION(NVDRS_SETTING_V1, 1)
        const int OffId = 4100, OffType = 4104, OffIsPredef = 4112, OffCurrent = 8220;
        public const int NotFound = -160;              // NVAPI_SETTING_NOT_FOUND

        IntPtr session = IntPtr.Zero, profile = IntPtr.Zero;
        FnGetSetting getSetting;
        FnSetSetting setSetting;
        FnHandleHandleId restoreDefault, deleteSetting;

        static Delegate Fn(uint id, Type t)
        {
            IntPtr p = QueryInterface(id);
            if (p == IntPtr.Zero) throw new InvalidOperationException("NVAPI: функция 0x" + id.ToString("X8") + " не найдена");
            return Marshal.GetDelegateForFunctionPointer(p, t);
        }

        static void Check(int st, string what)
        {
            if (st != 0) throw new InvalidOperationException(what + ": код NVAPI " + st);
        }

        static IntPtr NewSettingBuffer()
        {
            IntPtr buf = Marshal.AllocHGlobal(SettingSize);
            Marshal.Copy(new byte[SettingSize], 0, buf, SettingSize);
            Marshal.WriteInt32(buf, 0, unchecked((int)SettingVer));
            return buf;
        }

        public static bool Available
        {
            get { return File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvapi64.dll")); }
        }

        public NvDrsSession()
        {
            Check(((FnVoid)Fn(0x0150E828, typeof(FnVoid)))(), "NvAPI_Initialize");
            Check(((FnOutHandle)Fn(0x0694D52E, typeof(FnOutHandle)))(out session), "NvAPI_DRS_CreateSession");
            try
            {
                Check(((FnHandle)Fn(0x375DBD6B, typeof(FnHandle)))(session), "NvAPI_DRS_LoadSettings");
                Check(((FnHandleOutHandle)Fn(0x617BFF9F, typeof(FnHandleOutHandle)))(session, out profile), "NvAPI_DRS_GetCurrentGlobalProfile");
                getSetting = (FnGetSetting)Fn(0x73BF8338, typeof(FnGetSetting));
                setSetting = (FnSetSetting)Fn(0x577DD202, typeof(FnSetSetting));
                restoreDefault = (FnHandleHandleId)Fn(0x53F0381E, typeof(FnHandleHandleId));
                deleteSetting = (FnHandleHandleId)Fn(0xE4A26362, typeof(FnHandleHandleId));
            }
            catch { Dispose(); throw; }
        }

        // 0 = OK, -160 = настройка не задана
        public int GetDword(uint id, out uint value, out bool isPredefined)
        {
            value = 0; isPredefined = false;
            IntPtr buf = NewSettingBuffer();
            try
            {
                int st = getSetting(session, profile, id, buf);
                if (st == 0)
                {
                    if (Marshal.ReadInt32(buf, OffType) != 0) return -1000;   // не DWORD
                    value = unchecked((uint)Marshal.ReadInt32(buf, OffCurrent));
                    isPredefined = Marshal.ReadInt32(buf, OffIsPredef) != 0;
                }
                return st;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        public int SetDword(uint id, uint value)
        {
            IntPtr buf = NewSettingBuffer();
            try
            {
                Marshal.WriteInt32(buf, OffId, unchecked((int)id));
                Marshal.WriteInt32(buf, OffType, 0);
                Marshal.WriteInt32(buf, OffCurrent, unchecked((int)value));
                return setSetting(session, profile, buf);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        // Вернуть настройку «как в драйвере по умолчанию»
        public int RestoreDefault(uint id)
        {
            int st = restoreDefault(session, profile, id);
            if (st != 0) st = deleteSetting(session, profile, id);
            return st;
        }

        public void Save() { Check(((FnHandle)Fn(0xFCBC7E14, typeof(FnHandle)))(session), "NvAPI_DRS_SaveSettings"); }

        public void Dispose()
        {
            if (session != IntPtr.Zero)
            {
                try { ((FnHandle)Fn(0xDAD9CFF8, typeof(FnHandle)))(session); } catch { }
                session = IntPtr.Zero;
            }
        }
    }

    class NvValue
    {
        public int Status;
        public uint Value;
        public bool Predefined;
    }

    // Один вариант настройки: какие коды драйвера какими значениями ставятся
    class NvChoice
    {
        public string Text;
        public Dictionary<uint, uint> Values = new Dictionary<uint, uint>();
    }

    // Одна настройка в окне NVIDIA
    class NvControl
    {
        public string Key, Section, Title, Help;
        public List<NvChoice> Choices = new List<NvChoice>();
        public string Group { get { return "nv:" + Key; } }
    }

    static class Nv
    {
        // Коды настроек (NvApiDriverSettings.h)
        const uint PState = 0x1057EB71, PreRender = 0x007BA09E, ShaderCache = 0x00AC8497, Threaded = 0x20C1221E,
                   TexQuality = 0x00CE2691, AnisoMode = 0x10D2BB16, AnisoLevel = 0x101E61A9, VSync = 0x00A879CF,
                   SrOn = 0x10E41E01, SrPreset = 0x10E41DF3, RrOn = 0x10E41E02, RrPreset = 0x10E41DF7,
                   FgOn = 0x10E41E03, FgPreset = 0x10E41DF1, SlOn = 0x10E41E06, Dlaa = 0x10E41DF4, Latest = 0x00FFFFFF;

        // Значения драйвера по умолчанию (если настройка нигде не задана)
        static readonly Dictionary<uint, uint> Defaults = new Dictionary<uint, uint> {
            { PState, 5 }, { PreRender, 0 }, { ShaderCache, 0x4000 }, { Threaded, 0 }, { TexQuality, 0 },
            { AnisoMode, 0 }, { AnisoLevel, 1 }, { VSync, 0x60925292 },
            { SrOn, 0 }, { SrPreset, 0 }, { RrOn, 0 }, { RrPreset, 0 }, { FgOn, 0 }, { FgPreset, 0 }, { SlOn, 0 }, { Dlaa, 0 }
        };

        static NvChoice C(string text, params uint[] pairs)
        {
            var c = new NvChoice { Text = text };
            for (int i = 0; i + 1 < pairs.Length; i += 2) c.Values[pairs[i]] = pairs[i + 1];
            return c;
        }

        static NvControl Ctl(string key, string section, string title, string help, params NvChoice[] choices)
        {
            var c = new NvControl { Key = key, Section = section, Title = title, Help = help };
            c.Choices.AddRange(choices);
            return c;
        }

        const string WhereCp = "Панель управления NVIDIA → «Управление параметрами 3D» → «Глобальные параметры» → ";
        const string WhereApp = "NVIDIA App → «Графика» → «Глобальные настройки» → ";

        public static readonly List<NvControl> Controls = new List<NvControl> {
            Ctl("power", "Производительность", "Режим электропитания видеокарты",
                "Что делает: решает, когда видеокарта сбрасывает частоты, чтобы экономить энергию.\n\n" +
                "• Максимальная производительность — во время игры частоты не падают: меньше просадок FPS и рывков. " +
                "Минус: видеокарта сильнее греется и больше потребляет, пока открыта любая 3D-программа.\n" +
                "• Оптимальное энергопотребление — стоит по умолчанию: экономит энергию, когда нагрузки нет.\n" +
                "• Адаптивный — старый вариант, похож на оптимальный.\n\n" +
                "Где найти вручную:\n• " + WhereCp + "«Режим управления электропитанием»\n• " + WhereApp + "«Режим управления электропитанием»",
                C("Оптимальное энергопотребление (по умолчанию)", PState, 5),
                C("Адаптивный", PState, 0),
                C("Максимальная производительность — частоты не падают", PState, 1)),

            Ctl("lowlat", "Производительность", "Режим низкой задержки",
                "Что делает: видеокарта держит в очереди только 1 готовый кадр — управление откликается быстрее (меньше input lag). " +
                "В очень тяжёлых сценах средний FPS может стать чуть ниже.\n\n" +
                "• Режим «Ультра» программы включать не могут — NVIDIA его не открывает. Если нужен, включи вручную.\n" +
                "• Если в игре есть NVIDIA Reflex — лучше включи Reflex в настройках игры, он работает сильнее.\n" +
                "• В VR почти не влияет: кадрами управляет сам шлем.\n\n" +
                "Где найти вручную:\n• " + WhereCp + "«Режим низкой задержки»\n• " + WhereApp + "«Режим низкой задержки»",
                C("Выкл — решает игра (по умолчанию)", PreRender, 0),
                C("Вкл", PreRender, 1)),

            Ctl("shader", "Производительность", "Размер кэша шейдеров",
                "Что делает: игры один раз собирают шейдеры (эффекты, освещение) и сохраняют их на диск. " +
                "Чем больше кэш, тем реже игра пересобирает их заново — меньше фризов и подлагиваний при загрузке новых мест.\n\n" +
                "Минус: занимает место на диске.\n\n" +
                "Где найти вручную:\n• " + WhereCp + "«Размер кэша шейдеров»\n• " + WhereApp + "«Размер кэша шейдеров»",
                C("Как в драйвере (по умолчанию)", ShaderCache, 0x4000),
                C("Без ограничений — меньше фризов", ShaderCache, 0xFFFFFFFF)),

            Ctl("threaded", "Производительность", "Потоковая оптимизация",
                "Что делает: разрешает драйверу раскидывать работу с видеокартой по нескольким ядрам процессора.\n\n" +
                "Помогает в старых играх на OpenGL и в части игр на DirectX 11. На современных играх (DirectX 12, Vulkan) почти не влияет.\n" +
                "• Авто — драйвер решает сам (по умолчанию).\n• Вкл — включено всегда.\n• Выкл — иногда помогает, если старая игра глючит.\n\n" +
                "Где найти вручную:\n• " + WhereCp + "«Потоковая оптимизация»",
                C("Авто (по умолчанию)", Threaded, 0),
                C("Вкл", Threaded, 1),
                C("Выкл", Threaded, 2)),

            Ctl("texq", "Картинка", "Фильтрация текстур — качество",
                "Что делает: насколько аккуратно видеокарта обрабатывает текстуры — поверхности, надписи, землю вдали.\n\n" +
                "• Высокое качество — текстуры чище, без ряби и мерцания. На современных видеокартах стоит около 1–2% FPS.\n" +
                "• Качество — стоит по умолчанию.\n" +
                "• Производительность / Высокая производительность — драйвер «экономит» на текстурах: +1–3% FPS, но текстуры могут мерцать. " +
                "Выбор спидранеров и тех, кому важен каждый кадр.\n\n" +
                "Где найти вручную:\n• " + WhereCp + "«Фильтрация текстур — качество»\n• " + WhereApp + "«Фильтрация текстур — качество»",
                C("Высокое качество — лучшая картинка", TexQuality, 0xFFFFFFF6),
                C("Качество (по умолчанию)", TexQuality, 0),
                C("Производительность", TexQuality, 10),
                C("Высокая производительность — для спидрана", TexQuality, 20)),

            Ctl("aniso", "Картинка", "Анизотропная фильтрация",
                "Что делает: делает чёткими текстуры, которые видны под углом и вдали — дорогу, пол, землю. Без неё они размываются.\n\n" +
                "16x на современных видеокартах почти не стоит FPS. Некоторые игры на DirectX 12 эту настройку драйвера игнорируют — " +
                "тогда ставь 16x в настройках самой игры.\n\n" +
                "Где найти вручную:\n• " + WhereCp + "«Анизотропная фильтрация»\n• " + WhereApp + "«Анизотропная фильтрация»",
                C("Решает игра (по умолчанию)", AnisoMode, 0),
                C("Выкл", AnisoMode, 1, AnisoLevel, 1),
                C("4x", AnisoMode, 1, AnisoLevel, 4),
                C("8x", AnisoMode, 1, AnisoLevel, 8),
                C("16x — самые чёткие текстуры вдали", AnisoMode, 1, AnisoLevel, 16)),

            Ctl("vsync", "Картинка", "Вертикальная синхронизация (V-Sync)",
                "Что делает: подгоняет вывод кадров под частоту монитора.\n\n" +
                "• Выкл — минимальная задержка и максимум FPS, но бывают «разрывы» картинки. Выбор спидранеров и киберспортсменов.\n" +
                "• Вкл — без разрывов, но задержка больше.\n" +
                "• С монитором G-SYNC обычно ставят: G-SYNC вкл + V-Sync вкл в драйвере + ограничение FPS чуть ниже частоты монитора.\n" +
                "• В VR не важно: шлем синхронизирует кадры сам.\n\n" +
                "Где найти вручную:\n• " + WhereCp + "«Вертикальный синхроимпульс»\n• " + WhereApp + "«Вертикальная синхронизация»",
                C("Решает игра (по умолчанию)", VSync, 0x60925292),
                C("Выкл — минимум задержки", VSync, 0x08416747),
                C("Вкл — без разрывов картинки", VSync, 0x47814940)),

            Ctl("dlss", "DLSS", "DLSS 4.5: всегда новейшая модель",
                "Что делает: в играх, где есть DLSS, драйвер подменяет старую версию DLSS на самую новую из драйвера " +
                "(в новых драйверах — DLSS 4.5 или новее): Super Resolution (апскейл), Ray Reconstruction (трассировка лучей) и Frame Generation (генерация кадров).\n\n" +
                "Новая модель даёт более чёткую и стабильную картинку, особенно в режимах DLSS «Производительность» и «Баланс».\n\n" +
                "• Работает только в играх, где DLSS уже есть. В игру без DLSS его не добавить.\n" +
                "• В самой игре DLSS всё равно нужно включить.\n" +
                "• В VR DLSS есть только в части игр (например, MSFS, No Man's Sky).\n\n" +
                "Где найти вручную:\n• NVIDIA App → «Графика» → «Замена модели DLSS» (DLSS Override)\n" +
                "• В старой Панели управления NVIDIA этого нет. Все такие скрытые настройки видно в программе NVIDIA Profile Inspector.",
                C("Выкл — модель выбирает игра (по умолчанию)", SrOn, 0, SrPreset, 0, RrOn, 0, RrPreset, 0, FgOn, 0, FgPreset, 0, SlOn, 0),
                C("Вкл — самая новая модель из драйвера", SrOn, 1, SrPreset, Latest, RrOn, 1, RrPreset, Latest, FgOn, 1, FgPreset, Latest, SlOn, 1)),

            Ctl("dlaa", "DLSS", "DLAA — максимальное качество вместо DLSS",
                "Что делает: когда в игре включён DLSS, драйвер переводит его в режим DLAA — без уменьшения разрешения, только сглаживание от NVIDIA.\n\n" +
                "Картинка самая чёткая, но FPS меньше, чем с обычным DLSS (примерно как без DLSS).\n" +
                "Подходит, если FPS и так хватает и хочется максимальной картинки. Для VR обычно не нужно — там важнее FPS.\n\n" +
                "Где найти вручную:\n• NVIDIA App → «Графика» → «Замена модели DLSS» → режим Super Resolution → DLAA\n" +
                "• В программе NVIDIA Profile Inspector: «Override DLSS mode to be DLAA»",
                C("Выкл — режим выбираешь в игре (по умолчанию)", Dlaa, 0),
                C("Вкл — всегда DLAA", Dlaa, 1))
        };

        // Готовые профили: номер варианта для каждой настройки по порядку
        // (питание, задержка, кэш, потоки, текстуры, анизотропная, V-Sync, DLSS, DLAA)
        public static readonly string[] PresetNames = {
            "Лучшая картинка",
            "Баланс — рекомендую",
            "Больше FPS, текстуры проще",
            "Спидран / киберспорт — минимум задержки",
            "Всё как в драйвере по умолчанию"
        };
        public static readonly int[][] Presets = {
            new[] { 2, 1, 1, 0, 0, 4, 0, 1, 1 },
            new[] { 2, 1, 1, 0, 0, 4, 0, 1, 0 },
            new[] { 2, 1, 1, 1, 3, 0, 0, 1, 0 },
            new[] { 2, 1, 1, 1, 3, 0, 1, 1, 0 },
            new[] { 0, 0, 0, 0, 1, 0, 0, 0, 0 }
        };
        // Что важно знать о профиле — строкой под списком. Выгода и цена, без обещаний (пусто — ничего особенного)
        public static readonly string[] PresetHints = {
            "",
            "",
            "Выигрыш — около 1–3% FPS. Минус — текстуры могут мерцать: фильтрация стоит на «Высокая производительность».",
            "Текстуры как в «Больше FPS, текстуры проще» (могут мерцать). V-Sync выключен: меньше задержка, но возможны разрывы картинки.",
            ""
        };

        public static NvControl Find(string key) { return Controls.First(c => c.Key == key); }

        public static string Short(string text)
        {
            int i = text.IndexOf(" — ", StringComparison.Ordinal);
            if (i < 0) i = text.IndexOf(" (", StringComparison.Ordinal);
            return i > 0 ? text.Substring(0, i) : text;
        }

        public static uint Effective(Dictionary<uint, NvValue> st, uint id)
        {
            NvValue v;
            if (st != null && st.TryGetValue(id, out v) && v.Status == 0) return v.Value;
            uint d;
            return Defaults.TryGetValue(id, out d) ? d : 0;
        }

        // Какой вариант сейчас стоит; -1 — своё значение
        public static int CurrentIndex(NvControl c, Dictionary<uint, NvValue> st)
        {
            for (int i = 0; i < c.Choices.Count; i++)
                if (c.Choices[i].Values.All(kv => Effective(st, kv.Key) == kv.Value)) return i;
            return -1;
        }

        public static IEnumerable<uint> AllIds()
        {
            return Controls.SelectMany(c => c.Choices.SelectMany(ch => ch.Values.Keys)).Distinct();
        }

        // Текущие значения; null — если NVIDIA нет
        public static Dictionary<uint, NvValue> GetState()
        {
            if (!NvDrsSession.Available) return null;
            try
            {
                using (var s = new NvDrsSession())
                {
                    var res = new Dictionary<uint, NvValue>();
                    foreach (var id in AllIds())
                    {
                        uint v; bool pre;
                        int st = s.GetDword(id, out v, out pre);
                        res[id] = new NvValue { Status = st, Value = v, Predefined = pre };
                    }
                    return res;
                }
            }
            catch { return null; }
        }

        public static void Apply(List<KeyValuePair<NvControl, NvChoice>> changes)
        {
            Log.Head("Настройки NVIDIA");
            if (!NvDrsSession.Available) { Log.Bad("Не нашёл драйвер NVIDIA — эта кнопка только для видеокарт NVIDIA."); return; }
            if (!Util.IsAdmin()) { Log.Bad("Чтобы менять настройки драйвера NVIDIA, нужны права администратора: перезапусти программу и нажми «Да»."); return; }

            var before = GetState();
            var b = Backup.Load();
            if (!b.Ready(Log.Warn)) return;
            var begin = Log.Begin();
            try
            {
                using (var s = new NvDrsSession())
                {
                    foreach (var ch in changes)
                    {
                        var c = ch.Key;
                        int oldIdx = CurrentIndex(c, before);
                        string oldText = oldIdx >= 0 ? Short(Lang.T(c.Choices[oldIdx].Text)) : Lang.T("своё значение");
                        bool ok = true;
                        foreach (var kv in ch.Value.Values)
                        {
                            if (!b.Nvidia.Any(e => e.Id == kv.Key))
                            {
                                uint v; bool pre;
                                int st0 = s.GetDword(kv.Key, out v, out pre);
                                b.Nvidia.Add(new NvEntry { Group = c.Group, Id = kv.Key, Name = c.Title, Had = st0 == 0 && !pre, Value = v });
                            }
                            int st = s.SetDword(kv.Key, kv.Value);
                            if (st != 0) { ok = false; Log.Warn(string.Format("{0}: драйвер не принял значение (код {1})", c.Title, st)); }
                        }
                        if (ok) Log.Ok(Lang.T(c.Title) + ": " + oldText + " → " + Short(Lang.T(ch.Value.Text)));
                    }
                    b.Save();
                    s.Save();
                }
            }
            catch (Exception ex) { Log.Bad("Ошибка NVIDIA: " + ex.Message); return; }

            if (!Log.Finish(begin)) return;
            if (changes.Any(ch => ch.Key.Key == "dlss" && ch.Value.Values.ContainsKey(SrOn) && ch.Value.Values[SrOn] == 1))
            {
                Log.Tip("DLSS: во всех играх, где есть DLSS, теперь работает самая новая модель из драйвера — DLSS 4.5 или новее. В игре включи DLSS в режиме «Качество» или DLAA — это лучшая картинка.");
                Log.Tip("В игру без DLSS его добавить нельзя — это делает разработчик игры.");
            }
            Log.Tip("Сочные цвета на мониторе: Панель управления NVIDIA → Дисплей → «Регулировка параметров цвета рабочего стола» → «Цифровая интенсивность» 60–70%. Её NVIDIA не даёт менять программам, поэтому только вручную.");
            Log.Tip("Перезапусти игры, чтобы настройки подхватились. Любую настройку можно вернуть кнопкой «Вернуть как было».");
        }

        // Возвращает записи, которые не удалось вернуть
        public static List<NvEntry> Restore(List<NvEntry> entries)
        {
            var failed = new List<NvEntry>();
            var known = new HashSet<uint>(AllIds());
            entries = entries.Where(e => e.Id >= 0 && e.Id <= uint.MaxValue && known.Contains((uint)e.Id)).ToList();   // только настройки, которые меняет программа
            if (entries.Count == 0) return failed;
            if (!NvDrsSession.Available) throw new InvalidOperationException("драйвер NVIDIA не найден");
            using (var s = new NvDrsSession())
            {
                foreach (var e in entries)
                {
                    int st = e.Had ? s.SetDword((uint)e.Id, unchecked((uint)e.Value)) : s.RestoreDefault((uint)e.Id);
                    if (st != 0 && st != NvDrsSession.NotFound) failed.Add(e);
                }
                s.Save();
            }
            return failed;
        }
    }
}
