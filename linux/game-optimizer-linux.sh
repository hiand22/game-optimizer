#!/usr/bin/env bash
# Игровой оптимизатор для Linux — https://github.com/hiand22/game-optimizer
#
# Запуск:  sudo bash game-optimizer-linux.sh            — меню
#          sudo bash game-optimizer-linux.sh --game     — игровой режим сразу
#          bash game-optimizer-linux.sh --help          — все команды
#
# Что меняет (только до перезагрузки, кроме профиля power-profiles-daemon и лимита заряда):
# профиль питания / режим ноутбука, режим частоты процессора, CPU Boost, мощность NVIDIA или AMD,
# vm.max_map_count, vm.swappiness, split lock mitigation, лимит заряда батареи. Всё, что было до программы,
# запоминается в /var/lib/game-optimizer/backup.conf и возвращается пунктом «Вернуть как было».

VERSION="dev"
set -u
SELF="$(readlink -f "$0" 2>/dev/null || echo "$0")"   # сам скрипт (и через ярлык /usr/local/bin/game-optimizer)

R="${GO_ROOT:-}"                                   # для самопроверки: подменённый корень файловой системы
STATE="$R/var/lib/game-optimizer"
BACKUP="$STATE/backup.conf"
CPU="$R/sys/devices/system/cpu"
PROFILE="$R/sys/firmware/acpi/platform_profile"
PSUP="$R/sys/class/power_supply"
MAXMAP="$R/proc/sys/vm/max_map_count"
SWAPPINESS="$R/proc/sys/vm/swappiness"
SPLITLOCK="$R/proc/sys/kernel/split_lock_mitigate"
GAME_MAXMAP=2147483642                             # как в SteamOS

