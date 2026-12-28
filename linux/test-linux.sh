#!/usr/bin/env bash
# Самопроверка game-optimizer-linux.sh на подменённой системе: настоящие /sys и /proc не трогаются.
# Запуск: bash linux/test-linux.sh   (на Windows — через WSL: wsl bash linux/test-linux.sh)
set -u
export PYTHONDONTWRITEBYTECODE=1   # тесты окна не оставляют __pycache__ в папке
HERE="$(cd "$(dirname "$0")" && pwd)"
S="$HERE/game-optimizer-linux.sh"
FAIL=0; PASS=0
check() { if eval "$2"; then PASS=$((PASS + 1)); echo "PASS  $1"; else FAIL=$((FAIL + 1)); echo "FAIL  $1   [$2]"; fi; }

bash -n "$S" && check "bash syntax" true || check "bash syntax" false
check "LF line endings" "! grep -q $'\r' '$S'"

# ---- подменённая система
make_root() {   # make_root DIR intel|amd ppd|noppd
  local r="$1"
  rm -rf "$r"; mkdir -p "$r/proc/sys/vm" "$r/proc/sys/kernel" "$r/sys/firmware/acpi" "$r/sys/class/power_supply/BAT0" "$r/bin"
  echo "model name	: Intel(R) Core(TM) Ultra 7 265F" > "$r/proc/cpuinfo"
  local i
  for i in 0 1 2 3; do
    mkdir -p "$r/sys/devices/system/cpu/cpu$i/cpufreq"
    echo powersave > "$r/sys/devices/system/cpu/cpu$i/cpufreq/scaling_governor"
    echo "performance powersave" > "$r/sys/devices/system/cpu/cpu$i/cpufreq/scaling_available_governors"
  done
  if [ "$2" = intel ]; then mkdir -p "$r/sys/devices/system/cpu/intel_pstate"; echo 0 > "$r/sys/devices/system/cpu/intel_pstate/no_turbo"
  else mkdir -p "$r/sys/devices/system/cpu/cpufreq"; echo 1 > "$r/sys/devices/system/cpu/cpufreq/boost"; fi
  echo balanced > "$r/sys/firmware/acpi/platform_profile"
  echo "low-power balanced performance" > "$r/sys/firmware/acpi/platform_profile_choices"
  echo 76 > "$r/sys/class/power_supply/BAT0/capacity"
  echo Charging > "$r/sys/class/power_supply/BAT0/status"
  echo 100 > "$r/sys/class/power_supply/BAT0/charge_control_end_threshold"
  echo 65530 > "$r/proc/sys/vm/max_map_count"
  echo 1 > "$r/proc/sys/kernel/split_lock_mitigate"
  echo 250 > "$r/nv_limit"
  cat > "$r/bin/nvidia-smi" <<EOF
#!/usr/bin/env bash
st="$r/nv_limit"
case " \$* " in
  *" -pl "*) w=\$(echo "\$*" | sed -n 's/.*-pl \([0-9]*\).*/\1/p')
             if [ "\$w" -lt 125 ] || [ "\$w" -gt 250 ]; then echo "Provided power limit \$w W is not a valid power limit"; exit 2; fi
             echo "\$w" > "\$st"; echo "Power limit for GPU 00000000:01:00.0 was set to \$w.00 W from x W."; exit 0 ;;
  *"--query-gpu=name,temperature.gpu,utilization.gpu"*)   # живые цифры для окна
             echo "NVIDIA GeForce RTX 5070, 52, 37, 61.20, \$(cat "\$st").00, 3120, 12227, 1950, 38"; exit 0 ;;
  *"vbios_version"*) echo "96.07.00.00.00, 125.00, 250.00, 250.00, 3090, 14001"; exit 0 ;;
  *"--query-gpu"*) echo "NVIDIA GeForce RTX 5070, \$(cat "\$st").00, 250.00, 125.00, 250.00, 45"; exit 0 ;;
esac
exit 1
EOF
  chmod +x "$r/bin/nvidia-smi"
  if [ "$3" = ppd ]; then
    echo balanced > "$r/ppd"
    cat > "$r/bin/powerprofilesctl" <<EOF
#!/usr/bin/env bash
st="$r/ppd"
case "\$1" in
  get) cat "\$st" ;;
  set) case "\$2" in performance|balanced|power-saver) echo "\$2" > "\$st" ;; *) exit 1 ;; esac ;;
  list) for p in performance balanced power-saver; do [ "\$(cat "\$st")" = "\$p" ] && m="*" || m=" "; printf '%s %s:\n    CpuDriver:\tintel_pstate\n\n' "\$m" "\$p"; done ;;
esac
EOF
    chmod +x "$r/bin/powerprofilesctl"
  else
    printf '#!/usr/bin/env bash\nexit 1\n' > "$r/bin/powerprofilesctl"   # заслоняет настоящий, если он вдруг установлен
    chmod +x "$r/bin/powerprofilesctl"
  fi
}

run() { GO_ROOT="$R" PATH="$R/bin:/usr/bin:/bin" LANG=ru_RU.UTF-8 bash "$S" "$@"; }
cpu() { cat "$R/sys/devices/system/cpu/$1"; }
TMP="$(mktemp -d)"; chmod 755 "$TMP"; trap 'rm -rf "$TMP"' EXIT
# то же, но от имени обычного пользователя (nobody): так работает окно программы. Только если сама проверка идёт под root
as_user() { setpriv --reuid=65534 --regid=65534 --clear-groups env GO_ROOT="$R" PATH="$R/bin:/usr/bin:/bin" LANG=ru_RU.UTF-8 HOME="$TMP/user" bash "$S" "$@"; }
can_be_user() { [ "$(id -u)" -eq 0 ] && command -v setpriv >/dev/null 2>&1 && setpriv --reuid=65534 --regid=65534 --clear-groups test -r "$S"; }

# ---- A: Intel, без power-profiles-daemon
R="$TMP/a"; make_root "$R" intel noppd
out="$(run --game)"; rc=$?
check "A game: exit 0" "[ $rc -eq 0 ]"
check "A game: platform_profile performance" "[ \"\$(cat $R/sys/firmware/acpi/platform_profile)\" = performance ]"
check "A game: governor performance on all cores" "[ \"\$(cat $R/sys/devices/system/cpu/cpu*/cpufreq/scaling_governor | sort -u)\" = performance ]"
check "A game: boost on" "[ \"\$(cpu intel_pstate/no_turbo)\" = 0 ]"
check "A game: NVIDIA at max (250, unchanged)" "[ \"\$(cat $R/nv_limit)\" = 250 ]"
check "A game: max_map_count raised" "[ \"\$(cat $R/proc/sys/vm/max_map_count)\" = 2147483642 ]"
check "A game: split lock off" "[ \"\$(cat $R/proc/sys/kernel/split_lock_mitigate)\" = 0 ]"
check "A game: backup written" "[ -f $R/var/lib/game-optimizer/backup.conf ]"
check "A game: russian text" "echo \"\$out\" | grep -q 'Игровой режим'"
out="$(run --quiet)"; rc=$?
check "A quiet: exit 0" "[ $rc -eq 0 ]"
check "A quiet: platform_profile low-power" "[ \"\$(cat $R/sys/firmware/acpi/platform_profile)\" = low-power ]"
check "A quiet: governor powersave" "[ \"\$(cpu cpu2/cpufreq/scaling_governor)\" = powersave ]"
check "A quiet: boost off" "[ \"\$(cpu intel_pstate/no_turbo)\" = 1 ]"
check "A quiet: NVIDIA 80% = 200 W" "[ \"\$(cat $R/nv_limit)\" = 200 ]"
check "A backup keeps first values" "grep -qx 'governor=powersave' $R/var/lib/game-optimizer/backup.conf && grep -qx 'profile=balanced' $R/var/lib/game-optimizer/backup.conf && grep -qx 'nv_power=250' $R/var/lib/game-optimizer/backup.conf"
out="$(run --restore)"; rc=$?
check "A restore: exit 0" "[ $rc -eq 0 ]"
check "A restore: platform_profile balanced" "[ \"\$(cat $R/sys/firmware/acpi/platform_profile)\" = balanced ]"
check "A restore: governor powersave" "[ \"\$(cat $R/sys/devices/system/cpu/cpu*/cpufreq/scaling_governor | sort -u)\" = powersave ]"
check "A restore: boost on again" "[ \"\$(cpu intel_pstate/no_turbo)\" = 0 ]"
check "A restore: NVIDIA 250" "[ \"\$(cat $R/nv_limit)\" = 250 ]"
check "A restore: max_map_count 65530" "[ \"\$(cat $R/proc/sys/vm/max_map_count)\" = 65530 ]"
check "A restore: split lock 1" "[ \"\$(cat $R/proc/sys/kernel/split_lock_mitigate)\" = 1 ]"
check "A restore: backup removed" "[ ! -f $R/var/lib/game-optimizer/backup.conf ]"
out="$(run --restore)"
check "A restore twice: nothing to restore" "echo \"\$out\" | grep -q 'возвращать нечего'"

