using System.Buffers.Binary;
using S8.Scripting;

namespace S8FamilyInfo;

// Layouts from S8RPKCheats at 55601517 and S8ModManager at 30d04c2f.
// No process-wide scans, hooks, code patches, or changes to marriage relations.
internal sealed class FamilyMemory(GameWorld world)
{
    const uint RootRva = 0x2E98BC8, RosterRootRva = 0x34C8630;
    const uint ExpectedBuild = 0x69A67ED1;
    const int OfficerStride = 0x3D0, OfficerCount = 5102;
    const int RelationStride = 0x40, RelationCount = 3000;
    const int PregnancyOffset = 0x5B40, PregnancyStride = 0x28;
    const ulong PointerMask = 0x0000FFFFFFFFFFFFUL;
    internal sealed record Person(ushort Id, ulong Address, ushort Birth, ushort Appearance,
        ushort Death, ulong Father, ulong Mother, ushort Face);
    internal sealed record Slot(int Index, ushort SpouseId, ushort ChildId, byte[] Raw)
    {
        public byte Cooldown => Raw[8];
        public byte Flag => Raw[9];
        public byte Months => Raw[10];
        public ulong ChildPointer => U64(Raw, 0x10);
        public bool Swappable => Flag == 0 && Months == 0 && ChildPointer == 0;
        public string State => Flag == 1 && Months is >= 1 and <= 12 && ChildPointer == 0 ? "임신 중" :
            Flag == 1 && Months == 0 && ChildId != 0 ? "출산 완료" :
            Swappable ? "비임신" : "미확인";
        public string Chance => Flag == 0 ? $"{100 - Cooldown}%" : "-";
    }
    internal sealed record Snapshot(ulong Session, ulong Root, ulong Roster, ulong Relations,
        Person Hero, Person[] Spouses, Person[] Children, Slot[]? Slots, string SlotError);
    internal sealed record SwapRequest(ulong Session, ulong Root, ulong Roster, ulong Relations,
        ushort HeroId, int Index, ushort NewId, ulong NewAddress, byte[] ExpectedTable);
    internal sealed record OfficerFamily(ulong Session, Person Target, bool IsProtagonist,
        Person? Father, Person? Mother, Person[] Siblings, Person[] Spouses, bool SpousesVerified,
        string SpouseError, Person[] Children, Slot[]? Slots, string SlotError,
        IReadOnlyDictionary<ulong, Person> RelatedParents);