# ---------------------------------------------------------------- тексты
declare -A RU UK EN DE
RU=(
 [title]="Игровой оптимизатор для Linux %s"
 [need_root]="Нужны права root. Запусти так: sudo bash %s"
 [h_smart]="Здоровье дисков (SMART)"
 [smart_have]="smartmontools уже установлен"
 [smart_installing]="Ставлю smartmontools…"
 [smart_installed]="smartmontools установлен: теперь можно прочитать SMART"
 [smart_fail]="Не получилось поставить smartmontools"
 [smart_none]="Нечем поставить smartmontools и нет smartctl: нужен apt, dnf, pacman или zypper"
 [smart_nodisk]="Накопители не найдены"
 [rerun]="Перезапустить с sudo? [Д/н] "
 [cpu]="Процессор:  %s"
 [gov]="режим частоты %s"
 [boost1]="Boost вкл"
 [boost0]="Boost выкл"
 [power]="Питание:    %s"
 [ppd]="профиль %s (power-profiles-daemon)"
 [pprof]="режим ноутбука %s (platform_profile)"
 [pnone]="профиль питания не найден"
 [gpu]="Видеокарта: %s"
 [gpupw]="%s Вт (заводская %s, можно %s–%s)"
 [gpunone]="видеокарта NVIDIA или AMD не найдена"
 [nvnodrv]="NVIDIA есть, но её драйвер не отвечает. После обновления драйвера помогает перезагрузка; если драйвер не стоит — установи его"
 [bat]="Батарея:    %s%% (%s)"
 [batlim]="заряд до %s%%"
 [s_Charging]="заряжается"
 [s_Discharging]="от батареи"
 [s_Full]="заряжена"
 [s_Not charging]="не заряжается"
 [games]="Для игр:    %s"
 [gm1]="GameMode установлен"
 [gm0]="GameMode не установлен"
 [changed]="Программа меняла настройки — пункт 6 вернёт их."
 [m1]="1) Игровой режим — максимум производительности"
 [m2]="2) Тихий режим — тише и холоднее"
 [m3]="3) Мощность видеокарты…"
 [m4]="4) Лимит заряда батареи…"
 [m5]="5) Советы для игр на Linux"
 [m6]="6) Вернуть как было"
 [m7]="7) Сведения о компьютере"
 [m8]="8) Установить программу (значок в меню приложений)"
 [m0]="0) Выход"
 [choose]="Выбери пункт: "
 [badchoice]="Нет такого пункта."
 [h_game]="Игровой режим"
 [h_quiet]="Тихий режим"
 [setppd]="Профиль питания: %s."
 [noprof]="Профиль %s недоступен на этом компьютере."
 [setprof]="Режим ноутбука: %s."
 [setgov]="Режим частоты процессора: %s."
 [boost_on]="CPU Boost включён."
 [boost_off]="CPU Boost выключен — тише и холоднее."
 [nvset]="Мощность видеокарты: %s Вт (заводская %s Вт)."
 [nvfail]="Мощность видеокарты не поменялась: %s"
 [maxmap]="vm.max_map_count = %s — некоторым играм (CS2, DayZ, Hogwarts Legacy) прежнего значения не хватало."
 [h_swap]="Подкачка (swap)"
 [swap_set]="vm.swappiness = %s — насколько охотно система уходит в подкачку. Меньше — память держится в ОЗУ (для игр и работы при достатке памяти); 60 — по умолчанию в Linux. Действует до перезагрузки."
 [swap_bad]="Нужно число от 0 до 200, а не «%s»."
 [swap_zram]="Подкачка на этом компьютере — в сжатой памяти (zram), она быстрее диска. Для неё это число обычно не уменьшают."
 [swap_fail]="Не получилось записать vm.swappiness."
 [swap_none]="В этой системе нет параметра vm.swappiness."
 [h_journal]="Журнал системы"
 [journal_done]="Журнал системы уменьшен: старые записи удалены, осталось около 200 МБ или меньше."
 [journal_none]="Журнал systemd (journalctl) в этой системе не найден."
 [journal_fail]="Не получилось уменьшить журнал."
 [split]="Split lock mitigation выключена — меньше подтормаживаний в некоторых играх через Proton."
 [fail]="Не получилось: %s"
 [untilreboot]="Действует до перезагрузки. Вернуть сразу — «Вернуть как было»."
 [keepsppd]="Профиль питания останется и после перезагрузки, остальное вернётся само. Вернуть всё сразу — «Вернуть как было»."
 [gmtip]="Совет: установи GameMode и добавь в Steam → Свойства игры → Параметры запуска: gamemoderun %%command%%"
 [laptip]="Ноутбук: играй от сети — от батареи мощность сильно урезается."
 [done]="Готово."
 [partly]="Получилось не всё — смотри строки со знаком ⚠."
 [nobackup]="Не получилось записать %s. Без этой записи нельзя вернуть «как было», поэтому ничего не меняю."
 [gpuask]="Мощность видеокарты в ваттах (%s–%s, заводская %s; Enter — отмена): "
 [gpubad]="Нужно число от %s до %s."
 [gpucant]="Мощность этой видеокарты менять нельзя — драйвер не даёт (на ноутбуках так бывает)."
 [chask]="До скольких процентов заряжать батарею? (60 / 80 / 100; Enter — отмена): "
 [chbad]="Нужно число от 50 до 100."
 [chnone]="Лимит заряда на этом ноутбуке ядро не поддерживает — настраивается в BIOS или фирменной программе."
 [chset]="Батарея заряжается до %s%%."
 [asuscharge]="На ноутбуках ASUS лимит может сбрасываться при перезагрузке — тогда поставь его ещё раз."
 [h_restore]="Вернуть как было"
 [nothing]="Программа ничего не меняла — возвращать нечего."
 [back]="Вернул: %s → %s."
 [restored]="Всё вернулось как было."
 [h_tips]="Советы для игр на Linux"
 [tip1]="Steam → Настройки → Совместимость → включи Proton: так запускаются игры для Windows."
 [tip2]="GameMode: sudo apt install gamemode (Ubuntu, Mint) · sudo dnf install gamemode (Fedora) · sudo pacman -S gamemode (Arch). В Steam: Параметры запуска → gamemoderun %%command%%"
 [tip3]="MangoHud показывает FPS и температуры в игре: mangohud %%command%%"
 [tip4]="NVIDIA: ставь драйвер из репозитория дистрибутива (Ubuntu — «Дополнительные драйверы»), а не с сайта."
 [tip5]="Ноутбук: играй от сети — от батареи мощность сильно урезается."
 [tip6]="Настройки этой программы действуют до перезагрузки — после неё всё возвращается само (кроме профиля питания и лимита заряда)."
 [enter]="Нажми Enter…"
 [h_info]="Сведения о компьютере"
 [i_pc]="Компьютер:    %s"
 [i_cpu]="Процессор:    %s"
 [i_gpu]="Видеокарта:   %s"
 [i_ram]="Память:       %s"
 [i_disk]="Накопители:   %s"
 [i_os]="Система:      %s"
 [i_up]="Время работы: %s"
 [i_load]="Сейчас:       %s"
 [i_net]="Интернет:     %s"
 [threads]="%s потоков"
 [ramused]="%s, занято %s%%"
 [ndisks]="дисков: %s"
 [days]="%s дн %s"
 [loadline]="процессор %s%% · процессов %s · служб работает %s"
 [loadline2]="процессор %s%% · процессов %s"
 [netline]="с включения скачано %s, отправлено %s"
 [sysdisk]="Диск:         занято %s из %s (%s)"
 [unknown]="не удалось узнать"
 [nvsleep]="NVIDIA спит, чтобы беречь батарею — проснётся, когда понадобится игре"
 [amdsleep]="AMD спит, чтобы беречь батарею — проснётся, когда понадобится игре"
 [amdskip]="AMD спит, чтобы беречь батарею, поэтому её мощность сейчас не меняю. Нужна другая — запусти игру и повтори."
 [cmon]="сбережение батареи вкл"
 [cmset]="Сбережение батареи Lenovo включено: заряд примерно до 60–80 %% (точнее решает сам ноутбук)."
 [left]="Часть настроек сейчас вернуть не вышло (служба не запущена, драйвер не загружен или видеокарта спит) — они запомнены, повтори «Вернуть как было» позже."
 [guiroot]="Окно программы запускается без sudo: bash game-optimizer-linux.sh — права она попросит сама. Сейчас — меню в терминале."
 [nodisplay]="Нет графического сеанса — открываю меню в терминале."
 [nogtk]="Для окна программы нужны Python и GTK 4. Установить: %s"
 [askdeps]="Установить сейчас? [Д/н] "
 [noguifile]="Файл окна программы не найден — скачай game-optimizer-linux.sh заново со страницы выпуска."
 [installed]="Программа установлена: «Игровой оптимизатор» есть в меню приложений, в терминале — game-optimizer."
 [needdeps]="Для окна программы ещё нужны Python и GTK 4: %s"
 [uninstalled]="Программа удалена: из меню приложений и из папки %s."
 [notrestored]="Программа меняла настройки, а вернуть их без пароля администратора нельзя. Поэтому пока ничего не удаляю. Запусти так: sudo bash %s --uninstall — она вернёт настройки и удалится."
 [unsure]="Без пароля администратора не видно, всё ли возвращено «как было». Поэтому пока ничего не удаляю. Запусти так: sudo bash %s --uninstall — она проверит, вернёт настройки и удалится."
 [deck]="Steam Deck: %s · %s"
 [deckcharge]="Если лимит сбрасывается — поставь его и в настройках Steam Deck (раздел «Питание»): Steam в режиме игры может задать свой."
 [h_deck]="Steam Deck"
 [tipd1]="Режим игры → кнопка «…» → «Производительность»: ограничение FPS и частоты экрана (40 Гц на LCD, 45 Гц на OLED — заметно дольше от батареи), лимит мощности (TDP) и FSR."
 [tipd2]="Режимы этой программы действуют в режиме рабочего стола. В режиме игры мощностью управляет Steam — там её задают в «Производительности»."
 [tipd3]="Для изменений нужен пароль администратора: у пользователя deck его по умолчанию нет — задай его в Konsole командой passwd."
 [tipd4]="Лимит заряда есть и в настройках Steam Deck (раздел «Питание», в новых SteamOS) — если приставка всё время на зарядке, ставь 80 %%."
 [tipd5]="Перед покупкой игры смотри значок совместимости Steam Deck в магазине («Проверено» / «Играбельно») и отзывы на ProtonDB."
 [installed_user]="Программа установлена в твою папку: «Игровой оптимизатор» есть в меню приложений, в терминале — ~/.local/bin/game-optimizer."
 [nogtk_deck]="На Steam Deck окну программы не хватает GTK 4 (системная часть SteamOS только для чтения, ставить её нельзя) — открываю меню в терминале: все функции те же."
 [usage]="Команды:
  (без аргументов)   меню
  --status           что сейчас включено
  --game             игровой режим: максимум производительности
  --quiet            тихий режим: тише и холоднее
  --gpu-power ВАТТ   мощность видеокарты NVIDIA или AMD
  --charge-limit N   заряжать батарею до N %% (50–100)
  --restore          вернуть как было
  --swappiness N     подкачка, 0–200: 10 — меньше, 60 — по умолчанию (до перезагрузки)
  --journal-trim     журнал системы не больше 200 МБ (старые записи удаляются)
  --smart-install    поставить smartmontools, чтобы читать SMART (нужны права root)
  --smart-read       SMART всех дисков в JSON, только чтение (нужны права root)
  --info             сведения о компьютере
  --gui              окно программы
  --menu             меню в терминале
  --install          установить (значок в меню приложений; нужен sudo)
  --uninstall        удалить (сначала вернёт настройки)
  --lang ru|uk|en|de язык
  --version          версия"
)
UK=(
 [title]="Ігровий оптимізатор для Linux %s"
 [need_root]="Потрібні права root. Запусти так: sudo bash %s"
 [h_smart]="Здоров'я дисків (SMART)"
 [smart_have]="smartmontools вже встановлено"
 [smart_installing]="Встановлюю smartmontools…"
 [smart_installed]="smartmontools встановлено: тепер можна прочитати SMART"
 [smart_fail]="Не вдалося встановити smartmontools"
 [smart_none]="Нічим встановити smartmontools і немає smartctl: потрібен apt, dnf, pacman або zypper"
 [smart_nodisk]="Накопичувачі не знайдено"
 [rerun]="Перезапустити з sudo? [Т/н] "
 [cpu]="Процесор:   %s"
 [gov]="режим частоти %s"
 [boost1]="Boost увімк"
 [boost0]="Boost вимк"
 [power]="Живлення:   %s"
 [ppd]="профіль %s (power-profiles-daemon)"
 [pprof]="режим ноутбука %s (platform_profile)"
 [pnone]="профіль живлення не знайдено"
 [gpu]="Відеокарта: %s"
 [gpupw]="%s Вт (заводська %s, можна %s–%s)"
 [gpunone]="відеокарту NVIDIA або AMD не знайдено"
 [nvnodrv]="NVIDIA є, але її драйвер не відповідає. Після оновлення драйвера допомагає перезавантаження; якщо драйвера немає — встанови його"
 [bat]="Батарея:    %s%% (%s)"
 [batlim]="заряд до %s%%"
 [s_Charging]="заряджається"
 [s_Discharging]="від батареї"
 [s_Full]="заряджена"
 [s_Not charging]="не заряджається"
 [games]="Для ігор:   %s"
 [gm1]="GameMode встановлено"
 [gm0]="GameMode не встановлено"
 [changed]="Програма змінювала налаштування — пункт 6 поверне їх."
 [m1]="1) Ігровий режим — максимум продуктивності"
 [m2]="2) Тихий режим — тихіше й холодніше"
 [m3]="3) Потужність відеокарти…"
 [m4]="4) Ліміт заряду батареї…"
 [m5]="5) Поради для ігор на Linux"
 [m6]="6) Повернути як було"
 [m7]="7) Відомості про комп'ютер"
 [m8]="8) Встановити програму (значок у меню застосунків)"
 [m0]="0) Вихід"
 [choose]="Вибери пункт: "
 [badchoice]="Немає такого пункту."
 [h_game]="Ігровий режим"
 [h_quiet]="Тихий режим"
 [setppd]="Профіль живлення: %s."
 [noprof]="Профіль %s недоступний на цьому комп'ютері."
 [setprof]="Режим ноутбука: %s."
 [setgov]="Режим частоти процесора: %s."
 [boost_on]="CPU Boost увімкнено."
 [boost_off]="CPU Boost вимкнено — тихіше й холодніше."
 [nvset]="Потужність відеокарти: %s Вт (заводська %s Вт)."
 [nvfail]="Потужність відеокарти не змінилася: %s"
 [maxmap]="vm.max_map_count = %s — деяким іграм (CS2, DayZ, Hogwarts Legacy) попереднього значення не вистачало."
 [h_swap]="Підкачка (swap)"
 [swap_set]="vm.swappiness = %s — наскільки охоче система йде в підкачку. Менше — пам'ять лишається в ОЗП (для ігор і роботи за достатку пам'яті); 60 — за замовчуванням у Linux. Діє до перезавантаження."
 [swap_bad]="Потрібне число від 0 до 200, а не «%s»."
 [swap_zram]="Підкачка на цьому комп'ютері — у стиснутій пам'яті (zram), вона швидша за диск. Для неї це число зазвичай не зменшують."
 [swap_fail]="Не вдалося записати vm.swappiness."
 [swap_none]="У цій системі немає параметра vm.swappiness."
 [h_journal]="Системний журнал"
 [journal_done]="Системний журнал зменшено: старі записи видалено, лишилося близько 200 МБ або менше."
 [journal_none]="Журнал systemd (journalctl) у цій системі не знайдено."
 [journal_fail]="Не вдалося зменшити журнал."
 [split]="Split lock mitigation вимкнено — менше підгальмовувань у деяких іграх через Proton."
 [fail]="Не вдалося: %s"
 [untilreboot]="Діє до перезавантаження. Повернути одразу — «Повернути як було»."
 [keepsppd]="Профіль живлення лишиться й після перезавантаження, решта повернеться сама. Повернути все одразу — «Повернути як було»."
 [gmtip]="Порада: встанови GameMode і додай у Steam → Властивості гри → Параметри запуску: gamemoderun %%command%%"
 [laptip]="Ноутбук: грай від мережі — від батареї потужність сильно урізається."
 [done]="Готово."
 [partly]="Вдалося не все — дивись рядки зі знаком ⚠."
 [nobackup]="Не вдалося записати %s. Без цього запису не можна повернути «як було», тому нічого не змінюю."
 [gpuask]="Потужність відеокарти у ватах (%s–%s, заводська %s; Enter — скасувати): "
 [gpubad]="Потрібне число від %s до %s."
 [gpucant]="Потужність цієї відеокарти змінювати не можна — драйвер не дозволяє (на ноутбуках так буває)."
 [chask]="Заряджати батарею до скількох відсотків? (60 / 80 / 100; Enter — скасувати): "
 [chbad]="Потрібне число від 50 до 100."
 [chnone]="Ліміт заряду на цьому ноутбуці ядро не підтримує — налаштовується в BIOS або фірмовій програмі."
 [chset]="Батарея заряджається до %s%%."
 [asuscharge]="На ноутбуках ASUS ліміт може скидатися під час перезавантаження — тоді встанови його ще раз."
 [h_restore]="Повернути як було"
 [nothing]="Програма нічого не змінювала — повертати нічого."
 [back]="Повернув: %s → %s."
 [restored]="Усе повернулося як було."
 [h_tips]="Поради для ігор на Linux"
 [tip1]="Steam → Налаштування → Сумісність → увімкни Proton: так запускаються ігри для Windows."
 [tip2]="GameMode: sudo apt install gamemode (Ubuntu, Mint) · sudo dnf install gamemode (Fedora) · sudo pacman -S gamemode (Arch). У Steam: Параметри запуску → gamemoderun %%command%%"
 [tip3]="MangoHud показує FPS і температури в грі: mangohud %%command%%"
 [tip4]="NVIDIA: став драйвер із репозиторію дистрибутива (Ubuntu — «Додаткові драйвери»), а не з сайту."
 [tip5]="Ноутбук: грай від мережі — від батареї потужність сильно урізається."
 [tip6]="Налаштування цієї програми діють до перезавантаження — після нього все повертається саме (крім профілю живлення й ліміту заряду)."
 [enter]="Натисни Enter…"
 [h_info]="Відомості про комп'ютер"
 [i_pc]="Комп'ютер:    %s"
 [i_cpu]="Процесор:     %s"
 [i_gpu]="Відеокарта:   %s"
 [i_ram]="Пам'ять:      %s"
 [i_disk]="Накопичувачі: %s"
 [i_os]="Система:      %s"
 [i_up]="Час роботи:   %s"
 [i_load]="Зараз:        %s"
 [i_net]="Інтернет:     %s"
 [threads]="%s потоків"
 [ramused]="%s, зайнято %s%%"
 [ndisks]="дисків: %s"
 [days]="%s дн %s"
 [loadline]="процесор %s%% · процесів %s · служб працює %s"
 [loadline2]="процесор %s%% · процесів %s"
 [netline]="з увімкнення завантажено %s, надіслано %s"
 [sysdisk]="Диск:         зайнято %s з %s (%s)"
 [unknown]="не вдалося дізнатися"
 [nvsleep]="NVIDIA спить, щоб берегти батарею — прокинеться, коли знадобиться грі"
 [amdsleep]="AMD спить, щоб берегти батарею — прокинеться, коли знадобиться грі"
 [amdskip]="AMD спить, щоб берегти батарею, тому її потужність зараз не змінюю. Потрібна інша — запусти гру й повтори."
 [cmon]="збереження батареї увімк"
 [cmset]="Збереження батареї Lenovo увімкнено: заряд приблизно до 60–80 %% (точніше вирішує сам ноутбук)."
 [left]="Частину налаштувань зараз повернути не вдалося (служба не запущена, драйвер не завантажений або відеокарта спить) — їх запам'ятовано, повтори «Повернути як було» пізніше."
 [guiroot]="Вікно програми запускається без sudo: bash game-optimizer-linux.sh — права вона попросить сама. Зараз — меню в терміналі."
 [nodisplay]="Немає графічного сеансу — відкриваю меню в терміналі."
 [nogtk]="Для вікна програми потрібні Python і GTK 4. Встановити: %s"
 [askdeps]="Встановити зараз? [Т/н] "
 [noguifile]="Файл вікна програми не знайдено — завантаж game-optimizer-linux.sh заново зі сторінки випуску."
 [installed]="Програму встановлено: «Ігровий оптимізатор» є в меню застосунків, у терміналі — game-optimizer."
 [needdeps]="Для вікна програми ще потрібні Python і GTK 4: %s"
 [uninstalled]="Програму видалено: з меню застосунків і з папки %s."
 [notrestored]="Програма змінювала налаштування, а повернути їх без пароля адміністратора не можна. Тому поки нічого не видаляю. Запусти так: sudo bash %s --uninstall — вона поверне налаштування й видалиться."
 [unsure]="Без пароля адміністратора не видно, чи все повернуто «як було». Тому поки нічого не видаляю. Запусти так: sudo bash %s --uninstall — вона перевірить, поверне налаштування й видалиться."
 [deck]="Steam Deck: %s · %s"
 [deckcharge]="Якщо ліміт скидається — встанови його й у налаштуваннях Steam Deck (розділ «Живлення»): Steam у режимі гри може задати свій."
 [h_deck]="Steam Deck"
 [tipd1]="Режим гри → кнопка «…» → «Продуктивність»: обмеження FPS і частоти екрана (40 Гц на LCD, 45 Гц на OLED — помітно довше від батареї), ліміт потужності (TDP) і FSR."
 [tipd2]="Режими цієї програми діють у режимі робочого столу. У режимі гри потужністю керує Steam — там її задають у «Продуктивності»."
 [tipd3]="Для змін потрібен пароль адміністратора: у користувача deck його за замовчуванням немає — задай його в Konsole командою passwd."
 [tipd4]="Ліміт заряду є й у налаштуваннях Steam Deck (розділ «Живлення», у нових SteamOS) — якщо приставка весь час на зарядці, став 80 %%."
 [tipd5]="Перед купівлею гри дивись значок сумісності Steam Deck у магазині («Перевірено» / «Придатна для гри») і відгуки на ProtonDB."
 [installed_user]="Програму встановлено у твою папку: «Ігровий оптимізатор» є в меню застосунків, у терміналі — ~/.local/bin/game-optimizer."
 [nogtk_deck]="На Steam Deck вікну програми бракує GTK 4 (системна частина SteamOS лише для читання, ставити її не можна) — відкриваю меню в терміналі: усі функції ті самі."
 [usage]="Команди:
  (без аргументів)   меню
  --status           що зараз увімкнено
  --game             ігровий режим: максимум продуктивності
  --quiet            тихий режим: тихіше й холодніше
  --gpu-power ВАТТ   потужність відеокарти NVIDIA або AMD
  --charge-limit N   заряджати батарею до N %% (50–100)
  --restore          повернути як було
  --swappiness N     підкачка, 0–200: 10 — менше, 60 — за замовчуванням (до перезавантаження)
  --journal-trim     системний журнал не більший за 200 МБ (старі записи видаляються)
  --smart-install    встановити smartmontools, щоб читати SMART (потрібні права root)
  --smart-read       SMART усіх дисків у JSON, лише читання (потрібні права root)
  --info             відомості про комп'ютер
  --gui              вікно програми
  --menu             меню в терміналі
  --install          встановити (значок у меню застосунків; потрібен sudo)
  --uninstall        видалити (спершу поверне налаштування)
  --lang ru|uk|en|de мова
  --version          версія"
)
EN=(
 [title]="Game Optimizer for Linux %s"
 [need_root]="Root rights are needed. Run: sudo bash %s"
 [h_smart]="Disk health (SMART)"
 [smart_have]="smartmontools is already installed"
 [smart_installing]="Installing smartmontools…"
 [smart_installed]="smartmontools installed: SMART can be read now"
 [smart_fail]="Could not install smartmontools"
 [smart_none]="No smartctl and no package manager to install it: needs apt, dnf, pacman or zypper"
 [smart_nodisk]="No disks found"
 [rerun]="Restart with sudo? [Y/n] "
 [cpu]="CPU:      %s"
 [gov]="governor %s"
 [boost1]="Boost on"
 [boost0]="Boost off"
 [power]="Power:    %s"
 [ppd]="profile %s (power-profiles-daemon)"
 [pprof]="laptop mode %s (platform_profile)"
 [pnone]="no power profile found"
 [gpu]="GPU:      %s"
 [gpupw]="%s W (default %s, allowed %s–%s)"
 [gpunone]="no NVIDIA or AMD GPU found"
 [nvnodrv]="there is an NVIDIA card, but its driver isn't responding. After a driver update a reboot helps; if the driver isn't installed, install it"
 [bat]="Battery:  %s%% (%s)"
 [batlim]="charge up to %s%%"
 [s_Charging]="charging"
 [s_Discharging]="on battery"
 [s_Full]="full"
 [s_Not charging]="not charging"
 [games]="Gaming:   %s"
 [gm1]="GameMode installed"
 [gm0]="GameMode not installed"
 [changed]="The app changed settings — option 6 restores them."
 [m1]="1) Gaming mode — maximum performance"
 [m2]="2) Quiet mode — quieter and cooler"
 [m3]="3) GPU power limit…"
 [m4]="4) Battery charge limit…"
 [m5]="5) Tips for gaming on Linux"
 [m6]="6) Restore"
 [m7]="7) PC information"
 [m8]="8) Install the app (icon in the app menu)"
 [m0]="0) Exit"
 [choose]="Choose: "
 [badchoice]="No such option."
 [h_game]="Gaming mode"
 [h_quiet]="Quiet mode"
 [setppd]="Power profile: %s."
 [noprof]="The %s profile is not available on this computer."
 [setprof]="Laptop mode: %s."
 [setgov]="CPU governor: %s."
 [boost_on]="CPU Boost on."
 [boost_off]="CPU Boost off — quieter and cooler."
 [nvset]="GPU power limit: %s W (default %s W)."
 [nvfail]="GPU power limit unchanged: %s"
 [maxmap]="vm.max_map_count = %s — some games (CS2, DayZ, Hogwarts Legacy) needed more than before."
 [h_swap]="Swap"
 [swap_set]="vm.swappiness = %s — how eagerly the system swaps. Lower keeps memory in RAM (for games and work when RAM is plenty); 60 is the Linux default. Lasts until reboot."
 [swap_bad]="Need a number from 0 to 200, not “%s”."
 [swap_zram]="Swap on this computer is compressed memory (zram), which is faster than a drive. This number is usually not lowered for it."
 [swap_fail]="Could not write vm.swappiness."
 [swap_none]="This system has no vm.swappiness setting."
 [h_journal]="System journal"
 [journal_done]="The system journal is smaller now: old entries were deleted, about 200 MB or less is left."
 [journal_none]="No systemd journal (journalctl) found on this system."
 [journal_fail]="Could not shrink the journal."
 [split]="Split lock mitigation off — fewer stutters in some games under Proton."
 [fail]="Failed: %s"
 [untilreboot]="Lasts until reboot. To undo now — «Restore»."
 [keepsppd]="The power profile stays after a reboot; the rest goes back by itself. To undo everything now — «Restore»."
 [gmtip]="Tip: install GameMode and add to Steam → game Properties → Launch options: gamemoderun %%command%%"
 [laptip]="Laptop: play plugged in — on battery the power is heavily limited."
 [done]="Done."
 [partly]="Not everything worked — see the lines marked ⚠."
 [nobackup]="Couldn't write %s. Without it your settings couldn't be restored, so nothing was changed."
 [gpuask]="GPU power limit in watts (%s–%s, default %s; Enter — cancel): "
 [gpubad]="Enter a number from %s to %s."
 [gpucant]="This GPU's power limit can't be changed — the driver doesn't allow it (common on laptops)."
 [chask]="Charge the battery up to what percent? (60 / 80 / 100; Enter — cancel): "
 [chbad]="Enter a number from 50 to 100."
 [chnone]="The kernel doesn't support a charge limit on this laptop — set it in BIOS or the vendor app."
 [chset]="Battery charges up to %s%%."
 [asuscharge]="On ASUS laptops the limit may reset after a reboot — just set it again then."
 [h_restore]="Restore"
 [nothing]="The app hasn't changed anything — nothing to restore."
 [back]="Restored: %s → %s."
 [restored]="Everything is back as it was."
 [h_tips]="Tips for gaming on Linux"
 [tip1]="Steam → Settings → Compatibility → enable Proton: that's how Windows games run."
 [tip2]="GameMode: sudo apt install gamemode (Ubuntu, Mint) · sudo dnf install gamemode (Fedora) · sudo pacman -S gamemode (Arch). In Steam: Launch options → gamemoderun %%command%%"
 [tip3]="MangoHud shows FPS and temperatures in game: mangohud %%command%%"
 [tip4]="NVIDIA: install the driver from your distro's repository (Ubuntu — «Additional Drivers»), not from the website."
 [tip5]="Laptop: play plugged in — on battery the power is heavily limited."
 [tip6]="This app's settings last until reboot — after that everything goes back by itself (except the power profile and charge limit)."
 [enter]="Press Enter…"
 [h_info]="PC information"
 [i_pc]="Computer: %s"
 [i_cpu]="CPU:      %s"
 [i_gpu]="GPU:      %s"
 [i_ram]="Memory:   %s"
 [i_disk]="Storage:  %s"
 [i_os]="System:   %s"
 [i_up]="Uptime:   %s"
 [i_load]="Now:      %s"
 [i_net]="Internet: %s"
 [threads]="%s threads"
 [ramused]="%s, %s%% used"
 [ndisks]="drives: %s"
 [days]="%s d %s"
 [loadline]="CPU %s%% · %s processes · %s services running"
 [loadline2]="CPU %s%% · %s processes"
 [netline]="since boot: %s downloaded, %s uploaded"
 [sysdisk]="Drive:    %s of %s used (%s)"
 [unknown]="couldn't find out"
 [nvsleep]="NVIDIA is asleep to save battery — it wakes up when a game needs it"
 [amdsleep]="AMD is asleep to save battery — it wakes up when a game needs it"
 [amdskip]="AMD is asleep to save battery, so its power isn't changed now. If you need that, start a game and try again."
 [cmon]="battery conservation on"
 [cmset]="Lenovo battery conservation is on: charging stops at about 60–80%% (the laptop decides exactly)."
 [left]="Some settings couldn't be restored right now (a service isn't running, a driver isn't loaded or the GPU is asleep) — they're remembered; run «Restore» again later."
 [guiroot]="The app window runs without sudo: bash game-optimizer-linux.sh — it asks for rights when needed. Opening the terminal menu now."
 [nodisplay]="No graphical session — opening the terminal menu."
 [nogtk]="The app window needs Python and GTK 4. Install: %s"
 [askdeps]="Install now? [Y/n] "
 [noguifile]="App window file not found — download game-optimizer-linux.sh again from the release page."
 [installed]="Installed: «Game Optimizer» is in the app menu; in a terminal — game-optimizer."
 [needdeps]="The app window still needs Python and GTK 4: %s"
 [uninstalled]="Removed from the app menu and from %s."
 [notrestored]="The app changed settings, and they can't be restored without the administrator password. So nothing is removed yet. Run: sudo bash %s --uninstall — it restores the settings and then uninstalls."
 [unsure]="Without the administrator password there's no telling whether everything was restored. So nothing is removed yet. Run: sudo bash %s --uninstall — it checks, restores the settings and then uninstalls."
 [deck]="Steam Deck: %s · %s"
 [deckcharge]="If the limit resets, also set it in the Steam Deck settings (Power section): Steam in Gaming Mode may apply its own."
 [h_deck]="Steam Deck"
 [tipd1]="Gaming Mode → «…» button → Performance: frame rate and refresh rate limits (40 Hz on LCD, 45 Hz on OLED — noticeably longer battery life), power limit (TDP) and FSR."
 [tipd2]="This app's modes work in Desktop Mode. In Gaming Mode Steam controls power — set it under Performance."
 [tipd3]="Changes need an admin password: the deck user has none by default — set one in Konsole with passwd."
 [tipd4]="The Steam Deck settings also have a charge limit (Power section, in newer SteamOS) — if the Deck is always plugged in, use 80%%."
 [tipd5]="Before buying a game, check its Steam Deck compatibility badge in the store (Verified / Playable) and ProtonDB reports."
 [installed_user]="Installed in your home folder: «Game Optimizer» is in the app menu; in a terminal — ~/.local/bin/game-optimizer."
 [nogtk_deck]="On Steam Deck the app window needs GTK 4, which can't be installed (SteamOS system files are read-only) — opening the terminal menu: all features are the same."
 [usage]="Commands:
  (no arguments)     menu
  --status           what is on now
  --game             gaming mode: maximum performance
  --quiet            quiet mode: quieter and cooler
  --gpu-power WATTS  NVIDIA or AMD GPU power limit
  --charge-limit N   charge the battery up to N %% (50–100)
  --restore          restore
  --swappiness N     swap, 0–200: 10 — less, 60 — default (until reboot)
  --journal-trim     system journal at most 200 MB (old entries are deleted)
  --smart-install    install smartmontools to read SMART (needs root)
  --smart-read       SMART of all disks as JSON, read-only (needs root)
  --info             PC information
  --gui              app window
  --menu             terminal menu
  --install          install (icon in the app menu; needs sudo)
  --uninstall        uninstall (restores settings first)
  --lang ru|uk|en|de language
  --version          version"
)
DE=(
 [title]="Game Optimizer für Linux %s"
 [need_root]="Root-Rechte nötig. Ausführen: sudo bash %s"
 [h_smart]="Laufwerkszustand (SMART)"
 [smart_have]="smartmontools ist bereits installiert"
 [smart_installing]="smartmontools wird installiert…"
 [smart_installed]="smartmontools installiert: SMART kann jetzt gelesen werden"
 [smart_fail]="smartmontools konnte nicht installiert werden"
 [smart_none]="Kein smartctl und kein Paketmanager zum Installieren: apt, dnf, pacman oder zypper nötig"
 [smart_nodisk]="Keine Datenträger gefunden"
 [rerun]="Mit sudo neu starten? [J/n] "
 [cpu]="CPU:      %s"
 [gov]="Governor %s"
 [boost1]="Boost an"
 [boost0]="Boost aus"
 [power]="Energie:  %s"
 [ppd]="Profil %s (power-profiles-daemon)"
 [pprof]="Laptop-Modus %s (platform_profile)"
 [pnone]="kein Energieprofil gefunden"
 [gpu]="GPU:      %s"
 [gpupw]="%s W (Standard %s, erlaubt %s–%s)"
 [gpunone]="keine NVIDIA- oder AMD-Grafikkarte gefunden"
 [nvnodrv]="NVIDIA ist vorhanden, aber ihr Treiber antwortet nicht. Nach einem Treiber-Update hilft ein Neustart; fehlt der Treiber, installiere ihn"
 [bat]="Akku:     %s%% (%s)"
 [batlim]="Ladelimit %s%%"
 [s_Charging]="lädt"
 [s_Discharging]="im Akkubetrieb"
 [s_Full]="voll"
 [s_Not charging]="lädt nicht"
 [games]="Spielen:  %s"
 [gm1]="GameMode installiert"
 [gm0]="GameMode nicht installiert"
 [changed]="Die App hat Einstellungen geändert — Punkt 6 stellt sie wieder her."
 [m1]="1) Spielmodus — maximale Leistung"
 [m2]="2) Leiser Modus — leiser und kühler"
 [m3]="3) Leistungslimit der Grafikkarte…"
 [m4]="4) Ladelimit des Akkus…"
 [m5]="5) Tipps zum Spielen unter Linux"
 [m6]="6) Wiederherstellen"
 [m7]="7) PC-Informationen"
 [m8]="8) App installieren (Symbol im App-Menü)"
 [m0]="0) Beenden"
 [choose]="Auswahl: "
 [badchoice]="Diesen Punkt gibt es nicht."
 [h_game]="Spielmodus"
 [h_quiet]="Leiser Modus"
 [setppd]="Energieprofil: %s."
 [noprof]="Das Profil %s ist auf diesem Computer nicht verfügbar."
 [setprof]="Laptop-Modus: %s."
 [setgov]="CPU-Governor: %s."
 [boost_on]="CPU-Boost an."
 [boost_off]="CPU-Boost aus — leiser und kühler."
 [nvset]="Leistungslimit der Grafikkarte: %s W (Standard %s W)."
 [nvfail]="Leistungslimit der Grafikkarte nicht geändert: %s"
 [maxmap]="vm.max_map_count = %s — manche Spiele (CS2, DayZ, Hogwarts Legacy) brauchten mehr als vorher."
 [h_swap]="Auslagerung (swap)"
 [swap_set]="vm.swappiness = %s — wie schnell das System in den Auslagerungsspeicher wechselt. Niedriger hält Daten im RAM (für Spiele und Arbeit bei genug Speicher); 60 ist der Linux-Standard. Gilt bis zum Neustart."
 [swap_bad]="Nötig ist eine Zahl von 0 bis 200, nicht „%s“."
 [swap_zram]="Die Auslagerung liegt hier im komprimierten Arbeitsspeicher (zram), der schneller ist als ein Laufwerk. Dafür senkt man diese Zahl üblicherweise nicht."
 [swap_fail]="vm.swappiness konnte nicht geschrieben werden."
 [swap_none]="Dieses System hat keinen Parameter vm.swappiness."
 [h_journal]="Systemprotokoll"
 [journal_done]="Das Systemprotokoll ist jetzt kleiner: alte Einträge wurden gelöscht, übrig sind etwa 200 MB oder weniger."
 [journal_none]="In diesem System wurde kein systemd-Journal (journalctl) gefunden."
 [journal_fail]="Das Protokoll konnte nicht verkleinert werden."
 [split]="Split-Lock-Schutz aus — weniger Ruckler in manchen Spielen unter Proton."
 [fail]="Fehlgeschlagen: %s"
 [untilreboot]="Gilt bis zum Neustart. Jetzt rückgängig machen — „Wiederherstellen“."
 [keepsppd]="Das Energieprofil bleibt auch nach einem Neustart, der Rest geht von selbst zurück. Alles sofort rückgängig machen — „Wiederherstellen“."
 [gmtip]="Tipp: installiere GameMode und trag in Steam → Eigenschaften des Spiels → Startoptionen ein: gamemoderun %%command%%"
 [laptip]="Laptop: spiel am Netz — im Akkubetrieb ist die Leistung stark begrenzt."
 [done]="Fertig."
 [partly]="Nicht alles hat geklappt — siehe die Zeilen mit ⚠."
 [nobackup]="%s konnte nicht geschrieben werden. Ohne diesen Eintrag ließe sich nichts wiederherstellen, deshalb wurde nichts geändert."
 [gpuask]="Leistungslimit der Grafikkarte in Watt (%s–%s, Standard %s; Enter — abbrechen): "
 [gpubad]="Gib eine Zahl von %s bis %s ein."
 [gpucant]="Das Leistungslimit dieser Grafikkarte lässt sich nicht ändern — der Treiber erlaubt es nicht (bei Laptops häufig)."
 [chask]="Bis zu wie viel Prozent soll der Akku laden? (60 / 80 / 100; Enter — abbrechen): "
 [chbad]="Gib eine Zahl von 50 bis 100 ein."
 [chnone]="Der Kernel unterstützt auf diesem Laptop kein Ladelimit — stell es im BIOS oder in der Hersteller-App ein."
 [chset]="Der Akku lädt bis %s%%."
 [asuscharge]="Auf ASUS-Laptops kann das Limit nach einem Neustart zurückgesetzt sein — stell es dann einfach noch einmal ein."
 [h_restore]="Wiederherstellen"
 [nothing]="Die App hat nichts geändert — nichts wiederherzustellen."
 [back]="Wiederhergestellt: %s → %s."
 [restored]="Alles ist wieder wie vorher."
 [h_tips]="Tipps zum Spielen unter Linux"
 [tip1]="Steam → Einstellungen → Kompatibilität → Proton einschalten: so laufen Windows-Spiele."
 [tip2]="GameMode: sudo apt install gamemode (Ubuntu, Mint) · sudo dnf install gamemode (Fedora) · sudo pacman -S gamemode (Arch). In Steam: Startoptionen → gamemoderun %%command%%"
 [tip3]="MangoHud zeigt FPS und Temperaturen im Spiel: mangohud %%command%%"
 [tip4]="NVIDIA: installiere den Treiber aus den Paketquellen deiner Distribution (Ubuntu — „Zusätzliche Treiber“), nicht von der Website."
 [tip5]="Laptop: spiel am Netz — im Akkubetrieb ist die Leistung stark begrenzt."
 [tip6]="Die Einstellungen dieser App gelten bis zum Neustart — danach ist alles von selbst wieder wie vorher (außer Energieprofil und Ladelimit)."
 [enter]="Enter drücken…"
 [h_info]="PC-Informationen"
 [i_pc]="Computer: %s"
 [i_cpu]="CPU:      %s"
 [i_gpu]="GPU:      %s"
 [i_ram]="Arbeitsspeicher: %s"
 [i_disk]="Laufwerk: %s"
 [i_os]="System:   %s"
 [i_up]="Laufzeit: %s"
 [i_load]="Jetzt:    %s"
 [i_net]="Internet: %s"
 [threads]="%s Threads"
 [ramused]="%s, %s%% belegt"
 [ndisks]="Laufwerke: %s"
 [days]="%s T. %s"
 [loadline]="CPU %s%% · %s Prozesse · %s Dienste laufen"
 [loadline2]="CPU %s%% · %s Prozesse"
 [netline]="seit dem Start: %s empfangen, %s gesendet"
 [sysdisk]="Laufwerk: %s von %s belegt (%s)"
 [unknown]="nicht ermittelbar"
 [nvsleep]="NVIDIA schläft, um Akku zu sparen — sie wacht auf, wenn ein Spiel sie braucht"
 [amdsleep]="AMD schläft, um Akku zu sparen — sie wacht auf, wenn ein Spiel sie braucht"
 [amdskip]="AMD schläft, um Akku zu sparen, deshalb bleibt ihre Leistung jetzt unverändert. Brauchst du das, starte ein Spiel und versuch es noch einmal."
 [cmon]="Akkuschonung an"
 [cmset]="Lenovo-Akkuschonung ist an: das Laden stoppt bei etwa 60–80 %% (genau entscheidet der Laptop)."
 [left]="Manche Einstellungen ließen sich gerade nicht wiederherstellen (ein Dienst läuft nicht, ein Treiber ist nicht geladen oder die Grafikkarte schläft) — sie sind gemerkt; führ „Wiederherstellen“ später erneut aus."
 [guiroot]="Das App-Fenster läuft ohne sudo: bash game-optimizer-linux.sh — es fragt bei Bedarf nach Rechten. Öffne jetzt das Terminal-Menü."
 [nodisplay]="Keine grafische Sitzung — öffne das Terminal-Menü."
 [nogtk]="Das App-Fenster braucht Python und GTK 4. Installieren: %s"
 [askdeps]="Jetzt installieren? [J/n] "
 [noguifile]="Datei des App-Fensters nicht gefunden — lade game-optimizer-linux.sh erneut von der Release-Seite herunter."
 [installed]="Installiert: „Game Optimizer“ ist im App-Menü; im Terminal — game-optimizer."
 [needdeps]="Das App-Fenster braucht noch Python und GTK 4: %s"
 [uninstalled]="Entfernt: aus dem App-Menü und aus %s."
 [notrestored]="Die App hat Einstellungen geändert und kann sie ohne Administratorpasswort nicht wiederherstellen. Deshalb wird noch nichts entfernt. Ausführen: sudo bash %s --uninstall — sie stellt die Einstellungen wieder her und deinstalliert sich."
 [unsure]="Ohne Administratorpasswort lässt sich nicht sehen, ob alles wiederhergestellt ist. Deshalb wird noch nichts entfernt. Ausführen: sudo bash %s --uninstall — sie prüft das, stellt die Einstellungen wieder her und deinstalliert sich."
 [deck]="Steam Deck: %s · %s"
 [deckcharge]="Wird das Limit zurückgesetzt, stell es auch in den Steam-Deck-Einstellungen ein (Bereich Energie): Steam im Gaming-Modus kann sein eigenes setzen."
 [h_deck]="Steam Deck"
 [tipd1]="Gaming-Modus → Taste „…“ → Leistung: Begrenzung von Bildrate und Bildwiederholrate (40 Hz bei LCD, 45 Hz bei OLED — spürbar längere Akkulaufzeit), Leistungslimit (TDP) und FSR."
 [tipd2]="Die Modi dieser App wirken im Desktop-Modus. Im Gaming-Modus steuert Steam die Energie — stell sie unter Leistung ein."
 [tipd3]="Änderungen brauchen ein Administratorpasswort: der Benutzer deck hat standardmäßig keins — leg eins in Konsole mit passwd fest."
 [tipd4]="Die Steam-Deck-Einstellungen haben auch ein Ladelimit (Bereich Energie, in neueren SteamOS-Versionen) — hängt das Deck immer am Netz, nimm 80 %%."
 [tipd5]="Prüf vor dem Kauf eines Spiels die Steam-Deck-Kompatibilität im Shop (Verifiziert / Spielbar) und die Berichte auf ProtonDB."
 [installed_user]="In deinem Home-Ordner installiert: „Game Optimizer“ ist im App-Menü; im Terminal — ~/.local/bin/game-optimizer."
 [nogtk_deck]="Auf dem Steam Deck braucht das App-Fenster GTK 4, das sich nicht installieren lässt (die SteamOS-Systemdateien sind schreibgeschützt) — öffne das Terminal-Menü: alle Funktionen sind dieselben."
 [usage]="Befehle:
  (ohne Argumente)   Menü
  --status           was gerade an ist
  --game             Spielmodus: maximale Leistung
  --quiet            leiser Modus: leiser und kühler
  --gpu-power WATT   Leistungslimit der NVIDIA- oder AMD-Grafikkarte
  --charge-limit N   den Akku bis N %% laden (50–100)
  --restore          wiederherstellen
  --swappiness N     Auslagerung, 0–200: 10 — weniger, 60 — Standard (bis zum Neustart)
  --journal-trim     Systemprotokoll höchstens 200 MB (alte Einträge werden gelöscht)
  --smart-install    smartmontools installieren, um SMART zu lesen (Root nötig)
  --smart-read       SMART aller Datenträger als JSON, nur lesen (Root nötig)
  --info             PC-Informationen
  --gui              App-Fenster
  --menu             Terminal-Menü
  --install          installieren (Symbol im App-Menü; braucht sudo)
  --uninstall        deinstallieren (stellt vorher die Einstellungen wieder her)
  --lang ru|uk|en|de Sprache
  --version          Version"
)

