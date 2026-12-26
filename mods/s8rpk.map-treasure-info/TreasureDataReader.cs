namespace S8MapTreasureInfo;

internal sealed record MarketTreasureItem(
    ushort Id,
    string Name,
    string TypeName,
    int BuyPrice,
    string StatEffect,
    string SkillEffect,
    string SpecialEffect,
    string Explain);

internal sealed record OfficerTreasureItem(
    ushort OfficerId,
    string OfficerName,
    ushort ItemId,
    string ItemName,
    string TypeName,
    string StatEffect,
    string SkillEffect,
    string SpecialEffect,
    string Explain);

internal sealed record CityTreasureSnapshot(
    byte CityId,
    nint CityPtr,
    string CityName,
    MarketTreasureItem[] MarketItems,
    OfficerTreasureItem[] OfficerItems);

internal sealed record MarketSummaryInfo(
    string[] Names,
    ulong Fingerprint);

// Read-only query layer wrapping verified native game APIs.
// Zero hardcoded treasure names, prices, stats, skills, or special effects.
internal sealed class TreasureDataReader(NativeMapTreasureBridge bridge)
{
    private const byte MarketItemTypeItem = 1; // san8r::MARKET_ITEM_TYPE::ITEM (excludes INVALID=0, ACQUIRED_JUWEL=2)
    private const uint MarketSlotCount = 3;
    private const int MaxPersonScan = 6000;
    private const int MaxItemScan = 2000;
    private const int MaxOfficerItems = 128;

    public MarketSummaryInfo ReadMarketSummary(nint cityPtr)
    {
        if (!NativeMapTreasureBridge.IsPlausiblePtr(cityPtr))
            return new MarketSummaryInfo([], 0);

        var names = new List<string>(3);
        var seen = new HashSet<nint>();
        ulong hash = 14695981039346656037UL;
        hash = Mix(hash, (ulong)cityPtr);

        for (uint slot = 0; slot < MarketSlotCount; slot++)
        {
            var (type, itemPtr, soldOut) = bridge.GetMarketSlot(cityPtr, slot);
            hash = Mix(hash, ((ulong)type << 8) | (soldOut ? 1UL : 0UL));
            hash = Mix(hash, (ulong)itemPtr);

            if (!IsActivelySellingMarketItem(type, itemPtr, soldOut, out nint validItem))
                continue;

            if (!seen.Add(validItem))
                continue;

            string name = CleanText(bridge.ReadItemName(validItem));
            if (name.Length > 0)
            {
                names.Add(name);
                hash = Mix(hash, (ulong)bridge.GetItemId(validItem));
            }
        }

        return new MarketSummaryInfo([.. names], hash);
    }

    public CityTreasureSnapshot ReadCitySnapshot(nint cityPtr)
    {
        byte cityId = bridge.GetCityId(cityPtr);
        string cityName = CleanText(bridge.ReadCityName(cityPtr));
        if (cityName.Length == 0)
            cityName = $"도시 #{cityId}";

        var marketItems = ReadMarketItems(cityPtr);
        var officerItems = ReadOfficerItems(cityPtr);

        return new CityTreasureSnapshot(cityId, cityPtr, cityName, marketItems, officerItems);
    }

    private MarketTreasureItem[] ReadMarketItems(nint cityPtr)
    {
        var items = new List<MarketTreasureItem>(3);
        var seen = new HashSet<nint>();

        for (uint slot = 0; slot < MarketSlotCount; slot++)
        {
            var (type, itemPtr, soldOut) = bridge.GetMarketSlot(cityPtr, slot);
            if (!IsActivelySellingMarketItem(type, itemPtr, soldOut, out nint validItem))
                continue;

            if (!seen.Add(validItem))
                continue;

            ushort id = bridge.GetItemId(validItem);
            string name = NormalizeOrDash(bridge.ReadItemName(validItem));
            string typeName = NormalizeOrDash(bridge.ReadItemTypeName(validItem));
            int buyPrice = Math.Max(0, bridge.ReadItemBuyPrice(validItem));
            string statEffect = FormatStatEffect(validItem);
            string skillEffect = FormatSkillEffect(validItem);
            string specialEffect = FormatSpecialEffect(validItem);
            string explain = CleanText(bridge.ReadItemExplain(validItem));

            items.Add(new MarketTreasureItem(id, name, typeName, buyPrice, statEffect, skillEffect, specialEffect, explain));
        }

        return [.. items];
    }