# ---- B: AMD (cpufreq/boost) + power-profiles-daemon
R="$TMP/b"; make_root "$R" amd ppd
out="$(run --game)"
check "B game: ppd performance" "[ \"\$(cat $R/ppd)\" = performance ]"
check "B game: governor untouched (ppd manages it)" "[ \"\$(cpu cpu0/cpufreq/scaling_governor)\" = powersave ]"
check "B game: platform_profile untouched (ppd manages it)" "[ \"\$(cat $R/sys/firmware/acpi/platform_profile)\" = balanced ]"
check "B game: AMD boost on" "[ \"\$(cpu cpufreq/boost)\" = 1 ]"
out="$(run --quiet)"
check "B quiet: ppd power-saver" "[ \"\$(cat $R/ppd)\" = power-saver ]"
check "B quiet: AMD boost off" "[ \"\$(cpu cpufreq/boost)\" = 0 ]"
out="$(run --restore)"
check "B restore: ppd balanced" "[ \"\$(cat $R/ppd)\" = balanced ]"
check "B restore: AMD boost on" "[ \"\$(cpu cpufreq/boost)\" = 1 ]"

# ---- C: лимит заряда и мощность видеокарты вручную
R="$TMP/c"; make_root "$R" intel noppd
run --charge-limit 80 >/dev/null; rc=$?
check "C charge 80: ok" "[ $rc -eq 0 ] && [ \"\$(cat $R/sys/class/power_supply/BAT0/charge_control_end_threshold)\" = 80 ]"
run --charge-limit 30 >/dev/null; rc=$?
check "C charge 30: rejected" "[ $rc -ne 0 ] && [ \"\$(cat $R/sys/class/power_supply/BAT0/charge_control_end_threshold)\" = 80 ]"
run --charge-limit 'x;rm' >/dev/null; rc=$?
check "C charge garbage: rejected" "[ $rc -ne 0 ]"
run --gpu-power 180 >/dev/null; rc=$?
check "C gpu 180 W: ok" "[ $rc -eq 0 ] && [ \"\$(cat $R/nv_limit)\" = 180 ]"
run --gpu-power 999 >/dev/null; rc=$?
check "C gpu 999 W: rejected" "[ $rc -ne 0 ] && [ \"\$(cat $R/nv_limit)\" = 180 ]"
out="$(run --status)"
check "C status shows battery limit" "echo \"\$out\" | grep -q 'заряд до 80%'"
check "C status shows GPU" "echo \"\$out\" | grep -q 'RTX 5070 · 180 Вт'"
run --restore >/dev/null
check "C restore: charge 100" "[ \"\$(cat $R/sys/class/power_supply/BAT0/charge_control_end_threshold)\" = 100 ]"
check "C restore: gpu 250" "[ \"\$(cat $R/nv_limit)\" = 250 ]"

# ---- F: видеокарта AMD (amdgpu, лимит мощности в микроваттах), NVIDIA нет
R="$TMP/f"; make_root "$R" amd noppd
printf '#!/usr/bin/env bash\nexit 9\n' > "$R/bin/nvidia-smi"   # nvidia-smi есть, но NVIDIA нет
H="$R/sys/class/drm/card1/device/hwmon/hwmon3"
mkdir -p "$H" "$R/sys/class/drm/card1-DP-1" "$R/sys/class/drm/card0/device"
echo 0x8086 > "$R/sys/class/drm/card0/device/vendor"   # встроенная Intel — пропускается
echo 0x1002 > "$R/sys/class/drm/card1/device/vendor"
echo "AMD Radeon RX 7800 XT" > "$R/sys/class/drm/card1/device/product_name"
echo 263000000 > "$H/power1_cap"; echo 263000000 > "$H/power1_cap_default"; echo 300000000 > "$H/power1_cap_max"; echo 150000000 > "$H/power1_cap_min"
echo 45000 > "$H/temp1_input"
out="$(run --status)"
check "F status: AMD card shown" "echo \"\$out\" | grep -q 'AMD Radeon RX 7800 XT · 263 Вт (заводская 263, можно 150–300) · 45 °C'"
run --game >/dev/null
check "F game: AMD power at max 300 W" "[ \"\$(cat $H/power1_cap)\" = 300000000 ]"
run --quiet >/dev/null
check "F quiet: AMD power 80% = 210 W" "[ \"\$(cat $H/power1_cap)\" = 210000000 ]"
run --gpu-power 999 >/dev/null; rc=$?
check "F gpu 999 W: rejected" "[ $rc -ne 0 ] && [ \"\$(cat $H/power1_cap)\" = 210000000 ]"
run --gpu-power 250 >/dev/null; rc=$?
check "F gpu 250 W: ok" "[ $rc -eq 0 ] && [ \"\$(cat $H/power1_cap)\" = 250000000 ]"
run --restore >/dev/null
check "F restore: AMD power exact (263000000)" "[ \"\$(cat $H/power1_cap)\" = 263000000 ]"

# ---- D: языки, справка, меню
for l in ru uk en de; do
  out="$(run --status --lang $l)"
  check "D status $l: no printf garbage" "! echo \"\$out\" | grep -q '%!\\|%s\\|%d'"
done
check "D uk title" "run --status --lang uk | grep -q 'Ігровий оптимізатор'"
check "D en title" "run --status --lang en | grep -q 'Game Optimizer for Linux'"
check "D en battery status translated" "run --status --lang en | grep -q '76% (charging · charge up to 100%)'"
check "D de title" "run --status --lang de | grep -q 'Game Optimizer für Linux'"
check "D de battery status translated" "run --status --lang de | grep -q '76% (lädt · Ladelimit 100%)'"
check "D de: German picked from LANG=de_DE" "GO_ROOT=$R PATH=$R/bin:/usr/bin:/bin LANG=de_DE.UTF-8 bash \"$S\" --status | grep -q 'für Linux'"
out="$(printf '5\n\n0\n' | GO_ROOT="$R" PATH="$R/bin:/usr/bin:/bin" LANG=de_DE.UTF-8 bash "$S")"
check "D de menu: tips" "echo \"\$out\" | grep -q 'Tipps zum Spielen unter Linux'"
# в текстах для printf каждый «%» — это %s или %% (иначе «80 %.» печатается с ошибкой printf)
check "D messages: every % is %s or %%" "! grep -E '^ \\[[^]]+\\]=' \"$S\" | sed 's/%%//g; s/%s//g' | grep -q %"
run --help >/dev/null; check "D --help exit 0" "[ $? -eq 0 ]"
run --bogus >/dev/null; check "D unknown option exit 2" "[ $? -eq 2 ]"
out="$(printf '5\n\n0\n' | run)"
check "D menu: tips and exit" "echo \"\$out\" | grep -q 'Советы для игр на Linux'"
out="$(printf '1\n\n6\n\n0\n' | run)"
check "D menu: game then restore" "echo \"\$out\" | grep -q 'Всё вернулось как было' && [ \"\$(cat $R/sys/firmware/acpi/platform_profile)\" = balanced ]"

# ---- G: сведения о компьютере (--info, пункт 7) — подменённые /sys, /proc, /etc
R="$TMP/g"; make_root "$R" intel noppd
mkdir -p "$R/sys/class/dmi/id" "$R/sys/block/nvme0n1" "$R/sys/block/loop0" "$R/sys/block/sdb" "$R/etc" "$R/proc/net" "$R/proc/1" "$R/proc/42"
echo "Acer" > "$R/sys/class/dmi/id/sys_vendor"; echo "Predator PO3-665" > "$R/sys/class/dmi/id/product_name"
echo 3907029168 > "$R/sys/block/nvme0n1/size"; echo 0 > "$R/sys/block/nvme0n1/removable"
echo 999999 > "$R/sys/block/loop0/size"                                  # loop — не диск
mkdir -p "$R/sys/block/nvme0c0n1"; echo 3907029168 > "$R/sys/block/nvme0c0n1/size"; echo 0 > "$R/sys/block/nvme0c0n1/removable"; echo 1 > "$R/sys/block/nvme0c0n1/hidden"   # второй путь к тому же NVMe — не ещё один диск
echo 60000000 > "$R/sys/block/sdb/size"; echo 1 > "$R/sys/block/sdb/removable"   # флешка — не считаем
printf 'MemTotal:       33554432 kB\nMemFree:         1000000 kB\nMemAvailable:   15435038 kB\n' > "$R/proc/meminfo"
printf 'PRETTY_NAME="Ubuntu 26.04 LTS"\nNAME="Ubuntu"\n' > "$R/etc/os-release"
echo "7.0.0-15-generic" > "$R/proc/sys/kernel/osrelease"
echo "937226.55 1800000.00" > "$R/proc/uptime"
printf 'cpu  1000 0 500 8000 100 0 0 0 0 0\n' > "$R/proc/stat"
cat > "$R/proc/net/dev" <<'EOF'
Inter-|   Receive                                                |  Transmit
 face |bytes    packets errs drop fifo frame compressed multicast|bytes    packets errs drop fifo colls carrier compressed
    lo: 5000000000 100 0 0 0 0 0 0 5000000000 100 0 0 0 0 0 0
