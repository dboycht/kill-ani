// hook.c - kill-ani layer 2: IAT hook that short-circuits user32!AnimateWindow (x64)
//
// Mechanism: after this DLL is injected into a target process (DLL_PROCESS_ATTACH
// spawns a worker thread), it walks the import tables of every loaded module of the
// process and replaces every IAT slot that points at user32!AnimateWindow with
// AnimateWindowStub. The target's subsequent AnimateWindow calls are short-circuited
// (stub returns FALSE = "animation failed", so callers fall back to their own path)
// and the window fade animations no longer play. On unload (DLL_PROCESS_DETACH) the
// original IAT slots are restored.
//
// Build constraints: no CRT, no Windows SDK headers/import libs - all types are
// hand-declared and all functions are imported via the IMPORTS section of hook.def.
// Struct layouts are self-checked at compile time with _Static_assert.
//
// Known limits: only calls routed through the IAT are intercepted; dynamic
// resolution via GetProcAddress (e.g. .NET P/Invoke) bypasses the IAT and is NOT
// intercepted. Best effort - see README / DEVELOPMENT.
//
// NOTE: keep this file ASCII-only (MSVC on zh-CN Windows misreads UTF-8 without BOM
// as GBK, and Chinese comments break parsing).

typedef unsigned char       BYTE;
typedef unsigned short      WORD;
typedef unsigned long       DWORD;
typedef unsigned __int64    ULONGLONG;
typedef unsigned __int64    SIZE_T_;
typedef __int64             LONG_PTR;   /* LLP64: pointer-sized signed int */
typedef int                 BOOL;
typedef void*               HANDLE;
typedef void*               LPVOID;
typedef unsigned short      WCHAR;   /* UTF-16 code unit (no <wchar.h> without CRT) */
typedef WCHAR*              LPWSTR;
typedef const WCHAR*        LPCWSTR;
typedef BYTE*               PBYTE;
typedef void*               HMODULE;

#define WINAPI __stdcall    /* no-op on x64, keeps declarations familiar */

#define TRUE   1
#define FALSE  0
#define NULL   ((void*)0)

#define INVALID_HANDLE_VALUE ((HANDLE)(LONG_PTR)-1)

#define DLL_PROCESS_ATTACH 1
#define DLL_PROCESS_DETACH 0

#define PAGE_READWRITE 0x04
#define TH32CS_SNAPMODULE    0x00000008
#define TH32CS_SNAPMODULE32  0x00000010

#define IMAGE_NT_SIGNATURE            0x00004550u
#define IMAGE_NT_OPTIONAL_HDR64_MAGIC 0x20b
#define IMAGE_DIRECTORY_ENTRY_IMPORT  1
#define IMAGE_ORDINAL_FLAG64          0x8000000000000000ull

/* ========== hand-written PE / toolhelp structs (layout verified by _Static_assert) ========== */

typedef struct _IMAGE_DOS_HEADER {
    WORD  e_magic;
    WORD  e_cblp;   WORD  e_cp;     WORD  e_crlc;   WORD  e_cparhdr;
    WORD  e_minalloc; WORD e_maxalloc; WORD e_ss;   WORD  e_sp;
    WORD  e_csum;   WORD  e_ip;     WORD  e_cs;     WORD  e_lfarlc; WORD e_ovno;
    WORD  e_res[4];
    WORD  e_oemid;  WORD  e_oeminfo;
    WORD  e_res2[10];
    long  e_lfanew;
} IMAGE_DOS_HEADER;

typedef struct _IMAGE_FILE_HEADER {
    WORD  Machine;
    WORD  NumberOfSections;
    DWORD TimeDateStamp;
    DWORD PointerToSymbolTable;
    DWORD NumberOfSymbols;
    WORD  SizeOfOptionalHeader;
    WORD  Characteristics;
} IMAGE_FILE_HEADER;

typedef struct _IMAGE_DATA_DIRECTORY {
    DWORD VirtualAddress;
    DWORD Size;
} IMAGE_DATA_DIRECTORY;

