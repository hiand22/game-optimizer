#!/usr/bin/env python3
# Игровой оптимизатор для Linux — окно программы (Python 3 + GTK 4, если есть — libadwaita).
# Само окно работает без прав root: всё, что меняет систему, делает game-optimizer-linux.sh,
# запущенный через pkexec (Linux спросит пароль в своём окне). Сведения и мониторинг — из /proc и /sys.
#
# Запуск: bash game-optimizer-linux.sh (без sudo) или из меню приложений после «Установить программу».
# Для проверки: --selftest (логика, без окна) и --screenshots ПАПКА (снимки всех разделов).

import functools
import os
import re
import sys
import json
import time
import shutil
import threading
import subprocess
import signal
import urllib.request
from collections import deque

R = os.environ.get("GO_ROOT", "")                     # самопроверка: подменённый корень файловой системы
HERE = os.path.dirname(os.path.abspath(__file__))
ENGINE = os.environ.get("GO_ENGINE") or os.path.join(HERE, "game-optimizer-linux.sh")
VERSION = os.environ.get("GO_VERSION", "dev")
REPO = "hiand22/game-optimizer"
APP_ID = "io.github.hiand22.GameOptimizer"
CONF_DIR = os.environ.get("GO_CONFIG_DIR") or os.path.join(os.environ.get("XDG_CONFIG_HOME") or os.path.expanduser("~/.config"), "game-optimizer")
CONF = os.path.join(CONF_DIR, "settings.conf")

# ------------------------------------------------------------------ язык
LANGS = ("ru", "uk", "en", "de")
LANG_NAMES = ("Русский", "Українська", "English", "Deutsch")


def _conf_get(key):
    try:
        with open(CONF, encoding="utf-8") as f:
            for line in f:
                k, _, v = line.strip().partition("=")
                if k == key:
                    return v
    except OSError:
        pass
    return ""


