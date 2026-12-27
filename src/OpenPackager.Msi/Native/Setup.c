/*
 * Setup.exe: installs what a package needs first, then the MSI inside it.
 *
 * SetupBuilder copies this program, gives it an icon, a manifest and version information, and appends the contents:
 *   uint32 length and UTF-16 text of the instructions, uint32 number of files, then for each uint16 length and UTF-16 name, uint64 size, data.
 * The instructions are lines with fields separated by character 31, see Load below.
 *
 * It usually runs with administrator rights from a downloads folder, so it takes no DLL from there, and it unpacks to a
 * folder that nobody without those rights can change.
 */
#include <windows.h>
#include <commctrl.h>
#include <shellapi.h>
#include <sddl.h>
#include <winhttp.h>
#include <wintrust.h>
#include <softpub.h>
#include <bcrypt.h>
#include <stdio.h>
#include <wchar.h>

#define COUNT(a) (sizeof(a) / sizeof *(a))
#define MAXITEMS 32
#define SEPARATOR 31

/* Filled in by SetupBuilder, which looks for the marker. */
static volatile const struct { char marker[16]; ULONGLONG offset; } contents = { "OPENPACKAGERDATA", 0 };

typedef struct { WCHAR *f[15]; BOOL missing, chosen; HWND box; } Item; /* name, check, root, key, value, version, source, address, hash, signer, arguments, codes, optional: 1 chosen at first or 0 not, size */
enum { NAME = 1, CHECK, ROOT, KEY, VALUE, VERSION, SOURCE, ADDRESS, HASH, SIGNER, ARGUMENTS, CODES, EXTRA, ADDS };

static Item items[MAXITEMS];
static int itemCount, missingCount;
static WCHAR *texts[32], *package[8]; /* file, product, shows wizard, product code, per user, architecture, cabinets that end with | */
static WCHAR folder[MAX_PATH], logPath[MAX_PATH], problem[2048];
static WCHAR properties[8192];
static BOOL quiet, passive, uninstall, restart, cancelled, busy, allExtras, noExtras;
static HANDLE self;
static HWND window, status, bar, list, extras, install, cancel;
static HFONT font, large;
static int result = 1, dpi = 96;

/* ---- Functions from DLLs that are only loaded from System32 ---- */

static HMODULE System(const WCHAR *name) { return LoadLibraryExW(name, NULL, LOAD_LIBRARY_SEARCH_SYSTEM32); }
#define FROM(library, function) ((__typeof__(&function))(void *)GetProcAddress(library, #function))

/* ---- Contents ---- */

static BOOL Read(void *buffer, DWORD size) { DWORD read; return ReadFile(self, buffer, size, &read, NULL) && read == size; }

static WCHAR *Next(WCHAR **at, WCHAR end)
{
    WCHAR *start = *at, *stop = wcschr(start, end);
    if (stop) { *stop = 0; *at = stop + 1; } else *at = start + wcslen(start);
    return start;
}

/* P: a prerequisite. T: a text, by number. N: the main language. L: a text in another language. M: the package. */
static BOOL Load(void)
{
    WCHAR path[MAX_PATH], *text, *at;
    LARGE_INTEGER start;
    LANGID user = GetUserDefaultUILanguage();
    DWORD length;
    static BOOL exact[COUNT(texts)], mainLanguage;
    GetModuleFileNameW(NULL, path, COUNT(path));
    self = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, 0, NULL);
    start.QuadPart = (LONGLONG)contents.offset;
    if (self == INVALID_HANDLE_VALUE || !contents.offset || !SetFilePointerEx(self, start, NULL, FILE_BEGIN) || !Read(&length, 4) || length > 4000000) return FALSE;
    text = calloc(length + 2, 1);
    if (!text || !Read(text, length)) return FALSE;
    for (at = text; *at;)
    {
        WCHAR *line = Next(&at, L'\n'), *field = line, *kind = Next(&field, SEPARATOR);
        int i;
        if (*kind == 'N') mainLanguage = PRIMARYLANGID(_wtoi(field)) == PRIMARYLANGID(user);
        else if (*kind == 'P' && itemCount < MAXITEMS) { for (i = 1; i < 15; i++) items[itemCount].f[i] = Next(&field, SEPARATOR); itemCount++; }
        else if (*kind == 'T') { i = _wtoi(Next(&field, SEPARATOR)); if (i >= 0 && i < (int)COUNT(texts)) texts[i] = field; }
        else if (*kind == 'L')
        {
            /* Austrian German can use German, but the ways of writing Chinese differ. */
            int language;
            i = _wtoi(Next(&field, SEPARATOR));
            language = _wtoi(Next(&field, SEPARATOR));
            if (i >= 0 && i < (int)COUNT(texts) && (language == user || (!exact[i] && !mainLanguage && PRIMARYLANGID(language) == PRIMARYLANGID(user) && PRIMARYLANGID(user) != LANG_CHINESE))) { texts[i] = field; exact[i] = language == user; }
        }
        else if (*kind == 'M') for (i = 0; i < (int)COUNT(package); i++) package[i] = Next(&field, SEPARATOR);
    }
    return package[0] != NULL;
}

