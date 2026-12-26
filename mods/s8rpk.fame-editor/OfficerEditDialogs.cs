using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace S8FameEditor;

internal interface IOfficerEditRequest
{
    EditorSection Section { get; }
    nint Layout { get; }
    nint Dialog { get; }
    nint Person { get; }
    ushort OfficerId { get; }
    string OfficerName { get; }
    nint OwnerHwnd { get; }
}

internal sealed record ParamEditRequest(
    nint Layout,
    nint Dialog,
    nint Person,
    ushort OfficerId,
    string OfficerName,
    byte[] BaseParams,
    ushort[] ParamExps,
    nint OwnerHwnd) : IOfficerEditRequest
{
    public EditorSection Section => EditorSection.Params;
}

internal sealed record ParamEditResult(
    ParamEditRequest Request,
    byte[] BaseParams,
    ushort[] ParamExps);

internal sealed record ConditionEditRequest(
    nint Layout,
    nint Dialog,
    nint Person,
    ushort OfficerId,
    string OfficerName,
    byte StatusId,
    string StatusName,
    bool HasForce,
    bool IsProtagonist,
    ushort Achievement,
    ushort SalaryReadOnly,
    byte Loyalty,
    byte StrategyPoint,
    byte StrategyPointMax,
    byte ActPoint,
    byte ActPointMax,
    uint Money,
    bool CanEditAchievement,
    bool CanEditLoyalty,
    bool CanEditStrategyPoint,
    bool CanEditActPoint,
    bool CanEditMoney,
    nint OwnerHwnd) : IOfficerEditRequest
{
    public EditorSection Section => EditorSection.Condition;
}

internal sealed record ConditionEditResult(
    ConditionEditRequest Request,
    ushort Achievement,
    byte Loyalty,
    byte StrategyPoint,
    byte ActPoint,
    uint Money);

internal sealed record TacticEditRequest(
    nint Layout,
    nint Dialog,
    nint Person,
    ushort OfficerId,
    string OfficerName,
    byte[] Levels,
    byte[] Aptitudes,
    nint OwnerHwnd) : IOfficerEditRequest
{
    public EditorSection Section => EditorSection.Ability;
}

internal sealed record TacticEditResult(
    TacticEditRequest Request,
    byte[] Levels,
    byte[] Aptitudes);

internal sealed record SkillEditRequest(
    nint Layout,
    nint Dialog,
    nint Person,
    ushort OfficerId,
    string OfficerName,
    byte[] Levels,
    byte[] Aptitudes,
    nint OwnerHwnd) : IOfficerEditRequest
{
    public EditorSection Section => EditorSection.Skill;
}

internal sealed record SkillEditResult(
    SkillEditRequest Request,
    byte[] Levels,
    byte[] Aptitudes);

internal sealed record AptitudeEditRequest(
    EditorSection Section,
    nint Layout,
    nint Dialog,
    nint Person,
    ushort OfficerId,
    string OfficerName,
    byte[] Values,
    nint OwnerHwnd) : IOfficerEditRequest;

internal sealed record AptitudeEditResult(
    AptitudeEditRequest Request,
    byte[] Values);

// Lightweight Win32 owned popup dialogs on a dedicated STA thread (same proven pattern as FameEditDialog).
// Zero full-screen dimming/blur and never calls EnableWindow on the game window.
internal sealed unsafe class OfficerEditDialogHost
{
    private const string WindowClassName = "S8OfficerEditorPopupClass";

    private const uint WsChild = 0x40000000;
    private const uint WsVisible = 0x10000000;
    private const uint WsTabStop = 0x00010000;
    private const uint WsBorder = 0x00800000;
    private const uint WsSysMenu = 0x00080000;
    private const uint WsCaption = 0x00C00000;
    private const uint WsPopup = 0x80000000;
    private const uint WsDisabled = 0x08000000;
    private const uint WsExDlgModalFrame = 0x00000001;

    private const uint EsRight = 0x0002;
    private const uint EsNumber = 0x2000;
    private const uint BsPushButton = 0x0000;
    private const uint BsDefPushButton = 0x0001;
    private const uint SsLeft = 0x0000;
    private const uint SsCenter = 0x0001;
    private const uint SsRight = 0x0002;
    private const uint SsCenterImage = 0x0200;

    private const uint WmDestroy = 0x0002;
    private const uint WmClose = 0x0010;
    private const uint WmEraseBkgnd = 0x0014;
    private const uint WmSetFont = 0x0030;
    private const uint WmCommand = 0x0111;
    private const uint WmCtlColorEdit = 0x0133;
    private const uint WmCtlColorDlg = 0x0136;
    private const uint WmCtlColorStatic = 0x0138;
    private const uint EmSetSel = 0x00B1;
    private const uint EmSetLimitText = 0x00C5;

    private const int IdOk = 1;
    private const int IdCancel = 2;

    // Param IDs
    private const int IdParamBaseStart = 100;      // 100..104
    private const int IdParamExpStart = 120;       // 120..124

