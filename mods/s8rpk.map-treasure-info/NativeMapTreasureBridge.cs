using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using S8.Scripting;

namespace S8MapTreasureInfo;

internal enum MatchedButtonKind : byte
{
    Unknown = 0,
    CmnButton = 1,
    CmnButtonS = 2,
    CmnButtonSS = 3,
}

// Verified read-only game bridge and minimal UI hooks for SAN8RPK.exe (PE TimeDateStamp 0x69A67ED1).
// Hooks ONLY:
// - san8r::ui::CitySummaryLayout vtable slots 0 (dtor), 1 (Operate), 8 (Clear)
// - san8r::ui::MiddleMapSubMenu vtable slots 0 (dtor), 1 (Operate), 7 (Term), 9 (AddControl), 10 (DelControl)
// Zero writes to game data (items, cities, officers, market slots).
internal sealed unsafe class NativeMapTreasureBridge
{
    private const uint ExpectedGameBuild = 0x69A67ED1;
    private const ushort ImageFileMachineAmd64 = 0x8664;
    private const ushort DosMagic = 0x5A4D;
    private const uint PeSignature = 0x00004550;
    private const ulong PointerMask = 0x0000FFFFFFFFFFFFUL;

    // Global pointers & ptr_pool (verified from SAN8RPK.pdb + existing mods)
    private const ulong WorldRootRva = 0x02E98BC8;          // san8r::DataCenter*
    private const ulong ScreenInfoRva = 0x02EA67D8;
    private const ulong PtrPoolUseHeadRva = 0x034C8630;     // tlib::ptr_pool::ms_list.m_ppUseHead
    private const ulong PtrPoolMaxSizeRva = 0x034C8658;     // tlib::ptr_pool::ms_list.m_nMaxSize

    // DataCenter offsets
    public const int DataCenterPersonListOffset = 0x038;    // tlib::ptr_list<san8r::PersonData*>
    public const int DataCenterItemListOffset = 0x058;      // tlib::ptr_list<san8r::ItemData*>

    // Hooked VTables & expected slots
    private const ulong CitySummaryVtableRva = 0x025B1160;
    private const ulong CitySummaryDtorRva = 0x000E4300;        // slot 0
    private const ulong CitySummaryOperateRva = 0x01EDFBC0;     // slot 1 (CCmnLayout::Operate)
    private const ulong CitySummaryClearRva = 0x013DAFB0;       // slot 8

    private const ulong SubMenuVtableRva = 0x025F64C0;
    private const ulong SubMenuDtorRva = 0x00177850;            // slot 0
    private const ulong SubMenuOperateRva = 0x01645F70;         // slot 1
    private const ulong SubMenuTermRva = 0x01646090;            // slot 7
    private const ulong SubMenuAddControlRva = 0x01646050;      // slot 9
    private const ulong SubMenuDelControlRva = 0x01646010;      // slot 10

    // Child / Button VTables
    private const ulong WindowInfoLayoutVtableRva = 0x025F4A70;
    private const ulong CmnButtonVtableRva = 0x025FA310;
    private const ulong CmnButtonSVtableRva = 0x025FA028;
    private const ulong CmnButtonSSVtableRva = 0x025F9D40;

    // Native button constructors / initializers / destructors
    private const ulong CmnButtonCtorRva = 0x01694A10;
    private const ulong CmnButtonInitRva = 0x016945C0;
    private const ulong CmnButtonDtorRva = 0x01692C70;
    private const int CmnButtonSize = 0x1E0;

    private const ulong CmnButtonSCtorRva = 0x016944B0;
    private const ulong CmnButtonSInitRva = 0x01694500;
    private const ulong CmnButtonSDtorRva = 0x01664A10;
    private const int CmnButtonSSize = 0x1C8;

    private const ulong CmnButtonSSCtorRva = 0x016941A0;
    private const ulong CmnButtonSSInitRva = 0x016941F0;
    private const ulong CmnButtonSSDtorRva = 0x01685E20;
    private const int CmnButtonSSSize = 0x1D0;

    // CButton shared methods
    private const ulong ButtonSetTextRva = 0x01631660;
    private const ulong ButtonResizeRva = 0x01631D70;
    private const ulong ButtonAddControlRva = 0x016314E0;
    private const ulong ButtonDelControlRva = 0x016314F0;
    private const ulong ButtonTermRva = 0x01631450;
    private const ulong ButtonOnSetFocusRva = 0x01631F60;
    private const ulong ButtonOnKillFocusRva = 0x01631F30;
    private const ulong ButtonOnPressRva = 0x01631F10;
    private const ulong ButtonOnReleaseRva = 0x01631500;

    // Native game data functions (verified from SAN8RPK.pdb)
    private const ulong CityGetNameRva = 0x01712D10;
    private const ulong CityGetIdRva = 0x01710250;
    private const ulong CityGetMarketItemTypeRva = 0x01702EF0;
    private const ulong CityGetMarketItemDataRva = 0x0170B5E0;
    private const ulong CityIsMarketItemSoldOutRva = 0x0170B600;

    private const ulong ItemGetNameRva = 0x01712500;
    private const ulong ItemGetTypeNameRva = 0x01713690;
    private const ulong ItemGetExplainRva = 0x017120C0;
    private const ulong ItemGetSkillRva = 0x01713730;
    private const ulong ItemGetSkillUpLevelRva = 0x01713740;
    private const ulong ItemGetParamRva = 0x01711DF0;
    private const ulong ItemGetParamValueRva = 0x01711E00;
    private const ulong ItemGetSpecialEffectRva = 0x01712150;
    private const ulong ItemGetOwnedPersonRva = 0x01711D20;

    private const ulong SkillGetNameRva = 0x01713170;
    private const ulong EventGetParamNameRva = 0x01B8DD40;
    private const ulong ItemUtilCalcPriceRva = 0x01798E20;
    private const ulong ItemUtilGetSpecialEffectExplainRva = 0x01798E70;

    private const ulong PersonGetNameRva = 0x01713DB0;
    private const ulong PersonGetInCityRva = 0x01712A70;
    private const ulong PersonGetStatusIdRva = 0x017116D0;
    private const ulong PersonIsDeadRva = 0x000B5A50;

    // Native UI helper functions
    private const ulong ControlIsShowRva = 0x01EDE760;
    private const ulong ControlDelChildControlRva = 0x01EE0A10;
    private const ulong LayoutSetIsShowRva = 0x01EDE560;
    private const ulong LayoutSetPosIntRva = 0x01EE0430;
    private const ulong LayoutSetHRva = 0x01EE1580;
    private const ulong LayoutSetSizeByScaleRva = 0x01EE0390;
    private const ulong LayoutSetToSizeByScalerRva = 0x01EE15A0;
    private const ulong LayoutSetSizeByScaleForWindowRva = 0x01EE1660;
    private const ulong LayoutMakeTextRva = 0x01EDAB20;
    private const ulong MenuEndMenuRva = 0x01EDFB50;
    private const ulong ControlSetPrioRva = 0x01EDF960;
    private const ulong ControlSetSortWeightRva = 0x0000EEE0;

    private const ulong PaneGetPosRva = 0x01D11120;
    private const ulong PaneGetPosAbsRva = 0x01D12120;
    private const ulong PaneSetPosRva = 0x01D12640;
    private const ulong PaneSetHRva = 0x01D12580;
    private const ulong PaneSetSizeRva = 0x01D161A0;
    private const ulong PaneSetScaleRva = 0x000D5400;
    private const ulong PaneSetSizeByScaleRva = 0x01D15E00;
    private const ulong PaneSetTextRva = 0x01D154E0;
    private const ulong PaneSetIsShowRva = 0x01D15BC0;
    private const ulong PaneSetTextAlignRva = 0x01D15D40;
    private const ulong PaneSetAutoLineRva = 0x01D14C00;
    private const ulong PaneSetForcedFitRva = 0x01D14BC0;

