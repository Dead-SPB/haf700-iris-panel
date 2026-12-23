using System.ComponentModel;
using System.Runtime.InteropServices;

namespace IrisPanel.Core.Tooling;

/// <summary>
/// Именованное файловое отображение (Windows section) только для чтения — так к HWiNFO Pro
/// обращаются через Shared Memory API (мануал, раздел 11: «Within the Main Settings the option
/// Shared Memory Support needs to be enabled»). Объект создаёт HWiNFO; мы его открываем.
///
/// Размер определяем через VirtualQuery: у секции нет «файлового» размера в привычном смысле,
/// но отображённый регион показывает, сколько HWiNFO зарезервировал.
/// </summary>
public sealed class NamedSection : IDisposable
{
    private const uint FileMapRead = 0x0004;
    private const uint MemPrivate = 0x20000;
    private const uint PageReadwrite = 0x04;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenFileMappingW(uint access, bool inherit, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr MapViewOfFile(IntPtr mapping, uint access, uint hi, uint lo, IntPtr size);

    [DllImport("kernel32.dll")]
    private static extern bool UnmapViewOfFile(IntPtr view);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualQuery(IntPtr addr, out MemoryBasicInformation buf, IntPtr len);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    /// <summary>Имена-кандидаты: HWiNFO публикует секцию в локальном пространстве имён сессии.</summary>
    public static IReadOnlyList<string> Candidates { get; } = new[]
    {
        @"Local\HMSharedMemory", @"Global\HMSharedMemory", "HMSharedMemory",
        @"Local\HMSharedMemoryMapping", @"Local\HWiNFO_SHARED_MEMORY", @"Global\HWiNFO_SHARED_MEMORY",
    };

    public string Name { get; }
    public IntPtr View { get; }
    public long Size { get; }
    private readonly IntPtr _mapping;

    private NamedSection(string name, IntPtr mapping, IntPtr view, long size)
    {
        Name = name; _mapping = mapping; View = view; Size = size;
    }

    /// <summary>Открыть по имени; null — объекта нет (HWiNFO не запущен или галка выключена).</summary>
    public static NamedSection? TryOpen(string name)
    {
        var h = OpenFileMappingW(FileMapRead, false, name);
        if (h == IntPtr.Zero) return null;
        var view = MapViewOfFile(h, FileMapRead, 0, 0, IntPtr.Zero);
        if (view == IntPtr.Zero)
        {
            CloseHandle(h);
            return null;
        }
        long size = 0;
        if (VirtualQuery(view, out var mbi, (IntPtr)Marshal.SizeOf<MemoryBasicInformation>()) != IntPtr.Zero)
            size = mbi.RegionSize.ToInt64();
        return new NamedSection(name, h, view, size);
    }

    /// <summary>Первый найденный объект из кандидатов.</summary>
    public static NamedSection? TryOpenAny()
    {
        foreach (var c in Candidates)
        {
            var s = TryOpen(c);
            if (s is not null) return s;
        }
        return null;
    }

    public byte[] Read(long offset, int count)
    {
        if (offset < 0 || offset >= Size) return Array.Empty<byte>();
        count = (int)Math.Min(count, Size - offset);
        var buf = new byte[count];
        Marshal.Copy(IntPtr.Add(View, (int)offset), buf, 0, count);
        return buf;
    }

    public uint U32(long offset) => offset + 4 <= Size ? BitConverter.ToUInt32(Read(offset, 4), 0) : 0u;
    public double F64(long offset) => offset + 8 <= Size ? BitConverter.ToDouble(Read(offset, 8), 0) : double.NaN;

    /// <summary>Все печатаемые ASCII/UTF-8 строки длиннее `min` — по ним видно шаг записи и поля.</summary>
    public IReadOnlyList<(long Offset, string Text)> Strings(int min = 4, long limit = 0)
    {
        var data = Read(0, (int)Math.Min(Size, limit > 0 ? limit : Size));
        var outList = new List<(long, string)>();
        int i = 0;
        while (i < data.Length)
        {
            if (data[i] is >= 0x20 and < 0x7f or >= 0xc0)
            {
                int start = i;
                while (i < data.Length && (data[i] is >= 0x20 and < 0x7f or >= 0x80)) i++;
                if (i - start >= min)
                {
                    var s = System.Text.Encoding.UTF8.GetString(data, start, i - start);
                    if (s.Any(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z'))
                        outList.Add((start, s));
                }
            }
            else i++;
        }
        return outList;
    }

    public void Dispose()
    {
        if (View != IntPtr.Zero) UnmapViewOfFile(View);
        if (_mapping != IntPtr.Zero) CloseHandle(_mapping);
    }

    // ---------- перечисление объектного каталога сессии ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;          // в байтах
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;      // UNICODE_STRING*
        public uint Attributes;
        public IntPtr SecurityDescriptor;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct ObjectDirectoryInformation
    {
        public UnicodeString Name;
        public UnicodeString TypeName;
        public IntPtr Object;
        public IntPtr Handle;
        public uint Attributes;
        public uint GrantedAccess;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtOpenDirectoryObject(out IntPtr handle, uint access, ref ObjectAttributes oa);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryDirectoryObject(IntPtr dir, IntPtr buffer, int length,
        bool returnSingleEntry, bool restartScan, ref uint context, out uint lengthNeeded);

    [DllImport("ntdll.dll")]
    private static extern int NtClose(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentProcessId();

    [DllImport("kernel32.dll")]
    private static extern bool ProcessIdToSessionId(uint pid, out uint sessionId);

    /// <summary>
    /// Список именованных объектов текущей сессии (каталог \BaseNamedObjects). Нужен, чтобы увидеть
    /// реальное имя секции HWiNFO: в мануале §11 имени нет, а угадывать мы не вправе.
    /// </summary>
    public static IReadOnlyList<(string Name, string Type)> EnumerateSessionObjects()
    {
        uint sid = 0;
        try { ProcessIdToSessionId(GetCurrentProcessId(), out sid); } catch { /* не критично */ }
        var paths = new List<string> { @"\BaseNamedObjects" };
        if (sid > 0) paths.Add($@"\Sessions\{sid}\BaseNamedObjects");

        foreach (var path in paths)
        {
            var list = EnumerateDir(path);
            if (list is not null) return list;
        }
        return Array.Empty<(string, string)>();
    }

    private static IReadOnlyList<(string, string)>? EnumerateDir(string path)
    {
        IntPtr strBuf = Marshal.StringToHGlobalUni(path);
        IntPtr usBuf = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
        try
        {
            var us = new UnicodeString
            {
                Length = (ushort)(path.Length * 2),
                MaximumLength = (ushort)((path.Length + 1) * 2),
                Buffer = strBuf,
            };
            Marshal.StructureToPtr(us, usBuf, false);
            var oa = new ObjectAttributes
            {
                Length = Marshal.SizeOf<ObjectAttributes>(),
                RootDirectory = IntPtr.Zero,
                ObjectName = usBuf,
                Attributes = 0x40,           // OBJ_CASE_INSENSITIVE
                SecurityDescriptor = IntPtr.Zero,
            };
            int st = NtOpenDirectoryObject(out var dir, 0x0001, ref oa);   // DIRECTORY_QUERY
            if (st != 0) return null;

            var res = new List<(string, string)>();
            IntPtr mem = Marshal.AllocHGlobal(65536);
            try
            {
                uint ctx = 0, needed = 0;
                bool restart = true;
                while (res.Count < 8000)
                {
                    int s = NtQueryDirectoryObject(dir, mem, 65536, true, restart, ref ctx, out needed);
                    restart = false;
                    if (s != 0) break;
                    var info = Marshal.PtrToStructure<ObjectDirectoryInformation>(mem);
                    res.Add((Peek(info.Name), Peek(info.TypeName)));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(mem);
                NtClose(dir);
            }
            return res;
        }
        finally
        {
            Marshal.FreeHGlobal(strBuf);
            Marshal.FreeHGlobal(usBuf);
        }
    }

    private static string Peek(UnicodeString u)
        => u.Buffer == IntPtr.Zero || u.Length == 0 ? "" : Marshal.PtrToStringUni(u.Buffer, u.Length / 2) ?? "";
}