    static ulong U64(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt64LittleEndian(b[at..]);
    static ushort U16(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
    static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
    static ulong Norm(ulong p) => p & PointerMask;
    static void Require(bool condition, string text)
    {
        if (!condition) throw new InvalidOperationException(text);
    }
    static T Read<T>(ulong address, ulong session) where T : unmanaged =>
        MemoryAccess.Read<T>(new MemoryReference(address, session));
    static byte[] ReadBytes(ulong address, int size, ulong session)
    {
        var data = new byte[size];
        for (int at = 0; at < size;)
        {
            int n = Math.Min(65536, size - at);
            MemoryAccess.Read(new MemoryReference(checked(address + (ulong)at), session), data.AsSpan(at, n));
            at += n;
        }
        return data;
    }
    static ulong Ptr(ulong address, ulong session)
    {
        ulong p = Read<ulong>(address, session);
        Require(p > 0x10000 && p == Norm(p), "포인터 검증 실패");
        return p;
    }
    static void VerifyBuild(ulong module, ulong session)
    {
        var dos = ReadBytes(module, 64, session);
        Require(U16(dos, 0) == 0x5A4D, "게임 PE 헤더 오류");
        uint off = U32(dos, 0x3C);
        Require(off is >= 64 and <= 0x100000, "게임 PE 위치 오류");
        var pe = ReadBytes(module + off, 24, session);
        Require(U32(pe, 0) == 0x4550 && U16(pe, 4) == 0x8664 && U32(pe, 8) == ExpectedBuild,
            "지원하지 않는 게임 빌드");
    }
    static ulong ResolveRoster(ulong module, ulong session)
    {
        ulong p = Ptr(module + RosterRootRva, session);
        foreach (uint off in new uint[] { 0x48, 0x8, 0x10, 0, 0x8 }) p = Ptr(p + off, session);
        Require(Read<ushort>(p + 8, session) == 1, "무장 배열 시작 ID 검증 실패");
        return p;
    }
    static bool IsRosterPointer(ulong p, ulong roster) => p >= roster &&
        p - roster < (ulong)OfficerCount * OfficerStride && (p - roster) % OfficerStride == 0;

    static Dictionary<ulong, Person> ReadRoster(ulong roster, ulong session)
    {
        // One bounded snapshot; chunked to the SDK's 64 KiB maximum, not 5102 API round trips.
        var raw = ReadBytes(roster, OfficerCount * OfficerStride, session);
        var people = new Dictionary<ulong, Person>();
        for (int i = 0; i < OfficerCount; i++)
        {
            int o = i * OfficerStride;
            ushort id = U16(raw, o + 8);
            if (id is < 1 or > OfficerCount) continue;
            ulong p = roster + (ulong)o;
            people.Add(p, new Person(id, p, U16(raw, o + 0x34), U16(raw, o + 0x32),
                U16(raw, o + 0x36), Norm(U64(raw, o + 0x48)), Norm(U64(raw, o + 0x50)),
                U16(raw, o + 0x2E)));
        }
        return people;
    }
    static int ScoreRelations(byte[] raw, ulong roster)
    {
        int valid = 0, invalid = 0;
        for (int i = 0; i < 128; i++)
        {
            int o = i * RelationStride;
            int kind = raw[o + 8];
            if (kind == 0) continue;
            if (kind is < 1 or > 4 || !IsRosterPointer(U64(raw, o + 0x10), roster) ||
                !IsRosterPointer(U64(raw, o + 0x18), roster))
            {
                if (++invalid > 3) return -1;
            }
            else valid++;
        }
        return valid;
    }
    static (ulong Address, byte[] Raw) ResolveRelations(ulong root, ulong roster, ulong session)
    {
        foreach (uint offset in new uint[] { 0x57AE38, 0x462BA8 })
        {
            ulong ptr;
            try { ptr = Ptr(root + offset, session); } catch { continue; }
            foreach (uint bias in new uint[] { 0x80, 0xC0 })
            {
                if (ptr <= 0x10000 + bias) continue;
                try
                {
                    ulong address = ptr - bias;
                    var prefix = ReadBytes(address, 128 * RelationStride, session);
                    if (ScoreRelations(prefix, roster) < 1) continue;
                    var raw = ReadBytes(address, RelationCount * RelationStride, session);
                    if (!raw.AsSpan(0, prefix.Length).SequenceEqual(prefix)) continue;
                    return (address, raw);
                }
                catch { /* next known candidate; no unbounded fallback */ }
            }
        }
        throw new InvalidOperationException("관계 테이블 검증 실패 (관계가 없는 판도 포함)");
    }
    static Person[] FindSpouses(byte[] raw, Person hero, Dictionary<ulong, Person> people)
    {
        var result = new Dictionary<ushort, Person>();
        for (int i = 0; i < RelationCount; i++)
        {
            int o = i * RelationStride;
            if (raw[o + 8] != 2) continue;
            var members = new ulong[5];
            for (int j = 0; j < 5; j++) members[j] = U64(raw, o + 0x10 + j * 8);
            if (!members.Contains(hero.Address)) continue;
            foreach (ulong p in members)
            {
                if (p == 0 || p == hero.Address) continue;
                Require(people.TryGetValue(p, out var person) && person.Id != hero.Id,
                    "배우자 관계 포인터 검증 실패");
                if (result.TryGetValue(person!.Id, out var previous))
                    Require(previous.Address == p, "배우자 ID 중복");
                result[person.Id] = person;
            }
        }
        return result.Values.OrderBy(p => p.Id).ToArray();
    }
    static Slot[] ReadSlots(ulong root, ulong session, Dictionary<ulong, Person> people)
    {
        var raw = ReadBytes(root + PregnancyOffset, 3 * PregnancyStride, session);
        var slots = new Slot[3];
        for (int i = 0; i < 3; i++)
        {
            byte[] b = raw.AsSpan(i * PregnancyStride, PregnancyStride).ToArray();
            Require(b[8] <= 100 && b[9] <= 1 && b[10] <= 12, "임신 슬롯 범위 검증 실패");
            ulong p = Norm(U64(b, 0)), child = Norm(U64(b, 0x10));
            ushort spouseId = 0, childId = 0;
            if (p != 0)
            {
                Require(people.TryGetValue(p, out var spouse), "임신 슬롯 무장 포인터 검증 실패");
                spouseId = spouse!.Id;
            }
            if (U64(b, 0x10) != 0)
            {
                Require(people.TryGetValue(child, out var person), "임신 슬롯 자녀 포인터 검증 실패");
                childId = person!.Id;
            }
            slots[i] = new Slot(i, spouseId, childId, b);
        }
        return slots;
    }
    internal Snapshot Capture()
    {
        ulong session = world.SessionId;
        Require(session != 0, "세이브를 불러오십시오");
        ushort heroId = world.PlayerOfficer.Id;
        ulong module = (ulong)GameCode.ModuleBase.ToInt64();
        Require(module > 0x10000, "게임 모듈 확인 실패");
        VerifyBuild(module, session);
        ulong root = Ptr(module + RootRva, session);
        ulong liveHero = Ptr(root + 0xE0, session);
        Require(Read<ushort>(liveHero + 8, session) == heroId, "주인공 ID 교차 검증 실패");
        ulong roster = ResolveRoster(module, session);
        var people = ReadRoster(roster, session);
        var heroes = people.Values.Where(p => p.Id == heroId).ToArray();
        Require(heroes.Length == 1, "주인공 마스터 레코드 검증 실패");
        var hero = heroes[0];
        var (rel, raw) = ResolveRelations(root, roster, session);
        var spouses = FindSpouses(raw, hero, people);
        var children = people.Values.Where(p => p.Address != hero.Address &&
            (p.Father == hero.Address || p.Mother == hero.Address) &&
            p.Birth != 0 && p.Appearance >= p.Birth && p.Death >= p.Birth)
            .OrderBy(p => p.Id).ToArray();
        Slot[]? slots = null; string slotError = "";
        try { slots = ReadSlots(root, session, people); }
        catch (Exception e) { slotError = e.Message; }
        Require(world.SessionId == session && world.PlayerOfficer.Id == heroId &&
            Ptr(module + RootRva, session) == root && ResolveRoster(module, session) == roster &&
            Read<ushort>(Ptr(root + 0xE0, session) + 8, session) == heroId,
            "조회 중 판 또는 주인공이 변경됨");
        return new Snapshot(session, root, roster, rel, hero, spouses, children, slots, slotError);
    }
    internal OfficerFamily CaptureOfficerFamily(ushort officerId)
    {
        Require(officerId != 0, "대상 무장 ID 오류");
        ulong session = world.SessionId;
        Require(session != 0, "세이브를 불러오십시오");
        ulong module = (ulong)GameCode.ModuleBase.ToInt64();
        Require(module > 0x10000, "게임 모듈 확인 실패");
        VerifyBuild(module, session);
        ulong root = Ptr(module + RootRva, session);
        ulong roster = ResolveRoster(module, session);
        var people = ReadRoster(roster, session);
        var targets = people.Values.Where(p => p.Id == officerId).ToArray();
        Require(targets.Length == 1, "대상 무장 마스터 레코드 검증 실패");
        var target = targets[0];

        bool isProtagonist = false;
        try
        {
            ushort? playerId = world.Protagonist?.GetComponent<OfficerComponent>()?.Id;
            if (playerId == officerId)
            {
                ulong liveHero = Ptr(root + 0xE0, session);
                isProtagonist = Read<ushort>(liveHero + 8, session) == officerId;
            }
        }
        catch { isProtagonist = false; }

        Person? father = target.Father != 0 && people.TryGetValue(target.Father, out var f) && f.Address != target.Address
            ? f : null;
        Person? mother = target.Mother != 0 && people.TryGetValue(target.Mother, out var m) && m.Address != target.Address
            ? m : null;
        var siblings = people.Values.Where(p => p.Address != target.Address &&
            ((target.Father != 0 && p.Father == target.Father) ||
             (target.Mother != 0 && p.Mother == target.Mother)) &&
            p.Birth != 0 && p.Appearance >= p.Birth && p.Death >= p.Birth)
            .OrderBy(p => p.Id).ToArray();

        Person[] spouses = [];
        bool spousesVerified = false;
        string spouseError = "";
        try
        {
            var (_, raw) = ResolveRelations(root, roster, session);
            spouses = FindSpouses(raw, target, people);
            spousesVerified = true;
        }
        catch (Exception e) { spouseError = e.Message; }

        var children = people.Values.Where(p => p.Address != target.Address &&
            (p.Father == target.Address || p.Mother == target.Address) &&
            p.Birth != 0 && p.Appearance >= p.Birth && p.Death >= p.Birth)
            .OrderBy(p => p.Id).ToArray();

        Slot[]? slots = null;
        string slotError = "";
        if (isProtagonist)
        {
            try { slots = ReadSlots(root, session, people); }
            catch (Exception e) { slotError = e.Message; }
        }

        Require(world.SessionId == session && Ptr(module + RootRva, session) == root &&
            ResolveRoster(module, session) == roster, "조회 중 판이 변경됨");
        if (isProtagonist)
            Require(world.Protagonist?.GetComponent<OfficerComponent>()?.Id == officerId &&
                Read<ushort>(Ptr(root + 0xE0, session) + 8, session) == officerId,
                "조회 중 주인공이 변경됨");

        var relatedParents = new Dictionary<ulong, Person>
        {
            [target.Address] = target
        };
        if (father is not null) relatedParents[father.Address] = father;
        if (mother is not null) relatedParents[mother.Address] = mother;
        foreach (var sp in spouses) relatedParents[sp.Address] = sp;
        foreach (var ch in children)
        {
            if (ch.Father != 0 && people.TryGetValue(ch.Father, out var cf))
                relatedParents[cf.Address] = cf;
            if (ch.Mother != 0 && people.TryGetValue(ch.Mother, out var cm))
                relatedParents[cm.Address] = cm;
        }

        return new OfficerFamily(session, target, isProtagonist, father, mother, siblings,
            spouses, spousesVerified, spouseError, children, slots, slotError, relatedParents);
    }
    internal static Person[] ChildrenOf(Snapshot s, Person spouse) => s.Children.Where(p =>
        (p.Father == s.Hero.Address && p.Mother == spouse.Address) ||
        (p.Mother == s.Hero.Address && p.Father == spouse.Address)).ToArray();
    internal static Person[] ChildrenOf(Person parent, Person spouse, Person[] allChildren) => allChildren.Where(p =>
        (p.Father == parent.Address && p.Mother == spouse.Address) ||
        (p.Mother == parent.Address && p.Father == spouse.Address)).ToArray();
    static byte[] TableBytes(Slot[] slots) => slots.SelectMany(x => x.Raw).ToArray();
    internal static SwapRequest PrepareSwap(Snapshot s, int index, Person spouse)
    {
        Require(index is >= 0 and < 3 && s.Slots is { Length: 3 }, "임신 테이블 확인 불가");
        var slots = s.Slots!;
        Require(s.Spouses.Any(p => p.Id == spouse.Id && p.Address == spouse.Address), "현재 배우자가 아님");
        Require(!slots.Any(x => x.SpouseId == spouse.Id), "이미 임신 슬롯에 등록된 배우자");
        Require(slots[index].Swappable, "임신 중, 출산 완료 또는 미확인 슬롯은 교체할 수 없음");
        Require(slots[index].SpouseId == 0 || s.Spouses.Any(p => p.Id == slots[index].SpouseId),
            "기존 슬롯이 현재 배우자 관계와 일치하지 않음");
        // Refuse a plausible but uncorroborated table: at least one occupied slot must be a current spouse.
        Require(slots.Any(x => x.SpouseId != 0 && s.Spouses.Any(p => p.Id == x.SpouseId)),
            "현재 배우자와 일치하는 임신 슬롯이 없어 교체를 차단함");
        return new SwapRequest(s.Session, s.Root, s.Roster, s.Relations, s.Hero.Id, index,
            spouse.Id, spouse.Address, TableBytes(slots));
    }
    internal void ApplySwap(SwapRequest request)
    {
        // Resolve every address and the current relationship again after user confirmation.
        var s = Capture();
        Require(s.Session == request.Session && s.Root == request.Root && s.Roster == request.Roster &&
            s.Relations == request.Relations && s.Hero.Id == request.HeroId, "판 또는 테이블 변경: 다시 선택하십시오");
        var spouse = s.Spouses.SingleOrDefault(p => p.Id == request.NewId && p.Address == request.NewAddress);
        Require(spouse is not null, "배우자 관계 또는 주소 변경");
        var fresh = PrepareSwap(s, request.Index, spouse!);
        Require(fresh.ExpectedTable.AsSpan().SequenceEqual(request.ExpectedTable), "슬롯 내용 변경: 다시 선택하십시오");
        ulong address = s.Root + PregnancyOffset + (ulong)(request.Index * PregnancyStride);
        var reference = new MemoryReference(address, s.Session);
        var backup = fresh.ExpectedTable.AsSpan(request.Index * PregnancyStride, PregnancyStride).ToArray();
        var desired = (byte[])backup.Clone();
        BinaryPrimitives.WriteUInt64LittleEndian(desired.AsSpan(0, 8), spouse!.Address);
        desired[8] = 100; desired[9] = 0; desired[10] = 0;
        desired.AsSpan(0x10, 8).Clear();
        desired.AsSpan(0x1E, 5).Clear();
        Require(MemoryAccess.Inspect(reference, PregnancyStride).Writable != 0, "슬롯이 쓰기 가능한 메모리가 아님");
        Require(ReadBytes(s.Root + PregnancyOffset, 3 * PregnancyStride, s.Session).AsSpan()
            .SequenceEqual(fresh.ExpectedTable), "쓰기 직전 슬롯 변경: 다시 선택하십시오");
        try
        {
            MemoryAccess.Write(reference, (ReadOnlySpan<byte>)desired);
            var observed = ReadBytes(s.Root + PregnancyOffset, 3 * PregnancyStride, s.Session);
            var expected = (byte[])fresh.ExpectedTable.Clone();
            desired.CopyTo(expected, request.Index * PregnancyStride);
            Require(observed.AsSpan().SequenceEqual(expected), "슬롯 교체 후 검증 실패");
        }
        catch (Exception error)
        {
            // Roll back only our own selected record, never a new session or unrelated concurrent values.
            bool restored = false;
            try
            {
                Require(world.SessionId == s.Session && world.PlayerOfficer.Id == s.Hero.Id &&
                    Ptr((ulong)GameCode.ModuleBase.ToInt64() + RootRva, s.Session) == s.Root,
                    "원복 대상 세션 변경");
                var current = ReadBytes(address, PregnancyStride, s.Session);
                bool ours = true;
                for (int i = 0; i < current.Length; i++)
                    if (current[i] != backup[i] && current[i] != desired[i]) { ours = false; break; }
                if (ours)
                {
                    if (!current.AsSpan().SequenceEqual(backup)) MemoryAccess.Write(reference, (ReadOnlySpan<byte>)backup);
                    restored = ReadBytes(address, PregnancyStride, s.Session).AsSpan().SequenceEqual(backup);
                }
            }
            catch { /* report that restoration could not be verified */ }
            throw new InvalidOperationException(restored ? $"교체 실패 / 원본 확인: {error.Message}" :
                $"교체 실패 / 원복 확인 불가. 더 쓰지 말고 저장하지 마십시오: {error.Message}", error);
        }
    }
}
