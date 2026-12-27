/*
 * Closing.exe: closes programs and stops services while an MSI is installed, keeps them that way until it has finished, and then puts everything back.
 *
 * It runs as a deferred custom action, so as SYSTEM, and copies itself to a folder that everyone can read and only administrators can change:
 *   close PRODUCT PROGRAMS SERVICES   each name has + in front when it has to stay closed and - when not, with | between them
 *   open                              puts everything back. Does nothing when there is nothing to put back.
 * and by itself:
 *   watch ID                          puts everything back when the process with that number ends before "open" was called
 *   ask NAMES                         asks the windows of these programs to close, in the session of the person who uses them
 *   blocked COMMAND                   what Windows starts instead of a program that has to stay closed
 *
 * Windows starts something else instead of a program when that is the program's "debugger" in the registry. Everything that is changed is
 * written down before it is changed. If the installer is ended, the watcher puts it back, and if the computer is, a task does when it starts.
 */
#include <windows.h>
#include <commctrl.h>
#include <shellapi.h>
#include <shlobj.h>
#include <tlhelp32.h>
#include <wtsapi32.h>
#include <stdio.h>
#include <wchar.h>

#define COUNT(a) (sizeof(a) / sizeof *(a))
#define STATE L"SOFTWARE\\OpenPackager\\Closing"
#define OPTIONS L"SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Image File Execution Options"
#define TASK L"OpenPackager - open programs again"
#define FINISHED L"Global\\OpenPackagerClosingFinished"
#define MAXNAMES 64

enum { OK = 0, NOT_CLOSED = 10, NOT_STOPPED = 11, NOT_SAFE = 12 };

typedef struct { WCHAR *name; BOOL keep; } Entry;
typedef struct { Entry items[MAXNAMES]; int count; } Names;

/* Without these, Windows itself or the installation stops working. */
static const WCHAR *const NeverPrograms[] = { L"csrss.exe", L"dwm.exe", L"explorer.exe", L"fontdrvhost.exe", L"logonui.exe", L"lsass.exe", L"lsaiso.exe", L"msiexec.exe", L"rundll32.exe", L"services.exe", L"sihost.exe",
    L"smss.exe", L"svchost.exe", L"userinit.exe", L"wininit.exe", L"winlogon.exe", L"consent.exe", L"taskhostw.exe", L"schtasks.exe" };
static const WCHAR *const NeverServices[] = { L"BFE", L"BrokerInfrastructure", L"CcmExec", L"CoreMessagingRegistrar", L"CryptSvc", L"DcomLaunch", L"EventLog", L"gpsvc", L"IntuneManagementExtension", L"LSM", L"msiserver", L"PlugPlay", L"Power",
    L"ProfSvc", L"RpcEptMapper", L"RpcSs", L"SamSs", L"Schedule", L"SENS", L"SystemEventsBroker", L"TermService", L"TrustedInstaller", L"UserManager", L"WinDefend", L"Winmgmt" };

static WCHAR folder[MAX_PATH], tool[MAX_PATH];

static BOOL In(const WCHAR *name, const WCHAR *const *list, size_t count) { size_t i; for (i = 0; i < count; i++) if (!_wcsicmp(name, list[i])) return TRUE; return FALSE; }

static void Split(WCHAR *text, Names *names, const WCHAR *const *never, size_t neverCount)
{
    WCHAR *at = text;
    names->count = 0;
    while (*at && names->count < MAXNAMES)
    {
        WCHAR *end = wcschr(at, L'|'), *next = end ? end + 1 : at + wcslen(at);
        if (end) *end = 0;
        if ((*at == L'+' || *at == L'-') && at[1] && !wcschr(at, L'\\') && !In(at + 1, never, neverCount)) { names->items[names->count].keep = *at == L'+'; names->items[names->count++].name = at + 1; }
        at = next;
    }
}

static BOOL Find(const Names *names, const WCHAR *name) { int i; for (i = 0; i < names->count; i++) if (!_wcsicmp(names->items[i].name, name)) return TRUE; return FALSE; }

static BOOL Locate(void)
{
    if (SHGetFolderPathW(NULL, CSIDL_PROGRAM_FILES_COMMON, NULL, 0, folder) != S_OK || wcslen(folder) > MAX_PATH - 60) return FALSE;
    wcscat(folder, L"\\OpenPackager Closing");
    swprintf(tool, COUNT(tool), L"%ls\\Closing.exe", folder);
    return TRUE;
}

/* ---- Registry, always the one that 64-bit programs see ---- */

