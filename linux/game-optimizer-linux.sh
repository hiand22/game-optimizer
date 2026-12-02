#!/usr/bin/env bash
# Игровой оптимизатор для Linux — https://github.com/hiand22/game-optimizer
#
# Запуск:  sudo bash game-optimizer-linux.sh            — меню
#          sudo bash game-optimizer-linux.sh --game     — игровой режим сразу
#          bash game-optimizer-linux.sh --help          — все команды
#
# Что меняет (только до перезагрузки, кроме профиля power-profiles-daemon и лимита заряда):
# профиль питания / режим ноутбука, режим частоты процессора, CPU Boost, мощность NVIDIA,
# vm.max_map_count, split lock mitigation, лимит заряда батареи. Всё, что было до программы,
# запоминается в /var/lib/game-optimizer/backup.conf и возвращается пунктом «Вернуть как было».

VERSION="dev"
set -u

R="${GO_ROOT:-}"                                   # для самопроверки: подменённый корень файловой системы
STATE="$R/var/lib/game-optimizer"
BACKUP="$STATE/backup.conf"
CPU="$R/sys/devices/system/cpu"
PROFILE="$R/sys/firmware/acpi/platform_profile"
PSUP="$R/sys/class/power_supply"
MAXMAP="$R/proc/sys/vm/max_map_count"
SPLITLOCK="$R/proc/sys/kernel/split_lock_mitigate"
GAME_MAXMAP=2147483642                             # как в SteamOS и Fedora