/* Fills in {0} and {1}, and turns | into a new line. */
static const WCHAR *Text(int number, const WCHAR *first, const WCHAR *second)
{
    static WCHAR buffers[4][2048];
    static int turn;
    WCHAR *out = buffers[turn = (turn + 1) % 4], *end = out + 2040;
    const WCHAR *in = number < (int)COUNT(texts) && texts[number] ? texts[number] : L"";
    while (*in && out < end)
    {
        const WCHAR *value = in[0] == '{' && in[2] == '}' ? in[1] == '0' ? first : second : NULL;
        if (value) { while (*value && out < end) *out++ = *value++; in += 3; }
        else { *out++ = *in == '|' ? '\n' : *in; in++; }
    }
    *out = 0;
    return buffers[turn];
}
enum { T_TITLE, T_NEEDED, T_INSTALL, T_CANCEL, T_CLOSE, T_DOWNLOADING, T_INSTALLING, T_DONE, T_RESTART, T_FAILED, T_DOWNLOADFAILED, T_UNTRUSTED, T_DAMAGED, T_ARCHITECTURE, T_REMOVING, T_REMOVED, T_CANCELLED, T_NOTBESIDE, T_OPTIONAL, T_ADDS };

static BOOL IsElevated(void)
{
    HANDLE token;
    TOKEN_ELEVATION elevation = { 0 };
    DWORD size;
    BOOL ok = OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token);
    if (ok) { ok = GetTokenInformation(token, TokenElevation, &elevation, sizeof elevation, &size); CloseHandle(token); }
    return ok && elevation.TokenIsElevated;
}

/* A package for everyone or for one person, as whoever installs it decides. */
static BOOL HasChoice(void) { return package[4][0] == '2' || package[4][0] == '3'; }

/* Whether it goes to everyone when no window asks. */
static BOOL IsForEveryone(void)
{
    if (uninstall)
    {
        WCHAR path[256];
        HKEY key;
        swprintf(path, COUNT(path), L"Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\%ls", package[3]);
        if (RegOpenKeyExW(HKEY_CURRENT_USER, path, 0, KEY_READ | KEY_WOW64_64KEY, &key)) return TRUE;
        RegCloseKey(key);
        return FALSE;
    }
    if (wcsstr(properties, L" ALLUSERS=\"1\"")) return TRUE;
    if (wcsstr(properties, L" MSIINSTALLPERUSER=\"1\"")) return FALSE;
    return package[4][0] != '3';
}

/* A folder that only administrators can write to. The user's own Temp folder is not safe for that: its owner can swap the folder. */
static BOOL MakeFolder(void)
{
    BOOL perUser = package[4][0] == '1' || (HasChoice() && !IsElevated());
    SECURITY_ATTRIBUTES security = { sizeof security, NULL, FALSE };
    WCHAR root[MAX_PATH];
    GUID id;
    BYTE *b = (BYTE *)&id;
    HMODULE bcrypt = System(L"bcrypt.dll");
    if (!bcrypt || FROM(bcrypt, BCryptGenRandom)(NULL, b, sizeof id, BCRYPT_USE_SYSTEM_PREFERRED_RNG)) return FALSE;
    if (perUser) GetTempPathW(COUNT(root), root);
    else
    {
        GetSystemWindowsDirectoryW(root, COUNT(root) - 8);
        wcscat(root, L"\\Temp\\");
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(L"O:BAD:P(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)", SDDL_REVISION_1, &security.lpSecurityDescriptor, NULL)) return FALSE;
    }
    swprintf(folder, COUNT(folder), L"%lsopkg-%02x%02x%02x%02x%02x%02x%02x%02x", root, b[0], b[1], b[2], b[3], b[4], b[5], b[6], b[7]);
    return CreateDirectoryW(folder, perUser ? NULL : &security); /* Fails when it exists, so it is always our own. */
}

/* Deletes what is in the folder, or leaves that to the next start of Windows. */
static void EmptyFolder(BOOL later)
{
    WCHAR path[MAX_PATH * 2];
    WIN32_FIND_DATAW found;
    HANDLE search;
    swprintf(path, COUNT(path), L"%ls\\*", folder);
    search = FindFirstFileW(path, &found);
    if (search == INVALID_HANDLE_VALUE) return;
    do if (!(found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY))
    {
        swprintf(path, COUNT(path), L"%ls\\%ls", folder, found.cFileName);
        if (!DeleteFileW(path) && later) MoveFileExW(path, NULL, MOVEFILE_DELAY_UNTIL_REBOOT);
    }
    while (FindNextFileW(search, &found));
    FindClose(search);
}

static void RemoveFolder(void)
{
    int tries;
    if (!folder[0]) return;
    /* What ran in it a moment ago can still hold it, and so can a virus scanner. */
    for (tries = 0; tries < 50; tries++)
    {
        EmptyFolder(FALSE);
        if (RemoveDirectoryW(folder) || GetLastError() == ERROR_PATH_NOT_FOUND || GetLastError() == ERROR_FILE_NOT_FOUND) return;
        Sleep(200);
    }
    /* Only administrators may ask for this, and only their folder is safe from being swapped until then. */
    if (package[4][0] == '1') return;
    EmptyFolder(TRUE);
    MoveFileExW(folder, NULL, MOVEFILE_DELAY_UNTIL_REBOOT);
}

/* Unpacks one of the files. */
static BOOL Unpack(const WCHAR *wanted)
{
    static BYTE buffer[1 << 16];
    LARGE_INTEGER start;
    DWORD length, count, written;
    start.QuadPart = (LONGLONG)contents.offset;
    if (!SetFilePointerEx(self, start, NULL, FILE_BEGIN) || !Read(&length, 4)) return FALSE;
    start.QuadPart = length;
    if (!SetFilePointerEx(self, start, NULL, FILE_CURRENT) || !Read(&count, 4)) return FALSE;
    while (count--)
    {
        WORD nameLength;
        WCHAR name[MAX_PATH], path[MAX_PATH * 2];
        ULONGLONG size;
        HANDLE file;
        BOOL ok = TRUE;
        if (!Read(&nameLength, 2) || nameLength >= COUNT(name) || !Read(name, nameLength * 2) || !Read(&size, 8)) return FALSE;
        name[nameLength] = 0;
        if (wcscmp(name, wanted)) { start.QuadPart = (LONGLONG)size; if (!SetFilePointerEx(self, start, NULL, FILE_CURRENT)) return FALSE; continue; }
        swprintf(path, COUNT(path), L"%ls\\%ls", folder, name);
        file = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, 0, NULL);
        if (file == INVALID_HANDLE_VALUE) return FALSE;
        while (size && ok)
        {
            DWORD part = size > sizeof buffer ? sizeof buffer : (DWORD)size;
            ok = Read(buffer, part) && WriteFile(file, buffer, part, &written, NULL) && written == part;
            size -= part;
        }
        CloseHandle(file);
        return ok;
    }
    return FALSE;
}

