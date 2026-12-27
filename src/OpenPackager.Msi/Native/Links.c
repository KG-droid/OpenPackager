/* Makes and removes folder junctions and symbolic links, which Windows Installer has no table for.

   In the package:
     Table  OpenPackagerLink          one row for each link, see schema.txt
     Binary OpenPackagerLinks         this library

   Plan runs while Windows Installer plans the installation (OpenPackagerLinksCreate and OpenPackagerLinksRemove). It looks at what each
   component is going to do and plans two steps for each link: one that takes it back when the installation fails, and the one that does it.
   Both of those are Run, with everything they need in one line, separated by | because no path can have that:
     what | flags | path | target | earlier flags | earlier target

   A link is only ever removed as a link. What is in the folder that it leads to is never touched. */
#include <windows.h>
#include <winioctl.h>
#include <msi.h>
#include <msiquery.h>

/* The column Attributes. */
#define KIND 3
#define JUNCTION 0
#define FOLDER 1
#define FILE_LINK 2
#define CREATE_TARGET 0x10
#define KEEP_WHAT_IS_THERE 0x20
#define LEAVE 0x40
/* Only between Plan and Run: what was there before. */
#define WAS_LINK 0x100
#define WAS_FOLDER 0x200
#define TARGET_IS_NEW 0x400

#define LONGEST 4096

typedef struct
{
    ULONG tag;
    USHORT length, reserved, substituteOffset, substituteLength, printOffset, printLength;
    /* Symbolic links have a number for flags here, before the names. */
    WCHAR names[1];
} REPARSE;

typedef struct Link { struct Link *next, *previous; wchar_t *component, *directory, *name, *target; int attributes; } LINK;

static wchar_t *Allocate(DWORD characters) { return HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, ((SIZE_T)characters + 1) * sizeof(wchar_t)); }
static void Release(void *memory) { if (memory) HeapFree(GetProcessHeap(), 0, memory); }

static wchar_t *Join(const wchar_t *first, const wchar_t *second)
{
    wchar_t *text = Allocate(lstrlenW(first) + lstrlenW(second));
    if (text) { lstrcpyW(text, first); lstrcatW(text, second); }
    return text;
}

static wchar_t *Copy(const wchar_t *text) { return Join(text, L""); }

/* ---- Talking to Windows Installer ---- */

static void Say(MSIHANDLE install, INSTALLMESSAGE kind, const wchar_t *format, const wchar_t *path, const wchar_t *more)
{
    MSIHANDLE record = MsiCreateRecord(2);
    if (!record) return;
    /* The paths are fields rather than a part of the template, so that brackets in them stay as they are. */
    MsiRecordSetStringW(record, 0, format);
    MsiRecordSetStringW(record, 1, path);
    MsiRecordSetStringW(record, 2, more);
    MsiProcessMessage(install, kind, record);
    MsiCloseHandle(record);
}
static void Log(MSIHANDLE install, const wchar_t *format, const wchar_t *path, const wchar_t *more) { Say(install, INSTALLMESSAGE_INFO, format, path, more); }

static void SayError(MSIHANDLE install, BOOL isError, const wchar_t *format, const wchar_t *path, DWORD error)
{
    wchar_t *reason = Allocate(1024);
    if (!reason) return;
    if (!FormatMessageW(FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS | FORMAT_MESSAGE_MAX_WIDTH_MASK, NULL, error, 0, reason, 1024, NULL)) wsprintfW(reason, L"Error %lu.", error);
    Say(install, isError ? INSTALLMESSAGE_ERROR : INSTALLMESSAGE_INFO, format, path, reason);
    Release(reason);
}

static wchar_t *GetProperty(MSIHANDLE install, const wchar_t *name)
{
    wchar_t none[1] = L"", *value;
    DWORD length = 0;
    if (MsiGetPropertyW(install, name, none, &length) != ERROR_MORE_DATA) return NULL;
    if ((value = Allocate(++length)) && MsiGetPropertyW(install, name, value, &length) != ERROR_SUCCESS) { Release(value); value = NULL; }
    return value;
}

static wchar_t *GetField(MSIHANDLE record, UINT field)
{
    wchar_t none[1] = L"", *value;
    DWORD length = 0;
    UINT status = MsiRecordGetStringW(record, field, none, &length);
    if (status != ERROR_MORE_DATA) return status ? NULL : Allocate(0);
    if ((value = Allocate(++length)) && MsiRecordGetStringW(record, field, value, &length) != ERROR_SUCCESS) { Release(value); value = NULL; }
    return value;
}

