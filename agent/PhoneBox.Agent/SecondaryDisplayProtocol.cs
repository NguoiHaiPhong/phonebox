using System.Buffers.Binary;

namespace PhoneBox.Agent;

internal readonly record struct SecondaryDisplayRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

internal enum SecondaryDisplayMode
{
    Extend,
    Mirror,
}

internal enum SecondaryDisplayPosition
{
    Right,
    Left,
    Top,
    Bottom,
}

internal enum SecondaryDisplayCodec
{
    Auto,
    H264,
    Mjpeg,
}

internal enum SecondaryDisplayWireCodec : byte
{
    H264 = 1,
    Mjpeg = 2,
}

internal enum SecondaryDisplayPacketType : byte
{
    Frame = 1,
    CodecConfig = 2,
    Ping = 3,
    Reconfigure = 4,
}

internal readonly record struct SecondaryDisplayFrame(
    SecondaryDisplayPacketType Type,
    bool Keyframe,
    long TimestampUs,
    byte[] Payload);

public sealed class SecondaryDisplayInputEvent
{
    public string? Type { get; set; }
    public double Nx { get; set; }
    public double Ny { get; set; }
    public string? Button { get; set; }
    public double Dx { get; set; }
    public double Dy { get; set; }
}

internal static class SecondaryDisplayLogic
{
    public static readonly byte[] StreamMagic = "PBSD"u8.ToArray();
    public const byte ProtocolVersion = 1;
    public const int StreamHeaderBytes = 16;
    public const int PacketHeaderBytes = 16;
    public const int MaxPacketBytes = 4 * 1024 * 1024;

    public static readonly (int Width, int Height)[] StandardResolutions =
    [
        (1024, 600),
        (1280, 720),
        (1366, 768),
        (1280, 800),
        (1600, 900),
        (1920, 1080),
    ];

    public static SecondaryDisplayConfig NormalizeConfig(SecondaryDisplayConfig? config)
    {
        var result = config ?? new SecondaryDisplayConfig();
        result.Mode = NormalizeMode(result.Mode);
        result.Position = NormalizePosition(result.Position);
        result.Resolution = NormalizeResolution(result.Resolution);
        result.Codec = NormalizeCodec(result.Codec);
        result.Fps = Math.Clamp(result.Fps <= 0 ? 30 : result.Fps, SecondaryDisplayConfig.MinFps, SecondaryDisplayConfig.MaxFps);
        result.BitrateKbps = Math.Clamp(result.BitrateKbps <= 0 ? 4000 : result.BitrateKbps,
            SecondaryDisplayConfig.MinBitrateKbps, SecondaryDisplayConfig.MaxBitrateKbps);
        return result;
    }

    public static string NormalizeMode(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "mirror" or "duplicate" or "clone" => "mirror",
        _ => "extend",
    };

    public static SecondaryDisplayMode ParseMode(string? raw) =>
        NormalizeMode(raw) == "mirror" ? SecondaryDisplayMode.Mirror : SecondaryDisplayMode.Extend;

    public static string NormalizePosition(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "left" => "left",
        "top" or "above" => "top",
        "bottom" or "below" => "bottom",
        _ => "right",
    };

    public static SecondaryDisplayPosition ParsePosition(string? raw) => NormalizePosition(raw) switch
    {
        "left" => SecondaryDisplayPosition.Left,
        "top" => SecondaryDisplayPosition.Top,
        "bottom" => SecondaryDisplayPosition.Bottom,
        _ => SecondaryDisplayPosition.Right,
    };

    public static string NormalizeCodec(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "h264" or "avc" => "h264",
        "mjpeg" or "jpeg" => "mjpeg",
        _ => "auto",
    };

    public static SecondaryDisplayCodec ParseCodec(string? raw) => NormalizeCodec(raw) switch
    {
        "h264" => SecondaryDisplayCodec.H264,
        "mjpeg" => SecondaryDisplayCodec.Mjpeg,
        _ => SecondaryDisplayCodec.Auto,
    };

