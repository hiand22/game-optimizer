using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Проверка переводов: каждый текст, который программа показывает человеку, переведён на все языки.
    //
    // Тексты берутся не из списка, а из самой программы: проверка читает её код (IL) и собирает то, что уходит в «Результат»,
    // в окна с вопросами и в подписи. Склейка "Закрыто: " + имя становится «Закрыто: X», string.Format и «условие ? а : б»
    // разбираются так же. Поэтому новое сообщение без строки в Lang.cs она найдёт сама.
    static class LangTests
    {
        // Знаки внутри собранного текста: неизвестное значение, число, аргумент метода и поле (за ними — номер), «показано мимо Lang.T»
        const char Any = '\u0001', Num = '\u0002', Arg = '\u0003', Fld = '\u0004', Raw = '\u0005';
        const int FldBase = 0x4E00, MaxTexts = 300, MaxShapes = 40, MaxPasses = 7;
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        // Эти тексты человек не видит: самопроверка (ещё и все классы …Tests), снимки окон
        // и ошибки чтения 3D-моделей (вместо сломанного файла молча берётся своя модель)
        static readonly string[] NotForUser = { "Program.Main", "MainForm.SelfTest", "MainForm.WindowTests", "MainForm.Screenshots", "MainForm.DlssShots",
            "FbxReader", "Lang..cctor" };

        // Что известно о значении в коде
        class Val
        {
            public List<string> T;               // возможные тексты (null — не текст или неизвестно)
            public List<string> From;            // это готовый перевод: из каких текстов он получен
            public Dictionary<int, Val> Items;   // массив или список, собранный здесь же
            public int N = -1;                   // число: место в массиве
            public MethodBase Fn;                // метод, на который указывает делегат
            public FieldInfo Of;                 // поле со списком текстов
            public bool Row;                     // строка таблицы (string[][]) из этого поля
            public Type Ty;                      // создан здесь же: какой это элемент окна
            public int Out = -1, Loc = -1;       // out-параметр (номер аргумента); адрес переменной — туда вернётся чужой out-параметр
            public FieldInfo At;                 // то же для поля
            public Val Address(int loc, FieldInfo at) { return new Val { T = T, Items = Items, Fn = Fn, Of = Of, Row = Row, Ty = Ty, Loc = loc, At = at }; }
        }

        class State { public List<Val> S = new List<Val>(); public Val[] L; }   // стек и переменные

        public class Lost { public string Where, Text, Why; }

        static readonly OpCode[] one = new OpCode[256], two = new OpCode[256];
        static List<object> fields;                              // поля с текстами и столбцы таблиц (поле и номер)
        static List<string> places;                              // где текст показан мимо Lang.T
        static Dictionary<FieldInfo, MethodBase> lambdas;        // функции вида x => …, которые компилятор хранит в поле
        static Dictionary<object, HashSet<string>> shapes;       // метод или поле → в каких фразах показывается его аргумент или значение
        static Dictionary<object, List<string>> returns;         // что возвращает метод (и что пишет в свой out-параметр)
        static Dictionary<object, Type> made;                    // какой элемент окна лежит в поле или возвращается из метода
        static Dictionary<string, Lost> shown;                   // всё, что попало на экран
        static bool changed, collect, asked;                     // asked — текст явно отдан в Lang.T
        static string where;

        static LangTests()
        {
            foreach (var f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var op = (OpCode)f.GetValue(null);
                ushort v = unchecked((ushort)op.Value);
                if (op.Size == 1) one[v] = op; else if ((v >> 8) == 0xFE) two[v & 0xFF] = op;
            }
        }

        // Самопроверка: сначала на образце с пропусками — ловит ли проверка их вообще, потом вся программа
        public static void Run(Action<bool, string> check)
        {
            var sample = Find(new[] { typeof(LangTestsSample), typeof(Log) }).Select(x => x.Text).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var expected = LangTestsSample.Lost.OrderBy(x => x, StringComparer.Ordinal).ToList();
            check(sample.SequenceEqual(expected), "lang texts: sample with gaps — found " + string.Join(" | ", sample));

            var lost = Find(typeof(LangTests).Assembly.GetTypes().Where(t => t != typeof(LangTestsSample)));
            check(lost.Count == 0, "lang texts: everything shown on screen has uk, en and de — " + Shown.Count + " texts, untranslated: " + lost.Count +
                string.Concat(lost.Take(200).Select(x => "\r\n     " + x.Where + ": «" + x.Text.Replace("\n", "\\n") + "» → " + x.Why.Replace("\n", "\\n"))));
            check(Shown.Count > 2000, "lang texts: the program was really read — " + Shown.Count + " texts");
        }

        public static ICollection<Lost> Shown { get { return shown.Values; } }

        public static bool HasRussian(string s) { return Regex.IsMatch(s, "[А-Яа-яЁёІіЇїЄєҐґ]"); }

        // Тексты без перевода во всех классах программы
        public static List<Lost> Find(IEnumerable<Type> types)
        {
            fields = new List<object>();
            places = new List<string>();
            lambdas = new Dictionary<FieldInfo, MethodBase>();
            shapes = new Dictionary<object, HashSet<string>>();
            returns = new Dictionary<object, List<string>>();
            made = new Dictionary<object, Type>();
            shown = new Dictionary<string, Lost>();
            var methods = new List<KeyValuePair<string, MethodBase>>();
            foreach (var t in types)
                foreach (var m in t.GetMethods(All).Cast<MethodBase>().Concat(t.GetConstructors(All)))
                    methods.Add(new KeyValuePair<string, MethodBase>(Place(m), m));
            // несколько проходов: сначала узнаём, какие методы и поля показывают свой текст, на последнем собираем сами тексты
            int pass = 0;
            do
            {
                collect = !changed && pass > 0 || pass == MaxPasses - 1;
                changed = false;
                foreach (var m in methods) { where = m.Key; Read(m.Value); }
                pass++;
            } while (!collect);

            var lost = new List<Lost>();
            string old = Lang.Code;
            try
            {
                foreach (string code in new[] { "en", "de", "uk" })
                {
                    Lang.UseForTest(code);
                    foreach (var x in shown.Values.Where(x => x.Why == null))
                    {
                        string s = Lang.T(x.Text);
                        // в украинском ищем буквы, которых в нём нет: ы, э, ъ, ё
                        if (code == "uk" ? Regex.IsMatch(s, "[ыэъёЫЭЪЁ]") : HasRussian(s)) x.Why = code + ": " + s;
                    }
                }
            }
            finally { Lang.UseForTest(old); }
            lost.AddRange(shown.Values.Where(x => x.Why != null));
            return lost;
        }

        // «Класс.Метод»: у вложенных функций — метод, в котором они написаны
        static string Place(MethodBase m)
        {
            var t = m.DeclaringType;
            while (t.DeclaringType != null && t.Name.StartsWith("<")) t = t.DeclaringType;
            var x = Regex.Match(m.Name, "^<(.+?)>");
            return t.FullName.Replace("VrOptimizer.", "").Replace('+', '.') + "." + (x.Success ? x.Groups[1].Value : m.Name);
        }

        static Val Text(string t) { return new Val { T = new List<string> { t } }; }
        static List<string> Texts(Val v) { return v == null || v.T == null || v.T.Count == 0 ? new List<string> { Any.ToString() } : v.T; }
        static List<string> Few(IEnumerable<string> x) { return x.Distinct().Take(MaxTexts).ToList(); }

        // Список вместо строки — все его строки
        static Val AsText(Val v)
        {
            if (v == null || v.T != null) return v;
            if (v.Of != null) return Text(Token(v.Of));
            if (v.Items == null || v.Items.Count == 0) return v;
            return new Val { T = Few(v.Items.Values.Where(x => !ReferenceEquals(x, v)).SelectMany(x => Texts(AsText(x)))) };
        }

        // Склейка: каждый вариант каждого куска встречается хотя бы раз, все сочетания не перебираем
        static Val Join(IEnumerable<Val> parts)
        {
            var t = parts.Select(p => Texts(p)).ToList();
            int n = t.Count == 0 ? 0 : t.Max(x => x.Count);
            return new Val { T = Few(Enumerable.Range(0, n).Select(i => string.Concat(t.Select(x => x[i % x.Count])))) };
        }

        // Две ветки кода сошлись: возможны значения из обеих
        static Val Either(Val a, Val b)
        {
            if (ReferenceEquals(a, b)) return a;
            a = a ?? new Val(); b = b ?? new Val();
            var r = new Val { Items = a.Items ?? b.Items, Of = a.Of ?? b.Of, Row = a.Row || b.Row, Fn = a.Fn ?? b.Fn, Ty = a.Ty == b.Ty ? a.Ty : null, N = a.N == b.N ? a.N : -1 };
            if (a.Items != null && b.Items != null)
            {
                r.Items = new Dictionary<int, Val>(a.Items);
                foreach (var kv in b.Items) { Val o; r.Items[kv.Key] = r.Items.TryGetValue(kv.Key, out o) ? Either(o, kv.Value) : kv.Value; }
            }
            // «путь ? как есть : Lang.T(текст)» — код сам решает, что переводить: вариант «как есть» не ошибка
            if (a.From != null || b.From != null) r.From = (a.From ?? b.From).Union(b.From ?? a.From).ToList();
            if (a.T != null || b.T != null) r.T = Few(Texts(a).Concat(Texts(b)).Where(x => r.From == null || !r.From.Contains(x)));
            return r;
        }

        static State Copy(State s) { return new State { S = new List<Val>(s.S), L = (Val[])s.L.Clone() }; }
        static State Merge(State a, State b)
        {
            if (a == null) return Copy(b);
            var r = new State { L = new Val[a.L.Length] };
            for (int i = 0; i < Math.Min(a.S.Count, b.S.Count); i++) r.S.Add(Either(a.S[i], b.S[i]));
            for (int i = 0; i < r.L.Length; i++) r.L[i] = a.L[i] == null ? b.L[i] : b.L[i] == null ? a.L[i] : Either(a.L[i], b.L[i]);
            return r;
        }

        static string Token(object f)
        {
            int id = fields.IndexOf(f);
            if (id < 0) { id = fields.Count; fields.Add(f); }
            return Fld.ToString() + (char)(FldBase + id);
        }

        // ---------- что показано

        // Значение попало на экран: через перевод или мимо него (raw)
        static void Show(MethodBase m, Val v, bool raw = false)
        {
            v = AsText(v);
            if (v == null || v.T == null) return;
            string mark = "";
            if (raw)
            {
                if (!places.Contains(where)) places.Add(where);
                mark = Raw.ToString() + (char)(FldBase + places.IndexOf(where));
            }
            foreach (string t in v.T) ShowText(m, mark + t, HasRussian(t));
        }

        static bool Hidden(string place)
        {
            string type = place.Substring(0, place.IndexOf('.'));
            return type.EndsWith("Tests") || NotForUser.Contains(type) || NotForUser.Contains(place);
        }

        static void ShowText(MethodBase m, string t, bool russian)
        {
            if (Hidden(where) && !(asked && where == "Program.Main")) return;   // в Main проверки вперемешку с окнами: смотрим то, что идёт через Lang.T
            // значение поля: всё, что в него записывают, видно в такой же фразе
            foreach (char id in Regex.Matches(t, Fld + "(.)").Cast<Match>().Select(x => x.Groups[1].Value[0]).Distinct())
                Remember(fields[id - FldBase], Regex.Replace(Regex.Replace(t, Arg + ".", Any.ToString()), Fld + "(.)", x => x.Groups[1].Value[0] == id ? Arg + "0" : Any.ToString()));
            t = Regex.Replace(t, Fld + ".", Any.ToString());
            // аргумент метода: то же самое для всех, кто этот метод вызывает
            if (t.IndexOf(Arg) >= 0) Remember(m, t);
            t = Regex.Replace(t, Arg + ".", Any.ToString());
            if (!collect || !russian || t.Contains(": ,")) return;   // «Видеокарта: , …» — пустой кусок склейки, в программе так не бывает
            string by = t[0] == Raw ? places[t[1] - FldBase] : null;
            t = (by == null ? t : t.Substring(2)).Replace(Any.ToString(), "X").Replace(Num.ToString(), "7");
            shown[where + "|" + by + "|" + t] = new Lost { Where = where, Text = t, Why = by == null ? null : "показано без Lang.T: " + by };
        }

        static void Remember(object key, string shape)
        {
            HashSet<string> set;
            if (!shapes.TryGetValue(key, out set)) shapes[key] = set = new HashSet<string>();
            if (shape.Length < 1500 && set.Count < MaxShapes && set.Add(shape)) changed = true;
        }

        // Подставить значения во фразу; russian — есть ли русские буквы в самих значениях (фразу без них уже проверили)
        static IEnumerable<KeyValuePair<string, bool>> Put(string shape, Val[] args)
        {
            var parts = new List<List<string>>();
            var isArg = new List<bool>();
            for (int i = 0; i < shape.Length; )
            {
                if (shape[i] == Arg) { int n = shape[i + 1] - '0'; parts.Add(Texts(n < args.Length ? AsText(args[n]) : null)); isArg.Add(true); i += 2; }
                else { int j = shape.IndexOf(Arg, i); if (j < 0) j = shape.Length; parts.Add(new List<string> { shape.Substring(i, j - i) }); isArg.Add(false); i = j; }
            }
            int count = parts.Count == 0 ? 0 : parts.Max(p => p.Count);
            for (int k = 0; k < count; k++)
            {
                var sb = new StringBuilder();
                bool russian = false;
                for (int i = 0; i < parts.Count; i++) { string s = parts[i][k % parts[i].Count]; sb.Append(s); if (isArg[i] && HasRussian(s)) russian = true; }
                yield return new KeyValuePair<string, bool>(sb.ToString(), russian);
            }
        }

        static void Apply(MethodBase m, object key, Val[] args)
        {
            HashSet<string> set;
            if (!shapes.TryGetValue(key, out set)) return;
            string own = key is MethodBase ? null : Token(key);   // поле дописывают к самому себе — по кругу не ходим
            foreach (string s in set.ToList())
                foreach (var t in Put(s, args))
                    if (own == null || !t.Key.Contains(own)) ShowText(m, t.Key, t.Value);
        }

        // В поле записали значение. У таблицы каждый столбец показывают по-своему: ключ, название, единица
        static void Store(MethodBase m, FieldInfo f, Val v)
        {
            Apply(m, f, new[] { v });
            if (v.Items == null || !IsTable(f)) return;
            var rows = v.Items.Values.Where(x => x != null && x.Items != null).ToList();
            if (rows.Count == 0) rows.Add(v);
            foreach (int n in rows.SelectMany(r => r.Items.Keys).Distinct())
                Apply(m, Tuple.Create(f, n), new[] { new Val { T = Few(rows.Where(r => r.Items.ContainsKey(n)).SelectMany(r => Texts(AsText(r.Items[n])))) } });
        }

        static bool IsTable(FieldInfo f) { return typeof(IEnumerable<string[]>).IsAssignableFrom(f.FieldType); }

        // ---------- чтение кода метода

        static void Read(MethodBase m)
        {
            var body = m.GetMethodBody();
            if (body == null) return;
            byte[] il = body.GetILAsByteArray();
            Type[] ta = m.DeclaringType.IsGenericType ? m.DeclaringType.GetGenericArguments() : null;
            Type[] ma = m.IsGenericMethod ? m.GetGenericArguments() : null;
            var waiting = new Dictionary<int, State>();   // куда ещё придут переходы и с чем
            var pars = m.GetParameters();
            int shift = m.IsStatic ? 0 : 1, args0 = body.LocalVariables.Count;
            var seen = new Val[args0 + shift + pars.Length];   // переменные, за ними — аргументы: им тоже присваивают (title = Lang.T(title))
            if (shift == 1) seen[args0] = new Val { Ty = m.DeclaringType };
            for (int i = 0; i < pars.Length; i++)
            {
                var pt = pars[i].ParameterType;
                seen[args0 + shift + i] = IsOut(pars[i]) ? new Val { Out = shift + i } : HoldsTexts(pt) ? Text(Arg.ToString() + (char)('0' + shift + i)) : Made(null, pt);
            }
            var cur = new State { L = (Val[])seen.Clone() };
            var result = new List<string>();
            var outs = new Dictionary<int, List<string>>();
            int pc = 0;
            while (pc < il.Length)
            {
                int at = pc;
                State came;
                if (waiting.TryGetValue(at, out came)) { cur = Merge(cur, came); waiting.Remove(at); }
                foreach (var c in body.ExceptionHandlingClauses)
                    if (c.HandlerOffset == at)
                    {
                        cur = new State { L = (Val[])seen.Clone() };
                        if (c.Flags != ExceptionHandlingClauseOptions.Finally && c.Flags != ExceptionHandlingClauseOptions.Fault) cur.S.Add(null);
                    }
                if (cur == null) cur = new State { L = (Val[])seen.Clone() };

                OpCode op = il[pc++] == 0xFE ? two[il[pc++]] : one[il[pc - 1]];
                int operand = 0;
                var targets = new List<int>();
                switch (op.OperandType)
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget: targets.Add(pc + 1 + (sbyte)il[pc]); pc += 1; break;
                    case OperandType.ShortInlineI: operand = (sbyte)il[pc]; pc += 1; break;
                    case OperandType.ShortInlineVar: operand = il[pc]; pc += 1; break;
                    case OperandType.InlineVar: operand = BitConverter.ToUInt16(il, pc); pc += 2; break;
                    case OperandType.InlineI8: case OperandType.InlineR: pc += 8; break;
                    case OperandType.InlineBrTarget: targets.Add(pc + 4 + BitConverter.ToInt32(il, pc)); pc += 4; break;
                    case OperandType.InlineSwitch:
                        int count = BitConverter.ToInt32(il, pc), end = pc + 4 + 4 * count;
                        for (pc += 4; pc < end; pc += 4) targets.Add(end + BitConverter.ToInt32(il, pc));
                        break;
                    default: operand = BitConverter.ToInt32(il, pc); pc += 4; break;
                }

                var s = cur.S;
                Func<Val> pop = () => { if (s.Count == 0) return null; var v = s[s.Count - 1]; s.RemoveAt(s.Count - 1); return v; };
                string name = op.Name;
                int digit = char.IsDigit(name[name.Length - 1]) ? name[name.Length - 1] - '0' : operand;   // ldloc.0…3 — номер в самом имени
                if (name.EndsWith(".s")) name = name.Substring(0, name.Length - 2);
                if (name.StartsWith("ldc.i4")) name = "ldc.i4";
                else if (name.StartsWith("ldloc") && name != "ldloca" || name.StartsWith("stloc") || name.StartsWith("ldarg") && name != "ldarga") name = name.Substring(0, 5);

                switch (name)
                {
                    case "ldstr": s.Add(Text(m.Module.ResolveString(operand))); break;
                    case "ldc.i4": s.Add(new Val { N = digit }); break;
                    case "ldloc": s.Add(cur.L[digit] != null && cur.L[digit].N >= 0 ? null : cur.L[digit]); break;   // число из переменной не помним: в цикле оно меняется
                    case "stloc":
                        cur.L[digit] = pop();
                        seen[digit] = seen[digit] == null ? cur.L[digit] : Either(seen[digit], cur.L[digit]);
                        break;
                    case "ldarg": s.Add(cur.L[args0 + digit]); break;
                    case "starg": cur.L[args0 + operand] = pop(); break;
                    case "ldloca": s.Add((cur.L[operand] ?? new Val()).Address(operand, null)); break;
                    case "stind.ref":
                    {
                        var v = AsText(pop()); var a = pop();
                        if (a != null && a.Out >= 0 && v != null && v.T != null) { if (!outs.ContainsKey(a.Out)) outs[a.Out] = new List<string>(); outs[a.Out].AddRange(v.T); }
                        break;
                    }
                    case "dup": s.Add(s.Count > 0 ? s[s.Count - 1] : null); break;
                    case "newarr": pop(); s.Add(new Val { Items = new Dictionary<int, Val>() }); break;
                    case "stelem.ref":
                    {
                        var v = pop(); var i = pop(); var a = pop();
                        if (a != null && a.Items != null) a.Items[i != null && i.N >= 0 ? i.N : 1000 + a.Items.Count] = v;
                        break;
                    }
                    case "ldelem.ref": { var i = pop(); s.Add(Item(pop(), i)); break; }
                    case "box": { var v = pop(); s.Add(IsNumber(m.Module.ResolveType(operand, ta, ma)) ? Text(Num.ToString()) : v); break; }
                    case "castclass": case "isinst": case "unbox.any": break;
                    case "ldvirtftn": pop(); s.Add(new Val { Fn = m.Module.ResolveMethod(operand, ta, ma) }); break;
                    case "ldftn": s.Add(new Val { Fn = m.Module.ResolveMethod(operand, ta, ma) }); break;
                    case "ldfld": case "ldflda": case "ldsfld": case "ldsflda":
                    {
                        if (!name.StartsWith("lds")) pop();
                        var f = m.Module.ResolveField(operand, ta, ma);
                        MethodBase lambda;
                        var fv = lambdas.TryGetValue(f, out lambda) ? new Val { Fn = lambda } : f.Module != m.Module ? null : IsText(f.FieldType) ? Text(Token(f)) : HoldsTexts(f.FieldType) ? new Val { Of = f } : Made(f, f.FieldType);
                        s.Add(name.EndsWith("a") && f.Module == m.Module ? (fv ?? new Val()).Address(-1, f) : fv);
                        break;
                    }
                    case "stfld": case "stsfld":
                    {
                        var v = pop();
                        if (name == "stfld") pop();
                        var f = m.Module.ResolveField(operand, ta, ma);
                        Remember(f, v);
                        if (v != null && v.Fn != null && f.Name.StartsWith("CS$<>")) lambdas[f] = v.Fn;
                        else if (v != null) Store(m, f, v);
                        break;
                    }
                    case "call": case "callvirt": case "newobj":
                    {
                        var c = m.Module.ResolveMethod(operand, ta, ma);
                        bool ctor = name == "newobj";
                        var args = new Val[c.GetParameters().Length + (c.IsStatic ? 0 : 1)];
                        for (int i = args.Length - 1; i >= (ctor ? 1 : 0); i--) args[i] = pop();
                        var v = Call(m, c, args, ctor);
                        for (int i = 0; i < args.Length; i++)
                            if (args[i] != null && (args[i].Loc >= 0 || args[i].At != null) && returns.ContainsKey(OutKey(c, i)))
                            {
                                var got = new Val { T = Few(returns[OutKey(c, i)].SelectMany(x => Put(x, args)).Select(x => x.Key)) };
                                int l = args[i].Loc;
                                if (l < 0) { Apply(m, args[i].At, new[] { got }); continue; }
                                cur.L[l] = got;
                                seen[l] = seen[l] == null ? got : Either(seen[l], got);
                            }
                        if (ctor || !(c is ConstructorInfo) && ((MethodInfo)c).ReturnType != typeof(void)) s.Add(v);
                        break;
                    }
                    case "ret":
                        if (m is MethodInfo && ((MethodInfo)m).ReturnType != typeof(void))
                        {
                            var v = AsText(pop());
                            if (v != null && v.T != null) result.AddRange(v.T);
                            Remember(m, v);
                        }
                        cur = null;
                        break;
                    default:
                        for (int i = Pops(op.StackBehaviourPop); i > 0; i--) pop();
                        for (int i = Pushes(op.StackBehaviourPush); i > 0; i--) s.Add(null);
                        if (name.StartsWith("leave")) s.Clear();
                        foreach (int t in targets.Where(t => t > at)) waiting[t] = waiting.TryGetValue(t, out came) ? Merge(came, cur) : Copy(cur);
                        if (op.FlowControl == FlowControl.Branch || op.FlowControl == FlowControl.Throw || name == "endfinally" || name == "endfilter") cur = null;
                        break;
                }
            }
            Returns(m, result);
            foreach (var o in outs) Returns(OutKey(m, o.Key), o.Value);
        }

        static void Returns(object key, List<string> texts)
        {
            if (texts.Count == 0) return;
            texts = Few(texts);
            List<string> before;
            if (returns.TryGetValue(key, out before) && before.SequenceEqual(texts)) return;
            returns[key] = texts;
            changed = true;
        }

        // Элемент окна в поле или из метода: настоящий тип важнее объявленного (в поле Label часто лежит наш TextLabel)
        static void Remember(object key, Val v)
        {
            if (v == null || v.Ty == null || made.ContainsKey(key)) return;
            made[key] = v.Ty;
            changed = true;
        }

        static Val Made(object key, Type declared)
        {
            Type t;
            if (key != null && made.TryGetValue(key, out t)) return new Val { Ty = t };
            return typeof(Form).IsAssignableFrom(declared) ? new Val { Ty = declared } : null;
        }

        static object OutKey(MethodBase m, int arg) { return m.DeclaringType.FullName + "|" + m + "|" + arg; }
        static bool IsOut(ParameterInfo p) { return p.IsOut && p.ParameterType == typeof(string).MakeByRefType(); }

        static bool IsText(Type t) { return t == typeof(string); }
        static bool HoldsTexts(Type t)
        {
            if (t == typeof(string) || t == typeof(object[])) return true;
            if (t.IsArray) return HoldsTexts(t.GetElementType());
            return t.IsGenericType && !typeof(Delegate).IsAssignableFrom(t) && t.GetGenericArguments().Any(HoldsTexts);
        }
        static bool IsNumber(Type t) { return t.IsPrimitive && t != typeof(bool) && t != typeof(char) || t == typeof(decimal); }

        static Val Item(Val a, Val i)
        {
            if (a == null) return null;
            if (a.Of != null && !a.Row && IsTable(a.Of)) return new Val { Of = a.Of, Row = true };
            if (a.Of != null) return Text(Token(a.Row && i != null && i.N >= 0 ? Tuple.Create(a.Of, i.N) : (object)a.Of));
            if (a.Items == null || a.Items.Count == 0) return a.T != null ? a : null;
            Val one;
            if (i != null && i.N >= 0 && (a.Items.TryGetValue(i.N, out one) || a.Items.TryGetValue(1000 + i.N, out one))) return one;
            return a.Items.Values.ToList().Aggregate((x, y) => Either(x, y));
        }

        // ---------- вызовы

        static Val Call(MethodBase m, MethodBase c, Val[] args, bool ctor)
        {
            var type = c.DeclaringType;
            string name = c.Name;
            bool ours = type.Assembly == typeof(LangTests).Assembly;
            if (type == typeof(string)) return OnString(c, args);
            if (name == "ToString" && IsNumber(type)) return Text(Num.ToString());
            if (type == typeof(Log) && name == "Line") { Show(m, args[0]); return null; }
            if (ctor && typeof(Exception).IsAssignableFrom(type) && !ours) { for (int i = 1; i < args.Length; i++) Show(m, args[i]); return null; }   // ex.Message потом покажут человеку
            if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>) || type.Name.StartsWith("Tuple`")))
            {
                // пара «ключ и значение»: тексты из обеих половин
                if (!ctor) return args[0];
                return args.Skip(1).Where(x => x != null && (x.T != null || x.Of != null)).Aggregate((Val)null, (x, y) => x == null ? AsText(y) : Either(x, AsText(y)));
            }
            if (type == typeof(Lang) && (name == "T" || name == "F"))
            {
                asked = true; Show(m, args[0]); asked = false;
                // значение внутри уже переведённой фразы само не переведётся
                if (name == "F" && args[1] != null && args[1].Items != null) foreach (var x in args[1].Items.Values) Show(m, x, true);
                var source = AsText(args[0]);
                return new Val { T = new List<string> { Any.ToString() }, From = source == null ? null : source.T };
            }
            if (name == "Invoke" && typeof(Delegate).IsAssignableFrom(type)) return OnDelegate(m, c, args);
            if (args.Length > 0 && !ours && (type == typeof(Enumerable) || type.Namespace.StartsWith("System.Collections")))
            {
                // список: функция внутри Select, Where и ForEach получает каждую его строку
                var fn = args.Length > 1 && args[1] != null ? args[1].Fn : null;
                if (fn != null && fn.Module == m.Module)
                {
                    var given = fn.IsStatic ? new[] { args[0] } : new[] { null, args[0] };
                    Apply(m, fn, given);
                    if (name.StartsWith("Select") || name == "ConvertAll") return Returned(fn, given);
                }
                if (!ctor && args[0] != null)
                {
                    if (name == "Add" || name == "Insert" || name == "set_Item" || name == "AddRange")
                    {
                        var last = args[args.Length - 1];
                        if (name == "AddRange") last = AsText(last);
                        if (args[0].Items != null) args[0].Items[1000 + args[0].Items.Count] = last;
                        if (args[0].Of != null) for (int i = 1; i < args.Length; i++) if (args[i] != null) Store(m, args[0].Of, args[i]);
                        return null;
                    }
                    if (name == "Concat" || name == "Union") return Either(AsText(args[0]), AsText(args[1]));
                    if (name == "get_Item") return Item(args[0], args[1]);
                    if (name == "get_Current" || name.StartsWith("First") || name.StartsWith("Last")) return Item(args[0], null);
                    return args[0];   // ToList, Where, Concat, GetEnumerator и другие — тот же список
                }
            }
            if (!ours && IsControl(type, name))
            {
                // обычные элементы Windows сами не переводят: им нужен готовый перевод, свои (TextLabel, SettingRow…) переводят при рисовании
                bool raw = name != "set_Text" || args[0] != null && args[0].Ty != null && (typeof(Form).IsAssignableFrom(args[0].Ty) || args[0].Ty.Assembly != typeof(LangTests).Assembly);
                for (int i = c.IsStatic ? 0 : 1; i < args.Length; i++) Show(m, args[i], raw);
            }
            Apply(m, c, args);   // метод, который показывает свой аргумент: ShowMsg, AskYesNo, Log.Ok…
            if (!ctor)
            {
                var r = Returned(c, args) ?? (c is MethodInfo ? Made(c, ((MethodInfo)c).ReturnType) : null);
                // перенос строк и подобное: перевод после обработки остаётся переводом
                var from = ours && c is MethodInfo && IsText(((MethodInfo)c).ReturnType) ? args.Where(x => x != null && x.From != null).SelectMany(x => x.From).ToList() : null;
                return from == null || from.Count == 0 ? r : new Val { T = Texts(r), From = from };
            }
            if (typeof(Delegate).IsAssignableFrom(type)) return new Val { Fn = args[2] == null ? null : args[2].Fn };
            return new Val { Ty = type, Items = HoldsTexts(type) ? new Dictionary<int, Val>() : null };
        }

        static bool IsControl(Type type, string name)
        {
            string t = type.Name;
            if (type.Namespace != "System.Windows.Forms" && type.Namespace != "System.Drawing") return false;
            return name == "set_Text" || name.StartsWith("set_Accessible") || name == "SetToolTip" || name.Contains("Balloon") || name == "DrawString" || t == "TextRenderer" || t == "MessageBox" || t == "ToolStripMenuItem" ||
                   (t == "ObjectCollection" || t == "ToolStripItemCollection") && (name.StartsWith("Add") || name == "Insert") ||
                   t.EndsWith("Dialog") && (name == "set_Title" || name == "set_Filter" || name == "set_Description");
        }

        static Val Returned(MethodBase c, Val[] args)
        {
            List<string> r;
            return returns.TryGetValue(c, out r) ? new Val { T = Few(r.SelectMany(x => Put(x, args)).Select(x => x.Key)) } : null;
        }

        static Val OnDelegate(MethodBase m, MethodBase c, Val[] args)
        {
            var fn = args[0] == null ? null : args[0].Fn;
            if (fn != null && fn.Module == m.Module)
            {
                var given = fn.IsStatic ? args.Skip(1).ToArray() : args;
                Apply(m, fn, given);
                return Returned(fn, given);
            }
            // say(текст, вид) — куда уйдёт текст, отсюда не видно: считаем, что человеку
            var pars = c.GetParameters();
            if (((MethodInfo)c).ReturnType == typeof(void))
                for (int i = 0; i < pars.Length; i++) if (IsText(pars[i].ParameterType)) Show(m, args[i + 1]);
            return null;
        }

        static Val OnString(MethodBase c, Val[] args)
        {
            switch (c.Name)
            {
                case "Concat":
                    return Join(args.Length == 1 && args[0] != null && args[0].Items != null ? args[0].Items.OrderBy(x => x.Key).Select(x => x.Value) : args);
                case "Join":
                    var list = args.Length > 1 ? args[1] : null;
                    if (list == null || list.Items == null || list.Items.Count == 0) return AsText(list);
                    return Join(list.Items.OrderBy(x => x.Key).SelectMany((x, i) => i == 0 ? new[] { x.Value } : new[] { args[0], x.Value }));
                case "Format":
                    int f = c.GetParameters()[0].ParameterType == typeof(string) ? 0 : 1;
                    var set = args.Length == f + 2 && args[f + 1] != null ? args[f + 1].Items : null;
                    Func<int, Val> arg = i => { Val v = null; if (set != null) set.TryGetValue(i, out v); else if (f + 1 + i < args.Length) v = args[f + 1 + i]; return v; };
                    return new Val { T = Few(Texts(args[f]).SelectMany(x => Fill(x, arg))) };
                case "Replace":
                    if (args[0] == null || args[0].T == null || args[1] == null || args[1].T == null || args[1].T.Count != 1 || args[1].T[0].Length == 0) return args[0];
                    return new Val { T = Few(args[0].T.SelectMany(x => Texts(args[2]).Select(y => x.Replace(args[1].T[0], y)))) };
                case "Trim": case "TrimEnd": case "TrimStart": case "ToString": case "ToLower": case "ToUpper": case "ToLowerInvariant": case "ToUpperInvariant":
                    return args[0];
                default: return null;
            }
        }

        static List<string> Fill(string format, Func<int, Val> arg)
        {
            var parts = new List<Val>();
            int last = 0;
            foreach (Match x in Regex.Matches(format, @"\{(\d+)(,[^}:]*)?(:[^}]*)?\}"))
            {
                parts.Add(Text(format.Substring(last, x.Index - last)));
                parts.Add(x.Groups[3].Success ? Text(Num.ToString()) : arg(int.Parse(x.Groups[1].Value)));
                last = x.Index + x.Length;
            }
            parts.Add(Text(format.Substring(last)));
            return Join(parts).T;
        }

        static int Pops(StackBehaviour b)
        {
            switch (b)
            {
                case StackBehaviour.Pop0: case StackBehaviour.Varpop: return 0;
                case StackBehaviour.Pop1: case StackBehaviour.Popi: case StackBehaviour.Popref: return 1;
                case StackBehaviour.Pop1_pop1: case StackBehaviour.Popi_pop1: case StackBehaviour.Popi_popi: case StackBehaviour.Popi_popi8:
                case StackBehaviour.Popi_popr4: case StackBehaviour.Popi_popr8: case StackBehaviour.Popref_pop1: case StackBehaviour.Popref_popi: return 2;
                default: return 3;
            }
        }

        static int Pushes(StackBehaviour b) { return b == StackBehaviour.Push0 || b == StackBehaviour.Varpush ? 0 : b == StackBehaviour.Push1_push1 ? 2 : 1; }
    }

    // Образец для LangTests: в программе не вызывается. Проверка должна найти ровно то, что в Lost
    static class LangTestsSample
    {
        public static readonly string[] Lost = { "Образец без перевода", "Образец склейки: X, 7", "Образец с числом {0}", "Образец ошибки", "Закрыть", "Образец из списка", "Образец через out" };

        static void Texts(string name, int n, Form form, List<string> list)
        {
            Log.Ok("Образец без перевода");
            Log.Ok("Образец склейки: " + name + ", " + n);
            Log.Warn(Lang.F("Образец с числом {0}", n));
            if (n > 5) throw new InvalidOperationException("Образец ошибки");
            form.Text = "Закрыть";           // строка в таблице есть, но заголовок окна сам не переводится
            form.Text = Lang.T("Закрыть");   // а так — правильно, и в списке этого быть не должно
            string path = "Настройки";
            form.Text = n > 3 ? path : Lang.T(path);   // и так можно: путь — как есть, остальное — перевод
            Log.Ok("Закрыть");
            var lines = new List<string>();
            lines.Add("Закрыть");
            lines.Add("Образец из списка");
            foreach (var x in lines) Log.Ok(x);
            string why;
            if (!Fails(out why)) Log.Bad(why);
        }

        static bool Fails(out string why) { why = "Образец через out"; return false; }
    }
}
