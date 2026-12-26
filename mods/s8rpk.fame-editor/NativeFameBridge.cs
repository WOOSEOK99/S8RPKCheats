using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using S8.Scripting;

namespace S8FameEditor;

internal enum FameKind : byte
{
    Martial = 0,
    Civil = 1,
    Infamy = 2,
}

// Verified against SAN8RPK.exe (PE TimeDateStamp 0x69A67ED1), SAN8RPK.pdb, and S8ModManager sources.
internal sealed unsafe class NativeFameBridge
{
    private const uint ExpectedGameBuild = 0x69A67ED1;
    private const ushort ImageFileMachineAmd64 = 0x8664;
    private const ushort DosMagic = 0x5A4D;
    private const uint PeSignature = 0x00004550;

    // Global pointers
    private const ulong WorldRootRva = 0x02E98BC8;
    private const ulong ScreenInfoRva = 0x02EA67D8;

    // VTables & verified slots
    private const ulong PersonDialogVtableRva = 0x025AA848;
    private const ulong BasicPageVtableRva = 0x026F9768;          // san8r::InfoDetailPersonDefault::vftable
    private const int BasicPageUpdateDataSlotOffset = 0x238;       // slot 71: UpdateData
    private const ulong BasicPageUpdateDataRva = 0x01CC3200;       // san8r::InfoDetailPersonDefault::UpdateData
    private const ulong FameLayoutVtableRva = 0x026FB978;
    private const ulong FameLayoutDtorRva = 0x006AEBF0;      // slot 0 (+0x000)
    private const ulong FameLayoutOperateRva = 0x01EDFBC0;   // slot 1 (+0x008)

    // Field offsets
    private const int ControlParentOffset = 0x008;           // ICmnControl::m_pParent
    private const int ControlViewPosOffset = 0x020;          // ICmnControl::m_View.m_Pos (FloatPoint)
    private const int ControlStatusFlagsOffset = 0x040;      // ICmnControl::m_Status.m_Status.flags (uint)
    private const int LayoutSLayoutOffset = 0x098;           // CCmnLayout::m_pSLayout
    private const int LayoutRootPaneOffset = 0x0A0;          // CCmnLayout::m_pRootPane
    private const int SLayoutSceneOffset = 0x010;            // CStaticScreenLayoutObject::m_pKSCLLayout
    private const int SceneNodesOffset = 0x018;              // CLayout node array
    private const int UiMakerPanesOffset = 0x148;            // CUILayout::m_cUIMaker.m_ppPane
    private const int UiMakerCountOffset = 0x150;            // CUILayout::m_cUIMaker.m_nPartsNum
    private const int TabDataOffset = 0x158;                 // CCmnTab::m_Data
    private const int BasicPageFameLayoutOffset = 0x1C0;     // InfoDetailPersonDefault::m_pFameLayout
    private const int PersonDialogTabOffset = 0x598;         // CInfoDetailDlgBase<PersonData>::m_pTab
    private const int PersonDialogFocusOffset = 0x5C8;       // CInfoDetailDlgBase<PersonData>::m_pFocusData
    private const int PersonDialogLastDrawOffset = 0x5D8;    // CInfoDetailDlgBase<PersonData>::m_pLastDrawData
    private const int PersonIdOffset = 0x008;                // PersonData::m_ID
    private const int PaneSizeWidthOffset = 0x0F0;           // CPaneBase::size_.width (short)
    private const int PaneSizeHeightOffset = 0x0F2;          // CPaneBase::size_.height (short)
    private const int TextStyleBlockOffset = 0x1B8;          // CTextBoxPane alphaBlend_ + fontSetting_
    public const int TextStyleBlockSize = 0x264 - 0x1B8;     // 0xAC bytes (matches S8ModManager native_menus.inl)
    private const int DialogSetOperatePadOffset = 0x120;     // CUILayout::SetIsOperatePad (slot 36)

    // Native functions
    private const ulong GetMartialFameRva = 0x01711B90;
    private const ulong GetCulturalFameRva = 0x01711BA0;
    private const ulong GetBadFameRva = 0x01711BB0;
    private const ulong SetMartialFameRva = 0x01711BC0;
    private const ulong SetCulturalFameRva = 0x01711C00;
    private const ulong SetBadFameRva = 0x01711C40;

