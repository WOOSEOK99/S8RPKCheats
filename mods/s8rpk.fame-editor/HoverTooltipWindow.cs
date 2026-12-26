using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace S8FameEditor;

// Lightweight non-activating, click-through Win32 tooltip window on a background STA thread.
// Matches the dark bronze theme of FameEditDialog / OfficerEditDialogs and never touches game input focus.
internal sealed unsafe class HoverTooltipWindow : IDisposable
{
    private const string WindowClassName = "S8OfficerHoverTooltipClass";

    private const uint WsPopup = 0x80000000;
    private const uint WsBorder = 0x00800000;
    private const uint WsExTopMost = 0x00000008;
    private const uint WsExTransparent = 0x00000020;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExNoActivate = 0x08000000;

    private const uint WmDestroy = 0x0002;
    private const uint WmPaint = 0x000F;
    private const uint WmClose = 0x0010;
    private const uint WmEraseBkgnd = 0x0014;
    private const uint WmNcHitTest = 0x0084;
    private const uint WmAppShow = 0x8001; // WM_APP + 1
    private const uint WmAppHide = 0x8002; // WM_APP + 2

    private const nint HtTransparent = -1;
    private const int SwHide = 0;
    private const int SwShowNoActivate = 4;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoZOrder = 0x0004;
    private const int TransparentBk = 1;
    private const int FwSemiBold = 600;
    private const uint MonitorDefaultToNearest = 2;

    private const uint DtCenter = 0x0001;
    private const uint DtVCenter = 0x0004;
    private const uint DtSingleLine = 0x0020;
    private const uint DtNoPrefix = 0x0800;
    private const uint DtCalcRect = 0x0400;

    private const int ColorBgRef = 0x00181B1E;    // #1E1B18 (BGR)
    private const int ColorGoldRef = 0x006CB4D6;  // #D6B46C (BGR)

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassExW
    {
        public uint CbSize;
        public uint Style;
        public delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint> LpfnWndProc;
        public int CbClsExtra;
        public int CbWndExtra;
        public nint HInstance;
        public nint HIcon;
        public nint HCursor;
        public nint HbrBackground;
        public nint LpszMenuName;
        public nint LpszClassName;
        public nint HIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int PtX;
        public int PtY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint CbSize;
        public Rect RcMonitor;
        public Rect RcWork;
        public uint DwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public nint Hdc;
        public int FErase;
        public Rect RcPaint;
        public int FRestore;
        public int FIncUpdate;
        public fixed byte RgbReserved[32];
    }

    private static readonly object Sync = new();
    private static HoverTooltipWindow? s_instance;
    private static bool s_classRegistered;

    private readonly Action<string> log;
    private Thread? thread;
    private nint hwnd;
    private nint bgBrush;
    private nint font;
    private uint currentDpi = 96;

    private bool disposed;
    private bool pendingVisible;
    private string pendingText = "";
    private nint pendingOwnerHwnd;

    private bool shown;
    private string shownText = "";

    public HoverTooltipWindow(Action<string> log)
    {
        this.log = log;
    }

    public void Show(string text, nint ownerHwnd)
    {
        if (string.IsNullOrEmpty(text))
        {
            Hide();
            return;
        }

        nint targetHwnd;
        lock (Sync)
        {
            if (disposed)
                return;

            if (pendingVisible && string.Equals(pendingText, text, StringComparison.Ordinal))
                return;

            pendingVisible = true;
            pendingText = text;
            pendingOwnerHwnd = ownerHwnd;
            EnsureThreadStartedLocked();
            targetHwnd = hwnd;
        }

        if (targetHwnd != 0)
            PostMessageW(targetHwnd, WmAppShow, 0, 0);
    }

    public void Hide()
    {
        nint targetHwnd;
        lock (Sync)
        {
            if (!pendingVisible && !shown)
                return;

            pendingVisible = false;
            pendingText = "";
            targetHwnd = hwnd;
        }

        if (targetHwnd != 0)
            PostMessageW(targetHwnd, WmAppHide, 0, 0);
    }

    public void Dispose()
    {
        nint targetHwnd;
        lock (Sync)
        {
            disposed = true;
            pendingVisible = false;
            pendingText = "";
            targetHwnd = hwnd;
        }

        if (targetHwnd != 0)
            PostMessageW(targetHwnd, WmClose, 0, 0);
    }

