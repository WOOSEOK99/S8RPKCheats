S8FamilyInfo 0.1.0 — C# JIT 모드 소스 (실험판)

대상: SAN8RPK.exe PE timestamp 69A67ED1, 모드매니저 공개 API 23.
.NET 10 SDK 및 실제 게임 scripts/S8.Scripting.dll 필요.
이 ZIP에는 빌드된 DLL이 없습니다. 컴파일 및 게임 실행 검증은 수행하지 않았습니다.

빌드 (PowerShell):
  powershell -ExecutionPolicy Bypass -File .\build.ps1 -GameDir "D:\Games\SAN8RPK"
실제 게임 설치 폴더를 지정하십시오. dist\s8rpk.family-info 폴더를 게임 scripts\mods\ 아래 복사합니다.
게임 재시작 후 환경설정에서 모드 활성 여부를 확인하고 세이브를 불러옵니다.
게임 우측 상단 톱니 → 기능 → 가족정보 및 임신 슬롯.

기능:
- 실제 관계 테이블에서 주인공의 배우자 목록 조회. 이전/다음으로 인원 제한 없이 열람.
- 배우자 이름(ID 대체 표시), 나이, 친밀도, 임신 슬롯 번호.
- 부친/모친 포인터로 확인한 해당 부부의 자녀와 출생 연도, 자녀 페이지.
- 임신 3슬롯 각각의 배우자, 상태, 임신 가능성(기존 치트 기준 100-cooldown), 잔여 개월 및 자녀.
- 슬롯 밖 배우자를 선택하고 대상 슬롯 선택 → 교체 확인. 비임신/잔여 0/자녀 포인터 0인 슬롯만 교체.
- 새 슬롯 cooldown=100(가능성 0%), flag/months/child pointer/자녀 능력 상한 후보 초기화.
  혼인 관계, 기존 자녀, 다른 슬롯은 변경하지 않음. 임신 중 또는 출산 완료 슬롯 교체는 차단.
- 세션, 게임 빌드, 주인공, 관계와 슬롯 원본 재검증. 대상 40바이트만 변경하여 전체 3슬롯 재조회 검증.
  실패 시 원본 복구 시도; 복구 검증 불가 시 해당 세션에서 추가 쓰기 차단.

주의:
- 반드시 별도 테스트 세이브에서 읽기 결과부터 인게임치트와 대조하십시오. 실제 게임에서 검증 전에는 중요한 세이브에 사용하지 마십시오.
- 기존 인게임치트의 임신 슬롯 교체를 동시에 실행하지 마십시오. 게임 또는 다른 모드가 동시 변경하면 원자적 교체를 보장할 수 없습니다.
- 현재 풍운 위명 탭과 충돌을 피하기 위해 무장정보 추가 탭을 등록하지 않습니다. 기능 메뉴의 별도 원본 게임 Form 창입니다.
- 원본 게임 배우자 3칸, 초상화와 상관도는 변경하지 않습니다. 임신 가능성은 기존 치트의 표시 계산식이며 실제 확률 검증은 하지 않았습니다.
- 메모리 참조/관계 테이블/슬롯 검증 실패 시 쓰지 않습니다. 3슬롯 전부 비어 있거나 현재 배우자와 일치하는 슬롯이 없으면 교체를 제한합니다.
- 기존 치트와 달리 4MB fallback 스캔을 하지 않습니다. 고정 구조를 읽지 못하면 실패를 표시합니다.
- 일부 미등장/사망 무장 이름은 SDK가 반환하지 않을 수 있으므로 ID를 표시합니다. 화면 글자 잘림/행 배치는 실게임 검증 필요.
- family-info.log에 조회 및 교체 결과가 남습니다.

확인할 항목:
1. 모드 적재 및 기능 메뉴 노출. 2. 배우자 4명 이상과 자녀 목록/나이/친밀 비교.
3. 3개 슬롯의 임신 상태/가능성/개월/자녀 일치. 4. 임신 중/출산 완료/이미 등록된 배우자 교체 차단.
5. 별도 세이브에서 비임신 슬롯 교체, 기존 치트로 재조회. 다른 두 슬롯과 혼인 관계가 유지되는지 확인.
6. 세이브 재로드 및 주인공 변경 후 이전 주소를 사용하지 않는지 확인.

근거:
S8RPKCheats commit 55601517efeb9bcdde99c872920a9bb93eef80f8
- PregnancyManager.cpp, ChildEarlyAppearance.cpp, OfficerRosterResolve.cpp, OfficerData_impl.inc
S8ModManager source search commit 30d04c2f788f92cec0a0b242b88d672c3bd73af8
- Memory.cs, engine_services.cpp, native_ui_services.inl, TitleMod.cs, Ui.cs, ai_services.inl
공식 문서: https://kamael-401.github.io/S8ModManagerDeveloper/docs/mod-api-23.html
