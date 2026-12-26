namespace S8SocialSpousePages;

// Adds cyclic `◀ {page+1}/{pageCount} ▶` pagination to the spouse header bar
// in 상관도 (san8r::SocialRecordPersonSymbiotic), matching S8ModManager's relationship-tab
// spouse pagination behavior without altering slots, portraits, layout, or other sections.
internal sealed unsafe class SocialSpousePagerController
{
    private const int SpousesPerPage = 3;
    private const int PagerWidth = 136;
    private const int PagerHeight = 32;
    private const float HitPadX = 4f;
    private const float HitPadY = 4f;
    private const int MaxAttachAttempts = 60;

    // Verified from s_LAYOUT_SHUKUMEI_PUT_170_00_01_12_PK/EN_OFFSET_SECTION_2_LAYER
    private const int TopLeftSubTitleBarPaneIndex = 14;
    private const int TopLeftHeaderPaneIndex = 15;    // LAYER_TEXT_1
    private const int BottomLeftSubTitleBarPaneIndex = 20;
    private const int BottomLeftHeaderPaneIndex = 21; // LAYER_TEXT_2

    private readonly record struct PaneRect(float Left, float Top, float Right, float Bottom)
    {
        public bool Contains(float x, float y) => x >= Left && x < Right && y >= Top && y < Bottom;
    }

    private sealed class PagerState
    {
        public required nint SymbioticLayout { get; init; }
        public nint SocialLayout { get; set; }
        public nint LastKeyPerson { get; set; }
        public ushort LastKeyOfficerId { get; set; }
        public nint[] Spouses { get; set; } = [];
        public int CurrentPage { get; set; }
        public int PageCount { get; set; } = 1;
        public int[] SpouseFaceIndices { get; } = [-1, -1, -1];
        public bool HasResolvedSlots { get; set; }
        public bool IsTopLeftSection { get; set; }
        public int HeaderPaneIndex { get; set; }
        public int SubTitleBarPaneIndex { get; set; }
        public nint PagerPane { get; set; }
        public bool WasLeftDown { get; set; }
        public bool PressedInside { get; set; }
        public int ExternalDataVersion { get; set; }
        public int AppliedDataVersion { get; set; } = -1;
        public bool ResolutionLogged { get; set; }
        public bool AttachFailureLogged { get; set; }
        public int AttachAttempts { get; set; }
        public int LastRenderedPage { get; set; } = -1;
        public int LastRenderedPageCount { get; set; } = -1;
        public bool? LastRenderedVisible { get; set; }
    }

    private readonly NativeSocialRecordBridge bridge;
    private readonly Action<string> log;
    private readonly Dictionary<nint, PagerState> states = [];

    private bool isApplyingPage;
    private bool observedEmptySlotCall;
    private bool observedEmptyUsesKeyPerson;

    public SocialSpousePagerController(NativeSocialRecordBridge bridge, Action<string> log)
    {
        this.bridge = bridge;
        this.log = log;
    }

    public void OnSessionEnded()
    {
        states.Clear();
        observedEmptySlotCall = false;
        observedEmptyUsesKeyPerson = false;
    }

    public void OnSymbioticDestroy(nint symbiotic)
    {
        states.Remove(symbiotic);
    }

    public void CleanupAllForUnload()
    {
        foreach (var state in states.Values)
        {
            if (state.PagerPane != 0)
            {
                try { bridge.SetPaneVisible(state.PagerPane, false); }
                catch { }
            }
        }

        states.Clear();
    }

    public void OnSymbioticSetPerson(nint symbiotic, int index, nint personData, nint keyPerson, int effect, int bLock)
    {
        if (isApplyingPage)
            return;

        if (personData == 0)
        {
            observedEmptySlotCall = true;
            observedEmptyUsesKeyPerson = keyPerson != 0;
        }

        if (!states.TryGetValue(symbiotic, out var state))
        {
            state = new PagerState { SymbioticLayout = symbiotic };
            states[symbiotic] = state;
        }

        state.ExternalDataVersion++;
    }