static HKEY OpenKey(const WCHAR *path, const WCHAR *child, REGSAM access, BOOL create, DWORD *made)
{
    WCHAR full[600];
    HKEY key = NULL;
    swprintf(full, COUNT(full), child ? L"%ls\\%ls" : L"%ls", path, child);
    if (create) return RegCreateKeyExW(HKEY_LOCAL_MACHINE, full, 0, NULL, 0, access | KEY_WOW64_64KEY, NULL, &key, made) ? NULL : key;
    return RegOpenKeyExW(HKEY_LOCAL_MACHINE, full, 0, access | KEY_WOW64_64KEY, &key) ? NULL : key;
}

static BOOL GetText(HKEY key, const WCHAR *name, WCHAR *text, DWORD characters)
{
    DWORD size = (characters - 1) * sizeof(WCHAR), type;
    if (RegQueryValueExW(key, name, NULL, &type, (BYTE *)text, &size) || (type != REG_SZ && type != REG_EXPAND_SZ)) return FALSE;
    text[size / sizeof(WCHAR)] = 0;
    return TRUE;
}

static BOOL SetText(HKEY key, const WCHAR *name, const WCHAR *text) { return !RegSetValueExW(key, name, 0, REG_SZ, (const BYTE *)text, (DWORD)(wcslen(text) + 1) * sizeof(WCHAR)); }

static BOOL Remember(const WCHAR *kind, const WCHAR *name, const WCHAR *text)
{
    HKEY key = OpenKey(STATE, kind, KEY_ALL_ACCESS, TRUE, NULL);
    BOOL done = key && SetText(key, name, text);
    /* On the disk before anything changes, or a power failure could leave the change without the note. */
    if (done) RegFlushKey(key);
    if (key) RegCloseKey(key);
    return done;
}

static BOOL IsRemembered(const WCHAR *kind, const WCHAR *name)
{
    HKEY key = OpenKey(STATE, kind, KEY_READ, FALSE, NULL);
    BOOL found = key && !RegQueryValueExW(key, name, NULL, NULL, NULL, NULL);
    if (key) RegCloseKey(key);
    return found;
}

/* ---- Processes ---- */

static BOOL Start(const WCHAR *program, WCHAR *command, HANDLE token, PROCESS_INFORMATION *process)
{
    STARTUPINFOW startup;
    ZeroMemory(&startup, sizeof startup);
    startup.cb = sizeof startup;
    if (!token) return CreateProcessW(program, command, NULL, NULL, FALSE, CREATE_NO_WINDOW, NULL, folder, &startup, process);
    startup.lpDesktop = (WCHAR *)L"winsta0\\default";
    return CreateProcessAsUserW(token, program, command, NULL, NULL, FALSE, 0, NULL, folder, &startup, process);
}

/* Returns the exit code, or -1 when it could not be started or took too long. */
static int Run(const WCHAR *program, WCHAR *command, HANDLE token, DWORD milliseconds)
{
    PROCESS_INFORMATION process;
    DWORD code = (DWORD)-1;
    if (!Start(program, command, token, &process)) return -1;
    if (WaitForSingleObject(process.hProcess, milliseconds)) TerminateProcess(process.hProcess, (UINT)-1); else GetExitCodeProcess(process.hProcess, &code);
    CloseHandle(process.hThread); CloseHandle(process.hProcess);
    return (int)code;
}

static int Tasks(const WCHAR *arguments)
{
    WCHAR program[MAX_PATH], command[1200];
    GetSystemDirectoryW(program, MAX_PATH - 20);
    wcscat(program, L"\\schtasks.exe");
    swprintf(command, COUNT(command), L"\"%ls\" %ls", program, arguments);
    return Run(program, command, NULL, 30000);
}

/* Calls back for every process that has one of the names. */
static int Each(const Names *names, void (*what)(DWORD id, void *context), void *context)
{
    HANDLE all = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    PROCESSENTRY32W entry;
    int count = 0;
    entry.dwSize = sizeof entry;
    if (all == INVALID_HANDLE_VALUE) return 0;
    if (Process32FirstW(all, &entry))
        do if (Find(names, entry.szExeFile) && entry.th32ProcessID != GetCurrentProcessId()) { count++; if (what) what(entry.th32ProcessID, context); }
        while (Process32NextW(all, &entry));
    CloseHandle(all);
    return count;
}

static DWORD Parent(void)
{
    HANDLE all = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    PROCESSENTRY32W entry;
    DWORD parent = 0;
    entry.dwSize = sizeof entry;
    if (all == INVALID_HANDLE_VALUE) return 0;
    if (Process32FirstW(all, &entry)) do if (entry.th32ProcessID == GetCurrentProcessId()) parent = entry.th32ParentProcessID; while (Process32NextW(all, &entry));
    CloseHandle(all);
    return parent;
}

