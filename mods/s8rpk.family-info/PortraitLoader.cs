using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using S8.Scripting;

namespace S8FamilyInfo;

// Independent portrait loader & cache using only public S8.Scripting APIs and standard .NET libraries.
// Handles standard game portraits (CharaCenter / CharaUniqueOtomo) and user ADD_FACE slots (>= 7000).
internal sealed class PortraitLoader
{
    private const int CustomFaceStart = 7000;
    private const int MaxCachedPortraits = 160;
    private const int MaxZpSize = 16 * 1024 * 1024;
    private const int ZpHeaderSize = 2048;
    private const int ZpAlignment = 128;

    private string? indexedGameDir;
    private Dictionary<ushort, uint>? faceHashes;
    private readonly Dictionary<ushort, byte[]> g1tCache = [];

    public void Clear()
    {
        g1tCache.Clear();
        faceHashes = null;
        indexedGameDir = null;
    }

    // Returns a validated single-texture GT1G0600 buffer (cropped to 128x128 BGRA8888 when source is
    // 512x512 BC1/BC3), or an empty array if missing/unreadable.
    public byte[] LoadPortrait(string gameDirectory, ushort faceId, GameWorld? world = null, ushort officerId = 0)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
            return [];

        if (!string.Equals(indexedGameDir, gameDirectory, StringComparison.OrdinalIgnoreCase))
        {
            Clear();
            indexedGameDir = gameDirectory;
        }

        ushort face = ResolveFaceId(faceId, world, officerId);
        if (face == 0 || face == 0xFFFF)
            return [];

        if (g1tCache.TryGetValue(face, out var cached))
            return cached;

        byte[] result = [];
        try
        {
            byte[] raw = face >= CustomFaceStart
                ? ReadCustomPortrait(face - CustomFaceStart)
                : ReadStandardPortrait(gameDirectory, face);

            if (raw.Length > 0)
            {
                if (TryCropBcPortraitTo128(raw, out byte[] cropped))
                    result = cropped;
                else if (UiArt.IsValidSingleG1T(raw))
                    result = raw;
            }
        }
        catch
        {
            result = [];
        }

        if (g1tCache.Count >= MaxCachedPortraits)
            g1tCache.Clear();