wlp0s20f3: 1099511627776 900 0 0 0 0 0 0 55834574848 800 0 0 0 0 0 0
docker0: 7000000000 1 0 0 0 0 0 0 7000000000 1 0 0 0 0 0 0
EOF
out="$(run --info)"; rc=$?
check "G info: exit 0" "[ $rc -eq 0 ]"
check "G info: computer model" "echo \"\$out\" | grep -q 'Компьютер:    Acer Predator PO3-665'"
check "G info: memory 32 GB, 54% used" "echo \"\$out\" | grep -q 'Память:       32,0 ГБ, занято 54%'"
check "G info: only the internal drive counted" "echo \"\$out\" | grep -q 'Накопители:   1,82 ТБ\$'"
check "G info: system and kernel" "echo \"\$out\" | grep -q 'Ubuntu 26.04 LTS · 7.0.0-15-generic'"
check "G info: uptime 10 days" "echo \"\$out\" | grep -q 'Время работы: 10 дн 20:20'"
check "G info: processes counted" "echo \"\$out\" | grep -q 'процессов 2'"
check "G info: internet without lo and docker (long name parsed)" "echo \"\$out\" | grep -q 'скачано 1,00 ТБ, отправлено 52,0 ГБ'"
check "G info: battery" "echo \"\$out\" | grep -q '76% (заряжается)'"
check "G info: nothing changed" "[ ! -f $R/var/lib/game-optimizer/backup.conf ]"
for l in uk en de; do
  out="$(run --info --lang $l)"
  check "G info $l: no printf garbage" "! echo \"\$out\" | grep -q '%!\\|%s\\|%d'"
done
check "G info en: units in English" "run --info --lang en | grep -q 'Storage:  1.82 TB'"
check "G info de: German units, decimal comma" "run --info --lang de | grep -q 'Laufwerk: 1,82 TB'"
out="$(printf '7\n\n0\n' | run)"
check "G menu: item 7 shows the info" "echo \"\$out\" | grep -q 'Сведения о компьютере' && echo \"\$out\" | grep -q 'Acer Predator'"

# ---- выпуск одним файлом и окно из него. Окно по очереди показывает все разделы — это дольше всего, поэтому оно идёт в фоне (итог — в конце)
mkdir -p "$TMP/pack"
{ cat "$S"; echo "__GO_GUI_BEGIN__"; cat "$HERE/game-optimizer-gui.py"; echo "__GO_GUI_END__"
  echo "__GO_ICON_BEGIN__"; base64 "$HERE/game-optimizer.png"; echo "__GO_ICON_END__"; } > "$TMP/pack/game-optimizer-linux.sh"
MPID=""
if command -v xvfb-run >/dev/null 2>&1 && command -v python3 >/dev/null 2>&1 && \
   python3 -c 'import gi; gi.require_version("Gtk", "4.0"); from gi.repository import Gtk' >/dev/null 2>&1; then
  M="$TMP/m"; cp -a "$TMP/g" "$M"
  GO_ROOT="$M" GO_SHOT_MS=1500 GO_SHOTS="$TMP/shots" GO_PKEXEC= GO_FORCE_LANG=ru GO_CONFIG_DIR="$TMP/conf-m" XDG_CACHE_HOME="$TMP/cache2" GSK_RENDERER=cairo GDK_BACKEND=x11 \
    WAYLAND_DISPLAY= PATH="$M/bin:/usr/bin:/bin" timeout 120 xvfb-run -a bash "$TMP/pack/game-optimizer-linux.sh" --gui >/dev/null 2>"$TMP/m-err.txt" &
  MPID=$!
fi

# ---- I: состояние для окна, батарея с другим именем, мышка с батарейкой, Lenovo, спящая NVIDIA
R="$TMP/i"; make_root "$R" intel noppd
mv "$R/sys/class/power_supply/BAT0" "$R/sys/class/power_supply/CMB0"
mkdir -p "$R/sys/class/power_supply/AC" "$R/sys/class/power_supply/hidpp_battery_0"
echo Mains > "$R/sys/class/power_supply/AC/type"
echo 40 > "$R/sys/class/power_supply/hidpp_battery_0/capacity"; echo Device > "$R/sys/class/power_supply/hidpp_battery_0/scope"
out="$(run --status)"
check "I battery CMB0 found, mouse battery ignored" "echo \"\$out\" | grep -q '76% (заряжается'"
kv="$(run --status-kv)"
check "I status-kv: gpu nvidia 250" "echo \"\$kv\" | grep -qx 'gpu=nvidia' && echo \"\$kv\" | grep -qx 'gpu_cur=250' && echo \"\$kv\" | grep -qx 'gpu_can=1'"
check "I status-kv: battery and threshold" "echo \"\$kv\" | grep -qx 'bat=1' && echo \"\$kv\" | grep -qx 'charge_kind=threshold' && echo \"\$kv\" | grep -qx 'charge=100'"
check "I status-kv: profile and boost" "echo \"\$kv\" | grep -qx 'profile=balanced' && echo \"\$kv\" | grep -qx 'boost=1' && echo \"\$kv\" | grep -qx 'changed=0'"
# Lenovo IdeaPad: лимита нет, есть conservation_mode
rm "$R/sys/class/power_supply/CMB0/charge_control_end_threshold"
CM="$R/sys/bus/platform/drivers/ideapad_acpi/VPC2004:00"; mkdir -p "$CM"; echo 0 > "$CM/conservation_mode"
run --charge-limit 80 >/dev/null; rc=$?
check "I lenovo: conservation on" "[ $rc -eq 0 ] && [ \"\$(cat $CM/conservation_mode)\" = 1 ]"
check "I lenovo: status-kv ideapad" "run --status-kv | grep -qx 'charge_kind=ideapad' && run --status-kv | grep -qx 'conservation=1'"
run --restore >/dev/null
check "I lenovo: restore turns it off" "[ \"\$(cat $CM/conservation_mode)\" = 0 ]"
# спящая NVIDIA на ноутбуке: состояние её не будит
P="$R/sys/bus/pci/devices/0000:01:00.0"; mkdir -p "$P/power"
echo 0x10de > "$P/vendor"; echo 0x030200 > "$P/class"; echo suspended > "$P/power/runtime_status"
printf '#!/usr/bin/env bash\necho called >> "%s/nv_calls"\nexit 1\n' "$R" > "$R/bin/nvidia-smi"; chmod +x "$R/bin/nvidia-smi"
out="$(run --status)"
check "I sleeping NVIDIA: not woken by status" "[ ! -f $R/nv_calls ] && echo \"\$out\" | grep -q 'NVIDIA спит'"
check "I sleeping NVIDIA: status-kv gpu=sleep" "run --status-kv | grep -qx 'gpu=sleep' && [ ! -f $R/nv_calls ]"
echo active > "$P/power/runtime_status"
check "I idle NVIDIA: the window can ask to leave it alone" "GO_GPU_REST=1 run --status-kv | grep -qx 'gpu=rest' && [ ! -f $R/nv_calls ] && run --status-kv | grep -qx 'gpu=none' && [ -f $R/nv_calls ]"
rm -f "$R/nv_calls"; echo suspended > "$P/power/runtime_status"
# «Вернуть как было» не теряет то, что вернуть не вышло
printf 'nv_power=250\nmaxmap=65530\n' > "$R/var/lib/game-optimizer/backup.conf" 2>/dev/null || { mkdir -p "$R/var/lib/game-optimizer"; printf 'nv_power=250\nmaxmap=65530\n' > "$R/var/lib/game-optimizer/backup.conf"; }
echo 2147483642 > "$R/proc/sys/vm/max_map_count"
out="$(run --restore)"
check "I restore: failed item kept, others restored" "grep -qx 'nv_power=250' $R/var/lib/game-optimizer/backup.conf && ! grep -q maxmap $R/var/lib/game-optimizer/backup.conf && [ \"\$(cat $R/proc/sys/vm/max_map_count)\" = 65530 ] && echo \"\$out\" | grep -q 'повтори'"

# ---- J: установка в меню приложений (в подменённый корень) и удаление
R="$TMP/j"; make_root "$R" intel noppd
cp "$HERE/game-optimizer-gui.py" "$TMP/" 2>/dev/null
out="$(run --install)"; rc=$?
check "J install: exit 0" "[ $rc -eq 0 ]"
check "J install: script and window in /opt" "[ -x $R/opt/game-optimizer/game-optimizer-linux.sh ] && [ -f $R/opt/game-optimizer/game-optimizer-gui.py ]"
check "J install: app menu entry" "grep -q '^Exec=/opt/game-optimizer/game-optimizer-linux.sh --gui$' $R/usr/share/applications/io.github.hiand22.GameOptimizer.desktop && grep -q '^Name\\[ru\\]=Игровой оптимизатор$' $R/usr/share/applications/io.github.hiand22.GameOptimizer.desktop"
check "J install: icon is a PNG" "head -c 8 $R/usr/share/icons/hicolor/256x256/apps/game-optimizer.png | od -An -c | grep -q 'P   N   G'"
check "J install: terminal command" "[ \"\$(readlink $R/usr/local/bin/game-optimizer)\" = /opt/game-optimizer/game-optimizer-linux.sh ]"
check "J status-kv: installed=1" "run --status-kv | grep -qx 'installed=1'"
run --game >/dev/null
out="$(run --uninstall)"; rc=$?
check "J uninstall: removed and settings restored" "[ $rc -eq 0 ] && [ ! -e $R/opt/game-optimizer ] && [ ! -e $R/usr/share/applications/io.github.hiand22.GameOptimizer.desktop ] && [ ! -e $R/usr/local/bin/game-optimizer ] && [ \"\$(cat $R/sys/firmware/acpi/platform_profile)\" = balanced ]"

