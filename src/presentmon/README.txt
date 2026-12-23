PresentMon 2.6.1 — счётчик FPS (Intel, лицензия MIT)

Файл:        PresentMon-2.6.1-x64.exe
Откуда:      https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.1 (актив PresentMon-2.6.1-x64.exe)
SHA-256:     809C339627136CB618B1C702A330045614D90BED42A9A4C74F0D817D8142845A
             (совпадает с digest релиза на GitHub)
Подпись:     Intel Corporation (Authenticode, подпись действительна)
Лицензия:    LICENSE.txt (MIT); уведомления о сторонних исходниках — THIRD_PARTY.txt

Как используется:
- build.ps1 вшивает эти три файла в программу как ресурсы (PresentMon.exe, PresentMon-LICENSE.txt, PresentMon-THIRD_PARTY.txt).
- Перед запуском программа сверяет SHA-256 вшитого файла с FpsMeter.ExeSha256 (src\Fps.cs) и кладёт PresentMon
  в папку presentmon рядом с программой, только если туда не могут писать все.
- При смене версии PresentMon обновить: этот файл, три файла здесь, ExeSha256 в src\Fps.cs и самопроверку.
