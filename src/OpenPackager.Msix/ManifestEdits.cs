using System.Xml;
using System.Xml.Linq;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msix;

/// <summary>Finds out what someone changed in a manifest, and makes the same changes again when the project makes a new one.</summary>
public static class ManifestEdits
{
    public static IReadOnlyList<ManifestEdit> Find(XDocument before, XDocument after)
    {
        var edits = new List<ManifestEdit>();
        Compare(before.Root!, after.Root!, []);
        return edits;

        void Compare(XElement a, XElement b, string[] path)
        {
            foreach (var name in a.Attributes().Concat(b.Attributes()).Where(IsSetting).Select(x => x.Name).Distinct())
                if ((string?)a.Attribute(name) != (string?)b.Attribute(name)) edits.Add(new(ManifestEditKind.Set, path, name.ToString(), (string?)b.Attribute(name)));
            if (!a.HasElements && !b.HasElements && a.Value.Trim() != b.Value.Trim()) edits.Add(new(ManifestEditKind.Set, path, "", b.Value.Trim()));
            var (old, now) = (Keyed(a), Keyed(b));
            foreach (var key in old.Keys.Where(k => !now.ContainsKey(k))) edits.Add(new(ManifestEditKind.Remove, [.. path, key]));
            foreach (var (key, element) in now)
                if (old.TryGetValue(key, out var same)) Compare(same, element, [.. path, key]);
                else edits.Add(new(ManifestEditKind.Add, path, Value: element.ToString(SaveOptions.DisableFormatting)));
        }
    }

    /// <returns>The changes that found nothing to change, because the project does not make that part any more.</returns>
    public static IReadOnlyList<ManifestEdit> Apply(XDocument manifest, IReadOnlyList<ManifestEdit> edits)
    {
        if (edits.Count == 0) return [];
        // Find everything first: keys count from the start of a list, which adding and removing would change.
        var found = edits.Select(e => (Edit: e, Element: Locate(manifest.Root!, e.Path))).ToList();
        foreach (var (edit, element) in found)
            switch (edit.Kind)
            {
                case ManifestEditKind.Remove: element?.Remove(); break;
                case ManifestEditKind.Set when edit.Name.Length == 0: element?.SetValue(edit.Value ?? ""); break;
                case ManifestEditKind.Set: element?.SetAttributeValue(XName.Get(edit.Name), edit.Value); break;
                case ManifestEditKind.Add when element is not null: ManifestSchema.Insert(element, Parse(edit.Value ?? "")); break;
            }
        ManifestSchema.DeclareNamespaces(manifest);
        return [.. found.Where(f => f.Element is null && f.Edit.Kind != ManifestEditKind.Remove).Select(f => f.Edit)];
    }

    /// <summary>Reads one element. The usual prefixes work without being declared.</summary>
    public static XElement Parse(string xml)
    {
        var names = string.Concat(ManifestSchema.Prefixes.Select(p => $" xmlns:{p.Key}=\"{p.Value}\""));
        try
        {
            var wrapper = XElement.Parse($"<x xmlns=\"{ManifestSchema.Foundation}\"{names}>{xml}</x>");
            if (wrapper.Elements().Count() != 1 || wrapper.Nodes().OfType<XText>().Any(t => t.Value.Trim().Length > 0)) throw new BuildException("Enter one element, such as <uap:Extension>...</uap:Extension>.");
            var element = wrapper.Elements().Single();
            element.Remove();
            foreach (var declaration in element.DescendantsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration).ToList())
                if (ManifestSchema.Prefixes.Values.Contains(declaration.Value) || declaration.Value == ManifestSchema.Foundation.NamespaceName) declaration.Remove();
            return element;
        }
        catch (XmlException ex) { throw new BuildException($"This is not valid XML: {ex.Message}"); }
    }

    /// <summary>What names each child of an element, whatever its position.</summary>
    public static Dictionary<string, XElement> Keyed(XElement parent)
    {
        var result = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var element in parent.Elements())
        {
            var key = KeyOf(element);
            var unique = key;
            for (var i = 2; !result.TryAdd(unique, element); i++) unique = $"{key}#{i}";
        }
        return result;
    }

    private static string KeyOf(XElement e)
    {
        string? Attribute(params string[] names) => names.Select(n => e.Attributes().FirstOrDefault(a => a.Name.LocalName == n)?.Value).FirstOrDefault(v => v is not null);
        var id = e.Name.LocalName switch
        {
            "Application" => Attribute("Id"),
            "Extension" => Attribute("Category") + (e.Descendants().Select(d => d.Name.LocalName switch { "StartupTask" => d.Attribute("TaskId"), "ExecutionAlias" => d.Attribute("Alias"), "Protocol" or "Service" or "FileTypeAssociation" => d.Attribute("Name"), _ => null }).FirstOrDefault(a => a is not null) is { } name ? ":" + name.Value : ""),
            "Capability" or "DeviceCapability" or "CustomCapability" or "TargetDeviceFamily" or "PackageDependency" or "ExternalDependency" => Attribute("Name"),
            "Resource" => Attribute("Language", "Scale", "DXFeatureLevel"),
            "FileType" => e.Value.Trim(),
            "Font" => Attribute("File"),
            "FirewallRules" => Attribute("Executable"),
            "Rule" => string.Join(',', e.Attributes().Where(IsSetting).OrderBy(a => a.Name.LocalName, StringComparer.Ordinal).Select(a => a.Value)),
            _ => null
        };
        return id is null ? e.Name.LocalName : $"{e.Name.LocalName}[{id}]";
    }

    private static XElement? Locate(XElement root, IReadOnlyList<string> path)
    {
        XElement? at = root;
        foreach (var key in path) at = at is null ? null : Keyed(at).GetValueOrDefault(key);
        return at;
    }

    private static bool IsSetting(XAttribute a) => !a.IsNamespaceDeclaration && a.Name.LocalName != "IgnorableNamespaces";
}
