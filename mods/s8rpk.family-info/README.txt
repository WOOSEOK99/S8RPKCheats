S8FamilyInfo 0.2.0 — C# JIT 모드 소스 (가족정보 전용 화면 + 초상화 지원)

대상: SAN8RPK.exe PE timestamp 69A67ED1, 모드매니저 1.2.65 이상 (공개 API 23).
.NET 10 SDK 및 실제 게임 scripts/S8.Scripting.dll (1.2.65 이상) 필요.
빌드된 DLL은 포함하지 않습니다. 컴파일 및 게임 실행 검증은 수행하지 않았습니다.

빌드:
  1. 게임 scripts\S8.Scripting.dll (1.2.65 이상)을 저장소 mods\S8.Scripting.dll로 복사합니다.
  2. 이 폴더의 build.cmd를 더블클릭합니다. 경로 인자 입력은 필요 없습니다.
  3. 빌드 성공 후 dist\s8rpk.family-info 폴더를 게임 scripts\mods\ 아래 복사합니다.
SDK DLL은 배포 폴더에 복사하지 않습니다. 모드매니저 SDK 갱신 시 공용 DLL도 갱신하십시오.
게임 재시작 후 환경설정에서 모드 활성 여부를 확인하고 세이브를 불러옵니다.
진입 경로:
  - 게임 우측 상단 톱니 → 기능 → 가족정보 및 임신 슬롯 (상세 화면 및 임신 슬롯 관리)
  - 무장정보 → 가족정보 탭 (5칸 가족정보 요약 조회; 하단 버튼 직접 전환은 1.2.65 제약으로 임시 비활성화)

주요 변경 (v0.2.0 + ModManager 1.2.65 API 연동):
- 원본 관계 탭 배우자 페이지 전환 활성화: OfficerDetailsTab.SetSpousePages(true, 14) (게임 원본 금색 팔레트).
  배우자가 원작 칸 수(남성 3명, 여성 1명)를 초과하는 무장에게 자동 표시되며, 모드 비활성화/언로드 시 본 모드 등록분만 해제.
- 무장정보 다중 탭 연동: OfficerDetailsTab.Register("가족정보")로 풍운의 위명 탭과 동시에 표시.
  5개 정보 칸에 가족 현황·배우자·부모/형제·자녀·임신 슬롯 현황(주인공 전용)을 표시하며,
  일반 무장 조회 시 주인공 임신 슬롯을 오표시하지 않고 관리 버튼을 비활성화.
- 무장정보 탭 하단 버튼('가족 상세정보', '임신 슬롯 관리'): OfficerDetailsTab.ShowButton() 배치는 유지하되,
  모드매니저 1.2.65의 안전한 화면 전환 API 미지원으로 인해 임시 비활성화했습니다(클릭 시 입력 잠김 방지).
- 기존 MenuSurface.Function 진입 방식을 그대로 유지하며, GameCanvas.OpenOverDialog() + DialogComponent(Form) 기반
  1920x1080 가족관리 전용 화면을 제공합니다.
  ※ S8ModManager API 23에서 DialogComponent.Show()는 다음 프레임에 대화창을 생성하므로,
    World.HoldCityEventsFor() + ScriptEvent.CityHoldElapsed(게임 논리 스레드)로 Form 초기화 및 포커스 확보를 확인한 뒤
    TryAttachCanvas()와 Redraw()를 자동 실행해 별도 클릭 없이 전용 화면이 표시되도록 처리했습니다.
- 상단 요약 바: 주인공 초상화·이름·ID·나이·출생년, 전체 배우자 수, 전체 자녀 수, 사용 중 임신 슬롯 수,
  새로고침 / 원작 무장일람 / 닫기 버튼.
- 배우자 목록 패널: 한 페이지에 최대 4명 동시 표시(초상화·이름·ID·나이·친밀도·자녀 수/이름·슬롯 배지·임신 상태),
  페이지 전환, 선택 배우자 금색 테두리 강조.
- 자녀 정보 패널: 선택 배우자의 자녀 및 주인공 전체 자녀 보기 전환, 한 페이지에 최대 3명 카드 표시
  (초상화·이름·ID·출생년·나이·등장/사망년·타측 부모·미등장/이름 미확인 안내).
- 임신 3슬롯 패널: 기본 3개 슬롯을 동시에 표시(초상화·배우자명·임신 상태·가능성·잔여 개월·자녀·교체 가능 배지).
- 임신 슬롯 교체 영역: 슬롯 선택/취소/교체 확인 버튼, 교체 전후 미리보기, 상태 색상(성공/오류/안내).
  기존 PrepareSwap() / ApplySwap()의 검증·재검증·원복·쓰기 차단 로직을 그대로 유지.