# ---------------------------------------------------------------- тексты
declare -A RU UK EN
RU=(
 [title]="Игровой оптимизатор для Linux %s"
 [need_root]="Нужны права root. Запусти так: sudo bash %s"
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
 [gpunone]="NVIDIA не найдена"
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
 [m3]="3) Мощность видеокарты NVIDIA…"
 [m4]="4) Лимит заряда батареи…"
 [m5]="5) Советы для игр на Linux"
 [m6]="6) Вернуть как было"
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
 [split]="Split lock mitigation выключена — меньше подтормаживаний в некоторых играх через Proton."
 [fail]="Не получилось: %s"
 [untilreboot]="Действует до перезагрузки. Вернуть сразу — «Вернуть как было»."
 [gmtip]="Совет: установи GameMode и добавь в Steam → Свойства игры → Параметры запуска: gamemoderun %%command%%"
 [laptip]="Ноутбук: играй от сети — от батареи мощность сильно урезается."
 [done]="Готово."
 [gpuask]="Мощность видеокарты в ваттах (%s–%s, заводская %s; Enter — отмена): "
 [gpubad]="Нужно число от %s до %s."
 [gpucant]="Мощность этой видеокарты менять нельзя — драйвер не даёт (на ноутбуках так бывает)."
 [chask]="Заряжать батарею до скольки процентов? (60 / 80 / 100; Enter — отмена): "
 [chbad]="Нужно число от 50 до 100."
 [chnone]="Лимит заряда на этом ноутбуке ядро не поддерживает — настраивается в BIOS или фирменной программе."
 [chset]="Батарея заряжается до %s%%."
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
 [tip6]="Настройки этой программы действуют до перезагрузки — после неё всё возвращается само."
 [enter]="Нажми Enter…"
 [usage]="Команды:
  (без аргументов)   меню
  --status           что сейчас включено
  --game             игровой режим: максимум производительности
  --quiet            тихий режим: тише и холоднее
  --gpu-power ВАТТ   мощность видеокарты NVIDIA
  --charge-limit N   заряжать батарею до N %% (50–100)
  --restore          вернуть как было
  --lang ru|uk|en    язык
  --version          версия"
)
UK=(
 [title]="Ігровий оптимізатор для Linux %s"
 [need_root]="Потрібні права root. Запусти так: sudo bash %s"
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
 [gpunone]="NVIDIA не знайдено"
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
 [m3]="3) Потужність відеокарти NVIDIA…"
 [m4]="4) Ліміт заряду батареї…"
 [m5]="5) Поради для ігор на Linux"
 [m6]="6) Повернути як було"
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
 [split]="Split lock mitigation вимкнено — менше підгальмовувань у деяких іграх через Proton."
 [fail]="Не вдалося: %s"
 [untilreboot]="Діє до перезавантаження. Повернути одразу — «Повернути як було»."
 [gmtip]="Порада: встанови GameMode і додай у Steam → Властивості гри → Параметри запуску: gamemoderun %%command%%"
 [laptip]="Ноутбук: грай від мережі — від батареї потужність сильно урізається."
 [done]="Готово."
 [gpuask]="Потужність відеокарти у ватах (%s–%s, заводська %s; Enter — скасувати): "
 [gpubad]="Потрібне число від %s до %s."
 [gpucant]="Потужність цієї відеокарти змінювати не можна — драйвер не дозволяє (на ноутбуках так буває)."
 [chask]="Заряджати батарею до скількох відсотків? (60 / 80 / 100; Enter — скасувати): "
 [chbad]="Потрібне число від 50 до 100."
 [chnone]="Ліміт заряду на цьому ноутбуці ядро не підтримує — налаштовується в BIOS або фірмовій програмі."
 [chset]="Батарея заряджається до %s%%."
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
 [tip6]="Налаштування цієї програми діють до перезавантаження — після нього все повертається саме."
 [enter]="Натисни Enter…"
 [usage]="Команди:
  (без аргументів)   меню
  --status           що зараз увімкнено
  --game             ігровий режим: максимум продуктивності
  --quiet            тихий режим: тихіше й холодніше
  --gpu-power ВАТТ   потужність відеокарти NVIDIA
  --charge-limit N   заряджати батарею до N %% (50–100)
  --restore          повернути як було
  --lang ru|uk|en    мова
  --version          версія"
)
EN=(
 [title]="Game Optimizer for Linux %s"
 [need_root]="Root rights are needed. Run: sudo bash %s"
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
 [gpunone]="no NVIDIA GPU found"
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
 [m3]="3) NVIDIA GPU power limit…"
 [m4]="4) Battery charge limit…"
 [m5]="5) Tips for gaming on Linux"
 [m6]="6) Restore"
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
 [split]="Split lock mitigation off — fewer stutters in some games under Proton."
 [fail]="Failed: %s"
 [untilreboot]="Lasts until reboot. To undo now — «Restore»."
 [gmtip]="Tip: install GameMode and add to Steam → game Properties → Launch options: gamemoderun %%command%%"
 [laptip]="Laptop: play plugged in — on battery the power is heavily limited."
 [done]="Done."
 [gpuask]="GPU power limit in watts (%s–%s, default %s; Enter — cancel): "
 [gpubad]="Enter a number from %s to %s."
 [gpucant]="This GPU's power limit can't be changed — the driver doesn't allow it (common on laptops)."
 [chask]="Charge the battery up to what percent? (60 / 80 / 100; Enter — cancel): "
 [chbad]="Enter a number from 50 to 100."
 [chnone]="The kernel doesn't support a charge limit on this laptop — set it in BIOS or the vendor app."
 [chset]="Battery charges up to %s%%."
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
 [tip6]="This app's settings last until reboot — after that everything goes back by itself."
 [enter]="Press Enter…"
 [usage]="Commands:
  (no arguments)     menu
  --status           what is on now
  --game             gaming mode: maximum performance
  --quiet            quiet mode: quieter and cooler
  --gpu-power WATTS  NVIDIA GPU power limit
  --charge-limit N   charge the battery up to N %% (50–100)
  --restore          restore
  --lang ru|uk|en    language
  --version          version"
)

LNG=""
detect_lang() {
  local l="${LC_ALL:-${LC_MESSAGES:-${LANG:-en}}}"
  case "$l" in uk*) LNG=uk ;; ru*) LNG=ru ;; *) LNG=en ;; esac
}

msg() {   # msg КЛЮЧ [аргументы] — текст на выбранном языке
  local k="$1"; shift
  local f=""
  case "$LNG" in
    uk) f="${UK[$k]:-}" ;;
    ru) f="${RU[$k]:-}" ;;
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
is_root() { [ -n "$R" ] || [ "$(id -u)" -eq 0 ]; }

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

ppd_ok()   { has powerprofilesctl && powerprofilesctl get >/dev/null 2>&1; }
ppd_get()  { powerprofilesctl get 2>/dev/null | head -n1 | tr -d ' \n'; }
ppd_has()  { powerprofilesctl list 2>/dev/null | sed -n 's/^[ *]*\([a-z-]*\):$/\1/p' | grep -qx "$1"; }
prof_has() { rd "${PROFILE}_choices" | tr ' ' '\n' | grep -qx "$1"; }

