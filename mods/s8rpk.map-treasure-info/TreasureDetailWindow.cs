using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace S8MapTreasureInfo;

// Lightweight, double-buffered, scrollable Win32 owned popup window on a dedicated STA thread.
// Matches the dark bronze SAN8RPK aesthetic of s8rpk.fame-editor.
// Zero full-screen dimming/blur and never disables the game window.
internal sealed unsafe class TreasureDetailWindow : IDisposable
{
    private const string WindowClassName = "S8MapTreasureDetailWindowClass";

    private const uint WsPopup = 0x80000000;
    private const uint WsCaption = 0x00C00000;
    private const uint WsSysMenu = 0x00080000;
    private const uint WsThickFrame = 0x00040000;
    private const uint WsMinimizeBox = 0x00020000;
    private const uint WsMaximizeBox = 0x00010000;
    private const uint WsVScroll = 0x00200000;
    private const uint WsClipChildren = 0x02000000;
    private const uint WsOverlappedPopup = WsPopup | WsCaption | WsSysMenu | WsThickFrame | WsMinimizeBox | WsMaximizeBox | WsVScroll | WsClipChildren;
    private const uint WsExAppWindow = 0x00040000;

    private const uint WmDestroy = 0x0002;
    private const uint WmSize = 0x0005;
    private const uint WmPaint = 0x000F;
    private const uint WmClose = 0x0010;
    private const uint WmEraseBkgnd = 0x0014;
    private const uint WmGetMinMaxInfo = 0x0024;
    private const uint WmKeyDown = 0x0100;
    private const uint WmVScroll = 0x0115;
    private const uint WmMouseMove = 0x0200;
    private const uint WmLButtonDown = 0x0201;
    private const uint WmMouseWheel = 0x020A;
    private const uint WmMouseLeave = 0x02A3;
    private const uint WmAppShow = 0x8001;
    private const uint WmAppClose = 0x8002;
    private const uint WmAppQuit = 0x8003;

    private const int VkEscape = 0x1B;
    private const int VkTab = 0x09;

    private const int SbVert = 1;
    private const int SbLineUp = 0;
    private const int SbLineDown = 1;
    private const int SbPageUp = 2;
    private const int SbPageDown = 3;
    private const int SbThumbPosition = 4;
    private const int SbThumbTrack = 5;
    private const int SbTop = 6;
    private const int SbBottom = 7;
    private const uint SifRange = 0x0001;
    private const uint SifPage = 0x0002;
    private const uint SifPos = 0x0004;
    private const uint SifTrackPos = 0x0010;
    private const uint SifAll = SifRange | SifPage | SifPos | SifTrackPos;

    private const int SwHide = 0;
    private const int SwShow = 5;
    private const int SwpNoZOrder = 0x0004;
    private const int SwpNoActivate = 0x0010;
    private const int SwpFrameChanged = 0x0020;
    private const int TransparentBk = 1;
    private const int FwNormal = 400;
    private const int FwSemiBold = 600;
    private const int FwBold = 700;
    private const uint MonitorDefaultToNearest = 2;
    private const int DefaultDpi = 96;
    private const uint TmeLeave = 0x00000002;

    private const uint DtLeft = 0x0000;
    private const uint DtCenter = 0x0001;
    private const uint DtRight = 0x0002;
    private const uint DtVCenter = 0x0004;
    private const uint DtWordBreak = 0x0010;
    private const uint DtSingleLine = 0x0020;
    private const uint DtCalcRect = 0x0400;
    private const uint DtNoPrefix = 0x0800;
    private const uint DtEndEllipsis = 0x8000;
    private const uint DtEditControl = 0x2000;

    // Color palette (BGR COLORREF) matching dark bronze theme of s8rpk.fame-editor
    private const int ColBg = 0x00171A1E;          // #1E1A17
    private const int ColHeaderBg = 0x001E2329;    // #29231E
    private const int ColTableHdrBg = 0x00232B34;  // #342B23
    private const int ColRowEven = 0x001B1E23;     // #231E1B
    private const int ColRowOdd = 0x0016191D;      // #1D1916
    private const int ColRowHover = 0x00242D38;    // #382D24
    private const int ColRowSelected = 0x00253447; // #473425
    private const int ColTabActiveBg = 0x00263648; // #483626
    private const int ColTabIdleBg = 0x001C2025;   // #25201C
    private const int ColBtnBg = 0x00222A33;       // #332A22
    private const int ColBtnHoverBg = 0x002D3A47;  // #473A2D
    private const int ColBorder = 0x003B4B5C;      // #5C4B3B
    private const int ColBorderGold = 0x005E99BD;  // #BD995E
    private const int ColGold = 0x006CB4D6;        // #D6B46C
    private const int ColText = 0x00D8E8F2;        // #F2E8D8
    private const int ColSubText = 0x009CB0C2;     // #C2B09C
    private const int ColPrice = 0x007BD4F0;       // #F0D47B
    private const int ColEffect = 0x009AD8A6;      // #A6D89A

