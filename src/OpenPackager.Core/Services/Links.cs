using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>Rules for folder junctions and symbolic links.</summary>
public static class Links
{
    /// <summary>What keeps a link from working, with the name of the field, or null.</summary>
    public static (string Text, string Field)? FindProblem(PackageProject project, LinkItem link)
    {
        var (name, target) = (link.Name.Trim(), link.Target.Trim());
        if (name.Length == 0) return ("A link has no name.", "Name");
        if (name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0 || name.EndsWith('.')) return ($"'{name}' cannot be the name of a file or folder.", "Name");
        if (project.Directories.All(d => d.Id != link.DirectoryId) || link.DirectoryId is "" or DirectoryExtensions.Root) return ($"The link '{name}' has no folder.", "In the folder");
        if (target.Length == 0) return ($"The link '{name}' leads nowhere.", "Leads to");
        if (target.IndexOfAny(['*', '?', '"', '<', '>', '|']) >= 0) return ($"The link '{name}' leads to a path with characters that Windows does not allow.", "Leads to");
        if (link.Kind == LinkKind.Junction && target.StartsWith(@"\\", StringComparison.Ordinal)) return ($"The junction '{name}' cannot lead to a network share. Use a symbolic link to a folder.", "Leads to");
        if (link.Kind == LinkKind.Junction && !IsAbsolute(target)) return ($"The junction '{name}' needs a full path, such as D:\\Data or [INSTALLDIR]Data.", "Leads to");
        // The same place, or one inside the link itself.
        var (place, end) = (Place(project, link) + "\\", Resolve(project, target).TrimEnd('\\') + "\\");
        if (end.StartsWith(place, StringComparison.OrdinalIgnoreCase)) return ($"The link '{name}' leads to itself.", "Leads to");
        return null;
    }

    /// <summary>Properties count as absolute, because they usually are folders.</summary>
    public static bool IsAbsolute(string path) => path.StartsWith('[') || path.StartsWith('\\') || (path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/');

    public static string Place(PackageProject project, LinkItem link) => project.GetDisplayPath(link.DirectoryId).TrimEnd('\\') + "\\" + link.Name.Trim();

    /// <summary>The target with the folder of the package it starts with written out, for people to read.</summary>
    public static string Resolve(PackageProject project, string target)
    {
        target = target.Trim().Replace('/', '\\');
        return target.StartsWith('[') && target.IndexOf(']') is > 1 and var end && (project.Directories.Any(d => d.Id == target[1..end]) || WellKnownFolders.Find(target[1..end]) is not null)
            ? (project.GetDisplayPath(target[1..end]).TrimEnd('\\') + "\\" + target[(end + 1)..].TrimStart('\\')).TrimEnd('\\') : target;
    }
}