typedef struct _IMAGE_OPTIONAL_HEADER64 {
    WORD        Magic;
    BYTE        MajorLinkerVersion;
    BYTE        MinorLinkerVersion;
    DWORD       SizeOfCode;
    DWORD       SizeOfInitializedData;
    DWORD       SizeOfUninitializedData;
    DWORD       AddressOfEntryPoint;
    DWORD       BaseOfCode;
    ULONGLONG   ImageBase;
    DWORD       SectionAlignment;
    DWORD       FileAlignment;
    WORD        MajorOperatingSystemVersion;
    WORD        MinorOperatingSystemVersion;
    WORD        MajorImageVersion;
    WORD        MinorImageVersion;
    WORD        MajorSubsystemVersion;
    WORD        MinorSubsystemVersion;
    DWORD       Win32VersionValue;
    DWORD       SizeOfImage;
    DWORD       SizeOfHeaders;
    DWORD       CheckSum;
    WORD        Subsystem;
    WORD        DllCharacteristics;
    ULONGLONG   SizeOfStackReserve;
    ULONGLONG   SizeOfStackCommit;
    ULONGLONG   SizeOfHeapReserve;
    ULONGLONG   SizeOfHeapCommit;
    DWORD       LoaderFlags;
    DWORD       NumberOfRvaAndSizes;
    IMAGE_DATA_DIRECTORY DataDirectory[16];
} IMAGE_OPTIONAL_HEADER64;

typedef struct _IMAGE_NT_HEADERS64 {
    DWORD                   Signature;
    IMAGE_FILE_HEADER       FileHeader;
    IMAGE_OPTIONAL_HEADER64 OptionalHeader;
} IMAGE_NT_HEADERS64;

typedef struct _IMAGE_IMPORT_BY_NAME {
    WORD  Hint;
    BYTE  Name[1];
} IMAGE_IMPORT_BY_NAME;

typedef struct _IMAGE_IMPORT_DESCRIPTOR {
    union {
        DWORD Characteristics;     /* 0 = end of descriptor array */
        DWORD OriginalFirstThunk;  /* INT: hint/name RVAs */
    } u;
    DWORD TimeDateStamp;
    DWORD ForwarderChain;
    DWORD Name;                    /* DLL name RVA */
    DWORD FirstThunk;              /* IAT: resolved function addresses */
} IMAGE_IMPORT_DESCRIPTOR;

typedef struct _IMAGE_THUNK_DATA64 {
    ULONGLONG u1;
} IMAGE_THUNK_DATA64;

typedef struct tagMODULEENTRY32W {
    DWORD   dwSize;
    DWORD   th32ModuleID;
    DWORD   th32ProcessID;
    DWORD   GlblcntUsage;
    DWORD   ProccntUsage;
    PBYTE   modBaseAddr;
    DWORD   modBaseSize;
    HMODULE hModule;
    WCHAR   szModule[256];
    WCHAR   szExePath[260];
} MODULEENTRY32W;

/* ========== compile-time layout self-checks (build fails if a layout is wrong) ========== */
#define KA_OFFSETOF(t, f) ((size_t)(&((t*)0)->f))
_Static_assert(sizeof(IMAGE_DOS_HEADER) == 64, "DOS hdr size");
_Static_assert(KA_OFFSETOF(IMAGE_DOS_HEADER, e_lfanew) == 0x3C, "DOS hdr e_lfanew");
_Static_assert(sizeof(IMAGE_FILE_HEADER) == 20, "File hdr size");
_Static_assert(sizeof(IMAGE_OPTIONAL_HEADER64) == 240, "Opt hdr64 size");
_Static_assert(KA_OFFSETOF(IMAGE_OPTIONAL_HEADER64, DataDirectory) == 112, "Opt hdr64 DataDirectory");
_Static_assert(sizeof(IMAGE_NT_HEADERS64) == 264, "NT hdr64 size");
_Static_assert(KA_OFFSETOF(IMAGE_NT_HEADERS64, OptionalHeader) == 24, "NT hdr64 OptionalHeader");
_Static_assert(sizeof(IMAGE_IMPORT_DESCRIPTOR) == 20, "Import descriptor size");
_Static_assert(KA_OFFSETOF(IMAGE_IMPORT_DESCRIPTOR, Name) == 12, "Import descriptor Name");
_Static_assert(KA_OFFSETOF(IMAGE_IMPORT_DESCRIPTOR, FirstThunk) == 16, "Import descriptor FirstThunk");
_Static_assert(sizeof(IMAGE_THUNK_DATA64) == 8, "Thunk size");
_Static_assert(sizeof(MODULEENTRY32W) == 1080, "MODULEENTRY32W size");
_Static_assert(KA_OFFSETOF(MODULEENTRY32W, modBaseAddr) == 24, "ME32W modBaseAddr");
_Static_assert(KA_OFFSETOF(MODULEENTRY32W, hModule) == 40, "ME32W hModule");
_Static_assert(KA_OFFSETOF(MODULEENTRY32W, szModule) == 48, "ME32W szModule");

