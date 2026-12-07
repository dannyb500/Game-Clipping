#include "Overlay.h"
#include <windows.h>
#include <shellscalingapi.h>
#include <thread>
#include <mutex>
#include <string>
#include <algorithm>

#pragma comment(lib, "shcore.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "user32.lib")

namespace
{
    const UINT    WM_SHOWOVERLAY = WM_APP + 1;
    const UINT_PTR ANIM_TIMER = 1;
    const int     FADE_IN_MS = 150, FADE_OUT_MS = 250;
    const BYTE    MAX_ALPHA = 245;

    HWND         g_wnd = nullptr;
    HANDLE       g_ready = nullptr;
    std::mutex   g_lock;
    std::wstring g_title, g_subtitle;
    int          g_holdMs = 2500;
    bool         g_success = true;
    float        g_scale = 1.0f;
    ULONGLONG    g_shownAt = 0;

    int S(float v) { return (int)(v * g_scale + 0.5f); }   // design pixels -> screen pixels (DPI)

    void Paint(HWND hwnd)
    {
        PAINTSTRUCT ps;
        HDC dc = BeginPaint(hwnd, &ps);
        RECT rc;
        GetClientRect(hwnd, &rc);
        int w = rc.right, h = rc.bottom;

        // Draw off-screen first, then copy, so it never flickers
        HDC mem = CreateCompatibleDC(dc);
        HBITMAP bmp = CreateCompatibleBitmap(dc, w, h);
        HGDIOBJ oldBmp = SelectObject(mem, bmp);

        // Card: dark background, subtle border
        HBRUSH bg = CreateSolidBrush(RGB(32, 32, 32));
        FillRect(mem, &rc, bg);
        DeleteObject(bg);
        HPEN border = CreatePen(PS_SOLID, 1, RGB(74, 74, 74));
        HGDIOBJ oldPen = SelectObject(mem, border);
        HGDIOBJ oldBrush = SelectObject(mem, GetStockObject(NULL_BRUSH));
        RoundRect(mem, 0, 0, w, h, S(16), S(16));

        // Round badge: accent blue with a tick, or orange with "!" if saving failed
        int d = S(34), cx = S(13), cy = (h - d) / 2;
        COLORREF badge = g_success ? RGB(96, 205, 255) : RGB(255, 170, 68);
        HBRUSH badgeBrush = CreateSolidBrush(badge);
        SelectObject(mem, badgeBrush);
        SelectObject(mem, GetStockObject(NULL_PEN));
        Ellipse(mem, cx, cy, cx + d, cy + d);

        LOGBRUSH lb = { BS_SOLID, RGB(0, 41, 61), 0 };
        HPEN mark = ExtCreatePen(PS_GEOMETRIC | PS_SOLID | PS_ENDCAP_ROUND | PS_JOIN_ROUND, (std::max)(2, S(2.6f)), &lb, 0, nullptr);
        SelectObject(mem, mark);
        if (g_success)
        {
            POINT tick[3] = { { cx + d * 28 / 100, cy + d * 52 / 100 },
                              { cx + d * 44 / 100, cy + d * 68 / 100 },
                              { cx + d * 74 / 100, cy + d * 36 / 100 } };
            Polyline(mem, tick, 3);
        }
        else
        {
            MoveToEx(mem, cx + d / 2, cy + d * 28 / 100, nullptr); LineTo(mem, cx + d / 2, cy + d * 56 / 100);
            MoveToEx(mem, cx + d / 2, cy + d * 72 / 100, nullptr); LineTo(mem, cx + d / 2, cy + d * 73 / 100);
        }

        // Text
        std::wstring title, subtitle;
        {
            std::lock_guard<std::mutex> g(g_lock);
            title = g_title;
            subtitle = g_subtitle;
        }
        SetBkMode(mem, TRANSPARENT);
        HFONT titleFont = CreateFontW(-S(15), 0, 0, 0, FW_SEMIBOLD, 0, 0, 0, DEFAULT_CHARSET, 0, 0, CLEARTYPE_QUALITY, 0, L"Segoe UI");
        HFONT subFont   = CreateFontW(-S(12.5f), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET, 0, 0, CLEARTYPE_QUALITY, 0, L"Segoe UI");
        int tx = cx + d + S(12);
        RECT tr = { tx, h / 2 - S(20), w - S(14), h / 2 };
        RECT sr = { tx, h / 2 + S(1),  w - S(14), h / 2 + S(20) };

        HGDIOBJ oldFont = SelectObject(mem, titleFont);
        SetTextColor(mem, RGB(255, 255, 255));
        DrawTextW(mem, title.c_str(), -1, &tr, DT_SINGLELINE | DT_BOTTOM | DT_END_ELLIPSIS | DT_NOPREFIX);
        SelectObject(mem, subFont);
        SetTextColor(mem, RGB(200, 200, 200));
        DrawTextW(mem, subtitle.c_str(), -1, &sr, DT_SINGLELINE | DT_TOP | DT_END_ELLIPSIS | DT_NOPREFIX);

        BitBlt(dc, 0, 0, w, h, mem, 0, 0, SRCCOPY);

        SelectObject(mem, oldFont);
        SelectObject(mem, oldPen);
        SelectObject(mem, oldBrush);
        SelectObject(mem, oldBmp);
        DeleteObject(titleFont); DeleteObject(subFont);
        DeleteObject(border); DeleteObject(badgeBrush); DeleteObject(mark);
        DeleteObject(bmp);
        DeleteDC(mem);
        EndPaint(hwnd, &ps);
    }

