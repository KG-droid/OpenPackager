/* Notes what somebody chose in the windows of a package, for TransformRecorder.cs. It only ever runs from a temporary copy that has
   nothing left to install.

     Before   runs just before the first window
     After    runs in place of the installation, and ends it there

   Both write the properties and the features to the file that the property OpenPackagerRecording names, with .before or .after behind it.
   Everything in it is UTF-16 and ends with a zero: P, name, value or F, name, state. */
#include <windows.h>
#include <msi.h>
#include <msiquery.h>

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

static wchar_t *GetField(MSIHANDLE record, UINT field)
{
    wchar_t none[1] = L"", *value;
    DWORD length = 0;
    if (MsiRecordGetStringW(record, field, none, &length) != ERROR_MORE_DATA) return NULL;
    if ((value = Allocate(++length)) && MsiRecordGetStringW(record, field, value, &length) != ERROR_SUCCESS) { Release(value); value = NULL; }
    return value;
}

static void Put(HANDLE file, const wchar_t *text)
{
    DWORD put;
    WriteFile(file, text, (lstrlenW(text) + 1) * sizeof(wchar_t), &put, NULL);
}

static UINT Note(MSIHANDLE install, const wchar_t *suffix)
{
    MSIHANDLE database = MsiGetActiveDatabase(install), view = 0, record;
    wchar_t *base = GetProperty(install, L"OpenPackagerRecording"), *path, *name, *value, number[16];
    HANDLE file;
    UINT result = ERROR_INSTALL_FAILURE;
    if (!database || !base || !(path = Allocate(lstrlenW(base) + 16))) return result;
    lstrcpyW(path, base);
    lstrcatW(path, suffix);
    file = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, 0, NULL);
    if (file != INVALID_HANDLE_VALUE)
    {
        /* The table that Windows Installer keeps the present values in: name and value. */
        if (MsiDatabaseOpenViewW(database, L"SELECT * FROM `_Property`", &view) == ERROR_SUCCESS)
        {
            if (MsiViewExecute(view, 0) == ERROR_SUCCESS)
            {
                while (MsiViewFetch(view, &record) == ERROR_SUCCESS)
                {
                    name = GetField(record, 1);
                    value = GetField(record, 2);
                    if (name) { Put(file, L"P"); Put(file, name); Put(file, value ? value : L""); }
                    Release(name);
                    Release(value);
                    MsiCloseHandle(record);
                }
                result = ERROR_SUCCESS;
            }
            MsiCloseHandle(view);
        }
        if (MsiDatabaseOpenViewW(database, L"SELECT `Feature` FROM `Feature`", &view) == ERROR_SUCCESS)
        {
            if (MsiViewExecute(view, 0) == ERROR_SUCCESS)
                while (MsiViewFetch(view, &record) == ERROR_SUCCESS)
                {
                    INSTALLSTATE installed = INSTALLSTATE_UNKNOWN, action = INSTALLSTATE_UNKNOWN;
                    if ((name = GetField(record, 1)) && MsiGetFeatureStateW(install, name, &installed, &action) == ERROR_SUCCESS)
                    {
                        wsprintfW(number, L"%d", (int)action);
                        Put(file, L"F");
                        Put(file, name);
                        Put(file, number);
                    }
                    Release(name);
                    MsiCloseHandle(record);
                }
            MsiCloseHandle(view);
        }
        CloseHandle(file);
    }
    Release(path);
    Release(base);
    MsiCloseHandle(database);
    return result;
}

UINT __stdcall Before(MSIHANDLE install) { Note(install, L".before"); return ERROR_SUCCESS; }

/* 259 tells Windows Installer to skip everything that is left, without calling it a failure. */
UINT __stdcall After(MSIHANDLE install) { Note(install, L".after"); return ERROR_NO_MORE_ITEMS; }

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) DisableThreadLibraryCalls(instance);
    return TRUE;
}