    // Text enums (verified from SAN8RPK.pdb)
    public const int TextAlignLT = 0;
    public const int TextAlignLC = 3;
    public const int AutoLineNormal = 0;
    public const int ForcedFitSingleLineW = 2;

    // Field offsets (verified from SAN8RPK.pdb)
    public const int ControlParentOffset = 0x008;
    public const int ControlPrioOffset = 0x014;          // ICmnControl::m_ePrio (E_VIEWPRIO_ID)
    public const int ControlViewPosOffset = 0x020;       // CCmnView::m_Pos (FloatPoint)
    public const int ControlViewSizeWidthOffset = 0x028; // CCmnView::m_nSize.x (int)
    public const int ControlViewSizeHeightOffset = 0x02C;// CCmnView::m_nSize.y (int)
    public const int ControlSortWeightOffset = 0x050;    // ICmnControl::m_nSortWeight (uint)
    public const int ControlChildListOffset = 0x060;     // ICmnControl::m_lstChildControl

    private const int LayoutSLayoutOffset = 0x098;       // CCmnLayout::m_pSLayout
    private const int LayoutRootPaneOffset = 0x0A0;      // CCmnLayout::m_pRootPane
    private const int LayoutScalerOffset = 0x110;        // CCmnLayout::m_pScaler
    private const int LayoutPrepareXOffset = 0x12C;      // CCmnLayout::m_nPrepareX
    private const int LayoutPrepareYOffset = 0x130;      // CCmnLayout::m_nPrepareY
    private const int SLayoutSceneOffset = 0x010;        // CStaticScreenLayoutObject::m_pKSCLLayout
    private const int SceneNodesOffset = 0x018;          // CLayout node array
    private const int UiMakerPanesOffset = 0x148;        // CUILayout::m_cUIMaker.m_ppPane
    private const int UiMakerCountOffset = 0x150;        // CUILayout::m_cUIMaker.m_nPartsNum

    private const int PaneNamePtrOffset = 0x0B0;       // CPaneBase::pName_ (char*)
    private const int PaneSizeWidthOffset = 0x0F0;       // CPaneBase::size_.width (short)
    private const int PaneSizeHeightOffset = 0x0F2;      // CPaneBase::size_.height (short)
    private const int PaneScaleOffset = 0x0F4;           // CPaneBase::scale_ (float2)
    private const int PaneWorldScaleOffset = 0x0FC;      // CPaneBase::scaleOfWorld_ (float2)
    private const int PaneCenterOffset = 0x10C;          // CPaneBase::center_ (byte)
    private const int PaneTypeOffset = 0x112;            // CPaneBase::typeOfPane_ (byte)
    private const int TextStyleBlockOffset = 0x1B8;      // CTextBoxPane alphaBlend_ + fontSetting_
    private const int TextStyleBlockSize = 0x264 - 0x1B8;// 0xAC bytes

    public const int CitySummaryCityOffset = 0x1A8;      // CitySummaryLayout::m_pCity
    public const int SubMenuCityOffset = 0x1E8;          // MiddleMapSubMenu::m_pCity
    public const int SubMenuDataTypeOffset = 0x1F0;      // MiddleMapSubMenu::m_Type (byte; CITY=0)

    public const int ItemIdOffset = 0x008;               // ItemData::m_ID (ushort)
    public const int PersonIdOffset = 0x008;             // PersonData::m_ID (ushort)
    public const int PersonItemListOffset = 0x358;       // PersonData::m_pItemList

