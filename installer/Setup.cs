// FeatherCap installer. Compiled with the C# 5 compiler that ships with Windows (see build.ps1),
// so it runs on any Windows 10/11 without extra tools. Installs per user, no admin rights.
//   Setup.exe [/silent] [/desktop]      install or update
//   Uninstall.exe /uninstall [/silent]  remove
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("FeatherCap Setup")]
[assembly: AssemblyProduct("FeatherCap")]
[assembly: AssemblyVersion(Setup.Version)]
[assembly: AssemblyFileVersion(Setup.Version)]

static partial class Setup
{
    const string App = "FeatherCap";
    const string RegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FeatherCap";
    const string RuntimeUrl = "https://dotnet.microsoft.com/download/dotnet/10.0";
    static readonly string[] Files = { "FeatherCap.exe", "FeatherCap.dll", "FeatherCap.deps.json", "FeatherCap.runtimeconfig.json" };

    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", App);
    static readonly string StartLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), App + ".lnk");
    static readonly string DesktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), App + ".lnk");
    static bool silent;

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        silent = args.Contains("/silent");
        try
        {
            if (args.Contains("/uninstall")) return Uninstall();
            if (args.Contains("/remove")) return Remove();
            if (silent) return Closed() ? Install(args.Contains("/desktop")) : 2;
            Application.Run(new SetupForm());
            return 0;
        }
        catch (Exception ex)
        {
            if (!silent) MessageBox.Show(ex.Message, App + " Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    static bool Closed()
    {
        while (Process.GetProcessesByName(App).Length > 0)
        {
            if (silent) return false;
            if (MessageBox.Show("FeatherCap läuft noch. Bitte schließen und dann auf Wiederholen klicken.", App + " Setup",
                MessageBoxButtons.RetryCancel, MessageBoxIcon.Information) != DialogResult.Retry) return false;
        }
        return true;
    }

    static bool HasRuntime()
    {
        string root = Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? @"C:\Program Files", @"dotnet\shared\Microsoft.WindowsDesktop.App");
        return Directory.Exists(root) && Directory.GetDirectories(root, "10.*").Length > 0;
    }

    static int Install(bool desktop)
    {
        Directory.CreateDirectory(Dir);
        foreach (string f in Files)
            using (Stream src = Assembly.GetExecutingAssembly().GetManifestResourceStream(f))
            using (FileStream dst = File.Create(Path.Combine(Dir, f)))
                src.CopyTo(dst);
        string self = Assembly.GetExecutingAssembly().Location, un = Path.Combine(Dir, "Uninstall.exe"), exe = Path.Combine(Dir, Files[0]);
        File.Copy(self, un, true);

        Link(StartLink, exe);
        if (desktop) Link(DesktopLink, exe);
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RegKey))
        {
            k.SetValue("DisplayName", App);
            k.SetValue("DisplayVersion", Version);
            k.SetValue("Publisher", "JNS95");
            k.SetValue("DisplayIcon", exe);
            k.SetValue("InstallLocation", Dir);
            k.SetValue("UninstallString", "\"" + un + "\" /uninstall");
            k.SetValue("QuietUninstallString", "\"" + un + "\" /uninstall /silent");
            k.SetValue("EstimatedSize", (int)(Directory.GetFiles(Dir).Sum(p => new FileInfo(p).Length) / 1024));
            k.SetValue("NoModify", 1);
            k.SetValue("NoRepair", 1);
        }
        return 0;
    }

    static void Link(string path, string target)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = target;
        link.WorkingDirectory = Dir;
        link.Description = "Viewer für die Elgato HD60 S";
        link.Save();
    }

    // A running exe cannot delete itself, so the actual work happens in a temporary copy.
    static int Uninstall()
    {
        if (!silent && MessageBox.Show("FeatherCap von diesem PC entfernen?", App, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 0;
        if (!Closed()) return 2;
        string tmp = Path.Combine(Path.GetTempPath(), "FeatherCap-Uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
        File.Copy(Assembly.GetExecutingAssembly().Location, tmp);
        Process.Start(new ProcessStartInfo(tmp, "/remove" + (silent ? " /silent" : "")) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
        return 0;
    }

    static int Remove()
    {
        // Only files this installer or the app created; the folder goes only if nothing else is in it.
        foreach (string f in Files.Concat(new[] { "settings.json", "Uninstall.exe" }))
        {
            string p = Path.Combine(Dir, f);
            for (int i = 0; File.Exists(p); i++)
                try { File.Delete(p); }
                catch (Exception) { if (i >= 20) throw; Thread.Sleep(250); }
        }
        if (Directory.Exists(Dir) && !Directory.EnumerateFileSystemEntries(Dir).Any()) Directory.Delete(Dir);
        File.Delete(StartLink);
        File.Delete(DesktopLink);
        Registry.CurrentUser.DeleteSubKeyTree(RegKey, false);
        if (!silent) MessageBox.Show("FeatherCap wurde entfernt.", App, MessageBoxButtons.OK, MessageBoxIcon.Information);
        // Clean up the temporary copy once this process has ended.
        Process.Start(new ProcessStartInfo("cmd.exe", "/d /c ping -n 3 127.0.0.1 >nul & del \"" + Assembly.GetExecutingAssembly().Location + "\"")
            { UseShellExecute = false, CreateNoWindow = true });
        return 0;
    }

    sealed class SetupForm : Form
    {
        readonly CheckBox desktop = new CheckBox { Text = "Verknüpfung auf dem Desktop", Checked = true, AutoSize = true, Location = new Point(132, 108) };
        readonly CheckBox start = new CheckBox { Text = "FeatherCap danach starten", Checked = true, AutoSize = true, Location = new Point(132, 134) };
        readonly Button install = new Button { Text = "Installieren", Size = new Size(110, 30), Location = new Point(228, 180) };
        readonly Button cancel = new Button { Text = "Abbrechen", Size = new Size(90, 30), Location = new Point(346, 180), DialogResult = DialogResult.Cancel };

        public SetupForm()
        {
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9);
            Text = App + " " + Version + " Setup";
            Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            ClientSize = new Size(452, 224);

            PictureBox logo = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(96, 96), Location = new Point(20, 20) };
            logo.Image = Image.FromStream(Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png"));
            Label title = new Label { Text = App, Font = new Font("Segoe UI Semibold", 18), AutoSize = true, Location = new Point(127, 16) };
            Label info = new Label
            {
                Text = "Schlanker Viewer für die Elgato HD60 S.\nWird nur für dein Benutzerkonto installiert.",
                AutoSize = true, ForeColor = Color.DimGray, Location = new Point(130, 56)
            };
            Controls.AddRange(new Control[] { logo, title, info, desktop, start, install, cancel });
            AcceptButton = install;
            CancelButton = cancel;
            cancel.Click += delegate { Close(); };
            install.Click += delegate { Run(); };
        }

        void Run()
        {
            if (!Setup.Closed()) return;
            install.Enabled = false;
            try { Setup.Install(desktop.Checked); }
            catch (Exception ex)
            {
                install.Enabled = true;
                MessageBox.Show("Installation fehlgeschlagen: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            Hide();
            if (!HasRuntime())
            {
                if (MessageBox.Show("FeatherCap ist installiert, braucht aber noch die \".NET 10 Desktop Runtime (x64)\" von Microsoft.\n\nDownloadseite jetzt öffnen?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) Process.Start(RuntimeUrl);
            }
            else if (start.Checked) Process.Start(new ProcessStartInfo(Path.Combine(Dir, Files[0])) { WorkingDirectory = Dir });
            else MessageBox.Show("FeatherCap ist installiert. Du findest es im Startmenü.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
    }
}