/* ========== kernel32 imports (provided by IMPORTS section of hook.def) ========== */
__declspec(dllimport) HMODULE __stdcall GetModuleHandleW(LPCWSTR lpModuleName);
__declspec(dllimport) LPVOID  __stdcall GetProcAddress(HMODULE hModule, const char* lpProcName);
__declspec(dllimport) BOOL    __stdcall VirtualProtect(LPVOID lpAddress, SIZE_T_ dwSize, DWORD flNewProtect, DWORD* lpflOldProtect);
__declspec(dllimport) HANDLE  __stdcall CreateToolhelp32Snapshot(DWORD dwFlags, DWORD th32ProcessID);
__declspec(dllimport) BOOL    __stdcall Module32FirstW(HANDLE hSnapshot, MODULEENTRY32W* lpme);
__declspec(dllimport) BOOL    __stdcall Module32NextW(HANDLE hSnapshot, MODULEENTRY32W* lpme);
__declspec(dllimport) DWORD   __stdcall GetCurrentProcessId(void);
__declspec(dllimport) DWORD   __stdcall GetEnvironmentVariableW(LPCWSTR lpName, LPWSTR lpBuffer, DWORD nSize);
__declspec(dllimport) HANDLE  __stdcall CreateFileW(LPCWSTR lpFileName, DWORD dwDesiredAccess, DWORD dwShareMode, void* lpSecurityAttributes, DWORD dwCreationDisposition, DWORD dwFlagsAndAttributes, HANDLE hTemplateFile);
__declspec(dllimport) BOOL    __stdcall WriteFile(HANDLE hFile, const void* lpBuffer, DWORD nNumberOfBytesToWrite, DWORD* lpNumberOfBytesWritten, void* lpOverlapped);
__declspec(dllimport) BOOL    __stdcall CloseHandle(HANDLE hObject);
__declspec(dllimport) HANDLE  __stdcall CreateThread(void* lpThreadAttributes, SIZE_T_ dwStackSize, void* lpStartAddress, void* lpParameter, DWORD dwCreationFlags, DWORD* lpThreadId);

#define GENERIC_WRITE         0x40000000
#define FILE_SHARE_READ       0x00000001
#define FILE_SHARE_WRITE      0x00000002
#define FILE_SHARE_DELETE     0x00000004
#define OPEN_ALWAYS           4
#define FILE_ATTRIBUTE_NORMAL 0x80

/* ========== minimal logging (%TEMP%\kill-ani-hook-<pid>.log, diagnostics / tests) ========== */
static HANDLE g_log = INVALID_HANDLE_VALUE;
static char g_buf[256];
static int  g_buflen;

static void wr(const char* s) { while (*s && g_buflen < (int)sizeof(g_buf) - 1) g_buf[g_buflen++] = *s++; }
static void wri(int v)
{
    char t[16]; int i = 0;
    if (v == 0) { if (g_buflen < (int)sizeof(g_buf) - 1) g_buf[g_buflen++] = '0'; return; }
    if (v < 0) { if (g_buflen < (int)sizeof(g_buf) - 1) g_buf[g_buflen++] = '-'; v = -v; }
    while (v) { t[i++] = (char)('0' + v % 10); v /= 10; }
    while (i && g_buflen < (int)sizeof(g_buf) - 1) g_buf[g_buflen++] = t[--i];
}

static void log_flush(void)
{
    if (g_log == INVALID_HANDLE_VALUE || g_buflen == 0) { g_buflen = 0; return; }
    DWORD w = 0;
    WriteFile(g_log, g_buf, (DWORD)g_buflen, &w, NULL);
    g_buflen = 0;
}

static void wappend(WCHAR* dst, int* pos, int cap, const WCHAR* s)
{
    while (*s && *pos < cap - 1) dst[(*pos)++] = *s++;
    dst[*pos] = 0;
}
static void wappendi(WCHAR* dst, int* pos, int cap, int v)
{
    WCHAR t[16]; int i = 0;
    if (v == 0) { if (*pos < cap - 1) dst[(*pos)++] = L'0'; dst[*pos] = 0; return; }
    while (v) { t[i++] = (WCHAR)(L'0' + v % 10); v /= 10; }
    while (i && *pos < cap - 1) dst[(*pos)++] = t[--i];
    dst[*pos] = 0;
}

