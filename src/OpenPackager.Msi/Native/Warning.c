/* Holds up an installation that runs as SYSTEM until the person at the computer has agreed, or stops it when they want it later.

   This library only unpacks the popup and starts it, and turns its answer into one for Windows Installer: a program that runs as a custom
   action cannot say "stopped by the user" (1602), and a library can. Everything else is in src/OpenPackager.Popup.

   In the package:
     Property OpenPackagerWarning        the settings, as JSON
     Binary   OpenPackagerWarning        this library
     Binary   OpenPackagerWarningFiles   the popup, in a cabinet
     Binary   OpenPackagerWarningLogo, OpenPackagerWarningIcon   pictures, if any

   Anything that goes wrong here lets the installation go ahead, with a line in the log. */
#include <windows.h>
#include <msi.h>
#include <msiquery.h>
#include <setupapi.h>

#define STOPPED 1602

static const wchar_t *const Extra[] = { L"ProductName", L"ProductVersion", L"ProductCode", L"UpgradeCode", L"OriginalDatabase", L"TRANSFORMS" };

static void Log(MSIHANDLE install, const wchar_t *text)
{
    MSIHANDLE record = MsiCreateRecord(1);
    if (!record) return;
    /* As a field rather than a template, so brackets in the text stay as they are. */
    MsiRecordSetStringW(record, 0, L"User warning: [1]");
    MsiRecordSetStringW(record, 1, text);
    MsiProcessMessage(install, INSTALLMESSAGE_INFO, record);
    MsiCloseHandle(record);
}

static void LogError(MSIHANDLE install, const wchar_t *what, DWORD error)
{
    wchar_t line[512];
    wsprintfW(line, L"%ls (error %lu). The installation goes ahead.", what, error);
    Log(install, line);
}

static wchar_t *Allocate(DWORD characters) { return HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, ((SIZE_T)characters + 1) * sizeof(wchar_t)); }
static void Release(void *memory) { if (memory) HeapFree(GetProcessHeap(), 0, memory); }

static wchar_t *GetProperty(MSIHANDLE install, const wchar_t *name)
{
    wchar_t none[1] = L"", *value;
    DWORD length = 0;
    if (MsiGetPropertyW(install, name, none, &length) != ERROR_MORE_DATA) return NULL;
    if ((value = Allocate(++length)) && MsiGetPropertyW(install, name, value, &length) != ERROR_SUCCESS) { Release(value); value = NULL; }
    return value;
}

static BOOL WriteAll(HANDLE file, const void *buffer, DWORD size)
{
    const BYTE *at = buffer;
    DWORD put;
    for (; size > 0; at += put, size -= put) if (!WriteFile(file, at, size, &put, NULL)) return FALSE;
    return TRUE;
}

static BOOL IsSystem(void)
{
    HANDLE token;
    BYTE user[256];
    DWORD size;
    BOOL result = FALSE;
    /* A custom action can run as someone else than the process it is in. */
    if (!OpenThreadToken(GetCurrentThread(), TOKEN_QUERY, TRUE, &token) && !OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return FALSE;
    if (GetTokenInformation(token, TokenUser, user, sizeof user, &size)) result = IsWellKnownSid(((TOKEN_USER *)user)->User.Sid, WinLocalSystemSid);
    CloseHandle(token);
    return result;
}

static DWORD SaveBinary(MSIHANDLE install, const wchar_t *name, const wchar_t *path)
{
    MSIHANDLE database = MsiGetActiveDatabase(install), view = 0, record = 0;
    wchar_t query[200];
    char *buffer = HeapAlloc(GetProcessHeap(), 0, 65536);
    HANDLE file = INVALID_HANDLE_VALUE;
    DWORD status = ERROR_OUTOFMEMORY, size;
    wsprintfW(query, L"SELECT `Data` FROM `Binary` WHERE `Name` = '%ls'", name);
    if (!buffer || !database) goto done;
    if ((status = MsiDatabaseOpenViewW(database, query, &view)) || (status = MsiViewExecute(view, 0)) || (status = MsiViewFetch(view, &record))) goto done;
    file = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, 0, NULL);
    if (file == INVALID_HANDLE_VALUE) { status = GetLastError(); goto done; }
    do
    {
        size = 65536;
        if ((status = MsiRecordReadStream(record, 1, buffer, &size))) goto done;
        if (!WriteAll(file, buffer, size)) { status = GetLastError(); goto done; }
    } while (size > 0);
done:
    if (file != INVALID_HANDLE_VALUE) CloseHandle(file);
    if (record) MsiCloseHandle(record);
    if (view) MsiCloseHandle(view);
    if (database) MsiCloseHandle(database);
    Release(buffer);
    return status;
}

