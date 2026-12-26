using System.Runtime.InteropServices;

namespace OpenPackager.Msi.Interop;

/// <summary>The parts of the Windows Installer API (msi.dll) this library uses.</summary>
internal static partial class NativeMsi
{
    private const string Dll = "msi.dll";
    private const StringMarshalling Utf16 = StringMarshalling.Utf16;

    public const uint Success = 0, NoMoreItems = 259, MoreData = 234, BadQuerySyntax = 1615, FunctionFailed = 1627;
    public const int NullInteger = int.MinValue;

    [LibraryImport(Dll, EntryPoint = "MsiOpenDatabaseW", StringMarshalling = Utf16)] public static partial uint OpenDatabase(string path, nint persist, out uint database);
    [LibraryImport(Dll, EntryPoint = "MsiDatabaseCommit")] public static partial uint Commit(uint database);
    [LibraryImport(Dll, EntryPoint = "MsiCloseHandle")] public static partial uint Close(uint handle);
    [LibraryImport(Dll, EntryPoint = "MsiDatabaseOpenViewW", StringMarshalling = Utf16)] public static partial uint OpenView(uint database, string query, out uint view);
    [LibraryImport(Dll, EntryPoint = "MsiViewExecute")] public static partial uint Execute(uint view, uint record);
    [LibraryImport(Dll, EntryPoint = "MsiViewFetch")] public static partial uint Fetch(uint view, out uint record);
    [LibraryImport(Dll, EntryPoint = "MsiViewModify")] public static partial uint Modify(uint view, int mode, uint record);
    [LibraryImport(Dll, EntryPoint = "MsiViewClose")] public static partial uint CloseView(uint view);
    [LibraryImport(Dll, EntryPoint = "MsiViewGetColumnInfo")] public static partial uint GetColumnInfo(uint view, int kind, out uint record);
    [LibraryImport(Dll, EntryPoint = "MsiDatabaseGetPrimaryKeysW", StringMarshalling = Utf16)] public static partial uint GetPrimaryKeys(uint database, string table, out uint record);
    [LibraryImport(Dll, EntryPoint = "MsiCreateRecord")] public static partial uint CreateRecord(uint fields);
    [LibraryImport(Dll, EntryPoint = "MsiRecordGetFieldCount")] public static partial uint GetFieldCount(uint record);
    [LibraryImport(Dll, EntryPoint = "MsiRecordSetStringW", StringMarshalling = Utf16)] public static partial uint SetString(uint record, uint field, string? value);
    [LibraryImport(Dll, EntryPoint = "MsiRecordSetInteger")] public static partial uint SetInteger(uint record, uint field, int value);
    [LibraryImport(Dll, EntryPoint = "MsiRecordSetStreamW", StringMarshalling = Utf16)] public static partial uint SetStream(uint record, uint field, string path);
    [LibraryImport(Dll, EntryPoint = "MsiRecordGetStringW")] public static unsafe partial uint GetString(uint record, uint field, char* buffer, ref uint length);
    [LibraryImport(Dll, EntryPoint = "MsiRecordGetInteger")] public static partial int GetInteger(uint record, uint field);
    [LibraryImport(Dll, EntryPoint = "MsiRecordIsNull")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool IsNull(uint record, uint field);
    [LibraryImport(Dll, EntryPoint = "MsiRecordDataSize")] public static partial uint DataSize(uint record, uint field);
    [LibraryImport(Dll, EntryPoint = "MsiRecordReadStream")] public static unsafe partial uint ReadStream(uint record, uint field, byte* buffer, ref uint length);
    [LibraryImport(Dll, EntryPoint = "MsiGetSummaryInformationW", StringMarshalling = Utf16)] public static partial uint GetSummary(uint database, string? path, uint updates, out uint summary);
    [LibraryImport(Dll, EntryPoint = "MsiSummaryInfoSetPropertyW", StringMarshalling = Utf16)] public static partial uint SummarySet(uint summary, uint id, uint type, int integer, in long fileTime, string? text);
    [LibraryImport(Dll, EntryPoint = "MsiSummaryInfoGetPropertyW")] public static unsafe partial uint SummaryGet(uint summary, uint id, out uint type, out int integer, out long fileTime, char* text, ref uint length);
    [LibraryImport(Dll, EntryPoint = "MsiSummaryInfoPersist")] public static partial uint SummaryPersist(uint summary);
    [LibraryImport(Dll, EntryPoint = "MsiDatabaseGenerateTransformW", StringMarshalling = Utf16)] public static partial uint GenerateTransform(uint database, uint reference, string? path, int reserved1, int reserved2);
    [LibraryImport(Dll, EntryPoint = "MsiCreateTransformSummaryInfoW", StringMarshalling = Utf16)] public static partial uint CreateTransformSummary(uint database, uint reference, string path, int errorConditions, int validation);
    [LibraryImport(Dll, EntryPoint = "MsiDatabaseApplyTransformW", StringMarshalling = Utf16)] public static partial uint ApplyTransform(uint database, string path, int errorConditions);
    [LibraryImport(Dll, EntryPoint = "MsiDatabaseImportW", StringMarshalling = Utf16)] public static partial uint Import(uint database, string folder, string file);
    [LibraryImport(Dll, EntryPoint = "MsiDatabaseExportW", StringMarshalling = Utf16)] public static partial uint Export(uint database, string table, string folder, string file);
    [LibraryImport(Dll, EntryPoint = "MsiGetLastErrorRecord")] public static partial uint LastError();
    [LibraryImport(Dll, EntryPoint = "MsiFormatRecordW")] public static unsafe partial uint FormatRecord(uint install, uint record, char* buffer, ref uint length);
    [LibraryImport(Dll, EntryPoint = "MsiGetFileVersionW", StringMarshalling = Utf16)] public static unsafe partial uint GetFileVersion(string path, char* version, ref uint versionLength, char* language, ref uint languageLength);
    [LibraryImport(Dll, EntryPoint = "MsiGetFileHashW", StringMarshalling = Utf16)] public static partial uint GetFileHash(string path, uint options, ref FileHashInfo hash);

    [StructLayout(LayoutKind.Sequential)]
    public struct FileHashInfo { public uint Size; public int Part1, Part2, Part3, Part4; }
}