static wchar_t *Format(MSIHANDLE install, const wchar_t *text)
{
    wchar_t none[1] = L"", *value = NULL;
    DWORD length = 0;
    MSIHANDLE record = MsiCreateRecord(1);
    if (!record) return NULL;
    MsiRecordSetStringW(record, 0, text);
    if (MsiFormatRecordW(install, record, none, &length) == ERROR_MORE_DATA && (value = Allocate(++length)) && MsiFormatRecordW(install, record, value, &length) != ERROR_SUCCESS) { Release(value); value = NULL; }
    MsiCloseHandle(record);
    return value;
}

/* ---- Paths ---- */

static BOOL IsLetter(wchar_t c) { return (c >= L'a' && c <= L'z') || (c >= L'A' && c <= L'Z'); }
static BOOL HasDrive(const wchar_t *path) { return IsLetter(path[0]) && path[1] == L':' && path[2] == L'\\'; }
static BOOL IsRelative(const wchar_t *path) { return path[0] != L'\\' && path[1] != L':'; }

/* Folder properties end with a backslash, and a link must not. C:\ keeps it. */
static void Tidy(wchar_t *path)
{
    int length;
    for (wchar_t *at = path; *at; at++) if (*at == L'/') *at = L'\\';
    for (length = lstrlenW(path); length > 3 && path[length - 1] == L'\\'; length--) path[length - 1] = 0;
}

/* Takes out things such as \..\ and doubled backslashes. */
static wchar_t *Full(const wchar_t *path)
{
    wchar_t *result = Allocate(LONGEST);
    DWORD length = result ? GetFullPathNameW(path, LONGEST, result, NULL) : 0;
    if (!length || length >= LONGEST) { Release(result); return NULL; }
    Tidy(result);
    return result;
}

static wchar_t *ParentOf(const wchar_t *path)
{
    wchar_t *parent = Copy(path), *last = NULL;
    if (!parent) return NULL;
    for (wchar_t *at = parent; *at; at++) if (*at == L'\\') last = at;
    if (last) last[HasDrive(parent) && last == parent + 2 ? 1 : 0] = 0;
    return parent;
}

/* Where a target is, seen from the link. */
static wchar_t *Locate(const wchar_t *path, const wchar_t *target)
{
    wchar_t *parent, *folder, *result;
    if (!IsRelative(target)) return Full(target);
    if (!(parent = ParentOf(path))) return NULL;
    folder = Join(parent, L"\\");
    Release(parent);
    if (!folder) return NULL;
    parent = Join(folder, target);
    Release(folder);
    result = parent ? Full(parent) : NULL;
    Release(parent);
    return result;
}

static BOOL IsFolder(const wchar_t *path) { DWORD attributes = GetFileAttributesW(path); return attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY); }

static DWORD CreateFolders(const wchar_t *path)
{
    wchar_t *parent;
    DWORD error;
    if (IsFolder(path) || CreateDirectoryW(path, NULL)) return 0;
    if ((error = GetLastError()) != ERROR_PATH_NOT_FOUND) return error;
    if (!(parent = ParentOf(path))) return ERROR_OUTOFMEMORY;
    if (lstrlenW(parent) >= lstrlenW(path) || !*parent) error = ERROR_PATH_NOT_FOUND;
    else if (!(error = CreateFolders(parent)) && !CreateDirectoryW(path, NULL)) error = GetLastError();
    Release(parent);
    return error;
}

/* ---- Links ---- */

