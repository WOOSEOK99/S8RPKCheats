namespace S8FameEditor;

// Manages small native "편집"/"소양" header buttons on the 5 verified officer detail layouts
// and opens lightweight non-blurred Win32 popup dialogs that apply changes on the game UI thread.
internal sealed unsafe class FamePanelController
{
    private const int FameTextLayerStartIndex = 5;    // InfoFameLayout::UIMAKER_LAYER::LAYER_TEXT_0
    private const int FameTextLayerEndIndex = 15;     // InfoFameLayout::UIMAKER_LAYER::LAYER_TEXT_10
    private const int MaxAttachAttempts = 30;
    private const int MaxClickDiagLogs = 8;
    private const int HoverGoldPalette = 14;          // Native gold font color property (matches family-info)

    private const string EditButtonLabel = "[편집]";
    private const int EditButtonWidth = 68;
    private const int MinEditButtonHeight = 24;
    private const int BracketButtonWidth = 84;
    private const int BracketButtonMinHeight = 32;
    private const int EditHitPadX = 6;
    private const int EditHitPadY = 4;

    private enum ButtonAction : byte
    {
        EditFame = 0,
        EditParams = 1,
        EditCondition = 2,
        EditTactics = 3,
        EditSkills = 4,
        EditAptitude = 5,
    }

    private readonly record struct PaneRect(float Left, float Top, float Right, float Bottom)
    {
        public bool Contains(float x, float y) => x >= Left && x < Right && y >= Top && y < Bottom;
        public bool Intersects(PaneRect other) =>
            Left < other.Right && Right > other.Left && Top < other.Bottom && Bottom > other.Top;
    }

    private sealed class ButtonSlot
    {
        public required ButtonAction Action { get; init; }
        public required string Label { get; init; }
        public nint Pane { get; set; }
        public byte[] OriginalStyle { get; set; } = [];
        public bool Hovered { get; set; }
        public bool Pressed { get; set; }
    }

    private sealed class PanelState
    {
        public required EditorSection Section { get; init; }
        public required nint Layout { get; init; }
        public nint Dialog { get; set; }
        public nint LastPerson { get; set; }
        public ushort LastOfficerId { get; set; }
        public List<ButtonSlot> Buttons { get; } = [];
        public bool WasLeftDown { get; set; }
        public bool SuppressUntilMouseUp { get; set; }
        public int AttachAttempts { get; set; }
        public bool AttachFailureLogged { get; set; }
        public bool ButtonRectLogged { get; set; }
        public int OperateCount { get; set; }
        public int ClickDiagCount { get; set; }
    }

    private readonly NativeFameBridge bridge;
    private readonly Func<ushort> getProtagonistOfficerId;
    private readonly Action<string> log;
    private readonly FameEditDialog popupDialog;
    private readonly OfficerEditDialogHost officerDialogs;
    private readonly HoverTooltipWindow tooltip;
    private readonly Dictionary<nint, PanelState> panels = [];
    private ButtonSlot? activeTooltipOwner;

    private readonly object applyLock = new();
    private FameEditResult? pendingFameApply;
    private object? pendingOfficerApply;

    public FamePanelController(NativeFameBridge bridge, Func<ushort> getProtagonistOfficerId, Action<string> log)
    {
        this.bridge = bridge;
        this.getProtagonistOfficerId = getProtagonistOfficerId;
        this.log = log;
        popupDialog = new FameEditDialog(log);
        officerDialogs = new OfficerEditDialogHost(log);
        tooltip = new HoverTooltipWindow(log);
    }

    public void OnLayoutOperate(EditorSection section, nint layout)
    {
        if (!bridge.HasLiveWorldRoot() || !bridge.TryFindPersonDialog(layout, out nint dialog))
            return;

        if (!panels.TryGetValue(layout, out var state))
        {
            state = new PanelState { Section = section, Layout = layout, Dialog = dialog };
            panels[layout] = state;
        }
        else
        {
            state.Dialog = dialog;
        }

        // Always drain confirmed popup edits on the game UI thread first.
        DrainPendingFameApply(state);
        DrainPendingOfficerApply(state);

        state.OperateCount++;
        nint person = bridge.GetDisplayedPerson(dialog, out string personSource);
        ushort officerId = person != 0 ? bridge.GetOfficerId(person) : (ushort)0;

        if (state.OperateCount is 1 or 60 && section == EditorSection.Fame)
            LogOperateSnapshot(state, personSource, officerId);

        if (person == 0 || officerId == 0)
        {
            ClearButtonHoverAndPress(state);
            return;
        }

        if (state.LastPerson != person || state.LastOfficerId != officerId)
        {
            ClearButtonHoverAndPress(state);
            state.LastPerson = person;
            state.LastOfficerId = officerId;
        }

        if (state.Buttons.Count == 0)
        {
            TryAttachButtons(state);
            if (state.Buttons.Count == 0)
                return;
        }

        if (!state.ButtonRectLogged)
            LogButtonRects(state);

        bool down = bridge.IsLeftMouseDown();

        if (popupDialog.IsOpen || officerDialogs.IsOpen)
        {
            ClearButtonHoverAndPress(state);
            state.SuppressUntilMouseUp = true;
            state.WasLeftDown = down;
            return;
        }

        bool shown = bridge.IsControlShown(layout);
        float cx = 0f, cy = 0f;
        bool hasCursor = bridge.TryGetGameCursor(out cx, out cy);

        if (!shown || !hasCursor)
        {
            ClearButtonHoverAndPress(state);
            state.WasLeftDown = down;
            return;
        }

        ButtonSlot? hoveredSlot = null;
        foreach (var slot in state.Buttons)
        {
            PaneRect rect = default;
            bool hit = TryGetButtonScreenRect(state, slot, out rect) && rect.Contains(cx, cy);
            if (hit && hoveredSlot == null)
                hoveredSlot = slot;
        }

        foreach (var slot in state.Buttons)
            SetHovered(slot, slot == hoveredSlot);

        if (hoveredSlot != null)
        {
            activeTooltipOwner = hoveredSlot;
            nint ownerHwnd = 0;
            bridge.TryGetGameWindowHandle(out ownerHwnd);
            tooltip.Show(GetTooltipText(hoveredSlot.Action), ownerHwnd);
        }
        else if (activeTooltipOwner != null && state.Buttons.Contains(activeTooltipOwner))
        {
            activeTooltipOwner = null;
            tooltip.Hide();
        }

        bool wasDown = state.WasLeftDown;
        state.WasLeftDown = down;

        if (wasDown != down && state.Section == EditorSection.Fame && state.ClickDiagCount < MaxClickDiagLogs)
        {
            state.ClickDiagCount++;
            log($"편집 버튼 클릭 진단({(down ? "DOWN" : "UP")}): cursor=({cx:0},{cy:0}), shown={shown}, inside={hoveredSlot != null}, officer={officerId}");
        }

        if (state.SuppressUntilMouseUp)
        {
            if (!down)
                state.SuppressUntilMouseUp = false;
            foreach (var slot in state.Buttons)
                slot.Pressed = false;
            return;
        }

        if (!wasDown && down)
        {
            foreach (var slot in state.Buttons)
                slot.Pressed = slot == hoveredSlot;
            return;
        }

        if (wasDown && !down)
        {
            ButtonSlot? clicked = null;
            foreach (var slot in state.Buttons)
            {
                if (slot.Pressed && slot == hoveredSlot)
                    clicked = slot;
                slot.Pressed = false;
            }

            if (clicked != null)
                OpenDialogForAction(state, clicked.Action, person, officerId);
        }
    }