- 독립 초상화 로더(PortraitLoader.cs): 게임 기본 초상화(CharaCenter / CharaUniqueOtomo) 및
  사용자 등록 초상화(ADD_FACE, 7000번 이상) 지원, 메모리 캐싱, 512x512 BC1/BC3 → 128x128 BGRA8888 크롭 변환,
  누락/실패 시 대체 초상화 표시(게임 원본 리소스 미수정).
- 원작 무장일람 보조 버튼: DialogComponent.ShowOfficers()로 등장 중인 가족 무장을 게임 원본 일람으로 열람.
- 닫은 직후(650ms 이내) 재오픈하거나 GameCanvas 열기에 실패하면 화면 밖으로 넘치지 않는 기본 Form 창으로 자동 폴백.
- 세이브 종료(SessionEnded) 및 주인공 변경(ProtagonistChanged) 시 캐시와 메모리 참조를 즉시 무효화.

유지된 사항:
- 모드 ID(s8rpk.family-info), MenuSurface.Function 메뉴 진입 방식, 풍운 위명 탭 비충돌 유지.
- FamilyMemory.cs는 Person에 Face(offset +0x2E) 1필드만 추가; 조회·검증·슬롯 교체·원복 로직은 v0.1.0과 동일.
- 동행 설정이나 자녀 조기 임관 등 추가 쓰기 기능은 포함하지 않음.
- 기존 C++ 인게임치트 및 다른 모드는 수정하지 않음.

주의 및 제한 사항:
- 모드매니저 1.2.65 이상을 기준으로 구현했습니다. 1.2.64 미만에서는 다중 무장정보 탭이, 1.2.65 미만에서는
  OfficerDetailsTab.ShowButton / SetSpousePages API가 없어 신규 기능이 동작하지 않거나 구 SDK에서 컴파일되지 않을 수 있습니다.
  탭 등록/페이지 활성화에 실패하더라도 기존 '기능 → 가족정보 및 임신 슬롯' 메뉴는 독립적으로 유지됩니다.
- 모드매니저 1.2.65에서는 click_officer_button이 native_ui_session.source 및 native_ui_active를 초기화하지 않고,
  원본 무장정보 창(InfoCharaDialog) 위에서 CTimeWaitState / CDataSelectState를 쌓거나 되돌리는 생명주기 보호가 없습니다.
  이 때문에 탭 버튼에서 Form/GameCanvas 상세 화면을 직접 열면 무장정보 창이 사라지고 흐릿한 배경에서 입력이 잠길 수 있어
  상세 화면 직접 호출을 임시 비활성화했습니다. 상세 관리 화면은 '톱니 → 기능 → 가족정보 및 임신 슬롯'에서 여십시오.
- 현재 로컬 S8.Scripting.dll(API 23)에는 LoadImageRegion, ShowSocialList, ShowSocialCommands,
  OpenHiddenUnderGameDialogs, ShowOfficers(abilityTabOnly)가 포함되어 있지 않습니다.
  따라서 초상화 크롭은 독립 소프트웨어 디코더로 처리하고, 버튼 입력은 Layer 6 네이티브 Form 버튼으로 구현했습니다.
- 반드시 별도 테스트 세이브에서 표시 데이터 및 슬롯 교체를 인게임치트와 대조하십시오.
- family-info.log에 조회 및 교체 결과가 기록됩니다.

직접 확인 항목:
1. build.cmd 빌드 성공 및 dist\s8rpk.family-info 배포 후 모드 적재 확인.
2. 기능 → 가족정보 및 임신 슬롯 실행 시 1920x1080 전용 화면 정상 표시(해상도 변경 포함).
3. 배우자 4명 이상 동시 표시·페이지 전환·선택 강조 및 자녀 목록(배우자별/전체) 확인.
4. 기본 무장 및 커스텀 무장(7000+) 초상화 로딩·누락 시 대체 이미지 표시 확인.
5. 임신 3슬롯 상태·가능성·개월·자녀가 기존 인게임치트와 일치하는지 확인.
6. 비임신 슬롯 교체, 임신 중/출산 완료/중복 배우자 차단, 원복 실패 시 쓰기 차단 확인.
7. 원작 무장일람 열기/닫기, 창 반복 열기/닫기(빠른 재오픈 폴백 포함), 세이브 재로드 후 정상 동작 확인.
8. 풍운 등 다른 모드와 화면 전환 시 충돌이 없는지 확인.