static UINT CALLBACK OnCabinet(PVOID context, UINT notification, UINT_PTR first, UINT_PTR second)
{
    (void)second;
    if (notification == SPFILENOTIFY_FILEINCABINET)
    {
        FILE_IN_CABINET_INFO_W *info = (FILE_IN_CABINET_INFO_W *)first;
        const wchar_t *name;
        /* Only plain names. The cabinet has no folders. */
        for (name = info->NameInCabinet; *name; name++) if (*name == L'\\' || *name == L'/' || *name == L':') return FILEOP_SKIP;
        lstrcpyW(info->FullTargetName, (const wchar_t *)context);
        lstrcatW(info->FullTargetName, L"\\");
        lstrcatW(info->FullTargetName, info->NameInCabinet);
        return FILEOP_DOIT;
    }
    if (notification == SPFILENOTIFY_FILEEXTRACTED) return ((FILEPATHS_W *)first)->Win32Error;
    return NO_ERROR;
}

static DWORD SaveSettings(MSIHANDLE install, const wchar_t *path)
{
    wchar_t *text = GetProperty(install, L"OpenPackagerWarning");
    DWORD status = ERROR_SUCCESS;
    int size;
    char *bytes = NULL;
    HANDLE file;
    if (!text) return ERROR_NO_DATA;
    size = WideCharToMultiByte(CP_UTF8, 0, text, -1, NULL, 0, NULL, NULL);
    if ((bytes = HeapAlloc(GetProcessHeap(), 0, size)))
    {
        WideCharToMultiByte(CP_UTF8, 0, text, -1, bytes, size, NULL, NULL);
        file = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, 0, NULL);
        if (file == INVALID_HANDLE_VALUE || !WriteAll(file, bytes, size - 1)) status = GetLastError();
        if (file != INVALID_HANDLE_VALUE) CloseHandle(file);
    }
    else status = ERROR_OUTOFMEMORY;
    Release(bytes); Release(text);
    return status;
}

static void SendPair(HANDLE pipe, const wchar_t *name, const wchar_t *value)
{
    WriteAll(pipe, name, (lstrlenW(name) + 1) * sizeof(wchar_t));
    WriteAll(pipe, value, (lstrlenW(value) + 1) * sizeof(wchar_t));
}

