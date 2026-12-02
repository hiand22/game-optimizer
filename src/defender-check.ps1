# Проверка файла антивирусом Windows (Microsoft Defender) перед выпуском.
# Возвращает 'clean', 'no-defender' (Defender недоступен — тогда проверку пропускаем) или название угрозы.
# Файл не удаляется (-DisableRemediation); если Defender уже убрал его в карантин при записи — это тоже «угроза».
function Test-DefenderClean([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return 'файл исчез — Defender, вероятно, убрал его в карантин' }
    $mp = Join-Path $env:ProgramFiles 'Windows Defender\MpCmdRun.exe'
    if (-not (Test-Path -LiteralPath $mp)) { return 'no-defender' }
    $out = (& $mp -Scan -ScanType 3 -File $path -DisableRemediation 2>&1 | Out-String)
    if ($out -match 'found no threats') { return 'clean' }
    $m = [regex]::Match($out, 'Threat\s*:\s*(\S+)')
    if ($m.Success) { return $m.Groups[1].Value }
    if (-not (Test-Path -LiteralPath $path)) { return 'файл исчез — Defender убрал его в карантин' }
    return 'неизвестный ответ Defender'
}