    private const int VkLButton = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct FloatPoint
    {
        public float X;
        public float Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private static NativeMapTreasureBridge? activeInstance;
    private static int activeFlag;

    private nint moduleBase;
    private CitySummaryTreasureController? summaryController;
    private SubMenuTreasureController? subMenuController;
    private Action<string>? logger;

    private bool hooksInstalled;

    private nint origSummaryDtor;
    private nint origSummaryOperate;
    private nint origSummaryClear;
    private nint detourSummaryDtor;
    private nint detourSummaryOperate;
    private nint detourSummaryClear;

    private nint origSubMenuDtor;
    private nint origSubMenuOperate;
    private nint origSubMenuTerm;
    private nint origSubMenuAddControl;
    private nint origSubMenuDelControl;
    private nint detourSubMenuDtor;
    private nint detourSubMenuOperate;
    private nint detourSubMenuTerm;
    private nint detourSubMenuAddControl;
    private nint detourSubMenuDelControl;

    public bool IsInstalled => hooksInstalled;

    public static bool VerifyBuildAndVtable(nint module, out string reason)
    {
        if (module == 0)
        {
            reason = "게임 모듈 주소를 가져오지 못했습니다.";
            return false;
        }

        if (!TryReadGameBuild(module, out uint build, out ushort machine))
        {
            reason = "게임 PE 헤더를 읽지 못했습니다.";
            return false;
        }

        if (machine != ImageFileMachineAmd64)
        {
            reason = $"지원하지 않는 아키텍처입니다 (0x{machine:X4}).";
            return false;
        }

        if (build != ExpectedGameBuild)
        {
            reason = $"지원하지 않는 게임 빌드입니다 (현재: {build:X8}, 필요: {ExpectedGameBuild:X8}).";
            return false;
        }

        nint summaryVt = module + (nint)CitySummaryVtableRva;
        if (*(nint*)summaryVt != module + (nint)CitySummaryDtorRva ||
            *(nint*)(summaryVt + sizeof(nint)) != module + (nint)CitySummaryOperateRva ||
            *(nint*)(summaryVt + 8 * sizeof(nint)) != module + (nint)CitySummaryClearRva)
        {
            reason = $"CitySummaryLayout vtable 불일치 (slot0=0x{*(nint*)summaryVt:X}, slot1=0x{*(nint*)(summaryVt + 8):X}, slot8=0x{*(nint*)(summaryVt + 64):X}).";
            return false;
        }

        nint subMenuVt = module + (nint)SubMenuVtableRva;
        if (*(nint*)subMenuVt != module + (nint)SubMenuDtorRva ||
            *(nint*)(subMenuVt + sizeof(nint)) != module + (nint)SubMenuOperateRva ||
            *(nint*)(subMenuVt + 7 * sizeof(nint)) != module + (nint)SubMenuTermRva ||
            *(nint*)(subMenuVt + 9 * sizeof(nint)) != module + (nint)SubMenuAddControlRva ||
            *(nint*)(subMenuVt + 10 * sizeof(nint)) != module + (nint)SubMenuDelControlRva)
        {
            reason = $"MiddleMapSubMenu vtable 불일치 (slot0=0x{*(nint*)subMenuVt:X}, slot1=0x{*(nint*)(subMenuVt + 8):X}, slot7=0x{*(nint*)(subMenuVt + 56):X}).";
            return false;
        }

        reason = "";
        return true;
    }

    public bool Install(
        CitySummaryTreasureController summaryCtrl,
        SubMenuTreasureController subMenuCtrl,
        Action<string> log)
    {
        if (hooksInstalled)
            return true;

        nint module = GameCode.ModuleBase;
        if (!VerifyBuildAndVtable(module, out string reason))
        {
            log($"패치 중단: {reason}");
            return false;
        }

        if (activeInstance != null && activeInstance != this)
        {
            log("다른 NativeMapTreasureBridge 인스턴스가 이미 활성화되어 있습니다.");
            return false;
        }

        moduleBase = module;
        summaryController = summaryCtrl;
        subMenuController = subMenuCtrl;
        logger = log;

        origSummaryDtor = module + (nint)CitySummaryDtorRva;
        origSummaryOperate = module + (nint)CitySummaryOperateRva;
        origSummaryClear = module + (nint)CitySummaryClearRva;

        detourSummaryDtor = (nint)(delegate* unmanaged[Cdecl]<nint, uint, nint>)&OnSummaryDestroy;
        detourSummaryOperate = (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnSummaryOperate;
        detourSummaryClear = (nint)(delegate* unmanaged[Cdecl]<nint, void>)&OnSummaryClear;

        origSubMenuDtor = module + (nint)SubMenuDtorRva;
        origSubMenuOperate = module + (nint)SubMenuOperateRva;
        origSubMenuTerm = module + (nint)SubMenuTermRva;
        origSubMenuAddControl = module + (nint)SubMenuAddControlRva;
        origSubMenuDelControl = module + (nint)SubMenuDelControlRva;

        detourSubMenuDtor = (nint)(delegate* unmanaged[Cdecl]<nint, uint, nint>)&OnSubMenuDestroy;
        detourSubMenuOperate = (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnSubMenuOperate;
        detourSubMenuTerm = (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnSubMenuTerm;
        detourSubMenuAddControl = (nint)(delegate* unmanaged[Cdecl]<nint, void>)&OnSubMenuAddControl;
        detourSubMenuDelControl = (nint)(delegate* unmanaged[Cdecl]<nint, void>)&OnSubMenuDelControl;

        activeInstance = this;
        Volatile.Write(ref activeFlag, 1);

        nint summaryVt = module + (nint)CitySummaryVtableRva;
        nint subMenuVt = module + (nint)SubMenuVtableRva;

        try
        {
            GameCode.Write(summaryVt + 0 * sizeof(nint), BitConverter.GetBytes(detourSummaryDtor));
            GameCode.Write(summaryVt + 1 * sizeof(nint), BitConverter.GetBytes(detourSummaryOperate));
            GameCode.Write(summaryVt + 8 * sizeof(nint), BitConverter.GetBytes(detourSummaryClear));

            GameCode.Write(subMenuVt + 0 * sizeof(nint), BitConverter.GetBytes(detourSubMenuDtor));
            GameCode.Write(subMenuVt + 1 * sizeof(nint), BitConverter.GetBytes(detourSubMenuOperate));
            GameCode.Write(subMenuVt + 7 * sizeof(nint), BitConverter.GetBytes(detourSubMenuTerm));
            GameCode.Write(subMenuVt + 9 * sizeof(nint), BitConverter.GetBytes(detourSubMenuAddControl));
            GameCode.Write(subMenuVt + 10 * sizeof(nint), BitConverter.GetBytes(detourSubMenuDelControl));

            hooksInstalled = true;
            log($"vtable 연결 완료 (build={ExpectedGameBuild:X8}, module=0x{module:X}, CitySummaryLayout=[0,1,8], MiddleMapSubMenu=[0,1,7,9,10]).");
            return true;
        }
        catch (Exception e)
        {
            Volatile.Write(ref activeFlag, 0);
            TryRestoreSlot(subMenuVt + 10 * sizeof(nint), detourSubMenuDelControl, origSubMenuDelControl);
            TryRestoreSlot(subMenuVt + 9 * sizeof(nint), detourSubMenuAddControl, origSubMenuAddControl);
            TryRestoreSlot(subMenuVt + 7 * sizeof(nint), detourSubMenuTerm, origSubMenuTerm);
            TryRestoreSlot(subMenuVt + 1 * sizeof(nint), detourSubMenuOperate, origSubMenuOperate);
            TryRestoreSlot(subMenuVt + 0 * sizeof(nint), detourSubMenuDtor, origSubMenuDtor);

            TryRestoreSlot(summaryVt + 8 * sizeof(nint), detourSummaryClear, origSummaryClear);
            TryRestoreSlot(summaryVt + 1 * sizeof(nint), detourSummaryOperate, origSummaryOperate);
            TryRestoreSlot(summaryVt + 0 * sizeof(nint), detourSummaryDtor, origSummaryDtor);

            ClearDetours();
            summaryController = null;
            subMenuController = null;
            activeInstance = null;
            log($"vtable 연결 실패(롤백 완료): {e.Message}");
            return false;
        }
    }

    public void Uninstall()
    {
        if (!hooksInstalled)
        {
            Volatile.Write(ref activeFlag, 0);
            if (activeInstance == this)
                activeInstance = null;
            return;
        }

        Volatile.Write(ref activeFlag, 0);

        try { summaryController?.CleanupAllForUnload(); }
        catch (Exception e) { SafeLog($"CitySummaryLayout 정리 중 오류: {e.Message}"); }

        try { subMenuController?.CleanupAllForUnload(); }
        catch (Exception e) { SafeLog($"MiddleMapSubMenu 정리 중 오류: {e.Message}"); }

        nint summaryVt = moduleBase + (nint)CitySummaryVtableRva;
        nint subMenuVt = moduleBase + (nint)SubMenuVtableRva;

        bool s0 = TryRestoreSlot(summaryVt + 0 * sizeof(nint), detourSummaryDtor, origSummaryDtor);
        bool s1 = TryRestoreSlot(summaryVt + 1 * sizeof(nint), detourSummaryOperate, origSummaryOperate);
        bool s8 = TryRestoreSlot(summaryVt + 8 * sizeof(nint), detourSummaryClear, origSummaryClear);

        bool m0 = TryRestoreSlot(subMenuVt + 0 * sizeof(nint), detourSubMenuDtor, origSubMenuDtor);
        bool m1 = TryRestoreSlot(subMenuVt + 1 * sizeof(nint), detourSubMenuOperate, origSubMenuOperate);
        bool m7 = TryRestoreSlot(subMenuVt + 7 * sizeof(nint), detourSubMenuTerm, origSubMenuTerm);
        bool m9 = TryRestoreSlot(subMenuVt + 9 * sizeof(nint), detourSubMenuAddControl, origSubMenuAddControl);
        bool m10 = TryRestoreSlot(subMenuVt + 10 * sizeof(nint), detourSubMenuDelControl, origSubMenuDelControl);

        SafeLog($"vtable 해제 완료 (summary=[{s0},{s1},{s8}], submenu=[{m0},{m1},{m7},{m9},{m10}]).");

        hooksInstalled = false;
        ClearDetours();
        summaryController = null;
        subMenuController = null;
        if (activeInstance == this)
            activeInstance = null;
    }

    private void ClearDetours()
    {
        detourSummaryDtor = 0;
        detourSummaryOperate = 0;
        detourSummaryClear = 0;
        origSummaryDtor = 0;
        origSummaryOperate = 0;
        origSummaryClear = 0;

        detourSubMenuDtor = 0;
        detourSubMenuOperate = 0;
        detourSubMenuTerm = 0;
        detourSubMenuAddControl = 0;
        detourSubMenuDelControl = 0;
        origSubMenuDtor = 0;
        origSubMenuOperate = 0;
        origSubMenuTerm = 0;
        origSubMenuAddControl = 0;
        origSubMenuDelControl = 0;
    }

    private static bool TryRestoreSlot(nint slotAddress, nint expectedCurrent, nint originalValue)
    {
        if (expectedCurrent == 0)
            return false;

        try
        {
            if (*(nint*)slotAddress != expectedCurrent)
                return false;

            GameCode.Write(slotAddress, BitConverter.GetBytes(originalValue));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadGameBuild(nint module, out uint build, out ushort machine)
    {
        build = 0;
        machine = 0;
        try
        {
            if (*(ushort*)module != DosMagic)
                return false;
            int peOffset = *(int*)(module + 0x3C);
            if (peOffset is < 64 or > 0x100000)
                return false;
            nint peHeader = module + peOffset;
            if (*(uint*)peHeader != PeSignature)
                return false;
            machine = *(ushort*)(peHeader + 4);
            build = *(uint*)(peHeader + 8);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void SafeLog(string message)
    {
        try { logger?.Invoke(message); }
        catch { }
    }

    // ── CitySummaryLayout detours ───────────────────────────────────────────

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint OnSummaryDestroy(nint layout, uint flags)
    {
        var instance = activeInstance;
        nint original = instance?.origSummaryDtor ?? 0;

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.summaryController?.OnSummaryDestroy(layout); }
            catch (Exception e) { instance.SafeLog($"OnSummaryDestroy 오류: {e.Message}"); }
        }

        if (original == 0)
            return 0;

        return ((delegate* unmanaged[Cdecl]<nint, uint, nint>)original)(layout, flags);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSummaryOperate(nint layout, nint engine)
    {
        var instance = activeInstance;
        nint original = instance?.origSummaryOperate ?? 0;

        if (original != 0)
            ((delegate* unmanaged[Cdecl]<nint, nint, void>)original)(layout, engine);

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.summaryController?.OnSummaryOperate(layout); }
            catch (Exception e) { instance.SafeLog($"OnSummaryOperate 오류: {e.Message}"); }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSummaryClear(nint layout)
    {
        var instance = activeInstance;
        nint original = instance?.origSummaryClear ?? 0;

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.summaryController?.OnSummaryClear(layout); }
            catch (Exception e) { instance.SafeLog($"OnSummaryClear 오류: {e.Message}"); }
        }

        if (original != 0)
            ((delegate* unmanaged[Cdecl]<nint, void>)original)(layout);
    }

    // ── MiddleMapSubMenu detours ────────────────────────────────────────────

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint OnSubMenuDestroy(nint submenu, uint flags)
    {
        var instance = activeInstance;
        nint original = instance?.origSubMenuDtor ?? 0;

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.subMenuController?.OnSubMenuDestroy(submenu); }
            catch (Exception e) { instance.SafeLog($"OnSubMenuDestroy 오류: {e.Message}"); }
        }

        if (original == 0)
            return 0;

        return ((delegate* unmanaged[Cdecl]<nint, uint, nint>)original)(submenu, flags);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSubMenuOperate(nint submenu, nint engine)
    {
        var instance = activeInstance;
        nint original = instance?.origSubMenuOperate ?? 0;
        bool handledClick = false;

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { handledClick = instance.subMenuController?.OnSubMenuBeforeOperate(submenu, engine) ?? false; }
            catch (Exception e) { instance.SafeLog($"OnSubMenuBeforeOperate 오류: {e.Message}"); }
        }

        if (original != 0)
            ((delegate* unmanaged[Cdecl]<nint, nint, void>)original)(submenu, engine);

        if (!handledClick && instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.subMenuController?.OnSubMenuAfterOperate(submenu, engine); }
            catch (Exception e) { instance.SafeLog($"OnSubMenuAfterOperate 오류: {e.Message}"); }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSubMenuTerm(nint submenu, nint engine)
    {
        var instance = activeInstance;
        nint original = instance?.origSubMenuTerm ?? 0;

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.subMenuController?.OnSubMenuTerm(submenu, engine); }
            catch (Exception e) { instance.SafeLog($"OnSubMenuTerm 오류: {e.Message}"); }
        }

        if (original != 0)
            ((delegate* unmanaged[Cdecl]<nint, nint, void>)original)(submenu, engine);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSubMenuAddControl(nint submenu)
    {
        var instance = activeInstance;
        nint original = instance?.origSubMenuAddControl ?? 0;

        if (original != 0)
            ((delegate* unmanaged[Cdecl]<nint, void>)original)(submenu);

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.subMenuController?.OnSubMenuAddControl(submenu); }
            catch (Exception e) { instance.SafeLog($"OnSubMenuAddControl 오류: {e.Message}"); }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSubMenuDelControl(nint submenu)
    {
        var instance = activeInstance;
        nint original = instance?.origSubMenuDelControl ?? 0;

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.subMenuController?.OnSubMenuDelControl(submenu); }
            catch (Exception e) { instance.SafeLog($"OnSubMenuDelControl 오류: {e.Message}"); }
        }

        if (original != 0)
            ((delegate* unmanaged[Cdecl]<nint, void>)original)(submenu);
    }

    // ── Pointer & DataCenter helpers ────────────────────────────────────────

    public static bool IsPlausiblePtr(nint ptr)
    {
        ulong value = unchecked((ulong)ptr);
        return value > 0x10000 && value == (value & PointerMask);
    }

    public nint GetDataCenter()
    {
        nint root = *(nint*)(moduleBase + (nint)WorldRootRva);
        return IsPlausiblePtr(root) ? root : 0;
    }

    public bool HasLiveWorldRoot() => GetDataCenter() != 0;

    public List<nint> EnumeratePtrList(nint listAddr, int maxItems)
    {
        var result = new List<nint>();
        if (!IsPlausiblePtr(listAddr) || maxItems <= 0)
            return result;

        try
        {
            nint uniqueLink = *(nint*)(listAddr + 8);
            if (!IsPlausiblePtr(uniqueLink))
                return result;

            nint* useHeads = *(nint**)(moduleBase + (nint)PtrPoolUseHeadRva);
            uint maxSize = *(uint*)(moduleBase + (nint)PtrPoolMaxSizeRva);
            if (useHeads == null || !IsPlausiblePtr((nint)useHeads))
                return result;

            uint uniqueId = *(uint*)uniqueLink;
            if (uniqueId >= maxSize)
                return result;

            nint node = useHeads[uniqueId];
            int steps = 0;
            while (IsPlausiblePtr(node) && steps++ < maxItems)
            {
                nint elem = *(nint*)node;
                if (IsPlausiblePtr(elem))
                    result.Add(elem);

                node = *(nint*)(node + 8);
            }
        }
        catch
        {
        }

        return result;
    }

    public bool IsWindowInfoLayout(nint ctrl) =>
        IsPlausiblePtr(ctrl) && *(nint*)ctrl == moduleBase + (nint)WindowInfoLayoutVtableRva;

    public MatchedButtonKind GetButtonKind(nint ctrl)
    {
        if (!IsPlausiblePtr(ctrl))
            return MatchedButtonKind.Unknown;

        nint vt = *(nint*)ctrl;
        if (vt == moduleBase + (nint)CmnButtonVtableRva)
            return MatchedButtonKind.CmnButton;
        if (vt == moduleBase + (nint)CmnButtonSVtableRva)
            return MatchedButtonKind.CmnButtonS;
        if (vt == moduleBase + (nint)CmnButtonSSVtableRva)
            return MatchedButtonKind.CmnButtonSS;

        return MatchedButtonKind.Unknown;
    }

    // ── Read-only City / Item / Person APIs ─────────────────────────────────

    private string ReadWideStringFromFn(nint ptr)
    {
        if (!IsPlausiblePtr(ptr))
            return "";
        try { return Marshal.PtrToStringUni(ptr) ?? ""; }
        catch { return ""; }
    }

    public byte GetCityId(nint city)
    {
        if (!IsPlausiblePtr(city))
            return 0;
        try { return ((delegate* unmanaged[Cdecl]<nint, byte>)(moduleBase + (nint)CityGetIdRva))(city); }
        catch { return 0; }
    }

    public string ReadCityName(nint city)
    {
        if (!IsPlausiblePtr(city))
            return "";
        try
        {
            char* s = ((delegate* unmanaged[Cdecl]<nint, char*>)(moduleBase + (nint)CityGetNameRva))(city);
            return ReadWideStringFromFn((nint)s);
        }
        catch { return ""; }
    }

    public (byte Type, nint ItemPtr, bool SoldOut) GetMarketSlot(nint city, uint slot)
    {
        if (!IsPlausiblePtr(city) || slot >= 3)
            return (0, 0, true);
        try
        {
            byte type = ((delegate* unmanaged[Cdecl]<nint, uint, byte>)(moduleBase + (nint)CityGetMarketItemTypeRva))(city, slot);
            nint item = ((delegate* unmanaged[Cdecl]<nint, uint, nint>)(moduleBase + (nint)CityGetMarketItemDataRva))(city, slot);
            bool soldOut = ((delegate* unmanaged[Cdecl]<nint, uint, byte>)(moduleBase + (nint)CityIsMarketItemSoldOutRva))(city, slot) != 0;
            return (type, IsPlausiblePtr(item) ? item : 0, soldOut);
        }
        catch
        {
            return (0, 0, true);
        }
    }

    public ushort GetItemId(nint item) => IsPlausiblePtr(item) ? *(ushort*)(item + ItemIdOffset) : (ushort)0;

    public string ReadItemName(nint item)
    {
        if (!IsPlausiblePtr(item))
            return "";
        try
        {
            char* s = ((delegate* unmanaged[Cdecl]<nint, char*>)(moduleBase + (nint)ItemGetNameRva))(item);
            return ReadWideStringFromFn((nint)s);
        }
        catch { return ""; }
    }

    public string ReadItemTypeName(nint item)
    {
        if (!IsPlausiblePtr(item))
            return "";
        try
        {
            char* s = ((delegate* unmanaged[Cdecl]<nint, char*>)(moduleBase + (nint)ItemGetTypeNameRva))(item);
            return ReadWideStringFromFn((nint)s);
        }
        catch { return ""; }
    }

    public string ReadItemExplain(nint item)
    {
        if (!IsPlausiblePtr(item))
            return "";
        try
        {
            char* s = ((delegate* unmanaged[Cdecl]<nint, char*>)(moduleBase + (nint)ItemGetExplainRva))(item);
            return ReadWideStringFromFn((nint)s);
        }
        catch { return ""; }
    }

    public int ReadItemBuyPrice(nint item)
    {
        if (!IsPlausiblePtr(item))
            return 0;
        try
        {
            return ((delegate* unmanaged[Cdecl]<nint, byte, int>)(moduleBase + (nint)ItemUtilCalcPriceRva))(item, 1);
        }
        catch { return 0; }
    }

    public (byte ParamId, byte ParamValue) ReadItemParam(nint item)
    {
        if (!IsPlausiblePtr(item))
            return (0, 0);
        try
        {
            byte paramId = ((delegate* unmanaged[Cdecl]<nint, byte>)(moduleBase + (nint)ItemGetParamRva))(item);
            byte paramVal = ((delegate* unmanaged[Cdecl]<nint, byte>)(moduleBase + (nint)ItemGetParamValueRva))(item);
            return (paramId, paramVal);
        }
        catch { return (0, 0); }
    }

    public string ReadParamName(byte paramId)
    {
        if (paramId == 0)
            return "";
        try
        {
            char* s = ((delegate* unmanaged[Cdecl]<byte, char*>)(moduleBase + (nint)EventGetParamNameRva))(paramId);
            return ReadWideStringFromFn((nint)s);
        }
        catch { return ""; }
    }

    public (string SkillName, byte LevelUp) ReadItemSkill(nint item)
    {
        if (!IsPlausiblePtr(item))
            return ("", 0);
        try
        {
            nint skill = ((delegate* unmanaged[Cdecl]<nint, nint>)(moduleBase + (nint)ItemGetSkillRva))(item);
            if (!IsPlausiblePtr(skill))
                return ("", 0);

            byte lv = ((delegate* unmanaged[Cdecl]<nint, byte>)(moduleBase + (nint)ItemGetSkillUpLevelRva))(item);
            char* s = ((delegate* unmanaged[Cdecl]<nint, char*>)(moduleBase + (nint)SkillGetNameRva))(skill);
            return (ReadWideStringFromFn((nint)s), lv);
        }
        catch { return ("", 0); }
    }

    public (byte EffectId, string Explain) ReadItemSpecialEffect(nint item)
    {
        if (!IsPlausiblePtr(item))
            return (0, "");
        try
        {
            byte effectId = ((delegate* unmanaged[Cdecl]<nint, byte>)(moduleBase + (nint)ItemGetSpecialEffectRva))(item);
            if (effectId == 0)
                return (0, "");

            char* s = ((delegate* unmanaged[Cdecl]<nint, char*>)(moduleBase + (nint)ItemUtilGetSpecialEffectExplainRva))(item);
            return (effectId, ReadWideStringFromFn((nint)s));
        }
        catch { return (0, ""); }
    }

    public nint GetItemOwnedPerson(nint item)
    {
        if (!IsPlausiblePtr(item))
            return 0;
        try
        {
            nint owner = ((delegate* unmanaged[Cdecl]<nint, nint>)(moduleBase + (nint)ItemGetOwnedPersonRva))(item);
            return IsPlausiblePtr(owner) ? owner : 0;
        }
        catch { return 0; }
    }

    public ushort GetOfficerId(nint person) => IsPlausiblePtr(person) ? *(ushort*)(person + PersonIdOffset) : (ushort)0;

    public string ReadOfficerName(nint person)
    {
        if (!IsPlausiblePtr(person))
            return "";
        try
        {
            char* s = ((delegate* unmanaged[Cdecl]<nint, char*>)(moduleBase + (nint)PersonGetNameRva))(person);
            return ReadWideStringFromFn((nint)s);
        }
        catch { return ""; }
    }

    public nint GetPersonInCity(nint person)
    {
        if (!IsPlausiblePtr(person))
            return 0;
        try
        {
            nint city = ((delegate* unmanaged[Cdecl]<nint, nint>)(moduleBase + (nint)PersonGetInCityRva))(person);
            return IsPlausiblePtr(city) ? city : 0;
        }
        catch { return 0; }
    }

    public byte GetPersonStatusId(nint person)
    {
        if (!IsPlausiblePtr(person))
            return 0;
        try { return ((delegate* unmanaged[Cdecl]<nint, byte>)(moduleBase + (nint)PersonGetStatusIdRva))(person); }
        catch { return 0; }
    }

    public bool IsPersonDead(nint person)
    {
        if (!IsPlausiblePtr(person))
            return true;
        try { return ((delegate* unmanaged[Cdecl]<nint, byte>)(moduleBase + (nint)PersonIsDeadRva))(person) != 0; }
        catch { return true; }
    }

    public nint GetPersonItemListAddr(nint person) =>
        IsPlausiblePtr(person) ? person + PersonItemListOffset : 0;

    // ── Native UI helpers ───────────────────────────────────────────────────

    public bool IsControlShown(nint ctrl)
    {
        if (!IsPlausiblePtr(ctrl))
            return false;
        return ((delegate* unmanaged[Cdecl]<nint, int>)(moduleBase + (nint)ControlIsShowRva))(ctrl) != 0;
    }

    public nint GetLayoutRootPane(nint layout)
    {
        if (!IsPlausiblePtr(layout))
            return 0;
        nint root = *(nint*)(layout + LayoutRootPaneOffset);
        return IsPlausiblePtr(root) ? root : 0;
    }

    public bool TryGetLayoutPanes(nint layout, out nint* panes, out int count)
    {
        panes = null;
        count = 0;
        if (!IsPlausiblePtr(layout))
            return false;

        nint* arr = *(nint**)(layout + UiMakerPanesOffset);
        int n = *(int*)(layout + UiMakerCountOffset);
        if (arr == null || !IsPlausiblePtr((nint)arr) || n <= 0 || n > 128)
            return false;

        panes = arr;
        count = n;
        return true;
    }

    public bool TryGetPaneLocalPos(nint pane, out float x, out float y)
    {
        x = 0;
        y = 0;
        if (!IsPlausiblePtr(pane))
            return false;

        FloatPoint pt = default;
        ((delegate* unmanaged[Cdecl]<nint, FloatPoint*, void>)(moduleBase + (nint)PaneGetPosRva))(pane, &pt);
        x = pt.X;
        y = pt.Y;
        return float.IsFinite(x) && float.IsFinite(y);
    }

    public bool TryGetPaneAbsPos(nint pane, out float x, out float y)
    {
        x = 0;
        y = 0;
        if (!IsPlausiblePtr(pane))
            return false;

        FloatPoint pt = default;
        ((delegate* unmanaged[Cdecl]<nint, FloatPoint*, void>)(moduleBase + (nint)PaneGetPosAbsRva))(pane, &pt);
        x = pt.X;
        y = pt.Y;
        return float.IsFinite(x) && float.IsFinite(y);
    }

    public byte GetPaneCenter(nint pane) =>
        IsPlausiblePtr(pane) ? *(byte*)(pane + PaneCenterOffset) : (byte)0;

    public byte GetPaneType(nint pane) =>
        IsPlausiblePtr(pane) ? *(byte*)(pane + PaneTypeOffset) : (byte)0;

    public string ReadPaneName(nint pane)
    {
        if (!IsPlausiblePtr(pane))
            return "";

        try
        {
            nint namePtr = *(nint*)(pane + PaneNamePtrOffset);
            if (!IsPlausiblePtr(namePtr))
                return "";

            return Marshal.PtrToStringAnsi(namePtr, 64)?.Split('\0')[0] ?? "";
        }
        catch
        {
            return "";
        }
    }

    public bool HasLayoutScaler(nint layout) =>
        IsPlausiblePtr(layout) && IsPlausiblePtr(*(nint*)(layout + LayoutScalerOffset));

    public bool TryGetLayoutScalerInfo(
        nint layout,
        out float scaleX,
        out float scaleY,
        out int templateW,
        out int templateH)
    {
        scaleX = 0f;
        scaleY = 0f;
        templateW = 0;
        templateH = 0;
        if (!IsPlausiblePtr(layout))
            return false;

        nint scaler = *(nint*)(layout + LayoutScalerOffset);
        if (!IsPlausiblePtr(scaler))
            return false;

        float sx = *(float*)(scaler + 0x10);
        float sy = *(float*)(scaler + 0x14);
        if (!float.IsFinite(sx) || !float.IsFinite(sy) || sx <= 0f || sy <= 0f)
            return false;

        scaleX = sx;
        scaleY = sy;

        nint originCache = *(nint*)(scaler + 0x20);
        if (IsPlausiblePtr(originCache))
        {
            templateW = *(int*)(originCache + 0x00);
            templateH = *(int*)(originCache + 0x04);
        }

        return true;
    }

    public int GetControlPrio(nint ctrl) =>
        IsPlausiblePtr(ctrl) ? *(int*)(ctrl + ControlPrioOffset) : 0;

    public void SetControlPrio(nint ctrl, int prio)
    {
        if (!IsPlausiblePtr(ctrl))
            return;

        ((delegate* unmanaged[Cdecl]<nint, int, void>)(moduleBase + (nint)ControlSetPrioRva))(ctrl, prio);
    }

    public uint GetControlSortWeight(nint ctrl) =>
        IsPlausiblePtr(ctrl) ? *(uint*)(ctrl + ControlSortWeightOffset) : 0;

    public void SetControlSortWeight(nint ctrl, uint weight)
    {
        if (!IsPlausiblePtr(ctrl))
            return;

        ((delegate* unmanaged[Cdecl]<nint, uint, void>)(moduleBase + (nint)ControlSetSortWeightRva))(ctrl, weight);
    }

    public void GetPaneSize(nint pane, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (!IsPlausiblePtr(pane))
            return;

        width = *(short*)(pane + PaneSizeWidthOffset);
        height = *(short*)(pane + PaneSizeHeightOffset);
    }

    public void GetPaneScale(nint pane, out float scaleX, out float scaleY)
    {
        scaleX = 1.0f;
        scaleY = 1.0f;
        if (!IsPlausiblePtr(pane))
            return;

        float sx = *(float*)(pane + PaneScaleOffset);
        float sy = *(float*)(pane + PaneScaleOffset + sizeof(float));
        if (float.IsFinite(sx) && float.IsFinite(sy))
        {
            scaleX = sx;
            scaleY = sy;
        }
    }

    public void GetPaneWorldScale(nint pane, out float worldScaleX, out float worldScaleY)
    {
        worldScaleX = 1.0f;
        worldScaleY = 1.0f;
        if (!IsPlausiblePtr(pane))
            return;

        float sx = *(float*)(pane + PaneWorldScaleOffset);
        float sy = *(float*)(pane + PaneWorldScaleOffset + sizeof(float));
        if (float.IsFinite(sx) && float.IsFinite(sy))
        {
            worldScaleX = sx;
            worldScaleY = sy;
        }
    }

    public void SetPaneSize(nint pane, int width, int height, bool setPos = false)
    {
        if (!IsPlausiblePtr(pane))
            return;

        ((delegate* unmanaged[Cdecl]<nint, int, int, byte, void>)(moduleBase + (nint)PaneSetSizeRva))(pane, width, height, setPos ? (byte)1 : (byte)0);
    }

    public void SetPaneScale(nint pane, float scaleX, float scaleY)
    {
        if (!IsPlausiblePtr(pane))
            return;

        FloatPoint sc = new() { X = scaleX, Y = scaleY };
        ((delegate* unmanaged[Cdecl]<nint, FloatPoint*, void>)(moduleBase + (nint)PaneSetScaleRva))(pane, &sc);
    }

    public void GetControlViewPos(nint ctrl, out float x, out float y)
    {
        x = 0;
        y = 0;
        if (!IsPlausiblePtr(ctrl))
            return;

        FloatPoint pos = *(FloatPoint*)(ctrl + ControlViewPosOffset);
        if (float.IsFinite(pos.X) && float.IsFinite(pos.Y))
        {
            x = pos.X;
            y = pos.Y;
        }
    }

    public void GetControlViewSize(nint ctrl, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (!IsPlausiblePtr(ctrl))
            return;

        width = *(int*)(ctrl + ControlViewSizeWidthOffset);
        height = *(int*)(ctrl + ControlViewSizeHeightOffset);
    }

    public void SetControlViewHeight(nint ctrl, int height)
    {
        if (!IsPlausiblePtr(ctrl))
            return;

        *(int*)(ctrl + ControlViewSizeHeightOffset) = height;
    }

    public bool TryGetLayoutScreenOrigin(nint layout, out float screenX, out float screenY)
    {
        screenX = 0;
        screenY = 0;
        if (!IsPlausiblePtr(layout))
            return false;

        float sumViewX = 0f;
        float sumViewY = 0f;
        int sumPrepX = 0;
        int sumPrepY = 0;
        nint current = layout;
        for (int i = 0; i < 8 && IsPlausiblePtr(current); i++)
        {
            FloatPoint pos = *(FloatPoint*)(current + ControlViewPosOffset);
            if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y))
                break;
            sumViewX += pos.X;
            sumViewY += pos.Y;

            int px = *(int*)(current + LayoutPrepareXOffset);
            int py = *(int*)(current + LayoutPrepareYOffset);
            if (Math.Abs(px) <= 8192 && Math.Abs(py) <= 8192)
            {
                sumPrepX += px;
                sumPrepY += py;
            }

            current = *(nint*)(current + ControlParentOffset);
        }

