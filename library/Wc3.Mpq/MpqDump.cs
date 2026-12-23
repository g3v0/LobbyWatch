using System.Text.Json;

namespace Wc3.Mpq;

/// <summary>Writes format 1 JSON lines interleaved with length-delimited, unpacked member bodies.</summary>
public static class MpqDump
{
    public static void Write(MpqArchive archive, Stream output) => Write(archive, output, int.MaxValue);

    public static void Write(MpqArchive archive, Stream output, int maximumNotes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumNotes);
        var preferred = new Dictionary<string, MpqMember?>(StringComparer.Ordinal);
        var byHash = new Dictionary<(uint, uint), MpqMember?>();
        foreach (MpqMember member in archive.Members)
        {
            if (member.Name is string name && !preferred.ContainsKey(name))
            {
                var best = archive.Find(name);
                // Warcraft can ignore every non-neutral match even for a unique name.
                if (best == null)
                {
                    var candidates = archive.ScriptCandidates(name);
                    if (candidates.Count == 1)
                        best = candidates[0];
                }
                preferred.Add(name, best);
            }
            foreach (MpqHash hash in member.Hashes)
            {
                var key = (hash.HashA, hash.HashB);
                if (!byHash.TryAdd(key, member) && byHash[key] != member)
                    byHash[key] = null;
            }
        }
        using var json = new Utf8JsonWriter(output);
        json.WriteStartObject();
        json.WriteString("type", "archive");
        json.WriteNumber("format", 1);
        WriteHeader(json, archive.Header);
        json.WriteStartArray("notes");
        foreach (MpqNote note in archive.Notes.Take(maximumNotes))
        {
            json.WriteStartObject();
            json.WriteString("code", note.Code.ToString());
            json.WriteString("message", note.Message);
            if (note.BlockIndex is uint block)
                json.WriteNumber("block", block);
            else
                json.WriteNull("block");
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteNumber("members", archive.DumpMembers.Count);
        json.WriteNumber("skipped_members", archive.Members.Count - archive.DumpMembers.Count);
        if (archive.SkippedReasons.Count != 0)
        {
            json.WriteStartObject("skipped_reasons");
            foreach (var (reason, count) in archive.SkippedReasons)
                json.WriteNumber(reason, count);
            json.WriteEndObject();
        }
        json.WriteNumber("omitted_notes", Math.Max(0, archive.Notes.Count - maximumNotes));
        FinishLine(json, output);
        output.Flush();

        int read = 0;
        foreach (MpqMember member in archive.DumpMembers)
        {
            bool isPreferred = member.Name is string name
                ? preferred[name] == member
                : member.Hashes.Any(hash => byHash[(hash.HashA, hash.HashB)] == member);
            if (WriteMember(archive, member, isPreferred, json, output))
                read++;
        }

        json.WriteStartObject();
        json.WriteString("type", "end");
        json.WriteNumber("members", archive.DumpMembers.Count);
        json.WriteNumber("read", read);
        json.WriteNumber("failed", archive.DumpMembers.Count - read);
        FinishLine(json, output);
        output.Flush();
    }

    private static bool WriteMember(
        MpqArchive archive,
        MpqMember member,
        bool preferred,
        Utf8JsonWriter json,
        Stream output
    )
    {
        byte[]? data = null;
        string? error = null,
            kind = null;
        try
        {
            data = archive.Read(member);
        }
        catch (MpqException ex) when (ex is not MpqLimitException)
        {
            error = ex.Message;
            kind = ex is MpqUnsupportedException ? "unsupported" : "unreadable";
        }

        json.WriteStartObject();
        json.WriteString("type", "member");
        json.WriteNumber("block", member.BlockIndex);
        json.WriteString("name", member.Name);
        json.WriteStartArray("hashes");
        foreach (MpqHash hash in member.Hashes)
        {
            json.WriteStartObject();
            json.WriteString("a", hash.HashA.ToString("x8"));
            json.WriteString("b", hash.HashB.ToString("x8"));
            json.WriteNumber("locale", hash.Locale);
            json.WriteNumber("platform", hash.Platform);
            json.WriteNumber("slot", hash.SlotIndex);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteNumber("offset", member.Offset);
        json.WriteNumber("packed", member.PackedSize);
        json.WriteNumber("size", member.Size);
        json.WriteString("flags", ((uint)member.Flags).ToString("x8"));
        json.WriteBoolean("encrypted", member.IsEncrypted);
        json.WriteBoolean("key_recovered", member.KeyRecovered);
        json.WriteBoolean("preferred", preferred);
        if (data != null)
            json.WriteNumber("bytes", data.Length);
        else
            json.WriteNull("bytes");
        json.WriteString("error", error);
        json.WriteString("error_kind", kind);
        FinishLine(json, output);
        if (data != null)
            output.Write(data);
        output.Flush();
        return data != null;
    }

    private static void FinishLine(Utf8JsonWriter json, Stream output)
    {
        json.WriteEndObject();
        json.Flush();
        output.WriteByte(10);
        json.Reset(output);
    }

    private static void WriteHeader(Utf8JsonWriter json, MpqHeader h)
    {
        json.WriteStartObject("header");
        json.WriteNumber("archive_offset", h.ArchiveOffset);
        json.WriteNumber("declared_header_size", h.DeclaredHeaderSize);
        json.WriteNumber("declared_archive_size", h.DeclaredArchiveSize);
        json.WriteNumber("effective_archive_size", h.EffectiveArchiveSize);
        json.WriteNumber("format_version", h.FormatVersion);
        json.WriteNumber("sector_size", h.SectorSize);
        json.WriteNumber("declared_hash_table_offset", h.DeclaredHashTableOffset);
        json.WriteNumber("effective_hash_table_offset", h.EffectiveHashTableOffset);
        json.WriteNumber("declared_hash_table_entries", h.DeclaredHashTableEntries);
        json.WriteNumber("effective_hash_table_entries", h.EffectiveHashTableEntries);
        json.WriteNumber("declared_block_table_offset", h.DeclaredBlockTableOffset);
        json.WriteNumber("effective_block_table_offset", h.EffectiveBlockTableOffset);
        json.WriteNumber("declared_block_table_entries", h.DeclaredBlockTableEntries);
        json.WriteNumber("effective_block_table_entries", h.EffectiveBlockTableEntries);
        json.WriteBoolean("has_hm3w_header", h.HasHm3wHeader);
        json.WriteEndObject();
    }
}
