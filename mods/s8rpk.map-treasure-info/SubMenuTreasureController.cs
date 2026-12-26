namespace S8MapTreasureInfo;

// Adds a 4th native button ("명품정보") at the bottom of san8r::ui::MiddleMapSubMenu
// matching sibling button class/size/font/background and extending menu height dynamically.
internal sealed unsafe class SubMenuTreasureController(
    NativeMapTreasureBridge bridge,
    TreasureDataReader reader,
    TreasureDetailWindow detailWindow,
    Action<string> log)
{
    private const string ButtonLabel = "명품정보";
    private const byte DataTypeCity = 0; // san8r::ui::MiddleMapLayout::DATA_TYPE::CITY
    private const int DefaultStepY = 48;
    private const int DefaultBottomMargin = 16;
    private const float ScreenSafeBottom = 1068f;

    private readonly record struct PaneRect(float Left, float Top, float Right, float Bottom)
    {
        public bool Contains(float x, float y) => x >= Left && x < Right && y >= Top && y < Bottom;
    }

    private sealed class SubMenuState
    {
        public required nint SubMenu { get; init; }
        public nint CustomBtn { get; set; }
        public MatchedButtonKind ButtonKind { get; set; }
        public nint BgPane { get; set; }
        public int BaseBgHeight { get; set; }
        public float BaseBgPosX { get; set; }
        public float BaseBgPosY { get; set; }
        public bool HasBaseBgPos { get; set; }
        public byte BgCenter { get; set; }
        public int BaseViewHeight { get; set; }
        public bool IsAddedToControl { get; set; }
        public int LastBtnX { get; set; }
        public int LastBtnY { get; set; }
        public int LastBtnW { get; set; }
        public int LastBtnH { get; set; }
        public int LastTargetBgH { get; set; }
        public nint LastEngine { get; set; }
        public bool WasLeftDown { get; set; }
        public bool PressedInside { get; set; }
        public bool Hovered { get; set; }
        public bool LoggedCreate { get; set; }
        public bool LoggedResize { get; set; }
        public bool CreateFailedLogged { get; set; }
    }

    private readonly Dictionary<nint, SubMenuState> states = [];

    public void OnSessionEnded()
    {
        foreach (var state in states.Values)
            ResetInteraction(state);
    }

    // Runs BEFORE MiddleMapSubMenu::Operate so clicks on our 4th button are handled
    // before vanilla outside-click logic can dismiss the submenu.
    public bool OnSubMenuBeforeOperate(nint submenu, nint engine)
    {
        if (!states.TryGetValue(submenu, out var state))
            return false;

        if (engine != 0)
            state.LastEngine = engine;

        if (!bridge.HasLiveWorldRoot() ||
            state.CustomBtn == 0 ||
            !bridge.IsControlShown(submenu) ||
            !bridge.IsControlShown(state.CustomBtn))
        {
            ResetInteraction(state);
            return false;
        }

        byte dataType = *(byte*)(submenu + NativeMapTreasureBridge.SubMenuDataTypeOffset);
        nint cityPtr = *(nint*)(submenu + NativeMapTreasureBridge.SubMenuCityOffset);
        if (dataType != DataTypeCity || !NativeMapTreasureBridge.IsPlausiblePtr(cityPtr))
        {
            ResetInteraction(state);
            return false;
        }

        bool leftDown = bridge.IsLeftMouseDown();

        if (detailWindow.IsOpen)
        {
            ResetInteraction(state);
            state.WasLeftDown = leftDown;
            return false;
        }

        bool hasCursor = bridge.TryGetGameCursor(out float cx, out float cy);
        bool hit = hasCursor && TryGetCustomButtonScreenRect(submenu, state, out var rect) && rect.Contains(cx, cy);

        if (hit && !state.Hovered)
        {
            state.Hovered = true;
            bridge.SetButtonFocus(state.CustomBtn);
        }
        else if (!hit && state.Hovered)
        {
            state.Hovered = false;
            bridge.KillButtonFocus(state.CustomBtn);
        }

        if (leftDown && !state.WasLeftDown)
        {
            if (hit)
            {
                state.PressedInside = true;
                bridge.PressButton(state.CustomBtn);
            }
        }
        else if (!leftDown && state.WasLeftDown)
        {
            bool trigger = state.PressedInside && hit;
            state.PressedInside = false;

            if (trigger)
            {
                bridge.ReleaseButton(state.CustomBtn);
                state.Hovered = false;
                state.WasLeftDown = false;

                var snapshot = reader.ReadCitySnapshot(cityPtr);
                bridge.TryGetGameWindowHandle(out nint ownerHwnd);
                bridge.EndSubMenu(submenu);
                detailWindow.Show(snapshot, ownerHwnd);
                log($"명품정보 열기: cityId={snapshot.CityId} ({snapshot.CityName}), market={snapshot.MarketItems.Length}, officers={snapshot.OfficerItems.Length}");
                return true;
            }
        }

        state.WasLeftDown = leftDown;
        return false;
    }

    public void OnSubMenuAfterOperate(nint submenu, nint engine)
    {
        if (!bridge.HasLiveWorldRoot())
            return;

        if (!states.TryGetValue(submenu, out var state))
        {
            state = new SubMenuState { SubMenu = submenu };
            states[submenu] = state;
        }

        if (engine != 0)
            state.LastEngine = engine;

        nint cityPtr = *(nint*)(submenu + NativeMapTreasureBridge.SubMenuCityOffset);
        byte dataType = *(byte*)(submenu + NativeMapTreasureBridge.SubMenuDataTypeOffset);

        if (!bridge.IsControlShown(submenu) ||
            !NativeMapTreasureBridge.IsPlausiblePtr(cityPtr) ||
            dataType != DataTypeCity)
        {
            HideCustomButtonAndRestoreBg(state);
            return;
        }

        CaptureBaseBackground(state);

        // Collect visible sibling buttons (excluding our custom 4th button).
        var visibleSiblings = new List<(nint Btn, float X, float Y, int W, int H)>();
        var children = bridge.EnumeratePtrList(submenu + NativeMapTreasureBridge.ControlChildListOffset, 16);
        foreach (nint child in children)
        {
            if (child == state.CustomBtn)
                continue;
            if (bridge.GetButtonKind(child) == MatchedButtonKind.Unknown)
                continue;
            if (!bridge.IsControlShown(child))
                continue;

            bridge.GetControlViewPos(child, out float bx, out float by);
            bridge.GetControlViewSize(child, out int bw, out int bh);
            if (bw <= 0 || bh <= 0)
            {
                nint childRoot = bridge.GetLayoutRootPane(child);
                if (childRoot != 0)
                    bridge.GetPaneSize(childRoot, out bw, out bh);
            }

            if (bw > 0 && bh > 0)
                visibleSiblings.Add((child, bx, by, bw, bh));
        }

        if (visibleSiblings.Count == 0)
        {
            HideCustomButtonAndRestoreBg(state);
            return;
        }

        visibleSiblings.Sort(static (a, b) => a.Y.CompareTo(b.Y));

        var first = visibleSiblings[0];
        var last = visibleSiblings[^1];

        int stepY = DefaultStepY;
        if (visibleSiblings.Count >= 2)
        {
            int delta = (int)MathF.Round(visibleSiblings[1].Y - visibleSiblings[0].Y);
            if (delta > 0)
                stepY = delta;
        }
        else if (first.H > 0)
        {
            stepY = first.H;
        }

        int btnX = (int)MathF.Round(first.X);
        int btnW = first.W;
        int btnH = first.H;
        int newBtnY = (int)MathF.Round(last.Y) + stepY;

        int bottomMargin = DefaultBottomMargin;
        if (state.BaseBgHeight > 0)
        {
            int computedMargin = state.BaseBgHeight - ((int)MathF.Round(last.Y) + last.H);
            if (computedMargin is >= 4 and <= 40)
                bottomMargin = computedMargin;
        }

        int targetBgH = newBtnY + btnH + bottomMargin;

        if (state.CustomBtn == 0)
        {
            if (bridge.TryCreateMatchingButton(
                first.Btn, btnX, newBtnY, btnW, btnH, submenu, ButtonLabel,
                out nint newBtn, out MatchedButtonKind kind))
            {
                state.CustomBtn = newBtn;
                state.ButtonKind = kind;
                state.LastBtnX = btnX;
                state.LastBtnY = newBtnY;
                state.LastBtnW = btnW;
                state.LastBtnH = btnH;

                bridge.AddButtonControl(state.CustomBtn);
                state.IsAddedToControl = true;

                if (!state.LoggedCreate)
                {
                    state.LoggedCreate = true;
                    int sibPrio = bridge.GetControlPrio(first.Btn);
                    uint sibWeight = bridge.GetControlSortWeight(first.Btn);
                    log($"MiddleMapSubMenu 버튼 생성 완료: kind={kind}, siblings={visibleSiblings.Count}, rect=({btnX},{newBtnY},{btnW}x{btnH}), prio={sibPrio}, weight={sibWeight}, bgH={state.BaseBgHeight}->{targetBgH}, bgCenter={state.BgCenter}.");
                }
            }
            else if (!state.CreateFailedLogged)
            {
                state.CreateFailedLogged = true;
                log($"MiddleMapSubMenu 명품정보 버튼 생성 실패 (siblingKind={bridge.GetButtonKind(first.Btn)}).");
                return;
            }
            else
            {
                return;
            }
        }

        if (state.LastBtnX != btnX || state.LastBtnY != newBtnY)
        {
            bridge.SetLayoutPos(state.CustomBtn, btnX, newBtnY);
            state.LastBtnX = btnX;
            state.LastBtnY = newBtnY;
        }

        if (state.LastBtnW != btnW || state.LastBtnH != btnH)
        {
            bridge.ResizeButton(state.CustomBtn, btnW, btnH);
            state.LastBtnW = btnW;
            state.LastBtnH = btnH;
        }

        bridge.SetLayoutVisible(state.CustomBtn, true);

        int currentBgH = 0;
        if (state.BgPane != 0)
            bridge.GetPaneSize(state.BgPane, out _, out currentBgH);

        if (state.LastTargetBgH != targetBgH || (state.BgPane != 0 && currentBgH > 0 && currentBgH < targetBgH))
        {
            if (state.BgPane != 0)
                bridge.SetPaneHeight(state.BgPane, targetBgH, setPos: true);

            bridge.SetControlViewHeight(submenu, targetBgH);
            state.LastTargetBgH = targetBgH;

            if (!state.LoggedResize)
            {
                state.LoggedResize = true;
                float finalPosY = state.BaseBgPosY;
                if (state.BgPane != 0)
                    bridge.TryGetPaneLocalPos(state.BgPane, out _, out finalPosY);
                log($"MiddleMapSubMenu 배경 확장: bgCenter={state.BgCenter}, bgH={state.BaseBgHeight}->{targetBgH}, posY={state.BaseBgPosY:F1}->{finalPosY:F1}.");
            }
        }
        else
        {
            bridge.GetControlViewSize(submenu, out _, out int curViewH);
            if (curViewH < targetBgH)
                bridge.SetControlViewHeight(submenu, targetBgH);
        }

        EnsureMenuInsideScreenBottom(submenu, targetBgH);
    }

    public void OnSubMenuAddControl(nint submenu)
    {
        if (states.TryGetValue(submenu, out var state) && state.CustomBtn != 0 && !state.IsAddedToControl)
        {
            bridge.AddButtonControl(state.CustomBtn);
            state.IsAddedToControl = true;
        }
    }

    public void OnSubMenuDelControl(nint submenu)
    {
        if (!states.TryGetValue(submenu, out var state))
            return;

        ResetInteraction(state);
        if (state.CustomBtn != 0 && state.IsAddedToControl)
        {
            bridge.DelButtonControl(state.CustomBtn);
            state.IsAddedToControl = false;
        }
    }

    public void OnSubMenuTerm(nint submenu, nint engine)
    {
        if (!states.TryGetValue(submenu, out var state))
            return;

        ResetInteraction(state);
        if (state.CustomBtn != 0)
        {
            bridge.DestroyOwnedButton(submenu, state.CustomBtn, state.ButtonKind, engine != 0 ? engine : state.LastEngine);
            state.CustomBtn = 0;
            state.ButtonKind = MatchedButtonKind.Unknown;
            state.IsAddedToControl = false;
        }

        RestoreBackground(state);
    }

    public void OnSubMenuDestroy(nint submenu)
    {
        if (!states.TryGetValue(submenu, out var state))
            return;

        ResetInteraction(state);
        if (state.CustomBtn != 0)
        {
            bridge.DestroyOwnedButton(submenu, state.CustomBtn, state.ButtonKind, state.LastEngine);
            state.CustomBtn = 0;
            state.ButtonKind = MatchedButtonKind.Unknown;
            state.IsAddedToControl = false;
        }

        states.Remove(submenu);
    }

    public void CleanupAllForUnload()
    {
        foreach (var state in states.Values)
        {
            ResetInteraction(state);
            HideCustomButtonAndRestoreBg(state);
            if (state.CustomBtn != 0)
            {
                bridge.DestroyOwnedButton(state.SubMenu, state.CustomBtn, state.ButtonKind, state.LastEngine);
                state.CustomBtn = 0;
                state.ButtonKind = MatchedButtonKind.Unknown;
                state.IsAddedToControl = false;
            }
        }

        states.Clear();
    }

    private void CaptureBaseBackground(SubMenuState state)
    {
        if (state.BgPane == 0 && bridge.TryGetLayoutPanes(state.SubMenu, out nint* panes, out int count) && count > 0)
        {
            nint bg = panes[0];
            if (NativeMapTreasureBridge.IsPlausiblePtr(bg))
            {
                state.BgPane = bg;
                bridge.GetPaneSize(bg, out _, out int bgH);
                if (bgH > 0)
                    state.BaseBgHeight = bgH;
                state.BgCenter = bridge.GetPaneCenter(bg);
                state.HasBaseBgPos = bridge.TryGetPaneLocalPos(bg, out float bx, out float by);
                state.BaseBgPosX = bx;
                state.BaseBgPosY = by;
            }
        }

        if (state.BaseViewHeight == 0)
        {
            bridge.GetControlViewSize(state.SubMenu, out _, out int viewH);
            if (viewH > 0)
                state.BaseViewHeight = viewH;
        }
    }

    private void HideCustomButtonAndRestoreBg(SubMenuState state)
    {
        ResetInteraction(state);
        if (state.CustomBtn != 0)
        {
            try { bridge.SetLayoutVisible(state.CustomBtn, false); }
            catch { }
        }

        RestoreBackground(state);
    }

    private void RestoreBackground(SubMenuState state)
    {
        if (state.LastTargetBgH == 0)
            return;

        if (state.BgPane != 0 && state.BaseBgHeight > 0)
        {
            try { bridge.SetPaneHeight(state.BgPane, state.BaseBgHeight, setPos: true); }
            catch { }
        }

        if (state.BaseViewHeight > 0)
        {
            try { bridge.SetControlViewHeight(state.SubMenu, state.BaseViewHeight); }
            catch { }
        }

        state.LastTargetBgH = 0;
    }

    private void EnsureMenuInsideScreenBottom(nint submenu, int targetBgH)
    {
        if (!bridge.TryGetLayoutScreenOrigin(submenu, out _, out float screenY))
            return;

        float overflow = screenY + targetBgH - ScreenSafeBottom;
        if (overflow <= 0.5f)
            return;

        bridge.GetControlViewPos(submenu, out float localX, out float localY);
        int shiftedY = Math.Max(12, (int)MathF.Floor(localY - overflow));
        if (shiftedY < (int)MathF.Round(localY))
            bridge.SetLayoutPos(submenu, (int)MathF.Round(localX), shiftedY);
    }

    private bool TryGetCustomButtonScreenRect(nint submenu, SubMenuState state, out PaneRect rect)
    {
        rect = default;
        if (!bridge.TryGetLayoutScreenOrigin(submenu, out float menuX, out float menuY))
            return false;

        bridge.GetControlViewPos(state.CustomBtn, out float bx, out float by);
        bridge.GetControlViewSize(state.CustomBtn, out int bw, out int bh);
        if (bw <= 0 || bh <= 0)
        {
            bw = state.LastBtnW;
            bh = state.LastBtnH;
        }

        if (bw <= 0 || bh <= 0)
            return false;

        rect = new PaneRect(menuX + bx, menuY + by, menuX + bx + bw, menuY + by + bh);
        return true;
    }

    private void ResetInteraction(SubMenuState state)
    {
        if (state.Hovered && state.CustomBtn != 0)
        {
            try { bridge.KillButtonFocus(state.CustomBtn); }
            catch { }
        }

        state.Hovered = false;
        state.PressedInside = false;
    }
}
