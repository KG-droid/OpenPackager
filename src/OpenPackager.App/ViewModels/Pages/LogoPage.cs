using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using OpenPackager.Msix;

namespace OpenPackager.App.ViewModels.Pages;

/// <summary>One logo image as it will be in the package.</summary>
public sealed partial class LogoTile(string key, string label) : ObservableObject
{
    private const double Largest = 112;
    public string Key { get; } = key;
    public string Label { get; } = label;
    public byte[] Data { get; private set; } = [];
    [ObservableProperty] public partial Bitmap? Image { get; private set; }
    /// <summary>The user chose this image instead of the one made from the logo.</summary>
    [ObservableProperty] public partial bool IsOwn { get; private set; }
    [ObservableProperty] public partial string Size { get; private set; } = "";
    [ObservableProperty] public partial double Width { get; private set; } = 48;
    [ObservableProperty] public partial double Height { get; private set; } = 48;

    internal void Show(byte[] data, bool own)
    {
        IsOwn = own;
        if (data.AsSpan().SequenceEqual(Data)) return;
        Data = data;
        Image = data.Length > 0 ? new Bitmap(new MemoryStream(data)) : null;
        var (w, h) = Image?.PixelSize is { } size ? (size.Width, size.Height) : (0, 0);
        var scale = Math.Min(1, Largest / Math.Max(1, Math.Max(w, h)));
        (Size, Width, Height) = (w > 0 ? $"{w} x {h}" : "Missing", w > 0 ? w * scale : 48, h > 0 ? h * scale : 48);
    }
}

public sealed record LogoGroup(string Title, string Detail, IReadOnlyList<LogoTile> Tiles);

/// <summary>The application's logo: one picture that becomes the icon of the MSI and every logo size of the MSIX.</summary>
public sealed partial class LogoPage(WorkspaceViewModel workspace) : PageViewModel(workspace)
{
    public override string Key => "logo";
    public override string Title => "Logo";
    public override string Description => "Choose one picture. Every size Windows needs is made from it, and you can replace any of them.";
    public override string Icon => "Image";
    public override string Group => "Package";

    private static readonly (string Name, string Title, string Detail)[] Names =
    [
        ("Square44x44Logo", "App icon", "Start menu, taskbar, search and lists"), ("Square150x150Logo", "Medium tile", "Start menu tile in Windows 10"), ("Square71x71Logo", "Small tile", "Start menu tile in Windows 10"),
        ("Wide310x150Logo", "Wide tile", "Start menu tile in Windows 10"), ("Square310x310Logo", "Large tile", "Start menu tile in Windows 10"), ("StoreLogo", "Package logo", "The window that installs the package")
    ];

    private MsixDocument? Msix => Workspace.Document as MsixDocument;
    private MsiDocument? Msi => Workspace.Document as MsiDocument;
    public MsixSettings Settings => Model.Msix;
    public ProductInfo Product => Model.Product;
    public bool IsProject => Workspace.IsProject;
    public bool ShowIcon => Msix is null;
    /// <summary>An existing MSIX keeps its own sizes, which are replaced one by one.</summary>
    public bool ShowMsixSizes => Msi is null;

