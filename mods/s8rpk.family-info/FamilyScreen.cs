using S8.Scripting;
using static S8FamilyInfo.FamilyMemory;

namespace S8FamilyInfo;

// Hybrid 1920x1080 screen for MenuSurface.Function:
// - Layer 6 (DialogComponent Form): 17 real native interactive buttons (HideFormDecoration + SetButtonBounds).
// - Layer 7 (GameCanvas.OpenOverDialog): panels, gold borders, portraits, badges, and text with exact
//   rectangle cutouts around every Layer 6 button so nothing covers clickable controls.
internal sealed class FamilyScreen
{
    public const int SpousesPerPage = 4;
    public const int ChildrenPerPage = 3;
    public const int SlotCount = 3;

    // Action IDs (strictly within 0..63 for DialogKind.Form).
    public const int BtnRefresh = 0;
    public const int BtnRoster = 1;
    public const int BtnClose = 2;
    public const int BtnSpousePrev = 3;
    public const int BtnSpouseNext = 4;
    public const int BtnChildMode = 5;
    public const int BtnChildPrev = 6;
    public const int BtnChildNext = 7;
    public const int BtnSpouseBase = 10; // 10..13
    public const int BtnSlotBase = 20;   // 20..22
    public const int BtnSwapConfirm = 25;
    public const int BtnSwapCancel = 26;

    // Badge kinds
    public const int BadgeNone = 0;
    public const int BadgePregnant = 1;
    public const int BadgeBorn = 2;
    public const int BadgeReady = 3;
    public const int BadgeOffSlot = 4;
    public const int BadgeUnknown = 5;

    // Status palette categories
    public const int StatusNeutral = 0;
    public const int StatusSuccess = 1;
    public const int StatusError = -1;

    private const int MainPage = 0;
    private const int HiddenPage = 1;

    // Palettes verified from S8.Scripting GameCanvas usage (white/cream, gold, teal/positive, crimson/warning).
    private const int PalWhite = 0;
    private const int PalGold = 36;
    private const int PalGood = 11;
    private const int PalWarn = 9;

    internal readonly record struct ButtonSpec(int Action, Rect Bounds, string DefaultLabel);

    internal sealed record OfficerInfo(
        ushort Id,
        string Name,
        bool HasName,
        string Age,
        string Intimacy,
        ushort Birth,
        ushort Appearance,
        ushort Death,
        ushort Face,
        bool IsLive);

    internal sealed record SpouseCardData(
        Person Person,
        OfficerInfo Info,
        int ChildCount,
        string ChildSummary,
        int? SlotIndex,
        string SlotBadge,
        string StateText,
        int BadgeKind,
        bool Selected);

    internal sealed record ChildCardData(
        Person Person,
        OfficerInfo Info,
        string OtherParentName,
        string StatusNote,
        int StatusPalette);

    internal sealed record SlotCardData(
        int Index,
        bool Available,
        ushort SpouseId,
        string SpouseName,
        ushort SpouseFace,
        string State,
        string Chance,
        string Months,
        string ChildText,
        bool Swappable,
        bool IsPendingTarget);

    internal sealed record ViewState(
        OfficerInfo? Hero,
        int TotalSpouses,
        int TotalChildren,
        int ActiveSlots,
        bool HasSlots,
        SpouseCardData[] VisibleSpouses,
        int SpousePage,
        int SpousePages,
        bool AllChildrenMode,
        string ChildHeader,
        string ChildSubCount,
        ChildCardData[] VisibleChildren,
        int ChildPage,
        int ChildPages,
        SlotCardData[] Slots,
        string SwapPreview,
        string SwapHint,
        string StatusText,
        int StatusKind,
        bool HasPendingSwap,
        bool HasSelectedSpouse,
        string SelectedSpouseName);

