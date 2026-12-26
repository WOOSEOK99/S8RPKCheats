using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using S8.Scripting;

namespace S8FameEditor;

internal enum EditorSection : byte
{
    Fame = 0,
    Params = 1,
    Condition = 2,
    Ability = 3,
    Skill = 4,
}

internal enum FameKind : byte
{
    Martial = 0,
    Civil = 1,
    Infamy = 2,
}

// Minimal verified bridge for SAN8RPK.exe (PE TimeDateStamp 0x69A67ED1).
// Hooks ONLY slot 0 (dtor) and slot 1 (CCmnLayout::Operate) on the 5 detail layout vtables.
internal sealed unsafe class NativeFameBridge
{
    private const uint ExpectedGameBuild = 0x69A67ED1;
    private const ushort ImageFileMachineAmd64 = 0x8664;
    private const ushort DosMagic = 0x5A4D;
    private const uint PeSignature = 0x00004550;

    // Global pointers
    private const ulong WorldRootRva = 0x02E98BC8;
    private const ulong ScreenInfoRva = 0x02EA67D8;

    // VTables & verified slots (verified in SAN8RPK.exe .rdata + SAN8RPK.pdb)
    private const ulong PersonDialogVtableRva = 0x025AA848;
    private const ulong CommonOperateRva = 0x01EDFBC0;

    private const ulong FameLayoutVtableRva = 0x026FB978;
    private const ulong FameLayoutDtorRva = 0x006AEBF0;
    private const ulong FameLayoutSetPersonRva = 0x01CCF3A0;

    private const ulong ParamLayoutVtableRva = 0x026FBDF8;
    private const ulong ParamLayoutDtorRva = 0x006AECF0;
    private const ulong ParamLayoutSetPersonRva = 0x01CCE310;

    private const ulong ConditionLayoutVtableRva = 0x026FC278;
    private const ulong ConditionLayoutDtorRva = 0x006AEB70;
    private const ulong ConditionLayoutSetPersonRva = 0x01CD0A10;

    private const ulong AbilityLayoutVtableRva = 0x026FA9B8;
    private const ulong AbilityLayoutDtorRva = 0x006AF770;
    private const ulong AbilityLayoutSetPersonRva = 0x01CFEF60;

    private const ulong SkillLayoutVtableRva = 0x026FABF8;
    private const ulong SkillLayoutDtorRva = 0x006AF7F0;
    private const ulong SkillLayoutSetPersonRva = 0x01CFF110;

    // Field offsets (verified from SAN8RPK.pdb)
    private const int ControlParentOffset = 0x008;           // ICmnControl::m_pParent
    private const int ControlViewPosOffset = 0x020;          // ICmnControl::m_View.m_Pos (FloatPoint)
    private const int ControlStatusFlagsOffset = 0x040;      // ICmnControl::m_Status.m_Status.flags (uint)
    private const int LayoutSLayoutOffset = 0x098;           // CCmnLayout::m_pSLayout
    private const int LayoutRootPaneOffset = 0x0A0;          // CCmnLayout::m_pRootPane
    private const int LayoutPrepareXOffset = 0x12C;          // CCmnLayout::m_nPrepareX (int)
    private const int LayoutPrepareYOffset = 0x130;          // CCmnLayout::m_nPrepareY (int)
    private const int SLayoutSceneOffset = 0x010;            // CStaticScreenLayoutObject::m_pKSCLLayout
    private const int SceneNodesOffset = 0x018;              // CLayout node array
    private const int UiMakerPanesOffset = 0x148;            // CUILayout::m_cUIMaker.m_ppPane
    private const int UiMakerCountOffset = 0x150;            // CUILayout::m_cUIMaker.m_nPartsNum
    private const int TabDataOffset = 0x158;                 // CCmnTab::m_Data
    private const int PersonDialogTabOffset = 0x598;         // CInfoDetailDlgBase<PersonData>::m_pTab
    private const int PersonDialogFocusOffset = 0x5C8;       // CInfoDetailDlgBase<PersonData>::m_pFocusData
    private const int PersonDialogLastDrawOffset = 0x5D8;    // CInfoDetailDlgBase<PersonData>::m_pLastDrawData
    private const int InfoParamSetLayoutsOffset = 0x1C8;     // InfoParamLayout::m_pSetParamLayouts[5]
    private const int InfoAbilitySetLayoutsOffset = 0x1A8;   // InfoAbilityLayout::m_pSetAbilityLayout[7]
    private const int InfoSkillSetLayoutsOffset = 0x1A8;     // InfoSkillLayout::m_pSetSkillLayout[4]
    private const int PersonIdOffset = 0x008;                // PersonData::m_ID
    private const int PersonStatusPtrOffset = 0x010;         // PersonData::m_pStatus
    private const int PersonForcePtrOffset = 0x018;          // PersonData::m_pForce
    private const int StatusIdOffset = 0x008;                // StatusData::m_ID (byte)
    private const int StatusStrategyPointMaxOffset = 0x00D;  // StatusData::m_strategyPointMax (byte)
    private const int PaneSizeWidthOffset = 0x0F0;           // CPaneBase::size_.width (short)
    private const int PaneSizeHeightOffset = 0x0F2;          // CPaneBase::size_.height (short)
    private const int TextStyleBlockOffset = 0x1B8;          // CTextBoxPane alphaBlend_ + fontSetting_
    public const int TextStyleBlockSize = 0x264 - 0x1B8;     // 0xAC bytes (matches S8ModManager native_menus.inl)

