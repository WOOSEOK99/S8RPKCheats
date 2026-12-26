using System.Runtime.InteropServices;
using S8.Scripting;
using static S8FamilyInfo.FamilyMemory;

namespace S8FamilyInfo;

// Simplified native-style family tab rendered strictly inside OfficerDetailsTab
// (ModManager 1.2.65 / API 23). Never opens DialogComponent, GameCanvas, UiScene,
// ShowOfficers, or HoldCityEventsFor.
internal sealed class FamilyDetailsTab
{
    private const int MaxShowChars = 1950;
    private const int MaxButtonLabelChars = 32;
    private const int MaxBadgeDescChars = 480;
    private const int MaxBadgeCacheEntries = 256;

    private const int WideBadgeStart = 1;
    private const int WideBadgesPerPage = 3;
    private const int EffectBadgeStart = 4;
    private const int EffectBadgesPerPage = 6;

    private const int BadgeTexW = 256;
    private const int BadgeTexH = 64;
    private const int TextCanvasX = 66;
    private const int TextCanvasW = BadgeTexW - TextCanvasX - 4; // 186

    private const uint FrameNormal = 0x8A7248;
    private const uint FrameSelected = 0xE2B952;
    private const uint FrameInnerDark = 0x3A2E20;

    private enum ViewMode
    {
        Overview,
        SlotManage,
        SlotConfirm,
    }

    private readonly record struct BadgeCacheKey(
        byte Kind,
        ushort FaceId,
        bool Selected,
        string Line1,
        string Line2);

    private readonly GameWorld world;
    private readonly PortraitLoader portraits;
    private readonly Func<string> getGameDirectory;
    private readonly Action<string> log;
    private readonly Func<bool> isWritesLocked;
    private readonly Action lockWritesForCurrentSession;
    private readonly Action onExternalSwapApplied;

    private ViewMode mode = ViewMode.Overview;
    private ulong activeSessionId;
    private ushort activeProtagonistId;
    private ushort activeOfficerId;
    private bool awaitingPostClickRefresh;
    private ushort postClickOfficerId;

    private int spousePage;
    private int childPage;
    private int lastSpousePages = 1;
    private int lastChildPages = 1;

    private int selectedSlotIndex;
    private bool slotSelectionInitialized;
    private ushort selectedCandidateSpouseId;
    private SwapRequest? pendingSwap;

    private string feedback = "";
    private bool feedbackIsError;
    private bool justRefreshed;

    private readonly Dictionary<BadgeCacheKey, byte[]> badgeCache = [];
    private byte[]? arrowBadgeCache;
    private byte[]? fallbackPortraitBgra128;

    public FamilyDetailsTab(
        GameWorld world,
        PortraitLoader portraits,
        Func<string> getGameDirectory,
        Action<string> log,
        Func<bool> isWritesLocked,
        Action lockWritesForCurrentSession,
        Action onExternalSwapApplied)
    {
        this.world = world;
        this.portraits = portraits;
        this.getGameDirectory = getGameDirectory;
        this.log = log;
        this.isWritesLocked = isWritesLocked;
        this.lockWritesForCurrentSession = lockWritesForCurrentSession;
        this.onExternalSwapApplied = onExternalSwapApplied;
    }

    public void InvalidateSession()
    {
        ResetViewState();
        badgeCache.Clear();
        arrowBadgeCache = null;
    }

    public void Reset() => InvalidateSession();

    private void ResetViewState()
    {
        mode = ViewMode.Overview;
        activeSessionId = 0;
        activeProtagonistId = 0;
        activeOfficerId = 0;
        awaitingPostClickRefresh = false;
        postClickOfficerId = 0;
        spousePage = 0;
        childPage = 0;
        lastSpousePages = 1;
        lastChildPages = 1;
        selectedSlotIndex = 0;
        slotSelectionInitialized = false;
        selectedCandidateSpouseId = 0;
        pendingSwap = null;
        ClearFeedback();
        justRefreshed = false;
    }

    private void ClearFeedback()
    {
        feedback = "";
        feedbackIsError = false;
    }

    private void SetFeedback(string message, bool isError)
    {
        feedback = Sanitize(message);
        feedbackIsError = isError;
    }

    private ushort TryGetProtagonistId()
    {
        try { return world.Protagonist?.GetComponent<OfficerComponent>()?.Id ?? 0; }
        catch { return 0; }
    }

    private ushort? TryGetCurrentYear()
    {
        try { return world.Date?.Year; }
        catch { return null; }
    }

    // Read-only event handler. Never performs memory writes.
    public void HandleRequested(ushort officerId)
    {
        ulong session = world.SessionId;
        if (session == 0)
        {
            ResetViewState();
            SafeShow("가족 현황\n세이브를 불러오십시오", "배우자\n-", "부모와 형제\n-", "자녀\n-", "");
            return;
        }

        ushort protId = TryGetProtagonistId();
        bool isPostClick = awaitingPostClickRefresh && postClickOfficerId == officerId;
        awaitingPostClickRefresh = false;
        postClickOfficerId = 0;

        if (!isPostClick || activeSessionId != session || activeProtagonistId != protId || activeOfficerId != officerId)
        {
            ResetViewState();
            activeSessionId = session;
            activeProtagonistId = protId;
            activeOfficerId = officerId;
        }

        OfficerFamily family;
        try
        {
            family = new FamilyMemory(world).CaptureOfficerFamily(officerId);
        }
        catch (Exception e)
        {
            string partialSpouse = "확인 불가";
            try
            {
                int count = world.Officer(officerId).RelationCount(OfficerRelation.Spouse);
                partialSpouse = count == 0 ? "없음" : $"{count}명";
            }
            catch { }

            string fifth = feedback.Length > 0
                ? $"안내\n{Trim(feedback, 34)}"
                : $"오류\n{Trim(e.Message, 32)}";
            SafeShow(
                $"가족 현황\n배우자   {partialSpouse}\n자녀     확인 불가",
                "배우자\n목록을 불러올 수 없습니다",
                "부모와 형제\n확인 불가",
                "자녀\n확인 불가",
                fifth);
            SafeShowButton(0, "배우자 다음", false);
            SafeShowButton(1, "자녀 다음", false);
            SafeShowButton(2, "임신 슬롯 관리", false);
            SafeShowButton(3, "새로고침", true);
            return;
        }

        if (mode is ViewMode.SlotManage or ViewMode.SlotConfirm && !family.IsProtagonist)
        {
            mode = ViewMode.Overview;
            pendingSwap = null;
            slotSelectionInitialized = false;
            ClearFeedback();
        }

        var nameCache = new Dictionary<ushort, string>();
        ushort? currentYear = TryGetCurrentYear();

        switch (mode)
        {
            case ViewMode.SlotManage:
                RenderSlotManage(family, nameCache, currentYear);
                break;
            case ViewMode.SlotConfirm:
                RenderSlotConfirm(family, nameCache, currentYear);
                break;
            default:
                RenderOverview(family, nameCache, currentYear);
                break;
        }
    }

