S8SocialSpousePages 0.1.0 — 상관도 배우자 페이지 (C# JIT 독립 모드)

모드 ID: s8rpk.social-spouse-pages
표시 이름: 상관도 배우자 페이지
대상: SAN8RPK.exe PE timestamp 69A67ED1, 모드매니저 공개 API 23.
필요 환경: .NET 10 SDK 및 게임 scripts/S8.Scripting.dll.

빌드 및 배포:
  1. 게임 scripts\S8.Scripting.dll을 저장소 mods\S8.Scripting.dll로 복사합니다.
  2. 이 폴더의 build.cmd를 실행합니다.
  3. 빌드 성공 후 dist\s8rpk.social-spouse-pages 폴더를 게임 scripts\mods\ 아래 복사합니다.
  SDK DLL은 배포 폴더에 복사하지 마십시오.

기능:
  - 상관도 화면의 배우자 인원이 3명을 초과하면 배우자 제목 영역에 `◀ 1/3 ▶` 페이지 이동 UI를 표시합니다.
  - 왼쪽/오른쪽 영역 클릭으로 이전/다음 페이지의 배우자 3명을 기존 슬롯에 표시하며,
    첫 페이지와 마지막 페이지에서는 기존 무장정보 관계 탭(S8ModManager)과 동일하게 순환 이동합니다.
  - 배우자가 3명 이하이면 페이지 이동 UI를 표시하지 않습니다.
  - 마지막 페이지의 남는 슬롯은 기존 빈 슬롯 처리 방식을 따릅니다.
  - 다른 무장으로 변경하거나 상관도를 새로 열면 1페이지부터 표시합니다.
  - 배우자 데이터를 수정하지 않고 조회 및 표시만 확장합니다.
  - 기존 의형제, 상생, 상극, 원수 등 다른 영역은 변경하지 않습니다.

구현 및 안정성:
  - san8r::SocialRecordPersonSymbiotic vtable의 slot 0(소멸자), slot 1(Operate), slot 71(SetPerson)만 연결합니다.
  - 배우자 목록은 게임 자체 SocialRecordLayout::CreateList / Sort 결과를 읽어 기존 정렬 순서와 동일하게 표시합니다.
  - 배우자 슬롯 3개의 인덱스(m_pFace[0..13])는 런타임 좌표와 m_pPerson 매칭으로 자동 판별합니다.
  - CanReload => false로 설정되어 있으며, 모드매니저에서는 게임 재시작 후 활성/비활성을 권장합니다.
  - 기존 무장정보 편집 모드(s8rpk.fame-editor), 가족정보 모드(s8rpk.family-info), 야간 추가 행동력 모드(s8.night-ap)와 독립적입니다.