        if (MathF.Abs(sumViewX) > 1f || MathF.Abs(sumViewY) > 1f)
        {
            screenX = sumViewX;
            screenY = sumViewY;
            return true;
        }

        if (sumPrepX != 0 || sumPrepY != 0)
        {
            screenX = sumPrepX;
            screenY = sumPrepY;
            return true;
        }

        nint rootPane = GetLayoutRootPane(layout);
        if (rootPane != 0 && TryGetPaneAbsPos(rootPane, out float rx, out float ry))
        {
            screenX = rx;
            screenY = ry;
            return true;
        }

        return false;
    }

    public nint CreateStyledTextPane(
        nint layout,
        int localX,
        int localY,
        int width,
        int height,
        nint styleSourcePane,
        string initialText,
        int textAlign,
        int autoLineMode,
        int forcedFitMode)
    {
        if (!IsPlausiblePtr(layout) || !IsPlausiblePtr(styleSourcePane))
            return 0;

        TryReserveSceneNode(layout);

        nint pane;
        fixed (char* text = initialText)
        {
            pane = ((delegate* unmanaged[Cdecl]<nint, int, int, int, int, char*, nint>)(moduleBase + (nint)LayoutMakeTextRva))(
                layout, localX, localY, width, height, text);
        }

        if (!IsPlausiblePtr(pane))
            return 0;

        Buffer.MemoryCopy(
            (void*)(styleSourcePane + TextStyleBlockOffset),
            (void*)(pane + TextStyleBlockOffset),
            TextStyleBlockSize,
            TextStyleBlockSize);

        SetPanePos(pane, localX, localY);
        ((delegate* unmanaged[Cdecl]<nint, int, void>)(moduleBase + (nint)PaneSetTextAlignRva))(pane, textAlign);
        ((delegate* unmanaged[Cdecl]<nint, int, void>)(moduleBase + (nint)PaneSetAutoLineRva))(pane, autoLineMode);
        ((delegate* unmanaged[Cdecl]<nint, int, void>)(moduleBase + (nint)PaneSetForcedFitRva))(pane, forcedFitMode);
        SetPaneText(pane, initialText);
        SetPaneVisible(pane, true);
        return pane;
    }

    private void TryReserveSceneNode(nint layout)
    {
        nint sLayout = *(nint*)(layout + LayoutSLayoutOffset);
        if (!IsPlausiblePtr(sLayout))
            return;

        nint scene = *(nint*)(sLayout + SLayoutSceneOffset);
        if (!IsPlausiblePtr(scene))
            return;

        nint nodes = scene + SceneNodesOffset;
        nint* vtable = *(nint**)nodes;
        if (vtable == null || !IsPlausiblePtr((nint)vtable))
            return;

        nuint count = ((delegate* unmanaged[Cdecl]<nint, nuint>)vtable[3])(nodes);
        ((delegate* unmanaged[Cdecl]<nint, nuint, void>)vtable[12])(nodes, count + 1);
    }

    public void SetPaneText(nint pane, string text)
    {
        if (!IsPlausiblePtr(pane))
            return;

        fixed (char* ptr = text)
            ((delegate* unmanaged[Cdecl]<nint, char*, void>)(moduleBase + (nint)PaneSetTextRva))(pane, ptr);
    }

    public void SetPaneVisible(nint pane, bool visible)
    {
        if (!IsPlausiblePtr(pane))
            return;

        ((delegate* unmanaged[Cdecl]<nint, int, void>)(moduleBase + (nint)PaneSetIsShowRva))(pane, visible ? 1 : 0);
    }

    public void SetPanePos(nint pane, float x, float y)
    {
        if (!IsPlausiblePtr(pane))
            return;

        ((delegate* unmanaged[Cdecl]<nint, float, float, void>)(moduleBase + (nint)PaneSetPosRva))(pane, x, y);
    }

    public void SetPaneHeight(nint pane, int height, bool setPos = false)
    {
        if (!IsPlausiblePtr(pane))
            return;

        ((delegate* unmanaged[Cdecl]<nint, int, byte, void>)(moduleBase + (nint)PaneSetHRva))(pane, height, setPos ? (byte)1 : (byte)0);
    }

    public void SetPaneSizeByScale(nint pane, float scaleW, float scaleH, int isKeepMargin = 1)
    {
        if (!IsPlausiblePtr(pane))
            return;

        ((delegate* unmanaged[Cdecl]<nint, float, float, int, void>)(moduleBase + (nint)PaneSetSizeByScaleRva))(pane, scaleW, scaleH, isKeepMargin);
    }

    public void SetLayoutHeight(nint layout, int height)
    {
        if (!IsPlausiblePtr(layout))
            return;

        ((delegate* unmanaged[Cdecl]<nint, int, void>)(moduleBase + (nint)LayoutSetHRva))(layout, height);
    }

    public void SetLayoutSizeByScale(nint layout, float scaleW, float scaleH)
    {
        if (!IsPlausiblePtr(layout))
            return;

        ((delegate* unmanaged[Cdecl]<nint, float, float, void>)(moduleBase + (nint)LayoutSetSizeByScaleRva))(layout, scaleW, scaleH);
    }

    public void SetLayoutSizeByScaler(nint layout, int width, int height)
    {
        if (!IsPlausiblePtr(layout))
            return;

        ((delegate* unmanaged[Cdecl]<nint, int, int, void>)(moduleBase + (nint)LayoutSetToSizeByScalerRva))(layout, width, height);
    }

    public void SetLayoutSizeByScaleForWindow(nint layout, float scaleW, float scaleH)
    {
        if (!IsPlausiblePtr(layout))
            return;

        ((delegate* unmanaged[Cdecl]<nint, float, float, void>)(moduleBase + (nint)LayoutSetSizeByScaleForWindowRva))(layout, scaleW, scaleH);
    }

    public void SetLayoutPos(nint layout, int x, int y)
    {
        if (!IsPlausiblePtr(layout))
            return;

        ((delegate* unmanaged[Cdecl]<nint, int, int, void>)(moduleBase + (nint)LayoutSetPosIntRva))(layout, x, y);
    }

    public void SetLayoutVisible(nint layout, bool visible)
    {
        if (!IsPlausiblePtr(layout))
            return;

        ((delegate* unmanaged[Cdecl]<nint, int, void>)(moduleBase + (nint)LayoutSetIsShowRva))(layout, visible ? 1 : 0);
    }

    public void EndSubMenu(nint submenu)
    {
        if (!IsPlausiblePtr(submenu))
            return;

        ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)MenuEndMenuRva))(submenu);
    }

    // ── Native CmnButton creation & safe lifecycle management ───────────────

    public bool TryCreateMatchingButton(
        nint siblingBtn,
        int x,
        int y,
        int width,
        int height,
        nint parent,
        string label,
        out nint newBtn,
        out MatchedButtonKind kind)
    {
        newBtn = 0;
        kind = GetButtonKind(siblingBtn);
        if (kind == MatchedButtonKind.Unknown || !IsPlausiblePtr(parent))
            return false;

        int allocSize = kind switch
        {
            MatchedButtonKind.CmnButton => CmnButtonSize,
            MatchedButtonKind.CmnButtonS => CmnButtonSSize,
            MatchedButtonKind.CmnButtonSS => CmnButtonSSSize,
            _ => 0,
        };
        if (allocSize <= 0)
            return false;

        void* mem = NativeMemory.AllocZeroed((nuint)allocSize);
        if (mem == null)
            return false;

        nint btn = (nint)mem;
        bool constructed = false;
        bool initialized = false;
        try
        {
            switch (kind)
            {
                case MatchedButtonKind.CmnButton:
                    ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)CmnButtonCtorRva))(btn);
                    constructed = true;
                    ((delegate* unmanaged[Cdecl]<nint, int, int, int, int, nint, void>)(moduleBase + (nint)CmnButtonInitRva))(
                        btn, x, y, width, height, parent);
                    initialized = true;
                    break;
                case MatchedButtonKind.CmnButtonS:
                    ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)CmnButtonSCtorRva))(btn);
                    constructed = true;
                    ((delegate* unmanaged[Cdecl]<nint, int, int, int, int, nint, byte, void>)(moduleBase + (nint)CmnButtonSInitRva))(
                        btn, x, y, width, height, parent, 0);
                    initialized = true;
                    break;
                case MatchedButtonKind.CmnButtonSS:
                    ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)CmnButtonSSCtorRva))(btn);
                    constructed = true;
                    ((delegate* unmanaged[Cdecl]<nint, int, int, int, int, nint, void>)(moduleBase + (nint)CmnButtonSSInitRva))(
                        btn, x, y, width, height, parent);
                    initialized = true;
                    break;
            }

            if (!initialized)
            {
                DestroyOwnedButtonCore(parent, btn, kind, 0, constructed);
                return false;
            }

            fixed (char* ptr = label)
                ((delegate* unmanaged[Cdecl]<nint, char*, void>)(moduleBase + (nint)ButtonSetTextRva))(btn, ptr);

            SetControlPrio(btn, GetControlPrio(siblingBtn));
            SetControlSortWeight(btn, GetControlSortWeight(siblingBtn));
            SetLayoutPos(btn, x, y);
            SetLayoutVisible(btn, true);
            newBtn = btn;
            return true;
        }
        catch (Exception e)
        {
            SafeLog($"버튼 생성 실패 ({kind}): {e.Message}");
            DestroyOwnedButtonCore(parent, btn, kind, 0, constructed);
            return false;
        }
    }

    public void DestroyOwnedButton(nint parent, nint btn, MatchedButtonKind kind, nint engine)
    {
        if (!IsPlausiblePtr(btn) || kind == MatchedButtonKind.Unknown)
            return;

        DestroyOwnedButtonCore(parent, btn, kind, engine, callDtor: true);
    }

    private void DestroyOwnedButtonCore(nint parent, nint btn, MatchedButtonKind kind, nint engine, bool callDtor)
    {
        try
        {
            if (IsPlausiblePtr(parent))
                ((delegate* unmanaged[Cdecl]<nint, nint, void>)(moduleBase + (nint)ControlDelChildControlRva))(parent, btn);
        }
        catch { }

        try { ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)ButtonDelControlRva))(btn); }
        catch { }

        if (engine != 0 && IsPlausiblePtr(engine))
        {
            try { ((delegate* unmanaged[Cdecl]<nint, nint, void>)(moduleBase + (nint)ButtonTermRva))(btn, engine); }
            catch { }
        }

        if (callDtor)
        {
            try
            {
                ulong dtorRva = kind switch
                {
                    MatchedButtonKind.CmnButton => CmnButtonDtorRva,
                    MatchedButtonKind.CmnButtonS => CmnButtonSDtorRva,
                    MatchedButtonKind.CmnButtonSS => CmnButtonSSDtorRva,
                    _ => 0,
                };
                if (dtorRva != 0)
                    ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)dtorRva))(btn);
            }
            catch { }
        }

        try { NativeMemory.Free((void*)btn); }
        catch { }
    }

    public void ResizeButton(nint btn, int width, int height)
    {
        if (!IsPlausiblePtr(btn))
            return;
        ((delegate* unmanaged[Cdecl]<nint, int, int, byte, void>)(moduleBase + (nint)ButtonResizeRva))(btn, width, height, 0);
    }

    public void AddButtonControl(nint btn)
    {
        if (!IsPlausiblePtr(btn))
            return;
        ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)ButtonAddControlRva))(btn);
    }

    public void DelButtonControl(nint btn)
    {
        if (!IsPlausiblePtr(btn))
            return;
        ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)ButtonDelControlRva))(btn);
    }

    public void SetButtonFocus(nint btn)
    {
        if (!IsPlausiblePtr(btn))
            return;
        ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)ButtonOnSetFocusRva))(btn);
    }

    public void KillButtonFocus(nint btn)
    {
        if (!IsPlausiblePtr(btn))
            return;
        ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)ButtonOnKillFocusRva))(btn);
    }

    public void PressButton(nint btn)
    {
        if (!IsPlausiblePtr(btn))
            return;
        ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)ButtonOnPressRva))(btn);
    }

    public void ReleaseButton(nint btn)
    {
        if (!IsPlausiblePtr(btn))
            return;
        ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)ButtonOnReleaseRva))(btn);
    }

    // ── Win32 Cursor & Window helpers ───────────────────────────────────────

    public bool TryGetGameWindowHandle(out nint hwnd)
    {
        nint fg = GetForegroundWindow();
        if (fg != 0)
        {
            _ = GetWindowThreadProcessId(fg, out uint pid);
            if (pid == GetCurrentProcessId())
            {
                hwnd = fg;
                return true;
            }
        }

        try
        {
            nint main = Process.GetCurrentProcess().MainWindowHandle;
            if (main != 0)
            {
                hwnd = main;
                return true;
            }
        }
        catch { }

        hwnd = 0;
        return false;
    }

    public bool TryGetGameCursor(out float x, out float y)
    {
        x = 0;
        y = 0;

        nint hwnd = GetForegroundWindow();
        if (hwnd == 0)
            return false;

        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid != GetCurrentProcessId())
            return false;

        if (!GetCursorPos(out WinPoint cursor) ||
            !ScreenToClient(hwnd, ref cursor) ||
            !GetClientRect(hwnd, out WinRect bounds) ||
            bounds.Right <= 0 || bounds.Bottom <= 0)
        {
            return false;
        }

        nint screen = *(nint*)(moduleBase + (nint)ScreenInfoRva);
        double width = IsPlausiblePtr(screen) ? *(int*)(screen + 0x10) : 0;
        double height = IsPlausiblePtr(screen) ? *(int*)(screen + 0x14) : 0;
        if (width <= 0 || height <= 0)
        {
            width = 1920.0;
            height = 1080.0;
        }

        double across = cursor.X * width / bounds.Right;
        double down = cursor.Y * height / bounds.Bottom;

        if (width * 9.0 > height * 16.0)
        {
            x = (float)((across - (width - height * 16.0 / 9.0) / 2.0) * 1080.0 / height);
            y = (float)(down * 1080.0 / height);
        }
        else
        {
            x = (float)(across * 1920.0 / width);
            y = (float)((down - (height - width * 9.0 / 16.0) / 2.0) * 1920.0 / width);
        }

        return float.IsFinite(x) && float.IsFinite(y);
    }

    public bool IsLeftMouseDown() => (GetAsyncKeyState(VkLButton) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentProcessId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out WinPoint lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(nint hWnd, ref WinPoint lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hWnd, out WinRect lpRect);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