    public void OnLayoutDestroy(EditorSection section, nint layout)
    {
        nint removedDialog = 0;
        if (panels.TryGetValue(layout, out var removed))
        {
            removedDialog = removed.Dialog;
            if (activeTooltipOwner != null && removed.Buttons.Contains(activeTooltipOwner))
            {
                activeTooltipOwner = null;
                tooltip.Hide();
            }
            panels.Remove(layout);
        }

        lock (applyLock)
        {
            if (pendingFameApply?.Request.FameLayout == layout)
                pendingFameApply = null;

            if (pendingOfficerApply != null && GetPendingOfficerLayout(pendingOfficerApply) == layout)
                pendingOfficerApply = null;
        }

        if (section == EditorSection.Fame)
            popupDialog.CloseIfOpen();

        if (officerDialogs.MatchesLayout(layout))
            officerDialogs.CloseIfOpen();
        else if (removedDialog != 0 && !panels.Values.Any(p => p.Dialog == removedDialog))
        {
            popupDialog.CloseIfOpen();
            if (officerDialogs.MatchesDialog(removedDialog))
                officerDialogs.CloseIfOpen();
        }
    }

    public void OnSessionEnded()
    {
        lock (applyLock)
        {
            pendingFameApply = null;
            pendingOfficerApply = null;
        }

        popupDialog.CloseIfOpen();
        officerDialogs.CloseIfOpen();
        activeTooltipOwner = null;
        tooltip.Hide();

        foreach (var state in panels.Values)
        {
            ClearButtonHoverAndPress(state);
            state.LastPerson = 0;
            state.LastOfficerId = 0;
        }
    }

    public void CleanupAllForUnload()
    {
        lock (applyLock)
        {
            pendingFameApply = null;
            pendingOfficerApply = null;
        }

        popupDialog.CloseIfOpen();
        officerDialogs.CloseIfOpen();
        activeTooltipOwner = null;
        tooltip.Dispose();

        foreach (var state in panels.Values)
        {
            ClearButtonHoverAndPress(state);
            foreach (var slot in state.Buttons)
            {
                if (slot.Pane != 0)
                {
                    bridge.SetPaneVisible(slot.Pane, false);
                    slot.Pane = 0;
                }
            }
            state.Buttons.Clear();
        }
        panels.Clear();
    }

    private static nint GetPendingOfficerLayout(object result) => result switch
    {
        ParamEditResult r => r.Request.Layout,
        ConditionEditResult r => r.Request.Layout,
        TacticEditResult r => r.Request.Layout,
        SkillEditResult r => r.Request.Layout,
        AptitudeEditResult r => r.Request.Layout,
        _ => 0,
    };

    private void EnqueueFameApply(FameEditResult result)
    {
        lock (applyLock)
            pendingFameApply = result;
    }

    private void EnqueueOfficerApply(object result)
    {
        lock (applyLock)
            pendingOfficerApply = result;
    }

