using System.Runtime.CompilerServices;
using S8.Scripting;
using static S8FamilyInfo.FamilyMemory;
using static S8FamilyInfo.FamilyScreen;

namespace S8FamilyInfo;

public sealed class FamilyMod : ScriptMod
{
    private const long CanvasDrainCooldownMs = 650;
    private const int InitialAttachDelayMs = 60;
    private const int RetryAttachDelayMs = 80;
    private const int MaxAutoAttachRetries = 8;

    private const int SpousePagesGoldPalette = 14;
    private const int DetailsBtnFamily = 0;
    private const int DetailsBtnSlots = 1;
    private const int DetailsBtnX = 940;
    private const int DetailsBtnY = 812;
    private const int DetailsBtnWidth = 220;
    private const int DetailsBtnGap = 20;

    private UiScene? scene;
    private DialogComponent? form;
    private GameCanvas? canvas;
    private FamilyScreen? screen;
    private UiScene? rosterScene;

    private readonly PortraitLoader portraits = new();

    private Snapshot? snapshot;
    private readonly Dictionary<ulong, OfficerInfo> infoByAddress = [];
    private readonly Dictionary<ushort, OfficerInfo> infoById = [];
    private SwapRequest? pending;

    private int spousePage;
    private int selectedSpouseIndex;
    private int childPage;
    private bool allChildrenMode;

    private string status = "";
    private int statusKind = StatusNeutral;
    private bool writesLocked;
    private ulong lockedSession;
    private long lastCanvasClosedTick;
    private bool closing;
    private bool awaitingAutoAttach;
    private int autoAttachRetries;

    private bool detailsTabRegistered;
    private bool spousePagesEnabled;
    private ushort detailsNoticeOfficerId;
    private string detailsNotice = "";

