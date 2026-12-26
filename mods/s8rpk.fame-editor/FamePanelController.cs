namespace S8FameEditor;

// Keeps the original fame area untouched except for a single small "편집" button next to the "명성" title.
// Opens a lightweight non-blurred Win32 popup dialog and applies confirmed edits on the game UI thread.
internal sealed unsafe class FamePanelController
{
    private const int TextLayerStartIndex = 5;    // InfoFameLayout::UIMAKER_LAYER::LAYER_TEXT_0
    private const int TextLayerEndIndex = 15;     // InfoFameLayout::UIMAKER_LAYER::LAYER_TEXT_10
    private const int MaxAttachAttempts = 30;
    private const int MaxClickDiagLogs = 8;
    private const int HoverGoldPalette = 14;      // Native gold font color property (matches family-info)

    private const int EditButtonWidth = 56;
    private const int MinEditButtonHeight = 24;
    private const int EditHitPadX = 6;
    private const int EditHitPadY = 4;

    private readonly record struct PaneRect(float Left, float Top, float Right, float Bottom)
    {
        public bool Contains(float x, float y) => x >= Left && x < Right && y >= Top && y < Bottom;
    }

    private sealed class PanelState
    {
        public required nint FameLayout { get; init; }
        public nint Dialog { get; set; }
        public nint LastPerson { get; set; }
        public ushort LastOfficerId { get; set; }
        public nint EditButtonPane { get; set; }
        public byte[] OriginalEditStyle { get; set; } = [];
        public bool Hovered { get; set; }
        public bool Pressed { get; set; }
        public bool WasLeftDown { get; set; }
        public bool SuppressUntilMouseUp { get; set; }
        public int AttachAttempts { get; set; }
        public bool AttachFailureLogged { get; set; }
        public bool ButtonRectLogged { get; set; }
        public int OperateCount { get; set; }
        public int ClickDiagCount { get; set; }
    }

    private readonly NativeFameBridge bridge;
    private readonly Action<string> log;
    private readonly FameEditDialog popupDialog;
    private readonly Dictionary<nint, PanelState> panels = [];

    private readonly object applyLock = new();
    private FameEditResult? pendingApply;

    public FamePanelController(NativeFameBridge bridge, Action<string> log)
    {
        this.bridge = bridge;
        this.log = log;
        popupDialog = new FameEditDialog(log);
    }

    public void OnLayoutOperate(nint fameLayout)
    {
        if (!bridge.HasLiveWorldRoot() || !bridge.TryFindPersonDialog(fameLayout, out nint dialog))
            return;

        if (!panels.TryGetValue(fameLayout, out var state))
        {
            state = new PanelState { FameLayout = fameLayout, Dialog = dialog };
            panels[fameLayout] = state;
        }
        else
        {
            state.Dialog = dialog;
        }

        // Always drain confirmed popup edits on the game UI thread first.
        DrainPendingApply(state);

        state.OperateCount++;
        nint person = bridge.GetDisplayedPerson(dialog, out string personSource);
        ushort officerId = person != 0 ? bridge.GetOfficerId(person) : (ushort)0;

        if (state.OperateCount is 1 or 60)
            LogOperateSnapshot(state, personSource, officerId);

        if (person == 0 || officerId == 0)
        {
            SetHovered(state, false);
            state.Pressed = false;
            return;
        }

        if (state.LastPerson != person || state.LastOfficerId != officerId)
        {
            SetHovered(state, false);
            state.Pressed = false;
            state.LastPerson = person;
            state.LastOfficerId = officerId;
        }

        if (state.EditButtonPane == 0)
        {
            TryAttachEditButton(state);
            if (state.EditButtonPane == 0)
                return;
        }

        if (!state.ButtonRectLogged)
            LogEditButtonRect(state);

        bool down = bridge.IsLeftMouseDown();

        if (popupDialog.IsOpen)
        {
            SetHovered(state, false);
            state.Pressed = false;
            state.SuppressUntilMouseUp = true;
            state.WasLeftDown = down;
            return;
        }

        bool shown = bridge.IsControlShown(fameLayout);
        bool hasCursor = bridge.TryGetGameCursor(out float cx, out float cy);

        if (!shown || !hasCursor)
        {
            SetHovered(state, false);
            state.Pressed = false;
            state.WasLeftDown = down;
            return;
        }

        bool inside = TryGetEditButtonScreenRect(state, out var rect) && rect.Contains(cx, cy);
        SetHovered(state, inside);

        bool wasDown = state.WasLeftDown;
        state.WasLeftDown = down;

        if (wasDown != down && state.ClickDiagCount < MaxClickDiagLogs)
        {
            state.ClickDiagCount++;
            log($"편집 버튼 클릭 진단({(down ? "DOWN" : "UP")}): cursor=({cx:0},{cy:0}), shown={shown}, inside={inside}, officer={officerId}");
        }

        if (state.SuppressUntilMouseUp)
        {
            if (!down)
                state.SuppressUntilMouseUp = false;
            state.Pressed = false;
            return;
        }

        if (!wasDown && down)
        {
            state.Pressed = inside;
            return;
        }

        if (wasDown && !down)
        {
            bool wasPressed = state.Pressed;
            state.Pressed = false;

            if (wasPressed && inside)
                OpenEditDialog(state, person, officerId);
        }
    }

