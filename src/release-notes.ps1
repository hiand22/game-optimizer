# Описание выпуска на GitHub: сверху английский («What's new» → установка на Windows → на Linux), ниже — то же
# на немецком, украинском и русском (свёрнутыми блоками), в самом конце — контрольные суммы и подпись.
# Подключается из publish.ps1. Строки «SHA256: …» и «Подпись обновления: …» читает сама программа при обновлении —
# их формат не менять. Список изменений программа берёт из раздела, в заголовке которого есть слово «нового»:
# это русский «Что нового». В остальных заголовках этого слова быть не должно («What's new», «Що змінилося», «Was ist neu»).
# Программа 1.8.11+ ищет раздел на своём языке: «What's new» / «Що змінилося» / «Was ist neu» / «нового».
function Format-Items([string]$text) {
    return ($text -split "`r?`n" | Where-Object { $_.Trim() } | ForEach-Object { "- " + $_.Trim() }) -join "`n"
}

function New-ReleaseNotes([string]$version, [string]$whatsNew, [string]$repo, [string]$hash, [string]$shash, [string]$lhash, [string]$sig,
                          [string]$whatsNewUk = '', [string]$whatsNewEn = '', [string]$whatsNewDe = '') {
    if (-not $whatsNewEn.Trim()) { throw 'Нет английского «What''s new» (whatsnew.en.txt) — он главный в описании выпуска.' }
    $curl = "``````bash`n" +
            "curl -LO https://github.com/$repo/releases/latest/download/game-optimizer-linux.sh`n" +
            "sudo bash game-optimizer-linux.sh`n" +
            "```````n`n"
    $en = "## What's new in $version`n`n" + (Format-Items $whatsNewEn) + "`n`n" +
          "## Installing on Windows`n`n" +
          "1. Download **GameOptimizer-Setup.exe** below, under **Assets**.`n" +
          "2. Run it and click «Install». If Windows shows «Windows protected your PC», click «More info» → «Run anyway»: the app doesn't have a paid Microsoft certificate yet.`n" +
          "3. After that the app updates itself and installs only updates signed by the developer.`n`n" +
          "Already installed? No need to download anything — the app will offer the update itself.`n`n" +
          "## Installing on Linux`n`n" +
          "Run in a terminal (the app is in English, German, Ukrainian or Russian, following the system language):`n`n" + $curl +
          "To check the file is genuine: ``sha256sum game-optimizer-linux.sh`` must print the same line as «SHA256 Linux-скрипта» in the checksums below.`n`n"
    # Немецкий: кавычки только » « — немецкие „ “ PowerShell считает обычными кавычками, и скрипт ломается
    $de = ""
    if ($whatsNewDe.Trim()) {
        $de = "<details>`n<summary><b>Deutsch</b></summary>`n`n" +
              "### Was ist neu in Version $version`n`n" + (Format-Items $whatsNewDe) + "`n`n" +
              "### Installation unter Windows`n`n" +
              "1. Lade **GameOptimizer-Setup.exe** unten unter **Assets** herunter.`n" +
              "2. Starte die Datei und klicke auf »Installieren«. Zeigt Windows »Der Computer wurde durch Windows geschützt«, klicke auf »Weitere Informationen« → »Trotzdem ausführen«: die App hat noch kein kostenpflichtiges Microsoft-Zertifikat.`n" +
              "3. Danach aktualisiert sich die App selbst und installiert nur Updates, die vom Entwickler signiert sind.`n`n" +
              "Schon installiert? Du musst nichts herunterladen — die App bietet das Update selbst an.`n`n" +
              "### Installation unter Linux`n`n" +
              "Im Terminal ausführen (die App ist auf Englisch, Deutsch, Ukrainisch oder Russisch — je nach Systemsprache):`n`n" + $curl +
              "Echtheit prüfen: ``sha256sum game-optimizer-linux.sh`` muss dieselbe Zeile ausgeben wie »SHA256 Linux-скрипта« in den Prüfsummen unten.`n`n" +
              "</details>`n`n"
    }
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
              "Запусти в терміналі (програма англійською, німецькою, українською чи російською — за мовою системи):`n`n" + $curl +
              "Перевірити, що файл справжній: ``sha256sum game-optimizer-linux.sh`` має показати той самий рядок, що «SHA256 Linux-скрипта» в контрольних сумах нижче.`n`n" +
              "</details>`n`n"
    }
    $ru = "<details>`n<summary><b>Русский</b></summary>`n`n" +
          "### Что нового в версии $version`n`n" + (Format-Items $whatsNew) + "`n`n" +
          "### Установка на Windows`n`n" +
          "1. Скачай **GameOptimizer-Setup.exe** ниже, в разделе **Assets**.`n" +
          "2. Запусти его и нажми «Установить». Если Windows покажет «Система Windows защитила ваш компьютер» — нажми «Подробнее» → «Выполнить в любом случае»: у программы пока нет платного сертификата Microsoft.`n" +
          "3. Дальше программа обновляется сама и ставит только обновления, подписанные разработчиком.`n`n" +
          "Программа уже установлена? Скачивать ничего не нужно — она сама предложит обновиться.`n`n" +
          "### Установка на Linux`n`n" +
          "Запусти в терминале (программа на английском, немецком, украинском или русском — по языку системы):`n`n" + $curl +
          "Проверить, что файл настоящий: ``sha256sum game-optimizer-linux.sh`` должна показать ту же строку, что «SHA256 Linux-скрипта» в контрольных суммах ниже.`n`n" +
          "</details>`n`n"
    return $en + $de + $uk + $ru +
           "## Checksums · Prüfsummen · Контрольні суми · Контрольные суммы`n`n" +
           "SHA256: " + $hash + "`n" +
           "SHA256 установщика: " + $shash + "`n" +
           "SHA256 Linux-скрипта: " + $lhash + "`n`n" +
           "Подпись обновления: " + $sig + "`n"
}
