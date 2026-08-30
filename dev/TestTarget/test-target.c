// test-target.c - dev test target for kill-ani hook (x64, no CRT, no Windows SDK)
//
// Creates a window and calls user32!AnimateWindow every 1.5 seconds through a REAL
// IAT import (linked against user32-min.lib), so the kill-ani IAT hook can intercept
// it. Auto-exits after ~7 seconds. Writes nothing itself; the hook DLL logs to
// %TEMP%\kill-ani-hook-<pid>.log for verification.
//
// Build: build-test-target.ps1
// NOTE: keep this file ASCII-only.

typedef unsigned char       BYTE;
typedef unsigned short      WORD;
typedef unsigned long       DWORD;
typedef long                LONG;
typedef unsigned int        UINT;
typedef int                 BOOL;
typedef void*               HANDLE;
typedef void*               HWND;
typedef void*               HINSTANCE;
typedef __int64             WPARAM;
typedef __int64             LPARAM;
typedef long                LRESULT;
typedef unsigned __int64    UINT_PTR;
typedef const unsigned short* LPCWSTR;

#define WINAPI __stdcall
#define CALLBACK __stdcall

#define TRUE   1
#define FALSE  0
#define NULL   ((void*)0)

/* window styles / flags */
#define WS_OVERLAPPEDWINDOW 0x00CF0000
#define WS_VISIBLE          0x10000000
#define CW_USEDEFAULT       0x80000000
#define SW_SHOW             1
#define AW_BLEND            0x00080000

#define WM_QUIT 0x0012

typedef struct _POINT { LONG x; LONG y; } POINT_;
typedef struct _MSG {
    HWND   hwnd;
    UINT   message;
    WPARAM wParam;
    LPARAM lParam;
    DWORD  time;
    POINT_ pt;
} MSG_;

_Static_assert(sizeof(MSG_) == 48, "MSG size");

/* user32 imports (via user32-min.lib) */
__declspec(dllimport) HWND   WINAPI CreateWindowExW(DWORD dwExStyle, LPCWSTR lpClassName, LPCWSTR lpWindowName, DWORD dwStyle, int x, int y, int nWidth, int nHeight, HWND hWndParent, void* hMenu, HINSTANCE hInstance, void* lpParam);
__declspec(dllimport) BOOL   WINAPI ShowWindow(HWND hWnd, int nCmdShow);
__declspec(dllimport) BOOL   WINAPI UpdateWindow(HWND hWnd);
__declspec(dllimport) BOOL   WINAPI GetMessageW(MSG_* lpMsg, HWND hWnd, UINT wMsgFilterMin, UINT wMsgFilterMax);
__declspec(dllimport) BOOL   WINAPI TranslateMessage(const MSG_* lpMsg);
__declspec(dllimport) LRESULT WINAPI DispatchMessageW(const MSG_* lpMsg);
__declspec(dllimport) void   WINAPI PostQuitMessage(int nExitCode);
__declspec(dllimport) UINT_PTR WINAPI SetTimer(HWND hWnd, UINT_PTR nIDEvent, UINT uElapse, void* lpTimerFunc);
__declspec(dllimport) BOOL   WINAPI KillTimer(HWND hWnd, UINT_PTR uIDEvent);
__declspec(dllimport) BOOL   WINAPI AnimateWindow(HWND hWnd, DWORD dwTime, DWORD dwFlags);
__declspec(dllimport) BOOL   WINAPI SystemParametersInfoW(UINT uiAction, UINT uiParam, void* pvParam, UINT fWinIni);

/* kernel32 imports (via kernel32-min.lib) */
__declspec(dllimport) HINSTANCE WINAPI GetModuleHandleW(LPCWSTR lpModuleName);

/* animation query constants (mirror winuser.h) */
#define SPI_GETANIMATION              0x0048
#define SPI_GETCLIENTAREAANIMATION    0x1042

static HWND g_hwnd;

static void CALLBACK AnimTimer(HWND hwnd, UINT uMsg, UINT_PTR idEvent, DWORD dwTime)
{
    BOOL animEnabled = TRUE;
    (void)hwnd; (void)uMsg; (void)idEvent; (void)dwTime;
    AnimateWindow(g_hwnd, 300, AW_BLEND);   /* IAT call - what the hook intercepts */
    /* SPI animation queries - what the SPI hook intercepts */
    SystemParametersInfoW(SPI_GETCLIENTAREAANIMATION, 0, &animEnabled, 0);
    SystemParametersInfoW(SPI_GETANIMATION, 0, &animEnabled, 0);
}

static void CALLBACK QuitTimer(HWND hwnd, UINT uMsg, UINT_PTR idEvent, DWORD dwTime)
{
    (void)hwnd; (void)uMsg; (void)idEvent; (void)dwTime;
    PostQuitMessage(0);
}

int WINAPI WinMain(HINSTANCE hInstance, HINSTANCE hPrevInstance, char* lpCmdLine, int nCmdShow)
{
    (void)hPrevInstance; (void)lpCmdLine; (void)nCmdShow;

    g_hwnd = CreateWindowExW(0, L"STATIC", L"kill-ani TestTarget",
                             WS_OVERLAPPEDWINDOW | WS_VISIBLE,
                             CW_USEDEFAULT, CW_USEDEFAULT, 360, 200,
                             NULL, NULL, hInstance, NULL);
    if (g_hwnd == NULL) return 2;
    ShowWindow(g_hwnd, SW_SHOW);
    UpdateWindow(g_hwnd);

    SetTimer(NULL, 0, 1500, &AnimTimer);   /* animate every 1.5 s */
    SetTimer(NULL, 0, 12000, &QuitTimer);  /* auto exit after 12 s  */

    MSG_ msg;
    while (GetMessageW(&msg, NULL, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }
    return 0;
}