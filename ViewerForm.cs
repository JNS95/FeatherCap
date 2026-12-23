using System.Runtime.InteropServices;
using System.Text.Json;

namespace FeatherCap;

sealed class ViewerForm : Form
{
    const string NoAudio = "-";
    static readonly string SettingsPath = Path.Combine(AppContext.BaseDirectory, "settings.json");

    sealed record Settings(int Volume = 100, bool Muted = false, bool TopMost = false,
        string? VideoId = null, string? VideoName = null, string? Audio = null, string? Mode = null);

    // Direct3D owns this window's content; status text lives in a separate label.
    sealed class Surface : Control
    {
        public Surface() => SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
        protected override void OnPaint(PaintEventArgs e) { }
    }

    readonly Surface _surface = new() { Dock = DockStyle.Fill };
    readonly Label _message = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.Gainsboro,
        BackColor = Color.Black, Font = new Font("Segoe UI", 14), Text = "Verbinde …"
    };
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    // Empty selections mean "automatic"; _audioChoice may also be NoAudio.
    string? _videoId, _videoName, _audioChoice, _modeKey;
    readonly bool _keepSettings;
    CaptureDevice? _device;
    readonly ToolStripMenuItem _miVideo = new("Bildquelle"), _miMode = new("Bildformat"), _miAudio = new("Tonquelle");
    VideoGraph? _video;
    AudioGraph? _audio;
    string _audioError = "";
    int _volume;
    bool _muted, _showStats, _fullscreen, _cursorHidden;
    int _lastDrawn, _fps, _stalled, _retryIn;
    readonly Overlay _volumeOverlay = new(bottom: true), _statsOverlay = new(bottom: false);
    readonly ContextMenuStrip _menu = new();
    readonly ToolStripMenuItem _miFull = new("Vollbild") { ShortcutKeyDisplayString = "F11" };
    readonly ToolStripMenuItem _miVolume = new() { Enabled = false };
    readonly ToolStripMenuItem _miMute = new("Stumm") { ShortcutKeyDisplayString = "M" };
    readonly ToolStripMenuItem _miTop = new("Immer im Vordergrund") { ShortcutKeyDisplayString = "T" };
    readonly ToolStripMenuItem _miStats = new("Messwerte anzeigen") { ShortcutKeyDisplayString = "I" };
    readonly TrackBar _slider = new() { Maximum = 100, SmallChange = 5, LargeChange = 10, TickStyle = TickStyle.None, AutoSize = false };
    long _lastMove = Environment.TickCount64;
    Point _lastPos;
    FormWindowState _oldState;
    Rectangle _oldBounds;

    public int Fps => _fps;
    public VideoGraph? Video => _video;
    public AudioGraph? Audio => _audio;
    public string Status => _video != null ? "ok" : _message.Text;
    public string AudioStatus => _audio == null ? _audioError : _audio.Error ?? "ok";

    public ViewerForm(bool forceMute, string? modeKey = null)
    {
        var s = LoadSettings();
        (_videoId, _videoName, _audioChoice, _modeKey) = (s.VideoId, s.VideoName, s.Audio, modeKey ?? s.Mode);
        _keepSettings = !forceMute;
        _volume = Math.Clamp(s.Volume, 0, 100);
        _muted = s.Muted || forceMute;
        Text = "FeatherCap";
        using (var icon = typeof(ViewerForm).Assembly.GetManifestResourceStream("icon")) Icon = new Icon(icon!);
        BackColor = Color.Black;
        ClientSize = new Size(1280, 720);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        TopMost = s.TopMost;
        BuildMenu();
        Controls.Add(_message);
        Controls.Add(_surface);
        _surface.Resize += (_, _) => _video?.Resize(_surface.ClientSize);
        _message.DoubleClick += (_, _) => ToggleFullscreen();
        _surface.DoubleClick += (_, _) => ToggleFullscreen();
        _surface.MouseMove += (_, e) => { if (e.Location != _lastPos) { _lastPos = e.Location; WakeCursor(); } };
        MouseWheel += (_, e) => ChangeVolume(Math.Sign(e.Delta) * 5);
        Move += (_, _) => PlaceOverlays();
        SizeChanged += (_, _) => PlaceOverlays();
        _timer.Tick += (_, _) => Tick();
        Shown += (_, _) => { Connect(); _timer.Start(); };
        FormClosed += (_, _) =>
        {
            _timer.Stop();
            Disconnect();
            SetThreadExecutionState(0x80000000);
            Save();
        };
    }

    void BuildMenu()
    {
        _miFull.Click += (_, _) => ToggleFullscreen();
        _miMute.Click += (_, _) => ToggleMute();
        _miTop.Click += (_, _) => TopMost = !TopMost;
        _miStats.Click += (_, _) => ToggleStats();
        _slider.Size = new Size(LogicalToDeviceUnits(200), LogicalToDeviceUnits(28));
        _slider.ValueChanged += (_, _) => { if (_slider.Value != _volume) SetVolume(_slider.Value); };

        var size = new ToolStripMenuItem("Fenstergröße");
        foreach (var (text, w, h) in new[] { ("1280 × 720", 1280, 720), ("1600 × 900", 1600, 900), ("1920 × 1080 (Original)", 1920, 1080) })
            size.DropDownItems.Add(text, null, (_, _) => SetWindowSize(w, h));
        foreach (var mi in new[] { _miVideo, _miMode, _miAudio }) mi.DropDownItems.Add("…"); // filled when opened
        _miVideo.DropDownOpening += (_, _) => FillVideoMenu();
        _miMode.DropDownOpening += (_, _) => FillModeMenu();
        _miAudio.DropDownOpening += (_, _) => FillAudioMenu();
        var report = new ToolStripMenuItem("Diagnosebericht speichern …", null, (_, _) => SaveReport());
        var reconnect = new ToolStripMenuItem("Neu verbinden", null, (_, _) => Reconnect());
        var exit = new ToolStripMenuItem("Beenden", null, (_, _) => Close()) { ShortcutKeyDisplayString = "Alt+F4" };

        _menu.Items.AddRange([_miVideo, _miMode, _miAudio, new ToolStripSeparator(), _miFull, size, _miTop, new ToolStripSeparator(),
            _miVolume, new ToolStripControlHost(_slider) { AutoSize = false, Size = _slider.Size }, _miMute, new ToolStripSeparator(),
            _miStats, report, reconnect, new ToolStripSeparator(), exit]);
        _menu.Opening += (_, _) => { WakeCursor(); SyncMenu(); };
        _menu.Closed += (_, _) => WakeCursor();
        _surface.ContextMenuStrip = _message.ContextMenuStrip = _menu;
    }

    static void Refill(ToolStripMenuItem menu, IEnumerable<(string Text, bool Checked, Action Click)> items)
    {
        while (menu.DropDownItems.Count > 0) menu.DropDownItems[0].Dispose();
        foreach (var (text, on, click) in items)
            menu.DropDownItems.Add(new ToolStripMenuItem(text.Replace("&", "&&"), null, (_, _) => click()) { Checked = on });
    }

    void FillVideoMenu() => Refill(_miVideo, Devices.Video().Select(d => (d.Name, _device?.Id == d.Id, (Action)(() => SelectVideo(d))))
        .Prepend(("Automatisch", string.IsNullOrEmpty(_videoId), () => SelectVideo(null))));

    void FillModeMenu()
    {
        // Resolutions below 720p are hidden unless the device offers nothing else.
        var modes = _video?.Modes ?? [];
        if (modes.Any(m => m.Height >= 720)) modes = modes.Where(m => m.Height >= 720).ToList();
        Refill(_miMode, modes.Select(m => (m.Label, _modeKey == m.Key, (Action)(() => SelectMode(m.Key))))
            .Prepend(("Automatisch" + (string.IsNullOrEmpty(_modeKey) && _video != null ? $" ({_video.Mode.Label})" : ""), string.IsNullOrEmpty(_modeKey), () => SelectMode(null))));
    }

    void FillAudioMenu() => Refill(_miAudio, Devices.Audio().Select(d => (d.Name, _audioChoice == d.Name, (Action)(() => SelectAudio(d.Name))))
        .Prepend(("Kein Ton", _audioChoice == NoAudio, () => SelectAudio(NoAudio)))
        .Prepend(("Automatisch (passend zur Bildquelle)", string.IsNullOrEmpty(_audioChoice), () => SelectAudio(null))));

    void SelectVideo(CaptureDevice? d)
    {
        // Formats and sound belong to the old device.
        (_videoId, _videoName, _modeKey, _audioChoice) = (d?.Id, d?.Name, null, null);
        Save();
        Reconnect();
    }

    void SelectMode(string? key)
    {
        _modeKey = key;
        Save();
        Reconnect();
    }

    void SelectAudio(string? name)
    {
        _audioChoice = name;
        Save();
        _audio?.Dispose(); _audio = null; _audioError = "";
        ReleaseCom();
        if (_video != null) ConnectAudio();
        UpdateTitle();
    }

    public string CreateReport() => Report.Create(_device,
        $"Bild: {Status.ReplaceLineEndings(" ")} {_video?.Mode.Label} {_fps} fps\r\nTon: {AudioStatus} {_audio?.Format} Puffer {_audio?.BufferedMs} ms, Aussetzer {_audio?.Underruns}");

    void SaveReport()
    {
        using var dlg = new SaveFileDialog { FileName = "FeatherCap-Diagnose.txt", Filter = "Textdatei|*.txt" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try { File.WriteAllText(dlg.FileName, CreateReport()); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "FeatherCap", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        ReleaseCom();
    }

    void SyncMenu()
    {
        _miFull.Checked = _fullscreen;
        _miMute.Checked = _muted;
        _miTop.Checked = TopMost;
        _miStats.Checked = _showStats;
        _miVolume.Text = $"Lautstärke: {_volume} %";
        _slider.Value = _volume;
    }

    void SetWindowSize(int w, int h)
    {
        if (_fullscreen) ToggleFullscreen();
        WindowState = FormWindowState.Normal;
        ClientSize = new Size(w, h);
        var area = Screen.FromControl(this).WorkingArea;
        Location = new Point(Math.Max(area.X, area.X + (area.Width - Width) / 2), Math.Max(area.Y, area.Y + (area.Height - Height) / 2));
    }

    void Reconnect()
    {
        Disconnect();
        ShowMessage("Verbinde …");
        _retryIn = 1; // the next timer tick connects
    }

    void Connect()
    {
        try
        {
            _device = Devices.PickVideo(Devices.Video(), _videoId, _videoName);
            if (_device == null)
            {
                ShowMessage((string.IsNullOrEmpty(_videoId) ? "Keine Capture Card gefunden." : $"„{_videoName}“ ist nicht angeschlossen.")
                    + "\n\nMit Rechtsklick → Bildquelle kannst du ein Gerät auswählen.");
                _retryIn = 3;
                return;
            }
            _video = new VideoGraph(_device, _modeKey, _surface.Handle, _surface.ClientSize);
            _message.Visible = false;
            SetThreadExecutionState(0x80000003); // keep display and system awake while playing with a controller
        }
        catch (Exception ex)
        {
            ShowMessage($"Kein Bild: {ex.Message}\n\nNeuer Versuch läuft automatisch.");
            _retryIn = 3;
            ReleaseCom();
            return;
        }
        ConnectAudio();
        _lastDrawn = _stalled = 0;
        UpdateTitle();
    }

    void ShowMessage(string text)
    {
        _message.Text = text;
        _message.Visible = true;
        UpdateTitle();
    }

    void ConnectAudio()
    {
        if (_audioChoice == NoAudio || _device == null) { _audioError = "ok"; return; }
        try
        {
            var source = Devices.PickAudio(Devices.Audio(), _audioChoice, _device)
                ?? throw new InvalidOperationException("Tonquelle nicht gefunden, bitte per Rechtsklick wählen");
            _audio = new AudioGraph(source, Gain);
            _audioError = "";
        }
        catch (Exception ex) { _audio = null; _audioError = ex.Message; }
    }

    void Disconnect()
    {
        _audio?.Dispose(); _audio = null; _audioError = "";
        _video?.Dispose(); _video = null;
        ReleaseCom();
    }

    // Pins and monikers still hold references to the capture filter; without this the card
    // stays open and every reconnect leaks its frame buffers. Only runs on (re)connect.
    static void ReleaseCom()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    void Tick()
    {
        if (_video == null)
        {
            if (--_retryIn <= 0) Connect();
            return;
        }
        int drawn = _video.Frames;
        _fps = drawn - _lastDrawn;
        _lastDrawn = drawn;
        _stalled = _fps == 0 ? _stalled + 1 : 0;
        if ((_stalled >= 5 || _video.Error != null) && WindowState != FormWindowState.Minimized)
        {
            var error = _video.Error;
            Disconnect();
            ShowMessage(error != null ? $"Grafikfehler: {error}\n\nNeuer Versuch läuft …" : "Kein Bildsignal. Neuer Versuch läuft …");
            _retryIn = 2;
            return;
        }
        if (_audio == null && _audioChoice != NoAudio && --_retryIn <= 0) { ConnectAudio(); _retryIn = 5; }
        UpdateTitle();
        if (_fullscreen && !_cursorHidden && !_menu.Visible && Environment.TickCount64 - _lastMove > 2000) { Cursor.Hide(); _cursorHidden = true; }
    }

    // Perceived loudness is roughly quadratic in amplitude.
    float Gain => _muted ? 0 : _volume / 100f * (_volume / 100f);

    void ChangeVolume(int delta) => SetVolume(_volume + delta);

    void SetVolume(int volume)
    {
        _volume = Math.Clamp(volume, 0, 100);
        _muted = false;
        ApplyVolume();
    }

    void ToggleMute()
    {
        _muted = !_muted;
        ApplyVolume();
    }

    void ApplyVolume()
    {
        if (_audio != null) _audio.Volume = Gain;
        if (_menu.Visible) SyncMenu();
        bool silent = _muted || _volume == 0;
        string icon = silent ? "\uE74F" : _volume < 34 ? "\uE993" : _volume < 67 ? "\uE994" : "\uE995";
        _volumeOverlay.ShowLevel(this, PictureArea, icon, _muted ? "Stumm" : $"{_volume} %", _muted ? 0 : _volume);
        UpdateTitle();
    }

    Rectangle PictureArea => RectangleToScreen(ClientRectangle);

    void PlaceOverlays()
    {
        if (WindowState == FormWindowState.Minimized) return;
        if (_volumeOverlay.Visible) _volumeOverlay.Place(this, PictureArea);
        if (_statsOverlay.Visible) _statsOverlay.Place(this, PictureArea);
    }

    void ToggleStats()
    {
        _showStats = !_showStats;
        if (!_showStats) _statsOverlay.Hide();
        UpdateTitle();
    }

    void UpdateTitle()
    {
        var t = "FeatherCap";
        if (_muted) t += " | stumm";
        if (_video != null && AudioStatus != "ok") t += " | Kein Ton: " + AudioStatus;
        if (Text != t) Text = t;
        if (_showStats)
            _statsOverlay.ShowText(this, PictureArea, _video == null ? "Kein Bild" :
                $"{_fps} fps   {_device?.Name}   {_video.Mode.Label}\nTonpuffer {_audio?.BufferedMs} ms   Aussetzer {_audio?.Underruns}   Ton: {AudioStatus}");
    }

    void WakeCursor()
    {
        _lastMove = Environment.TickCount64;
        if (_cursorHidden) { Cursor.Show(); _cursorHidden = false; }
    }

    void ToggleFullscreen()
    {
        _fullscreen = !_fullscreen;
        if (_fullscreen)
        {
            _oldState = WindowState;
            _oldBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = Screen.FromControl(this).Bounds;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = _oldBounds;
            WindowState = _oldState;
        }
        WakeCursor();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.F11 or Keys.F: ToggleFullscreen(); break;
            case Keys.Enter when e.Alt: ToggleFullscreen(); break;
            case Keys.Escape when _fullscreen: ToggleFullscreen(); break;
            case Keys.Up: ChangeVolume(5); break;
            case Keys.Down: ChangeVolume(-5); break;
            case Keys.M: ToggleMute(); break;
            case Keys.I: ToggleStats(); break;
            case Keys.T: TopMost = !TopMost; break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = e.SuppressKeyPress = true;
    }

    static Settings LoadSettings()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) ?? new(); }
        catch { return new(); }
    }

    void Save()
    {
        if (!_keepSettings) return;
        try { File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new Settings(_volume, _muted, TopMost, _videoId, _videoName, _audioChoice, _modeKey))); } catch { }
    }

    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);
}