/* A file in the folder of this program. */
static void Beside(const WCHAR *name, WCHAR *path, int size)
{
    WCHAR *last;
    GetModuleFileNameW(NULL, path, MAX_PATH);
    last = wcsrchr(path, '\\') + 1;
    swprintf(last, size - (last - path), L"%ls", name);
}

/* ---- Checks ---- */

/* Compares versions such as v14.40.33810.00 part by part. */
static int CompareVersions(const WCHAR *a, const WCHAR *b)
{
    int i;
    if (*a == 'v' || *a == 'V') a++;
    for (i = 0; i < 4; i++)
    {
        WCHAR *x, *y;
        ULONG m = wcstoul(a, &x, 10), n = wcstoul(b, &y, 10);
        if (m != n) return m < n ? -1 : 1;
        a = *x == '.' ? x + 1 : x + wcslen(x);
        b = *y == '.' ? y + 1 : y + wcslen(y);
    }
    return 0;
}

static BOOL HasRegistryValue(Item *item)
{
    HKEY root = wcscmp(item->f[ROOT], L"HKCU") ? HKEY_LOCAL_MACHINE : HKEY_CURRENT_USER, key;
    REGSAM views[] = { KEY_WOW64_64KEY, KEY_WOW64_32KEY };
    int i;
    for (i = 0; i < 2; i++)
    {
        BYTE data[1024] = { 0 };
        DWORD size = sizeof data - 2, type = 0;
        LONG error;
        if (RegOpenKeyExW(root, item->f[KEY], 0, KEY_READ | views[i], &key)) continue;
        /* Without a name or a version, it is enough that the key exists. */
        if (!item->f[VALUE][0] && !item->f[VERSION][0]) { RegCloseKey(key); return TRUE; }
        error = RegQueryValueExW(key, item->f[VALUE], NULL, &type, data, &size);
        RegCloseKey(key);
        if (error) continue;
        if (!item->f[VERSION][0]) return TRUE;
        if (type == REG_DWORD) { if (*(DWORD *)data >= wcstoul(item->f[VERSION], NULL, 10)) return TRUE; }
        else if ((type == REG_SZ || type == REG_EXPAND_SZ) && CompareVersions((WCHAR *)data, item->f[VERSION]) >= 0) return TRUE;
    }
    return FALSE;
}

/* Looks for a subfolder named after a version with the same first number, such as shared\Microsoft.NETCore.App\10.0.3. */
static BOOL HasVersionFolder(Item *item)
{
    WCHAR path[MAX_PATH * 2];
    WIN32_FIND_DATAW found;
    HANDLE search;
    BOOL has = FALSE;
    if (!ExpandEnvironmentStringsW(item->f[KEY], path, MAX_PATH)) return FALSE;
    wcscat(path, L"\\*");
    search = FindFirstFileW(path, &found);
    if (search == INVALID_HANDLE_VALUE) return FALSE;
    do has = (found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) && wcstoul(found.cFileName, NULL, 10) == wcstoul(item->f[VERSION], NULL, 10) && !wcschr(found.cFileName, '-') && CompareVersions(found.cFileName, item->f[VERSION]) >= 0;
    while (!has && FindNextFileW(search, &found));
    FindClose(search);
    return has;
}

static BOOL HasFile(Item *item)
{
    WCHAR path[MAX_PATH], text[64];
    DWORD size, ignored;
    void *data, *redirection = NULL;
    VS_FIXEDFILEINFO *info;
    UINT length;
    HMODULE version;
    BOOL has;
    if (!ExpandEnvironmentStringsW(item->f[KEY], path, COUNT(path))) return FALSE;
    Wow64DisableWow64FsRedirection(&redirection);
    has = GetFileAttributesW(path) != INVALID_FILE_ATTRIBUTES;
    if (has && item->f[VERSION][0])
    {
        has = FALSE;
        Wow64RevertWow64FsRedirection(redirection);
        version = System(L"version.dll");
        Wow64DisableWow64FsRedirection(&redirection);
        size = version ? FROM(version, GetFileVersionInfoSizeW)(path, &ignored) : 0;
        data = size ? malloc(size) : NULL;
        if (data && FROM(version, GetFileVersionInfoW)(path, 0, size, data) && FROM(version, VerQueryValueW)(data, L"\\", (void **)&info, &length))
        {
            swprintf(text, COUNT(text), L"%u.%u.%u.%u", HIWORD(info->dwFileVersionMS), LOWORD(info->dwFileVersionMS), HIWORD(info->dwFileVersionLS), LOWORD(info->dwFileVersionLS));
            has = CompareVersions(text, item->f[VERSION]) >= 0;
        }
        free(data);
    }
    Wow64RevertWow64FsRedirection(redirection);
    return has;
}

static BOOL IsInstalled(Item *item)
{
    switch (item->f[CHECK][0]) { case 'R': return HasRegistryValue(item); case 'V': return HasVersionFolder(item); case 'F': return HasFile(item); }
    return FALSE;
}