/* The target of a junction or symbolic link, and its kind. NULL for everything else, such as a drive that is mounted in a folder. */
static wchar_t *ReadLink(const wchar_t *path, int *kind)
{
    DWORD attributes = GetFileAttributesW(path), size;
    HANDLE file;
    REPARSE *data;
    wchar_t *target = NULL;
    if (attributes == INVALID_FILE_ATTRIBUTES || !(attributes & FILE_ATTRIBUTE_REPARSE_POINT)) return NULL;
    file = CreateFileW(path, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, NULL);
    if (file == INVALID_HANDLE_VALUE) return NULL;
    data = HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, MAXIMUM_REPARSE_DATA_BUFFER_SIZE);
    if (data && DeviceIoControl(file, FSCTL_GET_REPARSE_POINT, NULL, 0, data, MAXIMUM_REPARSE_DATA_BUFFER_SIZE, &size, NULL) && (data->tag == IO_REPARSE_TAG_MOUNT_POINT || data->tag == IO_REPARSE_TAG_SYMLINK))
    {
        const wchar_t *names = data->names + (data->tag == IO_REPARSE_TAG_SYMLINK ? 2 : 0), *text = names + data->substituteOffset / 2;
        int length = data->substituteLength / 2, i;
        /* \??\C:\Folder, or \??\UNC\server\share. */
        BOOL isNative = length > 4 && text[0] == L'\\' && text[1] == L'?' && text[2] == L'?' && text[3] == L'\\';
        BOOL isShare = isNative && length > 8 && text[4] == L'U' && text[5] == L'N' && text[6] == L'C' && text[7] == L'\\';
        if (isShare) { text += 6; length -= 6; } else if (isNative) { text += 4; length -= 4; }
        if (length < LONGEST && !(data->tag == IO_REPARSE_TAG_MOUNT_POINT && !(length > 1 && text[1] == L':')) && (target = Allocate(length)))
        {
            for (i = 0; i < length; i++) target[i] = text[i];
            if (isShare) target[0] = L'\\';
            Tidy(target);
            *kind = data->tag == IO_REPARSE_TAG_MOUNT_POINT ? JUNCTION : attributes & FILE_ATTRIBUTE_DIRECTORY ? FOLDER : FILE_LINK;
        }
    }
    Release(data);
    CloseHandle(file);
    return target;
}

/* Neither of the two follows the link, and a folder that is not a link only goes when it is empty. */
static DWORD DeleteLink(const wchar_t *path)
{
    BOOL done = IsFolder(path) ? RemoveDirectoryW(path) : DeleteFileW(path);
    return done ? 0 : GetLastError();
}

static DWORD CreateJunction(const wchar_t *path, const wchar_t *target)
{
    int length = lstrlenW(target), size = 8 + 8 + (length + 5) * 2 + (length + 1) * 2;
    DWORD error = 0, ignored;
    HANDLE folder;
    REPARSE *data = HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, size + 16);
    if (!data) return ERROR_OUTOFMEMORY;
    if (!CreateDirectoryW(path, NULL)) { error = GetLastError(); goto done; }
    data->tag = IO_REPARSE_TAG_MOUNT_POINT;
    data->length = (USHORT)(size - 8);
    data->substituteLength = (USHORT)((length + 4) * 2);
    data->printOffset = (USHORT)((length + 5) * 2);
    data->printLength = (USHORT)(length * 2);
    lstrcpyW(data->names, L"\\??\\");
    lstrcatW(data->names, target);
    lstrcpyW(data->names + length + 5, target);
    folder = CreateFileW(path, GENERIC_WRITE, 0, NULL, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, NULL);
    if (folder == INVALID_HANDLE_VALUE) error = GetLastError();
    else
    {
        if (!DeviceIoControl(folder, FSCTL_SET_REPARSE_POINT, data, size, NULL, 0, &ignored, NULL)) error = GetLastError();
        CloseHandle(folder);
    }
    if (error) RemoveDirectoryW(path);
done:
    Release(data);
    return error;
}

static DWORD CreateLink(const wchar_t *path, const wchar_t *target, int kind)
{
    DWORD flags = kind == FOLDER ? SYMBOLIC_LINK_FLAG_DIRECTORY : 0;
    if (kind == JUNCTION) return CreateJunction(path, target);
    /* 2 allows it without administrator rights in developer mode. Older versions of Windows do not know it. */
    if (CreateSymbolicLinkW(path, target, flags | 2) || (GetLastError() == ERROR_INVALID_PARAMETER && CreateSymbolicLinkW(path, target, flags))) return 0;
    return GetLastError();
}

