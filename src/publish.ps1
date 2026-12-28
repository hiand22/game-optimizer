# Выпуск новой версии на GitHub: сборка → контрольная сумма → коммит → выпуск (Release) с GameOptimizer.exe.
# Перед запуском: подними номер в version.txt и опиши изменения в whatsnew.txt, а их перевод — в whatsnew.uk.txt, whatsnew.en.txt и whatsnew.de.txt.
# git и gh пишут обычные сообщения в поток ошибок — поэтому не 'Stop', а проверка кода выхода после каждой команды
$ErrorActionPreference = 'Continue'
$src  = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent $src
$gh   = 'C:\Program Files\GitHub CLI\gh.exe'
if (-not (Test-Path -LiteralPath $gh)) { $gh = 'gh' }

$version  = ([IO.File]::ReadAllLines((Join-Path $src 'version.txt'), [Text.Encoding]::UTF8)[0]).Trim()
$whatsNew = [IO.File]::ReadAllText((Join-Path $src 'whatsnew.txt'), [Text.Encoding]::UTF8).Trim()
$repo     = ([IO.File]::ReadAllText((Join-Path $src 'update-repo.txt'), [Text.Encoding]::UTF8)).Trim()
if (-not $repo) { throw 'В update-repo.txt не указан репозиторий GitHub.' }
# Перевод «Что нового» для описания выпуска: столько же пунктов, сколько в whatsnew.txt (иначе, скорее всего, перевод от прошлой версии)
function Read-Lines([string]$name) { $p = Join-Path $src $name; if (Test-Path -LiteralPath $p) { [IO.File]::ReadAllText($p, [Text.Encoding]::UTF8).Trim() } else { '' } }
$whatsNewUk = Read-Lines 'whatsnew.uk.txt'
$whatsNewEn = Read-Lines 'whatsnew.en.txt'
$whatsNewDe = Read-Lines 'whatsnew.de.txt'
$count = { param($t) @($t -split "`r?`n" | Where-Object { $_.Trim() }).Count }
foreach ($pair in @(@('whatsnew.uk.txt', $whatsNewUk), @('whatsnew.en.txt', $whatsNewEn), @('whatsnew.de.txt', $whatsNewDe))) {
    if ((& $count $pair[1]) -ne (& $count $whatsNew)) { throw "В $($pair[0]) другое число пунктов, чем в whatsnew.txt — обнови перевод для этой версии." }
}
$tag = "v$version"

# Такой выпуск уже есть?
$null = & $gh release view $tag --repo $repo 2>&1
if ($LASTEXITCODE -eq 0) { throw "Выпуск $tag уже есть на GitHub — подними номер в version.txt." }
# Текущий главный выпуск — чтобы вернуть его, если новый забракует антивирус
$prevTag = (& $gh api "repos/$repo/releases/latest" --jq .tag_name 2>$null | Out-String).Trim()

# Подпись обновлений. Закрытый ключ — только на этом компьютере (в папке пользователя, зашифрован Windows для этой учётной
# записи), открытый — src\update-key.txt, он попадает в программу. Без закрытого ключа подписать «обновление» нельзя —
# даже с доступом к GitHub подделку установленные программы не примут.
Add-Type -AssemblyName System.Security
$keyDir  = Join-Path $env:USERPROFILE '.game-optimizer'
$keyFile = Join-Path $keyDir 'update-signing-key.bin'
$pubFile = Join-Path $src 'update-key.txt'
if (-not (Test-Path -LiteralPath $keyFile)) {
    if (Test-Path -LiteralPath $pubFile) { throw "Нет закрытого ключа подписи ($keyFile), а программа уже ждёт подписанные обновления. Верни файл ключа из резервной копии — иначе установленные копии не примут обновление." }
    New-Item -ItemType Directory -Force -Path $keyDir | Out-Null
    $rsaNew = New-Object System.Security.Cryptography.RSACryptoServiceProvider 3072
    $rsaNew.PersistKeyInCsp = $false
    $plain = [Text.Encoding]::UTF8.GetBytes($rsaNew.ToXmlString($true))
    [IO.File]::WriteAllBytes($keyFile, [System.Security.Cryptography.ProtectedData]::Protect($plain, $null, 'CurrentUser'))
    [IO.File]::WriteAllText($pubFile, $rsaNew.ToXmlString($false), (New-Object Text.UTF8Encoding $false))
    $rsaNew.Dispose()
    "Создан ключ подписи обновлений: $keyFile (открытый — src\update-key.txt)."
}

# Сборка
$dist = Join-Path $root 'dist'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $src 'build.ps1') -OutDir $dist -RequireAll
if ($LASTEXITCODE -ne 0) { throw 'Сборка не удалась.' }
$exe   = Join-Path $dist 'GameOptimizer.exe'
$setup = Join-Path $dist 'GameOptimizer-Setup.exe'

