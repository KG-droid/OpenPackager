namespace OpenPackager.Core.Models;

public enum ManifestEditKind { Set, Add, Remove }

/// <summary>A change to AppxManifest.xml on top of what the project makes. See ManifestEdits in OpenPackager.Msix.</summary>
/// <param name="Path">The elements below Package, such as Applications, Application[App].</param>
/// <param name="Name">For Set: the attribute, as {namespace}name. Empty for the text of the element.</param>
/// <param name="Value">For Set: the value, or null to take the attribute away. For Add: the XML of the new element.</param>
public sealed record ManifestEdit(ManifestEditKind Kind, IReadOnlyList<string> Path, string Name = "", string? Value = null);
