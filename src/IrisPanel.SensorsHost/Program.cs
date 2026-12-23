using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using IrisPanel.Sensors;
using LibreHardwareMonitor.Hardware;

// IrisSensors.exe — elevated-хелпер телеметрии (M3, PROMPT §3).
// Запуск: IrisSensors.exe [--port 19711] [--interval 1000] [--once] [--idle-exit-min 45]
//   --once         один снапшот в консоль и выход (диагностика без клиента; UAC не нужен)
// обычный режим    TCP-сервер на 127.0.0.1:<port>, одна строка JSON на снапшот (docs/SENSORS.md)
// Права: без администратора часть сенсоров (температуры CPU, вентиляторы SuperIO) будет пустой —
//        поэтому основной путь запускается с runas (UAC один раз).

int port = 19711;
int intervalMs = 1000;
bool once = false;
int idleExitMin = 45;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--port" when i + 1 < args.Length: port = int.Parse(args[++i]); break;
        case "--interval" when i + 1 < args.Length: intervalMs = int.Parse(args[++i]); break;
        case "--idle-exit-min" when i + 1 < args.Length: idleExitMin = int.Parse(args[++i]); break;
        case "--once": once = true; break;
        case "--help":
            Console.WriteLine("IrisSensors [--port N] [--interval ms] [--once] [--idle-exit-min N]");
            return 0;
    }
}

bool elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

var computer = new Computer
{
    IsCpuEnabled = true,
    IsGpuEnabled = true,
    IsMemoryEnabled = true,
    IsMotherboardEnabled = true,
    IsControllerEnabled = true,
    IsStorageEnabled = false,
    IsNetworkEnabled = false,
    IsPsuEnabled = false,
};

Console.WriteLine($"IrisSensors: LibreHardwareMonitor, права: {(elevated ? "администратор" : "обычные (часть сенсоров будет пуста)")}");
try
{
    computer.Open();
    computer.Accept(new UpdateVisitor());
}
catch (Exception ex)
{
    Console.WriteLine("не удалось открыть устройства: " + ex.Message);
    return 2;
}

var visitor = new CollectVisitor();
var refresh = new UpdateVisitor();
int seq = 0;

var first = NextSnapshot();
if (once)
{
    Console.WriteLine(LhmProtocol.EncodeSnap(first));
    foreach (var s in first.Sensors)
        Console.WriteLine($"  {s.Type,-12} {s.Hardware,-32} {s.Sensor,-28} {s.Value?.ToString("F2") ?? "—"}");
    Console.WriteLine($"всего сенсоров: {first.Sensors.Count}");
    computer.Close();
    return 0;
}

var listener = new TcpListener(IPAddress.Loopback, port);
listener.Start();
Console.WriteLine($"слушаю 127.0.0.1:{port}; снапшоты каждые {intervalMs} мс. Ctrl+C — остановить.");

var clients = new List<StreamWriter>();
var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

DateTime lastClientSeen = DateTime.UtcNow;
try
{
    while (!stop.IsCancellationRequested)
    {
        if (listener.Pending())
        {
            var c = listener.AcceptTcpClient();
            c.NoDelay = true;
            var w = new StreamWriter(c.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
            lock (clients) clients.Add(w);
            lastClientSeen = DateTime.UtcNow;
            try
            {
                w.WriteLine(LhmProtocol.EncodeHello(new LhmProtocol.Hello(
                    "IrisSensors", "1.0", intervalMs, elevated,
                    typeof(LibreHardwareMonitor.Hardware.Computer).Assembly.GetName().Version?.ToString() ?? "?")));
            }
            catch (Exception) { }
            Console.WriteLine($"клиент подключился ({clients.Count})");
        }

        var snap = NextSnapshot();
        var line = LhmProtocol.EncodeSnap(snap);
        lock (clients)
        {
            // ВАЖНО: не менять List во время enumerate — иначе «Collection was modified» (ловили на живой машине).
            List<StreamWriter>? dead = null;
            foreach (var w in clients)
            {
                try
                {
                    if (!w.BaseStream.CanWrite) { (dead ??= new List<StreamWriter>()).Add(w); continue; }
                    w.WriteLine(line);
                }
                catch (Exception)
                {
                    (dead ??= new List<StreamWriter>()).Add(w);
                }
            }
            if (dead is not null)
            {
                foreach (var w in dead) { clients.Remove(w); try { w.Dispose(); } catch { } }
                Console.WriteLine($"клиент отключился ({clients.Count} осталось)");
            }
        }
        if (clients.Count > 0) lastClientSeen = DateTime.UtcNow;

        if (idleExitMin > 0 && (DateTime.UtcNow - lastClientSeen).TotalMinutes > idleExitMin)
        {
            Console.WriteLine($"клиентов не было {idleExitMin} мин — выход, чтобы не держать драйвер");
            break;
        }

        Thread.Sleep(intervalMs);
    }
}
finally
{
    listener.Stop();
    computer.Close();
}
return 0;

LhmProtocol.Snap NextSnapshot()
{
    computer.Accept(refresh);          // LHM обновляется через посетитель, не через Update()
    visitor.Reset();
    computer.Accept(visitor);
    seq++;
    return new LhmProtocol.Snap(seq, DateTimeOffset.Now, visitor.Sensors);
}

/// <summary>Штатный «прогреватель» LHM: обновляет железо (значения сенсоров появляются после Update).</summary>
internal sealed class UpdateVisitor : IVisitor
{
    public void VisitComputer(IComputer computer) => computer.Traverse(this);
    public void VisitHardware(IHardware hardware)
    {
        hardware.Update();
        foreach (var sub in hardware.SubHardware) sub.Accept(this);
    }
    public void VisitSensor(ISensor sensor) { }
    public void VisitParameter(IParameter parameter) { }
}

internal sealed class CollectVisitor : IVisitor
{
    public List<RawSensor> Sensors { get; } = new();
    public void Reset() => Sensors.Clear();

    public void VisitComputer(IComputer computer) => computer.Traverse(this);
    public void VisitHardware(IHardware hardware)
    {
        foreach (var s in hardware.Sensors) Add(hardware, s);
        foreach (var sub in hardware.SubHardware) sub.Accept(this);
    }
    public void VisitSensor(ISensor sensor) { }        // всё уже собрано в VisitHardware
    public void VisitParameter(IParameter parameter) { }

    private void Add(IHardware hw, ISensor s)
    {
        // ISensor (LHM 0.9.6): Name, SensorType, Value (float?), Identifier — без IsValid/Update.
        if (s.Value is not float v) return;
        Sensors.Add(new RawSensor(s.SensorType.ToString(), hw.Name, hw.HardwareType.ToString(), s.Name, v));
    }
}
