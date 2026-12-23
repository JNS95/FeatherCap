using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace FeatherCap;

/// <summary>Text report for devices that do not work. Opens only the given device; all others are listed by name.</summary>
static class Report
{
    public static string Create(CaptureDevice? selected, string status)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"FeatherCap {typeof(Report).Assembly.GetName().Version?.ToString(3)}, {RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        sb.AppendLine(status).AppendLine();
        sb.AppendLine("Bildquellen:");
        foreach (var d in Devices.Video()) sb.AppendLine($"  {(d.Id == selected?.Id ? "*" : "-")} {d.Name} [{HardwareId(d.Path)}]");
        sb.AppendLine("Tonquellen:");
        foreach (var d in Devices.Audio()) sb.AppendLine($"  - {d.Name}");
        if (selected == null) return sb.ToString();

        sb.AppendLine().AppendLine($"Formate von {selected.Name}:");
        try
        {
            var filter = DS.Bind(selected.Moniker);
            foreach (var pin in DS.Pins(filter))
            {
                sb.AppendLine($"  Pin {DS.PinId(pin)} ({(DS.IsOutput(pin) ? "Ausgang" : "Eingang")})");
                if (pin is not IAMStreamConfig cfg || cfg.GetNumberOfCapabilities(out int n, out int size) != 0) continue;
                var caps = Marshal.AllocCoTaskMem(Math.Max(size, 128));
                for (int i = 0; i < n; i++)
                    if (cfg.GetStreamCaps(i, out var mt, caps) == 0)
                    {
                        long min = Marshal.ReadInt64(caps, 104), max = Marshal.ReadInt64(caps, 112);
                        sb.AppendLine($"    {i}: {Describe(mt)}{(min > 0 && max > 0 ? $" ({1e7 / max:F2}-{1e7 / min:F2} fps)" : "")}");
                        DS.FreeMediaType(mt);
                    }
                Marshal.FreeCoTaskMem(caps);
            }
            Marshal.FinalReleaseComObject(filter);
        }
        catch (Exception ex) { sb.AppendLine("  Fehler: " + ex.Message); }
        return sb.ToString();
    }

    // The full device path contains the serial number, so only vendor and product id go into the report.
    static string HardwareId(string path)
    {
        var m = Regex.Match(path, "(vid|ven)_[0-9a-f]{4}&(pid|dev)_[0-9a-f]{4}", RegexOptions.IgnoreCase);
        return m.Success ? m.Value : "virtuell";
    }

    static string Describe(IntPtr p)
    {
        var mt = Marshal.PtrToStructure<AMMediaType>(p);
        if (mt.pbFormat == 0 || (mt.formatType != DS.FormatVideoInfo && mt.formatType != DS.FormatVideoInfo2))
            return $"{DS.SubtypeName(mt.subType)}, Formattyp {mt.formatType}";
        int bmi = mt.formatType == DS.FormatVideoInfo ? 48 : 72;
        long t = Marshal.ReadInt64(mt.pbFormat, 40);
        return $"{DS.SubtypeName(mt.subType)} {Marshal.ReadInt32(mt.pbFormat, bmi + 4)}x{Marshal.ReadInt32(mt.pbFormat, bmi + 8)} {(t > 0 ? 1e7 / t : 0):F2} fps VIH{(bmi == 48 ? 1 : 2)}";
    }
}