    // Only place where memory writes may occur (SlotConfirm Button 0 -> ApplySwap).
    public void HandleClicked(int slot, ushort officerId)
    {
        try
        {
            if (slot is < 0 or >= OfficerDetailsTab.ButtonSlots)
                return;

            ulong session = world.SessionId;
            if (session == 0)
            {
                ResetViewState();
                return;
            }

            ushort protId = TryGetProtagonistId();
            if (session != activeSessionId || protId != activeProtagonistId || officerId != activeOfficerId)
            {
                ResetViewState();
                activeSessionId = session;
                activeProtagonistId = protId;
                activeOfficerId = officerId;
                return;
            }

            switch (mode)
            {
                case ViewMode.Overview:
                    HandleOverviewClick(slot, officerId, protId);
                    break;
                case ViewMode.SlotManage:
                    HandleSlotManageClick(slot, officerId, protId);
                    break;
                case ViewMode.SlotConfirm:
                    HandleSlotConfirmClick(slot, officerId, protId);
                    break;
            }
        }
        catch (Exception e)
        {
            pendingSwap = null;
            SetFeedback(e.Message, true);
            log($"무장정보 가족정보 탭 처리 오류 (mode={mode}, slot={slot}): {e.Message}");
        }
        finally
        {
            awaitingPostClickRefresh = true;
            postClickOfficerId = officerId;
        }
    }

    private void HandleOverviewClick(int slot, ushort officerId, ushort protId)
    {
        switch (slot)
        {
            case 0:
                if (lastSpousePages > 1)
                    spousePage = (spousePage + 1) % lastSpousePages;
                ClearFeedback();
                break;
            case 1:
                if (lastChildPages > 1)
                    childPage = (childPage + 1) % lastChildPages;
                ClearFeedback();
                break;
            case 2:
                if (protId == officerId && officerId != 0)
                {
                    mode = ViewMode.SlotManage;
                    slotSelectionInitialized = false;
                    selectedCandidateSpouseId = 0;
                    pendingSwap = null;
                    ClearFeedback();
                }
                break;
            case 3:
                portraits.Clear();
                badgeCache.Clear();
                arrowBadgeCache = null;
                pendingSwap = null;
                justRefreshed = true;
                ClearFeedback();
                break;
        }
    }

    private void HandleSlotManageClick(int slot, ushort officerId, ushort protId)
    {
        if (protId != officerId || officerId == 0)
        {
            pendingSwap = null;
            mode = ViewMode.Overview;
            ClearFeedback();
            return;
        }

        switch (slot)
        {
            case 0:
                ClearFeedback();
                pendingSwap = null;
                selectedSlotIndex = (selectedSlotIndex + 1) % 3;
                slotSelectionInitialized = true;
                break;

            case 1:
                ClearFeedback();
                pendingSwap = null;
                if (isWritesLocked())
                {
                    SetFeedback("이 판은 쓰기가 차단되었습니다.", true);
                    return;
                }
                var sNext = new FamilyMemory(world).Capture();
                if (sNext.Hero.Id != officerId || sNext.Slots is not { Length: 3 })
                {
                    SetFeedback("임신 슬롯 정보를 불러올 수 없습니다.", true);
                    return;
                }
                var offSlot = GetOffSlotSpouses(sNext);
                if (offSlot.Length == 0)
                {
                    selectedCandidateSpouseId = 0;
                    SetFeedback("등록 가능한 배우자가 없습니다.", false);
                    return;
                }
                int curIdx = Array.FindIndex(offSlot, p => p.Id == selectedCandidateSpouseId);
                int nextIdx = curIdx < 0 ? 0 : (curIdx + 1) % offSlot.Length;
                selectedCandidateSpouseId = offSlot[nextIdx].Id;
                break;

            case 2:
                pendingSwap = null;
                if (isWritesLocked())
                {
                    SetFeedback("이 판은 쓰기가 차단되었습니다.", true);
                    return;
                }
                var sPrep = new FamilyMemory(world).Capture();
                if (sPrep.Hero.Id != officerId || sPrep.Slots is not { Length: 3 })
                {
                    SetFeedback("임신 슬롯 정보를 확인할 수 없습니다.", true);
                    return;
                }
                var candidates = GetOffSlotSpouses(sPrep);
                var cand = candidates.FirstOrDefault(p => p.Id == selectedCandidateSpouseId)
                    ?? (candidates.Length > 0 ? candidates[0] : null);
                if (cand is null)
                {
                    SetFeedback("등록할 배우자가 없습니다.", true);
                    return;
                }
                selectedCandidateSpouseId = cand.Id;
                pendingSwap = PrepareSwap(sPrep, selectedSlotIndex, cand);
                mode = ViewMode.SlotConfirm;
                ClearFeedback();
                break;

            case 3:
                pendingSwap = null;
                slotSelectionInitialized = false;
                ClearFeedback();
                mode = ViewMode.Overview;
                break;
        }
    }

    private void HandleSlotConfirmClick(int slot, ushort officerId, ushort protId)
    {
        if (slot == 1)
        {
            pendingSwap = null;
            mode = ViewMode.SlotManage;
            SetFeedback("교체를 취소했습니다.", false);
            return;
        }

        if (slot != 0)
            return;

        var request = pendingSwap;
        pendingSwap = null;
        if (isWritesLocked())
        {
            mode = ViewMode.SlotManage;
            SetFeedback("이 판은 쓰기가 차단되었습니다.", true);
            return;
        }
        if (protId != officerId || officerId == 0 || request is null)
        {
            mode = ViewMode.SlotManage;
            SetFeedback("교체 요청이 유효하지 않습니다.", true);
            return;
        }
        if (world.SessionId != request.Session || request.HeroId != officerId)
        {
            mode = ViewMode.SlotManage;
            SetFeedback("판 또는 주인공이 변경되어 취소했습니다.", true);
            return;
        }

        var nameCache = new Dictionary<ushort, string>();
        string beforeName = "비어 있음";
        string afterName = ResolveDisplayName(request.NewId, nameCache, "이름 미상");
        try
        {
            var pre = new FamilyMemory(world).Capture();
            if (pre.Slots is { Length: 3 } && pre.Slots[request.Index].SpouseId != 0)
                beforeName = ResolveDisplayName(pre.Slots[request.Index].SpouseId, nameCache, "이름 미상");
        }
        catch { }

        try
        {
            new FamilyMemory(world).ApplySwap(request);
            onExternalSwapApplied();
            mode = ViewMode.SlotManage;
            slotSelectionInitialized = false;
            SetFeedback($"{request.Index + 1}번 슬롯 교체 완료 ({beforeName} → {afterName})", false);
            log($"[무장정보 탭] {feedback}");
        }
        catch (Exception e)
        {
            mode = ViewMode.SlotManage;
            SetFeedback(e.Message, true);
            if (e.Message.Contains("원복 확인 불가", StringComparison.Ordinal))
                lockWritesForCurrentSession();
            log($"[무장정보 탭] 교체 실패: {e.Message}");
        }
    }

    // =========================================================================
    // Screen 1: Overview (single page — summary, parents/siblings, spouses, children, slots)
    // =========================================================================

