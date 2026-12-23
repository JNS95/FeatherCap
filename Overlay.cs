using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace FeatherCap;

/// <summary>
/// Small click-through window above the picture. It never takes focus. A separate window is needed
/// because Direct3D owns the content of the video surface.
/// </summary>
sealed class Overlay : Form
{
    readonly bool _bottom;
    readonly System.Windows.Forms.Timer _hide = new() { Interval = 1500 };
    string _icon = "", _text = "";
    int _level = -1; // 0..100 draws a bar, -1 draws text only
    Rectangle _area;

    public Overlay(bool bottom)
    {
        _bottom = bottom;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(24, 24, 24);
        Opacity = 0.88;
        DoubleBuffered = true;
        _hide.Tick += (_, _) => { _hide.Stop(); Hide(); };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x20 | 0x80 | 0x08000000; // transparent for clicks, tool window, no activate
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2;
        DwmSetWindowAttribute(Handle, 33, ref round, 4); // rounded corners on Windows 11
    }

    public void ShowLevel(Form owner, Rectangle area, string icon, string text, int level)
    {
        (_icon, _text, _level) = (icon, text, level);
        Present(owner, area);
        _hide.Stop();
        _hide.Start();
    }

    public void ShowText(Form owner, Rectangle area, string text)
    {
        (_text, _level) = (text, -1);
        Present(owner, area);
    }

    void Present(Form owner, Rectangle area)
    {
        Place(owner, area);
        if (!Visible && owner.WindowState != FormWindowState.Minimized) Show(owner);
        Invalidate();
    }

    float _scale = 1;
    int S(float v) => (int)MathF.Round(v * _scale);
    Font TextFont() => new("Segoe UI", 15 * _scale, GraphicsUnit.Pixel);

    public void Place(Form owner, Rectangle area)
    {
        _area = area;
        _scale = owner.DeviceDpi / 96f;
        Size size;
        if (_level >= 0) size = new Size(S(320), S(52));
        else
        {
            using var f = TextFont();
            var t = TextRenderer.MeasureText(_text, f);
            size = new Size(t.Width + S(20), t.Height + S(14));
        }
        int x = _bottom ? area.X + (area.Width - size.Width) / 2 : area.X + S(12);
        int y = _bottom ? area.Bottom - size.Height - Math.Max(S(16), area.Height / 14) : area.Y + S(12);
        Bounds = new Rectangle(x, y, size.Width, size.Height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using var font = TextFont();
        if (_level < 0)
        {
            TextRenderer.DrawText(g, _text, font, ClientRectangle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        using var icons = new Font("Segoe MDL2 Assets", 20 * _scale, GraphicsUnit.Pixel);
        const TextFormatFlags mid = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        TextRenderer.DrawText(g, _icon, icons, new Rectangle(S(16), 0, S(28), Height), Color.White, mid);
        TextRenderer.DrawText(g, _text, font, new Rectangle(Width - S(72), 0, S(58), Height), Color.White, mid | TextFormatFlags.Right);

        g.SmoothingMode = SmoothingMode.AntiAlias;
        int x = S(56), w = Width - S(56) - S(82), y = Height / 2;
        using var back = new Pen(Color.FromArgb(80, 80, 80), S(6)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(back, x, y, x + w, y);
        if (_level > 0)
        {
            using var bar = new Pen(Color.FromArgb(76, 160, 255), S(6)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(bar, x, y, x + w * _level / 100f, y);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _hide.Dispose();
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