    void ShowNow(HWND hwnd)
    {
        // Put it on the monitor the game (the active window) is on
        HWND fg = GetForegroundWindow();
        HMONITOR mon = MonitorFromWindow(fg ? fg : hwnd, MONITOR_DEFAULTTOPRIMARY);
        MONITORINFO mi = { sizeof(mi) };
        GetMonitorInfoW(mon, &mi);
        UINT dpiX = 96, dpiY = 96;
        GetDpiForMonitor(mon, MDT_EFFECTIVE_DPI, &dpiX, &dpiY);
        g_scale = dpiX / 96.0f;

        int w = S(320), h = S(60);
        int x = mi.rcMonitor.right - w - S(24);
        int y = mi.rcMonitor.top + S(24);

        SetWindowRgn(hwnd, CreateRoundRectRgn(0, 0, w + 1, h + 1, S(16), S(16)), FALSE);
        SetLayeredWindowAttributes(hwnd, 0, 0, LWA_ALPHA);
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        InvalidateRect(hwnd, nullptr, FALSE);

        g_shownAt = GetTickCount64();
        SetTimer(hwnd, ANIM_TIMER, 16, nullptr);
    }

    // Fade in, hold, fade out
    void Animate(HWND hwnd)
    {
        int t = (int)(GetTickCount64() - g_shownAt);
        int alpha;
        if (t < FADE_IN_MS)                          alpha = MAX_ALPHA * t / FADE_IN_MS;
        else if (t < FADE_IN_MS + g_holdMs)          alpha = MAX_ALPHA;
        else if (t < FADE_IN_MS + g_holdMs + FADE_OUT_MS)
            alpha = MAX_ALPHA * (FADE_IN_MS + g_holdMs + FADE_OUT_MS - t) / FADE_OUT_MS;
        else
        {
            KillTimer(hwnd, ANIM_TIMER);
            ShowWindow(hwnd, SW_HIDE);
            return;
        }
        SetLayeredWindowAttributes(hwnd, 0, (BYTE)alpha, LWA_ALPHA);
        // Stay above the game even if it re-asserts itself as topmost
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp)
    {
        switch (msg)
        {
        case WM_SHOWOVERLAY: ShowNow(hwnd); return 0;
        case WM_TIMER:       if (wp == ANIM_TIMER) Animate(hwnd); return 0;
        case WM_PAINT:       Paint(hwnd); return 0;
        case WM_NCHITTEST:   return HTTRANSPARENT;          // clicks pass through
        case WM_MOUSEACTIVATE: return MA_NOACTIVATE;        // never steal focus
        }
        return DefWindowProcW(hwnd, msg, wp, lp);
    }

    void OverlayThread()
    {
        WNDCLASSW wc = {};
        wc.lpfnWndProc = WndProc;
        wc.hInstance = GetModuleHandleW(nullptr);
        wc.lpszClassName = L"GameClippingOverlay";
        wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
        RegisterClassW(&wc);

        g_wnd = CreateWindowExW(
            WS_EX_TOPMOST | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
            wc.lpszClassName, L"Game Clipping", WS_POPUP,
            0, 0, 10, 10, nullptr, nullptr, wc.hInstance, nullptr);
        SetEvent(g_ready);

        MSG m;
        while (GetMessageW(&m, nullptr, 0, 0) > 0)
        {
            TranslateMessage(&m);
            DispatchMessageW(&m);
        }
    }
}

void Overlay_Show(const wchar_t* title, const wchar_t* subtitle, int holdMs, bool success)
{
    if (!g_wnd)
    {
        // First use: start the overlay's own thread (it lives as long as the app)
        g_ready = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        std::thread(OverlayThread).detach();
        WaitForSingleObject(g_ready, 2000);
        CloseHandle(g_ready);
        if (!g_wnd) return;
    }
    {
        std::lock_guard<std::mutex> g(g_lock);
        g_title = title ? title : L"";
        g_subtitle = subtitle ? subtitle : L"";
        g_holdMs = holdMs > 0 ? holdMs : 2500;
        g_success = success;
    }
    PostMessageW(g_wnd, WM_SHOWOVERLAY, 0, 0);
}
