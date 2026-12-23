using System.Runtime.InteropServices;
using System.Text;

namespace FeatherCap;

/// <summary>
/// Draws YUY2 frames with Direct3D 11: upload, convert to RGB at native size, scale to the window.
/// Uses raw vtable calls to stay free of dependencies. Render() is called on one thread only.
/// </summary>
sealed unsafe class D3DRenderer : IDisposable
{
    const string Hlsl = """
        Texture2D<float4> src : register(t0);
        SamplerState smp : register(s0);
        struct V { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
        V vs(uint id : SV_VertexID) {
            V o; o.uv = float2((id << 1) & 2, id & 2);
            o.pos = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1);
            return o;
        }
        // Limited range YCbCr to RGB; BT.709 for HD, BT.601 below.
        float4 rgb(float y, float2 c) {
            y = (y * 255 - 16) / 219; c = (c * 255 - 128) / 224;
        #if HEIGHT >= 720
            return float4(saturate(float3(y + 1.5748 * c.y, y - 0.1873 * c.x - 0.4681 * c.y, y + 1.8556 * c.x)), 1);
        #else
            return float4(saturate(float3(y + 1.402 * c.y, y - 0.3441 * c.x - 0.7141 * c.y, y + 1.772 * c.x)), 1);
        #endif
        }
        // Packed 4:2:2, one texel holds two pixels: Y0 U Y1 V (or U Y0 V Y1).
        float4 packed422(int2 p, bool uyvy) {
            float4 a = src.Load(int3(p.x >> 1, p.y, 0)), b = src.Load(int3(min((p.x >> 1) + 1, WIDTH / 2 - 1), p.y, 0));
            if (uyvy) { a = a.yxwz; b = b.yxwz; }
            return (p.x & 1) ? rgb(a.z, (a.yw + b.yw) * 0.5) : rgb(a.x, a.yw);
        }
        // Planar 4:2:0, the raw buffer is one 8 bit texture of WIDTH x HEIGHT * 3/2.
        float at(int i) { return src.Load(int3(i % WIDTH, i / WIDTH, 0)).x; }
        float2 chroma(int2 c) {
            c = clamp(c, 0, int2(WIDTH / 2 - 1, HEIGHT / 2 - 1));
        #if LAYOUT == 2
            int i = WIDTH * (HEIGHT + c.y) + c.x * 2;
            return float2(at(i), at(i + 1));
        #else
            int i = WIDTH * HEIGHT + c.y * (WIDTH / 2) + c.x, n = WIDTH * HEIGHT / 4;
            return LAYOUT == 3 ? float2(at(i + n), at(i)) : float2(at(i), at(i + n));
        #endif
        }
        float4 planar420(int2 p) {
            float2 f = float2((p.x & 1) * 0.5, (p.y & 1) ? 0.25 : 0.75); // chroma sits left, between two rows
            int2 c = int2(p.x >> 1, (p.y & 1) ? p.y >> 1 : (p.y >> 1) - 1);
            float2 top = lerp(chroma(c), chroma(c + int2(1, 0)), f.x), bot = lerp(chroma(c + int2(0, 1)), chroma(c + int2(1, 1)), f.x);
            return rgb(src.Load(int3(p, 0)).x, lerp(top, bot, f.y));
        }
        float4 convert(V i) : SV_Target {
            int2 p = int2(i.pos.xy);
            if (FLIP) p.y = HEIGHT - 1 - p.y;
        #if LAYOUT <= 1
            return packed422(p, LAYOUT == 1);
        #elif LAYOUT <= 4
            return planar420(p);
        #else
            return float4(src.Load(int3(p, 0)).rgb, 1);
        #endif
        }
        float4 scale(V i) : SV_Target { return src.Sample(smp, i.uv); }
        """;

    readonly int _w, _h, _rows, _stride;
    readonly string _defines;
    IntPtr _dev, _ctx, _swap, _upload, _uploadSrv, _rgb, _rgbSrv, _rgbRtv, _backRtv, _vs, _psConvert, _psScale, _sampler;
    int _bw, _bh;
    long _size; // packed client size, written by the UI thread