# система-образ (Silverblue, Bazzite): /usr только для чтения — ставим в домашнюю папку, как на Steam Deck
R="$TMP/j2"; make_root "$R" intel noppd; mkdir -p "$R/run" "$TMP/imagehome"; touch "$R/run/ostree-booted"
out="$(HOME="$TMP/imagehome" run --install)"; rc=$?
check "J image-based system: into the home folder, not /opt" "[ $rc -eq 0 ] && [ -x \"$TMP/imagehome/.local/share/game-optimizer/game-optimizer-linux.sh\" ] && [ -f \"$TMP/imagehome/.local/share/applications/io.github.hiand22.GameOptimizer.desktop\" ] && [ ! -e $R/opt/game-optimizer ]"
# ярлык записать не вышло (на его месте папка) — не говорим «установлена»
R="$TMP/j3"; make_root "$R" intel noppd; mkdir -p "$R/usr/share/applications/io.github.hiand22.GameOptimizer.desktop"
out="$(run --install 2>/dev/null)"; rc=$?
check "J install: no menu entry — no «installed»" "[ $rc -ne 0 ] && echo \"\$out\" | grep -q 'Не получилось' && ! echo \"\$out\" | grep -q 'Программа установлена'"

# ---- P: ноутбук MSI (Katana): «Micro-Star» → MSI, модель в сведениях, ничего не меняется
R="$TMP/p"; make_root "$R" intel noppd
mkdir -p "$R/sys/class/dmi/id"
echo "Micro-Star International Co., Ltd." > "$R/sys/class/dmi/id/sys_vendor"; echo "Katana 15 B13VFK" > "$R/sys/class/dmi/id/product_name"
out="$(run --info)"; rc=$?
check "P msi info: exit 0" "[ $rc -eq 0 ]"
check "P msi info: model shows MSI Katana" "echo \"\$out\" | grep -q 'Компьютер:    MSI Katana 15 B13VFK'"
check "P msi status: not a Steam Deck, not SteamOS" "run --status-kv | grep -qx 'deck=' && run --status-kv | grep -qx 'steamos=0'"
check "P msi: nothing changed" "[ ! -f $R/var/lib/game-optimizer/backup.conf ]"

# самосборный ПК: заглушки и в названии компьютера, и в названии платы — названия нет, заглушку не показываем
R="$TMP/p2"; make_root "$R" intel noppd; mkdir -p "$R/sys/class/dmi/id"
for f in sys_vendor product_name board_vendor board_name; do echo "To Be Filled By O.E.M." > "$R/sys/class/dmi/id/$f"; done
check "P no name in BIOS: said so, no «To Be Filled»" "run --info | grep -q 'Компьютер:    не удалось узнать' && ! run --info | grep -qi 'to be filled'"
echo "B650M PRO" > "$R/sys/class/dmi/id/board_name"
check "P no name in BIOS: the board without the maker's placeholder" "run --info | grep -q 'Компьютер:    B650M PRO\$'"

# ---- Q: ноутбук Dell (G15): «Dell Inc.» → Dell, модель в сведениях, ничего не меняется
R="$TMP/q"; make_root "$R" intel noppd
mkdir -p "$R/sys/class/dmi/id"
echo "Dell Inc." > "$R/sys/class/dmi/id/sys_vendor"; echo "G15 5530" > "$R/sys/class/dmi/id/product_name"
out="$(run --info)"; rc=$?
check "Q dell info: exit 0" "[ $rc -eq 0 ]"
check "Q dell info: model shows Dell G15" "echo \"\$out\" | grep -q 'Компьютер:    Dell G15 5530'"
check "Q dell info: no raw 'Dell Inc.' left in the model" "! echo \"\$out\" | grep -q 'Dell Inc'"
check "Q dell: nothing changed" "[ ! -f $R/var/lib/game-optimizer/backup.conf ]"

# ---- S: подкачка (vm.swappiness) — для работы и для игр, с возвратом «как было»
R="$TMP/s"; make_root "$R" intel noppd; echo 60 > "$R/proc/sys/vm/swappiness"
out="$(run --swappiness 10)"; rc=$?
check "S swap: set to 10" "[ $rc -eq 0 ] && [ \"\$(cat $R/proc/sys/vm/swappiness)\" = 10 ] && echo \"\$out\" | grep -q 'vm.swappiness = 10'"
check "S swap: the old value 60 is remembered" "grep -qx 'swappiness=60' $R/var/lib/game-optimizer/backup.conf"
run --swappiness 10 >/dev/null
check "S swap: same value again keeps the first backup" "grep -qx 'swappiness=60' $R/var/lib/game-optimizer/backup.conf"
run --swappiness 150 >/dev/null
check "S swap: values above 100 are accepted (compressed memory uses them)" "[ \"\$(cat $R/proc/sys/vm/swappiness)\" = 150 ]"
run --swappiness 10 >/dev/null
out="$(run --swappiness 201)"; rc=$?
printf 'Filename Type Size Used Priority\n/dev/zram0 partition 8000000 0 100\n' > "$R/proc/swaps"
check "S swap: compressed memory gets a hint that lowering is not needed" "run --swappiness 5 | grep -q 'zram'"
run --swappiness 10 >/dev/null; rm -f "$R/proc/swaps"
check "S swap: out of range is refused" "[ $rc -ne 0 ] && [ \"\$(cat $R/proc/sys/vm/swappiness)\" = 10 ] && echo \"\$out\" | grep -q 'от 0 до 200'"
kv="$(run --status-kv)"
check "S swap: status-kv shows the value" "echo \"\$kv\" | grep -qx 'swappiness=10'"
run --restore >/dev/null; rc=$?
check "S swap: restore brings back 60" "[ $rc -eq 0 ] && [ \"\$(cat $R/proc/sys/vm/swappiness)\" = 60 ] && [ ! -f $R/var/lib/game-optimizer/backup.conf ]"

# ---- T: журнал системы — не больше 200 МБ (права root; старые записи удаляются необратимо)
R="$TMP/t"; make_root "$R" intel noppd
printf '#!/usr/bin/env bash\n[ "$1" = --disk-usage ] && echo "Archived and active journals take up 1.2G in the file system."\necho "$@" >> "%s/journal_args"\nexit 0\n' "$R" > "$R/bin/journalctl"; chmod +x "$R/bin/journalctl"
out="$(run --journal-trim)"; rc=$?
check "T journal: started files are closed first, then trimmed to 200 MB" "[ $rc -eq 0 ] && echo \"\$out\" | grep -q 'около 200 МБ' && grep -qx -- '--rotate --vacuum-size=200M' $R/journal_args"
# T: карточка «Состояние системы» собирает память и размер журнала (только чтение)
printf 'MemTotal:       16000000 kB\nMemAvailable:    8000000 kB\nSwapTotal:             0 kB\nSwapFree:              0 kB\n' > "$R/proc/meminfo"
cat > "$TMP/facts.py" <<'PY'
import importlib.util, sys
spec = importlib.util.spec_from_file_location("gui", sys.argv[1])
g = importlib.util.module_from_spec(spec)
spec.loader.exec_module(g)
rows = g.system_facts()
texts = [r[0] for r in rows]
print("\n".join(texts))
ok = any("1,2 ГБ" in x for x in texts) and any(r[2] == "big_journal" for r in rows) and any("Память" in x for x in texts) and all(r[1] in ("ok", "warn", "bad", "dim") for r in rows)
sys.exit(0 if ok else 1)
PY
check "T state: system status shows memory and journal size" "GO_ROOT=$R PATH=$R/bin:/usr/bin:/bin GO_FORCE_LANG=ru python3 \"$TMP/facts.py\" \"$HERE/game-optimizer-gui.py\" >/dev/null"