    private void DrainPendingFameApply(PanelState state)
    {
        FameEditResult? result;
        lock (applyLock)
        {
            if (pendingFameApply == null || pendingFameApply.Request.FameLayout != state.Layout)
                return;

            result = pendingFameApply;
            pendingFameApply = null;
        }

        var req = result.Request;
        if (!ValidateTargetOfficer(state.Dialog, req.Person, req.OfficerId, "명성"))
            return;

        ushort beforeM = bridge.GetFame(req.Person, FameKind.Martial);
        ushort beforeC = bridge.GetFame(req.Person, FameKind.Civil);
        ushort beforeI = bridge.GetFame(req.Person, FameKind.Infamy);

        int changed = 0;
        int mismatch = 0;

        if (result.Martial != beforeM)
        {
            changed++;
            bridge.SetFame(req.Person, FameKind.Martial, result.Martial);
            if (bridge.GetFame(req.Person, FameKind.Martial) != result.Martial) mismatch++;
        }
        if (result.Civil != beforeC)
        {
            changed++;
            bridge.SetFame(req.Person, FameKind.Civil, result.Civil);
            if (bridge.GetFame(req.Person, FameKind.Civil) != result.Civil) mismatch++;
        }
        if (result.Infamy != beforeI)
        {
            changed++;
            bridge.SetFame(req.Person, FameKind.Infamy, result.Infamy);
            if (bridge.GetFame(req.Person, FameKind.Infamy) != result.Infamy) mismatch++;
        }

        ushort afterM = bridge.GetFame(req.Person, FameKind.Martial);
        ushort afterC = bridge.GetFame(req.Person, FameKind.Civil);
        ushort afterI = bridge.GetFame(req.Person, FameKind.Infamy);

        if (changed > 0)
            bridge.RefreshLayout(EditorSection.Fame, state.Layout, req.Person);

        log($"명성 적용 완료: officer={req.OfficerId}({req.OfficerName}), 변경={changed}, 불일치={mismatch}, 무명 {beforeM}->{afterM}, 문명 {beforeC}->{afterC}, 악명 {beforeI}->{afterI}");
    }

    private void DrainPendingOfficerApply(PanelState state)
    {
        object? result;
        lock (applyLock)
        {
            if (pendingOfficerApply == null || GetPendingOfficerLayout(pendingOfficerApply) != state.Layout)
                return;

            result = pendingOfficerApply;
            pendingOfficerApply = null;
        }

        switch (result)
        {
            case ParamEditResult pr:
                ApplyParams(state, pr);
                break;
            case ConditionEditResult cr:
                ApplyCondition(state, cr);
                break;
            case TacticEditResult tr:
                ApplyTactics(state, tr);
                break;
            case SkillEditResult sr:
                ApplySkills(state, sr);
                break;
            case AptitudeEditResult ar:
                ApplyAptitudes(state, ar);
                break;
        }
    }

    private bool ValidateTargetOfficer(nint dialog, nint expectedPerson, ushort expectedOfficerId, string label)
    {
        if (!bridge.HasLiveWorldRoot())
            return false;

        nint currentPerson = bridge.GetDisplayedPerson(dialog, out _);
        ushort currentOfficerId = currentPerson != 0 ? bridge.GetOfficerId(currentPerson) : (ushort)0;
        if (currentPerson != expectedPerson || currentOfficerId != expectedOfficerId)
        {
            log($"대상 무장 변경으로 {label} 적용 취소: expected={expectedOfficerId}, actual={currentOfficerId}");
            return false;
        }

        return true;
    }

    private void ApplyParams(PanelState state, ParamEditResult result)
    {
        var req = result.Request;
        if (!ValidateTargetOfficer(state.Dialog, req.Person, req.OfficerId, "능력수치"))
            return;

        int changed = 0;
        int mismatch = 0;
        var details = new List<string>();

        for (int i = 0; i < 5; i++)
        {
            byte paramId = (byte)(i + 1);
            byte curBase = bridge.GetParamBase(req.Person, paramId);
            if (result.BaseParams[i] != curBase)
            {
                changed++;
                bridge.SetParamBase(req.Person, paramId, result.BaseParams[i]);
                byte after = bridge.GetParamBase(req.Person, paramId);
                if (after != result.BaseParams[i]) mismatch++;
                details.Add($"{OfficerCatalog.ParamNames[i]} {curBase}->{after}");
            }

            ushort curExp = bridge.GetParamExp(req.Person, paramId);
            if (result.ParamExps[i] != curExp)
            {
                changed++;
                bridge.SetParamExp(req.Person, paramId, result.ParamExps[i]);
                ushort after = bridge.GetParamExp(req.Person, paramId);
                if (after != result.ParamExps[i]) mismatch++;
                details.Add($"{OfficerCatalog.ParamNames[i]}EXP {curExp}->{after}");
            }
        }

        if (changed > 0)
            bridge.RefreshLayout(EditorSection.Params, state.Layout, req.Person);

        log($"능력수치 적용 완료: officer={req.OfficerId}({req.OfficerName}), 변경={changed}, 불일치={mismatch}{(details.Count > 0 ? ", " + string.Join(", ", details) : "")}");
    }

    private void ApplyCondition(PanelState state, ConditionEditResult result)
    {
        var req = result.Request;
        if (!ValidateTargetOfficer(state.Dialog, req.Person, req.OfficerId, "기타 정보"))
            return;

        int changed = 0;
        int mismatch = 0;
        var details = new List<string>();

        if (req.CanEditAchievement)
        {
            ushort cur = bridge.GetAchievement(req.Person);
            if (result.Achievement != cur)
            {
                changed++;
                bridge.SetAchievement(req.Person, result.Achievement);
                ushort after = bridge.GetAchievement(req.Person);
                if (after != result.Achievement) mismatch++;
                details.Add($"공적 {cur}->{after}");
            }
        }

        if (req.CanEditLoyalty)
        {
            byte cur = bridge.GetLoyalty(req.Person);
            if (result.Loyalty != cur)
            {
                changed++;
                bridge.SetLoyalty(req.Person, result.Loyalty);
                byte after = bridge.GetLoyalty(req.Person);
                if (after != result.Loyalty) mismatch++;
                details.Add($"충성 {cur}->{after}");
            }
        }

        if (req.CanEditStrategyPoint)
        {
            byte cur = bridge.GetStrategyPoint(req.Person);
            if (result.StrategyPoint != cur)
            {
                changed++;
                bridge.SetStrategyPoint(req.Person, result.StrategyPoint);
                byte after = bridge.GetStrategyPoint(req.Person);
                if (after != result.StrategyPoint) mismatch++;
                details.Add($"전략P {cur}->{after}");
            }
        }

        if (req.CanEditActPoint)
        {
            byte cur = bridge.GetActPoint(req.Person);
            if (result.ActPoint != cur)
            {
                changed++;
                bridge.SetActPoint(req.Person, result.ActPoint);
                byte after = bridge.GetActPoint(req.Person);
                if (after != result.ActPoint) mismatch++;
                details.Add($"행동력 {cur}->{after}");
            }
        }

        if (req.CanEditMoney)
        {
            uint cur = bridge.GetMoney(req.Person);
            if (result.Money != cur)
            {
                changed++;
                bridge.SetMoney(req.Person, result.Money);
                uint after = bridge.GetMoney(req.Person);
                if (after != result.Money) mismatch++;
                details.Add($"소지금 {cur}->{after}");
            }
        }

        if (changed > 0)
            bridge.RefreshLayout(EditorSection.Condition, state.Layout, req.Person);

        log($"기타 정보 적용 완료: officer={req.OfficerId}({req.OfficerName}), 변경={changed}, 불일치={mismatch}{(details.Count > 0 ? ", " + string.Join(", ", details) : "")}");
    }

