using System.Buffers.Binary;
using System.Numerics;
using S8.Scripting;

namespace S8FamilyInfo;

internal readonly record struct Rect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool Intersects(Rect other) =>
        !IsEmpty && !other.IsEmpty &&
        X < other.Right && Right > other.X &&
        Y < other.Bottom && Bottom > other.Y;

    public Rect Inset(int amount) =>
        new(X + amount, Y + amount, Math.Max(0, Width - amount * 2), Math.Max(0, Height - amount * 2));
}

internal static class UiArt
{
    public const int ScreenWidth = 1920;
    public const int ScreenHeight = 1080;
    public const int G1THeaderSize = 56;
    private const int MaxG1TSize = 32 * 1024 * 1024 + 4096;

    // Validates a single-texture GT1G0600 buffer against GameCanvas.LoadImage constraints.
    public static bool IsValidSingleG1T(ReadOnlySpan<byte> data)
    {
        if (data.Length < G1THeaderSize || data.Length > MaxG1TSize)
            return false;
        if (!data[..8].SequenceEqual("GT1G0600"u8))
            return false;
        return BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) == (uint)data.Length
            && BinaryPrimitives.ReadUInt32LittleEndian(data[16..]) == 1;
    }

    // Builds an uncompressed 1-mip BGRA8888 single-texture GT1G0600 buffer.
    // Width and height must be powers of two in [2..1024].
    public static byte[] CreateG1T(int width, int height, Action<Span<byte>> fillBgra)
    {
        if (width is < 2 or > 1024 || height is < 2 or > 1024 ||
            !BitOperations.IsPow2(width) || !BitOperations.IsPow2(height))
            throw new ArgumentOutOfRangeException(nameof(width), "Texture dimensions must be powers of two in 2..1024.");

        int pixelBytes = width * height * 4;
        var buffer = new byte[G1THeaderSize + pixelBytes];

        "GT1G0600"u8.CopyTo(buffer.AsSpan(0, 8));
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8, 4), (uint)buffer.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12, 4), 32u); // headerSize
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16, 4), 1u);  // textureCount
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(20, 4), 10u); // platform (PC)
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(32, 4), 4u);  // offset table entry 0

        buffer[36] = 0x10; // 1 mip level
        buffer[37] = 0x01; // uncompressed BGRA8888
        buffer[38] = (byte)((BitOperations.Log2((uint)height) << 4) | BitOperations.Log2((uint)width));
        buffer[39] = 0x00;
        buffer[40] = 0x11;
        buffer[41] = 0x10;
        buffer[42] = 0x21;
        buffer[43] = 0x10;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(44, 4), 12u); // ext header size
        buffer[55] = 0x01;

        fillBgra(buffer.AsSpan(G1THeaderSize, pixelBytes));
        return buffer;
    }

    public static void SetPixel(Span<byte> bgra, int width, int x, int y, byte r, byte g, byte b, byte a)
    {
        int i = (y * width + x) * 4;
        bgra[i] = b;
        bgra[i + 1] = g;
        bgra[i + 2] = r;
        bgra[i + 3] = a;
    }

    public static byte[] Solid(byte r, byte g, byte b, byte a = 255)
    {
        return CreateG1T(16, 16, px =>
        {
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                    SetPixel(px, 16, x, y, r, g, b, a);
        });
    }

    public static byte[] VerticalGradient(byte r0, byte g0, byte b0, byte a0,
        byte r1, byte g1, byte b1, byte a1)
    {
        return CreateG1T(16, 64, px =>
        {
            for (int y = 0; y < 64; y++)
            {
                float t = y / 63f;
                byte r = (byte)Math.Round(r0 + (r1 - r0) * t);
                byte g = (byte)Math.Round(g0 + (g1 - g0) * t);
                byte b = (byte)Math.Round(b0 + (b1 - b0) * t);
                byte a = (byte)Math.Round(a0 + (a1 - a0) * t);
                for (int x = 0; x < 16; x++)
                    SetPixel(px, 16, x, y, r, g, b, a);
            }
        });
    }

    // Deep navy header bar with antique gold top and bottom trim lines.
    public static byte[] HeaderBand()
    {
        return CreateG1T(16, 64, px =>
        {
            for (int y = 0; y < 64; y++)
            {
                byte r, g, b, a;
                if (y < 2 || y >= 62)
                {
                    r = 0xCF; g = 0xA9; b = 0x5E; a = 255;
                }
                else if (y == 2 || y == 61)
                {
                    r = 0x6E; g = 0x58; b = 0x2E; a = 250;
                }
                else
                {
                    float t = (y - 3) / 57f;
                    r = (byte)Math.Round(0x21 + (0x12 - 0x21) * t);
                    g = (byte)Math.Round(0x36 + (0x1E - 0x36) * t);
                    b = (byte)Math.Round(0x5A + (0x36 - 0x5A) * t);
                    a = 248;
                }
                for (int x = 0; x < 16; x++)
                    SetPixel(px, 16, x, y, r, g, b, a);
            }
        });
    }

    // Framed status badge texture (64x32) with subtle shading and border trim.
    public static byte[] Pill(byte r, byte g, byte b, byte borderR, byte borderG, byte borderB)
    {
        return CreateG1T(64, 32, px =>
        {
            for (int y = 0; y < 32; y++)
            {
                float shade = 1.12f - 0.24f * (y / 31f);
                for (int x = 0; x < 64; x++)
                {
                    bool corner = (x == 0 || x == 63) && (y == 0 || y == 31);
                    if (corner)
                    {
                        SetPixel(px, 64, x, y, 0, 0, 0, 0);
                        continue;
                    }
                    bool border = x <= 1 || x >= 62 || y <= 1 || y >= 30;
                    if (border)
                    {
                        SetPixel(px, 64, x, y, borderR, borderG, borderB, 255);
                    }
                    else
                    {
                        byte pr = (byte)Math.Clamp((int)(r * shade), 0, 255);
                        byte pg = (byte)Math.Clamp((int)(g * shade), 0, 255);
                        byte pb = (byte)Math.Clamp((int)(b * shade), 0, 255);
                        SetPixel(px, 64, x, y, pr, pg, pb, 245);
                    }
                }
            }
        });
    }

    // Clean-room placeholder portrait (128x128) with antique gold double border and subtle bust silhouette.
    public static byte[] FallbackPortrait()
    {
        const int size = 128;
        return CreateG1T(size, size, px =>
        {
            for (int y = 0; y < size; y++)
            {
                float vt = y / (float)(size - 1);
                byte bgR = (byte)Math.Round(0x23 + (0x12 - 0x23) * vt);
                byte bgG = (byte)Math.Round(0x2D + (0x18 - 0x2D) * vt);
                byte bgB = (byte)Math.Round(0x41 + (0x25 - 0x41) * vt);

                for (int x = 0; x < size; x++)
                {
                    bool outerGold = x < 2 || x >= size - 2 || y < 2 || y >= size - 2;
                    bool innerLine = (x == 5 || x == size - 6) && y >= 5 && y < size - 5
                        || (y == 5 || y == size - 6) && x >= 5 && x < size - 5;

                    if (outerGold)
                    {
                        SetPixel(px, size, x, y, 0xB8, 0x93, 0x4E, 255);
                        continue;
                    }
                    if (innerLine)
                    {
                        SetPixel(px, size, x, y, 0x5B, 0x4B, 0x2C, 255);
                        continue;
                    }

                    // Subtle centered silhouette (head circle + shoulder ellipse)
                    float dx = x - 63.5f;
                    float headDy = y - 47f;
                    bool head = dx * dx + headDy * headDy <= 19f * 19f;

                    float shDy = (y - 108f) / 36f;
                    float shDx = dx / 42f;
                    bool shoulders = y >= 72 && y < size - 7 && (shDx * shDx + shDy * shDy <= 1.0f);

                    if (head || shoulders)
                    {
                        byte sr = (byte)Math.Min(255, bgR + 22);
                        byte sg = (byte)Math.Min(255, bgG + 24);
                        byte sb = (byte)Math.Min(255, bgB + 28);
                        SetPixel(px, size, x, y, sr, sg, sb, 255);
                    }
                    else
                    {
                        SetPixel(px, size, x, y, bgR, bgG, bgB, 255);
                    }
                }
            }
        });
    }

    // Exact 2D rectangle subtraction: splits `area` into non-overlapping sub-rects that avoid all `holes`.
    public static List<Rect> SubtractRects(Rect area, IReadOnlyList<Rect> holes)
    {
        var pieces = new List<Rect>();
        Rect clamped = ClampToScreen(area);
        if (clamped.IsEmpty)
            return pieces;

        pieces.Add(clamped);
        for (int h = 0; h < holes.Count; h++)
        {
            Rect hole = ClampToScreen(holes[h]);
            if (hole.IsEmpty)
                continue;

            var next = new List<Rect>(pieces.Count + 3);
            for (int p = 0; p < pieces.Count; p++)
            {
                Rect r = pieces[p];
                if (!r.Intersects(hole))
                {
                    next.Add(r);
                    continue;
                }

                // Top slice
                if (hole.Y > r.Y)
                    next.Add(new Rect(r.X, r.Y, r.Width, hole.Y - r.Y));
                // Bottom slice
                if (hole.Bottom < r.Bottom)
                    next.Add(new Rect(r.X, hole.Bottom, r.Width, r.Bottom - hole.Bottom));

                int midTop = Math.Max(r.Y, hole.Y);
                int midBottom = Math.Min(r.Bottom, hole.Bottom);
                int midHeight = midBottom - midTop;
                if (midHeight > 0)
                {
                    // Left slice
                    if (hole.X > r.X)
                        next.Add(new Rect(r.X, midTop, hole.X - r.X, midHeight));
                    // Right slice
                    if (hole.Right < r.Right)
                        next.Add(new Rect(hole.Right, midTop, r.Right - hole.Right, midHeight));
                }
            }

            pieces = next;
            if (pieces.Count == 0)
                break;
        }

        return pieces;
    }

    public static Rect ClampToScreen(Rect r)
    {
        int x0 = Math.Clamp(r.X, 0, ScreenWidth);
        int y0 = Math.Clamp(r.Y, 0, ScreenHeight);
        int x1 = Math.Clamp(r.Right, 0, ScreenWidth);
        int y1 = Math.Clamp(r.Bottom, 0, ScreenHeight);
        return new Rect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    // Draws a 4-edge rectangular border strictly along the perimeter of `r` and returns the 4 node handles.
    public static int[] AddBoxBorder(GameCanvas canvas, int lineTex, Rect r, int thickness, int page)
    {
        int t = Math.Max(1, thickness);
        Rect clamped = ClampToScreen(r);
        if (clamped.Width < t * 2 || clamped.Height < t * 2)
            return [];

        int innerH = Math.Max(1, clamped.Height - t * 2);
        return
        [
            canvas.Image(lineTex, clamped.X, clamped.Y, clamped.Width, t, page),
            canvas.Image(lineTex, clamped.X, clamped.Bottom - t, clamped.Width, t, page),
            canvas.Image(lineTex, clamped.X, clamped.Y + t, t, innerH, page),
            canvas.Image(lineTex, clamped.Right - t, clamped.Y + t, t, innerH, page),
        ];
    }

    // Draws a filled rect with holes punched out so underlying Layer 6 native buttons remain uncovered.
    public static void AddCutoutFill(GameCanvas canvas, int tex, Rect area, IReadOnlyList<Rect> holes, int page)
    {
        foreach (var piece in SubtractRects(area, holes))
        {
            if (piece.Width > 0 && piece.Height > 0)
                canvas.Image(tex, piece.X, piece.Y, piece.Width, piece.Height, page);
        }
    }
}