/* ---- Downloads ---- */

static BOOL Download(Item *item, const WCHAR *path)
{
    HMODULE http = System(L"winhttp.dll");
    WCHAR host[256], address[4096], extra[2048] = L"";
    URL_COMPONENTS parts = { .dwStructSize = sizeof parts, .lpszHostName = host, .dwHostNameLength = COUNT(host), .lpszUrlPath = address, .dwUrlPathLength = 2000, .lpszExtraInfo = extra, .dwExtraInfoLength = COUNT(extra) };
    HINTERNET session = NULL, connection = NULL, request = NULL;
    HANDLE file = INVALID_HANDLE_VALUE;
    DWORD code = 0, size = sizeof code, read, written, total = 0, done = 0;
    BOOL ok = FALSE;
    static BYTE buffer[1 << 16];
    if (!http || !FROM(http, WinHttpCrackUrl)(item->f[ADDRESS], 0, 0, &parts) || parts.nScheme != INTERNET_SCHEME_HTTPS) return FALSE;
    wcscat(address, extra);
    session = FROM(http, WinHttpOpen)(L"Setup", WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY, NULL, NULL, 0);
    if (!session) session = FROM(http, WinHttpOpen)(L"Setup", WINHTTP_ACCESS_TYPE_DEFAULT_PROXY, NULL, NULL, 0);
    if (session) connection = FROM(http, WinHttpConnect)(session, host, parts.nPort, 0);
    if (connection) request = FROM(http, WinHttpOpenRequest)(connection, L"GET", address, NULL, NULL, NULL, WINHTTP_FLAG_SECURE);
    /* Redirects are followed, but by default never from https to http. */
    if (request && FROM(http, WinHttpSendRequest)(request, NULL, 0, NULL, 0, 0, 0) && FROM(http, WinHttpReceiveResponse)(request, NULL)
        && FROM(http, WinHttpQueryHeaders)(request, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, NULL, &code, &size, NULL) && code == 200)
    {
        size = sizeof total;
        FROM(http, WinHttpQueryHeaders)(request, WINHTTP_QUERY_CONTENT_LENGTH | WINHTTP_QUERY_FLAG_NUMBER, NULL, &total, &size, NULL);
        file = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, 0, NULL);
        ok = file != INVALID_HANDLE_VALUE;
        while (ok && !cancelled)
        {
            ok = FROM(http, WinHttpReadData)(request, buffer, sizeof buffer, &read);
            if (!ok || !read) break;
            ok = WriteFile(file, buffer, read, &written, NULL) && written == read;
            done += read;
            if (window && total) PostMessageW(window, WM_APP + 2, (WPARAM)(done / (total / 1000 + 1)), 0);
        }
        if (total && done != total) ok = FALSE;
        if (file != INVALID_HANDLE_VALUE) CloseHandle(file);
    }
    if (request) FROM(http, WinHttpCloseHandle)(request);
    if (connection) FROM(http, WinHttpCloseHandle)(connection);
    if (session) FROM(http, WinHttpCloseHandle)(session);
    return ok && !cancelled;
}

static BOOL HasHash(const WCHAR *path, const WCHAR *expected)
{
    HMODULE bcrypt = System(L"bcrypt.dll");
    BCRYPT_ALG_HANDLE algorithm = NULL;
    BCRYPT_HASH_HANDLE hash = NULL;
    static BYTE buffer[1 << 16];
    BYTE value[32];
    WCHAR text[65];
    DWORD read;
    int i;
    BOOL ok;
    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, 0, NULL);
    ok = file != INVALID_HANDLE_VALUE && !FROM(bcrypt, BCryptOpenAlgorithmProvider)(&algorithm, BCRYPT_SHA256_ALGORITHM, NULL, 0) && !FROM(bcrypt, BCryptCreateHash)(algorithm, &hash, NULL, 0, NULL, 0, 0);
    while (ok && (ok = ReadFile(file, buffer, sizeof buffer, &read, NULL)) && read) ok = !FROM(bcrypt, BCryptHashData)(hash, buffer, read, 0);
    ok = ok && !FROM(bcrypt, BCryptFinishHash)(hash, value, sizeof value, 0);
    if (hash) FROM(bcrypt, BCryptDestroyHash)(hash);
    if (algorithm) FROM(bcrypt, BCryptCloseAlgorithmProvider)(algorithm, 0);
    if (file != INVALID_HANDLE_VALUE) CloseHandle(file);
    if (!ok) return FALSE;
    for (i = 0; i < 32; i++) swprintf(text + i * 2, 3, L"%02x", value[i]);
    return !_wcsicmp(text, expected);
}

/* The signature must be valid on this computer and belong to the expected company. */
static BOOL IsSignedBy(const WCHAR *path, const WCHAR *signer)
{
    HMODULE trust = System(L"wintrust.dll"), crypt = System(L"crypt32.dll");
    GUID policy = WINTRUST_ACTION_GENERIC_VERIFY_V2;
    WINTRUST_FILE_INFO file = { .cbStruct = sizeof file, .pcwszFilePath = path };
    WINTRUST_DATA data = { .cbStruct = sizeof data, .dwUIChoice = WTD_UI_NONE, .fdwRevocationChecks = WTD_REVOKE_NONE, .dwUnionChoice = WTD_CHOICE_FILE, .pFile = &file, .dwStateAction = WTD_STATEACTION_VERIFY };
    WCHAR name[256] = L"";
    BOOL ok;
    if (!trust || !crypt) return FALSE;
    ok = !FROM(trust, WinVerifyTrust)(INVALID_HANDLE_VALUE, &policy, &data);
    if (ok)
    {
        CRYPT_PROVIDER_DATA *provider = FROM(trust, WTHelperProvDataFromStateData)(data.hWVTStateData);
        CRYPT_PROVIDER_SGNR *who = provider ? FROM(trust, WTHelperGetProvSignerFromChain)(provider, 0, FALSE, 0) : NULL;
        CRYPT_PROVIDER_CERT *certificate = who ? FROM(trust, WTHelperGetProvCertFromChain)(who, 0) : NULL;
        ok = certificate && FROM(crypt, CertGetNameStringW)(certificate->pCert, CERT_NAME_SIMPLE_DISPLAY_TYPE, 0, NULL, name, COUNT(name)) > 1 && !_wcsicmp(name, signer);
    }
    data.dwStateAction = WTD_STATEACTION_CLOSE;
    FROM(trust, WinVerifyTrust)(INVALID_HANDLE_VALUE, &policy, &data);
    return ok;
}

