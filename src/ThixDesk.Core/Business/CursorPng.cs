using System.Buffers.Binary;
using System.IO.Compression;

namespace ThixDesk.Core.Business;

/// <summary>
/// The pointer's shape as Mat.Agent sends it - <c>screen.cursor</c> with a PNG and the hotspot, no <c>format</c> (the desk host: ThixDesk's "Diesen PC freigeben", QuickDesk, the agent) -
/// turned into RGBA (R first, straight alpha) for <see cref="Matgate.Display.IScreenHost.Cursor"/>, the way Matgate's RDP session sends it. Only what a pointer needs: 8 bits a channel,
/// grey, RGB, palette, with or without alpha, not interlaced. Anything else (or a damaged file) is no shape: the plain arrow then.
/// </summary>
public static class CursorPng
{
    /// <summary>The largest shape taken (a pointer at 400 % is 128 x 128).</summary>
    public const int MaxSide = 512;

    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Decodes <paramref name="png"/>; false when it is no PNG this can read.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> png, out int width, out int height, out byte[] rgba)
    {
        (width, height, rgba) = (0, 0, []);
        if (png.Length < 8 + 25 || !png[..8].SequenceEqual(Signature))
        {
            return false;
        }

        int colourType = -1;
        byte[]? palette = null;
        byte[]? transparency = null;
        using var packed = new MemoryStream();
        var at = 8;
        while (at + 12 <= png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png[at..]);
            if (length < 0 || at + 12 + (long)length > png.Length)
            {
                return false;
            }

            var type = png.Slice(at + 4, 4);
            var data = png.Slice(at + 8, length);
            at += 12 + length;
            if (type.SequenceEqual("IHDR"u8))
            {
                if (length < 13)
                {
                    return false;
                }

                width = BinaryPrimitives.ReadInt32BigEndian(data);
                height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                colourType = data[9];
                // 8 bits a channel, deflate, the standard filters, not interlaced
                if (data[8] != 8 || data[10] != 0 || data[11] != 0 || data[12] != 0 || width is <= 0 or > MaxSide || height is <= 0 or > MaxSide)
                {
                    return false;
                }
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                palette = data.ToArray();
            }
            else if (type.SequenceEqual("tRNS"u8))
            {
                transparency = data.ToArray();
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                packed.Write(data);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                break;
            }
        }

        var channels = colourType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        if (channels == 0 || (colourType == 3 && palette is null))
        {
            return false;
        }

        var stride = width * channels;
        var raw = new byte[(stride + 1) * height];
        try
        {
            packed.Position = 0;
            using var zlib = new ZLibStream(packed, CompressionMode.Decompress);
            zlib.ReadExactly(raw);
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            return false;
        }

        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            var filter = raw[y * (stride + 1)];
            var line = raw.AsSpan((y * (stride + 1)) + 1, stride);
            var row = pixels.AsSpan(y * stride, stride);
            var above = y > 0 ? pixels.AsSpan((y - 1) * stride, stride) : default;
            for (var i = 0; i < stride; i++)
            {
                int left = i >= channels ? row[i - channels] : 0;
                int up = y > 0 ? above[i] : 0;
                int upLeft = y > 0 && i >= channels ? above[i - channels] : 0;
                var predicted = filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => -1,
                };
                if (predicted < 0)
                {
                    return false;
                }

                row[i] = (byte)(line[i] + predicted);
            }
        }

        rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var from = i * channels;
            var to = i * 4;
            switch (colourType)
            {
                case 0:
                    rgba[to] = rgba[to + 1] = rgba[to + 2] = pixels[from];
                    rgba[to + 3] = transparency is { Length: >= 2 } && transparency[1] == pixels[from] ? (byte)0 : (byte)255;
                    break;
                case 2:
                    (rgba[to], rgba[to + 1], rgba[to + 2]) = (pixels[from], pixels[from + 1], pixels[from + 2]);
                    rgba[to + 3] = transparency is { Length: >= 6 } && transparency[1] == pixels[from] && transparency[3] == pixels[from + 1] && transparency[5] == pixels[from + 2] ? (byte)0 : (byte)255;
                    break;
                case 3:
                    var index = pixels[from];
                    if ((index * 3) + 2 >= palette!.Length)
                    {
                        return false;
                    }

                    (rgba[to], rgba[to + 1], rgba[to + 2]) = (palette[index * 3], palette[(index * 3) + 1], palette[(index * 3) + 2]);
                    rgba[to + 3] = transparency is not null && index < transparency.Length ? transparency[index] : (byte)255;
                    break;
                case 4:
                    rgba[to] = rgba[to + 1] = rgba[to + 2] = pixels[from];
                    rgba[to + 3] = pixels[from + 1];
                    break;
                default:
                    pixels.AsSpan(from, 4).CopyTo(rgba.AsSpan(to, 4));
                    break;
            }
        }

        return true;
    }

    private static int Paeth(int left, int up, int upLeft)
    {
        var estimate = left + up - upLeft;
        var toLeft = Math.Abs(estimate - left);
        var toUp = Math.Abs(estimate - up);
        var toUpLeft = Math.Abs(estimate - upLeft);
        return toLeft <= toUp && toLeft <= toUpLeft ? left : toUp <= toUpLeft ? up : upLeft;
    }
}
