# Описание выпуска на GitHub: «Что нового» → «Установка на Windows» → «Установка на Linux» → контрольные суммы и подпись.
# Подключается из publish.ps1. Строки «SHA256: …» и «Подпись обновления: …» читает сама программа при обновлении —
# их формат не менять (заголовок «Что нового…» тоже: по слову «нового» программа находит список изменений).
function New-ReleaseNotes([string]$version, [string]$whatsNew, [string]$repo, [string]$hash, [string]$shash, [string]$lhash, [string]$sig) {
    $items = ($whatsNew -split "`r?`n" | Where-Object { $_.Trim() } | ForEach-Object { "- " + $_.Trim() }) -join "`n"
    return "## Что нового в версии $version`n`n" + $items + "`n`n" +
           "## Установка на Windows`n`n" +
           "1. Скачай **GameOptimizer-Setup.exe** ниже, в разделе **Assets**.`n" +
           "2. Запусти его и нажми «Установить». Если Windows покажет «Система Windows защитила ваш компьютер» — нажми «Подробнее» → «Выполнить в любом случае»: у программы пока нет платного сертификата Microsoft.`n" +
           "3. Дальше программа обновляется сама и ставит только обновления, подписанные разработчиком.`n`n" +
           "Программа уже установлена? Скачивать ничего не нужно — она сама предложит обновиться.`n`n" +
           "## Установка на Linux`n`n" +
           "Запусти в терминале (меню на русском, украинском или английском — по языку системы):`n`n" +
           "``````bash`n" +
           "curl -LO https://github.com/$repo/releases/latest/download/game-optimizer-linux.sh`n" +
           "sudo bash game-optimizer-linux.sh`n" +
           "```````n`n" +
           "Проверить, что файл настоящий: ``sha256sum game-optimizer-linux.sh`` должна показать ту же строку, что «SHA256 Linux-скрипта» ниже.`n`n" +
           "## Контрольные суммы`n`n" +
           "SHA256: " + $hash + "`n" +
           "SHA256 установщика: " + $shash + "`n" +
           "SHA256 Linux-скрипта: " + $lhash + "`n`n" +
           "Подпись обновления: " + $sig + "`n"
}
