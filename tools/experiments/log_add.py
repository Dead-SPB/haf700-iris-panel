#!/usr/bin/env python3
"""tools/log_add.py — добавляет переводы строк журнала в таблицу `Texts.cs`.

Строки журнала переведены по тем же ключам-оригиналам, что и интерфейс (18.12 17:53: человек
заметил, что при английском интерфейсе журнал продолжает писаться по-русски). Ключ — ровно тот
шаблон, который стоит в коде, включая начальные/конечные пробелы: склейка частей идёт как есть.

Запуск: python tools/log_add.py
"""
import io
import re

E = {
    " (по флагу --source)": (" (via the --source flag)", " (per --source-Schalter)"),
    " (пропущен играющий: {0})": (" (playing file skipped: {0})", " (spielende Datei übersprungen: {0})"),
    " (процесс={0}, порт={1}, падения={2}, awake={3})":
        (" (process={0}, port={1}, crashes={2}, awake={3})", " (Prozess={0}, Port={1}, Abstürze={2}, wach={3})"),
    " (режим ": (" (mode ", " (Modus "),
    " настроен: режим ": (" configured: mode ", " eingestellt: Modus "),
    " переключении (сеанс перезапущен не был)":
        (" switch (the session was not restarted)", " Wechsel (Sitzung wurde nicht neu gestartet)"),
    " с, порог ": (" s, threshold ", " s, Schwelle "),
    " слотов — больше панель не переваривает":
        (" slots — the panel cannot take more", " Slots — mehr schafft das Panel nicht"),
    " — карусель пуста, панель останется на последнем экране":
        (" — the carousel is empty, the panel stays on the last screen",
         " — Karussell ist leer, Panel bleibt beim letzten Bildschirm"),
    " — перекодирование займёт 10–60 с":
        (" — re-encoding takes 10–60 s", " — Neukodierung dauert 10–60 s"),
    "(или tools/apk-patch/install.ps1).": ("(or tools/apk-patch/install.ps1).", "(oder tools/apk-patch/install.ps1)."),
    ") — беру предварительный круг": (") — using the provisional circle", ") — nehme vorläufigen Kreis"),
    ") — двойной клик по строке, если надо настроить":
        (") — double-click the row to fine-tune", ") — Doppelklick auf die Zeile zum Nachstellen"),
    ", пауза ": (", dwell ", ", Verweildauer "),
    ", пауза 10 с, пороги ": (", dwell 10 s, thresholds ", ", Verweildauer 10 s, Schwellen "),
    ", скорость кольца ": (", ring speed ", ", Ringtempo "),
    ", фон state=": (", background state=", ", Hintergrund status="),
    ". Часы, текст и медиа работают; экраны значений поедут, когда датчики появятся.":
        (". Clocks, text and media keep working; the value screens will follow once sensors appear.",
         ". Uhr, Text und Medien laufen weiter; Wertbildschirme kommen, sobald Sensoren da sind."),
    "adb не найден (runtime/adb.exe)": ("adb not found (runtime/adb.exe)", "adb nicht gefunden (runtime/adb.exe)"),
    "adb не найден — список медиа на панели не получить":
        ("adb not found — cannot list media on the panel", "adb nicht gefunden — Medienliste nicht möglich"),
    "adb не найден — удалить нечем":
        ("adb not found — nothing to delete with", "adb nicht gefunden — Löschen nicht möglich"),
    "calibration.json не читается (": ("calibration.json cannot be read (", "calibration.json nicht lesbar ("),
    "dialfit: пусто": ("dialfit: empty", "dialfit: leer"),
    "langcheck: мест с русской подписью — {0}":
        ("langcheck: places with Russian captions — {0}", "langcheck: Stellen mit russischen Beschriftungen — {0}"),
    "langcheck: не записал отчёт — ": ("langcheck: could not write the report — ", "langcheck: Bericht nicht geschrieben — "),
    "langcheck: русским в чужих языках не пахнет":
        ("langcheck: no Russian left in the other languages", "langcheck: in fremden Sprachen nichts Russisches"),
    "ringlook не вышло: ": ("ringlook failed: ", "ringlook fehlgeschlagen: "),
    "themetest: до {0:F1}, после {1:F1} — ":
        ("themetest: before {0:F1}, after {1:F1} — ", "themetest: vorher {0:F1}, nachher {1:F1} — "),
    "» добавлен в карусель слотом ": ("» added to the carousel as slot ", "» zum Karussell hinzugefügt, Slot "),
    "» нет режима экрана — в карусель не добавить":
        ("» has no screen mode — cannot add it to the carousel", "» hat keinen Bildschirmmodus — nicht ins Karussell"),
    "» уже в карусели — дубль не добавляю":
        ("» is already in the carousel — no duplicate added", "» ist schon im Karussell — kein Duplikat"),
    "ТЕМА НЕ МЕНЯЕТСЯ": ("THEME DOES NOT CHANGE", "THEMA ÄNDERT SICH NICHT"),
    "а запросы шлёт только наша модификация. Установить: «APK панели…» → «наша модификация» ":
        ("and only our modified build sends requests. Install: “Panel APK…” → “our build” ",
         "und nur unsere Modifikation schickt Anfragen. Einbau: „Panel-APK…“ → „unsere Version“ "),
    "больше {0} слотов панель не показывает":
        ("the panel shows no more than {0} slots", "das Panel zeigt höchstens {0} Slots"),
    "в карусели уже ": ("the carousel already has ", "im Karussell sind schon "),
    "в карусели уже {0} слотов — больше панель не показывает, ":
        ("the carousel already has {0} slots — the panel shows no more, ",
         "im Karussell sind schon {0} Slots — mehr zeigt das Panel nicht, "),
    "в порядке": ("ok", "in Ordnung"),
    "в стоковом APK не нашёл картинок кольца — менять нечего":
        ("no ring pictures found in the stock APK — nothing to change",
         "im Stock-APK keine Ringbilder gefunden — nichts zu ändern"),
    "внимание: карусель пуста, а в файле было {0} слотов — записываем пустой список":
        ("warning: the carousel is empty but the file had {0} slots — writing an empty list",
         "Achtung: Karussell ist leer, in der Datei waren {0} Slots — schreibe leere Liste"),
    "восстанавливаем штатные настройки панели…":
        ("restoring the panel's stock settings…", "Standard-Einstellungen des Panels werden wiederhergestellt…"),
    "генератор колец: {0}, #{1:x6}/#{2:x6}, ":
        ("ring generator: {0}, #{1:x6}/#{2:x6}, ", "Ring-Generator: {0}, #{1:x6}/#{2:x6}, "),
    "диск маски: альфа {0} (0 = чёрный, как в прошивке)":
        ("mask disc: alpha {0} (0 = black, as in firmware)", "Maske: Alpha {0} (0 = schwarz, wie in der Firmware)"),
    "для «": ("for “", "für „"),
    "добавили в карусель: {0} (режим {1}, {2} с)":
        ("added to the carousel: {0} (mode {1}, {2} s)", "zum Karussell hinzugefügt: {0} (Modus {1}, {2} s)"),
    "добавили запуск при входе в Windows (HKCU\\\\...\\\\Run)":
        ("added autostart at Windows logon (HKCU\\...\\Run)", "Autostart bei Windows-Anmeldung eingetragen (HKCU\\...\\Run)"),
    "добавили слот с медиа {0} (20 с в карусели)":
        ("added a media slot for {0} (20 s in the carousel)", "Medien-Slot für {0} hinzugefügt (20 s im Karussell)"),
    "дрейф был {0:+0;-0;0} с, зона {1} ":
        ("drift was {0:+0;-0;0} s, zone {1} ", "Abweichung war {0:+0;-0;0} s, Zone {1} "),
    "закрывать в трей = {0}": ("close to tray = {0}", "ins Tray minimieren = {0}"),
    "запуск отменён: настройки не проходят проверку":
        ("start cancelled: settings do not validate", "Start abgebrochen: Einstellungen ungültig"),
    "запуск: панель сама запрашивает данные (режим pulled, шаг чтения {0} мс)":
        ("start: the panel asks for data itself (pulled mode, read step {0} ms)",
         "Start: Panel fragt selbst ab (Pulled-Modus, Schritt {0} ms)"),
    "запуск: таймер на стороне ПК ({0} мс)":
        ("start: timer on the PC side ({0} ms)", "Start: Timer auf PC-Seite ({0} ms)"),
    "запускаю ": ("starting ", "Starte "),
    "импорт завершён (код {0})": ("import finished (code {0})", "Import beendet (Code {0})"),
    "импорт медиа: ": ("media import: ", "Medienimport: "),
    "кадр не принят: {0}": ("frame not accepted: {0}", "Bild nicht übernommen: {0}"),
    "картинка не подогналась: ": ("the picture did not fit: ", "Bild passte nicht: "),
    "картинки сгенерированы: {0} шт — ": ("pictures generated: {0} — ", "Bilder erzeugt: {0} — "),
    "картинок в APK, которые можно заменить: {0}":
        ("replaceable pictures in the APK: {0}", "austauschbare Bilder im APK: {0}"),
    "карусель и так пуста — удалять нечего":
        ("the carousel is already empty — nothing to remove", "Karussell ist schon leer — nichts zu entfernen"),
    "карусель не применяется: ": ("carousel not applied: ", "Karussell nicht angewendet: "),
    "кольца и циферблат не применены: ":
        ("rings and dial not applied: ", "Ringe und Zifferblatt nicht angewendet: "),
    "кольца и циферблат: ": ("rings and dial: ", "Ringe und Zifferblatt: "),
    "кольцо и фон не применены: ": ("ring and background not applied: ", "Ring und Hintergrund nicht angewendet: "),
    "кольцо и фон: ": ("ring and background: ", "Ring und Hintergrund: "),
    "медиа на панели: {0} файлов, из них старых (не наших в библиотеке) — ":
        ("media on panel: {0} files, of them old (not ours in the library) — ",
         "Medien am Panel: {0} Dateien, davon alt (nicht unsere in der Bibliothek) — "),
    "мин/макс по датчикам обнулены":
        ("sensor min/max counters reset", "Sensor-Min/Max zurückgesetzt"),
    "надзор: ": ("watchdog: ", "Überwachung: "),
    "надзор: панель перезапускается, ~27 с займёт start-анимация":
        ("watchdog: the panel is restarting, the start animation takes ~27 s",
         "Überwachung: Panel startet neu, Start-Animation dauert ~27 s"),
    "надзор: сбой проверки — ": ("watchdog: check failed — ", "Überwachung: Prüfung fehlgeschlagen — "),
    "настройки не проходят проверку: ": ("settings do not validate: ", "Einstellungen ungültig: "),
    "настройки сохранены: {0} · слотов {1}":
        ("settings saved: {0} · slots {1}", "Einstellungen gespeichert: {0} · Slots {1}"),
    "настройки: ": ("settings: ", "Einstellungen: "),
    "не вышло: ": ("failed: ", "fehlgeschlagen: "),
    "не запустилось: ": ("did not start: ", "Start fehlgeschlagen: "),
    "не нашли запись в библиотеке медиа — слот не добавлен, имя файла выше":
        ("no entry found in the media library — slot not added, file name above",
         "kein Eintrag in der Medienbibliothek — Slot nicht hinzugefügt, Dateiname oben"),
    "не получился": ("failed", "fehlgeschlagen"),
    "не прочитал картинку из APK: ": ("could not read the picture from the APK: ", "Bild aus APK nicht lesbar: "),
    "не удалили {0}: {1}": ("not deleted {0}: {1}", "{0} nicht gelöscht: {1}"),
    "не удалось изменить автозапуск: {0}": ("could not change autostart: {0}", "Autostart nicht änderbar: {0}"),
    "не удалось сохранить: ": ("could not save: ", "Speichern fehlgeschlagen: "),
    "окно спрятано в трей — сеанс продолжается (выход: меню иконки → Выход)":
        ("window hidden in the tray — the session keeps running (exit: icon menu → Quit)",
         "Fenster im Tray — Sitzung läuft weiter (Beenden: Menü → Beenden)"),
    "отмечен только играющий файл — его не удаляем (плеер упадёт)":
        ("only the playing file is marked — we do not delete it (the player would crash)",
         "nur die spielende Datei ist markiert — sie bleibt (sonst stirbt der Player)"),
    "палитра как в прошивке — менять нечего":
        ("palette as in firmware — nothing to change", "Palette wie in der Firmware — nichts zu ändern"),
    "палитра кольца: {0}, цвета #{1:x6}/#{2:x6}, ":
        ("ring palette: {0}, colours #{1:x6}/#{2:x6}, ", "Ring-Palette: {0}, Farben #{1:x6}/#{2:x6}, "),
    "панель НЕ видна в adb — проверь PnP-узел VID_18D1 (или VID_2516, если состав гада стковой)":
        ("the panel is NOT visible in adb — check the PnP device VID_18D1 (or VID_2516 if the gadget is stock)",
         "Panel in adb NICHT sichtbar — PnP-Knoten VID_18D1 prüfen (oder VID_2516 bei Stock-Gadget)"),
    "панель видна в adb (USB-линк с компьютером есть — подсветка должна гореть)":
        ("the panel is visible in adb (there is a USB link to the PC — the backlight should be on)",
         "Panel in adb sichtbar (USB-Verbindung zum PC besteht — Hintergrundlicht sollte brennen)"),
    "панель за 25 с не прислала ни одного запроса — на ней стоит стоковая прошивка, ":
        ("the panel sent no request in 25 s — it runs the stock firmware, ",
         "das Panel schickte 25 s keine Anfrage — es läuft Stock-Firmware, "),
    "папка журнала не открылась: ": ("the log folder did not open: ", "Protokollordner ließ sich nicht öffnen: "),
    "пересобираю APK с {0} заменами…":
        ("rebuilding the APK with {0} replacements…", "APK wird mit {0} Ersetzungen neu gebaut…"),
    "подмен: {0} шт, строка {1} символов — передаю списком через файл":
        ("replacements: {0}, command line would be {1} characters — passing a list via a file",
         "Ersetzungen: {0}, Befehlszeile wäre {1} Zeichen — Liste über Datei übergeben"),
    "показатель «": ("metric “", "Anzeige „"),
    "показываем один экран: {0} (режим {1}), карусель выключена":
        ("showing a single screen: {0} (mode {1}), carousel off",
         "ein Bildschirm: {0} (Modus {1}), Karussell aus"),
    "порядок изменён: «{0}» переехал с {1} на {2} — применю при следующем":
        ("order changed: “{0}” moved from {1} to {2} — will apply on the next",
         "Reihenfolge geändert: „{0}“ von {1} nach {2} — greift beim nächsten"),
    "после изменения карусели сеанс не поднялся: ":
        ("the session did not start after the carousel change: ",
         "Sitzung startete nach Karussell-Änderung nicht: "),
    "применили кадр: {0} (0x12, режим {1})": ("frame applied: {0} (0x12, mode {1})", "Bild übernommen: {0} (0x12, Modus {1})"),
    "проверка интерфейса: ": ("interface check: ", "Oberflächenprüfung: "),
    "проверка: ": ("check: ", "Prüfung: "),
    "редактор: calibration.json не читается (":
        ("editor: calibration.json cannot be read (", "Editor: calibration.json nicht lesbar ("),
    "редактор: исходное видео как картинка не читается — ":
        ("editor: the source video does not read as a picture — ", "Editor: Quellvideo ist kein Bild — "),
    "редактор: предпросмотр не собрался (код ":
        ("editor: preview did not build (code ", "Editor: Vorschau nicht gebaut (Code "),
    "редактор: сбой предпросмотра — ": ("editor: preview failure — ", "Editor: Vorschau-Fehler — "),
    "режим: автозапуск сеанса = {0}, ": ("mode: session autostart = {0}, ", "Modus: Autostart der Sitzung = {0}, "),
    "сборка готова, установка НЕ запрошена: artifacts/apk-work/app_pd12.iris.apk":
        ("build ready, install NOT requested: artifacts/apk-work/app_pd12.iris.apk",
         "Build fertig, Einbau NICHT gewünscht: artifacts/apk-work/app_pd12.iris.apk"),
    "сеанс не запущен — настройки сохранены, применятся при запуске":
        ("session not started — settings saved, they apply on start",
         "Sitzung nicht gestartet — Einstellungen gespeichert, greifen beim Start"),
    "сеанс поднят БЕЗ датчиков — ": ("session started WITHOUT sensors — ", "Sitzung OHNE Sensoren gestartet — "),
    "слот ": ("slot ", "Slot "),
    "слот {0}: часы переведены из «датчик» (ref был «{1}») в честный тип «часы»":
        ("slot {0}: the clock was converted from “sensor” (ref was “{1}”) into the real “clock” kind",
         "Slot {0}: Uhr von „Sensor“ (ref war „{1}“) in den echten Typ „Uhr“ umgewandelt"),
    "слотов уже {0} — медиа лежит на панели как «Постоянно», слот не добавлен":
        ("there are already {0} slots — the media sits on the panel as “Persistent”, no slot added",
         "schon {0} Slots — Medium liegt am Panel als „Dauerhaft“, Slot nicht hinzugefügt"),
    "слотов: {0}, шаг {1} мс, источник {2}":
        ("slots: {0}, step {1} ms, source {2}", "Slots: {0}, Schritt {1} ms, Quelle {2}"),
    "снимок окна: ": ("window snapshot: ", "Fenster-Mitschnitt: "),
    "снимок экрана: ": ("screen snapshot: ", "Bildschirm-Mitschnitt: "),
    "собираю APK без замен — картинки как в прошивке…":
        ("building the APK without replacements — pictures as in firmware…",
         "APK ohne Ersetzungen gebaut — Bilder wie in der Firmware…"),
    "сохранено: {0} · слотов {1}": ("saved: {0} · slots {1}", "gespeichert: {0} · Slots {1}"),
    "список медиа: сбой — ": ("media list: failure — ", "Medienliste: Fehler — "),
    "старья не нашли": ("no old files found", "kein altes gefunden"),
    "стоковый APK не найден: ": ("stock APK not found: ", "Stock-APK nicht gefunden: "),
    "строка не была выбрана — убрали последний слот «{0}», осталось {1}":
        ("no row was selected — removed the last slot “{0}”, {1} left",
         "keine Zeile ausgewählt — letzten Slot „{0}“ entfernt, {1} bleiben"),
    "тема живая": ("the theme switches live", "Thema wechselt live"),
    "тема: {0}, действует {1}": ("theme: {0}, active {1}", "Thema: {0}, aktiv {1}"),
    "убери лишние и повтори": ("remove some and retry", "einige entfernen und erneut versuchen"),
    "убрали запуск при входе в Windows": ("removed logon autostart", "Autostart bei Anmeldung entfernt"),
    "убрали слот «{0}» из карусели, осталось {1}":
        ("removed slot “{0}” from the carousel, {1} left", "Slot „{0}“ aus dem Karussell entfernt, {1} bleiben"),
    "удалили {0} из {1} файлов на панели":
        ("deleted {0} of {1} files on the panel", "{0} von {1} Dateien am Panel gelöscht"),
    "удалять нечего: ни одного файла не отмечено":
        ("nothing to delete: no file is marked", "nichts zu löschen: keine Datei markiert"),
    "фон #{0:x6} альфа {1}, установка: {2}":
        ("background #{0:x6} alpha {1}, install: {2}", "Hintergrund #{0:x6} Alpha {1}, Einbau: {2}"),
    "часы панели: {0}": ("panel clock: {0}", "Panel-Uhr: {0}"),
    "часы панели: зона менялась — перезапускаю приложение панели, ~27 с на start-анимацию":
        ("panel clock: the time zone changed — restarting the panel app, the start animation takes ~27 s",
         "Panel-Uhr: Zeitzone geändert — Panel-App startet neu, Start-Animation ~27 s"),
    "часы панели: сбой — ": ("panel clock: failure — ", "Panel-Uhr: Fehler — "),
    "экран не переключён: {0}": ("screen not switched: {0}", "Bildschirm nicht gewechselt: {0}"),
    "экран переключён сразу: {0}": ("screen switched right away: {0}", "Bildschirm sofort gewechselt: {0}"),
    "язык интерфейса: ": ("interface language: ", "Sprache: "),
    "яркость подсветки {0} не применена — канал упал или прошивка стковая":
        ("backlight level {0} not applied — the channel is down or the firmware is stock",
         "Hintergrundlicht {0} nicht angewendet — Kanal unten oder Stock-Firmware"),
    "яркость подсветки {0} при старте не применена (канал не поднят либо прошивка стковая)":
        ("backlight level {0} not applied at start (channel not up or stock firmware)",
         "Hintergrundlicht {0} beim Start nicht angewendet (Kanal oder Stock-Firmware)"),
    "яркость подсветки {0}: канал не поднят":
        ("backlight {0}: channel is not up", "Hintergrundlicht {0}: Kanal nicht aufgebaut"),
    "яркость подсветки {0}: сеанс не запущен — применю при запуске":
        ("backlight {0}: session not started — will apply on start",
         "Hintergrundlicht {0}: Sitzung nicht gestartet — greift beim Start"),
    "яркость подсветки при старте: {0}": ("backlight at start: {0}", "Hintergrundlicht beim Start: {0}"),
    "яркость подсветки: {0}": ("backlight: {0}", "Hintergrundlicht: {0}"),
    "бэкап magic.xml: {0} (на панели) и {1}":
        ("magic.xml backup: {0} (on the panel) and {1}", "magic.xml-Sicherung: {0} (am Panel) und {1}"),
    "ок": ("ok", "ok"),
    "не удалось — {0}": ("failed — {0}", "fehlgeschlagen — {0}"),
}

path = "src/IrisPanel.Core/Tooling/Texts.cs"
t = io.open(path, encoding="utf-8-sig").read()
have = set(re.findall(r'\["([^"]+)"\]\s*=', t))
added = 0
block = []
for k, (en, de) in E.items():
    if k in have:
        continue
    block.append(f'        ["{k}"] = ("{en}", "{de}"),')
    added += 1

anchor = t.rindex("    };\n")
t = t[:anchor] + "".join(b + "\n" for b in block) + t[anchor:]
io.open(path, "w", encoding="utf-8").write(t)
print("шаблонов в списке:", len(E), "; добавлено:", added, "; пропущено (уже есть):", len(E) - added)
