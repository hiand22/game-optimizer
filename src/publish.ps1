# Выпуск новой версии на GitHub: сборка → контрольная сумма → коммит → выпуск (Release) с GameOptimizer.exe.
# Перед запуском: подними номер в version.txt и опиши изменения в whatsnew.txt.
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
$tag = "v$version"

# Такой выпуск уже есть?
$null = & $gh release view $tag --repo $repo 2>&1
if ($LASTEXITCODE -eq 0) { throw "Выпуск $tag уже есть на GitHub — подними номер в version.txt." }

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
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $src 'build.ps1') -OutDir $dist
if ($LASTEXITCODE -ne 0) { throw 'Сборка не удалась.' }
$exe   = Join-Path $dist 'GameOptimizer.exe'
$setup = Join-Path $dist 'GameOptimizer-Setup.exe'
$hash  = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$shash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()

# Linux-версия: тот же номер, переводы строк — только LF (иначе bash не запустит)
$linuxSrc = Join-Path $root 'linux\game-optimizer-linux.sh'
$linux    = Join-Path $dist 'game-optimizer-linux.sh'
$sh = [IO.File]::ReadAllText($linuxSrc, [Text.Encoding]::UTF8).Replace("`r`n", "`n")
$sh = [regex]::Replace($sh, '(?m)^VERSION="[^"]*"', 'VERSION="' + $version + '"')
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
    if ($LASTEXITCODE -ne 0) { git commit -q -m "Версия $version" -m "Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>" 2>&1 | Out-Null }
    git push -q origin HEAD 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'git push не удался.' }
}
finally { Pop-Location }

# Выпуск: установщик (для людей) + сама программа (для автообновления) и контрольные суммы.
# Строка «SHA256: …» — для программы: по ней она проверяет скачанное обновление.
$notes = "## Как установить`n`n" +
         "1. Скачай **GameOptimizer-Setup.exe** ниже (раздел Assets).`n" +
         "2. Запусти его и нажми «Установить». Если Windows покажет «Система Windows защитила ваш компьютер» — нажми «Подробнее» → «Выполнить в любом случае» (у программы пока нет платной цифровой подписи).`n" +
         "3. Дальше программа обновляется сама.`n`n" +
         "## Что нового`n`n" + (($whatsNew -split "`r?`n" | Where-Object { $_.Trim() } | ForEach-Object { "- " + $_.Trim() }) -join "`n") + "`n`n" +
         "## Linux`n`n" +
         "Скачай **game-optimizer-linux.sh** ниже и запусти в терминале (меню на русском, украинском или английском — по языку системы):`n`n" +
         "``````bash`n" +
         "curl -LO https://github.com/$repo/releases/latest/download/game-optimizer-linux.sh`n" +
         "sudo bash game-optimizer-linux.sh`n" +
         "```````n`n" +
         "Проверить, что файл настоящий: ``sha256sum game-optimizer-linux.sh`` должен показать SHA256 Linux-скрипта ниже.`n`n" +
         "SHA256: " + $hash + "`n" +
         "SHA256 установщика: " + $shash + "`n" +
         "SHA256 Linux-скрипта: " + $lhash + "`n`n" +
         "Подпись обновления: " + $sig + "`n"
$notesFile = Join-Path $env:TEMP 'game-optimizer-release-notes.md'
[IO.File]::WriteAllText($notesFile, $notes, (New-Object Text.UTF8Encoding $false))
& $gh release create $tag $setup $exe $linux --repo $repo --title "Игровой оптимизатор $version" --notes-file $notesFile 2>&1 | Out-String
if ($LASTEXITCODE -ne 0) { throw 'Не получилось создать выпуск на GitHub.' }
"Готово: выпуск $tag опубликован (SHA256 $hash)."
