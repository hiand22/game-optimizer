# Сборка GameOptimizer.exe встроенным в Windows компилятором C# (ничего устанавливать не нужно).
# Запуск: правой кнопкой по этому файлу → «Выполнить с помощью PowerShell».
#
# Перед новой сборкой: подними номер в version.txt и опиши изменения в whatsnew.txt.
# Номер версии: мелкие правки и исправления — третья цифра (1.3.1, 1.3.2…), новые возможности и разделы — вторая (1.4, 1.5…).
# Если программа в это время открыта и установлена в Program Files, она заметит новую версию и предложит обновиться
# (в папке пользователя — нет: туда файл может подложить любая программа).
# update-repo.txt — репозиторий GitHub для обновлений через интернет (например: имя/game-optimizer), можно оставить пустым.
# -OutDir — куда положить программу (по умолчанию — в папку программы; publish.ps1 собирает в dist).
# -RequireAll — нет какой-то вшиваемой части — не собирать (так собирает publish.ps1: неполный выпуск не выйдет).
param([string]$OutDir, [switch]$RequireAll)
$ErrorActionPreference = 'Stop'
$src  = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent $src
$csc  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$outDir = if ($OutDir) { $OutDir } else { $root }
if (-not (Test-Path -LiteralPath $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }
$out  = Join-Path $outDir 'GameOptimizer.exe'

# --- Версия, «что нового», источник обновлений
$version  = ([IO.File]::ReadAllLines((Join-Path $src 'version.txt'), [Text.Encoding]::UTF8)[0]).Trim()
$whatsNew = [IO.File]::ReadAllText((Join-Path $src 'whatsnew.txt'), [Text.Encoding]::UTF8).Trim()
# переводы «Что нового» — для окна «Что нового» сразу после обновления (без интернета)
function Read-WhatsNew([string]$name) { $p = Join-Path $src $name; if (Test-Path -LiteralPath $p) { [IO.File]::ReadAllText($p, [Text.Encoding]::UTF8).Trim() } else { '' } }
$whatsNewUk = Read-WhatsNew 'whatsnew.uk.txt'
$whatsNewEn = Read-WhatsNew 'whatsnew.en.txt'
$whatsNewDe = Read-WhatsNew 'whatsnew.de.txt'
$repoFile = Join-Path $src 'update-repo.txt'
$repo     = if (Test-Path -LiteralPath $repoFile) { ([IO.File]::ReadAllText($repoFile, [Text.Encoding]::UTF8)).Trim() } else { '' }
# Открытый ключ подписи обновлений (создаёт publish.ps1). С ним программа ставит только подписанные обновления.
$keyFile  = Join-Path $src 'update-key.txt'
$updKey   = if (Test-Path -LiteralPath $keyFile) { ([IO.File]::ReadAllText($keyFile, [Text.Encoding]::UTF8)).Trim() } else { '' }
if ($updKey -and $updKey -notmatch '^<RSAKeyValue><Modulus>[A-Za-z0-9+/=]+</Modulus><Exponent>[A-Za-z0-9+/=]+</Exponent></RSAKeyValue>$') { throw 'update-key.txt испорчен — это должен быть открытый ключ RSA.' }
$stamp    = Get-Date -Format 'yyyyMMddHHmmss'
$parts    = @($version.Split('.'))
while ($parts.Count -lt 4) { $parts += '0' }
$numeric  = ($parts[0..3]) -join '.'
$company  = 'zibrik'   # компания в свойствах файлов и «Издатель» в «Установленных приложениях». Адрес на GitHub (update-repo.txt) от неё не зависит

$info = @"
[assembly: System.Reflection.AssemblyTitle("Игровой оптимизатор")]
[assembly: System.Reflection.AssemblyProduct("Игровой оптимизатор")]
[assembly: System.Reflection.AssemblyCompany("$company")]
[assembly: System.Reflection.AssemblyVersion("$numeric")]
[assembly: System.Reflection.AssemblyFileVersion("$numeric")]
[assembly: System.Reflection.AssemblyInformationalVersion("$version+$stamp")]

namespace VrOptimizer
{
    static class BuildInfo
    {
        public const string Version = "$version";
        public const string Stamp = "$stamp";
        public const string Company = "$company";
        public const string UpdateRepo = "$repo";
        public const string UpdateKey = "$updKey";
        public const string WhatsNew = @"$($whatsNew.Replace('"', '""'))";
        public const string WhatsNewUk = @"$($whatsNewUk.Replace('"', '""'))";
        public const string WhatsNewEn = @"$($whatsNewEn.Replace('"', '""'))";
        public const string WhatsNewDe = @"$($whatsNewDe.Replace('"', '""'))";
    }
}
"@
$infoFile = Join-Path $env:TEMP 'game-optimizer-buildinfo.cs'
[IO.File]::WriteAllText($infoFile, $info, (New-Object Text.UTF8Encoding $true))

# --- Старые копии убираем; если программа сейчас открыта — её файл переименовываем (Windows это разрешает)
Get-ChildItem -LiteralPath $outDir -File | Where-Object { $_.Name -like 'GameOptimizer.old*.exe' -or $_.Name -like 'VR-Optimizer*.exe' } | ForEach-Object {
    try { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction Stop } catch { }
}
if (Test-Path -LiteralPath $out) {
    $locked = $false
    try { $fs = [IO.File]::Open($out, 'Open', 'ReadWrite', 'None'); $fs.Close() } catch { $locked = $true }
    if ($locked) {
        $n = 1
        do {
            $name = if ($n -eq 1) { 'GameOptimizer.old.exe' } else { "GameOptimizer.old$n.exe" }
            $n++
        } while (Test-Path -LiteralPath (Join-Path $outDir $name))
        Rename-Item -LiteralPath $out -NewName $name
        "Программа сейчас открыта: её файл переименован в $name. Она заметит новую версию и предложит обновиться."
    }
}
# Если программы на месте нет (например, сборка упала) — вернуть последнюю рабочую копию
function Restore-LastGood {
    if (-not (Test-Path -LiteralPath $out)) {
        $last = Get-ChildItem -LiteralPath $outDir -Filter 'GameOptimizer.old*.exe' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($last) { Copy-Item -LiteralPath $last.FullName -Destination $out; "Сборка не удалась — вернул на место прошлую версию программы." }
    }
}

# --- Сборка программы
$files = @(Get-ChildItem -LiteralPath $src -Filter '*.cs' | ForEach-Object { $_.FullName })
# Значок (чип с молнией; нарисован make-icon.ps1): у файла программы и внутри неё — для окна и значка у часов во всех размерах
$icon = Join-Path $src 'game-optimizer.ico'
$common = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
    ('/win32icon:' + $icon), ('/resource:' + $icon + ',GameOptimizer.ico'),
    ('/win32manifest:' + (Join-Path $src 'app.manifest')),
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
    '/r:System.Management.dll', '/r:System.ServiceProcess.dll', '/r:System.Web.Extensions.dll', '/r:System.IO.Compression.dll'
)