# ---- N: Steam Deck OLED на SteamOS — модель, лимит заряда Deck, советы, установка в домашнюю папку
make_deck() {   # make_deck DIR
  make_root "$1" amd noppd
  mkdir -p "$1/sys/class/dmi/id" "$1/etc" "$1/sys/class/hwmon/hwmon5" "$1/sys/class/hwmon/hwmon2"
  echo Valve > "$1/sys/class/dmi/id/sys_vendor"; echo Galileo > "$1/sys/class/dmi/id/product_name"
  printf 'NAME="SteamOS"\nPRETTY_NAME="SteamOS"\nID=steamos\nID_LIKE=arch\nVERSION_ID=3.7.13\n' > "$1/etc/os-release"
  rm -f "$1/sys/class/power_supply/BAT0/charge_control_end_threshold"
  echo 0 > "$1/sys/class/hwmon/hwmon5/max_battery_charge_level"
  echo steamdeck_hwmon > "$1/sys/class/hwmon/hwmon5/name"; echo 2900 > "$1/sys/class/hwmon/hwmon5/fan1_input"
  printf '#!/usr/bin/env bash\nexit 9\n' > "$1/bin/nvidia-smi"   # у Deck нет NVIDIA
}
R="$TMP/n"; make_deck "$R"
out="$(run --status)"
check "N deck: model and SteamOS in status" "echo \"\$out\" | grep -q 'Steam Deck: Steam Deck OLED · SteamOS 3.7.13'"
check "N deck: info shows the model" "run --info | grep -q 'Компьютер:    Steam Deck OLED'"
kv="$(run --status-kv)"
check "N deck: status-kv" "echo \"\$kv\" | grep -qx 'deck=Steam Deck OLED' && echo \"\$kv\" | grep -qx 'steamos=1' && echo \"\$kv\" | grep -qx 'charge_kind=deck' && echo \"\$kv\" | grep -qx 'charge=100'"
run --charge-limit 80 >/dev/null; rc=$?
check "N deck: charge limit 80" "[ $rc -eq 0 ] && [ \"\$(cat $R/sys/class/hwmon/hwmon5/max_battery_charge_level)\" = 80 ] && run --status | grep -q 'заряд до 80%'"
run --charge-limit 100 >/dev/null
check "N deck: 100% = no limit (0)" "[ \"\$(cat $R/sys/class/hwmon/hwmon5/max_battery_charge_level)\" = 0 ]"
run --charge-limit 70 >/dev/null; run --restore >/dev/null
check "N deck: restore puts the original back" "[ \"\$(cat $R/sys/class/hwmon/hwmon5/max_battery_charge_level)\" = 0 ]"
check "N deck: Steam Deck tips with passwd" "run --tips | grep -q 'passwd'"
DH="$TMP/deckhome"; mkdir -p "$DH"
out="$(HOME="$DH" run --install)"; rc=$?
check "N deck install: into the home folder, not /opt" "[ $rc -eq 0 ] && [ -x \"$DH/.local/share/game-optimizer/game-optimizer-linux.sh\" ] && [ ! -e $R/opt/game-optimizer ]"
check "N deck install: menu entry points to the home copy" "grep -qx \"Exec=$DH/.local/share/game-optimizer/game-optimizer-linux.sh --gui\" \"$DH/.local/share/applications/io.github.hiand22.GameOptimizer.desktop\""
check "N deck install: status-kv scope user" "HOME=\"$DH\" run --status-kv | grep -qx 'install_scope=user'"
# домашняя папка с пробелом и знаками, которые в ярлыке надо экранировать: меню должно получить настоящий путь
if command -v python3 >/dev/null 2>&1 && python3 -c 'from gi.repository import GLib' >/dev/null 2>&1; then
  OH="$TMP/Мой дом \$1 \\ \"100%\""; mkdir -p "$OH"
  HOME="$OH" run --install >/dev/null
  got="$(python3 - "$OH/.local/share/applications/io.github.hiand22.GameOptimizer.desktop" <<'PY'
import sys
from gi.repository import GLib
k = GLib.KeyFile(); k.load_from_file(sys.argv[1], GLib.KeyFileFlags.NONE)
print(GLib.shell_parse_argv(k.get_string("Desktop Entry", "Exec"))[1][0].replace("%%", "%"))
PY
)"
  check "N deck install: menu entry survives spaces and special signs in the path" "[ \"\$got\" = \"\$OH/.local/share/game-optimizer/game-optimizer-linux.sh\" ]"
  HOME="$OH" run --uninstall >/dev/null
fi
out="$(HOME="$DH" run --uninstall)"
check "N deck uninstall: home copy removed" "[ ! -e \"$DH/.local/share/game-optimizer\" ] && [ ! -e \"$DH/.local/share/applications/io.github.hiand22.GameOptimizer.desktop\" ]"

# ---- O: разные видеокарты — две AMD (встроенная в Ryzen + отдельная), только встроенная Ryzen, ноутбук Ryzen + NVIDIA
amd_card() {   # amd_card ROOT CARD NAME CAP_W MAX_W VRAM_MB
  local d="$1/sys/class/drm/$2/device" h; h="$d/hwmon/hwmon${2#card}"
  mkdir -p "$h"; echo 0x1002 > "$d/vendor"; echo "$3" > "$d/product_name"; echo 20 > "$d/gpu_busy_percent"
  echo $(( $6 * 1048576 )) > "$d/mem_info_vram_total"; echo 1000000 > "$d/mem_info_vram_used"
  echo $(( $4 * 1000000 )) > "$h/power1_cap"; echo $(( $4 * 1000000 )) > "$h/power1_cap_default"
  echo $(( $5 * 1000000 )) > "$h/power1_cap_max"; echo $(( 5 * 1000000 )) > "$h/power1_cap_min"; echo 50000 > "$h/temp1_input"
}
gui_says() {   # что видит окно на подменённом компьютере: видеокарта и модель Steam Deck
  GO_ROOT="$R" PATH="$R/bin:/usr/bin:/bin" GO_FORCE_LANG=en python3 - "$HERE/game-optimizer-gui.py" <<'PY'
import sys, importlib.util
spec = importlib.util.spec_from_file_location("gui", sys.argv[1]); g = importlib.util.module_from_spec(spec); spec.loader.exec_module(g)
s = g.Sampler(); s.sample(); x = s.sample()
print("kind=%s name=%s deck=%s" % (x.get("gpu_kind"), x.get("gpu_name"), g.deck_model()))
PY
}
R="$TMP/o1"; make_root "$R" amd noppd; printf '#!/usr/bin/env bash\nexit 9\n' > "$R/bin/nvidia-smi"
amd_card "$R" card0 "AMD Radeon Graphics" 25 25 512; amd_card "$R" card1 "AMD Radeon RX 7800 XT" 263 300 16384
check "O two AMD: the card is chosen, not the Ryzen graphics" "run --status-kv | grep -qx 'gpu_name=AMD Radeon RX 7800 XT'"
run --game >/dev/null
check "O two AMD: game mode changes only the card" "[ \"\$(cat $R/sys/class/drm/card1/device/hwmon/hwmon1/power1_cap)\" = 300000000 ] && [ \"\$(cat $R/sys/class/drm/card0/device/hwmon/hwmon0/power1_cap)\" = 25000000 ]"
R="$TMP/o2"; make_root "$R" amd noppd; printf '#!/usr/bin/env bash\nexit 9\n' > "$R/bin/nvidia-smi"
amd_card "$R" card0 "AMD Radeon 780M" 25 28 2048
run --quiet >/dev/null
check "O only Ryzen graphics: its power limit is not touched" "[ \"\$(cat $R/sys/class/drm/card0/device/hwmon/hwmon0/power1_cap)\" = 25000000 ] && run --status-kv | grep -qx 'gpu=none'"
if command -v python3 >/dev/null 2>&1; then
  R="$TMP/o3"; make_root "$R" amd noppd
  amd_card "$R" card0 "AMD Radeon 780M" 25 28 2048
  P="$R/sys/bus/pci/devices/0000:01:00.0"; mkdir -p "$P/power"; echo 0x10de > "$P/vendor"; echo 0x030000 > "$P/class"; echo active > "$P/power/runtime_status"
  out="$(gui_says)"
  check "O laptop Ryzen + NVIDIA: window shows NVIDIA, not the Ryzen graphics ($out)" "echo \"\$out\" | grep -q 'kind=nvidia name=NVIDIA GeForce RTX 5070'"
  mv "$R/bin/nvidia-smi" "$R/bin/nvidia-smi.real"; printf '#!/usr/bin/env bash\necho "Failed to initialize NVML: Driver/library version mismatch"\nexit 18\n' > "$R/bin/nvidia-smi"; chmod +x "$R/bin/nvidia-smi"
  out="$(gui_says)"
  check "O laptop Ryzen + NVIDIA with a silent driver: window shows the Ryzen graphics ($out)" "echo \"\$out\" | grep -q 'kind=amd name=AMD Radeon 780M'"
  mv "$R/bin/nvidia-smi.real" "$R/bin/nvidia-smi"
  out="$(GO_ROOT="$R" PATH="$R/bin:/usr/bin:/bin" LANG=de_DE.UTF-8 GO_CONFIG_DIR="$TMP/conf-de" python3 - "$HERE/game-optimizer-gui.py" <<'PY'
import sys, importlib.util
spec = importlib.util.spec_from_file_location("gui", sys.argv[1]); g = importlib.util.module_from_spec(spec); spec.loader.exec_module(g)
print("lang=%s settings=%s speed=%s" % (g.LANG, g.t("p_settings"), g.speed(1572864)))
PY
)"
  check "O window in German from LANG=de_DE ($out)" "echo \"\$out\" | grep -q 'lang=de settings=Einstellungen speed=1,50 MB/s'"
