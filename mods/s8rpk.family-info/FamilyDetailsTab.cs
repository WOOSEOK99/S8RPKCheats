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
    private const int SummaryBadge = 10;
    private const int EffectBadgeStart = 4;
    private const int EffectBadgesPerPage = 6;

    private const int BadgeTexW = 256;
    private const int BadgeTexH = 64;
    private const int TextCanvasX = 64;

    private const uint FrameNormal = 0x8A7248;
    private const uint FrameSelected = 0xE2B952;
    private const uint FrameInnerDark = 0x3A2E20;
    private const uint NameText = 0x2B2118;
    private const uint SubTextSepia = 0x5B4A38;
    private const uint SubTextReady = 0x1F6B45;
    private const uint SubTextBlocked = 0x8B3A2E;
    private const string SwapNotice = "교체 안내\n혼인과 자녀 정보 유지\n임신 가능성 0%로 초기화";

    private enum ViewMode
    {
        Overview,
        SlotManage,
        SlotConfirm,
    }

    private readonly record struct BadgeCacheKey(
        byte Kind,
        ushort? FaceId,
        bool Selected,
        string Line1,
        string Line2,
        uint Line2Rgb);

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
    }

    private void ClearFeedback()
    {
        feedback = "";
        feedbackIsError = false;
    }

    private void SetFeedback(string message, bool isError)
    {
        feedback = isError ? DisplayError(message) : Sanitize(message);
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
            SafeShow("가족 현황\n세이브를 불러오십시오", "", "", "", "");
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
            string partialSpouse = "미확인";
            try
            {
                int count = world.Officer(officerId).RelationCount(OfficerRelation.Spouse);
                partialSpouse = count == 0 ? "없음" : $"{count}명";
            }
            catch { }

            string fifth = feedback.Length > 0
                ? $"안내\n{Trim(feedback, 24)}"
                : $"오류\n{Trim(DisplayError(e.Message), 24)}";
            SafeShow(
                $"가족 현황\n배우자 {partialSpouse}   자녀 미확인\n부모 미확인   형제 미확인",
                "자녀\n확인 불가",
                "",
                "배우자\n목록을 불러올 수 없습니다",
                fifth);
            SafeShowButton(0, "배우자 넘기기", false);
            SafeShowButton(1, "자녀 넘기기", false);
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
    // 기본 화면
    // =========================================================================

    private void RenderOverview(OfficerFamily family, Dictionary<ushort, string> nameCache, ushort? currentYear)
    {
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
                null => "미확인",
                0 => "없음",
                _ => $"{fallbackSpouseCount.Value}명",
            };
        }

        string childCountText = family.Children.Length == 0 ? "없음" : $"{family.Children.Length}명";
        int parentCount = (family.Father is null ? 0 : 1) + (family.Mother is null ? 0 : 1);
        string parentCountText = parentCount == 0 ? "없음" : $"{parentCount}명";
        string siblingCountText = family.Siblings.Length == 0 ? "없음" : $"{family.Siblings.Length}명";

        // 10번 배지는 첫 번째 칸 안에 있다. 항목명과 인원수를 네 열에 맞춰 그린다.
        byte[]? summary = GetOrBuildSummaryBadge(
            [spouseCountText, childCountText, parentCountText, siblingCountText]);
        string firstSection = $"가족 현황\n배우자 {spouseCountText}   자녀 {childCountText}" +
            $"\n부모 {parentCountText}   형제 {siblingCountText}";
        if (summary is not null)
        {
            string[] parents = new[] { family.Father, family.Mother }
                .OfType<Person>()
                .Select(p => ResolveDisplayName(p.Id, nameCache, "이름 미상"))
                .ToArray();
            string parentNames = parents.Length == 0 ? "없음" : string.Join(", ", parents);
            string siblings = family.Siblings.Length == 1
                ? ResolveDisplayName(family.Siblings[0].Id, nameCache, "이름 미상")
                : siblingCountText;
            // 첫 줄은 배지 중앙에 자동으로 그려지므로 비워 둔다.
            if (SafeShowBadge(SummaryBadge, $"\n부모   {parentNames}\n형제   {siblings}", summary))
                firstSection = "가족 현황";
        }

        // Sec 1: 자녀 (6 portraits/page via small Badges 4..9)
        string secondSection;
        bool drawChildBadges = false;
        int childPages = 1;
        if (family.Children.Length == 0)
        {
            secondSection = "자녀\n없음";
        }
        else
        {
            childPages = (family.Children.Length + EffectBadgesPerPage - 1) / EffectBadgesPerPage;
            childPage = Math.Clamp(childPage, 0, childPages - 1);
            secondSection = $"자녀 ({family.Children.Length}명)    {childPage + 1}/{childPages}";
            drawChildBadges = true;
        }
        lastChildPages = childPages;

        // Sec 3: 배우자 (3 portraits/page via large Badges 1..3)
        string fourthSection;
        bool drawSpouseBadges = false;
        int spousePages = 1;
        if (!family.SpousesVerified)
        {
            fourthSection = fallbackSpouseCount == 0
                ? "배우자\n없음"
                : "배우자\n목록을 불러올 수 없습니다";
        }
        else if (family.Spouses.Length == 0)
        {
            fourthSection = "배우자\n없음";
        }
        else
        {
            spousePages = (family.Spouses.Length + WideBadgesPerPage - 1) / WideBadgesPerPage;
            spousePage = Math.Clamp(spousePage, 0, spousePages - 1);
            fourthSection = $"배우자 ({family.Spouses.Length}명)    {spousePage + 1}/{spousePages}";
            drawSpouseBadges = true;
        }
        lastSpousePages = spousePages;

        string fifthSection = feedback.Length > 0
            ? $"{(feedbackIsError ? "오류" : "안내")}\n{Trim(feedback, 24)}"
            : "";
        SafeShow(firstSection, secondSection, "", fourthSection, fifthSection);

        // Render child portrait badges (4..9)
        if (drawChildBadges)
        {
            int start = childPage * EffectBadgesPerPage;
            int end = Math.Min(family.Children.Length, start + EffectBadgesPerPage);
            for (int idx = start; idx < end; idx++)
            {
                var ch = family.Children[idx];
                string rawName = ResolveNameOrEmpty(ch.Id, nameCache);
                bool hasName = rawName.Length > 0;
                string label = hasName ? rawName : "미등장";
                string tooltip = BuildChildTooltip(family, ch, hasName, currentYear, nameCache);
                ShowSmallPortrait(idx - start, ch, label, tooltip, selected: false);
            }
        }

        // Render spouse portrait+name badges (1..3)
        if (drawSpouseBadges)
        {
            int start = spousePage * WideBadgesPerPage;
            int end = Math.Min(family.Spouses.Length, start + WideBadgesPerPage);
            for (int idx = start; idx < end; idx++)
            {
                var sp = family.Spouses[idx];
                var slot = family.Slots?.FirstOrDefault(x => x.SpouseId == sp.Id);
                string spName = ResolveDisplayName(sp.Id, nameCache, "이름 미상");
                string tooltip = BuildSpouseTooltip(family, sp, slot, nameCache, currentYear);
                byte[]? badge = GetOrBuildWidePortraitBadge(ResolveFaceId(sp), selected: false, spName, "");
                SafeShowBadge(WideBadgeStart + (idx - start), $"{spName}\n{tooltip}", badge);
            }
        }

        bool retry = !family.SpousesVerified || (family.IsProtagonist && family.Slots is null);
        int offset = retry ? 0 : 100;
        SafeShowButton(0, "배우자 넘기기", spousePages > 1, offset);
        SafeShowButton(1, "자녀 넘기기", childPages > 1, offset);
        SafeShowButton(2, "임신 슬롯 관리", family.IsProtagonist, offset);
        if (retry)
            SafeShowButton(3, "새로고침", true);
    }

    // =========================================================================
    // 임신 슬롯 관리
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
            captureErr = DisplayError(e.Message);
        }

        if (snap is null)
        {
            SafeShow(
                "임신 슬롯 관리\n정보를 불러올 수 없습니다",
                "",
                "",
                "현재 임신 슬롯\n확인 불가",
                $"오류\n{Trim(captureErr, 24)}");
            SafeShowButton(0, "슬롯 선택", false);
            SafeShowButton(1, "배우자 선택", false);
            SafeShowButton(2, "교체 확인", false);
            SafeShowButton(3, "가족정보로 복귀", true);
            return;
        }

        var slots = snap.Slots!;
        var offSlot = GetOffSlotSpouses(snap);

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
        var available = new bool[slots.Length];
        var reasons = new string[slots.Length];
        for (int i = 0; i < slots.Length; i++)
            available[i] = TryValidateSwap(snap, i, candidate, out reasons[i]);

        if (!slotSelectionInitialized)
        {
            int firstAvailable = Array.IndexOf(available, true);
            selectedSlotIndex = firstAvailable >= 0 ? firstAvailable : 0;
            slotSelectionInitialized = true;
        }

        string firstSection = locked
            ? "쓰기 차단\n원복을 확인할 수 없습니다\n저장하지 마십시오"
            : SwapNotice;

        string secondSection = "슬롯 밖 배우자\n없음";
        int candPage = 0;
        if (candidate is not null)
        {
            candPage = candIdx / EffectBadgesPerPage;
            int candPages = (offSlot.Length + EffectBadgesPerPage - 1) / EffectBadgesPerPage;
            secondSection = $"슬롯 밖 배우자 ({offSlot.Length}명)";
            if (candPages > 1)
                secondSection += $"    {candPage + 1}/{candPages}";
        }

        var targetSlot = slots[selectedSlotIndex];
        string thirdSection = "";
        if (feedback.Length > 0)
        {
            thirdSection = FormatNotice(feedbackIsError ? "오류" : "안내", feedback);
        }
        else if (!locked && candidate is not null && !available[selectedSlotIndex])
        {
            string message = available.Contains(true) ? "다른 슬롯을 선택하십시오" : reasons[selectedSlotIndex];
            thirdSection = FormatNotice("교체 불가", message);
        }

        string targetName = targetSlot.SpouseId == 0
            ? "비어 있음"
            : ResolveDisplayName(targetSlot.SpouseId, nameCache, "이름 미상");
        string preview = candidate is null
            ? "등록할 배우자가 없습니다"
            : $"{Trim(targetName, 10)}  →  {Trim(ResolveDisplayName(candidate.Id, nameCache, "이름 미상"), 10)}";
        string fifthSection = $"교체 대상    슬롯 {selectedSlotIndex + 1}\n{preview}";
        SafeShow(firstSection, secondSection, thirdSection, "현재 임신 슬롯", fifthSection);

        // 슬롯 밖 배우자 (4~9)
        if (offSlot.Length > 0)
        {
            int start = candPage * EffectBadgesPerPage;
            int end = Math.Min(offSlot.Length, start + EffectBadgesPerPage);
            for (int idx = start; idx < end; idx++)
            {
                var sp = offSlot[idx];
                bool isSel = idx == candIdx;
                string name = ResolveDisplayName(sp.Id, nameCache, "이름 미상");
                string tooltip = BuildOffSlotTooltip(snap, sp, nameCache, currentYear);
                ShowSmallPortrait(idx - start, sp, name, tooltip, isSel);
            }
        }

        // 현재 임신 슬롯 (1~3)
        for (int i = 0; i < 3; i++)
        {
            var sl = slots[i];
            bool isSelected = i == selectedSlotIndex;
            string spName = sl.SpouseId != 0
                ? ResolveDisplayName(sl.SpouseId, nameCache, "이름 미상")
                : "비어 있음";
            ushort? face = null;
            if (sl.SpouseId != 0)
            {
                var p = snap.Spouses.FirstOrDefault(x => x.Id == sl.SpouseId);
                face = p is not null ? ResolveFaceId(p) : ResolveFaceIdById(sl.SpouseId);
            }

            string line1 = $"슬롯 {i + 1}  {spName}";
            string state = sl.SpouseId == 0 ? "" : sl.State switch
            {
                "비임신" => $"비임신 {sl.Chance}  ",
                "임신 중" => $"임신 {sl.Months}개월  ",
                _ => $"{sl.State}  ",
            };
            bool canSwap = available[i];
            string line2 = state + (canSwap ? "교체 가능" : "교체 불가");
            string tooltip = BuildSlotTooltip(sl, canSwap, nameCache);
            byte[]? badge = GetOrBuildWidePortraitBadge(face, isSelected, line1, line2,
                canSwap ? SubTextReady : SubTextBlocked);
            // 매니저는 툴팁 문구가 같으면 이전 배지 이미지를 재사용한다.
            string heading = $"슬롯 {i + 1}  {spName}{(isSelected ? " (선택)" : "")}";
            SafeShowBadge(WideBadgeStart + i, $"{heading}\n{tooltip}", badge);
        }

        SafeShowButton(0, "슬롯 선택", !locked);
        SafeShowButton(1, "배우자 선택", !locked && offSlot.Length > 1);
        SafeShowButton(2, "교체 확인", available[selectedSlotIndex]);
        SafeShowButton(3, "가족정보로 복귀", true);
    }

    // =========================================================================
    // 교체 확인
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
        ushort? beforeFace = null;
        if (slot.SpouseId != 0)
        {
            var beforePerson = snap.Spouses.FirstOrDefault(x => x.Id == slot.SpouseId);
            beforeFace = beforePerson is not null ? ResolveFaceId(beforePerson) : ResolveFaceIdById(slot.SpouseId);
        }
        ushort afterFace = ResolveFaceId(after);
        string afterAge = FormatAge(after.Birth, currentYear);
        string afterIntimacy = FormatIntimacy(snap.Hero.Id, after.Id);

        bool beforeShown = SafeShowBadge(WideBadgeStart,
            $"교체 전  {beforeName}\n슬롯   {req.Index + 1}번\n상태   {(slot.SpouseId == 0 ? "비어 있음" : slot.State)}",
            GetOrBuildWidePortraitBadge(beforeFace, selected: false, beforeName, "교체 전"));

        SafeShowBadge(WideBadgeStart + 1,
            $"교체 내용\n슬롯 {req.Index + 1}\n{beforeName} → {afterName}",
            GetArrowBadge());

        bool afterShown = SafeShowBadge(WideBadgeStart + 2,
            $"교체 후  {afterName}\n연령     {afterAge}\n친밀     {afterIntimacy}\n새 가능성  0%",
            GetOrBuildWidePortraitBadge(afterFace, selected: true, afterName, "교체 후", SubTextReady));

        // 긴 이름과 배지 표시 실패 시에는 본문에서도 대상을 확인할 수 있게 한다.
        bool showNames = !beforeShown || !afterShown || beforeName.Length > 7 || afterName.Length > 7;
        string confirmation = showNames
            ? $"{Trim(beforeName, 10)}  →  {Trim(afterName, 10)}"
            : "확인하면 즉시 교체됩니다";
        SafeShow(SwapNotice, "", "", $"슬롯 {req.Index + 1}    교체 전후", $"최종 확인\n{confirmation}");
        SafeShowButton(0, "최종 교체 확인", true, 200);
        SafeShowButton(1, "교체 취소", true, 200);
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
            reason = DisplayError(e.Message);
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

    // 짧은 툴팁의 본문은 세 줄까지 표시된다.
    private string FormatSpouseDetails(ushort targetId, Person spouse, ushort? currentYear)
    {
        string age = FormatAge(spouse.Birth, currentYear);
        string intimacy = FormatIntimacy(targetId, spouse.Id);
        if (age == "-")
            return intimacy == "-" ? "" : $"친밀   {intimacy}";
        return intimacy == "-" ? $"연령   {age}" : $"연령   {age}    친밀   {intimacy}";
    }

    private string BuildSpouseTooltip(OfficerFamily family, Person sp, Slot? slot,
        Dictionary<ushort, string> cache, ushort? currentYear)
    {
        var lines = new List<string>(3);
        string details = FormatSpouseDetails(family.Target.Id, sp, currentYear);
        if (details.Length > 0)
            lines.Add(details);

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
        string details = FormatSpouseDetails(snap.Hero.Id, sp, currentYear);
        if (details.Length > 0)
            lines.Add(details);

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
        var lines = new List<string>(3);
        bool unborn = IsChildUnborn(ch, currentYear);
        bool deceased = IsChildDeceased(ch, currentYear);

        string status = unborn ? "미등장" : deceased ? $"사망   {ch.Death}년" : hasName ? "등장 중" : "미확인";
        string age = !unborn && !deceased && hasName ? FormatAge(ch.Birth, currentYear) : "-";
        lines.Add(age == "-" ? $"상태   {status}" : $"상태   {status}    연령   {age}");

        string birth = ch.Birth > 0 ? $"출생   {ch.Birth}년" : "";
        string appearance = ch.Appearance > 0 ? $"등장   {ch.Appearance}년" : "";
        if (birth.Length > 0 || appearance.Length > 0)
            lines.Add($"{birth}    {appearance}".Trim());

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

    private string BuildSlotTooltip(Slot slot, bool canSwap, Dictionary<ushort, string> cache)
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
        lines.Add($"교체   {(canSwap ? "가능" : "불가")}");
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

    private void SafeShowButton(int slot, string label, bool enabled, int offset = 0)
    {
        if (slot is < 0 or >= OfficerDetailsTab.ButtonSlots)
            return;
        string clean = Trim(label, MaxButtonLabelChars);
        if (clean.Length == 0)
            return;
        try
        {
            // 열린 창에서는 버튼 너비가 고정되므로 위치만 바꾼다.
            OfficerDetailsTab.ShowButton(slot, clean, 940 + slot * 200 + offset, 812, 180, enabled);
        }
        catch (Exception e)
        {
            log($"무장정보 탭 버튼 표시 실패 (slot={slot}): {e.Message}");
        }
    }

    private void ShowSmallPortrait(int index, Person person, string name, string tooltip, bool selected)
    {
        string label = Trim(name, 4);
        if (label != name)
            tooltip = $"{name}\n{tooltip}";
        byte[] badge = GetOrBuildEffectPortraitBadge(ResolveFaceId(person), selected);
        SafeShowBadge(EffectBadgeStart + index, $"{label}\n{tooltip}", badge);
    }

    private bool SafeShowBadge(int slot, string description, byte[]? g1t)
    {
        if (g1t is null || !UiArt.IsValidSingleG1T(g1t))
            return false;
        string clean = description.Replace('\0', ' ').Replace('\r', ' ');
        if (slot >= EffectBadgeStart && !clean.Contains('\n'))
            clean += "\n";
        if (clean.Length > MaxBadgeDescChars)
            clean = clean[..(MaxBadgeDescChars - 1)] + "…";
        try
        {
            return OfficerDetailsTab.ShowBadge(slot, clean, g1t) == 0;
        }
        catch (Exception e)
        {
            log($"무장정보 탭 배지 표시 실패 (slot={slot}): {e.Message}");
            return false;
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

    private byte[]? GetOrBuildSummaryBadge(string[] counts)
    {
        var key = new BadgeCacheKey(3, null, false, string.Join("\n", counts), "", 0);
        if (badgeCache.TryGetValue(key, out var cached))
            return cached;

        byte[]? text = RenderTextStripBgra(["배우자", "자녀", "부모", "형제"], counts, BadgeTexW);
        if (text is null)
            return null;

        byte[] built = UiArt.CreateG1T(BadgeTexW, BadgeTexH, px =>
            DrawBadgeText(px, text, 0, SubTextSepia, NameText));
        EnsureBadgeCacheCapacity();
        badgeCache[key] = built;
        return built;
    }

    // 4~9번 배지의 이름은 매니저가 가로 중앙에 그린다.
    private byte[] GetOrBuildEffectPortraitBadge(ushort faceId, bool selected)
    {
        var key = new BadgeCacheKey(1, faceId, selected, "", "", 0);
        if (badgeCache.TryGetValue(key, out var cached))
            return cached;

        byte[] portrait128 = GetPortraitPixels128(faceId);
        uint frameColor = selected ? FrameSelected : FrameNormal;
        int border = selected ? 3 : 2;

        byte[] built = UiArt.CreateG1T(BadgeTexW, BadgeTexH, px =>
        {
            // 174×32에서 약 30×30. 네 글자 이름의 시작점은 왼쪽에서 43px이다.
            const int x0 = 3, y0 = 2, w = 44, h = 60;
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

    // 1~3번 배지는 216×50이므로 초상화 옆에 이름을 배치한다.
    private byte[]? GetOrBuildWidePortraitBadge(ushort? faceId, bool selected, string line1, string line2,
        uint line2Rgb = SubTextSepia)
    {
        var key = new BadgeCacheKey(2, faceId, selected, line1, line2, line2Rgb);
        if (badgeCache.TryGetValue(key, out var cached))
            return cached;

        byte[]? portrait128 = faceId.HasValue ? GetPortraitPixels128(faceId.Value) : null;
        // 이름만 표시하는 경우 초상화와 이름을 한 묶음으로 가운데에 놓는다.
        int x0 = line2.Length == 0 ? Math.Max(0, (BadgeTexW - TextCanvasX - line1.Length * 25) / 2) : 0;
        int textX = x0 + TextCanvasX;
        byte[]? text = RenderTextStripBgra([line1], line2.Length == 0 ? [] : [line2], BadgeTexW - textX - 4);
        if (text is null)
            return null;
        uint frameColor = selected ? FrameSelected : FrameNormal;
        int border = selected ? 3 : 2;

        byte[] built = UiArt.CreateG1T(BadgeTexW, BadgeTexH, px =>
        {
            // 59×64 텍스처 영역은 화면에서 약 50×50이다.
            const int w = 59, h = BadgeTexH;
            if (portrait128 is not null)
            {
                FillRect(px, BadgeTexW, x0, 0, w, h, R(frameColor), G(frameColor), B(frameColor), 255);
                if (selected)
                    StrokeRect(px, BadgeTexW, x0 + border, border, w - border * 2, h - border * 2,
                        R(FrameInnerDark), G(FrameInnerDark), B(FrameInnerDark));
                int inset = selected ? border + 1 : border;
                BlitPortrait128(px, BadgeTexW, portrait128, x0 + inset, inset, w - inset * 2, h - inset * 2);
            }
            else if (selected)
            {
                StrokeRect(px, BadgeTexW, x0, 0, w, h, R(frameColor), G(frameColor), B(frameColor));
            }

            DrawBadgeText(px, text, textX, NameText, line2Rgb);
        });

        EnsureBadgeCacheCapacity();
        badgeCache[key] = built;
        return built;
    }

    private static void DrawBadgeText(Span<byte> px, byte[] text, int left, uint firstColor, uint secondColor)
    {
        int width = text.Length / (BadgeTexH * 4);
        for (int y = 0; y < BadgeTexH; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = (y * width + x) * 4;
                byte first = text[index + 2];
                byte alpha = first != 0 ? first : text[index + 1];
                if (alpha == 0)
                    continue;
                uint color = first != 0 ? firstColor : secondColor;
                UiArt.SetPixel(px, BadgeTexW, left + x, y, R(color), G(color), B(color), alpha);
            }
        }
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
    // GDI 한글 배지 렌더링
    // =========================================================================

    private static byte[]? RenderTextStripBgra(string[] first, string[] second, int width)
    {
        const int height = BadgeTexH;
        bool summary = first.Length > 1;

        IntPtr hdc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;
        IntPtr font1 = IntPtr.Zero;
        IntPtr font2 = IntPtr.Zero;
        IntPtr oldFont = IntPtr.Zero;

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

            // 첫 행은 R, 둘째 행은 G 채널에 글자 투명도를 기록한다.
            void DrawRow(string[] columns, int top, int bottom)
            {
                uint format = DtVCenter | DtSingleLine | DtNoPrefix | DtEndEllipsis;
                if (columns.Length > 1)
                    format |= DtCenter;
                int columnWidth = width / columns.Length;
                for (int i = 0; i < columns.Length; i++)
                {
                    var rect = new GdiRect
                    {
                        Left = i * columnWidth,
                        Top = top,
                        Right = (i + 1) * columnWidth,
                        Bottom = bottom,
                    };
                    DrawTextW(hdc, columns[i], columns[i].Length, ref rect, format);
                }
            }

            font1 = CreateFontW(summary ? -17 : -25, 0, 0, 0, summary ? FwNormal : FwSemiBold, 0, 0, 0,
                DefaultCharset, 0, 0, AntialiasedQuality, 0, "Malgun Gothic");
            if (font1 == IntPtr.Zero)
                return null;
            oldFont = SelectObject(hdc, font1);
            SetTextColor(hdc, ColorRefRed);
            DrawRow(first, second.Length == 0 ? 16 : 3, second.Length == 0 ? 50 : 34);

            if (second.Length > 0)
            {
                font2 = CreateFontW(summary ? -18 : -17, 0, 0, 0, summary ? FwSemiBold : FwNormal, 0, 0, 0,
                    DefaultCharset, 0, 0, AntialiasedQuality, 0, "Malgun Gothic");
                if (font2 == IntPtr.Zero)
                    return null;
                SelectObject(hdc, font2);
                SetTextColor(hdc, ColorRefGreen);
                DrawRow(second, 34, 62);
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
            if (hdc != IntPtr.Zero && oldFont != IntPtr.Zero)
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
    private const uint DtCenter = 0x1;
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

    private static string FormatNotice(string title, string message)
    {
        string text = Trim(message, 22);
        if (text.Length <= 11)
            return $"{title}\n{text}";

        int split = text.LastIndexOf(' ', 11);
        if (split < 1 || text.Length - split > 12)
            split = 11;
        return $"{title}\n{text[..split]}\n{text[split..].TrimStart()}";
    }

    private static string DisplayError(string message)
    {
        string clean = Sanitize(message).Replace(" ID", "", StringComparison.Ordinal);
        return clean.Any(char.IsAsciiLetter) ? "가족 정보를 확인할 수 없습니다" : clean;
    }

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
