using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using S8.Scripting;

namespace S8SocialSpousePages;

// Minimal verified bridge for SAN8RPK.exe (PE TimeDateStamp 0x69A67ED1).
// Hooks ONLY slot 0 (dtor), slot 1 (Operate), and slot 71 (SetPerson) on san8r::SocialRecordPersonSymbiotic::vftable.
internal sealed unsafe class NativeSocialRecordBridge
{
    private const uint ExpectedGameBuild = 0x69A67ED1;
    private const ushort ImageFileMachineAmd64 = 0x8664;
    private const ushort DosMagic = 0x5A4D;
    private const uint PeSignature = 0x00004550;
    private const ulong PointerMask = 0x0000FFFFFFFFFFFFUL;

    // Global pointers / tables (verified from SAN8RPK.pdb + xinput1_4.dll)
    private const ulong WorldRootRva = 0x02E98BC8;
    private const ulong ScreenInfoRva = 0x02EA67D8;
    private const ulong CurrentSocialRecordRva = 0x02EA6678;     // san8r::SocialRecordLayout::m_pCurrentSocialRecord
    private const ulong PtrPoolUseHeadRva = 0x034C8630;          // tlib::ptr_pool::ms_list.m_ppUseHead
    private const ulong PtrPoolMaxSizeRva = 0x034C8658;          // tlib::ptr_pool::ms_list.m_nMaxSize (0x034C8620 + 0x38)
    private const ulong PersonPtrListVtableRva = 0x02578A30;     // tlib::ptr_list<san8r::PersonData*>::vftable
    private const ulong PersonPtrListLockRva = 0x00010D10;       // tlib::ptr_list<...>::lock(void)

    // VTables & hooked slots (verified from SAN8RPK.exe .rdata + SAN8RPK.pdb)
    private const ulong SocialRecordLayoutVtableRva = 0x026DBA90;
    private const ulong SymbioticVtableRva = 0x026DB160;
    private const ulong SymbioticDtorRva = 0x006A03B0;           // slot 0  (+0x000)
    private const ulong SymbioticOperateRva = 0x01C87B30;        // slot 1  (+0x008)
    private const int SymbioticSetPersonSlotIndex = 71;          // slot 71 (+0x238)
    private const ulong SymbioticSetPersonRva = 0x01C876D0;      // slot 71 (+0x238)

    // Native functions (verified from SAN8RPK.pdb + xinput1_4.dll)
    private const ulong SocialRecordCreateListRva = 0x01C911C0;
    private const ulong SocialGroupListSortRva = 0x01C90830;
    private const ulong SocialGroupListDtorRva = 0x006A0180;
    private const ulong SocialRecordIsPlayingAddEffectRva = 0x01C8F9C0;
    private const ulong SocialPersonFaceUpdateAccompanyRva = 0x01C8B840;
    private const ulong PersonGetNameRva = 0x01713DB0;

    private const ulong ControlManagerInstanceRva = 0x0000F410;
    private const ulong ControlManagerIsExistRva = 0x01EC1F90;
    private const ulong ControlIsShowRva = 0x01EDE760;
    private const ulong LayoutMakeTextRva = 0x01EDAB20;
    private const ulong ApplyTextStyleFlagRva = 0x01D13550;
    private const ulong PaneGetPosAbsRva = 0x01D12120;
    private const ulong PaneGetTextUcs2Rva = 0x01D12620;
    private const ulong PaneSetTextRva = 0x01D154E0;
    private const ulong PaneSetIsShowRva = 0x01D15BC0;
    private const ulong PaneSetPosRva = 0x01D12640;
    private const ulong PaneSetFontColorRva = 0x01D167B0;

    // Matches S8ModManager spouse-pages text style flag (xinput1_4.dll 0x1801A1508).
    private const ulong PagerTextStyleFlag = 0x28000010UL;

