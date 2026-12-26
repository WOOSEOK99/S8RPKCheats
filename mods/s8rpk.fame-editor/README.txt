S8FameEditor 0.1.0 — C# JIT 모드 소스 (무장정보 기본 탭 명성 편집 팝업)

대상: SAN8RPK.exe PE timestamp 69A67ED1, 모드매니저 공개 API 23.
필요 환경: .NET 10 SDK 및 게임 scripts/S8.Scripting.dll.
빌드된 DLL은 포함하지 않습니다. 컴파일 및 실게임 실행 검증은 수행하지 않았습니다.

빌드 및 배포:
  1. 게임 scripts\S8.Scripting.dll을 저장소 mods\S8.Scripting.dll로 복사합니다.
  2. 이 폴더의 build.cmd를 실행합니다.
  3. 빌드 성공 후 dist\s8rpk.fame-editor 폴더를 게임 scripts\mods\ 아래 복사합니다.
  SDK DLL은 배포 폴더에 복사하지 마십시오.

사용 방법:
  - 무장정보 → 기본 탭 → 명성 영역은 원본 그대로 유지되며, 명성 제목 오른쪽 빈 공간에 작은 "편집" 버튼 하나만 추가됩니다.
  - 기존 명성 숫자에는 직접 클릭 이벤트를 연결하지 않으며, 개별 [0] 버튼은 사용하지 않습니다.
  - "편집" 버튼을 누르면 배경 흐림/어둡게 처리 없는 작은 Win32 팝업 다이얼로그("명성 편집 — 현재 무장 이름")가 표시됩니다.
  - 무명·문명·악명 각 항목에 현재 값, 숫자 입력(0~65535), 초기화 버튼이 제공됩니다.
    · 초기화 버튼은 해당 입력칸의 숫자만 0으로 변경합니다(실제 게임 데이터 미변경).
    · 적용 버튼은 세 값을 게임 데이터에 반영하고 팝업을 닫으며, 무장정보 화면의 명성 값을 즉시 갱신합니다.
    · 취소/닫기/Esc는 실제 게임 데이터를 변경하지 않습니다.
  - 중시명성(m_valuedFame, +0x0A4) 및 기타 무장정보 항목은 변경하지 않습니다.

구현 및 안정성 변경 사항 (프리징 방지 재설계):
  - 위험했던 InfoDetailPersonDefault::UpdateData 훅, GetDisplayedData/GetPosAbs 호출,
    CGameStateManager::Push(CCalculatorDialog) 수동 std::function 호출, SetDialogInputEnabled 조작을 모두 제거했습니다.
  - san8r::InfoFameLayout::vftable(0x026FB978)의 slot 0(소멸자, 0x006AEBF0)과 slot 1(Operate, 0x01EDFBC0)만 연결합니다.
  - CanReload => false로 지정하고, 설치 시 사용한 정확한 트램폴린 포인터를 저장하여 해제 시 불일치가 발생하지 않도록 했습니다.
  - 표시 중인 무장은 순수 메모리 읽기(m_pTab->m_Data +0x598 -> +0x158 → m_pFocusData +0x5C8 → m_pLastDrawData +0x5D8)로 조회합니다.
  - 명성 편집 팝업은 별도 백그라운드 STA 스레드의 Win32 소유 팝업(CreateWindowExW)으로 동작하며,
    게임 윈도우를 EnableWindow(false)로 잠그지 않습니다.
  - 실제 명성 쓰기(Set{Martial,Cultural,Bad}Fame)와 화면 갱신(InfoFameLayout::SetPerson)은
    게임 UI 스레드의 OnLayoutOperate에서 대상 무장 일치 여부를 재검증한 뒤 안전하게 수행합니다.
  - 동작 및 진단 로그는 모드 폴더의 fame-editor.log에 제한적으로 기록됩니다.

충돌 및 주의 사항:
  - 기존 인게임 치트(Internal DX11 Base), 가족정보 모드(s8rpk.family-info), 야간 추가 행동력 모드(s8.night-ap)와
    독립적으로 동작하며 파일을 수정하지 않습니다.
  - 기존 인게임 치트의 "악명 항상 0 유지(bZeroInfamy)" 옵션이 켜져 있으면 악명을 변경해도 200ms마다 0으로 덮어써집니다.
  - 풍운의 무장정보 위명 탭/극위 기본 줄 및 S8ModManager의 무장정보 훅과 겹치지 않습니다.
  - 모드매니저에서 핫리로드 대신 게임을 재시작하여 활성화/비활성화하는 것을 권장합니다.

실게임에서 확인해야 할 테스트 항목:
  1. build.cmd 빌드 성공 및 scripts\mods\s8rpk.fame-editor 배포 후 게임 재시작.
  2. fame-editor.log에서 InfoFameLayout vtable 연결 완료 및 편집 버튼 연결/화면 영역 로그 확인.
  3. 무장정보 → 기본 탭 진입 시 명성 제목 오른쪽 빈 공간에 작은 "편집" 버튼 하나만 표시되고, 기존 명성 숫자/[0]이 없는지 확인.
  4. "편집" 버튼 호버 금색 강조 및 클릭 시 배경 흐림/어둡게 처리 없는 작은 팝업이 표시되는지 확인.
  5. 팝업 제목에 현재 선택 무장 이름이 표시되고 무명·문명·악명 현재 값 및 입력칸 초기값이 일치하는지 확인.
  6. 각 초기화 버튼이 입력칸만 0으로 바꾸고 취소를 누르면 실제 명성이 변하지 않는지 확인.
  7. 세 값을 변경 후 적용 클릭 시 게임 데이터와 무장정보 화면에 즉시 반영되며 중시명성 등 다른 값이 유지되는지 확인.
  8. 주인공 외 일반 무장 및 창 내 무장 전환 후 편집 시 현재 선택된 무장만 수정되는지 확인.
  9. 해상도 변경/창 모드 변경 후 "편집" 버튼 위치와 클릭 판정이 정상인지 확인.
  10. 무장정보 화면 닫기 또는 세이브 종료 시 열린 팝업이 안전하게 닫히고 프리징이 없는지 확인.
  11. 풍운 및 가족정보 모드와 동시 활성화 시 정상 공존 확인.
