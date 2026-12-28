using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace VrOptimizer
{
    // Результаты действий показываем в отдельном окне, а не в строке «Результат».
    // Строки берутся из того же Log, что и раньше: текст не меняется, меняется только показ.

    // Одна строка результата: вид (ok, warn, bad, tip, dim, info) и текст
    class CheckLine
    {
        public readonly string Kind, Text;
        public CheckLine(string kind, string text) { Kind = kind; Text = text; }
    }

    // Раздел результата: заголовок и его строки
    class CheckSection
    {
        public string Title = "";
        public readonly List<CheckLine> Lines = new List<CheckLine>();
    }

    // Собирает строки вывода по разделам: заголовок (head) начинает новый раздел
    class ResultCollector
    {
        public readonly List<CheckSection> Sections = new List<CheckSection>();
        CheckSection current;

        public void Add(string text, string kind)
        {
            lock (Sections)
            {
                if (kind == "head")
                {
                    current = new CheckSection { Title = text ?? "" };
                    Sections.Add(current);
                    return;
                }
                if (current == null) { current = new CheckSection(); Sections.Add(current); }
                current.Lines.Add(new CheckLine(kind ?? "info", text ?? ""));
            }
        }

        public bool HasLines
        {
            get
            {
                lock (Sections)
                {
                    foreach (var s in Sections) if (s.Lines.Count > 0) return true;
                    return false;
                }
            }
        }
    }

    static class CheckReport
    {
        // Запускает проверку и собирает её строки по разделам
        public static List<CheckSection> Capture(Action run)
        {
            var c = new ResultCollector();
            var old = Log.Sink;
            Log.Sink = c.Add;
            try { run(); }
            finally { Log.Sink = old; }
            return c.Sections;
        }

        // Заголовок окна — первый раздел вывода: его убираем из карточек, чтобы не повторялся
        public static string TakeTitle(List<CheckSection> sections, string fallback)
        {
            if (sections.Count > 0 && !string.IsNullOrEmpty(sections[0].Title))
            {
                string t = sections[0].Title;
                sections[0].Title = "";
                return t;
            }
            return fallback;
        }

        // Одна серая строка до первого раздела («Windows 11 Home — компьютер») — это подзаголовок окна, а не карточка. null — такой нет
        public static string Subtitle(List<CheckSection> sections)
        {
            var s = sections.FirstOrDefault();
            return s != null && string.IsNullOrEmpty(s.Title) && s.Lines.Count == 1 && s.Lines[0].Kind == "dim" ? s.Lines[0].Text : null;
        }

        // Разделы, которые станут карточками: без подзаголовка, без пустых и без «Итога» — он написан слева крупно
        public static List<CheckSection> Cards(List<CheckSection> sections)
        {
            return sections.Skip(Subtitle(sections) != null ? 1 : 0).Where(s => s.Lines.Count > 0 && s.Title != "Итог").ToList();
        }

        public static int Count(IEnumerable<CheckSection> sections, string kind) { return sections.Sum(s => s.Lines.Count(l => l.Kind == kind)); }

        // Самое плохое, что есть в разделах. null — только сведения и советы
        public static Outcome? State(IEnumerable<CheckSection> sections)
        {
            if (Count(sections, "bad") > 0) return Outcome.Failed;
            if (Count(sections, "warn") > 0) return Outcome.Partly;
            return Count(sections, "ok") > 0 ? Outcome.Good : (Outcome?)null;
        }

        // Чем закончилось действие: такие заголовки пишет Log.Finish
        static readonly Dictionary<string, Outcome> Ends = new Dictionary<string, Outcome>
        {
            { "Готово!", Outcome.Good }, { "Готово, но не всё получилось", Outcome.Partly }, { "Менять нечего", Outcome.Good }, { "Не получилось", Outcome.Failed }
        };

        // Итог для карточки слева: словами и значком. check — это проверка, а не действие
        public static string Verdict(List<CheckSection> sections, bool check, out Outcome? state)
        {
            var end = sections.LastOrDefault(s => Ends.ContainsKey(s.Title));
            if (end != null) { state = Ends[end.Title]; return end.Title; }
            state = State(Cards(sections));
            switch (state)
            {
                case Outcome.Failed: return check ? "Нужно исправить" : "Не всё получилось";
                case Outcome.Partly: return check ? "Можно лучше" : "Есть замечания";
                case Outcome.Good: return check ? "Всё в порядке" : "Готово!";
                default: return "Сведения";
            }
        }

        // Что написать на свёрнутой карточке: самое важное из раздела одной строкой
        public static string Brief(CheckSection s)
        {
            var main = s.Lines.FirstOrDefault(l => l.Kind == "bad") ?? s.Lines.FirstOrDefault(l => l.Kind == "warn") ?? s.Lines.FirstOrDefault(l => l.Kind == "ok" || l.Kind == "info");
            if (main != null) return Lang.T(main.Text);
            var plain = s.Lines.Where(l => l.Kind == "dim").Take(3).Select(l => Lang.T(l.Text)).ToList();
            return plain.Count > 0 ? string.Join("  ·  ", plain) : Lang.F("Советов: {0}", s.Lines.Count);
        }

        // Значок раздела
        public static string Icon(string title)
        {
            switch (title)
            {
                case "Видеокарта — самое важное для игр и VR": return Glyph.Display;
                case "Процессор": return Glyph.Chip;
                case "Оперативная память": return Glyph.Memory;
                case "Питание": return Glyph.Power;
                case "Настройки Windows": return Glyph2.Windows;
                case "Сеть — для онлайн-игр и беспроводного VR": return Glyph.Network;
                case "Что сейчас занимает память": return Glyph.Apps;
                case "Безопасность": return Glyph.Shield;
                case "Советы для игр": return Glyph2.Bulb;
                case "Советы для VR": return Glyph2.Bulb;
                case "VR-программы": case "SteamVR": case "Meta Horizon Link": case "Virtual Desktop": case "OpenXR": return Glyph.View;
                case "Шлем не найден": case "Среда OpenXR не определена": case "Серьёзных проблем не найдено": return Glyph.View;
                case "Кабель к роутеру медленнее 1 Гбит/с": case "ПК подключён к роутеру кабелем": case "Диапазон Wi-Fi не определён": case "Wi-Fi 2,4 ГГц — слишком медленно для VR": case "Диапазон Wi-Fi подходит": return Glyph.Network;
                case "Стример не запущен": return Glyph.Video;
                case "Схему питания не удалось прочитать": case "Схема питания экономит энергию": return Glyph.Power;
                case "Ноутбук работает от батареи": return Glyph.Battery;
                case "Видеокарта не опрошена": case "Видеокарта перегревается": case "Видеокарта работает на полную": return Glyph.Display;
                case "Видеокарта упирается в лимит мощности": return Glyph.Display;
                case "Память не измерена": case "Мало свободной памяти": return Glyph.Memory;
                case "Готово!": case "Менять нечего": case "Готово, но не всё получилось": case "Не получилось": case "Что дальше": return Glyph.List;
                default: return Glyph.Info;
            }
        }

        // Название раздела программы, как в меню слева
        public static string PageName(string page)
        {
            switch (page)
            {
                case "nvidia": return "NVIDIA";
                case "amd": return "AMD";
                case "vr": return "VR";
                case "memory": return "Память";
                case "boost": return "Ускорение";
                case "oc": return "Разгон и охлаждение";
                case "laptop": return "Ноутбук";
                default: return "Профили игр";
            }
        }

        // Есть ли этот раздел в меню на этом компьютере
        internal static bool HasPage(string page)
        {
            return page == "nvidia" ? GpuVendor.ShowNvidia : page == "amd" ? GpuVendor.IsAmd : page == "oc" ? !Laptop.IsLaptop : page != "laptop" || Laptop.IsLaptop;
        }

        // Какой раздел программы назван в строке («Выключи в разделе «Ускорение»»), на русском или языке программы; null — никакой.
        // Названия из одного общего слова (NVIDIA, VR, «Память») считаются, только если рядом стоит «раздел»
        public static string PageIn(string text)
        {
            string found = null;
            int first = int.MaxValue;
            foreach (var p in new[] { "nvidia", "amd", "vr", "memory", "laptop", "boost", "profiles", "oc" })
            {
                if (!HasPage(p)) continue;
                bool common = p != "boost" && p != "profiles" && p != "oc";
                foreach (var name in new[] { PageName(p), Lang.T(PageName(p)) }.Distinct())
                {
                    string n = Regex.Escape(name);
                    var m = Regex.Match(text, @"\b([Рр]аздел\w*|[Рр]озділ\w*|[Ss]ection|Bereich)\s+[«„]?" + n + @"\b|\b" + n + @"[»“]?[ -]([Ss]ection|Bereich)\b" + (common ? "" : "|[«„]" + n + "[»“]"));
                    if (m.Success && m.Index < first) { first = m.Index; found = p; }
                }
            }
            return found;
        }

        // Для каждой строки раздела — куда ведёт кнопка под ней (null — кнопки нет). Один и тот же раздел назван несколько раз — кнопка одна,
        // под последней из этих строк. from — раздел, из которого открыли окно: в него кнопка не нужна
        public static string[] Pages(CheckSection s, string from)
        {
            var res = s.Lines.Select(l => l.Kind == "bad" || l.Kind == "warn" || l.Kind == "tip" ? PageIn(l.Text) : null).ToArray();
            for (int i = 0; i < res.Length; i++) if (res[i] != null && (res[i] == from || res.Skip(i + 1).Contains(res[i]))) res[i] = null;
            return res;
        }

        // Значки для копирования текста — те же, что в окне вывода программы
        public static string Prefix(string kind)
        {
            switch (kind)
            {
                case "ok": return "✔  ";
                case "warn": return "⚠  ";
                case "bad": return "✖  ";
                case "tip": return "→  ";
                default: return "";
            }
        }

        // Весь текст с заголовками и значками, как в окне вывода: для кнопки «Скопировать текст» и для отчёта разработчику
        public static string PlainText(IEnumerable<CheckSection> sections)
        {
            var sb = new StringBuilder();
            foreach (var s in sections)
            {
                if (!string.IsNullOrEmpty(s.Title)) sb.AppendLine(Lang.T(s.Title));
                foreach (var l in s.Lines) sb.AppendLine(Prefix(l.Kind) + Lang.T(l.Text));
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }
    }
}