    // Field offsets (verified from SAN8RPK.pdb)
    private const int ControlParentOffset = 0x008;               // ICmnControl::m_pParent
    private const int ControlViewPosOffset = 0x020;              // ICmnControl::m_View.m_Pos (FloatPoint)
    private const int LayoutSLayoutOffset = 0x098;               // CCmnLayout::m_pSLayout
    private const int LayoutRootPaneOffset = 0x0A0;              // CCmnLayout::m_pRootPane
    private const int LayoutPrepareXOffset = 0x12C;              // CCmnLayout::m_nPrepareX (int)
    private const int LayoutPrepareYOffset = 0x130;              // CCmnLayout::m_nPrepareY (int)
    private const int SLayoutSceneOffset = 0x010;                // CStaticScreenLayoutObject::m_pKSCLLayout
    private const int SceneNodesOffset = 0x018;                  // CLayout node array
    private const int UiMakerPanesOffset = 0x148;                // CUILayout::m_cUIMaker.m_ppPane
    private const int UiMakerCountOffset = 0x150;                // CUILayout::m_cUIMaker.m_nPartsNum
    private const int PaneSizeWidthOffset = 0x0F0;               // CPaneBase::size_.width (short)
    private const int PaneSizeHeightOffset = 0x0F2;              // CPaneBase::size_.height (short)
    private const int TextStyleBlockOffset = 0x1B8;              // CTextBoxPane::alphaBlend_ + fontSetting_
    private const int TextStyleBlockSize = 0x264 - 0x1B8;        // 0xAC bytes (matches NativeFameBridge)
    private const int PersonIdOffset = 0x008;                    // PersonData::m_ID

    private const int SocialLayoutKeyPersonCtrlOffset = 0x1D0;   // SocialRecordLayout::m_pKeyPerson
    private const int SocialLayoutPersonListOffset = 0x1D8;      // SocialRecordLayout::m_pPersonList[4]
    private const int SocialLayoutSubMenuOffset = 0x200;         // SocialRecordLayout::m_pSubMenu
    private const int SocialLayoutFinishOffset = 0x208;          // SocialRecordLayout::m_bFinish (bool)
    private const int SocialLayoutArgsKeyPersonOffset = 0x210;   // SocialRecordLayout::m_Args.m_pKeyPerson
    private const int SocialLayoutEnableOperateOffset = 0x620;   // SocialRecordLayout::m_bEnableOperate (int)
    private const int SocialLayoutAccompanyPersonOffset = 0x650; // SocialRecordLayout::m_pAccompanyPerson
    private const int KeyPersonCtrlPersonOffset = 0x1B8;         // SocialRecordKeyPerson::m_pPerson

    private const int SymbioticFacesOffset = 0x1C8;              // SocialRecordPersonSymbiotic::m_pFace[14]
    public const int SymbioticFaceCount = 14;
    private const int SocialFacePersonOffset = 0x1D0;            // SocialPersonFace::m_pPerson

    private const int SocialPersonGroupListSize = 0xA8;
    private const int GroupListAllPersonOffset = 0x08;           // m_AllPerson (tlib::ptr_list<PersonData*>)
    private const int GroupListGroupsOffset = 0x18;              // m_Group[7] (each 0x10 bytes)
    private const int GroupListCount = 7;
    private const int GroupListStride = 0x10;
    private const int GroupMarriageIndex = 1;                    // san8r::SOCIAL_GROUP_ID::GROUP_MARRIAGE
    private const int GroupListNumsOffset = 0x88;                // m_GroupNum[7]

    private const int MaxSpouseListWalk = 512;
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

    private static NativeSocialRecordBridge? activeInstance;
    private static int activeFlag;

    private nint moduleBase;
    private SocialSpousePagerController? controller;
    private Action<string>? logger;

    private bool hooksInstalled;
    private nint originalDtorPtr;
    private nint originalOperatePtr;
    private nint originalSetPersonPtr;
    private nint installedDtorDetour;
    private nint installedOperateDetour;
    private nint installedSetPersonDetour;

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

        nint vtable = module + (nint)SymbioticVtableRva;
        nint expectedDtor = module + (nint)SymbioticDtorRva;
        nint expectedOperate = module + (nint)SymbioticOperateRva;
        nint expectedSetPerson = module + (nint)SymbioticSetPersonRva;

        nint slot0 = *(nint*)vtable;
        nint slot1 = *(nint*)(vtable + sizeof(nint));
        nint slot71 = *(nint*)(vtable + SymbioticSetPersonSlotIndex * sizeof(nint));

        if (slot0 != expectedDtor || slot1 != expectedOperate || slot71 != expectedSetPerson)
        {
            reason = $"SocialRecordPersonSymbiotic vtable 불일치 (slot0=0x{slot0:X}, slot1=0x{slot1:X}, slot71=0x{slot71:X}).";
            return false;
        }