    private void ApplyTactics(PanelState state, TacticEditResult result)
    {
        var req = result.Request;
        if (!ValidateTargetOfficer(state.Dialog, req.Person, req.OfficerId, "전법"))
            return;

        int changed = 0;
        int aptChanged = 0;
        int mismatch = 0;
        for (int i = 0; i < 35; i++)
        {
            byte id = (byte)(i + 1);
            byte cur = bridge.GetEnabledAbility(req.Person, id);
            byte target = (byte)Math.Clamp((int)result.Levels[i], 0, 3);
            if (target != cur)
            {
                changed++;
                bridge.SetEnabledAbility(req.Person, id, target);
                if (bridge.GetEnabledAbility(req.Person, id) != target) mismatch++;
            }
        }

        for (int i = 0; i < 7 && i < result.Aptitudes.Length; i++)
        {
            byte howToId = (byte)(i + 1);
            byte cur = bridge.GetHowTo(req.Person, howToId);
            byte target = result.Aptitudes[i];
            if (target != cur)
            {
                aptChanged++;
                bridge.SetHowTo(req.Person, howToId, target);
                if (bridge.GetHowTo(req.Person, howToId) != target) mismatch++;
            }
        }

        if (changed > 0 || aptChanged > 0)
            bridge.RefreshLayout(EditorSection.Ability, state.Layout, req.Person);

        log($"전법 적용 완료: officer={req.OfficerId}({req.OfficerName}), 전법변경={changed}, 소양변경={aptChanged}, 불일치={mismatch}");
    }

    private void ApplySkills(PanelState state, SkillEditResult result)
    {
        var req = result.Request;
        if (!ValidateTargetOfficer(state.Dialog, req.Person, req.OfficerId, "특기"))
            return;

        int changed = 0;
        int aptChanged = 0;
        int mismatch = 0;
        for (int i = 0; i < 24; i++)
        {
            byte id = (byte)(i + 1);
            byte cur = bridge.GetEnabledSkillBase(req.Person, id);
            byte target = (byte)Math.Clamp((int)result.Levels[i], 0, 3);
            if (target != cur)
            {
                changed++;
                bridge.SetEnabledSkillBase(req.Person, id, target);
                if (bridge.GetEnabledSkillBase(req.Person, id) != target) mismatch++;
            }
        }

        for (int i = 0; i < 4 && i < result.Aptitudes.Length; i++)
        {
            byte howToId = (byte)(8 + i);
            byte cur = bridge.GetHowTo(req.Person, howToId);
            byte target = result.Aptitudes[i];
            if (target != cur)
            {
                aptChanged++;
                bridge.SetHowTo(req.Person, howToId, target);
                if (bridge.GetHowTo(req.Person, howToId) != target) mismatch++;
            }
        }

        if (changed > 0 || aptChanged > 0)
            bridge.RefreshLayout(EditorSection.Skill, state.Layout, req.Person);

        log($"특기 적용 완료: officer={req.OfficerId}({req.OfficerName}), 특기변경={changed}, 소양변경={aptChanged}, 불일치={mismatch}");
    }

    private void ApplyAptitudes(PanelState state, AptitudeEditResult result)
    {
        var req = result.Request;
        if (!ValidateTargetOfficer(state.Dialog, req.Person, req.OfficerId, "소양"))
            return;

        int changed = 0;
        int mismatch = 0;
        for (int i = 0; i < 11; i++)
        {
            byte howToId = (byte)(i + 1);
            byte cur = bridge.GetHowTo(req.Person, howToId);
            byte target = result.Values[i];
            if (target != cur)
            {
                changed++;
                bridge.SetHowTo(req.Person, howToId, target);
                if (bridge.GetHowTo(req.Person, howToId) != target) mismatch++;
            }
        }

        if (changed > 0)
        {
            foreach (var panel in panels.Values)
            {
                if (panel.Dialog == state.Dialog && panel.Section is EditorSection.Ability or EditorSection.Skill)
                    bridge.RefreshLayout(panel.Section, panel.Layout, req.Person);
            }
        }

        log($"소양 적용 완료: officer={req.OfficerId}({req.OfficerName}), 변경={changed}, 불일치={mismatch}");
    }