    private void RenderOverview(OfficerFamily family, Dictionary<ushort, string> nameCache, ushort? currentYear)
    {
        // Sec 0: 가족 현황 (2 clean lines)
        string spouseCountText;
        int? fallbackSpouseCount = null;
        if (family.SpousesVerified)
        {
            spouseCountText = family.Spouses.Length == 0 ? "없음" : $"{family.Spouses.Length}명";
        }
        else
        {
            try { fallbackSpouseCount = world.Officer(family.Target.Id).RelationCount(OfficerRelation.Spouse); }
            catch { }
            spouseCountText = fallbackSpouseCount switch
            {
                null => "확인 불가",
                0 => "없음",
                _ => $"{fallbackSpouseCount.Value}명",
            };
        }

        string childCountText = family.Children.Length == 0 ? "없음" : $"{family.Children.Length}명";
        string firstSection = $"가족 현황\n배우자   {spouseCountText}\n자녀     {childCountText}";

        // Sec 1: 배우자 (6 portraits/page via Badges 4..9)
        string secondSection;
        bool drawSpouseBadges = false;
        int spousePages = 1;
        if (!family.SpousesVerified)
        {
            secondSection = fallbackSpouseCount == 0
                ? "배우자\n없음"
                : "배우자\n목록을 불러올 수 없습니다";
        }
        else if (family.Spouses.Length == 0)
        {
            secondSection = "배우자\n없음";
        }
        else
        {
            spousePages = (family.Spouses.Length + EffectBadgesPerPage - 1) / EffectBadgesPerPage;
            spousePage = Math.Clamp(spousePage, 0, spousePages - 1);
            secondSection = spousePages > 1
                ? $"배우자 ({family.Spouses.Length}명)  {spousePage + 1}/{spousePages}\n"
                : $"배우자 ({family.Spouses.Length}명)\n";
            drawSpouseBadges = true;
        }
        lastSpousePages = spousePages;

        // Sec 2: 부모와 형제 (2 clean lines)
        string? fatherName = family.Father is { } f ? ResolveNameOrEmpty(f.Id, nameCache) : null;
        string? motherName = family.Mother is { } m ? ResolveNameOrEmpty(m.Id, nameCache) : null;
        if (string.IsNullOrEmpty(fatherName)) fatherName = null;
        if (string.IsNullOrEmpty(motherName)) motherName = null;

        string parentLine = (fatherName, motherName) switch
        {
            ({ } fn, { } mn) => $"부모   {Trim(fn, 4)}, {Trim(mn, 4)}",
            ({ } fn, null) => $"부     {Trim(fn, 6)}",
            (null, { } mn) => $"모     {Trim(mn, 6)}",
            _ => "부모   없음",
        };

        string siblingLine;
        if (family.Siblings.Length == 0)
        {
            siblingLine = "형제   없음";
        }
        else
        {
            string[] sibNames = family.Siblings
                .Select(sb => ResolveDisplayName(sb.Id, nameCache, "이름 미상"))
                .ToArray();
            string joined = FormatInlineComma(sibNames, 9);
            siblingLine = joined.Length > 0
                ? $"형제   {joined}"
                : $"형제   {Trim(sibNames[0], 4)} 외 {sibNames.Length - 1}명";
        }
        string thirdSection = $"부모와 형제\n{parentLine}\n{siblingLine}";

        // Sec 3: 자녀 (3 portraits/page via Badges 1..3)
        string fourthSection;
        bool drawChildBadges = false;
        int childPages = 1;
        if (family.Children.Length == 0)
        {
            fourthSection = "자녀\n없음";
        }
        else
        {
            childPages = (family.Children.Length + WideBadgesPerPage - 1) / WideBadgesPerPage;
            childPage = Math.Clamp(childPage, 0, childPages - 1);
            fourthSection = childPages > 1
                ? $"자녀 ({family.Children.Length}명)  {childPage + 1}/{childPages}\n"
                : $"자녀 ({family.Children.Length}명)\n";
            drawChildBadges = true;
        }
        lastChildPages = childPages;

        // Sec 4: 임신 슬롯 (Protagonist only; hidden for non-protagonists unless feedback is active)
        bool refreshed = justRefreshed;
        justRefreshed = false;
        string fifthSection;
        if (feedback.Length > 0)
        {
            fifthSection = $"{(feedbackIsError ? "오류" : "안내")}\n{Trim(feedback, 34)}";
        }
        else if (family.IsProtagonist)
        {
            string heading = refreshed ? "임신 슬롯 (갱신됨)" : "임신 슬롯";
            if (family.Slots is { Length: 3 } slots)
            {
                var cols = new string[3];
                for (int i = 0; i < 3; i++)
                {
                    var sl = slots[i];
                    if (sl.SpouseId == 0)
                    {
                        cols[i] = $"{i + 1} 비어 있음";
                        continue;
                    }
                    string spName = Trim(ResolveDisplayName(sl.SpouseId, nameCache, "이름 미상"), 3);
                    string state = sl.State switch
                    {
                        "임신 중" => $"임신{sl.Months}월",
                        "출산 완료" => "출산",
                        "비임신" => sl.Chance,
                        _ => "미확인",
                    };
                    cols[i] = $"{i + 1} {spName} {state}";
                }
                fifthSection = $"{heading}\n{string.Join("   ", cols)}";
            }
            else
            {
                fifthSection = $"{heading}\n불러올 수 없습니다";
            }
        }
        else
        {
            fifthSection = "";
        }

        SafeShow(firstSection, secondSection, thirdSection, fourthSection, fifthSection);

        // Render spouse portrait badges (4..9)
        if (drawSpouseBadges)
        {
            int start = spousePage * EffectBadgesPerPage;
            int end = Math.Min(family.Spouses.Length, start + EffectBadgesPerPage);
            for (int idx = start; idx < end; idx++)
            {
                var sp = family.Spouses[idx];
                var slot = family.Slots?.FirstOrDefault(x => x.SpouseId == sp.Id);
                string label = Trim(ResolveDisplayName(sp.Id, nameCache, "이름 미상"), 4);
                string tooltip = BuildSpouseTooltip(family, sp, slot, nameCache, currentYear);
                byte[] badge = GetOrBuildEffectPortraitBadge(ResolveFaceId(sp), selected: false);
                SafeShowBadge(EffectBadgeStart + (idx - start), $"{label}\n{tooltip}", badge);
            }
        }

        // Render child portrait+name badges (1..3)
        if (drawChildBadges)
        {
            int start = childPage * WideBadgesPerPage;
            int end = Math.Min(family.Children.Length, start + WideBadgesPerPage);
            for (int idx = start; idx < end; idx++)
            {
                var ch = family.Children[idx];
                string rawName = ResolveNameOrEmpty(ch.Id, nameCache);
                bool hasName = rawName.Length > 0;
                string line1 = hasName ? Trim(rawName, 5) : "미등장";
                string line2 = FormatChildSubLabel(ch, hasName, currentYear);
                string heading = hasName ? rawName : "미등장 자녀";
                string tooltip = BuildChildTooltip(family, ch, hasName, currentYear, nameCache);
                byte[] badge = GetOrBuildWidePortraitBadge(ResolveFaceId(ch), selected: false, line1, line2);
                SafeShowBadge(WideBadgeStart + (idx - start), $"{heading} {line2}\n{tooltip}", badge);
            }
        }

        // 4 buttons (consistent default width 180)
        SafeShowButton(0, spousePages > 1 ? $"배우자 {spousePage + 1}/{spousePages}" : "배우자 다음", spousePages > 1);
        SafeShowButton(1, childPages > 1 ? $"자녀 {childPage + 1}/{childPages}" : "자녀 다음", childPages > 1);
        SafeShowButton(2, "임신 슬롯 관리", family.IsProtagonist);
        SafeShowButton(3, "새로고침", true);
    }

    // =========================================================================
    // Screen 2: SlotManage (protagonist only — zero duplicated text/badges)
    // =========================================================================