    public LogoTile Main { get; } = new("", "");
    [ObservableProperty] public partial IReadOnlyList<LogoTile> IconSizes { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<LogoGroup> Groups { get; private set; } = [];
    [ObservableProperty] public partial string Source { get; private set; } = "";
    [ObservableProperty] public partial string Advice { get; private set; } = "";
    [ObservableProperty] public partial bool OnDark { get; set; }
    [ObservableProperty] public partial bool NeedsTools { get; private set; }
    public bool HasLogo => Model.Msix.LogoPath.Length > 0;
    public bool HasOwnIcon => IsProject && Model.Product.IconPath.Length > 0 && HasLogo;
    public bool HasNoGroups => ShowMsixSizes && Groups.Count == 0;

    private int run;
    /// <summary>Completes when the previews are up to date.</summary>
    public Task Rendering { get; private set; } = Task.CompletedTask;

    public override void Activated() { NeedsTools = IsProject && !MsixAssets.CanIndex; Refresh(); }
    public override void ProjectChanged() { base.ProjectChanged(); if (IsCurrent) Refresh(); }

    private void Refresh() => Rendering = RefreshAsync(++run);

    private sealed record Picture(string Key, string Group, string Label, byte[] Data, bool Own);

    private async Task RefreshAsync(int current)
    {
        foreach (var name in (string[])[nameof(HasLogo), nameof(HasOwnIcon)]) OnPropertyChanged(name);
        var project = ProjectSerializer.Clone(Model);
        foreach (var i in project.LogoImages) i.SourcePath = Workspace.Paths.Resolve(i.SourcePath);
        (project.Msix.LogoPath, project.Product.IconPath) = (Workspace.Paths.Resolve(project.Msix.LogoPath), Workspace.Paths.Resolve(project.Product.IconPath));
        // Reads the open package, so it stays on this thread.
        var existing = Msix?.GetLogoFiles().Select(f => (f.Logo, f.File.Id, f.File.Name, Own: f.File.SourcePath.Length > 0, Path: Msix.ContentPath(f.File))).ToList();
        if (Msi is { } msi && project.Product.IconPath.Length == 0) project.Product.IconPath = msi.ExtractIcon() ?? "";
        var (main, icons, pictures, advice) = await Task.Run(() => Render(project, existing));
        if (current != run) return;

        Main.Show(main, false);
        Advice = advice;
        Source = HasLogo ? Model.Msix.LogoPath : Msix is not null ? "The logo in this package" : project.Product.IconPath.Length > 0 ? (IsProject ? Model.Product.IconPath : Model.Product.IconPath.Length > 0 ? Model.Product.IconPath : "The icon in this package") : "No logo yet. This one stands in for it.";
        if (IconSizes.Count != icons.Count) IconSizes = [.. icons.Select(i => new LogoTile(i.Key, i.Label))];
        foreach (var (tile, icon) in IconSizes.Zip(icons)) tile.Show(icon.Data, false);
        var tiles = Groups.SelectMany(g => g.Tiles).ToDictionary(t => t.Key);
        if (tiles.Count != pictures.Count || pictures.Any(p => !tiles.ContainsKey(p.Key)))
        {
            Groups = [.. pictures.GroupBy(p => p.Group).OrderBy(g => Array.FindIndex(Names, n => n.Name == g.Key) is >= 0 and var i ? i : 99)
                .Select(g => (g, Name: Names.FirstOrDefault(n => n.Name == g.Key))).Select(x => new LogoGroup(x.Name.Title ?? x.g.Key, x.Name.Detail ?? "", [.. x.g.Select(p => new LogoTile(p.Key, p.Label))]))];
            tiles = Groups.SelectMany(g => g.Tiles).ToDictionary(t => t.Key);
            OnPropertyChanged(nameof(HasNoGroups));
        }
        foreach (var p in pictures) tiles[p.Key].Show(p.Data, p.Own);
    }

    private (byte[] Main, List<Picture> Icons, List<Picture> Pictures, string Advice) Render(PackageProject project, List<(string Logo, string Id, string Name, bool Own, string? Path)>? existing)
    {
        try
        {
            if (existing is not null)
            {
                var files = existing.Select(f => new Picture(f.Id, f.Logo, Label(f.Name), f.Path is null ? [] : File.ReadAllBytes(f.Path), f.Own)).ToList();
                return (files.OrderByDescending(f => f.Data.Length).FirstOrDefault()?.Data ?? [], [], files, "");
            }
            using var logo = MsixAssets.LoadLogo(project);
            using var icon = project.Product.IconPath.Length > 0 ? LogoImages.Load(project.Product.IconPath) : null;
            var advice = "";
            if (project.Msix.LogoPath.Length + project.Product.IconPath.Length > 0 && Math.Max(logo.Width, logo.Height) < 256) advice = $"This picture is only {logo.Width} x {logo.Height} pixels, so the larger sizes will look blurry. 512 x 512 or more is best.";
            else if (Math.Abs(logo.Width - logo.Height) > Math.Max(logo.Width, logo.Height) / 20) advice = "This picture is not square. It is centred with empty space beside it.";
            var icons = ((int[])[16, 32, 48, 256]).Select(s => new Picture($"icon{s}", "", "", LogoImages.Render(icon ?? logo, s, s), false)).ToList();
            var pictures = Msi is not null ? [] : LogoImages.Sizes.Select(s => new Picture(s.Key, s.Name, s.Label, MsixAssets.Render(project, s, logo), project.LogoImages.Any(i => i.Size == s.Key))).ToList();
            return (LogoImages.Render(logo, 256, 256), icons, pictures, advice);
        }
        catch (Exception ex) when (ex is BuildException or IOException or UnauthorizedAccessException) { return ([], [], [], ex.Message); }
    }

    // "Square44x44Logo.targetsize-24_altform-unplated.png" says what it is for between the first and the last dot.
    private static string Label(string file)
    {
        var parts = file.Split('.');
        if (parts.Length < 3) return "Standard";
        return string.Join(", ", string.Join(' ', parts[1..^1]).Split('_').Select(q => q.Split('-', 2) switch
        {
            ["scale", var s] => s + "%", ["targetsize", _] => "Taskbar and lists", ["altform", "unplated"] => "dark theme", ["altform", "lightunplated"] => "light theme", ["contrast", var c] => $"contrast {c}", _ => q
        }));
    }

    // ---- Choosing ------------------------------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task Choose()
    {
        if ((await Shell.PickFilesAsync("Choose the logo", false, FileKind.Logo)).FirstOrDefault() is { } path) await UseAsync(path);
    }

    /// <summary>Makes everything from a picture.</summary>
    public async Task UseAsync(string path)
    {
        if (!await Shell.RunAsync("Reading the picture", (_, _) => Task.Run(() => { using var _ = LogoImages.Load(path); }))) return;
        if (Msix is { } document)
        {
            var targets = document.GetLogoFiles().Select(f => (f.Logo, f.File, Path: document.ContentPath(f.File))).ToList();
            var made = new List<(FileItem File, string Path)>();
            if (!await Shell.RunAsync("Making the logo sizes", (_, c) => Task.Run(() =>
            {
                using var logo = LogoImages.Load(path);
                foreach (var (name, file, content) in targets)
                {
                    c.ThrowIfCancellationRequested();
                    if (content is null) continue;
                    int width, height;
                    using (var old = LogoImages.Load(content)) (width, height) = (old.Width, old.Height);
                    made.Add((file, Store(LogoImages.Render(logo, width, height, name.Contains("Tile") || name.StartsWith("Wide") || name.StartsWith("Square") && !name.StartsWith("Square44") ? Settings.LogoSpacing : 0))));
                }
            }, c))) return;
            foreach (var (file, image) in made) (file.SourcePath, file.Size) = (image, new FileInfo(image).Length);
        }
        else if (Msi is not null) Model.Product.IconPath = Workspace.Relative(path);
        else Model.Msix.LogoPath = Workspace.Relative(path);
        Refresh();
    }

    /// <summary>Keeps a generated image where it survives a crash, so recovered work still finds it.</summary>
    private static string Store(byte[] image)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPackager", "logos")).FullName;
        var path = Path.Combine(folder, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image))[..24] + ".png");
        if (!File.Exists(path)) File.WriteAllBytes(path, image);
        return path;
    }

    [RelayCommand] private void RemoveLogo() { Model.Msix.LogoPath = ""; Refresh(); }

    [RelayCommand]
    private async Task ChooseIcon()
    {
        if ((await Shell.PickFilesAsync("Choose the icon for the MSI", false, FileKind.Logo)).FirstOrDefault() is { } path) { Model.Product.IconPath = Workspace.Relative(path); Refresh(); }
    }
    [RelayCommand] private void ResetIcon() { Model.Product.IconPath = ""; Refresh(); }

    [RelayCommand]
    private async Task Replace(LogoTile tile)
    {
        if ((await Shell.PickFilesAsync($"Choose the {tile.Size} image", false, FileKind.Logo)).FirstOrDefault() is { } path) await ReplaceWithAsync(tile, path);
    }

    public async Task ReplaceWithAsync(LogoTile tile, string path)
    {
        byte[] image = [];
        var (width, height) = (tile.Image?.PixelSize.Width ?? 0, tile.Image?.PixelSize.Height ?? 0);
        if (!await Shell.RunAsync("Reading the picture", (_, _) => Task.Run(() => { using var picture = LogoImages.Load(path); image = LogoImages.Render(picture, width > 0 ? width : picture.Width, height > 0 ? height : picture.Height); }))) return;
        if (Msix is not null) { if (Model.Files.FirstOrDefault(f => f.Id == tile.Key) is { } file) (file.SourcePath, file.Size) = (Store(image), image.Length); }
        else if (Model.LogoImages.FirstOrDefault(i => i.Size == tile.Key) is { } own) own.SourcePath = Workspace.Relative(path);
        else Model.LogoImages.Add(new() { Id = tile.Key, Size = tile.Key, SourcePath = Workspace.Relative(path) });
        Refresh();
    }

    [RelayCommand]
    private void Reset(LogoTile tile)
    {
        if (Msix is not null) { if (Model.Files.FirstOrDefault(f => f.Id == tile.Key) is { IsImported: true } file) file.SourcePath = ""; }
        else if (Model.LogoImages.FirstOrDefault(i => i.Size == tile.Key) is { } own) Model.LogoImages.Remove(own);
        Refresh();
    }

    [RelayCommand]
    private async Task SaveCopy(LogoTile tile)
    {
        if (tile.Data.Length > 0 && await Shell.PickSaveAsync("Save the image", $"Logo {tile.Size.Replace(" ", "")}.png", FileKind.Png) is { } path) await File.WriteAllBytesAsync(path, tile.Data);
    }

    [RelayCommand] private void GetTools() => Workspace.NavigateTo("signing");
}