LNG=""
detect_lang() {
  local l="${LC_ALL:-${LC_MESSAGES:-${LANG:-en}}}"
  case "$l" in uk*) LNG=uk ;; ru*) LNG=ru ;; de*) LNG=de ;; *) LNG=en ;; esac
}

msg() {   # msg КЛЮЧ [аргументы] — текст на выбранном языке
  local k="$1"; shift
  local f=""
  case "$LNG" in
    uk) f="${UK[$k]:-}" ;;
    ru) f="${RU[$k]:-}" ;;
    de) f="${DE[$k]:-}" ;;
    *)  f="${EN[$k]:-}" ;;
  esac
  [ -z "$f" ] && f="${EN[$k]:-$k}"
  # shellcheck disable=SC2059
  printf "$f" "$@"
}

if [ -t 1 ]; then C_OK=$'\e[32m'; C_WARN=$'\e[33m'; C_HEAD=$'\e[1;36m'; C_DIM=$'\e[2m'; C_0=$'\e[0m'
else C_OK=""; C_WARN=""; C_HEAD=""; C_DIM=""; C_0=""; fi
ok()   { printf '%s✔%s %s\n' "$C_OK" "$C_0" "$(msg "$@")"; }
warn() { printf '%s⚠%s %s\n' "$C_WARN" "$C_0" "$(msg "$@")"; }
head_() { printf '\n%s%s%s\n' "$C_HEAD" "$(msg "$@")" "$C_0"; }
dim()  { printf '%s%s%s\n' "$C_DIM" "$(msg "$@")" "$C_0"; }

