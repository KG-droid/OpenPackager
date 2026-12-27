using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

public enum ComFileKind
{
    /// <summary>A DLL or OCX that registers itself when Windows asks it to.</summary>
    Library,
    TypeLibrary,
    /// <summary>An .exe that registers itself when it is started with /regserver.</summary>
    Program,
    /// <summary>An assembly for .NET Framework, which regasm.exe registers.</summary>
    FrameworkAssembly,
    /// <summary>An assembly for .NET 5 or newer. Its .comhost.dll is what gets registered.</summary>
    CoreAssembly,
    NotFit
}

/// <param name="Architecture">Null when it runs as whatever the program that uses it is.</param>
public sealed record ComFile(ComFileKind Kind, PackageArchitecture? Architecture);

/// <summary>Finds out what kind of COM library a file is.</summary>
public static class ComLibraries
{
    public static readonly string[] Extensions = [".dll", ".ocx", ".tlb", ".olb", ".exe", ".ax", ".cpl"];
    public static bool CanBe(string name) => Extensions.Contains(Path.GetExtension(name).ToLowerInvariant());

    public static ComFile Inspect(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is ".tlb" or ".olb") return new(ComFileKind.TypeLibrary, null);
        try
        {
            using var file = new PEReader(File.OpenRead(path));
            var headers = file.PEHeaders;
            PackageArchitecture? architecture = headers.CoffHeader.Machine switch { Machine.I386 => PackageArchitecture.X86, Machine.Amd64 => PackageArchitecture.X64, Machine.Arm64 => PackageArchitecture.Arm64, _ => null };
            if (!file.HasMetadata) return architecture is null ? new(ComFileKind.NotFit, null) : new(headers.IsDll ? ComFileKind.Library : ComFileKind.Program, architecture);
            // A library written in C++ can hold .NET code too, and still registers itself.
            var flags = headers.CorHeader!.Flags;
            if (!flags.HasFlag(CorFlags.ILOnly) && headers.PEHeader!.ExportTableDirectory.Size > 0) return new(ComFileKind.Library, architecture);
            if (architecture == PackageArchitecture.X86 && !flags.HasFlag(CorFlags.Requires32Bit)) architecture = null;
            var metadata = file.GetMetadataReader();
            var usesFramework = metadata.AssemblyReferences.Select(r => metadata.GetString(metadata.GetAssemblyReference(r).Name)).Contains("mscorlib");
            return new(usesFramework ? ComFileKind.FrameworkAssembly : ComFileKind.CoreAssembly, architecture);
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException) { return new(ComFileKind.NotFit, null); }
    }

    /// <summary>Why a file cannot be registered the way it is set up, or null when it can.</summary>
    /// <param name="path">Null or empty when the file is inside an opened package.</param>
    public static string? FindProblem(ComLibraryItem item, string name, string? path, PackageArchitecture package)
    {
        if (string.IsNullOrEmpty(path)) return item.Method == ComRegistration.SelfRegister ? null : $"'{name}' is inside the package, so what it registers cannot be read. Let it register itself, or replace it with the file from your computer.";
        if (!File.Exists(path)) return null; // The Files page tells about it.
        var file = Inspect(path);
        return file.Kind switch
        {
            ComFileKind.NotFit => $"'{name}' is not a COM library.",
            ComFileKind.CoreAssembly => $"'{name}' is made with .NET 5 or newer. Choose {Path.GetFileNameWithoutExtension(name)}.comhost.dll, which .NET puts next to it.",
            ComFileKind.FrameworkAssembly or ComFileKind.TypeLibrary when item.Method == ComRegistration.SelfRegister => $"'{name}' cannot register itself. Let the package do it.",
            _ when file.Architecture == PackageArchitecture.Arm64 && item.Method == ComRegistration.Package && file.Kind == ComFileKind.Library && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture != System.Runtime.InteropServices.Architecture.Arm64 => $"'{name}' is made for ARM, and this computer cannot load it to find out what it registers. Let it register itself.",
            _ when package == PackageArchitecture.X86 && file.Architecture is PackageArchitecture.X64 or PackageArchitecture.Arm64 => $"'{name}' is a 64-bit file, and a 32-bit package cannot register it.",
            _ => null
        };
    }
}