fi

# ---- L: выпуск одним файлом — окно и значок внутри скрипта (так же упаковывает src/publish.ps1)
# bash читает файл по командам и останавливается на «exit $?» — окно на Python после него не выполняется
sed '/^__GO_GUI_BEGIN__$/,$d' "$TMP/pack/game-optimizer-linux.sh" | bash -n && check "L packed: script part syntax" true || check "L packed: script part syntax" false
check "L packed: stops before the window code" "grep -n '^exit \\\$?\$' \"$TMP/pack/game-optimizer-linux.sh\" | head -n1 | cut -d: -f1 | xargs -I{} test {} -lt \$(grep -n '^__GO_GUI_BEGIN__\$' \"$TMP/pack/game-optimizer-linux.sh\" | cut -d: -f1)"
R="$TMP/l"; make_root "$R" intel noppd
out="$(GO_ROOT="$R" PATH="$R/bin:/usr/bin:/bin" LANG=ru_RU.UTF-8 XDG_CACHE_HOME="$TMP/cache" bash "$TMP/pack/game-optimizer-linux.sh" --install)"; rc=$?
check "L packed install: window extracted from the script" "[ $rc -eq 0 ] && cmp -s \"$R/opt/game-optimizer/game-optimizer-gui.py\" \"$HERE/game-optimizer-gui.py\""
check "L packed install: icon extracted" "cmp -s \"$R/usr/share/icons/hicolor/256x256/apps/game-optimizer.png\" \"$HERE/game-optimizer.png\""
check "L packed: status still works" "GO_ROOT=$R PATH=$R/bin:/usr/bin:/bin bash $TMP/pack/game-optimizer-linux.sh --status-kv | grep -qx 'gpu=nvidia'"

# ---- M: снимки окна для README (само окно проверяется в фоне, итог — ниже)
if [ -n "$MPID" ]; then
  # GO_SHOTS_OUT=папка — снимки окна на подменённом компьютере для README (en, ru, uk, de); на проверку не влияет
  if [ -n "${GO_SHOTS_OUT:-}" ]; then
    for l in en ru uk de; do
      mkdir -p "$GO_SHOTS_OUT/$l"
      GO_ROOT="$M" GO_SHOTS="$GO_SHOTS_OUT/$l" GO_PKEXEC= GO_FORCE_LANG=$l GO_VERSION=1.8.11 GO_CONFIG_DIR="$TMP/conf-$l" XDG_CACHE_HOME="$TMP/cache-$l" GSK_RENDERER=cairo GDK_BACKEND=x11 \
        WAYLAND_DISPLAY= PATH="$M/bin:/usr/bin:/bin" timeout 120 xvfb-run -a python3 "$HERE/game-optimizer-gui.py" >/dev/null 2>&1 &
    done
  fi
else
  echo "SKIP  M window start: no xvfb-run or GTK 4"
fi

# ---- U: датчики на подменённой системе из G — температуры, вентилятор, напряжение, частоты, RAPL, Wi-Fi, виртуальный адаптер, песочница
if [ -d "$TMP/g/sys/class/power_supply/BAT0" ]; then
  G="$TMP/g"
  mkdir -p "$G/sys/class/hwmon/hwmon0" "$G/sys/class/hwmon/hwmon1" "$G/sys/class/hwmon/hwmon2" "$G/sys/class/hwmon/hwmon3" "$G/sys/class/thermal/thermal_zone0" "$G/sys/class/powercap/intel-rapl:0" "$G/sys/class/net/wlan0/device" "$G/sys/class/net/docker0"
  echo coretemp > "$G/sys/class/hwmon/hwmon0/name"; echo 52000 > "$G/sys/class/hwmon/hwmon0/temp1_input"; echo "Package id 0" > "$G/sys/class/hwmon/hwmon0/temp1_label"
  echo 50000 > "$G/sys/class/hwmon/hwmon0/temp2_input"; echo "Core 0" > "$G/sys/class/hwmon/hwmon0/temp2_label"
  echo nvme > "$G/sys/class/hwmon/hwmon1/name"; echo 41850 > "$G/sys/class/hwmon/hwmon1/temp1_input"; echo Composite > "$G/sys/class/hwmon/hwmon1/temp1_label"
  echo nct6798 > "$G/sys/class/hwmon/hwmon2/name"; echo 1180 > "$G/sys/class/hwmon/hwmon2/fan1_input"; echo "CPU Fan" > "$G/sys/class/hwmon/hwmon2/fan1_label"
  echo 1040 > "$G/sys/class/hwmon/hwmon2/in0_input"; echo Vcore > "$G/sys/class/hwmon/hwmon2/in0_label"
  echo iwlwifi_1 > "$G/sys/class/hwmon/hwmon3/name"; echo 45000 > "$G/sys/class/hwmon/hwmon3/temp1_input"
  echo acpitz > "$G/sys/class/thermal/thermal_zone0/type"; echo 27800 > "$G/sys/class/thermal/thermal_zone0/temp"
  echo 3000000 > "$G/sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq"; echo 2100000 > "$G/sys/devices/system/cpu/cpu1/cpufreq/scaling_cur_freq"
  echo package-0 > "$G/sys/class/powercap/intel-rapl:0/name"; echo 1000000000 > "$G/sys/class/powercap/intel-rapl:0/energy_uj"
  printf 'Inter-|   Receive\n face |bytes\n  wlan0: 1000 0 0 0 0 0 0 0 2000 0 0 0 0 0 0 0\ndocker0: 500 0 0 0 0 0 0 0 700 0 0 0 0 0 0 0\n' > "$G/proc/net/dev"
  touch "$G/.flatpak-info"
  mkdir -p "$G/sys/devices/system/cpu/cpu0/cpufreq" "$G/sys/class/net/wlan0" "$G/sys/block/nvme0n1/queue" "$G/sys/block/nvme0n1/nvme0n1p1" "$G/sys/block/nvme0n1/nvme0n1p2" "$G/sys/class/drm/card0/device" "$G/sys/class/drm/card1-DP-1"
  echo 0.52 0.48 0.40 1/234 5678 > "$G/proc/loadavg"
  printf "/dev/nvme0n1p2 / ext4 rw,relatime 0 0\n" > "$G/proc/mounts"
  printf "Inter-| sta-|   Quality        |\n face | tus | link level noise |\n  wlan0: 0000   49.  -52.  -256        0      0      0      0      0        0\n" > "$G/proc/net/wireless"
  echo 1500 > "$G/sys/class/net/wlan0/mtu"; echo up > "$G/sys/class/net/wlan0/operstate"
  echo "[none] mq-deadline kyber" > "$G/sys/block/nvme0n1/queue/scheduler"; echo 512 > "$G/sys/block/nvme0n1/queue/logical_block_size"
  echo 1 > "$G/sys/block/nvme0n1/nvme0n1p1/partition"; echo 2 > "$G/sys/block/nvme0n1/nvme0n1p2/partition"
  echo 0x10de > "$G/sys/class/drm/card0/device/vendor"; echo "NVIDIA GeForce RTX 5070" > "$G/sys/class/drm/card0/device/product_name"
  echo connected > "$G/sys/class/drm/card1-DP-1/status"; echo 2560x1440 > "$G/sys/class/drm/card1-DP-1/modes"
  echo balance_performance > "$G/sys/devices/system/cpu/cpu0/cpufreq/energy_performance_preference"
  mkdir -p "$G/sys/class/nvme/nvme0"
  echo live > "$G/sys/class/nvme/nvme0/state"
  echo 2147450880 > "$G/sys/block/nvme0n1/queue/discard_max_bytes"; echo "write back" > "$G/sys/block/nvme0n1/queue/write_cache"
  echo 44000000 > "$G/sys/class/power_supply/BAT0/energy_full"; echo 50000000 > "$G/sys/class/power_supply/BAT0/energy_full_design"
  cat > "$G/bin/smartctl" <<'SMARTEOF'
#!/usr/bin/env bash
case " $* " in
  *" /dev/nvme0n1 "*) echo '{"smartctl":{"exit_status":0},"smart_status":{"passed":true},"temperature":{"current":41},"nvme_smart_health_information_log":{"percentage_used":3,"power_on_hours":2345,"data_units_written":9765625,"media_errors":0}}'; exit 0 ;;
esac
echo "smartctl: Permission denied" >&2; exit 2
SMARTEOF
  chmod +x "$G/bin/smartctl"
  printf "processor\t: 0\nmodel name\t: Intel(R) Core(TM) Ultra 7 265F\nmicrocode\t: 0x114\ncpu family\t: 6\nmodel\t\t: 197\nstepping\t: 2\nflags\t\t: vmx sse sse2\n\n" > "$G/proc/cpuinfo"
  check "U sensor files: coretemp, fan, RAPL, Wi-Fi, virtual adapter and sandbox marker in place" "[ -f \"$G/sys/class/hwmon/hwmon0/temp1_input\" ] && [ -f \"$G/proc/net/dev\" ] && [ -f \"$G/.flatpak-info\" ]"