static void log_open(void)
{
    WCHAR tmp[260];
    DWORD n = GetEnvironmentVariableW(L"TEMP", tmp, 256);
    if (n == 0 || n >= 256) return;
    WCHAR path[340];
    int pos = 0;
    wappend(path, &pos, 340, tmp);
    wappend(path, &pos, 340, L"\\kill-ani-hook-");
    wappendi(path, &pos, 340, (int)GetCurrentProcessId());
    wappend(path, &pos, 340, L".log");
    g_log = CreateFileW(path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL,
                        OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
}

static void log_close(void)
{
    if (g_log != INVALID_HANDLE_VALUE) { CloseHandle(g_log); g_log = INVALID_HANDLE_VALUE; }
}

static int wcsicmp_manual(const WCHAR* a, const WCHAR* b)
{
    while (*a && *b) {
        WCHAR ca = *a, cb = *b;
        if (ca >= L'A' && ca <= L'Z') ca += 32;
        if (cb >= L'A' && cb <= L'Z') cb += 32;
        if (ca != cb) return (ca < cb) ? -1 : 1;
        a++; b++;
    }
    if (*a == 0 && *b == 0) return 0;
    return (*a == 0) ? -1 : 1;
}

/* Import-directory DLL names and import-by-name function names are ANSI (char*),
   NOT wide strings - compare as bytes. */
static int stricmp_manual(const char* a, const char* b)
{
    while (*a && *b) {
        char ca = *a, cb = *b;
        if (ca >= 'A' && ca <= 'Z') ca += 32;
        if (cb >= 'A' && cb <= 'Z') cb += 32;
        if (ca != cb) return (ca < cb) ? -1 : 1;
        a++; b++;
    }
    if (*a == 0 && *b == 0) return 0;
    return (*a == 0) ? -1 : 1;
}

/* ========== patched IAT slot records (restored on unload) ========== */
#define MAX_PATCHES 1024
typedef struct { ULONGLONG* slot; ULONGLONG original; } PATCH;
static PATCH  g_patches[MAX_PATCHES];
static int    g_patchCount = 0;
static int    g_modulesScanned = 0;

static int slot_already_patched(ULONGLONG* slot)
{
    int i;
    for (i = 0; i < g_patchCount; i++)
        if (g_patches[i].slot == slot) return 1;
    return 0;
}

/* ========== AnimateWindow short-circuit stub (returns FALSE = "animation failed") ========== */
static volatile long g_blockCount = 0;
static BOOL AnimateWindowStub(void* hwnd, DWORD dwTime, DWORD dwFlags)
{
    (void)hwnd; (void)dwTime; (void)dwFlags;
    if (g_blockCount++ < 20) { wr("BLOCK"); log_flush(); }
    return FALSE;
}

static int ptr_in_range(ULONGLONG base, ULONGLONG size, LPVOID p, int needBytes)
{
    ULONGLONG a = (ULONGLONG)p;
    return a >= base && a + (ULONGLONG)needBytes <= base + size;
}

static void patch_one_slot(ULONGLONG* slot, ULONGLONG original)
{
    DWORD oldProt;
    if (g_patchCount >= MAX_PATCHES) return;
    if (slot_already_patched(slot)) return;
    if (!VirtualProtect(slot, sizeof(ULONGLONG), PAGE_READWRITE, &oldProt)) return;
    g_patches[g_patchCount].slot = slot;
    g_patches[g_patchCount].original = original;
    g_patchCount++;
    *slot = (ULONGLONG)(LPVOID)&AnimateWindowStub;
    VirtualProtect(slot, sizeof(ULONGLONG), oldProt, &oldProt);
}

static void patch_module(const MODULEENTRY32W* m, LPVOID animAddr)
{
    ULONGLONG base = (ULONGLONG)m->modBaseAddr;
    ULONGLONG size = (ULONGLONG)m->modBaseSize;
    if (size < 0x1000) return;

    IMAGE_DOS_HEADER* dos = (IMAGE_DOS_HEADER*)base;
    if (dos->e_magic != 0x5A4D) return;   /* "MZ" */
    IMAGE_NT_HEADERS64* nt = (IMAGE_NT_HEADERS64*)(base + (ULONGLONG)dos->e_lfanew);
    if (!ptr_in_range(base, size, nt, (int)sizeof(IMAGE_NT_HEADERS64))) return;
    if (nt->Signature != IMAGE_NT_SIGNATURE) return;
    if (nt->OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC) return;

    DWORD impRva = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT].VirtualAddress;
    if (impRva == 0) return;
    IMAGE_IMPORT_DESCRIPTOR* d = (IMAGE_IMPORT_DESCRIPTOR*)(base + impRva);
    if (!ptr_in_range(base, size, d, (int)sizeof(IMAGE_IMPORT_DESCRIPTOR))) return;

    for (; d->u.Characteristics != 0; d++) {
        if (!ptr_in_range(base, size, d, (int)sizeof(IMAGE_IMPORT_DESCRIPTOR))) break;
        LPVOID dllName = (LPVOID)(base + (ULONGLONG)d->Name);
        if (!ptr_in_range(base, size, dllName, 1)) break;
        if (stricmp_manual((const char*)dllName, "user32.dll") != 0) continue;

        /* IAT: resolved function addresses (the slots we patch) */
        IMAGE_THUNK_DATA64* iat = (IMAGE_THUNK_DATA64*)(base + (ULONGLONG)d->FirstThunk);
        if (d->FirstThunk == 0) continue;
        if (!ptr_in_range(base, size, iat, (int)sizeof(IMAGE_THUNK_DATA64))) break;

        /* INT: hint/name table (used to identify function names) */
        IMAGE_THUNK_DATA64* intTable = NULL;
        if (d->u.OriginalFirstThunk != 0) {
            intTable = (IMAGE_THUNK_DATA64*)(base + (ULONGLONG)d->u.OriginalFirstThunk);
            if (!ptr_in_range(base, size, intTable, (int)sizeof(IMAGE_THUNK_DATA64))) intTable = NULL;
        }

        int i = 0;
        for (;;) {
            IMAGE_THUNK_DATA64* t = (intTable != NULL) ? &intTable[i] : &iat[i];
            if (!ptr_in_range(base, size, t, (int)sizeof(IMAGE_THUNK_DATA64))) break;
            ULONGLONG nameRva = t->u1;
            if (nameRva == 0) break;

            if (!(nameRva & IMAGE_ORDINAL_FLAG64)) {   /* import by name */
                IMAGE_IMPORT_BY_NAME* iibn = (IMAGE_IMPORT_BY_NAME*)(base + (DWORD)nameRva);
                if (!ptr_in_range(base, size, iibn, 3)) { i++; continue; }
                if (stricmp_manual((const char*)iibn->Name, "AnimateWindow") == 0) {
                    patch_one_slot(&iat[i].u1, iat[i].u1);
                }
            }
            i++;
        }

        /* fallback: bound images without INT, or name miss - scan the IAT by address */
        if (animAddr != NULL) {
            int j = 0;
            for (;;) {
                IMAGE_THUNK_DATA64* t = &iat[j];
                if (!ptr_in_range(base, size, t, (int)sizeof(IMAGE_THUNK_DATA64))) break;
                if (t->u1 == 0) break;
                if (t->u1 == (ULONGLONG)animAddr) patch_one_slot(&iat[j].u1, t->u1);
                j++;
            }
        }
    }
    g_modulesScanned++;
}

