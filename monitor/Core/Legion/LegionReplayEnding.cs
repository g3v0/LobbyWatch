using System.Buffers.Binary;

namespace LobbyWatch.Replays;

// The two supported Team OZE releases use h00K for West and h05K for East.
// Keep offsets into already-framed commands. Only king references are needed
// when replaying selection changes after the complete unit-type table is known.
internal sealed class LegionReplayEnding(byte[] frames)
{
    readonly record struct Selection(long Time, int Player, int Action, int Mode, int Offset, int Count);

    readonly record struct SpanHeld(ulong King, int Player, long Start, long Stop);

    readonly Dictionary<ulong, int> kings = [];
    readonly List<Selection> selections = [];
    readonly List<(long Time, ulong Thread, uint Step)> resumes = [];
    readonly List<(long Time, int Player, string Vote)> votes = [];
    const int MaxEvents = 250000;
    bool incomplete;

    public void Unit(uint type, ulong unit)
    {
        int side = type switch
        {
            0x6830304b => 0,
            0x6830354b => 1,
            _ => -1,
        };
        if (side < 0)
            return;
        if (kings.Count == 2 && !kings.ContainsKey(unit))
            incomplete = true;
        if (!incomplete && kings.TryGetValue(unit, out int previous) && previous != side)
            incomplete = true;
        if (!incomplete)
            kings[unit] = side;
    }

    public void Select(long time, int player, int action, int mode, int offset, int count)
    {
        if (selections.Count == MaxEvents)
            incomplete = true;
        if (!incomplete)
            selections.Add(new(time, player, action, mode, offset, count));
    }

    public void Resume(long time, ulong thread, uint step)
    {
        if (resumes.Count == MaxEvents)
            incomplete = true;
        if (!incomplete)
            resumes.Add((time, thread, step));
    }

    public void Command(long time, int player, string text)
    {
        string word = text.Trim()
            .Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()
            ?.ToLowerInvariant()
            ?? "";
        if (word is not ("-ff" or "-draw"))
            return;
        if (votes.Count == 10000)
            incomplete = true;
        if (!incomplete && (votes.Count == 0 || votes[^1] != (time, player, word)))
            votes.Add((time, player, word));
    }

    (long? Death, List<long> Draws) Routines(long duration)
    {
        long? death = null;
        List<long> draws = [];
        foreach (var thread in resumes.Where(r => r.Time >= duration - 150000).GroupBy(r => r.Thread))
        {
            var steps = thread.DistinctBy(r => r.Step).OrderBy(r => r.Step).ToArray();
            if (steps.Length < 2 || steps[0].Step != 1 || steps[^1].Step != steps.Length)
                continue;
            var gaps = steps.Skip(1).Zip(steps, (b, a) => b.Time - a.Time).ToArray();
            if (
                gaps.Length >= 3
                && gaps[0] is >= 50 and <= 1200
                && gaps[1] is >= 1900 and <= 2700
                && gaps[2] is >= 1900 and <= 2700
                && (gaps.Length < 4 || gaps[3] is >= 900 and <= 1700)
                && (gaps.Length < 5 || gaps[4] is >= 4900 and <= 6000)
            )
                death = Math.Max(death ?? 0, steps[0].Time);
            else if (
                gaps.Length <= 4
                && gaps[0] is >= 900 and <= 1500
                && (gaps.Length < 2 || gaps[1] is >= 4900 and <= 6000)
            )
                draws.Add(steps[0].Time);
        }
        return (death, draws);
    }