    private void OpenDialogForAction(PanelState state, ButtonAction action, nint person, ushort officerId)
    {
        ClearButtonHoverAndPress(state);
        state.SuppressUntilMouseUp = true;

        string officerName = bridge.ReadOfficerName(person);
        nint ownerHwnd = 0;
        bridge.TryGetGameWindowHandle(out ownerHwnd);

        switch (action)
        {
            case ButtonAction.EditFame:
            {
                ushort martial = bridge.GetFame(person, FameKind.Martial);
                ushort civil = bridge.GetFame(person, FameKind.Civil);
                ushort infamy = bridge.GetFame(person, FameKind.Infamy);
                var req = new FameEditRequest(state.Layout, state.Dialog, person, officerId, officerName, martial, civil, infamy, ownerHwnd);
                if (popupDialog.Open(req, EnqueueFameApply))
                    log($"명성 편집 팝업 열기: officer={officerId}({officerName}), 무명={martial}, 문명={civil}, 악명={infamy}");
                break;
            }
            case ButtonAction.EditParams:
            {
                var baseParams = new byte[5];
                var exps = new ushort[5];
                for (int i = 0; i < 5; i++)
                {
                    byte paramId = (byte)(i + 1);
                    baseParams[i] = bridge.GetParamBase(person, paramId);
                    exps[i] = bridge.GetParamExp(person, paramId);
                }
                var req = new ParamEditRequest(state.Layout, state.Dialog, person, officerId, officerName, baseParams, exps, ownerHwnd);
                if (officerDialogs.OpenParams(req, EnqueueOfficerApply))
                    log($"능력수치 편집 팝업 열기: officer={officerId}({officerName})");
                break;
            }
            case ButtonAction.EditCondition:
            {
                byte statusId = 0;
                byte spMax = 0;
                bool hasForce = false;
                bridge.GetStatusInfo(person, out statusId, out spMax, out hasForce);

                ushort protagonistId = getProtagonistOfficerId();
                bool isProtagonist = protagonistId != 0 && officerId == protagonistId;

                bool canAch = statusId is >= 2 and <= 7;
                bool canLoyalty = hasForce && statusId is >= 2 and <= 7;
                bool canSp = spMax > 0 && statusId is >= 1 and <= 7;
                bool canAp = isProtagonist;
                bool canMoney = isProtagonist;

                ushort ach = bridge.GetAchievement(person);
                ushort salary = bridge.GetSalary(person);
                byte loyalty = bridge.GetLoyalty(person);
                byte sp = bridge.GetStrategyPoint(person);
                byte ap = bridge.GetActPoint(person);
                byte apMax = bridge.GetActPointMax(person);
                uint money = bridge.GetMoney(person);

                var req = new ConditionEditRequest(
                    state.Layout, state.Dialog, person, officerId, officerName,
                    statusId, OfficerCatalog.StatusDisplayName(statusId), hasForce, isProtagonist,
                    ach, salary, loyalty, sp, spMax, ap, apMax, money,
                    canAch, canLoyalty, canSp, canAp, canMoney, ownerHwnd);

                if (officerDialogs.OpenCondition(req, EnqueueOfficerApply))
                    log($"기타 정보 편집 팝업 열기: officer={officerId}({officerName}), status={statusId}, protagonist={isProtagonist}");
                break;
            }
            case ButtonAction.EditTactics:
            {
                var levels = new byte[35];
                for (int i = 0; i < 35; i++)
                    levels[i] = (byte)Math.Clamp((int)bridge.GetEnabledAbility(person, (byte)(i + 1)), 0, 3);
                var aptitudes = new byte[7];
                for (int i = 0; i < 7; i++)
                    aptitudes[i] = bridge.GetHowTo(person, (byte)(i + 1));
                var req = new TacticEditRequest(state.Layout, state.Dialog, person, officerId, officerName, levels, aptitudes, ownerHwnd);
                if (officerDialogs.OpenTactics(req, EnqueueOfficerApply))
                    log($"전법 편집 팝업 열기: officer={officerId}({officerName})");
                break;
            }
            case ButtonAction.EditSkills:
            {
                var levels = new byte[24];
                for (int i = 0; i < 24; i++)
                    levels[i] = (byte)Math.Clamp((int)bridge.GetEnabledSkillBase(person, (byte)(i + 1)), 0, 3);
                var aptitudes = new byte[4];
                for (int i = 0; i < 4; i++)
                    aptitudes[i] = bridge.GetHowTo(person, (byte)(8 + i));
                var req = new SkillEditRequest(state.Layout, state.Dialog, person, officerId, officerName, levels, aptitudes, ownerHwnd);
                if (officerDialogs.OpenSkills(req, EnqueueOfficerApply))
                    log($"특기 편집 팝업 열기: officer={officerId}({officerName})");
                break;
            }
            case ButtonAction.EditAptitude:
            {
                var values = new byte[11];
                for (int i = 0; i < 11; i++)
                    values[i] = bridge.GetHowTo(person, (byte)(i + 1));
                var req = new AptitudeEditRequest(state.Section, state.Layout, state.Dialog, person, officerId, officerName, values, ownerHwnd);
                if (officerDialogs.OpenAptitudes(req, EnqueueOfficerApply))
                    log($"소양 편집 팝업 열기: officer={officerId}({officerName}), from={state.Section}");
                break;
            }
        }
    }

    private void TryAttachButtons(PanelState state)
    {
        if (state.AttachAttempts >= MaxAttachAttempts && state.AttachAttempts % MaxAttachAttempts != 0)
        {
            state.AttachAttempts++;
            return;
        }

        state.AttachAttempts++;

        switch (state.Section)
        {
            case EditorSection.Fame:
                TryAttachFameButton(state);
                break;
            case EditorSection.Params:
                TryAttachParamsButton(state);
                break;
            case EditorSection.Condition:
                TryAttachConditionButton(state);
                break;
            case EditorSection.Ability:
                TryAttachSkillOrAbilityButtons(state, ButtonAction.EditTactics, "전법");
                break;
            case EditorSection.Skill:
                TryAttachSkillOrAbilityButtons(state, ButtonAction.EditSkills, "특기");
                break;
        }
    }