/* Tells the popup about this installation, over a pipe because a property can be a password. The popup reads all of it before it writes anything. */
static void SendProperties(MSIHANDLE install, HANDLE pipe)
{
    MSIHANDLE database = MsiGetActiveDatabase(install), view = 0, record = 0;
    size_t i;
    /* The name is in the first column, which is not called Property as it is in the table that is stored. */
    UINT status = database ? MsiDatabaseOpenViewW(database, L"SELECT * FROM `_Property`", &view) : ERROR_INVALID_HANDLE;
    if (status == ERROR_SUCCESS) status = MsiViewExecute(view, 0);
    if (status != ERROR_SUCCESS) LogError(install, L"The command line could not be read", status);
    else
        while (MsiViewFetch(view, &record) == ERROR_SUCCESS)
        {
            wchar_t name[256], *value, *at;
            DWORD length = 256;
            BOOL isPublic = MsiRecordGetStringW(record, 1, name, &length) == ERROR_SUCCESS;
            MsiCloseHandle(record);
            for (at = name; isPublic && *at; at++) if (*at >= L'a' && *at <= L'z') isPublic = FALSE;
            if (isPublic && (value = GetProperty(install, name))) { SendPair(pipe, name, value); Release(value); }
        }
    if (view) MsiCloseHandle(view);
    if (database) MsiCloseHandle(database);
    for (i = 0; i < sizeof Extra / sizeof *Extra; i++)
    {
        wchar_t *value = GetProperty(install, Extra[i]);
        if (value) SendPair(pipe, Extra[i], value);
        Release(value);
    }
}

/* Writes each line that the popup prints to the log, until it ends. */
static void CopyToLog(MSIHANDLE install, HANDLE pipe)
{
    const DWORD longest = 2000;
    char *line = HeapAlloc(GetProcessHeap(), 0, longest + 1), next;
    wchar_t *text = Allocate(longest);
    DWORD used = 0, got;
    for (;;)
    {
        BOOL more = line && text && ReadFile(pipe, &next, 1, &got, NULL) && got == 1;
        if (more && next != '\n' && used < longest) { if (next != '\r') line[used++] = next; continue; }
        if (used > 0)
        {
            line[used] = 0;
            if (MultiByteToWideChar(CP_UTF8, 0, line, -1, text, longest + 1)) Log(install, text);
            /* The character that did not fit. */
            used = 0;
            if (more && next != '\n') line[used++] = next;
        }
        if (!more) break;
    }
    Release(line); Release(text);
}

static DWORD Ask(MSIHANDLE install, const wchar_t *folder, DWORD *answer)
{
    SECURITY_ATTRIBUTES inherit = { sizeof inherit, NULL, TRUE };
    HANDLE fromPopup = NULL, toUs = NULL, fromUs = NULL, toPopup = NULL, pass[2];
    LPPROC_THREAD_ATTRIBUTE_LIST list = NULL;
    SIZE_T size = 0;
    STARTUPINFOEXW startup;
    PROCESS_INFORMATION process;
    wchar_t command[MAX_PATH * 3];
    DWORD status = ERROR_SUCCESS;

    ZeroMemory(&startup, sizeof startup);
    if (!CreatePipe(&fromPopup, &toUs, &inherit, 0) || !CreatePipe(&fromUs, &toPopup, &inherit, 0)) { status = GetLastError(); goto done; }
    SetHandleInformation(fromPopup, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(toPopup, HANDLE_FLAG_INHERIT, 0);
    pass[0] = toUs; pass[1] = fromUs;
    InitializeProcThreadAttributeList(NULL, 1, 0, &size);
    if (!(list = HeapAlloc(GetProcessHeap(), 0, size)) || !InitializeProcThreadAttributeList(list, 1, 0, &size)) { status = GetLastError(); goto done; }
    startup.StartupInfo.cb = sizeof startup;
    startup.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
    startup.StartupInfo.hStdInput = fromUs;
    startup.StartupInfo.hStdOutput = startup.StartupInfo.hStdError = toUs;
    startup.lpAttributeList = list;
    wsprintfW(command, L"\"%ls\\OpenPackager.Popup.exe\" --decide \"%ls\"", folder, folder);
    if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, pass, sizeof pass, NULL, NULL)
        || !CreateProcessW(NULL, command, NULL, NULL, TRUE, CREATE_NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT, NULL, folder, &startup.StartupInfo, &process)) { status = GetLastError(); goto done; }
    CloseHandle(process.hThread);
    /* Our copies must go, or neither side ever sees that the other has finished. */
    CloseHandle(toUs); CloseHandle(fromUs); toUs = fromUs = NULL;
    SendProperties(install, toPopup);
    CloseHandle(toPopup); toPopup = NULL;
    CopyToLog(install, fromPopup);
    WaitForSingleObject(process.hProcess, INFINITE);
    GetExitCodeProcess(process.hProcess, answer);
    CloseHandle(process.hProcess);
