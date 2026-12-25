using S8.Scripting;
using static S8FamilyInfo.FamilyMemory;

namespace S8FamilyInfo;

public sealed class FamilyMod : ScriptMod
{
    private UiScene? scene;
    private DialogComponent? form;
    private Snapshot? snapshot;
    private SwapRequest? pending;
    private int spousePage, childPage;
    private string status = "";
    private bool writesLocked;
    private ulong lockedSession;

    protected override void OnLoad() => AddMenu(MenuSurface.Function, "가족정보 및 임신 슬롯", Open);

    private void Open()
    {
        if (scene != null) return;
        spousePage = childPage = 0;
        pending = null;
        Refresh();
        scene = new UiScene();
        try
        {
            form = scene.Create("FamilyInfo");
            form.Clicked = Click;
            form.Show(DialogKind.Form, "가족정보 및 임신 슬롯", Rows(),
                caption: "배우자를 선택하고 슬롯을 누른 뒤 교체 확인을 누르십시오.");
        }
        catch
        {
            Cleanup();
            throw;
        }
    }
    private void Refresh()
    {
        pending = null;
        snapshot = null;
        try
        {
            if (writesLocked && World.SessionId != lockedSession) writesLocked = false;
            snapshot = new FamilyMemory(World).Capture();
            spousePage = Math.Clamp(spousePage, 0, Math.Max(0, snapshot.Spouses.Length - 1));
            childPage = 0;
            status = snapshot.Slots is null ? $"임신 테이블 확인 실패: {snapshot.SlotError}" : "조회 완료";
        }
        catch (Exception e)
        {
            status = $"조회 실패: {e.Message}";
        }
        if (writesLocked) status = "이 판의 쓰기 차단: 이전 원복 확인 실패";
        Log(status);
    }
    private Person? Selected => snapshot is { } s && spousePage >= 0 && spousePage < s.Spouses.Length
        ? s.Spouses[spousePage] : null;
    private string Name(ushort id)
    {
        if (id == 0) return "없음";
        try
        {
            var name = World.TryGetOfficer(id)?.GetComponent<OfficerComponent>()?.Name;
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        catch { /* unborn or absent officer: preserve the ID */ }
        return $"ID {id}";
    }
    private string OfficerInfo(Person p)
    {
        string age = "미확인";
        var year = World.Date?.Year;
        if (year.HasValue && p.Birth > 0 && year.Value >= p.Birth) age = $"{year.Value - p.Birth}세";
        string affinity = "미확인";
        try
        {
            var hero = World.PlayerOfficer;
            var spouse = World.Officer(p.Id);
            affinity = $"{hero.Intimacy(spouse)}";
        }
        catch { }
        return $"{Name(p.Id)} (ID {p.Id}) / {age} / 친밀 {affinity}";
    }
    private string SlotText(Slot slot)
    {
        string person = Name(slot.SpouseId);
        string months = slot.Flag == 1 && slot.Months is >= 1 and <= 12 ? $"{slot.Months}개월" : "-";
        string child = slot.ChildId != 0 ? $" / 자녀 {Name(slot.ChildId)}" : "";
        return $"{person} / {slot.State} / 가능성 {slot.Chance} / 출산 {months}{child}";
    }
    private List<UiRow> Rows()
    {
        var s = snapshot;
        var p = Selected;
        Person[] children = s is not null && p is not null ? ChildrenOf(s, p) : [];
        int childPages = Math.Max(1, (children.Length + 1) / 2);
        childPage = Math.Clamp(childPage, 0, childPages - 1);
        string childText = s is null || p is null ? "확인 불가" : children.Length == 0 ? "없음" :
            string.Join(" / ", children.Skip(childPage * 2).Take(2).Select(c => $"{Name(c.Id)}({c.Birth}년생, ID {c.Id})"));
        string occupancy = p is null || s?.Slots is null ? "확인 불가" :
            string.Join(", ", s.Slots.Where(x => x.SpouseId == p.Id).Select(x => $"{x.Index + 1}번"));
        if (occupancy == "") occupancy = "슬롯 밖 (등록 필요)";
        var rows = new List<UiRow>
        {
            new(1, "배우자", s is null ? "확인 불가" : $"{Name(s.Hero.Id)} / 총 {s.Spouses.Length}명 / { (p is null ? 0 : spousePage + 1) } / {s.Spouses.Length}", Enabled:false),
            new(2, "이전 배우자", "이전"),
            new(3, "다음 배우자", "다음"),
            new(4, "선택 배우자", p is null ? "-" : OfficerInfo(p), Enabled:false),
            new(5, "임신 슬롯", occupancy, Enabled:false),
            new(6, "자녀 / 다음 쪽", $"{children.Length}명 ({childPage + 1}/{childPages})  {childText}"),
        };
        for (int i = 0; i < 3; i++)
            rows.Add(new UiRow(10 + i, $"슬롯 {i + 1} 선택", s?.Slots is { Length: 3 } slots ? SlotText(slots[i]) : "확인 불가"));
        rows.Add(new UiRow(20, "교체 확인", pending is { } q ? $"{q.Index + 1}번 -> {Name(q.NewId)} (가능성 0%로 초기화)" : "슬롯을 먼저 선택"));
        rows.Add(new UiRow(21, "새로고침 / 선택취소", "다시 읽기"));
        rows.Add(new UiRow(22, "상태", status.Length > 112 ? status[..112] : status, Enabled:false));
        return rows;
    }
    private void Redraw()
    {
        if (form == null) return;
        foreach (var row in Rows()) form.SetRow(row);
    }
    private void Click(int action)
    {
        try
        {
            if (action == 21) Refresh();
            else if (action is 2 or 3)
            {
                pending = null;
                spousePage = Math.Clamp(spousePage + (action == 2 ? -1 : 1), 0, Math.Max(0, (snapshot?.Spouses.Length ?? 0) - 1));
                childPage = 0;
            }
            else if (action == 6)
            {
                if (snapshot is { } s && Selected is { } p)
                    childPage = (childPage + 1) % Math.Max(1, (ChildrenOf(s, p).Length + 1) / 2);
            }
            else if (action is >= 10 and <= 12)
            {
                pending = null;
                if (writesLocked) throw new InvalidOperationException("이 판은 쓰기가 차단되어 있습니다.");
                if (snapshot is not { } s || Selected is not { } p) throw new InvalidOperationException("배우자 또는 슬롯 확인 불가");
                pending = PrepareSwap(s, action - 10, p);
                status = $"슬롯 {action - 9}: {Name(s.Slots![action - 10].SpouseId)} -> {Name(p.Id)} / 교체 확인을 누르십시오";
            }
            else if (action == 20)
            {
                var request = pending;
                pending = null;
                if (writesLocked) throw new InvalidOperationException("이 판은 쓰기가 차단되어 있습니다.");
                if (request is null) throw new InvalidOperationException("교체할 슬롯을 먼저 선택하십시오");
                new FamilyMemory(World).ApplySwap(request);
                Refresh();
                status = snapshot?.Slots is null ? "교체 기록 검증 완료 / 화면 재조회 실패" : "교체 완료 (기존 혼인 관계 유지, 가능성 0%)";
                Log(status);
            }
        }
        catch (Exception e)
        {
            pending = null;
            status = e.Message;
            if (status.Contains("원복 확인 불가", StringComparison.Ordinal))
            {
                writesLocked = true;
                lockedSession = World.SessionId;
                snapshot = null;
            }
            else if (action == 20)
            {
                // Never leave an actionable stale snapshot after a failed confirmation.
                string failure = status;
                Refresh();
                status = failure;
            }
            Log(status);
        }
        Redraw();
    }
    private void Log(string message)
    {
        try { File.AppendAllText(Path.Combine(Context.ModDirectory, "family-info.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}\n"); }
        catch { }
    }
    private void Cleanup()
    {
        var old = scene;
        scene = null;
        form = null;
        snapshot = null;
        pending = null;
        old?.Dispose();
    }
    protected override void OnUiClosed() => Cleanup();
    protected override void OnUnload() => Cleanup();
}
