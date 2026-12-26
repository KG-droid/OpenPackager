/* Lets a PowerShell custom action read and set Windows Installer properties.

   Only a DLL gets access to the running installation, so this one starts PowerShell and answers its questions over a pair of
   private pipes. OpenPackager adds it to an MSI only when a script uses Get-MsiProperty or Set-MsiProperty. It is a 32-bit
   library because every edition of Windows can run that, and it starts the PowerShell that matches Windows itself.

   A custom action is not told its own name, so each script has a numbered entry point. Script01 runs the script in the
   property OpenPackagerScript01.

   Request:  one letter, then two texts. Answer: a status, then one text. A text is its length in bytes, then UTF-16.
     G name        value of a property
     S name value  set a property, or a folder once folders have been resolved
     F text        fill in references such as [#file.txt]
     L text        write a line to the log */
#include <windows.h>
#include <msi.h>
#include <msiquery.h>

#define MAX_TEXT (16 * 1024 * 1024)

static const wchar_t Bootstrap[] =
    L"$ErrorActionPreference='Stop';"
    L"$global:OpTo=New-Object IO.Pipes.AnonymousPipeClientStream([IO.Pipes.PipeDirection]::Out,'%lu');"
    L"$global:OpFrom=New-Object IO.Pipes.AnonymousPipeClientStream([IO.Pipes.PipeDirection]::In,'%lu');"
    L"$global:OpReader=New-Object IO.BinaryReader($global:OpFrom);"
    L"function global:Invoke-OpenPackagerHost([string]$Kind,[string]$First,[string]$Second){"
    L"$m=New-Object IO.MemoryStream;$m.WriteByte([byte][char]$Kind);"
    L"foreach($t in $First,$Second){$b=[Text.Encoding]::Unicode.GetBytes($t);$m.Write([BitConverter]::GetBytes([int]$b.Length),0,4);$m.Write($b,0,$b.Length)}"
    L"$a=$m.ToArray();$global:OpTo.Write($a,0,$a.Length);$global:OpTo.Flush();"
    L"$status=$global:OpReader.ReadInt32();$text=[Text.Encoding]::Unicode.GetString($global:OpReader.ReadBytes($global:OpReader.ReadInt32()));"
    L"if($status -ne 0){throw ('Windows Installer refused the property '+$First+' (error '+$status+').')}$text}"
    L"function global:Get-MsiProperty([Parameter(Mandatory=$true)][string]$Name){Invoke-OpenPackagerHost G $Name ''}"
    L"function global:Set-MsiProperty([Parameter(Mandatory=$true)][string]$Name,[AllowNull()][AllowEmptyString()][string]$Value){$null=Invoke-OpenPackagerHost S $Name $Value}"
    L"try{$p=(Get-MsiProperty '%ls').Split(' ');$s=[Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($p[0]));"
    L"foreach($r in $p){if($r[0] -eq '['){$s=$s.Replace($r,(Invoke-OpenPackagerHost F $r ''))}}"
    L"$ErrorActionPreference='Continue';"
    L"& ([scriptblock]::Create($s)) *>&1|Out-String -Stream -Width 400|ForEach-Object{$null=Invoke-OpenPackagerHost L $_ ''};exit 0}"
    L"catch{$null=Invoke-OpenPackagerHost L ('The script failed. '+$_+' '+$_.InvocationInfo.PositionMessage) '';exit 1}";

static void Log(MSIHANDLE install, const wchar_t *text)
{
    MSIHANDLE record = MsiCreateRecord(1);
    if (!record) return;
    /* As a field rather than a template, so brackets in the text stay as they are. */
    MsiRecordSetStringW(record, 0, L"PowerShell: [1]");
    MsiRecordSetStringW(record, 1, text);
    MsiProcessMessage(install, INSTALLMESSAGE_INFO, record);
    MsiCloseHandle(record);
}

static BOOL ReadAll(HANDLE pipe, void *buffer, DWORD size)
{
    BYTE *at = buffer;
    DWORD got;
    for (; size > 0; at += got, size -= got) if (!ReadFile(pipe, at, size, &got, NULL) || got == 0) return FALSE;
    return TRUE;
}

static BOOL WriteAll(HANDLE pipe, const void *buffer, DWORD size)
{
    const BYTE *at = buffer;
    DWORD put;
    for (; size > 0; at += put, size -= put) if (!WriteFile(pipe, at, size, &put, NULL)) return FALSE;
    return TRUE;
}

static wchar_t *Allocate(DWORD characters) { return HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, ((SIZE_T)characters + 1) * sizeof(wchar_t)); }
static void Release(wchar_t *text) { if (text) HeapFree(GetProcessHeap(), 0, text); }