    // Native functions (verified from SAN8RPK.pdb)
    private const ulong GetParamBaseRva = 0x017118D0;
    private const ulong SetParamBaseRva = 0x017118F0;
    private const ulong GetParamExpRva = 0x0170CEF0;
    private const ulong SetParamExpRva = 0x016F5AD0;

    private const ulong GetMartialFameRva = 0x01711B90;
    private const ulong GetCulturalFameRva = 0x01711BA0;
    private const ulong GetBadFameRva = 0x01711BB0;
    private const ulong SetMartialFameRva = 0x01711BC0;
    private const ulong SetCulturalFameRva = 0x01711C00;
    private const ulong SetBadFameRva = 0x01711C40;

    private const ulong GetAchivementRva = 0x017130A0;
    private const ulong SetAchivementRva = 0x01713110;
    private const ulong GetSalaryRva = 0x0170C350;
    private const ulong GetMoneyRva = 0x017117B0;
    private const ulong SetMoneyRva = 0x01712620;
    private const ulong GetLoyaltyRva = 0x01711CE0;
    private const ulong SetLoyaltyRva = 0x01711CF0;
    private const ulong GetStrategyPointRva = 0x0170CFA0;
    private const ulong SetStrategyPointRva = 0x016F6500;
    private const ulong GetActPointRva = 0x01711880;
    private const ulong SetActPointRva = 0x01711840;
    private const ulong GetActPointMaxRva = 0x016F6330;

    private const ulong GetEnabledAbilityRva = 0x01713280;
    private const ulong SetEnabledAbilityRva = 0x017133C0;
    private const ulong GetEnabledSkillBaseRva = 0x01713150;
    private const ulong SetEnabledSkillBaseRva = 0x017131E0;
    private const ulong GetHowToRva = 0x0170B280;
    private const ulong SetHowToRva = 0x016F5A90;

    private const ulong PersonGetNameRva = 0x01713DB0;

    private const ulong ControlIsShowRva = 0x01EDE760;
    private const ulong LayoutMakeTextRva = 0x01EDAB20;
    private const ulong PaneGetPosAbsRva = 0x01D12120;
    private const ulong PaneGetTextUcs2Rva = 0x01D12620;
    private const ulong PaneSetTextRva = 0x01D154E0;
    private const ulong PaneSetIsShowRva = 0x01D15BC0;
    private const ulong PaneSetPosRva = 0x01D12640;
    private const ulong PaneSetFontColorRva = 0x01D167B0;

    private const int VkLButton = 0x01;
    private const ulong PointerMask = 0x0000FFFFFFFFFFFFUL;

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

    private struct VtableHookSlot
    {
        public EditorSection Section;
        public string Name;
        public ulong VtableRva;
        public ulong DtorRva;
        public ulong OperateRva;
        public ulong SetPersonRva;
        public nint OriginalDtorPtr;
        public nint OriginalOperatePtr;
        public nint InstalledDtorDetour;
        public nint InstalledOperateDetour;
    }

    private static NativeFameBridge? activeInstance;
    private static int activeFlag;

    private nint moduleBase;
    private FamePanelController? controller;
    private Action<string>? logger;

    private bool hooksInstalled;
    private VtableHookSlot[] hookSlots = [];

    public nint ModuleBase => moduleBase;
    public bool IsInstalled => hooksInstalled;