    public static readonly ButtonSpec[] Buttons =
    [
        new(BtnRefresh, new(1276, 72, 176, 52), "새로고침"),
        new(BtnRoster, new(1470, 72, 196, 52), "원작 무장일람"),
        new(BtnClose, new(1684, 72, 168, 52), "닫기"),

        new(BtnSpousePrev, new(64, 974, 176, 50), "◀ 이전 배우자"),
        new(BtnSpouseNext, new(760, 974, 156, 50), "다음 배우자 ▶"),

        new(BtnChildMode, new(972, 226, 236, 46), "전체 자녀 보기"),
        new(BtnChildPrev, new(1480, 226, 128, 46), "◀ 이전"),
        new(BtnChildNext, new(1724, 226, 144, 46), "다음 ▶"),

        new(BtnSpouseBase + 0, new(740, 288, 156, 54), "선택"),
        new(BtnSpouseBase + 1, new(740, 472, 156, 54), "선택"),
        new(BtnSpouseBase + 2, new(740, 656, 156, 54), "선택"),
        new(BtnSpouseBase + 3, new(740, 840, 156, 54), "선택"),

        new(BtnSlotBase + 0, new(992, 812, 246, 46), "슬롯 1 선택"),
        new(BtnSlotBase + 1, new(1296, 812, 246, 46), "슬롯 2 선택"),
        new(BtnSlotBase + 2, new(1600, 812, 246, 46), "슬롯 3 선택"),

        new(BtnSwapConfirm, new(1590, 896, 276, 58), "교체 확인"),
        new(BtnSwapCancel, new(1590, 966, 276, 54), "선택 취소"),
    ];

    private static readonly Rect[] ButtonHoles = Buttons.Select(b => b.Bounds).ToArray();

    private readonly GameCanvas canvas;
    private readonly DialogComponent form;
    private readonly PortraitLoader portraits;
    private readonly string gameDirectory;
    private readonly GameWorld world;

    // Image handles
    private int texBackdrop = -1;
    private int texPanel = -1;
    private int texCard = -1;
    private int texHeader = -1;
    private int texGold = -1;
    private int texGoldBright = -1;
    private int texBorderDim = -1;
    private int texFallbackPortrait = -1;
    private int texBadgePregnant = -1;
    private int texBadgeBorn = -1;
    private int texBadgeReady = -1;
    private int texBadgeOffSlot = -1;
    private int texBadgeUnknown = -1;

    private readonly Dictionary<int, int> portraitHandles = [];
    private const int MaxCanvasPortraits = 256;

    // Summary nodes
    private int heroPortraitNode;
    private int heroNameNode;
    private int heroSubNode;
    private int kpiSpouseNode;
    private int kpiChildNode;
    private int kpiSlotNode;

    // Spouse panel nodes
    private int spouseHeaderNode;
    private int spousePageNode;
    private int spouseEmptyNode;
    private readonly SpouseWidgets[] spouseWidgets = new SpouseWidgets[SpousesPerPage];

    // Child panel nodes
    private int childHeaderNode;
    private int childSubCountNode;
    private int childPageNode;
    private int childEmptyNode;
    private readonly ChildWidgets[] childWidgets = new ChildWidgets[ChildrenPerPage];

    // Pregnancy slot & swap panel nodes
    private readonly SlotWidgets[] slotWidgets = new SlotWidgets[SlotCount];
    private int swapHintNode;
    private int swapPreviewNode;
    private int statusNeutralNode;
    private int statusGoodNode;
    private int statusWarnNode;

    private sealed class SpouseWidgets
    {
        public int[] BaseBorder = [];
        public int[] SelectedBorder = [];
        public int Portrait;
        public int Name;
        public int Meta;
        public int Children;
        public int BadgeBg;
        public int BadgeText;
        public int StateText;
    }

    private sealed class ChildWidgets
    {
        public int[] Border = [];
        public int CardFill;
        public int Portrait;
        public int Name;
        public int BirthAge;
        public int AppearDeath;
        public int Parent;
        public int NoteNeutral;
        public int NoteWarn;
    }

    private sealed class SlotWidgets
    {
        public int[] BaseBorder = [];
        public int[] TargetBorder = [];
        public int Title;
        public int BadgeBg;
        public int BadgeText;
        public int Portrait;
        public int SpouseName;
        public int State;
        public int Chance;
        public int Child;
    }

    public FamilyScreen(GameCanvas canvas, DialogComponent form, PortraitLoader portraits,
        string gameDirectory, GameWorld world)
    {
        this.canvas = canvas;
        this.form = form;
        this.portraits = portraits;
        this.gameDirectory = gameDirectory;
        this.world = world;
    }

