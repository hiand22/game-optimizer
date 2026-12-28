using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace VrOptimizer
{
    // Окно «идёт работа»: полоса, что делается сейчас и «Отмена». Работа идёт в фоне, окно программы не замирает
    class WorkWindow : Form
    {
        readonly Label status, detail;
        readonly ProgressLine progress;
        readonly RoundButton cancel;
        readonly Action<WorkWindow> work;
        volatile bool stop, running;
        public Exception Error;
        public bool Done;

        // canStop = false — шаг короткий и прерывать его нельзя (удаление мода)
        public WorkWindow(string title, Action<WorkWindow> work, bool canStop = true)
        {
            this.work = work;
            Text = Lang.T(title);
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ControlBox = false; ShowInTaskbar = false; ShowIcon = false;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            ClientSize = new Size(Ui.Px(520), Ui.Px(168));
            Load += delegate { Native.DarkTitle(Handle); };
            int w = Ui.Px(520 - 48);
            Controls.Add(new Label { Text = Text, Font = Theme.Semibold, ForeColor = Theme.Text, BackColor = Theme.Bg, AutoSize = false, AutoEllipsis = true, Bounds = new Rectangle(Ui.Px(24), Ui.Px(20), w, Ui.Px(24)) });
            progress = new ProgressLine { Bounds = new Rectangle(Ui.Px(24), Ui.Px(56), w, Ui.Px(4)) };
            status = new Label { Text = Lang.T("Подготовка…"), Font = Theme.Small, ForeColor = Theme.TextSecondary, BackColor = Theme.Bg, AutoSize = false, AutoEllipsis = true, Bounds = new Rectangle(Ui.Px(24), Ui.Px(70), w, Ui.Px(20)) };
            detail = new Label { Text = "", Font = Theme.Small, ForeColor = Theme.TextDim, BackColor = Theme.Bg, AutoSize = false, Bounds = new Rectangle(Ui.Px(24), Ui.Px(90), w, Ui.Px(20)) };
            cancel = new RoundButton { Text = "Отмена", Height = Ui.Px(34) };
            cancel.FitWidth(110);
            cancel.Location = new Point(ClientSize.Width - Ui.Px(24) - cancel.Width, ClientSize.Height - Ui.Px(16) - cancel.Height);
            cancel.Click += delegate { stop = true; cancel.Enabled = false; Status("Останавливаю…"); };
            cancel.Visible = canStop;
            Controls.Add(progress); Controls.Add(status); Controls.Add(detail); Controls.Add(cancel);
        }

        // Alt+F4 во время работы — то же, что «Отмена»: окно закроется, когда работа действительно остановится
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (running) { e.Cancel = true; if (cancel.Visible) stop = true; }
            base.OnFormClosing(e);
        }

        // Работа проверяет это между шагами: нажали «Отмена» — останавливаемся
        public void Check() { if (stop) throw new OperationCanceledException(); }

        public void Status(string text)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) { try { BeginInvoke(new Action<string>(Status), text); } catch { } return; }
            status.Text = Lang.T(text ?? "");
            progress.Value = -1;
            detail.Text = "";
        }

        readonly Stopwatch clock = Stopwatch.StartNew();
        long shownAt = -1000;

        // Ход скачивания: не чаще пяти раз в секунду
        public void Progress(long done, long total)
        {
            Check();
            if (clock.ElapsedMilliseconds - shownAt < 200 && done < total) return;
            shownAt = clock.ElapsedMilliseconds;
            Show(total > 0 ? (double)done / total : -1, Lang.F("{0} из {1}", Util.FormatSize(done / 1048576.0), Util.FormatSize(total / 1048576.0)));
        }

        void Show(double part, string text)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) { try { BeginInvoke(new Action<double, string>(Show), part, text); } catch { } return; }
            progress.Value = part;
            detail.Text = Lang.T(text);
        }

        // Для снимков экрана: показать вид без настоящей работы
        public void PreviewForTest(string text, double part, string more) { status.Text = Lang.T(text); progress.Value = part; detail.Text = Lang.T(more); }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (work == null) return;
            running = true;
            var t = new Thread(delegate ()
            {
                try { work(this); Done = true; }
                catch (Exception ex) { Error = ex; }
                running = false;
                try { BeginInvoke(new Action(Close)); } catch { }
            });
            t.IsBackground = true;
            t.Start();
        }
    }

    // «DLSS 5 в играх» (бета): проверить игру, поставить мод, убрать мод
    partial class MainForm
    {
        SettingRow BuildDlssRow()
        {
            return new SettingRow(Glyph.View, "DLSS 5 в играх (бета)",
                "Показывает, есть ли в игре DLSS 5, ставит мод с ним и убирает его. Меню мода на русском, украинском и немецком, прежние файлы игры сохраняются. FPS заметно падает: в обзорах на 30–70%. Мод неофициальный, в сетевых играх с античитом за него могут забанить.",
                Pair(Btn("Проверить игру…", false, StartDlssCheck), Btn("Поставить…", true, StartDlssInstall), Btn("Убрать…", false, StartDlssRemove))) { Below = true, Visible = BetaFeatures.On };
        }

        bool HaveGames()
        {
            if (foundGames != null && foundGames.Count > 0) return true;
            ShowMsg("Игры ещё не найдены — открой «Профили игр» и нажми «Найти игры заново».");
            return false;
        }

        List<GameInfo> GamesByName() { return foundGames.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList(); }

        static List<PickItem> DlssItems(List<GameInfo> games, List<string> live)
        {
            return games.Select(g =>
            {
                Image icon = null;
                try { icon = Profiles.LoadIcon(g); } catch { }
                return new PickItem(g.Name, Lang.T(g.Source) + (Dlss5List.Has(live, g.Name) ? " · " + Lang.T("DLSS 5 есть официально") : ""), Glyph.Game, false) { Icon = icon };
            }).ToList();
        }

        // Работа в фоне с окном хода. Строки журнала из неё собираются в lines: показывать их можно только из потока окна
        bool Work(string title, Action<WorkWindow> work, List<KeyValuePair<string, string>> lines = null, bool canStop = true)
        {
            var old = Log.Sink;
            if (lines != null) Log.Sink = delegate (string t, string k) { lock (lines) lines.Add(new KeyValuePair<string, string>(t, k)); };
            try
            {
                using (var w = new WorkWindow(title, work, canStop))
                {
                    w.ShowDialog(this);
                    if (w.Error != null && !(w.Error is OperationCanceledException))
                    {
                        ErrorLog.Write(title, w.Error);
                        ShowMsg(Lang.F("Не получилось: {0}.", w.Error.Message.TrimEnd('.')));
                    }
                    return w.Done;
                }
            }
            finally { Log.Sink = old; }
        }

        void ShowLines(List<KeyValuePair<string, string>> lines) { Busy(delegate { ClearOut(); foreach (var l in lines) Log.Line(l.Key, l.Value); }); }

        static bool GameRunning(string folder)
        {
            try { return Util.Running(Directory.GetFiles(folder, "*.exe").Where(f => Profiles.LooksLikeMainExe(Path.GetFileName(f))).Select(Path.GetFileNameWithoutExtension).ToArray()); }
            catch { return false; }
        }

        // ---------- проверить
        void StartDlssCheck()
        {
            if (!HaveGames()) return;
            var games = GamesByName();
            var sel = GamePicker.ShowMany(this, "DLSS в играх", "Отметь игры, которые проверить. Ничего не меняется.", games, "Проверить", "Игры не найдены", 520);
            if (sel == null || sel.Count == 0) return;
            bool latest = false, anyDlss = false;
            var lines = new List<KeyValuePair<string, string>>();
            bool ok = Work("Проверяю игры", w =>
            {
                try { var nv = NvDrsSession.Available ? Nv.GetState() : null; latest = nv != null && Nv.CurrentIndex(Nv.Find("dlss"), nv) == 1; } catch { }
                var live = Dlss5List.Get();
                var soon = Dlss5List.Announced();
                foreach (var i in sel)
                {
                    w.Check();
                    w.Status(games[i].Name);
                    anyDlss |= DlssCheck.Run(games[i], live, soon, latest);
                }
            }, lines);
            if (lines.Count > 0) ShowLines(lines);
            if (ok && DlssCheck.OfferLatest(anyDlss, latest) && NvDrsSession.Available &&
                AskYesNo("Включить в драйвере NVIDIA новейшую модель DLSS для всех игр с DLSS?\n\nЭто официальная настройка NVIDIA (как в NVIDIA App): игры будут использовать DLSS 4.5 или новее вместо своей старой версии. Вернуть — «Настройки» → «Вернуть как было»."))
            {
                var c = Nv.Find("dlss");
                Busy(delegate { Nv.Apply(new List<KeyValuePair<NvControl, NvChoice>> { new KeyValuePair<NvControl, NvChoice>(c, c.Choices[1]) }); });
            }
        }

        // ---------- поставить
        void StartDlssInstall()
        {
            if (!HaveGames()) return;
            int gen = NvTech.Generation(NvTech.Name);
            if (gen <= 1) { ShowMsg(Lang.F("Для DLSS 5 нужна видеокарта NVIDIA RTX 20, 30, 40 или 50. У тебя: {0}.", NvTech.Name)); return; }
            var games = GamesByName();
            int idx = GamePicker.ShowOne(this, "Поставить DLSS 5 в игру", "Выбери игру. Сначала программа её проверит и покажет, что собирается сделать.", DlssItems(games, Dlss5List.Get(false)), "Дальше", "Игры не найдены", 560);
            if (idx < 0) return;
            var game = games[idx];

            DlssLook look = null;
            if (!Work("Проверяю игру", w => { w.Status(game.Name); look = DlssLook.Do(game, null, Dlss5List.Get()); })) return;
            if (look.Folder == null)
            {
                string folder = AskGameFolder(game);
                if (folder == null || !Work("Проверяю игру", w => { w.Status(game.Name); look = DlssLook.Do(game, folder, Dlss5List.Get()); })) return;
            }
            if (look.ByFile) { if (!AskYesNo(Lang.F("Похоже, в «{0}» DLSS 5 есть официально: {1}. Поищи «Neural Rendering» в настройках графики игры.\n\nФайл мог остаться и от старого мода. Всё равно поставить мод?", game.Name, look.Official))) return; }
            else if (look.Official != null) { ShowMsg(Lang.F("В «{0}» DLSS 5 уже есть: {1}. Мод не нужен: включи «Neural Rendering» в настройках графики игры.", game.Name, look.Official)); return; }
            if (look.Block != null) { ShowMsg(look.Block); return; }
            if (GameRunning(look.Folder)) { ShowMsg("Игра запущена — закрой её и попробуй снова."); return; }
            if (look.Cheat != null &&
                ButtonsDialog.Show(this, "В игре есть античит", CheatText(game.Name, look.Cheat),
                                   new[] { "Не ставить", "Всё равно поставить" }, 0) != 1) return;

            int v = ButtonsDialog.Show(this, "Что поставить?", WhatText(look.Upscaler, gen), new[] { "Нашу сборку", "Архив из папки…" }, 0);
            if (v < 0) return;
            DlssArchive.Item local = null;
            if (v == 1 && (local = AskArchive(gen)) == null) return;
            InstallDlss(look, gen, games, local);
        }

        static string CheatText(string game, string cheat)
        {
            return Lang.F("В «{0}» нашёлся античит: {1}.\n\nМод подменяет файлы рядом с игрой, и защита может принять это за чит. За это банят аккаунт, иногда навсегда. Ставить стоит, только если играешь в одиночном режиме без античита.", game, cheat);
        }

        static string WhatText(bool upscaler, int gen)
        {
            return Lang.T("Наша сборка: OptiScaler с DLSS 5 и меню на русском, украинском и немецком. Программа скачает её с GitHub (около 125 МБ) и проверит подпись. Файл модели NVIDIA найдёт на этом компьютере.\n\nАрхив из папки: OptiScaler или RenoDx, которые ты скачал сам, например с Nexus Mods.") +
                (upscaler ? "" : "\n\n" + Lang.T("⚠ В папке игры не нашлись DLSS, FSR и XeSS. Мод встраивается через них, поэтому может не заработать.")) +
                (gen < 5 ? "\n\n" + Lang.F("⚠ Официально DLSS 5 работает только на RTX 50. На RTX {0}0 нужен переделанный файл модели, и FPS упадёт сильнее.", gen) : "");
        }

        static string ReadyText(string game, ModState st, string mod, string version, string model, int files, int replaced)
        {
            return Lang.F("Поставить DLSS 5 в «{0}»?", game) + "\n\n" +
                "•  " + Lang.F("папка: {0}", st.Dir) + "\n" +
                "•  " + Lang.F("мод: {0}, {1}", mod, version) + "\n" +
                "•  " + Lang.F("модель: {0}", model) + "\n" +
                "•  " + Lang.F("файлов скопирую: {0}, из них заменю: {1}. Прежние сохраню рядом", files, replaced) + "\n" +
                (st.HasIni ? "•  " + Lang.T("твой OptiScaler.ini не трогаю") + "\n" : "") +
                (st.OtherDxgi != null ? "•  " + Lang.F("⚠ заменю чужой dxgi.dll ({0}): тот мод перестанет работать, пока стоит этот", st.OtherDxgi) + "\n" : "") +
                "\n" + Lang.T("Если что-то пойдёт не так, программа вернёт всё как было. Убрать мод потом: кнопка «Убрать…».");
        }

        string AskGameFolder(GameInfo game)
        {
            ShowMsg(Lang.F("Не нашёл главный файл игры «{0}». Покажи папку, где лежит её exe.", game.Name));
            string dir = FolderPicker.Pick(this, Lang.T("Папка, где лежит главный exe игры"), game.Dir);
            if (dir == null || Directory.GetFiles(dir, "*.exe").Length > 0) return dir;
            ShowMsg("В этой папке нет exe-файлов, это не папка игры.");
            return null;
        }

        // Архив мода из папки: программа сама берёт подходящий для видеокарты
        DlssArchive.Item AskArchive(int gen)
        {
            string folder = testArchiveDir ?? FolderPicker.Pick(this, Lang.T("Папка, где лежат скачанные архивы мода (zip)"), Dlss5Model.DownloadsDir());
            if (folder == null) return null;
            var items = DlssArchive.Scan(folder);
            var picks = new[] { "OptiScaler", "RenoDx" }.Select(x => DlssArchive.Pick(items, x, gen)).Where(x => x != null).ToList();
            if (picks.Count == 0)
            {
                ShowMsg(items.Count == 0 ? "В папке нет архивов OptiScaler или RenoDx (zip)." : Lang.F("Для RTX {0}0 подходящего архива нет. Есть: {1}.", gen, string.Join(", ", items.Select(i => i.Name))));
                return null;
            }
            if (picks.Count == 1) return picks[0];
            int v = ButtonsDialog.Show(this, "Какой мод ставить?", Lang.F("В папке есть оба мода для RTX {0}0:\n\n•  {1}\n•  {2}\n\nСтавить можно только один: вместе они мешают друг другу.", gen, picks[0].Name, picks[1].Name), new[] { "OptiScaler", "RenoDx" }, 0);
            return v < 0 ? null : picks[v];
        }

        string testArchiveDir;   // только для проверки: папка вместо окна выбора

        // Файл модели: сначала ищем сами, потом просим показать
        string FindModel(DlssLook look, int gen, List<GameInfo> games, string tempDir, out string about)
        {
            string model = null;
            about = null;
            Dlss5Model.Info info = null;
            Dlss5Model.Place from = null;
            var rejected = new List<string>();
            if (!Work("Ищу файл модели DLSS 5", w =>
            {
                w.Status("Смотрю игры и архивы в «Загрузках»…");
                model = Dlss5Model.Pick(Dlss5Model.Find(look.Folder, games, Dlss5Model.DownloadsDir()), gen, tempDir, t => { w.Check(); w.Status(t); }, rejected, out info, out from);
            })) return null;
            while (model == null)
            {
                string text = Lang.F("Без файла {0} DLSS 5 не работает. NVIDIA не раздаёт его отдельно: он лежит в папке любой игры с официальным DLSS 5 ({1}) и в архивах модов.", Dlss5Model.FileName, string.Join(", ", NvTech.Dlss5Games.Take(4))) +
                              (rejected.Count > 0 ? "\n\n" + Lang.T("Нашёл, но не взял:") + "\n•  " + string.Join("\n•  ", rejected.Take(6)) : "\n\n" + Lang.T("На этом компьютере я его не нашёл.")) +
                              "\n\n" + Lang.T("Если он у тебя есть, покажи сам файл или архив с ним.");
                if (ButtonsDialog.Show(this, "Нужен файл модели", text, new[] { "Показать файл…" }, 0) != 0) return null;
                string path;
                using (var fd = new OpenFileDialog { Title = Lang.T("Файл модели или архив с ним"), Filter = Dlss5Model.FileName + ", zip|" + Dlss5Model.FileName + ";*.zip", InitialDirectory = Dlss5Model.DownloadsDir() ?? "" })
                {
                    if (fd.ShowDialog(this) != DialogResult.OK) return null;
                    path = fd.FileName;
                }
                rejected.Clear();
                var one = new List<Dlss5Model.Place>();
                if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { if (!Dlss5Model.AddZip(one, path)) { rejected.Add(Path.GetFileName(path) + " — " + Lang.F("в архиве нет файла {0}", Dlss5Model.FileName)); continue; } }
                else one.Add(new Dlss5Model.Place { Path = path, Where = path, Size = new FileInfo(path).Length });
                if (!Work("Проверяю файл модели", w => { model = Dlss5Model.Pick(one, gen, tempDir, w.Status, rejected, out info, out from); })) return null;
            }
            about = Lang.F(info.Nvidia ? "версия {0}, подпись NVIDIA настоящая ({1})" : "версия {0}, переделанная для старых RTX ({1})", info.Version, from.Where);
            return model;
        }

        // local == null — наша сборка с GitHub, иначе архив из папки
        void InstallDlss(DlssLook look, int gen, List<GameInfo> games, DlssArchive.Item local)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "go-dlss5-" + Guid.NewGuid().ToString("N"));
            string modDir = Path.Combine(tempDir, "mod");
            try
            {
                Directory.CreateDirectory(tempDir);
                string model = null, about = null, version = local == null ? null : local.Name, err = null;
                bool ownModel = local != null && Dlss5Model.AddZip(new List<Dlss5Model.Place>(), local.Path);   // в архивах с Nexus модель уже внутри
                if (!ownModel && (model = FindModel(look, gen, games, tempDir, out about)) == null) return;

                bool got = false;
                if (!Work(local == null ? "Скачиваю нашу сборку" : "Распаковываю архив", w =>
                {
                    string zip = local == null ? null : local.Path;
                    if (local == null)
                    {
                        w.Status("Смотрю выпуски на GitHub…");
                        var rel = OurDlssBuild.Fetch(out err);
                        if (rel == null) return;
                        version = rel.Tag;
                        w.Check();
                        zip = OurDlssBuild.LocalCopy(rel, Dlss5Model.DownloadsDir());
                        if (zip == null)
                        {
                            w.Status(Lang.F("Скачиваю {0}…", rel.Tag));
                            zip = OurDlssBuild.Download(rel, Path.Combine(tempDir, OurDlssBuild.AssetName), out err, w.Progress);
                        }
                        if (zip == null) return;
                    }
                    w.Check();
                    w.Status("Распаковываю…");
                    DlssArchive.Extract(zip, modDir);
                    if (ownModel)
                    {
                        w.Status("Проверяю файл модели из архива…");
                        string inside = ModFiles.FindFile(modDir, Dlss5Model.FileName, 4);
                        var i = Dlss5Model.Check(inside);
                        if (!i.Fits(gen)) { err = Lang.T("файл модели в архиве не подошёл") + ": " + Dlss5Model.WhyNot(i, gen); return; }
                        about = Lang.F(i.Nvidia ? "версия {0}, подпись NVIDIA настоящая ({1})" : "версия {0}, переделанная для старых RTX ({1})", i.Version, Lang.T("из архива"));
                    }
                    got = true;
                })) return;
                if (!got) { ShowMsg(Lang.F("Не получилось: {0}.", (err ?? "").TrimEnd('.'))); return; }

                string root = DlssArchive.ModRoot(modDir);
                var files = DlssPlan.Files(root, model, look.State, tempDir, Lang.Code);
                if (!files.Any(f => f.Key.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) { ShowMsg("В архиве нет DLL-файлов мода — копировать нечего."); return; }
                // помощник старых версий мода новой сборке не нужен и только мешает
                var aside = look.State.OldHelper && !files.Any(f => f.Key.Equals("nvngx.dll_dlssnr.dll", StringComparison.OrdinalIgnoreCase)) ? new[] { "nvngx.dll_dlssnr.dll" } : new string[0];
                int replaced = files.Count(f => File.Exists(Path.Combine(look.Folder, f.Key)));
                string mod = local != null && local.Variant == "RenoDx" ? "RenoDx" : "OptiScaler";
                string ask = ReadyText(look.Game.Name, look.State, mod, version, about, files.Count, replaced);
                if (ButtonsDialog.Show(this, "Всё готово к установке", ask, new[] { "Поставить" }, 0) != 0) return;
                if (GameRunning(look.Folder)) { ShowMsg("Игра запущена — закрой её и попробуй снова."); return; }

                bool ok = false;
                var log = new List<KeyValuePair<string, string>>();
                if (!Work("Ставлю мод", w =>
                {
                    ok = ModInstaller.Install(look.Folder, mod, version, files, aside, delegate (string t, string k) { w.Check(); log.Add(new KeyValuePair<string, string>(t, k)); w.Status(t); }, out err);
                }) && err == null) return;
                Busy(delegate
                {
                    ClearOut();
                    Log.Head(Lang.F("DLSS 5 в «{0}»", look.Game.Name));
                    if (!ok) { Log.Bad(Lang.F("Мод не поставлен: {0}.", (err ?? "").TrimEnd('.'))); return; }
                    Log.Ok(Lang.F("Мод поставлен: {0}, {1}.", mod, version));
                    Log.Ok(Lang.F("Модель: {0}.", about));
                    Log.Tip("Запусти игру и включи в её графике DLSS, FSR или XeSS: мод встраивается через них.");
                    if (mod == "OptiScaler")
                    {
                        Log.Tip("Клавиша Insert открывает меню мода. DLSS 5 там называется «DLSS Neural Rendering».");
                        if (look.State.HasIni && !look.State.NrOn) Log.Warn("В твоём OptiScaler.ini DLSS 5 выключен. Включи его в меню мода.");
                    }
                    else Log.Tip("Меню RenoDx открывает клавиша Home.");
                    Log.Tip("После игры нажми «Проверить игру…»: программа по журналу мода скажет, заработал ли DLSS 5.");
                    Log.Head("Файлы");
                    foreach (var l in log) Log.Line(l.Key, l.Value);
                    Log.Dim(mod == "RenoDx" ? "RenoDx — автор clshortfuse (Carlos Lopez Jr.), github.com/clshortfuse/renodx."
                                            : "Основа мода: OptiScaler (github.com/optiscaler/OptiScaler), DLSS 5 в нём сделали Dagherbou и wilsjo2. Лицензия GPL-3.0.");
                });
            }
            finally { try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { } }
        }

        // ---------- убрать
        void StartDlssRemove()
        {
            if (!HaveGames()) return;
            var found = new List<KeyValuePair<GameInfo, ModRecord>>();
            if (!Work("Ищу моды, которые поставила программа", w =>
            {
                foreach (var g in GamesByName())
                {
                    w.Check();
                    w.Status(g.Name);
                    string dir = DlssModInstall.GameFolder(g);
                    var r = dir == null ? null : ModRecord.Load(dir);
                    if (r != null) found.Add(new KeyValuePair<GameInfo, ModRecord>(g, r));
                }
            })) return;
            if (found.Count == 0) { ShowMsg("Модов, которые поставила эта версия программы, нет. Мод, поставленный вручную или прошлой версией, программа не трогает."); return; }
            var items = found.Select(f =>
            {
                Image icon = null;
                try { icon = Profiles.LoadIcon(f.Key); } catch { }
                return new PickItem(f.Key.Name, f.Value.Mod + " · " + f.Value.Version + " · " + f.Value.When, Glyph.Game, false) { Icon = icon };
            }).ToList();
            int idx = GamePicker.ShowOne(this, "Убрать DLSS 5 из игры", "Программа удалит файлы мода и вернёт прежние файлы игры.", items, "Убрать", "Игры не найдены", 560);
            if (idx < 0) return;
            var pick = found[idx];
            if (GameRunning(pick.Value.Dir)) { ShowMsg("Игра запущена — закрой её и попробуй снова."); return; }
            bool all = false;
            var log = new List<KeyValuePair<string, string>>();
            Work("Убираю мод", w => { all = ModInstaller.Remove(pick.Value.Dir, delegate (string t, string k) { log.Add(new KeyValuePair<string, string>(t, k)); w.Status(t); }); }, null, false);
            Busy(delegate
            {
                ClearOut();
                Log.Head(Lang.F("DLSS 5 в «{0}»", pick.Key.Name));
                if (all) Log.Ok("Мод убран, прежние файлы игры на месте.");
                else Log.Warn("Мод убран не полностью. Что осталось — ниже.");
                foreach (var l in log) Log.Line(l.Key, l.Value);
            });
        }

        // Проверка всего пути нажатий: проверить → поставить → проверить → убрать. Вместо игры временная папка, кнопки нажимает
        // таймер. Включается переменной GO_DLSS_UI_TEST: «github» — кнопка «Нашу сборку», папка — «Архив из папки…» из неё
        void DlssUiTest(string source, string dir)
        {
            bool github = source == "github";
            string root = Path.Combine(Path.GetTempPath(), "go-dlss-ui-" + Guid.NewGuid().ToString("N")), win = Path.Combine(root, "Demo", "Binaries", "Win64");
            Directory.CreateDirectory(win);
            File.WriteAllText(Path.Combine(win, "Demo-Win64-Shipping.exe"), "x");
            File.WriteAllText(Path.Combine(win, "dxgi.dll"), "another mod");
            Func<string> snapshot = () => string.Join("|", Directory.GetFileSystemEntries(win, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).Select(x => x.Substring(win.Length) + (File.Exists(x) ? ":" + new FileInfo(x).Length : "")));
            string before = snapshot();
            var report = new List<string>();
            var saved = foundGames;
            var seen = new HashSet<Form>();
            var yes = new[] { github ? "Нашу сборку" : "Архив из папки…", "Поставить" }.Select(Lang.T).ToList();
            var clicker = new System.Windows.Forms.Timer { Interval = 120 };
            clicker.Tick += delegate
            {
                var f = Application.OpenForms.Cast<Form>().LastOrDefault(x => x != this && x.Visible && !(x is WorkWindow) && x.Owner != null);
                if (f == null) return;
                if (seen.Add(f)) { report.Add("window: " + f.Text); Snap(f, Path.Combine(dir, "dlss-ui-" + seen.Count.ToString("00") + ".png")); GamePicker.SelectForTest(f, 0); return; }
                var ok = AllButtons(f).FirstOrDefault(b => yes.Contains(Lang.T(b.Text))) ?? f.AcceptButton as Button;
                if (ok != null) ok.PerformClick(); else f.Close();
            };
            try
            {
                foundGames = (saved ?? new List<GameInfo>()).Concat(new[] { new GameInfo { Name = "!Demo", Dir = root, Source = "Steam", Kind = "quality", Profile = "auto" } }).ToList();
                testArchiveDir = github ? null : source;
                clicker.Start();
                RunWithResults(StartDlssCheck);
                RunWithResults(StartDlssInstall);
                report.Add("installed: " + snapshot());
                RunWithResults(StartDlssCheck);
                RunWithResults(StartDlssRemove);
                report.Add("folder as before: " + (snapshot() == before));
            }
            catch (Exception ex) { report.Add("EXCEPTION " + ex); }
            finally
            {
                clicker.Dispose();
                testArchiveDir = null;
                foundGames = saved;
                File.WriteAllLines(Path.Combine(dir, "dlss-ui.txt"), report);
                try { Directory.Delete(root, true); } catch { }
            }
        }

        static IEnumerable<Button> AllButtons(Control c)
        {
            foreach (Control k in c.Controls)
            {
                var b = k as Button;
                if (b != null) yield return b;
                foreach (var x in AllButtons(k)) yield return x;
            }
        }

        // ---------- снимки экрана (--screenshots): окна раздела на выдуманных данных, без скачивания и установки
        void DlssShots(string dir)
        {
            string source = Environment.GetEnvironmentVariable("GO_DLSS_UI_TEST");
            if (source == "github" || !string.IsNullOrEmpty(source) && Directory.Exists(source)) { DlssUiTest(source, dir); return; }
            Action<Form, string> shot = (f, name) =>
            {
                using (f)
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(-30000, -30000);
                    f.Show();
                    Application.DoEvents();
                    Snap(f, Path.Combine(dir, name));
                    f.Close();
                }
            };
            var work = new WorkWindow("Скачиваю нашу сборку", null);
            work.Load += delegate { work.PreviewForTest(Lang.F("Скачиваю {0}…", "nr-beta-2026-12-27"), 0.42, Lang.F("{0} из {1}", Util.FormatSize(52.7), Util.FormatSize(125.5))); };
            shot(work, "dlss-work.png");
            shot(new ButtonsDialog("Что поставить?", WhatText(true, 5), new[] { "Нашу сборку", "Архив из папки…" }, 0), "dlss-what.png");
            shot(new ButtonsDialog("Что поставить?", WhatText(false, 3), new[] { "Нашу сборку", "Архив из папки…" }, 0), "dlss-what-rtx30.png");
            shot(new ButtonsDialog("В игре есть античит", CheatText("Grand Theft Auto V Enhanced", "BattlEye"), new[] { "Не ставить", "Всё равно поставить" }, 0), "dlss-cheat.png");
            var st = new ModState { Dir = @"C:\Program Files (x86)\Steam\steamapps\common\S.T.A.L.K.E.R. 2 Heart of Chornobyl\Stalker2\Binaries\Win64", HasIni = true, OtherDxgi = "ReShade" };
            shot(new ButtonsDialog("Всё готово к установке", ReadyText("S.T.A.L.K.E.R. 2: Heart of Chornobyl", st, "OptiScaler", "nr-beta-2026-12-27", Lang.F("версия {0}, подпись NVIDIA настоящая ({1})", "310.8.0", Lang.F("в игре «{0}»", "Hogwarts Legacy")), 17, 2), new[] { "Поставить" }, 0), "dlss-ready.png");
        }
    }
}