/* ---- Closing programs ---- */

typedef struct { DWORD ids[256]; int count; } Sessions;

static void AddSession(DWORD id, void *context)
{
    Sessions *sessions = context;
    DWORD session;
    int i;
    if (!ProcessIdToSessionId(id, &session)) return;
    for (i = 0; i < sessions->count; i++) if (sessions->ids[i] == session) return;
    if (sessions->count < (int)COUNT(sessions->ids)) sessions->ids[sessions->count++] = session;
}

static void End(DWORD id, void *context)
{
    HANDLE process = OpenProcess(PROCESS_TERMINATE | SYNCHRONIZE, FALSE, id);
    (void)context;
    if (!process) return;
    if (TerminateProcess(process, 1)) WaitForSingleObject(process, 3000);
    CloseHandle(process);
}

static BOOL WaitUntilGone(const Names *names, DWORD milliseconds)
{
    ULONGLONG end = GetTickCount64() + milliseconds;
    while (Each(names, NULL, NULL)) { if (GetTickCount64() > end) return FALSE; Sleep(200); }
    return TRUE;
}

static BOOL ClosePrograms(const Names *names)
{
    Sessions sessions = { .count = 0 };
    WCHAR *command = calloc(32000, sizeof(WCHAR));
    int i, asked = 0;
    if (!names->count || !Each(names, AddSession, &sessions)) { free(command); return TRUE; }
    for (i = 0; command && i < sessions.count; i++)
    {
        HANDLE token;
        int k;
        if (!WTSQueryUserToken(sessions.ids[i], &token)) continue;
        swprintf(command, 32000, L"\"%ls\" ask \"", tool);
        for (k = 0; k < names->count && wcslen(command) + wcslen(names->items[k].name) < 31900; k++) { wcscat(command, L"|-"); wcscat(command, names->items[k].name); }
        /* An empty first name is skipped. */
        wcscat(command, L"\"");
        if (Run(tool, command, token, 15000) > 0) asked++;
        CloseHandle(token);
    }
    free(command);
    /* Whoever has unsaved work gets half a minute to answer the question that their program then asks. */
    if (WaitUntilGone(names, asked ? 30000 : 1000)) return TRUE;
    /* Some programs start again once. */
    for (i = 0; i < 4; i++) { Each(names, End, NULL); if (WaitUntilGone(names, 1500)) return TRUE; }
    return FALSE;
}

typedef struct { const Names *names; int asked; } Asking;

static BOOL CALLBACK AskWindow(HWND window, LPARAM parameter)
{
    Asking *asking = (Asking *)parameter;
    HANDLE all;
    PROCESSENTRY32W entry;
    DWORD id = 0;
    if (!IsWindowVisible(window) || GetWindow(window, GW_OWNER)) return TRUE;
    GetWindowThreadProcessId(window, &id);
    all = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    entry.dwSize = sizeof entry;
    if (all == INVALID_HANDLE_VALUE) return TRUE;
    if (Process32FirstW(all, &entry)) do if (entry.th32ProcessID == id && Find(asking->names, entry.szExeFile) && PostMessageW(window, WM_CLOSE, 0, 0)) asking->asked++; while (Process32NextW(all, &entry));
    CloseHandle(all);
    return TRUE;
}

static int Ask(WCHAR *text)
{
    Names names;
    Asking asking = { &names, 0 };
    Split(text, &names, NeverPrograms, COUNT(NeverPrograms));
    EnumWindows(AskWindow, (LPARAM)&asking);
    return asking.asked;
}

/* ---- Keeping programs closed. What is remembered: 0 when the key was not there, 1 when it was, and 2 with the debugger it had. ---- */

static BOOL Block(const WCHAR *name)
{
    WCHAR value[1100], before[1024], debugger[MAX_PATH + 20];
    HKEY key = OpenKey(OPTIONS, name, KEY_READ, FALSE, NULL);
    BOOL done;
    if (IsRemembered(L"Programs", name)) { if (key) RegCloseKey(key); return TRUE; }
    if (!key) wcscpy(value, L"0");
    else if (GetText(key, L"Debugger", before, COUNT(before))) swprintf(value, COUNT(value), L"2%ls", before);
    else wcscpy(value, L"1");
    if (key) RegCloseKey(key);
    if (!Remember(L"Programs", name, value) || !(key = OpenKey(OPTIONS, name, KEY_READ | KEY_WRITE, TRUE, NULL))) return FALSE;
    swprintf(debugger, COUNT(debugger), L"\"%ls\" blocked", tool);
    done = SetText(key, L"Debugger", debugger);
    RegCloseKey(key);
    return done;
}