static wchar_t *ReadText(HANDLE pipe)
{
    DWORD bytes;
    wchar_t *text;
    if (!ReadAll(pipe, &bytes, sizeof bytes) || bytes > MAX_TEXT || bytes % sizeof(wchar_t)) return NULL;
    text = Allocate(bytes / sizeof(wchar_t));
    if (text && !ReadAll(pipe, text, bytes)) { Release(text); text = NULL; }
    return text;
}

static UINT GetProperty(MSIHANDLE install, const wchar_t *name, wchar_t **value)
{
    wchar_t none[1] = L"";
    DWORD length = 0;
    UINT status = MsiGetPropertyW(install, name, none, &length);
    if (status != ERROR_MORE_DATA) return status;
    if (!(*value = Allocate(++length))) return ERROR_OUTOFMEMORY;
    return MsiGetPropertyW(install, name, *value, &length);
}

static UINT SetProperty(MSIHANDLE install, const wchar_t *name, const wchar_t *value)
{
    wchar_t none[1] = L"";
    DWORD length = 0;
    UINT status;
    /* Folders have a location of their own that no longer follows the property once Windows Installer has resolved them. */
    if (MsiGetTargetPathW(install, name, none, &length) == ERROR_MORE_DATA && value[0])
    {
        status = MsiSetTargetPathW(install, name, value);
        if (status != ERROR_SUCCESS) return status;
    }
    else if ((status = MsiSetPropertyW(install, name, value)) != ERROR_SUCCESS) return status;
    return ERROR_SUCCESS;
}

static UINT Fill(MSIHANDLE install, const wchar_t *text, wchar_t **value)
{
    wchar_t none[1] = L"";
    DWORD length = 0;
    UINT status;
    MSIHANDLE record = MsiCreateRecord(1);
    if (!record) return ERROR_OUTOFMEMORY;
    MsiRecordSetStringW(record, 0, text);
    status = MsiFormatRecordW(install, record, none, &length);
    if (status == ERROR_MORE_DATA)
        status = (*value = Allocate(++length)) ? MsiFormatRecordW(install, record, *value, &length) : ERROR_OUTOFMEMORY;
    MsiCloseHandle(record);
    return status;
}

/* Answers until PowerShell closes its end. */
static void Serve(MSIHANDLE install, HANDLE from, HANDLE to)
{
    char kind;
    while (ReadAll(from, &kind, 1))
    {
        wchar_t *first = ReadText(from), *second = first ? ReadText(from) : NULL, *answer = NULL;
        DWORD head[2] = { ERROR_INVALID_FUNCTION, 0 };
        BOOL ok = second != NULL;
        if (ok)
        {
            if (kind == 'G') head[0] = GetProperty(install, first, &answer);
            else if (kind == 'S') head[0] = SetProperty(install, first, second);
            else if (kind == 'F') head[0] = Fill(install, first, &answer);
            else if (kind == 'L') { Log(install, first); head[0] = ERROR_SUCCESS; }
            if (answer && head[0] == ERROR_SUCCESS) head[1] = lstrlenW(answer) * sizeof(wchar_t);
            ok = WriteAll(to, head, sizeof head) && (head[1] == 0 || WriteAll(to, answer, head[1]));
        }
        Release(first); Release(second); Release(answer);
        if (!ok) break;
    }
}

/* A command line holds 32767 characters, so the start-up code goes in encoded and the script itself follows over the pipe. */
static void Encode(const BYTE *data, DWORD size, wchar_t *out)
{
    static const char digits[] = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    DWORD i;
    for (i = 0; i < size; i += 3)
    {
        DWORD left = size - i, bits = data[i] << 16 | (left > 1 ? data[i + 1] << 8 : 0) | (left > 2 ? data[i + 2] : 0);
        *out++ = digits[bits >> 18]; *out++ = digits[bits >> 12 & 63];
        *out++ = left > 1 ? digits[bits >> 6 & 63] : '='; *out++ = left > 2 ? digits[bits & 63] : '=';
    }
    *out = 0;
}

