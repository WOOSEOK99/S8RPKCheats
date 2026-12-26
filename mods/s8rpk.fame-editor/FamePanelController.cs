using S8.Scripting;

namespace S8FameEditor;

internal sealed unsafe class FamePanelController
{
    private const int TextLayerStartIndex = 5;    // InfoFameLayout::UIMAKER_LAYER::LAYER_TEXT_0
    private const int TextLayerEndIndex = 15;     // InfoFameLayout::UIMAKER_LAYER::LAYER_TEXT_10
    private const int MaxResolveAttempts = 30;
    private const int HoverGoldPalette = 14;      // Native gold font color property (matches family-info)
    private const int DefaultResetWidth = 44;
    private const int MinResetHeight = 22;
    private const int MinValueHitPaddingY = 2;
    private const int HitGap = 4;

    private enum HitKind : byte
    {
        None = 0,
        Value = 1,
        Reset = 2,
    }

    private readonly record struct HitTarget(HitKind Kind, FameKind Fame)
    {
        public static readonly HitTarget None = new(HitKind.None, FameKind.Martial);
    }

    private readonly record struct PaneRect(float Left, float Top, float Right, float Bottom)
    {
        public bool Contains(float x, float y) => x >= Left && x < Right && y >= Top && y < Bottom;
    }

    private sealed class FameRow
    {
        public required FameKind Kind { get; init; }
        public required nint LabelPane { get; init; }
        public required nint ValuePane { get; init; }
        public required nint ResetPane { get; init; }
        public byte[] OriginalValueStyle { get; set; } = [];
        public byte[] OriginalResetStyle { get; set; } = [];
    }

    private sealed class PanelState
    {
        public required nint FameLayout { get; init; }
        public nint Dialog { get; set; }
        public nint LastPerson { get; set; }
        public ushort LastOfficerId { get; set; }
        public bool RowsResolved { get; set; }
        public int ResolveAttempts { get; set; }
        public bool ResolveFailureLogged { get; set; }
        public List<FameRow> Rows { get; } = new(3);
        public HitTarget Hovered { get; set; } = HitTarget.None;
        public HitTarget Pressed { get; set; } = HitTarget.None;
        public bool WasLeftDown { get; set; }
        public bool SuppressUntilMouseUp { get; set; }
    }

    private sealed record PendingEdit(
        long Token,
        nint FameLayout,
        nint Dialog,
        nint Person,
        ushort OfficerId,
        FameKind Kind,
        ushort OriginalValue);

    private readonly NativeFameBridge bridge;
    private readonly Action<string> log;
    private readonly Dictionary<nint, PanelState> panels = [];
    private PendingEdit? activeEdit;
    private long nextToken;

    public bool HasActiveEdit => activeEdit != null;

    public FamePanelController(NativeFameBridge bridge, Action<string> log)
    {
        this.bridge = bridge;
        this.log = log;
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

        nint person = bridge.GetFocusedPerson(dialog);
        ushort officerId = person != 0 ? bridge.GetOfficerId(person) : (ushort)0;

        if (person == 0 || officerId == 0)
        {
            ClearHoverAndPressed(state);
            return;
        }

        if (state.LastPerson != person || state.LastOfficerId != officerId)
        {
            ClearHoverAndPressed(state);
            state.LastPerson = person;
            state.LastOfficerId = officerId;
            if (state.RowsResolved)
                RefreshSavedStyles(state);
        }

        if (!state.RowsResolved)
        {
            TryResolveAndAttachRows(state);
            if (!state.RowsResolved)
                return;
        }

        bool down = bridge.IsLeftMouseDown();

        if (activeEdit != null || !bridge.IsControlShown(fameLayout) || !bridge.TryGetGameCursor(out float cx, out float cy))
        {
            ClearHoverAndPressed(state);
            state.WasLeftDown = down;
            return;
        }

        HitTarget hovered = HitTest(state, cx, cy);
        UpdateHoverVisual(state, hovered);

        bool wasDown = state.WasLeftDown;
        state.WasLeftDown = down;

        if (state.SuppressUntilMouseUp)
        {
            if (!down)
                state.SuppressUntilMouseUp = false;
            state.Pressed = HitTarget.None;
            return;
        }

        if (!wasDown && down)
        {
            state.Pressed = hovered;
            return;
        }

        if (wasDown && !down)
        {
            HitTarget pressed = state.Pressed;
            state.Pressed = HitTarget.None;

            if (pressed.Kind != HitKind.None && pressed == hovered)
                HandleClick(state, person, officerId, pressed);
        }
    }