        g1tCache[face] = result;
        return result;
    }

    // Decodes a loaded portrait G1T into raw 128x128 BGRA8888 pixel bytes (65,536 bytes),
    // or returns an empty array if missing/unreadable/unsupported format.
    internal byte[] LoadPortraitBgra128(string gameDirectory, ushort faceId, GameWorld? world = null, ushort officerId = 0)
    {
        byte[] g1t = LoadPortrait(gameDirectory, faceId, world, officerId);
        if (g1t.Length == 0)
            return [];

        return TryDecodeG1tTo128Bgra(g1t, out byte[] bgra) ? bgra : [];
    }

    private static bool TryDecodeG1tTo128Bgra(ReadOnlySpan<byte> g1t, out byte[] bgra128)
    {
        bgra128 = [];
        if (!UiArt.IsValidSingleG1T(g1t))
            return false;

        int tableOffset = BinaryPrimitives.ReadInt32LittleEndian(g1t[12..]);
        if (tableOffset < 24 || tableOffset + 4 > g1t.Length)
            return false;

        int relEntry = BinaryPrimitives.ReadInt32LittleEndian(g1t[tableOffset..]);
        int entry = tableOffset + relEntry;
        if (entry < 0 || entry + 8 > g1t.Length)
            return false;

        byte format = g1t[entry + 1];
        byte dimByte = g1t[entry + 2];
        int srcW = 1 << (dimByte & 0x0F);
        int srcH = 1 << ((dimByte >> 4) & 0x0F);
        if (srcW is < 4 or > 1024 || srcH is < 4 or > 1024)
            return false;

        int pixelStart;
        if ((g1t[entry + 7] & 0x10) != 0)
        {
            if (entry + 12 > g1t.Length)
                return false;
            int extSize = BinaryPrimitives.ReadInt32LittleEndian(g1t[(entry + 8)..]);
            if (extSize is < 4 or > 128)
                return false;
            pixelStart = entry + 8 + extSize;
        }
        else
        {
            pixelStart = entry + 8;
        }

        const int dstSize = 128;

        if (format == 0x01) // uncompressed BGRA8888
        {
            int required = srcW * srcH * 4;
            if (pixelStart < 0 || pixelStart + required > g1t.Length)
                return false;

            ReadOnlySpan<byte> src = g1t.Slice(pixelStart, required);
            if (srcW == dstSize && srcH == dstSize)
            {
                bgra128 = src.ToArray();
                return true;
            }

            byte[] outBuf = new byte[dstSize * dstSize * 4];
            for (int dy = 0; dy < dstSize; dy++)
            {
                int sy0 = dy * srcH / dstSize;
                int sy1 = Math.Max(sy0 + 1, (dy + 1) * srcH / dstSize);
                if (sy1 > srcH) sy1 = srcH;
                for (int dx = 0; dx < dstSize; dx++)
                {
                    int sx0 = dx * srcW / dstSize;
                    int sx1 = Math.Max(sx0 + 1, (dx + 1) * srcW / dstSize);
                    if (sx1 > srcW) sx1 = srcW;

                    int sumB = 0, sumG = 0, sumR = 0, sumA = 0, count = 0;
                    for (int sy = sy0; sy < sy1; sy++)
                    {
                        int row = sy * srcW * 4;
                        for (int sx = sx0; sx < sx1; sx++)
                        {
                            int si = row + sx * 4;
                            sumB += src[si];
                            sumG += src[si + 1];
                            sumR += src[si + 2];
                            sumA += src[si + 3];
                            count++;
                        }
                    }

                    int di = (dy * dstSize + dx) * 4;
                    outBuf[di] = (byte)(sumB / count);
                    outBuf[di + 1] = (byte)(sumG / count);
                    outBuf[di + 2] = (byte)(sumR / count);
                    outBuf[di + 3] = (byte)(sumA / count);
                }
            }

            bgra128 = outBuf;
            return true;
        }

        if (format is 0x06 or 0x5B) // BC1 or BC3
        {
            bool isBc3 = format == 0x5B;
            int blockBytes = isBc3 ? 16 : 8;
            int blocksPerRow = srcW / 4;
            int blocksPerCol = srcH / 4;
            int required = blocksPerRow * blocksPerCol * blockBytes;
            if (pixelStart < 0 || pixelStart + required > g1t.Length)
                return false;

            const byte backR = 0x18, backG = 0x1F, backB = 0x2C;
            ReadOnlySpan<byte> blocks = g1t.Slice(pixelStart, required);
            byte[] outBuf = new byte[dstSize * dstSize * 4];
            Span<int> rgba = stackalloc int[4];

            for (int dy = 0; dy < dstSize; dy++)
            {
                int sy = Math.Clamp(dy * srcH / dstSize, 0, srcH - 1);
                int blockRowOffset = (sy >> 2) * blocksPerRow;
                int inBlockY = sy & 3;
                for (int dx = 0; dx < dstSize; dx++)
                {
                    int sx = Math.Clamp(dx * srcW / dstSize, 0, srcW - 1);
                    int blockIdx = blockRowOffset + (sx >> 2);
                    int texelIdx = (inBlockY << 2) | (sx & 3);
                    DecodeBcTexel(blocks.Slice(blockIdx * blockBytes, blockBytes), isBc3, texelIdx, rgba);
                    int a = rgba[3];
                    int invA = 255 - a;
                    byte outR = (byte)((rgba[0] * a + backR * invA) / 255);
                    byte outG = (byte)((rgba[1] * a + backG * invA) / 255);
                    byte outB = (byte)((rgba[2] * a + backB * invA) / 255);
                    UiArt.SetPixel(outBuf, dstSize, dx, dy, outR, outG, outB, 255);
                }
            }

            bgra128 = outBuf;
            return true;
        }

        return false;
    }

    private static ushort ResolveFaceId(ushort faceId, GameWorld? world, ushort officerId)
    {
        if (faceId != 0 && faceId != 0xFFFF)
            return faceId;

        if (world is null || officerId == 0)
            return 0;

        try
        {
            var officer = world.TryGetOfficer(officerId)?.GetComponent<OfficerComponent>();
            if (officer is { IsBound: true })
                return MemoryAccess.Read<ushort>(officer.Memory.Offset(0x2E));
        }
        catch
        {
            // Missing or unbound officer record; caller falls back to placeholder portrait.
        }

        return 0;
    }

    private byte[] ReadStandardPortrait(string gameDirectory, ushort face)
    {
        EnsureIndexLoaded(gameDirectory);
        if (faceHashes is null || !faceHashes.TryGetValue(face, out uint hash) || hash == 0)
            return [];

        return UiArchive.ReadTexture(gameDirectory, hash);
    }

    private void EnsureIndexLoaded(string gameDirectory)
    {
        if (faceHashes is not null)
            return;

        var map = new Dictionary<ushort, uint>();
        string dir0002 = Path.Combine(gameDirectory, "0002");

        // Lower-priority full-body/unique textures first; square CharaCenter portraits overwrite them.
        (string FileName, string Prefix)[] sources =
        [
            ("CharaUniqueOtomoTexture.fdata.info", "texture_chara_unique_otomo_"),
            ("CharaUniqueOtomo_PK.fdata.info", "texture_chara_unique_otomo_pk_"),
            ("CharaCenterTexture.fdata.info", "texture_chara_center_"),
            ("CharaCenter_PK.fdata.info", "texture_chara_center_pk_"),
        ];

        foreach (var (fileName, prefix) in sources)
        {
            string infoPath = Path.Combine(dir0002, fileName);
            if (!File.Exists(infoPath))
                continue;

            try
            {
                foreach (string line in File.ReadLines(infoPath))
                {
                    if (line.Length < prefix.Length + 8)
                        continue;

                    string[] parts = line.Split(',', 4);
                    if (parts.Length < 3 || !parts[2].StartsWith("R_G1T", StringComparison.Ordinal))
                        continue;

                    if (!TryExtractFaceNumber(parts[2], prefix, out ushort id))
                        continue;

                    if (uint.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hash) &&
                        hash != 0)
                        map[id] = hash;
                }
            }
            catch
            {
                // Ignore a malformed or inaccessible metadata file and continue scanning others.
            }
        }

        faceHashes = map;
    }

    private static bool TryExtractFaceNumber(string entryName, string prefix, out ushort faceId)
    {
        faceId = 0;
        int idx = entryName.IndexOf(prefix, StringComparison.Ordinal);
        if (idx < 0)
            return false;

        int numStart = idx + prefix.Length;
        if (numStart + 4 > entryName.Length)
            return false;

        ReadOnlySpan<char> digits = entryName.AsSpan(numStart, 4);
        if (!ushort.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out ushort parsed))
            return false;

        if (numStart + 4 < entryName.Length)
        {
            char trailing = entryName[numStart + 4];
            if (trailing is not ('］' or ']' or ' ' or '\r' or '\n'))
                return false;
        }

        faceId = parsed;
        return true;
    }

    private static byte[] ReadCustomPortrait(int slot)
    {
        if (slot < 0)
            return [];

        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(docs))
            return [];

        string addFaceRoot = Path.Combine(docs, "KoeiTecmo", "SAN8R", "ADD_FACE");
        string[] variants = ["EDIT_KAO_S", "EDIT_KAO_L"];

        foreach (string variant in variants)
        {
            string zpPath = Path.Combine(addFaceRoot, variant, $"{variant}_{slot}.bin.zp");
            if (!File.Exists(zpPath))
                continue;

            byte[] packed = File.ReadAllBytes(zpPath);
            byte[] unpacked = UnpackZp1(packed);
            if (unpacked.Length >= UiArt.G1THeaderSize && unpacked.AsSpan(0, 8).SequenceEqual("GT1G0600"u8))
            {
                uint declaredLength = BinaryPrimitives.ReadUInt32LittleEndian(unpacked.AsSpan(8, 4));
                if (declaredLength >= UiArt.G1THeaderSize && declaredLength <= unpacked.Length)
                    return unpacked.AsSpan(0, (int)declaredLength).ToArray();
            }
        }

        return [];
    }

    private static byte[] UnpackZp1(byte[] packed)
    {
        if (packed.Length < ZpHeaderSize || !packed.AsSpan(0, 4).SequenceEqual("zp1\0"u8))
            return [];

        uint uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(packed.AsSpan(4, 4));
        uint blockCount = BinaryPrimitives.ReadUInt32LittleEndian(packed.AsSpan(12, 4));
        if (uncompressedSize == 0 || uncompressedSize > MaxZpSize)
            return [];
        if (blockCount == 0 || blockCount > (ZpHeaderSize - 16) / 4)
            return [];

        using var output = new MemoryStream((int)uncompressedSize);
        int offset = ZpHeaderSize;

        for (uint b = 0; b < blockCount; b++)
        {
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(packed.AsSpan(16 + (int)b * 4, 4));
            if (chunkSize < 4 || chunkSize > (uint)(packed.Length - offset))
                return [];

            uint payloadSize = BinaryPrimitives.ReadUInt32LittleEndian(packed.AsSpan(offset, 4));
            if (payloadSize != chunkSize - 4)
                return [];

            using var slice = new MemoryStream(packed, offset + 4, (int)payloadSize, writable: false);
            using var zlib = new ZLibStream(slice, CompressionMode.Decompress);
            zlib.CopyTo(output);

            if (output.Length > uncompressedSize)
                return [];

            offset += ((int)chunkSize + ZpAlignment - 1) & ~(ZpAlignment - 1);
        }

        return output.Length == uncompressedSize ? output.ToArray() : [];
    }

    // Crops and downsamples a 512x512 DDS BC1/BC3 G1T portrait into a crisp 128x128 BGRA8888 G1T
    // with a dark slate backdrop and antique gold inner border. No GameCanvas.LoadImageRegion required.
    private static bool TryCropBcPortraitTo128(ReadOnlySpan<byte> g1t, out byte[] output)
    {
        output = [];
        if (!UiArt.IsValidSingleG1T(g1t))
            return false;

        int tableOffset = BinaryPrimitives.ReadInt32LittleEndian(g1t[12..]);
        if (tableOffset < 24 || tableOffset + 4 > g1t.Length)
            return false;

        int relEntry = BinaryPrimitives.ReadInt32LittleEndian(g1t[tableOffset..]);
        int entry = tableOffset + relEntry;
        if (entry < 0 || entry + 20 > g1t.Length)
            return false;

        byte format = g1t[entry + 1];
        byte dimByte = g1t[entry + 2];
        bool isBc3 = format == 0x5B;
        bool isBc1 = format == 0x06;
        if ((!isBc1 && !isBc3) || dimByte != 0x99) // 512x512 (2^9 x 2^9)
            return false;

        const int srcSize = 512;
        const int blocksPerRow = srcSize / 4; // 128
        int blockBytes = isBc3 ? 16 : 8;
        int pixelStart = entry + 20;
        int requiredBytes = blocksPerRow * blocksPerRow * blockBytes;
        if (pixelStart < 0 || pixelStart + requiredBytes > g1t.Length)
            return false;

        ReadOnlySpan<byte> blocks = g1t.Slice(pixelStart, requiredBytes);

        const int dstSize = 128;
        const int cropX = 34;
        const int cropY = 24;
        const int cropSpan = 416;
        const byte backR = 0x18, backG = 0x1F, backB = 0x2C;

        byte[] result = new byte[UiArt.G1THeaderSize + dstSize * dstSize * 4];
        byte[] header = UiArt.CreateG1T(dstSize, dstSize, _ => { });
        header.AsSpan(0, UiArt.G1THeaderSize).CopyTo(result);

        Span<byte> dst = result.AsSpan(UiArt.G1THeaderSize);
        Span<int> rgba = stackalloc int[4];

        for (int dy = 0; dy < dstSize; dy++)
        {
            for (int dx = 0; dx < dstSize; dx++)
            {
                if (dx < 2 || dx >= dstSize - 2 || dy < 2 || dy >= dstSize - 2)
                {
                    UiArt.SetPixel(dst, dstSize, dx, dy, 0xC4, 0x9E, 0x54, 255);
                    continue;
                }

                int sumR = 0, sumG = 0, sumB = 0;
                int baseSx = cropX + dx * cropSpan / dstSize;
                int baseSy = cropY + dy * cropSpan / dstSize;

                for (int syOff = 0; syOff < 2; syOff++)
                {
                    int sy = Math.Clamp(baseSy + syOff, 0, srcSize - 1);
                    int blockRowOffset = (sy >> 2) * blocksPerRow;
                    int inBlockY = sy & 3;

                    for (int sxOff = 0; sxOff < 2; sxOff++)
                    {
                        int sx = Math.Clamp(baseSx + sxOff, 0, srcSize - 1);
                        int blockIdx = blockRowOffset + (sx >> 2);
                        int texelIdx = (inBlockY << 2) | (sx & 3);

                        DecodeBcTexel(blocks.Slice(blockIdx * blockBytes, blockBytes), isBc3, texelIdx, rgba);
                        int a = rgba[3];
                        int invA = 255 - a;
                        sumR += rgba[0] * a + backR * invA;
                        sumG += rgba[1] * a + backG * invA;
                        sumB += rgba[2] * a + backB * invA;
                    }
                }

                byte outR = (byte)(sumR / (4 * 255));
                byte outG = (byte)(sumG / (4 * 255));
                byte outB = (byte)(sumB / (4 * 255));
                UiArt.SetPixel(dst, dstSize, dx, dy, outR, outG, outB, 255);
            }
        }

        output = result;
        return true;
    }

    // Standard S3TC/DXT BC1 (8-byte) / BC3 (16-byte) single texel decoder returning (R, G, B, A) in 0..255.
    private static void DecodeBcTexel(ReadOnlySpan<byte> block, bool isBc3, int texelIdx, Span<int> rgba)
    {
        ReadOnlySpan<byte> colorBlock = isBc3 ? block[8..] : block;
        ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(colorBlock);
        ushort c1 = BinaryPrimitives.ReadUInt16LittleEndian(colorBlock[2..]);
        uint lut = BinaryPrimitives.ReadUInt32LittleEndian(colorBlock[4..]);
        int code = (int)((lut >> (texelIdx * 2)) & 3u);

        int r0 = ((c0 >> 11) & 31) * 255 / 31;
        int g0 = ((c0 >> 5) & 63) * 255 / 63;
        int b0 = (c0 & 31) * 255 / 31;

        int r1 = ((c1 >> 11) & 31) * 255 / 31;
        int g1 = ((c1 >> 5) & 63) * 255 / 63;
        int b1 = (c1 & 31) * 255 / 31;

        bool fourColor = isBc3 || c0 > c1;
        int r, g, b, a = 255;

        if (code == 0)
        {
            r = r0; g = g0; b = b0;
        }
        else if (code == 1)
        {
            r = r1; g = g1; b = b1;
        }
        else if (code == 2)
        {
            if (fourColor)
            {
                r = (2 * r0 + r1) / 3;
                g = (2 * g0 + g1) / 3;
                b = (2 * b0 + b1) / 3;
            }
            else
            {
                r = (r0 + r1) / 2;
                g = (g0 + g1) / 2;
                b = (b0 + b1) / 2;
            }
        }
        else
        {
            if (fourColor)
            {
                r = (r0 + 2 * r1) / 3;
                g = (g0 + 2 * g1) / 3;
                b = (b0 + 2 * b1) / 3;
            }
            else
            {
                r = 0; g = 0; b = 0; a = 0;
            }
        }

        if (isBc3)
        {
            int a0 = block[0];
            int a1 = block[1];
            ulong alphaBits = BinaryPrimitives.ReadUInt64LittleEndian(block) >> 16;
            int aCode = (int)((alphaBits >> (texelIdx * 3)) & 7UL);
            a = aCode switch
            {
                0 => a0,
                1 => a1,
                _ when a0 > a1 => ((8 - aCode) * a0 + (aCode - 1) * a1) / 7,
                6 => 0,
                7 => 255,
                _ => ((6 - aCode) * a0 + (aCode - 1) * a1) / 5,
            };
        }

        rgba[0] = r;
        rgba[1] = g;
        rgba[2] = b;
        rgba[3] = a;
    }
}
