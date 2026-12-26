using Avalonia.Media;

namespace OpenPackager.Popup.Ui;

/// <summary>The icons that can stand beside the action. All are drawn on a 24 by 24 grid.</summary>
public static class WarningIcons
{
    public const string Default = "Update";

    private static readonly Dictionary<string, string> Shapes = new()
    {
        ["Update"] = "M12,4 A8,8 0 0 1 19.4,9 M20,4 V9 H15 M12,20 A8,8 0 0 1 4.6,15 M4,20 V15 H9",
        ["Download"] = "M12,4 V15 M7,10.5 L12,15.5 L17,10.5 M5,20 H19",
        ["Upgrade"] = "M12,17 V6 M7.5,10.5 L12,6 L16.5,10.5 M4,3 H20 V21 H4 Z",
        ["Package"] = "M12,3 L20,7.5 V16.5 L12,21 L4,16.5 V7.5 Z M4,7.5 L12,12 L20,7.5 M12,12 V21",
        ["Restore"] = "M5,8 H14 A5.5,5.5 0 0 1 14,19 H8 M9,4 L5,8 L9,12",
        ["Security"] = "M12,3 L19,6 V11 C19,15.5 16,19.2 12,21 C8,19.2 5,15.5 5,11 V6 Z M9,12 L11.2,14.2 L15.2,10",
        ["Network"] = "M3,9.5 A13,13 0 0 1 21,9.5 M6.2,13 A8.5,8.5 0 0 1 17.8,13 M9.3,16.4 A4,4 0 0 1 14.7,16.4 M12,19.6 V19.7",
        ["Settings"] = "M4,7 H13 M17,7 H20 M4,17 H7 M11,17 H20 M15,4.8 A2.2,2.2 0 1 1 14.99,4.8 M9,14.8 A2.2,2.2 0 1 1 8.99,14.8",
        ["Warning"] = "M12,4 L21,20 H3 Z M12,10 V14.5 M12,17.2 V17.3"
    };

    public static IReadOnlyList<string> Names { get; } = [.. Shapes.Keys];
    public static Geometry Find(string name) => Geometry.Parse(Shapes.GetValueOrDefault(name) ?? Shapes[Default]);
}
