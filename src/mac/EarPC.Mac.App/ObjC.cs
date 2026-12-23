using System.Runtime.InteropServices;
using System.Text;

namespace EarPC.Mac.App;

[StructLayout(LayoutKind.Sequential)]
internal record struct Size(double Width, double Height);

[StructLayout(LayoutKind.Sequential)]
internal record struct Point(double X, double Y);

[StructLayout(LayoutKind.Sequential)]
internal record struct Rect(double X, double Y, double Width, double Height);

/// <summary>Calls into the Objective-C runtime. Everything here belongs on the main thread.</summary>
internal static unsafe class ObjC
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";
    private const string Msg = "objc_msgSend";

    [DllImport(Lib)] public static extern nint objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Lib)] public static extern nint sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Lib)] public static extern nint object_getClass(nint obj);
    [DllImport(Lib)] public static extern nint class_getInstanceMethod(nint cls, nint selector);
    [DllImport(Lib)] public static extern nint method_getTypeEncoding(nint method);
    [DllImport(Lib)] private static extern nint objc_allocateClassPair(nint superclass, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, nuint extraBytes);
    [DllImport(Lib)] private static extern void objc_registerClassPair(nint cls);
    [DllImport(Lib)] private static extern byte class_addMethod(nint cls, nint selector, void* implementation, [MarshalAs(UnmanagedType.LPUTF8Str)] string types);
    [DllImport(Lib)] private static extern nint objc_getProtocol([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Lib)] private static extern byte class_addProtocol(nint cls, nint protocol);
    [DllImport(Lib)] public static extern nint objc_autoreleasePoolPush();
    [DllImport(Lib)] public static extern void objc_autoreleasePoolPop(nint pool);

    [DllImport(Lib, EntryPoint = Msg)] private static extern nint Send0(nint o, nint s);
    [DllImport(Lib, EntryPoint = Msg)] private static extern nint Send1(nint o, nint s, nint a);
    [DllImport(Lib, EntryPoint = Msg)] private static extern nint Send2(nint o, nint s, nint a, nint b);
    [DllImport(Lib, EntryPoint = Msg)] private static extern nint Send3(nint o, nint s, nint a, nint b, nint c);
    [DllImport(Lib, EntryPoint = Msg)] private static extern nint Send4(nint o, nint s, nint a, nint b, nint c, nint d);
    [DllImport(Lib, EntryPoint = Msg)] private static extern nint SendDouble1(nint o, nint s, double a);
    [DllImport(Lib, EntryPoint = Msg)] private static extern nint SendSize1(nint o, nint s, Size a);
    [DllImport(Lib, EntryPoint = Msg)] private static extern nint SendRect1(nint o, nint s, Rect a);
    [DllImport(Lib, EntryPoint = Msg)] private static extern nint SendRect2(nint o, nint s, Rect a, nint b);
    [DllImport(Lib, EntryPoint = Msg)] private static extern nint SendRect3(nint o, nint s, Rect a, nint b, nint c);
    [DllImport(Lib, EntryPoint = Msg)] private static extern nint SendRect4(nint o, nint s, Rect a, nint b, nint c, nint d);
    [DllImport(Lib, EntryPoint = Msg)] private static extern nint SendTimer(nint o, nint s, double seconds, nint target, nint selector, nint info, nint repeats);
    [DllImport(Lib, EntryPoint = Msg)] private static extern nint SendPoint(nint o, nint s, nint a, Point b, nint c);
    [DllImport(Lib, EntryPoint = Msg)] private static extern Size GetSize0(nint o, nint s);
    [DllImport(Lib, EntryPoint = Msg)] private static extern Rect GetRectArm(nint o, nint s);
    [DllImport(Lib, EntryPoint = "objc_msgSend_stret")] private static extern void GetRectIntel(out Rect result, nint o, nint s);

    private static readonly Dictionary<string, nint> Selectors = [];

    public static nint Sel(string name)
    {
        lock (Selectors)
        {
            return Selectors.TryGetValue(name, out nint s) ? s : Selectors[name] = sel_registerName(name);
        }
    }

    public static nint Class(string name) =>
        objc_getClass(name) is var c and not 0 ? c : throw new InvalidOperationException($"macOS class {name} is missing.");

    public static nint Send(nint o, string s) => Send0(o, Sel(s));
    public static nint Send(nint o, string s, nint a) => Send1(o, Sel(s), a);
    public static nint Send(nint o, string s, nint a, nint b) => Send2(o, Sel(s), a, b);
    public static nint Send(nint o, string s, nint a, nint b, nint c) => Send3(o, Sel(s), a, b, c);
    public static nint Send(nint o, string s, nint a, nint b, nint c, nint d) => Send4(o, Sel(s), a, b, c, d);
    public static nint Send(nint o, string s, string text) => Send1(o, Sel(s), Str(text));
    public static nint SendDouble(nint o, string s, double a) => SendDouble1(o, Sel(s), a);
    public static nint Send(nint o, string s, Size a) => SendSize1(o, Sel(s), a);
    public static nint Send(nint o, string s, Rect a) => SendRect1(o, Sel(s), a);
    public static nint Send(nint o, string s, Rect a, nint b) => SendRect2(o, Sel(s), a, b);
    public static nint Send(nint o, string s, Rect a, nint b, nint c) => SendRect3(o, Sel(s), a, b, c);
    public static nint Send(nint o, string s, Rect a, nint b, nint c, nint d) => SendRect4(o, Sel(s), a, b, c, d);
    public static nint Send(nint o, string s, nint a, Point b, nint c) => SendPoint(o, Sel(s), a, b, c);

    /// <summary>For methods that return BOOL, where only the lowest byte is defined.</summary>
    public static bool Is(nint o, string s) => (byte)Send0(o, Sel(s)) != 0;
    public static bool Is(nint o, string s, nint a) => (byte)Send1(o, Sel(s), a) != 0;
    public static bool RespondsTo(nint o, string selector) => Is(o, "respondsToSelector:", Sel(selector));

    public static Size GetSize(nint o, string s) => GetSize0(o, Sel(s));

    public static Rect GetRect(nint o, string s)
    {
        // Intel returns larger structures through a pointer and a separate function; Apple silicon does not.
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            return GetRectArm(o, Sel(s));
        }
        GetRectIntel(out Rect r, o, Sel(s));
        return r;
    }

    public static nint New(string cls) => Send(Send(Class(cls), "alloc"), "init");
    public static nint Alloc(string cls) => Send(Class(cls), "alloc");
    public static nint Retain(nint o) => Send(o, "retain");
    public static void Release(nint o) => Send(o, "release");

    public static nint Timer(double seconds, nint target, string selector) =>
        SendTimer(Class("NSTimer"), Sel("timerWithTimeInterval:target:selector:userInfo:repeats:"), seconds, target, Sel(selector), 0, 1);

    /// <summary>An autoreleased NSString.</summary>
    public static nint Str(string text)
    {
        fixed (char* p = text)
        {
            return Send(Class("NSString"), "stringWithCharacters:length:", (nint)p, text.Length);
        }
    }

    public static string? Text(nint nsString) =>
        nsString == 0 ? null : Marshal.PtrToStringUTF8(Send(nsString, "UTF8String"));

    public static nint Url(string text) => Send(Class("NSURL"), "URLWithString:", text);

    public static nint Data(byte[] bytes)
    {
        fixed (byte* p = bytes)
        {
            return Send(Class("NSData"), "dataWithBytes:length:", (nint)p, bytes.Length);
        }
    }

    public static IEnumerable<nint> Items(nint nsArray)
    {
        nint count = nsArray == 0 ? 0 : Send(nsArray, "count");
        for (nint i = 0; i < count; i++)
        {
            yield return Send(nsArray, "objectAtIndex:", i);
        }
    }

    public static void Load(params string[] frameworks)
    {
        foreach (string f in frameworks)
        {
            NativeLibrary.Load($"/System/Library/Frameworks/{f}.framework/{f}");
        }
    }

    public static nint DefineClass(string name, string[] protocols, params (string Selector, nint Implementation, string Types)[] methods)
    {
        nint cls = objc_allocateClassPair(Class("NSObject"), name, 0);
        foreach (string p in protocols)
        {
            if (objc_getProtocol(p) is var protocol and not 0)
            {
                class_addProtocol(cls, protocol);
            }
        }
        foreach (var (selector, implementation, types) in methods)
        {
            class_addMethod(cls, Sel(selector), (void*)implementation, types);
        }
        objc_registerClassPair(cls);
        return cls;
    }

    // ---- Blocks ----

    /// <summary>Function pointer of a block received from the system; its first argument is the block itself.</summary>
    public static nint BlockFunction(nint block) => Marshal.ReadIntPtr(block, 16);

    /// <summary>A block without captured values, which may live forever. <paramref name="function"/> gets the block first.</summary>
    public static nint GlobalBlock(nint function)
    {
        nint isa = NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "_NSConcreteGlobalBlock");
        nint descriptor = Marshal.AllocHGlobal(16);
        Marshal.WriteInt64(descriptor, 0);
        Marshal.WriteInt64(descriptor, 8, 32);
        nint block = Marshal.AllocHGlobal(32);
        Marshal.WriteIntPtr(block, isa);
        Marshal.WriteInt32(block, 8, 1 << 28);
        Marshal.WriteInt32(block, 12, 0);
        Marshal.WriteIntPtr(block, 16, function);
        Marshal.WriteIntPtr(block, 24, descriptor);
        return block;
    }

    /// <summary>Type encoding of an instance method, for example "v24@0:8@16", or null when it does not exist.</summary>
    public static string? Encoding(string cls, string selector)
    {
        nint c = objc_getClass(cls);
        nint method = c == 0 ? 0 : class_getInstanceMethod(c, Sel(selector));
        return method == 0 ? null : Marshal.PtrToStringUTF8(method_getTypeEncoding(method));
    }
}