    private OfficerTreasureItem[] ReadOfficerItems(nint cityPtr)
    {
        nint dc = bridge.GetDataCenter();
        if (dc == 0)
            return [];

        var collected = new List<(byte StatusRank, OfficerTreasureItem Entry)>();
        var seenPairs = new HashSet<(nint Person, nint Item)>();

        void AddOfficerItem(nint person, byte statusId, nint item)
        {
            if (!NativeMapTreasureBridge.IsPlausiblePtr(item))
                return;
            if (!seenPairs.Add((person, item)))
                return;

            ushort officerId = bridge.GetOfficerId(person);
            string officerName = NormalizeOrDash(bridge.ReadOfficerName(person));
            ushort itemId = bridge.GetItemId(item);
            string itemName = NormalizeOrDash(bridge.ReadItemName(item));
            string typeName = NormalizeOrDash(bridge.ReadItemTypeName(item));
            string statEffect = FormatStatEffect(item);
            string skillEffect = FormatSkillEffect(item);
            string specialEffect = FormatSpecialEffect(item);
            string explain = CleanText(bridge.ReadItemExplain(item));

            collected.Add((
                GetStatusSortRank(statusId),
                new OfficerTreasureItem(officerId, officerName, itemId, itemName, typeName, statEffect, skillEffect, specialEffect, explain)));
        }

        // Primary pass: all active, alive, discovered officers currently in this city.
        var people = bridge.EnumeratePtrList(dc + NativeMapTreasureBridge.DataCenterPersonListOffset, MaxPersonScan);
        foreach (nint person in people)
        {
            if (!IsActiveInCityOfficer(person, cityPtr, out byte statusId))
                continue;

            var owned = bridge.EnumeratePtrList(bridge.GetPersonItemListAddr(person), MaxOfficerItems);
            foreach (nint item in owned)
                AddOfficerItem(person, statusId, item);
        }

        // Defensive cross-check via DataCenter->m_ItemList in case any item owner link isn't mirrored in m_pItemList.
        var allItems = bridge.EnumeratePtrList(dc + NativeMapTreasureBridge.DataCenterItemListOffset, MaxItemScan);
        foreach (nint item in allItems)
        {
            nint owner = bridge.GetItemOwnedPerson(item);
            if (!IsActiveInCityOfficer(owner, cityPtr, out byte statusId))
                continue;

            AddOfficerItem(owner, statusId, item);
        }

        collected.Sort(static (a, b) =>
        {
            int c = a.StatusRank.CompareTo(b.StatusRank);
            if (c != 0) return c;
            c = StringComparer.CurrentCulture.Compare(a.Entry.OfficerName, b.Entry.OfficerName);
            if (c != 0) return c;
            c = a.Entry.OfficerId.CompareTo(b.Entry.OfficerId);
            if (c != 0) return c;
            c = StringComparer.CurrentCulture.Compare(a.Entry.ItemName, b.Entry.ItemName);
            if (c != 0) return c;
            return a.Entry.ItemId.CompareTo(b.Entry.ItemId);
        });

        var result = new OfficerTreasureItem[collected.Count];
        for (int i = 0; i < collected.Count; i++)
            result[i] = collected[i].Entry;

        return result;
    }

    private bool IsActivelySellingMarketItem(byte type, nint itemPtr, bool soldOut, out nint validItem)
    {
        validItem = 0;
        if (type != MarketItemTypeItem || soldOut || !NativeMapTreasureBridge.IsPlausiblePtr(itemPtr))
            return false;

        // Exclude items that already have an owner (cannot be sold in the market).
        if (bridge.GetItemOwnedPerson(itemPtr) != 0)
            return false;

        validItem = itemPtr;
        return true;
    }

    private bool IsActiveInCityOfficer(nint person, nint cityPtr, out byte statusId)
    {
        statusId = 0;
        if (!NativeMapTreasureBridge.IsPlausiblePtr(person))
            return false;

        if (bridge.GetPersonInCity(person) != cityPtr)
            return false;

        if (bridge.IsPersonDead(person))
            return false;

        statusId = bridge.GetPersonStatusId(person);
        // Active in-city officer statuses only: LORD(1)..FREE(10).
        // Excludes INVALID(0), UNDISCOVERY(11), STANDBY(12), DEAD(13), MOB(14).
        return statusId is >= 1 and <= 10;
    }

    private static byte GetStatusSortRank(byte statusId) => statusId switch
    {
        1 => 0,  // LORD
        2 => 1,  // DISTRICTCOMMANDER
        3 => 2,  // COMMANDER
        4 => 3,  // TACTICIAN
        5 => 4,  // TACTICIAN2
        6 => 5,  // TACTICIAN3
        7 => 6,  // RETAINER
        8 => 7,  // HEAD
        9 => 8,  // COMRADE
        10 => 9, // FREE
        _ => 20,
    };

    private string FormatStatEffect(nint item)
    {
        var (paramId, paramValue) = bridge.ReadItemParam(item);
        if (paramId == 0 || paramValue == 0)
            return "-";

        string paramName = CleanText(bridge.ReadParamName(paramId));
        if (paramName.Length == 0)
            return $"+{paramValue}";

        return $"{paramName} +{paramValue}";
    }

    private string FormatSkillEffect(nint item)
    {
        var (skillName, levelUp) = bridge.ReadItemSkill(item);
        skillName = CleanText(skillName);
        if (skillName.Length == 0)
            return "-";

        return levelUp > 0 ? $"{skillName} +{levelUp}" : skillName;
    }

    private string FormatSpecialEffect(nint item)
    {
        var (_, explain) = bridge.ReadItemSpecialEffect(item);
        return NormalizeOrDash(explain);
    }

    private static string CleanText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";

        return raw
            .Replace("\r\n", " ")
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
    }

    private static string NormalizeOrDash(string? raw)
    {
        string cleaned = CleanText(raw);
        if (cleaned.Length == 0 || cleaned == "---" || cleaned == "－" || cleaned == "--")
            return "-";

        return cleaned;
    }

    private static ulong Mix(ulong hash, ulong value)
    {
        hash ^= value;
        hash *= 1099511628211UL;
        return hash;
    }
}