    [StructLayout(LayoutKind.Sequential)]
    struct TexDesc { public int W, H, Mips, Array, Format, SampleCount, SampleQuality, Usage, Bind, Cpu, Misc; }
    [StructLayout(LayoutKind.Sequential)]
    struct SwapDesc { public int W, H, Format, Stereo, SampleCount, SampleQuality, Usage, Buffers, Scaling, SwapEffect, Alpha, Flags; }
    [StructLayout(LayoutKind.Sequential)]
    struct SamplerDesc { public int Filter, U, V, W; public float Bias; public int Aniso, Cmp; public float B0, B1, B2, B3, MinLod, MaxLod; }
    [StructLayout(LayoutKind.Sequential)]
    struct Mapped { public IntPtr Data; public int RowPitch, DepthPitch; }
    [StructLayout(LayoutKind.Sequential)]
    struct Viewport { public float X, Y, W, H, MinZ, MaxZ; }

    static void* Fn(IntPtr o, int slot) => (*(void***)o)[slot];

    public D3DRenderer(IntPtr hwnd, PixelLayout layout, int width, int height, bool flip, int clientW, int clientH)
    {
        _w = width; _h = height;
        // Decoded MJPEG arrives as BGRX. DXGI formats: 28 = RGBA8, 61 = R8, 87 = BGRA8.
        bool rgb = layout is PixelLayout.Bgra or PixelLayout.Mjpeg, planar = layout is PixelLayout.Nv12 or PixelLayout.Yv12 or PixelLayout.I420;
        var (texW, format) = rgb ? (_w, 87) : planar ? (_w, 61) : (_w / 2, 28);
        _rows = planar ? _h * 3 / 2 : _h;
        _stride = rgb ? _w * 4 : planar ? _w : _w * 2;
        _defines = $"#define WIDTH {_w}\n#define HEIGHT {_h}\n#define LAYOUT {(rgb ? 5 : (int)layout)}\n#define FLIP {(flip ? 1 : 0)}\n";
        Resize(clientW, clientH);
        try
        {
            IntPtr dev, ctx;
            DS.Check(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, &dev, null, &ctx), "Direct3D 11"); // 0x20 = BGRA support
            _dev = dev; _ctx = ctx;
            CreateSwapChain(hwnd);

            _upload = Texture(texW, _rows, format, usage: 2, bind: 8, cpu: 0x10000); // dynamic
            _uploadSrv = View(7, _upload);
            _rgb = Texture(_w, _h, 28, usage: 0, bind: 8 | 0x20, cpu: 0);
            _rgbSrv = View(7, _rgb);
            _rgbRtv = View(9, _rgb);
            _vs = Shader("vs", "vs_4_0", 12);
            _psConvert = Shader("convert", "ps_4_0", 15);
            _psScale = Shader("scale", "ps_4_0", 15);
            var sd = new SamplerDesc { Filter = 0x15, U = 3, V = 3, W = 3, Aniso = 1, Cmp = 1, MaxLod = float.MaxValue }; // linear, clamp
            IntPtr s;
            DS.Check(((delegate* unmanaged<IntPtr, SamplerDesc*, IntPtr*, int>)Fn(_dev, 23))(_dev, &sd, &s), "Sampler");
            _sampler = s;
        }
        catch { Dispose(); throw; }
    }

    void CreateSwapChain(IntPtr hwnd)
    {
        IntPtr dxgi = 0, adapter = 0, factory = 0;
        try
        {
            var iid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            DS.Check(Marshal.QueryInterface(_dev, in iid, out dxgi), "DXGI-Gerät");
            DS.Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Fn(dxgi, 7))(dxgi, &adapter), "Grafikkarte");
            iid = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
            DS.Check(((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)Fn(adapter, 6))(adapter, &iid, &factory), "DXGI-Factory");
            var (w, h) = Size;
            _bw = Math.Max(1, w); _bh = Math.Max(1, h);
            // BGRA8, flip-discard: the newest frame wins. With only 2 buffers Present blocks on vsync in fullscreen.
            var d = new SwapDesc { W = _bw, H = _bh, Format = 87, SampleCount = 1, Usage = 0x20, Buffers = 3, SwapEffect = 4 };
            IntPtr sc;
            DS.Check(((delegate* unmanaged<IntPtr, IntPtr, IntPtr, SwapDesc*, void*, void*, IntPtr*, int>)Fn(factory, 15))(factory, _dev, hwnd, &d, null, null, &sc), "Swapchain");
            _swap = sc;
            ((delegate* unmanaged<IntPtr, IntPtr, int, int>)Fn(factory, 8))(factory, hwnd, 3); // DXGI must not touch the window
            CreateBackRtv();
        }
        finally
        {
            Release(ref factory); Release(ref adapter); Release(ref dxgi);
        }
    }

    void CreateBackRtv()
    {
        var iid = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        IntPtr tex;
        DS.Check(((delegate* unmanaged<IntPtr, int, Guid*, IntPtr*, int>)Fn(_swap, 9))(_swap, 0, &iid, &tex), "Backbuffer");
        try { _backRtv = View(9, tex); } finally { Release(ref tex); }
    }

    IntPtr Texture(int w, int h, int format, int usage, int bind, int cpu)
    {
        var d = new TexDesc { W = w, H = h, Mips = 1, Array = 1, Format = format, SampleCount = 1, Usage = usage, Bind = bind, Cpu = cpu };
        IntPtr t;
        DS.Check(((delegate* unmanaged<IntPtr, TexDesc*, void*, IntPtr*, int>)Fn(_dev, 5))(_dev, &d, null, &t), "Textur");
        return t;
    }

    IntPtr View(int slot, IntPtr res) // 7 = shader resource view, 9 = render target view
    {
        IntPtr v;
        DS.Check(((delegate* unmanaged<IntPtr, IntPtr, void*, IntPtr*, int>)Fn(_dev, slot))(_dev, res, null, &v), "Texturansicht");
        return v;
    }

    IntPtr Shader(string entry, string target, int slot)
    {
        var src = Encoding.ASCII.GetBytes(_defines + Hlsl);
        int hr = D3DCompile(src, src.Length, null, 0, 0, entry, target, 0x8000, 0, out var blob, out var err);
        if (hr < 0)
        {
            var msg = err != 0 ? Marshal.PtrToStringAnsi(((delegate* unmanaged<IntPtr, IntPtr>)Fn(err, 3))(err)) : "";
            Release(ref err);
            throw new COMException($"Shader {entry}: {msg}", hr);
        }
        Release(ref err);
        try
        {
            var code = ((delegate* unmanaged<IntPtr, IntPtr>)Fn(blob, 3))(blob);
            var len = ((delegate* unmanaged<IntPtr, nint>)Fn(blob, 4))(blob);
            IntPtr sh;
            DS.Check(((delegate* unmanaged<IntPtr, IntPtr, nint, IntPtr, IntPtr*, int>)Fn(_dev, slot))(_dev, code, len, 0, &sh), "Shader");
            return sh;
        }
        finally { Release(ref blob); }
    }

    (int w, int h) Size { get { long s = Interlocked.Read(ref _size); return ((int)(s >> 32), (int)s); } }

    public void Resize(int w, int h) => Interlocked.Exchange(ref _size, ((long)w << 32) | (uint)h);

    /// <summary>Size in bytes of one frame as passed to Render.</summary>
    public int FrameBytes => _stride * _rows;

    public void Render(IntPtr pixels)
    {
        var (w, h) = Size;
        if (w <= 0 || h <= 0) return; // minimized
        if (w != _bw || h != _bh)
        {
            Targets(0);
            Release(ref _backRtv);
            DS.Check(((delegate* unmanaged<IntPtr, int, int, int, int, int, int>)Fn(_swap, 13))(_swap, 0, w, h, 0, 0), "Fenstergröße");
            _bw = w; _bh = h;
            CreateBackRtv();
        }

        Mapped m;
        DS.Check(((delegate* unmanaged<IntPtr, IntPtr, int, int, int, Mapped*, int>)Fn(_ctx, 14))(_ctx, _upload, 0, 4, 0, &m), "Bild hochladen");
        if (m.RowPitch == _stride) Buffer.MemoryCopy((void*)pixels, (void*)m.Data, FrameBytes, FrameBytes);
        else for (int y = 0; y < _rows; y++) Buffer.MemoryCopy((byte*)pixels + (long)y * _stride, (byte*)m.Data + (long)y * m.RowPitch, _stride, _stride);
        ((delegate* unmanaged<IntPtr, IntPtr, int, void>)Fn(_ctx, 15))(_ctx, _upload, 0);

        ((delegate* unmanaged<IntPtr, int, void>)Fn(_ctx, 24))(_ctx, 4); // triangle list
        ((delegate* unmanaged<IntPtr, IntPtr, void*, int, void>)Fn(_ctx, 11))(_ctx, _vs, null, 0);
        var smp = _sampler;
        ((delegate* unmanaged<IntPtr, int, int, IntPtr*, void>)Fn(_ctx, 10))(_ctx, 0, 1, &smp);

        Pass(_rgbRtv, _uploadSrv, _psConvert, new Viewport { W = _w, H = _h, MaxZ = 1 });

        var black = stackalloc float[4] { 0, 0, 0, 1 };
        ((delegate* unmanaged<IntPtr, IntPtr, float*, void>)Fn(_ctx, 50))(_ctx, _backRtv, black);
        float k = Math.Min((float)w / _w, (float)h / _h);
        float vw = MathF.Round(_w * k), vh = MathF.Round(_h * k);
        Pass(_backRtv, _rgbSrv, _psScale, new Viewport { X = MathF.Floor((w - vw) / 2), Y = MathF.Floor((h - vh) / 2), W = vw, H = vh, MaxZ = 1 });

        DS.Check(((delegate* unmanaged<IntPtr, int, int, int>)Fn(_swap, 8))(_swap, 0, 0), "Bild anzeigen");
    }

    void Pass(IntPtr target, IntPtr source, IntPtr shader, Viewport vp)
    {
        var none = IntPtr.Zero;
        ((delegate* unmanaged<IntPtr, int, int, IntPtr*, void>)Fn(_ctx, 8))(_ctx, 0, 1, &none);
        Targets(target);
        ((delegate* unmanaged<IntPtr, int, int, IntPtr*, void>)Fn(_ctx, 8))(_ctx, 0, 1, &source);
        ((delegate* unmanaged<IntPtr, IntPtr, void*, int, void>)Fn(_ctx, 9))(_ctx, shader, null, 0);
        ((delegate* unmanaged<IntPtr, int, Viewport*, void>)Fn(_ctx, 44))(_ctx, 1, &vp);
        ((delegate* unmanaged<IntPtr, int, int, void>)Fn(_ctx, 13))(_ctx, 3, 0);
    }

    void Targets(IntPtr rtv) =>
        ((delegate* unmanaged<IntPtr, int, IntPtr*, IntPtr, void>)Fn(_ctx, 33))(_ctx, rtv == 0 ? 0 : 1, &rtv, 0);

    static void Release(ref IntPtr p)
    {
        if (p != 0) Marshal.Release(p);
        p = 0;
    }

    public void Dispose()
    {
        if (_ctx != 0) ((delegate* unmanaged<IntPtr, void>)Fn(_ctx, 110))(_ctx); // ClearState
        Release(ref _backRtv); Release(ref _sampler); Release(ref _psScale); Release(ref _psConvert); Release(ref _vs);
        Release(ref _rgbRtv); Release(ref _rgbSrv); Release(ref _rgb); Release(ref _uploadSrv); Release(ref _upload);
        Release(ref _swap);
        // The window accepts a new swapchain only once the old one is really gone.
        if (_ctx != 0) ((delegate* unmanaged<IntPtr, void>)Fn(_ctx, 111))(_ctx); // Flush
        Release(ref _ctx); Release(ref _dev);
    }

    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr sw, int flags, IntPtr levels, int nLevels, int sdk, IntPtr* dev, int* level, IntPtr* ctx);

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    static extern int D3DCompile(byte[] src, nint len, string? name, IntPtr defines, IntPtr include, string entry, string target, int f1, int f2, out IntPtr code, out IntPtr err);
}
