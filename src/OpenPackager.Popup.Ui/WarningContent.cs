using Avalonia.Media.Imaging;

namespace OpenPackager.Popup.Ui;

/// <summary>A program that is running and that the installation affects.</summary>
public sealed record AffectedProgram(string Name, Bitmap? Icon);

/// <summary>Everything the card shows.</summary>
public sealed record WarningContent
{
    public string ProductName { get; init; } = "";
    public string Version { get; init; } = "";
    public Bitmap? ProductIcon { get; init; }
    /// <summary>Shown on the tab at the side. There is no tab without it.</summary>
    public Bitmap? CompanyLogo { get; init; }
    /// <summary>Color of the tab and the buttons, such as #255FD9.</summary>
    public string Accent { get; init; } = "";
    /// <summary>With the marks of <see cref="RichText"/>, [ProductName] and [ProductVersion].</summary>
    public string Message { get; init; } = "";
    /// <summary>What is about to happen in one word, such as Update.</summary>
    public string Action { get; init; } = "Update";
    public string Icon { get; init; } = "";
    public int Minutes { get; init; } = 15;
    /// <summary>Whether the installation goes ahead when nobody answers. Otherwise it stops and asks again another time.</summary>
    public bool ContinuesByItself { get; init; } = true;
    /// <summary>On how many days a later time on the same day can still be chosen, with today. None when it is 0.</summary>
    public int DaysLeft { get; init; }
    public IReadOnlyList<AffectedProgram> Programs { get; init; } = [];
}