    private static VtableHookSlot[] CreateDefaultHookSlots() =>
    [
        new() { Section = EditorSection.Fame, Name = "InfoFameLayout", VtableRva = FameLayoutVtableRva, DtorRva = FameLayoutDtorRva, OperateRva = CommonOperateRva, SetPersonRva = FameLayoutSetPersonRva },
        new() { Section = EditorSection.Params, Name = "InfoParamLayout", VtableRva = ParamLayoutVtableRva, DtorRva = ParamLayoutDtorRva, OperateRva = CommonOperateRva, SetPersonRva = ParamLayoutSetPersonRva },
        new() { Section = EditorSection.Condition, Name = "InfoPersonConditionLayout", VtableRva = ConditionLayoutVtableRva, DtorRva = ConditionLayoutDtorRva, OperateRva = CommonOperateRva, SetPersonRva = ConditionLayoutSetPersonRva },
        new() { Section = EditorSection.Ability, Name = "InfoAbilityLayout", VtableRva = AbilityLayoutVtableRva, DtorRva = AbilityLayoutDtorRva, OperateRva = CommonOperateRva, SetPersonRva = AbilityLayoutSetPersonRva },
        new() { Section = EditorSection.Skill, Name = "InfoSkillLayout", VtableRva = SkillLayoutVtableRva, DtorRva = SkillLayoutDtorRva, OperateRva = CommonOperateRva, SetPersonRva = SkillLayoutSetPersonRva },
    ];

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

        foreach (var slot in CreateDefaultHookSlots())
        {
            nint vtable = module + (nint)slot.VtableRva;
            nint expectedDtor = module + (nint)slot.DtorRva;
            nint expectedOperate = module + (nint)slot.OperateRva;

            nint slot0 = *(nint*)vtable;
            nint slot1 = *(nint*)(vtable + sizeof(nint));

            if (slot0 != expectedDtor || slot1 != expectedOperate)
            {
                reason = $"{slot.Name} vtable 불일치 (slot0=0x{slot0:X}, slot1=0x{slot1:X}).";
                return false;
            }
        }