static void Unblock(const WCHAR *name, const WCHAR *before)
{
    WCHAR now[1024], full[600];
    HKEY key = OpenKey(OPTIONS, name, KEY_READ | KEY_WRITE, FALSE, NULL);
    DWORD keys = 1, values = 1;
    if (!key) return;
    /* Only when it is still ours. */
    if (GetText(key, L"Debugger", now, COUNT(now)) && wcsstr(now, tool)) { if (*before == L'2') SetText(key, L"Debugger", before + 1); else RegDeleteValueW(key, L"Debugger"); }
    RegQueryInfoKeyW(key, NULL, NULL, NULL, &keys, NULL, NULL, &values, NULL, NULL, NULL, NULL);
    RegCloseKey(key);
    swprintf(full, COUNT(full), L"%ls\\%ls", OPTIONS, name);
    if (*before == L'0' && !keys && !values) RegDeleteKeyExW(HKEY_LOCAL_MACHINE, full, KEY_WOW64_64KEY, 0);
}

/* ---- Services. What is remembered: how it starts, whether that is delayed, whether it was running, whether it was disabled by us. ---- */

static BOOL WaitForState(SC_HANDLE service, DWORD state, DWORD milliseconds, DWORD *process)
{
    ULONGLONG end = GetTickCount64() + milliseconds;
    SERVICE_STATUS_PROCESS status;
    DWORD size;
    for (;;)
    {
        if (!QueryServiceStatusEx(service, SC_STATUS_PROCESS_INFO, (BYTE *)&status, sizeof status, &size)) return FALSE;
        if (status.dwCurrentState == state) return TRUE;
        if (process) *process = status.dwServiceType & SERVICE_WIN32_OWN_PROCESS ? status.dwProcessId : 0;
        if (GetTickCount64() > end) return FALSE;
        Sleep(200);
    }
}

static BOOL IsRunning(SC_HANDLE service) { SERVICE_STATUS status; return QueryServiceStatus(service, &status) && status.dwCurrentState != SERVICE_STOPPED && status.dwCurrentState != SERVICE_STOP_PENDING; }

static BOOL StopOne(SC_HANDLE service)
{
    SERVICE_STATUS status;
    DWORD process = 0;
    /* A service that is still starting does not take the request. */
    int i;
    for (i = 0; i < 3; i++)
    {
        if (ControlService(service, SERVICE_CONTROL_STOP, &status) || GetLastError() == ERROR_SERVICE_NOT_ACTIVE) break;
        Sleep(2000);
    }
    if (WaitForState(service, SERVICE_STOPPED, 30000, &process)) return TRUE;
    if (process) End(process, NULL);
    return WaitForState(service, SERVICE_STOPPED, 5000, NULL);
}

static BOOL StopService(SC_HANDLE manager, const WCHAR *name, BOOL keep)
{
    SC_HANDLE service = OpenServiceW(manager, name, SERVICE_QUERY_CONFIG | SERVICE_QUERY_STATUS | SERVICE_CHANGE_CONFIG | SERVICE_ENUMERATE_DEPENDENTS | SERVICE_STOP);
    BYTE *buffer = malloc(65536);
    SERVICE_DELAYED_AUTO_START_INFO delayed = { FALSE };
    DWORD size, count = 0, i, start = SERVICE_DEMAND_START;
    WCHAR text[32];
    BOOL done = TRUE, running;
    /* Not being there is as good as being stopped. */
    if (!service) { done = GetLastError() == ERROR_SERVICE_DOES_NOT_EXIST; free(buffer); return done; }
    running = IsRunning(service);
    if (buffer && QueryServiceConfigW(service, (QUERY_SERVICE_CONFIGW *)buffer, 8192, &size)) start = ((QUERY_SERVICE_CONFIGW *)buffer)->dwStartType;
    QueryServiceConfig2W(service, SERVICE_CONFIG_DELAYED_AUTO_START_INFO, (BYTE *)&delayed, sizeof delayed, &size);
    keep = keep && start != SERVICE_DISABLED;
    swprintf(text, COUNT(text), L"%lu %d %d %d", start, delayed.fDelayedAutostart != 0, running, keep);
    if (!IsRemembered(L"Services", name) && !Remember(L"Services", name, text)) { done = FALSE; goto end; }
    if (keep && !ChangeServiceConfigW(service, SERVICE_NO_CHANGE, SERVICE_DISABLED, SERVICE_NO_CHANGE, NULL, NULL, NULL, NULL, NULL, NULL, NULL)) done = FALSE;
    if (!running) goto end;
    /* Services that need this one stop first. Windows lists them in the order in which that works. */
    if (buffer && EnumDependentServicesW(service, SERVICE_ACTIVE, (ENUM_SERVICE_STATUSW *)buffer, 65536, &size, &count))
        for (i = 0; i < count; i++)
        {
            const WCHAR *other = ((ENUM_SERVICE_STATUSW *)buffer)[i].lpServiceName;
            SC_HANDLE dependent = OpenServiceW(manager, other, SERVICE_QUERY_STATUS | SERVICE_STOP);
            if (!dependent) continue;
            if (IsRemembered(L"Services", other) || Remember(L"Services", other, L"0 0 1 0")) StopOne(dependent);
            CloseServiceHandle(dependent);
        }
    if (!StopOne(service)) done = FALSE;
end:
    CloseServiceHandle(service);
    free(buffer);
    return done;
}