        reason = "";
        return true;
    }

    public bool Install(SocialSpousePagerController pagerController, Action<string> log)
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
            log("다른 NativeSocialRecordBridge 인스턴스가 이미 활성화되어 있습니다.");
            return false;
        }

        moduleBase = module;
        controller = pagerController;
        logger = log;

        originalDtorPtr = module + (nint)SymbioticDtorRva;
        originalOperatePtr = module + (nint)SymbioticOperateRva;
        originalSetPersonPtr = module + (nint)SymbioticSetPersonRva;

        installedDtorDetour = (nint)(delegate* unmanaged[Cdecl]<nint, uint, nint>)&OnSymbioticDestroy;
        installedOperateDetour = (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnSymbioticOperate;
        installedSetPersonDetour = (nint)(delegate* unmanaged[Cdecl]<nint, int, nint, nint, int, int, void>)&OnSymbioticSetPerson;

        activeInstance = this;
        Volatile.Write(ref activeFlag, 1);

        nint vtable = module + (nint)SymbioticVtableRva;
        nint slot0Addr = vtable;
        nint slot1Addr = vtable + sizeof(nint);
        nint slot71Addr = vtable + SymbioticSetPersonSlotIndex * sizeof(nint);

        try
        {
            GameCode.Write(slot0Addr, BitConverter.GetBytes(installedDtorDetour));
            GameCode.Write(slot1Addr, BitConverter.GetBytes(installedOperateDetour));
            GameCode.Write(slot71Addr, BitConverter.GetBytes(installedSetPersonDetour));

            hooksInstalled = true;
            log($"SocialRecordPersonSymbiotic vtable 연결 완료 (build={ExpectedGameBuild:X8}, module=0x{module:X}, slots=0,1,71).");
            return true;
        }
        catch (Exception e)
        {
            Volatile.Write(ref activeFlag, 0);
            TryRestoreVtableSlot(slot71Addr, installedSetPersonDetour, originalSetPersonPtr);
            TryRestoreVtableSlot(slot1Addr, installedOperateDetour, originalOperatePtr);
            TryRestoreVtableSlot(slot0Addr, installedDtorDetour, originalDtorPtr);
            installedDtorDetour = 0;
            installedOperateDetour = 0;
            installedSetPersonDetour = 0;
            originalDtorPtr = 0;
            originalOperatePtr = 0;
            originalSetPersonPtr = 0;
            activeInstance = null;
            controller = null;
            log($"SocialRecordPersonSymbiotic vtable 연결 실패(롤백 완료): {e.Message}");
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

        nint vtable = moduleBase + (nint)SymbioticVtableRva;
        bool dtorOk = TryRestoreVtableSlot(vtable, installedDtorDetour, originalDtorPtr);
        bool operateOk = TryRestoreVtableSlot(vtable + sizeof(nint), installedOperateDetour, originalOperatePtr);
        bool setPersonOk = TryRestoreVtableSlot(vtable + SymbioticSetPersonSlotIndex * sizeof(nint), installedSetPersonDetour, originalSetPersonPtr);

        SafeLog($"SocialRecordPersonSymbiotic vtable 해제 완료 (dtor={dtorOk}, operate={operateOk}, setPerson={setPersonOk}).");

        hooksInstalled = false;
        installedDtorDetour = 0;
        installedOperateDetour = 0;
        installedSetPersonDetour = 0;
        originalDtorPtr = 0;
        originalOperatePtr = 0;
        originalSetPersonPtr = 0;
        controller = null;
        if (activeInstance == this)
            activeInstance = null;
    }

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

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint OnSymbioticDestroy(nint layout, uint flags)
    {
        var instance = activeInstance;
        nint original = instance?.originalDtorPtr ?? 0;

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.controller?.OnSymbioticDestroy(layout); }
            catch (Exception e) { instance.SafeLog($"OnSymbioticDestroy 오류: {e.Message}"); }
        }

        if (original == 0)
            return 0;

        return ((delegate* unmanaged[Cdecl]<nint, uint, nint>)original)(layout, flags);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSymbioticOperate(nint layout, nint engine)
    {
        var instance = activeInstance;
        nint original = instance?.originalOperatePtr ?? 0;

        if (original != 0)
            ((delegate* unmanaged[Cdecl]<nint, nint, void>)original)(layout, engine);

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.controller?.OnSymbioticOperate(layout); }
            catch (Exception e) { instance.SafeLog($"OnSymbioticOperate 오류: {e.Message}"); }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSymbioticSetPerson(nint layout, int nIndex, nint personData, nint keyPerson, int effect, int bLock)
    {
        var instance = activeInstance;
        nint original = instance?.originalSetPersonPtr ?? 0;

        if (original != 0)
            ((delegate* unmanaged[Cdecl]<nint, int, nint, nint, int, int, void>)original)(layout, nIndex, personData, keyPerson, effect, bLock);

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.controller?.OnSymbioticSetPerson(layout, nIndex, personData, keyPerson, effect, bLock); }
            catch (Exception e) { instance.SafeLog($"OnSymbioticSetPerson 오류: {e.Message}"); }
        }
    }

    public void CallOriginalSetPerson(nint symbiotic, int index, nint personData, nint keyPerson, int effect, int bLock)
    {
        if (originalSetPersonPtr == 0 || !IsPlausiblePtr(symbiotic))
            return;

        ((delegate* unmanaged[Cdecl]<nint, int, nint, nint, int, int, void>)originalSetPersonPtr)(
            symbiotic, index, personData, keyPerson, effect, bLock);
    }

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

    public bool TryFindSocialRecordLayout(nint symbiotic, out nint socialLayout)
    {
        socialLayout = 0;
        if (!IsPlausiblePtr(symbiotic))
            return false;

        nint expectedVtable = moduleBase + (nint)SocialRecordLayoutVtableRva;
        nint current = symbiotic;
        for (int i = 0; i < 4; i++)
        {
            if (!IsPlausiblePtr(current))
                break;

            if (*(nint*)current == expectedVtable)
            {
                socialLayout = current;
                return true;
            }

            current = *(nint*)(current + ControlParentOffset);
        }

        nint globalCurrent = *(nint*)(moduleBase + (nint)CurrentSocialRecordRva);
        if (IsPlausiblePtr(globalCurrent) &&
            *(nint*)globalCurrent == expectedVtable &&
            *(nint*)(globalCurrent + SocialLayoutPersonListOffset) == symbiotic)
        {
            socialLayout = globalCurrent;
            return true;
        }

        return false;
    }

    public nint GetKeyPerson(nint socialLayout)
    {
        if (!IsPlausiblePtr(socialLayout))
            return 0;

        nint argsKey = *(nint*)(socialLayout + SocialLayoutArgsKeyPersonOffset);
        if (IsPlausiblePtr(argsKey) && GetOfficerId(argsKey) != 0)
            return argsKey;

        nint keyCtrl = *(nint*)(socialLayout + SocialLayoutKeyPersonCtrlOffset);
        if (IsPlausiblePtr(keyCtrl))
        {
            nint ctrlPerson = *(nint*)(keyCtrl + KeyPersonCtrlPersonOffset);
            if (IsPlausiblePtr(ctrlPerson) && GetOfficerId(ctrlPerson) != 0)
                return ctrlPerson;
        }

        return 0;
    }

    public nint GetAccompanyPerson(nint socialLayout)
    {
        if (!IsPlausiblePtr(socialLayout))
            return 0;

        nint accompany = *(nint*)(socialLayout + SocialLayoutAccompanyPersonOffset);
        return IsPlausiblePtr(accompany) && GetOfficerId(accompany) != 0 ? accompany : 0;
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

    // Calls game's own SocialRecordLayout::CreateList + SocialPersonGroupList::Sort
    // so spouse filtering and ordering match vanilla 상관도 identically.
    public nint[] QuerySortedSpouses(nint keyPerson)
    {
        if (!IsPlausiblePtr(keyPerson) || GetOfficerId(keyPerson) == 0)
            return [];

        byte* buf = stackalloc byte[SocialPersonGroupListSize];
        Unsafe.InitBlockUnaligned(buf, 0, SocialPersonGroupListSize);

        nint ptrListVtable = moduleBase + (nint)PersonPtrListVtableRva;
        var lockPtrList = (delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)PersonPtrListLockRva);

        // Pre-seed vtables so finally (~SocialPersonGroupList) is always safe on partial init.
        *(nint*)(buf + GroupListAllPersonOffset) = ptrListVtable;
        for (int i = 0; i < GroupListCount; i++)
            *(nint*)(buf + GroupListGroupsOffset + i * GroupListStride) = ptrListVtable;

        var result = new List<nint>();
        var seen = new HashSet<nint>();

        try
        {
            // Every tlib::ptr_list must call lock() to allocate a valid m_unique_link slot
            // from tlib::ptr_pool::ms_list before CreateList/Sort touch it.
            nint allListPtr = (nint)(buf + GroupListAllPersonOffset);
            *(nint*)(allListPtr + 8) = 0;
            lockPtrList(allListPtr);
            if (!IsPlausiblePtr(*(nint*)(allListPtr + 8)))
                return [];

            for (int i = 0; i < GroupListCount; i++)
            {
                nint groupListPtr = (nint)(buf + GroupListGroupsOffset + i * GroupListStride);
                *(nint*)(groupListPtr + 8) = 0;
                lockPtrList(groupListPtr);
                if (!IsPlausiblePtr(*(nint*)(groupListPtr + 8)))
                    return [];
            }

            ((delegate* unmanaged[Cdecl]<nint, nint, void>)(moduleBase + (nint)SocialRecordCreateListRva))(keyPerson, (nint)buf);
            ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)SocialGroupListSortRva))((nint)buf);

            int marriageOffset = GroupListGroupsOffset + GroupMarriageIndex * GroupListStride;
            nint uniqueLink = *(nint*)(buf + marriageOffset + 8);
            int expectedCount = *(int*)(buf + GroupListNumsOffset + GroupMarriageIndex * sizeof(int));

            if (IsPlausiblePtr(uniqueLink) && expectedCount > 0)
            {
                nint* useHeads = *(nint**)(moduleBase + (nint)PtrPoolUseHeadRva);
                uint maxSize = *(uint*)(moduleBase + (nint)PtrPoolMaxSizeRva);
                if (useHeads != null && IsPlausiblePtr((nint)useHeads))
                {
                    uint uniqueId = *(uint*)uniqueLink;
                    if (uniqueId < maxSize)
                    {
                        nint node = useHeads[uniqueId];
                        int steps = 0;

                        while (IsPlausiblePtr(node) && steps++ < MaxSpouseListWalk)
                        {
                            nint person = *(nint*)node;
                            if (IsPlausiblePtr(person) && GetOfficerId(person) != 0 && seen.Add(person))
                                result.Add(person);

                            node = *(nint*)(node + 8);
                        }
                    }
                }
            }
        }
        finally
        {
            ((delegate* unmanaged[Cdecl]<nint, void>)(moduleBase + (nint)SocialGroupListDtorRva))((nint)buf);
        }

        return [.. result];
    }

    public bool IsSocialLayoutInteractive(nint socialLayout, nint symbiotic)
    {
        if (!IsPlausiblePtr(socialLayout) || !IsPlausiblePtr(symbiotic))
            return false;

        if (!IsControlShown(symbiotic) || !IsControlShown(socialLayout))
            return false;

        if (*(byte*)(socialLayout + SocialLayoutFinishOffset) != 0)
            return false;

        if (*(int*)(socialLayout + SocialLayoutEnableOperateOffset) == 0)
            return false;

        bool playingAdd = ((delegate* unmanaged[Cdecl]<nint, byte>)(moduleBase + (nint)SocialRecordIsPlayingAddEffectRva))(socialLayout) != 0;
        if (playingAdd)
            return false;

        nint subMenu = *(nint*)(socialLayout + SocialLayoutSubMenuOffset);
        if (IsPlausiblePtr(subMenu) && IsControlShown(subMenu))
            return false;

        nint ctrlMgr = ((delegate* unmanaged[Cdecl]<nint>)(moduleBase + (nint)ControlManagerInstanceRva))();
        if (!IsPlausiblePtr(ctrlMgr))
            return false;

        return ((delegate* unmanaged[Cdecl]<nint, nint, int>)(moduleBase + (nint)ControlManagerIsExistRva))(ctrlMgr, symbiotic) != 0;
    }

    public bool TryGetSymbioticFace(nint symbiotic, int index, out nint face)
    {
        face = 0;
        if (!IsPlausiblePtr(symbiotic) || (uint)index >= SymbioticFaceCount)
            return false;

        nint ptr = *(nint*)(symbiotic + SymbioticFacesOffset + index * sizeof(nint));
        if (!IsPlausiblePtr(ptr))
            return false;

        face = ptr;
        return true;
    }

    public nint GetFacePerson(nint face)
    {
        if (!IsPlausiblePtr(face))
            return 0;

        nint person = *(nint*)(face + SocialFacePersonOffset);
        return IsPlausiblePtr(person) && GetOfficerId(person) != 0 ? person : 0;
    }

    public bool TryGetFaceLocalPos(nint symbiotic, nint face, out float lx, out float ly)
    {
        lx = 0f;
        ly = 0f;
        if (!IsPlausiblePtr(symbiotic) || !IsPlausiblePtr(face))
            return false;

        nint symRoot = GetLayoutRootPane(symbiotic);
        nint faceRoot = GetLayoutRootPane(face);
        if (symRoot != 0 && faceRoot != 0 &&
            TryGetPaneAbsPos(symRoot, out float sx, out float sy) &&
            TryGetPaneAbsPos(faceRoot, out float fx, out float fy))
        {
            float dx = fx - sx;
            float dy = fy - sy;
            if (MathF.Abs(dx) > 0.5f || MathF.Abs(dy) > 0.5f)
            {
                lx = dx;
                ly = dy;
                return true;
            }
        }

        FloatPoint viewPos = *(FloatPoint*)(face + ControlViewPosOffset);
        if (float.IsFinite(viewPos.X) && float.IsFinite(viewPos.Y) &&
            (MathF.Abs(viewPos.X) > 0.5f || MathF.Abs(viewPos.Y) > 0.5f))
        {
            lx = viewPos.X;
            ly = viewPos.Y;
            return true;
        }

        int prepX = *(int*)(face + LayoutPrepareXOffset);
        int prepY = *(int*)(face + LayoutPrepareYOffset);
        if (Math.Abs(prepX) <= 8192 && Math.Abs(prepY) <= 8192)
        {
            lx = prepX;
            ly = prepY;
            return true;
        }

        return false;
    }

    public void UpdateFaceAccompany(nint face, nint accompanyPerson)
    {
        if (!IsPlausiblePtr(face) || !IsPlausiblePtr(accompanyPerson))
            return;

        ((delegate* unmanaged[Cdecl]<nint, nint, void>)(moduleBase + (nint)SocialPersonFaceUpdateAccompanyRva))(face, accompanyPerson);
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

    public bool IsControlShown(nint ctrl)
    {
        if (!IsPlausiblePtr(ctrl))
            return false;

        return ((delegate* unmanaged[Cdecl]<nint, int>)(moduleBase + (nint)ControlIsShowRva))(ctrl) != 0;
    }

    public bool TryWalkControlViewPos(nint ctrl, out float x, out float y)
    {
        x = 0f;
        y = 0f;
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
        x = 0f;
        y = 0f;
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
        nint layout,
        out float screenX,
        out float screenY,
        out float rootAbsX,
        out float rootAbsY,
        out string originSource)
    {
        screenX = 0f;
        screenY = 0f;
        rootAbsX = 0f;
        rootAbsY = 0f;
        originSource = "None";

        nint rootPane = GetLayoutRootPane(layout);
        bool rootOk = rootPane != 0 && TryGetPaneAbsPos(rootPane, out rootAbsX, out rootAbsY);
        bool walkViewOk = TryWalkControlViewPos(layout, out float viewX, out float viewY);
        bool walkPrepOk = TryWalkLayoutPreparePos(layout, out float prepX, out float prepY);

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

    public bool TryGetPaneAbsPos(nint pane, out float x, out float y)
    {
        x = 0f;
        y = 0f;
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

    public nint CreatePagerPane(
        nint symbiotic,
        int localX,
        int localY,
        int width,
        int height,
        nint styleSourcePane,
        string initialText)
    {
        if (!IsPlausiblePtr(symbiotic))
            return 0;

        TryReserveSceneNode(symbiotic);

        nint pane;
        fixed (char* text = initialText)
        {
            pane = ((delegate* unmanaged[Cdecl]<nint, int, int, int, int, char*, nint>)(moduleBase + (nint)LayoutMakeTextRva))(
                symbiotic, localX, localY, width, height, text);
        }

        if (!IsPlausiblePtr(pane))
            return 0;

        if (IsPlausiblePtr(styleSourcePane))
        {
            Buffer.MemoryCopy(
                (void*)(styleSourcePane + TextStyleBlockOffset),
                (void*)(pane + TextStyleBlockOffset),
                TextStyleBlockSize,
                TextStyleBlockSize);
        }
        else
        {
            ((delegate* unmanaged[Cdecl]<nint, ulong, void>)(moduleBase + (nint)ApplyTextStyleFlagRva))(pane, PagerTextStyleFlag);
        }

        SetPanePos(pane, localX, localY);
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

    public void SetPaneFontColor(nint pane, int colorProp)
    {
        if (!IsPlausiblePtr(pane))
            return;

        ((delegate* unmanaged[Cdecl]<nint, int, void>)(moduleBase + (nint)PaneSetFontColorRva))(pane, colorProp);
    }

    public bool TryGetGameCursor(out float x, out float y)
    {
        x = 0f;
        y = 0f;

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
