namespace OpenPackager.Msi.Building;

/// <summary>Keeps the actions of one sequence table in order and gives newly added actions free numbers.</summary>
public sealed class SequenceBuilder
{
    private sealed class Entry { public required string Action; public string? Condition; public int? Number; }

    private readonly List<Entry> entries = [];
    private readonly List<Entry> special = [];

    /// <summary>Adds an action whose number is already known.</summary>
    public void AddFixed(string action, string? condition, int number)
    {
        var entry = new Entry { Action = action, Condition = condition, Number = number };
        // Zero, negative and missing numbers are not part of the ordered run (-1 to -4 are the exit dialogs).
        if (number <= 0) { special.Add(entry); return; }
        var index = entries.FindIndex(e => e.Number > number);
        entries.Insert(index < 0 ? entries.Count : index, entry);
    }

    /// <summary>Places an action directly after (or before) another one. Returns false when the anchor is missing.</summary>
    public bool Add(string action, string? condition, string anchor, bool before = false)
    {
        var index = entries.FindIndex(e => e.Action == anchor);
        if (index < 0) return false;
        // Nothing may write to the installation script before the older version has been removed.
        if (!before && anchor == "InstallInitialize" && entries.FindIndex(index, e => e.Action == "RemoveExistingProducts") is var removal && removal > index
            && entries[(index + 1)..removal].All(e => movedBefore.Contains(e.Action) || e.Action is "InstallExecute" or "InstallExecuteAgain")) index = removal;
        // Several actions placed after the same anchor keep the order in which they were added.
        if (!before) { index++; while (index < entries.Count && entries[index].Number is null && !(movedBefore.Contains(entries[index].Action))) index++; }
        else movedBefore.Add(action);
        entries.Insert(index, new Entry { Action = action, Condition = condition });
        return true;
    }
    private readonly HashSet<string> movedBefore = [];

    public void AddLast(string action, string? condition) => entries.Add(new Entry { Action = action, Condition = condition });

    /// <summary>Adds something that must also hold for the action to run.</summary>
    public void Limit(string action, string condition)
    {
        foreach (var e in entries.Where(e => e.Action == action)) e.Condition = string.IsNullOrEmpty(e.Condition) ? condition : $"({e.Condition}) AND {condition}";
    }

    public IReadOnlyList<string> Actions => [.. entries.Select(e => e.Action)];

    /// <summary>Assigns numbers. Existing numbers only move when there is no room left between two neighbours.</summary>
    public IEnumerable<(string Action, string? Condition, int Number)> Build()
    {
        var previous = 0;
        for (var i = 0; i < entries.Count;)
        {
            if (entries[i].Number is { } number && number > previous) { previous = number; i++; continue; }
            if (entries[i].Number is not null) { entries[i].Number = ++previous; i++; continue; }
            var end = i;
            while (end < entries.Count && entries[end].Number is null) end++;
            var next = end < entries.Count ? entries[end].Number!.Value : previous + (end - i + 1) * 10;
            var step = Math.Max(1, (next - previous) / (end - i + 1));
            for (; i < end; i++) entries[i].Number = previous += step;
        }
        return entries.Concat(special).Select(e => (e.Action, e.Condition, e.Number!.Value));
    }
}
