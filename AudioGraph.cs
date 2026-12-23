using System.Runtime.InteropServices;

namespace FeatherCap;

/// <summary>Audio pin -> sample grabber -> short ring buffer -> WASAPI.</summary>
sealed class AudioGraph : ISampleGrabberCB, IDisposable
{
    const int Rate = 48000, Block = 4; // 16 bit stereo
    static int Ms(int ms) => Rate / 1000 * ms * Block;

    readonly IGraphBuilder _graph;
    readonly IBaseFilter _source, _grabberFilter, _null;
    readonly byte[] _ring = new byte[Rate * Block]; // 1 s
    readonly object _lock = new();
    int _read, _count;
    int _chunk;
    readonly Thread _thread;
    volatile bool _stop;

    public volatile float Volume = 1f;
    public long BytesIn;
    public int Underruns, Trims;
    public volatile int Peak;
    public volatile string? Error;
    public int BufferedMs { get { lock (_lock) return _count / Ms(1); } }
    public int ChunkMs => _chunk / Ms(1);

    public AudioGraph(string deviceName, float volume)
    {
        Volume = volume;
        var dev = DS.Devices(DS.AudioInputCategory).FirstOrDefault(d => d.Name == deviceName);
        if (dev.Moniker == null) throw new InvalidOperationException("Ton der HD60 S nicht gefunden.");

        _graph = DS.Create<IGraphBuilder>(DS.FilterGraph);
        _source = DS.Bind(dev.Moniker);
        _grabberFilter = DS.Create<IBaseFilter>(DS.SampleGrabber);
        _null = DS.Create<IBaseFilter>(DS.NullRenderer);
        _thread = new Thread(Render) { IsBackground = true, Name = "Audio" };
        try
        {
            DS.Check(_graph.AddFilter(_source, "HD60 S Audio"), "Tonquelle");
            DS.Check(_graph.AddFilter(_grabberFilter, "Grabber"), "Grabber");
            DS.Check(_graph.AddFilter(_null, "Null"), "Null-Renderer");

            var grabber = (ISampleGrabber)_grabberFilter;
            var mt = new AMMediaType { majorType = DS.MediaAudio, subType = DS.SubPcm, formatType = DS.FormatWave };
            DS.Check(grabber.SetMediaType(ref mt), "Tonformat");
            DS.Check(grabber.SetCallback(this, 1), "Callback");

            var pin = DS.Pins(_source).First(DS.IsOutput);
            // Capture filters default to ~500 ms buffers; ask for 10 ms.
            if (pin is IAMBufferNegotiation neg)
            {
                var props = new AllocatorProperties { cBuffers = 8, cbBuffer = Ms(10), cbAlign = -1, cbPrefix = -1 };
                neg.SuggestAllocatorProperties(ref props);
            }
            var gp = DS.Pins(_grabberFilter);
            DS.Check(_graph.ConnectDirect(pin, gp.First(p => !DS.IsOutput(p)), IntPtr.Zero), "Ton verbinden");
            DS.Check(_graph.ConnectDirect(gp.First(DS.IsOutput), DS.Pins(_null)[0], IntPtr.Zero), "Ton verbinden");
            CheckFormat(pin);

            ((IMediaFilter)_graph).SetSyncSource(IntPtr.Zero);
            _thread.Start();
            DS.Check(((IMediaControl)_graph).Run(), "Ton starten");
        }
        catch { Dispose(); throw; }
    }

    static void CheckFormat(IPin pin)
    {
        DS.Check(pin.ConnectionMediaType(out var mt), "Tonformat lesen");
        int ch = Marshal.ReadInt16(mt.pbFormat, 2), rate = Marshal.ReadInt32(mt.pbFormat, 4), bits = Marshal.ReadInt16(mt.pbFormat, 14);
        Marshal.FreeCoTaskMem(mt.pbFormat);
        if (ch != 2 || rate != Rate || bits != 16) throw new NotSupportedException($"Tonformat {rate} Hz/{ch}ch/{bits}bit wird nicht unterstützt.");
    }

    int ISampleGrabberCB.SampleCB(double t, IntPtr s) => 0;

    int ISampleGrabberCB.BufferCB(double t, IntPtr buf, int len)
    {
        len -= len % Block;
        if (len <= 0 || len > _ring.Length) return 0;
        lock (_lock)
        {
            _chunk = Math.Max(_chunk, len);
            // Card clock and sound card clock drift apart; cut back when latency piles up.
            int target = Target;
            if (_count + len > target + _chunk + Ms(40))
            {
                int drop = Math.Min(_count, _count + len - target);
                _read = (_read + drop) % _ring.Length;
                _count -= drop;
                Trims++;
            }
            int w = (_read + _count) % _ring.Length;
            int first = Math.Min(len, _ring.Length - w);
            Marshal.Copy(buf, _ring, w, first);
            if (first < len) Marshal.Copy(buf + first, _ring, 0, len - first);
            _count += len;
            BytesIn += len;
        }
        return 0;
    }

    int Target => _chunk + Ms(10);

