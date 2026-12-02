#!/usr/bin/env bash
# Самопроверка game-optimizer-linux.sh на подменённой системе: настоящие /sys и /proc не трогаются.
# Запуск: bash linux/test-linux.sh   (на Windows — через WSL: wsl bash linux/test-linux.sh)
set -u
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
TMP="$(mktemp -d)"; trap 'rm -rf "$TMP"' EXIT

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
for l in ru uk en; do
  out="$(run --status --lang $l)"
  check "D status $l: no printf garbage" "! echo \"\$out\" | grep -q '%!\\|%s\\|%d'"
done
check "D uk title" "run --status --lang uk | grep -q 'Ігровий оптимізатор'"
check "D en title" "run --status --lang en | grep -q 'Game Optimizer for Linux'"
check "D en battery status translated" "run --status --lang en | grep -q '76% (charging · charge up to 100%)'"
run --help >/dev/null; check "D --help exit 0" "[ $? -eq 0 ]"
run --bogus >/dev/null; check "D unknown option exit 2" "[ $? -eq 2 ]"
out="$(printf '5\n\n0\n' | run)"
check "D menu: tips and exit" "echo \"\$out\" | grep -q 'Советы для игр на Linux'"
out="$(printf '1\n\n6\n\n0\n' | run)"
check "D menu: game then restore" "echo \"\$out\" | grep -q 'Всё вернулось как было' && [ \"\$(cat $R/sys/firmware/acpi/platform_profile)\" = balanced ]"

# ---- E: без прав root на настоящей системе — отказ с подсказкой (под root этот шаг пропускается, чтобы ничего не менять)
if [ "$(id -u)" -ne 0 ]; then
  out="$(LANG=ru_RU.UTF-8 bash "$S" --game </dev/null 2>&1)"; rc=$?
  check "E non-root: refuses with hint" "[ $rc -ne 0 ] && echo \"\$out\" | grep -q 'sudo bash'"
fi

echo "PASSED: $PASS  FAILED: $FAIL"
[ $FAIL -eq 0 ]