        reason = "";
        return true;
    }

    public bool Install(FamePanelController panelController, Action<string> log)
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
            log("다른 NativeFameBridge 인스턴스가 이미 활성화되어 있습니다.");
            return false;
        }

        moduleBase = module;
        controller = panelController;
        logger = log;

        var slots = CreateDefaultHookSlots();
        for (int i = 0; i < slots.Length; i++)
        {
            slots[i].OriginalDtorPtr = module + (nint)slots[i].DtorRva;
            slots[i].OriginalOperatePtr = module + (nint)slots[i].OperateRva;
            (slots[i].InstalledDtorDetour, slots[i].InstalledOperateDetour) = GetDetourPair(slots[i].Section);
        }

        hookSlots = slots;
        activeInstance = this;
        Volatile.Write(ref activeFlag, 1);

        int patchedCount = 0;
        try
        {
            for (int i = 0; i < hookSlots.Length; i++)
            {
                nint vtable = module + (nint)hookSlots[i].VtableRva;
                GameCode.Write(vtable, BitConverter.GetBytes(hookSlots[i].InstalledDtorDetour));
                GameCode.Write(vtable + sizeof(nint), BitConverter.GetBytes(hookSlots[i].InstalledOperateDetour));
                patchedCount++;
            }

            hooksInstalled = true;
            log($"무장정보 vtable 5종 연결 완료 (build={ExpectedGameBuild:X8}, module=0x{module:X}).");
            return true;
        }
        catch (Exception e)
        {
            Volatile.Write(ref activeFlag, 0);
            for (int i = patchedCount - 1; i >= 0; i--)
            {
                nint vtable = module + (nint)hookSlots[i].VtableRva;
                TryRestoreVtableSlot(vtable, hookSlots[i].InstalledDtorDetour, hookSlots[i].OriginalDtorPtr);
                TryRestoreVtableSlot(vtable + sizeof(nint), hookSlots[i].InstalledOperateDetour, hookSlots[i].OriginalOperatePtr);
            }
            hookSlots = [];
            activeInstance = null;
            controller = null;
            log($"무장정보 vtable 연결 실패(롤백 완료): {e.Message}");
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

        try
        {
            controller?.CleanupAllForUnload();
        }
        catch (Exception e)
        {
            SafeLog($"UI 정리 중 오류: {e.Message}");
        }

        int restored = 0;
        for (int i = 0; i < hookSlots.Length; i++)
        {
            nint vtable = moduleBase + (nint)hookSlots[i].VtableRva;
            bool dtorOk = TryRestoreVtableSlot(vtable, hookSlots[i].InstalledDtorDetour, hookSlots[i].OriginalDtorPtr);
            bool operateOk = TryRestoreVtableSlot(vtable + sizeof(nint), hookSlots[i].InstalledOperateDetour, hookSlots[i].OriginalOperatePtr);
            if (dtorOk && operateOk)
                restored++;
        }

        SafeLog($"무장정보 vtable 해제 완료 ({restored}/{hookSlots.Length}).");

        hooksInstalled = false;
        hookSlots = [];
        controller = null;
        if (activeInstance == this)
            activeInstance = null;
    }

    private static (nint Dtor, nint Operate) GetDetourPair(EditorSection section) => section switch
    {
        EditorSection.Fame => (
            (nint)(delegate* unmanaged[Cdecl]<nint, uint, nint>)&OnFameLayoutDestroy,
            (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnFameLayoutOperate),
        EditorSection.Params => (
            (nint)(delegate* unmanaged[Cdecl]<nint, uint, nint>)&OnParamLayoutDestroy,
            (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnParamLayoutOperate),
        EditorSection.Condition => (
            (nint)(delegate* unmanaged[Cdecl]<nint, uint, nint>)&OnConditionLayoutDestroy,
            (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnConditionLayoutOperate),
        EditorSection.Ability => (
            (nint)(delegate* unmanaged[Cdecl]<nint, uint, nint>)&OnAbilityLayoutDestroy,
            (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnAbilityLayoutOperate),
        EditorSection.Skill => (
            (nint)(delegate* unmanaged[Cdecl]<nint, uint, nint>)&OnSkillLayoutDestroy,
            (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnSkillLayoutOperate),
        _ => throw new ArgumentOutOfRangeException(nameof(section)),
    };

    private static bool TryRestoreVtableSlot(nint slotAddress, nint expectedCurrent, nint originalValue)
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

    private static nint DispatchDestroy(EditorSection section, nint layout, uint flags)
    {
        var instance = activeInstance;
        nint original = instance != null ? instance.GetOriginalDtor(section) : 0;

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.controller?.OnLayoutDestroy(section, layout); }
            catch (Exception e) { instance.SafeLog($"OnLayoutDestroy({section}) 오류: {e.Message}"); }
        }

        if (original == 0)
            return 0;

        return ((delegate* unmanaged[Cdecl]<nint, uint, nint>)original)(layout, flags);
    }

    private static void DispatchOperate(EditorSection section, nint layout, nint engine)
    {
        var instance = activeInstance;
        nint original = instance != null ? instance.GetOriginalOperate(section) : 0;

        if (original != 0)
            ((delegate* unmanaged[Cdecl]<nint, nint, void>)original)(layout, engine);

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.controller?.OnLayoutOperate(section, layout); }
            catch (Exception e) { instance.SafeLog($"OnLayoutOperate({section}) 오류: {e.Message}"); }
        }
    }

    private nint GetOriginalDtor(EditorSection section)
    {
        int idx = (int)section;
        return (uint)idx < (uint)hookSlots.Length ? hookSlots[idx].OriginalDtorPtr : 0;
    }

    private nint GetOriginalOperate(EditorSection section)
    {
        int idx = (int)section;
        return (uint)idx < (uint)hookSlots.Length ? hookSlots[idx].OriginalOperatePtr : 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint OnFameLayoutDestroy(nint layout, uint flags) => DispatchDestroy(EditorSection.Fame, layout, flags);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnFameLayoutOperate(nint layout, nint engine) => DispatchOperate(EditorSection.Fame, layout, engine);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint OnParamLayoutDestroy(nint layout, uint flags) => DispatchDestroy(EditorSection.Params, layout, flags);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnParamLayoutOperate(nint layout, nint engine) => DispatchOperate(EditorSection.Params, layout, engine);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint OnConditionLayoutDestroy(nint layout, uint flags) => DispatchDestroy(EditorSection.Condition, layout, flags);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnConditionLayoutOperate(nint layout, nint engine) => DispatchOperate(EditorSection.Condition, layout, engine);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint OnAbilityLayoutDestroy(nint layout, uint flags) => DispatchDestroy(EditorSection.Ability, layout, flags);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnAbilityLayoutOperate(nint layout, nint engine) => DispatchOperate(EditorSection.Ability, layout, engine);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint OnSkillLayoutDestroy(nint layout, uint flags) => DispatchDestroy(EditorSection.Skill, layout, flags);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSkillLayoutOperate(nint layout, nint engine) => DispatchOperate(EditorSection.Skill, layout, engine);

    public static bool IsPlausiblePtr(nint ptr)
    {
        ulong value = unchecked((ulong)ptr);
        return value > 0x10000 && value == (value & PointerMask);
    }

    public bool HasLiveWorldRoot()
    {
        nint root = *(nint*)(moduleBase + (nint)WorldRootRva);
        return IsPlausiblePtr(root);
    }

    public bool TryFindPersonDialog(nint fameLayout, out nint dialog)
    {
        dialog = 0;
        nint expectedVtable = moduleBase + (nint)PersonDialogVtableRva;
        nint current = fameLayout;

        for (int i = 0; i < 6; i++)
        {
            if (!IsPlausiblePtr(current))
                return false;

            if (*(nint*)current == expectedVtable)
            {
                dialog = current;
                return true;
            }

            current = *(nint*)(current + ControlParentOffset);
        }

        return false;
    }

    // Plain memory reads only — zero native function calls.
    public nint GetDisplayedPerson(nint dialog, out string source)
    {
        source = "None";
        if (!IsPlausiblePtr(dialog))
            return 0;

        nint tab = *(nint*)(dialog + PersonDialogTabOffset);
        if (IsPlausiblePtr(tab))
        {
            nint tabData = *(nint*)(tab + TabDataOffset);
            if (IsPlausiblePtr(tabData) && GetOfficerId(tabData) != 0)
            {
                source = "TabData";
                return tabData;
            }
        }

        nint focused = *(nint*)(dialog + PersonDialogFocusOffset);
        if (IsPlausiblePtr(focused) && GetOfficerId(focused) != 0)
        {
            source = "FocusData";
            return focused;
        }

        nint lastDraw = *(nint*)(dialog + PersonDialogLastDrawOffset);
        if (IsPlausiblePtr(lastDraw) && GetOfficerId(lastDraw) != 0)
        {
            source = "LastDrawData";
            return lastDraw;
        }

        return 0;
    }

    public ushort GetOfficerId(nint person)
    {
        if (!IsPlausiblePtr(person))
            return 0;
        return *(ushort*)(person + PersonIdOffset);
    }

    public string ReadOfficerName(nint person)
    {
        if (!IsPlausiblePtr(person))
            return "";

        try
        {
            char* namePtr = ((delegate* unmanaged[Cdecl]<nint, char*>)(moduleBase + (nint)PersonGetNameRva))(person);
            if (namePtr == null || !IsPlausiblePtr((nint)namePtr))
                return "";

            return Marshal.PtrToStringUni((nint)namePtr) ?? "";
        }
        catch
        {
            return "";
        }
    }

    public nint GetControlParent(nint ctrl)
    {
        if (!IsPlausiblePtr(ctrl))
            return 0;
        nint parent = *(nint*)(ctrl + ControlParentOffset);
        return IsPlausiblePtr(parent) ? parent : 0;
    }

    public uint GetControlStatusFlags(nint ctrl)
    {
        if (!IsPlausiblePtr(ctrl))
            return 0;
        return *(uint*)(ctrl + ControlStatusFlagsOffset);
    }

    public bool TryWalkControlViewPos(nint ctrl, out float x, out float y)
    {
        x = 0;
        y = 0;
        if (!IsPlausiblePtr(ctrl))
            return false;

        float sumX = 0f;
        float sumY = 0f;
        nint current = ctrl;
        for (int i = 0; i < 8 && IsPlausiblePtr(current); i++)
        {
            FloatPoint pos = *(FloatPoint*)(current + ControlViewPosOffset);
            if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y))
                return false;
            sumX += pos.X;
            sumY += pos.Y;
            current = *(nint*)(current + ControlParentOffset);
        }

        x = sumX;
        y = sumY;
        return true;
    }

    public bool TryWalkLayoutPreparePos(nint ctrl, out float x, out float y)
    {
        x = 0;
        y = 0;
        if (!IsPlausiblePtr(ctrl))
            return false;

        int sumX = 0;
        int sumY = 0;
        nint current = ctrl;
        for (int i = 0; i < 8 && IsPlausiblePtr(current); i++)
        {
            int px = *(int*)(current + LayoutPrepareXOffset);
            int py = *(int*)(current + LayoutPrepareYOffset);
            if (Math.Abs(px) <= 8192 && Math.Abs(py) <= 8192)
            {
                sumX += px;
                sumY += py;
            }
            current = *(nint*)(current + ControlParentOffset);
        }

        x = sumX;
        y = sumY;
        return true;
    }

    public bool TryGetLayoutScreenOrigin(
        nint fameLayout,
        out float screenX,
        out float screenY,
        out float rootAbsX,
        out float rootAbsY,
        out string originSource)
    {
        screenX = 0;
        screenY = 0;
        rootAbsX = 0;
        rootAbsY = 0;
        originSource = "None";

        nint rootPane = GetLayoutRootPane(fameLayout);
        bool rootOk = rootPane != 0 && TryGetPaneAbsPos(rootPane, out rootAbsX, out rootAbsY);
        bool walkViewOk = TryWalkControlViewPos(fameLayout, out float viewX, out float viewY);
        bool walkPrepOk = TryWalkLayoutPreparePos(fameLayout, out float prepX, out float prepY);

        if (walkViewOk && (MathF.Abs(viewX) > 1f || MathF.Abs(viewY) > 1f))
        {
            screenX = viewX;
            screenY = viewY;
            originSource = "WalkViewPos";
            return rootOk;
        }

        if (walkPrepOk && (MathF.Abs(prepX) > 1f || MathF.Abs(prepY) > 1f))
        {
            screenX = prepX;
            screenY = prepY;
            originSource = "WalkPreparePos";
            return rootOk;
        }

        if (rootOk)
        {
            screenX = rootAbsX;
            screenY = rootAbsY;
            originSource = "RootPaneAbs";
            return true;
        }

        return false;
    }

    public nint GetLayoutRootPane(nint fameLayout)
    {
        if (!IsPlausiblePtr(fameLayout))
            return 0;
        nint root = *(nint*)(fameLayout + LayoutRootPaneOffset);
        return IsPlausiblePtr(root) ? root : 0;
    }

    public bool TryGetLayoutPanes(nint fameLayout, out nint* panes, out int count)
    {
        panes = null;
        count = 0;
        if (!IsPlausiblePtr(fameLayout))
            return false;

        nint* arr = *(nint**)(fameLayout + UiMakerPanesOffset);
        int n = *(int*)(fameLayout + UiMakerCountOffset);
        if (arr == null || !IsPlausiblePtr((nint)arr) || n <= 0 || n > 128)
            return false;

        panes = arr;
        count = n;
        return true;
    }

    public void GetStatusInfo(nint person, out byte statusId, out byte strategyPointMax, out bool hasForce)
    {
        statusId = 0;
        strategyPointMax = 0;
        hasForce = false;
        if (!IsPlausiblePtr(person))
            return;

        nint statusPtr = *(nint*)(person + PersonStatusPtrOffset);
        if (IsPlausiblePtr(statusPtr))
        {
            statusId = *(byte*)(statusPtr + StatusIdOffset);
            strategyPointMax = *(byte*)(statusPtr + StatusStrategyPointMaxOffset);
        }

        nint forcePtr = *(nint*)(person + PersonForcePtrOffset);
        hasForce = IsPlausiblePtr(forcePtr);
    }

    public nint TryGetFirstParamTextPane(nint paramLayout)
    {
        if (!IsPlausiblePtr(paramLayout))
            return 0;

        nint setParam0 = *(nint*)(paramLayout + InfoParamSetLayoutsOffset);
        if (!IsPlausiblePtr(setParam0))
            return 0;

        if (!TryGetLayoutPanes(setParam0, out nint* panes, out int count) || count < 1)
            return 0;

        nint pane = panes[0];
        return IsPlausiblePtr(pane) ? pane : 0;
    }

    public nint TryGetFirstSubLayoutBodyTextPane(EditorSection section, nint layout)
    {
        if (!IsPlausiblePtr(layout))
            return 0;

        int offset = section switch
        {
            EditorSection.Ability => InfoAbilitySetLayoutsOffset,
            EditorSection.Skill => InfoSkillSetLayoutsOffset,
            _ => -1,
        };
        if (offset < 0)
            return 0;

        nint sub0 = *(nint*)(layout + offset);
        if (!IsPlausiblePtr(sub0))
            return 0;

        if (!TryGetLayoutPanes(sub0, out nint* panes, out int count) || count < 2)
            return 0;

        nint pane = panes[1]; // InfoSetAbilitiesLayout::LAYER_TEXT_0 / InfoSetSkillsLayout::LAYER_TEXT_0
        return IsPlausiblePtr(pane) ? pane : 0;
    }

    public byte GetParamBase(nint person, byte paramId) =>
        ((delegate* unmanaged[Cdecl]<nint, byte, byte>)(moduleBase + (nint)GetParamBaseRva))(person, paramId);

    public void SetParamBase(nint person, byte paramId, byte value) =>
        ((delegate* unmanaged[Cdecl]<nint, byte, byte, void>)(moduleBase + (nint)SetParamBaseRva))(person, value, paramId);

    public ushort GetParamExp(nint person, byte paramId) =>
        ((delegate* unmanaged[Cdecl]<nint, byte, ushort>)(moduleBase + (nint)GetParamExpRva))(person, paramId);

    public void SetParamExp(nint person, byte paramId, ushort value) =>
        ((delegate* unmanaged[Cdecl]<nint, ushort, byte, void>)(moduleBase + (nint)SetParamExpRva))(person, value, paramId);

    public ushort GetAchievement(nint person) =>
        ((delegate* unmanaged[Cdecl]<nint, ushort>)(moduleBase + (nint)GetAchivementRva))(person);

    public void SetAchievement(nint person, ushort value) =>
        ((delegate* unmanaged[Cdecl]<nint, ushort, void>)(moduleBase + (nint)SetAchivementRva))(person, value);

    public ushort GetSalary(nint person) =>
        ((delegate* unmanaged[Cdecl]<nint, ushort>)(moduleBase + (nint)GetSalaryRva))(person);

    public uint GetMoney(nint person) =>
        (uint)Math.Max(0, ((delegate* unmanaged[Cdecl]<nint, int>)(moduleBase + (nint)GetMoneyRva))(person));

    public void SetMoney(nint person, uint value) =>
        ((delegate* unmanaged[Cdecl]<nint, uint, void>)(moduleBase + (nint)SetMoneyRva))(person, value);

    public byte GetLoyalty(nint person) =>
        ((delegate* unmanaged[Cdecl]<nint, byte>)(moduleBase + (nint)GetLoyaltyRva))(person);

    public void SetLoyalty(nint person, byte value) =>
        ((delegate* unmanaged[Cdecl]<nint, byte, void>)(moduleBase + (nint)SetLoyaltyRva))(person, value);

    public byte GetStrategyPoint(nint person) =>
        ((delegate* unmanaged[Cdecl]<nint, byte>)(moduleBase + (nint)GetStrategyPointRva))(person);

    public void SetStrategyPoint(nint person, byte value) =>
        ((delegate* unmanaged[Cdecl]<nint, byte, void>)(moduleBase + (nint)SetStrategyPointRva))(person, value);

    public byte GetActPoint(nint person) =>
        ((delegate* unmanaged[Cdecl]<nint, byte>)(moduleBase + (nint)GetActPointRva))(person);

    public void SetActPoint(nint person, byte value) =>
        ((delegate* unmanaged[Cdecl]<nint, byte, void>)(moduleBase + (nint)SetActPointRva))(person, value);

    public byte GetActPointMax(nint person) =>
        ((delegate* unmanaged[Cdecl]<nint, byte>)(moduleBase + (nint)GetActPointMaxRva))(person);

    public byte GetEnabledAbility(nint person, byte abilityId) =>
        ((delegate* unmanaged[Cdecl]<nint, byte, byte>)(moduleBase + (nint)GetEnabledAbilityRva))(person, abilityId);

    public void SetEnabledAbility(nint person, byte abilityId, byte level) =>
        ((delegate* unmanaged[Cdecl]<nint, byte, byte, void>)(moduleBase + (nint)SetEnabledAbilityRva))(person, level, abilityId);

    public byte GetEnabledSkillBase(nint person, byte skillId) =>
        ((delegate* unmanaged[Cdecl]<nint, byte, byte>)(moduleBase + (nint)GetEnabledSkillBaseRva))(person, skillId);

    public void SetEnabledSkillBase(nint person, byte skillId, byte level) =>
        ((delegate* unmanaged[Cdecl]<nint, byte, byte, void>)(moduleBase + (nint)SetEnabledSkillBaseRva))(person, level, skillId);

    public byte GetHowTo(nint person, byte howToId) =>
        ((delegate* unmanaged[Cdecl]<nint, byte, byte>)(moduleBase + (nint)GetHowToRva))(person, howToId);

    public void SetHowTo(nint person, byte howToId, byte value) =>
        ((delegate* unmanaged[Cdecl]<nint, byte, byte, void>)(moduleBase + (nint)SetHowToRva))(person, value, howToId);

    public ushort GetFame(nint person, FameKind kind)
    {
        ulong rva = kind switch
        {
            FameKind.Martial => GetMartialFameRva,
            FameKind.Civil => GetCulturalFameRva,
            FameKind.Infamy => GetBadFameRva,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        return ((delegate* unmanaged[Cdecl]<nint, ushort>)(moduleBase + (nint)rva))(person);
    }

    public void SetFame(nint person, FameKind kind, ushort value)
    {
        ulong rva = kind switch
        {
            FameKind.Martial => SetMartialFameRva,
            FameKind.Civil => SetCulturalFameRva,
            FameKind.Infamy => SetBadFameRva,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        ((delegate* unmanaged[Cdecl]<nint, ushort, void>)(moduleBase + (nint)rva))(person, value);
    }

    public void RefreshLayout(EditorSection section, nint layout, nint person)
    {
        if (!IsPlausiblePtr(layout) || !IsPlausiblePtr(person))
            return;

        ulong rva = section switch
        {
            EditorSection.Fame => FameLayoutSetPersonRva,
            EditorSection.Params => ParamLayoutSetPersonRva,
            EditorSection.Condition => ConditionLayoutSetPersonRva,
            EditorSection.Ability => AbilityLayoutSetPersonRva,
            EditorSection.Skill => SkillLayoutSetPersonRva,
            _ => throw new ArgumentOutOfRangeException(nameof(section)),
        };

        ((delegate* unmanaged[Cdecl]<nint, nint, void>)(moduleBase + (nint)rva))(layout, person);
    }

    public void RefreshFameLayout(nint fameLayout, nint person) =>
        RefreshLayout(EditorSection.Fame, fameLayout, person);

    public bool IsControlShown(nint ctrl)
    {
        if (!IsPlausiblePtr(ctrl))
            return false;

        return ((delegate* unmanaged[Cdecl]<nint, int>)(moduleBase + (nint)ControlIsShowRva))(ctrl) != 0;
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

    public void GetPaneSize(nint pane, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (!IsPlausiblePtr(pane))
            return;

        width = *(short*)(pane + PaneSizeWidthOffset);
        height = *(short*)(pane + PaneSizeHeightOffset);
    }

    public string ReadPaneText(nint pane)
    {
        if (!IsPlausiblePtr(pane))
            return "";

        char* textPtr = ((delegate* unmanaged[Cdecl]<nint, char*>)(moduleBase + (nint)PaneGetTextUcs2Rva))(pane);
        if (textPtr == null || !IsPlausiblePtr((nint)textPtr))
            return "";

        return Marshal.PtrToStringUni((nint)textPtr) ?? "";
    }

    public nint CreateEditButtonPane(
        nint fameLayout,
        int localX,
        int localY,
        int width,
        int height,
        nint styleSourcePane,
        string label = "편집")
    {
        if (!IsPlausiblePtr(fameLayout) || !IsPlausiblePtr(styleSourcePane))
            return 0;

        TryReserveSceneNode(fameLayout);

        nint pane;
        fixed (char* text = label)
        {
            pane = ((delegate* unmanaged[Cdecl]<nint, int, int, int, int, char*, nint>)(moduleBase + (nint)LayoutMakeTextRva))(
                fameLayout, localX, localY, width, height, text);
        }

        if (!IsPlausiblePtr(pane))
            return 0;

        Buffer.MemoryCopy(
            (void*)(styleSourcePane + TextStyleBlockOffset),
            (void*)(pane + TextStyleBlockOffset),
            TextStyleBlockSize,
            TextStyleBlockSize);

        SetPanePos(pane, localX, localY);
        SetPaneText(pane, label);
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

    public void SetPaneFontColor(nint pane, int colorProp)
    {
        if (!IsPlausiblePtr(pane))
            return;

        ((delegate* unmanaged[Cdecl]<nint, int, void>)(moduleBase + (nint)PaneSetFontColorRva))(pane, colorProp);
    }

    public byte[] SaveFontBlock(nint pane)
    {
        var block = new byte[TextStyleBlockSize];
        if (IsPlausiblePtr(pane))
            Marshal.Copy(pane + TextStyleBlockOffset, block, 0, TextStyleBlockSize);
        return block;
    }

    public void RestoreFontBlock(nint pane, byte[] block)
    {
        if (!IsPlausiblePtr(pane) || block.Length != TextStyleBlockSize)
            return;

        Marshal.Copy(block, 0, pane + TextStyleBlockOffset, TextStyleBlockSize);
    }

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
        catch
        {
        }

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

        // Exact 16:9 letterbox/pillarbox projection matching S8ModManager native_slider.inl game_cursor.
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