    public static List<UiRow> BuildInitialRows(ViewState state, bool overlayPending)
    {
        var rows = new List<UiRow>(Buttons.Length);
        foreach (var b in Buttons)
        {
            string label = overlayPending && b.Action == BtnRefresh
                ? "▶ 화면 표시"
                : ResolveButtonLabel(b.Action, state);
            rows.Add(new UiRow(b.Action, label, "", Height: 34, Enabled: true));
        }
        return rows;
    }

    public static void ApplyButtonBounds(DialogComponent form)
    {
        foreach (var b in Buttons)
            form.SetButtonBounds(b.Action, b.Bounds.X, b.Bounds.Y, b.Bounds.Width, b.Bounds.Height);
    }

    public void Build()
    {
        LoadTextures();
        BuildBackdropAndPanels();
        BuildSummaryBar();
        BuildSpousePanel();
        BuildChildPanel();
        BuildSlotAndSwapPanel();
        BuildButtonFrames();
        canvas.SetPage(MainPage);
    }

    public void SetOverlayHidden(bool hidden)
    {
        canvas.SetPage(hidden ? HiddenPage : MainPage);
    }

    private void LoadTextures()
    {
        texBackdrop = canvas.LoadImage(UiArt.Solid(0x0A, 0x0F, 0x1A, 236));
        texPanel = canvas.LoadImage(UiArt.VerticalGradient(0x16, 0x20, 0x33, 240, 0x0F, 0x16, 0x25, 244));
        texCard = canvas.LoadImage(UiArt.VerticalGradient(0x1E, 0x2A, 0x42, 238, 0x15, 0x1E, 0x31, 242));
        texHeader = canvas.LoadImage(UiArt.HeaderBand());
        texGold = canvas.LoadImage(UiArt.Solid(0xB8, 0x92, 0x4B, 255));
        texGoldBright = canvas.LoadImage(UiArt.Solid(0xF0, 0xCA, 0x72, 255));
        texBorderDim = canvas.LoadImage(UiArt.Solid(0x47, 0x56, 0x73, 235));
        texFallbackPortrait = canvas.LoadImage(UiArt.FallbackPortrait());

        texBadgePregnant = canvas.LoadImage(UiArt.Pill(0x8C, 0x27, 0x32, 0xE6, 0x8E, 0x7A));
        texBadgeBorn = canvas.LoadImage(UiArt.Pill(0x1F, 0x6A, 0x5B, 0x76, 0xCF, 0xB6));
        texBadgeReady = canvas.LoadImage(UiArt.Pill(0x1E, 0x49, 0x78, 0x7E, 0xB4, 0xE6));
        texBadgeOffSlot = canvas.LoadImage(UiArt.Pill(0x4A, 0x3E, 0x2B, 0xC4, 0xA2, 0x63));
        texBadgeUnknown = canvas.LoadImage(UiArt.Pill(0x3D, 0x3E, 0x48, 0x9B, 0x9E, 0xAE));
    }

    private void BuildBackdropAndPanels()
    {
        // Full-screen translucent navy backdrop with exact cutouts for every Layer 6 button.
        UiArt.AddCutoutFill(canvas, texBackdrop, new Rect(0, 0, UiArt.ScreenWidth, UiArt.ScreenHeight),
            ButtonHoles, MainPage);

        Rect[] panels =
        [
            new(32, 24, 1856, 128),  // Summary bar
            new(32, 172, 900, 876),  // Spouse list
            new(952, 172, 936, 396), // Children info
            new(952, 586, 936, 462), // Pregnancy slots & swap
        ];
        foreach (var p in panels)
        {
            UiArt.AddCutoutFill(canvas, texPanel, p, ButtonHoles, MainPage);
            UiArt.AddBoxBorder(canvas, texGold, p, 2, MainPage);
        }

        canvas.Image(texHeader, 32, 24, 1856, 36, MainPage);
        canvas.Image(texHeader, 32, 172, 900, 44, MainPage);
        canvas.Image(texHeader, 952, 172, 936, 44, MainPage);
        canvas.Image(texHeader, 952, 586, 936, 44, MainPage);

        Rect swapBox = new(972, 888, 598, 144);
        UiArt.AddCutoutFill(canvas, texCard, swapBox, ButtonHoles, MainPage);
        UiArt.AddBoxBorder(canvas, texBorderDim, swapBox, 2, MainPage);
    }