static void RestoreService(SC_HANDLE manager, const WCHAR *name, const WCHAR *before, BOOL starting)
{
    DWORD start = 0, size;
    int delayed = 0, running = 0, disabled = 0;
    BYTE buffer[8192];
    SC_HANDLE service = OpenServiceW(manager, name, SERVICE_QUERY_CONFIG | SERVICE_QUERY_STATUS | SERVICE_CHANGE_CONFIG | SERVICE_START);
    if (!service) return;
    swscanf(before, L"%lu %d %d %d", &start, &delayed, &running, &disabled);
    if (starting) { if (running && (StartServiceW(service, 0, NULL) || GetLastError() == ERROR_SERVICE_ALREADY_RUNNING)) WaitForState(service, SERVICE_RUNNING, 15000, NULL); }
    /* The new version may have chosen how it starts. */
    else if (disabled && QueryServiceConfigW(service, (QUERY_SERVICE_CONFIGW *)buffer, sizeof buffer, &size) && ((QUERY_SERVICE_CONFIGW *)buffer)->dwStartType == SERVICE_DISABLED)
    {
        SERVICE_DELAYED_AUTO_START_INFO info = { delayed };
        ChangeServiceConfigW(service, SERVICE_NO_CHANGE, start, SERVICE_NO_CHANGE, NULL, NULL, NULL, NULL, NULL, NULL, NULL);
        if (start == SERVICE_AUTO_START) ChangeServiceConfig2W(service, SERVICE_CONFIG_DELAYED_AUTO_START_INFO, &info);
    }
    CloseServiceHandle(service);
}

/* ---- Putting everything back ---- */

static void EachRemembered(const WCHAR *kind, SC_HANDLE manager, BOOL starting)
{
    HKEY key = OpenKey(STATE, kind, KEY_READ, FALSE, NULL);
    WCHAR name[300], value[1100];
    DWORD i, length;
    if (!key) return;
    for (i = 0; length = COUNT(name), !RegEnumValueW(key, i, name, &length, NULL, NULL, NULL, NULL); i++)
        if (GetText(key, name, value, COUNT(value))) { if (manager) RestoreService(manager, name, value, starting); else Unblock(name, value); }
    RegCloseKey(key);
}

/* A program cannot delete itself while it runs, and leaving that to the next start of Windows would make it look as if a restart were needed.
 * Only deletes the file and an empty folder: when another installation is using them again by then, they are in use and stay. */
static BOOL DeleteLater(void)
{
    WCHAR program[MAX_PATH], system[MAX_PATH], command[3 * MAX_PATH + 100];
    STARTUPINFOW startup;
    PROCESS_INFORMATION process;
    ZeroMemory(&startup, sizeof startup);
    startup.cb = sizeof startup;
    GetSystemDirectoryW(system, MAX_PATH - 20);
    swprintf(program, COUNT(program), L"%ls\\cmd.exe", system);
    swprintf(command, COUNT(command), L"\"%ls\" /d /c \"\"%ls\\ping.exe\" -n 3 127.0.0.1 >nul & del /f \"%ls\" & rd \"%ls\"\"", program, system, tool, folder);
    if (!CreateProcessW(program, command, NULL, NULL, FALSE, CREATE_NO_WINDOW, NULL, system, &startup, &process)) return FALSE;
    CloseHandle(process.hThread); CloseHandle(process.hProcess);
    return TRUE;
}

