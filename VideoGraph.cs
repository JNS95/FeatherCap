using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FeatherCap;

/// <summary>Capture pin -> sample grabber -> D3DRenderer. No clock: each frame is shown as soon as it arrives.</summary>
sealed class VideoGraph : ISampleGrabberCB, IDisposable
{
    readonly IGraphBuilder _graph;
    readonly IBaseFilter _source, _grabberFilter, _null;
    readonly D3DRenderer? _renderer;
    readonly JpegDecoder? _jpeg;
    long _lastFrame;
    int _frames;
    double _maxGap, _maxRender;

    public VideoMode Mode { get; }
    /// <summary>All formats of the device that FeatherCap can show.</summary>
    public List<VideoMode> Modes { get; }
    public int Frames => Volatile.Read(ref _frames);
    public volatile string? Error;

    public VideoGraph(CaptureDevice device, string? modeKey, IntPtr hwnd, Size client)
    {
        _graph = DS.Create<IGraphBuilder>(DS.FilterGraph);
        _source = DS.Bind(device.Moniker);
        _grabberFilter = DS.Create<IBaseFilter>(DS.SampleGrabber);
        _null = DS.Create<IBaseFilter>(DS.NullRenderer);
        try
        {
            DS.Check(_graph.AddFilter(_source, "Quelle"), "Quelle hinzufügen");
            DS.Check(_graph.AddFilter(_grabberFilter, "Grabber"), "Grabber hinzufügen");
            DS.Check(_graph.AddFilter(_null, "Null"), "Null-Renderer hinzufügen");

            var grabber = (ISampleGrabber)_grabberFilter;
            var pin = DS.Pins(_source).FirstOrDefault(p => DS.IsOutput(p) && Devices.Modes(p).Count > 0)
                ?? throw new NotSupportedException("Das Gerät bietet kein unterstütztes Bildformat an.");
            Modes = Devices.Modes(pin);
            VideoMode? current = null;
            if (((IAMStreamConfig)pin).GetFormat(out var cur) == 0) { current = Devices.ModeOf(cur, -1); DS.FreeMediaType(cur); }
            var mode = Modes.FirstOrDefault(m => m.Key == modeKey) ?? Devices.Best(Modes, current)!;
            if (mode.Cap >= 0) Devices.Apply(pin, mode); // -1: keep what the driver has set

            var want = new AMMediaType { majorType = DS.MediaVideo, formatType = DS.FormatVideoInfo };
            DS.Check(grabber.SetMediaType(ref want), "Videoformat");
            DS.Check(grabber.SetCallback(this, 1), "Callback");

            var gp = DS.Pins(_grabberFilter);
            DS.Check(_graph.ConnectDirect(pin, gp.First(p => !DS.IsOutput(p)), IntPtr.Zero), "Video verbinden");
            DS.Check(_graph.ConnectDirect(gp.First(DS.IsOutput), DS.Pins(_null)[0], IntPtr.Zero), "Video verbinden");

            DS.Check(pin.ConnectionMediaType(out var mt), "Videoformat lesen");
            var p = Marshal.AllocCoTaskMem(Marshal.SizeOf<AMMediaType>());
            Marshal.StructureToPtr(mt, p, false);
            var connected = Devices.ModeOf(p, mode.Cap);
            bool flip = connected?.Layout == PixelLayout.Bgra && Marshal.ReadInt32(mt.pbFormat, 56) > 0; // RGB is stored bottom-up
            DS.FreeMediaType(p);
            Mode = connected ?? throw new NotSupportedException("Dieses Bildformat wird nicht unterstützt.");
            if (Mode.Layout == PixelLayout.Mjpeg) _jpeg = new JpegDecoder(Mode.Width, Mode.Height);
            _renderer = new D3DRenderer(hwnd, Mode.Layout, Mode.Width, Mode.Height, flip, client.Width, client.Height);

            DS.Check(((IMediaFilter)_graph).SetSyncSource(IntPtr.Zero), "Takt abschalten");
            DS.Check(((IMediaControl)_graph).Run(), "Video starten");
        }
        catch { Dispose(); throw; }
    }

    int ISampleGrabberCB.SampleCB(double t, IntPtr s) => 0;

    unsafe int ISampleGrabberCB.BufferCB(double t, IntPtr buf, int len)
    {
        if (Error != null || _renderer == null || (_jpeg == null && len < _renderer.FrameBytes)) return 0;
        long start = Stopwatch.GetTimestamp();
        if (_lastFrame != 0) _maxGap = Math.Max(_maxGap, Stopwatch.GetElapsedTime(_lastFrame, start).TotalMilliseconds);
        _lastFrame = start;
        try
        {
            if (_jpeg == null) _renderer.Render(buf);
            else
            {
                var pixels = _jpeg.Decode((byte*)buf, len);
                if (pixels == null) return 0;
                fixed (byte* p = pixels) _renderer.Render((IntPtr)p);
            }
            _maxRender = Math.Max(_maxRender, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            Interlocked.Increment(ref _frames);
        }
        catch (Exception ex) { Error = ex.Message; }
        return 0;
    }

    /// <summary>Longest frame gap and render time in ms since the last call.</summary>
    public (double Gap, double Render) TakeWorst()
    {
        var r = (_maxGap, _maxRender);
        _maxGap = _maxRender = 0;
        return r;
    }

    public void Resize(Size s) => _renderer?.Resize(s.Width, s.Height);

    public void Dispose()
    {
        try { ((IMediaControl)_graph).Stop(); } catch { } // returns after the last callback
        _renderer?.Dispose();
        _jpeg?.Dispose();
        Marshal.FinalReleaseComObject(_null);
        Marshal.FinalReleaseComObject(_grabberFilter);
        Marshal.FinalReleaseComObject(_source);
        Marshal.FinalReleaseComObject(_graph);
    }
}
