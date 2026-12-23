using System.Text;
using System.Text.Json;

namespace LobbyWatch;

public sealed record SettingsLoadResult(Settings Value, string? Error)
{
    public bool Missing { get; init; }
}

/// <summary>Bounded settings reads and durable replacement. Recovery never overwrites the original.</summary>
public sealed class SettingsStore(string path)
{
    const int MaximumBytes = 256 * 1024;

    public SettingsLoadResult Load()
    {
        try
        {
            using var file = StoredFile.OpenReadIfPresent(path);
            if (file == null)
                return new(new Settings(), null) { Missing = true };
            if (file.Length > MaximumBytes)
                throw new InvalidDataException("Settings exceed the size limit.");
            byte[] bytes = new byte[checked((int)file.Length)];
            file.ReadExactly(bytes);
            ReadOnlySpan<byte> json = bytes;
            ReadOnlySpan<byte> preamble = Encoding.UTF8.Preamble;
            if (json.StartsWith(preamble))
                json = json[preamble.Length..];
            var value = JsonSerializer.Deserialize<Settings>(json, Json.Options)
                ?? throw new InvalidDataException("Settings must be a JSON object.");
            return new(value.Normalize(), null);
        }
        catch (Exception error)
            when (error is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new(
                new Settings
                {
                    MonitoringEnabled = false,
                    CheckAppUpdates = false,
                    Observation = new() { MenuTransport = MenuTransportKind.Disabled },
                },
                "Settings could not be loaded. Monitoring is paused; open Settings to review. " + error.Message
            );
        }
    }

    public void Save(Settings value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value.DeepClone(), Json.Options);
        if (bytes.Length > MaximumBytes)
            throw new InvalidDataException("Settings exceed the size limit.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        StoredFile.WriteWithBackup(path, bytes);
    }
}