# ---------------------------------------------------------------- система
has() { command -v "$1" >/dev/null 2>&1; }
rd()  { [ -r "$1" ] && head -n1 "$1" 2>/dev/null | tr -d '\n'; }
wr()  { [ -e "$1" ] || return 1; printf '%s\n' "$2" > "$1" 2>/dev/null; }
int() { local x="${1// /}"; x="${x%%.*}"; [[ "$x" =~ ^[0-9]+$ ]] && printf '%s' "$x" || printf '0'; }
# права root; на подменённой системе (самопроверка) — право писать в неё
is_root() { [ "$(id -u)" -eq 0 ] || { [ -n "$R" ] && [ -w "$R" ]; }; }

need_root() {
  is_root && return 0
  warn need_root "$0"
  return 1
}

cpu_name() { grep -m1 'model name' "$R/proc/cpuinfo" 2>/dev/null | cut -d: -f2- | sed 's/^ *//'; }
gov_get()  { rd "$CPU/cpu0/cpufreq/scaling_governor"; }
gov_has()  { rd "$CPU/cpu0/cpufreq/scaling_available_governors" | tr ' ' '\n' | grep -qx "$1"; }
gov_set()  { local f okc=1; for f in "$CPU"/cpu[0-9]*/cpufreq/scaling_governor; do wr "$f" "$1" && okc=0; done; return $okc; }

boost_get() {   # 1 — включён, 0 — выключен, пусто — не управляется
  if [ -e "$CPU/intel_pstate/no_turbo" ]; then [ "$(rd "$CPU/intel_pstate/no_turbo")" = "0" ] && echo 1 || echo 0
  elif [ -e "$CPU/cpufreq/boost" ]; then [ "$(rd "$CPU/cpufreq/boost")" = "1" ] && echo 1 || echo 0
  fi
}
boost_set() {
  if [ -e "$CPU/intel_pstate/no_turbo" ]; then wr "$CPU/intel_pstate/no_turbo" "$([ "$1" = 1 ] && echo 0 || echo 1)"
  elif [ -e "$CPU/cpufreq/boost" ]; then wr "$CPU/cpufreq/boost" "$1"
  else return 1; fi
}

# Тихий режим: у intel_pstate и amd-pstate «powersave» сам поднимает частоту под нагрузкой, а у остальных драйверов
# так называется «всегда самая низкая частота» — там берём режим, который следит за нагрузкой.
quiet_gov() { local g; for g in schedutil ondemand conservative; do gov_has "$g" && { echo "$g"; return 0; }; done; echo powersave; }

# Профиль питания рабочего стола — служба power-profiles-daemon. В Fedora 41 и новее вместо неё tuned-ppd:
# служба в D-Bus та же, а команды powerprofilesctl нет — тогда говорим со службой через busctl.
PPD_CUR=""; PPD_ALL=""; PPD_BUS=""
ppd_ok() {   # читает профиль и список доступных; 1 — службы нет
  local out b p
  PPD_CUR=""; PPD_ALL=""; PPD_BUS=""
  if has powerprofilesctl && out="$(powerprofilesctl list 2>/dev/null)" && [ -n "$out" ]; then
    PPD_CUR="$(sed -n 's/^\*  *\([a-z-]*\):$/\1/p' <<< "$out" | head -n1)"
    PPD_ALL="$(sed -n 's/^[ *]*\([a-z-]*\):$/\1/p' <<< "$out")"
    [ -n "$PPD_CUR" ] || PPD_CUR="$(powerprofilesctl get 2>/dev/null | head -n1 | tr -d ' \n')"
  elif b="$(command -v busctl)" && { [ -z "$R" ] || [ "${b#"$R"/}" != "$b" ]; }; then   # самопроверка настоящую службу не трогает
    for b in org.freedesktop.UPower.PowerProfiles net.hadess.PowerProfiles; do
      p="/${b//.//}"
      out="$(busctl --system get-property "$b" "$p" "$b" ActiveProfile 2>/dev/null)" || continue
      PPD_CUR="$(sed -n 's/^s "\([a-z-]*\)"$/\1/p' <<< "$out")"
      [ -n "$PPD_CUR" ] || continue
      PPD_BUS="$b"
      PPD_ALL="$(busctl --system get-property "$b" "$p" "$b" Profiles 2>/dev/null | grep -o '"Profile" s "[a-z-]*"' | sed 's/.* "\(.*\)"$/\1/')"
      break
    done
  fi
  [ -n "$PPD_CUR" ]
}
ppd_has()  { grep -qx -- "$1" <<< "$PPD_ALL"; }
ppd_set()  {
  if [ -n "$PPD_BUS" ]; then busctl --system set-property "$PPD_BUS" "/${PPD_BUS//.//}" "$PPD_BUS" ActiveProfile s "$1" >/dev/null 2>&1
  else powerprofilesctl set "$1" >/dev/null 2>&1; fi
}
prof_has() { rd "${PROFILE}_choices" | tr ' ' '\n' | grep -qx "$1"; }

NV_NAME=""; NV_CUR=0; NV_DEF=0; NV_MIN=0; NV_MAX=0; NV_TEMP=""
nv_read() {
  NV_NAME=""; NV_CUR=0; NV_DEF=0; NV_MIN=0; NV_MAX=0; NV_TEMP=""
  has nvidia-smi || return 1
  local out a b c d e f
  # драйвер не отвечает — nvidia-smi пишет ошибку туда же, куда и данные: верим только успешному ответу из шести полей
  out=$(nvidia-smi -i 0 --query-gpu=name,power.limit,power.default_limit,power.min_limit,power.max_limit,temperature.gpu --format=csv,noheader,nounits 2>/dev/null) || return 1
  IFS=',' read -r a b c d e f <<< "${out%%$'\n'*}"
  [ -n "$f" ] || return 1
  NV_NAME="$(echo "$a" | sed 's/^ *//;s/ *$//')"
  [ -n "$NV_NAME" ] || return 1
  NV_CUR=$(int "$b"); NV_DEF=$(int "$c"); NV_MIN=$(int "$d"); NV_MAX=$(int "$e"); NV_TEMP=$(int "$f")
  return 0
}
nv_can() { [ "$NV_MAX" -gt 0 ] && [ "$NV_MIN" -gt 0 ] && [ "$NV_MAX" -ge "$NV_MIN" ]; }
nv_set() {   # nv_set ВАТТ — печатает ошибку драйвера, если не вышло
  local out
  out=$(nvidia-smi -i 0 -pl "$1" 2>&1) && return 0
  echo "$out" | grep -v '^\s*$' | head -n1
  return 1
}