    private void BuildButtonFrames()
    {
        // Decorative antique-gold perimeter strictly outside each uncovered Layer 6 button hole.
        foreach (var b in Buttons)
        {
            Rect outer = new(b.Bounds.X - 2, b.Bounds.Y - 2, b.Bounds.Width + 4, b.Bounds.Height + 4);
            UiArt.AddBoxBorder(canvas, b.Action == BtnSwapConfirm ? texGoldBright : texGold, outer, 2, MainPage);
        }
    }

    private void BuildSummaryBar()
    {
        canvas.Text("가족정보 및 임신 슬롯  |  v0.2.0", 52, 26, 700, 32, 19, MainPage, PalGold);
        canvas.Text("원본 게임 혼인 관계 미변경 · 읽기/검증 기반 슬롯 관리", 1360, 26, 506, 32, 15, MainPage, PalWhite);

        heroPortraitNode = canvas.Image(texFallbackPortrait, 52, 66, 76, 76, MainPage);
        UiArt.AddBoxBorder(canvas, texGold, new Rect(50, 64, 80, 80), 2, MainPage);

        heroNameNode = canvas.Text("-", 144, 68, 344, 36, 26, MainPage, PalGold);
        heroSubNode = canvas.Text("-", 144, 108, 344, 28, 17, MainPage, PalWhite);

        AddKpiBox(508, 68, 220, 72, "전체 배우자", out kpiSpouseNode);
        AddKpiBox(746, 68, 220, 72, "전체 자녀", out kpiChildNode);
        AddKpiBox(984, 68, 262, 72, "사용 중 임신 슬롯", out kpiSlotNode);
    }

    private void AddKpiBox(int x, int y, int w, int h, string label, out int valueNode)
    {
        var r = new Rect(x, y, w, h);
        canvas.Image(texCard, r.X, r.Y, r.Width, r.Height, MainPage);
        UiArt.AddBoxBorder(canvas, texBorderDim, r, 1, MainPage);
        canvas.Text(label, x + 8, y + 8, w - 16, 22, 15 | 0x100, MainPage, PalGold);
        valueNode = canvas.Text("-", x + 8, y + 32, w - 16, 34, 26 | 0x100, MainPage, PalWhite);
    }

    private void BuildSpousePanel()
    {
        spouseHeaderNode = canvas.Text("배우자 목록", 52, 176, 860, 36, 21, MainPage, PalGold);

        for (int i = 0; i < SpousesPerPage; i++)
        {
            int cardY = 230 + i * 184;
            var cardRect = new Rect(48, cardY, 868, 170);
            UiArt.AddCutoutFill(canvas, texCard, cardRect, ButtonHoles, MainPage);

            var w = new SpouseWidgets
            {
                BaseBorder = UiArt.AddBoxBorder(canvas, texBorderDim, cardRect, 2, MainPage),
                SelectedBorder = UiArt.AddBoxBorder(canvas, texGoldBright, cardRect, 3, MainPage),
                Portrait = canvas.Image(texFallbackPortrait, 64, cardY + 23, 124, 124, MainPage),
                Name = canvas.Text("", 204, cardY + 14, 520, 36, 23, MainPage, PalGold),
                Meta = canvas.Text("", 204, cardY + 54, 520, 30, 17, MainPage, PalWhite),
                Children = canvas.Text("", 204, cardY + 88, 520, 30, 17, MainPage, PalWhite),
                BadgeBg = canvas.Image(texBadgeOffSlot, 204, cardY + 125, 148, 30, MainPage),
                BadgeText = canvas.Text("", 204, cardY + 126, 148, 28, 15 | 0x100, MainPage, PalWhite),
                StateText = canvas.Text("", 364, cardY + 126, 360, 28, 16, MainPage, PalWhite),
            };
            SetNodesVisible(w.SelectedBorder, false);
            spouseWidgets[i] = w;
        }

        spouseEmptyNode = canvas.Text("등록된 배우자가 없습니다.", 64, 560, 836, 48, 22 | 0x100, MainPage, PalWhite);
        canvas.SetVisible(spouseEmptyNode, false);

        spousePageNode = canvas.Text("1 / 1", 252, 974, 496, 50, 20 | 0x100, MainPage, PalGold);
    }