# Антивирус Windows (Defender) не должен считать сборку вирусом — иначе у людей обновление не поставится
# (так было с 1.7.90: ложное срабатывание «Wacatac!ml»). Ругается — ничего не публикуем.
. (Join-Path $src 'defender-check.ps1')
foreach ($f in @($exe, $setup)) {
    $verdict = Test-DefenderClean $f
    if ($verdict -eq 'no-defender') { "Defender на этом компьютере недоступен — проверка пропущена."; continue }
    if ($verdict -ne 'clean') { throw "Defender считает $([IO.Path]::GetFileName($f)) угрозой ($verdict) — выпуск отменён. Попробуй пересобрать позже или поменять сборку." }
}
"Defender: сборка чистая."
$hash  = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$shash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()

# Linux-версия: тот же номер, переводы строк — только LF (иначе bash не запустит).
# Один файл: скрипт + окно программы (Python + GTK 4) + значок — их скрипт достаёт из себя сам (после «exit $?»).
$linuxSrc = Join-Path $root 'linux\game-optimizer-linux.sh'
$linux    = Join-Path $dist 'game-optimizer-linux.sh'
$sh = [IO.File]::ReadAllText($linuxSrc, [Text.Encoding]::UTF8).Replace("`r`n", "`n")
$sh = [regex]::Replace($sh, '(?m)^VERSION="[^"]*"', 'VERSION="' + $version + '"')
if ($sh -notmatch "(?m)^exit \`$\?$") { throw 'В Linux-скрипте нет строки «exit $?» перед местом для окна программы.' }
$gui = [IO.File]::ReadAllText((Join-Path $root 'linux\game-optimizer-gui.py'), [Text.Encoding]::UTF8).Replace("`r`n", "`n").TrimEnd("`n")
if ($gui -match '(?m)^__GO_') { throw 'В окне программы встречается служебная строка __GO_ — упаковка сломается.' }
$png = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $root 'linux\game-optimizer.png')), 'InsertLineBreaks').Replace("`r`n", "`n")
# Окно и значок — внутри heredoc после «exit $?»: движок до exit их не доходит, а bash -n видит корректный файл
$sh = $sh.TrimEnd("`n") + "`n: <<'__GO_PAYLOAD__'`n__GO_GUI_BEGIN__`n" + $gui + "`n__GO_GUI_END__`n__GO_ICON_BEGIN__`n" + $png + "`n__GO_ICON_END__`n__GO_PAYLOAD__`n"
[IO.File]::WriteAllText($linux, $sh, (New-Object Text.UTF8Encoding $false))
$lhash = (Get-FileHash -LiteralPath $linux -Algorithm SHA256).Hash.ToLowerInvariant()