    private void EnsureThreadStartedLocked()
    {
        if (thread != null)
            return;

        s_instance = this;
        thread = new Thread(RunThread)
        {
            IsBackground = true,
            Name = "S8OfficerHoverTooltip",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private void RunThread()
    {
        try
        {
            nint hInstance = GetModuleHandleW(null);
            if (!EnsureClassRegistered(hInstance))
            {
                log("툴팁 윈도우 클래스 등록 실패");
                return;
            }

            bgBrush = CreateSolidBrush(ColorBgRef);
            font = CreateFontW(-13, 0, 0, 0, FwSemiBold, 0, 0, 0, 1, 0, 0, 0, 0, "Malgun Gothic");

            nint created = CreateWindowExW(
                WsExTopMost | WsExToolWindow | WsExNoActivate | WsExTransparent,
                WindowClassName,
                "",
                WsPopup | WsBorder,
                0, 0, 10, 10,
                0, 0, hInstance, 0);

            if (created == 0)
            {
                log($"툴팁 윈도우 생성 실패 (err={Marshal.GetLastWin32Error()})");
                return;
            }

            bool showNow;
            lock (Sync)
            {
                hwnd = created;
                showNow = !disposed && pendingVisible;
            }

            if (showNow)
                PostMessageW(created, WmAppShow, 0, 0);

            while (GetMessageW(out Msg msg, 0, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch (Exception e)
        {
            log($"툴팁 스레드 오류: {e.Message}");
        }
        finally
        {
            if (font != 0) { DeleteObject(font); font = 0; }
            if (bgBrush != 0) { DeleteObject(bgBrush); bgBrush = 0; }

            lock (Sync)
            {
                hwnd = 0;
                shown = false;
                shownText = "";
                thread = null;
                if (s_instance == this)
                    s_instance = null;
            }
        }
    }

    private static bool EnsureClassRegistered(nint hInstance)
    {
        if (s_classRegistered)
            return true;

        nint classNamePtr = Marshal.StringToHGlobalUni(WindowClassName);
        try
        {
            WndClassExW wc = new()
            {
                CbSize = (uint)Marshal.SizeOf<WndClassExW>(),
                Style = 0,
                LpfnWndProc = &WndProc,
                HInstance = hInstance,
                HCursor = 0,
                HbrBackground = 0,
                LpszClassName = classNamePtr,
            };

            ushort atom = RegisterClassExW(ref wc);
            if (atom != 0 || Marshal.GetLastWin32Error() == 1410)
            {
                s_classRegistered = true;
                return true;
            }
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(classNamePtr);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        HoverTooltipWindow? self;
        lock (Sync)
            self = s_instance;

        try
        {
            switch (msg)
            {
                case WmNcHitTest:
                    return HtTransparent;

                case WmAppShow:
                    self?.ApplyShowOnUiThread(hwnd);
                    return 0;

                case WmAppHide:
                    self?.ApplyHideOnUiThread(hwnd);
                    return 0;

                case WmEraseBkgnd:
                    if (self != null && self.bgBrush != 0 && GetClientRect(hwnd, out Rect cr))
                    {
                        FillRect((nint)wParam, ref cr, self.bgBrush);
                        return 1;
                    }
                    break;

                case WmPaint:
                    if (self != null)
                    {
                        self.PaintOnUiThread(hwnd);
                        return 0;
                    }
                    break;

                case WmClose:
                    DestroyWindow(hwnd);
                    return 0;

                case WmDestroy:
                    PostQuitMessage(0);
                    return 0;
            }
        }
        catch
        {
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ApplyShowOnUiThread(nint targetHwnd)
    {
        bool visible;
        string text;
        nint ownerHwnd;
        lock (Sync)
        {
            visible = !disposed && pendingVisible;
            text = pendingText;
            ownerHwnd = pendingOwnerHwnd;
        }

        if (!visible || string.IsNullOrEmpty(text))
        {
            ApplyHideOnUiThread(targetHwnd);
            return;
        }

        uint dpi = GetSafeDpi(ownerHwnd);
        if (dpi != currentDpi)
        {
            currentDpi = dpi;
            int fontH = -(int)Math.Round(13 * dpi / 96.0);
            nint newFont = CreateFontW(fontH, 0, 0, 0, FwSemiBold, 0, 0, 0, 1, 0, 0, 0, 0, "Malgun Gothic");
            if (newFont != 0)
            {
                if (font != 0) DeleteObject(font);
                font = newFont;
            }
        }

        int S(int v) => (int)Math.Round(v * dpi / 96.0);

        nint hdc = GetDC(targetHwnd);
        int textW = S(160);
        int textH = S(18);
        if (hdc != 0)
        {
            nint oldFont = font != 0 ? SelectObject(hdc, font) : 0;
            Rect measure = new() { Left = 0, Top = 0, Right = 0, Bottom = 0 };
            DrawTextW(hdc, text, text.Length, ref measure, DtSingleLine | DtNoPrefix | DtCalcRect);
            textW = Math.Max(S(60), measure.Right - measure.Left);
            textH = Math.Max(S(16), measure.Bottom - measure.Top);
            if (oldFont != 0) SelectObject(hdc, oldFont);
            ReleaseDC(targetHwnd, hdc);
        }

        int winW = textW + S(20);
        int winH = textH + S(12);

        int x = 100;
        int y = 100;
        if (GetCursorPos(out Point cursor))
        {
            x = cursor.X + S(14);
            y = cursor.Y - winH - S(10);
        }

        nint monitor = MonitorFromWindow(ownerHwnd != 0 ? ownerHwnd : targetHwnd, MonitorDefaultToNearest);
        if (monitor != 0)
        {
            MonitorInfo mi = new() { CbSize = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfoW(monitor, ref mi))
            {
                x = Math.Clamp(x, mi.RcWork.Left + 4, Math.Max(mi.RcWork.Left + 4, mi.RcWork.Right - winW - 4));
                y = Math.Clamp(y, mi.RcWork.Top + 4, Math.Max(mi.RcWork.Top + 4, mi.RcWork.Bottom - winH - 4));
            }
        }

        shown = true;
        shownText = text;
        SetWindowPos(targetHwnd, 0, x, y, winW, winH, SwpNoActivate | SwpNoZOrder);
        ShowWindow(targetHwnd, SwShowNoActivate);
        InvalidateRect(targetHwnd, 0, 1);
    }

    private void ApplyHideOnUiThread(nint targetHwnd)
    {
        shown = false;
        shownText = "";
        ShowWindow(targetHwnd, SwHide);
    }

    private void PaintOnUiThread(nint targetHwnd)
    {
        nint hdc = BeginPaint(targetHwnd, out PaintStruct ps);
        if (hdc == 0)
            return;

        try
        {
            if (GetClientRect(targetHwnd, out Rect cr))
            {
                if (bgBrush != 0)
                    FillRect(hdc, ref cr, bgBrush);

                if (!string.IsNullOrEmpty(shownText))
                {
                    SetBkMode(hdc, TransparentBk);
                    SetTextColor(hdc, ColorGoldRef);
                    nint oldFont = font != 0 ? SelectObject(hdc, font) : 0;
                    DrawTextW(hdc, shownText, shownText.Length, ref cr, DtSingleLine | DtCenter | DtVCenter | DtNoPrefix);
                    if (oldFont != 0) SelectObject(hdc, oldFont);
                }
            }
        }
        finally
        {
            EndPaint(targetHwnd, ref ps);
        }
    }

    private static uint GetSafeDpi(nint hwnd)
    {
        try
        {
            if (hwnd != 0)
            {
                uint d = GetDpiForWindow(hwnd);
                if (d >= 72)
                    return d;
            }
        }
        catch
        {
        }
        return 96;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassExW lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [DllImport("user32.dll")]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(ref Msg lpMsg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point lpPoint);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("user32.dll")]
    private static extern nint BeginPaint(nint hWnd, out PaintStruct lpPaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndPaint(nint hWnd, ref PaintStruct lpPaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(nint hWnd, nint lpRect, int bErase);

    [DllImport("user32.dll")]
    private static extern int FillRect(nint hDC, ref Rect lprc, nint hbr);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawTextW(nint hDC, string lpchText, int nCount, ref Rect lpRect, uint uFormat);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint hMonitor, ref MonitorInfo lpmi);

    [DllImport("gdi32.dll")]
    private static extern nint CreateSolidBrush(int colorRef);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateFontW(
        int cHeight,
        int cWidth,
        int cEscapement,
        int cOrientation,
        int cWeight,
        uint bItalic,
        uint bUnderline,
        uint bStrikeOut,
        uint iCharSet,
        uint iOutPrecision,
        uint iClipPrecision,
        uint iQuality,
        uint iPitchAndFamily,
        string pszFaceName);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint ho);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(nint hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern int SetTextColor(nint hdc, int colorRef);
}