# видеокарта AMD (драйвер amdgpu): лимит мощности в hwmon, в микроваттах
AMD_HW=""; AMD_NAME=""; AMD_CUR=0; AMD_DEF=0; AMD_MIN=0; AMD_MAX=0; AMD_TEMP=0; AMD_SLEEP=0
amd_name() {   # amd_name ПАПКА — название видеокарты: product_name драйвер заполняет только у серверных, у остальных — по списку libdrm
  local n ids="$R/usr/share/libdrm/amdgpu.ids"
  n="$(rd "$1/product_name")"
  if [ -z "$n" ] && [ -r "$ids" ]; then
    n="$(awk -F',[ \t]*' -v d="$(rd "$1/device")" -v r="$(rd "$1/revision")" '
      BEGIN { d = toupper(substr(d, 3)); r = toupper(substr(r, 3)) } NF >= 3 && $1 == d && $2 == r { print $3; exit }' "$ids")"
  fi
  case "$n" in ""|"AMD Custom GPU"*) n="AMD Radeon" ;; esac
  printf '%s' "$n"
}
# Видеокарта AMD с настраиваемой мощностью. Если их несколько — самая мощная (отдельная, а не встроенная в Ryzen).
# Встроенную графику Ryzen (до 30 Вт) не трогаем: её лимит — это часть лимита всего процессора. Исключение — Steam Deck.
amd_read() {
  local c h n best="" bestmax=0 mx cname=""
  AMD_HW=""; AMD_SLEEP=0
  for c in "$R"/sys/class/drm/card*; do
    n="${c##*/}"; [[ "$n" =~ ^card[0-9]+$ ]] || continue
    [ "$(rd "$c/device/vendor")" = "0x1002" ] || continue
    # отдельная видеокарта ноутбука спит — её датчики не читаем: чтение её будит
    if [ "$(rd "$c/device/power/runtime_status")" = "suspended" ]; then AMD_SLEEP=1; AMD_NAME="$(amd_name "$c/device")"; continue; fi
    for h in "$c"/device/hwmon/hwmon*; do
      [ -e "$h/power1_cap" ] || continue
      mx=$(( $(int "$(rd "$h/power1_cap_max")") / 1000000 ))
      if [ -z "$best" ] || [ "$mx" -gt "$bestmax" ]; then best="$h"; bestmax=$mx; cname="$c"; fi
    done
  done
  [ -n "$best" ] || return 1
  if [ "$bestmax" -lt 30 ] && ! deck_model >/dev/null; then return 1; fi
  AMD_HW="$best"
  AMD_NAME="$(amd_name "$cname/device")"
  AMD_CUR=$(( $(int "$(rd "$best/power1_cap")") / 1000000 ))
  AMD_MAX=$bestmax
  AMD_MIN=$(( $(int "$(rd "$best/power1_cap_min")") / 1000000 ))
  AMD_DEF=$(( $(int "$(rd "$best/power1_cap_default")") / 1000000 ))
  [ "$AMD_DEF" -gt 0 ] || AMD_DEF=$AMD_CUR
  AMD_TEMP=$(( $(int "$(rd "$best/temp1_input")") / 1000 ))
  return 0
}
amd_can() { [ "$AMD_MAX" -gt 0 ] && [ "$AMD_MAX" -ge "$AMD_MIN" ]; }
amd_set() { wr "$AMD_HW/power1_cap" $(( $1 * 1000000 )); }

# Батарея ноутбука: не только BAT0/BAT1 (бывает CMB0, BATC…), но не батарейки мышек и геймпадов
bat_dir() {
  local b
  for b in "$PSUP"/*; do
    [ -e "$b/capacity" ] || continue
    [ ! -e "$b/type" ] || [ "$(rd "$b/type")" = "Battery" ] || continue
    [ "$(rd "$b/scope")" = "Device" ] && continue
    case "${b##*/}" in hidpp_*|hid-*|ps-controller*|*-battery-*|wacom_*|nintendo_*) continue ;; esac
    echo "$b"; return 0
  done
  return 1
}

# Steam Deck: Valve Jupiter — LCD, Galileo — OLED; SteamOS — Linux на основе Arch с системой «только для чтения»
deck_model() {
  [ "$(rd "$R/sys/class/dmi/id/sys_vendor")" = "Valve" ] || return 1
  case "$(rd "$R/sys/class/dmi/id/product_name")" in
    Jupiter) echo "Steam Deck LCD" ;;
    Galileo) echo "Steam Deck OLED" ;;
    *) bat_dir >/dev/null || return 1; echo "Steam Deck" ;;   # без батареи — не Deck: у Valve есть и настольная Steam Machine
  esac
}
is_steamos() { grep -qx 'ID=steamos' "$R/etc/os-release" 2>/dev/null; }
# Где смотреть свободное место: в системе-образе (SteamOS, Bazzite, Silverblue) корень — служебный раздел, он всегда почти полный
main_place() { if [ -z "$R" ] && { is_steamos || [ -e /run/ostree-booted ]; } && [ -d /home ]; then echo /home; else echo "${R:-/}"; fi; }
os_version() { sed -n 's/^VERSION_ID="\{0,1\}\([^"]*\)"\{0,1\}$/\1/p' "$R/etc/os-release" 2>/dev/null | head -n1; }
# лимит заряда Steam Deck — у его контроллера заряда (файл в hwmon; номер hwmon на LCD и OLED разный)
deck_charge_file() {
  deck_model >/dev/null || return 1
  local h; for h in "$R"/sys/class/hwmon/hwmon*; do [ -e "$h/max_battery_charge_level" ] && { echo "$h/max_battery_charge_level"; return 0; }; done
  return 1
}

