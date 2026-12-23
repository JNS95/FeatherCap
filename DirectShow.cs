using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace FeatherCap;

// Minimal hand-written DirectShow interop. Method order must match the native vtables.

static class DS
{
    public static readonly Guid SystemDeviceEnum = new("62BE5D10-60EB-11d0-BD3B-00A0C911CE86");
    public static readonly Guid VideoInputCategory = new("860BB310-5D01-11d0-BD3B-00A0C911CE86");
    public static readonly Guid FilterGraph = new("e436ebb3-524f-11ce-9f53-0020af0ba770");
    public static readonly Guid SampleGrabber = new("C1F400A0-3F08-11d3-9F0B-006008039E37");
    public static readonly Guid NullRenderer = new("C1F400A4-3F08-11d3-9F0B-006008039E37");

    public static readonly Guid MediaVideo = new("73646976-0000-0010-8000-00AA00389B71");
    public static readonly Guid MediaAudio = new("73647561-0000-0010-8000-00AA00389B71");
    public static readonly Guid SubYuy2 = new("32595559-0000-0010-8000-00AA00389B71");
    public static readonly Guid SubPcm = new("00000001-0000-0010-8000-00AA00389B71");
    public static readonly Guid FormatVideoInfo = new("05589f80-c356-11ce-bf01-00aa0055595a");
    public static readonly Guid FormatVideoInfo2 = new("f72a76A0-eb0a-11d0-ace4-0000c0cc16ba");
    public static readonly Guid FormatWave = new("05589f81-c356-11ce-bf01-00aa0055595a");

    public static T Create<T>(Guid clsid) =>
        (T)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, true)!)!;

    public static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException($"{what} (0x{hr:X8})", hr);
    }

    public static void FreeMediaType(IntPtr p)
    {
        if (p == IntPtr.Zero) return;
        var mt = Marshal.PtrToStructure<AMMediaType>(p);
        if (mt.pbFormat != IntPtr.Zero) Marshal.FreeCoTaskMem(mt.pbFormat);
        if (mt.pUnk != IntPtr.Zero) Marshal.Release(mt.pUnk);
        Marshal.FreeCoTaskMem(p);
    }

    public static readonly Guid AudioInputCategory = new("33D9A762-90C8-11d0-BD43-00A0C911CE86");
    public static readonly Guid KsCapture = new("65E8773D-8F56-11D0-A3B9-00A0C9223196");
    public static readonly Guid KsAudio = new("6994AD04-93EF-11D0-A3CC-00A0C9223196");
    public static readonly Guid KsCrossbar = new("A799A801-A46D-11D0-A18C-00A02401DCD4");

    public static IEnumerable<(string Name, string Path, IMoniker Moniker)> Devices(Guid cat)
    {
        var dev = Create<ICreateDevEnum>(SystemDeviceEnum);
        if (dev.CreateClassEnumerator(ref cat, out var en, 0) != 0 || en == null) yield break;
        var arr = new IMoniker[1];
        while (en.Next(1, arr, IntPtr.Zero) == 0)
        {
            var iid = typeof(IPropertyBag).GUID;
            arr[0].BindToStorage(null!, null, ref iid, out var o);
            var bag = (IPropertyBag)o;
            yield return (ReadProp(bag, "FriendlyName"), ReadProp(bag, "DevicePath"), arr[0]);
        }
    }

    static string ReadProp(IPropertyBag bag, string name)
    {
        object? v = null;
        return bag.Read(name, ref v, IntPtr.Zero) == 0 ? v as string ?? "" : "";
    }

    public static IBaseFilter Bind(IMoniker m)
    {
        var iid = typeof(IBaseFilter).GUID;
        m.BindToObject(null!, null, ref iid, out var o);
        return (IBaseFilter)o;
    }

    public static List<IPin> Pins(IBaseFilter f)
    {
        var list = new List<IPin>();
        Check(f.EnumPins(out var en), "EnumPins");
        var one = new IPin[1];
        while (en.Next(1, one, IntPtr.Zero) == 0) list.Add(one[0]);
        return list;
    }

    public static bool IsOutput(IPin p) => p.QueryDirection(out int d) == 0 && d == 1;

    public static string PinId(IPin p)
    {
        if (p.QueryId(out var s) != 0) return "?";
        var r = Marshal.PtrToStringUni(s) ?? "?";
        Marshal.FreeCoTaskMem(s);
        return r;
    }

    public static string SubtypeName(Guid g)
    {
        var b = g.ToByteArray();
        if (g.ToString().EndsWith("0000-0010-8000-00aa00389b71") && b[0] >= 32 && b[0] < 127)
            return System.Text.Encoding.ASCII.GetString(b, 0, 4);
        return g.ToString();
    }
}

[StructLayout(LayoutKind.Sequential)]
struct AMMediaType
{
    public Guid majorType, subType;
    public int fixedSizeSamples, temporalCompression, sampleSize;
    public Guid formatType;
    public IntPtr pUnk;
    public int cbFormat;
    public IntPtr pbFormat;
}

[StructLayout(LayoutKind.Sequential)]
struct AllocatorProperties { public int cBuffers, cbBuffer, cbAlign, cbPrefix; }

[ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ICreateDevEnum
{
    [PreserveSig] int CreateClassEnumerator(ref Guid type, out IEnumMoniker? en, int flags);
}

[ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPropertyBag
{
    [PreserveSig] int Read([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.Struct)] ref object? v, IntPtr log);
    [PreserveSig] int Write([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.Struct)] ref object v);
}