    protected override void OnLoad()
    {
        // Preserves the existing MenuSurface.Function entry point (no conflict with Pungun or other mods).
        AddMenu(MenuSurface.Function, "가족정보 및 임신 슬롯", Open);
        World.SessionEnded += OnSessionEnded;
        World.ProtagonistChanged += OnProtagonistChanged;
        try
        {
            RegisterOfficerDetailsIntegration();
        }
        catch (Exception e)
        {
            Log($"무장정보 탭 연동 초기화 실패 (기능 메뉴는 유지됨): {e.Message}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RegisterOfficerDetailsIntegration()
    {
        try
        {
            OfficerDetailsTab.SetSpousePages(true, SpousePagesGoldPalette);
            spousePagesEnabled = true;
        }
        catch (Exception e)
        {
            Log($"관계 탭 배우자 페이지 전환 활성화 실패: {e.Message}");
        }

        try
        {
            OfficerDetailsTab.Register("가족정보");
            detailsTabRegistered = true;
        }
        catch (Exception e)
        {
            Log($"무장정보 가족정보 탭 등록 실패 (기능 메뉴는 유지됨): {e.Message}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void UnregisterOfficerDetailsIntegration()
    {
        if (detailsTabRegistered)
        {
            detailsTabRegistered = false;
            try { OfficerDetailsTab.Unregister(); }
            catch (Exception e) { Log($"무장정보 가족정보 탭 해제 실패: {e.Message}"); }
        }

        if (spousePagesEnabled)
        {
            spousePagesEnabled = false;
            try { OfficerDetailsTab.SetSpousePages(false); }
            catch (Exception e) { Log($"관계 탭 배우자 페이지 전환 해제 실패: {e.Message}"); }
        }
    }

    private void OnSessionEnded(ulong sessionId) => InvalidateSessionState();
    private void OnProtagonistChanged(GameObject protagonist) => InvalidateSessionState();

    private void InvalidateSessionState()
    {
        pending = null;
        snapshot = null;
        infoByAddress.Clear();
        infoById.Clear();
        portraits.Clear();
        detailsNoticeOfficerId = 0;
        detailsNotice = "";
        if (form != null && !closing)
        {
            closing = true;
            try { form.Close(false); } catch { }
            Cleanup();
        }
    }

    private void Open() => OpenScreen(focusSlots: false, fromDetailsTab: false);

    private void OpenScreen(bool focusSlots, bool fromDetailsTab, ushort sourceOfficerId = 0)
    {
        if (scene != null)
            return;

        spousePage = 0;
        selectedSpouseIndex = 0;
        childPage = 0;
        allChildrenMode = false;
        pending = null;
        closing = false;
        awaitingAutoAttach = false;
        autoAttachRetries = 0;

        Refresh();

        if (focusSlots && snapshot is { Slots: { Length: 3 } slots } s)
        {
            int offSlotIdx = Array.FindIndex(s.Spouses, sp => !slots.Any(sl => sl.SpouseId == sp.Id));
            if (offSlotIdx >= 0)
            {
                selectedSpouseIndex = offSlotIdx;
                spousePage = offSlotIdx / SpousesPerPage;
                SetStatus($"임신 슬롯 관리: 슬롯 밖 배우자 '{OfficerName(s.Spouses[offSlotIdx].Id)}' 선택됨 · 교체할 비임신 슬롯(1~3)을 누르십시오.",
                    StatusNeutral);
            }
            else if (s.Spouses.Length > 0)
            {
                SetStatus("임신 슬롯 관리: 모든 배우자가 슬롯에 등록되어 있습니다.", StatusNeutral);
            }
        }

        scene = new UiScene();
        try
        {
            form = scene.Create("FamilyInfo");
            form.Clicked = Click;
            form.Closing = (_, _) => Cleanup();
            form.Resumed = OnFormResumed;

            // Schedule game-thread callback BEFORE form.Show() so city_hold sits under
            // the queued Form state (CDataSelectState) and still ticks while Form is on top.
            // When CityHoldElapsed fires (~60ms later), the Form holds focus and OpenOverDialog()
            // captures canvas->shrine == dialog instead of FunctionMenu (0x2701888).
            long drainRemaining = lastCanvasClosedTick == 0
                ? 0
                : Math.Max(0, CanvasDrainCooldownMs - (Environment.TickCount64 - lastCanvasClosedTick));
            int delayMs = (int)Math.Clamp(Math.Max(InitialAttachDelayMs, drainRemaining + 40),
                InitialAttachDelayMs, 800);
            try
            {
                World.HoldCityEventsFor(delayMs);
                awaitingAutoAttach = true;
            }
            catch (Exception e)
            {
                awaitingAutoAttach = false;
                Log($"자동 화면 표시 예약 실패: {e.Message}");
            }

            var initialState = BuildViewState();
            form.Show(DialogKind.Form,
                "가족정보 및 임신 슬롯",
                BuildInitialRows(initialState),
                confirmCloses: true,
                caption: "배우자를 선택하고 슬롯을 고른 뒤 교체 확인을 누르십시오.");

            form.HideFormDecoration();
            ApplyButtonBounds(form);
        }
        catch (Exception e)
        {
            Cleanup();
            if (!fromDetailsTab)
            {
                Log($"화면 열기 실패: {e.Message}");
                throw;
            }

            if (e is EngineCallException { Status: ConnectionStatus.StaleSession })
            {
                Log($"무장정보 탭에서 화면 열기 보류 (1.2.65 UI 세션 미동기화): {e.Message}");
                SetDetailsNotice(sourceOfficerId, "기능 메뉴(톱니→기능)를 1회 연 뒤 다시 누르거나 기능 메뉴에서 여십시오.");
            }
            else
            {
                Log($"무장정보 탭에서 화면 열기 실패: {e.Message}");
                SetDetailsNotice(sourceOfficerId, "상세 화면을 열 수 없습니다. 기능→가족정보 및 임신 슬롯을 이용하십시오.");
            }
        }
    }

    protected override void OnEvent(ScriptEvent kind, int owner, int value)
    {
        switch (kind)
        {
            case ScriptEvent.OfficerDetailsRequested:
                HandleOfficerDetailsRequested((ushort)value);
                return;
            case ScriptEvent.OfficerDetailsClicked:
                HandleOfficerDetailsClicked(owner, (ushort)value);
                return;
            case ScriptEvent.CityHoldElapsed:
                HandleCityHoldElapsed();
                return;
        }
    }

    private void HandleCityHoldElapsed()
    {
        if (!awaitingAutoAttach || form == null || canvas != null || closing || rosterScene != null)
            return;

        if (snapshot is not null && World.SessionId != snapshot.Session)
            Refresh();

        // Confirm native dialog initialization completed (SetRow returns -8 while frame.dialog is null).
        bool dialogReady;
        try
        {
            form.SetRow(new UiRow(BtnRefresh, "새로고침", "", Height: 34, Enabled: true));
            dialogReady = true;
        }
        catch (EngineCallException)
        {
            dialogReady = false;
        }

        if (!dialogReady)
        {
            ScheduleRetryAttach(RetryAttachDelayMs);
            return;
        }

        if (lastCanvasClosedTick != 0 && Environment.TickCount64 - lastCanvasClosedTick < CanvasDrainCooldownMs)
        {
            int rem = (int)Math.Clamp(
                CanvasDrainCooldownMs - (Environment.TickCount64 - lastCanvasClosedTick) + 30,
                RetryAttachDelayMs, 750);
            ScheduleRetryAttach(rem);
            return;
        }

        if (TryAttachCanvas(quietOnFailure: true))
        {
            awaitingAutoAttach = false;
            autoAttachRetries = 0;
            Redraw();
        }
        else
        {
            ScheduleRetryAttach(RetryAttachDelayMs);
        }
    }

    private void ScheduleRetryAttach(int delayMs)
    {
        if (autoAttachRetries >= MaxAutoAttachRetries)
        {
            awaitingAutoAttach = false;
            Log("전용 화면 자동 표시 재시도 한도 초과");
            return;
        }

        autoAttachRetries++;
        try
        {
            World.HoldCityEventsFor(delayMs);
        }
        catch (Exception e)
        {
            awaitingAutoAttach = false;
            Log($"자동 화면 표시 재예약 실패: {e.Message}");
        }
    }

    private void ReleaseAutoAttachHold()
    {
        if (!awaitingAutoAttach)
            return;

        awaitingAutoAttach = false;
        autoAttachRetries = 0;
        try { World.HoldCityEvents(false); } catch { }
    }

    private bool TryAttachCanvas(bool quietOnFailure = false)
    {
        if (canvas != null && screen != null)
            return false;

        if (lastCanvasClosedTick != 0 && Environment.TickCount64 - lastCanvasClosedTick < CanvasDrainCooldownMs)
        {
            if (!quietOnFailure)
                SetStatus("이전 화면 정리 중입니다. 잠시 후 다시 눌러주십시오.", StatusNeutral);
            return false;
        }

        var view = new GameCanvas();
        bool opened = false;
        try
        {
            opened = view.OpenOverDialog();
        }
        catch (EngineCallException e)
        {
            Log($"OpenOverDialog 실패: {e.Message}");
            opened = false;
        }

        if (!opened)
        {
            if (!quietOnFailure)
                SetStatus("전용 화면을 열 수 없습니다. 잠시 후 다시 눌러주십시오.", StatusError);
            return false;
        }

        canvas = view;
        try
        {
            screen = new FamilyScreen(canvas, form!, portraits, Context.GameDirectory, World);
            screen.Build();
            return true;
        }
        catch (Exception e)
        {
            Log($"전용 화면 구성 실패: {e.Message}");
            CloseCanvasOnly();
            SetStatus($"전용 화면 구성 실패: {e.Message}", StatusError);
            return false;
        }
    }

    private void Refresh()
    {
        pending = null;
        snapshot = null;
        infoByAddress.Clear();
        infoById.Clear();

        try
        {
            if (writesLocked && World.SessionId != lockedSession)
                writesLocked = false;

            snapshot = new FamilyMemory(World).Capture();
            BuildOfficerInfoCache(snapshot);

            int spouseCount = snapshot.Spouses.Length;
            selectedSpouseIndex = Math.Clamp(selectedSpouseIndex, 0, Math.Max(0, spouseCount - 1));
            spousePage = spouseCount == 0 ? 0 : selectedSpouseIndex / SpousesPerPage;
            childPage = 0;

            if (snapshot.Slots is null)
                SetStatus($"임신 테이블 확인 실패: {snapshot.SlotError}", StatusError);
            else
                SetStatus("조회 완료", StatusSuccess);
        }
        catch (Exception e)
        {
            SetStatus($"조회 실패: {e.Message}", StatusError);
        }

        if (writesLocked)
            SetStatus("이 판의 쓰기 차단: 이전 원복 확인 실패 (저장하지 마십시오)", StatusError);

        Log(status);
    }

    private void BuildOfficerInfoCache(Snapshot s)
    {
        ushort? currentYear = null;
        try { currentYear = World.Date?.Year; } catch { }

        Officer? heroHandle = null;
        try { heroHandle = World.PlayerOfficer; } catch { }

        OfficerInfo MakeInfo(Person p, bool isHero)
        {
            string? rawName = null;
            bool isLive = false;
            try
            {
                var comp = World.TryGetOfficer(p.Id)?.GetComponent<OfficerComponent>();
                if (comp is { IsBound: true })
                {
                    isLive = true;
                    if (!string.IsNullOrWhiteSpace(comp.Name))
                        rawName = comp.Name;
                }
            }
            catch { }

            bool hasName = !string.IsNullOrWhiteSpace(rawName);
            string displayName = hasName ? rawName! : $"미등장·ID {p.Id}";

            string age = "나이 미확인";
            if (currentYear.HasValue && p.Birth > 0 && currentYear.Value >= p.Birth)
                age = $"{currentYear.Value - p.Birth}세";

            string intimacy = isHero ? "-" : "미확인";
            if (!isHero && heroHandle.HasValue)
            {
                try { intimacy = $"{heroHandle.Value.Intimacy(World.Officer(p.Id))}"; }
                catch { }
            }

            ushort face = p.Face;
            if ((face == 0 || face == 0xFFFF) && isLive)
            {
                try
                {
                    var comp = World.TryGetOfficer(p.Id)?.GetComponent<OfficerComponent>();
                    if (comp is { IsBound: true })
                        face = MemoryAccess.Read<ushort>(comp.Memory.Offset(0x2E));
                }
                catch { }
            }

            return new OfficerInfo(p.Id, displayName, hasName, age, intimacy,
                p.Birth, p.Appearance, p.Death, face, isLive);
        }

        void AddPerson(Person p, bool isHero = false)
        {
            var info = MakeInfo(p, isHero);
            infoByAddress[p.Address] = info;
            infoById[p.Id] = info;
        }

        AddPerson(s.Hero, isHero: true);
        foreach (var sp in s.Spouses) AddPerson(sp);
        foreach (var ch in s.Children) AddPerson(ch);
    }

    private Person? SelectedSpouse => snapshot is { } s && selectedSpouseIndex >= 0 && selectedSpouseIndex < s.Spouses.Length
        ? s.Spouses[selectedSpouseIndex]
        : null;

    private string OfficerName(ushort id)
    {
        if (id == 0)
            return "없음";
        if (infoById.TryGetValue(id, out var cached))
            return cached.Name;
        try
        {
            var name = World.TryGetOfficer(id)?.GetComponent<OfficerComponent>()?.Name;
            if (!string.IsNullOrWhiteSpace(name))
                return name;
        }
        catch { }
        return $"ID {id}";
    }

    private OfficerInfo? OfficerInfoById(ushort id) => id == 0 ? null : infoById.GetValueOrDefault(id);

    private string OtherParentName(Snapshot s, Person child)
    {
        ulong otherAddr = child.Father == s.Hero.Address ? child.Mother : child.Father;
        if (otherAddr == 0)
            return "미확인";
        return infoByAddress.TryGetValue(otherAddr, out var info) ? info.Name : "기타";
    }

    private ViewState BuildViewState()
    {
        var s = snapshot;
        if (s is null)
        {
            var emptySlots = Enumerable.Range(0, SlotCount)
                .Select(i => new SlotCardData(i, false, 0, "확인 불가", 0, "미확인", "-", "-", "자녀: -", false, false))
                .ToArray();
            return new ViewState(
                Hero: null,
                TotalSpouses: 0,
                TotalChildren: 0,
                ActiveSlots: 0,
                HasSlots: false,
                VisibleSpouses: [],
                SpousePage: 0,
                SpousePages: 1,
                AllChildrenMode: allChildrenMode,
                ChildHeader: allChildrenMode ? "전체 자녀 목록" : "선택 배우자 자녀",
                ChildSubCount: "조회 실패",
                VisibleChildren: [],
                ChildPage: 0,
                ChildPages: 1,
                Slots: emptySlots,
                SwapPreview: "대상을 확인할 수 없습니다.",
                SwapHint: "새로고침을 눌러 다시 조회하십시오.",
                StatusText: status,
                StatusKind: statusKind,
                HasPendingSwap: false,
                HasSelectedSpouse: false,
                SelectedSpouseName: "");
        }

        var heroInfo = infoByAddress.GetValueOrDefault(s.Hero.Address);
        int spousePages = Math.Max(1, (s.Spouses.Length + SpousesPerPage - 1) / SpousesPerPage);
        spousePage = Math.Clamp(spousePage, 0, spousePages - 1);

        var visibleSpouses = s.Spouses
            .Skip(spousePage * SpousesPerPage)
            .Take(SpousesPerPage)
            .Select((sp, localIdx) =>
            {
                int globalIdx = spousePage * SpousesPerPage + localIdx;
                var info = infoByAddress[sp.Address];
                var kids = ChildrenOf(s, sp);
                string kidSummary = kids.Length == 0
                    ? "없음"
                    : string.Join(", ", kids.Take(3).Select(k => OfficerName(k.Id)))
                      + (kids.Length > 3 ? $" 외 {kids.Length - 3}명" : "");

                var slot = s.Slots?.FirstOrDefault(x => x.SpouseId == sp.Id);
                string slotBadge;
                string stateText;
                int badgeKind;

                if (s.Slots is null)
                {
                    slotBadge = "슬롯 미확인";
                    stateText = "임신 테이블 확인 불가";
                    badgeKind = BadgeUnknown;
                }
                else if (slot is null)
                {
                    slotBadge = "슬롯 밖";
                    stateText = "임신 슬롯 미등록";
                    badgeKind = BadgeOffSlot;
                }
                else
                {
                    slotBadge = $"슬롯 {slot.Index + 1}";
                    string months = slot.Flag == 1 && slot.Months is >= 1 and <= 12 ? $" · 잔여 {slot.Months}개월" : "";
                    stateText = $"{slot.State} · 가능성 {slot.Chance}{months}";
                    badgeKind = slot.State switch
                    {
                        "임신 중" => BadgePregnant,
                        "출산 완료" => BadgeBorn,
                        "비임신" => BadgeReady,
                        _ => BadgeUnknown,
                    };
                }

                return new SpouseCardData(sp, info, kids.Length, kidSummary,
                    slot?.Index, slotBadge, stateText, badgeKind, globalIdx == selectedSpouseIndex);
            })
            .ToArray();

        var selectedSpouse = SelectedSpouse;
        Person[] sourceChildren = allChildrenMode
            ? s.Children
            : selectedSpouse is not null ? ChildrenOf(s, selectedSpouse) : [];

        int childPages = Math.Max(1, (sourceChildren.Length + ChildrenPerPage - 1) / ChildrenPerPage);
        childPage = Math.Clamp(childPage, 0, childPages - 1);

        ushort? currentYear = null;
        try { currentYear = World.Date?.Year; } catch { }

        var visibleChildren = sourceChildren
            .Skip(childPage * ChildrenPerPage)
            .Take(ChildrenPerPage)
            .Select(ch =>
            {
                var info = infoByAddress[ch.Address];
                string otherParent = OtherParentName(s, ch);
                string note;
                int pal;
                if (currentYear.HasValue && ch.Appearance > currentYear.Value)
                {
                    note = $"미등장 ({ch.Appearance}년 등장 예정)";
                    pal = 9;
                }
                else if (currentYear.HasValue && ch.Death > 0 && ch.Death < currentYear.Value)
                {
                    note = $"사망 ({ch.Death}년)";
                    pal = 9;
                }
                else if (!info.HasName)
                {
                    note = "이름 미확인 (ID·연도 기준 표시)";
                    pal = 9;
                }
                else
                {
                    note = "등장 중";
                    pal = 11;
                }
                return new ChildCardData(ch, info, otherParent, note, pal);
            })
            .ToArray();

        string childHeader = allChildrenMode
            ? $"주인공 전체 자녀 목록  ({s.Children.Length}명)"
            : selectedSpouse is not null
                ? $"선택 배우자 자녀: {OfficerName(selectedSpouse.Id)}  ({sourceChildren.Length}명)"
                : "선택 배우자 자녀";

        int activeSlots = s.Slots?.Count(x => x.SpouseId != 0) ?? 0;
        var slotCards = new SlotCardData[SlotCount];
        for (int i = 0; i < SlotCount; i++)
        {
            if (s.Slots is not { Length: 3 } slots)
            {
                slotCards[i] = new SlotCardData(i, false, 0, "확인 불가", 0, "미확인", "-", "-", "자녀: -", false, false);
                continue;
            }
            var sl = slots[i];
            var spInfo = OfficerInfoById(sl.SpouseId);
            string months = sl.Flag == 1 && sl.Months is >= 1 and <= 12 ? $"잔여 {sl.Months}개월" : "잔여 -";
            // string childText = sl.ChildId != 0 ? $"자녀: {OfficerName(sl.ChildId)} (ID {sl.ChildId})" : "자녀: 없음";
            string childText = sl.ChildId != 0 ? $"자녀: {OfficerName(sl.ChildId)}" : "자녀: 없음";

            slotCards[i] = new SlotCardData(
                Index: i,
                Available: true,
                SpouseId: sl.SpouseId,
                SpouseName: sl.SpouseId != 0 ? OfficerName(sl.SpouseId) : "빈 슬롯",
                SpouseFace: spInfo?.Face ?? 0,
                State: sl.State,
                Chance: sl.Chance,
                Months: months,
                ChildText: childText,
                Swappable: sl.Swappable,
                IsPendingTarget: pending is { } p && p.Index == i);
        }

        string swapHint;
        string swapPreview;
        if (writesLocked)
        {
            swapHint = "이 판은 쓰기가 차단되어 있습니다.";
            swapPreview = "이전 교체 원복 확인 실패로 안전 잠금됨";
        }
        else if (pending is { } req && s.Slots is { Length: 3 })
        {
            string beforeName = OfficerName(s.Slots[req.Index].SpouseId);
            string afterName = OfficerName(req.NewId);
            swapHint = "교체 실행 전 대상 확인 (기존 혼인 관계 유지 · 새 슬롯 가능성 0%)";
            swapPreview = $"슬롯 {req.Index + 1}: {beforeName}  →  {afterName}";
        }
        else if (selectedSpouse is not null && s.Slots is { Length: 3 })
        {
            bool alreadyInSlot = s.Slots.Any(x => x.SpouseId == selectedSpouse.Id);
            swapHint = alreadyInSlot
                ? "선택한 배우자는 이미 임신 슬롯에 등록되어 있습니다."
                : "슬롯 밖 배우자 선택됨 · 교체할 비임신 슬롯(1~3)을 누르십시오.";
            swapPreview = alreadyInSlot
                ? $"대상: {OfficerName(selectedSpouse.Id)} (중복 등록 불가)"
                : $"등록 예정 배우자: {OfficerName(selectedSpouse.Id)}";
        }
        else
        {
            swapHint = "교체할 슬롯 밖 배우자와 대상 슬롯(1~3)을 선택하십시오.";
            swapPreview = "선택된 교체 작업 없음";
        }

        return new ViewState(
            Hero: heroInfo,
            TotalSpouses: s.Spouses.Length,
            TotalChildren: s.Children.Length,
            ActiveSlots: activeSlots,
            HasSlots: s.Slots is not null,
            VisibleSpouses: visibleSpouses,
            SpousePage: spousePage,
            SpousePages: spousePages,
            AllChildrenMode: allChildrenMode,
            ChildHeader: childHeader,
            ChildSubCount: $"표시 {sourceChildren.Length}명 · {childPage + 1}/{childPages}쪽",
            VisibleChildren: visibleChildren,
            ChildPage: childPage,
            ChildPages: childPages,
            Slots: slotCards,
            SwapPreview: swapPreview,
            SwapHint: swapHint,
            StatusText: status,
            StatusKind: statusKind,
            HasPendingSwap: pending is not null,
            HasSelectedSpouse: selectedSpouse is not null,
            SelectedSpouseName: selectedSpouse is not null ? OfficerName(selectedSpouse.Id) : "");
    }

    private void Redraw()
    {
        if (screen is not null)
            screen.Render(BuildViewState());
    }

    private void Click(int action)
    {
        if (action == BtnClose)
        {
            closing = true;
            form?.Close(false);
            return;
        }

        try
        {
            if (snapshot is not null && World.SessionId != snapshot.Session)
                Refresh();

            bool justAttached = TryAttachCanvas();
            if (justAttached)
                ReleaseAutoAttachHold();
            if (justAttached && action == BtnRefresh)
            {
                Redraw();
                return;
            }

            HandleAction(action);
        }
        catch (Exception e)
        {
            pending = null;
            SetStatus(e.Message, StatusError);
            if (status.Contains("원복 확인 불가", StringComparison.Ordinal))
            {
                writesLocked = true;
                lockedSession = World.SessionId;
                snapshot = null;
                infoByAddress.Clear();
                infoById.Clear();
            }
            else if (action == BtnSwapConfirm)
            {
                string failure = status;
                Refresh();
                SetStatus(failure, StatusError);
            }
            Log(status);
        }

        Redraw();
    }

    private void HandleAction(int action)
    {
        switch (action)
        {
            case BtnRefresh:
                Refresh();
                return;

            case BtnRoster:
                OpenNativeRoster();
                return;

            case BtnSpousePrev:
                if (spousePage > 0)
                {
                    pending = null;
                    spousePage--;
                    selectedSpouseIndex = spousePage * SpousesPerPage;
                    childPage = 0;
                    SetStatus("이전 배우자 페이지로 이동했습니다.", StatusNeutral);
                }
                return;

            case BtnSpouseNext:
                if (snapshot is { } sNext)
                {
                    int pages = Math.Max(1, (sNext.Spouses.Length + SpousesPerPage - 1) / SpousesPerPage);
                    if (spousePage + 1 < pages)
                    {
                        pending = null;
                        spousePage++;
                        selectedSpouseIndex = spousePage * SpousesPerPage;
                        childPage = 0;
                        SetStatus("다음 배우자 페이지로 이동했습니다.", StatusNeutral);
                    }
                }
                return;

            case >= BtnSpouseBase and < BtnSpouseBase + SpousesPerPage:
                if (snapshot is { } sPick)
                {
                    int idx = spousePage * SpousesPerPage + (action - BtnSpouseBase);
                    if (idx >= 0 && idx < sPick.Spouses.Length)
                    {
                        pending = null;
                        selectedSpouseIndex = idx;
                        childPage = 0;
                        SetStatus($"배우자 '{OfficerName(sPick.Spouses[idx].Id)}' 선택됨", StatusNeutral);
                    }
                }
                return;

            case BtnChildMode:
                allChildrenMode = !allChildrenMode;
                childPage = 0;
                SetStatus(allChildrenMode ? "주인공 전체 자녀 목록으로 전환했습니다." : "선택 배우자 자녀 목록으로 전환했습니다.",
                    StatusNeutral);
                return;

            case BtnChildPrev:
                if (childPage > 0)
                    childPage--;
                return;

            case BtnChildNext:
                if (snapshot is { } sChild)
                {
                    Person[] list = allChildrenMode
                        ? sChild.Children
                        : SelectedSpouse is { } sel ? ChildrenOf(sChild, sel) : [];
                    int pages = Math.Max(1, (list.Length + ChildrenPerPage - 1) / ChildrenPerPage);
                    if (childPage + 1 < pages)
                        childPage++;
                }
                return;

            case >= BtnSlotBase and < BtnSlotBase + SlotCount:
                SelectSwapSlot(action - BtnSlotBase);
                return;

            case BtnSwapCancel:
                pending = null;
                SetStatus("교체 선택을 취소했습니다.", StatusNeutral);
                return;

            case BtnSwapConfirm:
                ConfirmSwap();
                return;
        }
    }

    private void SelectSwapSlot(int slotIndex)
    {
        pending = null;
        if (writesLocked)
            throw new InvalidOperationException("이 판은 쓰기가 차단되어 있습니다.");
        if (snapshot is not { } s || SelectedSpouse is not { } sp)
            throw new InvalidOperationException("배우자 또는 슬롯을 확인할 수 없습니다.");

        pending = PrepareSwap(s, slotIndex, sp);
        SetStatus($"슬롯 {slotIndex + 1}: {OfficerName(s.Slots![slotIndex].SpouseId)} → {OfficerName(sp.Id)} / 교체 확인을 누르십시오.",
            StatusNeutral);
    }

    private void ConfirmSwap()
    {
        var request = pending;
        pending = null;
        if (writesLocked)
            throw new InvalidOperationException("이 판은 쓰기가 차단되어 있습니다.");
        if (request is null)
            throw new InvalidOperationException("교체할 슬롯을 먼저 선택하십시오.");

        new FamilyMemory(World).ApplySwap(request);
        Refresh();
        if (snapshot?.Slots is null)
            SetStatus("교체 기록 검증 완료 / 화면 재조회 실패", StatusError);
        else
            SetStatus("교체 완료 (기존 혼인 관계 유지 · 새 슬롯 가능성 0%)", StatusSuccess);
        Log(status);
    }

    private void OpenNativeRoster()
    {
        if (rosterScene != null || snapshot is not { } s)
            return;

        var liveIds = new List<ushort>();
        var seen = new HashSet<ushort>();

        void TryAdd(ushort id)
        {
            if (id == 0 || !seen.Add(id))
                return;
            try
            {
                if (World.TryGetOfficer(id)?.GetComponent<OfficerComponent>() is { IsBound: true })
                    liveIds.Add(id);
            }
            catch { }
        }

        TryAdd(s.Hero.Id);
        foreach (var sp in s.Spouses) TryAdd(sp.Id);
        foreach (var ch in s.Children) TryAdd(ch.Id);

        if (liveIds.Count == 0)
        {
            SetStatus("원작 무장일람에 표시할 등장 무장이 없습니다.", StatusError);
            return;
        }

        if (liveIds.Count > 1000)
            liveIds.RemoveRange(1000, liveIds.Count - 1000);

        screen?.SetOverlayHidden(true);
        rosterScene = new UiScene();
        try
        {
            var dlg = rosterScene.Create("FamilyRoster");
            dlg.Closing = (_, _) => CloseRoster();
            dlg.ShowOfficers(liveIds, s.Hero.Id, "가족 무장 일람 (배우자 및 자녀)");
        }
        catch (Exception e)
        {
            CloseRoster();
            SetStatus($"원작 무장일람 열기 실패: {e.Message}", StatusError);
            Log(status);
        }
    }

    private void CloseRoster()
    {
        var old = rosterScene;
        rosterScene = null;
        old?.Dispose();
        screen?.SetOverlayHidden(false);
    }

    private void OnFormResumed()
    {
        if (rosterScene != null)
            CloseRoster();
        else
            screen?.SetOverlayHidden(false);
    }

    private void SetStatus(string message, int kind)
    {
        status = message;
        statusKind = kind;
    }

    private void Log(string message)
    {
        try
        {
            File.AppendAllText(Path.Combine(Context.ModDirectory, "family-info.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}\n");
        }
        catch { }
    }

    private void CloseCanvasOnly()
    {
        var oldCanvas = canvas;
        canvas = null;
        screen = null;
        if (oldCanvas != null)
        {
            try { oldCanvas.Close(); } catch { }
            lastCanvasClosedTick = Environment.TickCount64;
        }
    }

    private void Cleanup()
    {
        ReleaseAutoAttachHold();

        var oldRoster = rosterScene;
        rosterScene = null;
        oldRoster?.Dispose();

        CloseCanvasOnly();

        var oldScene = scene;
        scene = null;
        form = null;
        oldScene?.Dispose();

        snapshot = null;
        pending = null;
        infoByAddress.Clear();
        infoById.Clear();
        closing = false;
    }

    protected override void OnUiClosed() => Cleanup();

    private void HandleOfficerDetailsRequested(ushort officerId)
    {
        string notice = detailsNoticeOfficerId == officerId ? detailsNotice : "";
        detailsNoticeOfficerId = 0;
        detailsNotice = "";

        if (World.SessionId == 0)
        {
            OfficerDetailsTab.Show("가족 현황\n세이브 진행 중에만 조회 가능", "배우자\n-", "부모 · 형제\n-", "자녀\n-", "");
            ShowDetailsButtons(canOpenDetails: false, canManageSlots: false);
            return;
        }

        OfficerFamily family;
        try
        {
            family = new FamilyMemory(World).CaptureOfficerFamily(officerId);
        }
        catch (Exception e)
        {
            string partialSpouse = "미확인";
            try { partialSpouse = $"{World.Officer(officerId).RelationCount(OfficerRelation.Spouse)}명"; }
            catch { }
            string fifth = notice.Length > 0
                ? $"안내\n{TrimDetails(notice, 36)}"
                : $"조회 상태\n{TrimDetails(e.Message, 32)}";
            OfficerDetailsTab.Show(
                $"가족 현황\n배우자 {partialSpouse} · 상세 확인 불가",
                $"배우자 ({partialSpouse})\n상세 조회 실패",
                "부모 · 형제\n확인 불가",
                "자녀\n확인 불가",
                fifth);
            ShowDetailsButtons(canOpenDetails: false, canManageSlots: false);
            return;
        }

        var nameCache = new Dictionary<ushort, string>();
        string ResolveDetailsName(ushort id)
        {
            if (id == 0)
                return "-";
            if (nameCache.TryGetValue(id, out var cached))
                return cached;
            string name = $"ID {id}";
            try
            {
                var raw = World.TryGetOfficer(id)?.GetComponent<OfficerComponent>()?.Name;
                if (!string.IsNullOrWhiteSpace(raw))
                    name = SanitizeDetailsText(raw);
            }
            catch { }
            nameCache[id] = name;
            return name;
        }

        ushort? currentYear = null;
        try { currentYear = World.Date?.Year; } catch { }

        string spouseCountText;
        string spouseBody;
        if (family.SpousesVerified)
        {
            spouseCountText = $"{family.Spouses.Length}명";
            string[] spouseNames = family.Spouses.Select(sp => ResolveDetailsName(sp.Id)).ToArray();
            spouseBody = spouseNames.Length == 0 ? "없음" : FormatNameLines(spouseNames, maxLineChars: 13, maxLines: 5);
        }
        else
        {
            int? relCount = null;
            try { relCount = World.Officer(officerId).RelationCount(OfficerRelation.Spouse); }
            catch { }
            if (relCount == 0)
            {
                spouseCountText = "0명";
                spouseBody = "없음";
            }
            else if (relCount is > 0)
            {
                spouseCountText = $"{relCount.Value}명";
                spouseBody = "목록 확인 불가";
            }
            else
            {
                spouseCountText = "미확인";
                spouseBody = "확인 불가";
            }
        }

        string fatherText = family.Father is { } f ? TrimDetails(ResolveDetailsName(f.Id), 4) : "-";
        string motherText = family.Mother is { } m ? TrimDetails(ResolveDetailsName(m.Id), 4) : "-";
        string siblingLine;
        if (family.Siblings.Length == 0)
        {
            siblingLine = "형제자매: 없음";
        }
        else
        {
            string[] siblingNames = family.Siblings.Select(sb => ResolveDetailsName(sb.Id)).ToArray();
            string prefix = $"형제({family.Siblings.Length}): ";
            siblingLine = prefix + FormatInlineSummary(siblingNames, Math.Max(4, 12 - prefix.Length));
        }

        string[] childNames = family.Children.Select(ch =>
        {
            string resolved = ResolveDetailsName(ch.Id);
            if (resolved.StartsWith("ID ", StringComparison.Ordinal) &&
                currentYear.HasValue && ch.Appearance > currentYear.Value)
                return $"ID{ch.Id}({ch.Appearance}년)";
            return resolved;
        }).ToArray();
        string childBody = childNames.Length == 0 ? "없음" : FormatNameLines(childNames, maxLineChars: 27, maxLines: 2);

        string firstSection =
            $"가족 현황\n배우자 {spouseCountText} · 자녀 {family.Children.Length}명\n{(family.IsProtagonist ? "주인공 · 관리 가능" : "일반 무장 · 조회 전용")}";
        string secondSection = $"배우자 ({spouseCountText})\n{spouseBody}";
        string thirdSection = $"부모 · 형제\n부: {fatherText} · 모: {motherText}\n{siblingLine}";
        string fourthSection = $"자녀 ({family.Children.Length}명)\n{childBody}";
        string fifthSection;
        if (notice.Length > 0)
        {
            fifthSection = $"안내\n{TrimDetails(notice, 36)}";
        }
        else if (family.IsProtagonist)
        {
            if (family.Slots is { Length: 3 } slots)
            {
                var parts = new string[slots.Length];
                for (int i = 0; i < slots.Length; i++)
                {
                    var sl = slots[i];
                    if (sl.SpouseId == 0)
                    {
                        parts[i] = $"{i + 1}:빈칸";
                        continue;
                    }
                    string spName = TrimDetails(ResolveDetailsName(sl.SpouseId), 4);
                    string state = sl.Flag == 1 && sl.Months is >= 1 and <= 12
                        ? $"임신{sl.Months}월"
                        : sl.State == "비임신" ? sl.Chance : sl.State;
                    parts[i] = $"{i + 1}:{spName}({state})";
                }
                fifthSection = $"임신 슬롯 현황\n{string.Join(" · ", parts)}";
            }
            else
            {
                fifthSection = $"임신 슬롯 현황\n확인 불가 ({TrimDetails(family.SlotError, 22)})";
            }
        }
        else
        {
            fifthSection = "임신 슬롯 현황\n주인공 전용 항목 (일반 무장은 미표시)";
        }

        OfficerDetailsTab.Show(firstSection, secondSection, thirdSection, fourthSection, fifthSection);

        bool canOpenDetails = family.IsProtagonist && rosterScene == null;
        bool canManageSlots = canOpenDetails && family.Slots is { Length: 3 };
        ShowDetailsButtons(canOpenDetails, canManageSlots);
    }

    private void HandleOfficerDetailsClicked(int slot, ushort officerId)
    {
        if (slot != DetailsBtnFamily && slot != DetailsBtnSlots)
            return;
        if (scene != null || rosterScene != null)
            return;
        if (World.SessionId == 0)
        {
            SetDetailsNotice(officerId, "세이브를 불러온 뒤 이용하십시오.");
            return;
        }

        bool isHero = false;
        try { isHero = World.Protagonist?.GetComponent<OfficerComponent>()?.Id == officerId; }
        catch { isHero = false; }
        if (!isHero)
        {
            SetDetailsNotice(officerId, "주인공 무장 정보에서만 열 수 있습니다.");
            return;
        }

        OpenScreen(focusSlots: slot == DetailsBtnSlots, fromDetailsTab: true, sourceOfficerId: officerId);
    }

    private void ShowDetailsButtons(bool canOpenDetails, bool canManageSlots)
    {
        try
        {
            OfficerDetailsTab.ShowButton(DetailsBtnFamily, "가족 상세정보",
                DetailsBtnX, DetailsBtnY, DetailsBtnWidth, canOpenDetails);
            OfficerDetailsTab.ShowButton(DetailsBtnSlots, "임신 슬롯 관리",
                DetailsBtnX + DetailsBtnWidth + DetailsBtnGap, DetailsBtnY, DetailsBtnWidth, canManageSlots);
        }
        catch (Exception e)
        {
            Log($"무장정보 탭 버튼 표시 실패: {e.Message}");
        }
    }

    private void SetDetailsNotice(ushort officerId, string message)
    {
        detailsNoticeOfficerId = officerId;
        detailsNotice = SanitizeDetailsText(message);
    }

    private static string SanitizeDetailsText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        return text.Replace('\0', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    private static string TrimDetails(string text, int maxChars)
    {
        string clean = SanitizeDetailsText(text);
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
            string name = SanitizeDetailsText(names[i]);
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
                string name = SanitizeDetailsText(names[idx]);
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

    protected override void OnDisabled()
    {
        try { UnregisterOfficerDetailsIntegration(); } catch { }
        detailsNoticeOfficerId = 0;
        detailsNotice = "";
        if (form != null && !closing)
        {
            closing = true;
            try { form.Close(false); } catch { }
        }
        Cleanup();
        portraits.Clear();
    }

    protected override void OnUnload()
    {
        World.SessionEnded -= OnSessionEnded;
        World.ProtagonistChanged -= OnProtagonistChanged;
        try { UnregisterOfficerDetailsIntegration(); } catch { }
        detailsNoticeOfficerId = 0;
        detailsNotice = "";
        if (form != null && !closing)
        {
            closing = true;
            try { form.Close(false); } catch { }
        }
        Cleanup();
        portraits.Clear();
    }
}
