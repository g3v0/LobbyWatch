using System.Text;

internal sealed partial class LocalMapsForm
{
    internal void FindBySha1(string sha1)
    {
        if (sha1.Length != 40 || !sha1.All(char.IsAsciiHexDigit))
            return;
        filter.Text = "sha1:" + sha1;
        filter.SelectAll();
        filter.Focus();
    }

    internal void SetSplitSearch(bool enabled)
    {
        if (splitSearch == enabled)
            return;
        splitSearch = enabled;
        UpdateFilter();
    }

    void UpdateFilter()
    {
        string[] next = Terms(filter.Text.Trim(), splitSearch);
        if (filterTerms.SequenceEqual(next, StringComparer.OrdinalIgnoreCase))
            return;
        // Quotes can change every term. Narrow only if each previous requirement still follows.
        bool narrowing = filterTerms.Length > 0 && next.Length >= filterTerms.Length;
        for (int i = 0; narrowing && i < filterTerms.Length; i++)
            narrowing = next[i].Contains(filterTerms[i], StringComparison.OrdinalIgnoreCase);
        filterTerms = next;
        ApplyFilter(narrowing);
    }

    static string[] Terms(string text, bool split)
    {
        if (text.Length == 0)
            return [];
        if (!split)
            return [text];
        List<string> terms = [];
        var word = new StringBuilder();
        bool quoted = false;
        void Finish()
        {
            if (word.Length > 0)
                terms.Add(word.ToString());
            word.Clear();
        }
        foreach (char ch in text)
        {
            if (ch is '"' or '“' or '”')
            {
                Finish();
                quoted = !quoted;
            }
            else if (!quoted && char.IsWhiteSpace(ch))
                Finish();
            else
                word.Append(ch);
        }
        Finish();
        return terms.ToArray();
    }
}