[ComImport, Guid("56a86895-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IBaseFilter
{
    [PreserveSig] int GetClassID(out Guid id);
    [PreserveSig] int Stop();
    [PreserveSig] int Pause();
    [PreserveSig] int Run(long start);
    [PreserveSig] int GetState(int ms, out int state);
    [PreserveSig] int SetSyncSource(IntPtr clock);
    [PreserveSig] int GetSyncSource(out IntPtr clock);
    [PreserveSig] int EnumPins(out IEnumPins en);
    [PreserveSig] int FindPin([MarshalAs(UnmanagedType.LPWStr)] string id, out IPin pin);
    [PreserveSig] int QueryFilterInfo(IntPtr info);
    [PreserveSig] int JoinFilterGraph(IntPtr graph, [MarshalAs(UnmanagedType.LPWStr)] string name);
    [PreserveSig] int QueryVendorInfo(out IntPtr info);
}

[ComImport, Guid("56a86899-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMediaFilter
{
    [PreserveSig] int GetClassID(out Guid id);
    [PreserveSig] int Stop();
    [PreserveSig] int Pause();
    [PreserveSig] int Run(long start);
    [PreserveSig] int GetState(int ms, out int state);
    [PreserveSig] int SetSyncSource(IntPtr clock);
    [PreserveSig] int GetSyncSource(out IntPtr clock);
}

[ComImport, Guid("56a86892-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IEnumPins
{
    [PreserveSig] int Next(int n, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IPin[] pins, IntPtr fetched);
    [PreserveSig] int Skip(int n);
    [PreserveSig] int Reset();
    [PreserveSig] int Clone(out IEnumPins en);
}

[ComImport, Guid("56a86891-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPin
{
    [PreserveSig] int Connect(IPin to, IntPtr mt);
    [PreserveSig] int ReceiveConnection(IPin from, IntPtr mt);
    [PreserveSig] int Disconnect();
    [PreserveSig] int ConnectedTo(out IPin pin);
    [PreserveSig] int ConnectionMediaType(out AMMediaType mt);
    [PreserveSig] int QueryPinInfo(IntPtr info);
    [PreserveSig] int QueryDirection(out int dir);
    [PreserveSig] int QueryId(out IntPtr id);
    [PreserveSig] int QueryAccept(IntPtr mt);
    [PreserveSig] int EnumMediaTypes(out IEnumMediaTypes en);
}

[ComImport, Guid("89c31040-846b-11ce-97d3-00aa0055595a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IEnumMediaTypes
{
    [PreserveSig] int Next(int n, out IntPtr mt, IntPtr fetched);
}

[ComImport, Guid("56a868a9-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IGraphBuilder
{
    [PreserveSig] int AddFilter(IBaseFilter f, [MarshalAs(UnmanagedType.LPWStr)] string name);
    [PreserveSig] int RemoveFilter(IBaseFilter f);
    [PreserveSig] int EnumFilters(out IntPtr en);
    [PreserveSig] int FindFilterByName([MarshalAs(UnmanagedType.LPWStr)] string name, out IBaseFilter f);
    [PreserveSig] int ConnectDirect(IPin from, IPin to, IntPtr mt);
    [PreserveSig] int Reconnect(IPin p);
    [PreserveSig] int Disconnect(IPin p);
    [PreserveSig] int SetDefaultSyncSource();
    [PreserveSig] int Connect(IPin from, IPin to);
    [PreserveSig] int Render(IPin p);
}

[ComImport, Guid("56a868b1-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
interface IMediaControl
{
    [PreserveSig] int Run();
    [PreserveSig] int Pause();
    [PreserveSig] int Stop();
    [PreserveSig] int GetState(int ms, out int state);
}

[ComImport, Guid("C6E13340-30AC-11d0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAMStreamConfig
{
    [PreserveSig] int SetFormat(IntPtr mt);
    [PreserveSig] int GetFormat(out IntPtr mt);
    [PreserveSig] int GetNumberOfCapabilities(out int count, out int size);
    [PreserveSig] int GetStreamCaps(int i, out IntPtr mt, IntPtr caps);
}

[ComImport, Guid("56ED71A0-AF5F-11D0-B3F0-00AA003761C5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAMBufferNegotiation
{
    [PreserveSig] int SuggestAllocatorProperties(ref AllocatorProperties p);
    [PreserveSig] int GetAllocatorProperties(out AllocatorProperties p);
}

[ComImport, Guid("6B652FFF-11FE-4fce-92AD-0266B5D7C78F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISampleGrabber
{
    [PreserveSig] int SetOneShot(int on);
    [PreserveSig] int SetMediaType(ref AMMediaType mt);
    [PreserveSig] int GetConnectedMediaType(out AMMediaType mt);
    [PreserveSig] int SetBufferSamples(int on);
    [PreserveSig] int GetCurrentBuffer(ref int size, IntPtr buf);
    [PreserveSig] int GetCurrentSample(out IntPtr sample);
    [PreserveSig] int SetCallback(ISampleGrabberCB? cb, int method);
}

[ComImport, Guid("0579154A-2B53-4994-B0D0-E773148EFF85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISampleGrabberCB
{
    [PreserveSig] int SampleCB(double time, IntPtr sample);
    [PreserveSig] int BufferCB(double time, IntPtr buf, int len);
}