# Lenovo IdeaPad / Legion: «режим сбережения батареи» вместо точного лимита заряда
ideapad_cm() { local f; for f in "$R"/sys/bus/platform/drivers/ideapad_acpi/*/conservation_mode; do [ -e "$f" ] && { echo "$f"; return 0; }; done; return 1; }

nv_devs() {   # видеокарты NVIDIA на шине PCI — видны и без драйвера
  local d
  for d in "$R"/sys/bus/pci/devices/*; do
    [ "$(rd "$d/vendor")" = "0x10de" ] || continue
    case "$(rd "$d/class")" in 0x03*) printf '%s\n' "$d" ;; esac
  done
}
# Дискретная NVIDIA на ноутбуке спит (экономит батарею) — не будим её только ради цифр в состоянии
nv_asleep() {
  local d any=0
  while read -r d; do
    any=1
    [ "$(rd "$d/power/runtime_status")" = "suspended" ] || return 1
  done < <(nv_devs)
  [ $any = 1 ]
}
no_gpu() { if [ -n "$(nv_devs)" ]; then echo nvnodrv; else echo gpunone; fi; }   # почему видеокартой управлять нельзя

# ---------------------------------------------------------------- запоминание «как было»
# Копию пишет только root, а читать её могут все: окно работает без прав root и по ней видит, что настройки изменены.
# Первая строка — boot=<номер загрузки>. Временные настройки после перезагрузки система возвращает сама, их записи уже не нужны;
# из остальных остаются те, что и сейчас отличаются от запомненного.
bk_now() {   # bk_now КЛЮЧ — чему сейчас равна настройка, которая может пережить перезагрузку
  local f
  case "$1" in
    ppd) ppd_ok && echo "$PPD_CUR" ;;
    profile) rd "$PROFILE" ;;
    charge) f="$(bat_dir)" && rd "$f/charge_control_end_threshold" ;;
    charge_start) f="$(bat_dir)" && rd "$f/charge_control_start_threshold" ;;
    conservation) f="$(ideapad_cm)" && rd "$f" ;;
    deck_charge) f="$(deck_charge_file)" && rd "$f" ;;
  esac
}
bk_rows() {   # действующие строки копии: ключ=значение
  [ -r "$BACKUP" ] || return 0
  local was now k v
  was="$(sed -n 's/^boot=//p' "$BACKUP" | head -n1)"; now="$(rd "$R/proc/sys/kernel/random/boot_id")"
  while IFS='=' read -r k v; do
    if [ -z "$k" ] || [ "$k" = boot ]; then continue; fi
    if [ -n "$was" ] && [ -n "$now" ] && [ "$was" != "$now" ]; then
      case "$k" in governor|boost|nv_power|amd_power_uw|maxmap|swappiness|splitlock) continue ;; esac
      [ "$(bk_now "$k")" = "$v" ] && continue
    fi
    printf '%s=%s\n' "$k" "$v"
  done < "$BACKUP"
}
bk_get() { bk_rows | sed -n "s/^$1=//p" | head -n1; }
bk_has() { [ -n "$(bk_get "$1")" ]; }
bk_any() { [ -n "$(bk_rows)" ]; }
# версии до 1.8.42 закрывали папку копии от всех, кроме root: тогда без пароля не узнать, меняла ли программа настройки
bk_closed() { [ -d "$STATE" ] && [ ! -x "$STATE" ]; }
bk_write() {   # bk_write СТРОКИ — записать копию целиком; не вышло (нет места) — прежняя остаётся как была
  mkdir -p "$STATE" 2>/dev/null; chmod 755 "$STATE" 2>/dev/null
  if printf 'boot=%s\n%s' "$(rd "$R/proc/sys/kernel/random/boot_id")" "${1:+$1$'\n'}" 2>/dev/null > "$BACKUP.new" &&
     chmod 644 "$BACKUP.new" && mv -f "$BACKUP.new" "$BACKUP"; then return 0; fi
  rm -f "$BACKUP.new" 2>/dev/null
  return 1
}
bk_put() {   # запоминаем только самое первое значение — то, что было до программы
  [ -n "$2" ] || return 0
  bk_has "$1" && return 0
  local rows; rows="$(bk_rows)"
  bk_write "${rows:+$rows$'\n'}$1=$2"
}
bk_drop() { rm -f "$BACKUP"; rmdir "$STATE" 2>/dev/null; return 0; }
can_change() {   # перед любым изменением: права root и место, куда записать «как было»; не записалось — ничего не меняем
  need_root || return 1
  bk_write "$(bk_rows)" 2>/dev/null && return 0
  warn nobackup "$BACKUP"
  return 1
}

# ---------------------------------------------------------------- состояние
status() {
  printf '%s%s%s\n' "$C_HEAD" "$(msg title "$VERSION")" "$C_0"
  local c g b p dm
  if dm="$(deck_model)"; then msg deck "$dm" "$(if is_steamos; then echo "SteamOS $(os_version)"; else echo Linux; fi)"; echo; fi
  c="$(cpu_name)"; c="${c:-?}"
  g="$(gov_get)"; [ -n "$g" ] && c="$c · $(msg gov "$g")"
  b="$(boost_get)"; [ -n "$b" ] && c="$c · $(msg "boost$b")"
  msg cpu "$c"; echo
  if ppd_ok; then p="$(msg ppd "$PPD_CUR")"
  elif [ -e "$PROFILE" ]; then p="$(msg pprof "$(rd "$PROFILE")")"
  else p="$(msg pnone)"; fi
  msg power "$p"; echo
  local anygpu=0 s
  if nv_asleep; then msg gpu "$(msg nvsleep)"; echo; anygpu=1
  elif nv_read; then
    s="$NV_NAME"
    nv_can && s="$s · $(msg gpupw "$NV_CUR" "$NV_DEF" "$NV_MIN" "$NV_MAX")"
    [ "$NV_TEMP" -gt 0 ] 2>/dev/null && s="$s · $NV_TEMP °C"
    msg gpu "$s"; echo; anygpu=1
  fi
  if amd_read; then
    s="$AMD_NAME"
    amd_can && s="$s · $(msg gpupw "$AMD_CUR" "$AMD_DEF" "$AMD_MIN" "$AMD_MAX")"
    [ "$AMD_TEMP" -gt 0 ] && s="$s · $AMD_TEMP °C"
    msg gpu "$s"; echo; anygpu=1
  elif [ "$AMD_SLEEP" = 1 ]; then msg gpu "$(msg amdsleep)"; echo; anygpu=1
  fi
  [ $anygpu = 1 ] || { msg gpu "$(msg "$(no_gpu)")"; echo; }
  local bd
  if bd="$(bat_dir)"; then
    local st stt lim
    st="$(rd "$bd/status")"
    stt="$(msg "s_$st")"; [ "$stt" = "s_$st" ] && stt="$st"
    lim="$(rd "$bd/charge_control_end_threshold")"
    [ -n "$lim" ] && stt="$stt · $(msg batlim "$lim")"
    local cm; cm="$(ideapad_cm)" && [ "$(rd "$cm")" = "1" ] && stt="$stt · $(msg cmon)"
    local dcf dv; if dcf="$(deck_charge_file)"; then dv=$(int "$(rd "$dcf")"); [ "$dv" -gt 0 ] && [ "$dv" -lt 100 ] && stt="$stt · $(msg batlim "$dv")"; fi
    msg bat "$(rd "$bd/capacity")" "$stt"; echo
  fi
  local gm
  if has gamemoderun; then gm="$(msg gm1)"; else gm="$(msg gm0)"; fi
  [ -e "$MAXMAP" ] && gm="$gm · vm.max_map_count $(rd "$MAXMAP")"
  msg games "$gm"; echo
  bk_any && dim changed
  return 0
}

# ---------------------------------------------------------------- режимы
# apply_mode game|quiet
apply_mode() {
  can_change || return 1
  local mode="$1" want gov prof ppd=0 bad=0
  if [ "$mode" = game ]; then head_ h_game; want=performance; gov=performance; prof=performance
  else head_ h_quiet; want=power-saver; gov="$(quiet_gov)"; prof=low-power; fi

  # профиль питания: power-profiles-daemon (он же переключает режим ноутбука), иначе platform_profile, иначе режим частоты
  if ppd_ok; then
    ppd=1
    if ppd_has "$want"; then
      bk_put ppd "$PPD_CUR"
      if ppd_set "$want"; then ok setppd "$want"; else warn fail "power-profiles-daemon: $want"; bad=1; fi
    else warn noprof "$want"; fi
  elif [ -e "$PROFILE" ]; then
    [ "$mode" = quiet ] && ! prof_has low-power && prof_has quiet && prof=quiet
    if prof_has "$prof"; then
      bk_put profile "$(rd "$PROFILE")"
      if wr "$PROFILE" "$prof"; then ok setprof "$prof"; else warn fail "platform_profile"; bad=1; fi
    else warn noprof "$prof"; fi
  fi
  if [ $ppd = 0 ] && [ -e "$CPU/cpu0/cpufreq/scaling_governor" ] && gov_has "$gov"; then
    bk_put governor "$(gov_get)"
    if gov_set "$gov"; then ok setgov "$gov"; else warn fail "scaling_governor"; bad=1; fi
  fi

  # CPU Boost
  local b; b="$(boost_get)"
  if [ -n "$b" ]; then
    bk_put boost "$b"
    if [ "$mode" = game ]; then boost_set 1 && ok boost_on || { warn fail "boost"; bad=1; }
    else boost_set 0 && ok boost_off || { warn fail "boost"; bad=1; }; fi
  fi

  # видеокарта NVIDIA: игровой — максимум, тихий — 80 % от заводской
  if nv_read && nv_can; then
    local w err
    if [ "$mode" = game ]; then w=$NV_MAX; else w=$(( NV_DEF * 80 / 100 )); fi
    [ "$w" -lt "$NV_MIN" ] && w=$NV_MIN
    [ "$w" -gt "$NV_MAX" ] && w=$NV_MAX
    if [ "$w" != "$NV_CUR" ]; then
      bk_put nv_power "$NV_CUR"
      if err="$(nv_set "$w")"; then ok nvset "$w" "$NV_DEF"; else warn nvfail "$err"; bad=1; fi
    else ok nvset "$w" "$NV_DEF"; fi
  fi
  # видеокарта AMD — так же
  if amd_read && amd_can; then
    local aw
    if [ "$mode" = game ]; then aw=$AMD_MAX; else aw=$(( AMD_DEF * 80 / 100 )); fi
    [ "$aw" -lt "$AMD_MIN" ] && aw=$AMD_MIN
    [ "$aw" -gt "$AMD_MAX" ] && aw=$AMD_MAX
    if [ "$aw" != "$AMD_CUR" ]; then
      bk_put amd_power_uw "$(rd "$AMD_HW/power1_cap")"
      if amd_set "$aw"; then ok nvset "$aw" "$AMD_DEF"; else warn nvfail "power1_cap"; bad=1; fi
    else ok nvset "$aw" "$AMD_DEF"; fi
  elif [ "$AMD_SLEEP" = 1 ]; then dim amdskip
  fi

  if [ "$mode" = game ]; then
    # vm.max_map_count — как в SteamOS; split lock mitigation — меньше подтормаживаний в играх через Proton
    if [ -e "$MAXMAP" ] && [ "$(int "$(rd "$MAXMAP")")" -lt "$GAME_MAXMAP" ]; then
      bk_put maxmap "$(rd "$MAXMAP")"
      wr "$MAXMAP" "$GAME_MAXMAP" && ok maxmap "$GAME_MAXMAP" || { warn fail "vm.max_map_count"; bad=1; }
    fi
    if [ -e "$SPLITLOCK" ] && [ "$(rd "$SPLITLOCK")" != "0" ]; then
      bk_put splitlock "$(rd "$SPLITLOCK")"
      wr "$SPLITLOCK" 0 && ok split || { warn fail "split_lock_mitigate"; bad=1; }
    fi
    has gamemoderun || dim gmtip
    local bd; bd="$(bat_dir)" && [ "$(rd "$bd/status")" = "Discharging" ] && dim laptip
  fi
  if [ $ppd = 1 ]; then dim keepsppd; else dim untilreboot; fi
  if [ $bad = 1 ]; then warn partly; return 1; fi
  ok done
}

journal_trim() {   # --journal-trim: журнал не больше 200 МБ; старые записи удаляются — это необратимо
  need_root || return 1
  head_ h_journal
  if ! has journalctl; then warn journal_none; return 1; fi
  # чистка удаляет только закрытые файлы журнала: --rotate сначала закрывает начатые, иначе большой журнал мог бы остаться как был
  if journalctl --rotate --vacuum-size=200M >/dev/null 2>&1 || journalctl --vacuum-size=200M >/dev/null 2>&1; then ok journal_done
  else warn journal_fail; return 1; fi
}

smart_pkg_install() {   # ставит smartmontools тем менеджером пакетов, который есть в системе
  if has apt-get; then
    DEBIAN_FRONTEND=noninteractive apt-get install -y smartmontools >/dev/null 2>&1 && return 0
    # списки пакетов могли устареть или быть пустыми (свежая система): обновляем их и ставим ещё раз
    DEBIAN_FRONTEND=noninteractive apt-get update >/dev/null 2>&1 || return 1
    DEBIAN_FRONTEND=noninteractive apt-get install -y smartmontools >/dev/null 2>&1
  elif has dnf; then dnf install -y smartmontools >/dev/null 2>&1
  elif has pacman; then pacman -S --noconfirm smartmontools >/dev/null 2>&1
  elif has zypper; then zypper --non-interactive install smartmontools >/dev/null 2>&1
  else return 2
  fi
}

smart_install() {   # --smart-install: ставит smartmontools, чтобы читать SMART; нужны права root
  need_root || return 1
  local sc="${GO_SMARTCTL:-smartctl}"
  if has "$sc"; then ok smart_have; return 0; fi
  head_ h_smart
  ok smart_installing
  if smart_pkg_install && has "$sc"; then ok smart_installed; return 0; fi
  if ! has apt-get && ! has dnf && ! has pacman && ! has zypper; then warn smart_none; return 1; fi
  warn smart_fail; return 1
}

# не накопители: образы, память, LVM/LUKS/RAID и ZFS поверх настоящих дисков, служебные разделы eMMC, скрытый путь к тому же
# диску NVMe (nvme0c0n1 рядом с nvme0n1: так ядро показывает диски с поддержкой multipath)
VIRT_DISK='^(loop|ram|zram|sr|dm-|md|fd|nbd|zd|bcache|drbd|rbd)|boot[0-9]+$|rpmb$|^nvme[0-9]+c[0-9]+n[0-9]+$'
smart_disks() {   # накопители для проверки: не съёмные и не виртуальные (как в окне программы)
  local d n
  for d in "$R/sys/block"/*; do
    [ -e "$d" ] || continue
    n="$(basename "$d")"
    [[ "$n" =~ $VIRT_DISK ]] && continue
    [ "$(rd "$d/removable")" = "1" ] && continue
    [ "$(int "$(rd "$d/size")")" -gt 0 ] && printf '%s\n' "$n"
  done
  return 0
}

smart_read_all() {   # --smart-read: SMART всех дисков, по одному JSON на диск; только чтение, нужны права root
  need_root || return 1
  local sc="${GO_SMARTCTL:-smartctl}" n any=0
  if ! has "$sc"; then warn smart_none; return 1; fi
  while read -r n; do
    [ -n "$n" ] || continue
    any=1
    printf '=== DISK %s ===\n' "$n"
    "$sc" -a -j "/dev/$n" 2>/dev/null
    echo
  done < <(smart_disks)
  [ "$any" -eq 1 ] || { warn smart_nodisk; return 1; }
}
set_swappiness() {   # --swappiness N: подкачка до перезагрузки; старое значение запоминаем для «Вернуть как было»
  need_root || return 1
  local n="$1" raw cur
  if ! [[ "$n" =~ ^[0-9]{1,3}$ ]] || [ "$n" -gt 200 ]; then warn swap_bad "$n"; return 1; fi
  head_ h_swap
  if [ ! -e "$SWAPPINESS" ]; then warn swap_none; return 1; fi
  raw="$(rd "$SWAPPINESS")"
  [ -n "$raw" ] || { warn swap_none; return 1; }
  cur="$(int "$raw")"
  if [ "$cur" = "$n" ]; then ok swap_set "$n"; return 0; fi
  can_change || return 1
  if [ "$n" -lt "$cur" ] && grep -q '^/dev/zram' "$R/proc/swaps" 2>/dev/null; then dim swap_zram; fi
  bk_put swappiness "$cur"
  if wr "$SWAPPINESS" "$n"; then ok swap_set "$n"; dim untilreboot
  else warn swap_fail; return 1; fi
}

set_gpu_power() {
  need_root || return 1
  local w="$1" err
  if nv_read && nv_can; then
    if ! [[ "$w" =~ ^[0-9]+$ ]] || [ "$w" -lt "$NV_MIN" ] || [ "$w" -gt "$NV_MAX" ]; then warn gpubad "$NV_MIN" "$NV_MAX"; return 1; fi
    can_change || return 1
    bk_put nv_power "$NV_CUR"
    if err="$(nv_set "$w")"; then ok nvset "$w" "$NV_DEF"; dim untilreboot; else warn nvfail "$err"; return 1; fi
  elif amd_read && amd_can; then
    if ! [[ "$w" =~ ^[0-9]+$ ]] || [ "$w" -lt "$AMD_MIN" ] || [ "$w" -gt "$AMD_MAX" ]; then warn gpubad "$AMD_MIN" "$AMD_MAX"; return 1; fi
    can_change || return 1
    bk_put amd_power_uw "$(rd "$AMD_HW/power1_cap")"
    if amd_set "$w"; then ok nvset "$w" "$AMD_DEF"; dim untilreboot; else warn nvfail "power1_cap"; return 1; fi
  elif nv_read || amd_read; then warn gpucant; return 1
  elif [ "$AMD_SLEEP" = 1 ]; then warn amdskip; return 1
  else warn "$(no_gpu)"; return 1; fi
}

set_charge() {
  need_root || return 1
  local n="$1" bd f cur
  if ! [[ "$n" =~ ^[0-9]+$ ]] || [ "$n" -lt 50 ] || [ "$n" -gt 100 ]; then warn chbad; return 1; fi
  bd="$(bat_dir)" || { warn chnone; return 1; }
  f="$bd/charge_control_end_threshold"
  if [ ! -e "$f" ]; then
    # Steam Deck: свой файл; 0 — без лимита (так же, как «100 %»)
    local df; if df="$(deck_charge_file)"; then
      can_change || return 1
      bk_put deck_charge "$(int "$(rd "$df")")"
      local dv=$n; [ "$n" -ge 100 ] && dv=0
      if wr "$df" "$dv"; then ok chset "$n"; dim deckcharge; else warn fail "max_battery_charge_level"; return 1; fi
      return 0
    fi
    # Lenovo IdeaPad / Legion: точного лимита нет — есть «сбережение батареи» (заряд примерно до 60–80 %, решает ноутбук)
    local cm; cm="$(ideapad_cm)" || { warn chnone; return 1; }
    can_change || return 1
    bk_put conservation "$(rd "$cm")"
    local want=1; [ "$n" -ge 100 ] && want=0
    if wr "$cm" "$want"; then if [ $want = 1 ]; then ok cmset; else ok chset 100; fi; else warn fail "conservation_mode"; return 1; fi
    return 0
  fi
  can_change || return 1
  # у части ноутбуков (ASUS на новых ядрах) прежний лимит узнать нельзя, пока его не задали: тогда «как было» — без лимита
  cur="$(rd "$f")"; [[ "$cur" =~ ^[0-9]+$ ]] || cur=100
  bk_put charge "$cur"
  # у некоторых ноутбуков (ThinkPad) порог начала заряда должен быть ниже порога конца
  local s="$bd/charge_control_start_threshold"
  if [ -e "$s" ] && [ "$(int "$(rd "$s")")" -ge "$n" ]; then bk_put charge_start "$(rd "$s")"; wr "$s" $(( n - 5 )); fi
  if wr "$f" "$n"; then ok chset "$n"; else warn fail "charge_control_end_threshold"; return 1; fi
  if [ "$n" -lt 100 ]; then case "$(rd "$R/sys/class/dmi/id/sys_vendor")" in *ASUS*) dim asuscharge ;; esac; fi
  return 0
}

restore_all() {
  need_root || return 1
  head_ h_restore
  if ! bk_any; then bk_drop; dim nothing; return 0; fi
  # что вернуть не вышло (служба не запущена, драйвер не загружен) — остаётся в копии, вернётся в следующий раз
  local v bd left=""
  keep() { left="$left$1=$2"$'\n'; }
  v="$(bk_get ppd)"
  if [[ "$v" =~ ^[a-z-]+$ ]]; then
    if ppd_ok && ppd_set "$v"; then ok back "power-profiles-daemon" "$v"; else keep ppd "$v"; fi
  fi
  v="$(bk_get profile)";   if [[ "$v" =~ ^[a-z-]+$ ]]; then if wr "$PROFILE" "$v"; then ok back "platform_profile" "$v"; else keep profile "$v"; fi; fi
  v="$(bk_get governor)";  if [[ "$v" =~ ^[a-z_]+$ ]]; then if gov_set "$v"; then ok back "scaling_governor" "$v"; else keep governor "$v"; fi; fi
  v="$(bk_get boost)";     if [[ "$v" =~ ^[01]$ ]]; then if boost_set "$v"; then ok back "CPU Boost" "$v"; else keep boost "$v"; fi; fi
  v="$(bk_get nv_power)"
  if [[ "$v" =~ ^[0-9]+$ ]] && [ "$v" -gt 0 ]; then
    if has nvidia-smi && nv_set "$v" >/dev/null; then ok back "NVIDIA power limit" "$v W"; else keep nv_power "$v"; fi
  fi
  v="$(bk_get amd_power_uw)"
  if [[ "$v" =~ ^[0-9]+$ ]] && [ "$v" -gt 0 ]; then
    if amd_read && wr "$AMD_HW/power1_cap" "$v"; then ok back "AMD power limit" "$(( v / 1000000 )) W"; else keep amd_power_uw "$v"; fi
  fi
  v="$(bk_get maxmap)";    if [[ "$v" =~ ^[0-9]+$ ]]; then if wr "$MAXMAP" "$v"; then ok back "vm.max_map_count" "$v"; else keep maxmap "$v"; fi; fi
  v="$(bk_get swappiness)"; if [[ "$v" =~ ^[0-9]+$ ]]; then if wr "$SWAPPINESS" "$v"; then ok back "vm.swappiness" "$v"; else keep swappiness "$v"; fi; fi
  v="$(bk_get splitlock)"; if [[ "$v" =~ ^[0-9]+$ ]]; then if wr "$SPLITLOCK" "$v"; then ok back "split_lock_mitigate" "$v"; else keep splitlock "$v"; fi; fi
  if bd="$(bat_dir)"; then
    v="$(bk_get charge)";       if [[ "$v" =~ ^[0-9]+$ ]]; then if wr "$bd/charge_control_end_threshold" "$v"; then ok back "charge_control_end_threshold" "$v"; else keep charge "$v"; fi; fi
    v="$(bk_get charge_start)"; if [[ "$v" =~ ^[0-9]+$ ]]; then wr "$bd/charge_control_start_threshold" "$v" || keep charge_start "$v"; fi
  fi
  local cm
  v="$(bk_get conservation)"; if [[ "$v" =~ ^[01]$ ]]; then if cm="$(ideapad_cm)" && wr "$cm" "$v"; then ok back "conservation_mode" "$v"; else keep conservation "$v"; fi; fi
  local dcf
  v="$(bk_get deck_charge)"; if [[ "$v" =~ ^[0-9]+$ ]] && [ "$v" -le 100 ]; then if dcf="$(deck_charge_file)" && wr "$dcf" "$v"; then ok back "Steam Deck charge limit" "$v"; else keep deck_charge "$v"; fi; fi
  if [ -n "$left" ]; then
    bk_write "${left%$'\n'}"
    warn left
  else
    bk_drop
    ok restored
  fi
}

tips() {
  head_ h_tips
  local i
  for i in 1 2 3 4 5 6; do printf '  • %s\n' "$(msg "tip$i")"; done
  if deck_model >/dev/null; then
    head_ h_deck
    for i in 1 2 3 4 5; do printf '  • %s\n' "$(msg "tipd$i")"; done
  fi
}

# ---------------------------------------------------------------- сведения о компьютере (ничего не меняет, root не нужен)
human() {   # байты → «1,86 ТБ», «729,7 ГБ»
  awk -v b="$1" -v l="$LNG" 'BEGIN {
    n = split(l == "en" || l == "de" ? "B KB MB GB TB" : "Б КБ МБ ГБ ТБ", u, " "); i = 1
    while (b >= 1024 && i < n) { b /= 1024; i++ }
    s = sprintf(i >= 5 ? "%.2f" : (i >= 4 ? "%.1f" : "%.0f"), b)
    if (l != "en") gsub(/\./, ",", s)
    printf "%s %s", s, u[i] }'
}

dmi_stub() {   # в BIOS вместо названия — заглушка (те же слова, что в окне программы)
  case "$(echo "$1" | tr 'A-Z' 'a-z')" in
    ""|"system product name"|"to be filled by o.e.m."|"default string"|"not applicable"|"system manufacturer"|"o.e.m.") return 0 ;;
  esac
  return 1
}
pc_model() {
  local d="$R/sys/class/dmi/id" v p dm
  if dm="$(deck_model)"; then echo "$dm"; return 0; fi
  v="$(rd "$d/sys_vendor")"; p="$(rd "$d/product_name")"
  if dmi_stub "$p"; then v="$(rd "$d/board_vendor")"; p="$(rd "$d/board_name")"; fi
  if dmi_stub "$p"; then return 1; fi      # и у платы заглушка: названия нет
  if [ "$v $p" = "Valve Fremont" ]; then echo "Steam Machine"; return 0; fi
  if [ "$v" = LENOVO ]; then v=Lenovo; dm="$(rd "$d/product_version")"; p="${dm:-$p}"; fi   # понятное имя у Lenovo — в product_version
  case "$v" in *ASUSTeK*) v=ASUS ;; *Micro-Star*) v=MSI ;; *Gigabyte*|*GIGABYTE*) v=Gigabyte ;; *Hewlett*) v=HP ;; *"Dell Inc"*) v=Dell ;; esac
  if dmi_stub "$v"; then v=""; fi
  case "$p" in "$v"*) echo "$p" ;; *) echo "${v:+$v }$p" ;; esac
}

pc_gpu() {
  if nv_asleep; then msg nvsleep; return 0; fi   # спящую видеокарту ради названия не будим
  if nv_read; then echo "$NV_NAME"; return 0; fi
  if amd_read; then echo "$AMD_NAME"; return 0; fi
  if [ "$AMD_SLEEP" = 1 ]; then msg amdsleep; return 0; fi
  if [ -z "$R" ] && has lspci; then
    lspci 2>/dev/null | grep -iE 'vga|3d controller' | head -n1 | sed 's/^[^:]*: //'
    return 0
  fi
  return 1
}

pc_storage() {   # «1,86 ТБ · дисков: 2» — только внутренние диски (без флешек, CD, виртуальных)
  local b sz total=0 n=0
  for b in "$R"/sys/block/*; do
    [ -e "$b/size" ] || continue
    [[ "${b##*/}" =~ $VIRT_DISK ]] && continue
    [ "$(rd "$b/removable")" = "1" ] && continue
    sz=$(int "$(rd "$b/size")")
    [ "$sz" -gt 0 ] || continue
    total=$(( total + sz * 512 )); n=$(( n + 1 ))
  done
  [ $n -gt 0 ] || return 1
  if [ $n -gt 1 ]; then echo "$(human $total) · $(msg ndisks $n)"; else human $total; fi
}

