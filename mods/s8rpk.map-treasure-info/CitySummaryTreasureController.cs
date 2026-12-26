namespace S8MapTreasureInfo;

// Extends the map right-side city hover info window (san8r::ui::CitySummaryLayout)
// strictly below the 치안 row with market selling treasure count and names.
// Never adds any button here.
internal sealed unsafe class CitySummaryTreasureController(
    NativeMapTreasureBridge bridge,
    TreasureDataReader reader,
    Action<string> log)
{
    // Verified from s_LAYOUT_GENERAL_PUT_100_00_030_PK_OFFSET_LAYER (root 304x920, WindowInfoLayout 304x830).
    // 치안 label=layer 50 (32,762,56,28), value=layer 52 (174,762,56,28), bar=layer 54 (32,794,240,8 -> bottom 802).
    private const int HeaderStylePaneIndex = 50;
    private const int ListStylePaneIndex = 52;
    private const int SectionX = 32;
    private const int SectionWidth = 240;
    private const int HeaderY = 812;
    private const int HeaderHeight = 26;
    private const int ListY = 840;
    private const int ListHeight = 62;
    private const int TargetWindowHeight = 916; // Fits cleanly inside root 304x920 canvas
    private const int MaxListDisplayUnits = 34; // ~2 wrapped lines inside 240px box without overflowing

    private sealed class ResizedPaneEntry
    {
        public required nint Pane { get; init; }
        public required int OrigH { get; init; }
        public required float OrigX { get; init; }
        public required float OrigY { get; init; }
        public required bool HasOrigPos { get; init; }
        public required bool ResizedHeight { get; init; }
        public required bool ShiftedY { get; init; }
    }

    private sealed class SummaryState
    {
        public required nint Layout { get; init; }
        public nint WindowChild { get; set; }
        public int OriginalWindowHeight { get; set; }
        public bool WindowExpanded { get; set; }
        public List<ResizedPaneEntry> ResizedPanes { get; } = [];
        public nint HeaderPane { get; set; }
        public nint ListPane { get; set; }
        public nint LastCity { get; set; }
        public ulong LastFingerprint { get; set; }
        public bool HasContent { get; set; }
        public bool LoggedInit { get; set; }
    }

    private readonly Dictionary<nint, SummaryState> states = [];

    public void OnSessionEnded()
    {
        foreach (var state in states.Values)
        {
            state.LastCity = 0;
            state.LastFingerprint = 0;
            state.HasContent = false;
            HideCustomPanes(state);
        }
    }

    public void OnSummaryDestroy(nint layout)
    {
        states.Remove(layout);
    }

    public void OnSummaryClear(nint layout)
    {
        if (!states.TryGetValue(layout, out var state))
            return;

        state.LastCity = 0;
        state.LastFingerprint = 0;
        state.HasContent = false;
        HideCustomPanes(state);
    }

    public void OnSummaryOperate(nint layout)
    {
        if (!bridge.HasLiveWorldRoot() || !bridge.IsControlShown(layout))
            return;

        if (!states.TryGetValue(layout, out var state))
        {
            state = new SummaryState { Layout = layout };
            states[layout] = state;
        }

        nint cityPtr = *(nint*)(layout + NativeMapTreasureBridge.CitySummaryCityOffset);
        if (!NativeMapTreasureBridge.IsPlausiblePtr(cityPtr))
        {
            state.LastCity = 0;
            state.LastFingerprint = 0;
            state.HasContent = false;
            HideCustomPanes(state);
            return;
        }

        EnsureWindowHeightExpanded(state);
        if (!EnsureCustomPanes(state))
            return;

        var summary = reader.ReadMarketSummary(cityPtr);
        if (!state.HasContent || state.LastCity != cityPtr || state.LastFingerprint != summary.Fingerprint)
        {
            state.LastCity = cityPtr;
            state.LastFingerprint = summary.Fingerprint;
            state.HasContent = true;

            string headerText = $"시장 판매 명품 ({summary.Names.Length}개)";
            string listText = summary.Names.Length == 0
                ? "없음"
                : TruncateDisplayText(string.Join(", ", summary.Names), MaxListDisplayUnits);

            bridge.SetPaneText(state.HeaderPane, headerText);
            bridge.SetPaneText(state.ListPane, listText);
        }

        bridge.SetPaneVisible(state.HeaderPane, true);
        bridge.SetPaneVisible(state.ListPane, true);
    }

    public void CleanupAllForUnload()
    {
        foreach (var state in states.Values)
        {
            HideCustomPanes(state);
            RestoreWindowHeight(state);
        }

        states.Clear();
    }

    private void EnsureWindowHeightExpanded(SummaryState state)
    {
        if (state.WindowChild == 0)
        {
            var children = bridge.EnumeratePtrList(state.Layout + NativeMapTreasureBridge.ControlChildListOffset, 32);
            foreach (nint child in children)
            {
                if (!bridge.IsWindowInfoLayout(child))
                    continue;

                state.WindowChild = child;
                bridge.GetControlViewSize(child, out _, out int viewH);
                state.OriginalWindowHeight = viewH > 0 ? viewH : 830;
                break;
            }
        }

        if (state.WindowChild == 0 || state.WindowExpanded)
            return;

        int origH = state.OriginalWindowHeight > 0 ? state.OriginalWindowHeight : 830;
        int deltaH = TargetWindowHeight - origH;
        var paneLogs = new List<string>();

        if (deltaH > 0 && bridge.TryGetLayoutPanes(state.WindowChild, out nint* childPanes, out int childCount))
        {
            for (int i = 0; i < childCount; i++)
            {
                nint pane = childPanes[i];
                if (!NativeMapTreasureBridge.IsPlausiblePtr(pane))
                    continue;

                string name = bridge.ReadPaneName(pane);
                byte type = bridge.GetPaneType(pane);
                byte center = bridge.GetPaneCenter(pane);
                bridge.GetPaneSize(pane, out int pw, out int ph);
                bool hasPos = bridge.TryGetPaneLocalPos(pane, out float px, out float py);

                int afterH = ph;
                float afterY = py;
                bool resized = false;
                bool shifted = false;

                if (ph >= origH - 64 && ph <= origH + 64)
                {
                    bridge.SetPaneHeight(pane, ph + deltaH, setPos: true);
                    bridge.GetPaneSize(pane, out _, out afterH);
                    if (hasPos)
                        bridge.TryGetPaneLocalPos(pane, out _, out afterY);
                    resized = true;
                }
                else if (ph > 0 && ph < 100 && hasPos && py >= origH - 120)
                {
                    bridge.SetPanePos(pane, px, py + deltaH);
                    bridge.TryGetPaneLocalPos(pane, out _, out afterY);
                    shifted = true;
                }

                if (resized || shifted)
                {
                    state.ResizedPanes.Add(new ResizedPaneEntry
                    {
                        Pane = pane,
                        OrigH = ph,
                        OrigX = px,
                        OrigY = py,
                        HasOrigPos = hasPos,
                        ResizedHeight = resized,
                        ShiftedY = shifted,
                    });
                }

                paneLogs.Add($"{i}:{name}(t={type},c={center}) {pw}x{ph}->{afterH} y={py:F0}->{afterY:F0}");
            }

            bridge.SetControlViewHeight(state.WindowChild, TargetWindowHeight);
        }

        state.WindowExpanded = true;
        log($"WindowInfoLayout 확장 적용(no-scaler): origH={origH}, targetH={TargetWindowHeight}, delta={deltaH}, resized={state.ResizedPanes.Count}, panes=[{string.Join("; ", paneLogs)}]");
    }

    private void RestoreWindowHeight(SummaryState state)
    {
        if (!state.WindowExpanded || state.WindowChild == 0)
            return;

        int origH = state.OriginalWindowHeight > 0 ? state.OriginalWindowHeight : 830;

        try
        {
            foreach (var entry in state.ResizedPanes)
            {
                if (entry.ResizedHeight)
                    bridge.SetPaneHeight(entry.Pane, entry.OrigH, setPos: true);
                if (entry.ShiftedY && entry.HasOrigPos)
                    bridge.SetPanePos(entry.Pane, entry.OrigX, entry.OrigY);
            }

            bridge.SetControlViewHeight(state.WindowChild, origH);
        }
        catch { }

        state.ResizedPanes.Clear();
        state.WindowExpanded = false;
    }

    private bool EnsureCustomPanes(SummaryState state)
    {
        if (state.HeaderPane != 0 && state.ListPane != 0)
            return true;

        if (!bridge.TryGetLayoutPanes(state.Layout, out nint* panes, out int count))
            return false;

        int headerIdx = HeaderStylePaneIndex < count ? HeaderStylePaneIndex : -1;
        if (headerIdx < 0 || !NativeMapTreasureBridge.IsPlausiblePtr(panes[headerIdx]))
            return false;

        nint headerStyle = panes[headerIdx];
        nint listStyle = ListStylePaneIndex < count && NativeMapTreasureBridge.IsPlausiblePtr(panes[ListStylePaneIndex])
            ? panes[ListStylePaneIndex]
            : headerStyle;

        if (state.HeaderPane == 0)
        {
            state.HeaderPane = bridge.CreateStyledTextPane(
                state.Layout,
                SectionX,
                HeaderY,
                SectionWidth,
                HeaderHeight,
                headerStyle,
                "시장 판매 명품 (0개)",
                NativeMapTreasureBridge.TextAlignLC,
                NativeMapTreasureBridge.AutoLineNormal,
                NativeMapTreasureBridge.ForcedFitSingleLineW);
        }

        if (state.ListPane == 0)
        {
            state.ListPane = bridge.CreateStyledTextPane(
                state.Layout,
                SectionX,
                ListY,
                SectionWidth,
                ListHeight,
                listStyle,
                "없음",
                NativeMapTreasureBridge.TextAlignLT,
                NativeMapTreasureBridge.AutoLineNormal,
                0);
        }

        if (state.HeaderPane != 0 && state.ListPane != 0 && !state.LoggedInit)
        {
            state.LoggedInit = true;
            log($"CitySummaryLayout 명품 영역 생성 완료 (windowChild=0x{state.WindowChild:X}, origH={state.OriginalWindowHeight}, targetH={TargetWindowHeight}).");
        }

        return state.HeaderPane != 0 && state.ListPane != 0;
    }

    private void HideCustomPanes(SummaryState state)
    {
        if (state.HeaderPane != 0)
        {
            try { bridge.SetPaneVisible(state.HeaderPane, false); }
            catch { }
        }

        if (state.ListPane != 0)
        {
            try { bridge.SetPaneVisible(state.ListPane, false); }
            catch { }
        }
    }

    // Approximate East-Asian display width (2 units for CJK/Hangul, 1 unit for ASCII).
    private static string TruncateDisplayText(string text, int maxUnits)
    {
        if (string.IsNullOrEmpty(text))
            return "없음";

        int total = 0;
        for (int i = 0; i < text.Length; i++)
            total += text[i] > 0x7F ? 2 : 1;

        if (total <= maxUnits)
            return text;

        int limit = Math.Max(1, maxUnits - 3); // reserve room for "..."
        int used = 0;
        int cut = 0;
        while (cut < text.Length)
        {
            int w = text[cut] > 0x7F ? 2 : 1;
            if (used + w > limit)
                break;
            used += w;
            cut++;
        }

        return text[..cut].TrimEnd(',', ' ') + "...";
    }
}
