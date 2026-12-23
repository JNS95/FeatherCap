using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FeatherCap;

/// <summary>Capture pin -> sample grabber -> D3DRenderer. No clock: each frame is shown as soon as it arrives.</summary>
sealed class VideoGraph : ISampleGrabberCB, IDisposable
{
    readonly IGraphBuilder _graph;
    readonly IBaseFilter _source, _grabberFilter, _null;
    readonly D3DRenderer? _renderer;
    readonly int _frameBytes;
    long _lastFrame;
    int _frames;
    double _maxGap, _maxRender;

    public string Format { get; }
    public int Frames => Volatile.Read(ref _frames);
    public volatile string? Error;

    public VideoGraph(string deviceName, IntPtr hwnd, Size client)
    {
        var dev = DS.Devices(DS.VideoInputCategory).FirstOrDefault(d => d.Name == deviceName);
        if (dev.Moniker == null) throw new InvalidOperationException("HD60 S nicht gefunden. Ist sie angeschlossen?");

        _graph = DS.Create<IGraphBuilder>(DS.FilterGraph);
        _source = DS.Bind(dev.Moniker);
        _grabberFilter = DS.Create<IBaseFilter>(DS.SampleGrabber);
        _null = DS.Create<IBaseFilter>(DS.NullRenderer);
        try
        {
            DS.Check(_graph.AddFilter(_source, "HD60 S"), "Quelle hinzufügen");
            DS.Check(_graph.AddFilter(_grabberFilter, "Grabber"), "Grabber hinzufügen");
            DS.Check(_graph.AddFilter(_null, "Null"), "Null-Renderer hinzufügen");

            var grabber = (ISampleGrabber)_grabberFilter;
            var want = new AMMediaType { majorType = DS.MediaVideo, subType = DS.SubYuy2, formatType = DS.FormatVideoInfo };
            DS.Check(grabber.SetMediaType(ref want), "Videoformat");
            DS.Check(grabber.SetCallback(this, 1), "Callback");

            var pin = DS.Pins(_source).First(DS.IsOutput);
            var gp = DS.Pins(_grabberFilter);
            DS.Check(_graph.ConnectDirect(pin, gp.First(p => !DS.IsOutput(p)), IntPtr.Zero), "Video verbinden");
            DS.Check(_graph.ConnectDirect(gp.First(DS.IsOutput), DS.Pins(_null)[0], IntPtr.Zero), "Video verbinden");

            var (w, h) = ReadFormat(pin, out var text);
            Format = text;
            _frameBytes = w * h * 2;
            _renderer = new D3DRenderer(hwnd, w, h, client.Width, client.Height);

            DS.Check(((IMediaFilter)_graph).SetSyncSource(IntPtr.Zero), "Takt abschalten");
            DS.Check(((IMediaControl)_graph).Run(), "Video starten");
        }
        catch { Dispose(); throw; }
    }

    static (int, int) ReadFormat(IPin pin, out string text)
    {
        DS.Check(pin.ConnectionMediaType(out var mt), "Videoformat lesen");
        var p = Marshal.AllocCoTaskMem(Marshal.SizeOf<AMMediaType>());
        Marshal.StructureToPtr(mt, p, false);
        text = Probe.Describe(p);
        int w = Marshal.ReadInt32(mt.pbFormat, 52), h = Math.Abs(Marshal.ReadInt32(mt.pbFormat, 56));
        DS.FreeMediaType(p);
        return (w, h);
    }

    int ISampleGrabberCB.SampleCB(double t, IntPtr s) => 0;

    int ISampleGrabberCB.BufferCB(double t, IntPtr buf, int len)
    {
        if (Error != null || _renderer == null || len < _frameBytes) return 0;
        long start = Stopwatch.GetTimestamp();
        if (_lastFrame != 0) _maxGap = Math.Max(_maxGap, Stopwatch.GetElapsedTime(_lastFrame, start).TotalMilliseconds);
        _lastFrame = start;
        try
        {
            _renderer.Render(buf);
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
        Marshal.FinalReleaseComObject(_null);
        Marshal.FinalReleaseComObject(_grabberFilter);
        Marshal.FinalReleaseComObject(_source);
        Marshal.FinalReleaseComObject(_graph);
    }
}
