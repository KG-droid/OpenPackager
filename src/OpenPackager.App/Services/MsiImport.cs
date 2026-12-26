using OpenPackager.Core.Services;
using OpenPackager.Msi;

namespace OpenPackager.App.Services;

/// <summary>Turns an MSI made with any tool into a project in a folder of the user's choice.</summary>
public static class MsiImport
{
    /// <summary>Returns the project's path, or null when the user cancelled or it failed.</summary>
    public static async Task<string?> RunAsync(IShell shell, Func<MsiDocument> open, bool dispose)
    {
        if (await shell.PickFolderAsync("Choose a folder for the project and its files") is not { } folder) return null;
        if (Directory.EnumerateFileSystemEntries(folder).Any() && await shell.AskAsync("This folder is not empty", "Files with the same names will be replaced.", "Use this folder", "Cancel") != 0) return null;
        var path = "";
        var notes = new List<string>();
        if (!await shell.RunAsync("Importing the MSI", (_, c) => Task.Run(() =>
        {
            var msi = open();
            try
            {
                var project = msi.ConvertToProject(folder, c, notes);
                path = Path.Combine(folder, Names.FileSystemSafe(project.Product.Name) + ProjectSerializer.Extension);
                ProjectSerializer.Save(project, path);
                if (notes.Count > 0) File.WriteAllLines(Path.Combine(folder, "Import notes.txt"), notes);
            }
            finally { if (dispose) msi.Dispose(); }
        }, c))) return null;
        var text = $"The files and settings are in\n{folder}";
        if (notes.Count > 0) text += $"\n\nPlease check:\n\n{string.Join("\n\n", notes)}\n\nThis list is also in \"Import notes.txt\" in that folder.";
        return await shell.AskAsync("Project created", text, "Open the project", "Not now") == 0 ? path : null;
    }
}