    void Render()
    {
        uint task = 0;
        AvSetMmThreadCharacteristics("Pro Audio", ref task);
        while (!_stop)
        {
            try { RenderDevice(); Error = null; }
            catch (Exception ex) { Error = ex.Message; }
            if (!_stop) Thread.Sleep(300); // output device changed or vanished: reopen
        }
    }

    unsafe void RenderDevice()
    {
        var en = DS.Create<IMMDeviceEnumerator>(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
        DS.Check(en.GetDefaultAudioEndpoint(0, 0, out var device), "Kein Ausgabegerät");
        device.GetId(out var id);
        var iid = typeof(IAudioClient).GUID;
        DS.Check(device.Activate(ref iid, 23, IntPtr.Zero, out var o), "Ausgabegerät öffnen");
        var client = (IAudioClient)o;
        using var evt = new AutoResetEvent(false);
        try
        {
            var fmt = stackalloc byte[18];
            *(short*)fmt = 1; *(short*)(fmt + 2) = 2; *(int*)(fmt + 4) = Rate; *(int*)(fmt + 8) = Rate * Block;
            *(short*)(fmt + 12) = Block; *(short*)(fmt + 14) = 16; *(short*)(fmt + 16) = 0;
            // event callback | auto convert | default quality resampler
            DS.Check(client.Initialize(0, unchecked((int)0x88040000), 300000, 0, (IntPtr)fmt, IntPtr.Zero), "Tonausgabe");
            DS.Check(client.GetBufferSize(out int size), "Tonpuffer");
            DS.Check(client.SetEventHandle(evt.SafeWaitHandle.DangerousGetHandle()), "Tonereignis");
            var rid = typeof(IAudioRenderClient).GUID;
            DS.Check(client.GetService(ref rid, out var ro), "Tonausgabe");
            var render = (IAudioRenderClient)ro;
            DS.Check(client.Start(), "Ton starten");

            bool filling = true;
            long nextCheck = Environment.TickCount64 + 2000;
            while (!_stop)
            {
                evt.WaitOne(200);
                DS.Check(client.GetCurrentPadding(out int pad), "Ausgabegerät getrennt");
                int frames = size - pad;
                if (frames > 0)
                {
                    DS.Check(render.GetBuffer(frames, out var dst), "Tonpuffer");
                    int got = Fill((short*)dst, frames, ref filling);
                    render.ReleaseBuffer(frames, got == 0 ? 2 : 0); // 2 = silent
                }
                if (Environment.TickCount64 > nextCheck)
                {
                    nextCheck = Environment.TickCount64 + 2000;
                    if (en.GetDefaultAudioEndpoint(0, 0, out var now) == 0)
                    {
                        now.GetId(out var nid);
                        if (now != device) Marshal.ReleaseComObject(now);
                        if (nid != id) return; // user switched the default device
                    }
                }
            }
        }
        finally
        {
            client.Stop();
            Marshal.FinalReleaseComObject(client);
        }
    }

    unsafe int Fill(short* dst, int frames, ref bool filling)
    {
        int want = frames * Block, got = 0;
        lock (_lock)
        {
            if (filling && _count < Math.Max(Target, want)) return 0;
            if (_chunk == 0) return 0;
            filling = false;
            got = Math.Min(want, _count);
            int first = Math.Min(got, _ring.Length - _read);
            Marshal.Copy(_ring, _read, (IntPtr)dst, first);
            if (first < got) Marshal.Copy(_ring, 0, (IntPtr)dst + first, got - first);
            _read = (_read + got) % _ring.Length;
            _count -= got;
        }
        if (got < want)
        {
            new Span<byte>((byte*)dst + got, want - got).Clear();
            Underruns++;
            filling = true;
        }
        float v = Volume;
        int peak = Peak;
        for (int i = 0; i < got / 2; i++)
        {
            int s = dst[i];
            if (s > peak) peak = s;
            dst[i] = (short)(s * v);
        }
        Peak = peak;
        return got;
    }

    public void Dispose()
    {
        _stop = true;
        try { ((IMediaControl)_graph).Stop(); } catch { }
        if (_thread.IsAlive) _thread.Join(1000);
        Marshal.FinalReleaseComObject(_null);
        Marshal.FinalReleaseComObject(_grabberFilter);
        Marshal.FinalReleaseComObject(_source);
        Marshal.FinalReleaseComObject(_graph);
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr AvSetMmThreadCharacteristics(string name, ref uint index);
}

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioClient
{
    [PreserveSig] int Initialize(int share, int flags, long duration, long period, IntPtr fmt, IntPtr session);
    [PreserveSig] int GetBufferSize(out int frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out int frames);
    [PreserveSig] int IsFormatSupported(int share, IntPtr fmt, out IntPtr closest);
    [PreserveSig] int GetMixFormat(out IntPtr fmt);
    [PreserveSig] int GetDevicePeriod(out long def, out long min);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr h);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
}

[ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioRenderClient
{
    [PreserveSig] int GetBuffer(int frames, out IntPtr data);
    [PreserveSig] int ReleaseBuffer(int frames, int flags);
}