    private const ulong FameLayoutSetPersonRva = 0x01CCF3A0;
    private const ulong PersonDialogGetDisplayedDataRva = 0x000DBC20;
    private const ulong ControlIsShowRva = 0x01EDE760;
    private const ulong ControlGetPosAbsRva = 0x01EDECA0;
    private const ulong LayoutMakeTextRva = 0x01EDAB20;
    private const ulong PaneGetPosAbsRva = 0x01D12120;
    private const ulong PaneGetTextUcs2Rva = 0x01D12620;
    private const ulong PaneSetTextRva = 0x01D154E0;
    private const ulong PaneSetIsShowRva = 0x01D15BC0;
    private const ulong PaneSetPosRva = 0x01D12640;
    private const ulong PaneSetFontColorRva = 0x01D167B0;

    private const ulong GameStateManagerInstanceRva = 0x0000F0B0;
    private const ulong PushCalculatorDialogRva = 0x00173120;

    private const int CalculatorAcceptedResult = 0x7FFFFFFD;
    private const int CalculatorViewPriority = 0x1A;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct CalculatorArgs
    {
        public int X;
        public int Y;
        public nint Title;
        public int Min;
        public int Max;
        public int* ValuePtr;
        public int ViewPrio;
        public int Padding;
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x40)]
    private struct StdFunction64
    {
        [FieldOffset(0x00)] public nint Vtable;
        [FieldOffset(0x08)] public long Token;
        [FieldOffset(0x38)] public nint Impl;
    }

    private static NativeFameBridge? activeInstance;
    private static int activeFlag;

    private nint moduleBase;
    private FamePanelController? controller;
    private Action<string>? logger;

    private bool hooksInstalled;
    private bool basicUpdateHookInstalled;
    private nint originalDtorPtr;
    private nint originalOperatePtr;
    private nint originalBasicUpdatePtr;

    private nint* funcBaseVtable;
    private byte* calculatorStateNameAnsi;
    private int* calculatorNumberOutput;
    private bool unmanagedAllocated;

    public nint ModuleBase => moduleBase;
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

        nint vtable = module + (nint)FameLayoutVtableRva;
        nint expectedDtor = module + (nint)FameLayoutDtorRva;
        nint expectedOperate = module + (nint)FameLayoutOperateRva;

        nint slot0 = *(nint*)vtable;
        nint slot1 = *(nint*)(vtable + sizeof(nint));

        if (slot0 != expectedDtor || slot1 != expectedOperate)
        {
            reason = $"InfoFameLayout vtable 불일치 (slot0=0x{slot0:X}, slot1=0x{slot1:X}).";
            return false;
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

        EnsureUnmanagedBuffers();

        nint vtable = module + (nint)FameLayoutVtableRva;
        originalDtorPtr = module + (nint)FameLayoutDtorRva;
        originalOperatePtr = module + (nint)FameLayoutOperateRva;

        nint dtorDetour = (nint)(delegate* unmanaged[Cdecl]<nint, uint, nint>)&OnFameLayoutDestroy;
        nint operateDetour = (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnFameLayoutOperate;

        activeInstance = this;
        Volatile.Write(ref activeFlag, 1);

        try
        {
            GameCode.Write(vtable, BitConverter.GetBytes(dtorDetour));
            GameCode.Write(vtable + sizeof(nint), BitConverter.GetBytes(operateDetour));
            hooksInstalled = true;

            nint basicUpdateSlot = module + (nint)BasicPageVtableRva + BasicPageUpdateDataSlotOffset;
            nint expectedBasicUpdate = module + (nint)BasicPageUpdateDataRva;
            nint currentBasicUpdate = *(nint*)basicUpdateSlot;
            if (currentBasicUpdate == expectedBasicUpdate)
            {
                originalBasicUpdatePtr = expectedBasicUpdate;
                nint basicUpdateDetour = (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, nint, void>)&OnBasicPageUpdateData;
                GameCode.Write(basicUpdateSlot, BitConverter.GetBytes(basicUpdateDetour));
                basicUpdateHookInstalled = true;
                log($"InfoFameLayout + InfoDetailPersonDefault::UpdateData vtable 연결 완료 (build={ExpectedGameBuild:X8}, module=0x{module:X}).");
            }
            else
            {
                log($"InfoFameLayout vtable 연결 완료 (build={ExpectedGameBuild:X8}, module=0x{module:X}, UpdateData 슬롯 건너뜀=0x{currentBasicUpdate:X}).");
            }
            return true;
        }
        catch (Exception e)
        {
            Volatile.Write(ref activeFlag, 0);
            TryRestoreVtableSlot(vtable, dtorDetour, originalDtorPtr);
            TryRestoreVtableSlot(vtable + sizeof(nint), operateDetour, originalOperatePtr);
            if (basicUpdateHookInstalled)
            {
                nint basicUpdateSlot = module + (nint)BasicPageVtableRva + BasicPageUpdateDataSlotOffset;
                nint basicUpdateDetour = (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, nint, void>)&OnBasicPageUpdateData;
                TryRestoreVtableSlot(basicUpdateSlot, basicUpdateDetour, originalBasicUpdatePtr);
                basicUpdateHookInstalled = false;
            }
            activeInstance = null;
            controller = null;
            log($"InfoFameLayout vtable 연결 실패: {e.Message}");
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

        bool hasPendingCalculator = false;
        try
        {
            hasPendingCalculator = controller?.HasActiveEdit ?? false;
            controller?.CleanupAllForUnload();
        }
        catch (Exception e)
        {
            SafeLog($"UI 정리 중 오류: {e.Message}");
        }

        nint vtable = moduleBase + (nint)FameLayoutVtableRva;
        nint dtorDetour = (nint)(delegate* unmanaged[Cdecl]<nint, uint, nint>)&OnFameLayoutDestroy;
        nint operateDetour = (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&OnFameLayoutOperate;

        bool dtorRestored = TryRestoreVtableSlot(vtable, dtorDetour, originalDtorPtr);
        bool operateRestored = TryRestoreVtableSlot(vtable + sizeof(nint), operateDetour, originalOperatePtr);
        bool basicUpdateRestored = false;
        if (basicUpdateHookInstalled)
        {
            nint basicUpdateSlot = moduleBase + (nint)BasicPageVtableRva + BasicPageUpdateDataSlotOffset;
            nint basicUpdateDetour = (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, nint, void>)&OnBasicPageUpdateData;
            basicUpdateRestored = TryRestoreVtableSlot(basicUpdateSlot, basicUpdateDetour, originalBasicUpdatePtr);
            basicUpdateHookInstalled = false;
        }

        SafeLog($"InfoFameLayout vtable 해제 완료 (dtor={dtorRestored}, operate={operateRestored}, updateData={basicUpdateRestored}, pendingCalc={hasPendingCalculator}).");

        hooksInstalled = false;
        controller = null;
        if (activeInstance == this)
            activeInstance = null;

        // If a calculator dialog is still open, keep the tiny unmanaged callback buffers alive so
        // closing that dialog later cannot dereference freed memory.
        if (!hasPendingCalculator && unmanagedAllocated)
        {
            FreeUnmanagedBuffers();
        }
    }

    private void EnsureUnmanagedBuffers()
    {
        if (unmanagedAllocated)
            return;

        byte[] ansiName = Encoding.ASCII.GetBytes("CInputKeyDlgState\0");

        funcBaseVtable = (nint*)NativeMemory.AllocZeroed(6, (nuint)sizeof(nint));
        calculatorStateNameAnsi = (byte*)NativeMemory.AllocZeroed((nuint)ansiName.Length);
        calculatorNumberOutput = (int*)NativeMemory.AllocZeroed(1, (nuint)sizeof(int));

        Marshal.Copy(ansiName, 0, (nint)calculatorStateNameAnsi, ansiName.Length);

        funcBaseVtable[0] = (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint>)&FuncCopy;
        funcBaseVtable[1] = (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint>)&FuncMove;
        funcBaseVtable[2] = (nint)(delegate* unmanaged[Cdecl]<nint, nint*, void>)&FuncDoCall;
        funcBaseVtable[3] = (nint)(delegate* unmanaged[Cdecl]<nint, nint>)&FuncTargetType;
        funcBaseVtable[4] = (nint)(delegate* unmanaged[Cdecl]<nint, byte, void>)&FuncDeleteThis;
        funcBaseVtable[5] = (nint)(delegate* unmanaged[Cdecl]<nint, nint>)&FuncGet;

        unmanagedAllocated = true;
    }

    private void FreeUnmanagedBuffers()
    {
        if (funcBaseVtable != null)
        {
            NativeMemory.Free(funcBaseVtable);
            funcBaseVtable = null;
        }
        if (calculatorStateNameAnsi != null)
        {
            NativeMemory.Free(calculatorStateNameAnsi);
            calculatorStateNameAnsi = null;
        }
        if (calculatorNumberOutput != null)
        {
            NativeMemory.Free(calculatorNumberOutput);
            calculatorNumberOutput = null;
        }
        unmanagedAllocated = false;
    }

    private static bool TryRestoreVtableSlot(nint slotAddress, nint expectedCurrent, nint originalValue)
    {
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
    private static nint OnFameLayoutDestroy(nint fameLayout, uint flags)
    {
        var instance = activeInstance;
        nint original = instance?.originalDtorPtr ?? 0;

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.controller?.OnLayoutDestroy(fameLayout); }
            catch (Exception e) { instance.SafeLog($"OnLayoutDestroy 오류: {e.Message}"); }
        }

        if (original == 0)
            return 0;

        return ((delegate* unmanaged[Cdecl]<nint, uint, nint>)original)(fameLayout, flags);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnFameLayoutOperate(nint fameLayout, nint engine)
    {
        var instance = activeInstance;
        nint original = instance?.originalOperatePtr ?? 0;

        if (original != 0)
            ((delegate* unmanaged[Cdecl]<nint, nint, void>)original)(fameLayout, engine);

        if (instance != null && Volatile.Read(ref activeFlag) != 0)
        {
            try { instance.controller?.OnLayoutOperate(fameLayout); }
            catch (Exception e) { instance.SafeLog($"OnLayoutOperate 오류: {e.Message}"); }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnBasicPageUpdateData(nint basicPage, nint person, nint a3, nint a4)
    {
        var instance = activeInstance;
        nint original = instance?.originalBasicUpdatePtr ?? 0;

        if (original != 0)
            ((delegate* unmanaged[Cdecl]<nint, nint, nint, nint, void>)original)(basicPage, person, a3, a4);

        if (instance != null && Volatile.Read(ref activeFlag) != 0 && IsPlausiblePtr(basicPage))
        {
            try
            {
                nint fameLayout = *(nint*)(basicPage + BasicPageFameLayoutOffset);
                if (IsPlausiblePtr(fameLayout))
                    instance.controller?.OnBasicPageUpdated(fameLayout, person);
            }
            catch (Exception e)
            {
                instance.SafeLog($"OnBasicPageUpdateData 오류: {e.Message}");
            }
        }
    }

    // MSVC std::function<void(void*)> _Func_base vtable implementations (local SBO storage).
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint FuncCopy(nint self, nint where)
    {
        *(nint*)where = *(nint*)self;
        *(long*)(where + 8) = *(long*)(self + 8);
        return where;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint FuncMove(nint self, nint where)
    {
        *(nint*)where = *(nint*)self;
        *(long*)(where + 8) = *(long*)(self + 8);
        return where;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void FuncDoCall(nint self, nint* pState)
    {
        var instance = activeInstance;
        if (instance == null || Volatile.Read(ref activeFlag) == 0 || pState == null)
            return;

        try
        {
            long token = *(long*)(self + 8);
            nint state = *pState;
            bool accepted = false;
            int value = 0;

            if (IsPlausiblePtr(state))
            {
                int result = *(int*)(state + 8);
                accepted = result == CalculatorAcceptedResult;
                if (accepted && instance.calculatorNumberOutput != null)
                    value = *instance.calculatorNumberOutput;
            }

            instance.controller?.OnCalculatorCompleted(token, accepted, value);
        }
        catch (Exception e)
        {
            instance.SafeLog($"FuncDoCall 오류: {e.Message}");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint FuncTargetType(nint self) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void FuncDeleteThis(nint self, byte dealloc)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint FuncGet(nint self) => self + 8;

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

    public nint GetFocusedPerson(nint dialog) => GetDisplayedPerson(dialog, out _);

    public nint GetDisplayedPerson(nint dialog, out string source)
    {
        source = "None";
        if (!IsPlausiblePtr(dialog))
            return 0;

        try
        {
            nint displayed = ((delegate* unmanaged[Cdecl]<nint, nint>)(moduleBase + (nint)PersonDialogGetDisplayedDataRva))(dialog);
            if (IsPlausiblePtr(displayed) && GetOfficerId(displayed) != 0)
            {
                source = "GetDisplayedData";
                return displayed;
            }
        }
        catch
        {
        }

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

    public bool TryGetControlAbsPos(nint ctrl, out float x, out float y)
    {
        x = 0;
        y = 0;
        if (!IsPlausiblePtr(ctrl))
            return false;

        ulong packed = ((delegate* unmanaged[Cdecl]<nint, ulong>)(moduleBase + (nint)ControlGetPosAbsRva))(ctrl);
        x = unchecked((int)(packed & 0xFFFFFFFFUL));
        y = unchecked((int)(packed >> 32));
        return float.IsFinite(x) && float.IsFinite(y);
    }

    public bool TryWalkControlAbsPos(nint ctrl, out float x, out float y)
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
        bool ctrlOk = TryGetControlAbsPos(fameLayout, out float ctrlX, out float ctrlY);
        bool walkOk = TryWalkControlAbsPos(fameLayout, out float walkX, out float walkY);

        if (ctrlOk && (MathF.Abs(ctrlX) > 1f || MathF.Abs(ctrlY) > 1f))
        {
            screenX = ctrlX;
            screenY = ctrlY;
            originSource = "CtrlGetPosAbs";
            return rootOk;
        }

        if (walkOk && (MathF.Abs(walkX) > 1f || MathF.Abs(walkY) > 1f))
        {
            screenX = walkX;
            screenY = walkY;
            originSource = "WalkViewPos";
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

    public ushort GetOfficerId(nint person)
    {
        if (!IsPlausiblePtr(person))
            return 0;
        return *(ushort*)(person + PersonIdOffset);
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
        if (arr == null || !IsPlausiblePtr((nint)arr) || n <= 0 || n > 64)
            return false;

        panes = arr;
        count = n;
        return true;
    }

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

    public void RefreshFameLayout(nint fameLayout, nint person)
    {
        if (!IsPlausiblePtr(fameLayout) || !IsPlausiblePtr(person))
            return;

        ((delegate* unmanaged[Cdecl]<nint, nint, void>)(moduleBase + (nint)FameLayoutSetPersonRva))(fameLayout, person);
    }

    public bool IsControlShown(nint ctrl)
    {
        if (!IsPlausiblePtr(ctrl))
            return false;

        return ((delegate* unmanaged[Cdecl]<nint, int>)(moduleBase + (nint)ControlIsShowRva))(ctrl) != 0;
    }

    public void SetDialogInputEnabled(nint dialog, bool enabled)
    {
        if (!IsPlausiblePtr(dialog))
            return;

        nint vtable = *(nint*)dialog;
        if (!IsPlausiblePtr(vtable))
            return;

        ((delegate* unmanaged[Cdecl]<nint, byte, void>)*(nint*)(vtable + DialogSetOperatePadOffset))(
            dialog, enabled ? (byte)1 : (byte)0);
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

    public nint CreateResetTextPane(nint fameLayout, int localX, int localY, int width, int height, nint styleSourcePane)
    {
        if (!IsPlausiblePtr(fameLayout) || !IsPlausiblePtr(styleSourcePane))
            return 0;

        TryReserveSceneNode(fameLayout);

        nint pane;
        fixed (char* text = "[0]")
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
        SetPaneText(pane, "[0]");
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

    public bool OpenCalculatorDialog(int initial, int min, int max, long token)
    {
        if (!unmanagedAllocated || funcBaseVtable == null || calculatorStateNameAnsi == null || calculatorNumberOutput == null)
            return false;

        nint manager = ((delegate* unmanaged[Cdecl]<nint>)(moduleBase + (nint)GameStateManagerInstanceRva))();
        if (!IsPlausiblePtr(manager))
            return false;

        *calculatorNumberOutput = Math.Clamp(initial, min, max);

        CalculatorArgs args = new()
        {
            X = 960,
            Y = 540,
            Title = 0,
            Min = min,
            Max = max,
            ValuePtr = calculatorNumberOutput,
            ViewPrio = CalculatorViewPriority,
            Padding = 0,
        };

        StdFunction64 closed = default;
        closed.Vtable = (nint)funcBaseVtable;
        closed.Token = token;
        closed.Impl = (nint)(&closed);

        ((delegate* unmanaged[Cdecl]<nint, byte*, CalculatorArgs*, StdFunction64*, void>)(
            moduleBase + (nint)PushCalculatorDialogRva))(manager, calculatorStateNameAnsi, &args, &closed);
        return true;
    }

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
