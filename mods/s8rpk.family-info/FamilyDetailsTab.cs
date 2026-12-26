using S8.Scripting;
using static S8FamilyInfo.FamilyMemory;

namespace S8FamilyInfo;

// State-driven, in-tab family management UI rendered strictly inside the native
// OfficerDetailsTab (ModManager 1.2.65 / API 23). Never opens DialogComponent,
// GameCanvas, UiScene, ShowOfficers, or HoldCityEventsFor.
internal sealed class FamilyDetailsTab
{
    private const int MaxShowChars = 1950;
    private const int MaxButtonLabelChars = 32;
    private const int MaxBadgeDescChars = 480;
    private const int MaxBadgeCacheEntries = 256;

    private const int TitleBadgeSlot = 10;
    private const int WideBadgeStart = 1;
    private const int EffectBadgeStart = 4;
    private const int EffectBadgesPerPage = 6;
    private const int ListItemsPerPage = 3;

    private const int BadgeTexW = 256;
    private const int BadgeTexH = 64;

    private const uint AccentReady = 0x52B788;    // soft jade green
    private const uint AccentPregnant = 0xE9A949; // warm amber
    private const uint AccentBorn = 0x62A8EA;     // sky blue
    private const uint AccentOffSlot = 0x8F8578;  // muted taupe
    private const uint AccentUnknown = 0x9AA0A6;  // neutral gray
    private const uint AccentGold = 0xE0B347;     // bright selection gold
    private const uint AccentDeceased = 0x7A726D; // dimmed gray-brown
    private const uint BorderWarm = 0x9B835B;
    private const uint BorderGold = 0xC9A04C;
    private const uint BorderSlate = 0x6F6556;

    private enum ViewMode
    {
        Summary,
        Spouses,
        Children,
        SlotManage,
        SlotConfirm,
    }

    private readonly record struct BadgeCacheKey(
        byte Kind,
        ushort FaceId,
        uint AccentRgb,
        uint BorderRgb,
        int Extra,
        bool Selected,
        string Tag);

    private readonly GameWorld world;
    private readonly PortraitLoader portraits;
    private readonly Func<string> getGameDirectory;
    private readonly Action<string> log;
    private readonly Func<bool> isWritesLocked;
    private readonly Action lockWritesForCurrentSession;
    private readonly Action onExternalSwapApplied;

    private ViewMode mode = ViewMode.Summary;
    private ulong activeSessionId;
    private ushort activeProtagonistId;
    private ushort activeOfficerId;
    private bool awaitingPostClickRefresh;
    private ushort postClickOfficerId;

    private int spouseSelectedIndex;
    private bool spouseDetailMode = true;
    private int childSelectedIndex;
    private bool childDetailMode = true;

    private int selectedSlotIndex;
    private bool slotSelectionInitialized;
    private ushort selectedCandidateSpouseId;
    private SwapRequest? pendingSwap;

    private string feedback = "";
    private bool feedbackIsError;
    private bool justRefreshed;