    // Condition IDs
    private const int IdCondAchievement = 201;
    private const int IdCondLoyalty = 202;
    private const int IdCondStrategy = 203;
    private const int IdCondActPoint = 204;
    private const int IdCondMoney = 205;

    // Tactic / Skill IDs
    private const int EnChange = 0x0300;
    private const int IdCatBtnStart = 300;         // 300..306
    private const int IdLevelBtnStart = 400;       // 400 + row*4 + lv (0..3)
    private const int IdQuickZero = 501;
    private const int IdQuickMax = 502;
    private const int IdTabAptEdit = 510;
    private const int IdTabAptReset = 511;

    // Aptitude IDs
    private const int IdAptEditStart = 600;        // 600..610
    private const int IdAptResetStart = 620;       // 620..630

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

    private enum DialogMode : byte
    {
        Param = 1,
        Condition = 2,
        Tactic = 3,
        Skill = 4,
        Aptitude = 5,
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
    private struct MonitorInfo
    {
        public uint CbSize;
        public Rect RcMonitor;
        public Rect RcWork;
        public uint DwFlags;
    }

    private sealed class ActiveState
    {
        public required DialogMode Mode { get; init; }
        public required IOfficerEditRequest Request { get; init; }
        public required Action<object> OnApply { get; init; }
        public nint Hwnd;
        public nint BgBrush;
        public nint EditBrush;
        public nint FontNormal;
        public nint FontBold;
        public nint FontSmall;
        public HashSet<nint> GoldStatics { get; } = [];

        // Param controls
        public nint[] ParamBaseEdits { get; } = new nint[5];
        public nint[] ParamExpEdits { get; } = new nint[5];

        // Condition controls
        public nint CondAchievementEdit;
        public nint CondLoyaltyEdit;
        public nint CondStrategyEdit;
        public nint CondActPointEdit;
        public nint CondMoneyEdit;

        // Tactic / Skill controls
        public CatalogCategory[] Categories { get; set; } = [];
        public byte[] OriginalLevels { get; set; } = [];
        public byte[] WorkingLevels { get; set; } = [];
        public byte[] OriginalAptitudes { get; set; } = [];
        public byte[] WorkingAptitudes { get; set; } = [];
        public int ActiveCategoryIndex;
        public nint[] CategoryButtons { get; set; } = [];
        public nint CategoryAptNameLabel;
        public nint CategoryAptCurrentLabel;
        public nint CategoryAptEdit;
        public bool SuppressAptEditChange;
        public nint[] RowNameLabels { get; set; } = [];
        public nint[] RowStatusLabels { get; set; } = [];
        public nint[,] RowLevelButtons { get; set; } = new nint[0, 0];
        public nint ChangeSummaryLabel;

        // Aptitude controls
        public nint[] AptitudeEdits { get; } = new nint[11];
    }

    private static readonly object Sync = new();
    private static ActiveState? s_active;
    private static bool s_classRegistered;

    private readonly Action<string> log;

    public OfficerEditDialogHost(Action<string> log)
    {
        this.log = log;
    }

    public bool IsOpen
    {
        get
        {
            lock (Sync)
                return s_active != null;
        }
    }

    public bool MatchesLayout(nint layout)
    {
        lock (Sync)
            return s_active != null && s_active.Request.Layout == layout;
    }

    public bool MatchesDialog(nint dialog)
    {
        lock (Sync)
            return s_active != null && s_active.Request.Dialog == dialog;
    }

    public bool OpenParams(ParamEditRequest request, Action<object> onApply) =>
        OpenCore(DialogMode.Param, request, onApply);

    public bool OpenCondition(ConditionEditRequest request, Action<object> onApply) =>
        OpenCore(DialogMode.Condition, request, onApply);

    public bool OpenTactics(TacticEditRequest request, Action<object> onApply) =>
        OpenCore(DialogMode.Tactic, request, onApply);

    public bool OpenSkills(SkillEditRequest request, Action<object> onApply) =>
        OpenCore(DialogMode.Skill, request, onApply);

    public bool OpenAptitudes(AptitudeEditRequest request, Action<object> onApply) =>
        OpenCore(DialogMode.Aptitude, request, onApply);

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

    private bool OpenCore(DialogMode mode, IOfficerEditRequest request, Action<object> onApply)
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

            var state = new ActiveState
            {
                Mode = mode,
                Request = request,
                OnApply = onApply,
            };

            if (mode == DialogMode.Tactic && request is TacticEditRequest tr)
            {
                state.Categories = OfficerCatalog.TacticCategories;
                state.OriginalLevels = (byte[])tr.Levels.Clone();
                state.WorkingLevels = (byte[])tr.Levels.Clone();
                state.OriginalAptitudes = (byte[])tr.Aptitudes.Clone();
                state.WorkingAptitudes = (byte[])tr.Aptitudes.Clone();
            }
            else if (mode == DialogMode.Skill && request is SkillEditRequest sr)
            {
                state.Categories = OfficerCatalog.SkillCategories;
                state.OriginalLevels = (byte[])sr.Levels.Clone();
                state.WorkingLevels = (byte[])sr.Levels.Clone();
                state.OriginalAptitudes = (byte[])sr.Aptitudes.Clone();
                state.WorkingAptitudes = (byte[])sr.Aptitudes.Clone();
            }