/* Folders that have nothing but folders in them are left over from an earlier version, or were made just now for this package. */
static BOOL IsEmptyFolder(const wchar_t *path, BOOL remove)
{
    WIN32_FIND_DATAW entry;
    HANDLE find;
    BOOL result = TRUE;
    wchar_t *base = Join(path, L"\\"), *pattern = base ? Join(base, L"*") : NULL;
    find = pattern ? FindFirstFileW(pattern, &entry) : INVALID_HANDLE_VALUE;
    if (find == INVALID_HANDLE_VALUE) result = FALSE;
    else
    {
        do
        {
            wchar_t *child;
            if (entry.cFileName[0] == L'.' && (!entry.cFileName[1] || (entry.cFileName[1] == L'.' && !entry.cFileName[2]))) continue;
            if (!(entry.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) || (entry.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT)) result = FALSE;
            else if (!(child = Join(base, entry.cFileName))) result = FALSE;
            else { result = IsEmptyFolder(child, remove); Release(child); }
        } while (result && FindNextFileW(find, &entry));
        FindClose(find);
    }
    Release(pattern);
    Release(base);
    return result && (!remove || RemoveDirectoryW(path));
}

/* ---- Doing it ---- */

/* Returns FALSE when the installation has to stop. */
static BOOL Put(MSIHANDLE install, const wchar_t *path, const wchar_t *target, int flags)
{
    static const wchar_t failed[] = L"The link [1] could not be made. [2]";
    int kind = flags & KIND, oldKind = 0;
    DWORD error, attributes;
    wchar_t *old, *place, *parent = ParentOf(path);
    BOOL isSame;
    error = parent ? CreateFolders(parent) : ERROR_OUTOFMEMORY;
    Release(parent);
    if (error) { SayError(install, TRUE, failed, path, error); return FALSE; }

    if ((flags & CREATE_TARGET) && kind != FILE_LINK && (place = Locate(path, target)))
    {
        error = CreateFolders(place);
        if (error) SayError(install, TRUE, L"The folder [1], which a link leads to, could not be made. [2]", place, error);
        Release(place);
        if (error) return FALSE;
    }

    attributes = GetFileAttributesW(path);
    if (attributes != INVALID_FILE_ATTRIBUTES)
    {
        if ((old = ReadLink(path, &oldKind)))
        {
            isSame = oldKind == kind && lstrcmpiW(old, target) == 0;
            Release(old);
            if (isSame) { Log(install, L"Links: [1] already leads to [2]", path, target); return TRUE; }
            error = DeleteLink(path);
            if (error) { SayError(install, TRUE, L"The earlier link [1] could not be replaced. [2]", path, error); return FALSE; }
        }
        else if ((attributes & FILE_ATTRIBUTE_REPARSE_POINT) || !(attributes & FILE_ATTRIBUTE_DIRECTORY) || !IsEmptyFolder(path, FALSE) || !IsEmptyFolder(path, TRUE))
        {
            BOOL isFolder = (attributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
            if (flags & KEEP_WHAT_IS_THERE) { Log(install, L"Links: [1] was not made into a link to [2], because something else is there.", path, target); return TRUE; }
            Say(install, INSTALLMESSAGE_ERROR, isFolder ? L"[1] cannot become a link to [2], because it is a folder with files in it. Move or delete the folder, and try again." : L"[1] cannot become a link to [2], because it is a file. Move or delete the file, and try again.", path, target);
            return FALSE;
        }
    }
    if ((error = CreateLink(path, target, kind))) { SayError(install, TRUE, failed, path, error); return FALSE; }
    Log(install, L"Links: [1] leads to [2]", path, target);
    return TRUE;
}

static void TakeAway(MSIHANDLE install, const wchar_t *path)
{
    int kind;
    DWORD error;
    wchar_t *target = ReadLink(path, &kind);
    if (!target) { Log(install, L"Links: [1] is not a link, so it stays.", path, L""); return; }
    if ((error = DeleteLink(path))) SayError(install, FALSE, L"Links: [1] could not be removed. [2]", path, error);
    else Log(install, L"Links: [1] no longer leads to [2]", path, target);
    Release(target);
}

static int ToNumber(const wchar_t *text) { int value = 0; for (; *text >= L'0' && *text <= L'9'; text++) value = value * 10 + (*text - L'0'); return value; }

__declspec(dllexport) UINT WINAPI Run(MSIHANDLE install)
{
    wchar_t *data = GetProperty(install, L"CustomActionData"), *part[6], *at;
    int count = 0, flags, earlier;
    BOOL result = TRUE;
    PVOID redirection;
    if (!data) return ERROR_INSTALL_FAILURE;
    for (at = data, part[count++] = data; *at; at++) if (*at == L'|') { *at = 0; if (count == 6) break; part[count++] = at + 1; }
    if (count < 6) { Release(data); return ERROR_INSTALL_FAILURE; }
    flags = ToNumber(part[1]);
    earlier = ToNumber(part[4]);
    /* This is a 32-bit library. Without this, System32 would be another folder. */
    BOOL isRedirected = Wow64DisableWow64FsRedirection(&redirection);
    switch (part[0][0])
    {
        case L'+': result = Put(install, part[2], part[3], flags); break;
        case L'-': TakeAway(install, part[2]); break;
        case L'u': /* Undo: back to what was there before. */
            if (earlier & WAS_LINK) Put(install, part[2], part[5], (earlier & KIND) | KEEP_WHAT_IS_THERE);
            else
            {
                wchar_t *place;
                TakeAway(install, part[2]);
                if (earlier & WAS_FOLDER) CreateDirectoryW(part[2], NULL);
                if ((earlier & TARGET_IS_NEW) && (place = Locate(part[2], part[3]))) { RemoveDirectoryW(place); Release(place); }
            }
            break;
    }
    if (isRedirected) Wow64RevertWow64FsRedirection(redirection);
    Release(data);
    return result ? ERROR_SUCCESS : ERROR_INSTALL_FAILURE;
}

/* ---- Planning it ---- */

static UINT Schedule(MSIHANDLE install, const wchar_t *action, wchar_t what, const wchar_t *path, const wchar_t *target, int flags, int earlier, const wchar_t *earlierTarget)
{
    UINT status = ERROR_OUTOFMEMORY;
    wchar_t *data = Allocate(lstrlenW(path) + lstrlenW(target) + lstrlenW(earlierTarget) + 64), number[16];
    if (!data) return status;
    data[0] = what;
    wsprintfW(number, L"|%d|", flags);
    lstrcatW(data, number); lstrcatW(data, path); lstrcatW(data, L"|"); lstrcatW(data, target);
    wsprintfW(number, L"|%d|", earlier);
    lstrcatW(data, number); lstrcatW(data, earlierTarget);
    if (!(status = MsiSetPropertyW(install, action, data))) status = MsiDoActionW(install, action);
    Release(data);
    return status;
}

/* Someone may have chosen another folder during the installation. Windows Installer remembers where the component went. */
static wchar_t *InstalledFolder(MSIHANDLE install, MSIHANDLE database, const wchar_t *component)
{
    MSIHANDLE view = 0, key = MsiCreateRecord(1), record = 0;
    wchar_t *id = NULL, *product = GetProperty(install, L"ProductCode"), *path = Allocate(LONGEST);
    DWORD length = LONGEST;
    MsiRecordSetStringW(key, 1, component);
    if (!MsiDatabaseOpenViewW(database, L"SELECT `ComponentId` FROM `Component` WHERE `Component` = ?", &view) && !MsiViewExecute(view, key) && !MsiViewFetch(view, &record)) id = GetField(record, 1);
    if (record) MsiCloseHandle(record);
    if (view) MsiCloseHandle(view);
    MsiCloseHandle(key);
    if (!id || !product || !path || MsiGetComponentPathW(product, id, path, &length) != INSTALLSTATE_LOCAL || !HasDrive(path)) { Release(path); path = NULL; }
    Release(id);
    Release(product);
    return path;
}

static wchar_t *PlannedFolder(MSIHANDLE install, const wchar_t *directory)
{
    wchar_t *path = Allocate(LONGEST);
    DWORD length = LONGEST;
    if (path && MsiGetTargetPathW(install, directory, path, &length)) { Release(path); path = NULL; }
    return path;
}

static UINT PlanOne(MSIHANDLE install, MSIHANDLE database, const LINK *link, BOOL create)
{
    INSTALLSTATE installed = INSTALLSTATE_UNKNOWN, action = INSTALLSTATE_UNKNOWN;
    UINT status;
    int earlier = 0, kind = 0;
    wchar_t *folder = NULL, *joined = NULL, *path = NULL, *target = NULL, *before = NULL, *place;
    if (MsiGetComponentStateW(install, link->component, &installed, &action)) return ERROR_SUCCESS;
    if (create ? action != INSTALLSTATE_LOCAL : action != INSTALLSTATE_ABSENT || (link->attributes & LEAVE)) return ERROR_SUCCESS;

    status = ERROR_INSTALL_FAILURE;
    if (!create) folder = InstalledFolder(install, database, link->component);
    if (!folder) folder = PlannedFolder(install, link->directory);
    if (!folder) { Log(install, L"Links: the folder of [1] is not known. [2]", link->name, L""); goto done; }
    Tidy(folder);
    place = Join(folder, L"\\");
    joined = place ? Join(place, link->name) : NULL;
    Release(place);
    path = joined ? Full(joined) : NULL;
    target = Format(install, link->target);
    if (!path || !target) goto done;
    Tidy(target);
    /* A symbolic link can be relative on purpose. */
    if (HasDrive(target) && (place = Full(target))) { Release(target); target = place; }
    if (create && (!*target || ((link->attributes & KIND) == JUNCTION && !HasDrive(target))))
    {
        Say(install, INSTALLMESSAGE_ERROR, *target ? L"The junction [1] needs a folder on this computer to lead to, and [2] is not a full path." : L"The link [1] has nothing to lead to.", path, target);
        goto done;
    }

    if ((before = ReadLink(path, &kind))) earlier = WAS_LINK | kind;
    else if (IsFolder(path) && create) earlier = WAS_FOLDER;
    if (create && (link->attributes & CREATE_TARGET) && (link->attributes & KIND) != FILE_LINK && (place = Locate(path, target))) { if (!IsFolder(place)) earlier |= TARGET_IS_NEW; Release(place); }
    status = Schedule(install, L"OpenPackagerLinksUndo", L'u', path, target, link->attributes, earlier, before ? before : L"");
    /* Without rollback, which can be turned off, there is nothing to undo later. */
    if (!status) status = Schedule(install, L"OpenPackagerLinksRun", create ? L'+' : L'-', path, target, link->attributes, 0, L"");
done:
    Release(folder); Release(joined); Release(path); Release(target); Release(before);
    /* A link that cannot be removed is no reason to keep the program. */
    return create || status == ERROR_INSTALL_USEREXIT ? status : ERROR_SUCCESS;
}

static UINT Plan(MSIHANDLE install, BOOL create)
{
    MSIHANDLE database = MsiGetActiveDatabase(install), view = 0, record;
    LINK *first = NULL, *last = NULL, *link, *next;
    UINT status = ERROR_SUCCESS;
    PVOID redirection;
    BOOL isRedirected = Wow64DisableWow64FsRedirection(&redirection);
    if (!database) return ERROR_INSTALL_FAILURE;
    if ((status = MsiDatabaseOpenViewW(database, L"SELECT `Component_`, `Directory_`, `Name`, `Target`, `Attributes` FROM `OpenPackagerLink` ORDER BY `Sequence`", &view)) || (status = MsiViewExecute(view, 0))) goto done;
    while (!MsiViewFetch(view, &record))
    {
        if ((link = HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, sizeof *link)))
        {
            link->component = GetField(record, 1); link->directory = GetField(record, 2); link->name = GetField(record, 3); link->target = GetField(record, 4);
            link->attributes = MsiRecordGetInteger(record, 5);
            if (last) { last->next = link; link->previous = last; } else first = link;
            last = link;
        }
        MsiCloseHandle(record);
        if (!link || !link->component || !link->directory || !link->name || !link->target) { status = ERROR_OUTOFMEMORY; goto done; }
    }
    /* A link can be inside a folder that another link leads to, so they go in the opposite order. */
    for (link = create ? first : last; link && !status; link = create ? link->next : link->previous) status = PlanOne(install, database, link, create);
done:
    if (view) MsiCloseHandle(view);
    MsiCloseHandle(database);
    for (link = first; link; link = next) { next = link->next; Release(link->component); Release(link->directory); Release(link->name); Release(link->target); Release(link); }
    if (isRedirected) Wow64RevertWow64FsRedirection(redirection);
    return status == ERROR_SUCCESS || status == ERROR_INSTALL_USEREXIT ? status : ERROR_INSTALL_FAILURE;
}

__declspec(dllexport) UINT WINAPI CreateLinks(MSIHANDLE install) { return Plan(install, TRUE); }
__declspec(dllexport) UINT WINAPI RemoveLinks(MSIHANDLE install) { return Plan(install, FALSE); }

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved) { (void)instance; (void)reason; (void)reserved; return TRUE; }