    public ReplayOutcomeEvidence? Resolve(
        long duration,
        IReadOnlyList<ReplaySlot> slots,
        IReadOnlyList<ReplayLeave> leaves
    )
    {
        if (incomplete || kings.Values.Distinct().Count() != kings.Count)
            return null;
        var humans = slots.Where(s => s.Occupied && !s.Computer && s.Color < 8 && s.Team == s.Color / 4).ToArray();
        if (
            humans.Select(p => p.PlayerId).Distinct().Count() != humans.Length
            || humans.Select(p => p.Team).Distinct().Count() != 2
        )
            return null;
        var teams = humans.ToDictionary(s => s.PlayerId, s => s.Team);
        var left = leaves.GroupBy(l => l.PlayerId).ToDictionary(g => g.Key, g => g.Min(l => l.Milliseconds));
        var (death, drawStarts) = Routines(duration);
        Dictionary<(int Player, int Group), HashSet<ulong>> groups = [];
        Dictionary<(int Player, ulong King), long> held = [];
        Dictionary<ulong, long> lastSelected = [];
        List<(ulong King, long Time)> removals = [];
        List<SpanHeld> spans = [];
        foreach (var tick in selections.GroupBy(s => s.Time))
        {
            var busy = tick.Where(s => s.Action == 0x18 || s.Action == 0x16 && s.Mode == 1)
                .Select(s => s.Player)
                .ToHashSet();
            // At a shared timestamp, assignments precede manual changes, then group recalls.
            foreach (
                var s in tick.OrderBy(s =>
                    s.Action switch
                    {
                        0x17 => 0,
                        0x16 => 1,
                        _ => 2,
                    }
                )
            )
            {
                HashSet<ulong> selected = [];
                for (int i = 0; i < s.Count; i++)
                {
                    ulong unit = BinaryPrimitives.ReadUInt64LittleEndian(frames.AsSpan(s.Offset + i * 8));
                    if (kings.ContainsKey(unit))
                        selected.Add(unit);
                }
                if (s.Action == 0x17)
                {
                    groups[(s.Player, s.Mode)] = selected;
                    continue;
                }
                bool group = s.Action == 0x18;
                if (group)
                    selected = groups.GetValueOrDefault((s.Player, s.Mode)) ?? [];
                foreach (ulong king in kings.Keys)
                {
                    bool present = selected.Contains(king);
                    if (!group && !present)
                        continue;
                    var key = (s.Player, king);
                    if (present && (group || s.Mode == 1))
                    {
                        held.TryAdd(key, s.Time);
                        lastSelected[king] = s.Time;
                    }
                    else
                    {
                        if (held.Remove(key, out long start))
                            spans.Add(new(king, s.Player, start, s.Time));
                        if (!group && !busy.Contains(s.Player) && s.Time >= duration - 45000)
                            removals.Add((king, s.Time));
                    }
                }
            }
        }
        var dead = removals.Where(r => lastSelected.GetValueOrDefault(r.King) <= r.Time).ToArray();
        if (death is long at && dead.Any(r => Math.Abs(r.Time - at) <= 1500))
            dead = dead.Where(r => Math.Abs(r.Time - at) <= 1500).ToArray();
        var stripped = dead.Select(r => r.King).Distinct().ToArray();
        if (stripped.Length == 1)
        {
            int loser = kings[stripped[0]];
            return new(
                1 - loser,
                false,
                $"Legion king death: the {(loser == 0 ? "West" : "East")} king was removed from selection near the end and never selected again."
            );
        }

        var forfeits = new List<int>();
        foreach (
            var team in votes.Where(v => v.Vote == "-ff" && teams.ContainsKey(v.Player)).GroupBy(v => teams[v.Player])
        )
        {
            long last = team.Max(v => v.Time);
            int voters = team.Where(v => v.Time >= last - 150000).Select(v => v.Player).Distinct().Count();
            int present = humans.Count(p =>
                p.Team == team.Key && left.GetValueOrDefault(p.PlayerId, duration + 1) >= last - 1000
            );
            if (
                last >= duration - 60000
                && (voters >= 2 && voters >= Math.Min(3, present) || present == 1 && voters > 0)
            )
                forfeits.Add(team.Key);
        }
        if (forfeits.Count == 1 && stripped.Length < 2)
            return new(
                1 - forfeits[0],
                false,
                $"Legion forfeit: team {forfeits[0] + 1} met the replay ending vote threshold."
            );
        if (death is long startDeath && stripped.Length == 0)
        {
            spans.AddRange(
                held.Select(h => new SpanHeld(
                    h.Key.King,
                    h.Key.Player,
                    h.Value,
                    left.GetValueOrDefault(h.Key.Player, duration)
                ))
            );
            var survivors = spans
                .Where(s => s.Start <= startDeath - 500 && s.Stop >= startDeath + 2500)
                .Select(s => s.King)
                .Distinct()
                .ToArray();
            if (survivors.Length == 1)
                return new(
                    kings[survivors[0]],
                    false,
                    "Legion surviving king remained selected through the king-death routine."
                );
        }
        var drawVotes = votes
            .Where(v => v.Vote == "-draw" && teams.ContainsKey(v.Player) && v.Time >= duration - 60000)
            .ToArray();
        if (death == null && drawVotes.Length > 0)
        {
            long last = drawVotes.Max(v => v.Time);
            // Both timestamps are on the replay clock. An exit in the deciding
            // vote's tick or during the transition to the scoreboard is ambiguous.
            long? start = drawStarts
                .Where(t => t - last is >= -50 and <= 1000)
                .Select(t => (long?)Math.Min(t, last))
                .Min();
            if (start != null || drawVotes.Select(v => v.Player).Distinct().Count() >= 3 && last >= duration - 20000)
                return new(null, true, "Legion draw: closing draw votes and ending timing match the draw pattern.")
                {
                    DrawCutoffMilliseconds = start,
                };
        }
        return null;
    }
}