/* ---- Installing ---- */

static void Show(const WCHAR *text) { if (window) SendMessageW(window, WM_APP + 1, 0, (LPARAM)text); }
static int Fail(const WCHAR *text, int code) { wcsncpy(problem, text, COUNT(problem) - 1); return code; }

static BOOL Run(WCHAR *command, DWORD *code)
{
    STARTUPINFOW start = { .cb = sizeof start };
    PROCESS_INFORMATION process;
    if (!CreateProcessW(NULL, command, NULL, NULL, FALSE, 0, NULL, folder, &start, &process))
    {
        /* A package for one user runs without administrator rights, but what it needs may ask for them. */
        SHELLEXECUTEINFOW elevated = { .cbSize = sizeof elevated, .fMask = SEE_MASK_NOCLOSEPROCESS, .lpVerb = L"runas", .lpDirectory = folder, .nShow = SW_SHOWNORMAL };
        WCHAR *end = wcschr(command + 1, '"');
        if (GetLastError() != ERROR_ELEVATION_REQUIRED || quiet || !end) return FALSE;
        *end = 0;
        elevated.lpFile = command + 1; elevated.lpParameters = end + 1;
        if (!ShellExecuteExW(&elevated) || !elevated.hProcess) return FALSE;
        WaitForSingleObject(elevated.hProcess, INFINITE);
        GetExitCodeProcess(elevated.hProcess, code);
        CloseHandle(elevated.hProcess);
        return TRUE;
    }
    WaitForSingleObject(process.hProcess, INFINITE);
    GetExitCodeProcess(process.hProcess, code);
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return TRUE;
}

/* The codes that count as success, such as 0,3010,1638. */
static BOOL IsSuccess(const WCHAR *codes, DWORD code)
{
    WCHAR *end;
    while (*codes)
    {
        if (wcstoul(codes, &end, 10) == code && end != codes) return TRUE;
        codes = wcschr(codes, ',');
        if (!codes) break;
        codes++;
    }
    return FALSE;
}

static int InstallItem(Item *item)
{
    WCHAR path[MAX_PATH * 2], *command, *extension, number[16];
    DWORD code;
    BOOL started, beside = item->f[SOURCE][0] == 'B';
    HANDLE hold = INVALID_HANDLE_VALUE;
    if (beside)
    {
        /* Too large to be inside, so it is next to this program. It stays open, so that nobody can replace it after the check. */
        Beside(item->f[ADDRESS], path, COUNT(path));
        Show(Text(T_INSTALLING, item->f[NAME], L""));
        hold = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, 0, NULL);
        if (hold == INVALID_HANDLE_VALUE || !HasHash(path, item->f[HASH])) { if (hold != INVALID_HANDLE_VALUE) CloseHandle(hold); return Fail(Text(T_NOTBESIDE, item->f[NAME], L""), 1603); }
    }
    else if (item->f[SOURCE][0] == 'D')
    {
        swprintf(path, COUNT(path), L"%ls\\prerequisite-%d.%ls", folder, (int)(item - items), wcsstr(item->f[ADDRESS], L".msi") ? L"msi" : L"exe");
        Show(Text(T_DOWNLOADING, item->f[NAME], L""));
        if (!Download(item, path)) return cancelled ? 1602 : Fail(Text(T_DOWNLOADFAILED, item->f[NAME], item->f[ADDRESS]), 1603);
        if (item->f[HASH][0] ? !HasHash(path, item->f[HASH]) : !IsSignedBy(path, item->f[SIGNER])) return Fail(Text(T_UNTRUSTED, item->f[NAME], L""), 1603);
    }
    else
    {
        if (!Unpack(item->f[ADDRESS])) return Fail(Text(T_DAMAGED, L"", L""), 1603);
        swprintf(path, COUNT(path), L"%ls\\%ls", folder, item->f[ADDRESS]);
    }
    Show(Text(T_INSTALLING, item->f[NAME], L""));
    command = calloc(32768, sizeof *command);
    extension = wcsrchr(path, '.');
    if (extension && !_wcsicmp(extension, L".msi")) { WCHAR system[MAX_PATH]; GetSystemDirectoryW(system, COUNT(system)); swprintf(command, 32768, L"\"%ls\\msiexec.exe\" /i \"%ls\" %ls", system, path, item->f[ARGUMENTS]); }
    else swprintf(command, 32768, L"\"%ls\" %ls", path, item->f[ARGUMENTS]);
    started = Run(command, &code);
    if (!started) code = GetLastError();
    free(command);
    if (beside) CloseHandle(hold); else DeleteFileW(path);
    if (started && (code == 3010 || code == 1641)) { restart = TRUE; return 0; }
    if (started && IsSuccess(item->f[CODES], code)) return 0;
    swprintf(number, COUNT(number), code > 0xFFFF ? L"0x%08lX" : L"%lu", code);
    return Fail(Text(T_FAILED, item->f[NAME], number), 1603);
}

