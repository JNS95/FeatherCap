using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;

namespace FeatherCap;

enum PixelLayout { Yuy2, Uyvy, Nv12, Yv12, I420, Bgra, Mjpeg }

/// <summary>One selectable picture format. Key identifies it in the settings file.</summary>
sealed record VideoMode(PixelLayout Layout, int Width, int Height, double Fps, int Cap)
{
    public string Key => FormattableString.Invariant($"{Layout} {Width}x{Height} {Fps:0.##}");
    public string Label => $"{Width} × {Height}, {Fps:0.##} fps ({LayoutName})";
    string LayoutName => Layout switch { PixelLayout.Bgra => "RGB32", PixelLayout.Mjpeg => "MJPEG", _ => Layout.ToString().ToUpperInvariant() };
}

sealed record CaptureDevice(string Name, string Path, IMoniker Moniker)
{
    public string Id => Path != "" ? Path : Name;
}

/// <summary>
/// Finds devices and formats. Listing only reads names; a device is opened solely when it is selected,
/// so a webcam never switches on by accident.
/// </summary>
static class Devices
{
    static readonly Regex Known = new("Game Capture|Elgato|HD60|4K60|Cam Link|Live Gamer|AVerMedia|USB Video|USB3.*Capture|HDMI|Magewell|Razer Ripsaw|EVGA XR1",
        RegexOptions.IgnoreCase);
    static readonly Regex Camera = new("webcam|camera|kamera|facecam", RegexOptions.IgnoreCase);

    public static List<CaptureDevice> Video() => List(DS.VideoInputCategory);
    public static List<CaptureDevice> Audio() => List(DS.AudioInputCategory);

    static List<CaptureDevice> List(Guid category) =>
        DS.Devices(category).Where(d => d.Name != "").Select(d => new CaptureDevice(d.Name, d.Path, d.Moniker)).ToList();

    /// <summary>The saved device, or the first known capture card. Never falls back to a camera.</summary>
    public static CaptureDevice? PickVideo(List<CaptureDevice> all, string? id, string? name) =>
        !string.IsNullOrEmpty(id)
            ? all.FirstOrDefault(d => d.Id == id) ?? all.FirstOrDefault(d => d.Name == name)
            : all.FirstOrDefault(d => IsKnownCard(d.Name, d.Path));

    public static bool IsKnownCard(string name, string path) =>
        path.StartsWith(@"\\?\") && Known.IsMatch(name) && !Camera.IsMatch(name);

    /// <summary>Audio belonging to the video device. Never falls back to an unrelated microphone.</summary>
    public static CaptureDevice? PickAudio(List<CaptureDevice> all, string? name, CaptureDevice video)
    {
        if (!string.IsNullOrEmpty(name)) return all.FirstOrDefault(d => d.Name == name);
        return all.FirstOrDefault(d => d.Name.Contains(video.Name, StringComparison.OrdinalIgnoreCase));
    }

    static readonly Guid Rgb32 = new("e436eb7e-524f-11ce-9f53-0020af0ba770");

    public static PixelLayout? LayoutOf(Guid sub)
    {
        if (sub == Rgb32) return PixelLayout.Bgra;
        return DS.SubtypeName(sub) switch
        {
            "YUY2" => PixelLayout.Yuy2, "UYVY" => PixelLayout.Uyvy, "NV12" => PixelLayout.Nv12, "YV12" => PixelLayout.Yv12,
            "I420" or "IYUV" => PixelLayout.I420, "MJPG" => PixelLayout.Mjpeg, _ => null
        };
    }

    public static VideoMode? ModeOf(IntPtr p, int cap)
    {
        var mt = Marshal.PtrToStructure<AMMediaType>(p);
        if (mt.formatType != DS.FormatVideoInfo || mt.pbFormat == 0 || LayoutOf(mt.subType) is not { } layout) return null;
        long t = Marshal.ReadInt64(mt.pbFormat, 40);
        return new(layout, Marshal.ReadInt32(mt.pbFormat, 52), Math.Abs(Marshal.ReadInt32(mt.pbFormat, 56)), t > 0 ? Math.Round(1e7 / t, 2) : 0, cap);
    }

    public static List<VideoMode> Modes(IPin pin)
    {
        var list = new List<VideoMode>();
        if (pin is not IAMStreamConfig cfg || cfg.GetNumberOfCapabilities(out int n, out int size) != 0) return list;
        var caps = Marshal.AllocCoTaskMem(Math.Max(size, 128));
        for (int i = 0; i < n; i++)
        {
            if (cfg.GetStreamCaps(i, out var mt, caps) != 0) continue;
            if (ModeOf(mt, i) is { Width: > 0, Height: > 0 } m)
            {
                list.Add(m);
                // Drivers often list one rate plus an allowed range.
                long min = Marshal.ReadInt64(caps, 104), max = Marshal.ReadInt64(caps, 112);
                if (min > 0 && max >= min)
                    foreach (double f in new[] { 30, 50, 60, 120.0 })
                        if (1e7 / f >= min - 2 && 1e7 / f <= max + 2) list.Add(m with { Fps = f });
            }
            DS.FreeMediaType(mt);
        }
        Marshal.FreeCoTaskMem(caps);
        return list.DistinctBy(m => m.Key).OrderByDescending(m => m.Width * m.Height).ThenByDescending(m => m.Fps).ThenBy(m => m.Layout).ToList();
    }

    /// <summary>Automatic choice: the driver's own setting when it is already good, otherwise closest to 1080p60.</summary>
    public static VideoMode? Best(List<VideoMode> modes, VideoMode? current)
    {
        if (current is { Fps: >= 49, Height: >= 720 } && current.Layout != PixelLayout.Mjpeg) return current;
        return modes.OrderBy(m => m.Fps < 49 ? 1 : 0)
            .ThenBy(m => Math.Abs(m.Height - 1080))
            .ThenBy(m => m.Layout == PixelLayout.Mjpeg ? 1 : 0)
            .ThenBy(m => Math.Abs(m.Fps - 60))
            .ThenBy(m => m.Layout).FirstOrDefault() ?? current;
    }

    public static void Apply(IPin pin, VideoMode mode)
    {
        var cfg = (IAMStreamConfig)pin;
        cfg.GetNumberOfCapabilities(out _, out int size);
        var caps = Marshal.AllocCoTaskMem(Math.Max(size, 128));
        try
        {
            DS.Check(cfg.GetStreamCaps(mode.Cap, out var mt, caps), "Bildformat lesen");
            Marshal.WriteInt64(Marshal.PtrToStructure<AMMediaType>(mt).pbFormat, 40, (long)Math.Round(1e7 / mode.Fps));
            int hr = cfg.SetFormat(mt);
            DS.FreeMediaType(mt);
            DS.Check(hr, "Bildformat setzen");
        }
        finally { Marshal.FreeCoTaskMem(caps); }
    }
}