    // Exact working logic preserved from v0.1.0 for InfoFameLayout.
    private void TryAttachFameButton(PanelState state)
    {
        nint* panes = null;
        int count = 0;
        if (!bridge.TryGetLayoutPanes(state.Layout, out panes, out count))
            return;

        nint rootPane = bridge.GetLayoutRootPane(state.Layout);
        float rootX = 0f, rootY = 0f;
        if (rootPane == 0 || !bridge.TryGetPaneAbsPos(rootPane, out rootX, out rootY))
            return;

        int start = FameTextLayerStartIndex;
        int end = Math.Min(count - 1, FameTextLayerEndIndex);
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

            int w = 0, h = 0;
            bridge.GetPaneSize(pane, out w, out h);
            textPanes.Add((i, pane, text, px, py, w, h));
        }

        var header = textPanes.FirstOrDefault(tp => IsFameTitleText(tp.Text));
        if (header.Pane == 0)
        {
            var martialLabel = textPanes.FirstOrDefault(tp => IsMartialLabelText(tp.Text));
            if (martialLabel.Pane != 0)
                header = textPanes.FirstOrDefault(tp => tp.Index == FameTextLayerStartIndex && tp.Y < martialLabel.Y);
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

        int btnW = BracketButtonWidth;
        int btnH = Math.Max(BracketButtonMinHeight, header.H + 4);
        int btnLocalX = Math.Max(headerLocalX + 76, rightEdge - btnW);
        int btnLocalY = Math.Max(0, headerLocalY - 2);

        nint styleSource = textPanes.FirstOrDefault(tp => IsMartialLabelText(tp.Text)).Pane;
        if (styleSource == 0)
            styleSource = header.Pane;

        nint btnPane = bridge.CreateEditButtonPane(state.Layout, btnLocalX, btnLocalY, btnW, btnH, styleSource, EditButtonLabel);
        if (btnPane == 0)
            return;

        state.Buttons.Add(new ButtonSlot
        {
            Action = ButtonAction.EditFame,
            Label = EditButtonLabel,
            Pane = btnPane,
            OriginalStyle = bridge.SaveFontBlock(btnPane),
        });

        log($"명성 편집 버튼 연결: header=[{header.Index}]='{header.Text}'@({headerLocalX},{headerLocalY},{header.W}x{header.H}), editBtn=({btnLocalX},{btnLocalY},{btnW}x{btnH}), pane=0x{btnPane:X}");
    }

    private void TryAttachParamsButton(PanelState state)
    {
        nint* panes = null;
        int count = 0;
        if (!bridge.TryGetLayoutPanes(state.Layout, out panes, out count) || count < 3)
            return;

        nint styleSource = bridge.TryGetFirstParamTextPane(state.Layout);
        if (styleSource == 0)
        {
            if (state.AttachAttempts >= MaxAttachAttempts && !state.AttachFailureLogged)
            {
                state.AttachFailureLogged = true;
                log("능력수치 편집 버튼 스타일 칸(InfoSetParamsLayout[0]) 탐색 실패");
            }
            return;
        }

        nint rootPane = bridge.GetLayoutRootPane(state.Layout);
        float rootX = 0f, rootY = 0f;
        if (rootPane == 0 || !bridge.TryGetPaneAbsPos(rootPane, out rootX, out rootY))
            return;

        nint bgPane = panes[0];
        nint row0Pane = panes[2];
        float bgX = 0f, bgY = 0f, row0X = 0f, row0Y = 0f;
        if (!NativeFameBridge.IsPlausiblePtr(bgPane) || !bridge.TryGetPaneAbsPos(bgPane, out bgX, out bgY))
            return;

        int bgW = 0, bgH = 0;
        bridge.GetPaneSize(bgPane, out bgW, out bgH);
        if (bgW <= 80 || bgH <= 60)
            return;

        bool hasRow0 = NativeFameBridge.IsPlausiblePtr(row0Pane) && bridge.TryGetPaneAbsPos(row0Pane, out row0X, out row0Y);
        int bgLocalX = (int)MathF.Round(bgX - rootX);
        int bgLocalY = (int)MathF.Round(bgY - rootY);
        int row0LocalY = hasRow0 ? (int)MathF.Round(row0Y - rootY) : bgLocalY;

        int btnW = BracketButtonWidth;
        int btnH = Math.Max(BracketButtonMinHeight, MinEditButtonHeight + 8);
        int btnLocalX = (row0LocalY - bgLocalY >= 30) ? bgLocalX + bgW - btnW - 14 : bgLocalX + 14;
        int btnLocalY = (row0LocalY - bgLocalY >= 30) ? bgLocalY + 6 : bgLocalY + 10;

        nint btnPane = bridge.CreateEditButtonPane(state.Layout, btnLocalX, btnLocalY, btnW, btnH, styleSource, EditButtonLabel);
        if (btnPane == 0)
            return;

        state.Buttons.Add(new ButtonSlot
        {
            Action = ButtonAction.EditParams,
            Label = EditButtonLabel,
            Pane = btnPane,
            OriginalStyle = bridge.SaveFontBlock(btnPane),
        });

        log($"능력수치 편집 버튼 연결: bg=({bgLocalX},{bgLocalY},{bgW}x{bgH}), row0Y={row0LocalY}, editBtn=({btnLocalX},{btnLocalY},{btnW}x{btnH})");
    }