static int Open(void)
{
    HANDLE one = CreateMutexW(NULL, FALSE, L"Global\\OpenPackagerClosing"), finished;
    HKEY key;
    SC_HANDLE manager;
    WCHAR path[MAX_PATH];
    int i;
    if (one) WaitForSingleObject(one, 60000);
    if ((key = OpenKey(STATE, NULL, KEY_READ, FALSE, NULL)))
    {
        RegCloseKey(key);
        EachRemembered(L"Programs", NULL, FALSE);
        if ((manager = OpenSCManagerW(NULL, NULL, SC_MANAGER_CONNECT)))
        {
            EachRemembered(L"Services", manager, FALSE);
            EachRemembered(L"Services", manager, TRUE);
            CloseServiceHandle(manager);
        }
        Tasks(L"/Delete /F /TN \"" TASK L"\"");
        RegDeleteKeyExW(HKEY_LOCAL_MACHINE, STATE L"\\Programs", KEY_WOW64_64KEY, 0);
        RegDeleteKeyExW(HKEY_LOCAL_MACHINE, STATE L"\\Services", KEY_WOW64_64KEY, 0);
        RegDeleteKeyExW(HKEY_LOCAL_MACHINE, STATE, KEY_WOW64_64KEY, 0);
        /* Only goes when it is empty, because Windows refuses to delete a key with others in it. */
        if ((key = OpenKey(L"SOFTWARE\\OpenPackager", NULL, KEY_READ, FALSE, NULL)))
        {
            DWORD keys = 1, values = 1;
            RegQueryInfoKeyW(key, NULL, NULL, NULL, &keys, NULL, NULL, &values, NULL, NULL, NULL, NULL);
            RegCloseKey(key);
            if (!keys && !values) RegDeleteKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\OpenPackager", KEY_WOW64_64KEY, 0);
        }
    }
    if ((finished = OpenEventW(EVENT_MODIFY_STATE, FALSE, FINISHED))) { SetEvent(finished); CloseHandle(finished); }
    if (GetFileAttributesW(tool) != INVALID_FILE_ATTRIBUTES)
    {
        BOOL self;
        GetModuleFileNameW(NULL, path, COUNT(path));
        self = !_wcsicmp(path, tool);
        /* The watcher and open messages end within a second. */
        for (i = 0; i < 25 && !DeleteFileW(tool) && !self; i++) Sleep(200);
        if (GetFileAttributesW(tool) != INVALID_FILE_ATTRIBUTES && !(self && DeleteLater())) { MoveFileExW(tool, NULL, MOVEFILE_DELAY_UNTIL_REBOOT); MoveFileExW(folder, NULL, MOVEFILE_DELAY_UNTIL_REBOOT); }
    }
    RemoveDirectoryW(folder);
    if (one) { ReleaseMutex(one); CloseHandle(one); }
    return OK;
}

static int Watch(DWORD id)
{
    HANDLE wait[2];
    wait[0] = CreateEventW(NULL, TRUE, FALSE, FINISHED);
    wait[1] = OpenProcess(SYNCHRONIZE, FALSE, id);
    if (!wait[0]) return NOT_SAFE;
    if (wait[1] && WaitForMultipleObjects(2, wait, FALSE, INFINITE) == WAIT_OBJECT_0) return OK;
    CloseHandle(wait[0]);
    return Open();
}

/* ---- Preparing ---- */

static BOOL WriteTask(void)
{
    static const WCHAR *const before = L"\xFEFF<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><RegistrationInfo><Description>"
        L"Opens programs and services again that an installation kept closed, in case the computer was turned off before it finished.</Description></RegistrationInfo>"
        L"<Triggers><BootTrigger><Enabled>true</Enabled></BootTrigger></Triggers><Principals><Principal id=\"Author\"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>"
        L"<Settings><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><Hidden>false</Hidden><ExecutionTimeLimit>PT1H</ExecutionTimeLimit></Settings>"
        L"<Actions Context=\"Author\"><Exec><Command>\"";
    static const WCHAR *const after = L"\"</Command><Arguments>open</Arguments></Exec></Actions></Task>";
    WCHAR path[MAX_PATH], arguments[600];
    HANDLE file;
    DWORD put;
    BOOL done;
    swprintf(path, COUNT(path), L"%ls\\task.xml", folder);
    file = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, 0, NULL);
    if (file == INVALID_HANDLE_VALUE) return FALSE;
    done = WriteFile(file, before, wcslen(before) * sizeof(WCHAR), &put, NULL) && WriteFile(file, tool, wcslen(tool) * sizeof(WCHAR), &put, NULL) && WriteFile(file, after, wcslen(after) * sizeof(WCHAR), &put, NULL);
    CloseHandle(file);
    swprintf(arguments, COUNT(arguments), L"/Create /F /TN \"" TASK L"\" /XML \"%ls\"", path);
    done = done && Tasks(arguments) == 0;
    DeleteFileW(path);
    return done;
}