    private void RenderSlotManage(OfficerFamily family, Dictionary<ushort, string> nameCache, ushort? currentYear)
    {
        Snapshot? snap = null;
        string captureErr = "";
        try
        {
            snap = new FamilyMemory(world).Capture();
            if (snap.Hero.Id != family.Target.Id)
            {
                captureErr = "현재 주인공과 대상이 다릅니다";
                snap = null;
            }
            else if (snap.Slots is not { Length: 3 })
            {
                captureErr = "임신 슬롯 정보를 불러올 수 없습니다";
                snap = null;
            }
        }
        catch (Exception e)
        {
            captureErr = Sanitize(e.Message);
        }

        if (snap is null)
        {
            SafeShow(
                "선택된 슬롯\n확인 불가",
                "슬롯 밖 배우자\n-",
                "등록할 배우자\n-",
                "임신 슬롯\n불러올 수 없습니다",
                $"오류\n{Trim(captureErr, 32)}");
            SafeShowButton(0, "슬롯 변경", false);
            SafeShowButton(1, "배우자 변경", false);
            SafeShowButton(2, "교체 선택", false);
            SafeShowButton(3, "돌아가기", true);
            return;
        }

        var slots = snap.Slots!;
        var offSlot = GetOffSlotSpouses(snap);

        if (!slotSelectionInitialized)
        {
            int firstSwappable = Array.FindIndex(slots, sl => sl.Swappable);
            selectedSlotIndex = firstSwappable >= 0 ? firstSwappable : 0;
            slotSelectionInitialized = true;
        }
        selectedSlotIndex = Math.Clamp(selectedSlotIndex, 0, 2);

        int candIdx = offSlot.Length == 0
            ? -1
            : Array.FindIndex(offSlot, p => p.Id == selectedCandidateSpouseId);
        if (candIdx < 0 && offSlot.Length > 0)
        {
            candIdx = 0;
            selectedCandidateSpouseId = offSlot[0].Id;
        }
        Person? candidate = candIdx >= 0 ? offSlot[candIdx] : null;

        bool locked = isWritesLocked();
        bool canSwap = TryValidateSwap(snap, selectedSlotIndex, candidate, out string blockReason);

        var targetSlot = slots[selectedSlotIndex];
        string targetSpouseName = targetSlot.SpouseId != 0
            ? ResolveDisplayName(targetSlot.SpouseId, nameCache, "이름 미상")
            : "비어 있음";
        string targetStateLine = targetSlot.SpouseId == 0
            ? "상태   비어 있음"
            : targetSlot.State switch
            {
                "비임신" => $"상태   비임신  {targetSlot.Chance}",
                "임신 중" => $"상태   임신  남은 {targetSlot.Months}개월",
                "출산 완료" => "상태   출산 완료",
                _ => "상태   미확인",
            };

        // Sec 0: 선택된 슬롯 (2 clean lines)
        string firstSection =
            $"선택된 슬롯\n슬롯   {selectedSlotIndex + 1}번 {Trim(targetSpouseName, 5)}\n{targetStateLine}";

        // Sec 1: 슬롯 밖 배우자 (6/page portraits via Badges 4..9)
        string secondSection;
        int candPage = 0;
        int candPages = 1;
        if (offSlot.Length == 0)
        {
            secondSection = "슬롯 밖 배우자\n없음";
        }
        else
        {
            candPage = candIdx / EffectBadgesPerPage;
            candPages = (offSlot.Length + EffectBadgesPerPage - 1) / EffectBadgesPerPage;
            secondSection = candPages > 1
                ? $"슬롯 밖 배우자 ({offSlot.Length}명)  {candPage + 1}/{candPages}\n"
                : $"슬롯 밖 배우자 ({offSlot.Length}명)\n";
        }

        // Sec 2: 등록할 배우자 (2 clean lines)
        string thirdSection;
        if (candidate is not null)
        {
            string candName = ResolveDisplayName(candidate.Id, nameCache, "이름 미상");
            string age = FormatAge(candidate.Birth, currentYear);
            string intimacy = FormatIntimacy(snap.Hero.Id, candidate.Id);
            thirdSection = $"등록할 배우자\n이름   {Trim(candName, 6)}\n연령  {age}  친밀  {intimacy}";
        }
        else
        {
            thirdSection = "등록할 배우자\n대상 없음";
        }

        // Sec 4: 안내 / 오류 / 완료 (1 clean line)
        string fifthSection;
        if (feedback.Length > 0)
        {
            fifthSection = $"{(feedbackIsError ? "오류" : "완료")}\n{Trim(feedback, 34)}";
        }
        else if (locked)
        {
            fifthSection = "쓰기 차단\n이전 원복 확인 실패로 쓰기가 차단되었습니다";
        }
        else if (!canSwap)
        {
            fifthSection = $"안내\n{Trim(blockReason, 34)}";
        }
        else
        {
            string candName = ResolveDisplayName(candidate!.Id, nameCache, "이름 미상");
            fifthSection = $"안내\n{selectedSlotIndex + 1}번 {Trim(targetSpouseName, 4)} → {Trim(candName, 4)} 교체 가능 (0%)";
        }

        SafeShow(firstSection, secondSection, thirdSection, "임신 슬롯\n", fifthSection);

        // Off-slot spouse portrait badges (4..9)
        if (offSlot.Length > 0)
        {
            int start = candPage * EffectBadgesPerPage;
            int end = Math.Min(offSlot.Length, start + EffectBadgesPerPage);
            for (int idx = start; idx < end; idx++)
            {
                var sp = offSlot[idx];
                bool isSel = idx == candIdx;
                string label = Trim(ResolveDisplayName(sp.Id, nameCache, "이름 미상"), 4);
                string tooltip = BuildOffSlotTooltip(snap, sp, nameCache, currentYear);
                byte[] badge = GetOrBuildEffectPortraitBadge(ResolveFaceId(sp), isSel);
                SafeShowBadge(EffectBadgeStart + (idx - start), $"{label}\n{tooltip}", badge);
            }
        }

        // 3 pregnancy slot portrait+name badges (1..3)
        for (int i = 0; i < 3; i++)
        {
            var sl = slots[i];
            bool isSelected = i == selectedSlotIndex;
            string spName = sl.SpouseId != 0
                ? ResolveDisplayName(sl.SpouseId, nameCache, "이름 미상")
                : "비어 있음";
            ushort face = 0;
            if (sl.SpouseId != 0)
            {
                var p = snap.Spouses.FirstOrDefault(x => x.Id == sl.SpouseId);
                face = p is not null ? ResolveFaceId(p) : ResolveFaceIdById(sl.SpouseId);
            }

            string line1 = sl.SpouseId != 0 ? Trim(spName, 5) : "비어 있음";
            string line2 = sl.SpouseId == 0 ? "" : sl.State switch
            {
                "비임신" => $"비임신 {sl.Chance}",
                "임신 중" => $"임신 {sl.Months}개월",
                "출산 완료" => "출산 완료",
                _ => "미확인",
            };

            string tooltip = BuildSlotTooltip(sl, spName, isSelected, nameCache);
            byte[] badge = GetOrBuildWidePortraitBadge(face, isSelected, line1, line2);
            SafeShowBadge(WideBadgeStart + i, $"{i + 1}번 슬롯{(isSelected ? " (선택)" : "")}  {spName}\n{tooltip}", badge);
        }

        SafeShowButton(0, "슬롯 변경", !locked);
        SafeShowButton(1, "배우자 변경", !locked && offSlot.Length > 1);
        SafeShowButton(2, "교체 선택", canSwap);
        SafeShowButton(3, "돌아가기", true);
    }

    // =========================================================================
    // Screen 3: SlotConfirm (protagonist only — in-tab final confirmation)
    // =========================================================================