    private readonly Dictionary<BadgeCacheKey, byte[]> badgeCache = [];
    private byte[]? arrowCardCache;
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
        arrowCardCache = null;
    }

    public void Reset() => InvalidateSession();

    private void ResetViewState()
    {
        mode = ViewMode.Summary;
        activeSessionId = 0;
        activeProtagonistId = 0;
        activeOfficerId = 0;
        awaitingPostClickRefresh = false;
        postClickOfficerId = 0;
        spouseSelectedIndex = 0;
        spouseDetailMode = true;
        childSelectedIndex = 0;
        childDetailMode = true;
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
            SafeShow("가족 현황\n세이브 진행 중에만 조회 가능", "배우자\n-", "부모 · 형제\n-", "자녀\n-", "");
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
            try { partialSpouse = $"{world.Officer(officerId).RelationCount(OfficerRelation.Spouse)}명"; }
            catch { }

            string fifth = feedback.Length > 0
                ? $"안내\n{Trim(feedback, 36)}"
                : $"조회 상태\n{Trim(e.Message, 32)}";
            SafeShow(
                $"가족 현황\n배우자 {partialSpouse} · 상세 확인 불가",
                $"배우자 ({partialSpouse})\n상세 조회 실패",
                "부모 · 형제\n확인 불가",
                "자녀\n확인 불가",
                fifth);
            SafeShowButton(0, "배우자 정보", false);
            SafeShowButton(1, "자녀 정보", false);
            SafeShowButton(2, "임신 슬롯 관리", false);
            SafeShowButton(3, "새로고침", true);
            return;
        }

        if (mode is ViewMode.SlotManage or ViewMode.SlotConfirm && !family.IsProtagonist)
        {
            mode = ViewMode.Summary;
            pendingSwap = null;
            slotSelectionInitialized = false;
            ClearFeedback();
        }

        var nameCache = new Dictionary<ushort, string>();
        ushort? currentYear = TryGetCurrentYear();

        switch (mode)
        {
            case ViewMode.Spouses:
                RenderSpouses(family, nameCache, currentYear);
                break;
            case ViewMode.Children:
                RenderChildren(family, nameCache, currentYear);
                break;
            case ViewMode.SlotManage:
                RenderSlotManage(family, nameCache, currentYear);
                break;
            case ViewMode.SlotConfirm:
                RenderSlotConfirm(family, nameCache, currentYear);
                break;
            default:
                RenderSummary(family, nameCache, currentYear);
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
                SetFeedback("대상 무장 또는 판 정보가 변경되어 초기화했습니다.", false);
                return;
            }

            switch (mode)
            {
                case ViewMode.Summary:
                    HandleSummaryClick(slot, officerId, protId);
                    break;
                case ViewMode.Spouses:
                    HandleSpousesClick(slot);
                    break;
                case ViewMode.Children:
                    HandleChildrenClick(slot);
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
            log($"무장정보 가족정보 탭 처리 오류 (mode={mode}, slot={slot}, officer={officerId}): {e.Message}");
        }
        finally
        {
            awaitingPostClickRefresh = true;
            postClickOfficerId = officerId;
        }
    }

    private void HandleSummaryClick(int slot, ushort officerId, ushort protId)
    {
        switch (slot)
        {
            case 0:
                mode = ViewMode.Spouses;
                spouseSelectedIndex = 0;
                spouseDetailMode = true;
                pendingSwap = null;
                ClearFeedback();
                break;
            case 1:
                mode = ViewMode.Children;
                childSelectedIndex = 0;
                childDetailMode = true;
                pendingSwap = null;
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
                else
                {
                    SetFeedback("임신 슬롯 관리는 현재 주인공만 사용할 수 있습니다.", true);
                }
                break;
            case 3:
                portraits.Clear();
                badgeCache.Clear();
                arrowCardCache = null;
                pendingSwap = null;
                justRefreshed = true;
                ClearFeedback();
                break;
        }
    }

    private void HandleSpousesClick(int slot)
    {
        switch (slot)
        {
            case 0:
                if (spouseDetailMode)
                    spouseSelectedIndex = Math.Max(0, spouseSelectedIndex - 1);
                else
                    spouseSelectedIndex = Math.Max(0, (spouseSelectedIndex / ListItemsPerPage - 1) * ListItemsPerPage);
                ClearFeedback();
                break;
            case 1:
                if (spouseDetailMode)
                    spouseSelectedIndex++;
                else
                    spouseSelectedIndex = (spouseSelectedIndex / ListItemsPerPage + 1) * ListItemsPerPage;
                ClearFeedback();
                break;
            case 2:
                spouseDetailMode = !spouseDetailMode;
                ClearFeedback();
                break;
            case 3:
                mode = ViewMode.Summary;
                ClearFeedback();
                break;
        }
    }

    private void HandleChildrenClick(int slot)
    {
        switch (slot)
        {
            case 0:
                if (childDetailMode)
                    childSelectedIndex = Math.Max(0, childSelectedIndex - 1);
                else
                    childSelectedIndex = Math.Max(0, (childSelectedIndex / ListItemsPerPage - 1) * ListItemsPerPage);
                ClearFeedback();
                break;
            case 1:
                if (childDetailMode)
                    childSelectedIndex++;
                else
                    childSelectedIndex = (childSelectedIndex / ListItemsPerPage + 1) * ListItemsPerPage;
                ClearFeedback();
                break;
            case 2:
                childDetailMode = !childDetailMode;
                ClearFeedback();
                break;
            case 3:
                mode = ViewMode.Summary;
                ClearFeedback();
                break;
        }
    }

    private void HandleSlotManageClick(int slot, ushort officerId, ushort protId)
    {
        if (protId != officerId || officerId == 0)
        {
            pendingSwap = null;
            mode = ViewMode.Summary;
            SetFeedback("임신 슬롯 관리는 현재 주인공만 사용할 수 있습니다.", true);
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
                    SetFeedback("이 판은 쓰기가 차단되어 있습니다.", true);
                    return;
                }
                var sNext = new FamilyMemory(world).Capture();
                if (sNext.Hero.Id != officerId || sNext.Slots is not { Length: 3 })
                {
                    SetFeedback("임신 슬롯 정보를 확인할 수 없습니다.", true);
                    return;
                }
                var offSlot = GetOffSlotSpouses(sNext);
                if (offSlot.Length == 0)
                {
                    selectedCandidateSpouseId = 0;
                    SetFeedback("슬롯 밖에 등록 가능한 배우자가 없습니다.", false);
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
                    SetFeedback("이 판은 쓰기가 차단되어 있습니다.", true);
                    return;
                }
                var sPrep = new FamilyMemory(world).Capture();
                if (sPrep.Hero.Id != officerId || sPrep.Slots is not { Length: 3 })
                {
                    SetFeedback("주인공 또는 임신 테이블 검증에 실패했습니다.", true);
                    return;
                }
                var candidates = GetOffSlotSpouses(sPrep);
                var cand = candidates.FirstOrDefault(p => p.Id == selectedCandidateSpouseId)
                    ?? (candidates.Length > 0 ? candidates[0] : null);
                if (cand is null)
                {
                    SetFeedback("등록할 슬롯 밖 배우자가 없습니다.", true);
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
                mode = ViewMode.Summary;
                break;
        }
    }

    private void HandleSlotConfirmClick(int slot, ushort officerId, ushort protId)
    {
        if (slot == 1)
        {
            pendingSwap = null;
            mode = ViewMode.SlotManage;
            SetFeedback("교체 확인을 취소했습니다.", false);
            return;
        }

        if (slot != 0)
            return;

        var request = pendingSwap;
        pendingSwap = null;
        if (isWritesLocked())
        {
            mode = ViewMode.SlotManage;
            SetFeedback("이 판은 쓰기가 차단되어 있습니다.", true);
            return;
        }
        if (protId != officerId || officerId == 0 || request is null)
        {
            mode = ViewMode.SlotManage;
            SetFeedback("교체 요청이 유효하지 않습니다. 다시 선택하십시오.", true);
            return;
        }
        if (world.SessionId != request.Session || request.HeroId != officerId)
        {
            mode = ViewMode.SlotManage;
            SetFeedback("판 또는 주인공이 변경되어 교체를 취소했습니다.", true);
            return;
        }

        var nameCache = new Dictionary<ushort, string>();
        string beforeName = "미확인";
        string afterName = ResolveName(request.NewId, nameCache);
        try
        {
            var pre = new FamilyMemory(world).Capture();
            if (pre.Slots is { Length: 3 })
                beforeName = pre.Slots[request.Index].SpouseId != 0
                    ? ResolveName(pre.Slots[request.Index].SpouseId, nameCache)
                    : "빈 슬롯";
        }
        catch { }

        try
        {
            new FamilyMemory(world).ApplySwap(request);
            onExternalSwapApplied();
            mode = ViewMode.SlotManage;
            slotSelectionInitialized = false;
            SetFeedback($"교체 완료: 슬롯 {request.Index + 1} {beforeName} → {afterName} (혼인 유지 · 가능성 0%)", false);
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
    // Rendering
    // =========================================================================

    private void RenderSummary(OfficerFamily family, Dictionary<ushort, string> nameCache, ushort? currentYear)
    {
        string spouseCountText;
        bool hasSpouseBadges = false;
        if (family.SpousesVerified)
        {
            spouseCountText = $"{family.Spouses.Length}명";
            hasSpouseBadges = family.Spouses.Length > 0;
        }
        else
        {
            int? relCount = null;
            try { relCount = world.Officer(family.Target.Id).RelationCount(OfficerRelation.Spouse); }
            catch { }
            spouseCountText = relCount.HasValue ? $"{relCount.Value}명" : "미확인";
        }

        int activeSlots = family.Slots?.Count(x => x.SpouseId != 0) ?? 0;
        string heroLine = family.IsProtagonist
            ? (family.Slots is not null ? $"임신 슬롯 {activeSlots} / 3 사용" : "임신 슬롯 확인 불가")
            : "일반 무장 · 조회 전용";
        string firstSection = $"가족 현황\n배우자 {spouseCountText} · 자녀 {family.Children.Length}명\n{heroLine}";

        string secondSection;
        if (hasSpouseBadges)
        {
            int overflow = family.Spouses.Length - EffectBadgesPerPage;
            secondSection = overflow > 0
                ? $"배우자 ({spouseCountText} · 외 {overflow})\n"
                : $"배우자 ({spouseCountText})\n";
        }
        else if (family.SpousesVerified)
        {
            secondSection = $"배우자 ({spouseCountText})\n없음";
        }
        else
        {
            secondSection = spouseCountText == "0명"
                ? "배우자 (0명)\n없음"
                : $"배우자 ({spouseCountText})\n목록 확인 불가";
        }

        string fatherText = family.Father is { } f ? Trim(ResolveName(f.Id, nameCache), 4) : "-";
        string motherText = family.Mother is { } m ? Trim(ResolveName(m.Id, nameCache), 4) : "-";
        string siblingLine;
        if (family.Siblings.Length == 0)
        {
            siblingLine = "형제자매: 없음";
        }
        else
        {
            string[] siblingNames = family.Siblings.Select(sb => ResolveName(sb.Id, nameCache)).ToArray();
            string prefix = $"형제({family.Siblings.Length}): ";
            siblingLine = prefix + FormatInlineSummary(siblingNames, Math.Max(4, 12 - prefix.Length));
        }
        string thirdSection = $"부모 · 형제\n부: {fatherText} · 모: {motherText}\n{siblingLine}";

        string[] childNames = family.Children.Select(ch => FormatShortChildName(ch, nameCache, currentYear)).ToArray();
        string childBody = childNames.Length == 0 ? "없음" : FormatNameLines(childNames, maxLineChars: 27, maxLines: 2);
        string fourthSection = $"자녀 ({family.Children.Length}명)\n{childBody}";

        bool refreshed = justRefreshed;
        justRefreshed = false;
        string fifthSection;
        if (feedback.Length > 0)
        {
            fifthSection = $"{(feedbackIsError ? "오류 안내" : "안내")}\n{Trim(feedback, 38)}";
        }
        else if (family.IsProtagonist)
        {
            string header = refreshed ? "임신 슬롯 요약 · 갱신됨" : "임신 슬롯 요약";
            if (family.Slots is { Length: 3 } slots)
            {
                var parts = new string[3];
                for (int i = 0; i < 3; i++)
                {
                    var sl = slots[i];
                    if (sl.SpouseId == 0)
                    {
                        parts[i] = $"{i + 1}:빈칸";
                        continue;
                    }
                    string spName = Trim(ResolveName(sl.SpouseId, nameCache), 4);
                    string state = sl.Flag == 1 && sl.Months is >= 1 and <= 12
                        ? $"임신{sl.Months}월"
                        : sl.State == "비임신" ? sl.Chance : sl.State;
                    parts[i] = $"{i + 1}:{spName}({state})";
                }
                fifthSection = $"{header}\n{string.Join(" · ", parts)}";
            }
            else
            {
                fifthSection = $"{header}\n확인 불가 ({Trim(family.SlotError, 24)})";
            }
        }
        else
        {
            fifthSection = $"{(refreshed ? "안내 · 갱신됨" : "안내")}\n임신 슬롯은 주인공 전용 항목입니다";
        }

        SafeShow(firstSection, secondSection, thirdSection, fourthSection, fifthSection);

        if (hasSpouseBadges)
        {
            int count = Math.Min(EffectBadgesPerPage, family.Spouses.Length);
            for (int i = 0; i < count; i++)
            {
                var sp = family.Spouses[i];
                var slot = family.Slots?.FirstOrDefault(x => x.SpouseId == sp.Id);
                uint accent = SpouseAccentColor(family, slot);
                int slotNum = slot is not null ? slot.Index + 1 : 0;
                ushort face = ResolveFaceId(sp);
                byte[] card = GetOrBuildEffectCard(face, accent, slotNum, selected: false);
                string label = Trim(ResolveName(sp.Id, nameCache), 4);
                string tooltip = BuildSpouseTooltip(family, sp, slot, nameCache, currentYear);
                SafeShowBadge(EffectBadgeStart + i, $"{label}\n{tooltip}", card);
            }
        }

        SafeShowButton(0, "배우자 정보", true);
        SafeShowButton(1, "자녀 정보", true);
        SafeShowButton(2, "임신 슬롯 관리", family.IsProtagonist);
        SafeShowButton(3, "새로고침", true);
    }

    private void RenderSpouses(OfficerFamily family, Dictionary<ushort, string> nameCache, ushort? currentYear)
    {
        if (!family.SpousesVerified)
        {
            SafeShow(
                "배우자 정보\n목록 확인 불가",
                "배우자 목록\n관계 테이블 조회 실패",
                "상세 정보\n확인 불가",
                "자녀 정보\n확인 불가",
                $"오류 안내\n{Trim(family.SpouseError, 34)}");
            SafeShowButton(0, "이전", false);
            SafeShowButton(1, "다음", false);
            SafeShowButton(2, "목록 보기", false);
            SafeShowButton(3, "가족정보로", true);
            return;
        }

        if (family.Spouses.Length == 0)
        {
            SafeShow(
                "배우자 정보\n등록된 배우자 없음",
                "배우자 목록\n없음",
                "상세 정보\n-",
                "자녀 정보\n-",
                "안내\n현재 혼인 관계에 있는 배우자가 없습니다.");
            SafeShowButton(0, "이전", false);
            SafeShowButton(1, "다음", false);
            SafeShowButton(2, "목록 보기", false);
            SafeShowButton(3, "가족정보로", true);
            return;
        }

        spouseSelectedIndex = Math.Clamp(spouseSelectedIndex, 0, family.Spouses.Length - 1);

        if (spouseDetailMode)
        {
            int page = spouseSelectedIndex / EffectBadgesPerPage;
            int pages = (family.Spouses.Length + EffectBadgesPerPage - 1) / EffectBadgesPerPage;
            var sel = family.Spouses[spouseSelectedIndex];
            var selSlot = family.Slots?.FirstOrDefault(x => x.SpouseId == sel.Id);
            string selName = ResolveName(sel.Id, nameCache);
            string selAge = FormatAge(sel.Birth, currentYear);
            string selIntimacy = FormatIntimacy(family.Target.Id, sel.Id);
            bool selLive = IsOfficerLive(sel.Id);
            var kids = ChildrenOf(family.Target, sel, family.Children);
            string[] kidNames = kids.Select(k => FormatShortChildName(k, nameCache, currentYear)).ToArray();
            string kidBody = kidNames.Length == 0 ? "없음" : FormatNameLines(kidNames, 27, 2);

            string fifth = BuildSpouseSlotLine(family, selSlot, nameCache);

            SafeShow(
                $"배우자 ({spouseSelectedIndex + 1}/{family.Spouses.Length})\n",
                $"배우자 목록 ({page + 1}/{pages}쪽)\n",
                $"기본 정보\n{Trim(selName, 6)} (ID {sel.Id})\n나이 {selAge} · 친밀 {selIntimacy}\n출생 {FormatYear(sel.Birth)} · {(selLive ? "등장" : "미등장")}",
                $"함께 둔 자녀 ({kids.Length}명)\n{kidBody}",
                fifth);

            ushort selFace = ResolveFaceId(sel);
            byte[] titleCard = GetOrBuildTitleCard(selFace, SpouseAccentColor(family, selSlot));
            string titleTooltip = BuildSpouseTooltip(family, sel, selSlot, nameCache, currentYear);
            SafeShowBadge(TitleBadgeSlot, $"{Trim(selName, 4)}\n{titleTooltip}", titleCard);

            int start = page * EffectBadgesPerPage;
            int end = Math.Min(family.Spouses.Length, start + EffectBadgesPerPage);
            for (int idx = start; idx < end; idx++)
            {
                var sp = family.Spouses[idx];
                var slot = family.Slots?.FirstOrDefault(x => x.SpouseId == sp.Id);
                byte[] card = GetOrBuildEffectCard(
                    ResolveFaceId(sp),
                    SpouseAccentColor(family, slot),
                    slot is not null ? slot.Index + 1 : 0,
                    selected: idx == spouseSelectedIndex);
                string label = Trim(ResolveName(sp.Id, nameCache), 4);
                string tip = BuildSpouseTooltip(family, sp, slot, nameCache, currentYear);
                SafeShowBadge(EffectBadgeStart + (idx - start), $"{label}\n{tip}", card);
            }

            SafeShowButton(0, "이전", spouseSelectedIndex > 0);
            SafeShowButton(1, "다음", spouseSelectedIndex + 1 < family.Spouses.Length);
            SafeShowButton(2, "목록 보기", true);
            SafeShowButton(3, "가족정보로", true);
            return;
        }

        // List mode (3 spouses per page, wide portrait cards in badges 1..3)
        int listPage = spouseSelectedIndex / ListItemsPerPage;
        int listPages = (family.Spouses.Length + ListItemsPerPage - 1) / ListItemsPerPage;
        int lStart = listPage * ListItemsPerPage;
        int lEnd = Math.Min(family.Spouses.Length, lStart + ListItemsPerPage);

        int inSlotCount = family.Slots is null ? 0 : family.Spouses.Count(sp => family.Slots.Any(sl => sl.SpouseId == sp.Id));
        int offSlotCount = family.Slots is null ? 0 : family.Spouses.Length - inSlotCount;
        string summaryLine = family.IsProtagonist && family.Slots is not null
            ? $"슬롯 내 {inSlotCount}명 · 슬롯 밖 {offSlotCount}명"
            : "전체 혼인 배우자 목록";

        var listLines = new List<string>(6);
        var childLines = new List<string>(3);
        for (int i = lStart; i < lEnd; i++)
        {
            var sp = family.Spouses[i];
            var slot = family.Slots?.FirstOrDefault(x => x.SpouseId == sp.Id);
            string spName = Trim(ResolveName(sp.Id, nameCache), 4);
            string age = FormatAge(sp.Birth, currentYear);
            string intimacy = FormatIntimacy(family.Target.Id, sp.Id);
            var kids = ChildrenOf(family.Target, sp, family.Children);
            string slotShort = SpouseSlotShort(family, slot);

            listLines.Add($"{i + 1}.{spName}(ID{sp.Id}) {age} 친{intimacy}");
            listLines.Add($"  {slotShort} · 자녀 {kids.Length}명");

            string kidsSummary = kids.Length == 0
                ? "없음"
                : FormatInlineSummary(kids.Select(k => FormatShortChildName(k, nameCache, currentYear)).ToArray(), 10);
            childLines.Add($"{spName}: {kidsSummary}");
        }

        SafeShow(
            $"배우자 일람 ({listPage + 1}/{listPages}쪽)\n전체 {family.Spouses.Length}명\n{summaryLine}",
            $"현재 쪽 배우자\n{string.Join("\n", listLines)}",
            $"현재 쪽 자녀\n{string.Join("\n", childLines)}",
            "현재 쪽 초상화 (커서로 상세)\n",
            $"안내\n전체 {family.Spouses.Length}명 중 {lStart + 1}~{lEnd}번 표시 · '상세 보기'로 개별 상세 확인");

        for (int i = lStart; i < lEnd; i++)
        {
            var sp = family.Spouses[i];
            var slot = family.Slots?.FirstOrDefault(x => x.SpouseId == sp.Id);
            uint accent = SpouseAccentColor(family, slot);
            int barPct = slot is not null && slot.Flag == 0 ? 100 - slot.Cooldown : (slot is not null ? 100 : 0);
            string tag = slot is not null ? $"S{slot.Index + 1} ID{sp.Id}" : $"ID {sp.Id}";
            byte[] card = GetOrBuildWideSlotCard(
                ResolveFaceId(sp),
                i == spouseSelectedIndex ? AccentGold : BorderWarm,
                accent,
                barPct,
                tag,
                selected: i == spouseSelectedIndex);
            string tip = BuildSpouseTooltip(family, sp, slot, nameCache, currentYear);
            SafeShowBadge(WideBadgeStart + (i - lStart), $"{ResolveName(sp.Id, nameCache)} (ID {sp.Id})\n{tip}", card);
        }

        SafeShowButton(0, "이전", listPage > 0);
        SafeShowButton(1, "다음", listPage + 1 < listPages);
        SafeShowButton(2, "상세 보기", true);
        SafeShowButton(3, "가족정보로", true);
    }

    private void RenderChildren(OfficerFamily family, Dictionary<ushort, string> nameCache, ushort? currentYear)
    {
        if (family.Children.Length == 0)
        {
            SafeShow(
                "자녀 정보\n등록된 자녀 없음",
                "자녀 목록\n없음",
                "기본 · 연도\n-",
                "부모 정보\n-",
                "안내\n조회 대상 무장의 자녀 기록이 없습니다.");
            SafeShowButton(0, "이전", false);
            SafeShowButton(1, "다음", false);
            SafeShowButton(2, "목록 보기", false);
            SafeShowButton(3, "가족정보로", true);
            return;
        }

        childSelectedIndex = Math.Clamp(childSelectedIndex, 0, family.Children.Length - 1);
        string targetName = ResolveName(family.Target.Id, nameCache);

        if (childDetailMode)
        {
            int page = childSelectedIndex / EffectBadgesPerPage;
            int pages = (family.Children.Length + EffectBadgesPerPage - 1) / EffectBadgesPerPage;
            var ch = family.Children[childSelectedIndex];
            string chName = ResolveName(ch.Id, nameCache);
            bool hasLiveName = !chName.StartsWith("ID ", StringComparison.Ordinal);
            string displayLabel = hasLiveName ? Trim(chName, 4) : $"ID{ch.Id}";
            string age = FormatAge(ch.Birth, currentYear);
            var (statusText, _, statusColor) = DescribeChildStatus(ch, hasLiveName, currentYear);
            string fatherText = ResolveParentText(family, ch.Father, nameCache);
            string motherText = ResolveParentText(family, ch.Mother, nameCache);

            SafeShow(
                $"자녀 ({childSelectedIndex + 1}/{family.Children.Length})\n",
                $"자녀 목록 ({page + 1}/{pages}쪽)\n",
                $"기본 · 연도\n{Trim(chName, 8)} (ID {ch.Id})\n출생 {FormatYear(ch.Birth)} · {age}\n등장 {FormatYear(ch.Appearance)} · 사망 {FormatYear(ch.Death)}",
                $"부모 정보\n부: {fatherText} · 모: {motherText}\n조회 대상: {targetName}",
                $"등장 여부\n{statusText}");

            byte[] titleCard = GetOrBuildTitleCard(ResolveFaceId(ch), statusColor);
            string titleTip = BuildChildTooltip(family, ch, nameCache, currentYear);
            SafeShowBadge(TitleBadgeSlot, $"{displayLabel}\n{titleTip}", titleCard);

            int start = page * EffectBadgesPerPage;
            int end = Math.Min(family.Children.Length, start + EffectBadgesPerPage);
            for (int idx = start; idx < end; idx++)
            {
                var item = family.Children[idx];
                string iName = ResolveName(item.Id, nameCache);
                bool iLive = !iName.StartsWith("ID ", StringComparison.Ordinal);
                var (_, _, iColor) = DescribeChildStatus(item, iLive, currentYear);
                byte[] card = GetOrBuildEffectCard(
                    ResolveFaceId(item),
                    iColor,
                    slotNum: 0,
                    selected: idx == childSelectedIndex);
                string iLabel = iLive ? Trim(iName, 4) : $"ID{item.Id}";
                string tip = BuildChildTooltip(family, item, nameCache, currentYear);
                SafeShowBadge(EffectBadgeStart + (idx - start), $"{iLabel}\n{tip}", card);
            }

            SafeShowButton(0, "이전", childSelectedIndex > 0);
            SafeShowButton(1, "다음", childSelectedIndex + 1 < family.Children.Length);
            SafeShowButton(2, "목록 보기", true);
            SafeShowButton(3, "가족정보로", true);
            return;
        }

        // List mode (3 children per page, wide portrait cards in badges 1..3)
        int listPage = childSelectedIndex / ListItemsPerPage;
        int listPages = (family.Children.Length + ListItemsPerPage - 1) / ListItemsPerPage;
        int lStart = listPage * ListItemsPerPage;
        int lEnd = Math.Min(family.Children.Length, lStart + ListItemsPerPage);

        int liveCount = 0, unbornCount = 0, deadCount = 0;
        foreach (var c in family.Children)
        {
            if (currentYear.HasValue && c.Appearance > currentYear.Value) unbornCount++;
            else if (currentYear.HasValue && c.Death > 0 && c.Death < currentYear.Value) deadCount++;
            else liveCount++;
        }

        var listLines = new List<string>(6);
        var parentLines = new List<string>(3);
        for (int i = lStart; i < lEnd; i++)
        {
            var ch = family.Children[i];
            string chName = ResolveName(ch.Id, nameCache);
            bool hasLiveName = !chName.StartsWith("ID ", StringComparison.Ordinal);
            string shortName = hasLiveName ? Trim(chName, 4) : $"ID{ch.Id}";
            var (_, shortStatus, _) = DescribeChildStatus(ch, hasLiveName, currentYear);
            string age = FormatAge(ch.Birth, currentYear);

            listLines.Add($"{i + 1}.{shortName}(ID{ch.Id}) {shortStatus}");
            listLines.Add($"  생{ch.Birth}/등{ch.Appearance}/몰{ch.Death} {age}");

            string fShort = Trim(ResolveParentNameOnly(family, ch.Father, nameCache), 4);
            string mShort = Trim(ResolveParentNameOnly(family, ch.Mother, nameCache), 4);
            parentLines.Add($"{shortName}: 부{fShort} · 모{mShort}");
        }

        SafeShow(
            $"자녀 일람 ({listPage + 1}/{listPages}쪽)\n전체 {family.Children.Length}명\n등장{liveCount} · 미등장{unbornCount} · 사망{deadCount}",
            $"현재 쪽 자녀\n{string.Join("\n", listLines)}",
            $"현재 쪽 부모\n{string.Join("\n", parentLines)}",
            "현재 쪽 초상화 (커서로 상세)\n",
            $"안내\n전체 {family.Children.Length}명 중 {lStart + 1}~{lEnd}번 표시 · '상세 보기'로 개별 상세 확인");

        for (int i = lStart; i < lEnd; i++)
        {
            var ch = family.Children[i];
            string chName = ResolveName(ch.Id, nameCache);
            bool hasLiveName = !chName.StartsWith("ID ", StringComparison.Ordinal);
            var (_, shortStatus, color) = DescribeChildStatus(ch, hasLiveName, currentYear);
            string tag = $"ID {ch.Id}";
            byte[] card = GetOrBuildWideSlotCard(
                ResolveFaceId(ch),
                i == childSelectedIndex ? AccentGold : BorderWarm,
                color,
                barPercent: 100,
                tag,
                selected: i == childSelectedIndex);
            string tip = BuildChildTooltip(family, ch, nameCache, currentYear);
            SafeShowBadge(WideBadgeStart + (i - lStart), $"{chName} (ID {ch.Id} · {shortStatus})\n{tip}", card);
        }

        SafeShowButton(0, "이전", listPage > 0);
        SafeShowButton(1, "다음", listPage + 1 < listPages);
        SafeShowButton(2, "상세 보기", true);
        SafeShowButton(3, "가족정보로", true);
    }

    private void RenderSlotManage(OfficerFamily family, Dictionary<ushort, string> nameCache, ushort? currentYear)
    {
        Snapshot? snap = null;
        string captureErr = "";
        try
        {
            snap = new FamilyMemory(world).Capture();
            if (snap.Hero.Id != family.Target.Id)
            {
                captureErr = "현재 주인공과 조회 대상이 다릅니다.";
                snap = null;
            }
            else if (snap.Slots is not { Length: 3 })
            {
                captureErr = string.IsNullOrEmpty(snap.SlotError) ? "임신 테이블 확인 불가" : snap.SlotError;
                snap = null;
            }
        }
        catch (Exception e)
        {
            captureErr = e.Message;
        }

        if (snap is null)
        {
            SafeShow(
                "임신 슬롯 관리\n테이블 확인 불가",
                "기본 임신 슬롯 (1~3)\n확인 불가",
                "슬롯 밖 배우자\n-",
                "슬롯 초상화\n-",
                $"오류 안내\n{Trim(captureErr, 34)}");
            SafeShowButton(0, "슬롯 변경", false);
            SafeShowButton(1, "배우자 변경", false);
            SafeShowButton(2, "교체 선택", false);
            SafeShowButton(3, "가족정보로", true);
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
        string slotSpouseName = targetSlot.SpouseId != 0 ? ResolveName(targetSlot.SpouseId, nameCache) : "빈 슬롯";
        string candName = candidate is not null ? ResolveName(candidate.Id, nameCache) : "없음";

        string firstSection =
            $"교체 선택 현황\n대상: 슬롯 {selectedSlotIndex + 1} — {Trim(slotSpouseName, 5)}\n" +
            $"등록: {Trim(candName, 5)} · {(canSwap ? "가능" : "불가")}";

        var slotLines = new List<string>(6);
        for (int i = 0; i < 3; i++)
        {
            var sl = slots[i];
            string marker = i == selectedSlotIndex ? "▶" : " ";
            string spName = sl.SpouseId != 0 ? Trim(ResolveName(sl.SpouseId, nameCache), 4) : "빈 슬롯";
            string swappableText = sl.Swappable ? "가능" : "불가";
            string progressText = sl.Flag == 1 && sl.Months is >= 1 and <= 12
                ? $"임신{sl.Months}개월"
                : sl.Flag == 0 ? $"{sl.State} {sl.Chance}" : sl.State;
            string childShort = sl.ChildId != 0 ? Trim(ResolveName(sl.ChildId, nameCache), 3) : "-";
            slotLines.Add($"{marker}[{i + 1}] {spName} ({swappableText})");
            slotLines.Add($"  {progressText} · 자:{childShort}");
        }
        string secondSection = $"기본 임신 슬롯 (1~3)\n{string.Join("\n", slotLines)}";

        string thirdSection;
        if (candidate is not null)
        {
            string age = FormatAge(candidate.Birth, currentYear);
            string intimacy = FormatIntimacy(snap.Hero.Id, candidate.Id);
            int kidCount = ChildrenOf(snap, candidate).Length;
            thirdSection =
                $"슬롯 밖 배우자 ({candIdx + 1}/{offSlot.Length})\n" +
                $"{Trim(candName, 8)} (ID {candidate.Id})\n" +
                $"나이 {age} · 친밀 {intimacy} · 자녀 {kidCount}명";
        }
        else
        {
            thirdSection = "슬롯 밖 배우자 (0/0)\n등록 가능한 배우자 없음\n모든 배우자가 슬롯에 있음";
        }

        string fifthHeading;
        string fifthBody;
        if (feedback.Length > 0)
        {
            fifthHeading = feedbackIsError ? "오류 안내" : "실행 결과";
            fifthBody = Trim(feedback, 40);
        }
        else if (locked)
        {
            fifthHeading = "쓰기 차단됨";
            fifthBody = "이전 원복 확인 실패로 안전 잠금됨 (저장하지 마십시오)";
        }
        else if (!canSwap)
        {
            fifthHeading = "교체 불가 안내";
            fifthBody = Trim(blockReason, 38);
        }
        else
        {
            fifthHeading = "교체 미리보기";
            fifthBody = $"슬롯 {selectedSlotIndex + 1}: {Trim(slotSpouseName, 5)} → {Trim(candName, 5)} (혼인 유지 · 가능성 0%)";
        }

        SafeShow(
            firstSection,
            secondSection,
            thirdSection,
            "슬롯 1 · 2 · 3 초상화 (커서로 상세)\n",
            $"{fifthHeading}\n{fifthBody}");

        for (int i = 0; i < 3; i++)
        {
            var sl = slots[i];
            bool isSelected = i == selectedSlotIndex;
            string spName = sl.SpouseId != 0 ? ResolveName(sl.SpouseId, nameCache) : "빈 슬롯";
            ushort face = 0;
            if (sl.SpouseId != 0)
            {
                var p = snap.Spouses.FirstOrDefault(x => x.Id == sl.SpouseId);
                face = p is not null ? ResolveFaceId(p) : ResolveFaceIdById(sl.SpouseId);
            }
            uint accent = SlotAccentColor(sl);
            int barPct = sl.Flag == 0 ? 100 - sl.Cooldown : (sl.SpouseId != 0 ? 100 : 0);
            string tag = sl.Swappable ? $"#{i + 1} OK" : $"#{i + 1} --";
            byte[] card = GetOrBuildWideSlotCard(
                face,
                isSelected ? AccentGold : BorderSlate,
                accent,
                barPct,
                tag,
                selected: isSelected);
            string tip = BuildSlotCardTooltip(sl, spName, isSelected, nameCache);
            SafeShowBadge(WideBadgeStart + i, $"슬롯 {i + 1} {(isSelected ? "[선택] " : "")}{spName}\n{tip}", card);
        }

        SafeShowButton(0, "슬롯 변경", !locked);
        SafeShowButton(1, "배우자 변경", !locked && offSlot.Length > 1);
        SafeShowButton(2, "교체 선택", canSwap);
        SafeShowButton(3, "가족정보로", true);
    }

    private void RenderSlotConfirm(OfficerFamily family, Dictionary<ushort, string> nameCache, ushort? currentYear)
    {
        var req = pendingSwap;
        if (req is null || isWritesLocked())
        {
            pendingSwap = null;
            mode = ViewMode.SlotManage;
            SetFeedback(isWritesLocked() ? "이 판은 쓰기가 차단되어 있습니다." : "교체 대상을 다시 선택하십시오.", true);
            RenderSlotManage(family, nameCache, currentYear);
            return;
        }

        Snapshot? snap = null;
        Person? after = null;
        try
        {
            snap = new FamilyMemory(world).Capture();
            if (snap.Session != req.Session || snap.Hero.Id != family.Target.Id || snap.Hero.Id != req.HeroId ||
                snap.Slots is not { Length: 3 })
                throw new InvalidOperationException("판 또는 주인공 변경");

            after = snap.Spouses.SingleOrDefault(p => p.Id == req.NewId && p.Address == req.NewAddress);
            if (after is null)
                throw new InvalidOperationException("배우자 관계 변경");

            var fresh = PrepareSwap(snap, req.Index, after);
            if (!fresh.ExpectedTable.AsSpan().SequenceEqual(req.ExpectedTable))
                throw new InvalidOperationException("슬롯 내용 변경");
        }
        catch (Exception e)
        {
            pendingSwap = null;
            mode = ViewMode.SlotManage;
            SetFeedback($"대상 또는 슬롯 상태 변경으로 취소됨: {e.Message}", true);
            RenderSlotManage(family, nameCache, currentYear);
            return;
        }

        var slot = snap!.Slots![req.Index];
        string beforeName = slot.SpouseId != 0 ? ResolveName(slot.SpouseId, nameCache) : "빈 슬롯";
        string afterName = ResolveName(after!.Id, nameCache);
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
            $"교체 전: 슬롯 {req.Index + 1}\n",
            "교체 확인 및 주의사항\n" +
            $"대상: 슬롯 {req.Index + 1}\n" +
            $"변경: {Trim(beforeName, 4)} → {Trim(afterName, 4)}\n" +
            "· 기존 혼인 관계 유지\n" +
            "· 기존 자녀 정보 유지\n" +
            "· 새 임신 가능성 0% 초기화\n" +
            "· 최종 확인 시에만 반영",
            $"교체 후 등록 배우자\n{Trim(afterName, 8)} (ID {after.Id})\n나이 {afterAge} · 친밀 {afterIntimacy}\n슬롯 밖 → 슬롯 {req.Index + 1}",
            $"슬롯 {req.Index + 1} 교체 미리보기 (커서로 상세)\n",
            $"최종 확인\n슬롯 {req.Index + 1}: {beforeName} → {afterName} 교체를 실행하시겠습니까?");

        string beforeTip = BuildSlotCardTooltip(slot, beforeName, isSelected: false, nameCache);
        SafeShowBadge(TitleBadgeSlot, $"{Trim(beforeName, 4)}\n{beforeTip}",
            GetOrBuildTitleCard(beforeFace, SlotAccentColor(slot)));

        int beforePct = slot.Flag == 0 ? 100 - slot.Cooldown : 0;
        SafeShowBadge(WideBadgeStart + 0,
            $"교체 전 슬롯 {req.Index + 1}: {beforeName}\n{beforeTip}",
            GetOrBuildWideSlotCard(beforeFace, BorderWarm, SlotAccentColor(slot), beforePct, $"OLD #{req.Index + 1}", false));

        SafeShowBadge(WideBadgeStart + 1,
            $"교체 방향\n슬롯 {req.Index + 1}: {beforeName} → {afterName}\n기존 혼인·자녀 유지\n새 슬롯 가능성 0% 초기화",
            GetArrowCard());

        SafeShowBadge(WideBadgeStart + 2,
            $"교체 후 슬롯 {req.Index + 1}: {afterName}\n{afterName} (ID {after.Id}) · 나이 {afterAge}\n친밀 {afterIntimacy}\n새 슬롯 가능성 0%로 초기화",
            GetOrBuildWideSlotCard(afterFace, AccentGold, AccentReady, 0, "NEW 0%", true));

        // Only show Confirm (0) and Cancel (1); slots 2 and 3 remain hidden.
        SafeShowButton(0, "최종 교체 확인", true);
        SafeShowButton(1, "교체 취소", true);
    }

    // =========================================================================
    // Validation & Formatting Helpers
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
            reason = "쓰기 차단됨";
            return false;
        }
        if (candidate is null)
        {
            reason = "슬롯 밖 배우자 없음";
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

    private string ResolveName(ushort id, Dictionary<ushort, string> cache)
    {
        if (id == 0)
            return "-";
        if (cache.TryGetValue(id, out var cached))
            return cached;
        string name = $"ID {id}";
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

    private bool IsOfficerLive(ushort id)
    {
        if (id == 0)
            return false;
        try { return world.TryGetOfficer(id)?.GetComponent<OfficerComponent>() is { IsBound: true }; }
        catch { return false; }
    }

    private string FormatIntimacy(ushort targetId, ushort otherId)
    {
        if (targetId == 0 || otherId == 0)
            return "-";
        try { return $"{world.Officer(targetId).Intimacy(world.Officer(otherId))}"; }
        catch { return "미확인"; }
    }

    private static string FormatAge(ushort birth, ushort? currentYear)
    {
        if (currentYear.HasValue && birth > 0 && currentYear.Value >= birth)
            return $"{currentYear.Value - birth}세";
        return "미확인";
    }

    private static string FormatYear(ushort year) => year > 0 ? $"{year}년" : "미확인";

    private string FormatShortChildName(Person ch, Dictionary<ushort, string> cache, ushort? currentYear)
    {
        string resolved = ResolveName(ch.Id, cache);
        if (resolved.StartsWith("ID ", StringComparison.Ordinal) &&
            currentYear.HasValue && ch.Appearance > currentYear.Value)
            return $"ID{ch.Id}({ch.Appearance}년)";
        return resolved;
    }

    private string ResolveParentText(OfficerFamily family, ulong addr, Dictionary<ushort, string> cache)
    {
        if (addr == 0)
            return "미확인";
        if (family.RelatedParents.TryGetValue(addr, out var p))
            return $"{Trim(ResolveName(p.Id, cache), 4)}(ID{p.Id})";
        return "미확인";
    }

    private string ResolveParentNameOnly(OfficerFamily family, ulong addr, Dictionary<ushort, string> cache)
    {
        if (addr == 0)
            return "미확인";
        if (family.RelatedParents.TryGetValue(addr, out var p))
            return ResolveName(p.Id, cache);
        return "미확인";
    }

    private static (string FullStatus, string ShortStatus, uint Color) DescribeChildStatus(
        Person ch, bool hasLiveName, ushort? currentYear)
    {
        if (currentYear.HasValue && ch.Appearance > currentYear.Value)
            return ($"미등장 ({ch.Appearance}년 등장 예정 · 현재 {currentYear.Value}년)", "미등장", AccentPregnant);
        if (currentYear.HasValue && ch.Death > 0 && ch.Death < currentYear.Value)
            return ($"사망 ({ch.Death}년)", "사망", AccentDeceased);
        if (!hasLiveName)
            return ("이름 미확인 (ID·연도 기준 표시)", "미확인", AccentUnknown);
        return ($"등장 중 ({FormatAge(ch.Birth, currentYear)})", "등장", AccentReady);
    }

    private static uint SpouseAccentColor(OfficerFamily family, Slot? slot)
    {
        if (!family.IsProtagonist)
            return AccentOffSlot;
        if (family.Slots is null)
            return AccentUnknown;
        if (slot is null)
            return AccentOffSlot;
        return SlotAccentColor(slot);
    }

    private static uint SlotAccentColor(Slot slot) => slot.State switch
    {
        "임신 중" => AccentPregnant,
        "출산 완료" => AccentBorn,
        "비임신" => AccentReady,
        _ => AccentUnknown,
    };

    private static string SpouseSlotShort(OfficerFamily family, Slot? slot)
    {
        if (!family.IsProtagonist)
            return "조회 전용";
        if (family.Slots is null)
            return "슬롯 미확인";
        if (slot is null)
            return "슬롯 밖";
        return slot.Flag == 1 && slot.Months is >= 1 and <= 12
            ? $"S{slot.Index + 1} 임신{slot.Months}월"
            : slot.Flag == 0 ? $"S{slot.Index + 1} {slot.Chance}" : $"S{slot.Index + 1} {slot.State}";
    }

    private string BuildSpouseSlotLine(OfficerFamily family, Slot? slot, Dictionary<ushort, string> cache)
    {
        if (!family.IsProtagonist)
            return "임신 슬롯 상태\n주인공 전용 항목입니다 (일반 무장 미표시)";
        if (family.Slots is null)
            return $"임신 슬롯 상태\n임신 테이블 확인 불가 ({Trim(family.SlotError, 22)})";
        if (slot is null)
            return "임신 슬롯 상태\n슬롯 미등록 (슬롯 밖 · 임신 슬롯 관리에서 등록 가능)";
        string months = slot.Flag == 1 && slot.Months is >= 1 and <= 12 ? $" · 잔여 {slot.Months}개월" : "";
        string child = slot.ChildId != 0 ? $" · 자녀 {ResolveName(slot.ChildId, cache)}" : "";
        return $"임신 슬롯 상태\n슬롯 {slot.Index + 1} · {slot.State} · 가능성 {slot.Chance}{months}{child}";
    }

    private string BuildSpouseTooltip(OfficerFamily family, Person sp, Slot? slot,
        Dictionary<ushort, string> cache, ushort? currentYear)
    {
        string fullName = ResolveName(sp.Id, cache);
        string age = FormatAge(sp.Birth, currentYear);
        string intimacy = FormatIntimacy(family.Target.Id, sp.Id);
        var kids = ChildrenOf(family.Target, sp, family.Children);
        string kidPreview = kids.Length == 0
            ? ""
            : " (" + FormatInlineSummary(kids.Select(k => FormatShortChildName(k, cache, currentYear)).ToArray(), 14) + ")";
        string slotText;
        if (!family.IsProtagonist)
            slotText = "조회 전용";
        else if (family.Slots is null)
            slotText = "슬롯 미확인";
        else if (slot is null)
            slotText = "슬롯 미등록";
        else
        {
            string m = slot.Flag == 1 && slot.Months is >= 1 and <= 12 ? $" · 잔여 {slot.Months}월" : "";
            slotText = $"슬롯 {slot.Index + 1} · {slot.State} ({slot.Chance}){m}";
        }
        return $"{fullName} (ID {sp.Id}) · {age}\n친밀 {intimacy} · {slotText}\n자녀 {kids.Length}명{kidPreview}";
    }

    private string BuildChildTooltip(OfficerFamily family, Person ch,
        Dictionary<ushort, string> cache, ushort? currentYear)
    {
        string name = ResolveName(ch.Id, cache);
        bool hasLiveName = !name.StartsWith("ID ", StringComparison.Ordinal);
        var (_, shortStatus, _) = DescribeChildStatus(ch, hasLiveName, currentYear);
        string age = FormatAge(ch.Birth, currentYear);
        string f = ResolveParentNameOnly(family, ch.Father, cache);
        string m = ResolveParentNameOnly(family, ch.Mother, cache);
        return $"{name} (ID {ch.Id}) · {shortStatus}\n생{ch.Birth} / 등{ch.Appearance} / 몰{ch.Death} ({age})\n부: {f} · 모: {m}";
    }

    private string BuildSlotCardTooltip(Slot slot, string spName, bool isSelected, Dictionary<ushort, string> cache)
    {
        string sel = isSelected ? " [선택됨]" : "";
        string months = slot.Flag == 1 && slot.Months is >= 1 and <= 12 ? $" · 잔여 {slot.Months}개월" : "";
        string child = slot.ChildId != 0 ? $"자녀: {ResolveName(slot.ChildId, cache)}" : "자녀: 없음";
        string swap = slot.Swappable ? "교체 가능" : "교체 불가";
        return $"슬롯 {slot.Index + 1}{sel}: {spName}\n상태: {slot.State} · 가능성 {slot.Chance}{months}\n{child} · {swap}";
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
            // Always use default width (180) so width stays consistent across view transitions.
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
    // Badge Bitmap Composition (256x64 BGRA8888 GT1G0600)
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

    private byte[] GetOrBuildEffectCard(ushort faceId, uint accentRgb, int slotNum, bool selected)
    {
        uint borderRgb = selected ? AccentGold : BorderWarm;
        var key = new BadgeCacheKey(1, faceId, accentRgb, borderRgb, slotNum, selected, "");
        if (badgeCache.TryGetValue(key, out var cached))
            return cached;

        byte[] portrait128 = GetPortraitPixels128(faceId);
        byte[] built = BuildEffectCard(portrait128, accentRgb, borderRgb, slotNum, selected);
        EnsureBadgeCacheCapacity();
        badgeCache[key] = built;
        return built;
    }

    private byte[] GetOrBuildTitleCard(ushort faceId, uint borderRgb)
    {
        var key = new BadgeCacheKey(2, faceId, 0, borderRgb, 0, false, "");
        if (badgeCache.TryGetValue(key, out var cached))
            return cached;

        byte[] portrait128 = GetPortraitPixels128(faceId);
        byte[] built = BuildTitleCard(portrait128, borderRgb);
        EnsureBadgeCacheCapacity();
        badgeCache[key] = built;
        return built;
    }

    private byte[] GetOrBuildWideSlotCard(ushort faceId, uint borderRgb, uint barRgb, int barPercent, string asciiTag, bool selected)
    {
        int clampedPct = Math.Clamp(barPercent, 0, 100);
        var key = new BadgeCacheKey(3, faceId, barRgb, borderRgb, clampedPct, selected, asciiTag);
        if (badgeCache.TryGetValue(key, out var cached))
            return cached;

        byte[] portrait128 = GetPortraitPixels128(faceId);
        byte[] built = BuildWideSlotCard(portrait128, borderRgb, barRgb, clampedPct, asciiTag, selected);
        EnsureBadgeCacheCapacity();
        badgeCache[key] = built;
        return built;
    }

    private byte[] GetArrowCard()
    {
        if (arrowCardCache is not null)
            return arrowCardCache;

        arrowCardCache = UiArt.CreateG1T(BadgeTexW, BadgeTexH, px =>
        {
            byte br = R(BorderGold), bg = G(BorderGold), bb = B(BorderGold);
            for (int y = 0; y < BadgeTexH; y++)
            {
                float t = y / (float)(BadgeTexH - 1);
                byte r = (byte)Math.Round(0x2D + (0x1B - 0x2D) * t);
                byte g = (byte)Math.Round(0x24 + (0x16 - 0x24) * t);
                byte b = (byte)Math.Round(0x1D + (0x11 - 0x1D) * t);
                for (int x = 0; x < BadgeTexW; x++)
                {
                    bool border = x < 2 || x >= BadgeTexW - 2 || y < 2 || y >= BadgeTexH - 2;
                    if (border)
                        UiArt.SetPixel(px, BadgeTexW, x, y, br, bg, bb, 255);
                    else
                        UiArt.SetPixel(px, BadgeTexW, x, y, r, g, b, 245);
                }
            }

            // Golden right arrow centered inside 256x64.
            FillRect(px, BadgeTexW, 68, 25, 86, 14, 0xE2, 0xBA, 0x5A, 255);
            for (int dy = -20; dy <= 20; dy++)
            {
                int width = 34 - Math.Abs(dy) * 34 / 21;
                if (width > 0)
                    FillRect(px, BadgeTexW, 152, 32 + dy, width, 1, 0xF0, 0xC9, 0x67, 255);
            }
        });
        return arrowCardCache;
    }

    // Slot 4..9 (174x32 on screen): warm parchment body so dark palette=1 label text is crisp.
    private static byte[] BuildEffectCard(byte[] portrait128, uint accentRgb, uint borderRgb, int slotNum, bool selected)
    {
        return UiArt.CreateG1T(BadgeTexW, BadgeTexH, px =>
        {
            byte ar = R(accentRgb), ag = G(accentRgb), ab = B(accentRgb);
            byte br = R(borderRgb), bg = G(borderRgb), bb = B(borderRgb);
            int bt = selected ? 3 : 2;

            for (int y = 0; y < BadgeTexH; y++)
            {
                float t = y / (float)(BadgeTexH - 1);
                byte pr = (byte)Math.Round(0xEF + (0xE2 - 0xEF) * t);
                byte pg = (byte)Math.Round(0xE6 + (0xD5 - 0xE6) * t);
                byte pb = (byte)Math.Round(0xD2 + (0xBA - 0xD2) * t);

                for (int x = 0; x < BadgeTexW; x++)
                {
                    bool outer = x < bt || x >= BadgeTexW - bt || y < bt || y >= BadgeTexH - bt;
                    if (outer)
                        UiArt.SetPixel(px, BadgeTexW, x, y, br, bg, bb, 255);
                    else if (x >= 248)
                        UiArt.SetPixel(px, BadgeTexW, x, y, ar, ag, ab, 255);
                    else
                        UiArt.SetPixel(px, BadgeTexW, x, y, pr, pg, pb, 250);
                }
            }

            // Left square portrait (40x56 inside 256x64 ~= 27.2x28.0 on 174x32).
            FillRect(px, BadgeTexW, 3, 3, 43, 58, 0x8F, 0x73, 0x45, 255);
            BlitPortrait128(px, BadgeTexW, portrait128, 5, 5, 39, 54);

            // Right compact slot numeral pill (1/2/3).
            if (slotNum is >= 1 and <= 3)
            {
                FillRect(px, BadgeTexW, 222, 13, 22, 38, 0x4C, 0x3A, 0x26, 255);
                StrokeRect(px, BadgeTexW, 222, 13, 22, 38, 0xC9, 0xA0, 0x4C);
                DrawGlyph(px, BadgeTexW, (char)('0' + slotNum), 228, 22, 2, 3, 0xF7, 0xE8, 0xC0);
            }
        });
    }

    // Slot 10 (216x50 on screen): dark stately banner so white palette=0 label text is crisp.
    private static byte[] BuildTitleCard(byte[] portrait128, uint borderRgb)
    {
        return UiArt.CreateG1T(BadgeTexW, BadgeTexH, px =>
        {
            byte br = R(borderRgb), bg = G(borderRgb), bb = B(borderRgb);
            for (int y = 0; y < BadgeTexH; y++)
            {
                float t = y / (float)(BadgeTexH - 1);
                byte r = (byte)Math.Round(0x33 + (0x22 - 0x33) * t);
                byte g = (byte)Math.Round(0x28 + (0x1B - 0x28) * t);
                byte b = (byte)Math.Round(0x20 + (0x15 - 0x20) * t);
                for (int x = 0; x < BadgeTexW; x++)
                {
                    bool outer = x < 2 || x >= BadgeTexW - 2 || y < 2 || y >= BadgeTexH - 2;
                    if (outer)
                        UiArt.SetPixel(px, BadgeTexW, x, y, br, bg, bb, 255);
                    else
                        UiArt.SetPixel(px, BadgeTexW, x, y, r, g, b, 252);
                }
            }

            // Left square portrait (54x58 inside 256x64 ~= 45.6x45.3 on 216x50).
            FillRect(px, BadgeTexW, 3, 3, 56, 58, 0xB8, 0x93, 0x4E, 255);
            BlitPortrait128(px, BadgeTexW, portrait128, 5, 5, 52, 54);
        });
    }

    // Slot 1..3 (216x50 on screen): pure image card with portrait, ASCII tag, and chance/status bar.
    private static byte[] BuildWideSlotCard(byte[] portrait128, uint borderRgb, uint barRgb, int barPercent, string asciiTag, bool selected)
    {
        return UiArt.CreateG1T(BadgeTexW, BadgeTexH, px =>
        {
            byte br = R(borderRgb), bg = G(borderRgb), bb = B(borderRgb);
            byte fr = R(barRgb), fg = G(barRgb), fb = B(barRgb);
            int bt = selected ? 3 : 2;

            for (int y = 0; y < BadgeTexH; y++)
            {
                float t = y / (float)(BadgeTexH - 1);
                byte r = (byte)Math.Round(0x25 + (0x18 - 0x25) * t);
                byte g = (byte)Math.Round(0x2B + (0x1D - 0x2B) * t);
                byte b = (byte)Math.Round(0x38 + (0x28 - 0x38) * t);
                for (int x = 0; x < BadgeTexW; x++)
                {
                    bool outer = x < bt || x >= BadgeTexW - bt || y < bt || y >= BadgeTexH - bt;
                    if (outer)
                        UiArt.SetPixel(px, BadgeTexW, x, y, br, bg, bb, 255);
                    else
                        UiArt.SetPixel(px, BadgeTexW, x, y, r, g, b, 252);
                }
            }

            // Left square portrait (52x54 inside 256x64 ~= 43.9x42.2 on 216x50).
            FillRect(px, BadgeTexW, 4, 3, 56, 58, selected ? (byte)0xE0 : (byte)0xB8, selected ? (byte)0xB3 : (byte)0x93, (byte)0x47, 255);
            BlitPortrait128(px, BadgeTexW, portrait128, 6, 5, 52, 54);

            // ASCII tag using crisp 5x7 bitmap glyphs at 2x2 scale.
            DrawAscii(px, BadgeTexW, asciiTag, 68, 12, 2, 2, 0xF2, 0xE7, 0xC8);

            // Progress / status bar.
            const int barX = 68, barY = 39, barW = 174, barH = 12;
            FillRect(px, BadgeTexW, barX, barY, barW, barH, 0x10, 0x14, 0x1D, 255);
            int fillW = (barW - 4) * Math.Clamp(barPercent, 0, 100) / 100;
            if (fillW > 0)
                FillRect(px, BadgeTexW, barX + 2, barY + 2, fillW, barH - 4, fr, fg, fb, 255);
            StrokeRect(px, BadgeTexW, barX, barY, barW, barH, 0x7A, 0x6A, 0x4E);
        });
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

    private static void DrawAscii(Span<byte> px, int w, string text, int x, int y, int sx, int sy, byte r, byte g, byte b)
    {
        int cursor = x;
        foreach (char raw in text)
        {
            char ch = char.ToUpperInvariant(raw);
            if (cursor + 5 * sx >= w - 6)
                break;
            if (ch != ' ')
                DrawGlyph(px, w, ch, cursor, y, sx, sy, r, g, b);
            cursor += 6 * sx;
        }
    }

    private static void DrawGlyph(Span<byte> px, int w, char ch, int x0, int y0, int sx, int sy, byte r, byte g, byte b)
    {
        byte[]? rows = GetGlyph5x7(ch);
        if (rows is null)
            return;
        for (int ry = 0; ry < 7; ry++)
        {
            byte bits = rows[ry];
            for (int rx = 0; rx < 5; rx++)
            {
                if ((bits & (1 << (4 - rx))) != 0)
                    FillRect(px, w, x0 + rx * sx, y0 + ry * sy, sx, sy, r, g, b, 255);
            }
        }
    }

    private static byte[]? GetGlyph5x7(char ch) => ch switch
    {
        '0' => [0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E],
        '1' => [0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E],
        '2' => [0x0E, 0x11, 0x01, 0x02, 0x04, 0x08, 0x1F],
        '3' => [0x1F, 0x02, 0x04, 0x02, 0x01, 0x11, 0x0E],
        '4' => [0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02],
        '5' => [0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E],
        '6' => [0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E],
        '7' => [0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08],
        '8' => [0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E],
        '9' => [0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C],
        'D' => [0x1C, 0x12, 0x11, 0x11, 0x11, 0x12, 0x1C],
        'E' => [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F],
        'I' => [0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E],
        'K' => [0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11],
        'L' => [0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F],
        'N' => [0x11, 0x19, 0x15, 0x13, 0x11, 0x11, 0x11],
        'O' => [0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E],
        'S' => [0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E],
        'W' => [0x11, 0x11, 0x11, 0x15, 0x15, 0x1B, 0x11],
        '#' => [0x0A, 0x0A, 0x1F, 0x0A, 0x1F, 0x0A, 0x0A],
        '%' => [0x18, 0x19, 0x02, 0x04, 0x08, 0x13, 0x03],
        '-' => [0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00],
        _ => null,
    };

    private static byte R(uint rgb) => (byte)((rgb >> 16) & 0xFF);
    private static byte G(uint rgb) => (byte)((rgb >> 8) & 0xFF);
    private static byte B(uint rgb) => (byte)(rgb & 0xFF);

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

    private static string FormatInlineSummary(string[] names, int maxChars)
    {
        if (names.Length == 0)
            return "없음";
        var shown = new List<string>(names.Length);
        int length = 0;
        for (int i = 0; i < names.Length; i++)
        {
            string name = Sanitize(names[i]);
            int added = (shown.Count > 0 ? 2 : 0) + name.Length;
            if (shown.Count > 0 && length + added > maxChars)
                return $"{string.Join(", ", shown)} 외 {names.Length - shown.Count}명";
            shown.Add(name);
            length += added;
        }
        return string.Join(", ", shown);
    }

    private static string FormatNameLines(string[] names, int maxLineChars, int maxLines)
    {
        if (names.Length == 0 || maxLines <= 0)
            return "없음";

        var lines = new List<string>(maxLines);
        int idx = 0;
        while (idx < names.Length && lines.Count < maxLines)
        {
            bool lastLine = lines.Count == maxLines - 1;
            var lineItems = new List<string>();
            int lineLen = 0;
            while (idx < names.Length)
            {
                string name = Sanitize(names[idx]);
                int added = (lineItems.Count > 0 ? 2 : 0) + name.Length;
                int reserve = lastLine && idx + 1 < names.Length ? 6 : 0;
                if (lineItems.Count > 0 && lineLen + added + reserve > maxLineChars)
                    break;
                lineItems.Add(name);
                lineLen += added;
                idx++;
                if (lastLine && idx < names.Length && lineLen + 6 > maxLineChars)
                    break;
            }
            lines.Add(string.Join(", ", lineItems));
        }

        if (idx < names.Length && lines.Count > 0)
            lines[^1] += $" 외 {names.Length - idx}명";
        return string.Join("\n", lines);
    }
}
