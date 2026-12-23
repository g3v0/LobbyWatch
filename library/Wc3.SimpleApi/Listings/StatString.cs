using System.Text;

namespace Wc3.SimpleApi;

public sealed record MapCandidate(string Path, string Host, string Sha1, string HeaderHex);

// Statstring approach adapted from MapDash; see THIRD_PARTY_NOTICES.txt.
public static class StatString
{
    static readonly UTF8Encoding Utf8 = new(false, true);

    public static MapCandidate? Parse(ReadOnlySpan<byte> encoded)
    {
        Span<byte> decoded = stackalloc byte[1024];
        int pos = 0,
            count = 0;
        while (pos < encoded.Length && count < decoded.Length)
        {
            byte mask = encoded[pos++];
            if (mask == 0)
                break;
            if ((mask & 1) == 0)
                return null;
            for (int bit = 1; bit <= 7 && pos < encoded.Length && count < decoded.Length; bit++)
            {
                byte value = encoded[pos++];
                if (value == 0)
                    goto Done;
                if ((value & 1) == 0)
                    return null;
                decoded[count++] = (byte)((mask & (1 << bit)) != 0 ? value : value - 1);
            }
        }
        Done:
        if (count < 13 + 6 + 1 + 1 + 1 + 20)
            return null;
        var data = decoded[..count];
        int pathEnd = data[13..].IndexOf((byte)0);
        if (pathEnd < 6 || pathEnd > 1024 - 13)
            return null;
        int hostStart = 14 + pathEnd;
        if (hostStart >= count)
            return null;
        int hostLength = data[hostStart..].IndexOf((byte)0);
        if (hostLength is < 1 or > 63)
            return null;
        int digestStart = hostStart + hostLength + 2;
        if (digestStart + 20 > count || data[digestStart - 1] != 0)
            return null;
        try
        {
            string path = Utf8.GetString(data.Slice(13, pathEnd)),
                host = Utf8.GetString(data.Slice(hostStart, hostLength));
            if (
                !(
                    path.StartsWith("Maps/", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith("Maps\\", StringComparison.OrdinalIgnoreCase)
                )
                || !(
                    path.EndsWith(".w3x", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith(".w3m", StringComparison.OrdinalIgnoreCase)
                )
                || path.Any(char.IsControl)
                || host.Any(char.IsControl)
            )
                return null;
            var digest = data.Slice(digestStart, 20);
            if (digest.IndexOfAnyExcept((byte)0) < 0 || digest.IndexOfAnyExcept((byte)255) < 0)
                return null;
            return new(path, host, Convert.ToHexString(digest).ToLowerInvariant(), Convert.ToHexString(data[..13]));
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    public static IReadOnlyList<(int Offset, MapCandidate Value)> Find(ReadOnlySpan<byte> buffer)
    {
        int count = buffer.Length;
        var found = new List<(int, MapCandidate)>();
        foreach (byte last in new byte[] { (byte)'/', (byte)']' })
        {
            byte[] needle = [(byte)'a', (byte)'q', (byte)'s', last];
            int start = 17;
            while (start < count && found.Count < 4096)
            {
                int relative = buffer.Slice(start, count - start).IndexOf(needle);
                if (relative < 0)
                    break;
                int q = start + relative,
                    offset = q - 17;
                start = q + 1;
                if (buffer[offset + 15] is not ((byte)'M' or (byte)'m'))
                    continue;
                MapCandidate? candidate = Parse(buffer.Slice(offset, Math.Min(1024, count - offset)));
                if (candidate != null)
                    found.Add((offset, candidate));
            }
        }
        return found;
    }
}
