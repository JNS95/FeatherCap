using System.Runtime.InteropServices;

namespace FeatherCap;

/// <summary>Decodes MJPEG frames to BGRX with the Windows Imaging Component.</summary>
sealed unsafe class JpegDecoder : IDisposable
{
    IntPtr _factory;
    readonly byte[] _pixels;
    readonly int _w, _h;
    byte[] _patched = [];

    static void* Fn(IntPtr o, int slot) => (*(void***)o)[slot];
    static void Release(IntPtr p) { if (p != 0) Marshal.Release(p); }

    public JpegDecoder(int w, int h)
    {
        (_w, _h) = (w, h);
        _pixels = new byte[w * h * 4];
        var clsid = new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a");
        var iid = new Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
        DS.Check(CoCreateInstance(ref clsid, 0, 1, ref iid, out _factory), "JPEG-Decoder");
    }

    /// <summary>Null when the frame is damaged; the caller then skips it.</summary>
    public byte[]? Decode(byte* data, int len)
    {
        if (len < 4 || data[0] != 0xFF || data[1] != 0xD8) return null;
        if (!HasHuffman(data, len))
        {
            // USB devices usually leave out the standard Huffman tables.
            if (_patched.Length < len + Huffman.Length) _patched = new byte[len + Huffman.Length + 65536];
            _patched[0] = 0xFF; _patched[1] = 0xD8;
            Huffman.CopyTo(_patched, 2);
            Marshal.Copy((IntPtr)(data + 2), _patched, 2 + Huffman.Length, len - 2);
            fixed (byte* p = _patched) return DecodeCore(p, len + Huffman.Length);
        }
        return DecodeCore(data, len);
    }

    byte[]? DecodeCore(byte* data, int len)
    {
        IntPtr stream = 0, decoder = 0, frame = 0, conv = 0;
        try
        {
            if (((delegate* unmanaged<IntPtr, IntPtr*, int>)Fn(_factory, 14))(_factory, &stream) < 0) return null;
            if (((delegate* unmanaged<IntPtr, byte*, int, int>)Fn(stream, 16))(stream, data, len) < 0) return null;
            if (((delegate* unmanaged<IntPtr, IntPtr, void*, int, IntPtr*, int>)Fn(_factory, 4))(_factory, stream, null, 0, &decoder) < 0) return null;
            if (((delegate* unmanaged<IntPtr, int, IntPtr*, int>)Fn(decoder, 13))(decoder, 0, &frame) < 0) return null;
            int w, h;
            if (((delegate* unmanaged<IntPtr, int*, int*, int>)Fn(frame, 3))(frame, &w, &h) < 0 || w != _w || h != _h) return null;
            if (((delegate* unmanaged<IntPtr, IntPtr*, int>)Fn(_factory, 10))(_factory, &conv) < 0) return null;
            var bgr = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90e");
            if (((delegate* unmanaged<IntPtr, IntPtr, Guid*, int, IntPtr, double, int, int>)Fn(conv, 8))(conv, frame, &bgr, 0, 0, 0, 0) < 0) return null;
            fixed (byte* p = _pixels)
                return ((delegate* unmanaged<IntPtr, void*, int, int, byte*, int>)Fn(conv, 7))(conv, null, _w * 4, _pixels.Length, p) < 0 ? null : _pixels;
        }
        finally { Release(conv); Release(frame); Release(decoder); Release(stream); }
    }

    static bool HasHuffman(byte* d, int len)
    {
        for (int i = 2; i + 4 <= len && d[i] == 0xFF;)
        {
            if (d[i + 1] == 0xC4) return true;
            if (d[i + 1] == 0xDA) return false;
            i += 2 + (d[i + 2] << 8 | d[i + 3]);
        }
        return true; // unusual layout, leave untouched
    }

    // Standard tables from the JPEG specification, annex K.3.
    static readonly byte[] Huffman = Convert.FromHexString(
        "FFC401A2" +
        "0000010501010101010100000000000000000102030405060708090A0B" +
        "100002010303020403050504040000017D" +
        "01020300041105122131410613516107227114328191A1082342B1C11552D1F02433627282090A161718191A25262728292A3435363738393A" +
        "434445464748494A535455565758595A636465666768696A737475767778797A838485868788898A92939495969798999A" +
        "A2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7C8C9CAD2D3D4D5D6D7D8D9DAE1E2E3E4E5E6E7E8E9EAF1F2F3F4F5F6F7F8F9FA" +
        "0100030101010101010101010000000000000102030405060708090A0B" +
        "1100020102040403040705040400010277" +
        "000102031104052131061241510761711322328108144291A1B1C109233352F0156272D10A162434E125F11718191A262728292A35363738393A" +
        "434445464748494A535455565758595A636465666768696A737475767778797A82838485868788898A92939495969798999A" +
        "A2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7C8C9CAD2D3D4D5D6D7D8D9DAE2E3E4E5E6E7E8E9EAF2F3F4F5F6F7F8F9FA");

    public void Dispose() { Release(_factory); _factory = 0; }

    [DllImport("ole32.dll")]
    static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, int ctx, ref Guid iid, out IntPtr o);
}