    public void OnCalculatorCompleted(long token, bool accepted, int value)
    {
        var edit = activeEdit;
        if (edit == null || edit.Token != token)
            return;

        activeEdit = null;

        bool layoutAlive = panels.TryGetValue(edit.FameLayout, out var state);
        if (layoutAlive && state != null)
        {
            state.SuppressUntilMouseUp = true;
            state.WasLeftDown = true;
            state.Pressed = HitTarget.None;
            ClearHoverAndPressed(state);

            bridge.SetDialogInputEnabled(edit.Dialog, true);
        }

        if (!accepted || !layoutAlive || !bridge.HasLiveWorldRoot())
        {
            if (!accepted)
                log($"명성 입력 취소: officer={edit.OfficerId}, kind={KindLabel(edit.Kind)}, keep={edit.OriginalValue}");
            return;
        }

        nint currentPerson = bridge.GetFocusedPerson(edit.Dialog);
        ushort currentOfficerId = currentPerson != 0 ? bridge.GetOfficerId(currentPerson) : (ushort)0;
        if (currentPerson != edit.Person || currentOfficerId != edit.OfficerId)
        {
            log($"대상 무장 변경으로 명성 적용 취소: expected={edit.OfficerId}, actual={currentOfficerId}");
            return;
        }

        ushort clamped = (ushort)Math.Clamp(value, ushort.MinValue, ushort.MaxValue);
        bridge.SetFame(edit.Person, edit.Kind, clamped);
        ushort verified = bridge.GetFame(edit.Person, edit.Kind);
        bridge.RefreshFameLayout(edit.FameLayout, edit.Person);

        if (state != null)
            RefreshSavedStyles(state);

        log($"명성 변경 완료: officer={edit.OfficerId}, kind={KindLabel(edit.Kind)}, {edit.OriginalValue} -> {verified}");
    }

    public void OnLayoutDestroy(nint fameLayout)
    {
        if (panels.Remove(fameLayout, out var state))
            state.Rows.Clear();

        if (activeEdit?.FameLayout == fameLayout)
            activeEdit = null;
    }

    public void OnSessionEnded()
    {
        activeEdit = null;
        foreach (var state in panels.Values)
        {
            ClearHoverAndPressed(state);
            state.LastPerson = 0;
            state.LastOfficerId = 0;
        }
    }

    public void CleanupAllForUnload()
    {
        activeEdit = null;
        foreach (var state in panels.Values)
        {
            ClearHoverAndPressed(state);
            foreach (var row in state.Rows)
            {
                if (row.ResetPane != 0)
                    bridge.SetPaneVisible(row.ResetPane, false);
            }
            state.Rows.Clear();
        }
        panels.Clear();
    }

    private void HandleClick(PanelState state, nint person, ushort officerId, HitTarget target)
    {
        if (target.Kind == HitKind.Reset)
        {
            ushort current = bridge.GetFame(person, target.Fame);
            if (current == 0)
                return;

            ClearHoverAndPressed(state);
            bridge.SetFame(person, target.Fame, 0);
            ushort verified = bridge.GetFame(person, target.Fame);
            bridge.RefreshFameLayout(state.FameLayout, person);
            RefreshSavedStyles(state);
            log($"명성 초기화: officer={officerId}, kind={KindLabel(target.Fame)}, {current} -> {verified}");
            return;
        }

        if (target.Kind == HitKind.Value)
            BeginCalculatorEdit(state, person, officerId, target.Fame);
    }

    private void BeginCalculatorEdit(PanelState state, nint person, ushort officerId, FameKind kind)
    {
        ushort current = bridge.GetFame(person, kind);
        long token = ++nextToken;

        ClearHoverAndPressed(state);
        state.SuppressUntilMouseUp = true;

        var edit = new PendingEdit(token, state.FameLayout, state.Dialog, person, officerId, kind, current);
        activeEdit = edit;

        try
        {
            bridge.SetDialogInputEnabled(state.Dialog, false);
            if (!bridge.OpenCalculatorDialog(current, ushort.MinValue, ushort.MaxValue, token))
            {
                activeEdit = null;
                bridge.SetDialogInputEnabled(state.Dialog, true);
                log($"숫자 입력창 열기 실패: officer={officerId}, kind={KindLabel(kind)}");
            }
        }
        catch (Exception e)
        {
            activeEdit = null;
            try { bridge.SetDialogInputEnabled(state.Dialog, true); } catch { }
            log($"숫자 입력창 호출 오류: {e.Message}");
        }
    }

