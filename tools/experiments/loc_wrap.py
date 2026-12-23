#!/usr/bin/env python3
"""tools/loc_wrap.py — перевод подписей, собранных кодом, в Loc.Tr/Loc.T (18.12, правка по
замечанию человека: в английском окне «APK панели» пункт списка остался русским).

Скрипт одноразовый: он меняет ровно известные строки и печатает, что нашёл. Если строки в коде
поменяются — он молча пропустит, поэтому после него запускай python tools/loc_scan.py.
Запуск: python tools/loc_wrap.py
"""
EDITS = {
    "src/IrisPanel/MediaEditorDialog.xaml.cs": [
        ('Title = "Что показать на панели",', 'Title = Loc.Tr("Что показать на панели"),'),
        ('Filter = "Картинки, gif и видео|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.tif;*.tiff;*.gif;*.mp4;*.mov;*.avi;*.mkv|Все файлы|*.*",',
         'Filter = Loc.Tr("Картинки, gif и видео") + "|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.tif;*.tiff;*.gif;*.mp4;*.mov;*.avi;*.mkv|" +\n                     Loc.Tr("Все файлы") + "|*.*",'),
        ('Status.Text = "файл выбран: " + Path.GetFileName(path) + " — считаю предпросмотр…";',
         'Status.Text = Loc.T("файл выбран: {0} — считаю предпросмотр…", Path.GetFileName(path));'),
        ('NoOriginal.Text = "это видео: первый кадр покажу справа";',
         'NoOriginal.Text = Loc.Tr("это видео: первый кадр покажу справа");'),
        ('SliderValues.Text = $"яркость {BrightSlider.Value:0.00} · контраст {ContrastSlider.Value:0.00} · " +\n                            $"насыщенность {SatSlider.Value:0.00}";',
         'SliderValues.Text = Loc.T("яркость {0} · контраст {1} · насыщенность {2}",\n                                BrightSlider.Value.ToString("0.00"), ContrastSlider.Value.ToString("0.00"),\n                                SatSlider.Value.ToString("0.00"));'),
        ('PreviewState.Text = "ffmpeg не найден — предпросмотр не построить";',
         'PreviewState.Text = Loc.Tr("ffmpeg не найден — предпросмотр не построить");'),
        ('PreviewState.Text = "считаю кадр…";', 'PreviewState.Text = Loc.Tr("считаю кадр…");'),
        ('PreviewState.Text = "предпросмотр не получился — подробности в журнале";',
         'PreviewState.Text = Loc.Tr("предпросмотр не получился — подробности в журнале");'),
        ('PreviewState.Text = "кадр прочитаться не смог";',
         'PreviewState.Text = Loc.Tr("кадр прочитаться не смог");'),
        ('PreviewState.Text = $"480×480, {fit}, поворот {rotate}°, маска {(geometry is null ? "нет" : "да")}";',
         'PreviewState.Text = Loc.T("480×480, {0}, поворот {1}°, маска {2}", fit, rotate,\n                                    geometry is null ? Loc.Tr("нет") : Loc.Tr("да"));'),
        ('PreviewState.Text = "сбой предпросмотра: " + ex.Message;',
         'PreviewState.Text = Loc.Tr("сбой предпросмотра: ") + ex.Message;'),
    ],
    "src/IrisPanel/DialArtWindow.xaml.cs": [
        ('"Картинки|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.tif;*.tiff|Все файлы|*.*"',
         'Loc.Tr("Картинки") + "|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.tif;*.tiff|" + Loc.Tr("Все файлы") + "|*.*"'),
        ('"Какую картинку поставить вместо"', 'Loc.Tr("Какую картинку поставить вместо")'),
    ],
}

for path, pairs in EDITS.items():
    t = open(path, encoding="utf-8-sig").read()
    for old, new in pairs:
        if old not in t:
            print("НЕ НАЙДЕНО:", path, "|", old[:60])
            continue
        t = t.replace(old, new, 1)
        print("ok:", path, "|", old[:52])
    open(path, "w", encoding="utf-8").write(t)