    private const int BaseWidth = 980;
    private const int BaseHeight = 620;
    private const int MinWidth = 760;
    private const int MinHeight = 420;

    private readonly record struct RectI(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
    }

    private sealed class RowLayout
    {
        public int Y { get; init; }
        public int Height { get; init; }
        public required string[] Cells { get; init; }
        public required string Explain { get; init; }
    }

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
    private struct PaintStruct
    {
        public nint Hdc;
        public int FErase;
        public Rect RcPaint;
        public int FRestore;
        public int FIncUpdate;
        public fixed byte RgbReserved[32];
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
    private struct ScrollInfo
    {
        public uint CbSize;
        public uint FMask;
        public int NMin;
        public int NMax;
        public uint NPage;
        public int NPos;
        public int NTrackPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point PtReserved;
        public Point PtMaxSize;
        public Point PtMaxPosition;
        public Point PtMinTrackSize;
        public Point PtMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackMouseEventStruct
    {
        public uint CbSize;
        public uint DwFlags;
        public nint HwndTrack;
        public uint DwHoverTime;
    }

    private static readonly object classLock = new();
    private static bool classRegistered;
    private static TreasureDetailWindow? activeInstance;

    private readonly Action<string> log;
    private readonly object stateLock = new();
    private readonly ManualResetEventSlim readyEvent = new(false);

    private Thread? uiThread;
    private nint hwnd;
    private bool disposed;
    private volatile bool isOpen;

    private CityTreasureSnapshot? pendingSnapshot;
    private nint pendingOwnerHwnd;

    // UI-thread state
    private CityTreasureSnapshot? currentSnapshot;
    private nint currentOwnerHwnd;
    private int activeTab; // 0 = market selling, 1 = officer owned
    private int selectedRow = -1;
    private int hoveredRow = -1;
    private int hoveredTab = -1;
    private bool hoveredClose;
    private int scrollY;
    private int totalContentHeight;
    private int dpi = DefaultDpi;
    private bool trackingMouse;

    private List<RowLayout> rowsCache = [];
    private int rowsCacheWidth = -1;
    private int rowsCacheTab = -1;
    private CityTreasureSnapshot? rowsCacheSnapshot;

    private RectI tab0Rect;
    private RectI tab1Rect;
    private RectI closeBtnRect;
    private RectI tableHeaderRect;
    private RectI tableBodyRect;
    private RectI footerRect;

    private nint fontTitle;
    private nint fontHeader;
    private nint fontBody;
    private nint fontSmall;

    public bool IsOpen => isOpen;

    public TreasureDetailWindow(Action<string> log)
    {
        this.log = log;
    }

    public void Show(CityTreasureSnapshot snapshot, nint ownerHwnd)
    {
        if (disposed)
            return;

        EnsureThread();

        lock (stateLock)
        {
            pendingSnapshot = snapshot;
            pendingOwnerHwnd = ownerHwnd;
        }

        if (hwnd != 0)
            PostMessageW(hwnd, WmAppShow, 0, 0);
    }

    public void Close()
    {
        if (hwnd != 0)
            PostMessageW(hwnd, WmAppClose, 0, 0);
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        if (hwnd != 0)
        {
            PostMessageW(hwnd, WmAppQuit, 0, 0);
            try { uiThread?.Join(1000); }
            catch { }
        }

        readyEvent.Dispose();
    }

    private void EnsureThread()
    {
        if (uiThread != null)
            return;

        lock (stateLock)
        {
            if (uiThread != null)
                return;

            uiThread = new Thread(ThreadMain)
            {
                IsBackground = true,
                Name = "S8MapTreasureDetailWindow",
            };
            if (OperatingSystem.IsWindows())
                uiThread.SetApartmentState(ApartmentState.STA);
            uiThread.Start();
        }

        readyEvent.Wait(TimeSpan.FromSeconds(5));
    }