static BOOL StartWatcher(void)
{
    WCHAR command[MAX_PATH + 40];
    PROCESS_INFORMATION process;
    HANDLE event = NULL;
    int i;
    swprintf(command, COUNT(command), L"\"%ls\" watch %lu", tool, Parent());
    if (!Start(tool, command, NULL, &process)) return FALSE;
    for (i = 0; i < 100 && !(event = OpenEventW(SYNCHRONIZE, FALSE, FINISHED)) && WaitForSingleObject(process.hProcess, 100) == WAIT_TIMEOUT; i++) { }
    CloseHandle(process.hThread); CloseHandle(process.hProcess);
    if (event) CloseHandle(event);
    return event != NULL;
}

static int Close(const WCHAR *product, WCHAR *programText, WCHAR *serviceText)
{
    Names programs, services;
    WCHAR self[MAX_PATH];
    HKEY key;
    SC_HANDLE manager;
    BOOL safe;
    int i, result = OK;
    Split(programText, &programs, NeverPrograms, COUNT(NeverPrograms));
    Split(serviceText, &services, NeverServices, COUNT(NeverServices));
    /* Windows installs one MSI at a time, so anything that is still there is from one that was cut off. */
    Open();
    GetModuleFileNameW(NULL, self, COUNT(self));
    CreateDirectoryW(folder, NULL);
    if (!CopyFileW(self, tool, FALSE)) { ClosePrograms(&programs); return NOT_SAFE; }
    if ((key = OpenKey(STATE, NULL, KEY_WRITE, TRUE, NULL))) { SetText(key, L"Product", product); RegCloseKey(key); }
    safe = key != NULL && StartWatcher();
    safe = WriteTask() && safe;
    if (!safe) result = NOT_SAFE;
    /* Without somebody to put things back, programs are closed and nothing else changes. */
    if (safe)
    {
        for (i = 0; i < programs.count; i++) if (programs.items[i].keep && !Block(programs.items[i].name)) result = NOT_CLOSED;
        if (services.count && (manager = OpenSCManagerW(NULL, NULL, SC_MANAGER_CONNECT)))
        {
            for (i = 0; i < services.count; i++) if (!StopService(manager, services.items[i].name, services.items[i].keep)) result = NOT_STOPPED;
            CloseServiceHandle(manager);
        }
    }
    if (!ClosePrograms(&programs)) result = NOT_CLOSED;
    return result;
}

/* ---- What people see when they open a program that has to stay closed ---- */

static WCHAR blockedName[MAX_PATH];
static BOOL finished;

static BOOL IsBlocked(void)
{
    WCHAR now[1024];
    HKEY key = OpenKey(OPTIONS, blockedName, KEY_READ, FALSE, NULL);
    BOOL blocked = key && GetText(key, L"Debugger", now, COUNT(now)) && wcsstr(now, L"Closing.exe\" blocked");
    if (key) RegCloseKey(key);
    return blocked;
}

static HRESULT CALLBACK OnMessage(HWND window, UINT notification, WPARAM first, LPARAM second, LONG_PTR context)
{
    (void)first; (void)second; (void)context;
    if (notification == TDN_CREATED) { SendMessageW(window, TDM_SET_PROGRESS_BAR_MARQUEE, TRUE, 0); SetForegroundWindow(window); }
    if (notification == TDN_TIMER && !finished && !IsBlocked()) { finished = TRUE; SendMessageW(window, TDM_CLICK_BUTTON, IDCANCEL, 0); }
    return S_OK;
}

static void Describe(const WCHAR *path, WCHAR *name, DWORD characters)
{
    BYTE *data;
    DWORD ignored, size = GetFileVersionInfoSizeW(path, &ignored);
    struct { WORD language, page; } *languages;
    UINT length;
    WCHAR query[80], *text;
    wcsncpy(name, blockedName, characters - 1);
    name[characters - 1] = 0;
    if ((text = wcsrchr(name, L'.'))) *text = 0;
    if (!size || !(data = malloc(size))) return;
    if (GetFileVersionInfoW(path, 0, size, data) && VerQueryValueW(data, L"\\VarFileInfo\\Translation", (void **)&languages, &length) && length >= 4)
    {
        swprintf(query, COUNT(query), L"\\StringFileInfo\\%04x%04x\\FileDescription", languages->language, languages->page);
        if (VerQueryValueW(data, query, (void **)&text, &length) && length > 1 && *text) { wcsncpy(name, text, characters - 1); name[characters - 1] = 0; }
    }
    free(data);
}

