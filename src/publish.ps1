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

# Сборка
$dist = Join-Path $root 'dist'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $src 'build.ps1') -OutDir $dist
if ($LASTEXITCODE -ne 0) { throw 'Сборка не удалась.' }
$exe  = Join-Path $dist 'GameOptimizer.exe'
$hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()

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

# Выпуск с программой и контрольной суммой (по ней программа проверяет скачанный файл)
$notesFile = Join-Path $env:TEMP 'game-optimizer-release-notes.md'
[IO.File]::WriteAllText($notesFile, ($whatsNew + "`n`nSHA256: " + $hash + "`n"), (New-Object Text.UTF8Encoding $false))
& $gh release create $tag $exe --repo $repo --title "Игровой оптимизатор $version" --notes-file $notesFile 2>&1 | Out-String
if ($LASTEXITCODE -ne 0) { throw 'Не получилось создать выпуск на GitHub.' }
"Готово: выпуск $tag опубликован (SHA256 $hash)."
