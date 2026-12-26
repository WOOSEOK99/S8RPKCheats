S8FameEditor 0.1.0 — C# JIT 모드 소스 (무장정보 기본 탭 명성 직접 편집)

대상: SAN8RPK.exe PE timestamp 69A67ED1, 모드매니저 공개 API 23.
필요 환경: .NET 10 SDK 및 게임 scripts/S8.Scripting.dll.
빌드된 DLL은 포함하지 않습니다. 컴파일 및 실게임 실행 검증은 수행하지 않았습니다.

빌드 및 배포:
  1. 게임 scripts\S8.Scripting.dll을 저장소 mods\S8.Scripting.dll로 복사합니다.
  2. 이 폴더의 build.cmd를 실행합니다.
  3. 빌드 성공 후 dist\s8rpk.fame-editor 폴더를 게임 scripts\mods\ 아래 복사합니다.
  SDK DLL은 배포 폴더에 복사하지 마십시오.

사용 방법:
  - 무장정보 → 기본 탭 → 명성 영역에서 현재 선택된 무장의 무명·문명·악명을 직접 수정합니다.
  - 명성 숫자 클릭: 게임 자체 숫자 입력창(CCalculatorDialog, 범위 0~65535, 현재 값 초기 표시)이 열립니다.
    입력 취소 시 기존 값이 유지되며, 확인 시 대상 무장 변경 여부를 재검증한 뒤 반영·즉시 갱신합니다.
  - 각 항목의 [0] 클릭: 해당 명성 항목만 즉시 0으로 초기화하고 화면을 갱신합니다.
  - 중시명성(m_valuedFame, +0x0A4) 및 기타 무장정보 항목은 변경하지 않습니다.
  - 별도 편집 메뉴, 독립 창, ImGui 오버레이를 생성하지 않습니다.

구현 방식 (2순위: C# JIT + 검증된 네이티브 vtable 훅):
  - 공개 API 23의 OfficerDetailsTab.RegisterBasicRow()는 지휘 아래 읽기 전용 1줄 전용이며 풍운(극위)이 사용 중이고,
    AddWindowRow() / EditWindowNumber()는 주인공 편집 창(0x2590970) 전용입니다.
  - 따라서 SAN8RPK.exe(69A67ED1) 및 SAN8RPK.pdb로 검증된 san8r::InfoFameLayout vtable(0x026FB978)의
    slot 0(소멸자, 0x006AEBF0)과 slot 1(Operate, 0x01EDFBC0)만 연결합니다.
  - PE TimeDateStamp(69A67ED1)와 vtable 슬롯 원본 포인터가 모두 일치하지 않으면 패치를 적용하지 않습니다.
  - 대상 무장은 CInfoDetailPersonDlg::m_pFocusData(+0x5C8)에서 직접 읽으며, 주인공으로 고정하지 않습니다.
  - 명성 읽고 쓰기는 PersonData::Get/Set{Martial,Cultural,Bad}Fame(0x01711B90~0x01711C40)를 사용하고,
    변경 직후 InfoFameLayout::SetPerson(0x01CCF3A0)로 화면을 즉시 갱신합니다.
  - 마우스 좌표 변환은 S8ModManager native_slider.inl의 game_cursor와 동일한 16:9 투영식을 사용합니다.
  - 동작 및 오류 로그는 모드 폴더의 fame-editor.log에 기록됩니다.

충돌 및 안전성:
  - 기존 인게임 치트(Internal DX11 Base), 가족정보 모드(s8rpk.family-info), 야간 추가 행동력 모드(s8.night-ap)와
    독립적으로 동작하며 파일을 수정하지 않습니다.
  - 풍운의 무장정보 위명 탭/극위 기본 줄 및 S8ModManager의 무장정보 훅(0x1614780, 0x173A10, 0xD9D50, 0xDB600, 0x1CC3200)과
    훅 대상 주소가 겹치지 않습니다.
  - 주의: 기존 인게임 치트의 "악명 항상 0 유지(bZeroInfamy)" 옵션이 켜져 있으면 악명을 바꿔도 200ms마다 0으로 덮어써집니다.
  - 모드 비활성화/언로드 시 생성한 [0] 텍스트 칸을 숨기고, 호버 색상을 원복하며, vtable 슬롯이 본 모드 트램폴린일 때만 복원합니다.
  - 숫자 입력창이 열린 상태에서 비활성화되면 콜백용 언매니지드 버퍼를 즉시 해제하지 않고 유지해 크래시를 방지합니다.

실게임에서 확인해야 할 테스트 항목:
  1. build.cmd 빌드 성공 및 scripts\mods\s8rpk.fame-editor 배포 후 게임 시작/fame-editor.log 생성 확인.
  2. 무장정보 → 기본 탭 → 명성 영역에서 무명·문명·악명 행 연결 로그와 [0] 버튼 위치/가독성/겹침 여부 확인.
  3. 숫자 호버 시 금색 강조 및 이탈 시 원래 색상 복원 확인.
  4. 무명·문명·악명 숫자 클릭 → 게임 숫자 입력창 초기값이 현재 값인지, 확인 시 즉시 반영되는지, 취소 시 유지되는지 확인.
  5. 각 항목 [0] 클릭 시 해당 항목만 0으로 초기화되고 중시명성 등 다른 값은 변하지 않는지 확인.
  6. 주인공 외 일반 무장을 선택하거나 창을 연 상태에서 무장을 바꿨을 때 대상 무장만 수정되는지 확인.
  7. 해상도 변경(16:9, 21:9, 창 모드 등) 후 클릭 위치와 [0] 버튼 배치가 유지되는지 확인.
  8. 무장정보 창 반복 열기/닫기 시 중복 UI나 콜백이 생기지 않는지 확인.
  9. 풍운(위명 탭/극위 줄), 가족정보 모드(가족정보 탭)와 동시 활성화 시 정상 공존 확인.
  10. 숫자 입력창이 열린 상태에서 Esc/취소 및 무장정보 창 입력 복구 확인.
  11. 모드 비활성화/재활성화 후 vtable 복원 및 UI 정리 확인.
