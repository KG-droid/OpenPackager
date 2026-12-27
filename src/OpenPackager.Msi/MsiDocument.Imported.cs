using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi.Building;

namespace OpenPackager.Msi;

public sealed partial class MsiDocument
{
    /// <summary>Gives a project what is in tables that a project does not write, in the way that a project does it.</summary>
    private void ConvertImported(PackageProject project, string folder, ICollection<string>? notes)
    {
        foreach (var type in project.FileAssociations.Where(a => a.Imported?.Has("Extension") == true).ToList())
        {
            if (type.FileId.Length == 0) { project.FileAssociations.Remove(type); notes?.Add($"The file type .{type.Extension} was left out, because no file of the package opens it."); continue; }
            var rows = type.Imported!.Rows;
            if (type.ProgId.Length == 0) type.ProgId = Names.MsiIdentifier($"{project.Product.Name}.{type.Extension}").Replace('_', '.');
            if (rows.FirstOrDefault(r => r.Table == "ProgId" && r["ProgId"] == type.ProgId)?["Icon_"] is { } icon) AddIcon(type, icon);
            // Actions other than opening, such as printing. A project has them as registry values.
            var main = MsiGenerator.MainVerb(rows);
            foreach (var verb in rows.Where(r => r.Table == "Verb" && r != main))
            {
                var key = $"{type.ProgId}\\shell\\{verb["Verb"]}";
                Value(type, key + "\\command", "", $"\"[#{type.FileId}]\" {verb["Argument"]}".Trim());
                if (verb["Command"] is { } text) Value(type, key, "", text);
            }
        }

        foreach (var library in project.ComLibraries.Where(c => c.Imported is not null).ToList())
        {
            project.ComLibraries.Remove(library);
            var name = project.Files.FirstOrDefault(f => f.Id == library.FileId)?.Name ?? library.FileId;
            if (database.ReadTable("MsiAssembly").Any(r => r.Text("Component_") == library.ComponentId)) { notes?.Add($"The COM classes of the .NET library '{name}' were left out. Add it on the COM libraries page."); continue; }
            foreach (var row in library.Imported!.Rows) ConvertClass(library, row);
            // Finding out what a library registers means running it, which importing a package should not do.
            notes?.Add($"The COM classes of '{name}' are now on the Registry page." + (library.Imported.Has("TypeLib") ? " Its type library was left out." : ""));
        }

        void ConvertClass(ComLibraryItem library, ImportedRow row)
        {
            switch (row.Table)
            {
                case "Class":
                    var key = "CLSID\\" + row["CLSID"];
                    if (row["Description"] is { } title) Value(library, key, "", title);
                    Value(library, $"{key}\\{row["Context"]}", "", row["Context"]!.StartsWith("LocalServer", StringComparison.OrdinalIgnoreCase) ? $"\"[#{library.FileId}]\" {row["Argument"]}".Trim() : $"[#{library.FileId}]");
                    if (row["ProgId_Default"] is { } main)
                    {
                        Value(library, key + "\\ProgID", "", main);
                        if (library.Imported!.Rows.FirstOrDefault(r => r.Table == "ProgId" && r["ProgId_Parent"] == main)?["ProgId"] is { } general) Value(library, key + "\\VersionIndependentProgID", "", general);
                    }
                    if (row["AppId_"] is { } application) Value(library, key, "AppID", application);
                    break;
                case "ProgId":
                    var name = row["ProgId"]!;
                    if (row["Description"] is { } text) Value(library, name, "", text);
                    var parent = row["ProgId_Parent"];
                    var id = row["Class_"] ?? library.Imported!.Rows.FirstOrDefault(r => r.Table == "ProgId" && r["ProgId"] == parent)?["Class_"];
                    if (id is not null) Value(library, name + "\\CLSID", "", id);
                    if (parent is not null) Value(library, name + "\\CurVer", "", parent);
                    break;
                case "AppId":
                    var app = "AppID\\" + row["AppId"];
                    foreach (var column in (string[])["RemoteServerName", "LocalService", "ServiceParameters", "DllSurrogate"]) if (row[column] is { } value) Value(library, app, column, value);
                    if (row["ActivateAtStorage"] == "1") Value(library, app, "ActivateAtStorage", "Y");
                    if (row["RunAsInteractiveUser"] == "1") Value(library, app, "RunAs", "Interactive User");
                    break;
            }
        }

        void Value(PackageItem owner, string key, string name, string value)
        {
            if (project.Registry.Any(r => r.Root == RegistryRoot.ClassesRoot && r.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return;
            project.Registry.Add(new() { Id = Names.UniqueId("Class", project.Registry.Select(r => r.Id)), Root = RegistryRoot.ClassesRoot, Key = key, Name = name, Value = value, FeatureId = owner.FeatureId });
        }

        // Windows Installer keeps such icons itself. In a project they are files next to the program.
        void AddIcon(FileAssociationItem type, string icon)
        {
            var temporary = Path.Combine(work, "type-icon");
            if (!database.ExtractStream("SELECT `Data` FROM `Icon` WHERE `Name` = ?", temporary, icon)) return;
            var program = project.Files.First(f => f.Id == type.FileId);
            using (var file = File.OpenRead(temporary))
            {
                // Tools often take the icons out of the program itself, or put a whole program there.
                if (file.ReadByte() == 'M') { type.IconIndex = int.TryParse(type.Imported!.Rows.First(r => r.Table == "ProgId")["IconIndex"], out var n) ? n : 0; if (file.Length == program.Size) return; icon = Path.ChangeExtension(icon, ".exe"); }
                else icon = Path.ChangeExtension(icon, ".ico");
            }
            var name = Names.FileSystemSafe($"{type.Extension}-{icon}");
            var path = Path.Combine("icons", name);
            Directory.CreateDirectory(Path.Combine(folder, "icons"));
            File.Copy(temporary, Path.Combine(folder, path), true);
            var id = Names.UniqueId("Icon_" + type.Extension, project.Files.Select(f => f.Id));
            project.Files.Add(new() { Id = id, Name = name, DirectoryId = program.DirectoryId, FeatureId = program.FeatureId, SourcePath = path, Size = new FileInfo(temporary).Length });
            type.IconFileId = id;
        }
    }
}