    private void TryAttachConditionButton(PanelState state)
    {
        nint* panes = null;
        int count = 0;
        if (!bridge.TryGetLayoutPanes(state.Layout, out panes, out count) || count < 16)
            return;

        nint rootPane = bridge.GetLayoutRootPane(state.Layout);
        float rootX = 0f, rootY = 0f;
        if (rootPane == 0 || !bridge.TryGetPaneAbsPos(rootPane, out rootX, out rootY))
            return;

        nint bgPane = panes[0];
        float bgX = 0f, bgY = 0f;
        if (!NativeFameBridge.IsPlausiblePtr(bgPane) || !bridge.TryGetPaneAbsPos(bgPane, out bgX, out bgY))
            return;

        int bgW = 0, bgH = 0;
        bridge.GetPaneSize(bgPane, out bgW, out bgH);
        if (bgW <= 120 || bgH <= 60)
            return;

        int bgLocalX = (int)MathF.Round(bgX - rootX);
        int bgLocalY = (int)MathF.Round(bgY - rootY);

        var obstacles = new List<PaneRect>
        {
            // Reserve S8ModManager fill_officer_basic_row (극위/상성/등급) injected row zone.
            new(240f, 150f, 580f, 200f),
        };

        nint styleSource = 0;
        int[] textRanges = [5, 15, 22, 29, 33, 37, 46, 46];
        for (int r = 0; r < textRanges.Length; r += 2)
        {
            int start = textRanges[r];
            int end = Math.Min(count - 1, textRanges[r + 1]);
            for (int i = start; i <= end; i++)
            {
                nint pane = panes[i];
                if (!NativeFameBridge.IsPlausiblePtr(pane))
                    continue;

                string text = bridge.ReadPaneText(pane).Trim();
                if (string.IsNullOrEmpty(text))
                    continue;

                if (styleSource == 0 && start == 5)
                    styleSource = pane;

                float px = 0f, py = 0f;
                if (!bridge.TryGetPaneAbsPos(pane, out px, out py))
                    continue;

                int w = 0, h = 0;
                bridge.GetPaneSize(pane, out w, out h);
                float lx = px - rootX;
                float ly = py - rootY;
                obstacles.Add(new PaneRect(lx - 2f, ly - 2f, lx + Math.Max(w, 8) + 2f, ly + Math.Max(h, 8) + 2f));
            }
        }

        if (styleSource == 0)
        {
            if (state.AttachAttempts >= MaxAttachAttempts && !state.AttachFailureLogged)
            {
                state.AttachFailureLogged = true;
                log("기타 정보 편집 버튼 스타일 칸 탐색 실패");
            }
            return;
        }

        int btnW = BracketButtonWidth;
        int btnH = BracketButtonMinHeight;
        var candidates = new List<(int X, int Y)>
        {
            (bgLocalX + bgW - btnW - 14, bgLocalY + 10),
            (bgLocalX + bgW - btnW - 14, bgLocalY + 18),
        };
        if (bgH >= 234)
            candidates.Add((bgLocalX + bgW - btnW - 14, bgLocalY + bgH - btnH - 10));

        int btnLocalX = bgLocalX + bgW - btnW - 12;
        int btnLocalY = bgLocalY + 8;
        bool foundClean = false;

        foreach (var cand in candidates)
        {
            var rect = new PaneRect(cand.X, cand.Y, cand.X + btnW, cand.Y + btnH);
            if (!obstacles.Any(o => o.Intersects(rect)))
            {
                btnLocalX = cand.X;
                btnLocalY = cand.Y;
                foundClean = true;
                break;
            }
        }

        btnLocalX -= 10;
        btnLocalY += 80;

        nint btnPane = bridge.CreateEditButtonPane(state.Layout, btnLocalX, btnLocalY, btnW, btnH, styleSource, EditButtonLabel);
        if (btnPane == 0)
            return;

        state.Buttons.Add(new ButtonSlot
        {
            Action = ButtonAction.EditCondition,
            Label = EditButtonLabel,
            Pane = btnPane,
            OriginalStyle = bridge.SaveFontBlock(btnPane),
        });

        log($"기타 정보 편집 버튼 연결: bg=({bgLocalX},{bgLocalY},{bgW}x{bgH}), clean={foundClean}, obstacles={obstacles.Count}, editBtn=({btnLocalX},{btnLocalY},{btnW}x{btnH})");
    }

    private void TryAttachSkillOrAbilityButtons(PanelState state, ButtonAction primaryAction, string sectionLabel)
    {
        nint* panes = null;
        int count = 0;
        if (!bridge.TryGetLayoutPanes(state.Layout, out panes, out count) || count < 3)
            return;

        nint rootPane = bridge.GetLayoutRootPane(state.Layout);
        float rootX = 0f, rootY = 0f;
        if (rootPane == 0 || !bridge.TryGetPaneAbsPos(rootPane, out rootX, out rootY))
            return;

        nint bgPane = panes[0];
        nint headerPane = panes[2]; // InfoAbilityLayout::LAYER_TEXT_0 / InfoSkillLayout::LAYER_TEXT_0
        float bgX = 0f, bgY = 0f, hx = 0f, hy = 0f;
        if (!NativeFameBridge.IsPlausiblePtr(bgPane) || !bridge.TryGetPaneAbsPos(bgPane, out bgX, out bgY))
            return;
        if (!NativeFameBridge.IsPlausiblePtr(headerPane) || !bridge.TryGetPaneAbsPos(headerPane, out hx, out hy))
            return;

        int bgW = 0, bgH = 0, hw = 0, hh = 0;
        bridge.GetPaneSize(bgPane, out bgW, out bgH);
        bridge.GetPaneSize(headerPane, out hw, out hh);
        if (bgW <= 160)
            return;

        int bgLocalX = (int)MathF.Round(bgX - rootX);
        int headerLocalX = (int)MathF.Round(hx - rootX);
        int headerLocalY = (int)MathF.Round(hy - rootY);

        nint styleSource = bridge.TryGetFirstSubLayoutBodyTextPane(state.Section, state.Layout);
        if (styleSource == 0)
        {
            if (state.AttachAttempts < MaxAttachAttempts)
                return;
            if (!state.AttachFailureLogged)
            {
                state.AttachFailureLogged = true;
                log($"{sectionLabel} 본문 글자색 칸 탐색 실패로 제목 칸 스타일 대체");
            }
            styleSource = headerPane;
        }

        int btnW = BracketButtonWidth;
        int btnH = Math.Max(BracketButtonMinHeight, hh + 4);
        int rightEdge = Math.Max(headerLocalX + hw + btnW + 8, bgLocalX + bgW - 14);
        int editX = rightEdge - btnW;
        int editY = Math.Max(0, headerLocalY - 2);

        nint editPane = bridge.CreateEditButtonPane(state.Layout, editX, editY, btnW, btnH, styleSource, EditButtonLabel);
        if (editPane != 0)
        {
            state.Buttons.Add(new ButtonSlot
            {
                Action = primaryAction,
                Label = EditButtonLabel,
                Pane = editPane,
                OriginalStyle = bridge.SaveFontBlock(editPane),
            });
            log($"{sectionLabel} [편집] 버튼 연결: bgX={bgLocalX}, bgW={bgW}, header=({headerLocalX},{headerLocalY},{hw}x{hh}), edit=({editX},{editY},{btnW}x{btnH}), bodyStyle={(styleSource != headerPane)}");
        }
    }

