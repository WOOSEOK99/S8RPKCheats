using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace S8FameEditor;

internal sealed record FameEditRequest(
    nint FameLayout,
    nint Dialog,
    nint Person,
    ushort OfficerId,
    string OfficerName,
    ushort Martial,
    ushort Civil,
    ushort Infamy,
    nint OwnerHwnd);

internal sealed record FameEditResult(
    FameEditRequest Request,
    ushort Martial,
    ushort Civil,
    ushort Infamy);

// Lightweight Win32 owned popup dialog running on its own STA thread.
// Zero full-screen dimming/blur and never disables the game window.
internal sealed unsafe class FameEditDialog
{
    private const string WindowClassName = "S8FameEditorPopupClass";

    private const uint WsChild = 0x40000000;
    private const uint WsVisible = 0x10000000;
    private const uint WsTabStop = 0x00010000;
    private const uint WsBorder = 0x00800000;
    private const uint WsSysMenu = 0x00080000;
    private const uint WsCaption = 0x00C00000;
    private const uint WsPopup = 0x80000000;
    private const uint WsExDlgModalFrame = 0x00000001;

    private const uint EsRight = 0x0002;
    private const uint EsNumber = 0x2000;
    private const uint BsPushButton = 0x0000;
    private const uint BsDefPushButton = 0x0001;
    private const uint SsLeft = 0x0000;
    private const uint SsCenterImage = 0x0200;

    private const uint WmClose = 0x0010;
    private const uint WmDestroy = 0x0002;
    private const uint WmEraseBkgnd = 0x0014;
    private const uint WmCommand = 0x0111;
    private const uint WmSetFont = 0x0030;
    private const uint WmCtlColorEdit = 0x0133;
    private const uint WmCtlColorDlg = 0x0136;
    private const uint WmCtlColorStatic = 0x0138;
    private const uint EmSetLimitText = 0x00C5;
    private const uint EmSetSel = 0x00B1;

    private const int IdOk = 1;
    private const int IdCancel = 2;
    private const int IdEditMartial = 101;
    private const int IdEditCivil = 102;
    private const int IdEditInfamy = 103;
    private const int IdResetMartial = 201;
    private const int IdResetCivil = 202;
    private const int IdResetInfamy = 203;

    private const int ColorBgRef = 0x00181B1E;       // #1E1B18 (BGR)
    private const int ColorEditBgRef = 0x0021262B;   // #2B2621 (BGR)
    private const int ColorTextRef = 0x00D5E8F2;     // #F2E8D5 (BGR)
    private const int ColorGoldRef = 0x006CB4D6;     // #D6B46C (BGR)
    private const int ColorSubTextRef = 0x00A8B8C8;  // #C8B8A8 (BGR)

    private const int TransparentBk = 1;
    private const int SwShow = 5;
    private const int FwNormal = 400;
    private const int FwSemiBold = 600;
    private const uint MonitorDefaultToNearest = 2;

    private const int BaseWidth = 420;
    private const int BaseHeight = 252;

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

    private sealed class ActiveDialogState
    {
        public required FameEditRequest Request { get; init; }
        public required Action<FameEditResult> OnApply { get; init; }
        public nint Hwnd;
        public nint EditMartial;
        public nint EditCivil;
        public nint EditInfamy;
        public nint LabelMartial;
        public nint LabelCivil;
        public nint LabelInfamy;
        public nint BgBrush;
        public nint EditBrush;
        public nint FontNormal;
        public nint FontBold;
        public bool ClassRegistered;
    }

    private static readonly object Sync = new();
    private static ActiveDialogState? s_active;
    private static bool s_classRegistered;

    private readonly Action<string> log;

    public bool IsOpen
    {
        get
        {
            lock (Sync)
                return s_active != null;
        }
    }

    public FameEditDialog(Action<string> log)
    {
        this.log = log;
    }