static int InstallPackage(void)
{
    WCHAR *command = calloc(32768, sizeof *command), system[MAX_PATH], number[16];
    BOOL wizard = package[2][0] == '1' && !quiet && !passive && !uninstall;
    DWORD code = 1603;
    GetSystemDirectoryW(system, COUNT(system));
    if (uninstall) swprintf(command, 32768, L"\"%ls\\msiexec.exe\" /x %ls /qn /norestart /l*v \"%ls\" %ls", system, package[3], logPath, properties);
    else
    {
        WCHAR *cabinets = package[6];
        BOOL ok = Unpack(package[0]);
        while (ok && *cabinets) ok = Unpack(Next(&cabinets, '|'));
        if (!ok) return Fail(Text(T_DAMAGED, L"", L""), 1603);
        swprintf(command, 32768, L"\"%ls\\msiexec.exe\" /i \"%ls\\%ls\" %ls /norestart /l*v \"%ls\" %ls", system, folder, package[0], wizard ? L"" : L"/qn", logPath, properties);
    }
    Show(Text(uninstall ? T_REMOVING : T_INSTALLING, package[1], L""));
    /* The wizard has windows of its own. */
    if (wizard && window) ShowWindow(window, SW_HIDE);
    if (!Run(command, &code)) code = GetLastError();
    free(command);
    if (code == 3010 || code == 1641) { restart = TRUE; return 0; }
    if (!code) return 0;
    if (code == 1602) { cancelled = TRUE; return 1602; }
    swprintf(number, COUNT(number), L"%lu", code);
    Fail(Text(T_FAILED, package[1], number), 0);
    wcsncat(problem, L"\n\n", COUNT(problem) - wcslen(problem) - 1);
    wcsncat(problem, logPath, COUNT(problem) - wcslen(problem) - 1);
    return (int)code;
}

static DWORD WINAPI Work(void *unused)
{
    int i, code = 0;
    (void)unused;
    if (!MakeFolder()) code = Fail(Text(T_DAMAGED, L"", L""), 1603);
    for (i = 0; i < itemCount && !code && !cancelled && !uninstall; i++)
        if (items[i].missing && items[i].chosen)
        {
            code = InstallItem(&items[i]);
            /* The program works without it. The window still says what went wrong. */
            if (items[i].f[EXTRA][0] && code != 1602) code = 0;
        }
    if (!code && cancelled) code = 1602;
    if (!code) code = InstallPackage();
    RemoveFolder();
    result = code ? code : restart ? 3010 : 0;
    if (window) PostMessageW(window, WM_APP + 3, 0, 0);
    return 0;
}

/* ---- Window ---- */

static int Scale(int value) { return MulDiv(value, dpi, 96); }
static HWND Control(const WCHAR *type, const WCHAR *text, DWORD style, int x, int y, int width, int height, int id, HFONT with)
{
    HWND control = CreateWindowExW(0, type, text, WS_CHILD | WS_VISIBLE | style, Scale(x), Scale(y), Scale(width), Scale(height), window, (HMENU)(INT_PTR)id, NULL, NULL);
    SendMessageW(control, WM_SETFONT, (WPARAM)with, TRUE);
    return control;
}

static void Begin(void)
{
    int i;
    busy = TRUE;
    for (i = 0; i < itemCount; i++) if (items[i].box) { items[i].chosen = SendMessageW(items[i].box, BM_GETCHECK, 0, 0) == BST_CHECKED; ShowWindow(items[i].box, SW_HIDE); }
    ShowWindow(install, SW_HIDE);
    ShowWindow(list, SW_HIDE);
    ShowWindow(extras, SW_HIDE);
    ShowWindow(bar, SW_SHOW);
    ShowWindow(status, SW_SHOW);
    CloseHandle(CreateThread(NULL, 0, Work, NULL, 0, NULL));
}

static LRESULT CALLBACK OnMessage(HWND w, UINT message, WPARAM a, LPARAM b)
{
    switch (message)
    {
        case WM_COMMAND:
            if (LOWORD(a) == IDOK && !busy && IsWindowVisible(install)) Begin();
            else if (LOWORD(a) == IDCANCEL)
            {
                /* What is installing now cannot be stopped halfway, so this takes effect after it. */
                if (busy) { cancelled = TRUE; EnableWindow(cancel, FALSE); } else DestroyWindow(w);
            }
            return 0;
        case WM_CLOSE: SendMessageW(w, WM_COMMAND, IDCANCEL, 0); return 0;
        case WM_APP + 1:
            SetWindowTextW(status, (const WCHAR *)b);
            SendMessageW(bar, PBM_SETMARQUEE, FALSE, 0);
            SetWindowLongPtrW(bar, GWL_STYLE, GetWindowLongPtrW(bar, GWL_STYLE) | PBS_MARQUEE);
            SendMessageW(bar, PBM_SETMARQUEE, TRUE, 0);
            return 0;
        case WM_APP + 2:
            if (GetWindowLongPtrW(bar, GWL_STYLE) & PBS_MARQUEE) { SendMessageW(bar, PBM_SETMARQUEE, FALSE, 0); SetWindowLongPtrW(bar, GWL_STYLE, GetWindowLongPtrW(bar, GWL_STYLE) & ~PBS_MARQUEE); SendMessageW(bar, PBM_SETRANGE32, 0, 1000); }
            SendMessageW(bar, PBM_SETPOS, a, 0);
            return 0;
        case WM_APP + 3:
            busy = FALSE;
            if (passive || (package[2][0] == '1' && !problem[0] && !restart && !uninstall) || (cancelled && !problem[0])) { DestroyWindow(w); return 0; }
            ShowWindow(w, SW_SHOW);
            ShowWindow(bar, SW_HIDE);
            SetWindowPos(status, NULL, Scale(24), Scale(66), Scale(432), Scale(130), SWP_NOZORDER);
            SetWindowTextW(status, problem[0] ? problem : Text(restart ? T_RESTART : uninstall ? T_REMOVED : T_DONE, package[1], L""));
            SetWindowTextW(cancel, Text(T_CLOSE, L"", L""));
            EnableWindow(cancel, TRUE);
            SetFocus(cancel);
            return 0;
        case WM_CTLCOLORSTATIC: SetBkMode((HDC)a, TRANSPARENT); return (LRESULT)GetSysColorBrush(COLOR_WINDOW);
        case WM_DESTROY: PostQuitMessage(0); return 0;
    }
    return DefWindowProcW(w, message, a, b);
}