    private void RenderSlotConfirm(OfficerFamily family, Dictionary<ushort, string> nameCache, ushort? currentYear)
    {
        var req = pendingSwap;
        if (req is null || isWritesLocked())
        {
            pendingSwap = null;
            mode = ViewMode.SlotManage;
            SetFeedback(isWritesLocked() ? "이 판은 쓰기가 차단되었습니다." : "교체 대상을 다시 선택하십시오.", true);
            RenderSlotManage(family, nameCache, currentYear);
            return;
        }

        Snapshot? snap;
        Person? after;
        try
        {
            snap = new FamilyMemory(world).Capture();
            if (snap.Session != req.Session || snap.Hero.Id != family.Target.Id || snap.Hero.Id != req.HeroId ||
                snap.Slots is not { Length: 3 })
                throw new InvalidOperationException("판 또는 주인공이 변경되었습니다");

            after = snap.Spouses.SingleOrDefault(p => p.Id == req.NewId && p.Address == req.NewAddress);
            if (after is null)
                throw new InvalidOperationException("배우자 관계가 변경되었습니다");

            var fresh = PrepareSwap(snap, req.Index, after);
            if (!fresh.ExpectedTable.AsSpan().SequenceEqual(req.ExpectedTable))
                throw new InvalidOperationException("슬롯 내용이 변경되었습니다");
        }
        catch (Exception e)
        {
            pendingSwap = null;
            mode = ViewMode.SlotManage;
            SetFeedback($"취소됨: {e.Message}", true);
            RenderSlotManage(family, nameCache, currentYear);
            return;
        }

        var slot = snap.Slots![req.Index];
        string beforeName = slot.SpouseId != 0
            ? ResolveDisplayName(slot.SpouseId, nameCache, "이름 미상")
            : "비어 있음";
        string afterName = ResolveDisplayName(after.Id, nameCache, "이름 미상");
        ushort beforeFace = 0;
        if (slot.SpouseId != 0)
        {
            var beforePerson = snap.Spouses.FirstOrDefault(x => x.Id == slot.SpouseId);
            beforeFace = beforePerson is not null ? ResolveFaceId(beforePerson) : ResolveFaceIdById(slot.SpouseId);
        }
        ushort afterFace = ResolveFaceId(after);
        string afterAge = FormatAge(after.Birth, currentYear);
        string afterIntimacy = FormatIntimacy(snap.Hero.Id, after.Id);

        SafeShow(
            $"교체 내용\n슬롯   {req.Index + 1}번\n변경   {Trim(beforeName, 4)} → {Trim(afterName, 4)}",
            "안내 사항\n기존 혼인 관계가 유지됩니다\n기존 자녀 정보도 유지됩니다\n새 가능성은 0%로 초기화됩니다\n확인 시 즉시 반영됩니다",
            $"등록할 배우자\n이름   {Trim(afterName, 6)}\n연령  {afterAge}  친밀  {afterIntimacy}",
            "교체 전후\n",
            $"최종 확인\n{req.Index + 1}번 슬롯: {Trim(beforeName, 4)} → {Trim(afterName, 4)} 교체할까요?");

        string beforeLabel = slot.SpouseId != 0 ? Trim(beforeName, 5) : "비어 있음";
        SafeShowBadge(WideBadgeStart + 0,
            $"교체 전 ({req.Index + 1}번 슬롯)\n배우자   {beforeName}\n상태     {slot.State}",
            GetOrBuildWidePortraitBadge(beforeFace, selected: false, beforeLabel, $"{req.Index + 1}번 슬롯"));

        SafeShowBadge(WideBadgeStart + 1,
            $"교체 내용\n{req.Index + 1}번 슬롯\n{beforeName} → {afterName}",
            GetArrowBadge());

        SafeShowBadge(WideBadgeStart + 2,
            $"교체 후 ({req.Index + 1}번 슬롯)\n배우자   {afterName}\n연령     {afterAge}\n새 가능성  0%",
            GetOrBuildWidePortraitBadge(afterFace, selected: true, Trim(afterName, 5), "가능성 0%"));

        // Only Confirm (0) and Cancel (1); slots 2 and 3 remain hidden.
        SafeShowButton(0, "최종 교체 확인", true);
        SafeShowButton(1, "교체 취소", true);
    }

    // =========================================================================
    // Helpers (Zero visible IDs)
    // =========================================================================

    private static Person[] GetOffSlotSpouses(Snapshot s)
    {
        if (s.Slots is not { Length: 3 } slots)
            return [];
        return s.Spouses.Where(sp => !slots.Any(sl => sl.SpouseId == sp.Id)).ToArray();
    }

    private bool TryValidateSwap(Snapshot s, int slotIndex, Person? candidate, out string reason)
    {
        reason = "";
        if (isWritesLocked())
        {
            reason = "이 판은 쓰기가 차단되었습니다";
            return false;
        }
        if (candidate is null)
        {
            reason = "등록 가능한 배우자가 없습니다";
            return false;
        }
        try
        {
            _ = PrepareSwap(s, slotIndex, candidate);
            return true;
        }
        catch (Exception e)
        {
            reason = Sanitize(e.Message);
            return false;
        }
    }

    private string ResolveNameOrEmpty(ushort id, Dictionary<ushort, string> cache)
    {
        if (id == 0)
            return "";
        if (cache.TryGetValue(id, out var cached))
            return cached;
        string name = "";
        try
        {
            var raw = world.TryGetOfficer(id)?.GetComponent<OfficerComponent>()?.Name;
            if (!string.IsNullOrWhiteSpace(raw))
                name = Sanitize(raw);
        }
        catch { }
        cache[id] = name;
        return name;
    }

    private string ResolveDisplayName(ushort id, Dictionary<ushort, string> cache, string fallback)
    {
        string name = ResolveNameOrEmpty(id, cache);
        return name.Length > 0 ? name : fallback;
    }

    private string FormatIntimacy(ushort targetId, ushort otherId)
    {
        if (targetId == 0 || otherId == 0)
            return "-";
        try { return $"{world.Officer(targetId).Intimacy(world.Officer(otherId))}"; }
        catch { return "-"; }
    }

    private static string FormatAge(ushort birth, ushort? currentYear)
    {
        if (currentYear.HasValue && birth > 0 && currentYear.Value >= birth)
            return $"{currentYear.Value - birth}세";
        return "-";
    }

    private static bool IsChildUnborn(Person ch, ushort? currentYear) =>
        currentYear.HasValue && ch.Appearance > currentYear.Value;

    private static bool IsChildDeceased(Person ch, ushort? currentYear) =>
        currentYear.HasValue && ch.Death > 0 && ch.Death < currentYear.Value;

    private static string FormatChildSubLabel(Person ch, bool hasName, ushort? currentYear)
    {
        if (IsChildUnborn(ch, currentYear))
            return $"{ch.Appearance}년 예정";
        if (IsChildDeceased(ch, currentYear))
            return "사망";
        if (hasName && currentYear.HasValue && ch.Birth > 0 && currentYear.Value >= ch.Birth)
            return $"{currentYear.Value - ch.Birth}세";
        return "";
    }

