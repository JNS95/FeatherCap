using System.Diagnostics;

namespace FeatherCap;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--report")
        {
            File.WriteAllText(args[1], Report.Create(Devices.PickVideo(Devices.Video(), null, null), "Kommandozeile"));
            return;
        }


        ApplicationConfiguration.Initialize();
        // --bench <seconds> <file> [format]: run muted, log one line per second, exit.
        bool bench = args.Length is 3 or 4 && args[0] == "--bench";
        var form = new ViewerForm(bench, bench ? args.ElementAtOrDefault(3) : null);
        if (bench) StartBench(form, int.Parse(args[1]), args[2]);
        Application.Run(form);
    }

    static void StartBench(ViewerForm form, int seconds, string file)
    {
        var proc = Process.GetCurrentProcess();
        var sw = Stopwatch.StartNew();
        var cpu = proc.TotalProcessorTime;
        var last = sw.Elapsed;
        int n = 0;
        File.WriteAllText(file, "");
        var t = new System.Windows.Forms.Timer { Interval = 1000 };
        t.Tick += (_, _) =>
        {
            proc.Refresh();
            var now = sw.Elapsed; var c = proc.TotalProcessorTime;
            double pct = (c - cpu) / (now - last) / Environment.ProcessorCount * 100;
            cpu = c; last = now;
            var a = form.Audio;
            var worst = form.Video?.TakeWorst();
            File.AppendAllText(file, $"{++n}s video={form.Status.Split('\n')[0]} fps={form.Fps} gap={worst?.Gap:F1}ms render={worst?.Render:F1}ms fmt={form.Video?.Mode.Key} | audio={form.AudioStatus} in={a?.BytesIn} buf={a?.BufferedMs}ms chunk={a?.ChunkMs}ms under={a?.Underruns} trim={a?.Trims} peak={a?.Peak} | cpu={pct:F2}% privMB={proc.PrivateMemorySize64 >> 20}\n");
            if (n == Math.Min(5, seconds)) Capture(form, Path.ChangeExtension(file, ".png"));
            if (n >= seconds) form.Close();
        };
        t.Start();
    }

    static void Capture(Form form, string path)
    {
        using var bmp = new Bitmap(form.Width, form.Height);
        using (var g = Graphics.FromImage(bmp))
        {
            var dc = g.GetHdc();
            PrintWindow(form.Handle, dc, 2); // include Direct3D content
            g.ReleaseHdc(dc);
        }
        bmp.Save(path);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, int flags);
}