static void ShowWindowAndRun(void)
{
    WNDCLASSEXW type = { .cbSize = sizeof type, .lpfnWndProc = OnMessage, .hInstance = GetModuleHandleW(NULL), .hCursor = LoadCursorW(NULL, IDC_ARROW), .hbrBackground = GetSysColorBrush(COLOR_WINDOW), .lpszClassName = L"OpenPackagerSetup" };
    INITCOMMONCONTROLSEX controls = { sizeof controls, ICC_PROGRESS_CLASS };
    NONCLIENTMETRICSW metrics = { .cbSize = sizeof metrics };
    RECT area = { 0, 0, 0, 0 };
    WCHAR needed[4096];
    MSG message;
    HDC screen = GetDC(NULL);
    int i, required = 0, optional = 0, y = 66, bottom;
    dpi = GetDeviceCaps(screen, LOGPIXELSX);
    ReleaseDC(NULL, screen);
    InitCommonControlsEx(&controls);
    type.hIcon = LoadIconW(type.hInstance, MAKEINTRESOURCEW(1));
    RegisterClassExW(&type);
    SystemParametersInfoW(SPI_GETNONCLIENTMETRICS, sizeof metrics, &metrics, 0);
    metrics.lfMessageFont.lfHeight = -MulDiv(9, dpi, 72);
    font = CreateFontIndirectW(&metrics.lfMessageFont);
    metrics.lfMessageFont.lfHeight = -MulDiv(15, dpi, 72);
    large = CreateFontIndirectW(&metrics.lfMessageFont);
    for (i = 0; i < itemCount; i++) if (items[i].missing) { if (items[i].f[EXTRA][0]) optional++; else required++; }
    bottom = 66 + (required ? 26 + 17 * required : 0) + (optional ? 28 + 26 * optional : 0) + 62;
    if (bottom < 256) bottom = 256;
    area.right = Scale(480); area.bottom = Scale(bottom);
    AdjustWindowRect(&area, WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX, FALSE);
    window = CreateWindowExW(WS_EX_CONTROLPARENT, type.lpszClassName, Text(T_TITLE, package[1], L""), WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX,
        (GetSystemMetrics(SM_CXSCREEN) - area.right + area.left) / 2, (GetSystemMetrics(SM_CYSCREEN) - area.bottom + area.top) / 2, area.right - area.left, area.bottom - area.top, NULL, NULL, type.hInstance, NULL);
    wcscpy(needed, Text(T_NEEDED, package[1], L""));
    for (i = 0; i < itemCount; i++) if (items[i].missing && !items[i].f[EXTRA][0] && wcslen(needed) + wcslen(items[i].f[NAME]) < COUNT(needed) - 8) { wcscat(needed, L"\n   \x2022  "); wcscat(needed, items[i].f[NAME]); }
    Control(L"STATIC", package[1], SS_ENDELLIPSIS | SS_NOPREFIX, 24, 20, 432, 32, 10, large);
    if (required) { list = Control(L"STATIC", needed, SS_NOPREFIX, 24, y, 432, optional ? 26 + 17 * required : bottom - 126, 11, font); y += 26 + 17 * required; }
    if (optional) { extras = Control(L"STATIC", Text(T_OPTIONAL, package[1], L""), SS_NOPREFIX, 24, y, 432, 20, 14, font); y += 28; }
    for (i = 0; i < itemCount; i++)
        if (items[i].missing && items[i].f[EXTRA][0])
        {
            items[i].box = Control(L"BUTTON", items[i].f[ADDS][0] ? Text(T_ADDS, items[i].f[NAME], items[i].f[ADDS]) : items[i].f[NAME], WS_TABSTOP | BS_AUTOCHECKBOX, 24, y, 432, 22, 100 + i, font);
            SendMessageW(items[i].box, BM_SETCHECK, items[i].chosen ? BST_CHECKED : BST_UNCHECKED, 0);
            y += 26;
        }
    status = Control(L"STATIC", L"", SS_NOPREFIX, 24, 84, 432, 40, 12, font);
    bar = Control(PROGRESS_CLASSW, L"", 0, 24, 130, 432, 8, 13, font);
    ShowWindow(status, SW_HIDE); ShowWindow(bar, SW_HIDE);
    install = Control(L"BUTTON", Text(T_INSTALL, L"", L""), WS_TABSTOP | BS_DEFPUSHBUTTON, 256, bottom - 48, 96, 28, IDOK, font);
    cancel = Control(L"BUTTON", Text(T_CANCEL, L"", L""), WS_TABSTOP, 360, bottom - 48, 96, 28, IDCANCEL, font);
    ShowWindow(window, SW_SHOW);
    SetFocus(install);
    result = 1602;
    /* There is nothing to agree to when only the package itself is left. */
    if (passive || uninstall || !missingCount) Begin();
    while (GetMessageW(&message, NULL, 0, 0) > 0) if (!IsDialogMessageW(window, &message)) { TranslateMessage(&message); DispatchMessageW(&message); }
}

