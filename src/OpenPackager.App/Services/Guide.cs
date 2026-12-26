using System.Text.RegularExpressions;

namespace OpenPackager.App.Services;

/// <summary>One section of the guide. <see cref="Text"/> is Markdown with paragraphs, lists, bold and code.</summary>
public sealed record GuideTopic(string Key, string Title, string Group, string Text);
public sealed record GuideGroup(string Name, IReadOnlyList<GuideTopic> Topics);

/// <summary>The written guide, which is docs/guide.md built into the app.</summary>
public static partial class Guide
{
    public static IReadOnlyList<GuideTopic> Topics { get; } = Read();
    public static GuideTopic? Find(string? key) => Topics.FirstOrDefault(t => t.Key == key);

    public static IReadOnlyList<GuideGroup> Search(string words)
    {
        var wanted = words.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return [.. Topics.Where(t => wanted.All(w => t.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase) || t.Text.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .GroupBy(t => t.Group).Select(g => new GuideGroup(g.Key, [.. g]))];
    }

    private static List<GuideTopic> Read()
    {
        using var reader = new StreamReader(typeof(Guide).Assembly.GetManifestResourceStream("guide.md")!);
        var (result, group) = (new List<GuideTopic>(), "");
        foreach (var part in Part().Split(reader.ReadToEnd().ReplaceLineEndings("\n")))
        {
            if (part.StartsWith("# ", StringComparison.Ordinal)) group = part[2..].Trim();
            else if (Head().Match(part) is { Success: true } head) result.Add(new(head.Groups[2].Value, head.Groups[1].Value, group, part[head.Length..].Trim()));
        }
        return result;
    }

    [GeneratedRegex(@"^(?=##? )", RegexOptions.Multiline)] private static partial Regex Part();
    [GeneratedRegex(@"^## (.+?) <!-- (\S+) -->\n")] private static partial Regex Head();
}
