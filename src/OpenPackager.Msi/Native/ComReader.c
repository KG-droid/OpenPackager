// Finds out what a COM library would register, without registering it. For each run, HKEY_CLASSES_ROOT, HKEY_LOCAL_MACHINE and HKEY_CURRENT_USER
// lead to keys below one that the caller made, and the library writes there. It runs in a process of its own because the library is somebody else's code.
//   ComReader.exe <key below HKEY_CURRENT_USER> <file>
// Returns 0, or the error of Windows or of the library, which it also writes as text.
#define COBJMACROS
#include <windows.h>
#include <wchar.h>
#include <ole2.h>
#include <oleauto.h>

typedef HRESULT (STDAPICALLTYPE *Register)(void);

static void Say(const wchar_t *text)
{
    char bytes[2048];
    int length = WideCharToMultiByte(CP_UTF8, 0, text, -1, bytes, sizeof bytes, NULL, NULL);
    DWORD written;
    if (length > 1) WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), bytes, (DWORD)length - 1, &written, NULL);
}

static int Fail(DWORD error, const wchar_t *text)
{
    Say(text);
    return error ? (int)error : 1;
}

static BOOL Redirect(HKEY root, HKEY folder, const wchar_t *name, HKEY *copy)
{
    return !RegCreateKeyExW(folder, name, 0, NULL, 0, KEY_ALL_ACCESS, NULL, copy, NULL) && !RegOverridePredefKey(root, *copy);
}

// Keys that libraries expect to be there already.
static void Prepare(HKEY folder)
{
    static const wchar_t *const names[] = { L"HKCR\\CLSID", L"HKCR\\Interface", L"HKCR\\TypeLib", L"HKCR\\AppID", L"HKCR\\Component Categories", L"HKLM\\Software\\Classes\\CLSID", L"HKLM\\Software\\Microsoft\\Windows\\CurrentVersion", L"HKCU\\Software\\Classes\\CLSID", L"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion" };
    for (unsigned i = 0; i < sizeof names / sizeof *names; i++) { HKEY key; if (!RegCreateKeyExW(folder, names[i], 0, NULL, 0, KEY_ALL_ACCESS, NULL, &key, NULL)) RegCloseKey(key); }
}

int wmain(int count, wchar_t **values)
{
    if (count != 3) return Fail(ERROR_INVALID_PARAMETER, L"Two arguments are needed.");
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX);
    HKEY folder, classes, machine, user;
    LSTATUS status = RegCreateKeyExW(HKEY_CURRENT_USER, values[1], 0, NULL, 0, KEY_ALL_ACCESS, NULL, &folder, NULL);
    if (status) return Fail(status, L"The registry could not be written to.");
    Prepare(folder);
    HRESULT result = OleInitialize(NULL);
    if (FAILED(result)) return Fail(result, L"COM could not be started.");

    const wchar_t *file = values[2], *dot = wcsrchr(file, L'.');
    BOOL isTypeLibrary = dot && (!lstrcmpiW(dot, L".tlb") || !lstrcmpiW(dot, L".olb"));
    Register registerServer = NULL;
    if (!isTypeLibrary)
    {
        // What it needs may be next to it, or next to this program's folder of the same bitness.
        HMODULE module = LoadLibraryExW(file, NULL, LOAD_WITH_ALTERED_SEARCH_PATH);
        if (!module) return Fail(GetLastError(), GetLastError() == ERROR_MOD_NOT_FOUND ? L"It needs another DLL that is not on this computer or in its folder." : L"Windows could not load it.");
        registerServer = (Register)(void *)GetProcAddress(module, "DllRegisterServer");
        if (!registerServer) return Fail(ERROR_PROC_NOT_FOUND, L"It has nothing to register.");
    }
    ITypeLib *library = NULL;
    if (isTypeLibrary && FAILED(result = LoadTypeLibEx(file, REGKIND_NONE, &library))) return Fail(result, L"It is not a type library.");

    // Without this, Windows takes an administrator's type libraries straight to HKEY_LOCAL_MACHINE\Software\Classes, past the keys below.
    typedef void (WINAPI *PerUser)(void);
    PerUser perUser = (PerUser)(void *)GetProcAddress(GetModuleHandleW(L"oleaut32.dll"), "OaEnablePerUserTLibRegistration");
    if (perUser) perUser(); // Windows has it since Vista SP1. Wine does not, and needs no asking.

    if (!Redirect(HKEY_CLASSES_ROOT, folder, L"HKCR", &classes) || !Redirect(HKEY_LOCAL_MACHINE, folder, L"HKLM", &machine) || !Redirect(HKEY_CURRENT_USER, folder, L"HKCU", &user))
        return Fail(ERROR_ACCESS_DENIED, L"The registry could not be redirected.");
    result = isTypeLibrary ? RegisterTypeLib(library, (OLECHAR *)file, NULL) : registerServer();
    RegOverridePredefKey(HKEY_CLASSES_ROOT, NULL);
    RegOverridePredefKey(HKEY_LOCAL_MACHINE, NULL);
    RegOverridePredefKey(HKEY_CURRENT_USER, NULL);
    // Some libraries crash when they are unloaded after a failure. There is nothing left to clean up.
    TerminateProcess(GetCurrentProcess(), FAILED(result) ? (Say(L"It reported an error when it was asked to register itself."), (UINT)result) : 0);
    return 0;
}