    private string BuildSpouseTooltip(OfficerFamily family, Person sp, Slot? slot,
        Dictionary<ushort, string> cache, ushort? currentYear)
    {
        var lines = new List<string>(4);
        string age = FormatAge(sp.Birth, currentYear);
        if (age != "-")
            lines.Add($"연령   {age}");
        string intimacy = FormatIntimacy(family.Target.Id, sp.Id);
        if (intimacy != "-")
            lines.Add($"친밀   {intimacy}");

        var kids = ChildrenOf(family.Target, sp, family.Children);
        if (kids.Length == 0)
        {
            lines.Add("자녀   없음");
        }
        else
        {
            string[] kidNames = kids
                .Select(k => ResolveDisplayName(k.Id, cache, "미등장"))
                .ToArray();
            string summary = FormatInlineComma(kidNames, 14);
            lines.Add(summary.Length > 0
                ? $"자녀   {summary}"
                : $"자녀   {Trim(kidNames[0], 4)} 외 {kidNames.Length - 1}명");
        }

        if (family.IsProtagonist && family.Slots is not null)
        {
            string slotDetail = slot is null
                ? "미등록"
                : slot.State switch
                {
                    "비임신" => $"{slot.Index + 1}번 (비임신, {slot.Chance})",
                    "임신 중" => $"{slot.Index + 1}번 (임신 {slot.Months}개월)",
                    "출산 완료" => $"{slot.Index + 1}번 (출산 완료)",
                    _ => $"{slot.Index + 1}번 (미확인)",
                };
            lines.Add($"슬롯   {slotDetail}");
        }

        return string.Join("\n", lines);
    }

    private string BuildOffSlotTooltip(Snapshot snap, Person sp,
        Dictionary<ushort, string> cache, ushort? currentYear)
    {
        var lines = new List<string>(3);
        string age = FormatAge(sp.Birth, currentYear);
        if (age != "-")
            lines.Add($"연령   {age}");
        string intimacy = FormatIntimacy(snap.Hero.Id, sp.Id);
        if (intimacy != "-")
            lines.Add($"친밀   {intimacy}");

        var kids = ChildrenOf(snap, sp);
        if (kids.Length == 0)
        {
            lines.Add("자녀   없음");
        }
        else
        {
            string[] kidNames = kids
                .Select(k => ResolveDisplayName(k.Id, cache, "미등장"))
                .ToArray();
            string summary = FormatInlineComma(kidNames, 14);
            lines.Add(summary.Length > 0
                ? $"자녀   {summary}"
                : $"자녀   {Trim(kidNames[0], 4)} 외 {kidNames.Length - 1}명");
        }
        return string.Join("\n", lines);
    }

    private string BuildChildTooltip(OfficerFamily family, Person ch, bool hasName,
        ushort? currentYear, Dictionary<ushort, string> cache)
    {
        var lines = new List<string>(6);
        bool unborn = IsChildUnborn(ch, currentYear);
        bool deceased = IsChildDeceased(ch, currentYear);

        string status = unborn ? "미등장" : deceased ? "사망" : hasName ? "등장 중" : "미확인";
        lines.Add($"상태   {status}");

        if (!unborn && !deceased && hasName)
        {
            string age = FormatAge(ch.Birth, currentYear);
            if (age != "-")
                lines.Add($"연령   {age}");
        }

        if (ch.Birth > 0)
            lines.Add($"출생   {ch.Birth}년");
        if (ch.Appearance > 0)
            lines.Add($"등장   {ch.Appearance}년");
        if (deceased)
            lines.Add($"사망   {ch.Death}년");

        string? fatherName = ch.Father != 0 && family.RelatedParents.TryGetValue(ch.Father, out var fp)
            ? ResolveNameOrEmpty(fp.Id, cache)
            : null;
        string? motherName = ch.Mother != 0 && family.RelatedParents.TryGetValue(ch.Mother, out var mp)
            ? ResolveNameOrEmpty(mp.Id, cache)
            : null;
        if (string.IsNullOrEmpty(fatherName)) fatherName = null;
        if (string.IsNullOrEmpty(motherName)) motherName = null;

        string parents = (fatherName, motherName) switch
        {
            ({ } fn, { } mn) => $"{Trim(fn, 4)}, {Trim(mn, 4)}",
            ({ } fn, null) => Trim(fn, 6),
            (null, { } mn) => Trim(mn, 6),
            _ => "",
        };
        if (parents.Length > 0)
            lines.Add($"부모   {parents}");

        return string.Join("\n", lines);
    }

    private string BuildSlotTooltip(Slot slot, string spName, bool isSelected, Dictionary<ushort, string> cache)
    {
        var lines = new List<string>(4);
        lines.Add($"상태   {(slot.SpouseId == 0 ? "비어 있음" : slot.State)}");
        if (slot.SpouseId != 0)
        {
            if (slot.Flag == 0)
                lines.Add($"가능성 {slot.Chance}");
            else if (slot.State == "임신 중")
                lines.Add($"남은 기간  {slot.Months}개월");
            if (slot.ChildId != 0)
                lines.Add($"자녀   {ResolveDisplayName(slot.ChildId, cache, "이름 미상")}");
        }
        lines.Add($"교체   {(slot.Swappable ? "가능" : "불가")}");
        if (isSelected)
            lines.Add("현재 선택된 슬롯");
        return string.Join("\n", lines);
    }

    private ushort ResolveFaceId(Person p)
    {
        if (p.Face != 0 && p.Face != 0xFFFF)
            return p.Face;
        return ResolveFaceIdById(p.Id);
    }

    private ushort ResolveFaceIdById(ushort officerId)
    {
        if (officerId == 0)
            return 0;
        try
        {
            var comp = world.TryGetOfficer(officerId)?.GetComponent<OfficerComponent>();
            if (comp is { IsBound: true })
                return MemoryAccess.Read<ushort>(comp.Memory.Offset(0x2E));
        }
        catch { }
        return 0;
    }

    // =========================================================================
    // Safe Native API Wrappers
    // =========================================================================

    private static void SafeShow(string s0, string s1, string s2, string s3, string s4)
    {
        static string Clean(string s) => s.Replace('\0', ' ');
        string a = Clean(s0), b = Clean(s1), c = Clean(s2), d = Clean(s3), e = Clean(s4);
        int total = a.Length + b.Length + c.Length + d.Length + e.Length;
        if (total > MaxShowChars)
        {
            int over = total - MaxShowChars;
            if (e.Length > 0)
            {
                int cut = Math.Min(over, e.Length);
                e = e[..(e.Length - cut)];
                over -= cut;
            }
            if (over > 0 && d.Length > 0)
            {
                int cut = Math.Min(over, d.Length);
                d = d[..(d.Length - cut)];
                over -= cut;
            }
            if (over > 0 && b.Length > 0)
            {
                int cut = Math.Min(over, b.Length);
                b = b[..(b.Length - cut)];
            }
        }
        OfficerDetailsTab.Show(a, b, c, d, e);
    }

    private void SafeShowButton(int slot, string label, bool enabled)
    {
        if (slot is < 0 or >= OfficerDetailsTab.ButtonSlots)
            return;
        string clean = Trim(label, MaxButtonLabelChars);
        if (clean.Length == 0)
            return;
        try
        {
            OfficerDetailsTab.ShowButton(slot, clean, enabled);
        }
        catch (Exception e)
        {
            log($"무장정보 탭 버튼 표시 실패 (slot={slot}): {e.Message}");
        }
    }

    private void SafeShowBadge(int slot, string description, byte[] g1t)
    {
        if (!UiArt.IsValidSingleG1T(g1t))
            return;
        string clean = description.Replace('\0', ' ').Replace('\r', ' ');
        if (slot >= EffectBadgeStart && !clean.Contains('\n'))
            clean += "\n";
        if (clean.Length > MaxBadgeDescChars)
            clean = clean[..(MaxBadgeDescChars - 1)] + "…";
        try
        {
            OfficerDetailsTab.ShowBadge(slot, clean, g1t);
        }
        catch (Exception e)
        {
            log($"무장정보 탭 배지 표시 실패 (slot={slot}): {e.Message}");
        }
    }

