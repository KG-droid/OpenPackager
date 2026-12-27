using System.Globalization;
using System.Text;
using Avalonia.Media;

namespace OpenPackager.Popup.Ui;

/// <summary>How a piece of the message looks. Without a size or colour it has those of the card.</summary>
public readonly record struct RichTextStyle(bool Bold, bool Italic, double? Size, Color? Color);

public sealed record RichTextRun(string Text, RichTextStyle Style);

/// <summary>
/// The text of a message with its marks: [b], [i], [size=14] and [color=#C42B1C], each with an end such as [/b]. The same ones as in SuiteCreator.
/// [[ stands for a bracket. Brackets around anything else, such as [ProductName], are ordinary text.
/// </summary>
public static class RichText
{
    public const double SmallestSize = 6, LargestSize = 72;
    private static readonly string[] Names = ["[ProductName]", "[ProductVersion]"];

    public static List<RichTextRun> Parse(string? markup)
    {
        var runs = new List<RichTextRun>();
        var open = new List<(string Tag, RichTextStyle Before)>();
        var (style, text) = (default(RichTextStyle), new StringBuilder());
        markup ??= "";
        for (var i = 0; i < markup.Length; i++)
        {
            if (markup[i] == '[')
            {
                if (i + 1 < markup.Length && markup[i + 1] == '[') { text.Append('['); i++; continue; }
                var end = markup.IndexOf(']', i);
                var tag = end < 0 ? "" : markup[(i + 1)..end].Trim().ToLowerInvariant();
                if (tag.StartsWith('/') && open.FindLastIndex(o => o.Tag == tag[1..]) is var at and >= 0)
                {
                    Flush();
                    style = open[at].Before;
                    open.RemoveRange(at, open.Count - at);
                    i = end;
                    continue;
                }
                if (Apply(tag, style) is { } next)
                {
                    Flush();
                    open.Add((tag.Split('=')[0], style));
                    style = next;
                    i = end;
                    continue;
                }
            }
            text.Append(markup[i]);
        }
        Flush();
        return runs;

        void Flush() { if (text.Length > 0) runs.Add(new(text.ToString(), style)); text.Clear(); }
    }

    private static RichTextStyle? Apply(string tag, RichTextStyle style) => tag.Split('=', 2) switch
    {
        ["b"] => style with { Bold = true },
        ["i"] => style with { Italic = true },
        ["size", var value] when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) && size > 0 => style with { Size = Math.Clamp(size, SmallestSize, LargestSize) },
        ["color", var value] when Color.TryParse(value, out var color) => style with { Color = color },
        _ => null
    };

    public static string Serialize(IEnumerable<RichTextRun> runs)
    {
        var (result, open) = (new StringBuilder(), new List<string>());
        foreach (var run in runs.Where(r => r.Text.Length > 0))
        {
            var wanted = Tags(run.Style).ToList();
            var keep = open.TakeWhile(wanted.Contains).Count();
            Close(keep);
            foreach (var tag in wanted.Except(open).ToList()) { result.Append('[').Append(tag).Append(']'); open.Add(tag); }
            for (var i = 0; i < run.Text.Length; i++)
                result.Append(run.Text[i] == '[' && !Names.Any(n => string.CompareOrdinal(run.Text, i, n, 0, n.Length) == 0) ? "[[" : run.Text[i].ToString());
        }
        Close(0);
        return result.ToString();

        void Close(int keep) { for (var i = open.Count - 1; i >= keep; i--) { result.Append("[/").Append(open[i].Split('=')[0]).Append(']'); open.RemoveAt(i); } }
        static IEnumerable<string> Tags(RichTextStyle style)
        {
            if (style.Color is { } c) yield return $"color=#{c.R:X2}{c.G:X2}{c.B:X2}";
            if (style.Size is { } size) yield return "size=" + size.ToString("0.##", CultureInfo.InvariantCulture);
            if (style.Bold) yield return "b";
            if (style.Italic) yield return "i";
        }
    }

    /// <summary>The message as it is shown, with the product's name and version. A name keeps the look of its first character, and brackets in it mean nothing.</summary>
    public static List<RichTextRun> Fill(string markup, string productName, string productVersion)
    {
        var runs = Parse(markup);
        foreach (var (name, value) in new[] { (Names[0], productName), (Names[1], productVersion) })
            for (var from = 0; string.Concat(runs.Select(r => r.Text)).IndexOf(name, from, StringComparison.Ordinal) is var at and >= 0; from = at + value.Length)
            {
                var (next, position) = (new List<RichTextRun>(), 0);
                foreach (var run in runs)
                {
                    var (start, end) = (position, position + run.Text.Length);
                    position = end;
                    var before = run.Text[..Math.Clamp(at - start, 0, run.Text.Length)];
                    var after = run.Text[Math.Clamp(at + name.Length - start, 0, run.Text.Length)..];
                    var here = at >= start && at < end ? value : "";
                    if (before.Length + here.Length + after.Length > 0) next.Add(run with { Text = before + here + after });
                }
                runs = next;
            }
        return runs;
    }
}