            s_active = state;
        }

        var thread = new Thread(() => RunDialogThread(mode, request))
        {
            IsBackground = true,
            Name = $"S8OfficerPopup_{mode}",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return true;
    }

    private void RunDialogThread(DialogMode mode, IOfficerEditRequest request)
    {
        ActiveState? state;
        lock (Sync)
            state = s_active;

        if (state == null)
            return;

        try
        {
            nint hInstance = GetModuleHandleW(null);
            if (!EnsureClassRegistered(hInstance))
            {
                log($"편집 팝업 클래스 등록 실패 ({mode})");
                return;
            }

            state.BgBrush = CreateSolidBrush(ColorBgRef);
            state.EditBrush = CreateSolidBrush(ColorEditBgRef);

            uint dpi = GetSafeDpi(request.OwnerHwnd);
            int S(int v) => (int)Math.Round(v * dpi / 96.0);

            state.FontNormal = CreateFontW(-S(14), 0, 0, 0, FwNormal, 0, 0, 0, 1, 0, 0, 0, 0, "Malgun Gothic");
            state.FontBold = CreateFontW(-S(14), 0, 0, 0, FwSemiBold, 0, 0, 0, 1, 0, 0, 0, 0, "Malgun Gothic");
            state.FontSmall = CreateFontW(-S(12), 0, 0, 0, FwNormal, 0, 0, 0, 1, 0, 0, 0, 0, "Malgun Gothic");

            var (baseW, baseH, title) = GetWindowSpec(mode, request);
            int winW = S(baseW);
            int winH = S(baseH);
            var (posX, posY) = ComputeInitialPosition(request.OwnerHwnd, winW, winH);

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
                log($"편집 팝업 생성 실패 ({mode}, err={Marshal.GetLastWin32Error()})");
                return;
            }

            state.Hwnd = hwnd;

            nint initialFocus = mode switch
            {
                DialogMode.Param => BuildParamControls(state, hwnd, hInstance, S),
                DialogMode.Condition => BuildConditionControls(state, hwnd, hInstance, S),
                DialogMode.Tactic or DialogMode.Skill => BuildTabbedLevelControls(state, hwnd, hInstance, S),
                DialogMode.Aptitude => BuildAptitudeControls(state, hwnd, hInstance, S),
                _ => 0,
            };

            ShowWindow(hwnd, SwShow);
            UpdateWindow(hwnd);
            SetForegroundWindow(hwnd);

            if (initialFocus != 0)
            {
                SetFocus(initialFocus);
                if (mode is DialogMode.Param or DialogMode.Condition or DialogMode.Aptitude)
                    SendMessageW(initialFocus, EmSetSel, 0, -1);
            }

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
            log($"편집 팝업 스레드 오류 ({mode}): {e.Message}");
        }
        finally
        {
            CleanupGdiAndClearState(state);
            if (request.OwnerHwnd != 0 && IsWindow(request.OwnerHwnd))
                SetForegroundWindow(request.OwnerHwnd);
        }
    }

    private static (int BaseW, int BaseH, string Title) GetWindowSpec(DialogMode mode, IOfficerEditRequest request)
    {
        string name = string.IsNullOrWhiteSpace(request.OfficerName)
            ? $"무장 #{request.OfficerId}"
            : request.OfficerName;

        return mode switch
        {
            DialogMode.Param => (500, 336, $"능력수치 편집 — {name}"),
            DialogMode.Condition when request is ConditionEditRequest cr =>
                (508, 372, $"기타 정보 편집 — {name} ({cr.StatusName})"),
            DialogMode.Tactic => (564, 438, $"전법 편집 — {name}"),
            DialogMode.Skill => (564, 478, $"특기 편집 — {name}"),
            DialogMode.Aptitude => (628, 412, $"소양 편집 — {name}"),
            _ => (460, 300, $"편집 — {name}"),
        };
    }

    private static nint BuildParamControls(ActiveState state, nint parent, nint hInstance, Func<int, int> S)
    {
        var req = (ParamEditRequest)state.Request;

        AddStatic(state, parent, hInstance, "항목", S(20), S(14), S(60), S(24), SsLeft, true, state.FontBold, S);
        AddStatic(state, parent, hInstance, "현재 기본", S(84), S(14), S(78), S(24), SsRight, false, state.FontSmall, S);
        AddStatic(state, parent, hInstance, "기본값 (1~255)", S(172), S(14), S(104), S(24), SsCenter, false, state.FontSmall, S);
        AddStatic(state, parent, hInstance, "현재 EXP", S(286), S(14), S(82), S(24), SsRight, false, state.FontSmall, S);
        AddStatic(state, parent, hInstance, "EXP (0~65535)", S(378), S(14), S(100), S(24), SsCenter, false, state.FontSmall, S);

        for (int i = 0; i < 5; i++)
        {
            int y = S(46 + i * 38);
            AddStatic(state, parent, hInstance, OfficerCatalog.ParamNames[i], S(20), y, S(60), S(26), SsLeft, true, state.FontBold, S);
            AddStatic(state, parent, hInstance, req.BaseParams[i].ToString(), S(84), y, S(78), S(26), SsRight, false, state.FontNormal, S);

            nint baseEdit = CreateEdit(parent, hInstance, req.BaseParams[i].ToString(), S(172), y + S(1), S(104), S(24), IdParamBaseStart + i, 3, state.FontNormal);
            state.ParamBaseEdits[i] = baseEdit;

            AddStatic(state, parent, hInstance, req.ParamExps[i].ToString(), S(286), y, S(82), S(26), SsRight, false, state.FontNormal, S);
            nint expEdit = CreateEdit(parent, hInstance, req.ParamExps[i].ToString(), S(378), y + S(1), S(100), S(24), IdParamExpStart + i, 5, state.FontNormal);
            state.ParamExpEdits[i] = expEdit;
        }

        AddStatic(state, parent, hInstance, "※ 장비·기재 보정치를 제외한 기본 능력치만 수정합니다.", S(20), S(238), S(458), S(22), SsLeft, false, state.FontSmall, S);
        AddOkCancelButtons(state, parent, hInstance, S(288), S(264), S);
        return state.ParamBaseEdits[0];
    }

    private static nint BuildConditionControls(ActiveState state, nint parent, nint hInstance, Func<int, int> S)
    {
        var req = (ConditionEditRequest)state.Request;
        nint firstEnabled = 0;

        int rowY = 22;
        state.CondAchievementEdit = AddConditionRow(state, parent, hInstance, S(rowY), "공적",
            $"현재: {req.Achievement}", req.Achievement.ToString(), 5, IdCondAchievement,
            req.CanEditAchievement, "(신분상 해당 없음)", S);
        if (req.CanEditAchievement && firstEnabled == 0) firstEnabled = state.CondAchievementEdit;

        rowY += 42;
        state.CondLoyaltyEdit = AddConditionRow(state, parent, hInstance, S(rowY), "충성",
            $"현재: {req.Loyalty}", req.Loyalty.ToString(), 3, IdCondLoyalty,
            req.CanEditLoyalty, "(군주·무세력 불가)", S);
        if (req.CanEditLoyalty && firstEnabled == 0) firstEnabled = state.CondLoyaltyEdit;

        rowY += 42;
        string spNote = req.StrategyPointMax > 0 ? $"(0~{req.StrategyPointMax})" : "(해당 없음)";
        string spCur = req.StrategyPointMax > 0 ? $"현재: {req.StrategyPoint} / {req.StrategyPointMax}" : $"현재: {req.StrategyPoint}";
        state.CondStrategyEdit = AddConditionRow(state, parent, hInstance, S(rowY), "전략P",
            spCur, req.StrategyPoint.ToString(), 2, IdCondStrategy,
            req.CanEditStrategyPoint, spNote, S);
        if (req.CanEditStrategyPoint && firstEnabled == 0) firstEnabled = state.CondStrategyEdit;

        rowY += 42;
        state.CondActPointEdit = AddConditionRow(state, parent, hInstance, S(rowY), "행동력",
            $"현재: {req.ActPoint} / {req.ActPointMax}", req.ActPoint.ToString(), 3, IdCondActPoint,
            req.CanEditActPoint, "(주인공 전용)", S);
        if (req.CanEditActPoint && firstEnabled == 0) firstEnabled = state.CondActPointEdit;

        rowY += 42;
        state.CondMoneyEdit = AddConditionRow(state, parent, hInstance, S(rowY), "소지금",
            $"현재: {req.Money:N0}", req.Money.ToString(), 7, IdCondMoney,
            req.CanEditMoney, "(주인공 전용)", S);
        if (req.CanEditMoney && firstEnabled == 0) firstEnabled = state.CondMoneyEdit;

        rowY += 42;
        AddStatic(state, parent, hInstance, "봉록", S(20), S(rowY), S(68), S(26), SsLeft, true, state.FontBold, S);
        AddStatic(state, parent, hInstance, $"현재: {req.SalaryReadOnly}  (계급 연동 · 직접 편집 불가)", S(94), S(rowY), S(388), S(26), SsLeft, false, state.FontSmall, S);

        AddOkCancelButtons(state, parent, hInstance, S(296), S(298), S);
        return firstEnabled;
    }

    private static nint AddConditionRow(
        ActiveState state,
        nint parent,
        nint hInstance,
        int y,
        string label,
        string currentText,
        string initValue,
        int maxDigits,
        int editId,
        bool enabled,
        string noteText,
        Func<int, int> S)
    {
        AddStatic(state, parent, hInstance, label, S(20), y, S(68), S(26), SsLeft, true, state.FontBold, S);
        AddStatic(state, parent, hInstance, currentText, S(94), y, S(132), S(26), SsLeft, false, state.FontNormal, S);

        uint extraStyle = enabled ? 0u : WsDisabled;
        nint edit = CreateWindowExW(
            0, "EDIT", initValue,
            WsChild | WsVisible | WsBorder | WsTabStop | EsNumber | EsRight | extraStyle,
            S(232), y + S(1), S(116), S(24),
            parent, editId, hInstance, 0);
        SendMessageW(edit, WmSetFont, (nuint)state.FontNormal, 1);
        SendMessageW(edit, EmSetLimitText, (nuint)maxDigits, 0);
        if (!enabled)
            EnableWindow(edit, false);

        AddStatic(state, parent, hInstance, noteText, S(356), y, S(132), S(26), SsLeft, false, state.FontSmall, S);
        return edit;
    }

    private static nint BuildTabbedLevelControls(ActiveState state, nint parent, nint hInstance, Func<int, int> S)
    {
        int catCount = state.Categories.Length;
        int maxRows = state.Categories.Max(c => c.Items.Length);

        // Category tab buttons row
        state.CategoryButtons = new nint[catCount];
        int totalW = 516;
        int gap = 4;
        int catW = (totalW - gap * (catCount - 1)) / catCount;
        for (int i = 0; i < catCount; i++)
        {
            nint btn = CreateButton(parent, hInstance, state.Categories[i].Name,
                S(20 + i * (catW + gap)), S(14), S(catW), S(28),
                IdCatBtnStart + i, false, state.FontNormal);
            state.CategoryButtons[i] = btn;
        }

        // Active category aptitude row
        int aptY = S(52);
        state.CategoryAptNameLabel = AddStatic(state, parent, hInstance, "", S(20), aptY, S(92), S(26), SsLeft, true, state.FontBold, S);
        state.CategoryAptCurrentLabel = AddStatic(state, parent, hInstance, "", S(116), aptY, S(122), S(26), SsLeft, false, state.FontSmall, S);
        state.CategoryAptEdit = CreateEdit(parent, hInstance, "0", S(244), aptY + S(1), S(84), S(24), IdTabAptEdit, 3, state.FontNormal);
        CreateButton(parent, hInstance, "0", S(336), aptY, S(44), S(26), IdTabAptReset, false, state.FontSmall);
        AddStatic(state, parent, hInstance, "(0~255)", S(388), aptY, S(148), S(26), SsLeft, false, state.FontSmall, S);

        // Item rows (reused when switching categories)
        state.RowNameLabels = new nint[maxRows];
        state.RowStatusLabels = new nint[maxRows];
        state.RowLevelButtons = new nint[maxRows, 4];

        int rowStartY = 92;
        int rowPitch = 38;
        for (int r = 0; r < maxRows; r++)
        {
            int y = S(rowStartY + r * rowPitch);
            state.RowNameLabels[r] = AddStatic(state, parent, hInstance, "", S(20), y, S(78), S(26), SsLeft, true, state.FontBold, S);
            state.RowStatusLabels[r] = AddStatic(state, parent, hInstance, "", S(100), y, S(132), S(26), SsLeft, false, state.FontSmall, S);

            for (int lv = 0; lv < 4; lv++)
            {
                string txt = lv == 0 ? "미습득" : $"Lv{lv}";
                int bx = 238 + lv * 76;
                nint btn = CreateButton(parent, hInstance, txt, S(bx), y, S(70), S(26),
                    IdLevelBtnStart + r * 4 + lv, false, state.FontNormal);
                state.RowLevelButtons[r, lv] = btn;
            }
        }

        int quickY = rowStartY + maxRows * rowPitch + 8;
        CreateButton(parent, hInstance, "현재 계통 Lv0", S(20), S(quickY), S(116), S(26), IdQuickZero, false, state.FontSmall);
        CreateButton(parent, hInstance, "현재 계통 Lv3", S(144), S(quickY), S(116), S(26), IdQuickMax, false, state.FontSmall);
        state.ChangeSummaryLabel = AddStatic(state, parent, hInstance, "", S(272), S(quickY), S(264), S(26), SsRight, false, state.FontSmall, S);

        int footerY = quickY + 34;
        if (state.Mode == DialogMode.Tactic)
        {
            AddStatic(state, parent, hInstance,
                "※ 전투 중 사용 횟수 및 병기(충차 등)는 무장 습득 전법이 아니므로 제외됩니다.",
                S(20), S(footerY), S(520), S(20), SsLeft, false, state.FontSmall, S);
            footerY += 26;
        }
        else
        {
            footerY += 8;
        }

        AddOkCancelButtons(state, parent, hInstance, S(348), S(footerY), S);
        RefreshTabbedLevelUI(state);
        return state.CategoryButtons[0];
    }

    private static void RefreshTabbedLevelUI(ActiveState state)
    {
        for (int i = 0; i < state.CategoryButtons.Length; i++)
        {
            bool active = i == state.ActiveCategoryIndex;
            string name = state.Categories[i].Name;
            SetWindowTextW(state.CategoryButtons[i], active ? $"[{name}]" : name);
            SendMessageW(state.CategoryButtons[i], WmSetFont, (nuint)(active ? state.FontBold : state.FontNormal), 1);
        }

        var cat = state.Categories[state.ActiveCategoryIndex];
        SetWindowTextW(state.CategoryAptNameLabel, $"{cat.Name} 소양");
        state.SuppressAptEditChange = true;
        try
        {
            SetWindowTextW(state.CategoryAptEdit, state.WorkingAptitudes[state.ActiveCategoryIndex].ToString());
        }
        finally
        {
            state.SuppressAptEditChange = false;
        }

        for (int r = 0; r < state.RowNameLabels.Length; r++)
        {
            if (r >= cat.Items.Length)
                continue;

            var item = cat.Items[r];
            int idx = item.Id - 1;
            byte orig = state.OriginalLevels[idx];
            byte cur = state.WorkingLevels[idx];

            SetWindowTextW(state.RowNameLabels[r], item.Name);
            string origText = orig == 0 ? "미습득" : $"Lv{orig}";
            string statusText = orig == cur
                ? $"현재: {origText}"
                : $"현재: {origText} → {(cur == 0 ? "미습득" : $"Lv{cur}")}";
            SetWindowTextW(state.RowStatusLabels[r], statusText);

            for (int lv = 0; lv < 4; lv++)
            {
                bool selected = cur == lv;
                string label = lv == 0 ? "미습득" : $"Lv{lv}";
                nint btn = state.RowLevelButtons[r, lv];
                SetWindowTextW(btn, selected ? $"[{label}]" : label);
                SendMessageW(btn, WmSetFont, (nuint)(selected ? state.FontBold : state.FontNormal), 1);
            }
        }

        UpdateTabbedSummaryAndAptStatus(state);
    }

    private static void UpdateTabbedSummaryAndAptStatus(ActiveState state)
    {
        int activeIdx = state.ActiveCategoryIndex;
        byte origApt = state.OriginalAptitudes[activeIdx];
        byte curApt = state.WorkingAptitudes[activeIdx];
        string aptStatus = origApt == curApt ? $"현재: {origApt}" : $"현재: {origApt} → {curApt}";
        SetWindowTextW(state.CategoryAptCurrentLabel, aptStatus);

        int changedLevels = 0;
        for (int i = 0; i < state.OriginalLevels.Length; i++)
        {
            if (state.OriginalLevels[i] != state.WorkingLevels[i])
                changedLevels++;
        }

        int changedApts = 0;
        for (int i = 0; i < state.OriginalAptitudes.Length; i++)
        {
            if (state.OriginalAptitudes[i] != state.WorkingAptitudes[i])
                changedApts++;
        }

        string kindLabel = state.Mode == DialogMode.Tactic ? "전법" : "특기";
        SetWindowTextW(state.ChangeSummaryLabel, $"변경됨: {kindLabel} {changedLevels} · 소양 {changedApts}");
    }

    private static void SyncActiveCategoryAptitudeFromEdit(ActiveState state)
    {
        if (state.CategoryAptEdit == 0 || state.ActiveCategoryIndex < 0 || state.ActiveCategoryIndex >= state.WorkingAptitudes.Length)
            return;

        byte fallback = state.WorkingAptitudes[state.ActiveCategoryIndex];
        state.WorkingAptitudes[state.ActiveCategoryIndex] = (byte)ReadClampedLong(state.CategoryAptEdit, fallback, 0, byte.MaxValue);
    }

    private static nint BuildAptitudeControls(ActiveState state, nint parent, nint hInstance, Func<int, int> S)
    {
        var req = (AptitudeEditRequest)state.Request;

        AddStatic(state, parent, hInstance, "[ 전법 소양 (0~255) ]", S(20), S(14), S(276), S(24), SsLeft, true, state.FontBold, S);
        AddStatic(state, parent, hInstance, "[ 특기 소양 (0~255) ]", S(324), S(14), S(276), S(24), SsLeft, true, state.FontBold, S);

        for (int i = 0; i < OfficerCatalog.TacticAptitudes.Length; i++)
        {
            var item = OfficerCatalog.TacticAptitudes[i];
            int y = S(46 + i * 38);
            AddAptitudeRow(state, parent, hInstance, S(20), y, item.Name, req.Values[i], i, S);
        }

        for (int i = 0; i < OfficerCatalog.SkillAptitudes.Length; i++)
        {
            var item = OfficerCatalog.SkillAptitudes[i];
            int arrayIdx = 7 + i;
            int y = S(46 + i * 38);
            AddAptitudeRow(state, parent, hInstance, S(324), y, item.Name, req.Values[arrayIdx], arrayIdx, S);
        }

        AddStatic(state, parent, hInstance, "※ '0' 버튼은 입력칸 값만 0으로 변경하며 적용을 눌러야 반영됩니다.", S(20), S(316), S(580), S(20), SsLeft, false, state.FontSmall, S);
        AddOkCancelButtons(state, parent, hInstance, S(412), S(340), S);
        return state.AptitudeEdits[0];
    }

    private static void AddAptitudeRow(
        ActiveState state,
        nint parent,
        nint hInstance,
        int x,
        int y,
        string label,
        byte currentValue,
        int arrayIdx,
        Func<int, int> S)
    {
        AddStatic(state, parent, hInstance, label, x, y, S(54), S(26), SsLeft, true, state.FontBold, S);
        AddStatic(state, parent, hInstance, $"현재:{currentValue}", x + S(56), y, S(82), S(26), SsLeft, false, state.FontSmall, S);

        nint edit = CreateEdit(parent, hInstance, currentValue.ToString(), x + S(142), y + S(1), S(82), S(24), IdAptEditStart + arrayIdx, 3, state.FontNormal);
        state.AptitudeEdits[arrayIdx] = edit;

        CreateButton(parent, hInstance, "0", x + S(232), y, S(42), S(26), IdAptResetStart + arrayIdx, false, state.FontSmall);
    }

    private static void AddOkCancelButtons(ActiveState state, nint parent, nint hInstance, int okX, int y, Func<int, int> S)
    {
        CreateButton(parent, hInstance, "적용", okX, y, S(90), S(30), IdOk, true, state.FontBold);
        CreateButton(parent, hInstance, "취소", okX + S(100), y, S(90), S(30), IdCancel, false, state.FontNormal);
    }

    private static nint AddStatic(
        ActiveState state,
        nint parent,
        nint hInstance,
        string text,
        int x,
        int y,
        int w,
        int h,
        uint alignStyle,
        bool gold,
        nint font,
        Func<int, int> S)
    {
        _ = S;
        nint hwnd = CreateWindowExW(0, "STATIC", text, WsChild | WsVisible | alignStyle | SsCenterImage, x, y, w, h, parent, 0, hInstance, 0);
        SendMessageW(hwnd, WmSetFont, (nuint)font, 1);
        if (gold)
            state.GoldStatics.Add(hwnd);
        return hwnd;
    }

    private static nint CreateEdit(nint parent, nint hInstance, string text, int x, int y, int w, int h, int id, int maxDigits, nint font)
    {
        nint hwnd = CreateWindowExW(0, "EDIT", text, WsChild | WsVisible | WsBorder | WsTabStop | EsNumber | EsRight, x, y, w, h, parent, id, hInstance, 0);
        SendMessageW(hwnd, WmSetFont, (nuint)font, 1);
        SendMessageW(hwnd, EmSetLimitText, (nuint)maxDigits, 0);
        return hwnd;
    }

    private static nint CreateButton(nint parent, nint hInstance, string text, int x, int y, int w, int h, int id, bool isDefault, nint font)
    {
        uint style = WsChild | WsVisible | WsTabStop | (isDefault ? BsDefPushButton : BsPushButton);
        nint hwnd = CreateWindowExW(0, "BUTTON", text, style, x, y, w, h, parent, id, hInstance, 0);
        SendMessageW(hwnd, WmSetFont, (nuint)font, 1);
        return hwnd;
    }

    private static (int X, int Y) ComputeInitialPosition(nint ownerHwnd, int winW, int winH)
    {
        int x = 220;
        int y = 200;

        if (ownerHwnd != 0 && GetWindowRect(ownerHwnd, out Rect gr))
        {
            int gw = gr.Right - gr.Left;
            int gh = gr.Bottom - gr.Top;
            x = gr.Left + (int)(gw * 0.50) - winW / 2;
            y = gr.Top + (int)(gh * 0.45) - winH / 2;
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
        ActiveState? state;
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
                        SetTextColor(hdc, state.GoldStatics.Contains(lParam) ? ColorGoldRef : ColorSubTextRef);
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
                        return HandleCommand(hwnd, state, (int)(wParam & 0xFFFF), (int)((wParam >> 16) & 0xFFFF));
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

    private static nint HandleCommand(nint hwnd, ActiveState state, int id, int notify)
    {
        if (id == IdCancel)
        {
            DestroyWindow(hwnd);
            return 0;
        }

        if (id == IdOk)
        {
            SubmitResult(state);
            DestroyWindow(hwnd);
            return 0;
        }

        if (state.Mode == DialogMode.Aptitude && id >= IdAptResetStart && id < IdAptResetStart + 11)
        {
            SetWindowTextW(state.AptitudeEdits[id - IdAptResetStart], "0");
            return 0;
        }

        if (state.Mode is DialogMode.Tactic or DialogMode.Skill)
        {
            if (id == IdTabAptEdit && notify == EnChange && !state.SuppressAptEditChange)
            {
                SyncActiveCategoryAptitudeFromEdit(state);
                UpdateTabbedSummaryAndAptStatus(state);
                return 0;
            }

            if (id == IdTabAptReset)
            {
                state.WorkingAptitudes[state.ActiveCategoryIndex] = 0;
                RefreshTabbedLevelUI(state);
                return 0;
            }

            if (id >= IdCatBtnStart && id < IdCatBtnStart + state.Categories.Length)
            {
                SyncActiveCategoryAptitudeFromEdit(state);
                state.ActiveCategoryIndex = id - IdCatBtnStart;
                RefreshTabbedLevelUI(state);
                return 0;
            }

            if (id == IdQuickZero || id == IdQuickMax)
            {
                byte value = id == IdQuickZero ? (byte)0 : (byte)3;
                foreach (var item in state.Categories[state.ActiveCategoryIndex].Items)
                    state.WorkingLevels[item.Id - 1] = value;
                RefreshTabbedLevelUI(state);
                return 0;
            }

            if (id >= IdLevelBtnStart && id < IdLevelBtnStart + 32)
            {
                int rel = id - IdLevelBtnStart;
                int row = rel / 4;
                int lv = rel % 4;
                var cat = state.Categories[state.ActiveCategoryIndex];
                if (row >= 0 && row < cat.Items.Length)
                {
                    state.WorkingLevels[cat.Items[row].Id - 1] = (byte)lv;
                    RefreshTabbedLevelUI(state);
                }
                return 0;
            }
        }

        return 0;
    }

    private static void SubmitResult(ActiveState state)
    {
        switch (state.Mode)
        {
            case DialogMode.Param when state.Request is ParamEditRequest pr:
            {
                var baseParams = new byte[5];
                var exps = new ushort[5];
                for (int i = 0; i < 5; i++)
                {
                    baseParams[i] = (byte)ReadClampedLong(state.ParamBaseEdits[i], pr.BaseParams[i], 1, 255);
                    exps[i] = (ushort)ReadClampedLong(state.ParamExpEdits[i], pr.ParamExps[i], 0, ushort.MaxValue);
                }
                state.OnApply(new ParamEditResult(pr, baseParams, exps));
                break;
            }
            case DialogMode.Condition when state.Request is ConditionEditRequest cr:
            {
                ushort ach = cr.CanEditAchievement
                    ? (ushort)ReadClampedLong(state.CondAchievementEdit, cr.Achievement, 0, ushort.MaxValue)
                    : cr.Achievement;
                byte loyalty = cr.CanEditLoyalty
                    ? (byte)ReadClampedLong(state.CondLoyaltyEdit, cr.Loyalty, 0, 100)
                    : cr.Loyalty;
                byte sp = cr.CanEditStrategyPoint
                    ? (byte)ReadClampedLong(state.CondStrategyEdit, cr.StrategyPoint, 0, cr.StrategyPointMax)
                    : cr.StrategyPoint;
                byte ap = cr.CanEditActPoint
                    ? (byte)ReadClampedLong(state.CondActPointEdit, cr.ActPoint, 0, byte.MaxValue)
                    : cr.ActPoint;
                uint money = cr.CanEditMoney
                    ? (uint)ReadClampedLong(state.CondMoneyEdit, cr.Money, 0, 9_999_999)
                    : cr.Money;
                state.OnApply(new ConditionEditResult(cr, ach, loyalty, sp, ap, money));
                break;
            }
            case DialogMode.Tactic when state.Request is TacticEditRequest tr:
                SyncActiveCategoryAptitudeFromEdit(state);
                state.OnApply(new TacticEditResult(tr, (byte[])state.WorkingLevels.Clone(), (byte[])state.WorkingAptitudes.Clone()));
                break;
            case DialogMode.Skill when state.Request is SkillEditRequest sr:
                SyncActiveCategoryAptitudeFromEdit(state);
                state.OnApply(new SkillEditResult(sr, (byte[])state.WorkingLevels.Clone(), (byte[])state.WorkingAptitudes.Clone()));
                break;
            case DialogMode.Aptitude when state.Request is AptitudeEditRequest ar:
            {
                var values = new byte[11];
                for (int i = 0; i < 11; i++)
                    values[i] = (byte)ReadClampedLong(state.AptitudeEdits[i], ar.Values[i], 0, byte.MaxValue);
                state.OnApply(new AptitudeEditResult(ar, values));
                break;
            }
        }
    }

    private static long ReadClampedLong(nint editHwnd, long fallback, long min, long max)
    {
        if (editHwnd == 0)
            return Math.Clamp(fallback, min, max);

        char* buf = stackalloc char[24];
        int len = GetWindowTextW(editHwnd, buf, 24);
        if (len <= 0)
            return min;

        string text = new string(buf, 0, len).Trim();
        if (text.Length == 0)
            return min;

        if (!long.TryParse(text, out long parsed))
            return Math.Clamp(fallback, min, max);

        return Math.Clamp(parsed, min, max);
    }

    private static void CleanupGdiAndClearState(ActiveState state)
    {
        if (state.FontNormal != 0) { DeleteObject(state.FontNormal); state.FontNormal = 0; }
        if (state.FontBold != 0) { DeleteObject(state.FontBold); state.FontBold = 0; }
        if (state.FontSmall != 0) { DeleteObject(state.FontSmall); state.FontSmall = 0; }
        if (state.BgBrush != 0) { DeleteObject(state.BgBrush); state.BgBrush = 0; }
        if (state.EditBrush != 0) { DeleteObject(state.EditBrush); state.EditBrush = 0; }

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
    private static extern bool EnableWindow(nint hWnd, [MarshalAs(UnmanagedType.Bool)] bool bEnable);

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
