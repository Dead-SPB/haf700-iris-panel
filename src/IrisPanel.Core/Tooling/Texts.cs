using System;

namespace IrisPanel.Core.Tooling;

/// <summary>
/// Таблица переводов (RU / EN / DE), доступная ВСЕМ слоям: интерфейс живёт в WPF-проекте, а
/// треть подписей — строки журнала из `IrisPanel.Sensors` и `IrisPanel.Core` (18.12 17:53: при
/// английском интерфейсе журнал продолжал писаться по-русски, потому что Core про переводы не
/// знал). Ключ — русский оригинал; нет ключа — возвращаем как есть.
/// </summary>
public static class Texts
{
    public const string Ru = "ru";
    public const string En = "en";
    public const string De = "de";

    private static string _lang = Ru;

    public static string Lang
    {
        get => _lang;
        set
        {
            if (_lang == value) return;
            _lang = value;
            Changed?.Invoke();
        }
    }

    /// <summary>Смена языка: подписи, собранные кодом, обязаны перестроиться на ней.</summary>
    public static event Action? Changed;

    /// <summary>Перевод по русскому оригиналу; если ключа нет — как есть.</summary>
    public static string Tr(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text ?? "";
        if (Lang == Ru) return text!;
        return Table.TryGetValue(text, out var v) ? (Lang == En ? v.En : v.De) : text;
    }

    /// <summary>Перевести шаблон и подставить значения: «слотов: {0} из {1}».</summary>
    public static string T(string ruTemplate, params object[] args)
        => string.Format(System.Globalization.CultureInfo.InvariantCulture, Tr(ruTemplate), args);

    // ── перевод уже ОТРИСОВАННОЙ строки ────────────────────────────────────────────────
    // Журнал хранит строки, нарисованные на языке момента события, и после переключения
    // в окне появляется каша из русских и английских стрел (скриншот человека 18.12 18:41).
    // Чтобы окно могло перерисовать старые строки, строку сопоставляем с шаблоном таблицы:
    // сначала точное совпадение, затем — шаблоны с подстановками ({0}, {1:F1}…), где значения
    // забираются обратно регуляркой и подставляются в перевод этого же шаблона.
    private static readonly System.Collections.Generic.List<(System.Text.RegularExpressions.Regex Rx, string Template)> Rendered =
        new();
    private static bool _renderedBuilt;

    private static void BuildRendered()
    {
        _renderedBuilt = true;
        foreach (var key in Table.Keys)
        {
            if (key.IndexOf('{') < 0) continue;
            var rx = new System.Text.StringBuilder("^");
            int i = 0, groups = 0, bad = 0;
            while (i < key.Length)
            {
                if (key[i] == '{')
                {
                    int close = key.IndexOf('}', i);
                    if (close < 0) { bad = 1; break; }
                    var hole = key.Substring(i + 1, close - i - 1);
                    int colon = hole.IndexOf(':');
                    if (colon > 0) hole = hole.Substring(0, colon);
                    if (!int.TryParse(hole, out _)) { bad = 1; break; }   // {{0}}-подобные — не наш случай
                    rx.Append("(.+?)");
                    groups++;
                    i = close + 1;
                    continue;
                }
                rx.Append(System.Text.RegularExpressions.Regex.Escape(key[i].ToString()));
                i++;
            }
            if (bad == 1 || groups == 0) continue;
            rx.Append("$");
            try { Rendered.Add((new System.Text.RegularExpressions.Regex(rx.ToString(),
                    System.Text.RegularExpressions.RegexOptions.Compiled), key)); }
            catch (ArgumentException) { /* шаблон для регулярки не годится — пропускаем */ }
        }
    }