fi

# ---- V: SMART — движок читает SMART через smartctl (фальшивый из U) и ставит smartmontools только через менеджер пакетов (apt-get подменён)
if [ -x "$TMP/g/bin/smartctl" ]; then
  R="$TMP/g"
  out="$(GO_ROOT="$R" PATH="$R/bin:/usr/bin:/bin" LANG=ru_RU.UTF-8 bash "$S" --smart-read 2>&1)"; rc=$?
  check "V smart read: JSON per disk from smartctl (nvme0n1)" "[ $rc -eq 0 ] && echo \"\$out\" | grep -q '=== DISK nvme0n1 ===' && echo \"\$out\" | grep -q 'percentage_used'"
  check "V smart read: the hidden second path to the drive is not asked" "[ \"\$(echo \"\$out\" | grep -c '=== DISK')\" -eq 1 ]"
  out="$(GO_ROOT="$R" PATH="$R/bin:/usr/bin:/bin" LANG=ru_RU.UTF-8 bash "$S" --smart-install 2>&1)"; rc=$?
  check "V smart install: smartctl is already there, nothing installed" "[ $rc -eq 0 ] && echo \"\$out\" | grep -q 'smartmontools'"
  # заглушка: первая установка не проходит, пока не сделано update (как на свежей системе)
  cat > "$R/bin/apt-get" <<EOF
#!/usr/bin/env bash
echo "APT \$*" >> "$TMP/apt.log"
if [ "\$1" = update ]; then : > "$TMP/apt-updated"; exit 0; fi
if [ "\$1" = install ] && [ ! -f "$TMP/apt-updated" ]; then exit 100; fi
exit 0
EOF
  chmod +x "$R/bin/apt-get"
  out="$(GO_ROOT="$R" GO_SMARTCTL=/nonexistent-smartctl PATH="$R/bin:/usr/bin:/bin" LANG=ru_RU.UTF-8 bash "$S" --smart-install 2>&1)"; rc=$?
  check "V smart install: asks the package manager for smartmontools (apt-get stubbed)" "grep -q 'install -y smartmontools' \"$TMP/apt.log\""
  check "V smart install: after a failed install the lists are refreshed and it is retried" "grep -q 'APT update' \"$TMP/apt.log\" && [ \"\$(grep -c 'install -y smartmontools' \"$TMP/apt.log\")\" -eq 2 ]"
  rm -f "$R/bin/apt-get" "$TMP/apt.log" "$TMP/apt-updated"
  R=""
fi
# ---- K: окно программы (Python): логика без окна — на подменённой системе с компьютером из G
if command -v python3 >/dev/null 2>&1; then
  R="$TMP/g"
  out="$(GO_ROOT="$R" GO_ENGINE="$S" GO_PKEXEC= GO_FORCE_LANG=ru GO_CONFIG_DIR="$TMP/conf" PATH="$R/bin:/usr/bin:/bin" python3 "$HERE/game-optimizer-gui.py" --selftest 2>&1)"; rc=$?
  echo "$out" | sed 's/^/      /'
  check "K window logic selftest" "[ $rc -eq 0 ]"
fi

# ---- R: копия «как было» — её видно без пароля, она переживает перезагрузку и не мешает удалению
R="$TMP/r"; make_root "$R" intel noppd; ST="$R/var/lib/game-optimizer"
run --game >/dev/null
check "R backup: anyone can read it, only root can write" "[ \"\$(stat -c %a $ST)\" = 755 ] && [ \"\$(stat -c %a $ST/backup.conf)\" = 644 ]"
if can_be_user; then
  mkdir -p "$TMP/user"; chown 65534:65534 "$TMP/user"
  as_user --install >/dev/null; UD="$TMP/user/.local/share/game-optimizer"
  check "R user: the window without root sees that settings were changed" "as_user --status-kv | grep -qx 'changed=1' && as_user --status | grep -q 'Программа меняла настройки'"
  check "R user: no root rights — nothing is changed" "as_user --status-kv | grep -qx 'root=0' && ! as_user --quiet >/dev/null && [ \"\$(cat $R/sys/firmware/acpi/platform_profile)\" = performance ]"
  out="$(as_user --uninstall </dev/null)"; rc=$?
  check "R user: uninstall doesn't leave changed settings behind silently" "[ $rc -ne 0 ] && [ -x $UD/game-optimizer-linux.sh ] && echo \"\$out\" | grep -q 'sudo bash .* --uninstall'"
  chmod 700 "$ST"      # так папку создавали версии до 1.8.42
  out="$(as_user --uninstall </dev/null)"; rc=$?
  check "R user: a folder closed by an older version is not taken for «nothing changed»" "as_user --status-kv | grep -qx 'changed=?' && [ $rc -ne 0 ] && [ -x $UD/game-optimizer-linux.sh ] && echo \"\$out\" | grep -q 'не видно'"
  run --restore >/dev/null
  check "R user: after restore the folder is gone" "[ ! -e $ST ] && as_user --status-kv | grep -qx 'changed=0'"
  mkdir -p "$TMP/user/.config/game-optimizer" "$TMP/user/.cache/game-optimizer"; echo lang=ru > "$TMP/user/.config/game-optimizer/settings.conf"; touch "$TMP/user/.cache/game-optimizer/game-optimizer-gui-1.8.41.py"
  chown -R 65534:65534 "$TMP/user"
  out="$(as_user --uninstall </dev/null)"; rc=$?
  check "R user: then uninstall works and leaves nothing" "[ $rc -eq 0 ] && [ ! -e $UD ] && [ ! -e $TMP/user/.config/game-optimizer ] && [ ! -e $TMP/user/.cache/game-optimizer ] && echo \"\$out\" | grep -q '$UD'"
else
  echo "SKIP  R user: needs root and setpriv"
fi
# перезагрузка: временное система вернула сама, профиль питания остался
R="$TMP/r2"; make_root "$R" intel ppd; mkdir -p "$R/proc/sys/kernel/random"; echo aaaa-1 > "$R/proc/sys/kernel/random/boot_id"; ST="$R/var/lib/game-optimizer"
out="$(run --game)"
check "R reboot: the profile that stays is named" "echo \"\$out\" | grep -q 'Профиль питания останется' && ! echo \"\$out\" | grep -q 'Действует до перезагрузки'"
echo bbbb-2 > "$R/proc/sys/kernel/random/boot_id"; echo 1048576 > "$R/proc/sys/vm/max_map_count"; echo 1 > "$R/proc/sys/kernel/split_lock_mitigate"
check "R reboot: still changed — the profile is not back yet" "run --status-kv | grep -qx 'changed=1'"
run --restore >/dev/null
check "R reboot: restore returns the profile and leaves the new system value alone" "[ \"\$(cat $R/ppd)\" = balanced ] && [ \"\$(cat $R/proc/sys/vm/max_map_count)\" = 1048576 ]"
R="$TMP/r3"; make_root "$R" amd noppd; mkdir -p "$R/proc/sys/kernel/random"; echo aaaa-1 > "$R/proc/sys/kernel/random/boot_id"; ST="$R/var/lib/game-optimizer"
run --game >/dev/null; echo bbbb-2 > "$R/proc/sys/kernel/random/boot_id"; echo balanced > "$R/sys/firmware/acpi/platform_profile"
check "R reboot: everything went back by itself — nothing is reported as changed" "run --status-kv | grep -qx 'changed=0' && ! run --status | grep -q 'меняла'"
echo 100000 > "$R/proc/sys/vm/max_map_count"; run --game >/dev/null
check "R reboot: the next mode remembers fresh values" "grep -qx 'maxmap=100000' $ST/backup.conf && grep -qx 'boot=bbbb-2' $ST/backup.conf"
# некуда записать «как было» — ничего не меняем
R="$TMP/r4"; make_root "$R" intel noppd; mkdir -p "$R/var/lib"; touch "$R/var/lib/game-optimizer"
out="$(run --game)"; rc=$?
check "R no place for the backup: nothing is changed" "[ $rc -ne 0 ] && [ \"\$(cat $R/sys/firmware/acpi/platform_profile)\" = balanced ] && [ \"\$(cat $R/proc/sys/vm/max_map_count)\" = 65530 ] && echo \"\$out\" | grep -q 'ничего не меняю'"
# не всё получилось — так и говорим
R="$TMP/r5"; make_root "$R" intel noppd; rm "$R/proc/sys/vm/max_map_count"; mkdir "$R/proc/sys/vm/max_map_count"
out="$(run --game)"; rc=$?
check "R partial failure: no «done», exit code 1" "[ $rc -eq 1 ] && echo \"\$out\" | grep -q 'Получилось не всё' && ! echo \"\$out\" | grep -q 'Готово' && [ \"\$(cat $R/sys/firmware/acpi/platform_profile)\" = performance ]"