    public bool Open(FameEditRequest request, Action<FameEditResult> onApply)
    {
        lock (Sync)
        {
            if (s_active != null)
            {
                nint existing = s_active.Hwnd;
                if (existing != 0)
                    SetForegroundWindow(existing);
                return false;
            }

            s_active = new ActiveDialogState
            {
                Request = request,
                OnApply = onApply,
            };
        }

        var thread = new Thread(() => RunDialogThread(request, onApply))
        {
            IsBackground = true,
            Name = "S8FameEditorPopup",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return true;
    }

    public void CloseIfOpen()
    {
        nint hwnd = 0;
        lock (Sync)
        {
            if (s_active != null)
                hwnd = s_active.Hwnd;
        }

        if (hwnd != 0)
            PostMessageW(hwnd, WmClose, 0, 0);
    }

    private void RunDialogThread(FameEditRequest request, Action<FameEditResult> onApply)
    {
        ActiveDialogState? state;
        lock (Sync)
            state = s_active;

        if (state == null)
            return;

        try
        {
            nint hInstance = GetModuleHandleW(null);
            if (!EnsureClassRegistered(hInstance))
            {
                log("명성 편집 팝업 클래스 등록 실패");
                return;
            }

            state.ClassRegistered = true;
            state.BgBrush = CreateSolidBrush(ColorBgRef);
            state.EditBrush = CreateSolidBrush(ColorEditBgRef);

            uint dpi = GetSafeDpi(request.OwnerHwnd);
            int S(int v) => (int)Math.Round(v * dpi / 96.0);

            state.FontNormal = CreateFontW(-S(14), 0, 0, 0, FwNormal, 0, 0, 0, 1, 0, 0, 0, 0, "Malgun Gothic");
            state.FontBold = CreateFontW(-S(14), 0, 0, 0, FwSemiBold, 0, 0, 0, 1, 0, 0, 0, 0, "Malgun Gothic");

            int winW = S(BaseWidth);
            int winH = S(BaseHeight);
            var (posX, posY) = ComputeInitialPosition(request.OwnerHwnd, winW, winH);

            string title = string.IsNullOrWhiteSpace(request.OfficerName)
                ? $"명성 편집 — 무장 #{request.OfficerId}"
                : $"명성 편집 — {request.OfficerName}";

            nint hwnd = CreateWindowExW(
                WsExDlgModalFrame,
                WindowClassName,
                title,
                WsPopup | WsCaption | WsSysMenu | WsVisible,
                posX,
                posY,
                winW,
                winH,
                request.OwnerHwnd,
                0,
                hInstance,
                0);

            if (hwnd == 0)
            {
                log($"명성 편집 팝업 생성 실패 (err={Marshal.GetLastWin32Error()})");
                return;
            }

            state.Hwnd = hwnd;
            BuildControls(state, hwnd, hInstance, dpi);

            ShowWindow(hwnd, SwShow);
            UpdateWindow(hwnd);
            SetForegroundWindow(hwnd);
            SetFocus(state.EditMartial);
            SendMessageW(state.EditMartial, EmSetSel, 0, -1);

            while (GetMessageW(out Msg msg, 0, 0, 0) > 0)
            {
                if (IsDialogMessageW(hwnd, ref msg))
                    continue;

                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch (Exception e)
        {
            log($"명성 편집 팝업 스레드 오류: {e.Message}");
        }
        finally
        {
            CleanupGdiAndClearState(state);
            if (request.OwnerHwnd != 0 && IsWindow(request.OwnerHwnd))
                SetForegroundWindow(request.OwnerHwnd);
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
                HCursor = LoadCursorW(0, 32512), // IDC_ARROW
                HbrBackground = 0,
                LpszClassName = classNamePtr,
            };

            ushort atom = RegisterClassExW(ref wc);
            if (atom != 0 || Marshal.GetLastWin32Error() == 1410) // ERROR_CLASS_ALREADY_EXISTS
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

    private static void BuildControls(ActiveDialogState state, nint parent, nint hInstance, uint dpi)
    {
        int S(int v) => (int)Math.Round(v * dpi / 96.0);

        AddRow(state, parent, hInstance, S(24), "무명", state.Request.Martial, IdEditMartial, IdResetMartial,
            out state.LabelMartial, out state.EditMartial, S);
        AddRow(state, parent, hInstance, S(70), "문명", state.Request.Civil, IdEditCivil, IdResetCivil,
            out state.LabelCivil, out state.EditCivil, S);
        AddRow(state, parent, hInstance, S(116), "악명", state.Request.Infamy, IdEditInfamy, IdResetInfamy,
            out state.LabelInfamy, out state.EditInfamy, S);

        nint btnOk = CreateWindowExW(
            0, "BUTTON", "적용",
            WsChild | WsVisible | WsTabStop | BsDefPushButton,
            S(198), S(168), S(90), S(30),
            parent, IdOk, hInstance, 0);
        SendMessageW(btnOk, WmSetFont, (nuint)state.FontBold, 1);

        nint btnCancel = CreateWindowExW(
            0, "BUTTON", "취소",
            WsChild | WsVisible | WsTabStop | BsPushButton,
            S(298), S(168), S(90), S(30),
            parent, IdCancel, hInstance, 0);
        SendMessageW(btnCancel, WmSetFont, (nuint)state.FontNormal, 1);
    }

    private static void AddRow(
        ActiveDialogState state,
        nint parent,
        nint hInstance,
        int y,
        string label,
        ushort currentValue,
        int editId,
        int resetId,
        out nint labelHwnd,
        out nint editHwnd,
        Func<int, int> S)
    {
        labelHwnd = CreateWindowExW(
            0, "STATIC", label,
            WsChild | WsVisible | SsLeft | SsCenterImage,
            S(20), y, S(54), S(28),
            parent, 0, hInstance, 0);
        SendMessageW(labelHwnd, WmSetFont, (nuint)state.FontBold, 1);

        nint currentHwnd = CreateWindowExW(
            0, "STATIC", $"현재: {currentValue}",
            WsChild | WsVisible | SsLeft | SsCenterImage,
            S(76), y, S(108), S(28),
            parent, 0, hInstance, 0);
        SendMessageW(currentHwnd, WmSetFont, (nuint)state.FontNormal, 1);

        editHwnd = CreateWindowExW(
            0, "EDIT", currentValue.ToString(),
            WsChild | WsVisible | WsBorder | WsTabStop | EsNumber | EsRight,
            S(190), y + S(1), S(116), S(26),
            parent, editId, hInstance, 0);
        SendMessageW(editHwnd, WmSetFont, (nuint)state.FontNormal, 1);
        SendMessageW(editHwnd, EmSetLimitText, 5, 0);

        nint btnReset = CreateWindowExW(
            0, "BUTTON", "초기화",
            WsChild | WsVisible | WsTabStop | BsPushButton,
            S(316), y, S(72), S(28),
            parent, resetId, hInstance, 0);
        SendMessageW(btnReset, WmSetFont, (nuint)state.FontNormal, 1);
    }

    private static (int X, int Y) ComputeInitialPosition(nint ownerHwnd, int winW, int winH)
    {
        int x = 200;
        int y = 200;

        if (ownerHwnd != 0 && GetWindowRect(ownerHwnd, out Rect gr))
        {
            int gw = gr.Right - gr.Left;
            int gh = gr.Bottom - gr.Top;
            x = gr.Left + (int)(gw * 0.56);
            y = gr.Top + (int)(gh * 0.36);
        }

        nint monitor = MonitorFromWindow(ownerHwnd, MonitorDefaultToNearest);
        if (monitor != 0)
        {
            MonitorInfo mi = new() { CbSize = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfoW(monitor, ref mi))
            {
                x = Math.Clamp(x, mi.RcWork.Left + 8, Math.Max(mi.RcWork.Left + 8, mi.RcWork.Right - winW - 8));
                y = Math.Clamp(y, mi.RcWork.Top + 8, Math.Max(mi.RcWork.Top + 8, mi.RcWork.Bottom - winH - 8));
            }
        }

        return (x, y);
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

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        ActiveDialogState? state;
        lock (Sync)
            state = s_active;

        try
        {
            switch (msg)
            {
                case WmEraseBkgnd:
                    if (state != null && state.BgBrush != 0 && GetClientRect(hwnd, out Rect cr))
                    {
                        FillRect((nint)wParam, ref cr, state.BgBrush);
                        return 1;
                    }
                    break;

                case WmCtlColorDlg:
                    if (state != null && state.BgBrush != 0)
                        return state.BgBrush;
                    break;

                case WmCtlColorStatic:
                    if (state != null && state.BgBrush != 0)
                    {
                        nint hdc = (nint)wParam;
                        SetBkMode(hdc, TransparentBk);
                        bool isPrimaryLabel = lParam == state.LabelMartial || lParam == state.LabelCivil || lParam == state.LabelInfamy;
                        SetTextColor(hdc, isPrimaryLabel ? ColorGoldRef : ColorSubTextRef);
                        return state.BgBrush;
                    }
                    break;

                case WmCtlColorEdit:
                    if (state != null && state.EditBrush != 0)
                    {
                        nint hdc = (nint)wParam;
                        SetBkColor(hdc, ColorEditBgRef);
                        SetTextColor(hdc, ColorTextRef);
                        return state.EditBrush;
                    }
                    break;

                case WmCommand:
                    if (state != null)
                    {
                        int id = (int)(wParam & 0xFFFF);
                        if (id == IdResetMartial)
                        {
                            SetWindowTextW(state.EditMartial, "0");
                            return 0;
                        }
                        if (id == IdResetCivil)
                        {
                            SetWindowTextW(state.EditCivil, "0");
                            return 0;
                        }
                        if (id == IdResetInfamy)
                        {
                            SetWindowTextW(state.EditInfamy, "0");
                            return 0;
                        }
                        if (id == IdOk)
                        {
                            ushort martial = ReadClampedU16(state.EditMartial, state.Request.Martial);
                            ushort civil = ReadClampedU16(state.EditCivil, state.Request.Civil);
                            ushort infamy = ReadClampedU16(state.EditInfamy, state.Request.Infamy);
                            state.OnApply(new FameEditResult(state.Request, martial, civil, infamy));
                            DestroyWindow(hwnd);
                            return 0;
                        }
                        if (id == IdCancel)
                        {
                            DestroyWindow(hwnd);
                            return 0;
                        }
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

    private static ushort ReadClampedU16(nint editHwnd, ushort fallback)
    {
        if (editHwnd == 0)
            return fallback;

        char* buf = stackalloc char[16];
        int len = GetWindowTextW(editHwnd, buf, 16);
        if (len <= 0)
            return 0;

        string text = new string(buf, 0, len).Trim();
        if (text.Length == 0)
            return 0;

        if (!long.TryParse(text, out long parsed))
            return fallback;

        return (ushort)Math.Clamp(parsed, ushort.MinValue, ushort.MaxValue);
    }

    private static void CleanupGdiAndClearState(ActiveDialogState state)
    {
        if (state.FontNormal != 0)
        {
            DeleteObject(state.FontNormal);
            state.FontNormal = 0;
        }
        if (state.FontBold != 0)
        {
            DeleteObject(state.FontBold);
            state.FontBold = 0;
        }
        if (state.BgBrush != 0)
        {
            DeleteObject(state.BgBrush);
            state.BgBrush = 0;
        }
        if (state.EditBrush != 0)
        {
            DeleteObject(state.EditBrush);
            state.EditBrush = 0;
        }

        lock (Sync)
        {
            if (s_active == state)
                s_active = null;
        }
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
    private static extern bool UpdateWindow(nint hWnd);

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
    private static extern bool IsDialogMessageW(nint hDlg, ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowTextW(nint hWnd, string lpString);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hWnd, char* lpString, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint SetFocus(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    private static extern int FillRect(nint hDC, ref Rect lprc, nint hbr);

    [DllImport("user32.dll")]
    private static extern nint LoadCursorW(nint hInstance, nint lpCursorName);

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
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint ho);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(nint hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern int SetBkColor(nint hdc, int colorRef);

    [DllImport("gdi32.dll")]
    private static extern int SetTextColor(nint hdc, int colorRef);
}