    public void OnSymbioticOperate(nint symbiotic)
    {
        if (!bridge.HasLiveWorldRoot() || !bridge.TryFindSocialRecordLayout(symbiotic, out nint socialLayout))
            return;

        if (!states.TryGetValue(symbiotic, out var state))
        {
            state = new PagerState { SymbioticLayout = symbiotic, SocialLayout = socialLayout };
            states[symbiotic] = state;
        }
        else
        {
            state.SocialLayout = socialLayout;
        }

        nint keyPerson = bridge.GetKeyPerson(socialLayout);
        ushort officerId = keyPerson != 0 ? bridge.GetOfficerId(keyPerson) : (ushort)0;
        if (keyPerson == 0 || officerId == 0)
        {
            HidePager(state);
            state.PressedInside = false;
            return;
        }

        bool keyChanged = state.LastKeyPerson != keyPerson || state.LastKeyOfficerId != officerId;
        bool externalReload = !keyChanged && state.AppliedDataVersion != state.ExternalDataVersion;

        if (keyChanged || externalReload)
        {
            if (keyChanged)
            {
                state.CurrentPage = 0;
                state.HasResolvedSlots = false;
                state.PressedInside = false;
                state.AttachAttempts = 0;
                state.ResolutionLogged = false;
                state.AttachFailureLogged = false;
            }

            state.LastKeyPerson = keyPerson;
            state.LastKeyOfficerId = officerId;
            state.AppliedDataVersion = state.ExternalDataVersion;
            state.Spouses = bridge.QuerySortedSpouses(keyPerson);
            state.PageCount = Math.Max(1, (state.Spouses.Length + SpousesPerPage - 1) / SpousesPerPage);
            state.CurrentPage = Math.Clamp(state.CurrentPage, 0, state.PageCount - 1);

            if (state.Spouses.Length <= SpousesPerPage)
            {
                HidePager(state);
                state.PressedInside = false;
                return;
            }

            if (state.HasResolvedSlots && externalReload && state.CurrentPage > 0)
                ApplySpousePage(state, state.CurrentPage);
        }

        if (state.Spouses.Length <= SpousesPerPage)
        {
            HidePager(state);
            state.PressedInside = false;
            return;
        }

        if (!state.HasResolvedSlots)
        {
            state.AttachAttempts++;
            if (!TryResolveSpouseSlots(state))
            {
                HidePager(state);
                return;
            }
        }

        if (state.PagerPane == 0)
        {
            if (!EnsurePagerPane(state))
                return;
        }

        UpdatePagerPaneVisual(state);

        if (!bridge.IsSocialLayoutInteractive(socialLayout, symbiotic))
        {
            state.PressedInside = false;
            state.WasLeftDown = bridge.IsLeftMouseDown();
            return;
        }

        if (!TryGetPagerScreenRect(state, out PaneRect rect))
        {
            state.PressedInside = false;
            state.WasLeftDown = bridge.IsLeftMouseDown();
            return;
        }

        bool cursorOk = bridge.TryGetGameCursor(out float cx, out float cy);
        bool leftDown = bridge.IsLeftMouseDown();

        if (leftDown && !state.WasLeftDown)
        {
            state.PressedInside = cursorOk && rect.Contains(cx, cy);
        }
        else if (!leftDown && state.WasLeftDown)
        {
            if (state.PressedInside && cursorOk && rect.Contains(cx, cy))
            {
                float midX = (rect.Left + rect.Right) * 0.5f;
                int delta = cx < midX ? state.PageCount - 1 : 1;
                int nextPage = (state.CurrentPage + delta) % state.PageCount;
                ApplySpousePage(state, nextPage);
            }

            state.PressedInside = false;
        }

        state.WasLeftDown = leftDown;
    }