    private void ThreadMain()
    {
        try
        {
            activeInstance = this;
            nint hInstance = GetModuleHandleW(null);
            EnsureClassRegistered(hInstance);

            hwnd = CreateWindowExW(
                WsExAppWindow,
                WindowClassName,
                "도시 명품 정보",
                WsOverlappedPopup,
                0, 0, BaseWidth, BaseHeight,
                0, 0, hInstance, 0);

            if (hwnd == 0)
            {
                log($"명품 상세정보창 생성 실패 (err={Marshal.GetLastWin32Error()})");
                readyEvent.Set();
                return;
            }

            UpdateDpiAndFonts();
            readyEvent.Set();

            while (GetMessageW(out Msg msg, 0, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch (Exception e)
        {
            log($"명품 상세정보창 스레드 오류: {e.Message}");
            readyEvent.Set();
        }
        finally
        {
            ReleaseFonts();
            hwnd = 0;
            isOpen = false;
            if (activeInstance == this)
                activeInstance = null;
        }
    }

    private static void EnsureClassRegistered(nint hInstance)
    {
        lock (classLock)
        {
            if (classRegistered)
                return;

            fixed (char* cls = WindowClassName)
            {
                var wc = new WndClassExW
                {
                    CbSize = (uint)sizeof(WndClassExW),
                    Style = 0x0003, // CS_HREDRAW | CS_VREDRAW
                    LpfnWndProc = &WndProc,
                    HInstance = hInstance,
                    HCursor = LoadCursorW(0, (char*)32512), // IDC_ARROW
                    HbrBackground = 0,
                    LpszClassName = (nint)cls,
                };
                RegisterClassExW(ref wc);
            }

            classRegistered = true;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        var self = activeInstance;
        if (self == null)
            return DefWindowProcW(hWnd, msg, wParam, lParam);

        return self.HandleMessage(hWnd, msg, wParam, lParam);
    }

    private nint HandleMessage(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case WmAppShow:
                HandleShow(hWnd);
                return 0;

            case WmAppClose:
                HideWindow(hWnd);
                return 0;

            case WmAppQuit:
                isOpen = false;
                DestroyWindow(hWnd);
                return 0;

            case WmClose:
                HideWindow(hWnd);
                return 0;

            case WmDestroy:
                PostQuitMessage(0);
                return 0;

            case WmEraseBkgnd:
                return 1;

            case WmGetMinMaxInfo:
                if (lParam != 0)
                {
                    var mmi = (MinMaxInfo*)lParam;
                    mmi->PtMinTrackSize.X = Scale(MinWidth);
                    mmi->PtMinTrackSize.Y = Scale(MinHeight);
                }
                return 0;

            case WmSize:
                RecomputeLayout(hWnd);
                UpdateScrollBar(hWnd);
                InvalidateRect(hWnd, null, false);
                return 0;

            case WmPaint:
                PaintWindow(hWnd);
                return 0;

            case WmVScroll:
                HandleVScroll(hWnd, (int)(wParam & 0xFFFF));
                return 0;

            case WmMouseWheel:
                {
                    int delta = (short)((wParam >> 16) & 0xFFFF);
                    int step = Scale(48);
                    SetScrollPos(hWnd, scrollY - delta * step / 120);
                    return 0;
                }

            case WmKeyDown:
                if (wParam == VkEscape)
                {
                    HideWindow(hWnd);
                    return 0;
                }
                if (wParam == VkTab)
                {
                    SwitchTab(hWnd, activeTab == 0 ? 1 : 0);
                    return 0;
                }
                return 0;

            case WmMouseMove:
                HandleMouseMove(hWnd, (short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF));
                return 0;

            case WmMouseLeave:
                trackingMouse = false;
                if (hoveredTab != -1 || hoveredRow != -1 || hoveredClose)
                {
                    hoveredTab = -1;
                    hoveredRow = -1;
                    hoveredClose = false;
                    InvalidateRect(hWnd, null, false);
                }
                return 0;

            case WmLButtonDown:
                HandleClick(hWnd, (short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF));
                return 0;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void HandleShow(nint hWnd)
    {
        CityTreasureSnapshot? snap;
        nint owner;
        lock (stateLock)
        {
            snap = pendingSnapshot;
            owner = pendingOwnerHwnd;
            pendingSnapshot = null;
        }

        if (snap == null)
            return;

        currentSnapshot = snap;
        currentOwnerHwnd = owner;
        activeTab = 0;
        selectedRow = -1;
        hoveredRow = -1;
        hoveredTab = -1;
        hoveredClose = false;
        scrollY = 0;
        rowsCacheSnapshot = null;

        SetWindowTextW(hWnd, $"{snap.CityName} — 명품 정보");

        bool wasOpen = isOpen;
        isOpen = true;

        UpdateDpiAndFonts();
        if (!wasOpen)
            PositionWindowCentered(hWnd, owner);

        RecomputeLayout(hWnd);
        UpdateScrollBar(hWnd);
        ShowWindow(hWnd, SwShow);
        SetForegroundWindow(hWnd);
        InvalidateRect(hWnd, null, false);
    }

    private void HideWindow(nint hWnd)
    {
        isOpen = false;
        ShowWindow(hWnd, SwHide);
        if (currentOwnerHwnd != 0)
            SetForegroundWindow(currentOwnerHwnd);
    }

    private void SwitchTab(nint hWnd, int tab)
    {
        if (tab == activeTab)
            return;

        activeTab = tab;
        selectedRow = -1;
        hoveredRow = -1;
        scrollY = 0;
        rowsCacheTab = -1;
        RecomputeLayout(hWnd);
        UpdateScrollBar(hWnd);
        InvalidateRect(hWnd, null, false);
    }

    private void HandleMouseMove(nint hWnd, int x, int y)
    {
        if (!trackingMouse)
        {
            var tme = new TrackMouseEventStruct
            {
                CbSize = (uint)sizeof(TrackMouseEventStruct),
                DwFlags = TmeLeave,
                HwndTrack = hWnd,
                DwHoverTime = 0,
            };
            TrackMouseEvent(ref tme);
            trackingMouse = true;
        }

        int newHoverTab = tab0Rect.Contains(x, y) ? 0 : tab1Rect.Contains(x, y) ? 1 : -1;
        bool newHoverClose = closeBtnRect.Contains(x, y);
        int newHoverRow = -1;

        if (tableBodyRect.Contains(x, y))
        {
            int contentY = y - tableBodyRect.Top + scrollY;
            for (int i = 0; i < rowsCache.Count; i++)
            {
                var r = rowsCache[i];
                if (contentY >= r.Y && contentY < r.Y + r.Height)
                {
                    newHoverRow = i;
                    break;
                }
            }
        }

        if (newHoverTab != hoveredTab || newHoverClose != hoveredClose || newHoverRow != hoveredRow)
        {
            hoveredTab = newHoverTab;
            hoveredClose = newHoverClose;
            hoveredRow = newHoverRow;
            InvalidateRect(hWnd, null, false);
        }
    }

    private void HandleClick(nint hWnd, int x, int y)
    {
        if (tab0Rect.Contains(x, y))
        {
            SwitchTab(hWnd, 0);
            return;
        }

        if (tab1Rect.Contains(x, y))
        {
            SwitchTab(hWnd, 1);
            return;
        }

        if (closeBtnRect.Contains(x, y))
        {
            HideWindow(hWnd);
            return;
        }

        if (tableBodyRect.Contains(x, y))
        {
            int contentY = y - tableBodyRect.Top + scrollY;
            int hit = -1;
            for (int i = 0; i < rowsCache.Count; i++)
            {
                var r = rowsCache[i];
                if (contentY >= r.Y && contentY < r.Y + r.Height)
                {
                    hit = i;
                    break;
                }
            }

            if (hit != selectedRow)
            {
                selectedRow = hit;
                InvalidateRect(hWnd, null, false);
            }
        }
    }

    private void HandleVScroll(nint hWnd, int code)
    {
        var si = new ScrollInfo { CbSize = (uint)sizeof(ScrollInfo), FMask = SifAll };
        if (!GetScrollInfo(hWnd, SbVert, ref si))
            return;

        int pos = si.NPos;
        int line = Scale(34);
        int page = Math.Max(line, (int)si.NPage - line);

        pos = code switch
        {
            SbLineUp => pos - line,
            SbLineDown => pos + line,
            SbPageUp => pos - page,
            SbPageDown => pos + page,
            SbTop => si.NMin,
            SbBottom => si.NMax,
            SbThumbTrack or SbThumbPosition => si.NTrackPos,
            _ => pos,
        };

        SetScrollPos(hWnd, pos);
    }

    private void SetScrollPos(nint hWnd, int newPos)
    {
        int maxScroll = Math.Max(0, totalContentHeight - tableBodyRect.Height);
        int clamped = Math.Clamp(newPos, 0, maxScroll);
        if (clamped == scrollY)
            return;

        scrollY = clamped;
        UpdateScrollBar(hWnd);
        InvalidateRect(hWnd, null, false);
    }

    private void UpdateScrollBar(nint hWnd)
    {
        int page = Math.Max(1, tableBodyRect.Height);
        int max = Math.Max(0, totalContentHeight - 1);
        int maxScroll = Math.Max(0, totalContentHeight - page);
        if (scrollY > maxScroll)
            scrollY = maxScroll;

        var si = new ScrollInfo
        {
            CbSize = (uint)sizeof(ScrollInfo),
            FMask = SifAll,
            NMin = 0,
            NMax = max,
            NPage = (uint)page,
            NPos = scrollY,
        };
        SetScrollInfo(hWnd, SbVert, ref si, true);
    }

    private void RecomputeLayout(nint hWnd)
    {
        GetClientRect(hWnd, out Rect client);
        int cw = Math.Max(1, client.Right - client.Left);
        int ch = Math.Max(1, client.Bottom - client.Top);

        int pad = Scale(16);
        int headerH = Scale(58);
        int tabH = Scale(36);
        int tabW = Scale(210);
        int tblHdrH = Scale(34);
        int footerH = Scale(56);

        int tabsTop = headerH + Scale(8);
        tab0Rect = new RectI(pad, tabsTop, pad + tabW, tabsTop + tabH);
        tab1Rect = new RectI(tab0Rect.Right + Scale(6), tabsTop, tab0Rect.Right + Scale(6) + tabW, tabsTop + tabH);

        int tblTop = tab0Rect.Bottom + Scale(8);
        tableHeaderRect = new RectI(pad, tblTop, cw - pad, tblTop + tblHdrH);

        int footerTop = Math.Max(tableHeaderRect.Bottom + Scale(60), ch - footerH - pad / 2);
        tableBodyRect = new RectI(pad, tableHeaderRect.Bottom, cw - pad, footerTop - Scale(8));
        footerRect = new RectI(pad, footerTop, cw - pad, ch - pad / 2);

        int btnW = Scale(100);
        int btnH = Scale(34);
        closeBtnRect = new RectI(
            footerRect.Right - btnW,
            footerRect.Top + (footerRect.Height - btnH) / 2,
            footerRect.Right,
            footerRect.Top + (footerRect.Height - btnH) / 2 + btnH);

        RebuildRowsCache(hWnd);
    }

    private int[] GetColumnWidths(int totalWidth)
    {
        // Proportional column widths summing to totalWidth.
        double[] weights = activeTab == 0
            ? [0.16, 0.10, 0.11, 0.14, 0.15, 0.34]  // 이름, 종류, 가격, 능력치, 특기, 특수 효과
            : [0.13, 0.15, 0.10, 0.14, 0.15, 0.33]; // 무장, 이름, 종류, 능력치, 특기, 특수 효과

        var widths = new int[weights.Length];
        int used = 0;
        for (int i = 0; i < weights.Length - 1; i++)
        {
            widths[i] = Math.Max(Scale(56), (int)Math.Round(totalWidth * weights[i]));
            used += widths[i];
        }
        widths[^1] = Math.Max(Scale(100), totalWidth - used);
        return widths;
    }

    private void RebuildRowsCache(nint hWnd)
    {
        if (currentSnapshot == null || tableBodyRect.Width <= 0)
        {
            rowsCache = [];
            totalContentHeight = 0;
            return;
        }

        if (rowsCacheSnapshot == currentSnapshot &&
            rowsCacheTab == activeTab &&
            rowsCacheWidth == tableBodyRect.Width)
        {
            return;
        }

        rowsCacheSnapshot = currentSnapshot;
        rowsCacheTab = activeTab;
        rowsCacheWidth = tableBodyRect.Width;

        int[] colWidths = GetColumnWidths(tableBodyRect.Width);
        int cellPadX = Scale(8);
        int cellPadY = Scale(8);
        int minRowH = Scale(36);

        var list = new List<RowLayout>();
        nint hdc = GetDC(hWnd);
        nint oldFont = hdc != 0 ? SelectObject(hdc, fontBody) : 0;

        int y = 0;
        try
        {
            if (activeTab == 0)
            {
                foreach (var item in currentSnapshot.MarketItems)
                {
                    string[] cells =
                    [
                        item.Name,
                        item.TypeName,
                        item.BuyPrice > 0 ? $"{item.BuyPrice:N0}" : "-",
                        item.StatEffect,
                        item.SkillEffect,
                        item.SpecialEffect,
                    ];
                    int rowH = MeasureRowHeight(hdc, cells, colWidths, cellPadX, cellPadY, minRowH);
                    list.Add(new RowLayout { Y = y, Height = rowH, Cells = cells, Explain = item.Explain });
                    y += rowH;
                }
            }
            else
            {
                foreach (var item in currentSnapshot.OfficerItems)
                {
                    string[] cells =
                    [
                        item.OfficerName,
                        item.ItemName,
                        item.TypeName,
                        item.StatEffect,
                        item.SkillEffect,
                        item.SpecialEffect,
                    ];
                    int rowH = MeasureRowHeight(hdc, cells, colWidths, cellPadX, cellPadY, minRowH);
                    list.Add(new RowLayout { Y = y, Height = rowH, Cells = cells, Explain = item.Explain });
                    y += rowH;
                }
            }
        }
        finally
        {
            if (hdc != 0)
            {
                if (oldFont != 0)
                    SelectObject(hdc, oldFont);
                ReleaseDC(hWnd, hdc);
            }
        }

        rowsCache = list;
        totalContentHeight = y;
    }

    private static int MeasureRowHeight(nint hdc, string[] cells, int[] colWidths, int padX, int padY, int minRowH)
    {
        if (hdc == 0)
            return minRowH;

        int maxH = minRowH - padY * 2;
        for (int c = 0; c < cells.Length; c++)
        {
            string text = cells[c];
            if (text.Length == 0 || text == "-")
                continue;

            var rc = new Rect { Left = 0, Top = 0, Right = Math.Max(20, colWidths[c] - padX * 2), Bottom = 0 };
            fixed (char* ptr = text)
                DrawTextW(hdc, ptr, text.Length, ref rc, DtLeft | DtWordBreak | DtCalcRect | DtNoPrefix | DtEditControl);

            if (rc.Bottom > maxH)
                maxH = rc.Bottom;
        }

        return Math.Max(minRowH, maxH + padY * 2);
    }

    private void PaintWindow(nint hWnd)
    {
        nint screenDc = BeginPaint(hWnd, out PaintStruct ps);
        try
        {
            GetClientRect(hWnd, out Rect client);
            int w = Math.Max(1, client.Right - client.Left);
            int h = Math.Max(1, client.Bottom - client.Top);

            nint memDc = CreateCompatibleDC(screenDc);
            nint bmp = CreateCompatibleBitmap(screenDc, w, h);
            nint oldBmp = SelectObject(memDc, bmp);

            try
            {
                SetBkMode(memDc, TransparentBk);
                FillRectColor(memDc, 0, 0, w, h, ColBg);

                PaintHeader(memDc, w);
                PaintTabs(memDc);
                PaintTable(memDc);
                PaintFooter(memDc);

                BitBlt(screenDc, 0, 0, w, h, memDc, 0, 0, 0x00CC0020); // SRCCOPY
            }
            finally
            {
                SelectObject(memDc, oldBmp);
                DeleteObject(bmp);
                DeleteDC(memDc);
            }
        }
        finally
        {
            EndPaint(hWnd, ref ps);
        }
    }

    private void PaintHeader(nint hdc, int clientWidth)
    {
        int headerH = Scale(58);
        FillRectColor(hdc, 0, 0, clientWidth, headerH, ColHeaderBg);
        DrawLineColor(hdc, 0, headerH - 1, clientWidth, headerH - 1, ColBorderGold);

        var snap = currentSnapshot;
        string title = snap != null ? $"{snap.CityName}  명품 정보" : "도시 명품 정보";
        string sub = snap != null
            ? $"시장 판매 {snap.MarketItems.Length}개  ·  무장 보유 {snap.OfficerItems.Length}개  (조회 전용)"
            : "";

        int pad = Scale(16);
        DrawTextSingle(hdc, fontTitle, ColGold, title, new RectI(pad, Scale(8), clientWidth - pad, Scale(36)), DtLeft | DtVCenter);
        DrawTextSingle(hdc, fontSmall, ColSubText, sub, new RectI(pad, Scale(34), clientWidth - pad, headerH - Scale(4)), DtLeft | DtVCenter);
    }

    private void PaintTabs(nint hdc)
    {
        int marketCount = currentSnapshot?.MarketItems.Length ?? 0;
        int officerCount = currentSnapshot?.OfficerItems.Length ?? 0;

        DrawTab(hdc, tab0Rect, $"시장 판매 명품 ({marketCount})", activeTab == 0, hoveredTab == 0);
        DrawTab(hdc, tab1Rect, $"무장 보유 명품 ({officerCount})", activeTab == 1, hoveredTab == 1);
    }

    private void DrawTab(nint hdc, RectI rc, string label, bool active, bool hovered)
    {
        int bg = active ? ColTabActiveBg : hovered ? ColBtnHoverBg : ColTabIdleBg;
        int border = active ? ColBorderGold : ColBorder;
        int textCol = active ? ColGold : hovered ? ColText : ColSubText;

        FillRectColor(hdc, rc.Left, rc.Top, rc.Right, rc.Bottom, bg);
        DrawBorderColor(hdc, rc, border);
        DrawTextSingle(hdc, fontHeader, textCol, label, rc, DtCenter | DtVCenter);
    }

    private void PaintTable(nint hdc)
    {
        int[] colWidths = GetColumnWidths(tableBodyRect.Width);
        string[] headers = activeTab == 0
            ? ["명품 이름", "종류", "판매 가격", "능력치 상승", "부여 특기", "기타 특수 효과"]
            : ["보유 무장", "명품 이름", "종류", "능력치 상승", "부여 특기", "기타 특수 효과"];

        // Header row
        FillRectColor(hdc, tableHeaderRect.Left, tableHeaderRect.Top, tableHeaderRect.Right, tableHeaderRect.Bottom, ColTableHdrBg);
        DrawBorderColor(hdc, tableHeaderRect, ColBorderGold);

        int padX = Scale(8);
        int x = tableHeaderRect.Left;
        for (int c = 0; c < headers.Length; c++)
        {
            var cellRc = new RectI(x + padX, tableHeaderRect.Top, x + colWidths[c] - padX, tableHeaderRect.Bottom);
            uint align = activeTab == 0 && c == 2 ? DtRight | DtVCenter : DtLeft | DtVCenter;
            DrawTextSingle(hdc, fontHeader, ColGold, headers[c], cellRc, align);
            if (c > 0)
                DrawLineColor(hdc, x, tableHeaderRect.Top + Scale(4), x, tableHeaderRect.Bottom - Scale(4), ColBorder);
            x += colWidths[c];
        }

        // Body clip region
        FillRectColor(hdc, tableBodyRect.Left, tableBodyRect.Top, tableBodyRect.Right, tableBodyRect.Bottom, ColRowOdd);

        int saved = SaveDC(hdc);
        IntersectClipRect(hdc, tableBodyRect.Left, tableBodyRect.Top, tableBodyRect.Right, tableBodyRect.Bottom);

        try
        {
            if (rowsCache.Count == 0)
            {
                string emptyMsg = activeTab == 0
                    ? "현재 시장에서 판매 중인 명품이 없습니다."
                    : "현재 이 도시에 명품을 보유한 무장이 없습니다.";
                DrawTextSingle(hdc, fontBody, ColSubText, emptyMsg, tableBodyRect, DtCenter | DtVCenter);
            }
            else
            {
                int padY = Scale(8);
                int viewTop = scrollY;
                int viewBottom = scrollY + tableBodyRect.Height;

                for (int i = 0; i < rowsCache.Count; i++)
                {
                    var row = rowsCache[i];
                    if (row.Y + row.Height < viewTop || row.Y > viewBottom)
                        continue;

                    int ryTop = tableBodyRect.Top + row.Y - scrollY;
                    int ryBottom = ryTop + row.Height;

                    int bg = i == selectedRow
                        ? ColRowSelected
                        : i == hoveredRow
                            ? ColRowHover
                            : (i & 1) == 0 ? ColRowEven : ColRowOdd;

                    FillRectColor(hdc, tableBodyRect.Left, ryTop, tableBodyRect.Right, ryBottom, bg);
                    DrawLineColor(hdc, tableBodyRect.Left, ryBottom - 1, tableBodyRect.Right, ryBottom - 1, ColBorder);

                    int cx = tableBodyRect.Left;
                    for (int c = 0; c < row.Cells.Length; c++)
                    {
                        var cellRc = new RectI(cx + padX, ryTop + padY, cx + colWidths[c] - padX, ryBottom - padY);
                        int color = GetCellColor(c);
                        uint flags = (activeTab == 0 && c == 2 ? DtRight : DtLeft) | DtWordBreak | DtNoPrefix | DtEditControl;
                        DrawTextWrapped(hdc, fontBody, color, row.Cells[c], cellRc, flags);
                        if (c > 0)
                            DrawLineColor(hdc, cx, ryTop, cx, ryBottom, ColBorder);
                        cx += colWidths[c];
                    }
                }
            }
        }
        finally
        {
            RestoreDC(hdc, saved);
        }

        DrawBorderColor(hdc, tableBodyRect, ColBorder);
    }

    private int GetCellColor(int col)
    {
        if (activeTab == 0)
        {
            return col switch
            {
                0 => ColGold,
                2 => ColPrice,
                3 or 4 or 5 => ColEffect,
                _ => ColText,
            };
        }

        return col switch
        {
            0 => ColText,
            1 => ColGold,
            3 or 4 or 5 => ColEffect,
            _ => ColText,
        };
    }

    private void PaintFooter(nint hdc)
    {
        var explainRect = new RectI(footerRect.Left, footerRect.Top, closeBtnRect.Left - Scale(12), footerRect.Bottom);
        string hint;
        if (selectedRow >= 0 && selectedRow < rowsCache.Count && rowsCache[selectedRow].Explain.Length > 0)
            hint = rowsCache[selectedRow].Explain;
        else
            hint = "항목을 선택하면 게임 내 명품 설명을 표시합니다.  (Tab: 탭 전환 · Esc: 닫기)";

        DrawTextWrapped(hdc, fontSmall, ColSubText, hint, explainRect, DtLeft | DtWordBreak | DtNoPrefix | DtEndEllipsis);

        int btnBg = hoveredClose ? ColBtnHoverBg : ColBtnBg;
        FillRectColor(hdc, closeBtnRect.Left, closeBtnRect.Top, closeBtnRect.Right, closeBtnRect.Bottom, btnBg);
        DrawBorderColor(hdc, closeBtnRect, hoveredClose ? ColBorderGold : ColBorder);
        DrawTextSingle(hdc, fontHeader, ColGold, "닫기", closeBtnRect, DtCenter | DtVCenter);
    }

    private void PositionWindowCentered(nint hWnd, nint ownerHwnd)
    {
        int w = Scale(BaseWidth);
        int h = Scale(BaseHeight);

        var mi = new MonitorInfo { CbSize = (uint)sizeof(MonitorInfo) };
        nint monitor = MonitorFromWindow(ownerHwnd != 0 ? ownerHwnd : hWnd, MonitorDefaultToNearest);
        if (monitor != 0 && GetMonitorInfoW(monitor, ref mi))
        {
            int mw = mi.RcWork.Right - mi.RcWork.Left;
            int mh = mi.RcWork.Bottom - mi.RcWork.Top;
            w = Math.Min(w, mw - Scale(40));
            h = Math.Min(h, mh - Scale(40));
            int x = mi.RcWork.Left + (mw - w) / 2;
            int y = mi.RcWork.Top + (mh - h) / 2;
            SetWindowPos(hWnd, 0, x, y, w, h, SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        }
    }

    private void UpdateDpiAndFonts()
    {
        int newDpi = DefaultDpi;
        try
        {
            uint d = GetDpiForWindow(hwnd);
            if (d >= 72 && d <= 384)
                newDpi = (int)d;
        }
        catch { }

        if (fontTitle != 0 && newDpi == dpi)
            return;

        dpi = newDpi;
        ReleaseFonts();
        fontTitle = CreateUiFont(18, FwBold);
        fontHeader = CreateUiFont(13, FwSemiBold);
        fontBody = CreateUiFont(13, FwNormal);
        fontSmall = CreateUiFont(12, FwNormal);
    }

    private nint CreateUiFont(int ptHeight, int weight)
    {
        int pixelHeight = -MulDiv(ptHeight, dpi, 96);
        fixed (char* face = "Malgun Gothic")
        {
            return CreateFontW(pixelHeight, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 5, 0, face);
        }
    }

    private void ReleaseFonts()
    {
        if (fontTitle != 0) { DeleteObject(fontTitle); fontTitle = 0; }
        if (fontHeader != 0) { DeleteObject(fontHeader); fontHeader = 0; }
        if (fontBody != 0) { DeleteObject(fontBody); fontBody = 0; }
        if (fontSmall != 0) { DeleteObject(fontSmall); fontSmall = 0; }
    }

    private int Scale(int v) => (int)Math.Round(v * dpi / 96.0);

    private static void FillRectColor(nint hdc, int left, int top, int right, int bottom, int colorRef)
    {
        nint brush = CreateSolidBrush(colorRef);
        var rc = new Rect { Left = left, Top = top, Right = right, Bottom = bottom };
        FillRect(hdc, ref rc, brush);
        DeleteObject(brush);
    }

    private static void DrawLineColor(nint hdc, int x1, int y1, int x2, int y2, int colorRef)
    {
        nint pen = CreatePen(0, 1, colorRef);
        nint old = SelectObject(hdc, pen);
        MoveToEx(hdc, x1, y1, null);
        LineTo(hdc, x2, y2);
        SelectObject(hdc, old);
        DeleteObject(pen);
    }

    private static void DrawBorderColor(nint hdc, RectI rc, int colorRef)
    {
        nint brush = CreateSolidBrush(colorRef);
        var r = new Rect { Left = rc.Left, Top = rc.Top, Right = rc.Right, Bottom = rc.Bottom };
        FrameRect(hdc, ref r, brush);
        DeleteObject(brush);
    }

    private static void DrawTextSingle(nint hdc, nint font, int colorRef, string text, RectI rc, uint flags)
    {
        if (text.Length == 0)
            return;

        nint oldFont = SelectObject(hdc, font);
        int oldCol = SetTextColor(hdc, colorRef);
        var r = new Rect { Left = rc.Left, Top = rc.Top, Right = rc.Right, Bottom = rc.Bottom };
        fixed (char* ptr = text)
            DrawTextW(hdc, ptr, text.Length, ref r, flags | DtSingleLine | DtNoPrefix | DtEndEllipsis);
        SetTextColor(hdc, oldCol);
        SelectObject(hdc, oldFont);
    }

    private static void DrawTextWrapped(nint hdc, nint font, int colorRef, string text, RectI rc, uint flags)
    {
        if (text.Length == 0)
            return;

        nint oldFont = SelectObject(hdc, font);
        int oldCol = SetTextColor(hdc, colorRef);
        var r = new Rect { Left = rc.Left, Top = rc.Top, Right = rc.Right, Bottom = rc.Bottom };
        fixed (char* ptr = text)
            DrawTextW(hdc, ptr, text.Length, ref r, flags);
        SetTextColor(hdc, oldCol);
        SelectObject(hdc, oldFont);
    }

    // ── Win32 imports ───────────────────────────────────────────────────────

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(char* lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern int MulDiv(int nNumber, int nNumerator, int nDenominator);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WndClassExW lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadCursorW(nint hInstance, char* lpCursorName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowTextW(nint hWnd, string lpString);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, int uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(nint hWnd, Rect* lpRect, [MarshalAs(UnmanagedType.Bool)] bool bErase);

    [DllImport("user32.dll")]
    private static extern nint BeginPaint(nint hWnd, out PaintStruct lpPaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndPaint(nint hWnd, ref PaintStruct lpPaint);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("user32.dll")]
    private static extern int SetScrollInfo(nint hWnd, int nBar, ref ScrollInfo lpsi, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetScrollInfo(nint hWnd, int nBar, ref ScrollInfo lpsi);

    [DllImport("user32.dll")]
    private static extern int FillRect(nint hDC, ref Rect lprc, nint hbr);

    [DllImport("user32.dll")]
    private static extern int FrameRect(nint hDC, ref Rect lprc, nint hbr);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawTextW(nint hdc, char* lpchText, int cchText, ref Rect lprc, uint format);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TrackMouseEvent(ref TrackMouseEventStruct lpEventTrack);

    [DllImport("gdi32.dll")]
    private static extern nint CreateSolidBrush(int color);

    [DllImport("gdi32.dll")]
    private static extern nint CreatePen(int iStyle, int cWidth, int color);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleBitmap(nint hdc, int cx, int cy);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint ho);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(nint hdc, int x, int y, int cx, int cy, nint hdcSrc, int x1, int y1, uint rop);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(nint hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern int SetTextColor(nint hdc, int color);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveToEx(nint hdc, int x, int y, Point* lppt);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LineTo(nint hdc, int x, int y);

    [DllImport("gdi32.dll")]
    private static extern int SaveDC(nint hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RestoreDC(nint hdc, int nSavedDC);

    [DllImport("gdi32.dll")]
    private static extern int IntersectClipRect(nint hdc, int left, int top, int right, int bottom);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateFontW(
        int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight,
        uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet,
        uint iOutPrecision, uint iClipPrecision, uint iQuality, uint iPitchAndFamily,
        char* pszFaceName);
}