done:
    if (list) { DeleteProcThreadAttributeList(list); HeapFree(GetProcessHeap(), 0, list); }
    if (fromPopup) CloseHandle(fromPopup);
    if (toUs) CloseHandle(toUs);
    if (fromUs) CloseHandle(fromUs);
    if (toPopup) CloseHandle(toPopup);
    return status;
}

static void DeleteFolder(const wchar_t *folder)
{
    wchar_t path[MAX_PATH * 2];
    WIN32_FIND_DATAW found;
    HANDLE search;
    int attempt;
    wsprintfW(path, L"%ls\\*", folder);
    search = FindFirstFileW(path, &found);
    if (search != INVALID_HANDLE_VALUE)
    {
        do
            if (!(found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY))
            {
                wsprintfW(path, L"%ls\\%ls", folder, found.cFileName);
                /* A program that has just ended can stay in use for a moment, for a virus scanner as an example. */
                for (attempt = 0; attempt < 20 && !DeleteFileW(path) && GetLastError() != ERROR_FILE_NOT_FOUND; attempt++) Sleep(250);
            }
        while (FindNextFileW(search, &found));
        FindClose(search);
    }
    RemoveDirectoryW(folder);
}

__declspec(dllexport) UINT WINAPI Warn(MSIHANDLE install)
{
    wchar_t root[MAX_PATH], folder[MAX_PATH], path[MAX_PATH * 2];
    DWORD status, answer = 0;

    if (!IsSystem()) { Log(install, L"Not shown, because this installation was not started by the system."); return ERROR_SUCCESS; }
    /* Only administrators can write to the Windows folder, so nobody can swap a file between unpacking it and starting it. */
    if (!GetSystemWindowsDirectoryW(root, MAX_PATH - 40)) return ERROR_SUCCESS;
    lstrcatW(root, L"\\OpenPackager");
    CreateDirectoryW(root, NULL);
    wsprintfW(folder, L"%ls\\run-%lx-%lx", root, GetTickCount(), GetCurrentProcessId());
    if (!CreateDirectoryW(folder, NULL)) { LogError(install, L"The folder for the message could not be made", GetLastError()); return ERROR_SUCCESS; }

    wsprintfW(path, L"%ls\\settings.json", folder);
    status = SaveSettings(install, path);
    if (status == ERROR_SUCCESS)
    {
        wsprintfW(path, L"%ls\\files.cab", folder);
        status = SaveBinary(install, L"OpenPackagerWarningFiles", path);
        if (status == ERROR_SUCCESS && !SetupIterateCabinetW(path, 0, OnCabinet, folder)) status = GetLastError();
        DeleteFileW(path);
    }
    if (status != ERROR_SUCCESS) LogError(install, L"The message could not be unpacked", status);
    else
    {
        wsprintfW(path, L"%ls\\Logo", folder);
        SaveBinary(install, L"OpenPackagerWarningLogo", path);
        wsprintfW(path, L"%ls\\Icon", folder);
        SaveBinary(install, L"OpenPackagerWarningIcon", path);
        status = Ask(install, folder, &answer);
        if (status != ERROR_SUCCESS) LogError(install, L"The message could not be started", status);
        else if (answer != 0 && answer != STOPPED) LogError(install, L"The message ended unexpectedly", answer);
    }
    DeleteFolder(folder);
    /* Stays when an installation is waiting in it. */
    RemoveDirectoryW(root);
    return answer == STOPPED ? ERROR_INSTALL_USEREXIT : ERROR_SUCCESS;
}

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) DisableThreadLibraryCalls(module);
    return TRUE;
}