# Модули PawnIO (температура процессора: Intel и AMD Ryzen) и их лицензия LGPL. Нет папки src\pawnio, как в копии с GitHub, —
# программа соберётся без этой температуры
$pawnDir = Join-Path $src 'pawnio'
$pawnFiles = @(
    @{ File = 'IntelMSR.bin'; Name = 'IntelMSR.bin' },
    @{ File = 'AMDFamily17.bin'; Name = 'AMDFamily17.bin' },
    @{ File = 'COPYING-PawnIO-Modules.txt'; Name = 'PawnIO-COPYING.txt' }
)
$pawnMissing = @($pawnFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $pawnDir $_.File)) })
if ($pawnMissing.Count -eq 0) {
    foreach ($pf in $pawnFiles) { $common += ('/resource:' + (Join-Path $pawnDir $pf.File) + ',' + $pf.Name) }
}
elseif ($RequireAll) { throw "Нет файла модуля PawnIO: src\pawnio\$($pawnMissing[0].File)" }
else { "Внимание: нет src\pawnio\$($pawnMissing[0].File) — собираю без температуры процессора. Модули: github.com/namazso/PawnIO.Modules, версия 0.2.12." }

# PresentMon (счётчик FPS) вшивается только в саму программу: установщик несёт её внутри себя, второй копии не нужно
$presentDir = Join-Path $src 'presentmon'
$presentFiles = @(
    @{ File = 'PresentMon-2.6.1-x64.exe'; Name = 'PresentMon.exe' },
    @{ File = 'LICENSE.txt'; Name = 'PresentMon-LICENSE.txt' },
    @{ File = 'THIRD_PARTY.txt'; Name = 'PresentMon-THIRD_PARTY.txt' }
)
$presentRes = @()
foreach ($pf in $presentFiles) {
    $p = Join-Path $presentDir $pf.File
    if (-not (Test-Path -LiteralPath $p)) { throw "Нет файла PresentMon: src\presentmon\$($pf.File)" }
    $presentRes += ('/resource:' + $p + ',' + $pf.Name)
}
& $csc @($common + $presentRes + @("/out:$out", '/main:VrOptimizer.Program') + $files + $infoFile)
if ($LASTEXITCODE -ne 0) { Restore-LastGood; throw "Сборка не удалась (код $LASTEXITCODE)" }
"Готово: версия $version (сборка $stamp) → $out"

# --- Сборка установщика: та же программа лежит у него внутри
$setupOut  = Join-Path $outDir 'GameOptimizer-Setup.exe'
$setupInfo = Join-Path $env:TEMP 'game-optimizer-setupinfo.cs'
[IO.File]::WriteAllText($setupInfo, $info.Replace('AssemblyTitle("Игровой оптимизатор")', 'AssemblyTitle("Установка: Игровой оптимизатор")'), (New-Object Text.UTF8Encoding $true))
try { if (Test-Path -LiteralPath $setupOut) { Remove-Item -LiteralPath $setupOut -Force -ErrorAction Stop } } catch { }
& $csc @($common + @("/out:$setupOut", '/main:VrOptimizer.SetupProgram', "/resource:$out,GameOptimizer.exe") + $files + $setupInfo)
if ($LASTEXITCODE -ne 0) { throw "Сборка установщика не удалась (код $LASTEXITCODE)" }
"Готово: установщик → $setupOut"