    // =========================================================================
    // Badge Bitmap Composition (Transparent 256x64 BGRA8888 GT1G0600)
    // =========================================================================

    private byte[] GetPortraitPixels128(ushort faceId)
    {
        if (faceId != 0 && faceId != 0xFFFF)
        {
            byte[] loaded = portraits.LoadPortraitBgra128(getGameDirectory(), faceId);
            if (loaded.Length == 128 * 128 * 4)
                return loaded;
        }
        if (fallbackPortraitBgra128 is null)
        {
            byte[] fb = UiArt.FallbackPortrait();
            fallbackPortraitBgra128 = fb.AsSpan(UiArt.G1THeaderSize, 128 * 128 * 4).ToArray();
        }
        return fallbackPortraitBgra128;
    }

    private void EnsureBadgeCacheCapacity()
    {
        if (badgeCache.Count >= MaxBadgeCacheEntries)
            badgeCache.Clear();
    }

    // Slot 4..9 (174x32 on screen): square portrait on left, 100% transparent elsewhere.
    private byte[] GetOrBuildEffectPortraitBadge(ushort faceId, bool selected)
    {
        var key = new BadgeCacheKey(1, faceId, selected, "", "");
        if (badgeCache.TryGetValue(key, out var cached))
            return cached;

        byte[] portrait128 = GetPortraitPixels128(faceId);
        uint frameColor = selected ? FrameSelected : FrameNormal;
        int border = selected ? 3 : 2;

        byte[] built = UiArt.CreateG1T(BadgeTexW, BadgeTexH, px =>
        {
            // Square portrait box: 40x56 inside 256x64 ~= 27.2x28.0 on 174x32.
            const int x0 = 4, y0 = 4, w = 40, h = 56;
            byte fr = R(frameColor), fg = G(frameColor), fb = B(frameColor);
            FillRect(px, BadgeTexW, x0, y0, w, h, fr, fg, fb, 255);
            if (selected)
                StrokeRect(px, BadgeTexW, x0 + border, y0 + border, w - border * 2, h - border * 2,
                    R(FrameInnerDark), G(FrameInnerDark), B(FrameInnerDark));
            int inset = selected ? border + 1 : border;
            BlitPortrait128(px, BadgeTexW, portrait128, x0 + inset, y0 + inset, w - inset * 2, h - inset * 2);
        });

        EnsureBadgeCacheCapacity();
        badgeCache[key] = built;
        return built;
    }

    // Slot 1..3 (216x50 on screen): square portrait on left + anti-aliased Korean text on transparent canvas.
    private byte[] GetOrBuildWidePortraitBadge(ushort faceId, bool selected, string line1, string line2)
    {
        var key = new BadgeCacheKey(2, faceId, selected, line1, line2);
        if (badgeCache.TryGetValue(key, out var cached))
            return cached;

        byte[] portrait128 = GetPortraitPixels128(faceId);
        byte[]? textRaw = RenderTextStripBgra(line1, line2, TextCanvasW, BadgeTexH);
        uint frameColor = selected ? FrameSelected : FrameNormal;
        int border = selected ? 3 : 2;

        byte[] built = UiArt.CreateG1T(BadgeTexW, BadgeTexH, px =>
        {
            // Square portrait box: 54x58 inside 256x64 ~= 45.6x45.3 on 216x50.
            const int x0 = 3, y0 = 3, w = 54, h = 58;
            byte fr = R(frameColor), fg = G(frameColor), fb = B(frameColor);
            FillRect(px, BadgeTexW, x0, y0, w, h, fr, fg, fb, 255);
            if (selected)
                StrokeRect(px, BadgeTexW, x0 + border, y0 + border, w - border * 2, h - border * 2,
                    R(FrameInnerDark), G(FrameInnerDark), B(FrameInnerDark));
            int inset = selected ? border + 1 : border;
            BlitPortrait128(px, BadgeTexW, portrait128, x0 + inset, y0 + inset, w - inset * 2, h - inset * 2);

            if (textRaw is not null && textRaw.Length == TextCanvasW * BadgeTexH * 4)
            {
                for (int y = 0; y < BadgeTexH; y++)
                {
                    int srcRow = y * TextCanvasW * 4;
                    for (int x = 0; x < TextCanvasW; x++)
                    {
                        int si = srcRow + x * 4;
                        byte a1 = textRaw[si + 2]; // red channel = line1 alpha
                        byte a2 = textRaw[si + 1]; // green channel = line2 alpha
                        if (a1 > 0)
                            UiArt.SetPixel(px, BadgeTexW, TextCanvasX + x, y, 0x2B, 0x21, 0x18, a1);
                        else if (a2 > 0)
                            UiArt.SetPixel(px, BadgeTexW, TextCanvasX + x, y, 0x5B, 0x4A, 0x38, a2);
                    }
                }
            }
        });

        EnsureBadgeCacheCapacity();
        badgeCache[key] = built;
        return built;
    }

    // Slot 2 in SlotConfirm: transparent canvas with a clean centered antique-gold right arrow.
    private byte[] GetArrowBadge()
    {
        if (arrowBadgeCache is not null)
            return arrowBadgeCache;

        arrowBadgeCache = UiArt.CreateG1T(BadgeTexW, BadgeTexH, px =>
        {
            const int shaftY = 26, shaftH = 12, shaftX = 82, shaftW = 58;
            const int headX = 138, headLen = 34, headHalfH = 20;

            // Subtle dark outline
            FillRect(px, BadgeTexW, shaftX - 1, shaftY - 1, shaftW + 2, shaftH + 2, 0x3A, 0x2E, 0x20, 200);
            for (int dy = -headHalfH - 1; dy <= headHalfH + 1; dy++)
            {
                int w = (headLen + 2) - Math.Abs(dy) * (headLen + 2) / (headHalfH + 2);
                if (w > 0)
                    FillRect(px, BadgeTexW, headX, 32 + dy, w, 1, 0x3A, 0x2E, 0x20, 200);
            }

            // Antique gold fill
            FillRect(px, BadgeTexW, shaftX, shaftY, shaftW, shaftH, 0xC9, 0xA0, 0x4C, 255);
            for (int dy = -headHalfH; dy <= headHalfH; dy++)
            {
                int w = headLen - Math.Abs(dy) * headLen / (headHalfH + 1);
                if (w > 0)
                    FillRect(px, BadgeTexW, headX, 32 + dy, w, 1, 0xDC, 0xB3, 0x56, 255);
            }
        });
        return arrowBadgeCache;
    }

    private static void BlitPortrait128(Span<byte> dst, int dstW, byte[] src128, int dx0, int dy0, int w, int h)
    {
        if (src128.Length < 128 * 128 * 4 || w <= 0 || h <= 0)
            return;

        // Crop interior [2..126) x [2..126) to omit the 128x128 portrait's outer 2px border.
        const int srcMin = 2, srcSpan = 124;
        for (int y = 0; y < h; y++)
        {
            int sy0 = srcMin + y * srcSpan / h;
            int sy1 = Math.Max(sy0 + 1, srcMin + (y + 1) * srcSpan / h);
            if (sy1 > 126) sy1 = 126;

            for (int x = 0; x < w; x++)
            {
                int sx0 = srcMin + x * srcSpan / w;
                int sx1 = Math.Max(sx0 + 1, srcMin + (x + 1) * srcSpan / w);
                if (sx1 > 126) sx1 = 126;

                int sumB = 0, sumG = 0, sumR = 0, count = 0;
                for (int sy = sy0; sy < sy1; sy++)
                {
                    int row = sy * 128 * 4;
                    for (int sx = sx0; sx < sx1; sx++)
                    {
                        int si = row + sx * 4;
                        sumB += src128[si];
                        sumG += src128[si + 1];
                        sumR += src128[si + 2];
                        count++;
                    }
                }

                UiArt.SetPixel(dst, dstW, dx0 + x, dy0 + y,
                    (byte)(sumR / count), (byte)(sumG / count), (byte)(sumB / count), 255);
            }
        }
    }