# Подписать программу и проверить, что собранная программа эту подпись принимает (иначе — ничего не публикуем)
$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider
$rsa.PersistKeyInCsp = $false
$rsa.FromXmlString([Text.Encoding]::UTF8.GetString([System.Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyFile), $null, 'CurrentUser')))
$sha = [System.Security.Cryptography.SHA256]::Create()
$exeHash = $sha.ComputeHash([IO.File]::ReadAllBytes($exe))
$sig = [Convert]::ToBase64String($rsa.SignHash($exeHash, [System.Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256')))
$rsa.Dispose(); $sha.Dispose()
$vf = Join-Path $env:TEMP 'game-optimizer-sigcheck.txt'
Remove-Item -LiteralPath $vf -ErrorAction SilentlyContinue
Start-Process -FilePath $exe -ArgumentList @('--verify-update-signature', "`"$exe`"", $sig, "`"$vf`"") -Wait | Out-Null
$vres = if (Test-Path -LiteralPath $vf) { (Get-Content -LiteralPath $vf -Raw).Trim() } else { 'нет ответа' }
Remove-Item -LiteralPath $vf -ErrorAction SilentlyContinue
if ($vres -ne 'ok') { throw "Собранная программа не принимает подпись ($vres) — выпуск отменён." }
"Подпись обновления проверена."

# Код — в репозиторий
Push-Location $root
try {
    git add -A 2>&1 | Out-Null
    git diff --cached --quiet
    if ($LASTEXITCODE -ne 0) { git commit -q -m "Версия $version" -m "Co-Authored-By: Claude Opus 5.6 <noreply@anthropic.com>" 2>&1 | Out-Null }
    git push -q origin HEAD 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'git push не удался.' }
}
finally { Pop-Location }

# Выпуск: установщик (для людей) + сама программа (для автообновления) + Linux-скрипт, контрольные суммы и подпись.
# Коммит, из которого собран выпуск: тег ставим на него, а не на главную ветку (gh без --target берёт main)
$targetSha = (& git -C $root rev-parse HEAD 2>$null | Out-String).Trim()
if ($targetSha -notmatch '^[0-9a-f]{40}$') { throw 'Не удалось узнать номер коммита для выпуска.' }
. (Join-Path $src 'release-notes.ps1')
$notes = New-ReleaseNotes $version $whatsNew $repo $hash $shash $lhash $sig $whatsNewUk $whatsNewEn $whatsNewDe
$notesFile = Join-Path $env:TEMP 'game-optimizer-release-notes.md'
[IO.File]::WriteAllText($notesFile, $notes, (New-Object Text.UTF8Encoding $false))
& $gh release create $tag $setup $exe $linux --repo $repo --target $targetSha --title "Game Optimizer $version" --notes-file $notesFile 2>&1 | Out-String
if ($LASTEXITCODE -ne 0) { throw 'Не получилось создать выпуск на GitHub.' }

# После выпуска: скачать файлы так, как их скачают люди, и проверить Defender ещё раз — ложные срабатывания
# бывают именно на файлах «из интернета» (так было с 1.7.90). Ругается — новый выпуск прячем, главным снова прежний.
$chk = Join-Path $env:TEMP ("game-optimizer-postcheck-" + $version)
Remove-Item -LiteralPath $chk -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $chk | Out-Null
$bad = @()
foreach ($n in @('GameOptimizer.exe', 'GameOptimizer-Setup.exe')) {
    $f = Join-Path $chk $n
    try { Invoke-WebRequest -Uri "https://github.com/$repo/releases/download/$tag/$n" -OutFile $f -UseBasicParsing } catch { $bad += "$n не скачался"; continue }
    Start-Sleep -Seconds 5
    $v = Test-DefenderClean $f
    if ($v -ne 'clean' -and $v -ne 'no-defender') { $bad += "$n — $v" }
}
# Как у людей: программа сама скачивает обновление и ставит его поверх себя. Антивирус в реальном времени
# смотрит именно на это (1.8.11 прошла обычную проверку, но Defender убрал её в карантин при обновлении).
$updDir = Join-Path $chk 'update-test'
New-Item -ItemType Directory -Path $updDir | Out-Null
$updExe = Join-Path $updDir 'GameOptimizer.exe'
try { Copy-Item -LiteralPath (Join-Path $chk 'GameOptimizer.exe') -Destination $updExe -ErrorAction Stop } catch { }
if (Test-Path -LiteralPath $updExe) {
    $prevVer = if ($prevTag) { $prevTag.TrimStart('v') } else { '0.1' }
    $updOut = Join-Path $updDir 'out.txt'
    try { $null = Start-Process -FilePath $updExe -ArgumentList @('--pretend-version', $prevVer, '--online-update-test', "`"$updOut`"") -PassThru -Wait -ErrorAction Stop } catch { $bad += "обновление через программу: не запустилась ($($_.Exception.Message))" }
    $updRes = if (Test-Path -LiteralPath $updOut) { [IO.File]::ReadAllText($updOut) } else { '' }
    if ($updRes -notmatch ('installed: ' + [regex]::Escape($version) + '\+')) { $bad += "обновление через программу не встало: " + (($updRes -replace "`r?`n", ' ').Trim()) }
    else { "Обновление через программу: встало ($version)." }
} else { $bad += 'GameOptimizer.exe для проверки обновления не скопировался — Defender, вероятно, убрал его в карантин' }
# Облачная проверка Defender иногда срабатывает через минуту-две (так было с 1.8.11) — ждём и проверяем всё ещё раз
"Жду 2,5 минуты и проверяю Defender ещё раз…"
Start-Sleep -Seconds 150
foreach ($f in @((Join-Path $chk 'GameOptimizer.exe'), (Join-Path $chk 'GameOptimizer-Setup.exe'), $updExe)) {
    $v = Test-DefenderClean $f
    if ($v -ne 'clean' -and $v -ne 'no-defender') { $bad += "$([IO.Path]::GetFileName($f)) через 2,5 минуты — $v" }
}
try {
    $since = (Get-Date).AddMinutes(-15)
    $hits = @(Get-MpThreatDetection -ErrorAction Stop | Where-Object { $_.InitialDetectionTime -gt $since -and (($_.Resources -join ';') -like "*game-optimizer-postcheck-$version*") })
    if ($hits.Count -gt 0) { $bad += "журнал Defender: найдено в папке проверки ($($hits.Count))" }
} catch { }
Remove-Item -LiteralPath $chk -Recurse -Force -ErrorAction SilentlyContinue
if ($bad.Count -gt 0) {
    & $gh release edit $tag --repo $repo --draft=true 2>&1 | Out-Null
    if ($prevTag) { & $gh release edit $prevTag --repo $repo --draft=false --latest 2>&1 | Out-Null }
    throw "После выпуска Defender ругается ($($bad -join '; ')). Выпуск $tag скрыт в черновики, главным снова $prevTag — программы его не увидят."
}
"Defender: файлы, скачанные с GitHub, чистые."
"Готово: выпуск $tag опубликован (SHA256 $hash)."