    private bool TryResolveSpouseSlots(PagerState state)
    {
        var topLeft = new List<(int Index, nint Face, float X, float Y)>(4);
        var bottomLeft = new List<(int Index, nint Face, float X, float Y)>(4);

        for (int i = 0; i < NativeSocialRecordBridge.SymbioticFaceCount; i++)
        {
            if (!bridge.TryGetSymbioticFace(state.SymbioticLayout, i, out nint face))
                continue;

            if (!bridge.TryGetFaceLocalPos(state.SymbioticLayout, face, out float lx, out float ly))
                continue;

            if (lx < 500f && ly < 200f)
                topLeft.Add((i, face, lx, ly));
            else if (lx < 500f && ly >= 200f)
                bottomLeft.Add((i, face, lx, ly));
        }

        if (topLeft.Count != SpousesPerPage || bottomLeft.Count != SpousesPerPage)
        {
            if (state.AttachAttempts == MaxAttachAttempts && !state.ResolutionLogged)
            {
                state.ResolutionLogged = true;
                log($"배우자 슬롯 좌표 그룹 판별 실패: topLeft={topLeft.Count}, bottomLeft={bottomLeft.Count}");
            }
            return false;
        }

        topLeft.Sort(static (a, b) => a.X.CompareTo(b.X));
        bottomLeft.Sort(static (a, b) => a.X.CompareTo(b.X));

        var allSpouses = new HashSet<nint>(state.Spouses);
        var firstThree = new HashSet<nint>(state.Spouses.Take(SpousesPerPage));

        (int FirstMatches, int AllMatches) ScoreGroup(List<(int Index, nint Face, float X, float Y)> group)
        {
            int firstMatches = 0;
            int allMatches = 0;
            foreach (var item in group)
            {
                nint person = bridge.GetFacePerson(item.Face);
                if (person == 0)
                    continue;
                if (firstThree.Contains(person))
                    firstMatches++;
                if (allSpouses.Contains(person))
                    allMatches++;
            }
            return (firstMatches, allMatches);
        }

        var topScore = ScoreGroup(topLeft);
        var bottomScore = ScoreGroup(bottomLeft);

        bool topWins = topScore.FirstMatches > bottomScore.FirstMatches ||
                       (topScore.FirstMatches == bottomScore.FirstMatches && topScore.AllMatches > bottomScore.AllMatches);
        bool bottomWins = bottomScore.FirstMatches > topScore.FirstMatches ||
                          (bottomScore.FirstMatches == topScore.FirstMatches && bottomScore.AllMatches > topScore.AllMatches);

        if (!topWins && !bottomWins)
        {
            if (state.AttachAttempts == MaxAttachAttempts && !state.ResolutionLogged)
            {
                state.ResolutionLogged = true;
                log($"배우자 슬롯 매칭 보류/모호함: officer={state.LastKeyOfficerId}, spouses={state.Spouses.Length}, top=({topScore.FirstMatches}/{topScore.AllMatches}), bottom=({bottomScore.FirstMatches}/{bottomScore.AllMatches})");
            }
            return false;
        }

        var chosen = topWins ? topLeft : bottomLeft;
        for (int i = 0; i < SpousesPerPage; i++)
            state.SpouseFaceIndices[i] = chosen[i].Index;

        state.IsTopLeftSection = topWins;
        state.HeaderPaneIndex = topWins ? TopLeftHeaderPaneIndex : BottomLeftHeaderPaneIndex;
        state.SubTitleBarPaneIndex = topWins ? TopLeftSubTitleBarPaneIndex : BottomLeftSubTitleBarPaneIndex;
        state.HasResolvedSlots = true;

        if (!state.ResolutionLogged)
        {
            state.ResolutionLogged = true;
            string officerName = bridge.ReadOfficerName(state.LastKeyPerson);
            log($"배우자 슬롯 판별 완료: officer={state.LastKeyOfficerId}({officerName}), spouses={state.Spouses.Length}, section={(topWins ? "TopLeft" : "BottomLeft")}, faceIndices=[{state.SpouseFaceIndices[0]},{state.SpouseFaceIndices[1]},{state.SpouseFaceIndices[2]}], scoreTop=({topScore.FirstMatches}/{topScore.AllMatches}), scoreBottom=({bottomScore.FirstMatches}/{bottomScore.AllMatches})");
        }

        return true;
    }

    private bool EnsurePagerPane(PagerState state)
    {
        int fallbackY = state.IsTopLeftSection ? 59 : 269;
        int localX = 214;
        int localY = fallbackY;
        int pagerH = PagerHeight;
        nint styleSource = 0;
        string headerText = "";

        nint* panes = null;
        int count = 0;
        nint rootPane = bridge.GetLayoutRootPane(state.SymbioticLayout);
        float rootX = 0f, rootY = 0f;
        bool hasRoot = rootPane != 0 && bridge.TryGetPaneAbsPos(rootPane, out rootX, out rootY);

        if (hasRoot && bridge.TryGetLayoutPanes(state.SymbioticLayout, out panes, out count) &&
            state.HeaderPaneIndex < count && state.SubTitleBarPaneIndex < count)
        {
            nint headerPane = panes[state.HeaderPaneIndex];
            nint barPane = panes[state.SubTitleBarPaneIndex];
            if (NativeSocialRecordBridge.IsPlausiblePtr(headerPane) &&
                NativeSocialRecordBridge.IsPlausiblePtr(barPane) &&
                bridge.TryGetPaneAbsPos(headerPane, out float hx, out float hy) &&
                bridge.TryGetPaneAbsPos(barPane, out float bx, out float by))
            {
                bridge.GetPaneSize(headerPane, out _, out int headerH);
                bridge.GetPaneSize(barPane, out int barW, out _);
                headerText = bridge.ReadPaneText(headerPane).Trim();
                styleSource = headerPane;

                int headerLocalX = (int)MathF.Round(hx - rootX);
                int headerLocalY = (int)MathF.Round(hy - rootY);
                int barLocalX = (int)MathF.Round(bx - rootX);

                int desiredX = headerLocalX + 190;
                int minX = headerLocalX + 160;
                int maxX = barLocalX + barW - PagerWidth - 40;

                localX = maxX >= minX
                    ? Math.Clamp(desiredX, minX, maxX)
                    : Math.Max(headerLocalX + 8, barLocalX + barW - PagerWidth - 16);
                localY = headerLocalY;
                pagerH = Math.Max(PagerHeight, headerH + 4);
            }
        }

        string initialText = FormatPagerText(state.CurrentPage, state.PageCount);
        nint pane = bridge.CreatePagerPane(state.SymbioticLayout, localX, localY, PagerWidth, pagerH, styleSource, initialText);
        if (pane == 0)
        {
            if (!state.AttachFailureLogged)
            {
                state.AttachFailureLogged = true;
                log("페이지 이동 텍스트 pane 생성 실패");
            }
            return false;
        }

        state.PagerPane = pane;
        log($"페이지 이동 UI 생성 완료: section={(state.IsTopLeftSection ? "TopLeft" : "BottomLeft")}, header='{headerText}', pos=({localX},{localY},{PagerWidth}x{pagerH}), pane=0x{pane:X}, text='{initialText}'");
        return true;
    }