    /// <summary>
    /// Перевести строку, в которой значения уже подставлены. null → не опознана (возвращаем как есть).
    /// </summary>
    public static string Relocalize(string rendered)
    {
        if (string.IsNullOrWhiteSpace(rendered) || Lang == Ru) return rendered;
        if (Table.ContainsKey(rendered)) return Tr(rendered);
        if (!_renderedBuilt) BuildRendered();
        foreach (var (rx, template) in Rendered)
        {
            var m = rx.Match(rendered);
            if (!m.Success) continue;
            var args = new object[m.Groups.Count - 1];
            for (int g = 1; g < m.Groups.Count; g++) args[g - 1] = m.Groups[g].Value;
            try { return string.Format(System.Globalization.CultureInfo.InvariantCulture, Tr(template), args); }
            catch (FormatException) { /* в шаблоне номера не совпали с группами — пропускаем */ }
        }
        return rendered;
    }
    private static readonly Dictionary<string, (string En, string De)> Table = new()
    {
        ["Режим работы"] = ("Operating mode", "Betriebsmodus"),
        ["Экран сейчас"] = ("Screen now", "Bildschirm jetzt"),
        ["предпросмотр не открывали"] = ("preview not opened", "Vorschau nicht geöffnet"),
        ["Показать текущий экран"] = ("Show current screen", "Aktuelles Bild anzeigen"),
        ["Вернуть как было"] = ("Revert", "Zurücksetzen"),
        ["APK панели…"] = ("Panel APK…", "Panel-APK…"),
        ["Датчики"] = ("Sensors", "Sensoren"),
        ["Медиа на панели"] = ("Media on panel", "Medien am Panel"),
        ["файлов на панели не делали — детали в журнале"] =
            ("no panel files yet — see log", "keine Panel-Dateien — siehe Protokoll"),
        ["Обновить"] = ("Refresh", "Aktualisieren"),
        ["Удалить отмеченное"] = ("Delete marked", "Markierte löschen"),
        ["Удалить старьё"] = ("Delete old stuff", "Altes löschen"),
        ["Журнал"] = ("Log", "Protokoll"),
        ["Открыть папку журнала"] = ("Open log folder", "Protokollordner öffnen"),
        ["Подключение панели"] = ("Panel connection", "Panel-Verbindung"),
        ["ПОДКЛЮЧЕНО"] = ("CONNECTED", "VERBUNDEN"),
        ["ОТКЛЮЧЕНО"] = ("DISCONNECTED", "GETRENNT"),
        ["Проверить"] = ("Check", "Prüfen"),
        ["Отключить"] = ("Stop", "Beenden"),
        ["Экран"] = ("Screen", "Bildschirm"),
        ["Источник:"] = ("Source:", "Quelle:"),
        ["Кто ведёт карусель:"] = ("Carousel driver:", "Karussell steuert:"),
        ["панель сама запрашивает"] = ("panel requests", "Panel fragt an"),
        ["таймер на компьютере"] = ("PC timer", "PC-Timer"),
        ["Шаг, мс:"] = ("Step, ms:", "Schritt, ms:"),
        ["Подключить и запустить"] = ("Connect & start", "Verbinden & starten"),
        ["Автозапуск сеанса при старте"] = ("Auto-start session", "Sitzung automatisch starten"),
        ["Следить за панелью (перезапускать её приложение)"] =
            ("Watch panel (restart its app)", "Panel überwachen (App neu starten)"),
        ["Запускать с Windows"] = ("Start with Windows", "Mit Windows starten"),
        ["Закрывать в трей"] = ("Close to tray", "In den Tray schließen"),
        ["Маска круга"] = ("Circle mask", "Kreis-Maske"),
        ["Живые показатели"] = ("Live readings", "Live-Werte"),
        ["Сброс мин/макс"] = ("Reset min/max", "Min/Max zurücksetzen"),
        ["Порядок показа"] = ("Display order", "Anzeige-Reihenfolge"),
        ["Показать на экране…"] = ("Show on screen…", "Auf Bildschirm zeigen…"),
        ["Удалить"] = ("Delete", "Löschen"),
        ["Импорт медиа…"] = ("Import media…", "Medien importieren…"),
        ["Сохранить"] = ("Save", "Speichern"),
        ["порядок: зажми строку и перетащи"] = ("order: drag a row to reorder", "Reihenfolge: Zeile ziehen"),
        ["№"] = ("#", "#"),
        ["тип"] = ("type", "Typ"),
        ["датчик"] = ("sensor", "Sensor"),
        ["медиа"] = ("media", "Medium"),
        ["текст"] = ("text", "Text"),
        ["сенсор / файл / текст"] = ("sensor / file / text", "Sensor / Datei / Text"),
        ["режим"] = ("mode", "Modus"),
        ["пауза, с"] = ("dwell, s", "Dauer, s"),
        ["судьба"] = ("disposition", "Verwendung"),
        ["в карусели"] = ("in carousel", "im Karussell"),
        ["постоянно"] = ("persistent", "dauerhaft"),
        ["один раз"] = ("once", "einmal"),
        ["выключено"] = ("off", "aus"),
        ["HAF 700 EVO Iris"] = ("HAF 700 EVO Iris", "HAF 700 EVO Iris"),
        ["экран корпуса: телеметрия, карусель, свои видео — всё в одном приложении"] =
            ("case display: telemetry, carousel, own videos — one app",
             "Gehäuse-Display: Telemetrie, Karussell, eigene Videos — eine App"),
        ["Что показать на экране"] = ("What to show on screen", "Was auf dem Bildschirm zeigen"),
        ["Варианты"] = ("Options", "Auswahl"),
        ["Как оформить"] = ("Appearance", "Darstellung"),
        ["Цвет текста:"] = ("Text colour:", "Textfarbe:"),
        ["Кольцо:"] = ("Ring:", "Ring:"),
        ["Цвет кольца:"] = ("Ring colour:", "Ringfarbe:"),
        ["второй цвет:"] = ("second colour:", "zweite Farbe:"),
        ["Фон за цифрами:"] = ("Background:", "Hintergrund:"),
        ["Цвет фона:"] = ("Background colour:", "Hintergrundfarbe:"),
        ["Чем длиннее цикл, тем реже плеер панели перезапускается: короткие циклы статичной картинки роняют экран."] =
            ("The longer the loop, the fewer times the panel's player restarts: short loops of a still image crash the screen.",
             "Je länger die Schleife, desto seltener startet der Panel-Player: kurze Schleifen eines Standbilds stürzen den Bildschirm ab."),
        ["0 = погасить, 204 = заводской уровень. Когда компьютер засыпает или выключен, панель гаснет сама и возвращается к этому уровню."] =
            ("0 = off, 204 = factory level. When the PC sleeps or is off, the panel dims itself and returns to this level.",
             "0 = aus, 204 = Werkseinstellung. Wenn der PC schläft oder aus ist, dimmt sich das Display und kehrt zu diesem Wert zurück."),
        ["Вращение кольца:"] = ("Ring rotation:", "Ring-Drehung:"),
        ["как в прошивке"] = ("as in firmware", "wie in Firmware"),
        ["одним цветом"] = ("single colour", "einfarbig"),
        ["два цвета, плавный переход"] = ("two colours, smooth blend", "zwei Farben, Verlauf"),
        ["переливается всеми цветами"] = ("all colours (rainbow)", "alle Farben (Regenbogen)"),
        ["шкала: полный круг с затемнением"] = ("scale: full ring, faded", "Skala: voller Ring, abgedunkelt"),
        ["чёрный, как у прошивки"] = ("black, as in firmware", "schwarz, wie Firmware"),
        ["свой цвет"] = ("custom colour", "eigene Farbe"),
        ["дымка — за цифрами видно кольцо"] = ("veil — ring shows through", "Schleier — Ring scheint durch"),
        ["сильная дымка — фон = цвет кольца"] = ("strong veil — bg = ring colour", "starker Schleier — HG = Ringfarbe"),
        ["закрасить весь экран сплошным цветом (перекроет и кольцо, и фон)"] =
            ("fill whole screen (covers ring and background)",
             "ganzen Bildschirm einfarbig füllen (überdeckt Ring und Hintergrund)"),
        ["Применить кольцо и фон на панели"] = ("Apply ring & background to panel", "Ring & Hintergrund anwenden"),
        ["Сколько времени показывать"] = ("How long to show", "Wie lange anzeigen"),
        ["минимум 5 с — чаще панель не переключают"] = ("minimum 5 s", "mindestens 5 s"),
        ["Только этот экран (без карусели)"] = ("This screen only (no carousel)", "Nur dieses Bild (kein Karussell)"),
        ["Добавить в карусель"] = ("Add to carousel", "Zum Karussell hinzufügen"),
        ["Отмена"] = ("Cancel", "Abbrechen"),
        ["Выбрать"] = ("Choose", "Auswählen"),
        ["Как будет на экране"] = ("How it will look", "So wird es aussehen"),
        ["Исходник"] = ("Source file", "Quelldatei"),
        ["Что сделать с картинкой"] = ("What to do with the image", "Was mit dem Bild geschehen soll"),
        ["Вписать:"] = ("Fit:", "Einpassen:"),
        ["заполнить круг (обрезая)"] = ("fill circle (crop)", "Kreis füllen (zuschneiden)"),
        ["весь кадр целиком + подложка"] = ("whole frame + backing", "gesamtes Bild + Untergrund"),
        ["растянуть"] = ("stretch", "dehnen"),
        ["Поворот:"] = ("Rotate:", "Drehen:"),
        ["без поворота"] = ("no rotation", "ohne Drehung"),
        ["90° по часовой"] = ("90° clockwise", "90° im Uhrzeigersinn"),
        ["270° по часовой"] = ("270° clockwise", "270° im Uhrzeigersinn"),
        ["Яркость:"] = ("Brightness:", "Helligkeit:"),
        ["Контраст:"] = ("Contrast:", "Kontrast:"),
        ["Насыщенность:"] = ("Saturation:", "Sättigung:"),
        ["Подложка:"] = ("Backing:", "Untergrund:"),
        ["Держать на экране:"] = ("Keep on screen:", "Anzeigen:"),
        ["Импорт на экран"] = ("Import to screen", "Auf Bildschirm importieren"),
        ["Редактор картинок и видео"] = ("Image & video editor", "Bild- und Video-Editor"),
        ["Текущий экран панели"] = ("Current panel screen", "Aktueller Panel-Bildschirm"),
        ["Снять ещё раз"] = ("Capture again", "Erneut aufnehmen"),
        ["обновлять каждые 8 с"] = ("refresh every 8 s", "alle 8 s aktualisieren"),
        ["Что сейчас на круглом экране"] = ("What is on the round screen", "Was auf dem runden Bildschirm ist"),
        ["APK панели (MagicBox)"] = ("Panel APK (MagicBox)", "Panel-APK (MagicBox)"),
        ["Что сейчас на панели"] = ("What is on the panel", "Was am Panel ist"),
        ["Текущий файл приложения"] = ("Current app file", "Aktuelle App-Datei"),
        ["Что установить"] = ("What to install", "Was zu installieren"),
        ["Снять бэкап с панели"] = ("Back up from panel", "Backup vom Panel ziehen"),
        ["Установить выбранное"] = ("Install selected", "Ausgewähltes installieren"),
        ["Открыть папку копий"] = ("Open backup folder", "Backup-Ordner öffnen"),
        ["Прошивка экрана: бэкап и установка"] = ("Screen firmware: backup & install", "Firmware: Backup & Installation"),
        ["белый"] = ("white", "weiß"),
        ["чёрный"] = ("black", "schwarz"),
        ["циан"] = ("cyan", "Cyan"),
        ["малиновый"] = ("magenta", "Magenta"),
        ["жёлтый"] = ("yellow", "Gelb"),
        ["салатовый"] = ("lime", "Hellgrün"),
        ["голубой"] = ("sky blue", "Hellblau"),
        ["оранжевый"] = ("orange", "Orange"),
        ["красный"] = ("red", "Rot"),
        ["розовый"] = ("pink", "Rosa"),
        ["сиреневый"] = ("violet", "Violett"),
        ["серый"] = ("grey", "Grau"),
        ["тёмно-синий"] = ("navy", "Marineblau"),
        ["бордовый"] = ("maroon", "Bordeaux"),
        ["белая"] = ("white", "weiß"),
        ["чёрная"] = ("black", "schwarz"),
        ["серая"] = ("grey", "Grau"),
        ["бордовая"] = ("maroon", "Bordeaux"),
        ["тёмно-синяя"] = ("navy", "Marineblau"),
        ["Обновить сведения"] = ("Refresh info", "Infos aktualisieren"),
        ["Снять экран"] = ("Capture screen", "Bildschirm aufnehmen"),
        ["копии кадров — в папке logs"] = ("frame copies are in logs", "Bildkopien liegen in logs"),
        ["снимаем экран…"] = ("capturing…", "Aufnahme läuft…"),
        ["язык интерфейса:"] = ("interface language:", "Sprache der Oberfläche:"),
        ["тема:"] = ("theme:", "Oberfläche:"),
        // ── подписи, которые программа собирает кодом, а не берёт из XAML (18.12, по замечанию
        //    человека: в английском окне «APK панели» пункт списка остался русским). Искать такие
        //    места помогает python tools/loc_scan.py, полноту таблицы — loc_check.py.
        ["на панели: "] = ("on the panel: ", "auf dem Panel: "),
        ["{0} МБ"] = ("{0} MB", "{0} MB"),
        ["наша модификация — {0}  [{1}]"] = ("our build — {0}  [{1}]", "unsere Version — {0}  [{1}]"),
        ["сток прошивка (оригинал) — {0}"] = ("stock firmware (original) — {0}", "Original-Firmware — {0}"),
        ["кольцо: {0} — {1}"] = ("ring: {0} — {1}", "Ring: {0} — {1}"),
        ["бэкап панели {0} — {1}"] = ("panel backup {0} — {1}", "Panel-Sicherung {0} — {1}"),
        ["последний бэкап: {0}"] = ("last backup: {0}", "letzte Sicherung: {0}"),
        ["выберите, что установить"] = ("choose what to install", "bitte wählen, was installiert wird"),
        ["устанавливаю; панель перезагрузится"] = ("installing; the panel will reboot", "Installiere; das Panel startet neu"),
        ["установлено; если экран чёрный — подождите 2–3 минуты, панель пересобирает кэш"] =
            ("installed; if the screen stays black, wait 2–3 minutes while the panel rebuilds its cache",
             "installiert; bleibt der Bildschirm schwarz, warten Sie 2–3 Minuten — das Panel baut den Cache neu"),
        ["R {0}  G {1}  B {2}   ·   оттенок {3}°, насыщенность {4}%, яркость {5}%"] =
            ("R {0}  G {1}  B {2}   ·   hue {3}°, saturation {4}%, value {5}%",
             "R {0}  G {1}  B {2}   ·   Farbton {3}°, Sättigung {4}%, Helligkeit {5}%"),
        ["Картинки"] = ("Images", "Bilder"),
        ["Картинки, gif и видео"] = ("Images, GIF and video", "Bilder, GIF und Videos"),
        ["Все файлы"] = ("All files", "Alle Dateien"),
        ["Что показать на панели"] = ("What to show on the panel", "Was auf dem Panel gezeigt wird"),
        ["файл выбран: {0} — считаю предпросмотр…"] =
            ("file chosen: {0} — rendering preview…", "Datei gewählt: {0} — Vorschau wird berechnet…"),
        ["это видео: первый кадр покажу справа"] =
            ("this is a video: the first frame is shown on the right", "Dies ist ein Video: der erste Rahmen rechts"),
        ["яркость {0} · контраст {1} · насыщенность {2}"] =
            ("brightness {0} · contrast {1} · saturation {2}", "Helligkeit {0} · Kontrast {1} · Sättigung {2}"),
        ["ffmpeg не найден — предпросмотр не построить"] =
            ("ffmpeg not found — cannot build a preview", "ffmpeg nicht gefunden — Vorschau nicht möglich"),
        ["считаю кадр…"] = ("computing the frame…", "Rahmen wird berechnet…"),
        ["предпросмотр не получился — подробности в журнале"] =
            ("preview failed — details in the log", "Vorschau fehlgeschlagen — Details im Protokoll"),
        ["кадр прочитаться не смог"] = ("the frame could not be read", "Rahmen konnte nicht gelesen werden"),
        ["480×480, {0}, поворот {1}°, маска {2}"] =
            ("480×480, {0}, rotation {1}°, mask {2}", "480×480, {0}, Drehung {1}°, Maske {2}"),
        ["нет"] = ("no", "nein"),
        ["да"] = ("yes", "ja"),
        ["сбой предпросмотра: "] = ("preview error: ", "Vorschau-Fehler: "),
        ["нет данных у текущих источников"] = ("current sources have no data", "aktuelle Quellen haben keine Daten"),
        ["сейчас: {0} {1} (режим {2})"] = ("now: {0} {1} (mode {2})", "jetzt: {0} {1} (Modus {2})"),
        ["нет данных"] = ("no data", "keine Daten"),
        ["Сеанс не запущен. Нажмите «Запуск», чтобы панель начала забирать телеметрию."] =
            ("Session not started. Press “Start” so the panel begins taking telemetry.",
             "Sitzung nicht gestartet. Klicken Sie „Start“, damit das Panel Messwerte überträgt."),
        ["ролик: {0}"] = ("clip: {0}", "Clip: {0}"),
        ["надпись текстом"] = ("text caption", "Textbeschriftung"),
        ["как у панели (скорость от значения)"] = ("as the panel (speed from value)", "wie das Panel (Tempo nach Wert)"),
        ["всегда средняя скорость"] = ("always medium speed", "immer mittlere Geschwindigkeit"),
        ["своя"] = ("custom", "eigenes"),
        ["{0} Б"] = ("{0} B", "{0} B"),
        ["Приложение уже запущено (второй экземпляр не запускаем)."] =
            ("Already running — the second copy is not started.",
             "Läuft bereits — die zweite Instanz wird nicht gestartet."),
        ["Подключить панель"] = ("Connect the panel", "Panel verbinden"),
        ["есть данные"] = ("data present", "Daten vorhanden"),
        ["{0} с"] = ("{0} s", "{0} s"),
        ["В этой сборке нет исходного набора (artifacts/apk + tools/apk-patch), поэтому перекрасить кольцо и фон можно только в папке проекта. Готовые варианты колец — в окне «APK панели…» главного окна."] =
            ("This build has no source set (artifacts/apk + tools/apk-patch), so the ring and background can only be re-tinted in the project folder. Ready-made rings are in the main window's “APK panel…” window.",
             "In dieser Version fehlt der Quellensatz (artifacts/apk + tools/apk-patch); Ring und Hintergrund lassen sich nur im Projektordner umfärben. Fertige Ringe gibt es im Fenster „APK-Panel…“ des Hauptfensters."),
        ["Применить кольцо и фон на панели (2–3 мин)"] =
            ("Apply ring and background on the panel (2–3 min)", "Ring und Hintergrund auf dem Panel anwenden (2–3 Min)"),
        ["сплошной цвет приходит в самом кадре и перекрывает и кольцо, и фон — кольцо станет этого цвета"] =
            ("a solid colour arrives inside the frame itself and covers both ring and background — the ring will take that colour",
             "eine Volltonfarbe kommt im Bildrahmen selbst und überdeckt Ring und Hintergrund — der Ring wird so eingefärbt"),
        ["Цвет текста панель берёт из кадра — меняется сразу. Кольцо и фон — это картинки внутри приложения панели: их пересборка и установка занимают 2–3 минуты и перегружают панель."] =
            ("The panel takes the text colour from the frame — it changes at once. The ring and the background are pictures inside the panel app: rebuilding and installing them takes 2–3 minutes and reboots the panel.",
             "Die Panel-Textfarbe kommt aus dem Bildrahmen — sie ändert sich sofort. Ring und Hintergrund sind Bilder in der Panel-App: Neu bauen und Installieren dauert 2–3 Minuten und startet das Panel neu."),
        ["Цвет фона"] = ("Background colour", "Hintergrundfarbe"),
        ["Цвет текста"] = ("Text colour", "Textfarbe"),
        ["Цвет кольца"] = ("Ring colour", "Ringfarbe"),
        ["Второй цвет кольца"] = ("Second ring colour", "Zweite Ringfarbe"),
        ["выбери, что показывать"] = ("choose what to show", "bitte wählen, was gezeigt wird"),
        ["введи текст надписи"] = ("type the caption text", "beschriftung eingeben"),
        ["не получилось: "] = ("failed: ", "fehlgeschlagen: "),
        ["Настройка экрана: "] = ("Screen setup: ", "Bildschirm einstellen: "),
        ["Настройка экрана — {0}"] = ("Screen setup — {0}", "Bildschirm einstellen — {0}"),
        ["тёмная"] = ("dark", "dunkel"),
        ["светлая"] = ("light", "hell"),
        ["авто"] = ("auto", "auto"),
        // ---- динамические строки статуса (шаблон = русская строка, значения подставляет Loc.T) ----
        ["работает"] = ("running", "läuft"),
        ["остановлено"] = ("stopped", "gestoppt"),
        ["ошибка"] = ("error", "Fehler"),
        ["запросы от панели"] = ("panel requests", "Panel fragt an"),
        ["таймер ПК"] = ("PC timer", "PC-Timer"),
        ["НЕТ ПАНЕЛИ"] = ("NO PANEL", "KEIN PANEL"),
        ["панель на связи"] = ("panel online", "Panel verbunden"),
        ["панель не видна"] = ("panel not visible", "Panel nicht sichtbar"),
        ["запросов {0}, ответов {1}, кадров {2}, переключений {3}, переподключений {4}"] =
            ("requests {0}, answers {1}, frames {2}, switches {3}, reconnects {4}",
             "Anfragen {0}, Antworten {1}, Bilder {2}, Wechsel {3}, Verbindungen {4}"),
        ["{0}: ответов {1}, {2}"] = ("{0}: {1} answers, {2}", "{0}: {1} Antworten, {2}"),
        ["сеанс остановлен"] = ("session stopped", "Sitzung gestoppt"),
        ["сеанс идёт"] = ("session running", "Sitzung läuft"),
        ["сеанс не запущен — карточки показывают прочитанное до остановки"] =
            ("session not started — cards show what was read before stopping",
             "Sitzung nicht gestartet — Karten zeigen das vor dem Stopp Gelesene"),
        ["датчиков нет — панель работает на часах, тексте и медиа; значения поедут, когда датчики появятся"] =
            ("no sensors — the panel still runs clocks, text and media; readings will start when the sensors come back",
             "keine Sensoren — Panel läuft weiter mit Uhr, Text und Medien; Werte kommen, sobald Sensoren da sind"),
        ["ни одного снимка от источников ещё не было"] =
            ("no sensor snapshot yet", "noch kein Sensor-Snapshot"),
        ["снимок в {0} от «{1}» — все {2} значений на месте"] =
            ("snapshot at {0} from \"{1}\" — all {2} values present",
             "Snapshot um {0} von \"{1}\" — alle {2} Werte vorhanden"),
        ["снимок в {0} от «{1}», но нет: {2} — {3}"] =
            ("snapshot at {0} from \"{1}\", missing: {2} — {3}",
             "Snapshot um {0} von \"{1}\", es fehlt: {2} — {3}"),
        ["их даёт только HWiNFO: запусти HWiNFO и включи Settings -> General -> «Shared Memory Support»"] =
            ("only HWiNFO provides them: start HWiNFO and enable Settings -> General -> " +
             "\"Shared Memory Support\"",
             "nur HWiNFO liefert sie: HWiNFO starten und Settings -> General -> " +
             "\"Shared Memory Support\" einschalten"),
        ["проверь, что хелпер датчиков запущен с правами администратора"] =
            ("check that the sensor helper runs as administrator",
             "prüfen, dass der Sensor-Helfer als Administrator läuft"),
        ["будет запускаться при входе в Windows"] =
            ("will start at Windows sign-in", "startet bei Windows-Anmeldung"),
        ["список пуст или панель не видна — детали в журнале"] =
            ("list empty or panel not visible — see log", "Liste leer oder Panel nicht sichtbar — siehe Protokoll"),
        ["файлов: {0} · наших старых: {1} · файлов прошивки: {2} (их не трогаем)"] =
            ("files: {0} · our old: {1} · firmware files: {2} (left alone)",
             "Dateien: {0} · alte eigene: {1} · Firmware-Dateien: {2} (bleiben)"),
        ["отметь галочкой, что удалить"] = ("tick what to delete", "Häkchen zum Löschen setzen"),
        ["отметь галочкой файлы, которые удалить"] =
            ("tick the files to delete", "Dateien zum Löschen anhaken"),
        ["старья нет: все файлы либо наши, либо играют, либо принадлежат прошивке"] =
            ("nothing old: every file is ours, playing, or firmware's",
             "nichts Altes: jede Datei ist unsere, spielt gerade, oder gehört der Firmware"),
        ["удалено файлов: {0}"] = ("deleted files: {0}", "gelöschte Dateien: {0}"),
        ["окно экрана открыто в {0}"] = ("screen window opened at {0}", "Bildschirmfenster um {0} geöffnet"),
        ["окно экрана открыто, снимок в {0}"] =
            ("screen window open, capture at {0}", "Bildschirmfenster offen, Aufnahme um {0}"),
        ["adb не найден — экран не показать"] =
            ("adb not found — cannot show the screen", "adb nicht gefunden — Bildschirm nicht möglich"),
        ["снимок не получился: {0}"] = ("capture failed: {0}", "Aufnahme fehlgeschlagen: {0}"),
        ["экран панели в {0}"] = ("panel screen at {0}", "Panel-Bildschirm um {0}"),
        ["снимок: сбой — {0}"] = ("capture error: {0}", "Aufnahmefehler: {0}"),
        ["пауза"] = ("pause", "Pause"),
        ["IRIS Panel — панель корпуса HAF 700 EVO IRIS"] =
            ("IRIS Panel — HAF 700 EVO IRIS case display", "IRIS Panel — HAF 700 EVO IRIS Gehäuse-Display"),
        ["IRIS Panel — сеанс идёт"] = ("IRIS Panel — session running", "IRIS Panel — Sitzung läuft"),
        ["IRIS Panel — сеанс остановлен"] =
            ("IRIS Panel — session stopped", "IRIS Panel — Sitzung gestoppt"),
        ["порядок: зажми строку и перетащи; двойной клик — настройка"] =
            ("order: drag a row; double-click to edit", "Reihenfolge: Zeile ziehen; Doppelklick = bearbeiten"),
        ["перетащите карточку в «Порядок показа» — показатель станет экраном"] =
            ("drag the card to \"Display order\" to make it a screen",
             "Karte auf \"Anzeige-Reihenfolge\" ziehen — wird ein Bildschirm"),
        ["Настройка экрана"] = ("Screen settings", "Bildschirm-Einstellungen"),
        ["Здесь то, что двойным кликом не поправить в таблице: режим, пороги кольца, скорость, цвет текста и фон кадра."]
            = ("Everything the table cannot edit: mode, ring thresholds, speed, text colour, frame background.",
               "Alles, was die Tabelle nicht zeigen kann: Modus, Ring-Schwellen, Tempo, Textfarbe, Hintergrund."),
        ["Что показывать"] = ("What to show", "Was anzeigen"),
        ["фон кадра:"] = ("frame background:", "Bildhintergrund:"),
        ["вращение кольца:"] = ("ring rotation:", "Ring-Drehung:"),
        ["как у панели"] = ("as the panel does", "wie das Panel"),
        ["быстрее"] = ("faster", "schneller"),
        ["не вращать"] = ("no rotation", "ohne Drehung"),
        ["сплошной цвет"] = ("solid colour", "einfarbig"),
        ["без колец"] = ("no rings", "ohne Ringe"),
        ["не трогать"] = ("leave as is", "nicht ändern"),
        ["выбрать…"] = ("choose…", "wählen…"),
        ["пороги, при которых кольцо меняет скорость"] =
            ("thresholds where the ring changes speed", "Schwellen für das Ring-Tempo"),
        ["нужно указать, что показывать"] = ("say what to show", "angeben, was gezeigt wird"),
        ["пауза — целое число не меньше 5 секунд"] = ("dwell must be an integer ≥ 5 s",
            "Dauer muss eine Zahl ≥ 5 s sein"),
        ["часы панели"] = ("panel clock", "Uhren des Panels"),
        ["режим 16: время рисует сама панель, 12-часовой формат"] =
            ("mode 16: the panel draws its own time, 12-hour",
             "Modus 16: das Panel zeigt seine eigene Zeit, 12-Stunden"),
        ["без датчика"] = ("no sensor", "ohne Sensor"),
        ["слотов: {0} из {1}"] = ("slots: {0} of {1}", "Plätze: {0} von {1}"),
        ["источник: {0}; значений в снимке: {1}; шаг {2} мс"] =
            ("source: {0}; values in snapshot: {1}; step {2} ms",
             "Quelle: {0}; Werte im Snapshot: {1}; Schritt {2} ms"),
        ["сейчас не запускается с Windows"] = ("does not start with Windows", "startet nicht mit Windows"),
        ["Правленый APK сам шлёт запрос 0x16 раз в секунду — приложение только отвечает. Без правленого APK выбирай «таймер на компьютере»."] = ("The patched APK sends 0x16 once a second - the app only answers. Without it, pick 'PC timer'.", "Das geaenderte APK sendet jede Sekunde 0x16 - die App antwortet nur. Sonst 'PC-Timer' waehlen."),
        ["«Постоянно» живыми кадрами не перезаписывается — так ассет переживает перезапуск панели. Импорт медиа переготавливает файл под круг 480×480 и не создаёт дублей."] = ("'Persistent' is not overwritten by live frames, so the asset survives a panel reboot. Media import re-encodes the file for the 480x480 circle and skips duplicates.", "Dauerhaft wird durch Live-Bilder nicht ueberschrieben - das Asset ueberlebt einen Panel-Neustart. Medien-Import kodiert die Datei fuer den 480x480-Kreis neu, ohne Duplikate."),
        ["Открыть окно"] = ("Open window", "Fenster öffnen"),
        ["Запуск сеанса"] = ("Start session", "Sitzung starten"),
        ["Остановить сеанс"] = ("Stop session", "Sitzung beenden"),
        ["Выход"] = ("Quit", "Beenden"),
        ["об/мин"] = ("RPM", "U/min"),
        // колонки списка «Медиа на панели» и пометки о файле (раньше оставались русскими в EN/DE)
        ["удалить"] = ("delete", "löschen"),
        ["файл"] = ("file", "Datei"),
        ["размер"] = ("size", "Größe"),
        ["что это"] = ("what it is", "was es ist"),
        ["играет сейчас"] = ("playing now", "spielt gerade"),
        ["наш (в библиотеке)"] = ("ours (in library)", "eigene (in Bibliothek)"),
        ["наш старый"] = ("ours, old", "eigene, alt"),
        ["прошивка"] = ("firmware", "Firmware"),
        ["мин {0} / макс {1} · отсчётов {2}"] = ("min {0} / max {1} · samples: {2}",
            "min {0} / max {1} · Messwerte: {2}"),
        ["пороги: оба целые, верхний больше нижнего"] =
            ("thresholds: both integers, upper greater than lower",
             "Schwellen: ganze Zahlen, obere größer als untere"),
        // ---- окно «Кольца и циферблат» (замена картинок в APK панели) ----
        ["Кольца и циферблат"] = ("Rings & dial", "Ringe & Zifferblatt"),
        ["Кольца и циферблат…"] = ("Rings & dial…", "Ringe & Zifferblatt…"),
        ["Кольцо, фон-диск, циферблат часов и стрелки — это картинки внутри приложения панели, а не числа в кадре. Здесь можно подставить свою картинку вместо любой из них: она подгоняется под нужный размер и под круг, потом APK пересобирается и ставится на панель (панель перезагрузится, первый запуск 2–3 минуты)."] =
            ("The ring, the background disc, the clock dial and the hands are pictures inside the panel's app, not numbers in a frame. Put your own image in place of any of them: it is fitted to the needed size and to the circle, then the APK is rebuilt and installed (the panel reboots, first start takes 2–3 minutes).",
             "Ring, Hintergrund-Scheibe, Zifferblatt und Zeiger sind Bilder in der App des Panels, keine Zahlen im Bild. Eigenes Bild an jede Stelle: es wird auf Größe und Kreis angepasst, dann wird das APK neu gebaut und installiert (Panel startet neu, erster Start 2–3 Minuten)."),
        ["Что можно заменить"] = ("What can be replaced", "Was ersetzbar ist"),
        ["dial_bg_* — полотно дуги кольца; *_dial — маска-шайба температур/частот/вентиляторов; dial — циферблат часов; dial_min_*/dial_hr_* — стрелки; use_* — фон экранов процентов; logo — надпись; mic_* — микрофон"] =
            ("dial_bg_* = ring canvas; *_dial = disc mask; dial = clock dial; dial_min_*/dial_hr_* = hands; use_* = percent-screen background; logo = text; mic_* = microphone",
             "dial_bg_* = Ring-Bild; *_dial = Scheiben-Maske; dial = Zifferblatt; dial_min_*/dial_hr_* = Zeiger; use_* = Hintergrund Prozent-Bilder; logo = Text; mic_* = Mikrofon"),
        ["показано {0} из {1}; фильтр — по имени"] =
            ("{0} of {1} shown; filter by name", "{0} von {1} gezeigt; Filter nach Name"),
        ["Как будет выглядеть"] = ("How it will look", "So sieht es aus"),
        ["как станет после замены"] = ("after the replacement", "nach dem Ersatz"),
        ["выберите картинку слева"] = ("pick a picture on the left", "Bild links auswählen"),
        ["приближение:"] = ("zoom:", "Zoom:"),
        ["Взять свою картинку…"] = ("Use my own image…", "Eigenes Bild nehmen…"),
        ["Убрать замену"] = ("Remove replacement", "Ersatz entfernen"),
        ["Применить на панели (пересборка и установка, 2–3 мин)"] =
            ("Apply to panel (rebuild & install, 2–3 min)", "Auf Panel anwenden (Neubau & Installation, 2–3 Min.)"),
        ["Вернуть как в прошивке"] = ("Restore firmware look", "Wie in der Firmware wiederherstellen"),
        ["нет исходного набора рядом с программой — картинки меняются только в папке проекта"] =
            ("no source set next to the program — pictures can only be changed in the project folder",
             "keine Quelldateien neben dem Programm — Bilder nur im Projektordner änderbar"),
        ["{0}: {1}×{2}, в APK {3:n0} байт"] =
            ("{0}: {1}×{2}, in APK {3:n0} bytes", "{0}: {1}×{2}, im APK {3:n0} Bytes"),
        ["Какую картинку поставить вместо"] = ("Which image to put instead of", "Welches Bild stattdessen"),
        ["{0}: замены нет — останется как в прошивке"] =
            ("{0}: no replacement — stays as in firmware", "{0}: kein Ersatz — bleibt wie in der Firmware"),
        ["{0}: своя картинка {1}×{2}, {3:n0} байт — сохранено {4}"] =
            ("{0}: own image {1}×{2}, {3:n0} bytes — saved {4}",
             "{0}: eigenes Bild {1}×{2}, {3:n0} Bytes — gespeichert {4}"),
        ["замен нет — панель останется с штатными картинками"] =
            ("no replacements — the panel keeps the firmware pictures",
             "keine Ersätze — Panel bleibt mit Original-Bildern"),
        ["подготовлено замен: {0} ({1})"] =
            ("prepared replacements: {0} ({1})", "vorbereitete Ersätze: {0} ({1})"),
        ["готово: "] = ("done: ", "fertig: "),
        ["не вышло: "] = ("failed: ", "fehlgeschlagen: "),
        ["картинок в APK, которые можно заменить: {0}"] =
            ("replaceable pictures in the APK: {0}", "ersetzbare Bilder im APK: {0}"),
        ["предпросмотр не получился"] = ("preview failed", "Vorschau fehlgeschlagen"),
        ["часы"] = ("clock", "Uhr"),
        ["сеанс не запущен"] = ("session not started", "Sitzung nicht gestartet"),
        ["отметь галочкой, что удалить; играющий файл не удаляется"] =
            ("tick what to delete; the playing file is never deleted",
             "Häkchen zum Löschen; spielende Datei wird nie gelöscht"),
        // ---- длинные подсказки, которые раньше оставались русскими в EN/DE ----
        ["Приложение экрана — системный APK на панели. Перед любой установкой снимите бэкап: если панель перестанет стартовать, этим же окном всё возвращается. Установка и откат перегружают панель (первый запуск после замены — 2–3 минуты)."] =
            ("The screen app is a system APK on the panel. Make a backup before any install: the same window restores everything if the panel stops booting. Installing and rolling back reboot the panel (first start after a swap takes 2–3 minutes).",
             "Die Bildschrim-App ist ein System-APK auf dem Panel. Vor jeder Installation Backup machen: dasselbe Fenster stellt alles wieder her. Installation und Rückbau starten das Panel neu (erster Start nach Austausch 2–3 Minuten)."),
        ["нажмите «Обновить сведения»"] = ("press “Refresh info”", "„Info aktualisieren“ drücken"),
        ["копии складываются в apk-backup рядом с программой"] =
            ("copies go to apk-backup next to the program", "Kopien landen in apk-backup neben dem Programm"),
        ["панель во время установки сама перезагрузится; экран может быть чёрным 2–3 минуты"] =
            ("the panel reboots on its own during install; the screen may stay black for 2–3 minutes",
             "das Panel startet bei der Installation neu; der Bildschirm kann 2–3 Minuten schwarz sein"),
        ["Импорт на экран — как картинка ляжет на круг"] =
            ("Import to screen — how the picture lands on the circle", "Import auf den Bildschirm — wie das Bild in den Kreis passt"),
        ["Слева — как файл выглядит сейчас, справа — как он ляжет на круглый экран после вписывания, поворота и цветокоррекции. Импорт запускается только по кнопке «Импорт на экран»."] =
            ("Left: how the file looks now. Right: how it will sit on the round screen after fitting, rotation and colour grading. Import starts only with the “Import to screen” button.",
             "Links: so sieht die Datei jetzt aus. Rechts: so sitzt sie auf dem runden Bildschirm nach Einpassung, Drehung und Farbkorrektur. Import startet nur mit „Auf Bildschirm importieren“."),
        ["файл не выбран"] = ("no file chosen", "keine Datei gewählt"),
        ["Выбрать файл…"] = ("Choose file…", "Datei wählen…"),
        ["выбери файл: картинка, gif или видео"] =
            ("pick a file: picture, gif or video", "Datei wählen: Bild, GIF oder Video"),
        ["предпросмотр не строился"] = ("preview not rendered", "Vorschau nicht berechnet"),
        ["яркость 0.00 · контраст 1.00 · насыщенность 1.00"] =
            ("brightness 0.00 · contrast 1.00 · saturation 1.00",
             "Helligkeit 0.00 · Kontrast 1.00 · Sättigung 1.00"),
        ["обрезать всё вне круга"] = ("crop everything outside the circle", "alles außerhalb des Kreises beschneiden"),
        ["5 с"] = ("5 s", "5 s"),
        ["10 с"] = ("10 s", "10 s"),
        ["15 с"] = ("15 s", "15 s"),
        ["30 с"] = ("30 s", "30 s"),
        ["60 с"] = ("60 s", "60 s"),
        ["120 с"] = ("120 s", "120 s"),
        ["5 мин"] = ("5 min", "5 Min"),
        ["10 мин"] = ("10 min", "10 Min"),
        ["Пересчитать предпросмотр"] = ("Recompute preview", "Vorschau neu berechnen"),
        ["подсказка: «заполнить круг» не оставляет полос, «весь кадр» кладёт картинку на подложку"] =
            ("hint: “fill the circle” leaves no bars, “whole frame” puts the picture on a backing",
             "Tipp: „Kreis füllen“ lässt keine Balken, „Ganzes Bild“ legt das Bild auf einen Untergrund"),
        ["импорт перекодирует файл (10–60 с) и сразу показывает его на панели"] =
            ("import re-encodes the file (10–60 s) and shows it on the panel right away",
             "Import kodiert die Datei neu (10–60 s) und zeigt sie sofort auf dem Panel"),
        ["Яркость подсветки по снимку не проверить: screencap рисует кадр даже при погашенной подсветке — это проверяют глазами."] =
            ("Backlight brightness cannot be checked from a capture: screencap draws the frame even with the backlight off — that needs eyes.",
             "Helligkeit der Hintergrundbeleuchtung ist per Aufnahme nicht prüfbar: screencap zeichnet das Bild auch bei dunklem Licht — das prüfen Augen."),
        ["Выбери, что показывать. «Только этот экран» выключает карусель: на стекле остаётся один экран и больше никуда не переключается. «Добавить в карусель» ставит показ в порядок."] =
            ("Pick what to show. “Only this screen” turns the carousel off: one screen stays on the glass and never switches. “Add to carousel” puts it in the rotation.",
             "Wählen, was gezeigt wird. „Nur dieser Bildschirm“ schaltet die Karussell aus: ein Bild bleibt auf dem Glas und wechselt nie. „Zu Karussell hinzufügen“ reiht es ein."),
        ["Ни датчиков, ни роликов сейчас нет — запусти сеанс (кнопка «Подключить и запустить») или импортируй видео."] =
            ("No sensors and no clips right now — start a session (“Connect and start”) or import a video.",
             "Weder Sensoren noch Clips vorhanden — Sitzung starten („Verbinden und starten“) oder Video importieren."),
        ["До 40 латинских символов; длинные надписи панель прокручивает."] =
            ("Up to 40 Latin characters; the panel scrolls longer text.",
             "Bis 40 lateinische Zeichen; lange Texte scrollt das Panel."),
        ["скорость зависит от значения (пороги); «не вращать» — кольцо стоит на месте"] =
            ("speed follows the value (thresholds); “do not rotate” keeps the ring still",
             "Tempo folgt dem Wert (Schwellen); „nicht drehen“ — Ring steht"),
        ["Цвет текста панель берёт из кадра — меняется сразу. Кольцо и фон — это картинки внутри приложения панели: их пересборка и установка занимают 2–3 минуты и перегружают панель. Порядок показа и цвета текста можно менять хоть каждый день, кольцо — реже."] =
            ("The panel takes the text colour from the frame — it changes at once. The ring and the background are pictures inside the panel's app: rebuilding and installing them takes 2–3 minutes and reboots the panel. Change order and text colours as often as you like, the ring less often.",
             "Textfarbe holt das Panel aus dem Bild — sie ändert sich sofort. Ring und Hintergrund sind Bilder in der Panel-App: Neubau und Installation dauern 2–3 Minuten und starten das Panel neu. Reihenfolge und Textfarben dürfen oft geändert werden, der Ring seltener."),
        ["цвет текста:"] = ("text colour:", "Textfarbe:"),
        [" (по флагу --source)"] = (" (via the --source flag)", " (per --source-Schalter)"),
        [" (пропущен играющий: {0})"] = (" (playing file skipped: {0})", " (spielende Datei übersprungen: {0})"),
        [" (процесс={0}, порт={1}, падения={2}, awake={3})"] = (" (process={0}, port={1}, crashes={2}, awake={3})", " (Prozess={0}, Port={1}, Abstürze={2}, wach={3})"),
        [" (режим "] = (" (mode ", " (Modus "),
        [" настроен: режим "] = (" configured: mode ", " eingestellt: Modus "),
        [" переключении (сеанс перезапущен не был)"] = (" switch (the session was not restarted)", " Wechsel (Sitzung wurde nicht neu gestartet)"),
        [" с, порог "] = (" s, threshold ", " s, Schwelle "),
        [" слотов — больше панель не переваривает"] = (" slots — the panel cannot take more", " Slots — mehr schafft das Panel nicht"),
        [" — карусель пуста, панель останется на последнем экране"] = (" — the carousel is empty, the panel stays on the last screen", " — Karussell ist leer, Panel bleibt beim letzten Bildschirm"),
        [" — перекодирование займёт 10–60 с"] = (" — re-encoding takes 10–60 s", " — Neukodierung dauert 10–60 s"),
        ["(или tools/apk-patch/install.ps1)."] = ("(or tools/apk-patch/install.ps1).", "(oder tools/apk-patch/install.ps1)."),
        [") — беру предварительный круг"] = (") — using the provisional circle", ") — nehme vorläufigen Kreis"),
        [") — двойной клик по строке, если надо настроить"] = (") — double-click the row to fine-tune", ") — Doppelklick auf die Zeile zum Nachstellen"),
        [", пауза "] = (", dwell ", ", Verweildauer "),
        [", пауза 10 с, пороги "] = (", dwell 10 s, thresholds ", ", Verweildauer 10 s, Schwellen "),
        [", скорость кольца "] = (", ring speed ", ", Ringtempo "),
        [", фон state="] = (", background state=", ", Hintergrund status="),
        [". Часы, текст и медиа работают; экраны значений поедут, когда датчики появятся."] = (". Clocks, text and media keep working; the value screens will follow once sensors appear.", ". Uhr, Text und Medien laufen weiter; Wertbildschirme kommen, sobald Sensoren da sind."),
        ["adb не найден (runtime/adb.exe)"] = ("adb not found (runtime/adb.exe)", "adb nicht gefunden (runtime/adb.exe)"),
        ["adb не найден — список медиа на панели не получить"] = ("adb not found — cannot list media on the panel", "adb nicht gefunden — Medienliste nicht möglich"),
        ["adb не найден — удалить нечем"] = ("adb not found — nothing to delete with", "adb nicht gefunden — Löschen nicht möglich"),
        ["calibration.json не читается ("] = ("calibration.json cannot be read (", "calibration.json nicht lesbar ("),
        ["dialfit: пусто"] = ("dialfit: empty", "dialfit: leer"),
        ["langcheck: мест с русской подписью — {0}"] = ("langcheck: places with Russian captions — {0}", "langcheck: Stellen mit russischen Beschriftungen — {0}"),
        ["langcheck: не записал отчёт — "] = ("langcheck: could not write the report — ", "langcheck: Bericht nicht geschrieben — "),
        ["не записал отчёт — "] = ("could not write the report — ", "Bericht konnte nicht geschrieben werden — "),
        ["langcheck: русским в чужих языках не пахнет"] = ("langcheck: no Russian left in the other languages", "langcheck: in fremden Sprachen nichts Russisches"),
        ["ringlook не вышло: "] = ("ringlook failed: ", "ringlook fehlgeschlagen: "),
        ["themetest: до {0:F1}, после {1:F1} — "] = ("themetest: before {0:F1}, after {1:F1} — ", "themetest: vorher {0:F1}, nachher {1:F1} — "),
        ["» добавлен в карусель слотом "] = ("» added to the carousel as slot ", "» zum Karussell hinzugefügt, Slot "),
        ["» нет режима экрана — в карусель не добавить"] = ("» has no screen mode — cannot add it to the carousel", "» hat keinen Bildschirmmodus — nicht ins Karussell"),
        ["» уже в карусели — дубль не добавляю"] = ("» is already in the carousel — no duplicate added", "» ist schon im Karussell — kein Duplikat"),
        ["ТЕМА НЕ МЕНЯЕТСЯ"] = ("THEME DOES NOT CHANGE", "THEMA ÄNDERT SICH NICHT"),
        ["а запросы шлёт только наша модификация. Установить: «APK панели…» → «наша модификация» "] = ("and only our modified build sends requests. Install: “Panel APK…” → “our build” ", "und nur unsere Modifikation schickt Anfragen. Einbau: „Panel-APK…“ → „unsere Version“ "),
        ["больше {0} слотов панель не показывает"] = ("the panel shows no more than {0} slots", "das Panel zeigt höchstens {0} Slots"),
        ["в карусели уже "] = ("the carousel already has ", "im Karussell sind schon "),
        ["в карусели уже {0} слотов — больше панель не показывает, "] = ("the carousel already has {0} slots — the panel shows no more, ", "im Karussell sind schon {0} Slots — mehr zeigt das Panel nicht, "),
        ["в порядке"] = ("ok", "in Ordnung"),
        ["в стоковом APK не нашёл картинок кольца — менять нечего"] = ("no ring pictures found in the stock APK — nothing to change", "im Stock-APK keine Ringbilder gefunden — nichts zu ändern"),
        ["внимание: карусель пуста, а в файле было {0} слотов — записываем пустой список"] = ("warning: the carousel is empty but the file had {0} slots — writing an empty list", "Achtung: Karussell ist leer, in der Datei waren {0} Slots — schreibe leere Liste"),
        ["восстанавливаем штатные настройки панели…"] = ("restoring the panel's stock settings…", "Standard-Einstellungen des Panels werden wiederhergestellt…"),
        ["генератор колец: {0}, #{1:x6}/#{2:x6}, "] = ("ring generator: {0}, #{1:x6}/#{2:x6}, ", "Ring-Generator: {0}, #{1:x6}/#{2:x6}, "),
        ["диск маски: альфа {0} (0 = чёрный, как в прошивке)"] = ("mask disc: alpha {0} (0 = black, as in firmware)", "Maske: Alpha {0} (0 = schwarz, wie in der Firmware)"),
        ["для «"] = ("for “", "für „"),
        ["добавили в карусель: {0} (режим {1}, {2} с)"] = ("added to the carousel: {0} (mode {1}, {2} s)", "zum Karussell hinzugefügt: {0} (Modus {1}, {2} s)"),
        ["добавили запуск при входе в Windows (HKCU\\...\\Run)"] = ("added autostart at Windows logon (HKCU\\...\\Run)", "Autostart bei Windows-Anmeldung eingetragen (HKCU\\...\\Run)"),
        ["добавили слот с медиа {0} (20 с в карусели)"] = ("added a media slot for {0} (20 s in the carousel)", "Medien-Slot für {0} hinzugefügt (20 s im Karussell)"),
        ["дрейф был {0:+0;-0;0} с, зона {1} "] = ("drift was {0:+0;-0;0} s, zone {1} ", "Abweichung war {0:+0;-0;0} s, Zone {1} "),
        ["закрывать в трей = {0}, старт свёрнутым = {1}"] = ("close to tray = {0}, start minimized = {1}", "ins Tray minimieren = {0}, minimiert starten = {1}"),
        ["Запускать свёрнутым в трей"] = ("Start minimized to tray", "Minimiert im Tray starten"),
        ["старт свёрнутым в трей: окно скрыто, ищи иконку в трее"] = ("starting minimized to tray: the window is hidden, look for the tray icon", "Start minimiert im Tray: Fenster ist ausgeblendet, Icon im Tray suchen"),
        ["IRIS Panel свёрнут в трей"] = ("IRIS Panel is in the tray", "IRIS Panel liegt im Tray"),
        ["окно скрыто; двойной клик по иконке — показать, правый клик — меню"] = ("the window is hidden; double-click the icon to show it, right-click for the menu", "Fenster ausgeblendet; Doppelklick auf das Icon zeigt es, Rechtsklick für das Menü"),
        ["запуск отменён: настройки не проходят проверку"] = ("start cancelled: settings do not validate", "Start abgebrochen: Einstellungen ungültig"),
        ["выбрано: источник {0}, карусель — {1}; сеанс не запущен, применится при запуске"] =
            ("chosen: source {0}, carousel — {1}; the session is not running, applies on start",
             "gewählt: Quelle {0}, Karussell — {1}; Sitzung läuft nicht, gilt beim Start"),
        ["перезапускаю сеанс: источник {0}, карусель — {1}"] =
            ("restarting the session: source {0}, carousel — {1}",
             "Sitzung wird neu gestartet: Quelle {0}, Karussell — {1}"),
        ["остановка не прошла: "] = ("stop failed: ", "Anhalten fehlgeschlagen: "),
        ["запуск: панель сама запрашивает данные (режим pulled, шаг чтения {0} мс)"] = ("start: the panel asks for data itself (pulled mode, read step {0} ms)", "Start: Panel fragt selbst ab (Pulled-Modus, Schritt {0} ms)"),
        ["запуск: таймер на стороне ПК ({0} мс)"] = ("start: timer on the PC side ({0} ms)", "Start: Timer auf PC-Seite ({0} ms)"),
        ["запускаю "] = ("starting ", "Starte "),
        ["импорт завершён (код {0})"] = ("import finished (code {0})", "Import beendet (Code {0})"),
        ["импорт медиа: "] = ("media import: ", "Medienimport: "),
        ["кадр не принят: {0}"] = ("frame not accepted: {0}", "Bild nicht übernommen: {0}"),
        ["картинка не подогналась: "] = ("the picture did not fit: ", "Bild passte nicht: "),
        ["картинки сгенерированы: {0} шт — "] = ("pictures generated: {0} — ", "Bilder erzeugt: {0} — "),
        ["карусель и так пуста — удалять нечего"] = ("the carousel is already empty — nothing to remove", "Karussell ist schon leer — nichts zu entfernen"),
        ["карусель не применяется: "] = ("carousel not applied: ", "Karussell nicht angewendet: "),
        ["кольца и циферблат не применены: "] = ("rings and dial not applied: ", "Ringe und Zifferblatt nicht angewendet: "),
        ["кольца и циферблат: "] = ("rings and dial: ", "Ringe und Zifferblatt: "),
        ["кольцо и фон не применены: "] = ("ring and background not applied: ", "Ring und Hintergrund nicht angewendet: "),
        ["кольцо и фон: "] = ("ring and background: ", "Ring und Hintergrund: "),
        ["медиа на панели: {0} файлов, из них старых (не наших в библиотеке) — "] = ("media on panel: {0} files, of them old (not ours in the library) — ", "Medien am Panel: {0} Dateien, davon alt (nicht unsere in der Bibliothek) — "),
        ["мин/макс по датчикам обнулены"] = ("sensor min/max counters reset", "Sensor-Min/Max zurückgesetzt"),
        ["надзор: "] = ("watchdog: ", "Überwachung: "),
        ["надзор: панель перезапускается, ~27 с займёт start-анимация"] = ("watchdog: the panel is restarting, the start animation takes ~27 s", "Überwachung: Panel startet neu, Start-Animation dauert ~27 s"),
        ["надзор: сбой проверки — "] = ("watchdog: check failed — ", "Überwachung: Prüfung fehlgeschlagen — "),
        ["надзор: adb-сервер перезапущен, панель снова видна"] = ("watchdog: adb server restarted, the panel is visible again", "Überwachung: adb-Server neu gestartet, Panel wieder sichtbar"),
        ["надзор: перезапуск adb-сервера не помог — это правда USB-уровень"] = ("watchdog: restarting the adb server did not help — it really is a USB issue", "Überwachung: adb-Server-Neustart half nicht — es ist wirklich ein USB-Problem"),
        ["надзор: в PATH есть другой adb ({0}) — он глушит наш сервер, список устройств пустеет"] = ("watchdog: another adb is in PATH ({0}) — it kills our server, the device list goes empty", "Überwachung: ein anderes adb ist im PATH ({0}) — es beendet unseren Server, die Geräteliste wird leer"),
        ["Перезапустить ADB"] = ("Restart ADB", "ADB neu starten"),
        ["перезапускаю adb-сервер…"] = ("restarting the adb server…", "adb-Server wird neu gestartet…"),
        ["adb-сервер перезапущен, панель снова видна"] = ("adb server restarted, the panel is visible again", "adb-Server neu gestartet, Panel wieder sichtbar"),
        ["перезапуск adb-сервера не помог — проверь кабель и питание панели"] = ("restarting the adb server did not help — check the cable and the panel's power", "adb-Server-Neustart half nicht — prüfe Kabel und Stromversorgung des Panels"),
        ["перезапуск adb-сервера не удался — "] = ("adb server restart failed — ", "Neustart des adb-Servers fehlgeschlagen — "),
        ["сеанс поднимет канал сам, пару секунд"] = ("the session re-establishes the link by itself, a couple of seconds", "die Sitzung baut den Link selbst wieder auf, ein paar Sekunden"),
        ["настройки не проходят проверку: "] = ("settings do not validate: ", "Einstellungen ungültig: "),
        ["настройки сохранены: {0} · слотов {1}"] = ("settings saved: {0} · slots {1}", "Einstellungen gespeichert: {0} · Slots {1}"),
        ["настройки: "] = ("settings: ", "Einstellungen: "),
        ["не запустилось: "] = ("did not start: ", "Start fehlgeschlagen: "),
        ["не нашли запись в библиотеке медиа — слот не добавлен, имя файла выше"] = ("no entry found in the media library — slot not added, file name above", "kein Eintrag in der Medienbibliothek — Slot nicht hinzugefügt, Dateiname oben"),
        ["не получился"] = ("failed", "fehlgeschlagen"),
        ["не прочитал картинку из APK: "] = ("could not read the picture from the APK: ", "Bild aus APK nicht lesbar: "),
        ["не удалили {0}: {1}"] = ("not deleted {0}: {1}", "{0} nicht gelöscht: {1}"),
        ["не удалось изменить автозапуск: {0}"] = ("could not change autostart: {0}", "Autostart nicht änderbar: {0}"),
        ["не удалось сохранить: "] = ("could not save: ", "Speichern fehlgeschlagen: "),
        ["окно спрятано в трей — сеанс продолжается (выход: меню иконки → Выход)"] = ("window hidden in the tray — the session keeps running (exit: icon menu → Quit)", "Fenster im Tray — Sitzung läuft weiter (Beenden: Menü → Beenden)"),
        ["отмечен только играющий файл — его не удаляем (плеер упадёт)"] = ("only the playing file is marked — we do not delete it (the player would crash)", "nur die spielende Datei ist markiert — sie bleibt (sonst stirbt der Player)"),
        ["палитра как в прошивке — менять нечего"] = ("palette as in firmware — nothing to change", "Palette wie in der Firmware — nichts zu ändern"),
        ["палитра кольца: {0}, цвета #{1:x6}/#{2:x6}, "] = ("ring palette: {0}, colours #{1:x6}/#{2:x6}, ", "Ring-Palette: {0}, Farben #{1:x6}/#{2:x6}, "),
        ["панель НЕ видна в adb — проверь PnP-узел VID_18D1 (или VID_2516, если состав гада стковой)"] = ("the panel is NOT visible in adb — check the PnP device VID_18D1 (or VID_2516 if the gadget is stock)", "Panel in adb NICHT sichtbar — PnP-Knoten VID_18D1 prüfen (oder VID_2516 bei Stock-Gadget)"),
        ["панель видна в adb (USB-линк с компьютером есть — подсветка должна гореть)"] = ("the panel is visible in adb (there is a USB link to the PC — the backlight should be on)", "Panel in adb sichtbar (USB-Verbindung zum PC besteht — Hintergrundlicht sollte brennen)"),
        ["панель за 25 с не прислала ни одного запроса — на ней стоит стоковая прошивка, "] = ("the panel sent no request in 25 s — it runs the stock firmware, ", "das Panel schickte 25 s keine Anfrage — es läuft Stock-Firmware, "),
        ["папка журнала не открылась: "] = ("the log folder did not open: ", "Protokollordner ließ sich nicht öffnen: "),
        ["пересобираю APK с {0} заменами…"] = ("rebuilding the APK with {0} replacements…", "APK wird mit {0} Ersetzungen neu gebaut…"),
        ["подмен: {0} шт, строка {1} символов — передаю списком через файл"] = ("replacements: {0}, command line would be {1} characters — passing a list via a file", "Ersetzungen: {0}, Befehlszeile wäre {1} Zeichen — Liste über Datei übergeben"),
        ["показатель «"] = ("metric “", "Anzeige „"),
        ["показываем один экран: {0} (режим {1}), карусель выключена"] = ("showing a single screen: {0} (mode {1}), carousel off", "ein Bildschirm: {0} (Modus {1}), Karussell aus"),
        ["порядок изменён: «{0}» переехал с {1} на {2} — применю при следующем"] = ("order changed: “{0}” moved from {1} to {2} — will apply on the next", "Reihenfolge geändert: „{0}“ von {1} nach {2} — greift beim nächsten"),
        ["после изменения карусели сеанс не поднялся: "] = ("the session did not start after the carousel change: ", "Sitzung startete nach Karussell-Änderung nicht: "),
        ["применили кадр: {0} (0x12, режим {1})"] = ("frame applied: {0} (0x12, mode {1})", "Bild übernommen: {0} (0x12, Modus {1})"),
        ["проверка интерфейса: "] = ("interface check: ", "Oberflächenprüfung: "),
        ["проверка: "] = ("check: ", "Prüfung: "),
        ["редактор: calibration.json не читается ("] = ("editor: calibration.json cannot be read (", "Editor: calibration.json nicht lesbar ("),
        ["редактор: исходное видео как картинка не читается — "] = ("editor: the source video does not read as a picture — ", "Editor: Quellvideo ist kein Bild — "),
        ["редактор: предпросмотр не собрался (код "] = ("editor: preview did not build (code ", "Editor: Vorschau nicht gebaut (Code "),
        ["редактор: сбой предпросмотра — "] = ("editor: preview failure — ", "Editor: Vorschau-Fehler — "),
        ["режим: автозапуск сеанса = {0}, "] = ("mode: session autostart = {0}, ", "Modus: Autostart der Sitzung = {0}, "),
        ["сборка готова, установка НЕ запрошена: artifacts/apk-work/app_pd12.iris.apk"] = ("build ready, install NOT requested: artifacts/apk-work/app_pd12.iris.apk", "Build fertig, Einbau NICHT gewünscht: artifacts/apk-work/app_pd12.iris.apk"),
        ["сеанс не запущен — настройки сохранены, применятся при запуске"] = ("session not started — settings saved, they apply on start", "Sitzung nicht gestartet — Einstellungen gespeichert, greifen beim Start"),
        ["сеанс поднят БЕЗ датчиков — "] = ("session started WITHOUT sensors — ", "Sitzung OHNE Sensoren gestartet — "),
        ["сердцебиение панели: запускаю (каждые {0} мс, кадр 0x19)"] = ("panel heartbeat: starting (every {0} ms, frame 0x19)", "Panel-Herzschlag: startet (alle {0} ms, Rahmen 0x19)"),
        ["сердцебиение: панель не достала — пробую позже"] = ("heartbeat: panel unreachable — retrying later", "Herzschlag: Panel nicht erreichbar — Versuch später"),
        ["сердцебиение: канал умер, подниму новый"] = ("heartbeat: link dead, opening a new one", "Herzschlag: Link tot, neuer Link wird geöffnet"),
        ["сердцебиение: панель снова отвечает"] = ("heartbeat: the panel answers again", "Herzschlag: Panel antwortet wieder"),
        ["сердцебиение: сбой — "] = ("heartbeat failure: ", "Herzschlag-Störung: "),
        ["система завершает работу ({0}): останавливаем сеанс и надзор"] = ("the system is shutting down ({0}): stopping the session and the watchdog", "das System fährt herunter ({0}): Sitzung und Überwachung werden gestoppt"),
        ["проверка гейта выключения: до — код {0}, после — код {1} (-3 = процесс не создавался)"] = ("shutdown gate check: before — code {0}, after — code {1} (-3 = no process was created)", "Shutdown-Gate-Prüfung: vorher — Code {0}, nachher — Code {1} (-3 = kein Prozess erzeugt)"),
        ["слот "] = ("slot ", "Slot "),
        ["слот {0}: часы переведены из «датчик» (ref был «{1}») в честный тип «часы»"] = ("slot {0}: the clock was converted from “sensor” (ref was “{1}”) into the real “clock” kind", "Slot {0}: Uhr von „Sensor“ (ref war „{1}“) in den echten Typ „Uhr“ umgewandelt"),
        ["слотов уже {0} — медиа лежит на панели как «Постоянно», слот не добавлен"] = ("there are already {0} slots — the media sits on the panel as “Persistent”, no slot added", "schon {0} Slots — Medium liegt am Panel als „Dauerhaft“, Slot nicht hinzugefügt"),
        ["слотов: {0}, шаг {1} мс, источник {2}"] = ("slots: {0}, step {1} ms, source {2}", "Slots: {0}, Schritt {1} ms, Quelle {2}"),
        ["снимок окна: "] = ("window snapshot: ", "Fenster-Mitschnitt: "),
        ["снимок экрана: "] = ("screen snapshot: ", "Bildschirm-Mitschnitt: "),
        ["собираю APK без замен — картинки как в прошивке…"] = ("building the APK without replacements — pictures as in firmware…", "APK ohne Ersetzungen gebaut — Bilder wie in der Firmware…"),
        ["сохранено: {0} · слотов {1}"] = ("saved: {0} · slots {1}", "gespeichert: {0} · Slots {1}"),
        ["список медиа: сбой — "] = ("media list: failure — ", "Medienliste: Fehler — "),
        ["старья не нашли"] = ("no old files found", "kein altes gefunden"),
        ["стоковый APK не найден: "] = ("stock APK not found: ", "Stock-APK nicht gefunden: "),
        ["строка не была выбрана — убрали последний слот «{0}», осталось {1}"] = ("no row was selected — removed the last slot “{0}”, {1} left", "keine Zeile ausgewählt — letzten Slot „{0}“ entfernt, {1} bleiben"),
        ["тема живая"] = ("the theme switches live", "Thema wechselt live"),
        ["тема: {0}, действует {1}"] = ("theme: {0}, active {1}", "Thema: {0}, aktiv {1}"),
        ["убери лишние и повтори"] = ("remove some and retry", "einige entfernen und erneut versuchen"),
        ["убрали запуск при входе в Windows"] = ("removed logon autostart", "Autostart bei Anmeldung entfernt"),
        ["убрали слот «{0}» из карусели, осталось {1}"] = ("removed slot “{0}” from the carousel, {1} left", "Slot „{0}“ aus dem Karussell entfernt, {1} bleiben"),
        ["удалили {0} из {1} файлов на панели"] = ("deleted {0} of {1} files on the panel", "{0} von {1} Dateien am Panel gelöscht"),
        ["удалять нечего: ни одного файла не отмечено"] = ("nothing to delete: no file is marked", "nichts zu löschen: keine Datei markiert"),
        ["фон #{0:x6} альфа {1}, установка: {2}"] = ("background #{0:x6} alpha {1}, install: {2}", "Hintergrund #{0:x6} Alpha {1}, Einbau: {2}"),
        ["часы панели: {0}"] = ("panel clock: {0}", "Panel-Uhr: {0}"),
        ["часы панели: зона менялась — перезапускаю приложение панели, ~27 с на start-анимацию"] = ("panel clock: the time zone changed — restarting the panel app, the start animation takes ~27 s", "Panel-Uhr: Zeitzone geändert — Panel-App startet neu, Start-Animation ~27 s"),
        ["часы панели: сбой — "] = ("panel clock: failure — ", "Panel-Uhr: Fehler — "),
        ["экран не переключён: {0}"] = ("screen not switched: {0}", "Bildschirm nicht gewechselt: {0}"),
        ["экран переключён сразу: {0}"] = ("screen switched right away: {0}", "Bildschirm sofort gewechselt: {0}"),
        ["язык интерфейса: "] = ("interface language: ", "Sprache: "),
        ["langcheck {0}: свежих строк журнала проверено: {1}"] =
            ("langcheck {0}: fresh journal lines checked: {1}", "langcheck {0}: geprüfte neue Protokollzeilen: {1}"),
        ["синхронизированы"] = ("synchronised", "synchronisiert"),
        ["не удалось"] = ("failed", "fehlgeschlagen"),
        ["дрейф был {0:+0;-0;0} с, зона {1} {2}, теперь {3}"] =
            ("drift was {0:+0;-0;0} s, zone {1} {2}, now {3}",
             "Abweichung war {0:+0;-0;0} s, Zone {1} {2}, jetzt {3}"),
        ["применена"] = ("applied", "angewendet"),
        ["НЕ применена"] = ("NOT applied", "NICHT angewendet"),
        ["бэкап magic.xml: {0} (на панели) и {1}"] = ("magic.xml backup: {0} (on the panel) and {1}", "magic.xml-Sicherung: {0} (am Panel) und {1}"),
        ["ок"] = ("ok", "ok"),
        ["не удалось — {0}"] = ("failed — {0}", "fehlgeschlagen — {0}"),
    };
}
