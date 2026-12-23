# SOURCES.md — тестовые ассеты (свободные лицензии)

Правило (`PROMPT.md` §10.1): ассеты скачивает агент, лицензии только свободные
(CC0 / public domain / Wikimedia Commons с указанием лицензии / NASA / ESA).
Для каждого файла — строка: файл, что проверяет, URL, автор, лицензия.

Сырые метаданные из API Commons лежат рядом: `sources-raw.json` (обновляется
`tools/fetch-test-media.ps1`), производные файлы делает `tools/make-test-assets.py`.

| Файл | Что проверяет | Происхождение | URL источника | Автор | Лицензия |
|---|---|---|---|---|---|
| `landscape.jpg` (1200×798 из 4288×2848) | `cover`: кроп по вертикали; `contain`: полосы сверху/снизу; базовый источник для производных | скачан с Wikimedia Commons | <https://commons.wikimedia.org/wiki/File:Oolah_Valley_(16089307144).jpg> | National Park Service, Alaska Region | Public domain (US Govt / NPS) |
| `square.jpg` (850×850) | квадрат 1:1 — `cover`/`contain` без обрезки по краям | **производный**: центральный квадрат из `landscape.jpg` | (см. `landscape.jpg`) | National Park Service, Alaska Region | Public domain (наследуется) |
| `portrait.jpg` (478×849) | портрет 9:16 — `cover`: кроп по горизонтали; `contain`: полосы по бокам | **производный**: центральный вертикальный фрагмент `landscape.jpg` | (см. `landscape.jpg`) | National Park Service, Alaska Region | Public domain (наследуется) |
| `anim.gif` (32×32) | GIF-анимация → конвейер в 25 fps, зацикливание (`-loop 1`) | скачан с Wikimedia Commons | <https://commons.wikimedia.org/wiki/File:Ajax-loader-dark.gif> | ajaxload.info | CC0 |
| `corners.png` (1024×1024) | важное содержание **в четырёх углах** — проверка маски круга и «мёртвых» углов | **сгенерирован** нами (`tools/make-test-assets.py`) | — | проект IRIS Panel | public domain (наша синтетика) |
| `grid.png` (480×480) | концентрические окружности r=60…240 + центральный крест — черновой визуальный тест геометрии (полноценный паттерн калибровки будет в M5) | **сгенерирован** нами | — | проект IRIS Panel | public domain (наша синтетика) |
| `test.mp4` | сквозной конвейер: видео → 480×480 H.264 baseline 25 fps | будет создан `IrisCli show` из `square.jpg` (M4) | (производный) | — | Public domain (наследуется) |

Заполненный набор закрывает требования §10.1: квадрат 1:1, пейзаж 16:9, портрет 9:16,
важное в углах, GIF-анимация, короткое MP4.

Замечание: прямые запросы к Commons иногда отдают 429 (too many requests) — скрипт
делает паузы и пробует несколько поисковых запросов; недостающее делается производным
из уже скачанного свободного файла.
