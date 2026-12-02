# Описание выпуска на GitHub: «Что нового» → «Установка на Windows» → «Установка на Linux», ниже — то же
# на украинском и английском (свёрнутыми блоками), в самом конце — контрольные суммы и подпись.
# Подключается из publish.ps1. Строки «SHA256: …» и «Подпись обновления: …» читает сама программа при обновлении —
# их формат не менять. Список изменений программа берёт из раздела, в заголовке которого есть слово «нового»,
# поэтому в заголовках переводов этого слова быть не должно («Що змінилося», «What's new»).
function Format-Items([string]$text) {
    return ($text -split "`r?`n" | Where-Object { $_.Trim() } | ForEach-Object { "- " + $_.Trim() }) -join "`n"
}

function New-ReleaseNotes([string]$version, [string]$whatsNew, [string]$repo, [string]$hash, [string]$shash, [string]$lhash, [string]$sig,
                          [string]$whatsNewUk = '', [string]$whatsNewEn = '') {
    $curl = "``````bash`n" +
            "curl -LO https://github.com/$repo/releases/latest/download/game-optimizer-linux.sh`n" +
            "sudo bash game-optimizer-linux.sh`n" +
            "```````n`n"
    $ru = "## Что нового в версии $version`n`n" + (Format-Items $whatsNew) + "`n`n" +
          "## Установка на Windows`n`n" +
          "1. Скачай **GameOptimizer-Setup.exe** ниже, в разделе **Assets**.`n" +
          "2. Запусти его и нажми «Установить». Если Windows покажет «Система Windows защитила ваш компьютер» — нажми «Подробнее» → «Выполнить в любом случае»: у программы пока нет платного сертификата Microsoft.`n" +
          "3. Дальше программа обновляется сама и ставит только обновления, подписанные разработчиком.`n`n" +
          "Программа уже установлена? Скачивать ничего не нужно — она сама предложит обновиться.`n`n" +
          "## Установка на Linux`n`n" +
          "Запусти в терминале (меню на русском, украинском или английском — по языку системы):`n`n" + $curl +
          "Проверить, что файл настоящий: ``sha256sum game-optimizer-linux.sh`` должна показать ту же строку, что «SHA256 Linux-скрипта» ниже.`n`n"
    $uk = ""
    if ($whatsNewUk.Trim()) {
        $uk = "<details>`n<summary><b>Українська</b></summary>`n`n" +
              "### Що змінилося у версії $version`n`n" + (Format-Items $whatsNewUk) + "`n`n" +
              "### Встановлення на Windows`n`n" +
              "1. Завантаж **GameOptimizer-Setup.exe** нижче, у розділі **Assets**.`n" +
              "2. Запусти його й натисни «Встановити». Якщо Windows покаже «Windows захистила ваш комп'ютер» — натисни «Докладніше» → «Усе одно запустити»: у програми поки немає платного сертифіката Microsoft.`n" +
              "3. Далі програма оновлюється сама й ставить лише оновлення, підписані розробником.`n`n" +
              "Програму вже встановлено? Нічого завантажувати не треба — вона сама запропонує оновитися.`n`n" +
              "### Встановлення на Linux`n`n" +
              "Запусти в терміналі (меню російською, українською чи англійською — за мовою системи):`n`n" + $curl +
              "Перевірити, що файл справжній: ``sha256sum game-optimizer-linux.sh`` має показати той самий рядок, що «SHA256 Linux-скрипта» нижче.`n`n" +
              "</details>`n`n"
    }
    $en = ""
    if ($whatsNewEn.Trim()) {
        $en = "<details>`n<summary><b>English</b></summary>`n`n" +
              "### What's changed in $version`n`n" + (Format-Items $whatsNewEn) + "`n`n" +
              "### Installing on Windows`n`n" +
              "1. Download **GameOptimizer-Setup.exe** below, under **Assets**.`n" +
              "2. Run it and click «Install». If Windows shows «Windows protected your PC», click «More info» → «Run anyway»: the app doesn't have a paid Microsoft certificate yet.`n" +
              "3. After that the app updates itself and installs only updates signed by the developer.`n`n" +
              "Already installed? No need to download anything — the app will offer the update itself.`n`n" +
              "### Installing on Linux`n`n" +
              "Run in a terminal (the menu is in Russian, Ukrainian or English, following the system language):`n`n" + $curl +
              "To check the file is genuine: ``sha256sum game-optimizer-linux.sh`` must print the same line as «SHA256 Linux-скрипта» below.`n`n" +
              "</details>`n`n"
    }
    return $ru + $uk + $en +
           "## Контрольные суммы · Контрольні суми · Checksums`n`n" +
           "SHA256: " + $hash + "`n" +
           "SHA256 установщика: " + $shash + "`n" +
           "SHA256 Linux-скрипта: " + $lhash + "`n`n" +
           "Подпись обновления: " + $sig + "`n"
}