    public static string NormalizeResolution(string? raw)
    {
        var text = (raw ?? "").Trim().ToLowerInvariant();
        if (text is "native" or "auto") return "native";
        if (TryParseResolution(text, out var w, out var h)) return $"{w}x{h}";
        return "1280x720";
    }

    public static bool TryParseResolution(string? raw, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var parts = raw.Trim().ToLowerInvariant().Split('x', StringSplitOptions.TrimEntries);
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], out var w) || !int.TryParse(parts[1], out var h)) return false;
        if (w < 320 || w > 3840 || h < 240 || h > 2160) return false;
        width = w;
        height = h;
        return true;
    }

    public static (int Width, int Height) RequestedSize(string? resolution, int fallbackWidth, int fallbackHeight)
    {
        if (TryParseResolution(resolution, out var w, out var h)) return (w, h);
        var fw = Math.Clamp(fallbackWidth > 0 ? fallbackWidth : 1024, 320, 3840);
        var fh = Math.Clamp(fallbackHeight > 0 ? fallbackHeight : 600, 240, 2160);
        return (fw, fh);
    }

    /// <summary>
    /// Computes the encoded video dimensions that fit inside the phone's viewport while preserving the source monitor's
    /// aspect ratio and staying even-aligned (required by YUV420 H.264 encoders and hardware decoders).
    /// </summary>
    public static (int Width, int Height) FitOutputSize(int srcWidth, int srcHeight, int maxWidth, int maxHeight)
    {
        var sw = Math.Max(16, srcWidth);
        var sh = Math.Max(16, srcHeight);
        var mw = Math.Clamp(maxWidth > 0 ? maxWidth : sw, 64, 1920);
        var mh = Math.Clamp(maxHeight > 0 ? maxHeight : sh, 64, 1920);

        if (sw <= mw && sh <= mh)
            return (AlignEven(sw), AlignEven(sh));

        var scale = Math.Min((double)mw / sw, (double)mh / sh);
        var w = AlignEven((int)Math.Round(sw * scale));
        var h = AlignEven((int)Math.Round(sh * scale));
        return (Math.Clamp(w, 16, AlignEven(mw)), Math.Clamp(h, 16, AlignEven(mh)));
    }

    public static int AlignEven(int value) => Math.Max(16, value & ~1);

    /// <summary>Places an extended monitor flush against the primary monitor on the requested side, centered on the cross axis.</summary>
    public static (int X, int Y) ComputePlacement(SecondaryDisplayRect primary, int width, int height, SecondaryDisplayPosition position) => position switch
    {
        SecondaryDisplayPosition.Left => (primary.Left - width, primary.Top + (primary.Height - height) / 2),
        SecondaryDisplayPosition.Top => (primary.Left + (primary.Width - width) / 2, primary.Top - height),
        SecondaryDisplayPosition.Bottom => (primary.Left + (primary.Width - width) / 2, primary.Bottom),
        _ => (primary.Right, primary.Top + (primary.Height - height) / 2),
    };

    /// <summary>
    /// Maps normalized touch coordinates (0..1) within the target monitor into Windows SendInput virtual-desktop
    /// absolute coordinates (0..65535).
    /// </summary>
    public static (int AbsX, int AbsY) MapNormalizedToVirtualDesktop(
        double nx, double ny, SecondaryDisplayRect targetMonitor, SecondaryDisplayRect virtualDesktop)
    {
        if (targetMonitor.IsEmpty || virtualDesktop.IsEmpty) return (0, 0);
        var cx = Math.Clamp(double.IsFinite(nx) ? nx : 0.5, 0.0, 1.0);
        var cy = Math.Clamp(double.IsFinite(ny) ? ny : 0.5, 0.0, 1.0);
        var px = targetMonitor.Left + cx * Math.Max(0, targetMonitor.Width - 1);
        var py = targetMonitor.Top + cy * Math.Max(0, targetMonitor.Height - 1);
        var denomX = Math.Max(1, virtualDesktop.Width - 1);
        var denomY = Math.Max(1, virtualDesktop.Height - 1);
        var absX = (int)Math.Round(Math.Clamp((px - virtualDesktop.Left) * 65535.0 / denomX, 0.0, 65535.0));
        var absY = (int)Math.Round(Math.Clamp((py - virtualDesktop.Top) * 65535.0 / denomY, 0.0, 65535.0));
        return (absX, absY);
    }

    public static byte[] BuildStreamHeader(SecondaryDisplayWireCodec codec, int width, int height, int srcWidth, int srcHeight)
    {
        var buf = new byte[StreamHeaderBytes];
        StreamMagic.CopyTo(buf, 0);
        buf[4] = ProtocolVersion;
        buf[5] = (byte)codec;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8, 2), (ushort)Math.Clamp(width, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(10, 2), (ushort)Math.Clamp(height, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(12, 2), (ushort)Math.Clamp(srcWidth, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(14, 2), (ushort)Math.Clamp(srcHeight, 0, ushort.MaxValue));
        return buf;
    }

    public static byte[] BuildReconfigurePayload(int width, int height, int srcWidth, int srcHeight)
    {
        var buf = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0, 2), (ushort)Math.Clamp(width, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2, 2), (ushort)Math.Clamp(height, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), (ushort)Math.Clamp(srcWidth, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6, 2), (ushort)Math.Clamp(srcHeight, 0, ushort.MaxValue));
        return buf;
    }

    public static void WritePacketHeader(Span<byte> dest, SecondaryDisplayPacketType type, bool keyframe, long timestampUs, int payloadLength)
    {
        dest[0] = (byte)type;
        dest[1] = keyframe ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(2, 2), 0);
        BinaryPrimitives.WriteInt64LittleEndian(dest.Slice(4, 8), timestampUs);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(12, 4), (uint)Math.Max(0, payloadLength));
    }
}

