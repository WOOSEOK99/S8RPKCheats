S8MapTreasureInfo 0.1.0 — 지도 도시 명품정보 (C# JIT 독립 모드)

모드 ID: s8rpk.map-treasure-info
표시 이름: 지도 도시 명품정보
대상: SAN8RPK.exe PE timestamp 69A67ED1, 모드매니저 공개 API 23.
필요 환경: .NET 10 SDK 및 게임 scripts/S8.Scripting.dll.

빌드 및 배포:
  1. 게임 scripts\S8.Scripting.dll을 저장소 mods\S8.Scripting.dll로 복사합니다.
  2. 이 폴더의 build.cmd를 실행합니다.
  3. 빌드 성공 후 dist\s8rpk.map-treasure-info 폴더를 게임 scripts\mods\ 아래 복사합니다.
  SDK DLL은 배포 폴더에 복사하지 마십시오.

기능 (조회 전용):
  1. 지도 우측 도시 정보창 확장 (san8r::ui::CitySummaryLayout)
     - 치안 항목 아래에 "시장 판매 명품 (N개)" 및 판매 중인 명품 이름을 표시합니다.
     - 판매 중인 명품이 없으면 "없음"으로 표시합니다.
     - 다른 도시로 마우스를 이동하면 자동으로 갱신됩니다.
     - 명품이 길어지면 기존 정보창 영역을 벗어나지 않도록 말줄임 처리합니다.
     - 우측 정보창에는 명품정보 버튼을 추가하지 않습니다.

  2. 도시 클릭 메뉴 확장 (san8r::ui::MiddleMapSubMenu)
     - 기존 도시정보 / 군단정보 / 세력정보 버튼 아래에 "명품정보" 버튼을 추가합니다.
     - 기존 버튼과 동일한 네이티브 버튼 클래스 및 스타일을 사용하며, 메뉴 세로 영역만 확장합니다.
     - 명품이 없는 도시(및 공백지)에서도 명품정보를 조회할 수 있습니다.

  3. 명품 상세정보창 (시장 판매 명품 / 무장 보유 명품 2개 탭)
     - 시장 판매 명품 탭: 명품 이름, 종류, 판매 가격, 능력치 상승, 부여 특기, 기타 특수 효과
     - 무장 보유 명품 탭: 보유 무장, 명품 이름, 종류, 능력치 상승, 부여 특기, 기타 특수 효과
     - 모든 명품 데이터는 실제 게임 메모리/함수에서 직접 조회합니다 (하드코딩 없음).
     - 미발견(UNDISCOVERY)/미등장(STANDBY)/사망(DEAD)/모브(MOB) 무장의 명품과
       판매 완료(sold out)·이미 소유자가 있는 명품·보옥 항목은 제외합니다.
     - 상세정보창은 최초 선택한 도시를 유지하며, 닫기/ESC로 지도 화면에 복귀합니다.
     - 게임 데이터를 변경하지 않는 조회 전용 모드입니다.

구현 및 안정성:
  - san8r::ui::CitySummaryLayout vtable(slot 0, 1, 8)과
    san8r::ui::MiddleMapSubMenu vtable(slot 0, 1, 7, 9, 10)만 연결합니다.
  - CanReload => false로 설정되어 있으며, 모드매니저에서는 게임 재시작 후 활성/비활성을 권장합니다.
  - 기존 무장정보 편집 모드(s8rpk.fame-editor), 가족정보 모드(s8rpk.family-info),
    상관도 배우자 페이지 모드(s8rpk.social-spouse-pages), 야간 추가 행동력 모드(s8.night-ap)와 독립적입니다.
