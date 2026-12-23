using System.Runtime.InteropServices;
using System.Text;

namespace FeatherCap;

/// <summary>Lists capture devices, pins and formats without starting a stream.</summary>
static class Probe
{
    public static string Run()
    {
        var sb = new StringBuilder();
        foreach (var (cat, guid) in new[] { ("VideoInput", DS.VideoInputCategory), ("AudioInput", DS.AudioInputCategory),
                     ("KsCapture", DS.KsCapture), ("KsAudio", DS.KsAudio), ("KsCrossbar", DS.KsCrossbar) })
        foreach (var (name, path, mon) in DS.Devices(guid))
        {
            sb.AppendLine($"# [{cat}] {name} | {path}");
            if (!name.Contains("HD60") && !path.Contains("vid_0fd9")) continue;
            try
            {
                foreach (var pin in DS.Pins(DS.Bind(mon)))
                {
                    sb.AppendLine($"  pin {DS.PinId(pin)} {(DS.IsOutput(pin) ? "out" : "in")}");
                    if (pin is IAMStreamConfig cfg && cfg.GetNumberOfCapabilities(out int n, out int size) == 0)
                    {
                        if (cfg.GetFormat(out var cur) == 0) { sb.AppendLine("    current: " + Describe(cur)); DS.FreeMediaType(cur); }
                        var caps = Marshal.AllocCoTaskMem(size);
                        for (int i = 0; i < n; i++)
                            if (cfg.GetStreamCaps(i, out var mt, caps) == 0) { sb.AppendLine($"    [{i}] " + Describe(mt)); DS.FreeMediaType(mt); }
                        Marshal.FreeCoTaskMem(caps);
                    }
                    else if (pin.EnumMediaTypes(out var en) == 0)
                        while (en.Next(1, out var mt, IntPtr.Zero) == 0) { sb.AppendLine("    type: " + Describe(mt)); DS.FreeMediaType(mt); }
                }
            }
            catch (Exception ex) { sb.AppendLine("  ERROR " + ex.Message); }
        }
        return sb.ToString();
    }

    public static string Describe(IntPtr p)
    {
        var mt = Marshal.PtrToStructure<AMMediaType>(p);
        if (mt.pbFormat != IntPtr.Zero && (mt.formatType == DS.FormatVideoInfo || mt.formatType == DS.FormatVideoInfo2))
        {
            int bmi = mt.formatType == DS.FormatVideoInfo ? 48 : 72;
            long t = Marshal.ReadInt64(mt.pbFormat, 40);
            return $"{DS.SubtypeName(mt.subType)} {Marshal.ReadInt32(mt.pbFormat, bmi + 4)}x{Marshal.ReadInt32(mt.pbFormat, bmi + 8)} @{(t > 0 ? 1e7 / t : 0):F2} VIH{(bmi == 48 ? 1 : 2)}";
        }
        if (mt.pbFormat != IntPtr.Zero && mt.formatType == DS.FormatWave)
            return $"audio tag={Marshal.ReadInt16(mt.pbFormat)} ch={Marshal.ReadInt16(mt.pbFormat, 2)} {Marshal.ReadInt32(mt.pbFormat, 4)}Hz {Marshal.ReadInt16(mt.pbFormat, 14)}bit";
        return $"major={DS.SubtypeName(mt.majorType)} sub={DS.SubtypeName(mt.subType)} fmt={mt.formatType}";
    }
}