    private void BuildChildPanel()
    {
        childHeaderNode = canvas.Text("자녀 정보", 972, 176, 896, 36, 21, MainPage, PalGold);
        childSubCountNode = canvas.Text("", 1222, 226, 244, 46, 17 | 0x100, MainPage, PalWhite);
        childPageNode = canvas.Text("1 / 1", 1612, 226, 108, 46, 18 | 0x100, MainPage, PalGold);

        for (int j = 0; j < ChildrenPerPage; j++)
        {
            int cardX = 972 + j * 304;
            var cardRect = new Rect(cardX, 286, 286, 266);
            int fill = canvas.Image(texCard, cardRect.X, cardRect.Y, cardRect.Width, cardRect.Height, MainPage);

            var w = new ChildWidgets
            {
                CardFill = fill,
                Border = UiArt.AddBoxBorder(canvas, texBorderDim, cardRect, 2, MainPage),
                Portrait = canvas.Image(texFallbackPortrait, cardX + 93, 298, 100, 100, MainPage),
                Name = canvas.Text("", cardX + 8, 404, 270, 30, 20 | 0x100, MainPage, PalGold),
                BirthAge = canvas.Text("", cardX + 8, 436, 270, 26, 15 | 0x100, MainPage, PalWhite),
                AppearDeath = canvas.Text("", cardX + 8, 464, 270, 26, 15 | 0x100, MainPage, PalWhite),
                Parent = canvas.Text("", cardX + 8, 492, 270, 26, 15 | 0x100, MainPage, PalWhite),
                NoteNeutral = canvas.Text("", cardX + 8, 520, 270, 24, 14 | 0x100, MainPage, PalGood),
                NoteWarn = canvas.Text("", cardX + 8, 520, 270, 24, 14 | 0x100, MainPage, PalWarn),
            };
            childWidgets[j] = w;
        }

        childEmptyNode = canvas.Text("표시할 자녀가 없습니다.", 972, 392, 896, 48, 22 | 0x100, MainPage, PalWhite);
        canvas.SetVisible(childEmptyNode, false);
    }

    private void BuildSlotAndSwapPanel()
    {
        canvas.Text("임신 슬롯 (기본 3슬롯) 및 슬롯 교체", 972, 590, 896, 36, 21, MainPage, PalGold);

        for (int k = 0; k < SlotCount; k++)
        {
            int cardX = 972 + k * 304;
            var cardRect = new Rect(cardX, 642, 286, 232);
            UiArt.AddCutoutFill(canvas, texCard, cardRect, ButtonHoles, MainPage);

            var w = new SlotWidgets
            {
                BaseBorder = UiArt.AddBoxBorder(canvas, texBorderDim, cardRect, 2, MainPage),
                TargetBorder = UiArt.AddBoxBorder(canvas, texGoldBright, cardRect, 3, MainPage),
                Title = canvas.Text($"슬롯 {k + 1}", cardX + 12, 648, 124, 28, 18, MainPage, PalGold),
                BadgeBg = canvas.Image(texBadgeUnknown, cardX + 148, 647, 126, 28, MainPage),
                BadgeText = canvas.Text("", cardX + 148, 648, 126, 26, 14 | 0x100, MainPage, PalWhite),
                Portrait = canvas.Image(texFallbackPortrait, cardX + 12, 684, 80, 80, MainPage),
                SpouseName = canvas.Text("", cardX + 102, 684, 172, 28, 19, MainPage, PalWhite),
                State = canvas.Text("", cardX + 102, 714, 172, 24, 16, MainPage, PalWhite),
                Chance = canvas.Text("", cardX + 102, 740, 172, 24, 15, MainPage, PalWhite),
                Child = canvas.Text("", cardX + 12, 774, 262, 26, 15, MainPage, PalWhite),
            };
            SetNodesVisible(w.TargetBorder, false);
            slotWidgets[k] = w;
        }

        swapHintNode = canvas.Text("", 988, 896, 566, 28, 16, MainPage, PalGold);
        swapPreviewNode = canvas.Text("", 988, 928, 566, 36, 19, MainPage, PalWhite);
        statusNeutralNode = canvas.Text("", 988, 968, 566, 56, 16, MainPage, PalWhite);
        statusGoodNode = canvas.Text("", 988, 968, 566, 56, 16, MainPage, PalGood);
        statusWarnNode = canvas.Text("", 988, 968, 566, 56, 16, MainPage, PalWarn);
    }