pc_uptime() {
  local s d h m
  s=$(int "$(cut -d' ' -f1 "$R/proc/uptime" 2>/dev/null)")
  d=$(( s / 86400 )); h=$(( s % 86400 / 3600 )); m=$(( s % 3600 / 60 ))
  if [ $d -gt 0 ]; then msg days "$d" "$(printf '%d:%02d' $h $m)"; else printf '%d:%02d' $h $m; fi
}

cpu_load() {   # загрузка процессора за полсекунды, %
  local a b
  a=$(awk '/^cpu /{printf "%.0f %.0f", $2+$3+$4+$7+$8+$9, $5+$6}' "$R/proc/stat" 2>/dev/null)
  sleep 0.5
  b=$(awk '/^cpu /{printf "%.0f %.0f", $2+$3+$4+$7+$8+$9, $5+$6}' "$R/proc/stat" 2>/dev/null)
  echo "$a $b" | awk '{ busy = $3 - $1; idle = $4 - $2; t = busy + idle; printf "%d", (t > 0 ? busy * 100 / t : 0) }'
}

pc_info() {
  head_ h_info
  local v
  v="$(pc_model)" || v="$(msg unknown)"; msg i_pc "$v"; echo
  v="$(cpu_name)"; v="${v:-$(msg unknown)}"
  local th; th=$(grep -c '^processor' "$R/proc/cpuinfo" 2>/dev/null); [ "${th:-0}" -gt 0 ] && v="$v · $(msg threads "$th")"
  msg i_cpu "$v"; echo
  v="$(pc_gpu)"; msg i_gpu "${v:-$(msg gpunone)}"; echo
  local mt ma
  mt=$(awk '/^MemTotal:/{print $2}' "$R/proc/meminfo" 2>/dev/null); ma=$(awk '/^MemAvailable:/{print $2}' "$R/proc/meminfo" 2>/dev/null)
  if [ -n "$mt" ] && [ "$mt" -gt 0 ]; then
    msg i_ram "$(msg ramused "$(human $(( mt * 1024 )))" "$(( (mt - ${ma:-$mt}) * 100 / mt ))")"; echo
  fi
  v="$(pc_storage)" && { msg i_disk "$v"; echo; }
  local os kern
  os="$(sed -n 's/^PRETTY_NAME="\{0,1\}\([^"]*\)"\{0,1\}$/\1/p' "$R/etc/os-release" 2>/dev/null | head -n1)"
  kern="$(rd "$R/proc/sys/kernel/osrelease")"
  msg i_os "${os:-Linux}${kern:+ · $kern}"; echo
  [ -r "$R/proc/uptime" ] && { msg i_up "$(pc_uptime)"; echo; }
  local procs svcs load
  procs=$(find "$R/proc" -maxdepth 1 -name '[0-9]*' -type d 2>/dev/null | wc -l)
  load="$(cpu_load)"
  if [ -z "$R" ] && has systemctl; then
    svcs=$(systemctl list-units --type=service --state=running --no-legend --no-pager 2>/dev/null | wc -l)
    msg i_load "$(msg loadline "$load" "$procs" "$svcs")"
  else msg i_load "$(msg loadline2 "$load" "$procs")"; fi
  echo
  # считаем только настоящие адаптеры (у них есть устройство): трафик VPN, мостов и контейнеров через них уже прошёл
  local rx tx i nets=""
  for i in "$R"/sys/class/net/*; do [ -e "$i/device" ] && nets="$nets ${i##*/} "; done
  read -r rx tx < <(awk -v nets="$nets" 'NR > 2 { sub(/^ +/, ""); split($0, a, /[: ]+/); n = a[1]
      if (n == "" || (nets != "" ? !index(nets, " " n " ") : n ~ /^(lo|docker|veth|br-|virbr|vnet|tun|tap)/)) next
      rx += a[2]; tx += a[10] } END { printf "%.0f %.0f", rx, tx }' "$R/proc/net/dev" 2>/dev/null)
  [ -n "${rx:-}" ] && [ "$rx" -gt 0 ] && { msg i_net "$(msg netline "$(human "$rx")" "$(human "$tx")")"; echo; }
  local dl
  dl=$(df -Pk "$(main_place)" 2>/dev/null | awk 'NR == 2 { print $3 * 1024, $2 * 1024, $5 }')
  if [ -n "$dl" ]; then
    local u t p; read -r u t p <<< "$dl"
    msg sysdisk "$(human "$u")" "$(human "$t")" "$p"; echo
  fi
  local bd
  if bd="$(bat_dir)"; then
    local st stt; st="$(rd "$bd/status")"; stt="$(msg "s_$st")"; [ "$stt" = "s_$st" ] && stt="$st"
    msg bat "$(rd "$bd/capacity")" "$stt"; echo
  fi
}

# ---------------------------------------------------------------- состояние для окна программы (ключ=значение, без прав root)
kv() { printf '%s=%s\n' "$1" "$(printf '%s' "$2" | tr -d '\n\r')"; }
status_kv() {
  kv version "$VERSION"
  if is_root; then kv root 1; else kv root 0; fi
  local dm; if dm="$(deck_model)"; then kv deck "$dm"; else kv deck ""; fi
  if is_steamos; then kv steamos 1; else kv steamos 0; fi
  kv os_version "$(os_version)"
  if ppd_ok; then kv ppd "$PPD_CUR"; kv ppd_list "$(tr '\n' ' ' <<< "$PPD_ALL")"; else kv ppd ""; fi
  [ -e "$PROFILE" ] && { kv profile "$(rd "$PROFILE")"; kv profile_choices "$(rd "${PROFILE}_choices")"; }
  kv governor "$(gov_get)"
  kv boost "$(boost_get)"
  if [ "${GO_GPU_REST:-}" = 1 ]; then kv gpu rest   # видеокарта ноутбука без нагрузки: окно просит её не трогать, пусть засыпает
  elif nv_asleep; then kv gpu sleep
  elif nv_read; then
    kv gpu nvidia; kv gpu_name "$NV_NAME"; kv gpu_cur "$NV_CUR"; kv gpu_def "$NV_DEF"; kv gpu_min "$NV_MIN"; kv gpu_max "$NV_MAX"; kv gpu_temp "$NV_TEMP"
    if nv_can; then kv gpu_can 1; else kv gpu_can 0; fi
  elif amd_read; then
    kv gpu amd; kv gpu_name "$AMD_NAME"; kv gpu_cur "$AMD_CUR"; kv gpu_def "$AMD_DEF"; kv gpu_min "$AMD_MIN"; kv gpu_max "$AMD_MAX"; kv gpu_temp "$AMD_TEMP"
    if amd_can; then kv gpu_can 1; else kv gpu_can 0; fi
  elif [ "$AMD_SLEEP" = 1 ]; then kv gpu sleep; kv gpu_name "$AMD_NAME"
  else kv gpu none; fi
  local bd cm
  if bd="$(bat_dir)"; then
    kv bat 1; kv bat_cap "$(rd "$bd/capacity")"; kv bat_status "$(rd "$bd/status")"
    local dcf dv
    if [ -e "$bd/charge_control_end_threshold" ]; then kv charge_kind threshold; kv charge "$(rd "$bd/charge_control_end_threshold")"
    elif dcf="$(deck_charge_file)"; then dv=$(int "$(rd "$dcf")"); [ "$dv" -le 0 ] && dv=100; kv charge_kind deck; kv charge "$dv"
    elif cm="$(ideapad_cm)"; then kv charge_kind ideapad; kv conservation "$(rd "$cm")"
    else kv charge_kind none; fi
  else kv bat 0; fi
  [ -e "$MAXMAP" ] && kv maxmap "$(rd "$MAXMAP")"
  [ -e "$SWAPPINESS" ] && kv swappiness "$(rd "$SWAPPINESS")"
  [ -e "$SPLITLOCK" ] && kv splitlock "$(rd "$SPLITLOCK")"
  if has gamemoderun; then kv gamemode 1; else kv gamemode 0; fi
  if has mangohud; then kv mangohud 1; else kv mangohud 0; fi
  if bk_any; then kv changed 1; elif bk_closed; then kv changed "?"; else kv changed 0; fi
  if [ -x "$GO_OPT/game-optimizer-linux.sh" ]; then kv installed 1; kv install_scope system; kv installed_version "$(script_version "$GO_OPT/game-optimizer-linux.sh")"
  else
    install_paths user
    if [ -x "$I_DIR/game-optimizer-linux.sh" ]; then kv installed 1; kv install_scope user; kv installed_version "$(script_version "$I_DIR/game-optimizer-linux.sh")"
    else kv installed 0; fi
  fi
  return 0
}

# ---------------------------------------------------------------- окно программы (GTK 4) и установка в меню приложений
GO_OPT="$R/opt/game-optimizer"
GO_DESKTOP="$R/usr/share/applications/io.github.hiand22.GameOptimizer.desktop"
GO_ICON="$R/usr/share/icons/hicolor/256x256/apps/game-optimizer.png"
GO_LINK="$R/usr/local/bin/game-optimizer"

self_dir() { cd "$(dirname "$SELF")" 2>/dev/null && pwd; }
script_version() { sed -n 's/^VERSION="\([^"]*\)".*/\1/p' "$1" 2>/dev/null | head -n1; }

# Файл окна: рядом со скриптом (установленная программа, исходники) или в конце этого же файла (скачанный выпуск)
gui_file() {
  local here; here="$(self_dir)"
  if [ -n "$here" ] && [ -f "$here/game-optimizer-gui.py" ]; then echo "$here/game-optimizer-gui.py"; return 0; fi
  grep -q '^__GO_GUI_BEGIN__$' "$SELF" 2>/dev/null || return 1
  local dir="${XDG_CACHE_HOME:-${HOME:-/tmp}/.cache}/game-optimizer" f
  mkdir -p -m 700 "$dir" 2>/dev/null || return 1
  f="$dir/game-optimizer-gui-$VERSION.py"
  sed -n '/^__GO_GUI_BEGIN__$/,/^__GO_GUI_END__$/{/^__GO_GUI_/d;p;}' "$SELF" > "$f.tmp" 2>/dev/null && mv -f "$f.tmp" "$f" || return 1
  local old; for old in "$dir"/game-optimizer-gui-*.py; do [ "$old" = "$f" ] || rm -f "$old"; done   # от прежних версий
  [ -f "$dir/game-optimizer.png" ] || icon_to "$dir/game-optimizer.png" 2>/dev/null   # значок окна
  echo "$f"
}

icon_to() {   # icon_to ФАЙЛ — значок программы (PNG)
  local here; here="$(self_dir)"
  if [ -n "$here" ] && [ -f "$here/game-optimizer.png" ]; then install -m 644 "$here/game-optimizer.png" "$1"; return; fi
  grep -q '^__GO_ICON_BEGIN__$' "$SELF" 2>/dev/null || return 1
  sed -n '/^__GO_ICON_BEGIN__$/,/^__GO_ICON_END__$/{/^__GO_ICON_/d;p;}' "$SELF" | base64 -d > "$1" 2>/dev/null && chmod 644 "$1"
}

graphical() { [ -n "${WAYLAND_DISPLAY:-}" ] || [ -n "${DISPLAY:-}" ]; }
gui_ok() { has python3 && python3 -c 'import gi; gi.require_version("Gtk", "4.0"); from gi.repository import Gtk' >/dev/null 2>&1; }
gui_deps() {   # как поставить Python + GTK 4 в этом дистрибутиве
  if has apt-get; then echo "sudo apt-get install -y python3-gi gir1.2-gtk-4.0 gir1.2-adw-1"
  elif has dnf; then echo "sudo dnf install -y python3-gobject gtk4 libadwaita"
  elif has pacman; then echo "sudo pacman -S --needed --noconfirm python-gobject gtk4 libadwaita"
  elif has zypper; then echo "sudo zypper install -y python3-gobject typelib-1_0-Gtk-4_0 typelib-1_0-Adw-1"
  else return 1; fi
}

run_gui() {   # открывает окно; если не получилось — 1 (тогда меню в терминале)
  if [ -z "$R" ] && [ "$(id -u)" -eq 0 ]; then warn guiroot; return 1; fi
  graphical || { warn nodisplay; return 1; }
  if ! gui_ok; then
    if is_steamos; then warn nogtk_deck; return 1; fi   # системная часть SteamOS только для чтения — ставить пакеты нельзя
    local cmd; cmd="$(gui_deps)" || { warn nogtk "python3-gi, GTK 4, libadwaita"; return 1; }
    warn nogtk "$cmd"
    [ -t 0 ] || return 1
    printf '%s' "$(msg askdeps)"
    local a; read -r a || a=n
    case "$a" in ""|y|Y|д|Д|т|Т|j|J|yes|да|так|ja) eval "$cmd" && gui_ok || return 1 ;; *) return 1 ;; esac
  fi
  local g; g="$(gui_file)" || { warn noguifile; return 1; }
  GO_ENGINE="$SELF" GO_LANG="$LNG" GO_VERSION="$VERSION" exec python3 "$g"
}