    private bool TryGetButtonScreenRect(PanelState state, ButtonSlot slot, out PaneRect rect)
    {
        rect = default;
        if (slot.Pane == 0)
            return false;

        float layoutX = 0f, layoutY = 0f, rootX = 0f, rootY = 0f;
        if (!bridge.TryGetLayoutScreenOrigin(state.Layout, out layoutX, out layoutY, out rootX, out rootY, out _))
            return false;

        float bx = 0f, by = 0f;
        if (!bridge.TryGetPaneAbsPos(slot.Pane, out bx, out by))
            return false;

        int bw = 0, bh = 0;
        bridge.GetPaneSize(slot.Pane, out bw, out bh);
        if (bw <= 0 || bh <= 0)
            return false;

        float sx = layoutX + (bx - rootX);
        float sy = layoutY + (by - rootY);
        rect = new PaneRect(sx - EditHitPadX, sy - EditHitPadY, sx + bw + EditHitPadX, sy + bh + EditHitPadY);
        return true;
    }

    private static string GetTooltipText(ButtonAction action) => action switch
    {
        ButtonAction.EditFame => "명성 편집 (무명·문명·악명)",
        ButtonAction.EditParams => "능력수치 편집 (기본 능력·EXP)",
        ButtonAction.EditCondition => "기타 정보 편집 (공적·충성·전략P·행동력·소지금)",
        ButtonAction.EditTactics => "전법·전법 소양 편집 (7계통 35종)",
        ButtonAction.EditSkills => "특기·특기 소양 편집 (4계통 24종)",
        ButtonAction.EditAptitude => "소양 편집 (전법 7종·특기 4종)",
        _ => "",
    };

    private void ClearButtonHoverAndPress(PanelState state)
    {
        bool ownedTooltip = false;
        foreach (var slot in state.Buttons)
        {
            if (slot == activeTooltipOwner)
                ownedTooltip = true;
            SetHovered(slot, false);
            slot.Pressed = false;
        }

        if (ownedTooltip)
        {
            activeTooltipOwner = null;
            tooltip.Hide();
        }
    }

    private void SetHovered(ButtonSlot slot, bool hovered)
    {
        if (slot.Hovered == hovered)
            return;

        slot.Hovered = hovered;
        if (slot.Pane == 0)
            return;

        if (hovered)
            bridge.SetPaneFontColor(slot.Pane, HoverGoldPalette);
        else
            bridge.RestoreFontBlock(slot.Pane, slot.OriginalStyle);
    }

    private void LogOperateSnapshot(PanelState state, string personSource, ushort officerId)
    {
        bool shown = bridge.IsControlShown(state.Layout);
        nint parent = bridge.GetControlParent(state.Layout);
        bool parentShown = parent != 0 && bridge.IsControlShown(parent);
        uint status = bridge.GetControlStatusFlags(state.Layout);
        float viewX = 0f, viewY = 0f, prepX = 0f, prepY = 0f, rootX = 0f, rootY = 0f;
        bool viewOk = bridge.TryWalkControlViewPos(state.Layout, out viewX, out viewY);
        bool prepOk = bridge.TryWalkLayoutPreparePos(state.Layout, out prepX, out prepY);
        nint rootPane = bridge.GetLayoutRootPane(state.Layout);
        bool rootOk = rootPane != 0 && bridge.TryGetPaneAbsPos(rootPane, out rootX, out rootY);
        log($"Operate#({state.Section}){state.OperateCount}: shown={shown}, parentShown={parentShown}, status=0x{status:X8}, person={personSource}/{officerId}, walkView={(viewOk ? $"({viewX:0},{viewY:0})" : "fail")}, walkPrep={(prepOk ? $"({prepX:0},{prepY:0})" : "fail")}, rootAbs={(rootOk ? $"({rootX:0},{rootY:0})" : "fail")}");
    }

    private void LogButtonRects(PanelState state)
    {
        state.ButtonRectLogged = true;
        float layoutX = 0f, layoutY = 0f, rootX = 0f, rootY = 0f;
        string originSource;
        if (!bridge.TryGetLayoutScreenOrigin(state.Layout, out layoutX, out layoutY, out rootX, out rootY, out originSource))
        {
            log($"{state.Section} 버튼 화면 좌표 변환 실패: origin={originSource}");
            return;
        }

        foreach (var slot in state.Buttons)
        {
            PaneRect rect = default;
            if (TryGetButtonScreenRect(state, slot, out rect))
                log($"{state.Section} '{slot.Label}' 화면 영역({originSource}, origin=({layoutX:0},{layoutY:0}), root=({rootX:0},{rootY:0})): ({rect.Left:0},{rect.Top:0})-({rect.Right:0},{rect.Bottom:0})");
        }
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