/// <summary>
/// Reads an FLV byte stream piped from FFmpeg (<c>-f flv -flvflags no_duration_filesize pipe:1</c>) and yields each
/// H.264 codec configuration (SPS/PPS) and access unit converted to Annex-B start codes with zero lookahead delay.
/// </summary>
internal static class FlvAvcDemuxer
{
    private static readonly byte[] StartCode = [0x00, 0x00, 0x00, 0x01];

    public static async Task ReadAsync(
        Stream input,
        Func<SecondaryDisplayFrame, Task> onFrame,
        CancellationToken ct)
    {
        var fileHeader = new byte[13]; // 9-byte FLV header + 4-byte PreviousTagSize0
        if (!await ReadExactOrEofAsync(input, fileHeader, ct)) return;
        if (fileHeader[0] != (byte)'F' || fileHeader[1] != (byte)'L' || fileHeader[2] != (byte)'V')
            throw new InvalidDataException("Capture stream did not begin with an FLV header.");

        var dataOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(fileHeader.AsSpan(5, 4));
        if (dataOffset > 9)
        {
            var extra = new byte[dataOffset - 9];
            if (!await ReadExactOrEofAsync(input, extra, ct)) return;
        }

        var tagHeader = new byte[11];
        var prevSizeBuf = new byte[4];
        var nalLengthSize = 4;

        while (!ct.IsCancellationRequested)
        {
            if (!await ReadExactOrEofAsync(input, tagHeader, ct)) break;

            var tagType = tagHeader[0] & 0x1F;
            var dataSize = (tagHeader[1] << 16) | (tagHeader[2] << 8) | tagHeader[3];
            var timestampMs = ((uint)tagHeader[7] << 24) | ((uint)tagHeader[4] << 16) | ((uint)tagHeader[5] << 8) | tagHeader[6];
            if (dataSize < 0 || dataSize > SecondaryDisplayLogic.MaxPacketBytes)
                throw new InvalidDataException($"FLV tag size {dataSize} is out of bounds.");

            var payload = dataSize > 0 ? new byte[dataSize] : [];
            if (dataSize > 0 && !await ReadExactOrEofAsync(input, payload, ct)) break;
            if (!await ReadExactOrEofAsync(input, prevSizeBuf, ct)) break;

            if (tagType != 9 || dataSize < 5) continue; // video tags only

            var frameType = (payload[0] >> 4) & 0x0F;
            var codecId = payload[0] & 0x0F;
            if (codecId != 7) continue; // AVC / H.264 only

            var avcPacketType = payload[1];
            var timestampUs = (long)timestampMs * 1000L;

            if (avcPacketType == 0)
            {
                if (TryExtractAvccConfig(payload.AsSpan(5), out var annexBConfig, out var naluLenBytes))
                {
                    nalLengthSize = naluLenBytes;
                    await onFrame(new SecondaryDisplayFrame(SecondaryDisplayPacketType.CodecConfig, true, timestampUs, annexBConfig));
                }
            }
            else if (avcPacketType == 1)
            {
                var annexB = ConvertAvccToAnnexB(payload.AsSpan(5), nalLengthSize);
                if (annexB.Length > 0)
                    await onFrame(new SecondaryDisplayFrame(SecondaryDisplayPacketType.Frame, frameType == 1, timestampUs, annexB));
            }
        }
    }