    public void OnLayoutDestroy(nint fameLayout)
    {
        if (panels.Remove(fameLayout))
        {
            lock (applyLock)
            {
                if (pendingApply?.Request.FameLayout == fameLayout)
                    pendingApply = null;
            }
            popupDialog.CloseIfOpen();
        }
    }

    public void OnSessionEnded()
    {
        lock (applyLock)
            pendingApply = null;

        popupDialog.CloseIfOpen();

        foreach (var state in panels.Values)
        {
            SetHovered(state, false);
            state.Pressed = false;
            state.LastPerson = 0;
            state.LastOfficerId = 0;
        }
    }

    public void CleanupAllForUnload()
    {
        lock (applyLock)
            pendingApply = null;

        popupDialog.CloseIfOpen();

        foreach (var state in panels.Values)
        {
            SetHovered(state, false);
            state.Pressed = false;
            if (state.EditButtonPane != 0)
            {
                bridge.SetPaneVisible(state.EditButtonPane, false);
                state.EditButtonPane = 0;
            }
        }
        panels.Clear();
    }

    private void EnqueueApply(FameEditResult result)
    {
        lock (applyLock)
            pendingApply = result;
    }

    private void DrainPendingApply(PanelState state)
    {
        FameEditResult? result;
        lock (applyLock)
        {
            if (pendingApply == null || pendingApply.Request.FameLayout != state.FameLayout)
                return;

            result = pendingApply;
            pendingApply = null;
        }

        var req = result.Request;
        if (!bridge.HasLiveWorldRoot())
            return;

        nint currentPerson = bridge.GetDisplayedPerson(state.Dialog, out _);
        ushort currentOfficerId = currentPerson != 0 ? bridge.GetOfficerId(currentPerson) : (ushort)0;
        if (currentPerson != req.Person || currentOfficerId != req.OfficerId)
        {
            log($"대상 무장 변경으로 명성 적용 취소: expected={req.OfficerId}, actual={currentOfficerId}");
            return;
        }

        ushort beforeM = bridge.GetFame(req.Person, FameKind.Martial);
        ushort beforeC = bridge.GetFame(req.Person, FameKind.Civil);
        ushort beforeI = bridge.GetFame(req.Person, FameKind.Infamy);

        bridge.SetFame(req.Person, FameKind.Martial, result.Martial);
        bridge.SetFame(req.Person, FameKind.Civil, result.Civil);
        bridge.SetFame(req.Person, FameKind.Infamy, result.Infamy);

        ushort afterM = bridge.GetFame(req.Person, FameKind.Martial);
        ushort afterC = bridge.GetFame(req.Person, FameKind.Civil);
        ushort afterI = bridge.GetFame(req.Person, FameKind.Infamy);

        bridge.RefreshFameLayout(state.FameLayout, req.Person);

        log($"명성 적용 완료: officer={req.OfficerId}({req.OfficerName}), 무명 {beforeM}->{afterM}, 문명 {beforeC}->{afterC}, 악명 {beforeI}->{afterI}");
    }

