S8FameEditor 0.2.0 — 무장정보 편집 (C# JIT 독립 모드)

모드 ID: s8rpk.fame-editor (기존 ID 유지)
표시 이름: 무장정보 편집
대상: SAN8RPK.exe PE timestamp 69A67ED1, 모드매니저 공개 API 23.
필요 환경: .NET 10 SDK 및 게임 scripts/S8.Scripting.dll.

빌드 및 배포:
  1. 게임 scripts\S8.Scripting.dll을 저장소 mods\S8.Scripting.dll로 복사합니다.
  2. 이 폴더의 build.cmd를 실행합니다.
  3. 빌드 성공 후 dist\s8rpk.fame-editor 폴더를 게임 scripts\mods\ 아래 복사합니다.
  SDK DLL은 배포 폴더에 복사하지 마십시오.

지원 편집 영역 및 버튼 위치:
  1. 능력수치 편집 (기본 탭 → InfoParamLayout 상단 "편집")
     - 통솔 / 무력 / 지력 / 정치 / 매력의 기본 능력치(1~255) 및 현재 능력 EXP(0~65535)
     - 장비·기재 보정치를 제외한 기본 능력치만 수정합니다.
  2. 기타 정보 편집 (기본 탭 → InfoPersonConditionLayout 빈 공간 "편집")
     - 공적(0~65535): 재직 일반~도독 신분만 편집 가능
     - 충성(0~100): 세력 소속 재직 일반~도독 신분만 편집 가능 (군주·무세력 불가)
     - 전략포인트(0~신분 최대치): 재직 신분만 편집 가능
     - 행동력(0~255) / 소지금(0~9,999,999): 현재 주인공 전용
     - 봉록: 계급 연동 읽기 전용 표시 (직접 편집 불가)
     - S8ModManager의 극위/상성/등급 추가 줄 영역(y=150~200)과 겹치지 않도록 배치합니다.
  3. 명성 편집 (기본 탭 → InfoFameLayout 명성 제목 오른쪽 "편집", 기존 v0.1.0 유지)
     - 무명 / 문명 / 악명 (0~65535) 및 개별 초기화(입력칸만 0으로 변경)
     - 중시명성은 변경하지 않습니다.
  4. 전법 편집 (전법·특기 탭 → InfoAbilityLayout 제목 줄 "편집")
     - 7계통 × 5종 = 35종 (ABILITY_ID 1~35), 미습득 / Lv1 / Lv2 / Lv3
     - 계통 탭 버튼 및 계통 일괄 Lv0 / Lv3 지원
     - 병기(충차·정란·투석·운제·상병) 및 전투 중 사용 횟수는 제외됩니다.
  5. 특기 편집 (전법·특기 탭 → InfoSkillLayout 제목 줄 "편집")
     - 4계통 × 6종 = 24종 (SKILL_ID 1~24), 미습득 / Lv1 / Lv2 / Lv3
     - 계통 탭 버튼 및 계통 일괄 Lv0 / Lv3 지원
  6. 소양 편집 (전법·특기 탭 → InfoAbilityLayout 및 InfoSkillLayout 제목 줄 "소양")
     - 전법 소양 7종(보병~둔갑) + 특기 소양 4종(임무~군사), 0~255 및 개별 '0' 초기화 버튼

미지원 / 제한 항목:
  - 봉록 직접 수정: 기존 치트의 0xE8 오프셋은 PersonData::m_howTo 배열 내부와 겹치므로 쓰기를 차단하고
    PersonData::GetSalary() 읽기 전용으로만 표시합니다.
  - 누적 능력 EXP(m_TrainingPoint): 기존 치트에서도 진단용 읽기 전용이므로 편집에서 제외했습니다.
  - 주인공 전용 외형/연도(얼굴번호, 모델번호/색상, 등장년도, 생년, 몰년) 및 기재/특수능력(치트 전용 JSON):
    무장정보 화면의 안전 편집 범위에서 제외했습니다.
  - 병기 전법(36~40) 및 전투 중 전법 사용 횟수: 무장 습득 전법이 아니므로 제외했습니다.

구현 및 안정성:
  - InfoFameLayout, InfoParamLayout, InfoPersonConditionLayout, InfoAbilityLayout, InfoSkillLayout
    5개 vtable의 slot 0(소멸자)과 slot 1(CCmnLayout::Operate)만 연결합니다.
  - 모든 팝업은 배경 흐림/어둡게 처리 없는 별도 백그라운드 STA 스레드 Win32 소유 팝업으로 동작하며,
    게임 윈도우를 EnableWindow(false)로 잠그지 않습니다.
  - 변경된 항목만 쓰기 후 재검증(readback)하며, 대상 무장 일치 여부를 적용 직전 재확인합니다.
  - 반영 후 해당 레이아웃의 SetPerson을 호출하여 숫자/오각형 차트/EXP/전법/특기를 즉시 갱신합니다.
  - CanReload => false로 설정되어 있으며, 모드매니저에서는 게임 재시작 후 활성/비활성을 권장합니다.
  - 기존 가족정보 모드(s8rpk.family-info), 야간 추가 행동력 모드(s8.night-ap), 통합 인게임 치트와 독립적입니다.
