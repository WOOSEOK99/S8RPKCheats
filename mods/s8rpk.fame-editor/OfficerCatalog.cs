namespace S8FameEditor;

internal readonly record struct CatalogItem(byte Id, string Name);

internal readonly record struct CatalogCategory(string Name, CatalogItem[] Items);

// Static IDs and Korean display names verified against SAN8RPK.pdb enums and OfficerDetail.cpp.
internal static class OfficerCatalog
{
    public static readonly string[] ParamNames = ["통솔", "무력", "지력", "정치", "매력"];

    public static string StatusDisplayName(byte statusId) => statusId switch
    {
        1 => "군주",
        2 => "도독",
        3 => "태수",
        4 => "군사",
        5 => "중신",
        6 => "군사",
        7 => "일반",
        8 => "두령",
        9 => "동지",
        10 => "재야",
        11 => "미발견",
        12 => "대기",
        13 => "사망",
        14 => "일반병",
        _ => $"신분#{statusId}",
    };

    // ABILITY_ID 1..35 (7 categories x 5). Weapon tactics (36..40) are excluded.
    public static readonly CatalogCategory[] TacticCategories =
    [
        new("보병", [new(1, "강격"), new(2, "난격"), new(3, "교란"), new(4, "맹돌"), new(5, "창금")]),
        new("기병", [new(6, "연격"), new(7, "돌격"), new(8, "급습"), new(9, "기사"), new(10, "차현")]),
        new("궁병", [new(11, "제사"), new(12, "난사"), new(13, "화시"), new(14, "원사"), new(15, "시람")]),
        new("함선", [new(16, "화전"), new(17, "난전"), new(18, "연환"), new(19, "돌관"), new(20, "폭선")]),
        new("군략", [new(21, "열화"), new(22, "격류"), new(23, "낙석"), new(24, "요격"), new(25, "동토")]),
        new("보조", [new(26, "분기"), new(27, "고무"), new(28, "매성"), new(29, "치료"), new(30, "천계")]),
        new("둔갑", [new(31, "풍변"), new(32, "천변"), new(33, "요술"), new(34, "환술"), new(35, "낙뢰")]),
    ];

    // SKILL_ID 1..24 (4 categories x 6).
    public static readonly CatalogCategory[] SkillCategories =
    [
        new("임무", [new(1, "경작"), new(2, "상재"), new(3, "축성"), new(4, "경비"), new(5, "발명"), new(6, "천성")]),
        new("지모", [new(7, "교섭"), new(8, "허보"), new(9, "공작"), new(10, "화술"), new(11, "열변"), new(12, "귀모")]),
        new("병과", [new(13, "보장"), new(14, "기장"), new(15, "궁장"), new(16, "수군"), new(17, "조기"), new(18, "신산")]),
        new("군사", [new(19, "원호"), new(20, "파성"), new(21, "행군"), new(22, "여력"), new(23, "과감"), new(24, "위풍")]),
    ];

    // HOWTO_ID 1..7 (전법 소양).
    public static readonly CatalogItem[] TacticAptitudes =
    [
        new(1, "보병"),
        new(2, "기병"),
        new(3, "궁병"),
        new(4, "함선"),
        new(5, "군략"),
        new(6, "보조"),
        new(7, "둔갑"),
    ];

    // HOWTO_ID 8..11 (특기 소양).
    public static readonly CatalogItem[] SkillAptitudes =
    [
        new(8, "임무"),
        new(9, "지모"),
        new(10, "병과"),
        new(11, "군사"),
    ];
}