    private void OpenEditDialog(PanelState state, nint person, ushort officerId)
    {
        SetHovered(state, false);
        state.SuppressUntilMouseUp = true;

        ushort martial = bridge.GetFame(person, FameKind.Martial);
        ushort civil = bridge.GetFame(person, FameKind.Civil);
        ushort infamy = bridge.GetFame(person, FameKind.Infamy);
        string officerName = bridge.ReadOfficerName(person);
        bridge.TryGetGameWindowHandle(out nint ownerHwnd);

        var request = new FameEditRequest(
            state.FameLayout,
            state.Dialog,
            person,
            officerId,
            officerName,
            martial,
            civil,
            infamy,
            ownerHwnd);

        if (popupDialog.Open(request, EnqueueApply))
            log($"명성 편집 팝업 열기: officer={officerId}({officerName}), 무명={martial}, 문명={civil}, 악명={infamy}");
    }

    private void TryAttachEditButton(PanelState state)
    {
        if (state.AttachAttempts >= MaxAttachAttempts && state.AttachAttempts % MaxAttachAttempts != 0)
        {
            state.AttachAttempts++;
            return;
        }

        state.AttachAttempts++;

        if (!bridge.TryGetLayoutPanes(state.FameLayout, out nint* panes, out int count))
            return;

        nint rootPane = bridge.GetLayoutRootPane(state.FameLayout);
        float rootX = 0f, rootY = 0f;
        if (rootPane == 0 || !bridge.TryGetPaneAbsPos(rootPane, out rootX, out rootY))
            return;

        int start = TextLayerStartIndex;
        int end = Math.Min(count - 1, TextLayerEndIndex);
        if (end < start)
            return;

        var textPanes = new List<(int Index, nint Pane, string Text, float X, float Y, int W, int H)>(end - start + 1);
        for (int i = start; i <= end; i++)
        {
            nint pane = panes[i];
            if (!NativeFameBridge.IsPlausiblePtr(pane))
                continue;

            string text = bridge.ReadPaneText(pane).Trim();
            float px = 0f, py = 0f;
            if (!bridge.TryGetPaneAbsPos(pane, out px, out py))
                continue;

            bridge.GetPaneSize(pane, out int w, out int h);
            textPanes.Add((i, pane, text, px, py, w, h));
        }

        // Find the "명성" header pane (excluding "중시명성").
        var header = textPanes.FirstOrDefault(tp => IsFameTitleText(tp.Text));
        if (header.Pane == 0)
        {
            var martialLabel = textPanes.FirstOrDefault(tp => IsMartialLabelText(tp.Text));
            if (martialLabel.Pane != 0)
                header = textPanes.FirstOrDefault(tp => tp.Index == TextLayerStartIndex && tp.Y < martialLabel.Y);
        }

        if (header.Pane == 0)
        {
            if (state.AttachAttempts >= MaxAttachAttempts && !state.AttachFailureLogged)
            {
                state.AttachFailureLogged = true;
                var summary = string.Join(", ", textPanes.Select(p => $"[{p.Index}]='{p.Text}'@({p.X - rootX:0},{p.Y - rootY:0},{p.W}x{p.H})"));
                log($"명성 제목 칸 탐색 실패: {summary}");
            }
            return;
        }

        int headerLocalX = (int)MathF.Round(header.X - rootX);
        int headerLocalY = (int)MathF.Round(header.Y - rootY);
        int rightEdge = headerLocalX + Math.Max(header.W, 286);

        foreach (var tp in textPanes)
        {
            if (tp.Index != header.Index && LooksLikeNumberText(tp.Text))
            {
                int candRight = (int)MathF.Round(tp.X - rootX) + Math.Max(tp.W, 0);
                if (candRight > rightEdge)
                    rightEdge = candRight;
            }
        }

        int btnW = EditButtonWidth;
        int btnH = Math.Max(MinEditButtonHeight, header.H);
        int btnLocalX = Math.Max(headerLocalX + 76, rightEdge - btnW);
        int btnLocalY = headerLocalY;

        nint styleSource = textPanes.FirstOrDefault(tp => IsMartialLabelText(tp.Text)).Pane;
        if (styleSource == 0)
            styleSource = header.Pane;

        nint btnPane = bridge.CreateEditButtonPane(state.FameLayout, btnLocalX, btnLocalY, btnW, btnH, styleSource, "편집");
        if (btnPane == 0)
            return;

        state.EditButtonPane = btnPane;
        state.OriginalEditStyle = bridge.SaveFontBlock(btnPane);

        log($"명성 편집 버튼 연결: header=[{header.Index}]='{header.Text}'@({headerLocalX},{headerLocalY},{header.W}x{header.H}), editBtn=({btnLocalX},{btnLocalY},{btnW}x{btnH}), pane=0x{btnPane:X}");
    }

