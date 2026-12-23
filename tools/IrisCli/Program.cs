using IrisCli;

const string usage = """
IrisCli — спайковый CLI панели HAF 700 EVO IRIS (com.magic.box)

Команды (статус по этапам):
  info                 M1  сводка о панели: serial, getprop, версии пакетов, wm size, df, ls files, currentType
  screenshot <out.png> M1  снимок буфера панели (adb shell screencap) — главный инструмент доказательства (SHOT)
  raw-frame <мод> <val> M2 ручной кадр 0x12 (ждёт ACK) или --live (0x15, ACK не ждёт) + снимок экрана
  sweep [--modes 1,2,3] M2 прогон по режимам со снимками и возвратом исходного кадра
  status               M6  здоровье панели: pid приложения, LISTEN 9900, am_crash, питание, currentType
  watchdog             M6/M8 надзор: следит за pid/портом/am_crash и заново выставляет состояние
  sensors              M3  датчики: источник → канонические ID → режимы 1–8 (--source demo|lhm|hwinfo)
  raw <hex кадра>      M2/M4 произвольный кадр поверх forward'а (0x10, 0xF8, эксперименты)
  show <файл>          M4 конвейер медиа: ffmpeg → push → su chown/chmod → currentType → перезапуск
  calibrate            M5 тест-паттерн круга + замер по screencap → calibration.json
  restore              M4 откат magic.xml из бэкапа и удаление своего файла
  live                 M6 живой цикл: карусель слотов кадрами 0x15 (демон на ПК + панель)
  media                M4 индекс/разбор файлов панели (show/hide/info)
  pull                 M6 pull-модель: панель сама спрашивает телеметрию (демон irisd.sh на панели,
                       --panel 169.254.99.99:9501 --source demo|lhm|hwinfo|composite --seconds N)
  pulled               M6 ответ на запрос правленого APK: панель шлёт кадр 0x16 раз в секунду,
                       мы отвечаем живым 0x15 (--slots "5:cpu.load:10,..." --source demo|lhm|...)
    hwinfo-shm           M3 зонд Shared Memory API HWiNFO Pro: --enum список объектов сессии, дамп
                         заголовка/строк/шага записи, --save f.bin, --watch N (какие поля меняются)
    timesync             M6 часы панели: таймзона через settings put global time_zone + date
                         (--read только показать, --zone Europe/Moscow)

Опции (для всех команд):
  --adb <путь>         явный путь к adb.exe (по умолчанию ищем runtime/adb.exe, затем PATH)
  --out <файл>         куда сохранить отчёт/файл
  --timeout <мс>       таймаут одной adb-команды (по умолчанию 20000)
  --mask / --mask-safe M5 запечь маску круга при перекодировании (show), геометрия из calibration.json
                       (--calibration <путь>)
""";

if (args.Length == 0)
{
    Console.WriteLine(usage);
    return 1;
}

var cmd = args[0].ToLowerInvariant();
var rest = args.Skip(1).ToArray();

switch (cmd)
{
    case "--help":
    case "-h":
    case "help":
        Console.WriteLine(usage);
        return 0;
    case "info":
        return await InfoCommand.RunAsync(rest);
    case "screenshot":
    case "shot":
        return await ScreenshotCommand.RunAsync(rest);
    case "raw-frame":
        return await RawFrameCommand.RunAsync(rest);
    case "sweep":
        return await SweepCommand.RunAsync(rest);
    case "raw":
    case "raw-send":
        return await RawSendCommand.RunAsync(rest);
    case "status":
        return await StatusCommand.RunAsync(rest);
    case "sensors":
        return await SensorsCommand.RunAsync(rest);
    case "watchdog":
        return await WatchdogCommand.RunAsync(rest);
    case "show":
        return await ShowCommand.RunAsync(rest);
    case "calibrate":
        return await CalibrateCommand.RunAsync(rest);
    case "live":
        return await LiveCommand.RunAsync(rest);
    case "media":
        return await MediaQueryCommand.RunAsync(rest);
    case "restore":
        return await RestoreCommand.RunAsync(rest);
    case "pull":
        return await PullCommand.RunAsync(rest);
    case "pulled":
        return await PulledCommand.RunAsync(rest);
      case "hwinfo-shm":
          return await ShmCommand.RunAsync(rest);
      case "timesync":
          return await TimeSyncCommand.RunAsync(rest);
      default:
        Console.WriteLine(usage);
        Console.WriteLine($"команда '{cmd}' не найдена");
        return 1;
}