/* ---- Start ---- */

static void ReadArguments(void)
{
    int count, i;
    WCHAR **arguments = CommandLineToArgvW(GetCommandLineW(), &count);
    for (i = 1; arguments && i < count; i++)
    {
        WCHAR *a = arguments[i], *value = wcschr(a, '=');
        if (*a == '/' || *a == '-')
        {
            a++;
            if (!_wcsicmp(a, L"quiet") || !_wcsicmp(a, L"q") || !_wcsicmp(a, L"qn") || !_wcsicmp(a, L"silent") || !_wcsicmp(a, L"s")) quiet = TRUE;
            else if (!_wcsicmp(a, L"passive")) passive = TRUE;
            else if (!_wcsicmp(a, L"uninstall") || !_wcsicmp(a, L"x")) uninstall = TRUE;
            else if (!_wcsicmp(a, L"extras=all")) allExtras = TRUE;
            else if (!_wcsicmp(a, L"extras=none")) noExtras = TRUE;
            /* /norestart needs nothing: this never restarts Windows itself. */
            else if ((!_wcsicmp(a, L"log") || !_wcsicmp(a, L"l")) && i + 1 < count) GetFullPathNameW(arguments[++i], COUNT(logPath), logPath, NULL);
        }
        else if (value && value > a)
        {
            /* NAME=VALUE goes to the MSI. Quotation marks are doubled in it. */
            WCHAR *out = properties + wcslen(properties), *end = properties + COUNT(properties) - 8;
            if (out + wcslen(a) * 2 >= end) continue;
            *out++ = ' ';
            while (a <= value) *out++ = *a++;
            *out++ = '"';
            for (; *a; a++) { if (*a == '"') *out++ = '"'; *out++ = *a; }
            *out++ = '"';
            *out = 0;
        }
    }
    LocalFree(arguments);
}

static BOOL IsRightArchitecture(void)
{
    SYSTEM_INFO info;
    HMODULE kernel = GetModuleHandleW(L"kernel32.dll");
    BOOL (WINAPI *which)(HANDLE, USHORT *, USHORT *) = (void *)GetProcAddress(kernel, "IsWow64Process2");
    USHORT process, machine = 0;
    GetNativeSystemInfo(&info);
    if (which) which(GetCurrentProcess(), &process, &machine);
    if (!wcscmp(package[5], L"X64")) return info.wProcessorArchitecture != PROCESSOR_ARCHITECTURE_INTEL;
    if (!wcscmp(package[5], L"Arm64")) return machine == 0xAA64 || info.wProcessorArchitecture == 12;
    return TRUE;
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, WCHAR *line, int show)
{
    BOOL (WINAPI *directories)(DWORD) = (void *)GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "SetDefaultDllDirectories");
    int i;
    (void)instance; (void)previous; (void)show;
    if (directories) directories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!Load()) { MessageBoxW(NULL, L"This setup file is damaged. Download or copy it again.", L"Setup", MB_ICONERROR); return 1620; }
    ReadArguments();
    if (!logPath[0])
    {
        WCHAR name[128], temp[MAX_PATH], *c;
        wcsncpy(name, package[1], 100); name[100] = 0;
        for (c = name; *c; c++) if (*c < ' ' || wcschr(L"<>:\"/\\|?*", *c)) *c = '_';
        GetTempPathW(COUNT(temp), temp);
        swprintf(logPath, COUNT(logPath), L"%lsSetup %ls.log", temp, name);
    }
    if (!IsRightArchitecture()) { if (!quiet) MessageBoxW(NULL, Text(T_ARCHITECTURE, package[1], package[5]), Text(T_TITLE, package[1], L""), MB_ICONERROR); return 1633; }
    /* The wizard asks and lets Windows ask for an administrator. Without it, that is up to this program. */
    if (HasChoice() && !quiet && (passive || uninstall || package[2][0] != '1') && IsForEveryone() && !IsElevated())
    {
        WCHAR program[MAX_PATH * 2];
        DWORD code = 1602;
        SHELLEXECUTEINFOW again = { .cbSize = sizeof again, .fMask = SEE_MASK_NOCLOSEPROCESS, .lpVerb = L"runas", .lpFile = program, .lpParameters = line, .nShow = SW_SHOWNORMAL };
        GetModuleFileNameW(NULL, program, COUNT(program));
        if (!ShellExecuteExW(&again) || !again.hProcess) return 1602;
        WaitForSingleObject(again.hProcess, INFINITE);
        GetExitCodeProcess(again.hProcess, &code);
        CloseHandle(again.hProcess);
        return (int)code;
    }
    for (i = 0; i < itemCount && !uninstall; i++)
    {
        WCHAR path[MAX_PATH * 2];
        BOOL optional = items[i].f[EXTRA][0] != 0;
        items[i].missing = !IsInstalled(&items[i]);
        /* An extra that is not here cannot be chosen. That makes one setup program do with and without its large files. */
        if (items[i].missing && optional && items[i].f[SOURCE][0] == 'B') { Beside(items[i].f[ADDRESS], path, COUNT(path)); items[i].missing = GetFileAttributesW(path) != INVALID_FILE_ATTRIBUTES; }
        items[i].chosen = !optional || allExtras || (!noExtras && items[i].f[EXTRA][0] == '1');
        if (items[i].missing) missingCount++;
    }
    if (quiet) Work(NULL); else ShowWindowAndRun();
    return result; /* 3010 asks for a restart, which is left to the person or to whatever started this. */
}