    public void Render(ViewState state)
    {
        RenderSummary(state);
        RenderSpouses(state);
        RenderChildren(state);
        RenderSlotsAndSwap(state);
        UpdateButtons(state);
    }

    private void RenderSummary(ViewState state)
    {
        if (state.Hero is { } hero)
        {
            SetPortrait(heroPortraitNode, hero.Face, hero.Id);
            canvas.SetText(heroNameNode, Trim(hero.Name, 16));
            canvas.SetText(heroSubNode, $"ID {hero.Id}  ·  {hero.Age}  ·  {hero.Birth}년생");
        }
        else
        {
            canvas.SetImage(heroPortraitNode, texFallbackPortrait);
            canvas.SetText(heroNameNode, "주인공 확인 불가");
            canvas.SetText(heroSubNode, "세이브를 불러온 뒤 새로고침하십시오");
        }

        canvas.SetText(kpiSpouseNode, $"{state.TotalSpouses}명");
        canvas.SetText(kpiChildNode, $"{state.TotalChildren}명");
        canvas.SetText(kpiSlotNode, state.HasSlots ? $"{state.ActiveSlots} / {SlotCount}" : "미확인");
    }

    private void RenderSpouses(ViewState state)
    {
        canvas.SetText(spouseHeaderNode,
            $"배우자 목록  ({state.TotalSpouses}명)  ·  {state.SpousePage + 1} / {state.SpousePages}쪽");
        canvas.SetText(spousePageNode, $"{state.SpousePage + 1} / {state.SpousePages} 쪽  (총 {state.TotalSpouses}명)");

        bool hasAny = state.VisibleSpouses.Length > 0;
        canvas.SetVisible(spouseEmptyNode, !hasAny);

        for (int i = 0; i < SpousesPerPage; i++)
        {
            var w = spouseWidgets[i];
            if (i >= state.VisibleSpouses.Length)
            {
                SetNodesVisible(w.BaseBorder, false);
                SetNodesVisible(w.SelectedBorder, false);
                canvas.SetVisible(w.Portrait, false);
                canvas.SetVisible(w.Name, false);
                canvas.SetVisible(w.Meta, false);
                canvas.SetVisible(w.Children, false);
                canvas.SetVisible(w.BadgeBg, false);
                canvas.SetVisible(w.BadgeText, false);
                canvas.SetVisible(w.StateText, false);
                continue;
            }

            var data = state.VisibleSpouses[i];
            SetNodesVisible(w.BaseBorder, !data.Selected);
            SetNodesVisible(w.SelectedBorder, data.Selected);
            canvas.SetVisible(w.Portrait, true);
            SetPortrait(w.Portrait, data.Info.Face, data.Info.Id);

            string marker = data.Selected ? "▶ " : "";
            canvas.SetVisible(w.Name, true);
            canvas.SetText(w.Name, Trim($"{marker}{data.Info.Name}  (ID {data.Info.Id})", 28));
            canvas.SetVisible(w.Meta, true);
            canvas.SetText(w.Meta, $"{data.Info.Age}  ·  친밀도 {data.Info.Intimacy}  ·  {data.Info.Birth}년생");
            canvas.SetVisible(w.Children, true);
            canvas.SetText(w.Children, Trim($"자녀 {data.ChildCount}명: {data.ChildSummary}", 34));

            canvas.SetVisible(w.BadgeBg, true);
            canvas.SetImage(w.BadgeBg, BadgeTexture(data.BadgeKind));
            canvas.SetVisible(w.BadgeText, true);
            canvas.SetText(w.BadgeText, data.SlotBadge);

            canvas.SetVisible(w.StateText, true);
            canvas.SetText(w.StateText, Trim(data.StateText, 24));
        }
    }