static UINT Start(MSIHANDLE install, const wchar_t *property, DWORD *exitCode)
{
    SECURITY_ATTRIBUTES inherit = { sizeof inherit, NULL, TRUE };
    HANDLE fromScript = NULL, toUs = NULL, fromUs = NULL, toScript = NULL, pass[2];
    LPPROC_THREAD_ATTRIBUTE_LIST list = NULL;
    SIZE_T size = 0;
    STARTUPINFOEXW startup;
    PROCESS_INFORMATION process;
    wchar_t windows[MAX_PATH], program[MAX_PATH + 64], *script = NULL, *command = NULL;
    UINT status = ERROR_SUCCESS;
    int length;

    ZeroMemory(&startup, sizeof startup);
    startup.StartupInfo.cb = sizeof startup;
    if (!GetSystemWindowsDirectoryW(windows, MAX_PATH)) return GetLastError();
    /* Sysnative leads a 32-bit process to the real System32. It does not exist on 32-bit Windows. */
    wsprintfW(program, L"%ls\\Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe", windows);
    if (GetFileAttributesW(program) == INVALID_FILE_ATTRIBUTES) wsprintfW(program, L"%ls\\System32\\WindowsPowerShell\\v1.0\\powershell.exe", windows);

    if (!CreatePipe(&fromScript, &toUs, &inherit, 0) || !CreatePipe(&fromUs, &toScript, &inherit, 0)) { status = GetLastError(); goto done; }
    SetHandleInformation(fromScript, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(toScript, HANDLE_FLAG_INHERIT, 0);
    pass[0] = toUs; pass[1] = fromUs;

    script = Allocate(lstrlenW(Bootstrap) + 128);
    command = Allocate(32000);
    if (!script || !command) { status = ERROR_OUTOFMEMORY; goto done; }
    /* wsprintf stops at 1024 characters, so the three values are put in by hand. */
    {
        wchar_t values[3][64], *out = script;
        const wchar_t *in = Bootstrap;
        int next = 0;
        wsprintfW(values[0], L"%lu", (DWORD)(ULONG_PTR)toUs); wsprintfW(values[1], L"%lu", (DWORD)(ULONG_PTR)fromUs); lstrcpynW(values[2], property, 64);
        while (*in)
            if (*in == L'%' && next < 3 && (in[1] == L'l')) { lstrcpyW(out, values[next++]); out += lstrlenW(out); in += 3; }
            else *out++ = *in++;
        *out = 0;
    }
    length = wsprintfW(command, L"\"%ls\" -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand ", program);
    if (length + lstrlenW(script) * 8 / 3 + 8 > 32000) { status = ERROR_BAD_LENGTH; goto done; }
    Encode((const BYTE *)script, lstrlenW(script) * sizeof(wchar_t), command + length);

    /* Hand over the two pipe ends and nothing else that happens to be inheritable. */
    InitializeProcThreadAttributeList(NULL, 1, 0, &size);
    if (!(list = HeapAlloc(GetProcessHeap(), 0, size)) || !InitializeProcThreadAttributeList(list, 1, 0, &size)) { status = GetLastError(); goto done; }
    startup.lpAttributeList = list;
    if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, pass, sizeof pass, NULL, NULL)
        || !CreateProcessW(program, command, NULL, NULL, TRUE, CREATE_NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT, NULL, NULL, &startup.StartupInfo, &process)) { status = GetLastError(); goto done; }
    CloseHandle(process.hThread);
    /* Our copies must go, or the pipe never reports that PowerShell has ended. */
    CloseHandle(toUs); CloseHandle(fromUs); toUs = fromUs = NULL;
    Serve(install, fromScript, toScript);
    CloseHandle(toScript); toScript = NULL;
    WaitForSingleObject(process.hProcess, INFINITE);
    GetExitCodeProcess(process.hProcess, exitCode);
    CloseHandle(process.hProcess);

done:
    if (list) { DeleteProcThreadAttributeList(list); HeapFree(GetProcessHeap(), 0, list); }
    if (fromScript) CloseHandle(fromScript);
    if (toUs) CloseHandle(toUs);
    if (fromUs) CloseHandle(fromUs);
    if (toScript) CloseHandle(toScript);
    Release(script); Release(command);
    return status;
}

static UINT Run(MSIHANDLE install, const wchar_t *property)
{
    wchar_t line[256];
    DWORD exitCode = 0;
    UINT status = Start(install, property, &exitCode);
    if (status == ERROR_SUCCESS && exitCode == 0) return ERROR_SUCCESS;
    if (status != ERROR_SUCCESS) wsprintfW(line, L"Windows PowerShell could not be started (error %u).", status);
    else wsprintfW(line, L"The script ended with exit code %lu.", exitCode);
    Log(install, line);
    return ERROR_INSTALL_FAILURE;
}

#define ENTRY(n) __declspec(dllexport) UINT WINAPI Script##n(MSIHANDLE install) { return Run(install, L"OpenPackagerScript" L###n); }
#define TEN(t) ENTRY(t##0) ENTRY(t##1) ENTRY(t##2) ENTRY(t##3) ENTRY(t##4) ENTRY(t##5) ENTRY(t##6) ENTRY(t##7) ENTRY(t##8) ENTRY(t##9)
TEN(0) TEN(1) TEN(2) TEN(3) TEN(4)

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) DisableThreadLibraryCalls(module);
    return TRUE;
}