static int Blocked(WCHAR *command)
{
    WCHAR program[MAX_PATH], name[200], product[200] = L"", title[300], text[500], mutex[80], *slash;
    const WCHAR *at;
    unsigned hash = 5381;
    USEROBJECTFLAGS flags;
    HKEY key;
    HICON icon = NULL;
    UINT id;
    int button = IDCANCEL;
    TASKDIALOGCONFIG dialog;
    STARTUPINFOW startup;
    PROCESS_INFORMATION process;
    WCHAR **words;
    int count = 0;

    /* Services and scripts cannot answer. */
    if (!GetUserObjectInformationW(GetProcessWindowStation(), UOI_FLAGS, &flags, sizeof flags, NULL) || !(flags.dwFlags & WSF_VISIBLE)) return 1;
    if (!*command || !(words = CommandLineToArgvW(command, &count)) || count < 1) return 1;
    wcsncpy(program, words[0], COUNT(program) - 1);
    program[COUNT(program) - 1] = 0;
    LocalFree(words);
    slash = wcsrchr(program, L'\\');
    wcscpy(blockedName, slash ? slash + 1 : program);
    if (!wcschr(blockedName, L'.') && wcslen(blockedName) < MAX_PATH - 5) wcscat(blockedName, L".exe");
    /* Pressing the icon again does not open a second message. */
    for (at = command; *at; at++) hash = hash * 33 + *at;
    swprintf(mutex, COUNT(mutex), L"Local\\OpenPackagerBlocked-%08x", hash);
    CreateMutexW(NULL, FALSE, mutex);
    if (GetLastError() == ERROR_ALREADY_EXISTS) return 1;

    Describe(program, name, COUNT(name));
    if ((key = OpenKey(STATE, NULL, KEY_READ, FALSE, NULL))) { GetText(key, L"Product", product, COUNT(product)); RegCloseKey(key); }
    swprintf(title, COUNT(title), L"%ls can't be opened right now", name);
    swprintf(text, COUNT(text), L"%ls is being installed, and that needs %ls to stay closed.\n\n%ls opens by itself as soon as it has finished.", *product ? product : L"A program", name, name);
    ZeroMemory(&dialog, sizeof dialog);
    dialog.cbSize = sizeof dialog;
    dialog.dwFlags = TDF_ALLOW_DIALOG_CANCELLATION | TDF_SHOW_MARQUEE_PROGRESS_BAR | TDF_CALLBACK_TIMER | TDF_CAN_BE_MINIMIZED;
    dialog.dwCommonButtons = TDCBF_CANCEL_BUTTON;
    dialog.pszWindowTitle = *product ? product : name;
    dialog.pszMainInstruction = title;
    dialog.pszContent = text;
    dialog.pfCallback = OnMessage;
    if (PrivateExtractIconsW(program, 0, GetSystemMetrics(SM_CXICON), GetSystemMetrics(SM_CYICON), &icon, &id, 1, 0) == 1 && icon) { dialog.dwFlags |= TDF_USE_HICON_MAIN; dialog.hMainIcon = icon; }
    else dialog.pszMainIcon = TD_INFORMATION_ICON;
    /* When it cannot be shown, it is no reason to open the program. */
    if (TaskDialogIndirect(&dialog, &button, NULL, NULL) != S_OK) return 1;
    if (!finished) return 1;
    ZeroMemory(&startup, sizeof startup);
    startup.cb = sizeof startup;
    if (!CreateProcessW(NULL, command, NULL, NULL, FALSE, 0, NULL, NULL, &startup, &process)) return 1;
    CloseHandle(process.hThread); CloseHandle(process.hProcess);
    return 0;
}

/* The rest of the command line after the first words, as it was typed. */
static WCHAR *After(WCHAR *at, int words)
{
    while (words-- > 0)
    {
        BOOL quoted = FALSE;
        while (*at && (quoted || (*at != L' ' && *at != L'\t'))) if (*at++ == L'"') quoted = !quoted;
        while (*at == L' ' || *at == L'\t') at++;
    }
    return at;
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, PWSTR line, int show)
{
    int count;
    WCHAR **words = CommandLineToArgvW(GetCommandLineW(), &count);
    (void)instance; (void)previous; (void)line; (void)show;
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!words || count < 2 || !Locate()) return ERROR_BAD_ARGUMENTS;
    if (!wcscmp(words[1], L"close") && count >= 5) return Close(words[2], words[3], words[4]);
    if (!wcscmp(words[1], L"open")) return Open();
    if (!wcscmp(words[1], L"watch") && count >= 3) return Watch(wcstoul(words[2], NULL, 10));
    if (!wcscmp(words[1], L"ask") && count >= 3) return Ask(words[2]);
    if (!wcscmp(words[1], L"blocked")) return Blocked(After(GetCommandLineW(), 2));
    return ERROR_BAD_ARGUMENTS;
}
