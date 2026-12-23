using System.Text;

namespace Wc3.SimpleApi;

// Prefix technique adapted from WC3-Local-API; see THIRD_PARTY_NOTICES.txt.
internal static class SessionTokens
{
    public static string[] Find(ReadOnlySpan<byte> bytes)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (string prefix in new[] { "?guid=", "webui-socket/" })
        foreach (bool wide in new[] { false, true })
        {
            byte[] needle = (wide ? Encoding.Unicode : Encoding.ASCII).GetBytes(prefix);
            int start = 0,
                step = wide ? 2 : 1;
            while (start < bytes.Length && tokens.Count < 16)
            {
                int found = bytes[start..].IndexOf(needle);
                if (found < 0)
                    break;
                int first = start + found + needle.Length,
                    end = first;
                start = first;
                while (
                    end + step <= bytes.Length
                    && bytes[end] is >= (byte)'0' and <= (byte)'9'
                    && (!wide || bytes[end + 1] == 0)
                )
                    end += step;
                int digits = (end - first) / step;
                if (digits is >= 11 and <= 32 && end + step <= bytes.Length)
                    tokens.Add((wide ? Encoding.Unicode : Encoding.ASCII).GetString(bytes[first..end]));
            }
        }
        return tokens.ToArray();
    }
}

internal interface ISessionSource : IDisposable
{
    long BytesRead { get; }
    long AttemptedBytes => BytesRead;
    string Detail => "Discovering the local menu session";
    ObservationFailureReason FailureReason => ObservationFailureReason.None;
    bool IsTerminal => false;
    bool IsExhausted => false;
    IReadOnlyList<string> Cached { get; }
    string[] Advance(CancellationToken token);
    void Reject(string value);
}
