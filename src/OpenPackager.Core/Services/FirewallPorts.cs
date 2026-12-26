namespace OpenPackager.Core.Services;

/// <summary>Reads port lists such as "80, 443, 5000-5010".</summary>
public static class FirewallPorts
{
    /// <summary>The ranges in the text, or null when it is not a valid list. An empty text means every port and gives an empty list.</summary>
    public static IReadOnlyList<(int From, int To)>? Parse(string text)
    {
        var ranges = new List<(int, int)>();
        foreach (var part in text.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2 || !ushort.TryParse(ends[0], out var from) || !ushort.TryParse(ends[^1], out var to) || from == 0 || to < from) return null;
            ranges.Add((from, to));
        }
        return ranges;
    }

    /// <summary>The list as the firewall takes it. Unlike <see cref="Parse"/> this allows properties such as [HTTP_PORT], whose value is only known during setup.</summary>
    public static string? Normalize(string text)
    {
        var parts = text.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(p => System.Text.RegularExpressions.Regex.IsMatch(p, @"^\[[A-Za-z_][\w.]*\]$") ? p : Parse(p) is { } range ? Format(range) : null).ToList();
        return parts.Contains(null) ? null : string.Join(',', parts);
    }

    public static string Format(IEnumerable<(int From, int To)> ranges) => string.Join(',', ranges.Select(r => r.From == r.To ? $"{r.From}" : $"{r.From}-{r.To}"));
}