# ---- W: профиль питания без команды powerprofilesctl (Fedora 41+: служба tuned-ppd), тихий режим процессора
R="$TMP/w"; make_root "$R" intel noppd; rm "$R/bin/powerprofilesctl"; echo balanced > "$R/ppd"
cat > "$R/bin/busctl" <<EOF
#!/usr/bin/env bash
[ "\$3" = net.hadess.PowerProfiles ] || exit 1      # старое имя службы: проверяем и запасной вариант
case "\$2 \$6" in
  "get-property ActiveProfile") echo "s \\"\$(cat "$R/ppd")\\"" ;;
  "get-property Profiles") echo 'aa{sv} 3 2 "Profile" s "power-saver" "Driver" s "tuned" 2 "Profile" s "balanced" "Driver" s "tuned" 2 "Profile" s "performance" "Driver" s "tuned"' ;;
  "set-property ActiveProfile") echo "\$8" > "$R/ppd" ;;
  *) exit 1 ;;
esac
EOF
chmod +x "$R/bin/busctl"
run --game >/dev/null
check "W tuned-ppd: game mode sets the profile through the service" "[ \"\$(cat $R/ppd)\" = performance ] && [ \"\$(cat $R/sys/firmware/acpi/platform_profile)\" = balanced ] && run --status-kv | grep -q '^ppd_list=.*power-saver'"
run --restore >/dev/null
check "W tuned-ppd: restore returns it" "[ \"\$(cat $R/ppd)\" = balanced ]"
R="$TMP/w2"; make_root "$R" amd noppd
for i in 0 1 2 3; do echo "conservative ondemand userspace powersave performance schedutil" > "$R/sys/devices/system/cpu/cpu$i/cpufreq/scaling_available_governors"; echo schedutil > "$R/sys/devices/system/cpu/cpu$i/cpufreq/scaling_governor"; done
run --game >/dev/null; run --quiet >/dev/null
check "W quiet mode: a driver without its own powersave keeps following the load" "[ \"\$(cat $R/sys/devices/system/cpu/cpu2/cpufreq/scaling_governor)\" = schedutil ]"

# ---- X: видеокарта — драйвер NVIDIA молчит, название Radeon, спящая Radeon; Steam Machine; лимит заряда ASUS; трафик VPN
R="$TMP/x"; make_root "$R" amd noppd
printf '#!/usr/bin/env bash\necho "Failed to initialize NVML: Driver/library version mismatch"\necho "NVML library version: 590.44"\nexit 18\n' > "$R/bin/nvidia-smi"
P="$R/sys/bus/pci/devices/0000:01:00.0"; mkdir -p "$P/power"; echo 0x10de > "$P/vendor"; echo 0x030000 > "$P/class"; echo active > "$P/power/runtime_status"
out="$(run --status-kv; run --status; run --gpu-power 200)"
check "X silent NVIDIA driver: its error is not a card name" "echo \"\$out\" | grep -qx 'gpu=none' && ! echo \"\$out\" | grep -q 'Failed' && [ \"\$(echo \"\$out\" | grep -c 'драйвер не отвечает')\" = 2 ]"
rm -r "$P"
D="$R/sys/class/drm/card1/device"; amd_card "$R" card1 "" 263 300 16384; : > "$D/product_name"; echo 0x747e > "$D/device"; echo 0xc8 > "$D/revision"; mkdir -p "$D/power" "$R/usr/share/libdrm"
printf '# List of AMDGPU IDs\n1.0.0\n163F,\tAE,\tAMD Custom GPU 0405\n747E,\tC8,\tAMD Radeon RX 7800 XT\n747E,\tFF,\tAMD Radeon RX 7700 XT\n' > "$R/usr/share/libdrm/amdgpu.ids"
check "X Radeon: the real name comes from the libdrm list" "run --status-kv | grep -qx 'gpu_name=AMD Radeon RX 7800 XT'"
echo 0x163f > "$D/device"; echo 0xae > "$D/revision"
check "X Radeon: «Custom GPU» is not shown as a name" "run --status-kv | grep -qx 'gpu_name=AMD Radeon'"
echo 0x747e > "$D/device"; echo 0xc8 > "$D/revision"; echo suspended > "$D/power/runtime_status"
out="$(run --status-kv; run --game)"
check "X sleeping Radeon: not touched, and that is said" "echo \"\$out\" | grep -qx 'gpu=sleep' && echo \"\$out\" | grep -qx 'gpu_name=AMD Radeon RX 7800 XT' && echo \"\$out\" | grep -q 'AMD спит' && [ \"\$(cat $D/hwmon/hwmon1/power1_cap)\" = 263000000 ]"
R="$TMP/x2"; make_root "$R" amd noppd; mkdir -p "$R/sys/class/dmi/id"; echo Valve > "$R/sys/class/dmi/id/sys_vendor"; echo Fremont > "$R/sys/class/dmi/id/product_name"; rm -r "$R/sys/class/power_supply/BAT0"
check "X Steam Machine is not a Steam Deck" "run --status-kv | grep -qx 'deck=' && run --info | grep -q 'Steam Machine'"
if command -v python3 >/dev/null 2>&1; then check "X Steam Machine is not a Steam Deck in the window either" "gui_says | grep -q 'deck=None'"; fi
R="$TMP/x3"; make_root "$R" intel noppd; mkdir -p "$R/sys/class/dmi/id"; echo "ASUSTeK COMPUTER INC." > "$R/sys/class/dmi/id/sys_vendor"; echo "ROG Strix G16" > "$R/sys/class/dmi/id/product_name"
L="$R/sys/class/power_supply/BAT0/charge_control_end_threshold"; : > "$L"      # новые ядра на ASUS не знают лимита, пока его не задали
out="$(run --charge-limit 80)"
check "X ASUS charge limit: unknown old value counts as «no limit»" "[ \"\$(cat $L)\" = 80 ] && grep -qx 'charge=100' $R/var/lib/game-optimizer/backup.conf && echo \"\$out\" | grep -q 'ASUS'"
run --restore >/dev/null
check "X ASUS charge limit: restore removes it" "[ \"\$(cat $L)\" = 100 ]"
mkdir -p "$R/sys/class/net/enp3s0/device" "$R/sys/class/net/wg0" "$R/sys/class/net/lo"
printf 'Inter-|   Receive\n face |bytes\n    lo: 99999999999 1 0 0 0 0 0 0 99999999999 1 0 0 0 0 0 0\nenp3s0: 1073741824 1 0 0 0 0 0 0 536870912 1 0 0 0 0 0 0\n   wg0: 1000000000 1 0 0 0 0 0 0 500000000 1 0 0 0 0 0 0\n' > "$R/proc/net/dev" 2>/dev/null || { mkdir -p "$R/proc/net"; printf 'Inter-|   Receive\n face |bytes\n    lo: 99999999999 1 0 0 0 0 0 0 99999999999 1 0 0 0 0 0 0\nenp3s0: 1073741824 1 0 0 0 0 0 0 536870912 1 0 0 0 0 0 0\n   wg0: 1000000000 1 0 0 0 0 0 0 500000000 1 0 0 0 0 0 0\n' > "$R/proc/net/dev"; }
check "X network: VPN traffic is not counted twice" "run --info | grep -q '1,0 ГБ.*512 МБ'"

# ---- Y: обновление установленной программы
R="$TMP/y"; make_root "$R" intel noppd
run --install >/dev/null; sed -i 's/^VERSION="[^"]*"/VERSION="1.8.41"/' "$R/opt/game-optimizer/game-optimizer-linux.sh"
check "Y update: the window learns which version is installed" "run --status-kv | grep -qx 'installed_version=1.8.41'"
run --install >/dev/null
check "Y update: install replaces the old version" "cmp -s '$S' $R/opt/game-optimizer/game-optimizer-linux.sh && grep -q '^Comment\\[de\\]=' $R/usr/share/applications/io.github.hiand22.GameOptimizer.desktop"

# ---- E: без прав root на настоящей системе — отказ с подсказкой. Под root берём пользователя без прав (nobody), чтобы ничего не менять
asuser=""; [ "$(id -u)" -ne 0 ] || asuser="setpriv --reuid=65534 --regid=65534 --clear-groups"
if [ -z "$asuser" ] || $asuser test -r "$S" 2>/dev/null; then
  out="$(LANG=ru_RU.UTF-8 $asuser bash "$S" --game </dev/null 2>&1)"; rc=$?
  check "E non-root: refuses with hint" "[ $rc -ne 0 ] && echo \"\$out\" | grep -q 'sudo bash'"
else
  echo "SKIP  E non-root: no way to run without root rights"
fi

# ---- M: окно, запущенное в фоне, дошло до конца
if [ -n "$MPID" ]; then
  wait        # окно из M и снимки для README
  check "M window opened from the downloaded file (all sections shown)" "[ \$(ls $TMP/shots/linux-*.png 2>/dev/null | wc -l) -ge 7 ]"
  check "M window: no Python errors while showing sections (log view intact)" "[ -f \"$TMP/m-err.txt\" ] && ! grep -q Traceback \"$TMP/m-err.txt\""
fi

echo "PASSED: $PASS  FAILED: $FAIL"
[ $FAIL -eq 0 ]