    private void TryResolveAndAttachRows(PanelState state)
    {
        if (state.ResolveAttempts >= MaxResolveAttempts)
            return;

        state.ResolveAttempts++;

        if (!bridge.TryGetLayoutPanes(state.FameLayout, out nint* panes, out int count))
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
            if (!bridge.TryGetPaneAbsPos(pane, out float x, out float y))
                continue;

            bridge.GetPaneSize(pane, out int w, out int h);
            textPanes.Add((i, pane, text, x, y, w, h));
        }

        var labels = new Dictionary<FameKind, (int Index, nint Pane, string Text, float X, float Y, int W, int H)>();
        var labelPaneSet = new HashSet<nint>();

        foreach (var tp in textPanes)
        {
            if (IsValuedFameText(tp.Text))
                continue;

            if (TryClassifyLabel(tp.Text, out FameKind kind) && !labels.ContainsKey(kind))
            {
                labels[kind] = tp;
                labelPaneSet.Add(tp.Pane);
            }
        }

        if (labels.Count < 3)
        {
            if (state.ResolveAttempts >= MaxResolveAttempts && !state.ResolveFailureLogged)
            {
                state.ResolveFailureLogged = true;
                var summary = string.Join(", ", textPanes.Select(p => $"[{p.Index}]='{p.Text}'@({p.X:0},{p.Y:0},{p.W}x{p.H})"));
                log($"명성 라벨 탐색 실패 (found={labels.Count}/3): {summary}");
            }
            return;
        }

        var matched = new List<(FameKind Kind, (int Index, nint Pane, string Text, float X, float Y, int W, int H) Label, (int Index, nint Pane, string Text, float X, float Y, int W, int H) Value)>(3);
        foreach (var kind in new[] { FameKind.Martial, FameKind.Civil, FameKind.Infamy })
        {
            var lbl = labels[kind];
            var valueCandidate = textPanes
                .Where(tp => !labelPaneSet.Contains(tp.Pane)
                             && Math.Abs(tp.Y - lbl.Y) <= 14f
                             && tp.X > lbl.X
                             && LooksLikeNumberText(tp.Text))
                .OrderBy(tp => tp.X - lbl.X)
                .FirstOrDefault();

            if (valueCandidate.Pane == 0)
            {
                if (state.ResolveAttempts >= MaxResolveAttempts && !state.ResolveFailureLogged)
                {
                    state.ResolveFailureLogged = true;
                    var summary = string.Join(", ", textPanes.Select(p => $"[{p.Index}]='{p.Text}'@({p.X:0},{p.Y:0},{p.W}x{p.H})"));
                    log($"명성 값 칸 매칭 실패 (kind={KindLabel(kind)}): {summary}");
                }
                return;
            }

            matched.Add((kind, lbl, valueCandidate));
        }

        nint rootPane = bridge.GetLayoutRootPane(state.FameLayout);
        float rootX = 0f, rootY = 0f;
        if (rootPane == 0 || !bridge.TryGetPaneAbsPos(rootPane, out rootX, out rootY))
        {
            if (state.ResolveAttempts >= MaxResolveAttempts && !state.ResolveFailureLogged)
            {
                state.ResolveFailureLogged = true;
                log("InfoFameLayout 루트 좌표 조회 실패.");
            }
            return;
        }

        state.Rows.Clear();
        foreach (var (kind, lbl, val) in matched)
        {
            int labelLocalX = (int)MathF.Round(lbl.X - rootX);
            int labelLocalY = (int)MathF.Round(lbl.Y - rootY);
            int valueLocalX = (int)MathF.Round(val.X - rootX);
            int valueLocalY = (int)MathF.Round(val.Y - rootY);

            int resetH = Math.Max(MinResetHeight, Math.Max(lbl.H, val.H));
            int resetW = DefaultResetWidth;
            int gapStart = labelLocalX + Math.Max(lbl.W, 0) + HitGap;
            int gapEnd = valueLocalX - HitGap;

            int resetLocalX;
            if (gapEnd - gapStart >= resetW)
                resetLocalX = gapEnd - resetW;
            else
                resetLocalX = Math.Max(labelLocalX + 4, valueLocalX - resetW - HitGap);

            int resetLocalY = valueLocalY;

            nint resetPane = bridge.CreateResetTextPane(state.FameLayout, resetLocalX, resetLocalY, resetW, resetH, val.Pane);
            var row = new FameRow
            {
                Kind = kind,
                LabelPane = lbl.Pane,
                ValuePane = val.Pane,
                ResetPane = resetPane,
                OriginalValueStyle = bridge.SaveFontBlock(val.Pane),
                OriginalResetStyle = resetPane != 0 ? bridge.SaveFontBlock(resetPane) : [],
            };
            state.Rows.Add(row);

            log($"명성 행 연결: {KindLabel(kind)} label=[{lbl.Index}]@({labelLocalX},{labelLocalY},{lbl.W}x{lbl.H}) value=[{val.Index}]@({valueLocalX},{valueLocalY},{val.W}x{val.H}) reset=({resetLocalX},{resetLocalY},{resetW}x{resetH}) pane=0x{resetPane:X}");
        }