    private void ApplySpousePage(PagerState state, int requestedPage)
    {
        if (!state.HasResolvedSlots || state.LastKeyPerson == 0)
            return;

        state.Spouses = bridge.QuerySortedSpouses(state.LastKeyPerson);
        state.PageCount = Math.Max(1, (state.Spouses.Length + SpousesPerPage - 1) / SpousesPerPage);

        if (state.Spouses.Length <= SpousesPerPage)
        {
            state.CurrentPage = 0;
            HidePager(state);
            return;
        }

        int page = Math.Clamp(requestedPage, 0, state.PageCount - 1);
        nint accompany = bridge.GetAccompanyPerson(state.SocialLayout);
        nint emptyKeyArg = observedEmptySlotCall && observedEmptyUsesKeyPerson ? state.LastKeyPerson : 0;

        isApplyingPage = true;
        try
        {
            for (int slot = 0; slot < SpousesPerPage; slot++)
            {
                int faceIndex = state.SpouseFaceIndices[slot];
                if (faceIndex < 0)
                    continue;

                int spouseIdx = page * SpousesPerPage + slot;
                nint spouse = spouseIdx < state.Spouses.Length ? state.Spouses[spouseIdx] : 0;

                if (spouse != 0)
                    bridge.CallOriginalSetPerson(state.SymbioticLayout, faceIndex, spouse, state.LastKeyPerson, 0, 0);
                else
                    bridge.CallOriginalSetPerson(state.SymbioticLayout, faceIndex, 0, emptyKeyArg, 0, 0);

                if (accompany != 0 && bridge.TryGetSymbioticFace(state.SymbioticLayout, faceIndex, out nint facePtr))
                    bridge.UpdateFaceAccompany(facePtr, accompany);
            }
        }
        finally
        {
            isApplyingPage = false;
        }

        state.CurrentPage = page;
        UpdatePagerPaneVisual(state);
    }

    private void UpdatePagerPaneVisual(PagerState state)
    {
        if (state.PagerPane == 0)
            return;

        bool visible = state.PageCount > 1;
        if (visible && (state.LastRenderedPage != state.CurrentPage || state.LastRenderedPageCount != state.PageCount))
        {
            bridge.SetPaneText(state.PagerPane, FormatPagerText(state.CurrentPage, state.PageCount));
            state.LastRenderedPage = state.CurrentPage;
            state.LastRenderedPageCount = state.PageCount;
        }

        if (state.LastRenderedVisible != visible)
        {
            bridge.SetPaneVisible(state.PagerPane, visible);
            state.LastRenderedVisible = visible;
        }
    }

    private void HidePager(PagerState state)
    {
        if (state.PagerPane != 0 && state.LastRenderedVisible != false)
        {
            bridge.SetPaneVisible(state.PagerPane, false);
            state.LastRenderedVisible = false;
        }
    }

    private bool TryGetPagerScreenRect(PagerState state, out PaneRect rect)
    {
        rect = default;
        if (state.PagerPane == 0)
            return false;

        if (!bridge.TryGetLayoutScreenOrigin(state.SymbioticLayout, out float layoutX, out float layoutY, out float rootX, out float rootY, out _))
            return false;

        if (!bridge.TryGetPaneAbsPos(state.PagerPane, out float px, out float py))
            return false;

        bridge.GetPaneSize(state.PagerPane, out int pw, out int ph);
        if (pw <= 0 || ph <= 0)
            return false;

        float sx = layoutX + (px - rootX);
        float sy = layoutY + (py - rootY);
        rect = new PaneRect(sx - HitPadX, sy - HitPadY, sx + pw + HitPadX, sy + ph + HitPadY);
        return true;
    }

    private static string FormatPagerText(int pageIndex, int pageCount) =>
        $"◀ {pageIndex + 1}/{pageCount} ▶";
}