static void restore_all(void)
{
    int i;
    for (i = 0; i < g_patchCount; i++) {
        DWORD oldProt;
        if (VirtualProtect(g_patches[i].slot, sizeof(ULONGLONG), PAGE_READWRITE, &oldProt)) {
            *g_patches[i].slot = g_patches[i].original;
            VirtualProtect(g_patches[i].slot, sizeof(ULONGLONG), oldProt, &oldProt);
        }
    }
    /* 保持 g_patchCount，供 DETACH 日志统计；由调用方在日志后清零 */
}

/* ========== post-injection worker thread (spawned from DllMain to avoid loader-lock work) ========== */
static DWORD __stdcall hook_worker(void* unused)
{
    (void)unused;
    HANDLE snap;
    MODULEENTRY32W me;
    BOOL ok;
    LPVOID animAddr = GetProcAddress(GetModuleHandleW(L"user32.dll"), "AnimateWindow");

    snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, 0);
    if (snap == INVALID_HANDLE_VALUE) {
        wr("ERR snapshot"); log_flush();
        return 1;
    }
    me.dwSize = sizeof(me);
    ok = Module32FirstW(snap, &me);
    while (ok) {
        if (wcsicmp_manual(me.szModule, L"hook.dll") != 0)   /* skip self */
            patch_module(&me, animAddr);
        ok = Module32NextW(snap, &me);
    }
    CloseHandle(snap);

    /* result log: ATTACH patches=<n> modules=<n> */
    wr("ATTACH patches="); wri(g_patchCount);
    wr(" modules="); wri(g_modulesScanned);
    wr("\n");
    log_flush();
    return 0;
}

/* ========== DLL entry ========== */
BOOL WINAPI DllMain(HMODULE hModule, DWORD reason, LPVOID reserved)
{
    (void)hModule; (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        log_open();
        HANDLE t = CreateThread(NULL, 0, hook_worker, NULL, 0, NULL);
        if (t != NULL) CloseHandle(t);
    }
    else if (reason == DLL_PROCESS_DETACH) {
        restore_all();
        wr("DETACH patches_restored="); wri(g_patchCount); wr("\n"); log_flush();
        g_patchCount = 0;
        log_close();
    }
    return TRUE;
}