    private void RenderChildren(ViewState state)
    {
        canvas.SetText(childHeaderNode, Trim(state.ChildHeader, 44));
        canvas.SetText(childSubCountNode, state.ChildSubCount);
        canvas.SetText(childPageNode, $"{state.ChildPage + 1} / {state.ChildPages}");

        bool hasAny = state.VisibleChildren.Length > 0;
        canvas.SetVisible(childEmptyNode, !hasAny);

        for (int j = 0; j < ChildrenPerPage; j++)
        {
            var w = childWidgets[j];
            if (j >= state.VisibleChildren.Length)
            {
                canvas.SetVisible(w.CardFill, false);
                SetNodesVisible(w.Border, false);
                canvas.SetVisible(w.Portrait, false);
                canvas.SetVisible(w.Name, false);
                canvas.SetVisible(w.BirthAge, false);
                canvas.SetVisible(w.AppearDeath, false);
                canvas.SetVisible(w.Parent, false);
                canvas.SetVisible(w.NoteNeutral, false);
                canvas.SetVisible(w.NoteWarn, false);
                continue;
            }

            var c = state.VisibleChildren[j];
            canvas.SetVisible(w.CardFill, true);
            SetNodesVisible(w.Border, true);
            canvas.SetVisible(w.Portrait, true);
            SetPortrait(w.Portrait, c.Info.Face, c.Info.Id);

            canvas.SetVisible(w.Name, true);
            canvas.SetText(w.Name, Trim(c.Info.Name, 14));
            canvas.SetVisible(w.BirthAge, true);
            canvas.SetText(w.BirthAge, $"ID {c.Info.Id}  ·  {c.Person.Birth}년생 ({c.Info.Age})");
            canvas.SetVisible(w.AppearDeath, true);
            canvas.SetText(w.AppearDeath, $"등장 {c.Person.Appearance}년  ·  사망 {c.Person.Death}년");
            canvas.SetVisible(w.Parent, true);
            canvas.SetText(w.Parent, Trim($"타측 부모: {c.OtherParentName}", 18));

            bool isWarn = c.StatusPalette == PalWarn;
            canvas.SetVisible(w.NoteNeutral, !isWarn);
            canvas.SetVisible(w.NoteWarn, isWarn);
            canvas.SetText(isWarn ? w.NoteWarn : w.NoteNeutral, Trim(c.StatusNote, 20));
        }
    }

    private void RenderSlotsAndSwap(ViewState state)
    {
        for (int k = 0; k < SlotCount; k++)
        {
            var w = slotWidgets[k];
            var slot = state.Slots[k];

            SetNodesVisible(w.BaseBorder, !slot.IsPendingTarget);
            SetNodesVisible(w.TargetBorder, slot.IsPendingTarget);

            if (!slot.Available)
            {
                canvas.SetImage(w.BadgeBg, texBadgeUnknown);
                canvas.SetText(w.BadgeText, "확인 불가");
                canvas.SetImage(w.Portrait, texFallbackPortrait);
                canvas.SetText(w.SpouseName, "슬롯 조회 실패");
                canvas.SetText(w.State, "상태: 미확인");
                canvas.SetText(w.Chance, "가능성: -  ·  잔여: -");
                canvas.SetText(w.Child, "자녀: -");
                continue;
            }

            int badgeKind = slot.State switch
            {
                "임신 중" => BadgePregnant,
                "출산 완료" => BadgeBorn,
                "비임신" => slot.Swappable ? BadgeReady : BadgeUnknown,
                _ => BadgeUnknown,
            };
            string badgeLabel = slot.Swappable ? "교체 가능" : slot.State == "미확인" ? "미확인" : "교체 불가";
            canvas.SetImage(w.BadgeBg, BadgeTexture(badgeKind));
            canvas.SetText(w.BadgeText, badgeLabel);

            if (slot.SpouseId != 0)
                SetPortrait(w.Portrait, slot.SpouseFace, slot.SpouseId);
            else
                canvas.SetImage(w.Portrait, texFallbackPortrait);

            canvas.SetText(w.SpouseName, Trim(slot.SpouseName, 11));
            canvas.SetText(w.State, $"상태: {slot.State}");
            canvas.SetText(w.Chance, $"가능성 {slot.Chance} · {slot.Months}");
            canvas.SetText(w.Child, Trim(slot.ChildText, 20));
        }

        canvas.SetText(swapHintNode, Trim(state.SwapHint, 42));
        canvas.SetText(swapPreviewNode, Trim(state.SwapPreview, 40));

        string msg = Trim(state.StatusText, 68);
        canvas.SetVisible(statusNeutralNode, state.StatusKind == StatusNeutral);
        canvas.SetVisible(statusGoodNode, state.StatusKind == StatusSuccess);
        canvas.SetVisible(statusWarnNode, state.StatusKind == StatusError);
        int activeStatusNode = state.StatusKind switch
        {
            StatusSuccess => statusGoodNode,
            StatusError => statusWarnNode,
            _ => statusNeutralNode,
        };
        canvas.SetText(activeStatusNode, msg);
    }