    /// <summary>Parses ISO/IEC 14496-15 AVCDecoderConfigurationRecord into concatenated Annex-B SPS and PPS NALUs.</summary>
    internal static bool TryExtractAvccConfig(ReadOnlySpan<byte> avcc, out byte[] annexB, out int nalLengthSize)
    {
        annexB = [];
        nalLengthSize = 4;
        if (avcc.Length < 7 || avcc[0] != 1) return false;

        nalLengthSize = (avcc[4] & 0x03) + 1;
        var pos = 5;
        var spsCount = avcc[pos++] & 0x1F;
        using var ms = new MemoryStream(64);

        for (var i = 0; i < spsCount; i++)
        {
            if (pos + 2 > avcc.Length) return false;
            var len = BinaryPrimitives.ReadUInt16BigEndian(avcc.Slice(pos, 2));
            pos += 2;
            if (pos + len > avcc.Length) return false;
            if (len > 0)
            {
                ms.Write(StartCode);
                ms.Write(avcc.Slice(pos, len));
            }
            pos += len;
        }

        if (pos >= avcc.Length) return false;
        var ppsCount = avcc[pos++];
        for (var i = 0; i < ppsCount; i++)
        {
            if (pos + 2 > avcc.Length) return false;
            var len = BinaryPrimitives.ReadUInt16BigEndian(avcc.Slice(pos, 2));
            pos += 2;
            if (pos + len > avcc.Length) return false;
            if (len > 0)
            {
                ms.Write(StartCode);
                ms.Write(avcc.Slice(pos, len));
            }
            pos += len;
        }

        annexB = ms.ToArray();
        return annexB.Length > 4;
    }

    /// <summary>Converts length-prefixed AVCC NALUs into 4-byte Annex-B start-code NALUs.</summary>
    internal static byte[] ConvertAvccToAnnexB(ReadOnlySpan<byte> avcc, int nalLengthSize)
    {
        if (nalLengthSize is < 1 or > 4 || avcc.Length <= nalLengthSize) return [];
        using var ms = new MemoryStream(avcc.Length + 16);
        var pos = 0;
        while (pos + nalLengthSize <= avcc.Length)
        {
            var len = 0;
            for (var i = 0; i < nalLengthSize; i++)
                len = (len << 8) | avcc[pos + i];
            pos += nalLengthSize;
            if (len <= 0 || pos + len > avcc.Length) break;
            ms.Write(StartCode);
            ms.Write(avcc.Slice(pos, len));
            pos += len;
        }
        return ms.ToArray();
    }

    private static async Task<bool> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (n == 0) return false;
            offset += n;
        }
        return true;
    }
}