# Куда ставить: system — /opt и /usr/share (с sudo), user — в домашнюю папку (без пароля; в системах-образах — SteamOS, Bazzite,
# Silverblue — только так: их системная часть только для чтения или стирается при обновлениях)
install_scope() {
  if [ -n "${GO_USER_INSTALL:-}" ] || is_steamos || usr_readonly || ! is_root; then echo user; else echo system; fi
}
usr_readonly() { [ -e "$R/run/ostree-booted" ] || { [ -d "$R/usr/share" ] && [ ! -w "$R/usr/share" ]; }; }
install_paths() {
  I_OWNER=""; I_HOME="${HOME:-}"
  if [ "$1" = user ]; then
    local home="${HOME:-}"
    # sudo на Steam Deck: ставим в папку того, кто запустил sudo
    if [ -z "$R" ] && [ "$(id -u)" -eq 0 ]; then
      local who=""
      if [ -n "${SUDO_USER:-}" ] && [ "$SUDO_USER" != root ]; then who="$SUDO_USER"
      elif [ -n "${PKEXEC_UID:-}" ] && [ "$PKEXEC_UID" != 0 ]; then who="$(getent passwd "$PKEXEC_UID" 2>/dev/null | cut -d: -f1)"; fi
      if [ -n "$who" ]; then home="$(getent passwd "$who" 2>/dev/null | cut -d: -f6)"; home="${home:-/home/$who}"; I_OWNER="$who"; fi
    fi
    I_HOME="$home"
    local base="$home/.local/share"
    [ -n "${XDG_DATA_HOME:-}" ] && [ "$(id -u)" -ne 0 ] && base="$XDG_DATA_HOME"
    I_DIR="$base/game-optimizer"; I_DESKTOP="$base/applications/io.github.hiand22.GameOptimizer.desktop"
    I_ICON="$base/icons/hicolor/256x256/apps/game-optimizer.png"; I_LINK="$home/.local/bin/game-optimizer"; I_EXEC="$I_DIR/game-optimizer-linux.sh"
  else
    I_DIR="$GO_OPT"; I_DESKTOP="$GO_DESKTOP"; I_ICON="$GO_ICON"; I_LINK="$GO_LINK"; I_EXEC="/opt/game-optimizer/game-optimizer-linux.sh"
  fi
}

# Строка Exec= в ярлыке: путь с пробелом или особым знаком берём в кавычки, иначе меню не запускает программу.
# По правилам ярлыков \ " $ ` экранируются дважды (для кавычек и для самого файла), а % удваивается
desktop_exec() {
  case "$1" in
    *[!A-Za-z0-9_./@:+,=-]*)
      printf 'Exec="%s" --gui\n' "$(printf '%s' "$1" | sed -e 's/\\/\\\\\\\\/g' -e 's/["$`]/\\\\&/g' -e 's/%/%%/g')" ;;
    *)
      printf 'Exec=%s --gui\n' "$1" ;;
  esac
}

install_app() {
  local scope; scope="$(install_scope)"
  install_paths "$scope"
  local gui; gui="$(gui_file)" || { warn noguifile; return 1; }
  mkdir -p "$I_DIR" "$(dirname "$I_DESKTOP")" "$(dirname "$I_ICON")" "$(dirname "$I_LINK")" || { warn fail "mkdir $I_DIR"; return 1; }
  if [ "$SELF" != "$(readlink -f "$I_DIR/game-optimizer-linux.sh" 2>/dev/null)" ]; then
    install -m 755 "$SELF" "$I_DIR/game-optimizer-linux.sh" || { warn fail "$I_DIR"; return 1; }
  fi
  [ "$gui" = "$I_DIR/game-optimizer-gui.py" ] || install -m 644 "$gui" "$I_DIR/game-optimizer-gui.py" || { warn fail "$I_DIR"; return 1; }
  icon_to "$I_ICON" || warn fail "icon"
  icon_to "$I_DIR/game-optimizer.png" 2>/dev/null
  {
    printf '%s\n' "[Desktop Entry]" "Type=Application" "Name=Game Optimizer" "Name[ru]=Игровой оптимизатор" "Name[uk]=Ігровий оптимізатор" \
      "Comment=Gaming and quiet modes, GPU power, battery limit, PC information" \
      "Comment[ru]=Игровой и тихий режим, мощность видеокарты, лимит заряда, сведения о компьютере" \
      "Comment[uk]=Ігровий і тихий режим, потужність відеокарти, ліміт заряду, відомості про комп'ютер" \
      "Comment[de]=Spielmodus und leiser Modus, Leistung der Grafikkarte, Ladelimit, Infos zum Computer"
    desktop_exec "$I_EXEC"
    printf '%s\n' "Icon=game-optimizer" "Terminal=false" "Categories=Game;Utility;Settings;" "Keywords=game;optimizer;performance;fps;gpu;battery;steam deck;" \
      "StartupWMClass=io.github.hiand22.GameOptimizer"
  } > "$I_DESKTOP" || { warn fail "$I_DESKTOP"; return 1; }
  chmod 644 "$I_DESKTOP"
  ln -sfn "$I_EXEC" "$I_LINK"
  # ставили с sudo в папку пользователя — файлы должны принадлежать ему
  if [ "$scope" = user ] && [ -z "$R" ] && [ "$(id -u)" -eq 0 ] && [ -n "${I_OWNER:-}" ]; then
    chown -R "$I_OWNER:" "$I_DIR" "$I_DESKTOP" "$I_ICON" 2>/dev/null; chown -h "$I_OWNER:" "$I_LINK" 2>/dev/null
  fi
  if [ -z "$R" ]; then
    has update-desktop-database && update-desktop-database -q "$(dirname "$I_DESKTOP")" 2>/dev/null
    has gtk-update-icon-cache && [ "$scope" = system ] && gtk-update-icon-cache -q -t /usr/share/icons/hicolor 2>/dev/null
  fi
  if [ "$scope" = user ]; then ok installed_user; else ok installed; fi
  if ! gui_ok; then
    if is_steamos; then dim nogtk_deck; else local cmd; cmd="$(gui_deps)" && dim needdeps "$cmd"; fi
  fi
  return 0
}

uninstall_app() {
  # сначала вернуть настройки; без прав root этого не сделать — тогда не удаляем: возвращать станет нечем
  if is_root; then if bk_any; then restore_all; else bk_drop; fi
  elif bk_any || bk_closed; then
    if bk_any; then warn notrestored "$SELF"; else warn unsure "$SELF"; fi
    if [ -t 0 ] && has sudo && [ -f "$SELF" ]; then
      printf '%s' "$(msg rerun)"
      local a; read -r a || a=n
      case "$a" in ""|y|Y|д|Д|т|Т|j|J|yes|да|так|ja) exec sudo LANG="${LANG:-}" bash "$SELF" --uninstall --lang "$LNG" ;; esac
    fi
    return 1
  fi
  local s dirs="" c
  for s in user system; do
    install_paths "$s"
    [ -e "$I_DIR/game-optimizer-linux.sh" ] || [ -e "$I_DESKTOP" ] || continue
    if [ "$s" = system ] && ! is_root; then warn need_root "$SELF"; continue; fi
    rm -f "$I_DESKTOP" "$I_ICON" "$I_DIR/game-optimizer-linux.sh" "$I_DIR/game-optimizer-gui.py" "$I_DIR/game-optimizer.png"
    [ -L "$I_LINK" ] && rm -f "$I_LINK"
    rmdir "$I_DIR" 2>/dev/null
    dirs="${dirs:+$dirs, }$I_DIR"
  done
  # язык окна и копия окна, которую достаёт скачанный файл
  if [ -n "$dirs" ]; then
    install_paths user
    for c in "${XDG_CONFIG_HOME:-$I_HOME/.config}" "${XDG_CACHE_HOME:-$I_HOME/.cache}" "${HOME:-$I_HOME}/.cache"; do
      c="$c/game-optimizer"
      rm -f "$c/settings.conf" "$c"/game-optimizer-gui-*.py "$c/game-optimizer.png"
      rmdir "$c" 2>/dev/null
    done
  fi
  if [ -z "$R" ]; then has update-desktop-database && update-desktop-database -q /usr/share/applications 2>/dev/null; fi
  [ -n "$dirs" ] && ok uninstalled "$dirs"
  return 0
}

# ---------------------------------------------------------------- меню
pause_() { printf '\n%s' "$(msg enter)"; read -r _ || true; }

menu() {
  # перезапуск с sudo — только если скрипт лежит файлом (при «curl … | bash» перезапускать нечего)
  if ! is_root && [ -t 0 ] && has sudo && [ -f "$SELF" ]; then
    status; echo
    warn need_root "$SELF"
    printf '%s' "$(msg rerun)"
    local a; read -r a || a=n
    case "$a" in ""|y|Y|д|Д|т|Т|j|J|yes|да|так|ja) exec sudo LANG="${LANG:-}" bash "$SELF" --menu --lang "$LNG" ;; esac
  fi
  while true; do
    echo; status; echo
    local i; for i in 1 2 3 4 5 6 7 8 0; do printf '  %s\n' "$(msg "m$i")"; done
    printf '\n%s' "$(msg choose)"
    local c; read -r c || exit 0
    case "$c" in
      1) apply_mode game; pause_ ;;
      2) apply_mode quiet; pause_ ;;
      3) local w=""
         if nv_read && nv_can; then printf '%s' "$(msg gpuask "$NV_MIN" "$NV_MAX" "$NV_DEF")"; read -r w || w=""
         elif amd_read && amd_can; then printf '%s' "$(msg gpuask "$AMD_MIN" "$AMD_MAX" "$AMD_DEF")"; read -r w || w=""
         elif nv_read || amd_read; then warn gpucant
         elif [ "$AMD_SLEEP" = 1 ]; then warn amdskip
         else warn "$(no_gpu)"; fi
         [ -n "$w" ] && set_gpu_power "$w"
         pause_ ;;
      4) printf '%s' "$(msg chask)"; local n; read -r n || n=""
         [ -n "$n" ] && set_charge "$n"
         pause_ ;;
      5) tips; pause_ ;;
      6) restore_all; pause_ ;;
      7) pc_info; pause_ ;;
      8) install_app; pause_ ;;
      0|q|Q|"") exit 0 ;;
      *) warn badchoice ;;
    esac
  done
}

main() {
  detect_lang
  local args=("$@") i
  for ((i = 0; i < ${#args[@]}; i++)); do
    if [ "${args[$i]}" = "--lang" ] && [ $((i + 1)) -lt ${#args[@]} ]; then
      case "${args[$((i + 1))]}" in ru|uk|en|de) LNG="${args[$((i + 1))]}" ;; esac
    fi
  done
  # без команд: в графическом сеансе без sudo — окно программы, иначе меню в терминале
  if [ $# -eq 0 ] || { [ $# -eq 2 ] && [ "$1" = "--lang" ]; }; then
    if ! is_root && graphical; then run_gui; fi
    menu; return
  fi
  local rc=0
  while [ $# -gt 0 ]; do
    case "$1" in
      --gui) run_gui; menu; return ;;
      --menu) menu; return ;;
      --install) install_app || rc=1 ;;
      --uninstall) uninstall_app || rc=1 ;;
      --status-kv) status_kv ;;
      --status) status ;;
      --game) apply_mode game || rc=1 ;;
      --quiet) apply_mode quiet || rc=1 ;;
      --swappiness) set_swappiness "${2:-}" || rc=1; shift ;;
      --journal-trim) journal_trim || rc=1 ;;
      --smart-install) smart_install || rc=1 ;;
      --smart-read) smart_read_all || rc=1 ;;
      --gpu-power) set_gpu_power "${2:-}" || rc=1; shift ;;
      --charge-limit) set_charge "${2:-}" || rc=1; shift ;;
      --restore) restore_all || rc=1 ;;
      --tips) tips ;;
      --info) pc_info ;;
      --lang) shift ;;
      --version) echo "$VERSION" ;;
      -h|--help) msg title "$VERSION"; echo; msg usage; echo ;;
      *) msg usage; echo; return 2 ;;
    esac
    shift
  done
  return $rc
}

main "$@"
exit $?
# Ниже в выпуске — окно программы (Python + GTK 4) и значок; их добавляет src/publish.ps1.
