namespace LobbyWatch;

// Schedules govern network requests only. They must never set the validity of publisher evidence.
public readonly record struct CheckSchedule(int Minutes, int DefaultMinutes, int Minimum, int Maximum = 1440)
{
    static readonly int[] presets = [0, 5, 10, 15, 30, 60, 120, 180, 360, 720, 1440, 2880, 4320, 10080];
    public static CheckSchedule Application => new(1440, 1440, 360, 10080);
    public static CheckSchedule Signed => new(30, 30, 15);
    public static CheckSchedule GitHub => new(30, 30, 5);
    public static CheckSchedule Patch => new(0, 0, 60);
    public static CheckSchedule Hive => new(0, 0, 360);
    public static CheckSchedule Community => new(360, 360, 60);
    public bool Manual => Minutes == 0;
    public bool IsDefault => Minutes == DefaultMinutes;

    public CheckSchedule Select(int minutes) =>
        minutes == 0 || minutes >= Minimum && minutes <= Maximum && presets.Contains(minutes)
            ? this with
            {
                Minutes = minutes,
            }
            : throw new ArgumentOutOfRangeException(nameof(minutes));

    public IEnumerable<CheckSchedule> Choices()
    {
        foreach (var value in presets)
            if (value == 0 || value >= Minimum && value <= Maximum)
                yield return Select(value);
    }

    public string Label =>
        Minutes switch
        {
            0 => "Manual",
            60 => "Every hour",
            1440 => "Daily",
            < 60 => $"Every {Minutes} min",
            < 1440 => $"Every {Minutes / 60} hours",
            _ => $"Every {Minutes / 1440} days",
        };

    public override string ToString() => IsDefault ? Label + " (default)" : Label;

    public DateTime? Next(DateTime last, DateTime retry = default)
    {
        if (Manual)
            return null;
        var next = last == default || last > DateTime.UtcNow ? default : last.AddMinutes(Minutes);
        return retry > next ? retry : next;
    }

    public static string Describe(DateTime? next, bool monitoring = true) =>
        next == null ? "Manual"
        : !monitoring ? "Monitoring paused"
        : next <= DateTime.UtcNow ? "Due now"
        : next.Value.ToLocalTime().ToString("g");
}