    private static void FillRect(Span<byte> px, int w, int x0, int y0, int rw, int rh, byte r, byte g, byte b, byte a)
    {
        for (int y = Math.Max(0, y0); y < Math.Min(BadgeTexH, y0 + rh); y++)
            for (int x = Math.Max(0, x0); x < Math.Min(w, x0 + rw); x++)
                UiArt.SetPixel(px, w, x, y, r, g, b, a);
    }

    private static void StrokeRect(Span<byte> px, int w, int x0, int y0, int rw, int rh, byte r, byte g, byte b)
    {
        FillRect(px, w, x0, y0, rw, 1, r, g, b, 255);
        FillRect(px, w, x0, y0 + rh - 1, rw, 1, r, g, b, 255);
        FillRect(px, w, x0, y0, 1, rh, r, g, b, 255);
        FillRect(px, w, x0 + rw - 1, y0, 1, rh, r, g, b, 255);
    }

    private static byte R(uint rgb) => (byte)((rgb >> 16) & 0xFF);
    private static byte G(uint rgb) => (byte)((rgb >> 8) & 0xFF);
    private static byte B(uint rgb) => (byte)(rgb & 0xFF);

    // =========================================================================
    // Safe Managed Win32 GDI Korean Text Renderer (for Badges 1..3)
    // =========================================================================

    private static byte[]? RenderTextStripBgra(string line1, string line2, int width, int height)
    {
        if (width <= 0 || height <= 0 || (string.IsNullOrEmpty(line1) && string.IsNullOrEmpty(line2)))
            return null;

        IntPtr hdc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;
        IntPtr font1 = IntPtr.Zero;
        IntPtr font2 = IntPtr.Zero;
        IntPtr oldFont = IntPtr.Zero;
        bool hasOldFont = false;

        try
        {
            hdc = CreateCompatibleDC(IntPtr.Zero);
            if (hdc == IntPtr.Zero)
                return null;

            var bi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0, // BI_RGB
                },
            };

            hBitmap = CreateDIBSection(hdc, ref bi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || bits == IntPtr.Zero)
                return null;

            oldBitmap = SelectObject(hdc, hBitmap);
            SetBkMode(hdc, TransparentBkMode);

            const uint format = DtLeft | DtVCenter | DtSingleLine | DtNoPrefix | DtEndEllipsis;

            if (!string.IsNullOrEmpty(line1))
            {
                font1 = CreateFontW(-26, 0, 0, 0, FwSemiBold, 0, 0, 0, DefaultCharset,
                    0, 0, AntialiasedQuality, 0, "Malgun Gothic");
                if (font1 != IntPtr.Zero)
                {
                    oldFont = SelectObject(hdc, font1);
                    hasOldFont = true;
                    SetTextColor(hdc, ColorRefRed);
                    var r1 = new GdiRect
                    {
                        Left = 0,
                        Top = string.IsNullOrEmpty(line2) ? 16 : 6,
                        Right = width,
                        Bottom = string.IsNullOrEmpty(line2) ? 50 : 36,
                    };
                    DrawTextW(hdc, line1, line1.Length, ref r1, format);
                }
            }

            if (!string.IsNullOrEmpty(line2))
            {
                font2 = CreateFontW(-20, 0, 0, 0, FwNormal, 0, 0, 0, DefaultCharset,
                    0, 0, AntialiasedQuality, 0, "Malgun Gothic");
                if (font2 != IntPtr.Zero)
                {
                    IntPtr prev = SelectObject(hdc, font2);
                    if (!hasOldFont)
                    {
                        oldFont = prev;
                        hasOldFont = true;
                    }
                    SetTextColor(hdc, ColorRefGreen);
                    var r2 = new GdiRect
                    {
                        Left = 0,
                        Top = 36,
                        Right = width,
                        Bottom = 60,
                    };
                    DrawTextW(hdc, line2, line2.Length, ref r2, format);
                }
            }

            GdiFlush();
            byte[] buffer = new byte[width * height * 4];
            Marshal.Copy(bits, buffer, 0, buffer.Length);
            return buffer;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hasOldFont && hdc != IntPtr.Zero && oldFont != IntPtr.Zero)
                SelectObject(hdc, oldFont);
            if (font1 != IntPtr.Zero)
                DeleteObject(font1);
            if (font2 != IntPtr.Zero)
                DeleteObject(font2);
            if (hdc != IntPtr.Zero && oldBitmap != IntPtr.Zero)
                SelectObject(hdc, oldBitmap);
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);
            if (hdc != IntPtr.Zero)
                DeleteDC(hdc);
        }
    }

    private const int TransparentBkMode = 1;
    private const int FwNormal = 400;
    private const int FwSemiBold = 600;
    private const uint DefaultCharset = 1;
    private const uint AntialiasedQuality = 4;
    private const uint DtLeft = 0x0;
    private const uint DtVCenter = 0x4;
    private const uint DtSingleLine = 0x20;
    private const uint DtNoPrefix = 0x800;
    private const uint DtEndEllipsis = 0x8000;
    private const uint ColorRefRed = 0x000000FF;
    private const uint ColorRefGreen = 0x0000FF00;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(
        int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight,
        uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet,
        uint iOutPrecision, uint iClipPrecision, uint iQuality, uint iPitchAndFamily,
        [MarshalAs(UnmanagedType.LPWStr)] string pszFaceName);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern uint SetTextColor(IntPtr hdc, uint color);

    [DllImport("gdi32.dll")]
    private static extern bool GdiFlush();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawTextW(
        IntPtr hdc,
        [MarshalAs(UnmanagedType.LPWStr)] string lpchText,
        int cchText,
        ref GdiRect lprc,
        uint format);

    // =========================================================================
    // Text Utilities
    // =========================================================================

    private static string Sanitize(string text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        return text.Replace('\0', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    private static string Trim(string text, int maxChars)
    {
        string clean = Sanitize(text);
        if (clean.Length <= maxChars)
            return clean;
        return maxChars <= 1 ? clean[..Math.Max(0, maxChars)] : clean[..(maxChars - 1)] + "…";
    }

    // Returns comma-joined names that fit within maxChars, or empty string if even 1 item is crowded.
    private static string FormatInlineComma(string[] names, int maxChars)
    {
        if (names.Length == 0)
            return "";
        var shown = new List<string>(names.Length);
        int len = 0;
        for (int i = 0; i < names.Length; i++)
        {
            string name = Sanitize(names[i]);
            int added = (shown.Count > 0 ? 2 : 0) + name.Length;
            if (shown.Count > 0 && len + added > maxChars)
                return $"{string.Join(", ", shown)} 외 {names.Length - shown.Count}명";
            if (shown.Count == 0 && name.Length > maxChars)
                return "";
            shown.Add(name);
            len += added;
        }
        return string.Join(", ", shown);
    }
}