        state.RowsResolved = true;
    }

    private HitTarget HitTest(PanelState state, float cursorX, float cursorY)
    {
        foreach (var row in state.Rows)
        {
            float resetRight = float.MinValue;
            if (row.ResetPane != 0 && TryGetPaneRect(row.ResetPane, MinValueHitPaddingY, out var resetRect))
            {
                resetRight = resetRect.Right;
                if (resetRect.Contains(cursorX, cursorY))
                    return new HitTarget(HitKind.Reset, row.Kind);
            }

            if (TryGetPaneRect(row.ValuePane, MinValueHitPaddingY, out var valueRect))
            {
                if (resetRight > float.MinValue && valueRect.Left < resetRight + HitGap)
                    valueRect = valueRect with { Left = resetRight + HitGap };

                if (valueRect.Contains(cursorX, cursorY))
                    return new HitTarget(HitKind.Value, row.Kind);
            }
        }

        return HitTarget.None;
    }

    private bool TryGetPaneRect(nint pane, float padY, out PaneRect rect)
    {
        rect = default;
        if (!bridge.TryGetPaneAbsPos(pane, out float x, out float y))
            return false;

        bridge.GetPaneSize(pane, out int w, out int h);
        if (w <= 0 || h <= 0)
            return false;

        rect = new PaneRect(x, y - padY, x + w, y + h + padY);
        return true;
    }

    private void UpdateHoverVisual(PanelState state, HitTarget next)
    {
        if (state.Hovered == next)
            return;

        RestoreTargetStyle(state, state.Hovered);
        state.Hovered = next;
        ApplyHoverStyle(state, next);
    }

    private void ClearHoverAndPressed(PanelState state)
    {
        RestoreTargetStyle(state, state.Hovered);
        state.Hovered = HitTarget.None;
        state.Pressed = HitTarget.None;
    }

    private void RefreshSavedStyles(PanelState state)
    {
        foreach (var row in state.Rows)
        {
            row.OriginalValueStyle = bridge.SaveFontBlock(row.ValuePane);
            if (row.ResetPane != 0)
                row.OriginalResetStyle = bridge.SaveFontBlock(row.ResetPane);
        }
    }

    private void RestoreTargetStyle(PanelState state, HitTarget target)
    {
        if (target.Kind == HitKind.None)
            return;

        var row = FindRow(state, target.Fame);
        if (row == null)
            return;

        if (target.Kind == HitKind.Value)
            bridge.RestoreFontBlock(row.ValuePane, row.OriginalValueStyle);
        else if (target.Kind == HitKind.Reset && row.ResetPane != 0)
            bridge.RestoreFontBlock(row.ResetPane, row.OriginalResetStyle);
    }

    private void ApplyHoverStyle(PanelState state, HitTarget target)
    {
        if (target.Kind == HitKind.None)
            return;

        var row = FindRow(state, target.Fame);
        if (row == null)
            return;

        nint pane = target.Kind == HitKind.Value ? row.ValuePane : row.ResetPane;
        if (pane != 0)
            bridge.SetPaneFontColor(pane, HoverGoldPalette);
    }

    private static FameRow? FindRow(PanelState state, FameKind kind)
    {
        foreach (var row in state.Rows)
        {
            if (row.Kind == kind)
                return row;
        }
        return null;
    }

    private static bool IsValuedFameText(string text) =>
        text.Contains("중시", StringComparison.Ordinal) ||
        text.Contains("重視", StringComparison.Ordinal) ||
        text.Contains("valued", StringComparison.OrdinalIgnoreCase);

    private static bool TryClassifyLabel(string text, out FameKind kind)
    {
        switch (text)
        {
            case "무명":
            case "武名":
            case "Martial":
                kind = FameKind.Martial;
                return true;
            case "문명":
            case "文名":
            case "Civil":
                kind = FameKind.Civil;
                return true;
            case "악명":
            case "悪名":
            case "惡名":
            case "Infamy":
            case "Notoriety":
                kind = FameKind.Infamy;
                return true;
            default:
                kind = default;
                return false;
        }
    }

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

    private static string KindLabel(FameKind kind) => kind switch
    {
        FameKind.Martial => "무명",
        FameKind.Civil => "문명",
        FameKind.Infamy => "악명",
        _ => kind.ToString(),
    };
}
