using System.Runtime.InteropServices;
using EarPC.Bluetooth;

namespace EarPC.App.Services;

/// <summary>
/// Listens to the events of the Windows Bluetooth audio driver to learn the codec without any other driver.
/// Windows allows this to administrators and to members of the group Performance Log Users only.
/// </summary>
internal sealed class WindowsCodecWatcher : IDisposable
{
    private const string SessionName = "NothingEarPC-BluetoothCodec";
    private const int PropertiesSize = 120;
    private const int LogFileSize = 448;
    private const uint Success = 0;
    private const uint AlreadyExists = 183;

    private readonly WindowsCodecEvents _events = new();
    private readonly EventRecordCallback _callback;
    private ulong _session;
    private ulong _trace = ulong.MaxValue;
    private Thread? _thread;

    public WindowsCodecWatcher() => _callback = OnEvent;

    public A2dpStatus? Read(string? address) => _events.Read(address);

    /// <summary>Returns 0, or the Windows error code. 5 means that this account may not listen.</summary>
    public uint Start()
    {
        uint error = StartSession();
        if (error == AlreadyExists)
        {
            // Left behind by a copy of the app that was killed.
            Stop(0);
            error = StartSession();
        }
        if (error != Success)
        {
            return error;
        }

        Guid provider = WindowsCodecEvents.Provider;
        error = EnableTraceEx2(_session, ref provider, 1, 0xFF, ulong.MaxValue, 0, 0, IntPtr.Zero);
        if (error == Success)
        {
            _trace = Open();
            error = _trace == ulong.MaxValue ? (uint)Marshal.GetLastPInvokeError() : Success;
        }
        if (error != Success)
        {
            Dispose();
            return error;
        }
        _thread = new Thread(() => ProcessTrace([_trace], 1, IntPtr.Zero, IntPtr.Zero)) { IsBackground = true, Name = "Bluetooth codec" };
        _thread.Start();
        return Success;
    }

    public void Dispose()
    {
        if (_session != 0)
        {
            Stop(_session);
            _session = 0;
        }
        if (_trace != ulong.MaxValue)
        {
            CloseTrace(_trace);
            _trace = ulong.MaxValue;
        }
        _thread?.Join(TimeSpan.FromSeconds(2));
        _thread = null;
    }

    private uint StartSession()
    {
        IntPtr properties = Properties();
        try
        {
            return StartTraceW(out _session, SessionName, properties);
        }
        finally
        {
            Marshal.FreeHGlobal(properties);
        }
    }

    private static void Stop(ulong session)
    {
        IntPtr properties = Properties();
        try
        {
            ControlTraceW(session, session == 0 ? SessionName : null, properties, 1);
        }
        finally
        {
            Marshal.FreeHGlobal(properties);
        }
    }

    /// <summary>EVENT_TRACE_PROPERTIES of a small session that only passes events on, with room for its name.</summary>
    private static IntPtr Properties()
    {
        int size = PropertiesSize + (SessionName.Length + 1) * 2;
        IntPtr p = Allocate(size);
        Marshal.WriteInt32(p, 0, size);
        Marshal.WriteInt32(p, 40, 1);          // Wnode.ClientContext: performance counter clock
        Marshal.WriteInt32(p, 44, 0x20000);    // Wnode.Flags: WNODE_FLAG_TRACED_GUID
        Marshal.WriteInt32(p, 48, 16);         // BufferSize in KB
        Marshal.WriteInt32(p, 64, 0x100);      // LogFileMode: EVENT_TRACE_REAL_TIME_MODE
        Marshal.WriteInt32(p, 68, 1);          // FlushTimer in seconds
        Marshal.WriteInt32(p, 116, PropertiesSize); // LoggerNameOffset
        return p;
    }

    private ulong Open()
    {
        IntPtr log = Allocate(LogFileSize);
        IntPtr name = Marshal.StringToHGlobalUni(SessionName);
        try
        {
            Marshal.WriteIntPtr(log, 8, name);     // LoggerName
            Marshal.WriteInt32(log, 28, 0x10000100); // PROCESS_TRACE_MODE_EVENT_RECORD | PROCESS_TRACE_MODE_REAL_TIME
            Marshal.WriteIntPtr(log, 424, Marshal.GetFunctionPointerForDelegate(_callback)); // EventRecordCallback
            return OpenTraceW(log);
        }
        finally
        {
            Marshal.FreeHGlobal(name);
            Marshal.FreeHGlobal(log);
        }
    }

    private static IntPtr Allocate(int size)
    {
        IntPtr p = Marshal.AllocHGlobal(size);
        Marshal.Copy(new byte[size], 0, p, size);
        return p;
    }

    /// <summary>Reads one EVENT_RECORD. Nothing may be thrown into Windows from here.</summary>
    private void OnEvent(IntPtr record)
    {
        try
        {
            if (Marshal.PtrToStructure<Guid>(record + 24) != WindowsCodecEvents.Provider)
            {
                return;
            }
            int items = (ushort)Marshal.ReadInt16(record, 84);
            IntPtr item = Marshal.ReadIntPtr(record, 88);
            for (int i = 0; i < items; i++, item += 16)
            {
                if (Marshal.ReadInt16(item, 2) == 11) // EVENT_HEADER_EXT_TYPE_EVENT_SCHEMA_TL
                {
                    _events.Handle(
                        Copy(Marshal.ReadIntPtr(item, 8), (ushort)Marshal.ReadInt16(item, 6)),
                        Copy(Marshal.ReadIntPtr(record, 96), (ushort)Marshal.ReadInt16(record, 86)));
                    return;
                }
            }
        }
        catch (Exception)
        {
            // One unreadable event only means that the codec stays unknown.
        }
    }

    private static byte[] Copy(IntPtr source, int length)
    {
        var bytes = new byte[length];
        if (length > 0)
        {
            Marshal.Copy(source, bytes, 0, length);
        }
        return bytes;
    }

    private delegate void EventRecordCallback(IntPtr record);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint StartTraceW(out ulong session, string name, IntPtr properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ControlTraceW(ulong session, string? name, IntPtr properties, uint control);

    [DllImport("advapi32.dll")]
    private static extern uint EnableTraceEx2(ulong session, ref Guid provider, uint control, byte level, ulong anyKeyword, ulong allKeywords, uint timeout, IntPtr parameters);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern ulong OpenTraceW(IntPtr logFile);

    [DllImport("advapi32.dll")]
    private static extern uint ProcessTrace([In] ulong[] traces, uint count, IntPtr start, IntPtr end);

    [DllImport("advapi32.dll")]
    private static extern uint CloseTrace(ulong trace);
}