NV_NAME=""; NV_CUR=0; NV_DEF=0; NV_MIN=0; NV_MAX=0; NV_TEMP=""
nv_read() {
  has nvidia-smi || return 1
  local line
  line=$(nvidia-smi -i 0 --query-gpu=name,power.limit,power.default_limit,power.min_limit,power.max_limit,temperature.gpu --format=csv,noheader,nounits 2>/dev/null | head -n1)
  [ -n "$line" ] || return 1
  local a b c d e f
  IFS=',' read -r a b c d e f <<< "$line"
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

bat_dir() { local b; for b in "$PSUP"/BAT*; do [ -e "$b/capacity" ] && { echo "$b"; return 0; }; done; return 1; }

# ---------------------------------------------------------------- запоминание «как было»
bk_get() { [ -f "$BACKUP" ] && sed -n "s/^$1=//p" "$BACKUP" | head -n1; }
bk_has() { [ -f "$BACKUP" ] && grep -q "^$1=" "$BACKUP"; }
bk_put() {   # запоминаем только самое первое значение — то, что было до программы
  [ -n "$2" ] || return 0
  bk_has "$1" && return 0
  mkdir -p -m 700 "$STATE" 2>/dev/null
  printf '%s=%s\n' "$1" "$2" >> "$BACKUP"
}

# ---------------------------------------------------------------- состояние
status() {
  printf '%s%s%s\n' "$C_HEAD" "$(msg title "$VERSION")" "$C_0"
  local c g b p
  c="$(cpu_name)"; c="${c:-?}"
  g="$(gov_get)"; [ -n "$g" ] && c="$c · $(msg gov "$g")"
  b="$(boost_get)"; [ -n "$b" ] && c="$c · $(msg "boost$b")"
  msg cpu "$c"; echo
  if ppd_ok; then p="$(msg ppd "$(ppd_get)")"
  elif [ -e "$PROFILE" ]; then p="$(msg pprof "$(rd "$PROFILE")")"
  else p="$(msg pnone)"; fi
  msg power "$p"; echo
  if nv_read; then
    local s="$NV_NAME"
    nv_can && s="$s · $(msg gpupw "$NV_CUR" "$NV_DEF" "$NV_MIN" "$NV_MAX")"
    [ "$NV_TEMP" -gt 0 ] 2>/dev/null && s="$s · $NV_TEMP °C"
    msg gpu "$s"; echo
  else msg gpu "$(msg gpunone)"; echo; fi
  local bd
  if bd="$(bat_dir)"; then
    local st stt lim
    st="$(rd "$bd/status")"
    stt="$(msg "s_$st")"; [ "$stt" = "s_$st" ] && stt="$st"
    lim="$(rd "$bd/charge_control_end_threshold")"
    [ -n "$lim" ] && stt="$stt · $(msg batlim "$lim")"
    msg bat "$(rd "$bd/capacity")" "$stt"; echo
  fi
  local gm
  if has gamemoderun; then gm="$(msg gm1)"; else gm="$(msg gm0)"; fi
  [ -e "$MAXMAP" ] && gm="$gm · vm.max_map_count $(rd "$MAXMAP")"
  msg games "$gm"; echo
  [ -f "$BACKUP" ] && dim changed
  return 0
}

# ---------------------------------------------------------------- режимы
# apply_mode game|quiet
apply_mode() {
  need_root || return 1
  local mode="$1" want gov prof cur
  if [ "$mode" = game ]; then head_ h_game; want=performance; gov=performance; prof=performance
  else head_ h_quiet; want=power-saver; gov=powersave; prof=low-power; fi

  # профиль питания: power-profiles-daemon (он же переключает режим ноутбука), иначе platform_profile, иначе режим частоты
  if ppd_ok; then
    cur="$(ppd_get)"
    if ppd_has "$want"; then
      bk_put ppd "$cur"
      if powerprofilesctl set "$want" >/dev/null 2>&1; then ok setppd "$want"; else warn fail "powerprofilesctl set $want"; fi
    else warn noprof "$want"; fi
  elif [ -e "$PROFILE" ]; then
    [ "$mode" = quiet ] && ! prof_has low-power && prof_has quiet && prof=quiet
    if prof_has "$prof"; then
      bk_put profile "$(rd "$PROFILE")"
      if wr "$PROFILE" "$prof"; then ok setprof "$prof"; else warn fail "platform_profile"; fi
    else warn noprof "$prof"; fi
  fi
  if ! ppd_ok && [ -e "$CPU/cpu0/cpufreq/scaling_governor" ] && gov_has "$gov"; then
    bk_put governor "$(gov_get)"
    if gov_set "$gov"; then ok setgov "$gov"; else warn fail "scaling_governor"; fi
  fi

  # CPU Boost
  local b; b="$(boost_get)"
  if [ -n "$b" ]; then
    bk_put boost "$b"
    if [ "$mode" = game ]; then boost_set 1 && ok boost_on || warn fail "boost"
    else boost_set 0 && ok boost_off || warn fail "boost"; fi
  fi

  # видеокарта NVIDIA: игровой — максимум, тихий — 80 % от заводской
  if nv_read && nv_can; then
    local w err
    if [ "$mode" = game ]; then w=$NV_MAX; else w=$(( NV_DEF * 80 / 100 )); fi
    [ "$w" -lt "$NV_MIN" ] && w=$NV_MIN
    [ "$w" -gt "$NV_MAX" ] && w=$NV_MAX
    if [ "$w" != "$NV_CUR" ]; then
      bk_put nv_power "$NV_CUR"
      if err="$(nv_set "$w")"; then ok nvset "$w" "$NV_DEF"; else warn nvfail "$err"; fi
    else ok nvset "$w" "$NV_DEF"; fi
  fi

  if [ "$mode" = game ]; then
    # vm.max_map_count — как в SteamOS; split lock mitigation — меньше подтормаживаний в играх через Proton
    if [ -e "$MAXMAP" ] && [ "$(int "$(rd "$MAXMAP")")" -lt "$GAME_MAXMAP" ]; then
      bk_put maxmap "$(rd "$MAXMAP")"
      wr "$MAXMAP" "$GAME_MAXMAP" && ok maxmap "$GAME_MAXMAP" || warn fail "vm.max_map_count"
    fi
    if [ -e "$SPLITLOCK" ] && [ "$(rd "$SPLITLOCK")" != "0" ]; then
      bk_put splitlock "$(rd "$SPLITLOCK")"
      wr "$SPLITLOCK" 0 && ok split || warn fail "split_lock_mitigate"
    fi
    has gamemoderun || dim gmtip
    local bd; bd="$(bat_dir)" && [ "$(rd "$bd/status")" = "Discharging" ] && dim laptip
  fi
  dim untilreboot
  ok done
}

set_gpu_power() {
  need_root || return 1
  if ! nv_read; then warn gpunone; return 1; fi
  if ! nv_can; then warn gpucant; return 1; fi
  local w="$1" err
  if ! [[ "$w" =~ ^[0-9]+$ ]] || [ "$w" -lt "$NV_MIN" ] || [ "$w" -gt "$NV_MAX" ]; then warn gpubad "$NV_MIN" "$NV_MAX"; return 1; fi
  bk_put nv_power "$NV_CUR"
  if err="$(nv_set "$w")"; then ok nvset "$w" "$NV_DEF"; dim untilreboot; else warn nvfail "$err"; return 1; fi
}

set_charge() {
  need_root || return 1
  local n="$1" bd f
  if ! [[ "$n" =~ ^[0-9]+$ ]] || [ "$n" -lt 50 ] || [ "$n" -gt 100 ]; then warn chbad; return 1; fi
  bd="$(bat_dir)" || { warn chnone; return 1; }
  f="$bd/charge_control_end_threshold"
  [ -e "$f" ] || { warn chnone; return 1; }
  bk_put charge "$(rd "$f")"
  # у некоторых ноутбуков (ThinkPad) порог начала заряда должен быть ниже порога конца
  local s="$bd/charge_control_start_threshold"
  if [ -e "$s" ] && [ "$(int "$(rd "$s")")" -ge "$n" ]; then bk_put charge_start "$(rd "$s")"; wr "$s" $(( n - 5 )); fi
  if wr "$f" "$n"; then ok chset "$n"; else warn fail "charge_control_end_threshold"; return 1; fi
}

restore_all() {
  need_root || return 1
  head_ h_restore
  if [ ! -f "$BACKUP" ]; then dim nothing; return 0; fi
  local v bd
  v="$(bk_get ppd)";       if [[ "$v" =~ ^[a-z-]+$ ]] && ppd_ok; then powerprofilesctl set "$v" >/dev/null 2>&1 && ok back "power-profiles-daemon" "$v"; fi
  v="$(bk_get profile)";   if [[ "$v" =~ ^[a-z-]+$ ]]; then wr "$PROFILE" "$v" && ok back "platform_profile" "$v"; fi
  v="$(bk_get governor)";  if [[ "$v" =~ ^[a-z_]+$ ]]; then gov_set "$v" && ok back "scaling_governor" "$v"; fi
  v="$(bk_get boost)";     if [[ "$v" =~ ^[01]$ ]]; then boost_set "$v" && ok back "CPU Boost" "$v"; fi
  v="$(bk_get nv_power)";  if [[ "$v" =~ ^[0-9]+$ ]] && [ "$v" -gt 0 ] && has nvidia-smi; then nv_set "$v" >/dev/null && ok back "NVIDIA power limit" "$v W"; fi
  v="$(bk_get maxmap)";    if [[ "$v" =~ ^[0-9]+$ ]]; then wr "$MAXMAP" "$v" && ok back "vm.max_map_count" "$v"; fi
  v="$(bk_get splitlock)"; if [[ "$v" =~ ^[0-9]+$ ]]; then wr "$SPLITLOCK" "$v" && ok back "split_lock_mitigate" "$v"; fi
  if bd="$(bat_dir)"; then
    v="$(bk_get charge)";       if [[ "$v" =~ ^[0-9]+$ ]]; then wr "$bd/charge_control_end_threshold" "$v" && ok back "charge_control_end_threshold" "$v"; fi
    v="$(bk_get charge_start)"; if [[ "$v" =~ ^[0-9]+$ ]]; then wr "$bd/charge_control_start_threshold" "$v"; fi
  fi
  rm -f "$BACKUP"
  ok restored
}

tips() {
  head_ h_tips
  local i
  for i in 1 2 3 4 5 6; do printf '  • %s\n' "$(msg "tip$i")"; done
}

# ---------------------------------------------------------------- меню
pause_() { printf '\n%s' "$(msg enter)"; read -r _ || true; }

menu() {
  if ! is_root && [ -t 0 ] && has sudo; then
    status; echo
    warn need_root "$0"
    printf '%s' "$(msg rerun)"
    local a; read -r a || a=n
    case "$a" in ""|y|Y|д|Д|т|Т|yes|да|так) exec sudo LANG="${LANG:-}" bash "$0" --lang "$LNG" ;; esac
  fi
  while true; do
    echo; status; echo
    local i; for i in 1 2 3 4 5 6 0; do printf '  %s\n' "$(msg "m$i")"; done
    printf '\n%s' "$(msg choose)"
    local c; read -r c || exit 0
    case "$c" in
      1) apply_mode game; pause_ ;;
      2) apply_mode quiet; pause_ ;;
      3) if nv_read && nv_can; then
           printf '%s' "$(msg gpuask "$NV_MIN" "$NV_MAX" "$NV_DEF")"; local w; read -r w || w=""
           [ -n "$w" ] && set_gpu_power "$w"
         elif nv_read; then warn gpucant; else warn gpunone; fi
         pause_ ;;
      4) printf '%s' "$(msg chask)"; local n; read -r n || n=""
         [ -n "$n" ] && set_charge "$n"
         pause_ ;;
      5) tips; pause_ ;;
      6) restore_all; pause_ ;;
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
      case "${args[$((i + 1))]}" in ru|uk|en) LNG="${args[$((i + 1))]}" ;; esac
    fi
  done
  if [ $# -eq 0 ] || { [ $# -eq 2 ] && [ "$1" = "--lang" ]; }; then menu; return; fi
  local rc=0
  while [ $# -gt 0 ]; do
    case "$1" in
      --status) status ;;
      --game) apply_mode game || rc=1 ;;
      --quiet) apply_mode quiet || rc=1 ;;
      --gpu-power) set_gpu_power "${2:-}" || rc=1; shift ;;
      --charge-limit) set_charge "${2:-}" || rc=1; shift ;;
      --restore) restore_all || rc=1 ;;
      --tips) tips ;;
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