    private void UpdateButtons(ViewState state)
    {
        foreach (var b in Buttons)
        {
            string label = ResolveButtonLabel(b.Action, state);
            try
            {
                form.SetRow(new UiRow(b.Action, label, "", Height: 34, Enabled: true));
            }
            catch (EngineCallException)
            {
            }
        }
    }

    private static string ResolveButtonLabel(int action, ViewState state)
    {
        return action switch
        {
            BtnRefresh => "새로고침",
            BtnRoster => "원작 무장일람",
            BtnClose => "닫기",
            BtnSpousePrev => state.SpousePage > 0 ? "◀ 이전 배우자" : "이전 (첫쪽)",
            BtnSpouseNext => state.SpousePage + 1 < state.SpousePages ? "다음 배우자 ▶" : "다음 (끝쪽)",
            BtnChildMode => state.AllChildrenMode ? "배우자 자녀 보기" : "전체 자녀 보기",
            BtnChildPrev => state.ChildPage > 0 ? "◀ 이전" : "이전",
            BtnChildNext => state.ChildPage + 1 < state.ChildPages ? "다음 ▶" : "다음",
            >= BtnSpouseBase and < BtnSpouseBase + SpousesPerPage => ResolveSpouseButton(action - BtnSpouseBase, state),
            >= BtnSlotBase and < BtnSlotBase + SlotCount => ResolveSlotButton(action - BtnSlotBase, state),
            BtnSwapConfirm => state.HasPendingSwap ? "교체 실행 ▶" : "교체 확인",
            BtnSwapCancel => state.HasPendingSwap ? "선택 취소" : "취소",
            _ => "",
        };
    }

    private static string ResolveSpouseButton(int idx, ViewState state)
    {
        if (idx >= state.VisibleSpouses.Length)
            return "-";
        return state.VisibleSpouses[idx].Selected ? "▶ 선택됨" : "선택";
    }

    private static string ResolveSlotButton(int idx, ViewState state)
    {
        var slot = state.Slots[idx];
        if (!slot.Available)
            return $"슬롯 {idx + 1} (불가)";
        if (slot.IsPendingTarget)
            return $"▶ 슬롯 {idx + 1} 대상";
        return slot.Swappable ? $"슬롯 {idx + 1} 선택" : $"슬롯 {idx + 1} (잠금)";
    }

    private void SetPortrait(int node, ushort face, ushort officerId)
    {
        canvas.SetImage(node, ResolvePortraitHandle(face, officerId));
    }

    private int ResolvePortraitHandle(ushort face, ushort officerId)
    {
        int key = face != 0 && face != 0xFFFF ? face : (0x10000 | officerId);
        if (key == 0 || key == 0x10000)
            return texFallbackPortrait;

        if (portraitHandles.TryGetValue(key, out int existing))
            return existing;

        if (portraitHandles.Count >= MaxCanvasPortraits)
            return texFallbackPortrait;

        int loaded = texFallbackPortrait;
        try
        {
            byte[] g1t = portraits.LoadPortrait(gameDirectory, face, world, officerId);
            if (g1t.Length > 0 && UiArt.IsValidSingleG1T(g1t))
            {
                int id = canvas.LoadImage(g1t);
                if (id >= 0)
                    loaded = id;
            }
        }
        catch
        {
            loaded = texFallbackPortrait;
        }

        portraitHandles[key] = loaded;
        return loaded;
    }

    private int BadgeTexture(int kind) => kind switch
    {
        BadgePregnant => texBadgePregnant,
        BadgeBorn => texBadgeBorn,
        BadgeReady => texBadgeReady,
        BadgeOffSlot => texBadgeOffSlot,
        _ => texBadgeUnknown,
    };

    private void SetNodesVisible(int[] nodes, bool visible)
    {
        for (int i = 0; i < nodes.Length; i++)
            canvas.SetVisible(nodes[i], visible);
    }

    private static string Trim(string text, int maxChars)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        return text.Length <= maxChars ? text : text[..(maxChars - 1)] + "…";
    }
}