def _conf_set(key, value):
    os.makedirs(CONF_DIR, exist_ok=True)
    lines = []
    try:
        with open(CONF, encoding="utf-8") as f:
            lines = [l.rstrip("\n") for l in f if not l.startswith(key + "=")]
    except OSError:
        pass
    lines.append(key + "=" + value)
    with open(CONF, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")


def detect_lang():
    for v in (os.environ.get("GO_FORCE_LANG", ""), _conf_get("lang"), os.environ.get("GO_LANG", "")):
        if v in LANGS:
            return v
    loc = os.environ.get("LC_ALL") or os.environ.get("LC_MESSAGES") or os.environ.get("LANG") or "en"
    return "uk" if loc.startswith("uk") else "ru" if loc.startswith("ru") else "de" if loc.startswith("de") else "en"


LANG = detect_lang()
IDX = LANGS.index(LANG)

TX = {
    "app": ("Игровой оптимизатор", "Ігровий оптимізатор", "Game Optimizer", "Game Optimizer"),
    "sens_title": ("Все датчики", "Усі датчики", "All sensors", "Alle Sensoren"),
    "sens_open": ("Открыть все датчики", "Відкрити всі датчики", "Open all sensors", "Alle Sensoren öffnen"),
    "sens_open_d": ("Температуры, вентиляторы, напряжения, мощность и частоты по устройствам — с минимумом, максимумом и средним.", "Температури, вентилятори, напруги, потужність і частоти за пристроями — з мінімумом, максимумом і середнім.", "Temperatures, fans, voltages, power and clocks by device — with minimum, maximum and average.", "Temperaturen, Lüfter, Spannungen, Leistung und Takte nach Gerät — mit Minimum, Maximum und Durchschnitt."),
    "sens_col_name": ("Датчик", "Датчик", "Sensor", "Sensor"),
    "sens_col_now": ("Сейчас", "Зараз", "Current", "Aktuell"),
    "sens_col_min": ("Мин.", "Мін.", "Min", "Min"),
    "sens_col_max": ("Макс.", "Макс.", "Max", "Max"),
    "sens_col_avg": ("Среднее", "Середнє", "Average", "Mittel"),
    "sens_reset": ("Сбросить мин. и макс.", "Скинути мін. і макс.", "Reset min and max", "Min und Max zurücksetzen"),
    "sens_foot": ("Минимум, максимум и среднее — с момента открытия окна. Температуры: жёлтым от 85 °C, красным от 95 °C.", "Мінімум, максимум і середнє — з моменту відкриття вікна. Температури: жовтим від 85 °C, червоним від 95 °C.", "Min, max and average since the window opened. Temperatures turn yellow from 85 °C and red from 95 °C.", "Minimum, Maximum und Mittel seit dem Öffnen des Fensters. Temperaturen werden ab 85 °C gelb und ab 95 °C rot."),
    "g_gpu": ("Видеокарта", "Відеокарта", "Graphics card", "Grafikkarte"),
    "g_cpu": ("Процессор", "Процесор", "Processor", "Prozessor"),
    "g_mem": ("Память", "Пам'ять", "Memory", "Arbeitsspeicher"),
    "g_disk": ("Накопители", "Накопичувачі", "Storage", "Laufwerke"),
    "g_net": ("Сеть", "Мережа", "Network", "Netzwerk"),
    "g_bat": ("Батарея", "Батарея", "Battery", "Akku"),
    "g_board": ("Датчики платы", "Датчики плати", "Board sensors", "Platinensensoren"),
    "g_zones": ("Зоны температуры ACPI", "Зони температури ACPI", "ACPI thermal zones", "ACPI-Temperaturzonen"),
    "s_freq_avg": ("Частота, среднее", "Частота, середня", "Clock, average", "Takt, Mittelwert"),
    "s_freq_max": ("Частота, максимум", "Частота, максимум", "Clock, maximum", "Takt, Maximum"),
    "s_cpu_temp": ("Температура процессора", "Температура процесора", "CPU temperature", "CPU-Temperatur"),
    "s_rapl": ("Мощность процессора", "Потужність процесора", "CPU power", "CPU-Leistung"),
    "s_need_root": ("нужны права администратора", "потрібні права адміністратора", "needs admin rights", "Administratorrechte nötig"),
    "s_nodata": ("нет данных", "немає даних", "no data", "keine Daten"),
    "s_mem_avail": ("Доступно", "Доступно", "Available", "Verfügbar"),
    "s_mem_cached": ("Кэш", "Кеш", "Cache", "Cache"),
    "s_mem_total": ("Всего", "Усього", "Total", "Gesamt"),
    "s_mem_buffers": ("Буферы", "Буфери", "Buffers", "Puffer"),
    "s_mem_shared": ("Общая память (shared)", "Спільна пам'ять (shared)", "Shared memory", "Gemeinsamer Speicher"),
    "s_swap_total": ("Подкачка всего", "Підкачка всього", "Swap total", "Swap gesamt"),
    "s_core_load": ("Ядро %d · загрузка", "Ядро %d · завантаження", "Core %d · load", "Kern %d · Auslastung"),
    "s_core_freq": ("Ядро %d · частота", "Ядро %d · частота", "Core %d · clock", "Kern %d · Takt"),
    "s_thread_load": ("Поток %d · загрузка", "Потік %d · завантаження", "Thread %d · load", "Thread %d · Auslastung"),
    "s_thread_freq": ("Поток %d · частота", "Потік %d · частота", "Thread %d · clock", "Thread %d · Takt"),
    "s_busy": ("Занятость", "Зайнятість", "Busy", "Auslastung"),
    "s_bat_charge": ("Заряд", "Заряд", "Charge", "Ladestand"),
    "s_bat_power": ("Мощность батареи", "Потужність батареї", "Battery power", "Akkuleistung"),
    "s_bat_volt": ("Напряжение батареи", "Напруга батареї", "Battery voltage", "Akkuspannung"),
    "s_bat_health": ("Здоровье батареи", "Здоров'я батареї", "Battery health", "Akkugesundheit"),
    "sandbox_t": ("Программа в изолированной среде", "Програма в ізольованому середовищі", "The app runs in a sandbox", "Die App läuft in einer Sandbox"),
    "sandbox_d": ("Программа запущена в %s. Процессы и диск она видит только внутри этой среды, поэтому цифры могут отличаться от всего компьютера. Открой её из обычного меню приложений.", "Програма запущена у %s. Процеси та диск вона бачить лише всередині цього середовища, тому цифри можуть відрізнятися від усього комп'ютера. Відкрий її зі звичайного меню застосунків.", "The app runs inside %s. It sees processes and disk only inside that sandbox, so numbers can differ from the whole computer. Open it from the normal application menu.", "Die App läuft in %s. Prozesse und Datenträger sieht sie nur innerhalb dieser Sandbox, daher können Werte vom ganzen Computer abweichen. Öffne sie über das normale Anwendungsmenü."),
    "container": ("контейнере", "контейнері", "a container", "einem Container"),
    "subtitle": ("Ускорение ПК для игр · Linux", "Прискорення ПК для ігор · Linux", "PC speed-up for games · Linux", "PC-Boost für Spiele · Linux"),
    # разделы
    "p_home": ("Главное", "Головне", "Home", "Start"),
    "p_mon": ("Датчики", "Датчики", "Sensors", "Sensoren"),
    "p_modes": ("Режимы", "Режими", "Modes", "Modi"),
    "p_gpu": ("Видеокарта", "Відеокарта", "GPU", "Grafikkarte"),
    "p_laptop": ("Ноутбук", "Ноутбук", "Laptop", "Laptop"),
    "p_tips": ("Советы", "Поради", "Tips", "Tipps"),
    "p_settings": ("Настройки", "Налаштування", "Settings", "Einstellungen"),
    "p_deck": ("Steam Deck", "Steam Deck", "Steam Deck", "Steam Deck"),
    "deck_os": ("Система: %s", "Система: %s", "System: %s", "System: %s"),
    "deck_apu": ("Процессор и графика (APU): %s", "Процесор і графіка (APU): %s", "CPU and graphics (APU): %s", "Prozessor und Grafik (APU): %s"),
    "bat_health": ("Здоровье батареи: %s%% от новой", "Здоров'я батареї: %s%% від нової", "Battery health: %s%% of new", "Akkuzustand: %s%% vom Neuzustand"),
    "fan_rpm": ("Вентилятор: %s об/мин", "Вентилятор: %s об/хв", "Fan: %s RPM", "Lüfter: %s U/min"),
    "deck_tips_t": ("Советы для Steam Deck", "Поради для Steam Deck", "Steam Deck tips", "Tipps für das Steam Deck"),
    "tipd1": ("Режим игры → кнопка «…» → «Производительность»: ограничение FPS и частоты экрана (40 Гц на LCD, 45 Гц на OLED — заметно дольше от батареи), лимит мощности (TDP) и FSR.",
              "Режим гри → кнопка «…» → «Продуктивність»: обмеження FPS і частоти екрана (40 Гц на LCD, 45 Гц на OLED — помітно довше від батареї), ліміт потужності (TDP) і FSR.",
              "Gaming Mode → «…» button → Performance: frame rate and refresh rate limits (40 Hz on LCD, 45 Hz on OLED — noticeably longer battery life), power limit (TDP) and FSR.",
              "Gaming-Modus → Taste „…“ → Leistung: Begrenzung von Bildrate und Bildwiederholrate (40 Hz bei LCD, 45 Hz bei OLED — spürbar längere Akkulaufzeit), Leistungslimit (TDP) und FSR."),
    "tipd2": ("Режимы этой программы действуют в режиме рабочего стола. В режиме игры мощностью управляет Steam — там её задают в «Производительности».",
              "Режими цієї програми діють у режимі робочого столу. У режимі гри потужністю керує Steam — там її задають у «Продуктивності».",
              "This app's modes work in Desktop Mode. In Gaming Mode Steam controls power — set it under Performance.",
              "Die Modi dieser App wirken im Desktop-Modus. Im Gaming-Modus steuert Steam die Energie — stell sie unter Leistung ein."),
    "tipd3": ("Для изменений нужен пароль администратора: у пользователя deck его по умолчанию нет — задай его в Konsole командой passwd.",
              "Для змін потрібен пароль адміністратора: у користувача deck його за замовчуванням немає — задай його в Konsole командою passwd.",
              "Changes need an admin password: the deck user has none by default — set one in Konsole with passwd.",
              "Änderungen brauchen ein Administratorpasswort: der Benutzer deck hat standardmäßig keins — leg eins in Konsole mit passwd fest."),
    "tipd4": ("Лимит заряда есть и в настройках Steam Deck (раздел «Питание», в новых SteamOS) — если приставка всё время на зарядке, ставь 80 %.",
              "Ліміт заряду є й у налаштуваннях Steam Deck (розділ «Живлення», у нових SteamOS) — якщо приставка весь час на зарядці, став 80 %.",
              "The Steam Deck settings also have a charge limit (Power section, in newer SteamOS) — if the Deck is always plugged in, use 80%.",
              "Die Steam-Deck-Einstellungen haben auch ein Ladelimit (Bereich Energie, in neueren SteamOS-Versionen) — hängt das Deck immer am Netz, nimm 80 %."),
    "tipd5": ("Перед покупкой игры смотри значок совместимости Steam Deck в магазине («Проверено» / «Играбельно») и отзывы на ProtonDB.",
              "Перед купівлею гри дивись значок сумісності Steam Deck у магазині («Перевірено» / «Придатна для гри») і відгуки на ProtonDB.",
              "Before buying a game, check its Steam Deck compatibility badge in the store (Verified / Playable) and ProtonDB reports.",
              "Prüf vor dem Kauf eines Spiels die Steam-Deck-Kompatibilität im Shop (Verifiziert / Spielbar) und die Berichte auf ProtonDB."),
    # главное
    "pc": ("Твой компьютер", "Твій комп'ютер", "Your PC", "Dein PC"),
    "i_model": ("Компьютер", "Комп'ютер", "Computer", "Computer"),
    "i_cpu": ("Процессор", "Процесор", "CPU", "Prozessor"),
    "i_gpu": ("Видеокарта", "Відеокарта", "GPU", "Grafikkarte"),
    "i_ram": ("Память", "Пам'ять", "Memory", "Arbeitsspeicher"),
    "i_disk": ("Накопители", "Накопичувачі", "Storage", "Speicherplatz"),
    "i_os": ("Система", "Система", "System", "System"),
    "i_kernel": ("Ядро", "Ядро", "Kernel", "Kernel"),
    "i_desktop": ("Рабочий стол", "Робочий стіл", "Desktop", "Desktop"),
    "i_up": ("Время работы", "Час роботи", "Uptime", "Laufzeit"),
    "t_cpu": ("Процессор", "Процесор", "CPU", "Prozessor"),
    "t_gpu": ("Видеокарта", "Відеокарта", "GPU", "Grafikkarte"),
    "t_ram": ("Память", "Пам'ять", "Memory", "Arbeitsspeicher"),
    "t_disk": ("Диск", "Диск", "Drive", "Laufwerk"),
    "t_net": ("Интернет", "Інтернет", "Internet", "Internet"),
    "t_procs": ("Процессы", "Процеси", "Processes", "Prozesse"),
    "t_svcs": ("Службы", "Служби", "Services", "Dienste"),
    "t_bat": ("Батарея", "Батарея", "Battery", "Akku"),
    "running": ("работают", "працюють", "running", "aktiv"),
    "since_boot": ("с включения", "з увімкнення", "since boot", "seit dem Start"),
    "quick": ("Быстрые действия", "Швидкі дії", "Quick actions", "Schnellaktionen"),
    "quick_d": ("Linux спросит пароль — это нужно, чтобы менять настройки системы. Всё возвращает кнопка «Вернуть как было». После перезагрузки остаются только профиль питания и лимит заряда.",
                "Linux попросить пароль — це потрібно, щоб змінювати налаштування системи. Усе повертає кнопка «Повернути як було». Після перезавантаження лишаються тільки профіль живлення й ліміт заряду.",
                "Linux will ask for your password — it's needed to change system settings. «Restore» undoes everything. After a reboot only the power profile and the charge limit stay.",
                "Linux fragt nach deinem Passwort — es wird gebraucht, um Systemeinstellungen zu ändern. „Wiederherstellen“ macht alles rückgängig. Nach einem Neustart bleiben nur Energieprofil und Ladelimit."),
    "b_game": ("Игровой режим", "Ігровий режим", "Gaming mode", "Spielmodus"),
    "b_quiet": ("Тихий режим", "Тихий режим", "Quiet mode", "Leiser Modus"),
    "b_restore": ("Вернуть как было", "Повернути як було", "Restore", "Wiederherstellen"),
    "now": ("Сейчас: %s", "Зараз: %s", "Now: %s", "Jetzt: %s"),
    "changed": ("программа меняла настройки", "програма змінювала налаштування", "the app changed settings", "die App hat Einstellungen geändert"),
    "maybe_changed": ("менялись ли настройки, видно только с паролем — «Вернуть как было» проверит", "чи змінювалися налаштування, видно лише з паролем — «Повернути як було» перевірить",
                      "only the password can tell whether settings were changed — «Restore» checks", "ob Einstellungen geändert wurden, zeigt sich nur mit Passwort — „Wiederherstellen“ prüft es"),
    "nothing_changed": ("настройки как были", "налаштування як були", "settings as they were", "Einstellungen wie vorher"),
    # мониторинг
    "load": ("Загрузка", "Навантаження", "Load", "Auslastung"),
    "freq": ("Частота", "Частота", "Clock", "Takt"),
    "freq_top": ("Частота (самое быстрое ядро)", "Частота (найшвидше ядро)", "Clock (fastest core)", "Takt (schnellster Kern)"),
    "temp": ("Температура", "Температура", "Temperature", "Temperatur"),
    "threads": ("Потоков", "Потоків", "Threads", "Threads"),
    "power": ("Мощность", "Потужність", "Power", "Leistung"),
    "vram": ("Видеопамять", "Відеопам'ять", "VRAM", "Videospeicher"),
    "fan": ("Вентилятор", "Вентилятор", "Fan", "Lüfter"),
    "used": ("Занято", "Зайнято", "Used", "Belegt"),
    "free": ("Свободно", "Вільно", "Free", "Frei"),
    "swap": ("Подкачка", "Підкачка", "Swap", "Swap"),
    "read": ("Чтение", "Читання", "Read", "Lesen"),
    "write": ("Запись", "Запис", "Write", "Schreiben"),
    "down": ("Приём", "Прийом", "Download", "Empfangen"),
    "up": ("Отдача", "Віддача", "Upload", "Senden"),
    "mem_disk_net": ("Память, диск и сеть", "Пам'ять, диск і мережа", "Memory, disk and network", "Arbeitsspeicher, Laufwerk und Netzwerk"),
    "top": ("Кто нагружает компьютер", "Хто навантажує комп'ютер", "What's loading the PC", "Was den PC belastet"),
    "top_d": ("Процессы с самой большой загрузкой процессора за последние 2 секунды.",
              "Процеси з найбільшим навантаженням процесора за останні 2 секунди.",
              "Processes with the highest CPU load over the last 2 seconds.",
              "Prozesse mit der höchsten CPU-Last in den letzten 2 Sekunden."),
    "col_name": ("Программа", "Програма", "Program", "Programm"),
    "col_cpu": ("Процессор", "Процесор", "CPU", "CPU"),
    "col_ram": ("Память", "Пам'ять", "Memory", "Arbeitsspeicher"),
    "graph_min": ("за минуту", "за хвилину", "last minute", "letzte Minute"),
    "cores_title": ("Ядра процессора", "Ядра процесора", "CPU cores", "CPU-Kerne"),
    "cores_desc": ("Загрузка каждого ядра за последнюю минуту. Красным — выше 80 %.", "Навантаження кожного ядра за останню хвилину. Червоним — вище 80 %.",
                   "Load of each core over the last minute. Red above 80 %.", "Last jedes Kerns in der letzten Minute. Rot über 80 %."),
    "threads_title": ("Потоки процессора", "Потоки процесора", "CPU threads", "CPU-Threads"),
    "threads_desc": ("Загрузка каждого потока за последнюю минуту. Красным — выше 80 %.", "Навантаження кожного потоку за останню хвилину. Червоним — вище 80 %.",
                     "Load of each thread over the last minute. Red above 80 %.", "Last jedes Threads in der letzten Minute. Rot über 80 %."),
    "core": ("Ядро", "Ядро", "Core", "Kern"),
    "thread": ("Поток", "Потік", "Thread", "Thread"),
    "minmaxavg": ("мин · макс · сред.", "мін · макс · сер.", "min · max · avg", "min · max · Ø"),
    "p_system": ("Система", "Система", "System", "System"),
    "cl_t": ("Очистка для работы и игр", "Очищення для роботи і ігор", "Cleanup for work and games", "Aufräumen für Arbeit und Spiele"),
    "cl_d": ("Освободить место и память: миниатюры можно удалить без риска, закроются только программы, которые отметишь ты.",
             "Звільнити місце й пам'ять: мініатюри можна видалити без ризику, закриються лише програми, які позначиш ти.",
             "Free space and memory: thumbnails are safe to delete, and only the programs you tick are closed.",
             "Speicherplatz und Arbeitsspeicher freigeben: Miniaturansichten lassen sich gefahrlos löschen, beendet wird nur, was du markierst."),
    "cl_btn": ("Открыть очистку…", "Відкрити очищення…", "Open cleanup…", "Aufräumen öffnen…"),
    "cl_title": ("Очистка", "Очищення", "Cleanup", "Aufräumen"),
    "cl_thumbs": ("Миниатюры картинок: %s файлов, %s. Их можно удалить — система создаст их заново.",
                  "Мініатюри зображень: %s файлів, %s. Їх можна видалити — система створить їх знову.",
                  "Image thumbnails: %s files, %s. Safe to delete — the system recreates them.",
                  "Bildminiaturen: %s Dateien, %s. Lässt sich löschen — das System erstellt sie neu."),
    "cl_do_thumbs": ("Удалить миниатюры", "Видалити мініатюри", "Delete thumbnails", "Miniaturansichten löschen"),
    "cl_apps": ("Программы, которые можно закрыть (отметь нужные)", "Програми, які можна закрити (познач потрібні)",
                "Programs you can close (tick the ones to close)", "Programme, die du schließen kannst (markiere sie)"),
    "cl_warn": ("Закроются только отмеченные. Несохранённые данные в них пропадут. Рабочий стол, службы, терминал, Steam и запущенные из него игры не предлагаются.",
                "Закриються лише позначені. Незбережені дані в них зникнуть. Робочий стіл, служби, термінал, Steam і запущені з нього ігри не пропонуються.",
                "Only ticked programs close. Unsaved data in them will be lost. The desktop, services, the terminal, Steam and games started from it are not offered.",
                "Nur die markierten Programme werden beendet. Nicht gespeicherte Daten darin gehen verloren. Desktop, Dienste, Terminal, Steam und daraus gestartete Spiele werden nicht angeboten."),
    "cl_none": ("Тяжёлых программ пользователя сейчас не видно.", "Важких програм користувача зараз не видно.",
                "No heavy user programs are running now.", "Gerade laufen keine großen Benutzerprogramme."),
    "cl_close_sel": ("Закрыть отмеченные", "Закрити позначені", "Close the ticked ones", "Markierte schließen"),
    "cl_nothing": ("Ничего не отмечено.", "Нічого не позначено.", "Nothing is ticked.", "Nichts markiert."),
    "cl_done_thumbs": ("Удалено миниатюр: %s, освобождено %s.", "Видалено мініатюр: %s, звільнено %s.",
                       "Thumbnails deleted: %s, freed %s.", "Miniaturansichten gelöscht: %s, %s frei."),
    "cl_closing": ("Закрываю…", "Закриваю…", "Closing…", "Wird beendet…"),
    "cl_done_close": ("Закрыто программ: %s.", "Закрито програм: %s.", "Programs closed: %s.", "Programme beendet: %s."),
    "cl_left": ("Ещё открыты: %s. Возможно, спрашивают про несохранённое — загляни в их окна.",
                "Ще відкриті: %s. Можливо, питають про незбережене — заглянь у їхні вікна.",
                "Still open: %s. They may be asking about unsaved work — check their windows.",
                "Noch offen: %s. Vielleicht fragen sie nach nicht gespeicherten Daten — sieh in ihre Fenster."),
    "sf_t": ("Состояние системы", "Стан системи", "System status", "Systemzustand"),
    "sf_d": ("Только чтение: программа ничего не меняет. Здесь видно, что стоит проверить.",
             "Лише читання: програма нічого не змінює. Тут видно, що варто перевірити.",
             "Read-only: nothing is changed. Shows what is worth checking.",
             "Nur Lesezugriff: Es wird nichts geändert. Hier siehst du, was sich zu prüfen lohnt."),
    "sf_ram": ("Память: занято %s из %s, свободно %s", "Пам'ять: зайнято %s з %s, вільно %s",
               "Memory: %s used of %s, %s free", "Arbeitsspeicher: %s belegt von %s, %s frei"),
    "sf_swap": ("Подкачка: занято %s из %s", "Підкачка: зайнято %s з %s", "Swap: %s used of %s", "Auslagerung: %s belegt von %s"),
    "sf_swap_none": ("Подкачки нет", "Підкачки немає", "No swap", "Keine Auslagerung"),
    "sf_disk": ("Системный диск: свободно %s из %s", "Системний диск: вільно %s з %s", "System drive: %s free of %s", "Systemlaufwerk: %s frei von %s"),
    "sf_home": ("Диск с домашней папкой: свободно %s из %s", "Диск з домашньою папкою: вільно %s з %s", "Drive with your home folder: %s free of %s", "Laufwerk mit deinem Benutzerordner: %s frei von %s"),
    "sf_journal": ("Журнал системы занимает %s", "Системний журнал займає %s", "System journal takes %s", "Systemprotokoll belegt %s"),
    "sf_failed_n": ("Упавших служб: %s", "Збійних служб: %s", "Failed services: %s", "Fehlgeschlagene Dienste: %s"),
    "sf_failed_none": ("Упавших служб нет", "Збійних служб немає", "No failed services", "Keine fehlgeschlagenen Dienste"),
    "sf_nosystemd": ("Службы systemd недоступны — проверка служб пропущена", "Служби systemd недоступні — перевірку пропущено",
                     "systemd services unavailable — service check skipped", "systemd-Dienste nicht verfügbar – Dienstprüfung übersprungen"),
    "sf_trim_on": ("TRIM для SSD включён", "TRIM для SSD увімкнено", "SSD TRIM is on", "SSD-TRIM ist aktiv"),
    "sf_trim_off": ("TRIM для SSD выключен — диск может со временем работать медленнее",
                    "TRIM для SSD вимкнено — диск може з часом працювати повільніше",
                    "SSD TRIM is off — the drive may slow down over time",
                    "SSD-TRIM ist aus – die SSD kann mit der Zeit langsamer werden"),
    "sf_trim_none": ("TRIM: таймер fstrim не найден", "TRIM: таймер fstrim не знайдено", "TRIM: fstrim timer not found", "TRIM: fstrim-Timer nicht gefunden"),
    "sf_refresh": ("Обновить", "Оновити", "Refresh", "Aktualisieren"),
    "sf_trim_btn": ("Уменьшить журнал до 200 МБ…", "Зменшити журнал до 200 МБ…", "Shrink journal to 200 MB…", "Protokoll auf 200 MB verkleinern…"),
    "sf_trim_q": ("Уменьшить журнал системы?", "Зменшити системний журнал?", "Shrink the system journal?", "Systemprotokoll verkleinern?"),
    "sf_trim_detail": ("Старые записи журнала будут удалены насовсем, новые останутся. На игры и программы это не влияет.",
                       "Старі записи журналу буде видалено назавжди, нові залишаться. На ігри й програми це не впливає.",
                       "Old journal entries will be deleted permanently; new ones stay. This does not affect games or programs.",
                       "Alte Protokolleinträge werden dauerhaft gelöscht, neue bleiben. Spiele und Programme sind nicht betroffen."),
    "sf_trim_go": ("Уменьшить", "Зменшити", "Shrink", "Verkleinern"),
    "sys_t": ("Подкачка (swap)", "Підкачка (swap)", "Swap", "Auslagerung (Swap)"),
    "sys_zram": ("Подкачка здесь лежит в сжатой памяти (zram), а она быстрее диска. Для неё число не уменьшают, поэтому кнопок нет. Сейчас: %s",
                 "Підкачка тут лежить у стиснутій пам'яті (zram), а вона швидша за диск. Для неї число не зменшують, тому кнопок немає. Зараз: %s",
                 "Swap here is compressed memory (zram), which is faster than a drive. The number is not lowered for it, so there are no buttons. Now: %s",
                 "Die Auslagerung liegt hier im komprimierten Arbeitsspeicher (zram), der schneller ist als ein Laufwerk. Dafür senkt man die Zahl nicht, deshalb gibt es keine Knöpfe. Jetzt: %s"),
    "sys_noswap": ("Подкачки нет, поэтому это число ни на что не влияет. Сейчас: %s", "Підкачки немає, тому це число ні на що не впливає. Зараз: %s",
                   "There is no swap, so this number changes nothing. Now: %s", "Es gibt keine Auslagerung, daher ändert diese Zahl nichts. Jetzt: %s"),
    "sys_d": ("Подкачка (swap) — насколько система уходит из памяти в подкачку. Меняется до перезагрузки, откатывается кнопкой «Вернуть как было» на странице «Режимы».",
              "Підкачка (swap) — наскільки система йде з пам'яті в підкачку. Змінюється до перезавантаження, відкочується кнопкою «Повернути як було» на сторінці «Режими».",
              "Swap — how eagerly the system moves memory into swap. Changes last until reboot and can be undone with «Restore» on the «Modes» page.",
              "Auslagerung (Swap) — wie schnell das System in den Auslagerungsspeicher wechselt. Gilt bis zum Neustart und lässt sich auf der Seite „Modi“ mit „Wiederherstellen“ rückgängig machen."),
    "sys_work": ("Для работы (60)", "Для роботи (60)", "For work (60)", "Für Arbeit (60)"),
    "sys_games": ("Для игр (10)", "Для ігор (10)", "For games (10)", "Für Spiele (10)"),
    "sys_state": ("Подкачка сейчас: %s", "Підкачка зараз: %s", "Swap right now: %s", "Auslagerung jetzt: %s"),
    "sys_deck_t": ("Steam Deck", "Steam Deck", "Steam Deck", "Steam Deck"),
    "sys_deck_d": ("На SteamOS системные файлы только для чтения, поэтому программа меняет только то, что действует до перезагрузки. Обновление SteamOS может сбросить такие изменения — тогда их нужно повторить.",
                   "На SteamOS системні файли лише для читання, тож програма змінює лише те, що діє до перезавантаження. Оновлення SteamOS може скинути такі зміни — тоді їх треба повторити.",
                   "On SteamOS system files are read-only, so the app only changes what lasts until reboot. A SteamOS update may reset these changes — then repeat them.",
                   "Auf SteamOS sind Systemdateien schreibgeschützt, daher ändert das Programm nur, was bis zum Neustart gilt. Ein SteamOS-Update kann das zurücksetzen — dann wiederholen."),
    "cancel_b": ("Отмена", "Скасувати", "Cancel", "Abbrechen"),
    "log_start": ("Писать в файл", "Писати у файл", "Write to file", "In Datei schreiben"),
    "log_stop": ("Остановить запись", "Зупинити запис", "Stop recording", "Aufnahme beenden"),
    "log_writing": ("Пишу в файл: %s", "Пишу у файл: %s", "Writing to: %s", "Schreibe in: %s"),
    "log_saved": ("Записано: %s", "Записано: %s", "Saved: %s", "Gespeichert: %s"),
    "log_error": ("Не получилось записать: %s", "Не вдалося записати: %s", "Couldn't write: %s", "Schreiben fehlgeschlagen: %s"),
    "no_gpu_data": ("нет данных", "немає даних", "no data", "keine Daten"),
    "gpu_sleep": ("спит — бережёт батарею", "спить — береже батарею", "asleep — saving battery", "schläft — spart Akku"),
    # режимы
    "game_t": ("Игровой режим — максимум производительности", "Ігровий режим — максимум продуктивності", "Gaming mode — maximum performance", "Spielmodus — maximale Leistung"),
    "game_d": ("Профиль питания «производительность», процессор без экономии частоты, CPU Boost включён, видеокарта — на максимальную мощность. "
               "Для игр через Proton: vm.max_map_count как в SteamOS и без split lock mitigation.",
               "Профіль живлення «продуктивність», процесор без економії частоти, CPU Boost увімкнено, відеокарта — на максимальну потужність. "
               "Для ігор через Proton: vm.max_map_count як у SteamOS і без split lock mitigation.",
               "«Performance» power profile, no CPU clock saving, CPU Boost on, the GPU at maximum power. "
               "For Proton games: vm.max_map_count like SteamOS and no split lock mitigation.",
               "Energieprofil „Leistung“, kein Takt-Sparen beim Prozessor, CPU-Boost an, die Grafikkarte mit maximaler Leistung. Für Proton-Spiele: vm.max_map_count wie bei SteamOS und kein Split-Lock-Schutz."),
    "quiet_t": ("Тихий режим — тише и холоднее", "Тихий режим — тихіше й холодніше", "Quiet mode — quieter and cooler", "Leiser Modus — leiser und kühler"),
    "quiet_d": ("Профиль питания «экономия», CPU Boost выключен, видеокарта — 80 % заводской мощности. Для работы, фильмов и игр попроще — вентиляторы почти не слышно.",
                "Профіль живлення «економія», CPU Boost вимкнено, відеокарта — 80 % заводської потужності. Для роботи, фільмів і простіших ігор — вентилятори майже не чути.",
                "«Power saver» profile, CPU Boost off, the GPU at 80% of its default power. For work, films and lighter games — fans are barely audible.",
                "Profil „Energiesparen“, CPU-Boost aus, die Grafikkarte mit 80 % ihrer Standardleistung. Für Arbeit, Filme und leichtere Spiele — die Lüfter sind kaum zu hören."),
    "restore_t": ("Вернуть как было", "Повернути як було", "Restore", "Wiederherstellen"),
    "restore_d": ("Всё, что меняла программа, — как было до неё. Большая часть возвращается и сама — после перезагрузки.",
                  "Усе, що змінювала програма, — як було до неї. Більша частина повертається й сама — після перезавантаження.",
                  "Everything the app changed goes back to how it was. Most of it also goes back by itself after a reboot.",
                  "Alles, was die App geändert hat, wird wieder wie vorher. Das meiste geht auch nach einem Neustart von selbst zurück."),
    "state_t": ("Что сейчас включено", "Що зараз увімкнено", "What's on now", "Was gerade an ist"),
    "s_profile": ("Профиль питания", "Профіль живлення", "Power profile", "Energieprofil"),
    "s_gov": ("Режим частоты процессора", "Режим частоти процесора", "CPU governor", "CPU-Governor"),
    "s_boost": ("CPU Boost", "CPU Boost", "CPU Boost", "CPU-Boost"),
    "s_gpu": ("Мощность видеокарты", "Потужність відеокарти", "GPU power limit", "Leistungslimit der Grafikkarte"),
    "s_maxmap": ("vm.max_map_count", "vm.max_map_count", "vm.max_map_count", "vm.max_map_count"),
    "s_split": ("Split lock mitigation", "Split lock mitigation", "Split lock mitigation", "Split-Lock-Schutz"),
    "on": ("вкл", "увімк", "on", "an"),
    "off": ("выкл", "вимк", "off", "aus"),
    "none": ("—", "—", "—", "—"),
    "gm_t": ("GameMode и MangoHud", "GameMode і MangoHud", "GameMode and MangoHud", "GameMode und MangoHud"),
    "gm_on": ("GameMode установлен. В Steam: свойства игры → параметры запуска: gamemoderun %command%",
              "GameMode встановлено. У Steam: властивості гри → параметри запуску: gamemoderun %command%",
              "GameMode is installed. In Steam: game properties → launch options: gamemoderun %command%",
              "GameMode ist installiert. In Steam: Eigenschaften des Spiels → Startoptionen: gamemoderun %command%"),
    "gm_off": ("GameMode не установлен — он поднимает частоты на время игры. Установить: %s",
               "GameMode не встановлено — він піднімає частоти на час гри. Встановити: %s",
               "GameMode isn't installed — it raises clocks while you play. Install: %s",
               "GameMode ist nicht installiert — es erhöht den Takt, während du spielst. Installieren: %s"),
    "mh_on": ("MangoHud установлен: mangohud %command% — FPS и температуры прямо в игре.",
              "MangoHud встановлено: mangohud %command% — FPS і температури просто в грі.",
              "MangoHud is installed: mangohud %command% — FPS and temperatures right in the game.",
              "MangoHud ist installiert: mangohud %command% — FPS und Temperaturen direkt im Spiel."),
    "mh_off": ("MangoHud показывает FPS и температуры в игре. Установить: %s",
               "MangoHud показує FPS і температури в грі. Встановити: %s",
               "MangoHud shows FPS and temperatures in games. Install: %s",
               "MangoHud zeigt FPS und Temperaturen in Spielen. Installieren: %s"),
    # видеокарта
    "gpu_t": ("Мощность видеокарты", "Потужність відеокарти", "GPU power limit", "Leistungslimit der Grafikkarte"),
    "gpu_d": ("Меньше мощность — тише и холоднее, но меньше FPS. Больше — наоборот. Действует до перезагрузки.",
              "Менша потужність — тихіше й холодніше, але менше FPS. Більша — навпаки. Діє до перезавантаження.",
              "Lower power — quieter and cooler but fewer FPS. Higher — the opposite. Lasts until reboot.",
              "Weniger Leistung — leiser und kühler, aber weniger FPS. Mehr — umgekehrt. Gilt bis zum Neustart."),
    "gpu_now": ("Сейчас %s Вт · заводская %s Вт · можно %s–%s Вт", "Зараз %s Вт · заводська %s Вт · можна %s–%s Вт", "Now %s W · default %s W · allowed %s–%s W", "Jetzt %s W · Standard %s W · erlaubt %s–%s W"),
    "apply": ("Применить", "Застосувати", "Apply", "Anwenden"),
    "default": ("Заводская", "Заводська", "Default", "Standard"),
    "gpu_cant": ("Мощность этой видеокарты менять нельзя — драйвер не даёт (на ноутбуках так бывает).",
                 "Потужність цієї відеокарти змінювати не можна — драйвер не дозволяє (на ноутбуках так буває).",
                 "This GPU's power limit can't be changed — the driver doesn't allow it (common on laptops).",
                 "Das Leistungslimit dieser Grafikkarte lässt sich nicht ändern — der Treiber erlaubt es nicht (bei Laptops häufig)."),
    "gpu_none": ("Видеокарта NVIDIA или AMD не найдена (или не установлен её драйвер).",
                 "Відеокарту NVIDIA або AMD не знайдено (або не встановлено її драйвер).",
                 "No NVIDIA or AMD GPU found (or its driver isn't installed).",
                 "Keine NVIDIA- oder AMD-Grafikkarte gefunden (oder ihr Treiber ist nicht installiert)."),
    "gpu_other": ("Мощность этой видеокарты Linux менять не даёт (так у Intel и встроенной графики). Датчики и советы работают.",
                  "Потужність цієї відеокарти Linux змінювати не дає (так в Intel і вбудованої графіки). Датчики і поради працюють.",
                  "Linux doesn't allow changing this GPU's power (Intel and integrated graphics). Sensors and tips still work.",
                  "Linux erlaubt nicht, die Leistung dieser Grafikkarte zu ändern (Intel und integrierte Grafik). Sensoren und Tipps funktionieren trotzdem."),
    "gpu_sleep_d": ("Видеокарта спит, чтобы беречь батарею. Она проснётся, когда понадобится игре, — тогда можно будет менять и мощность.",
                    "Відеокарта спить, щоб берегти батарею. Вона прокинеться, коли знадобиться грі, — тоді можна буде змінювати й потужність.",
                    "The graphics card is asleep to save battery. It wakes when a game needs it; power settings are available then.",
                    "Die Grafikkarte schläft, um Akku zu sparen. Sie wacht auf, wenn ein Spiel sie braucht; dann sind die Leistungseinstellungen verfügbar."),
    "gpu_nodrv": ("Видеокарта NVIDIA есть, но её драйвер не отвечает. После обновления драйвера помогает перезагрузка. Если драйвера нет — поставь его, как написано ниже.",
                  "Відеокарта NVIDIA є, але її драйвер не відповідає. Після оновлення драйвера допомагає перезавантаження. Якщо драйвера немає — встанови його, як написано нижче.",
                  "There is an NVIDIA card, but its driver isn't responding. After a driver update a reboot helps. If the driver isn't installed, install it as described below.",
                  "Eine NVIDIA-Karte ist vorhanden, aber ihr Treiber antwortet nicht. Nach einem Treiber-Update hilft ein Neustart. Fehlt der Treiber, installiere ihn wie unten beschrieben."),
    "drv_t": ("Драйвер", "Драйвер", "Driver", "Treiber"),
    "drv_nv": ("NVIDIA: ставь драйвер из репозитория дистрибутива (Ubuntu — «Дополнительные драйверы»), а не с сайта.",
               "NVIDIA: став драйвер із репозиторію дистрибутива (Ubuntu — «Додаткові драйвери»), а не з сайту.",
               "NVIDIA: install the driver from your distro's repository (Ubuntu — «Additional Drivers»), not from the website.",
               "NVIDIA: installiere den Treiber aus den Paketquellen deiner Distribution (Ubuntu — „Zusätzliche Treiber“), nicht von der Website."),
    "drv_amd": ("AMD: драйвер amdgpu уже в ядре Linux, для игр нужен свежий Mesa — обновляй систему.",
                "AMD: драйвер amdgpu вже в ядрі Linux, для ігор потрібен свіжий Mesa — оновлюй систему.",
                "AMD: the amdgpu driver is already in the Linux kernel; games need a recent Mesa — keep the system updated.",
                "AMD: der Treiber amdgpu ist schon im Linux-Kernel; Spiele brauchen ein aktuelles Mesa — halte das System aktuell."),
    # ноутбук
    "bat_t": ("Батарея", "Батарея", "Battery", "Akku"),
    "bat_line": ("%s%% · %s", "%s%% · %s", "%s%% · %s", "%s%% · %s"),
    "st_Charging": ("заряжается", "заряджається", "charging", "lädt"),
    "st_Discharging": ("от батареи", "від батареї", "on battery", "im Akkubetrieb"),
    "st_Full": ("заряжена", "заряджена", "full", "voll"),
    "st_Not charging": ("не заряжается", "не заряджається", "not charging", "lädt nicht"),
    "draw": ("Потребление: %s Вт", "Споживання: %s Вт", "Power draw: %s W", "Leistungsaufnahme: %s W"),
    "lim_t": ("Лимит заряда", "Ліміт заряду", "Charge limit", "Ladelimit"),
    "lim_d": ("Батарея живёт дольше, если не держать её всё время на 100 %. Для ноутбука, который почти всегда от сети, — 80 % или 60 %.",
              "Батарея живе довше, якщо не тримати її весь час на 100 %. Для ноутбука, що майже завжди від мережі, — 80 % або 60 %.",
              "The battery lasts longer if it isn't kept at 100% all the time. For a laptop that's almost always plugged in — 80% or 60%.",
              "Der Akku hält länger, wenn er nicht ständig auf 100 % gehalten wird. Für einen Laptop, der fast immer am Netz hängt — 80 % oder 60 %."),
    "lim_now": ("Сейчас: заряд до %s%%", "Зараз: заряд до %s%%", "Now: charge up to %s%%", "Jetzt: Laden bis %s%%"),
    "cm_t": ("Сбережение батареи Lenovo", "Збереження батареї Lenovo", "Lenovo battery conservation", "Lenovo-Akkuschonung"),
    "cm_d": ("Ноутбук перестаёт заряжаться примерно на 60–80 % (точно решает сам ноутбук).",
             "Ноутбук перестає заряджатися приблизно на 60–80 % (точно вирішує сам ноутбук).",
             "The laptop stops charging at about 60–80% (the laptop decides exactly).",
             "Der Laptop hört bei etwa 60–80 % auf zu laden (genau entscheidet der Laptop)."),
    "lim_none": ("Ядро Linux не умеет ограничивать заряд на этом ноутбуке — это настраивается в BIOS или фирменной программе.",
                 "Ядро Linux не вміє обмежувати заряд на цьому ноутбуці — це налаштовується в BIOS або фірмовій програмі.",
                 "The Linux kernel can't limit charging on this laptop — set it in BIOS or the vendor app.",
                 "Der Linux-Kernel kann das Laden auf diesem Laptop nicht begrenzen — stell es im BIOS oder in der Hersteller-App ein."),
    "lap_tip": ("Играй от сети: от батареи видеокарта и процессор работают заметно медленнее.",
                "Грай від мережі: від батареї відеокарта й процесор працюють помітно повільніше.",
                "Play plugged in: on battery the GPU and CPU run noticeably slower.",
                "Spiel am Netz: im Akkubetrieb laufen Grafikkarte und Prozessor spürbar langsamer."),
    # советы
    "tips_t": ("Советы для игр на Linux", "Поради для ігор на Linux", "Tips for gaming on Linux", "Tipps zum Spielen unter Linux"),
    "tip1": ("Steam → Настройки → Совместимость → включи Proton: так запускаются игры для Windows.",
             "Steam → Налаштування → Сумісність → увімкни Proton: так запускаються ігри для Windows.",
             "Steam → Settings → Compatibility → enable Proton: that's how Windows games run.",
             "Steam → Einstellungen → Kompatibilität → Proton einschalten: so laufen Windows-Spiele."),
    "tip2": ("GameMode поднимает частоты на время игры. В Steam: параметры запуска → gamemoderun %command%",
             "GameMode піднімає частоти на час гри. У Steam: параметри запуску → gamemoderun %command%",
             "GameMode raises clocks while you play. In Steam: launch options → gamemoderun %command%",
             "GameMode erhöht den Takt, während du spielst. In Steam: Startoptionen → gamemoderun %command%"),
    "tip3": ("MangoHud показывает FPS и температуры в игре: mangohud %command%",
             "MangoHud показує FPS і температури в грі: mangohud %command%",
             "MangoHud shows FPS and temperatures in games: mangohud %command%",
             "MangoHud zeigt FPS und Temperaturen in Spielen: mangohud %command%"),
    "tip4": ("ProtonDB (protondb.com) — как идёт игра на Linux и какие параметры запуска ей помогают.",
             "ProtonDB (protondb.com) — як іде гра на Linux і які параметри запуску їй допомагають.",
             "ProtonDB (protondb.com) — how a game runs on Linux and which launch options help.",
             "ProtonDB (protondb.com) — wie ein Spiel unter Linux läuft und welche Startoptionen helfen."),
    "tip5": ("Игры с античитом (часть онлайн-шутеров) на Linux могут не запускаться — проверь на areweanticheatyet.com.",
             "Ігри з античитом (частина онлайн-шутерів) на Linux можуть не запускатися — перевір на areweanticheatyet.com.",
             "Games with anti-cheat (some online shooters) may not start on Linux — check areweanticheatyet.com.",
             "Spiele mit Anti-Cheat (manche Online-Shooter) starten unter Linux eventuell nicht — prüf areweanticheatyet.com."),
    "tip6": ("Настройки этой программы действуют до перезагрузки — после неё всё возвращается само (кроме профиля питания и лимита заряда).",
             "Налаштування цієї програми діють до перезавантаження — після нього все повертається саме (крім профілю живлення й ліміту заряду).",
             "This app's settings last until reboot — then everything goes back by itself (except the power profile and charge limit).",
             "Die Einstellungen dieser App gelten bis zum Neustart — danach ist alles von selbst wieder wie vorher (außer Energieprofil und Ladelimit)."),
    # настройки
    "lang_t": ("Язык", "Мова", "Language", "Sprache"),
    "lang_d": ("После выбора окно откроется заново.", "Після вибору вікно відкриється заново.", "The window reopens after you choose.", "Nach der Auswahl öffnet sich das Fenster neu."),
    "inst_t": ("Установка", "Встановлення", "Installation", "Installation"),
    "inst_d": ("Значок «Игровой оптимизатор» в меню приложений и команда game-optimizer в терминале. Ставится в твою папку — пароль не нужен (на Steam Deck — только так).",
               "Значок «Ігровий оптимізатор» у меню застосунків і команда game-optimizer у терміналі. Ставиться у твою папку — пароль не потрібен (на Steam Deck — лише так).",
               "A «Game Optimizer» icon in the app menu and a game-optimizer command in the terminal. Installs into your home folder — no password needed (the only way on Steam Deck).",
               "Ein Symbol „Game Optimizer“ im App-Menü und der Befehl game-optimizer im Terminal. Wird in deinen Home-Ordner installiert — kein Passwort nötig (auf dem Steam Deck der einzige Weg)."),
    "inst_b": ("Установить", "Встановити", "Install", "Installieren"),
    "uninst_b": ("Удалить программу", "Видалити програму", "Uninstall", "Deinstallieren"),
    "inst_old": ("Установлена версия %s, а открыта %s. Нажми «Обновить» — и в меню приложений будет новая.", "Встановлено версію %s, а відкрито %s. Натисни «Оновити» — і в меню застосунків буде нова.",
                 "Version %s is installed, but %s is open. Press «Update» to put the new one in the app menu.", "Installiert ist Version %s, geöffnet ist %s. Drück „Aktualisieren“, dann ist im App-Menü die neue."),
    "inst_newer": ("Установлена версия %s — она новее открытой (%s). Запускай программу из меню приложений.", "Встановлено версію %s — вона новіша за відкриту (%s). Запускай програму з меню застосунків.",
                   "Version %s is installed — it's newer than the open one (%s). Start the app from the app menu.", "Installiert ist Version %s — sie ist neuer als die geöffnete (%s). Starte die App aus dem App-Menü."),
    "inst_upd": ("Обновить", "Оновити", "Update", "Aktualisieren"),
    "inst_yes": ("Программа установлена.", "Програму встановлено.", "The app is installed.", "Die App ist installiert."),
    "uninst_q": ("Удалить «Игровой оптимизатор»? Перед удалением он вернёт настройки, которые менял.",
                 "Видалити «Ігровий оптимізатор»? Перед видаленням він поверне налаштування, які змінював.",
                 "Uninstall Game Optimizer? It restores the settings it changed first.",
                 "Game Optimizer deinstallieren? Vorher stellt die App die geänderten Einstellungen wieder her."),
    "upd_t": ("Обновления", "Оновлення", "Updates", "Updates"),
    "upd_d": ("Версия %s. Новые версии выходят на GitHub.", "Версія %s. Нові версії виходять на GitHub.", "Version %s. New versions are published on GitHub.", "Version %s. Neue Versionen erscheinen auf GitHub."),
    "upd_b": ("Проверить обновления", "Перевірити оновлення", "Check for updates", "Nach Updates suchen"),
    "upd_checking": ("Проверяю…", "Перевіряю…", "Checking…", "Prüfe…"),
    "upd_new": ("Вышла версия %s — скачай её со страницы выпуска и открой. Там в «Настройках» будет кнопка «Обновить».",
                "Вийшла версія %s — завантаж її зі сторінки випуску й відкрий. Там у «Налаштуваннях» буде кнопка «Оновити».",
                "Version %s is out — download it from the release page and open it. Its «Settings» page has an «Update» button.",
                "Version %s ist erschienen — lade sie von der Release-Seite herunter und öffne sie. Dort gibt es unter „Einstellungen“ den Knopf „Aktualisieren“."),
    "upd_latest": ("Это последняя версия.", "Це остання версія.", "This is the latest version.", "Das ist die neueste Version."),
    "upd_fail": ("Не получилось проверить: %s", "Не вдалося перевірити: %s", "Couldn't check: %s", "Prüfung fehlgeschlagen: %s"),
    "open_page": ("Открыть страницу выпуска", "Відкрити сторінку випуску", "Open the release page", "Release-Seite öffnen"),
    "report_t": ("Сообщить о проблеме", "Повідомити про проблему", "Report a problem", "Problem melden"),
    "report_d": ("Что-то не работает? Откроется форма на GitHub — версия, система и железо уже заполнены. Опиши, что случилось, и вставь текст из «Результата».",
                 "Щось не працює? Відкриється форма на GitHub — версія, система й залізо вже заповнені. Опиши, що сталося, і встав текст із «Результату».",
                 "Something doesn't work? A GitHub form opens with the version, system and hardware already filled in. Describe what happened and paste the text from «Result».",
                 "Etwas geht nicht? Ein GitHub-Formular öffnet sich, in dem Version, System und Hardware schon ausgefüllt sind. Beschreib, was passiert ist, und füg den Text aus „Ergebnis“ ein."),
    "report_b": ("Сообщить…", "Повідомити…", "Report…", "Melden…"),
    "about_t": ("О программе", "Про програму", "About", "Über die App"),
    "about_d": ("Бесплатная программа с открытым исходным кодом, лицензия GPL-3.0. Её можно свободно использовать, изучать и менять. Изменённую версию можно выкладывать только тоже с открытым кодом и под той же лицензией. © 2026 hiand22.",
                "Безкоштовна програма з відкритим вихідним кодом, ліцензія GPL-3.0. Її можна вільно використовувати, вивчати й змінювати. Змінену версію можна викладати лише теж із відкритим кодом і під тією ж ліцензією. © 2026 hiand22.",
                "A free, open-source app under the GPL-3.0 license. You're free to use, study and change it. A modified version may only be published as open source under the same license. © 2026 hiand22.",
                "Eine kostenlose Open-Source-App unter der Lizenz GPL-3.0. Du darfst sie frei nutzen, untersuchen und verändern. Eine veränderte Version darf nur ebenfalls quelloffen und unter derselben Lizenz veröffentlicht werden. © 2026 hiand22."),
    "about_b": ("Открыть на GitHub", "Відкрити на GitHub", "Open on GitHub", "Auf GitHub öffnen"),
    "privacy_b": ("Конфиденциальность", "Конфіденційність", "Privacy", "Datenschutz"),
    # результат и действия
    "result": ("Результат", "Результат", "Result", "Ergebnis"),
    "working": ("Выполняю… Linux может спросить пароль.", "Виконую… Linux може попросити пароль.", "Working… Linux may ask for your password.", "Läuft… Linux fragt eventuell nach deinem Passwort."),
    "cancelled": ("Пароль не введён — ничего не изменено.", "Пароль не введено — нічого не змінено.", "No password entered — nothing changed.", "Kein Passwort eingegeben — nichts geändert."),
    "denied": ("Нет прав: пароль не подошёл или у пользователя нет прав администратора.",
               "Немає прав: пароль не підійшов або в користувача немає прав адміністратора.",
               "Not allowed: wrong password, or this user has no admin rights.",
               "Nicht erlaubt: falsches Passwort, oder dieser Benutzer hat keine Administratorrechte."),
    "no_pkexec": ("Нет pkexec (polkit) — окно не может спросить пароль. Установи пакет polkit или запусти в терминале: sudo bash %s",
                  "Немає pkexec (polkit) — вікно не може спитати пароль. Встанови пакет polkit або запусти в терміналі: sudo bash %s",
                  "No pkexec (polkit) — the window can't ask for a password. Install polkit or run in a terminal: sudo bash %s",
                  "Kein pkexec (polkit) — das Fenster kann nicht nach einem Passwort fragen. Installiere polkit oder führ im Terminal aus: sudo bash %s"),
    "failed": ("Не получилось: %s", "Не вдалося: %s", "Failed: %s", "Fehlgeschlagen: %s"),
    "unknown": ("не удалось узнать", "не вдалося дізнатися", "unknown", "unbekannt"),
    "days": ("%s дн %s", "%s дн %s", "%s d %s", "%s T. %s"),
    "ndisks": ("дисков: %s", "дисків: %s", "drives: %s", "Laufwerke: %s"),
    "threads_n": ("%s потоков", "%s потоків", "%s threads", "%s Threads"),
}


def t(key, *a):
    s = TX.get(key, (key,) * len(LANGS))[IDX]
    return s % a if a else s


# ------------------------------------------------------------------ чтение системы (без GTK — проверяется в --selftest)
def P(path):
    return R + path


def rd(path, default=""):
    try:
        with open(P(path), encoding="utf-8", errors="replace") as f:
            return f.read().strip()
    except OSError:
        return default


def num(s, default=0.0):
    try:
        return float(str(s).split()[0])
    except (ValueError, IndexError):
        return default


def fmt(x, digits=1):
    if x is None:
        return "—"
    s = ("%." + str(digits) + "f") % x
    return s if LANG == "en" else s.replace(".", ",")


UNITS = {"en": ("B", "KB", "MB", "GB", "TB"), "de": ("B", "KB", "MB", "GB", "TB"), "ru": ("Б", "КБ", "МБ", "ГБ", "ТБ"), "uk": ("Б", "КБ", "МБ", "ГБ", "ТБ")}


def human(b):
    u = UNITS[LANG]
    b = float(b)
    i = 0
    while b >= 1024 and i < 4:
        b /= 1024
        i += 1
    return fmt(b, 2 if i >= 4 else 1 if i >= 3 else 0) + " " + u[i]


def speed(bps):
    u = UNITS[LANG]
    if bps >= 1048576:
        return fmt(bps / 1048576, 2) + " " + u[2] + "/" + ("s" if LANG in ("en", "de") else "с")
    return fmt(bps / 1024, 0) + " " + u[1] + "/" + ("s" if LANG in ("en", "de") else "с")


def uptime_text():
    s = int(num(rd("/proc/uptime")))
    d, h, m = s // 86400, s % 86400 // 3600, s % 3600 // 60
    hm = "%d:%02d" % (h, m)
    return t("days", d, hm) if d > 0 else hm


GENERIC = {"", "system product name", "to be filled by o.e.m.", "default string", "not applicable", "system manufacturer", "o.e.m."}


def short_maker(v):
    for pat, name in (("ASUSTeK", "ASUS"), ("Micro-Star", "MSI"), ("Gigabyte", "Gigabyte"), ("GIGABYTE", "Gigabyte"), ("Hewlett", "HP"), ("LENOVO", "Lenovo"), ("Dell Inc", "Dell")):
        if pat in v:
            return name
    return "" if v.lower() in GENERIC else v


def deck_model():
    """Steam Deck: Valve Jupiter — LCD, Galileo — OLED. Компьютер Valve без батареи — не Deck: у Valve есть и настольная Steam Machine."""
    if rd("/sys/class/dmi/id/sys_vendor") != "Valve":
        return None
    known = {"Jupiter": "Steam Deck LCD", "Galileo": "Steam Deck OLED"}.get(rd("/sys/class/dmi/id/product_name"))
    return known or ("Steam Deck" if battery_dir() else None)


def os_release(key):
    try:
        with open(P("/etc/os-release"), encoding="utf-8") as f:
            for line in f:
                if line.startswith(key + "="):
                    return line.split("=", 1)[1].strip().strip('"')
    except OSError:
        pass
    return ""


def battery_health():
    b = battery_dir()
    if not b:
        return None
    full = num(rd(b + "/charge_full"), 0) or num(rd(b + "/energy_full"), 0)
    design = num(rd(b + "/charge_full_design"), 0) or num(rd(b + "/energy_full_design"), 0)
    return min(100.0, full * 100.0 / design) if full and design else None


def fan_rpm():
    try:
        for h in sorted(os.listdir(P("/sys/class/hwmon"))):
            v = num(rd("/sys/class/hwmon/%s/fan1_input" % h), 0)
            if v > 0:
                return v
    except OSError:
        pass
    return None


def pc_model():
    dm = deck_model()
    if dm:
        return dm
    d = "/sys/class/dmi/id/"
    v, p = rd(d + "sys_vendor"), rd(d + "product_name")
    if p.lower() in GENERIC:
        v, p = rd(d + "board_vendor"), rd(d + "board_name")
    if p.lower() in GENERIC:
        return t("unknown")
    if (v, p) == ("Valve", "Fremont"):
        return "Steam Machine"
    v = short_maker(v)
    if v.lower() == "lenovo":
        p = rd(d + "product_version") or p     # у Lenovo понятное имя — в product_version
    return p if not v or p.lower().startswith(v.lower()) else v + " " + p


def cpu_name():
    name, n = "", 0
    try:
        with open(P("/proc/cpuinfo"), encoding="utf-8", errors="replace") as f:
            for line in f:
                if line.startswith("model name") and not name:
                    name = line.split(":", 1)[1].strip()
                if line.startswith("processor"):
                    n += 1
    except OSError:
        pass
    name = re.sub(r"\((R|TM|tm)\)", "", name)
    name = re.sub(r"\s+CPU\s*@.*$|\s+\d+-Core Processor$|\s+with Radeon.*$", "", name)
    name = re.sub(r"\s{2,}", " ", name).strip() or t("unknown")
    return name + (" · " + t("threads_n", n) if n else "")


def meminfo():
    m = {}
    try:
        with open(P("/proc/meminfo"), encoding="utf-8") as f:
            for line in f:
                k, _, v = line.partition(":")
                m[k] = num(v) * 1024
    except OSError:
        pass
    return m


def storage():
    total, n = 0, 0
    base = P("/sys/block")
    try:
        names = sorted(os.listdir(base))
    except OSError:
        names = []
    for name in names:
        if VIRT_DISK.search(name):
            continue
        if rd("/sys/block/%s/removable" % name) == "1":
            continue
        sz = num(rd("/sys/block/%s/size" % name))
        if sz > 0:
            total += sz * 512
            n += 1
    if n == 0:
        return t("unknown")
    return human(total) + (" · " + t("ndisks", n) if n > 1 else "")


def os_name():
    try:
        with open(P("/etc/os-release"), encoding="utf-8") as f:
            for line in f:
                if line.startswith("PRETTY_NAME="):
                    return line.split("=", 1)[1].strip().strip('"')
    except OSError:
        pass
    return "Linux"


def desktop_name():
    de = os.environ.get("XDG_CURRENT_DESKTOP", "").replace(":", " · ")
    st = os.environ.get("XDG_SESSION_TYPE", "")
    return " · ".join(x for x in (de, st.capitalize() if st else "") if x) or "—"


def battery_dir():
    base = P("/sys/class/power_supply")
    try:
        names = sorted(os.listdir(base))
    except OSError:
        return None
    for name in names:
        d = "/sys/class/power_supply/" + name
        if not os.path.exists(P(d + "/capacity")):
            continue
        if os.path.exists(P(d + "/type")) and rd(d + "/type") != "Battery":
            continue
        if rd(d + "/scope") == "Device" or re.match(r"^(hidpp_|hid-|ps-controller|wacom_|nintendo_)|-battery-", name):
            continue
        return d
    return None


# не накопители: образы, память, LVM/LUKS/RAID и ZFS поверх настоящих дисков, служебные разделы eMMC (их обращения уже посчитаны на самом диске)
VIRT_DISK = re.compile(r"^(loop|ram|zram|sr|dm-|md|fd|nbd|zd|bcache|drbd|rbd)|boot\d+$|rpmb$|^nvme\d+c\d+n\d+$")


def amd_name(dev):
    """Название видеокарты AMD: product_name драйвер заполняет только у серверных, у остальных — по списку libdrm (номер, ревизия, название)"""
    name = rd(dev + "/product_name")
    if not name:
        key = (rd(dev + "/device")[2:].upper(), rd(dev + "/revision")[2:].upper())
        try:
            with open(P("/usr/share/libdrm/amdgpu.ids"), encoding="utf-8", errors="replace") as f:
                for line in f:
                    v = [x.strip() for x in line.split(",", 2)]
                    if len(v) == 3 and (v[0], v[1]) == key:
                        name = v[2]
                        break
        except OSError:
            pass
    return "AMD Radeon" if not name or name.startswith("AMD Custom GPU") else name


def amd_card():
    """Видеокарта AMD для мониторинга: если их несколько — с самой большой видеопамятью (отдельная, а не встроенная)."""
    try:
        cards = sorted(os.listdir(P("/sys/class/drm")))
    except OSError:
        return None
    best, best_vram = None, -1
    for c in cards:
        if not re.match(r"^card\d+$", c):
            continue
        d = "/sys/class/drm/%s/device" % c
        if rd(d + "/vendor") != "0x1002" or not os.path.exists(P(d + "/gpu_busy_percent")):
            continue
        v = num(rd(d + "/mem_info_vram_total"), 0)
        if v > best_vram:
            best, best_vram = d, v
    return best


def nvidia_devs():
    """Видеокарты NVIDIA на шине PCI — видны и когда спят, и без драйвера."""
    base = "/sys/bus/pci/devices"
    try:
        devs = [base + "/" + d for d in sorted(os.listdir(P(base)))]
    except OSError:
        return []
    return [d for d in devs if rd(d + "/vendor") == "0x10de" and rd(d + "/class").startswith("0x03")]


def nvidia_present():
    """Есть ли видеокарта NVIDIA (даже если спит) — на ноутбуке с Ryzen она игровая, а Radeon в процессоре — встроенная."""
    return bool(nvidia_devs())


def gpu_can_sleep(dev):
    """Умеет ли видеокарта засыпать сама: её питанием управляет система, и к ней не подключён работающий экран. Этот вопрос её не будит."""
    if rd(dev + "/power/control") != "auto":
        return False
    try:
        for c in os.listdir(P(dev + "/drm")):
            for out in os.listdir(P("%s/drm/%s" % (dev, c))):
                if out.startswith(c + "-") and rd("%s/drm/%s/%s/enabled" % (dev, c, out)) == "enabled":
                    return False
    except OSError:
        pass
    return True


def other_gpu_name():
    """Название видеокарты, которой программа не управляет (Intel и др.) — чтобы не писать «не найдена»."""
    if R or not shutil.which("lspci"):
        return None
    try:
        out = subprocess.run(["lspci"], capture_output=True, text=True, timeout=5).stdout
    except (OSError, subprocess.SubprocessError):
        return None
    names = [l.split(": ", 1)[1] for l in out.splitlines() if re.search(r"VGA compatible|3D controller|Display controller", l) and ": " in l]
    names = [re.sub(r"\s*\(rev [0-9a-f]+\)$", "", n) for n in names]
    return (sorted(names, key=lambda n: 0 if re.search(r"NVIDIA|Radeon RX|Arc A|Arc B", n) else 1) or [None])[0]


def hwmon_of(dev):
    try:
        for h in sorted(os.listdir(P(dev + "/hwmon"))):
            return dev + "/hwmon/" + h
    except OSError:
        return None
    return None


def nvidia_query(fields, timeout=8):
    """Ответ nvidia-smi: значения полей по порядку. Пусто, если карта спит (не будим) или драйвер не отвечает:
    ошибку nvidia-smi пишет туда же, куда данные, поэтому верим только успешному ответу с нужным числом полей."""
    if not shutil.which("nvidia-smi") or nvidia_asleep():
        return []
    try:
        r = subprocess.run(["nvidia-smi", "-i", "0", "--query-gpu=" + fields, "--format=csv,noheader,nounits"], capture_output=True, text=True, timeout=timeout)
    except (OSError, subprocess.SubprocessError):
        return []
    v = [x.strip() for x in r.stdout.strip().split("\n")[0].split(",")]
    return v if r.returncode == 0 and len(v) == fields.count(",") + 1 else []


def nvidia_asleep():
    devs = nvidia_devs()
    return bool(devs) and all(rd(d + "/power/runtime_status") == "suspended" for d in devs)


# cpu_temp: см. блок «датчики» выше (hwmon, thermal_zone, /proc/cpuinfo)


def net_real():
    """Настоящие сетевые адаптеры — у них есть устройство. Пусто, если система их не показывает (контейнер)."""
    try:
        return {n for n in os.listdir(P("/sys/class/net")) if os.path.exists(P("/sys/class/net/%s/device" % n))}
    except OSError:
        return set()


def net_totals():
    """Принято и отдано байт. Считаем только настоящие адаптеры: трафик VPN, мостов и контейнеров через них уже прошёл."""
    rx = tx = 0
    real = net_real()
    try:
        with open(P("/proc/net/dev"), encoding="utf-8") as f:
            for line in f.readlines()[2:]:
                name, _, rest = line.strip().partition(":")
                name = name.strip()
                if not name or (name not in real if real else re.match(r"^(lo|docker|veth|br-|virbr|vnet|tun|tap)", name)):
                    continue
                v = rest.split()
                if len(v) >= 9:
                    rx += int(v[0])
                    tx += int(v[8])
    except (OSError, ValueError):
        pass
    return rx, tx


def disk_bytes():
    rdb = wrb = 0
    try:
        whole = set(os.listdir(P("/sys/block")))
        with open(P("/proc/diskstats"), encoding="utf-8") as f:
            for line in f:
                v = line.split()
                if len(v) > 9 and v[2] in whole and not VIRT_DISK.search(v[2]):
                    rdb += int(v[5]) * 512
                    wrb += int(v[9]) * 512
    except (OSError, ValueError):
        pass
    return rdb, wrb


def proc_count():
    try:
        return sum(1 for n in os.listdir(P("/proc")) if n.isdigit())
    except OSError:
        return 0


def services_running():
    if R or not shutil.which("systemctl"):
        return None
    try:
        out = subprocess.run(["systemctl", "list-units", "--type=service", "--state=running", "--no-legend", "--no-pager"],
                             capture_output=True, text=True, timeout=10).stdout
        return len([l for l in out.splitlines() if l.strip()])
    except (OSError, subprocess.SubprocessError):
        return None


def pkg_cmd(pkg):
    if shutil.which("apt-get"):
        return "sudo apt install " + pkg
    if shutil.which("dnf"):
        return "sudo dnf install " + pkg
    if shutil.which("pacman"):
        return "sudo pacman -S " + pkg
    if shutil.which("zypper"):
        return "sudo zypper install " + pkg
    return pkg


def documents_dir():
    """Папка «Документы» пользователя (как в системе), иначе ~/Documents"""
    try:
        from gi.repository import GLib
        d = GLib.get_user_special_dir(GLib.UserDirectory.DIRECTORY_DOCUMENTS)
        if d:
            return d
    except Exception:
        pass
    return os.path.join(os.path.expanduser("~"), "Documents")


def csv_num(v):
    """Число для CSV: до трёх знаков, без лишних нулей; нет значения — пусто. В русском, украинском и немецком дробь — через запятую,
    иначе таблица примет «52.7» за текст или дату."""
    if v is None or (isinstance(v, float) and v != v):
        return ""
    s = "%.3f" % float(v)
    if "." in s:
        s = s.rstrip("0").rstrip(".")
    return (s or "0") if LANG == "en" else (s or "0").replace(".", ",")


def core_getter(cid):
    """Загрузка одного ядра по номеру процессора в системе, а не по месту в списке: иначе при выключенных ядрах цифры сдвигаются"""
    def get(s):
        cores = s.get("cores") or []
        ids = s.get("core_ids")
        if ids is None:                     # нет номеров — берём по порядку
            ids = list(range(len(cores)))
        return dict(zip(ids, cores)).get(cid)
    return get


# что пишем в файл: процессор, видеокарта, память, сеть (названия — ru, uk, en, de); ядра добавляются по их числу
LOG_TIME = ("Время", "Час", "Time", "Zeit")
LOG_LOAD = ("загрузка (%)", "завантаження (%)", "load (%)", "Auslastung (%)")
LOG_COLS = (
    ("cpu", ("Процессор, загрузка (%)", "Процесор, завантаження (%)", "CPU, load (%)", "Prozessor, Auslastung (%)")),
    ("freq", ("Процессор, частота (ГГц)", "Процесор, частота (ГГц)", "CPU, clock (GHz)", "Prozessor, Takt (GHz)")),
    ("ctemp", ("Процессор, температура (°C)", "Процесор, температура (°C)", "CPU, temperature (°C)", "Prozessor, Temperatur (°C)")),
    ("gpu_util", ("Видеокарта, загрузка (%)", "Відеокарта, завантаження (%)", "GPU, load (%)", "Grafikkarte, Auslastung (%)")),
    ("gpu_temp", ("Видеокарта, температура (°C)", "Відеокарта, температура (°C)", "GPU, temperature (°C)", "Grafikkarte, Temperatur (°C)")),
    ("gpu_power", ("Видеокарта, мощность (Вт)", "Відеокарта, потужність (Вт)", "GPU, power (W)", "Grafikkarte, Leistung (W)")),
    ("ram_pct", ("Память, занято (%)", "Пам'ять, зайнято (%)", "Memory, used (%)", "Arbeitsspeicher, belegt (%)")),
    ("down", ("Сеть, приём (Б/с)", "Мережа, приймання (Б/с)", "Network, download (B/s)", "Netzwerk, Download (B/s)")),
    ("upl", ("Сеть, отдача (Б/с)", "Мережа, віддавання (Б/с)", "Network, upload (B/s)", "Netzwerk, Upload (B/s)")),
)


# ------------------------------------------------------------------ очистка для работы и игр (от имени пользователя, без root)
CACHE_HOME = os.environ.get("XDG_CACHE_HOME") or os.path.join(os.path.expanduser("~"), ".cache")
THUMBS = os.path.join(CACHE_HOME, "thumbnails")
# Рабочий стол, службы, терминалы и оболочки: их не предлагаем закрывать. Имя в /proc обрезано до 15 знаков, поэтому длинные записаны началом.
KEEP_PROCS = frozenset((
    "Xorg", "Xwayland", "river", "niri", "labwc", "wayfire", "weston", "i3", "i3bar", "i3blocks", "i3status", "bspwm", "sxhkd", "awesome", "dwm", "qtile", "xmonad",
    "openbox", "fluxbox", "picom", "waybar", "polybar", "mako", "dunst", "rofi", "wofi", "conky", "marco", "caja", "muffin", "gala", "wingpanel", "plank",
    "magpie", "pcmanfm", "pcmanfm-qt", "enlightenment", "gjs", "krunner", "ksmserver", "ksplashqml", "kaccess", "DiscoverNotifie",
    "(sd-pam)", "pulseaudio", "wireplumber", "gamemoded", "mangoapp", "colord", "nm-applet", "udiskie", "bwrap", "zypak-helper",
    "bash", "sh", "dash", "zsh", "fish", "tmux", "tmux: server", "tmux: client", "screen", "python3", "konsole", "yakuake", "xterm", "alacritty", "kitty", "foot",
    "ghostty", "wezterm-gui", "ptyxis", "ptyxis-agent", "kgx", "tilix", "terminator",
))
KEEP_STARTS = (
    "systemd", "dbus-", "pipewire", "xdg-", "at-spi", "ssh-agent", "gpg-agent", "ibus-", "fcitx", "flatpak-", "snapd-", "polkit", "blueman", "gvfs",
    "gnome-shell", "gnome-session", "gnome-keyring", "gnome-settings", "gnome-terminal", "gnome-remote", "gsd-", "goa-", "evolution-", "tracker-", "localsearch",
    "tinysparql", "mutter", "update-notifier", "update-manager",
    "plasma", "kwin", "kded", "kio", "kactivitymanage", "kglobalaccel", "kwalletd", "kscreen", "org_kde_", "baloo", "akonadi", "startplasma", "xembedsni",
    "gmenudbus", "kdeconnect",
    "cinnamon", "csd-", "nemo-desktop", "mint", "xfce4-", "xfwm4", "xfdesktop", "xfsettingsd", "xfconfd", "mate-", "lxqt-", "lxpanel", "lxsession", "budgie-",
    "cosmic-", "io.elementary", "dde-", "startdde", "sway", "Hyprland", ".Hyprland", "hypr", "wf-", "quickshell",
)
GAME_ROOTS = ("steam", "steamwebhelper", "reaper", "gamescope", "gamescope-wl", "gamescopereaper")   # Steam и всё, что запущено из него


def proc_status(pid):
    """Имя, владелец, память и родитель процесса из /proc/<номер>/status; None — процесса нет или это служебный поток ядра"""
    v = {}
    for line in rd("/proc/%s/status" % pid).splitlines():
        k, _, rest = line.partition(":")
        v[k] = rest.strip()
    uid, rss = v.get("Uid", "").split(), v.get("VmRSS", "").split()
    if not v.get("Name") or not uid or not uid[0].isdigit() or not rss or not rss[0].isdigit() or rss[0] == "0":
        return None
    return {"name": v["Name"], "uid": int(uid[0]), "rss": int(rss[0]) * 1024, "parent": v.get("PPid", "0")}


def proc_is_service(pid):
    """Запущен ли процесс как служба systemd. Программы рабочего стола systemd держит в app-…: их службами не считаем."""
    path = rd("/proc/%s/cgroup" % pid).rsplit("::", 1)[-1].strip()
    last = path.rsplit("/", 1)[-1]
    return "/session.slice" in path or "/background.slice" in path or (last.endswith(".service") and not last.startswith("app-"))


def proc_memory(pid, rss):
    """Память процесса без двойного счёта общих страниц (Pss); если её не показывают — обычная (Rss)"""
    for line in rd("/proc/%s/smaps_rollup" % pid).splitlines():
        if line.startswith("Pss:"):
            return num(line[4:], rss / 1024.0) * 1024
    return rss


def proc_title(pid, name):
    """Имя программы целиком: в /proc/<номер>/status оно обрезано до 15 знаков"""
    try:
        exe = os.path.basename(os.readlink(P("/proc/%s/exe" % pid)))
    except OSError:
        return name
    return exe if len(name) == 15 and exe.startswith(name) else name


def user_apps(limit=15, min_mb=40):
    """Программы пользователя, которые можно закрыть: [(номер, имя процесса, название, память)], самые тяжёлые — сверху.
    Программа — это её первый процесс вместе с дочерними, поэтому вкладки браузера отдельно не показываем."""
    me = os.getuid()
    try:
        procs = {p: i for p, i in ((p, proc_status(p)) for p in os.listdir(P("/proc")) if p.isdigit()) if i and i["uid"] == me}
    except OSError:
        return []
    own = set()          # эта программа и всё, из чего она запущена
    pid = str(os.getpid())
    while pid in procs and pid not in own:
        own.add(pid)
        pid = procs[pid]["parent"]
    keep = {p for p, i in procs.items() if p in own or i["name"] in KEEP_PROCS or i["name"].startswith(KEEP_STARTS) or proc_is_service(p)}

    def root_of(p):      # первый процесс программы; None — рабочий стол, служба, Steam или игра из него
        if p in keep:
            return None
        root, seen, climbing = p, set(), True
        while p in procs and p not in seen:
            seen.add(p)
            if procs[p]["name"] in GAME_ROOTS:
                return None
            if p in keep:
                climbing = False          # выше уже рабочий стол или оболочка; Steam ищем до самого верха
            elif climbing:
                root = p
            p = procs[p]["parent"]
        return root

    groups = {}
    for p in procs:
        r = root_of(p)
        if r:
            groups.setdefault(r, []).append(p)
    out = []
    for r, members in groups.items():
        if sum(procs[p]["rss"] for p in members) < min_mb * 1048576:
            continue
        size = sum(proc_memory(p, procs[p]["rss"]) for p in members)
        if size >= min_mb * 1048576:
            out.append((r, procs[r]["name"], proc_title(r, procs[r]["name"]), size))
    return sorted(out, key=lambda x: -x[3])[:limit]


def thumbs_size():
    n = total = 0
    for root, _, files in os.walk(THUMBS):
        for f in files:
            try:
                total += os.path.getsize(os.path.join(root, f))
                n += 1
            except OSError:
                pass
    return n, total


def clean_thumbs():
    """Удаляет только миниатюры картинок — система создаст их заново. Возвращает (файлов, байт)."""
    n = total = 0
    for root, _, files in os.walk(THUMBS):
        for f in files:
            p = os.path.join(root, f)
            try:
                size = os.path.getsize(p)
                os.remove(p)
                n += 1
                total += size
            except OSError:
                pass
    return n, total


def still_running(items):
    """Какие из программ ещё работают: items — [(номер, имя процесса)]. Имя сверяем: номер мог достаться другому процессу."""
    return [(pid, name) for pid, name in items if (proc_status(pid) or {}).get("name") == name]


def close_procs(items):
    """Просит программы закрыться (SIGTERM). Закрылись ли они, показывает still_running через пару секунд."""
    for pid, _ in still_running(items):
        try:
            os.kill(int(pid), signal.SIGTERM)
        except (OSError, ValueError):
            pass


# ------------------------------------------------------------------ состояние системы (только чтение, без root)
def run_out(args, timeout=5):
    """Команда от имени пользователя: (код возврата, вывод). Команды нет или она зависла — (None, "")."""
    try:
        r = subprocess.run(args, capture_output=True, text=True, timeout=timeout, env=dict(os.environ, LC_ALL="C"))
        return r.returncode, r.stdout
    except (OSError, subprocess.SubprocessError):
        return None, ""


def journal_bytes(text):
    """Размер журнала в байтах из вывода `journalctl --disk-usage` («…take up 1.2G in…»); не нашли — 0"""
    m = re.search(r"take up\s+([0-9.]+)\s*([KMGT]?)", text or "")
    return num(m.group(1), 0) * 1024 ** " KMGT".index(m.group(2) or " ") if m else 0


JOURNAL_BIG = 500 * 1048576      # после «Уменьшить» остаётся до 200 МБ и только что начатый файл


def swap_kind():
    """Где лежит подкачка: disk — на диске, zram — в сжатой памяти, none — её нет"""
    devs = [line.split()[0] for line in rd("/proc/swaps").splitlines()[1:] if line.strip()]
    return "none" if not devs else "zram" if any("/zram" in d for d in devs) else "disk"


def system_image():
    """Система-образ (SteamOS, Bazzite, Silverblue): корень — служебный раздел, он всегда почти полный."""
    return os_release("ID") == "steamos" or os.path.exists(P("/run/ostree-booted"))


def disk_places():
    """Место там, где лежат программы, игры и файлы человека: [(это домашняя папка, свободно, всего)]"""
    out, seen = [], set()
    for home in (False, True):
        if (home and R) or (not home and not R and system_image()):
            continue
        try:
            vs = os.statvfs(os.path.expanduser("~") if home else P("/"))
        except OSError:
            continue
        size = vs.f_blocks * vs.f_frsize
        if size and (size, vs.f_bfree) not in seen:      # одинаковые цифры — тот же диск
            seen.add((size, vs.f_bfree))
            out.append((home, vs.f_bavail * vs.f_frsize, size))
    return out


def has_ssd():
    """Есть ли SSD, которому нужен TRIM (обычному жёсткому диску он ни к чему)"""
    try:
        names = os.listdir(P("/sys/block"))
    except OSError:
        return False
    return any(rd("/sys/block/%s/queue/rotational" % n) == "0" and num(rd("/sys/block/%s/queue/discard_max_bytes" % n), 0) > 0
               for n in names if not VIRT_DISK.search(n))


def trims_itself():
    """Диск очищается сразу при удалении (параметр монтирования discard): таймер TRIM ему не нужен"""
    for line in rd("/proc/mounts").splitlines():
        p = line.split()
        if len(p) > 3 and p[1] in ("/", "/home", "/var") and any(o.split("=")[0] == "discard" for o in p[3].split(",")):
            return True
    return False


def system_facts():
    """Состояние системы: список (текст, уровень, метка). Уровни: ok, warn, bad, dim. Метка big_journal — журнал есть смысл уменьшить. Ничего в системе не меняет."""
    return [r if len(r) == 3 else r + ("",) for r in _system_facts()]


def _system_facts():
    rows = []
    m = meminfo()
    total, avail = m.get("MemTotal", 0), m.get("MemAvailable", 0)
    if total:
        lvl = "bad" if avail < total * 0.05 else "warn" if avail < total * 0.15 else "ok"
        rows.append((t("sf_ram", human(total - avail), human(total), human(avail)), lvl))
    st, sf = m.get("SwapTotal", 0), m.get("SwapFree", 0)
    if st:
        rows.append((t("sf_swap", human(st - sf), human(st)), "ok"))
    else:
        rows.append((t("sf_swap_none"), "dim"))
    for home, free, size in disk_places():
        lvl = "bad" if free < size * 0.05 else "warn" if free < size * 0.10 else "ok"
        rows.append((t("sf_home" if home else "sf_disk", human(free), human(size)), lvl))
    code, out = run_out(["journalctl", "--disk-usage"])
    size = journal_bytes(out) if code == 0 else 0
    if size:
        big = size > JOURNAL_BIG
        rows.append((t("sf_journal", human(size)), "warn" if big else "ok", "big_journal" if big else ""))
    if not shutil.which("systemctl"):
        rows.append((t("sf_nosystemd"), "dim"))
        return rows
    code, out = run_out(["systemctl", "--failed", "--no-legend", "--plain"])
    if code != 0:
        rows.append((t("sf_nosystemd"), "dim"))
    else:
        failed = [x.split()[0] for x in out.splitlines() if re.match(r"\S+\.(service|socket|mount|timer|path|swap|target)\b", x)]
        if failed:
            rows.append((t("sf_failed_n", "%d — %s" % (len(failed), ", ".join(failed[:3]) + ("…" if len(failed) > 3 else ""))), "bad"))
        else:
            rows.append((t("sf_failed_none"), "ok"))
    if not has_ssd():
        return rows
    code, out = run_out(["systemctl", "is-enabled", "fstrim.timer"])
    state = out.strip()
    if state == "enabled" or trims_itself():
        rows.append((t("sf_trim_on"), "ok"))
    elif state in ("", "not-found"):
        rows.append((t("sf_trim_none"), "dim"))
    else:
        rows.append((t("sf_trim_off"), "warn"))
    return rows


class SensorLog:
    """Запись датчиков в CSV раз в секунду: папка «Документы/GameOptimizer», UTF-8 с подписью, разделитель «;»."""

    def __init__(self):
        self.f = None
        self.path = None
        self.error = None
        self.cols = []

    @property
    def active(self):
        return self.f is not None

    def start(self, s):
        self.error = None
        try:
            folder = os.environ.get("GO_LOG_DIR") or os.path.join(documents_dir(), "GameOptimizer")
            os.makedirs(folder, exist_ok=True)
            self.path = os.path.join(folder, "sensors-%s.csv" % time.strftime("%Y-%m-%d-%H%M%S"))
            ids = s.get("core_ids") or list(range(len(s.get("cores") or [])))
            self.cols = [(names[IDX], lambda s, k=key: s.get(k)) for key, names in LOG_COLS]
            self.cols += [("%s %d, %s" % (t("thread" if per_thread() else "core"), cid + 1, LOG_LOAD[IDX]), core_getter(cid)) for cid in ids]
            self.f = open(self.path, "w", encoding="utf-8-sig", newline="")
            self.f.write(";".join([LOG_TIME[IDX]] + [name for name, _ in self.cols]) + "\r\n")
            self.f.flush()
        except OSError as e:
            self.error = str(e)
            self.stop()

    def write(self, s):
        if not self.active:
            return
        row = [time.strftime("%H:%M:%S")] + [csv_num(get(s)) for _, get in self.cols]
        try:
            self.f.write(";".join(row) + "\r\n")
            self.f.flush()
        except OSError as e:
            self.error = str(e)
            self.stop()

    def stop(self):
        if self.f is not None:
            try:
                self.f.close()
            except OSError:
                pass
        self.f = None


class GpuRest:
    """Видеокарта ноутбука засыпает сама, когда она никому не нужна, но опрос раз в секунду-две не дал бы ей этого, и батарея садилась бы
    быстрее. Поэтому карту, которая давно без нагрузки, на время оставляем в покое: за паузу она успевает уснуть, а спящую не будим."""

    LOAD = 5       # до стольких процентов — без нагрузки
    IDLE = 20      # столько секунд без нагрузки — пора оставить в покое. Меньше нельзя: загрузка уровня в игре — ещё не простой
    PAUSE = 20     # столько не трогаем. Драйвер NVIDIA раз в 5 секунд смотрит, не нужна ли карта, и усыпляет её после нескольких
                   # спокойных проверок подряд (до 15 секунд), драйвер AMD ждёт 5 секунд

    def __init__(self):
        self.reset()

    def reset(self):
        self.since = None      # с какого времени карта без нагрузки
        self.until = 0.0       # до какого времени её не трогаем

    def quiet(self, now):
        return now < self.until

    def seen(self, now, can_sleep, load):
        """Карту только что опросили: решить, не пора ли оставить её в покое."""
        if not can_sleep or (load or 0) >= self.LOAD:
            self.reset()
            return
        if self.since is None:
            self.since = now
        if now - self.since >= self.IDLE:
            self.until = now + self.PAUSE


class Sampler:
    """Живые цифры раз в секунду; NVIDIA — через nvidia-smi раз в 2 секунды. Спящую видеокарту не будим, засыпающей не мешаем (GpuRest)."""

    def __init__(self):
        self.prev_cpu = None
        self.prev_net = None
        self.prev_disk = None
        self.prev_t = None
        self.prev_procs = {}
        self.hist = {k: deque([0.0] * 60, maxlen=60) for k in ("cpu", "gpu", "ram")}
        self.nv = {}
        self.nv_at = 0
        self.top = []
        self.top_at = 0
        self.svcs = None
        self.svcs_at = 0
        self.snap = {}
        self.prev_cores = {}
        self.core_hist = {}     # график за минуту — отдельно для каждого ядра
        self.stat = {}          # минимум, максимум и сумма за всё время работы программы
        self.nv_busy = False    # идёт ли сейчас запрос к nvidia-smi в фоне
        self.nv_done = False    # был ли первый замер видеокарты
        self.clock = time.monotonic
        self.nv_rest, self.amd_rest = GpuRest(), GpuRest()
        self.amd = {}           # последний замер Radeon

    def gpu_rest(self):
        """True — видеокарта давно без нагрузки, и её сейчас никто не должен трогать: пусть засыпает."""
        now = self.clock()
        return self.nv_rest.quiet(now) or self.amd_rest.quiet(now)

    def _nv_read(self):
        self.nv = self.nvidia()
        self.nv_rest.seen(self.clock(), any(gpu_can_sleep(d) for d in nvidia_devs()) and not self.nv.get("sleep"), self.nv.get("util"))

    def _nv_fetch(self):
        try:
            self._nv_read()
        finally:
            self.nv_busy = False

    def track(self, key, v):
        st = self.stat.setdefault(key, [v, v, 0.0, 0])
        st[0] = min(st[0], v)
        st[1] = max(st[1], v)
        st[2] += v
        st[3] += 1

    def cores_pct(self):
        """Загрузка каждого ядра в процентах (строки cpu0, cpu1… в /proc/stat). Первый замер — None, нужно два."""
        cur = {}
        for line in rd("/proc/stat").splitlines():
            m = re.match(r"^cpu(\d+) (.*)$", line)
            if not m:
                continue
            v = [int(x) for x in m.group(2).split()[:8] if x.isdigit()]
            if len(v) < 8:
                continue
            cur[int(m.group(1))] = (v[0] + v[1] + v[2] + v[5] + v[6] + v[7], v[3] + v[4])
        prev, self.prev_cores = self.prev_cores, cur
        out = []
        for i in sorted(cur):     # пары (номер процессора в системе, загрузка)
            if i not in prev:
                out.append((i, None))
                continue
            db, di = cur[i][0] - prev[i][0], cur[i][1] - prev[i][1]
            out.append((i, max(0.0, min(100.0, db * 100.0 / (db + di))) if db + di > 0 else 0.0))
        return out

    def cpu_pct(self):
        line = rd("/proc/stat").splitlines()[0] if rd("/proc/stat") else ""
        v = [int(x) for x in line.split()[1:9]] if line.startswith("cpu ") else []
        if len(v) < 8:
            return None
        busy = v[0] + v[1] + v[2] + v[5] + v[6] + v[7]
        idle = v[3] + v[4]
        prev, self.prev_cpu = self.prev_cpu, (busy, idle)
        if not prev:
            return None
        db, di = busy - prev[0], idle - prev[1]
        return max(0.0, min(100.0, db * 100.0 / (db + di))) if db + di > 0 else 0.0

    def cpu_freq(self):
        mhz = cpu_mhz_list()
        return max(mhz) / 1000.0 if mhz else None

    def nvidia(self):
        f = nvidia_query("name,temperature.gpu,utilization.gpu,power.draw,power.limit,memory.used,memory.total,clocks.gr,fan.speed", 5)
        if not f:
            return {"sleep": nvidia_asleep()}
        n = lambda i: num(f[i], None) if re.match(r"^[\d.]+$", f[i]) else None
        return {"name": f[0], "temp": n(1), "util": n(2), "power": n(3), "limit": n(4), "vram": n(5), "vram_total": n(6), "clock": n(7), "fan": n(8)}

    def nvidia_latest(self, now):
        """Свежий замер NVIDIA: первый — сразу, чтобы окно сразу знало видеокарту, дальше в фоне: медленный или зависший драйвер не тормозит окно"""
        if self.nv_rest.quiet(self.clock()):
            if nvidia_asleep():
                self.nv_rest.reset()
                self.nv = {"sleep": True}
            return self.nv      # ещё не уснула — показываем прошлый замер
        if now - self.nv_at >= 2 and not self.nv_busy:
            self.nv_at = now
            if not self.nv_done:
                self._nv_read()
                self.nv_done = True
            else:
                self.nv_busy = True
                threading.Thread(target=self._nv_fetch, daemon=True).start()
        return self.nv

    def amd_latest(self, card):
        """Свежий замер Radeon; пока карта засыпает — прошлый."""
        if self.amd_rest.quiet(self.clock()):
            return self.amd
        hw = hwmon_of(card)
        temp = rd(hw + "/temp1_input") if hw else ""
        pw = num(rd(hw + "/power1_average") if hw else "", 0) or num(rd(hw + "/power1_input") if hw else "", 0)
        used, total = num(rd(card + "/mem_info_vram_used"), 0), num(rd(card + "/mem_info_vram_total"), 0)
        self.amd = {"gpu_util": num(rd(card + "/gpu_busy_percent"), None), "gpu_temp": num(temp, 0) / 1000 if temp else None, "gpu_power": pw / 1e6 if pw else None,
                    "gpu_vram": used if total else None, "gpu_vram_total": total or None}
        self.amd_rest.seen(self.clock(), gpu_can_sleep(card), self.amd["gpu_util"])
        return self.amd

    def top_procs(self, dt):
        """Кто нагружает: [(программа, % от всего процессора, память)] — в тех же долях, что и общая загрузка, как в версии для Windows"""
        cur = {}
        clk = (os.sysconf("SC_CLK_TCK") if hasattr(os, "sysconf") else 100) * (os.cpu_count() or 1)
        page = os.sysconf("SC_PAGE_SIZE") if hasattr(os, "sysconf") else 4096
        rows = []
        try:
            pids = [p for p in os.listdir(P("/proc")) if p.isdigit()]
        except OSError:
            pids = []
        for pid in pids:
            st = rd("/proc/%s/stat" % pid)
            if not st:
                continue
            i = st.rfind(")")
            comm = st[st.find("(") + 1:i]
            f = st[i + 2:].split()
            try:
                ticks = int(f[11]) + int(f[12])
                rss = int(rd("/proc/%s/statm" % pid, "0 0").split()[1]) * page
            except (IndexError, ValueError):
                continue
            cur[pid] = ticks
            if pid in self.prev_procs and dt > 0:
                rows.append((comm, (ticks - self.prev_procs[pid]) * 100.0 / clk / dt, rss, pid))
        self.prev_procs = cur
        groups = {}
        for comm, c, rss, pid in rows:
            g = groups.setdefault(comm, [0.0, 0, pid])
            g[0] += c
            g[1] += rss
        return [(proc_title(v[2], k), v[0], v[1]) for k, v in sorted(groups.items(), key=lambda x: -x[1][0])[:8]]

    def sample(self):
        now = time.time()
        dt = now - self.prev_t if self.prev_t else 0
        s = {}
        s["cpu"] = self.cpu_pct()
        s["freq"] = self.cpu_freq()
        s["ctemp"] = cpu_temp()
        m = meminfo()
        tot, av = m.get("MemTotal", 0), m.get("MemAvailable", m.get("MemFree", 0))
        s["ram_total"], s["ram_used"] = tot, max(0, tot - av)
        s["ram_pct"] = (tot - av) * 100.0 / tot if tot else None
        s["swap_used"] = m.get("SwapTotal", 0) - m.get("SwapFree", 0)
        place = (disk_places() or [(False, 0, 0)])[0]
        s["disk_total"], s["disk_used"] = place[2], place[2] - place[1]
        rx, tx = net_totals()
        s["net_rx"], s["net_tx"] = rx, tx
        dr, dw = disk_bytes()
        if self.prev_net and dt > 0:
            s["down"] = max(0, rx - self.prev_net[0]) / dt
            s["upl"] = max(0, tx - self.prev_net[1]) / dt
        if self.prev_disk and dt > 0:
            s["dread"] = max(0, dr - self.prev_disk[0]) / dt
            s["dwrite"] = max(0, dw - self.prev_disk[1]) / dt
        self.prev_net, self.prev_disk, self.prev_t = (rx, tx), (dr, dw), now
        s["procs"] = proc_count()
        s["uptime"] = uptime_text()
        b = battery_dir()
        if b:
            s["bat"] = int(num(rd(b + "/capacity"), 0))
            s["bat_status"] = rd(b + "/status")
            pw = num(rd(b + "/power_now"), 0)
            if pw <= 0:
                pw = num(rd(b + "/current_now"), 0) * num(rd(b + "/voltage_now"), 0) / 1e6
            s["bat_w"] = pw / 1e6 if pw > 0 else None
        # видеокарта: NVIDIA (даже на ноутбуке с Ryzen) → AMD (отдельная важнее встроенной; и когда драйвер NVIDIA молчит) → другая (Intel) — только название
        nv = self.nvidia_latest(now) if shutil.which("nvidia-smi") else {}
        card = None if nv.get("name") or nv.get("sleep") else amd_card()
        if card:
            asleep = rd(card + "/power/runtime_status") == "suspended"      # отдельная карта ноутбука спит: чтение её датчиков разбудило бы её
            s["gpu_kind"] = "sleep" if asleep else "amd"
            s["gpu_name"] = amd_name(card)
            if asleep:
                self.amd_rest.reset()
            else:
                s.update(self.amd_latest(card))
        elif nv.get("name") or nv.get("sleep"):
            s["gpu_kind"] = "nvidia" if nv.get("name") else "sleep"
            s["gpu_name"] = nv.get("name")
            s["gpu_util"], s["gpu_temp"], s["gpu_power"] = nv.get("util"), nv.get("temp"), nv.get("power")
            s["gpu_limit"], s["gpu_clock"], s["gpu_fan"] = nv.get("limit"), nv.get("clock"), nv.get("fan")
            s["gpu_vram"] = nv["vram"] * 1048576 if nv.get("vram") is not None else None
            s["gpu_vram_total"] = nv["vram_total"] * 1048576 if nv.get("vram_total") is not None else None
        else:
            s["gpu_kind"] = "none"
            if not hasattr(self, "_other_gpu"):
                self._other_gpu = other_gpu_name()
            s["gpu_name"] = self._other_gpu
        s["gpu_rest"] = self.gpu_rest()
        if now - self.top_at >= 2:
            self.top = self.top_procs(now - self.top_at if self.top_at else 0)
            self.top_at = now
        s["top"] = self.top
        if now - self.svcs_at >= 15:
            self.svcs_at = now
            threading.Thread(target=self._svcs, daemon=True).start()
        s["svcs"] = self.svcs
        self.hist["cpu"].append(s["cpu"] or 0)
        self.hist["gpu"].append(s.get("gpu_util") or 0)
        self.hist["ram"].append(s["ram_pct"] or 0)
        pairs = self.cores_pct()
        s["core_ids"] = [c for c, _ in pairs]
        s["cores"] = [v for _, v in pairs]
        for c, v in pairs:
            self.core_hist.setdefault(c, deque([0.0] * 60, maxlen=60)).append(v or 0)
        if s["cpu"] is not None:
            self.track("cpu", s["cpu"])
        self.snap = s
        return s

    def _svcs(self):
        self.svcs = services_running()


# ------------------------------------------------------------------ движок (game-optimizer-linux.sh)
def bash_path():
    return shutil.which("bash") or "/bin/bash"


def engine_kv(gpu_rest=False):
    """Состояние системы от движка. gpu_rest — видеокарта засыпает: движок её не трогает и вместо неё отвечает gpu=rest."""
    env = dict(os.environ, GO_GPU_REST="1") if gpu_rest else os.environ.copy()
    try:
        out = subprocess.run([bash_path(), ENGINE, "--status-kv", "--lang", LANG], capture_output=True, text=True, timeout=20, env=env).stdout
    except (OSError, subprocess.SubprocessError):
        return {}
    kv = {}
    for line in out.splitlines():
        k, sep, v = line.partition("=")
        if sep:
            kv[k] = v
    return kv


def keep_gpu(old, new):
    """Видеокарту в этот раз не опрашивали (она засыпает) — её строки остаются прежними."""
    if new.get("gpu") != "rest":
        return new
    is_gpu = lambda k: k == "gpu" or k.startswith("gpu_")
    return dict([(k, v) for k, v in new.items() if not is_gpu(k)] + [(k, v) for k, v in old.items() if is_gpu(k)])


def fresh_kv(old, new):
    """Состояние для окна. Движок не ответил (компьютер занят, вышло время) — остаётся прежнее: «не установлена» и «видеокарты нет»
    были бы неправдой. Файла движка нет — программу удалили, это уже правда."""
    return keep_gpu(old, new) if new or not os.path.isfile(ENGINE) else old


def privileged_prefix():
    """Как запускать движок с правами root: pkexec (окно пароля Linux). GO_PKEXEC= — без него (самопроверка)."""
    if "GO_PKEXEC" in os.environ:
        v = os.environ["GO_PKEXEC"].strip()
        return v.split() if v else []
    p = shutil.which("pkexec")
    return [p] if p else None


def run_engine(args, root=True):
    """Выполняет действие движка (по умолчанию — с правами root через pkexec). Возвращает (код, текст)."""
    pre = privileged_prefix() if root else []
    if pre is None:
        return 1, "⚠ " + t("no_pkexec", ENGINE)
    cmd = pre + [bash_path(), ENGINE] + list(args) + ["--lang", LANG]
    try:
        # установка пакета может идти долго на медленной сети: для неё ждём дольше, чем для остальных действий
        wait = 1800 if args and args[0] == "--smart-install" else 300
        r = subprocess.run(cmd, capture_output=True, text=True, timeout=wait)
    except (OSError, subprocess.SubprocessError) as e:
        return 1, "⚠ " + t("failed", str(e))
    out = (r.stdout or "") + (("\n" + r.stderr) if r.stderr.strip() else "")
    if pre and r.returncode == 126:
        return 126, "⚠ " + t("cancelled")
    if pre and r.returncode == 127 and not out.strip():
        return 127, "⚠ " + t("denied")
    return r.returncode, out.strip()


def version_tuple(v):
    return tuple(int(x) for x in re.findall(r"\d+", v or "0")[:4])


def install_state(kv):
    """Стоит ли программа: none — нет, same — открыта та же версия, old — стоит более старая (нужна кнопка «Обновить»), newer — более новая"""
    if kv.get("installed") != "1":
        return "none"
    iv = kv.get("installed_version", "")
    if iv == VERSION or not iv:
        return "same"
    return "old" if version_tuple(iv) < version_tuple(VERSION) or VERSION == "dev" else "newer"


def uninstall_needs_root(kv):
    """Пароль нужен, если программа стоит в системе или перед удалением надо вернуть (либо проверить) настройки"""
    return kv.get("install_scope") == "system" or kv.get("changed") in ("1", "?")


def issue_url(gpu=""):
    """Форма «Ошибка» на GitHub (.github/ISSUE_TEMPLATE/bug_report.yml): версия, система и железо уже заполнены."""
    from urllib.parse import quote
    deck = deck_model()
    hw = " · ".join(x for x in (gpu or "", cpu_name() or "", deck or ("laptop" if battery_dir() else "desktop")) if x)
    return ("https://github.com/%s/issues/new?template=bug_report.yml&title=%s&version=%s&system=%s&hardware=%s" %
            (REPO, quote("[Bug] %s (Linux): " % VERSION), quote(VERSION), quote("Steam Deck (SteamOS)" if deck else "Linux"), quote(hw)))


def latest_release():
    req = urllib.request.Request("https://api.github.com/repos/%s/releases/latest" % REPO, headers={"User-Agent": "game-optimizer-linux", "Accept": "application/vnd.github+json"})
    with urllib.request.urlopen(req, timeout=15) as r:
        d = json.loads(r.read().decode("utf-8"))
    return d.get("tag_name", "").lstrip("v"), d.get("html_url", "https://github.com/%s/releases/latest" % REPO)


# ------------------------------------------------------------------ самопроверка без окна
def selftest():
    ok = [0, 0]

    def check(cond, name):
        ok[0 if cond else 1] += 1
        print(("PASS  " if cond else "FAIL  ") + name)

    for k, v in TX.items():
        n = [s.count("%s") for s in v]
        if len(v) != len(LANGS) or not all(v) or len(set(n)) != 1:
            check(False, "text %s: %d languages, same %%s" % (k, len(LANGS)))
    check(True, "texts: %d keys in %d languages" % (len(TX), len(LANGS)))
    u = issue_url("NVIDIA GeForce RTX 5070")
    check(u.startswith("https://github.com/%s/issues/new?template=bug_report.yml&" % REPO) and "&version=" in u and "&system=Linux&" in u and "RTX%205070" in u,
          "report opens the GitHub bug form: " + u)
    check(version_tuple("1.8") > version_tuple("1.7.93") and version_tuple("v1.10") > version_tuple("1.9.5"), "version compare")
    global VERSION
    opened, VERSION = VERSION, "1.8.42"
    states = [install_state(dict(installed="1", installed_version=v)) for v in ("1.8.42", "1.8.41", "1.8.43", "1.9")] + [install_state({"installed": "0"}), install_state({})]
    VERSION = opened
    check(states == ["same", "old", "newer", "newer", "none", "none"], "update: the button appears for an older installed version only (%s)" % states)
    roots = [uninstall_needs_root(k) for k in ({"install_scope": "system"}, {"install_scope": "user", "changed": "1"}, {"install_scope": "user", "changed": "?"}, {"install_scope": "user", "changed": "0"})]
    check(roots == [True, True, True, False], "uninstall: the password is asked whenever settings must be restored or checked")
    check(pc_model() != t("unknown"), "pc model: " + pc_model())
    check(all(len(x.split(" — ")) == 2 for x in TX["gpu_sleep"]), "texts: «asleep — saving battery» splits into the tile's two lines")
    check(cpu_name() != t("unknown"), "cpu: " + cpu_name())
    m = meminfo()
    check(m.get("MemTotal", 0) > 0, "meminfo: " + human(m.get("MemTotal", 0)))
    check(storage() != t("unknown"), "storage: " + storage())
    check(bool(os_name()), "os: " + os_name())
    sm = Sampler()
    sm.sample()
    time.sleep(0.3)
    s = sm.sample()
    check(s["cpu"] is not None and 0 <= s["cpu"] <= 100, "cpu load: %s" % s["cpu"])
    check(s["ram_pct"] is not None, "ram: %s%%" % fmt(s["ram_pct"], 0))
    rx, tx = net_totals()
    check(rx >= 0, "net totals: %s / %s" % (human(rx), human(tx)))
    check(s["procs"] > 0, "processes: %d" % s["procs"])
    kv = engine_kv()
    check(kv.get("version") is not None, "engine status: " + ", ".join("%s=%s" % (k, kv[k]) for k in ("gpu", "gpu_name", "bat", "charge_kind", "changed") if k in kv))
    if R:   # подменённая система: можно проверить и действия
        code, out = run_engine(["--game"])
        check(code == 0 and rd("/sys/firmware/acpi/platform_profile") == "performance", "game mode applied (%d)" % code)
        code, out = run_engine(["--restore"])
        check(code == 0 and rd("/sys/firmware/acpi/platform_profile") == "balanced", "restored (%d)" % code)
        code, out = run_engine(["--charge-limit", "80"])
        b = battery_dir()
        check(code == 0 and b and rd(b + "/charge_control_end_threshold") == "80", "charge limit 80 (%d)" % code)
        run_engine(["--restore"])
    # датчики на подменённой системе (тест U в test-linux.sh): температуры, вентилятор, напряжение, частоты, RAPL, Wi-Fi, батарея, песочница
    if R and os.path.isdir(P("/sys/class/hwmon/hwmon0")):
        def by_key(groups):
            return {x["key"]: x for g in groups for x in g["rows"]}
        check(cpu_temp() == 52.0, "sensors: CPU temperature is the coretemp package (%s)" % cpu_temp())
        check(cpu_mhz_list() == [3000.0, 2100.0], "sensors: CPU clocks from cpufreq (%s)" % cpu_mhz_list())
        sr = SensorReader()
        r1 = by_key(sr.read({"cpu": 12.0}))
        check(abs(r1["hw:hwmon0:temp1"]["value"] - 52.0) < 1e-9 and r1["hw:hwmon0:temp1"]["label"] == "Package id 0", "sensors: coretemp package row")
        check(abs(r1["hw:hwmon1:temp1"]["value"] - 41.85) < 1e-9, "sensors: NVMe temperature (%s)" % r1["hw:hwmon1:temp1"]["value"])
        check(abs(r1["hw:hwmon2:fan1"]["value"] - 1180.0) < 1e-9 and r1["hw:hwmon2:fan1"]["kind"] == "rpm", "sensors: fan speed in rpm")
        check(abs(r1["hw:hwmon2:in0"]["value"] - 1.04) < 1e-9, "sensors: voltage in volts")
        check(abs(r1["zone:thermal_zone0"]["value"] - 27.8) < 1e-9, "sensors: ACPI thermal zone")
        check(abs(r1["cpu:freq_avg"]["value"] - 2550.0) < 1e-9 and abs(r1["cpu:freq_max"]["value"] - 3000.0) < 1e-9, "sensors: clock average and maximum")
        check(r1["bat:charge"]["value"] == 76.0, "sensors: battery charge from sysfs")
        check(any(g["key"] == "hw:cpu" and g["rows"] for g in hw_groups()), "hardware: CPU group with rows")
        check(sandbox_name() == "Flatpak", "sensors: sandbox marker is found (%s)" % sandbox_name())
        # второй замер через полсекунды: мощность процессора (RAPL) и скорость Wi-Fi — по разнице счётчиков
        with open(P("/sys/class/powercap/intel-rapl:0/energy_uj"), "w") as f:
            f.write("1025000000")
        with open(P("/proc/net/dev"), "w") as f:
            f.write("Inter-|   Receive\n face |bytes\n  wlan0: 2001000 0 0 0 0 0 0 0 5000 0 0 0 0 0 0 0\ndocker0: 9000 0 0 0 0 0 0 0 9000 0 0 0 0 0 0 0\n")
        time.sleep(0.5)
        r2 = by_key(sr.read({"cpu": 12.0}))
        w2 = r2.get("rapl:intel-rapl:0", {}).get("value")
        check(w2 is not None and 0 < w2 < 300, "sensors: CPU power from RAPL energy (%s W)" % w2)
        d2 = r2.get("net:wlan0:down", {}).get("value")
        check(d2 is not None and d2 > 0, "sensors: Wi-Fi download speed from counters (%s)" % d2)
        check(not any("docker0" in k for k in r2), "sensors: virtual adapter docker0 is not counted")
        # сведения о железе и система на подменённой системе (тест U): микрокод, NVIDIA VBIOS и лимиты, интерфейс и раздел диска, MTU, размер экрана по EDID, песочница
        edid = bytearray(128)
        edid[0:8] = b"\x00\xff\xff\xff\xff\xff\xff\x00"
        edid[8], edid[9] = 0x04, 0x69                  # производитель ACI
        edid[21], edid[22] = 60, 34                    # размер экрана, см
        edid[54:72] = b"\x00\x00\x00\xfc\x00" + b"ROG XG27UQ\n  "
        with open(P("/sys/class/drm/card1-DP-1/edid"), "wb") as f:
            f.write(bytes(edid))
        hwg = {g["key"]: g for g in hw_groups()}
        def hwv(gkey, suffix):
            for x in hwg.get(gkey, {}).get("rows", []):
                if x["key"].endswith(suffix):
                    return x["note"]
            return None
        check(hwv("hw:cpu", ":micro") == "0x114", "hardware: CPU microcode (%s)" % hwv("hw:cpu", ":micro"))
        check(hwv("hw:cpu", ":family") == "6 / 197 / 2", "hardware: CPU family / model / stepping (%s)" % hwv("hw:cpu", ":family"))
        check(hwv("hw:disk:nvme0n1", ":iface") == "NVMe (PCIe)", "hardware: disk interface (%s)" % hwv("hw:disk:nvme0n1", ":iface"))
        check(hwv("hw:disk:nvme0n1", ":sched") == "none", "hardware: disk scheduler (%s)" % hwv("hw:disk:nvme0n1", ":sched"))
        check(hwv("hw:disk:nvme0n1", ":parts") == "2", "hardware: disk partitions (%s)" % hwv("hw:disk:nvme0n1", ":parts"))
        check(hwv("hw:disk:nvme0n1", ":root") == "nvme0n1p2 · ext4", "hardware: system partition and filesystem (%s)" % hwv("hw:disk:nvme0n1", ":root"))
        check(hwv("hw:net:wlan0", ":mtu") == "1500", "hardware: network MTU (%s)" % hwv("hw:net:wlan0", ":mtu"))
        gpus = [k for k in hwg if k.startswith("hw:gpu:")]
        check(bool(gpus) and hwv(gpus[0], ":vbios") == "96.07.00.00.00", "hardware: NVIDIA VBIOS (%s)" % (hwv(gpus[0], ":vbios") if gpus else "no gpu"))
        check(bool(gpus) and (hwv(gpus[0], ":plimit") or "").startswith("125"), "hardware: NVIDIA power limit range (%s)" % (hwv(gpus[0], ":plimit") if gpus else ""))
        disps = [k for k in hwg if k.startswith("hw:disp:")]
        check(bool(disps) and (hwv(disps[0], ":size") or "").startswith("27"), "hardware: screen size from EDID (%s)" % (hwv(disps[0], ":size") if disps else ""))
        check(bool(disps) and hwv(disps[0], ":maker") == "ACI", "hardware: manufacturer code from EDID (%s)" % (hwv(disps[0], ":maker") if disps else ""))
        check(hwv("hw:sys", ":sandbox") == "Flatpak", "hardware: sandbox shown in the system group (%s)" % hwv("hw:sys", ":sandbox"))
        check(abs(r1["sys:load1"]["value"] - 0.52) < 1e-9 and proc_count() > 0, "live: load average and process count")
        check(r1["cpu:gov"]["note"] == "powersave" and r1["cpu:epp"]["note"] == "balance_performance", "live: CPU governor and energy profile (%s / %s)" % (r1["cpu:gov"]["note"], r1["cpu:epp"]["note"]))
        check(r1["cpu:turbo"]["note"] == t("on"), "live: turbo boost on (%s)" % r1["cpu:turbo"]["note"])
        check(abs(r1["net:wlan0:quality"]["value"] - 70.0) < 1e-9 and abs(r1["net:wlan0:signal"]["value"] + 52.0) < 1e-9, "live: Wi-Fi quality and signal level")
        check(r1["net:wlan0:state"]["note"] == L4("подключено", "підключено", "connected", "verbunden"), "live: Wi-Fi link state")
        check(hwv("hw:disk:nvme0n1", ":state") == L4("работает", "працює", "working", "läuft"), "hardware: SSD state from sysfs (%s)" % hwv("hw:disk:nvme0n1", ":state"))
        check(hwv("hw:disk:nvme0n1", ":trim") == L4("поддерживается", "підтримується", "supported", "unterstützt"), "hardware: SSD TRIM support (%s)" % hwv("hw:disk:nvme0n1", ":trim"))
        check(hwv("hw:disk:nvme0n1", ":wcache") == L4("включён", "увімкнено", "on", "an"), "hardware: SSD write cache (%s)" % hwv("hw:disk:nvme0n1", ":wcache"))
        check((hwv("hw:disk:nvme0n1", ":health") or "").startswith("97"), "hardware: SSD health from SMART (%s)" % hwv("hw:disk:nvme0n1", ":health"))
        check(hwv("hw:disk:nvme0n1", ":hours") == "2345", "hardware: SSD power-on hours (%s)" % hwv("hw:disk:nvme0n1", ":hours"))
        check((hwv("hw:disk:nvme0n1", ":written") or "").startswith("5"), "hardware: SSD total written (%s)" % hwv("hw:disk:nvme0n1", ":written"))
        check(hwv("hw:disk:nvme0n1", ":smartok") == L4("в норме", "у нормі", "passed", "bestanden"), "hardware: SMART status (%s)" % hwv("hw:disk:nvme0n1", ":smartok"))
        check((hwv("hw:bat", ":health") or "").startswith("88"), "hardware: battery health from capacity (%s)" % hwv("hw:bat", ":health"))
        check(battery_wear_health(51, 50) == (0.0, 100.0) and battery_wear_health(44, 50) == (12.0, 88.0) and battery_wear_health(0, 50) == (None, None),
              "battery: wear is never negative and health never above 100 %")
        check("bat:state" in r1 and r1["bat:state"]["note"].startswith("88"), "live: battery condition (%s)" % (r1["bat:state"]["note"] if "bat:state" in r1 else "none"))

    # SMART: разбор JSON smartctl и вывода --smart-read (без настоящего диска)
    smart_sample = '{"smart_status":{"passed":true},"nvme_smart_health_information_log":{"percentage_used":3,"power_on_hours":2345,"data_units_written":9765625}}'
    sm = smart_parse_output("=== DISK nvme0n1 ===\n" + smart_sample + "\n\n=== DISK sdb ===\nnot json\n")
    check(sm.get("nvme0n1", {}).get("health") == 97 and sm["nvme0n1"].get("hours") == 2345 and sm["nvme0n1"].get("passed") is True,
          "smart: NVMe JSON parsed (health, hours, status)")
    check("sdb" not in sm, "smart: a piece that is not JSON is skipped")
    noisy = smart_parse_output("=== DISK nvme0n1 ===\n" + smart_sample + "\n\nbash: warning: setlocale: LC_ALL: cannot change locale (en_US.UTF-8)\n=== DISK sdc ===\n0 errors\n")
    check(noisy == sm, "smart: a warning printed after a disk does not hide its data")
    check([n for n in ("nvme0n1", "nvme0c0n1", "nvme1c33n1", "sda", "mmcblk0", "mmcblk0boot0", "loop3") if not VIRT_DISK.search(n)] == ["nvme0n1", "sda", "mmcblk0"],
          "disks: the hidden second path to an NVMe drive is not one more drive")
    check(abs(sm["nvme0n1"]["written_tb"] - 5.0) < 1e-6, "smart: data units written converted to TB (5.0)")
    ata_sample = '{"smart_status":{"passed":false},"ata_smart_attributes":{"table":[{"name":"Power_On_Hours","value":90,"raw":{"string":"1234"}},{"name":"Percent_Lifetime_Remain","value":42}]}}'
    ad = smart_from_json(json.loads(ata_sample))
    check(ad.get("health") == 42 and ad.get("hours") == 1234 and ad.get("passed") is False, "smart: ATA attributes parsed (life left, hours, warning)")
    check(smart_from_json({}) == {"denied": True} and "97%" in smart_summary_text(sm), "smart: no data means denied; summary shows the health")
    check(smart_from_json({"nvme_smart_health_information_log": {"percentage_used": 130}})["health"] == 0, "smart: a worn-out drive is 0 %, not less")
    table = {"ata_smart_attributes": {"table": [{"name": "Power_On_Hours", "raw": {"string": "1234h+56m+07.890s"}}]}}
    check(smart_from_json(table)["hours"] == 1234 and smart_from_json(dict(table, power_on_time={"hours": 4321}))["hours"] == 4321, "smart: hours of a drive that writes them as «1234h+56m»")
    check(journal_bytes("Archived and active journals take up 1.2G in the file system.") == 1.2 * 1024 ** 3 and journal_bytes("take up 16.0M in") == 16 * 1048576 and
          journal_bytes("take up 0B in") == 0 and journal_bytes("") == 0, "state: journal size is read in bytes")
    if R:
        made = []

        def rd_all(path):
            try:
                with open(P(path), encoding="utf-8") as f:
                    return f.read()
            except OSError:
                return None

        def put(path, text):
            full = P(path)
            os.makedirs(os.path.dirname(full), exist_ok=True)
            with open(full, "w", encoding="utf-8") as f:
                f.write(text)

        # «Очистка»: компьютер выдуманный — рабочий стол Cinnamon без служб systemd, браузер с вкладками, Discord из Flatpak, игра из Steam
        def proc(pid, name, parent, mb, cgroup="/user.slice/user-1000.slice/session-2.scope", uid=None):
            made.append("/proc/%d" % pid)
            put("/proc/%d/status" % pid, "Name:\t%s\nPPid:\t%d\nUid:\t%d\t0\t0\t0\nVmRSS:\t%d kB\n" % (name, parent, os.getuid() if uid is None else uid, mb * 1024))
            put("/proc/%d/cgroup" % pid, "0::%s\n" % cgroup)
        n = 5000000      # таких номеров у настоящих процессов не бывает
        app = "/user.slice/user-1000.slice/user@1000.service/app.slice/"
        for row in (("cinnamon-sessio", 1, 60), ("cinnamon", n + 1, 500), ("xfwm4", n + 1, 90), ("firefox", n + 2, 400), ("Isolated Web Co", n + 4, 300), ("WebExtensions", n + 5, 100),
                    ("bwrap", n + 2, 60), ("Discord", n + 7, 350), ("steam", n + 2, 200), ("reaper", n + 9, 50), ("bwrap", n + 10, 50), ("Game.exe", n + 11, 6000),
                    ("evolution-sourc", 1, 80, app + "evolution-source-registry.service"), ("syncthing", 1, 120, "/system.slice/syncthing@me.service"),
                    ("telegram-deskto", 1, 250, app + "app-org.telegram.desktop@abc.service"), ("calc", n + 2, 20), ("mysqld", 1, 700, "/", os.getuid() + 1),
                    ("xdg-desktop-por", 1, 90), ("konsole", n + 2, 90), ("bash", n + 19, 60), ("node", n + 20, 200)):
            proc(n + 1 + len(made), *row)
        got = [(a[1], round(a[3] / 1048576)) for a in user_apps() if int(a[0]) > n]
        check(got == [("firefox", 800), ("Discord", 350), ("telegram-deskto", 250), ("node", 200)],
              "cleanup: whole programs only, no desktop, services, terminal, Steam or its game (%s)" % got)
        child = subprocess.Popen(["sleep", "30"])
        me = [(str(child.pid), "sleep")]
        proc(child.pid, "sleep", 1, 1)
        close_procs([(str(child.pid), "other")])
        time.sleep(0.2)
        untouched = child.poll() is None and still_running(me) == me
        close_procs(me)
        try:
            child.wait(timeout=5)
        except subprocess.TimeoutExpired:
            child.kill()
        check(untouched and child.returncode == -signal.SIGTERM, "cleanup: only the ticked program gets the request to close, not another one with its number")
        for d in made:
            shutil.rmtree(P(d), ignore_errors=True)
        check(still_running(me) == [], "cleanup: a program that is gone counts as closed")

        # VPN, LVM и шифрование: байты уже посчитаны на настоящем адаптере и диске
        saved = {p: rd_all(p) for p in ("/proc/net/dev", "/proc/diskstats")}
        put("/proc/net/dev", "Inter-|\n face |bytes\nenp9s9: 1000 1 0 0 0 0 0 0 500 1 0 0 0 0 0 0\n   wg0: 900 1 0 0 0 0 0 0 400 1 0 0 0 0 0 0\n")
        without_sys = net_totals() if not net_real() else None
        put("/sys/class/net/enp9s9/device/uevent", "")
        os.makedirs(P("/sys/class/net/wg0"), exist_ok=True)
        check(net_totals() == (1000, 500) and without_sys in (None, (1900, 900)), "net: VPN traffic is not counted twice (%s / %s)" % (net_totals(), without_sys))
        put("/proc/diskstats", "259 0 nvme9n1 1 0 2000 1 1 0 1000 1 0 1 1\n254 0 dm-9 1 0 2000 1 1 0 1000 1 0 1 1\n9 0 md9 1 0 2000 1 1 0 1000 1 0 1 1\n")
        for n in ("nvme9n1", "dm-9", "md9"):
            put("/sys/block/%s/size" % n, "1000")
        check(disk_bytes() == (2000 * 512, 1000 * 512), "disk: encryption, LVM and RAID are not counted on top of the drive (%s)" % (disk_bytes(),))
        for n in ("/sys/class/net/enp9s9", "/sys/class/net/wg0", "/sys/block/nvme9n1", "/sys/block/dm-9", "/sys/block/md9"):
            shutil.rmtree(P(n), ignore_errors=True)
        for p, text in saved.items():
            if text is None:
                os.remove(P(p))
            else:
                put(p, text)

        # название Radeon — по списку libdrm: product_name у обычных карт пустой
        put("/usr/share/libdrm/amdgpu.ids", "# List\n1.0.0\n163F,\tAE,\tAMD Custom GPU 0405\n7481,   C7,     AMD Steam Machine\n747E,\tC8,\tAMD Radeon RX 7800 XT\n")
        names = []
        for dev, revision in (("0x747e", "0xc8"), ("0x7481", "0xc7"), ("0x163f", "0xae"), ("0x1234", "0x01")):
            put("/test-gpu/device", dev)
            put("/test-gpu/revision", revision)
            names.append(amd_name("/test-gpu"))
        check(names == ["AMD Radeon RX 7800 XT", "AMD Steam Machine", "AMD Radeon", "AMD Radeon"], "graphics card: Radeon names (%s)" % names)
        shutil.rmtree(P("/test-gpu"), ignore_errors=True)

        # драйвер NVIDIA молчит: его ошибка — не название видеокарты
        smi = P("/bin/nvidia-smi")
        if os.path.exists(smi) and shutil.which("nvidia-smi") == smi:
            os.rename(smi, smi + ".real")
            put("/bin/nvidia-smi", "#!/bin/sh\necho 'Failed to initialize NVML: Driver/library version mismatch'\nexit 18\n")
            os.chmod(smi, 0o755)
            silent = Sampler().sample()
            facts = nvidia_facts(), nvidia_limits()
            os.replace(smi + ".real", smi)
            check(silent.get("gpu_name") is None and silent["gpu_kind"] in ("none", "sleep") and facts == ({}, {}), "graphics card: an error of the NVIDIA driver is not a name (%s)" % silent.get("gpu_name"))

        # «Кто нагружает»: доля от всего процессора, как у общей загрузки
        ticks = os.sysconf("SC_CLK_TCK") * (os.cpu_count() or 1)
        top = Sampler()
        for used in (100, 100 + ticks // 2):
            put("/proc/5999999/stat", "5999999 (load test) S 1 1 1 0 -1 0 0 0 0 0 %d 0 0 0 20 0 1 0 1 1 1" % used)
            rows = {r[0]: r[1] for r in top.top_procs(1.0)}
        check(abs(rows.get("load test", 0) - 50.0) < 1.0, "top: half of the whole processor is 50 %% (%s)" % rows.get("load test"))
        shutil.rmtree(P("/proc/5999999"), ignore_errors=True)

        # подкачка: в сжатой памяти число не уменьшаем
        kinds = []
        for line in ("/dev/zram0 partition 8000000 0 100", "/dev/nvme0n1p3 partition 8000000 0 -2", ""):
            put("/proc/swaps", "Filename Type Size Used Priority\n" + line + "\n")
            kinds.append(swap_kind())
        check(kinds == ["zram", "disk", "none"], "swap: compressed memory, a drive and no swap are told apart (%s)" % kinds)

        # батарея, которая считает заряд, а не энергию (так бывает на Steam Deck и многих ноутбуках)
        for name, v in (("charge_full", 5000000), ("charge_full_design", 6000000), ("voltage_min_design", 7700000)):
            put("/test-battery/" + name, str(v))
        full, design = battery_capacity("/test-battery")
        check(abs(full - 38.5) < 1e-6 and abs(design - 46.2) < 1e-6, "hardware: capacity of a battery that counts charge (%s / %s)" % (full, design))

        # спящую видеокарту датчики не будят
        put("/sys/class/hwmon/hwmon9/name", "amdgpu")
        seen = []
        for state in ("suspended", "active"):
            put("/sys/class/hwmon/hwmon9/device/power/runtime_status", state)
            seen.append(any(name == "amdgpu" for name, _ in hwmon_chips()))
        check(seen == [False, True], "sensors: a sleeping graphics card is not woken up")
        for d in ("/test-battery", "/sys/class/hwmon/hwmon9"):
            shutil.rmtree(P(d), ignore_errors=True)

        # видеокарта ноутбука: работающую опрашиваем как обычно, без нагрузки — даём уснуть, спящую не будим. Время выдуманное
        smi = P("/bin/nvidia-smi")
        if os.path.exists(smi) and shutil.which("nvidia-smi") == smi:
            os.rename(smi, smi + ".real")
            put("/bin/nvidia-smi", '#!/bin/sh\necho x >> "%s"\necho "NVIDIA GeForce RTX 5070 Laptop GPU, 45, $(cat "%s"), 9.5, 115, 300, 8188, 210, 30"\n' % (P("/test-calls"), P("/test-load")))
            os.chmod(smi, 0o755)
            dev = "/sys/bus/pci/devices/0000:99:00.0"
            put(dev + "/vendor", "0x10de")
            put(dev + "/class", "0x030000")
            calls = lambda: (rd_all("/test-calls") or "").count("x")

            def watch(seconds, control="auto", screen="disabled", load="0", state="active"):
                """Сколько раз за эти секунды спросили карту — по секундам: {секунда: ответ окна} и номера секунд с вопросом."""
                put(dev + "/power/control", control)
                put(dev + "/power/runtime_status", state)
                put(dev + "/drm/card9/card9-eDP-1/enabled", screen)
                asked = []
                for _ in range(seconds):
                    clock[0] += 1
                    put("/test-load", load)
                    n = calls()
                    got = w.nvidia_latest(clock[0])
                    while w.nv_busy:
                        time.sleep(0.01)
                    if calls() > n:
                        asked.append(int(clock[0]))
                return asked, got

            others = [d for d in nvidia_devs() if not d.endswith("0000:99:00.0")]
            clock = [1000.0]
            w = Sampler()
            w.clock = lambda: clock[0]
            busy, _ = watch(60, load="60")
            desk, _ = watch(60, control="on")
            wired, _ = watch(60, screen="enabled")
            check(not others and len(busy) == len(desk) == len(wired) == 30, "laptop card: a busy card, a desktop one and one with a screen are read as before (%d, %d, %d)" % (len(busy), len(desk), len(wired)))
            idle, got = watch(60)
            gaps = [b - a for a, b in zip(idle, idle[1:])]
            check(max(gaps) >= GpuRest.PAUSE and idle[0] + GpuRest.IDLE <= idle[gaps.index(max(gaps))] and got.get("util") == 0 and w.gpu_rest() == w.nv_rest.quiet(clock[0]),
                  "laptop card: after %d s without load it is left alone for %d s (%s)" % (GpuRest.IDLE, GpuRest.PAUSE, gaps))
            for _ in range(60):
                if w.nv_rest.until - clock[0] > 6:      # до конца паузы ещё далеко
                    break
                watch(1)
            fell, got = watch(1, state="suspended")
            check(fell == [] and got == {"sleep": True} and not w.gpu_rest(), "laptop card: it falls asleep, and the window says so at once (%s)" % got)
            woke, got = watch(4, load="80")
            check(len(woke) == 2 and got.get("util") == 80, "laptop card: a game wakes it up, and the numbers are back at once")
            menu, _ = watch(15)
            check(len(menu) >= 7, "laptop card: a loading screen in a game is not taken for idling (%d)" % len(menu))
            slept, _ = watch(60, state="suspended")
            check(slept == [], "laptop card: a sleeping card is never woken up (%s)" % slept)
            os.replace(smi + ".real", smi)
            shutil.rmtree(P(dev), ignore_errors=True)
            for p in ("/test-calls", "/test-load"):
                os.remove(P(p))
        kv_old, kv_new = {"gpu": "nvidia", "gpu_cur": "80", "bat_cap": "70"}, {"gpu": "rest", "bat_cap": "69"}
        check(keep_gpu(kv_old, kv_new) == {"gpu": "nvidia", "gpu_cur": "80", "bat_cap": "69"} and keep_gpu(kv_old, {"gpu": "sleep"}) == {"gpu": "sleep"}, "laptop card: while it is left alone, the engine's last answer about it stays")
        check(engine_kv(True).get("gpu") == "rest" and engine_kv().get("gpu") not in (None, "rest"), "laptop card: the engine leaves it alone when asked to")
        global ENGINE
        real, gone = ENGINE, {"installed": "1", "gpu": "nvidia"}
        kept = fresh_kv(gone, {})
        ENGINE = real + ".gone"
        check(kept == gone and fresh_kv(gone, {}) == {} and fresh_kv(gone, {"installed": "0"}) == {"installed": "0"}, "state: no answer from the engine keeps the old one, a removed program does not")
        ENGINE = real

        # то же для Radeon: её датчики — файлы
        card = "/sys/class/drm/card9/device"
        for name, v in (("vendor", "0x1002"), ("power/control", "auto"), ("power/runtime_status", "active"), ("gpu_busy_percent", "0"), ("mem_info_vram_total", "8589934592"),
                        ("mem_info_vram_used", "1000"), ("hwmon/hwmon9/temp1_input", "41000"), ("hwmon/hwmon9/power1_average", "7000000")):
            put(card + "/" + name, v)
        clock, w, seen = [1000.0], Sampler(), []
        w.clock = lambda: clock[0]
        for sec in range(GpuRest.IDLE + GpuRest.PAUSE + 2):
            put(card + "/hwmon/hwmon9/temp1_input", str(sec * 1000))      # по температуре видно, в какую секунду датчик читали
            seen.append(int(w.amd_latest(card)["gpu_temp"]))
            clock[0] += 1
        check(seen == list(range(GpuRest.IDLE + 1)) + [GpuRest.IDLE] * (GpuRest.PAUSE - 1) + [GpuRest.IDLE + GpuRest.PAUSE] * 2 and w.amd["gpu_vram_total"] == 8589934592 and w.amd["gpu_power"] == 7,
              "laptop card: an idle Radeon is left alone too (%s)" % seen[GpuRest.IDLE - 1:])
        put("/sys/class/hwmon/hwmon9/name", "amdgpu")
        put("/sys/class/hwmon/hwmon9/temp1_input", "50000")
        put("/sys/class/hwmon/hwmon9/device/power/control", "auto")
        reader, temps = SensorReader(), []
        reader.hw_started = True
        for rest, v in ((False, "50000"), (True, "60000"), (False, "70000")):
            put("/sys/class/hwmon/hwmon9/temp1_input", v)
            rows = [r for g in reader.read({"gpu_kind": "amd", "gpu_rest": rest}) if g["key"] == "gpu" for r in g["rows"] if r["key"] == "hw:hwmon9:temp1"]
            temps.append(rows[0]["value"] if rows else None)
        check(temps == [50, 50, 70], "laptop card: the sensor window leaves it alone too (%s)" % temps)
        for d in ("/sys/class/drm/card9", "/sys/class/hwmon/hwmon9"):
            shutil.rmtree(P(d), ignore_errors=True)

        # плитки и строки называем потоками, если их больше, чем ядер
        saved, words = rd_all("/proc/cpuinfo"), []
        for ids in ("0 0 1 1", "0 1 2 3", ""):
            put("/proc/cpuinfo", "\n\n".join("processor\t: %d\nphysical id\t: 0%s" % (i, "\ncore id\t\t: " + c if c else "") for i, c in enumerate(ids.split() or [""] * 4)) + "\n")
            per_thread.cache_clear()
            words.append(per_thread())
        if saved is None:
            os.remove(P("/proc/cpuinfo"))
        else:
            put("/proc/cpuinfo", saved)
        per_thread.cache_clear()
        check(words == [True, False, False], "cores: called threads only when there are more of them than cores (%s)" % words)

        # запись датчиков: названия и дроби на языке программы
        os.environ["GO_LOG_DIR"] = P("/test-log")
        log = SensorLog()
        log.start({"cpu": 12.5, "core_ids": [0, 2], "cores": [10.0, 20.0]})
        log.write({"cpu": 12.5, "core_ids": [0, 2], "cores": [10.0, 20.25]})
        log.stop()
        with open(log.path, encoding="utf-8-sig") as f:
            head, line = [x.rstrip("\r\n").split(";") for x in f.readlines()]
        dot = "." if LANG == "en" else ","
        check(head[0] == LOG_TIME[IDX] and head[1] == LOG_COLS[0][1][IDX] and head[-1].startswith(t("thread" if per_thread() else "core") + " 3,") and len(head) == len(line) and
              line[1] == "12" + dot + "5" and line[2] == "" and line[-1] == "20" + dot + "25", "log: columns and numbers follow the language (%s | %s)" % (";".join(head[:2]), ";".join(line)))
        shutil.rmtree(P("/test-log"), ignore_errors=True)
        del os.environ["GO_LOG_DIR"]
    print("PASSED: %d  FAILED: %d" % (ok[0], ok[1]))
    return 0 if ok[1] == 0 else 1


# ------------------------------------------------------------------ датчики: всё, что видно через /sys и /proc (окно «Все датчики»)
CPU_CHIPS = ("coretemp", "k10temp", "zenpower", "cpu_thermal", "x86_pkg_temp")
GPU_CHIPS = ("amdgpu", "radeon", "nouveau", "i915", "xe")
DISK_CHIPS = ("nvme", "drivetemp")
NET_CHIP_RE = re.compile(r"^(iwlwifi|ath|rtw|mt7|r8169|r8125|e1000|igc|ixgbe|tg3|bnxt)")
HWMON_SPEC = (
    ("temp", r"temp(\d+)_input", 1000.0, "temp"),          # миллиградусы → °C
    ("fan", r"fan(\d+)_input", 1.0, "rpm"),                 # об/мин
    ("in", r"in(\d+)_input", 1000.0, "volt"),               # милливольты → В
    ("power", r"power(\d+)_(?:average|input)", 1000000.0, "watt"),   # микроватты → Вт
    ("freq", r"freq(\d+)_input", 1000000.0, "mhz"),         # герцы → МГц
)
UNIT_SYM = {
    "ru": {"rpm": "об/мин", "V": "В", "W": "Вт", "MHz": "МГц"},
    "uk": {"rpm": "об/хв", "V": "В", "W": "Вт", "MHz": "МГц"},
    "en": {"rpm": "RPM", "V": "V", "W": "W", "MHz": "MHz"},
    "de": {"rpm": "U/min", "V": "V", "W": "W", "MHz": "MHz"},
}


def unit_sym(name):
    return UNIT_SYM[LANG][name]


def L4(ru, uk, en, de):
    """Текст на языке программы: порядок ru, uk, en, de (как в TX)."""
    return (ru, uk, en, de)[IDX]


def grp(key, title, rows):
    return {"key": key, "title": title, "rows": rows}


def hw_row(key, label_text, value):
    """Строка сведений о железе: значение текстом на всю ширину (вид «info»). Нет данных — тире."""
    return {"key": key, "label": label_text, "value": None, "kind": "info", "note": value or "—"}


def dmi_text(name):
    """Строка из DMI (/sys/class/dmi/id) без заглушек вроде «To Be Filled By O.E.M.»."""
    v = rd("/sys/class/dmi/id/" + name).strip()
    if v.lower() in ("", "to be filled by o.e.m.", "default string", "system version", "not specified", "none", "unknown"):
        return ""
    return v


def join_text(*parts):
    return " · ".join(p for p in parts if p)


def driver_of(dev):
    """Имя драйвера устройства (nvidia, amdgpu, i915, iwlwifi…) по ссылке device/driver."""
    p = P(dev + "/driver")
    return os.path.basename(os.path.realpath(p)) if os.path.exists(p) else ""


def edid_name(path):
    """Имя монитора из EDID (дескриптор с тегом 0xFC). Пусто, если файла или имени нет."""
    try:
        with open(P(path), "rb") as f:
            b = f.read(256)
    except OSError:
        return ""
    for off in (54, 72, 90, 108):
        d = b[off:off + 18]
        if len(d) == 18 and d[:3] == b"\x00\x00\x00" and d[3] == 0xFC:
            return d[5:18].split(b"\n")[0].decode("ascii", "replace").strip()
    return ""


def cpu_facts():
    """Процессор из /proc/cpuinfo: физические ядра, потоки, флаги (виртуализация), модель."""
    cores, threads, flags, model = set(), 0, [], ""
    try:
        with open(P("/proc/cpuinfo"), encoding="utf-8", errors="replace") as f:
            blocks = f.read().split("\n\n")
    except OSError:
        blocks = []
    for b in blocks:
        d = {}
        for line in b.splitlines():
            k, sep, v = line.partition(":")
            if sep:
                d.setdefault(k.strip(), v.strip())
        if "processor" in d:
            threads += 1
            if "core id" in d:
                cores.add((d.get("physical id", ""), d["core id"]))
        if not flags and "flags" in d:
            flags = d["flags"].split()
        if not model and "model name" in d:
            model = d["model name"]
    return {"cores": len(cores), "threads": threads, "flags": flags, "model": model}


@functools.lru_cache(maxsize=None)      # процессор на ходу не меняется
def per_thread():
    """True — потоков больше, чем ядер (Hyper-Threading, SMT). Linux нумерует потоки, и «Ядро 12» у 8-ядерного процессора было бы неправдой."""
    c = cpu_facts()
    return 0 < c["cores"] < c["threads"]


def cpu_cache_text():
    """Кэш процессора по первому ядру: L1d, L1i, L2, L3."""
    base = "/sys/devices/system/cpu/cpu0/cache"
    try:
        idx = [d for d in os.listdir(P(base)) if d.startswith("index")]
    except OSError:
        return ""
    items = []
    for d in idx:
        lvl = rd("%s/%s/level" % (base, d)).strip()
        typ = rd("%s/%s/type" % (base, d)).strip()
        size = rd("%s/%s/size" % (base, d)).strip()
        if not lvl or not size:
            continue
        mult = 1048576 if size.endswith("M") else (1024 if size.endswith("K") else 1)
        tag = "L" + lvl + {"Data": "d", "Instruction": "i"}.get(typ, "")
        items.append((int(lvl), tag, num(size.rstrip("KMGkmg"), 0) * mult))
    return " · ".join("%s %s" % (tag, human(n)) for _, tag, n in sorted(items))


GPU_VENDOR = {"0x10de": "NVIDIA", "0x1002": "AMD", "0x8086": "Intel"}
PCIE_GEN = {"2.5": 1, "5.0": 2, "8.0": 3, "16.0": 4, "32.0": 5, "64.0": 6}


def nvidia_facts():
    """NVIDIA: название, версия драйвера, видеопамять, линк PCIe. Пусто, если карты нет или она спит (не будим).
    Поколение PCIe — наибольшее для этого компьютера: текущее без нагрузки падает до 1.0 и выглядит как поломка."""
    f = nvidia_query("name,driver_version,memory.total,pcie.link.gen.max,pcie.link.width.current")
    if not f:
        return {}
    return {"name": f[0], "driver": f[1], "vram": num(f[2], 0) * 1048576, "gen": f[3], "width": f[4]}


def board_groups():
    return [grp("hw:board", L4("Материнская плата", "Материнська плата", "Motherboard", "Mainboard"), [
        hw_row("hw:board:vendor", L4("Производитель", "Виробник", "Manufacturer", "Hersteller"), dmi_text("board_vendor") or dmi_text("sys_vendor")),
        hw_row("hw:board:board", L4("Плата", "Плата", "Board", "Platine"), dmi_text("board_name")),
        hw_row("hw:board:product", L4("Компьютер", "Комп'ютер", "Computer", "Computer"), join_text(dmi_text("sys_vendor"), dmi_text("product_name"))),
        hw_row("hw:board:bios", "BIOS", join_text(dmi_text("bios_vendor"), dmi_text("bios_version"), dmi_text("bios_date"))),
    ])]


def cpu_groups():
    ci = cpu_facts()
    cpu0 = "/sys/devices/system/cpu/cpu0/cpufreq"
    mx = num(rd(cpu0 + "/cpuinfo_max_freq"), 0)
    virt = "Intel VT-x" if "vmx" in ci["flags"] else ("AMD-V" if "svm" in ci["flags"] else L4("нет", "немає", "no", "nein"))
    short = cpu_name().split(" · ")[0] or ci["model"]
    return [grp("hw:cpu", L4("Процессор", "Процесор", "Processor", "Prozessor") + " · " + short, [
        hw_row("hw:cpu:model", L4("Модель", "Модель", "Model", "Modell"), short),
        hw_row("hw:cpu:cores", L4("Ядер / потоков", "Ядер / потоків", "Cores / threads", "Kerne / Threads"),
               "%s / %s" % (ci["cores"] or "?", ci["threads"] or os.cpu_count() or "?")),
        hw_row("hw:cpu:maxfreq", L4("Макс. частота", "Макс. частота", "Max clock", "Max. Takt"), fmt_value(mx / 1000.0, "mhz") if mx else ""),
        hw_row("hw:cpu:cache", L4("Кэш", "Кеш", "Cache", "Cache"), cpu_cache_text()),
        hw_row("hw:cpu:virt", L4("Виртуализация", "Віртуалізація", "Virtualization", "Virtualisierung"), virt),
        hw_row("hw:cpu:driver", L4("Драйвер частоты", "Драйвер частоти", "Frequency driver", "Frequenztreiber"), rd(cpu0 + "/scaling_driver").strip()),
        hw_row("hw:cpu:arch", L4("Архитектура", "Архітектура", "Architecture", "Architektur"), os.uname().machine),
        hw_row("hw:cpu:micro", L4("Микрокод", "Мікрокод", "Microcode", "Microcode"), cpu_ids().get("microcode", "")),
        hw_row("hw:cpu:family", L4("Семейство / модель / степпинг", "Родина / модель / степінг", "Family / model / stepping", "Familie / Modell / Stepping"),
               " / ".join(x for x in (cpu_ids().get("cpu family", ""), cpu_ids().get("model", ""), cpu_ids().get("stepping", "")) if x)),
    ])]


def mem_groups():
    return [grp("hw:mem", L4("Память · модули", "Пам'ять · модулі", "Memory · modules", "Arbeitsspeicher · Module"), [
        hw_row("hw:mem:modules", L4("Тип, частота, слоты", "Тип, частота, слоти", "Type, speed, slots", "Typ, Takt, Steckplätze"),
               L4("нужны права администратора: sudo dmidecode -t memory", "потрібні права адміністратора: sudo dmidecode -t memory",
                  "needs admin rights: sudo dmidecode -t memory", "Administratorrechte nötig: sudo dmidecode -t memory")),
    ])]


def gpu_groups():
    out = []
    try:
        cards = sorted(c for c in os.listdir(P("/sys/class/drm")) if re.match(r"^card\d+$", c))
    except OSError:
        return out
    nv = None
    for c in cards:
        dev = "/sys/class/drm/%s/device" % c
        vendor = GPU_VENDOR.get(rd(dev + "/vendor").strip().lower())
        if not vendor:
            continue
        name = amd_name(dev) if vendor == "AMD" else rd(dev + "/product_name")
        drv = driver_of(dev)
        vram = num(rd(dev + "/mem_info_vram_total"), 0)
        if vendor == "NVIDIA":
            if nv is None:
                nv = nvidia_facts()
            name = nv.get("name") or name
            drv = join_text(drv or "nvidia", nv.get("driver", ""))
            vram = nv.get("vram") or vram
            gen = nv.get("gen") if (nv.get("gen") or "").isdigit() else None
            width = nv.get("width") if (nv.get("width") or "").isdigit() else None
        else:
            speed = rd(dev + "/current_link_speed").split()
            gen = PCIE_GEN.get(speed[0]) if speed else None
            width = rd(dev + "/current_link_width").strip()
        pcie = "PCIe %s.0 x%s" % (gen, width) if gen and width else ""
        k = "hw:" + c + ":"
        nv_rows = []
        if vendor == "NVIDIA":
            lim = nvidia_limits()
            if lim:
                nv_rows = [
                    hw_row(k + "vbios", "VBIOS", lim.get("vbios") or ""),
                    hw_row(k + "plimit", L4("Лимит мощности", "Ліміт потужності", "Power limit", "Leistungslimit"),
                           ("%s–%s · %s %s" % (fmt_value(lim["pmin"], "watt"), fmt_value(lim["pmax"], "watt"),
                                               L4("заводской", "заводський", "default", "Standard"), fmt_value(lim["pdef"], "watt")))
                           if lim.get("pmin") and lim.get("pmax") and lim.get("pdef") else ""),
                    hw_row(k + "maxclk", L4("Макс. частота ядра / памяти", "Макс. частота ядра / пам'яті", "Max core / memory clock", "Max. Kern- / Speichertakt"),
                           ("%s / %s" % (fmt_value(lim["cgr"], "mhz"), fmt_value(lim["cmem"], "mhz")))
                           if lim.get("cgr") and lim.get("cmem") else ""),
                ]
        out.append(grp("hw:gpu:" + c, L4("Видеокарта", "Відеокарта", "Graphics card", "Grafikkarte") + " · " + (name or vendor), [
            hw_row(k + "vendor", L4("Производитель", "Виробник", "Manufacturer", "Hersteller"), vendor),
            hw_row(k + "model", L4("Модель", "Модель", "Model", "Modell"), name),
            hw_row(k + "driver", L4("Драйвер", "Драйвер", "Driver", "Treiber"), drv),
            hw_row(k + "vram", L4("Видеопамять", "Відеопам'ять", "Video memory", "Videospeicher"), human(vram) if vram else ""),
            hw_row(k + "pcie", "PCIe", pcie),
            *nv_rows,
        ]))
    return out


def disk_groups():
    out = []
    try:
        names = sorted(os.listdir(P("/sys/block")))
    except OSError:
        return out
    for n in names:
        if VIRT_DISK.search(n) or rd("/sys/block/%s/removable" % n) == "1":
            continue
        size = num(rd("/sys/block/%s/size" % n), 0) * 512
        if size <= 0:
            continue
        dev = "/sys/block/%s/device" % n
        model = rd(dev + "/model").strip() or n
        kind = "NVMe SSD" if n.startswith("nvme") else ("HDD" if rd("/sys/block/%s/queue/rotational" % n) == "1" else "SSD")
        k = "hw:disk:%s:" % n
        out.append(grp("hw:disk:" + n, L4("Накопитель", "Накопичувач", "Storage", "Laufwerk") + " · " + model, [
            hw_row(k + "model", L4("Модель", "Модель", "Model", "Modell"), model),
            hw_row(k + "kind", L4("Тип", "Тип", "Type", "Typ"), kind),
            hw_row(k + "size", L4("Размер", "Розмір", "Size", "Größe"), human(size)),
            hw_row(k + "fw", L4("Прошивка", "Прошивка", "Firmware", "Firmware"), rd(dev + "/firmware_rev").strip()),
            hw_row(k + "iface", L4("Интерфейс", "Інтерфейс", "Interface", "Schnittstelle"), disk_interface(n)),
            hw_row(k + "block", L4("Размер сектора", "Розмір сектора", "Sector size", "Sektorgröße"), rd("/sys/block/%s/queue/logical_block_size" % n).strip()),
            hw_row(k + "sched", L4("Планировщик", "Планувальник", "I/O scheduler", "I/O-Scheduler"), disk_scheduler(n)),
            hw_row(k + "parts", L4("Разделов", "Розділів", "Partitions", "Partitionen"), str(len(disk_partitions(n))) if disk_partitions(n) else ""),
            hw_row(k + "root", L4("Системный раздел /", "Системний розділ /", "System partition /", "Systempartition /"), disk_root_text(n)),
            hw_row(k + "state", L4("Состояние", "Стан", "State", "Zustand"), disk_state_text(n)),
            hw_row(k + "trim", "TRIM", disk_trim_text(n)),
            hw_row(k + "wcache", L4("Кэш записи", "Кеш запису", "Write cache", "Schreibcache"), disk_wcache_text(n)),
            *smart_rows(k, n),
        ]))
    return out


def net_groups():
    out = []
    try:
        names = sorted(os.listdir(P("/sys/class/net")))
    except OSError:
        return out
    for n in names:
        if n == "lo" or not os.path.isdir(P("/sys/class/net/%s/device" % n)):
            continue
        base = "/sys/class/net/" + n
        wifi = os.path.isdir(P(base + "/wireless")) or os.path.isdir(P(base + "/phy80211"))
        typ = (L4("Беспроводная (Wi-Fi)", "Бездротова (Wi-Fi)", "Wireless (Wi-Fi)", "Drahtlos (WLAN)") if wifi
               else L4("Проводная (Ethernet)", "Дротова (Ethernet)", "Wired (Ethernet)", "Kabelgebunden (Ethernet)"))
        k = "hw:net:%s:" % n
        rows = [
            hw_row(k + "type", L4("Тип", "Тип", "Type", "Typ"), typ),
            hw_row(k + "driver", L4("Драйвер", "Драйвер", "Driver", "Treiber"), driver_of(base + "/device")),
        ]
        rows.append(hw_row(k + "mtu", "MTU", rd(base + "/mtu").strip()))
        speed = num(rd(base + "/speed"), 0)
        if not wifi and speed > 0:
            rows.append(hw_row(k + "speed", L4("Скорость связи", "Швидкість зв'язку", "Link speed", "Verbindungsgeschwindigkeit"),
                               "%d %s" % (speed, L4("Мбит/с", "Мбіт/с", "Mbit/s", "Mbit/s"))))
        out.append(grp("hw:net:" + n, L4("Сеть", "Мережа", "Network", "Netzwerk") + " · " + n, rows))
    return out


def battery_capacity(b):
    """Полная и паспортная ёмкость батареи в Вт·ч, (0, 0) — данных нет. Батареи, которые считают заряд (мкА·ч), пересчитываем по напряжению."""
    full, design = num(rd(b + "/energy_full"), 0) / 1e6, num(rd(b + "/energy_full_design"), 0) / 1e6
    if full and design:
        return full, design
    volt = (num(rd(b + "/voltage_min_design"), 0) or num(rd(b + "/voltage_now"), 0)) / 1e6
    return num(rd(b + "/charge_full"), 0) / 1e6 * volt, num(rd(b + "/charge_full_design"), 0) / 1e6 * volt


def battery_groups():
    b = battery_dir()
    if not b:
        return []
    full, design = battery_capacity(b)
    unit = L4("Вт·ч", "Вт·год", "Wh", "Wh")
    wear_pct, health_pct = battery_wear_health(full, design)
    return [grp("hw:bat", L4("Батарея", "Батарея", "Battery", "Akku"), [
        hw_row("hw:bat:model", L4("Модель", "Модель", "Model", "Modell"), rd(b + "/model_name").strip()),
        hw_row("hw:bat:maker", L4("Производитель", "Виробник", "Manufacturer", "Hersteller"), rd(b + "/manufacturer").strip()),
        hw_row("hw:bat:tech", L4("Тип элементов", "Тип елементів", "Cell chemistry", "Zellchemie"), rd(b + "/technology").strip()),
        hw_row("hw:bat:design", L4("Ёмкость при заводе", "Ємність на заводі", "Design capacity", "Designkapazität"), (fmt(design, 1) + " " + unit) if design else ""),
        hw_row("hw:bat:full", L4("Ёмкость сейчас", "Ємність зараз", "Current capacity", "Aktuelle Kapazität"), (fmt(full, 1) + " " + unit) if full else ""),
        hw_row("hw:bat:wear", L4("Износ", "Знос", "Wear", "Verschleiß"), (fmt(wear_pct, 0) + "%") if wear_pct is not None else ""),
        hw_row("hw:bat:cycles", L4("Циклов зарядки", "Циклів заряджання", "Charge cycles", "Ladezyklen"), rd(b + "/cycle_count").strip()),
        hw_row("hw:bat:health", L4("Состояние", "Стан", "Health", "Zustand"),
               ("%s%% · %s" % (fmt(health_pct, 0), health_word(health_pct))) if health_pct is not None else ""),
    ])]


def display_groups():
    out = []
    try:
        names = sorted(os.listdir(P("/sys/class/drm")))
    except OSError:
        return out
    for n in names:
        if not re.match(r"^card\d+-", n) or rd("/sys/class/drm/%s/status" % n).strip() != "connected":
            continue
        conn = n.split("-", 1)[1]
        modes = rd("/sys/class/drm/%s/modes" % n).split()
        mon = edid_name("/sys/class/drm/%s/edid" % n) or conn
        k = "hw:disp:%s:" % n
        out.append(grp("hw:disp:" + n, L4("Дисплей", "Дисплей", "Display", "Display") + " · " + conn, [
            hw_row(k + "name", L4("Монитор", "Монітор", "Monitor", "Monitor"), mon),
            hw_row(k + "mode", L4("Разрешение", "Роздільна здатність", "Resolution", "Auflösung"), modes[0] if modes else ""),
            hw_row(k + "size", L4("Размер экрана", "Розмір екрана", "Screen size", "Bildschirmgröße"), edid_info("/sys/class/drm/%s/edid" % n)[0]),
            hw_row(k + "maker", L4("Производитель (EDID)", "Виробник (EDID)", "Manufacturer (EDID)", "Hersteller (EDID)"), edid_info("/sys/class/drm/%s/edid" % n)[1]),
        ]))
    return out


def audio_groups():
    names = []
    try:
        with open(P("/proc/asound/cards"), encoding="utf-8", errors="replace") as f:
            for line in f:
                if re.match(r"^\s*\d+ \[", line) and " - " in line:
                    names.append(line.split(" - ", 1)[1].strip())
    except OSError:
        pass
    if not names:
        return []
    return [grp("hw:audio", L4("Звук", "Звук", "Audio", "Audio"), [
        hw_row("hw:audio:%d" % i, L4("Устройство", "Пристрій", "Device", "Gerät") + " %d" % (i + 1), name) for i, name in enumerate(names)])]


def loadavg():
    """Средняя нагрузка за 1, 5 и 15 минут (/proc/loadavg)."""
    parts = rd("/proc/loadavg").split()
    if len(parts) < 3:
        return [None, None, None]
    return [num(x, None) for x in parts[:3]]


def cpu_turbo_state():
    """Турбо-режим: Intel — intel_pstate/no_turbo (0 = включён), остальные — cpufreq/boost (1 = включён). None — не сообщает."""
    v = rd("/sys/devices/system/cpu/intel_pstate/no_turbo").strip()
    if v in ("0", "1"):
        return v == "0"
    v = rd("/sys/devices/system/cpu/cpufreq/boost").strip()
    if v in ("0", "1"):
        return v == "1"
    return None


def wireless_links():
    """Связь Wi-Fi из /proc/net/wireless: {имя: (качество %, уровень dBm)}. Качество — link / 70, как считает драйвер iwlwifi."""
    out = {}
    try:
        with open(P("/proc/net/wireless"), encoding="utf-8", errors="replace") as f:
            lines = f.readlines()[2:]
    except OSError:
        return out
    for line in lines:
        name, sep, rest = line.partition(":")
        v = rest.split()
        if not sep or len(v) < 3:
            continue
        link, level = num(v[1].rstrip("."), None), num(v[2].rstrip("."), None)
        if link is None or level is None:
            continue
        out[name.strip()] = (min(100.0, link * 100.0 / 70.0), level)
    return out


def disk_interface(name):
    """Интерфейс диска: NVMe (PCIe), USB или SATA/SAS. Пусто, если по имени и пути не понять."""
    if name.startswith("nvme"):
        return "NVMe (PCIe)"
    if "/usb" in os.path.realpath(P("/sys/block/" + name)):
        return "USB"
    if name.startswith(("sd", "hd")):
        return "SATA / SAS"
    return ""


def disk_scheduler(name):
    """Активный планировщик ввода-вывода — тот, что в скобках в /sys/block/<диск>/queue/scheduler, например [none]."""
    m = re.search(r"\[([^\]]+)\]", rd("/sys/block/%s/queue/scheduler" % name))
    return m.group(1) if m else ""


def disk_partitions(name):
    """Разделы диска: nvme0n1p1, nvme0n1p2… или sda1… — у каждого есть файл partition."""
    try:
        items = os.listdir(P("/sys/block/" + name))
    except OSError:
        return []
    pat = re.compile(r"^%s(p?\d+)$" % re.escape(name))
    return sorted(x for x in items if pat.match(x) and os.path.exists(P("/sys/block/%s/%s/partition" % (name, x))))


def root_mount():
    """Раздел, смонтированный в /: (устройство, файловая система), например ('/dev/nvme0n1p2', 'ext4'). Пусто — не видно."""
    try:
        with open(P("/proc/mounts"), encoding="utf-8", errors="replace") as f:
            for line in f:
                p = line.split()
                if len(p) >= 3 and p[1] == "/":
                    return p[0], p[2]
    except OSError:
        pass
    return "", ""


def disk_root_text(name):
    """Системный раздел / на этом диске: «nvme0n1p2 · ext4». На других дисках — пусто."""
    dev, fs = root_mount()
    base = os.path.basename(dev)
    return (base + " · " + fs) if dev and fs and re.match(r"^%s(p?\d+)$" % re.escape(name), base) else ""


def edid_info(path):
    """Размер экрана и производитель по EDID: (диагональ в дюймах, код производителя из трёх букв). Пусто, если EDID нет или испорчен."""
    try:
        with open(P(path), "rb") as f:
            b = f.read(128)
    except OSError:
        return "", ""
    if len(b) < 23 or b[:8] != b"\x00\xff\xff\xff\xff\xff\xff\x00":
        return "", ""
    code = (b[8] << 8) | b[9]
    maker = "".join(chr(((code >> s) & 0x1F) + 64) for s in (10, 5, 0))
    if not all("A" <= ch <= "Z" for ch in maker):
        maker = ""
    w, h = b[21], b[22]
    diag = (fmt(((w * w + h * h) ** 0.5) / 2.54, 1) + '"') if w and h else ""
    return diag, maker


def cpu_ids():
    """Микрокод, семейство, модель и степпинг процессора — из первого блока /proc/cpuinfo."""
    d = {}
    try:
        with open(P("/proc/cpuinfo"), encoding="utf-8", errors="replace") as f:
            for line in f:
                k, sep, v = line.partition(":")
                if not sep:
                    if d:
                        break           # первый процессор кончился пустой строкой
                    continue
                d.setdefault(k.strip(), v.strip())
    except OSError:
        return {}
    return {k: d[k] for k in ("microcode", "cpu family", "model", "stepping") if k in d}


def nvidia_limits():
    """NVIDIA: версия прошивки (VBIOS), диапазон лимита мощности, макс. частоты ядра и памяти. Пусто, если карты нет или она спит."""
    f = nvidia_query("vbios_version,power.min_limit,power.default_limit,power.max_limit,clocks.max.gr,clocks.max.mem")
    if not f:
        return {}
    return {"vbios": f[0], "pmin": num(f[1], None), "pdef": num(f[2], None), "pmax": num(f[3], None),
            "cgr": num(f[4], None), "cmem": num(f[5], None)}


def system_groups():
    """Система: ОС, ядро, рабочий стол и, если программа в песочнице, какая."""
    rows = [
        hw_row("hw:sys:os", L4("ОС", "ОС", "OS", "System"), os_name()),
        hw_row("hw:sys:kernel", L4("Ядро Linux", "Ядро Linux", "Linux kernel", "Linux-Kernel"), rd("/proc/sys/kernel/osrelease").strip()),
        hw_row("hw:sys:desktop", L4("Рабочий стол", "Робочий стіл", "Desktop", "Desktop"), desktop_name()),
    ]
    sb = sandbox_name()
    if sb:
        rows.append(hw_row("hw:sys:sandbox", L4("Песочница", "Пісочниця", "Sandbox", "Sandbox"), t("container") if sb == "container" else sb))
    return [grp("hw:sys", L4("Система", "Система", "System", "System"), rows)]


def battery_wear_health(full, design):
    """Износ и справность батареи в процентах; (None, None), если данных нет.
    Полная ёмкость бывает чуть выше паспортной: износа меньше нуля не бывает, справность — не больше 100 %."""
    if not (design and full):
        return None, None
    health = min(100.0, full * 100.0 / design)
    return max(0.0, 100.0 - health), health


def health_word(pct):
    """Слово о состоянии по проценту справности — для батареи и накопителя."""
    if pct is None:
        return ""
    if pct >= 90:
        return L4("отлично", "чудово", "excellent", "sehr gut")
    if pct >= 80:
        return L4("хорошо", "добре", "good", "gut")
    if pct >= 60:
        return L4("заметный износ", "помітний знос", "noticeable wear", "merklicher Verschleiß")
    return L4("сильный износ, пора менять", "сильний знос, час міняти", "heavy wear, replacement advised", "starker Verschleiß, Austausch empfohlen")


def disk_state_text(name):
    """Состояние накопителя из sysfs (без root): контроллер NVMe — /sys/class/nvme/nvmeN/state, SATA/SCSI — device/state."""
    m = re.match(r"^(nvme\d+)n\d+$", name)
    st = rd("/sys/class/nvme/%s/state" % m.group(1)).strip() if m else rd("/sys/block/%s/device/state" % name).strip()
    return {"live": L4("работает", "працює", "working", "läuft"), "running": L4("работает", "працює", "working", "läuft")}.get(st, st)


def disk_trim_text(name):
    """TRIM: поддерживается, если у устройства задан лимит discard — он нужен, чтобы SSD не деградировал со временем."""
    raw = rd("/sys/block/%s/queue/discard_max_bytes" % name).strip()
    if not raw:
        return ""
    if num(raw, 0) > 0:
        return L4("поддерживается", "підтримується", "supported", "unterstützt")
    return L4("не поддерживается", "не підтримується", "not supported", "nicht unterstützt")


def disk_wcache_text(name):
    """Кэш записи накопителя: включён (write back) или выключен (write through)."""
    v = rd("/sys/block/%s/queue/write_cache" % name).strip()
    return {"write back": L4("включён", "увімкнено", "on", "an"), "write through": L4("выключен", "вимкнено", "off", "aus")}.get(v, v)


SMART_CACHE = {}          # сведения SMART, прочитанные с правами администратора: {имя диска: разбор}


def smartctl_path():
    """Путь к smartctl: в PATH или в /usr/sbin (там он обычно и лежит). Нет — None."""
    return shutil.which("smartctl", path=os.environ.get("PATH", "") + os.pathsep + "/usr/sbin" + os.pathsep + "/sbin")


def smart_facts(name):
    """SMART диска: из кэша после чтения с правами, иначе smartctl без прав — обычно {'denied': True}."""
    if name in SMART_CACHE:
        return SMART_CACHE[name]
    sc = smartctl_path()
    if not sc:
        return {"denied": True}
    try:
        r = subprocess.run([sc, "-a", "-j", "/dev/" + name], capture_output=True, text=True, timeout=10)
        data = json.loads(r.stdout or "{}")
    except (OSError, subprocess.SubprocessError, ValueError):
        return {"denied": True}
    return smart_from_json(data)


def smart_from_json(data):
    """Разбор JSON smartctl: справность %, часы работы, записано, статус. Данных SMART нет — {'denied': True}."""
    passed = (data.get("smart_status") or {}).get("passed")
    hours = num((data.get("power_on_time") or {}).get("hours"), None)      # smartctl сам приводит к часам: в таблице ATA бывает «1234h+56m»
    log = data.get("nvme_smart_health_information_log")
    if log:
        used = num(log.get("percentage_used"), None)
        units = num(log.get("data_units_written"), None)
        return {"health": max(0, 100 - used) if used is not None else None,      # изношенный диск сообщает и больше 100
                "hours": num(log.get("power_on_hours"), hours),
                "written_tb": (units * 512000 / 1e12) if units is not None else None,
                "passed": passed}
    ata = (data.get("ata_smart_attributes") or {}).get("table") or []
    if ata:
        wear = next((num(a.get("value"), None) for a in ata
                     if a.get("name") in ("Media_Wearout_Indicator", "Wear_Leveling_Count", "Percent_Lifetime_Remain", "SSD_Life_Left")), None)
        if hours is None:
            raw = next((str((a.get("raw") or {}).get("string") or "") for a in ata if a.get("name") == "Power_On_Hours"), "")
            hours = num((re.match(r"\d+", raw) or [None])[0], None)
        return {"health": wear, "hours": hours, "written_tb": None, "passed": passed}
    return {"denied": True}


def smart_parse_output(out):
    """Вывод --smart-read: {имя диска: сведения SMART}. Кусок, который не JSON, пропускается. После JSON последнего диска могут идти
    предупреждения (stderr движка run_engine дописывает в конец) — на разбор они не влияют."""
    res = {}
    for m in re.finditer(r"=== DISK (\S+) ===\n(.*?)(?=\n=== DISK |\Z)", out, re.S):
        try:
            data = json.JSONDecoder().raw_decode(m.group(2).strip())[0]
        except ValueError:
            continue
        if isinstance(data, dict):
            res[m.group(1)] = smart_from_json(data)
    return res


def smart_summary_text(cache):
    """Строки карточки SMART: по каждому диску — справность, часы, записано, статус."""
    lines = []
    for name in sorted(cache):
        info = cache[name]
        if info.get("denied"):
            lines.append("%s · %s" % (name, L4("SMART не отдаёт данных", "SMART не віддає даних", "SMART gives no data", "SMART liefert keine Daten")))
            continue
        parts = []
        if info.get("health") is not None:
            parts.append("%s%% · %s" % (fmt(info["health"], 0), health_word(info["health"])))
        if info.get("hours") is not None:
            parts.append("%d %s" % (info["hours"], L4("ч работы", "год роботи", "h running", "Betriebsstunden")))
        if info.get("written_tb") is not None:
            parts.append("%s %s %s" % (fmt(info["written_tb"], 1), UNITS[LANG][4], L4("записано", "записано", "written", "geschrieben")))
        if info.get("passed") is not None:
            parts.append(L4("статус в норме", "статус у нормі", "status passed", "Status bestanden") if info["passed"]
                         else L4("есть предупреждение", "є попередження", "warning", "Warnung"))
        lines.append(name + " · " + " · ".join(parts))
    return "\n".join(lines)


def smart_rows(k, name):
    """Строки SMART для накопителя: справность, часы, записано, статус. Если smartctl нет или нет прав — подсказка, что сделать."""
    if not smartctl_path():
        return [hw_row(k + "smart", "SMART", L4("не установлен, нужен пакет: ", "не встановлено, потрібен пакет: ", "not installed, package needed: ", "nicht installiert, Paket nötig: ") + pkg_cmd("smartmontools"))]
    info = smart_facts(name)
    if info.get("denied") and name in SMART_CACHE:
        return [hw_row(k + "smart", "SMART", L4("SMART не отдаёт данных", "SMART не віддає даних", "SMART gives no data", "SMART liefert keine Daten"))]
    if info.get("denied"):
        return [hw_row(k + "smart", "SMART", L4("нужны права администратора: sudo smartctl -a /dev/", "потрібні права адміністратора: sudo smartctl -a /dev/",
                                                "needs admin rights: sudo smartctl -a /dev/", "Administratorrechte nötig: sudo smartctl -a /dev/") + name)]
    rows = []
    h = info.get("health")
    rows.append(hw_row(k + "health", L4("Здоровье (SMART)", "Здоров'я (SMART)", "Health (SMART)", "Zustand (SMART)"),
                       ("%s%% · %s" % (fmt(h, 0), health_word(h))) if h is not None else ""))
    if info.get("hours") is not None:
        rows.append(hw_row(k + "hours", L4("Часов работы", "Годин роботи", "Power-on hours", "Betriebsstunden"), "%d" % info["hours"]))
    if info.get("written_tb") is not None:
        rows.append(hw_row(k + "written", L4("Записано всего", "Записано всього", "Total written", "Gesamt geschrieben"), "%s %s" % (fmt(info["written_tb"], 1), UNITS[LANG][4])))
    if info.get("passed") is not None:
        rows.append(hw_row(k + "smartok", L4("Статус SMART", "Статус SMART", "SMART status", "SMART-Status"),
                           L4("в норме", "у нормі", "passed", "bestanden") if info["passed"] else L4("есть предупреждение", "є попередження", "warning", "Warnung")))
    return rows


def hw_groups():
    """Сведения о железе для окна «Все датчики»: по устройствам, текстом. Читается один раз в фоне — железо не меняется."""
    out = []
    for part in (board_groups, cpu_groups, mem_groups, gpu_groups, disk_groups, net_groups, battery_groups, display_groups, audio_groups, system_groups):
        try:
            out += part()
        except Exception as e:      # один блок не должен прятать остальные
            print("hardware:", part.__name__, e, file=sys.stderr)
    return out


def srow(key, label_text, value, kind, note=None):
    """Одна строка датчика: ключ, подпись, значение (None — данных нет), вид значения и пояснение вместо значения."""
    return {"key": key, "label": label_text, "value": value, "kind": kind, "note": note}


def hwmon_chips():
    """Все чипы hwmon: [(имя чипа, папка)] — например (coretemp, …/hwmon3) или (nvme, …/hwmon1)."""
    base = "/sys/class/hwmon"
    try:
        names = sorted(os.listdir(P(base)))
    except OSError:
        return []
    chips = [(rd("%s/%s/name" % (base, h)) or h, "%s/%s" % (base, h)) for h in names]
    # спящую видеокарту ноутбука чтение датчиков разбудило бы, а батарея садилась бы быстрее
    return [(n, d) for n, d in chips if n not in GPU_CHIPS or rd(d + "/device/power/runtime_status") != "suspended"]


def hwmon_readings(d):
    """Показания одного чипа: [{key, label, value, kind}] — значения уже в своих единицах (°C, об/мин, В, Вт, МГц)."""
    try:
        files = sorted(os.listdir(P(d)))
    except OSError:
        return []
    out = []
    for prefix, rx, div, kind in HWMON_SPEC:
        done = set()
        for f in files:
            m = re.match("^" + rx + "$", f)
            if not m or m.group(1) in done:
                continue
            v = num(rd(d + "/" + f), None)
            if v is None:
                continue
            v = v / div
            if kind == "temp" and not -60 <= v <= 150:      # явный мусор от датчика — не показываем
                continue
            n = m.group(1)
            done.add(n)
            label_text = rd("%s/%s%s_label" % (d, prefix, n)) or ("%s%s" % (prefix, n))
            out.append({"key": "hw:%s:%s%s" % (os.path.basename(d), prefix, n), "label": label_text, "value": v, "kind": kind})
    return out


def thermal_zones():
    """Зоны температуры ACPI (/sys/class/thermal): [{key, label, value, kind}]."""
    base = "/sys/class/thermal"
    try:
        names = sorted(os.listdir(P(base)))
    except OSError:
        return []
    out = []
    for z in names:
        if not re.match(r"^thermal_zone\d+$", z):
            continue
        v = num(rd("%s/%s/temp" % (base, z)), None)
        if v is None or v <= 0:
            continue
        out.append({"key": "zone:" + z, "label": rd("%s/%s/type" % (base, z)) or z, "value": v / 1000.0, "kind": "temp"})
    return out


def cpu_temp():
    """Температура процессора (°C): пакет (Package id 0, Tctl, Tdie) из coretemp/k10temp, иначе зона x86_pkg_temp. None — датчика нет."""
    for name, d in hwmon_chips():
        if name not in CPU_CHIPS:
            continue
        temps = [r for r in hwmon_readings(d) if r["kind"] == "temp"]
        for r in temps:
            if re.search(r"package|tctl|tdie|cpu", r["label"], re.I):
                return r["value"]
        if temps:
            return temps[0]["value"]
    for z in thermal_zones():
        if re.search(r"x86_pkg|cpu", z["label"], re.I):
            return z["value"]
    return None


def cpu_mhz_map():
    """Текущая частота каждого процессора (МГц) по его номеру: {0: 3000.0, 1: 2100.0…}. Без cpufreq — пусто."""
    out = {}
    try:
        for c in sorted(os.listdir(P("/sys/devices/system/cpu"))):
            m = re.match(r"^cpu(\d+)$", c)
            if m:
                f = num(rd("/sys/devices/system/cpu/%s/cpufreq/scaling_cur_freq" % c), 0)
                if f > 0:
                    out[int(m.group(1))] = f / 1000.0
    except OSError:
        pass
    return out


def cpu_mhz_list():
    """Текущие частоты всех процессоров (МГц): cpufreq, а если его нет — /proc/cpuinfo (там тоже текущая частота)."""
    vals = []
    try:
        for c in sorted(os.listdir(P("/sys/devices/system/cpu"))):
            if re.match(r"^cpu\d+$", c):
                f = num(rd("/sys/devices/system/cpu/%s/cpufreq/scaling_cur_freq" % c), 0)
                if f > 0:
                    vals.append(f / 1000.0)
    except OSError:
        pass
    if vals:
        return vals
    try:
        with open(P("/proc/cpuinfo"), encoding="utf-8", errors="replace") as f:
            for line in f:
                if line.startswith("cpu MHz"):
                    v = num(line.partition(":")[2], 0)
                    if v > 0:
                        vals.append(v)
    except OSError:
        pass
    return vals


def rapl_domains():
    """Счётчики энергии процессора (RAPL): [(папка, имя)]. На новых ядрах файл energy_uj читает только root."""
    base = "/sys/class/powercap"
    try:
        names = sorted(os.listdir(P(base)))
    except OSError:
        return []
    return [("%s/%s" % (base, z), rd("%s/%s/name" % (base, z)) or z) for z in names
            if z.startswith("intel-rapl") and os.path.exists(P("%s/%s/energy_uj" % (base, z)))]


def battery_info(d):
    """Батарея: заряд %, мощность Вт, напряжение В, здоровье % (полная ёмкость к паспортной)."""
    out = {}
    if not d:
        return out
    cap = num(rd(d + "/capacity"), None)
    if cap is not None:
        out["charge"] = cap
    pw = num(rd(d + "/power_now"), 0)
    if pw <= 0:
        pw = num(rd(d + "/current_now"), 0) * num(rd(d + "/voltage_now"), 0) / 1e6
    if pw > 0:
        out["watt"] = pw / 1e6
    volt = num(rd(d + "/voltage_now"), 0)
    if volt > 0:
        out["volt"] = volt / 1e6
    # полная и паспортная ёмкость берутся одной парой: энергия (µWh) или заряд (µAh)
    for full_f, design_f in (("energy_full", "energy_full_design"), ("charge_full", "charge_full_design")):
        full, design = num(rd(d + "/" + full_f), 0), num(rd(d + "/" + design_f), 0)
        if full > 0 and design > 0:
            out["health"] = min(100.0, full * 100.0 / design)   # полная ёмкость бывает чуть выше паспортной: справность не больше 100 %
            break
    return out


def sandbox_name():
    """Flatpak, Snap или контейнер: внутри них программа видит не всё, что есть у компьютера."""
    if os.environ.get("SNAP"):
        return "Snap"
    if os.path.exists(P("/.flatpak-info")):
        return "Flatpak"
    if os.path.exists(P("/run/.containerenv")) or os.path.exists(P("/.dockerenv")):
        return "container"
    return None


_SHORT_CPU = []


def short_cpu():
    if not _SHORT_CPU:
        _SHORT_CPU.append(cpu_name().split(" · ")[0])
    return _SHORT_CPU[0]


def fmt_value(v, kind, note=None):
    """Значение датчика с единицами в языке программы."""
    if v is None:
        return note or "—"
    if kind == "temp":
        return fmt(v, 1) + " °C"
    if kind == "pct":
        return fmt(v, 0) + "%"
    if kind == "rpm":
        return fmt(v, 0) + " " + unit_sym("rpm")
    if kind == "volt":
        return fmt(v, 3) + " " + unit_sym("V")
    if kind == "watt":
        return fmt(v, 1) + " " + unit_sym("W")
    if kind == "mhz":
        return fmt(v, 0) + " " + unit_sym("MHz")
    if kind == "bytes":
        return human(v)
    if kind == "rate":
        return speed(v)
    if kind == "dbm":
        return fmt(v, 0) + " dBm"
    if kind == "count":
        return str(int(v))
    if kind == "load":
        return fmt(v, 2)
    return fmt(v, 1)


def heat_class(v, kind):
    """Цвет температуры: жёлтым от 85 °C, красным от 95 °C (классы libadwaita)."""
    if kind != "temp" or v is None:
        return None
    if v >= 95:
        return "error"
    if v >= 85:
        return "warning"
    return None


class SensorReader:
    """Все датчики по группам устройств, как в HWiNFO. Скорости, мощность и занятость — по разнице двух замеров."""

    def __init__(self):
        self.prev_t = None
        self.hw = []             # сведения о железе: появятся, когда фоновый поток их соберёт
        self.hw_started = False
        self.prev_rapl = {}
        self.prev_net = {}
        self.prev_disk = {}
        self.gpu_rows = {}       # последние показания датчиков видеокарт

    def _hw_fetch(self):
        self.hw = hw_groups()

    def read(self, s):
        now = time.time()
        dt = now - self.prev_t if self.prev_t and now - self.prev_t < 10 else 0.0
        self.prev_t = now
        if not self.hw_started:          # сведения о железе читаем в фоне: nvidia-smi может задуматься
            self.hw_started = True
            threading.Thread(target=self._hw_fetch, daemon=True).start()
        mhz = cpu_mhz_list()
        cpu = [
            srow("cpu:load", t("load"), s.get("cpu"), "pct"),
            srow("cpu:freq_avg", t("s_freq_avg"), (sum(mhz) / len(mhz)) if mhz else None, "mhz"),
            srow("cpu:freq_max", t("s_freq_max"), max(mhz) if mhz else None, "mhz"),
        ]
        # каждое ядро (или поток) отдельно: загрузка и текущая частота (номера с единицы — как на плитках и в файле записи)
        one = "s_thread_" if per_thread() else "s_core_"
        loads = dict(zip(s.get("core_ids") or [], s.get("cores") or []))
        fmap = cpu_mhz_map()
        for cid in sorted(set(loads) | set(fmap)):
            cpu.append(srow("cpu:core%d:load" % cid, t(one + "load") % (cid + 1), loads.get(cid), "pct"))
            cpu.append(srow("cpu:core%d:freq" % cid, t(one + "freq") % (cid + 1), fmap.get(cid), "mhz"))
        groups_hw = {"cpu": [], "gpu": [], "disk": [], "net": []}
        boards = []
        for name, d in hwmon_chips():
            if name in GPU_CHIPS:
                # видеокарте, которая засыпает, не мешаем: показываем прошлые числа
                if not (s.get("gpu_rest") and d in self.gpu_rows and gpu_can_sleep(d + "/device")):
                    self.gpu_rows[d] = hwmon_readings(d)
                rows = self.gpu_rows[d]
            else:
                rows = hwmon_readings(d)
            if not rows:
                continue
            if name in CPU_CHIPS:
                groups_hw["cpu"] += rows
            elif name in GPU_CHIPS:
                groups_hw["gpu"] += rows
            elif name in DISK_CHIPS:
                groups_hw["disk"] += rows
            elif NET_CHIP_RE.match(name):
                groups_hw["net"] += rows
            else:
                boards.append(("%s · %s" % (t("g_board"), name), rows))
        if not any(r["kind"] == "temp" for r in groups_hw["cpu"]):
            cpu.append(srow("cpu:temp", t("s_cpu_temp"), None, "temp", t("s_nodata")))
        gov = rd("/sys/devices/system/cpu/cpu0/cpufreq/scaling_governor").strip()
        epp = rd("/sys/devices/system/cpu/cpu0/cpufreq/energy_performance_preference").strip()
        turbo = cpu_turbo_state()
        cpu += [
            srow("cpu:gov", t("s_gov"), None, "info", gov or "—"),
            srow("cpu:epp", L4("Энергопрофиль (EPP)", "Енергопрофіль (EPP)", "Energy profile (EPP)", "Energieprofil (EPP)"), None, "info", epp or "—"),
            srow("cpu:turbo", L4("Турбо-режим", "Турбо-режим", "Turbo boost", "Turbo-Modus"), None, "info",
                 "—" if turbo is None else (t("on") if turbo else t("off"))),
        ]
        cpu += groups_hw["cpu"]
        for path, name in rapl_domains():
            key = "rapl:" + os.path.basename(path)
            e = num(rd(path + "/energy_uj"), None)
            if e is None:
                cpu.append(srow(key, t("s_rapl") + " · " + name, None, "watt", t("s_need_root")))
                continue
            prev = self.prev_rapl.get(path)
            self.prev_rapl[path] = (e, now)
            w = None
            if prev and now > prev[1] and e >= prev[0]:
                w = (e - prev[0]) / 1e6 / (now - prev[1])
            cpu.append(srow(key, t("s_rapl") + " · " + name, w, "watt", t("s_nodata")))

        m = meminfo()
        tot = m.get("MemTotal", 0)
        av = m.get("MemAvailable", m.get("MemFree", 0))
        mem = [
            srow("mem:load", t("load"), s.get("ram_pct"), "pct"),
            srow("mem:total", t("s_mem_total"), tot or None, "bytes"),
            srow("mem:used", t("used"), (tot - av) if tot else None, "bytes"),
            srow("mem:free", t("free"), m.get("MemFree") or None, "bytes"),
            srow("mem:avail", t("s_mem_avail"), av if tot else None, "bytes"),
            srow("mem:cached", t("s_mem_cached"), m.get("Cached") or None, "bytes"),
            srow("mem:buffers", t("s_mem_buffers"), m.get("Buffers") or None, "bytes"),
            srow("mem:shared", t("s_mem_shared"), m.get("Shmem") or None, "bytes"),
            srow("mem:swap_total", t("s_swap_total"), m.get("SwapTotal") or None, "bytes"),
            srow("mem:swap", t("swap"), s.get("swap_used"), "bytes"),
        ]

        gk = s.get("gpu_kind")
        gpu = []
        if gk == "nvidia":
            gpu += [
                srow("gpu:temp", t("temp"), s.get("gpu_temp"), "temp"),
                srow("gpu:load", t("load"), s.get("gpu_util"), "pct"),
                srow("gpu:clock", t("freq"), s.get("gpu_clock"), "mhz"),
                srow("gpu:vram", t("vram"), s.get("gpu_vram"), "bytes"),
                srow("gpu:power", t("power"), s.get("gpu_power"), "watt"),
                srow("gpu:fan", t("fan"), s.get("gpu_fan"), "pct"),
            ]
        elif gk == "amd":
            gpu += [
                srow("gpu:load", t("load"), s.get("gpu_util"), "pct"),
                srow("gpu:vram", t("vram"), s.get("gpu_vram"), "bytes"),
            ]
        gpu += groups_hw["gpu"]
        if not gpu:
            gpu.append(srow("gpu:none", t("g_gpu"), None, "pct", t("gpu_sleep") if gk == "sleep" else t("no_gpu_data")))

        try:
            whole = [n for n in sorted(os.listdir(P("/sys/block"))) if not VIRT_DISK.search(n)]
        except OSError:
            whole = []
        stats = {}
        try:
            with open(P("/proc/diskstats"), encoding="utf-8") as f:
                for line in f:
                    v = line.split()
                    if len(v) > 12 and v[2] in whole:
                        stats[v[2]] = (int(v[5]), int(v[9]), int(v[12]))      # сектора чтения, сектора записи, мс занятости
        except (OSError, ValueError):
            pass
        disks = list(groups_hw["disk"])
        for name in whole:
            if name not in stats:
                continue
            cur = stats[name]
            prev = self.prev_disk.get(name)
            rr = ww = busy = None
            if prev and dt > 0:
                rr = max(0, cur[0] - prev[0]) * 512.0 / dt
                ww = max(0, cur[1] - prev[1]) * 512.0 / dt
                busy = min(100.0, max(0, cur[2] - prev[2]) / (dt * 1000.0) * 100.0)
            self.prev_disk[name] = cur
            disks += [srow("io:%s:r" % name, "%s · %s" % (t("read"), name), rr, "rate"),
                      srow("io:%s:w" % name, "%s · %s" % (t("write"), name), ww, "rate"),
                      srow("io:%s:b" % name, "%s · %s" % (t("s_busy"), name), busy, "pct")]

        net_now = {}
        try:
            with open(P("/proc/net/dev"), encoding="utf-8") as f:
                for line in f.readlines()[2:]:
                    name, _, rest = line.strip().partition(":")
                    name = name.strip()
                    if not name or name == "lo" or not os.path.isdir(P("/sys/class/net/%s/device" % name)):
                        continue            # виртуальные (мосты, Docker, VPN): их трафик уже считан на физическом адаптере
                    v = rest.split()
                    if len(v) >= 9:
                        net_now[name] = (int(v[0]), int(v[8]))
        except (OSError, ValueError):
            pass
        net = list(groups_hw["net"])
        links = wireless_links()
        for name in sorted(net_now):
            rx, tx = net_now[name]
            prev = self.prev_net.get(name)
            down = max(0, rx - prev[0]) / dt if prev and dt > 0 else None
            up = max(0, tx - prev[1]) / dt if prev and dt > 0 else None
            st = rd("/sys/class/net/%s/operstate" % name).strip()
            net += [srow("net:%s:down" % name, "%s · %s" % (t("down"), name), down, "rate"),
                    srow("net:%s:up" % name, "%s · %s" % (t("up"), name), up, "rate"),
                    srow("net:%s:state" % name, "%s · %s" % (L4("Связь", "Зв'язок", "Link", "Verbindung"), name), None, "info",
                         L4("подключено", "підключено", "connected", "verbunden") if st == "up" else (st or "—"))]
            if name in links:
                q, lv = links[name]
                net += [srow("net:%s:quality" % name, "%s · %s" % (L4("Качество сигнала", "Якість сигналу", "Signal quality", "Signalqualität"), name), q, "pct"),
                        srow("net:%s:signal" % name, "%s · %s" % (L4("Уровень сигнала", "Рівень сигналу", "Signal level", "Signalpegel"), name), lv, "dbm")]
        self.prev_net = net_now

        b = battery_dir()
        bi = battery_info(b)
        bat = []
        if b:
            bat = [srow("bat:charge", t("s_bat_charge"), bi.get("charge"), "pct"),
                   srow("bat:power", t("s_bat_power"), bi.get("watt"), "watt"),
                   srow("bat:volt", t("s_bat_volt"), bi.get("volt"), "volt"),
                   srow("bat:health", t("s_bat_health"), bi.get("health"), "pct")]
            if bi.get("health") is not None:
                bat.append(srow("bat:state", L4("Состояние батареи", "Стан батареї", "Battery condition", "Akkuzustand"), None, "info",
                                "%s%% · %s" % (fmt(bi["health"], 0), health_word(bi["health"]))))

        l1, l5, l15 = loadavg()
        sysrows = [srow("sys:load1", L4("Нагрузка, 1 мин", "Навантаження, 1 хв", "Load, 1 min", "Last, 1 Min."), l1, "load"),
                   srow("sys:load5", L4("Нагрузка, 5 мин", "Навантаження, 5 хв", "Load, 5 min", "Last, 5 Min."), l5, "load"),
                   srow("sys:load15", L4("Нагрузка, 15 мин", "Навантаження, 15 хв", "Load, 15 min", "Last, 15 Min."), l15, "load"),
                   srow("sys:procs", L4("Процессов", "Процесів", "Processes", "Prozesse"), s.get("procs"), "count"),
                   srow("sys:uptime", L4("Работает с загрузки", "Працює з завантаження", "Uptime", "Laufzeit"), None, "info", uptime_text())]
        groups = [{"key": "cpu", "title": t("g_cpu") + (" · " + short_cpu() if short_cpu() else ""), "rows": cpu},
                  {"key": "gpu", "title": t("g_gpu") + ((" · " + s["gpu_name"]) if s.get("gpu_name") else ""), "rows": gpu},
                  {"key": "sys", "title": L4("Система", "Система", "System", "System"), "rows": sysrows},
                  {"key": "mem", "title": t("g_mem"), "rows": mem}]
        if disks:
            groups.append({"key": "disk", "title": t("g_disk"), "rows": disks})
        if net:
            groups.append({"key": "net", "title": t("g_net"), "rows": net})
        if bat:
            groups.append({"key": "bat", "title": t("g_bat"), "rows": bat})
        for title, rows in boards:
            groups.append({"key": "board:" + title, "title": title, "rows": rows})
        zones = thermal_zones()
        if zones:
            groups.append({"key": "zones", "title": t("g_zones"), "rows": [dict(z, note=None) for z in zones]})
        return groups + list(self.hw)


# ------------------------------------------------------------------ окно (GTK 4)
def run_gui(shots_dir=None):
    import gi
    gi.require_version("Gtk", "4.0")
    from gi.repository import Gtk, Gdk, GLib, Gio, Pango
    try:
        gi.require_version("Adw", "1")
        from gi.repository import Adw
    except (ValueError, ImportError):
        Adw = None

    CSS = b"""
    .go-side { background: alpha(currentColor, 0.03); }
    .go-side row { padding: 9px 12px; border-radius: 8px; margin: 1px 6px; }
    .go-page-title { font-size: 22pt; font-weight: 700; margin: 6px 0 10px 2px; }
    .go-card { background: alpha(currentColor, 0.06); border-radius: 12px; padding: 14px 16px; }
    .go-tile { background: alpha(currentColor, 0.06); border-radius: 12px; padding: 12px 14px; }
    .go-big { font-size: 20pt; font-weight: 700; }
    .go-mid { font-size: 14pt; font-weight: 700; }
    .go-core-val { font-size: 15pt; font-weight: 700; }
    .go-head { font-weight: 700; font-size: 11.5pt; }
    .go-dim { opacity: 0.62; }
    .go-small { font-size: 9pt; }
    .go-ok { color: #57c45a; } .go-warn { color: #d9b400; } .go-bad { color: #ff6b77; }
    .go-result { background: alpha(currentColor, 0.05); border-radius: 12px; padding: 8px 10px; }
    textview.go-log, textview.go-log text { background: transparent; }
    """

    def label(text, *classes, wrap=True, xalign=0.0, selectable=False):
        l = Gtk.Label(label=text, xalign=xalign)
        l.set_wrap(wrap)
        if wrap:
            l.set_wrap_mode(Pango.WrapMode.WORD_CHAR)
        l.set_selectable(selectable)
        for c in classes:
            l.add_css_class(c)
        return l

    def box(orient=Gtk.Orientation.VERTICAL, spacing=8, *classes):
        b = Gtk.Box(orientation=orient, spacing=spacing)
        for c in classes:
            b.add_css_class(c)
        return b

    def card(title=None, desc=None):
        c = box(Gtk.Orientation.VERTICAL, 8, "go-card")
        if title:
            c.append(label(title, "go-head"))
        if desc:
            c.append(label(desc, "go-dim"))
        return c

    def button(text, cb, *classes):
        b = Gtk.Button(label=text)
        for c in classes:
            b.add_css_class(c)
        b.connect("clicked", lambda *_: cb())
        return b

    def left(b):
        b.set_halign(Gtk.Align.START)      # иначе кнопка растягивается на всю карточку
        return b

    def icon(*names):
        theme = Gtk.IconTheme.get_for_display(Gdk.Display.get_default())
        for n in names:
            if theme.has_icon(n):
                return Gtk.Image.new_from_icon_name(n)
        return Gtk.Image.new_from_icon_name(names[-1])

    def open_uri(uri):
        try:
            Gio.AppInfo.launch_default_for_uri(uri, None)
        except Exception:
            try:
                subprocess.Popen(["xdg-open", uri])
            except OSError:
                pass

    class Tile:
        def __init__(self, title):
            self.w = box(Gtk.Orientation.VERTICAL, 2, "go-tile")
            self.w.set_size_request(170, 92)
            self.corner = label("", "go-dim", "go-small", wrap=False, xalign=1.0)
            self.title = label(title, "go-dim", wrap=False)
            self.value = label("—", "go-big", wrap=False)
            self.value.set_ellipsize(Pango.EllipsizeMode.END)
            self.w.append(self.corner)
            sp = Gtk.Box()
            sp.set_vexpand(True)
            self.w.append(sp)
            self.w.append(self.title)
            self.w.append(self.value)

        def set(self, value, corner=""):
            self.value.set_label(value)
            self.corner.set_label(corner)

    from gi.repository import Graphene

    def rgba(s):
        c = Gdk.RGBA()
        c.parse(s)
        return c

    class Graph(Gtk.Widget):
        """График за минуту — столбиками, рисуется самим GTK (без pycairo: его может не быть в системе)."""

        def __init__(self, data):
            super().__init__()
            self.data = data
            self.w = self
            self.set_size_request(220, 64)
            self.bg = rgba("rgba(127,127,127,0.12)")
            self.fg = rgba("rgba(77,194,255,0.85)")

        def do_snapshot(self, snap):
            w, h = self.get_width(), self.get_height()
            snap.append_color(self.bg, Graphene.Rect().init(0, 0, w, h))
            vals = list(self.data)
            if not vals:
                return
            bw = w / float(len(vals))
            for i, v in enumerate(vals):
                bh = min(100.0, max(0.0, v)) / 100.0 * (h - 2)
                if bh >= 0.5:
                    snap.append_color(self.fg, Graphene.Rect().init(i * bw, h - bh, max(1.0, bw - 1), bh))

    def clear(w):
        child = w.get_first_child()
        while child is not None:
            nxt = child.get_next_sibling()
            w.remove(child)
            child = nxt

    def heat_set(w, cls):
        w.remove_css_class("go-warn")
        w.remove_css_class("go-bad")
        if cls:
            w.add_css_class(cls)

    class SensorWindow:
        """Окно «Все датчики» (как HWiNFO): группы по устройствам; в строке — сейчас, минимум, максимум и среднее."""

        def __init__(self, main):
            self.main = main
            self.stats = {}
            self.layout = None
            self.cells = {}
            self.win = Gtk.Window(title=t("sens_title"))
            self.win.set_transient_for(main.win)
            self.win.set_default_size(860, 860)
            hb = Gtk.HeaderBar()
            hb.pack_end(button(t("sens_reset"), self.reset))
            self.win.set_titlebar(hb)
            # закрытие только прячет окно: счётчики мин./макс. при следующем открытии начинаются заново
            self.win.connect("close-request", lambda *_: (self.win.set_visible(False), True)[1])
            sc = Gtk.ScrolledWindow()
            sc.set_policy(Gtk.PolicyType.NEVER, Gtk.PolicyType.AUTOMATIC)
            sc.set_vexpand(True)
            outer = box(Gtk.Orientation.VERTICAL, 10)
            outer.set_margin_top(12)
            outer.set_margin_bottom(12)
            outer.set_margin_start(16)
            outer.set_margin_end(16)
            self.grid = Gtk.Grid(column_spacing=18, row_spacing=3)
            self.grid.set_margin_top(12)
            self.grid.set_margin_bottom(12)
            self.grid.set_margin_start(16)
            self.grid.set_margin_end(16)
            card_box = box(Gtk.Orientation.VERTICAL, 0, "go-card")
            card_box.append(self.grid)
            outer.append(card_box)
            self.foot = label(t("sens_foot"), "go-dim", "go-small", wrap=True)
            outer.append(self.foot)
            sc.set_child(outer)
            self.win.set_child(sc)

        def open(self):
            self.stats = {}
            self.layout = None
            sb = sandbox_name()
            text = t("sens_foot")
            if sb:
                text += "\n" + t("sandbox_d", t("container") if sb == "container" else sb)
            self.foot.set_label(text)
            self.win.present()

        def reset(self):
            self.stats = {}

        def build(self, groups):
            clear(self.grid)
            self.cells = {}
            r = 0
            heads = ("sens_col_name", "sens_col_now", "sens_col_min", "sens_col_max", "sens_col_avg")
            for c, k in enumerate(heads):
                self.grid.attach(label(t(k), "go-dim", "go-small", wrap=False, xalign=0.0 if c == 0 else 1.0), c, r, 1, 1)
            r += 1
            for g in groups:
                head = label(g["title"], "go-head", wrap=False)
                head.set_margin_top(14 if r > 1 else 0)
                self.grid.attach(head, 0, r, 5, 1)
                r += 1
                for x in g["rows"]:
                    name_l = label(x["label"], wrap=False)
                    name_l.set_ellipsize(Pango.EllipsizeMode.END)
                    name_l.set_hexpand(True)
                    if x["kind"] == "info":          # сведения о железе: значение текстом на всю ширину
                        val_l = label("—", wrap=False, xalign=0.0)
                        val_l.set_ellipsize(Pango.EllipsizeMode.END)
                        val_l.set_hexpand(True)
                        self.grid.attach(name_l, 0, r, 1, 1)
                        self.grid.attach(val_l, 1, r, 4, 1)
                        self.cells[x["key"]] = (name_l, val_l, None, None, None)
                        r += 1
                        continue
                    cells = [name_l]
                    for _ in range(4):
                        cl = label("—", wrap=False, xalign=1.0)
                        cl.set_width_chars(11)
                        cells.append(cl)
                    for c, w in enumerate(cells):
                        self.grid.attach(w, c, r, 1, 1)
                    self.cells[x["key"]] = tuple(cells)
                    r += 1

        def update(self, groups):
            sig = [(g["key"], tuple(x["key"] for x in g["rows"])) for g in groups]
            if sig != self.layout:
                self.build(groups)
                self.layout = sig
            heat = {"error": "go-bad", "warning": "go-warn"}
            for g in groups:
                for x in g["rows"]:
                    key, kind, v = x["key"], x["kind"], x["value"]
                    if v is not None:
                        st = self.stats.get(key)
                        if st is None:
                            st = self.stats[key] = [v, v, 0.0, 0]
                        st[0] = min(st[0], v)
                        st[1] = max(st[1], v)
                        st[2] += v
                        st[3] += 1
                    cells = self.cells.get(key)
                    if cells is None:
                        continue
                    if kind == "info":
                        cells[1].set_label(x.get("note") or "—")
                        continue
                    name_l, now_l, min_l, max_l, avg_l = cells
                    now_l.set_label(fmt_value(v, kind, x.get("note")))
                    heat_set(now_l, heat.get(heat_class(v, kind)))
                    st = self.stats.get(key)
                    if st:
                        min_l.set_label(fmt_value(st[0], kind))
                        max_l.set_label(fmt_value(st[1], kind))
                        avg_l.set_label(fmt_value(st[2] / st[3], kind))
                        heat_set(max_l, heat.get(heat_class(st[1], kind)))
                    else:
                        for cl in (min_l, max_l, avg_l):
                            cl.set_label("—")

    class Window:
        def __init__(self, app):
            self.app = app
            self.sm = Sampler()
            self.sr = SensorReader()
            self.sensor_win = None
            self.kv = {}
            self.kv_busy = self.kv_again = self.kv_full = False
            self.busy = False
            self.action_buttons = []
            self.win = (Adw.ApplicationWindow if Adw else Gtk.ApplicationWindow)(application=app)
            self.win.set_title(t("app"))
            self.win.set_default_size(1120, 780)
            # значок-чип: из системы (после установки) или файл рядом с окном
            Gtk.IconTheme.get_for_display(Gdk.Display.get_default()).add_search_path(HERE)
            self.win.set_icon_name("game-optimizer")
            prov = Gtk.CssProvider()
            if hasattr(prov, "load_from_string"):          # GTK 4.12+
                prov.load_from_string(CSS.decode())
            else:
                try:
                    prov.load_from_data(CSS, -1)
                except TypeError:
                    prov.load_from_data(CSS)
            Gtk.StyleContext.add_provider_for_display(Gdk.Display.get_default(), prov, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)

            root = box(Gtk.Orientation.VERTICAL, 0)
            header = Adw.HeaderBar() if Adw else Gtk.HeaderBar()
            if Adw:
                root.append(header)
                self.win.set_content(root)
            else:
                self.win.set_titlebar(header)
                self.win.set_child(root)

            main = box(Gtk.Orientation.HORIZONTAL, 0)
            main.set_vexpand(True)
            root.append(main)

            # меню слева
            side = box(Gtk.Orientation.VERTICAL, 4, "go-side")
            side.set_size_request(230, -1)
            hd = box(Gtk.Orientation.HORIZONTAL, 10)
            hd.set_margin_top(14)
            hd.set_margin_start(16)
            hd.set_margin_end(14)
            hd.set_margin_bottom(10)
            logo = icon("game-optimizer", "applications-games-symbolic")
            logo.set_pixel_size(36)
            hd.append(logo)
            tb = box(Gtk.Orientation.VERTICAL, 0)
            tb.append(label(t("app"), "go-head", wrap=False))
            tb.append(label(t("subtitle"), "go-dim", "go-small", wrap=False))
            hd.append(tb)
            side.append(hd)
            self.nav = Gtk.ListBox()
            self.nav.add_css_class("navigation-sidebar")
            self.nav.set_vexpand(True)
            side.append(self.nav)
            ver = label("v" + VERSION, "go-dim", "go-small")
            ver.set_margin_start(18)
            ver.set_margin_bottom(12)
            side.append(ver)
            main.append(side)

            right = box(Gtk.Orientation.VERTICAL, 0)
            right.set_hexpand(True)
            right.set_margin_start(18)
            right.set_margin_end(18)
            right.set_margin_bottom(14)
            self.page_title = label("", "go-page-title", wrap=False)
            right.append(self.page_title)
            self.stack = Gtk.Stack()
            self.stack.set_vexpand(True)
            self.stack.set_transition_type(Gtk.StackTransitionType.CROSSFADE)
            right.append(self.stack)
            # «Результат»
            self.result = Gtk.Revealer()
            rb = box(Gtk.Orientation.VERTICAL, 4, "go-result")
            rb.set_margin_top(10)
            rh = box(Gtk.Orientation.HORIZONTAL, 6)
            rh.append(label(t("result"), "go-head", wrap=False))
            sp = Gtk.Box()
            sp.set_hexpand(True)
            rh.append(sp)
            rh.append(button("✕", lambda: self.result.set_reveal_child(False), "flat"))
            rb.append(rh)
            sw = Gtk.ScrolledWindow()
            sw.set_min_content_height(130)
            self.log = Gtk.TextView(editable=False, cursor_visible=False, wrap_mode=Gtk.WrapMode.WORD_CHAR)
            self.log.add_css_class("go-log")
            buf = self.log.get_buffer()
            buf.create_tag("ok", foreground="#57c45a")
            buf.create_tag("warn", foreground="#d9b400")
            buf.create_tag("head", weight=700)
            sw.set_child(self.log)
            rb.append(sw)
            self.result.set_child(rb)
            right.append(self.result)
            main.append(right)

            self.pages = []
            self.titles = {}
            self.add_page("home", t("p_home"), ("user-home-symbolic", "go-home-symbolic"), self.page_home())
            self.add_page("mon", t("p_mon"), ("utilities-system-monitor-symbolic", "org.gnome.SystemMonitor-symbolic", "view-grid-symbolic"), self.page_mon())
            self.add_page("modes", t("p_modes"), ("power-profile-performance-symbolic", "speedometer-symbolic", "system-run-symbolic"), self.page_modes())
            self.add_page("gpu", t("p_gpu"), ("video-display-symbolic", "computer-symbolic"), self.page_gpu())
            self.add_page("system", t("p_system"), ("preferences-system-symbolic", "emblem-system-symbolic"), self.page_system())
            self.deck = deck_model()
            if self.deck:
                self.add_page("deck", t("p_deck"), ("input-gaming-symbolic", "applications-games-symbolic"), self.page_deck())
            self.laptop_row = self.add_page("laptop", t("t_bat") if self.deck else t("p_laptop"), ("computer-laptop-symbolic", "battery-full-symbolic"), self.page_laptop())
            self.laptop_row.set_visible(battery_dir() is not None)
            self.add_page("tips", t("p_tips"), ("dialog-information-symbolic", "help-about-symbolic"), self.page_tips())
            self.add_page("settings", t("p_settings"), ("emblem-system-symbolic", "preferences-system-symbolic"), self.page_settings())
            self.nav.connect("row-selected", self.on_nav)
            self.nav.select_row(self.nav.get_row_at_index(0))

            self.load_summary()
            self.tick()
            GLib.timeout_add(1000, self.tick)
            self.refresh_kv()
            GLib.timeout_add_seconds(6, self.refresh_kv)

        # ---------- навигация
        def add_page(self, name, title, icons, content):
            row = Gtk.ListBoxRow()
            rb = box(Gtk.Orientation.HORIZONTAL, 12)
            rb.append(icon(*icons))
            rb.append(label(title, wrap=False))
            row.set_child(rb)
            row.set_name(name)
            self.titles[name] = title
            self.nav.append(row)
            sw = Gtk.ScrolledWindow()
            sw.set_policy(Gtk.PolicyType.NEVER, Gtk.PolicyType.AUTOMATIC)
            content.set_margin_end(6)
            sw.set_child(content)
            self.stack.add_named(sw, name)
            self.pages.append(name)
            return row

        def on_nav(self, lb, row):
            if row is None:
                return
            self.stack.set_visible_child_name(row.get_name())
            self.page_title.set_label(self.titles.get(row.get_name(), ""))
            if row.get_name() == "system" and hasattr(self, "sf_box"):
                self.refresh_sysfacts()     # состояние системы — свежее каждый раз, когда открываем раздел

        def show_page(self, name):
            for i in range(len(self.pages)):
                row = self.nav.get_row_at_index(i)
                if row is not None and row.get_name() == name:
                    self.nav.select_row(row)

        # ---------- «Главное»
        def page_home(self):
            pg = box(Gtk.Orientation.VERTICAL, 10)
            c = card(t("pc"))
            grid = Gtk.Grid(column_spacing=18, row_spacing=6)
            self.info = {}
            keys = ("i_model", "i_cpu", "i_gpu", "i_ram", "i_disk", "i_os", "i_kernel", "i_desktop", "i_up")
            for i, k in enumerate(keys):
                grid.attach(label(t(k), "go-dim", wrap=False), (i % 2) * 2, i // 2, 1, 1)
                v = label("…", wrap=False, selectable=True)
                v.set_ellipsize(Pango.EllipsizeMode.END)
                v.set_hexpand(True)
                grid.attach(v, (i % 2) * 2 + 1, i // 2, 1, 1)
                self.info[k] = v
            c.append(grid)
            pg.append(c)

            fb = Gtk.FlowBox()
            fb.set_selection_mode(Gtk.SelectionMode.NONE)
            fb.set_max_children_per_line(4)
            fb.set_min_children_per_line(2)
            fb.set_homogeneous(True)
            fb.set_row_spacing(8)
            fb.set_column_spacing(8)
            self.tiles = {}
            bat = battery_dir() is not None
            for k in ("t_cpu", "t_gpu", "t_ram", "t_disk", "t_net", "t_procs", "t_bat" if bat else "t_svcs", "i_up"):
                tl = Tile(t(k))
                self.tiles[k] = tl
                fb.insert(tl.w, -1)
            pg.append(fb)

            q = card(t("quick"), t("quick_d"))
            row = box(Gtk.Orientation.HORIZONTAL, 8)
            row.append(self.act_button(t("b_game"), ["--game"], "suggested-action"))
            row.append(self.act_button(t("b_quiet"), ["--quiet"]))
            row.append(self.act_button(t("b_restore"), ["--restore"]))
            q.append(row)
            self.now_label = label("", "go-dim")
            q.append(self.now_label)
            pg.append(q)
            return pg

        def load_summary(self):
            def work():
                d = {"i_model": pc_model(), "i_cpu": cpu_name(), "i_disk": storage(), "i_os": os_name(),
                     "i_kernel": rd("/proc/sys/kernel/osrelease") or "—", "i_desktop": desktop_name()}
                m = meminfo().get("MemTotal", 0)
                d["i_ram"] = human(m) if m else t("unknown")
                GLib.idle_add(lambda: [self.info[k].set_label(v) for k, v in d.items()] and False)
            threading.Thread(target=work, daemon=True).start()

        # ---------- «Датчики»
        def page_mon(self):
            pg = box(Gtk.Orientation.VERTICAL, 10)
            self.mon = {}
            # запись датчиков в файл — кнопка и путь к файлу (как на Windows)
            self.slog = SensorLog()          # не self.log: так зовётся текстовое поле журнала действий
            row = box(Gtk.Orientation.HORIZONTAL, 12)
            self.log_btn = button(t("log_start"), self.toggle_log, "go-log-btn")
            self.log_info = label("", "go-dim", "go-small", wrap=False)
            self.log_info.set_ellipsize(Pango.EllipsizeMode.MIDDLE)      # длинный путь не растягивает окно
            self.log_info.set_hexpand(True)
            row.append(self.log_btn)
            row.append(self.log_info)
            pg.append(row)
            sens = card(t("sens_title"), t("sens_open_d"))
            sens.append(left(button(t("sens_open"), self.open_sensors, "suggested-action")))
            pg.append(sens)

            def metric_card(key, title, hist):
                c = card()
                top = box(Gtk.Orientation.HORIZONTAL, 14)
                left = box(Gtk.Orientation.VERTICAL, 6)
                left.set_hexpand(True)
                head = label(title, "go-head", wrap=False)
                big = label("—", "go-big", wrap=False)
                det = Gtk.Grid(column_spacing=16, row_spacing=3)
                left.append(head)
                left.append(big)
                left.append(det)
                top.append(left)
                g = Graph(self.sm.hist[hist])
                gb = box(Gtk.Orientation.VERTICAL, 2)
                gb.append(g.w)
                cap = label(t("graph_min"), "go-dim", "go-small", wrap=False, xalign=1.0)
                cap.set_margin_top(2)
                gb.append(cap)
                top.append(gb)
                c.append(top)
                self.mon[key] = (head, big, det, g)
                pg.append(c)

            metric_card("cpu", t("i_cpu"), "cpu")
            # ядра (или потоки) процессора: у каждого своя плитка с графиком за минуту (как в Windows)
            cc = card(*(t(k) for k in (("threads_title", "threads_desc") if per_thread() else ("cores_title", "cores_desc"))))
            self.core_flow = Gtk.FlowBox()
            self.core_flow.set_selection_mode(Gtk.SelectionMode.NONE)
            self.core_flow.set_homogeneous(True)
            self.core_flow.set_min_children_per_line(2)
            self.core_flow.set_max_children_per_line(8)
            self.core_flow.set_column_spacing(8)
            self.core_flow.set_row_spacing(8)
            cc.append(self.core_flow)
            self.core_tiles = {}
            pg.append(cc)
            metric_card("gpu", t("i_gpu"), "gpu")
            metric_card("mem", t("mem_disk_net"), "ram")
            c = card(t("top"), t("top_d"))
            self.top_grid = Gtk.Grid(column_spacing=24, row_spacing=4)
            c.append(self.top_grid)
            pg.append(c)
            return pg

        def set_details(self, grid, pairs):
            child = grid.get_first_child()
            while child is not None:
                nxt = child.get_next_sibling()
                grid.remove(child)
                child = nxt
            for i, (k, v) in enumerate(pairs):
                grid.attach(label(k, "go-dim", "go-small", wrap=False), (i % 3) * 2, i // 3, 1, 1)
                grid.attach(label(v, "go-small", wrap=False), (i % 3) * 2 + 1, i // 3, 1, 1)

        # ---------- «Режимы»
        def page_modes(self):
            pg = box(Gtk.Orientation.VERTICAL, 10)
            for tk, dk, args, cls in (("game_t", "game_d", ["--game"], "suggested-action"), ("quiet_t", "quiet_d", ["--quiet"], None)):
                c = card(t(tk), t(dk))
                c.append(self.act_button(t("b_game") if args == ["--game"] else t("b_quiet"), args, cls, halign=True))
                pg.append(c)
            c = card(t("state_t"))
            self.state_grid = Gtk.Grid(column_spacing=18, row_spacing=4)
            c.append(self.state_grid)
            pg.append(c)
            c = card(t("restore_t"), t("restore_d"))
            c.append(self.act_button(t("b_restore"), ["--restore"], None, halign=True))
            pg.append(c)
            c = card(t("gm_t"))
            self.gm_label = label("", selectable=True)
            self.mh_label = label("", selectable=True)
            c.append(self.gm_label)
            c.append(self.mh_label)
            pg.append(c)
            return pg

        # ---------- «Видеокарта»
        # ---------- «Система»: подкачка для работы и для игр, с откатом; на Steam Deck — с оговоркой про SteamOS
        def page_system(self):
            pg = box(Gtk.Orientation.VERTICAL, 10)
            sb_name = sandbox_name()
            if sb_name:
                pg.append(card(t("sandbox_t"), t("sandbox_d", t("container") if sb_name == "container" else sb_name)))
            hc = card(t("sf_t"), t("sf_d"))
            self.sf_box = box(Gtk.Orientation.VERTICAL, 4)
            hc.append(self.sf_box)
            hr = box(Gtk.Orientation.HORIZONTAL, 8)
            hr.append(button(t("sf_refresh"), self.refresh_sysfacts))
            self.jb = button(t("sf_trim_btn"), self.ask_journal_trim, "destructive-action")
            self.action_buttons.append(self.jb)
            hr.append(self.jb)
            hc.append(hr)
            pg.append(hc)
            self.refresh_sysfacts()
            c = card(t("sys_t"), t("sys_d"))
            self.sys_state = label("", "go-dim")
            c.append(self.sys_state)
            dm = deck_model()    # страница создаётся раньше self.deck — проверяем здесь
            row = self.swap_row = box(Gtk.Orientation.HORIZONTAL, 8)
            if not dm:           # на обычном ПК — и для работы, и для игр; на Steam Deck — только для игр
                row.append(self.act_button(t("sys_work"), ["--swappiness", "60"], None, halign=True))
            row.append(self.act_button(t("sys_games"), ["--swappiness", "10"], "suggested-action", halign=True))
            c.append(row)
            pg.append(c)
            cl = card(t("cl_t"), t("cl_d"))
            cl.append(left(button(t("cl_btn"), self.open_cleanup, "suggested-action")))
            pg.append(cl)
            pg.append(self.smart_card())
            if dm:
                pg.append(card(t("sys_deck_t"), t("sys_deck_d")))
            return pg

        def smart_card(self):
            c = card(L4("Здоровье дисков (SMART)", "Здоров'я дисків (SMART)", "Disk health (SMART)", "Laufwerkszustand (SMART)"),
                     L4("Только чтение: на диске ничего не меняется. Чтение SMART спрашивает пароль администратора.",
                        "Лише читання: на диску нічого не змінюється. Читання SMART питає пароль адміністратора.",
                        "Read-only: nothing on the disk is changed. Reading SMART asks for the administrator password.",
                        "Nur Lesezugriff: auf dem Datenträger wird nichts geändert. Das Lesen von SMART fragt nach dem Administratorpasswort."))
            self.smart_text = label("", "go-dim", wrap=True)
            c.append(self.smart_text)
            row = box(Gtk.Orientation.HORIZONTAL, 8)
            self.smart_install_btn = button(L4("Установить smartmontools", "Встановити smartmontools", "Install smartmontools", "smartmontools installieren"),
                                            self.do_smart_install, "suggested-action")
            self.smart_read_btn = button(L4("Прочитать SMART", "Прочитати SMART", "Read SMART", "SMART lesen"), self.do_smart_read, "suggested-action")
            self.action_buttons += [self.smart_install_btn, self.smart_read_btn]
            row.append(self.smart_install_btn)
            row.append(self.smart_read_btn)
            c.append(row)
            self.smart_refresh_card()
            return c

        def smart_refresh_card(self):
            has = smartctl_path() is not None
            self.smart_install_btn.set_visible(not has)
            self.smart_read_btn.set_visible(has)
            if SMART_CACHE:
                self.smart_text.set_label(smart_summary_text(SMART_CACHE))
            elif has:
                self.smart_text.set_label(L4("Нажми «Прочитать SMART», понадобится пароль администратора.",
                                             "Натисни «Прочитати SMART», знадобиться пароль адміністратора.",
                                             "Press «Read SMART»; the administrator password is needed.",
                                             "Drücke „SMART lesen“; das Administratorpasswort wird gebraucht."))
            else:
                self.smart_text.set_label(L4("smartmontools не установлен. Нажми «Установить smartmontools», понадобится пароль администратора.",
                                             "smartmontools не встановлено. Натисни «Встановити smartmontools», знадобиться пароль адміністратора.",
                                             "smartmontools is not installed. Press «Install smartmontools»; the administrator password is needed.",
                                             "smartmontools ist nicht installiert. Drücke „smartmontools installieren“; das Administratorpasswort wird gebraucht."))

        def do_smart_install(self):
            self.run_action(["--smart-install"], root=True)

        def do_smart_read(self):
            if self.busy:
                return
            self.set_busy(True)
            self.smart_read_btn.set_sensitive(False)
            self.smart_text.set_label(L4("Читаю SMART…", "Читаю SMART…", "Reading SMART…", "SMART wird gelesen…"))

            def work():
                code, out = run_engine(["--smart-read"], root=True)
                data = smart_parse_output(out) if code == 0 else {}

                def ui():
                    self.set_busy(False)
                    self.smart_read_btn.set_sensitive(True)
                    if data:
                        SMART_CACHE.clear()
                        SMART_CACHE.update(data)
                        self.sr.hw_started = False      # сведения о дисках перечитаем уже с SMART
                        self.smart_refresh_card()
                    elif code != 0:
                        self.smart_text.set_label(out or t("failed", code))
                    else:
                        self.smart_text.set_label(L4("Диски не отдали данных SMART.", "Диски не віддали даних SMART.",
                                                     "The disks gave no SMART data.", "Die Datenträger lieferten keine SMART-Daten."))
                    return False
                GLib.idle_add(ui)
            threading.Thread(target=work, daemon=True).start()

        # ---------- состояние системы: читаем в фоне, ничего не меняем
        def refresh_sysfacts(self):
            def work():
                rows = system_facts()
                GLib.idle_add(lambda: self.show_sysfacts(rows) or False)
            threading.Thread(target=work, daemon=True).start()

        def show_sysfacts(self, rows):
            if not hasattr(self, "sf_box"):
                return
            clear(self.sf_box)
            self.jb.set_visible(any(mark == "big_journal" for _, _, mark in rows))
            for text, lvl, _ in rows:
                mark = "✔ " if lvl == "ok" else "⚠ " if lvl in ("warn", "bad") else ""
                cls = ("go-bad",) if lvl == "bad" else ("go-dim",) if lvl == "dim" else ()
                self.sf_box.append(label(mark + text, *cls, wrap=True))

        def ask_journal_trim(self):
            # старые записи журнала удаляются насовсем — только после подтверждения
            if hasattr(Gtk, "AlertDialog"):
                dlg = Gtk.AlertDialog(message=t("sf_trim_q"), detail=t("sf_trim_detail"))
                dlg.set_buttons([t("cancel_b"), t("sf_trim_go")])
                dlg.set_cancel_button(0)
                dlg.set_default_button(0)

                def done(d, res):
                    try:
                        if d.choose_finish(res) == 1:
                            self.run_action(["--journal-trim"], root=True)
                    except GLib.Error:
                        pass
                dlg.choose(self.win, None, done)
            else:
                dlg = Gtk.MessageDialog(transient_for=self.win, modal=True, message_type=Gtk.MessageType.QUESTION,
                                        buttons=Gtk.ButtonsType.YES_NO, text=t("sf_trim_q"))
                dlg.connect("response", lambda d, r: (d.destroy(), r == Gtk.ResponseType.YES and self.run_action(["--journal-trim"], root=True)))
                dlg.present()

        # ---------- окно очистки: миниатюры и программы, которые закрыть — только по галочке
        def open_cleanup(self):
            win = Gtk.Window(title=t("cl_title"))
            win.set_titlebar(Gtk.HeaderBar())
            win.set_transient_for(self.win)
            win.set_modal(True)
            win.set_default_size(540, 520)
            v = box(Gtk.Orientation.VERTICAL, 10)
            v.set_margin_top(16)
            v.set_margin_bottom(16)
            v.set_margin_start(16)
            v.set_margin_end(16)
            n, size = thumbs_size()
            th_text = label(t("cl_thumbs", n, human(size)), wrap=True)
            v.append(th_text)
            th_btn = left(button(t("cl_do_thumbs"), lambda: self.do_thumbs(th_text, th_btn)))
            th_btn.set_sensitive(n > 0)
            v.append(th_btn)
            v.append(label(t("cl_apps"), "go-head"))
            v.append(label(t("cl_warn"), "go-dim", wrap=True))
            rows = user_apps()
            checks = []
            if not rows:
                v.append(label(t("cl_none"), "go-dim", wrap=True))
            for pid, name, title, size in rows:
                cb = Gtk.CheckButton(label="%s — %s" % (title, human(size)))
                cb.item = (pid, name)
                cb.title = title
                checks.append(cb)
                v.append(cb)
            res = label("", "go-dim", wrap=True)
            if rows:
                v.append(left(button(t("cl_close_sel"), lambda: self.do_close(checks, res), "destructive-action")))
            v.append(res)
            sc = Gtk.ScrolledWindow()
            sc.set_child(v)
            sc.set_vexpand(True)
            win.set_child(sc)
            win.present()
            return win

        def do_thumbs(self, text, btn):
            btn.set_sensitive(False)
            n, size = clean_thumbs()
            text.set_label(t("cl_done_thumbs", n, human(size)))

        def do_close(self, checks, res):
            chosen = [c for c in checks if c.get_active() and c.get_sensitive()]
            if not chosen:
                res.set_label(t("cl_nothing"))
                return
            close_procs([c.item for c in chosen])
            for c in chosen:
                c.set_sensitive(False)
            res.set_label(t("cl_closing"))

            def verify():       # закрываются не сразу, а программа с несохранённым может и остаться
                running = still_running([c.item for c in chosen])
                left_open = [c for c in chosen if c.item in running]
                for c in left_open:
                    c.set_sensitive(True)
                res.set_label(t("cl_done_close", len(chosen) - len(left_open)) + ("\n" + t("cl_left", ", ".join(c.title for c in left_open)) if left_open else ""))
                return False
            GLib.timeout_add(3000, verify)

        def gpu_default(self):
            d = self.kv.get("gpu_def", "")
            if not d:                      # движок не сообщил заводское значение — говорим, а не молчим
                self.log_text("⚠ " + t("unknown"))
                return
            self.run_action(["--gpu-power", d])

        def page_gpu(self):
            pg = box(Gtk.Orientation.VERTICAL, 10)
            c = card(t("gpu_t"), t("gpu_d"))
            self.gpu_name = label("", "go-mid", wrap=False)
            self.gpu_now = label("", "go-dim")
            self.gpu_scale = Gtk.Scale.new_with_range(Gtk.Orientation.HORIZONTAL, 0, 100, 5)
            self.gpu_scale.set_digits(0)
            self.gpu_scale.set_draw_value(True)
            self.gpu_scale.set_hexpand(True)
            row = box(Gtk.Orientation.HORIZONTAL, 8)
            self.gpu_apply = button(t("apply"), lambda: self.run_action(["--gpu-power", str(int(self.gpu_scale.get_value()))]), "suggested-action")
            self.gpu_def = button(t("default"), self.gpu_default)
            self.action_buttons += [self.gpu_apply, self.gpu_def]
            row.append(self.gpu_apply)
            row.append(self.gpu_def)
            self.gpu_note = label("", "go-dim")
            for w in (self.gpu_name, self.gpu_now, self.gpu_scale, row, self.gpu_note):
                c.append(w)
            self.gpu_ctrl = [self.gpu_scale, row]
            pg.append(c)
            d = card(t("drv_t"))
            self.drv_label = label("")
            d.append(self.drv_label)
            pg.append(d)
            return pg

        # ---------- «Steam Deck»
        def page_deck(self):
            pg = box(Gtk.Orientation.VERTICAL, 10)
            c = card()
            c.append(label(self.deck, "go-big", wrap=False))
            c.append(label(t("deck_os", os_release("PRETTY_NAME") or "SteamOS"), "go-dim"))
            self.deck_apu = label("", "go-dim")
            self.deck_fan = label("", "go-dim")
            h = battery_health()
            c.append(self.deck_apu)
            c.append(self.deck_fan)
            if h:
                c.append(label(t("bat_health", fmt(h, 0)), "go-dim"))
            pg.append(c)
            c = card(t("deck_tips_t"))
            for i in range(1, 6):
                c.append(label("•  " + t("tipd%d" % i), selectable=True))
            pg.append(c)
            return pg

        # ---------- «Ноутбук»
        def page_laptop(self):
            pg = box(Gtk.Orientation.VERTICAL, 10)
            c = card(t("bat_t"))
            self.bat_big = label("—", "go-big", wrap=False)
            self.bat_draw = label("", "go-dim")
            c.append(self.bat_big)
            c.append(self.bat_draw)
            hl = battery_health()
            if hl:
                c.append(label(t("bat_health", fmt(hl, 0)), "go-dim"))
            c.append(label(t("lap_tip"), "go-dim"))
            pg.append(c)
            c = card(t("lim_t"), t("lim_d"))
            self.lim_now = label("", "go-dim")
            c.append(self.lim_now)
            self.lim_row = box(Gtk.Orientation.HORIZONTAL, 8)
            for n in (60, 80, 100):
                b = button("%d %%" % n if LANG != "en" else "%d%%" % n, lambda n=n: self.run_action(["--charge-limit", str(n)]))
                self.action_buttons.append(b)
                self.lim_row.append(b)
            c.append(self.lim_row)
            self.cm_box = box(Gtk.Orientation.HORIZONTAL, 12)
            self.cm_box.append(label(t("cm_t") + "\n" + t("cm_d")))
            self.cm_switch = Gtk.Switch(valign=Gtk.Align.CENTER)
            self.cm_switch.connect("notify::active", self.on_cm)
            self.cm_box.append(self.cm_switch)
            c.append(self.cm_box)
            self.lim_none = label(t("lim_none"), "go-dim")
            c.append(self.lim_none)
            pg.append(c)
            return pg

        def on_cm(self, sw, _):
            if getattr(self, "_cm_filling", False):
                return
            want = "60" if sw.get_active() else "100"
            if (self.kv.get("conservation") == "1") != sw.get_active():
                self.run_action(["--charge-limit", want])

        # ---------- «Советы»
        def page_tips(self):
            pg = box(Gtk.Orientation.VERTICAL, 10)
            c = card(t("tips_t"))
            for i in range(1, 7):
                c.append(label("•  " + t("tip%d" % i), selectable=True))
            pg.append(c)
            return pg

        # ---------- «Настройки»
        def page_settings(self):
            pg = box(Gtk.Orientation.VERTICAL, 10)
            c = card(t("lang_t"), t("lang_d"))
            dd = Gtk.DropDown.new_from_strings(list(LANG_NAMES))
            dd.set_selected(IDX)
            dd.set_halign(Gtk.Align.START)
            dd.connect("notify::selected", self.on_lang)
            c.append(dd)
            pg.append(c)
            c = card(t("inst_t"), t("inst_d"))
            self.inst_state = label("", "go-dim")
            self.inst_state.set_visible(False)
            row = box(Gtk.Orientation.HORIZONTAL, 8)
            # в свою папку — без пароля; если программа стоит в системе, обновляем её там же
            self.inst_btn = button(t("inst_b"), lambda: self.run_action(["--install"], root=self.kv.get("install_scope") == "system"), "suggested-action")
            self.action_buttons.append(self.inst_btn)
            self.uninst_btn = button(t("uninst_b"), self.ask_uninstall, "destructive-action")
            self.action_buttons.append(self.uninst_btn)
            row.append(self.inst_btn)
            row.append(self.uninst_btn)
            c.append(self.inst_state)
            c.append(row)
            pg.append(c)
            c = card(t("upd_t"), t("upd_d", VERSION))
            row = box(Gtk.Orientation.HORIZONTAL, 8)
            self.upd_btn = button(t("upd_b"), self.check_update)
            self.upd_page = button(t("open_page"), lambda: open_uri(getattr(self, "_rel_url", "https://github.com/%s/releases/latest" % REPO)))
            self.upd_page.set_visible(False)
            row.append(self.upd_btn)
            row.append(self.upd_page)
            self.upd_label = label("", "go-dim")
            self.upd_label.set_visible(False)
            c.append(row)
            c.append(self.upd_label)
            pg.append(c)
            # «Конфиденциальность» — PRIVACY.md на GitHub, раздел на языке окна
            anchor = {"en": "", "de": "#deutsch", "uk": "#українська", "ru": "#русский"}[LANG]
            for title, desc, buttons in ((t("report_t"), t("report_d"), ((t("report_b"), lambda: issue_url(self.kv.get("gpu_name") or other_gpu_name())),)),
                                         (t("about_t"), t("about_d"), ((t("privacy_b"), lambda: "https://github.com/%s/blob/main/PRIVACY.md%s" % (REPO, anchor)),
                                                                       (t("about_b"), lambda: "https://github.com/%s" % REPO)))):
                c = card(title, desc)
                row = box(Gtk.Orientation.HORIZONTAL, 8)
                for cap, url in buttons:
                    row.append(button(cap, lambda url=url: open_uri(url())))
                c.append(row)
                pg.append(c)
            return pg

        def on_lang(self, dd, _):
            i = dd.get_selected()
            if i >= len(LANGS) or LANGS[i] == LANG:
                return
            _conf_set("lang", LANGS[i])
            env = os.environ.copy()
            env["GO_LANG"] = LANGS[i]
            env.pop("GO_FORCE_LANG", None)
            try:
                subprocess.Popen([sys.executable, os.path.abspath(__file__)], env=env, start_new_session=True)
            except OSError:
                return
            self.app.quit()

        def ask_uninstall(self):
            if hasattr(Gtk, "AlertDialog"):
                dlg = Gtk.AlertDialog(message=t("uninst_b"), detail=t("uninst_q"))
                dlg.set_buttons([t("cancel_b"), t("uninst_b")])
                dlg.set_cancel_button(0)
                dlg.set_default_button(0)

                def done(d, res):
                    try:
                        if d.choose_finish(res) == 1:
                            self.run_action(["--uninstall"], root=uninstall_needs_root(self.kv))
                    except GLib.Error:
                        pass
                dlg.choose(self.win, None, done)
            else:
                dlg = Gtk.MessageDialog(transient_for=self.win, modal=True, message_type=Gtk.MessageType.QUESTION,
                                        buttons=Gtk.ButtonsType.YES_NO, text=t("uninst_q"))
                dlg.connect("response", lambda d, r: (d.destroy(), r == Gtk.ResponseType.YES and self.run_action(["--uninstall"], root=uninstall_needs_root(self.kv))))
                dlg.present()

        def check_update(self):
            self.upd_label.set_label(t("upd_checking"))
            self.upd_label.set_visible(True)
            self.upd_btn.set_sensitive(False)

            def work():
                try:
                    v, url = latest_release()
                    newer = version_tuple(v) > version_tuple(VERSION)
                    msg = t("upd_new", v) if newer else t("upd_latest")
                except Exception as e:
                    newer, url, msg = False, None, t("upd_fail", str(e))

                def ui():
                    self.upd_btn.set_sensitive(True)
                    self.upd_label.set_label(msg)
                    if newer:
                        self._rel_url = url
                        self.upd_page.set_visible(True)
                    return False
                GLib.idle_add(ui)
            threading.Thread(target=work, daemon=True).start()

        # ---------- действия
        def act_button(self, text, args, cls=None, halign=False, root=True):
            b = button(text, lambda: self.run_action(args, root), *([cls] if cls else []))
            if halign:
                b.set_halign(Gtk.Align.START)
            self.action_buttons.append(b)
            return b

        def log_text(self, text, clear=True):
            buf = self.log.get_buffer()
            if clear:
                buf.set_text("")
            for line in text.splitlines():
                tag = "ok" if line.startswith("✔") else "warn" if line.startswith("⚠") else None
                end = buf.get_end_iter()
                if tag:
                    buf.insert_with_tags_by_name(end, line + "\n", tag)
                elif line.strip() and not line.startswith(" ") and not line.endswith(".") and len(line) < 60:
                    buf.insert_with_tags_by_name(end, line + "\n", "head")
                else:
                    buf.insert(end, line + "\n")
            self.result.set_reveal_child(True)

        def set_busy(self, on):      # два действия с правами администратора сразу не запускаем
            self.busy = on
            for b in self.action_buttons:
                b.set_sensitive(not on)

        def run_action(self, args, root=True):
            if self.busy or not args or not all(args):
                return
            self.set_busy(True)
            self.log_text("…  " + t("working"))

            def work():
                code, out = run_engine(args, root)

                def ui():
                    self.set_busy(False)
                    self.log_text(out or ("✔ OK" if code == 0 else t("failed", code)))
                    self.refresh_kv(full=True)
                    if hasattr(self, "sf_box"):
                        self.refresh_sysfacts()
                    if hasattr(self, "smart_text"):
                        self.smart_refresh_card()
                    return False
                GLib.idle_add(ui)
            threading.Thread(target=work, daemon=True).start()

        # ---------- обновление цифр
        def refresh_kv(self, full=False):
            self.kv_full = self.kv_full or full      # full — после действия: видеокарту спросить обязательно, даже если она засыпает
            if self.kv_busy:           # прошлый опрос ещё идёт: спросим ещё раз сразу после него, чтобы не показать старое
                self.kv_again = True
                return True
            rest = self.sm.gpu_rest() and not self.kv_full
            self.kv_busy, self.kv_again, self.kv_full = True, False, False

            def work():
                kv = fresh_kv(self.kv, engine_kv(rest))

                def ui():
                    self.kv_busy = False
                    if self.kv_again:
                        self.refresh_kv()
                    else:
                        self.apply_kv(kv)
                    return False
                GLib.idle_add(ui)
            threading.Thread(target=work, daemon=True).start()
            return True

        def apply_kv(self, kv):
            self.kv = kv
            if hasattr(self, "sys_state"):
                sw, kind = kv.get("swappiness"), swap_kind()
                self.sys_state.set_label(t({"zram": "sys_zram", "none": "sys_noswap"}.get(kind, "sys_state"), sw) if sw else t("unknown"))
                self.swap_row.set_visible(kind == "disk")
            onoff = lambda v: t("on") if v == "1" else t("off") if v == "0" else t("none")
            prof = kv.get("ppd") or kv.get("profile") or t("none")
            parts = [prof]
            if kv.get("boost"):
                parts.append("Boost " + onoff(kv.get("boost")))
            if kv.get("gpu") in ("nvidia", "amd") and kv.get("gpu_cur"):
                parts.append("%s %s" % (t("p_gpu"), kv.get("gpu_cur")) + (" W" if LANG in ("en", "de") else " Вт"))
            parts.append(t({"1": "changed", "?": "maybe_changed"}.get(kv.get("changed"), "nothing_changed")))
            self.now_label.set_label(t("now", " · ".join(parts)))
            # «Режимы» — что включено
            pairs = [(t("s_profile"), prof), (t("s_gov"), kv.get("governor") or t("none")), (t("s_boost"), onoff(kv.get("boost")))]
            if kv.get("gpu") in ("nvidia", "amd"):
                pairs.append((t("s_gpu"), "%s / %s" % (kv.get("gpu_cur", "?"), kv.get("gpu_max", "?")) + (" W" if LANG in ("en", "de") else " Вт")))
            if kv.get("maxmap"):
                pairs.append((t("s_maxmap"), kv["maxmap"]))
            if kv.get("splitlock"):
                pairs.append((t("s_split"), onoff(kv["splitlock"])))
            child = self.state_grid.get_first_child()
            while child is not None:
                nxt = child.get_next_sibling()
                self.state_grid.remove(child)
                child = nxt
            for i, (k, v) in enumerate(pairs):
                self.state_grid.attach(label(k, "go-dim", wrap=False), 0, i, 1, 1)
                self.state_grid.attach(label(v, wrap=False), 1, i, 1, 1)
            self.gm_label.set_label(t("gm_on") if kv.get("gamemode") == "1" else t("gm_off", pkg_cmd("gamemode")))
            self.mh_label.set_label(t("mh_on") if kv.get("mangohud") == "1" else t("mh_off", pkg_cmd("mangohud")))
            # «Видеокарта»
            g = kv.get("gpu", "none")
            self.gpu_now.set_visible(g in ("nvidia", "amd"))
            if g in ("nvidia", "amd"):
                self.gpu_name.set_label(kv.get("gpu_name", ""))
                self.gpu_now.set_label(t("gpu_now", kv.get("gpu_cur", "?"), kv.get("gpu_def", "?"), kv.get("gpu_min", "?"), kv.get("gpu_max", "?")))
                can = kv.get("gpu_can") == "1"
                for w in self.gpu_ctrl:
                    w.set_visible(can)
                if can:
                    lo, hi = num(kv.get("gpu_min"), 0), num(kv.get("gpu_max"), 0)
                    if hi > lo and not self.busy:
                        self.gpu_scale.set_range(lo, hi)
                        self.gpu_scale.clear_marks()
                        self.gpu_scale.add_mark(num(kv.get("gpu_def"), lo), Gtk.PositionType.BOTTOM, t("default"))
                        if not getattr(self, "_gpu_set", False):
                            self.gpu_scale.set_value(num(kv.get("gpu_cur"), lo))
                            self._gpu_set = True
                self.gpu_note.set_label("" if can else t("gpu_cant"))
                self.drv_label.set_label(t("drv_nv") if g == "nvidia" else t("drv_amd"))
            else:
                self.gpu_name.set_label((kv.get("gpu_name") or "NVIDIA") if g == "sleep" else "")
                for w in self.gpu_ctrl:
                    w.set_visible(False)
                other = self.sm.snap.get("gpu_name") if self.sm.snap.get("gpu_kind") in ("none", "amd") else None      # amd — встроенная Radeon
                if g == "sleep":
                    self.gpu_note.set_label(t("gpu_sleep_d"))
                elif nvidia_present():
                    self.gpu_name.set_label(other if other and "NVIDIA" in other else "NVIDIA")
                    self.gpu_note.set_label(t("gpu_nodrv"))
                elif other:
                    self.gpu_name.set_label(other)
                    self.gpu_note.set_label(t("gpu_other"))
                else:
                    self.gpu_note.set_label(t("gpu_none"))
                self.drv_label.set_label(t("drv_nv") + "\n" + t("drv_amd") if g != "sleep" else t("drv_amd" if kv.get("gpu_name") else "drv_nv"))
            # «Ноутбук»
            kind = kv.get("charge_kind", "none")
            self.lim_row.set_visible(kind in ("threshold", "deck"))
            self.cm_box.set_visible(kind == "ideapad")
            self.lim_none.set_visible(kind == "none")
            self.lim_now.set_label(t("lim_now", kv.get("charge")) if kind in ("threshold", "deck") and kv.get("charge") else "")
            self._cm_filling = True
            self.cm_switch.set_active(kv.get("conservation") == "1")
            self._cm_filling = False
            # «Настройки»
            state = install_state(kv)
            iv = kv.get("installed_version") or "?"
            self.inst_state.set_label("" if state == "none" else t("inst_yes") if state == "same" else t("inst_" + state, iv, VERSION))
            self.inst_state.set_visible(state != "none")
            self.inst_btn.set_label(t("inst_upd" if state == "old" else "inst_b"))
            self.inst_btn.set_visible(state in ("none", "old"))
            self.uninst_btn.set_visible(state != "none")
            return False

        def open_sensors(self):
            if self.sensor_win is None:
                self.sensor_win = SensorWindow(self)
            self.sensor_win.open()

        def toggle_log(self):
            if self.slog.active:
                path = self.slog.path
                self.slog.stop()
                self.log_btn.set_label(t("log_start"))
                self.log_info.set_label(t("log_saved", path) if path else "")
                return
            s = self.sm.snap or self.sm.sample()
            self.slog.start(s)
            if self.slog.error:
                self.log_info.set_label(t("log_error", self.slog.error))
                return
            self.log_btn.set_label(t("log_stop"))
            self.log_info.set_label(t("log_writing", self.slog.path))

        def build_core_tiles(self, ids):
            clear(self.core_flow)
            self.core_tiles = {}
            for cid in ids:
                w = box(Gtk.Orientation.VERTICAL, 4, "go-tile")
                w.set_size_request(150, -1)
                name = label("", "go-dim", "go-small", wrap=False)
                val = label("—", "go-core-val", wrap=False)
                g = Graph(self.sm.core_hist.setdefault(cid, deque([0.0] * 60, maxlen=60)))
                g.set_size_request(-1, 40)
                w.append(name)
                w.append(val)
                w.append(g)
                self.core_flow.append(w)
                self.core_tiles[cid] = (name, val, g)

        def update_cores(self, s):
            ids = s.get("core_ids") or []
            if set(ids) != set(self.core_tiles):      # появились или пропали ядра — плитки строим заново
                self.build_core_tiles(ids)
            vals = dict(zip(ids, s.get("cores") or []))
            for cid in ids:
                name, val, g = self.core_tiles[cid]
                name.set_label("%s %d" % (t("thread" if per_thread() else "core"), cid + 1))
                v = vals.get(cid)
                val.set_label("—" if v is None else fmt(v, 0) + "%")
                if v is not None and v >= 80:
                    val.add_css_class("go-bad")
                else:
                    val.remove_css_class("go-bad")
                g.queue_draw()

        def tick(self):
            try:
                s = self.sm.sample()
            except Exception as e:      # не роняем окно из-за одного датчика
                print("sample:", e, file=sys.stderr)
                return True
            if self.slog.active:
                self.slog.write(s)
                if self.slog.error:     # не получилось записать — останавливаем и говорим почему
                    self.log_btn.set_label(t("log_start"))
                    self.log_info.set_label(t("log_error", self.slog.error))
            W = " W" if LANG in ("en", "de") else " Вт"
            pct = lambda v: "—" if v is None else fmt(v, 0) + "%"
            # плитки «Главного»
            self.info["i_up"].set_label(s["uptime"])
            self.info["i_gpu"].set_label(s.get("gpu_name") or (t("gpu_sleep") if s.get("gpu_kind") == "sleep" else self.kv.get("gpu_name") or "—"))
            self.tiles["t_cpu"].set(pct(s["cpu"]), (fmt(s["freq"], 2) + (" GHz" if LANG in ("en", "de") else " ГГц")) if s["freq"] else "")
            gk = s.get("gpu_kind")
            if gk == "sleep":       # «спит» — крупно, «бережёт батарею» — в углу: вместе в плитку не помещаются
                self.tiles["t_gpu"].set(*t("gpu_sleep").split(" — "))
            else:
                self.tiles["t_gpu"].set(pct(s.get("gpu_util")) if gk in ("nvidia", "amd") else "—", (fmt(s["gpu_temp"], 0) + " °C") if s.get("gpu_temp") else "")
            self.tiles["t_ram"].set(pct(s["ram_pct"]), "%s / %s" % (human(s["ram_used"]), human(s["ram_total"])))
            dp = s["disk_used"] * 100.0 / s["disk_total"] if s["disk_total"] else None
            self.tiles["t_disk"].set(pct(dp), "%s / %s" % (human(s["disk_used"]), human(s["disk_total"])))
            self.tiles["t_net"].set(human(s["net_rx"] + s["net_tx"]), "↑ %s  ↓ %s" % (speed(s.get("upl", 0)), speed(s.get("down", 0))))
            self.tiles["t_procs"].set(str(s["procs"]))
            if "t_bat" in self.tiles:
                self.tiles["t_bat"].set(("%d%%" % s["bat"]) if "bat" in s else "—", t("st_" + s.get("bat_status", "")) if ("st_" + s.get("bat_status", "")) in TX else s.get("bat_status", ""))
            else:
                self.tiles["t_svcs"].set(str(s["svcs"]) if s.get("svcs") is not None else "—", t("running"))
            self.tiles["i_up"].set(s["uptime"], t("since_boot"))
            # «Датчики»
            head, big, det, g = self.mon["cpu"]
            head.set_label(cpu_name_short())
            big.set_label(pct(s["cpu"]) + ("   ·   " + fmt(s["freq"], 2) + (" GHz" if LANG in ("en", "de") else " ГГц") if s["freq"] else "") +
                          ("   ·   " + fmt(s["ctemp"], 0) + " °C" if s["ctemp"] else ""))
            st = self.sm.stat.get("cpu")
            mm = ("%s · %s · %s" % (fmt(st[0], 0) + "%", fmt(st[1], 0) + "%", fmt(st[2] / st[3], 0) + "%")) if st else "—"
            self.set_details(det, [(t("threads"), str(os.cpu_count() or "?")), (t("freq_top"), (fmt(s["freq"], 2) + (" GHz" if LANG in ("en", "de") else " ГГц")) if s["freq"] else "—"),
                                   (t("temp"), fmt(s["ctemp"], 0) + " °C" if s["ctemp"] else "—"), (t("minmaxavg"), mm)])
            g.w.queue_draw()
            self.update_cores(s)
            head, big, det, g = self.mon["gpu"]
            if gk in ("nvidia", "amd"):
                head.set_label(s.get("gpu_name") or t("i_gpu"))
                big.set_label(pct(s.get("gpu_util")) + ("   ·   " + fmt(s["gpu_temp"], 0) + " °C" if s.get("gpu_temp") else "") +
                              ("   ·   " + fmt(s["gpu_power"], 0) + W if s.get("gpu_power") else ""))
                pairs = []
                if s.get("gpu_vram") is not None:
                    pairs.append((t("vram"), "%s / %s" % (human(s["gpu_vram"]), human(s.get("gpu_vram_total") or 0))))
                if s.get("gpu_clock"):
                    pairs.append((t("freq"), fmt(s["gpu_clock"], 0) + (" MHz" if LANG in ("en", "de") else " МГц")))
                if s.get("gpu_fan") is not None:
                    pairs.append((t("fan"), fmt(s["gpu_fan"], 0) + "%"))
                if s.get("gpu_limit"):
                    pairs.append((t("power"), fmt(s.get("gpu_power") or 0, 0) + " / " + fmt(s["gpu_limit"], 0) + W))
                self.set_details(det, pairs)
            else:
                head.set_label(t("i_gpu"))
                big.set_label(t("gpu_sleep") if gk == "sleep" else t("no_gpu_data"))
                self.set_details(det, [])
            g.w.queue_draw()
            head, big, det, g = self.mon["mem"]
            big.set_label("%s / %s   ·   %s" % (human(s["ram_used"]), human(s["ram_total"]), pct(s["ram_pct"])))
            self.set_details(det, [(t("free"), human(max(0, s["ram_total"] - s["ram_used"]))), (t("swap"), human(max(0, s["swap_used"]))),
                                   (t("t_disk"), "%s / %s" % (human(s["disk_used"]), human(s["disk_total"]))),
                                   (t("read"), speed(s.get("dread", 0))), (t("write"), speed(s.get("dwrite", 0))),
                                   (t("down"), speed(s.get("down", 0))), (t("up"), speed(s.get("upl", 0)))])
            g.w.queue_draw()
            # кто нагружает
            child = self.top_grid.get_first_child()
            while child is not None:
                nxt = child.get_next_sibling()
                self.top_grid.remove(child)
                child = nxt
            for j, k in enumerate(("col_name", "col_cpu", "col_ram")):
                self.top_grid.attach(label(t(k), "go-dim", "go-small", wrap=False), j, 0, 1, 1)
            for i, (name, c, rss) in enumerate(s["top"]):
                self.top_grid.attach(label(name, wrap=False), 0, i + 1, 1, 1)
                self.top_grid.attach(label(fmt(c, 1) + "%", wrap=False), 1, i + 1, 1, 1)
                self.top_grid.attach(label(human(rss), wrap=False), 2, i + 1, 1, 1)
            # «Steam Deck»
            if self.deck:
                parts = [x for x in (pct(s.get("gpu_util")) if s.get("gpu_util") is not None else "",
                                     (fmt(s["gpu_temp"], 0) + " °C") if s.get("gpu_temp") else "",
                                     (fmt(s["gpu_power"], 1) + W) if s.get("gpu_power") else "") if x]
                self.deck_apu.set_label(t("deck_apu", " · ".join(parts) or "—"))
                rpm = fan_rpm()
                self.deck_fan.set_label(t("fan_rpm", fmt(rpm, 0)) if rpm else "")
            # «Ноутбук»
            if "bat" in s:
                self.bat_big.set_label(t("bat_line", s["bat"], t("st_" + s["bat_status"]) if ("st_" + s["bat_status"]) in TX else s["bat_status"]))
                self.bat_draw.set_label(t("draw", fmt(s["bat_w"], 1)) if s.get("bat_w") else "")
            if self.sensor_win is not None and self.sensor_win.win.get_visible():
                try:
                    self.sensor_win.update(self.sr.read(s))
                except Exception as e:
                    print("sensors:", e, file=sys.stderr)
            return True

    _cpu_short = [None]

    def cpu_name_short():
        if _cpu_short[0] is None:
            _cpu_short[0] = cpu_name().split(" · ")[0]
        return _cpu_short[0]

    def snap_widget(widget, path):
        from gi.repository import Graphene
        w, h = widget.get_width(), widget.get_height()
        paint = Gtk.WidgetPaintable.new(widget)
        snap = Gtk.Snapshot.new()
        paint.snapshot(snap, w, h)
        node = snap.to_node()
        if node is None:
            return False
        tex = widget.get_native().get_renderer().render_texture(node, Graphene.Rect().init(0, 0, w, h))
        tex.save_to_png(path)
        return True

    Base = Adw.Application if Adw else Gtk.Application
    app = Base(application_id=APP_ID, flags=Gio.ApplicationFlags.NON_UNIQUE if shots_dir else Gio.ApplicationFlags.FLAGS_NONE)
    if Adw:
        Adw.StyleManager.get_default().set_color_scheme(Adw.ColorScheme.PREFER_DARK)
    state = {}

    def activate(a):
        if "w" in state:
            state["w"].win.present()
            return
        if not Adw:
            Gtk.Settings.get_default().set_property("gtk-application-prefer-dark-theme", True)
        w = Window(a)
        state["w"] = w
        w.win.present()
        if shots_dir:
            os.makedirs(shots_dir, exist_ok=True)

            def shot(path):
                # снимок всего (невидимого) экрана — так видно ровно то, что увидит человек
                if shutil.which("import") and os.environ.get("DISPLAY"):
                    subprocess.run(["import", "-window", "root", path], capture_output=True, timeout=30)
                else:
                    snap_widget(w.win.get_child() if not Adw else w.win.get_content(), path)
            pages = list(w.pages)
            step = {"i": -1}

            def next_shot():
                if step["i"] >= 0:
                    shot(os.path.join(shots_dir, "linux-%s.png" % pages[step["i"]]))
                step["i"] += 1
                if step["i"] >= len(pages):
                    def finish():
                        w.log_text("✔ " + t("inst_yes") + "\n⚠ " + t("cancelled"))
                        GLib.timeout_add(1200, lambda: (shot(os.path.join(shots_dir, "linux-result.png")), a.quit(), False)[-1])
                    if os.environ.get("GO_SENSORS_SHOT"):      # снимки окон «Все датчики» и «Очистка» для проверки вида
                        w.open_sensors()

                        def sens_done():
                            shot(os.path.join(shots_dir, "linux-sensors.png"))
                            w.sensor_win.win.set_visible(False)
                            win = w.open_cleanup()

                            def clean_done():
                                shot(os.path.join(shots_dir, "linux-cleanup.png"))
                                win.close()
                                finish()
                                return False
                            GLib.timeout_add(1500, clean_done)
                            return False
                        GLib.timeout_add(2500, sens_done)
                    else:
                        finish()
                    return False
                w.show_page(pages[step["i"]])
                return True

            def first_shot():       # первые данные уже пришли — дальше раздел за разделом
                if next_shot():
                    GLib.timeout_add(int(num(os.environ.get("GO_SHOT_MS"), 3000)), next_shot)
                return False
            GLib.timeout_add(3000, first_shot)

    app.connect("activate", activate)
    return app.run([sys.argv[0]])


if __name__ == "__main__":
    if "--selftest" in sys.argv:
        sys.exit(selftest())
    shots = os.environ.get("GO_SHOTS") or None      # самопроверка запуска через скрипт: снимки и выход
    if "--screenshots" in sys.argv:
        i = sys.argv.index("--screenshots")
        shots = sys.argv[i + 1] if i + 1 < len(sys.argv) else "shots"
    try:
        sys.exit(run_gui(shots))
    except (ImportError, ValueError) as e:
        print("GTK 4 is required: %s" % e, file=sys.stderr)
        sys.exit(3)