    private bool TryGetEditButtonScreenRect(PanelState state, out PaneRect rect)
    {
        rect = default;
        if (state.EditButtonPane == 0)
            return false;

        if (!bridge.TryGetLayoutScreenOrigin(state.FameLayout, out float layoutX, out float layoutY, out float rootX, out float rootY, out _))
            return false;

        float bx = 0f, by = 0f;
        if (!bridge.TryGetPaneAbsPos(state.EditButtonPane, out bx, out by))
            return false;

        bridge.GetPaneSize(state.EditButtonPane, out int bw, out int bh);
        if (bw <= 0 || bh <= 0)
            return false;

        float sx = layoutX + (bx - rootX);
        float sy = layoutY + (by - rootY);
        rect = new PaneRect(sx - EditHitPadX, sy - EditHitPadY, sx + bw + EditHitPadX, sy + bh + EditHitPadY);
        return true;
    }

    private void SetHovered(PanelState state, bool hovered)
    {
        if (state.Hovered == hovered)
            return;

        state.Hovered = hovered;
        if (state.EditButtonPane == 0)
            return;

        if (hovered)
            bridge.SetPaneFontColor(state.EditButtonPane, HoverGoldPalette);
        else
            bridge.RestoreFontBlock(state.EditButtonPane, state.OriginalEditStyle);
    }

    private void LogOperateSnapshot(PanelState state, string personSource, ushort officerId)
    {
        bool shown = bridge.IsControlShown(state.FameLayout);
        nint parent = bridge.GetControlParent(state.FameLayout);
        bool parentShown = parent != 0 && bridge.IsControlShown(parent);
        uint status = bridge.GetControlStatusFlags(state.FameLayout);
        bool viewOk = bridge.TryWalkControlViewPos(state.FameLayout, out float viewX, out float viewY);
        bool prepOk = bridge.TryWalkLayoutPreparePos(state.FameLayout, out float prepX, out float prepY);
        nint rootPane = bridge.GetLayoutRootPane(state.FameLayout);
        float rootX = 0f, rootY = 0f;
        bool rootOk = rootPane != 0 && bridge.TryGetPaneAbsPos(rootPane, out rootX, out rootY);
        log($"Operate#{state.OperateCount}: shown={shown}, parentShown={parentShown}, status=0x{status:X8}, person={personSource}/{officerId}, walkView={(viewOk ? $"({viewX:0},{viewY:0})" : "fail")}, walkPrep={(prepOk ? $"({prepX:0},{prepY:0})" : "fail")}, rootAbs={(rootOk ? $"({rootX:0},{rootY:0})" : "fail")}");
    }

    private void LogEditButtonRect(PanelState state)
    {
        state.ButtonRectLogged = true;
        if (!bridge.TryGetLayoutScreenOrigin(state.FameLayout, out float layoutX, out float layoutY, out float rootX, out float rootY, out string originSource))
        {
            log($"편집 버튼 화면 좌표 변환 실패: origin={originSource}");
            return;
        }

        if (TryGetEditButtonScreenRect(state, out var rect))
            log($"편집 버튼 화면 영역({originSource}, origin=({layoutX:0},{layoutY:0}), root=({rootX:0},{rootY:0})): ({rect.Left:0},{rect.Top:0})-({rect.Right:0},{rect.Bottom:0})");
        else
            log($"편집 버튼 화면 영역 조회 실패: origin={originSource}");
    }

    private static bool IsFameTitleText(string text)
    {
        if (text.Contains("중시", StringComparison.Ordinal) ||
            text.Contains("重視", StringComparison.Ordinal) ||
            text.Contains("valued", StringComparison.OrdinalIgnoreCase))
            return false;

        return text is "명성" or "名声" or "名聲" or "Fame";
    }

    private static bool IsMartialLabelText(string text) =>
        text is "무명" or "武名" or "Martial";

    private static bool LooksLikeNumberText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        bool hasDigit = false;
        foreach (char c in text)
        {
            if (c is >= '0' and <= '9')
                hasDigit = true;
            else if (c is not (',' or ' '))
                return false;
        }

        return hasDigit;
    }
}
