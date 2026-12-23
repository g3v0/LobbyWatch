using System.Text.RegularExpressions;

namespace Wc3.SimpleApi;

/// <summary>Render Warcraft's inline colour and line-break markup as plain text.</summary>
public static partial class WarcraftText
{
    [GeneratedRegex(@"\|[cC][0-9a-fA-F]{8}|\|[rR]")]
    private static partial Regex Colour();

    [GeneratedRegex(@"\s*\|[nN]\s*")]
    private static partial Regex LineBreak();

    public static string Plain(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('|'))
            return text ?? "";
        return LineBreak().Replace(Colour().Replace(text, ""), " ").Trim();
    }

    public readonly record struct ColorRun(string Text, int? Rgb);

    // Styles are optional. Keep the caller's sanitized display string authoritative
    // and fall back to it for complex, truncated or direction-changing text.
    public static ColorRun[] Colors(string? raw, string display)
    {
        if (raw is not { Length: > 0 and <= 2048 } || !raw.Contains('|') || display.Length == 0)
            return [];
        string text = LineBreak().Replace(raw.ReplaceLineEndings("\n"), display.Contains('\n') ? "\n" : " ").Trim();
        List<ColorRun> runs = [];
        int? ink = null;
        int start = 0,
            count = 0;
        foreach (Match code in Colour().Matches(text))
        {
            if (++count > 48)
                return [];
            if (code.Index > start)
                runs.Add(new(text[start..code.Index], ink));
            start = code.Index + code.Length;
            ink = code.Length == 10 ? Convert.ToInt32(text[(start - 6)..start], 16) : null;
        }
        if (start < text.Length)
            runs.Add(new(text[start..], ink));
        return runs.Any(r => r.Rgb.HasValue) && string.Concat(runs.Select(r => r.Text)) == display
            ? runs.ToArray()
            : [];
    }
}
