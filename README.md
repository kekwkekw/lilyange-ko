# lilyange-ko

리리안제(`jp.co.fanzagames.lilyange`) 안드로이드 한글 패치(`LilyMod`)용 번역 데이터 CDN 저장소입니다.

## Android 설치

[최신 KoPatcher](https://github.com/kekwkekw/kopatcher/releases/latest)의 APK를 권장합니다. 기존 2.2.1 사용자는 설치기를 그대로 사용할 수 있습니다. 2.1.1 이상은 앱 안에서 패치기를 업데이트할 수 있습니다. 안정 채널에서 **업데이트 다시 확인**을 누르고 리리안제 카드에서 **모드 업데이트**를 선택하세요. 2.1.0 사용자는 패치기 APK를 한 번 직접 받아 기존 앱 위에 설치하세요. 기존 설치기와 한글판을 삭제하지 마세요.

[LilyMod 0.7.5](https://github.com/kekwkekw/lilyange-ko/releases/tag/LilyMod-Android-ko-v0.7.5)는 원본 1.6.201 (204 이상 자동 호환)용입니다. 한글판 설치 후 게임을 한 번 실행하고 패치기로 돌아오면 실제 초기화한 버전과 번역 상태가 표시됩니다. 모드 ZIP은 패치기가 내려받습니다. 번역 데이터는 기존 CDN을 통해 갱신됩니다.

홈 또는 스토리의 설정창에서 **번역** 탭을 선택하세요. 언어, UI 글꼴, 가독성과 대화창 불투명도를 조절할 수 있습니다. 다음 실행에도 유지하려면 **기본값 저장**을 선택하고 **저장 및 적용**을 누르세요. 게임의 OK만 누르면 적용하지 않은 변경은 취소됩니다.

## 배포 범위
- 게임 원본 APK, 바이너리, 사운드, AssetBundle과 수집한 원본 응답은 배포하지 않습니다. 승인된 한국어 교체 이미지 PNG와 적용 매핑은 CDN에 포함합니다.
- 시나리오 파일(`translations/ko/scenarios/**/*.json`)은 원문 일본어 평문(`source_jp`) 없이 `PlaybackSpot` 키(`lineIndex:inlineIndex`), `lineHash`, `source_guard_sha256`, 한국어 번역문(`t`)만 저장하며, 런타임 해시 검증 불일치 시 Fail-Closed(일본어 원문 유지)로 동작합니다.
- 폰트(`fonts/NotoSansKR-Regular.ttf`)는 SIL Open Font License 1.1(OFL-1.1) 오픈소스 폰트만 포함합니다.

## 편집 정본과 배포 파일

번역은 **`authoring/ko/`에서 편집**합니다. 앱이 받는 `translations/ko/`는 빌드 결과입니다.

| 경로 | 역할 |
|---|---|
| `authoring/ko/master/characters/` | 캐릭터 이름·변형 이름 |
| `authoring/ko/master/character_info/` | 프로필·도감 대사, 원래 info ID 보존 |
| `authoring/ko/master/abilities/` | 스킬명·효과명·레벨별 설명 |
| `authoring/ko/master/equipment/` | 장비명·설명 |
| `authoring/ko/master/{items,quests,missions,gacha,shop,home,guide,loginpass}/` | 확인된 API 콘텐츠 |
| `authoring/ko/ui/` | 정적 UI와 동적 패턴 |
| `authoring/ko/scenarios/` | Naninovel 위치·원문 해시·한국어 번역 |
| `authoring/ko/reference/` | 뉴스·커뮤니티 참고 번역 |
| `authoring/ko/compatibility/` | 원본 소유자를 확정하지 못한 기존 게시 번역 |
| `catalog/observations.jsonl` | 비시나리오 원문 관측·실제 ID·출처 |
| `bindings/` | 정본과 API 경로·UI·화자명·시나리오의 연결 |
| `policy/`, `review/` | 동결 HOLD 정책·검수·유보·잠정 결정·UI 문맥 증거 |
| `translations/ko/`, `manifest.json` | 생성되는 기존 앱 호환 CDN |
| `source/LilyMod/` | Android 모드 소스 |

`master`는 관리상 이름입니다. 리리안제에서 확인한 ID·필드·API 경로를 보존합니다. 여러 소유자가 공유하는 번역은 `entity_refs`에 관계를 기록하며, 단일 ID로 묶을 수 없는 항목은 `shared.json`에 둡니다.

## 작업 방법

일상 업데이트는 [통합 업데이트 절차](docs/UPDATE_PIPELINE_KO.md)의 `update_pipeline.py prepare` → `apply`를 권장합니다. 기존 번역 재사용·경로 연결·중복 없는 번역 대기 목록·CDN 빌드를 별도 폴더에서 준비하고, 변경 파일 백업 후 저장소에 반영합니다. Git 게시와 새 번역 승인은 자동으로 실행하지 않습니다. 아래 개별 도구는 조사·부분 작업용으로 계속 사용할 수 있습니다.

보류의 운영상 분류와 이번 해소 내역은 [보류 최종 정리](docs/HOLD_FINALIZATION_20261203_KO.md)에 있습니다.

```powershell
python tools/crawler/export_authoring_delta.py --root . --master <run>/hybrid/unified-master --out <delta>
# 검수된 동일 문구를 알려진 필드에 재사용하고 관측 카탈로그에 반영
python tools/crawler/export_authoring_delta.py --root . --master <run>/hybrid/unified-master --out <delta> --apply-reuse
# 정본 편집 후, 존재하지 않는 출력 디렉터리에 빌드
python tools/lily_cdn.py build --root . --out <new-build>
python -m unittest discover -s tools -p test_lily_cdn.py -v
```

빌드 결과의 `manifest.json`, `translations/`, `fonts/`를 저장소의 대응 경로에 반영한 뒤 `python tools/check_authoring_build.py --root .`를 실행합니다. GitHub Actions도 정본과 배포 파일의 바이트 일치를 검사합니다.

기존 crawler의 수집 기능은 유지하며 새 adapter가 완료된 `unified-master`를 받습니다. `tools/build_lilytrans_cdn.py`는 과거 ZIP 복원용으로 남아 있으며, 현재 CDN 배포에는 사용하지 않습니다.

2026-12-01 메뉴 수집 이후에는 `export_authoring_delta.py --capture-dir <기기에서 회수한 폴더> --out <새 작업 폴더> --apply-reuse`로 반입부터 재사용 연결까지 실행할 수 있습니다. `policy/observed_text_fields.json`의 실제 표시 필드를 대상으로 연결하며 계정 정보·사용자 이름·채팅은 정본 입력에서 제외합니다. 상세 동선과 명령은 [인증 수집 안내](tools/crawler/README_HYBRID.md)에 있습니다.

숫자 제목의 `authoring/ko/ui/patterns.json` 항목은 승인된 제목의 `base_entry_id`를 참조할 수 있습니다. 빌더가 현재 제목 번역으로 런타임 정규식·포맷을 생성하며, 검수 보류 원문은 매칭에서 제외합니다. 장비 설명의 최대 강화 주석은 `authoring/ko/ui/compositions.json`에 한 번 정의하고, API binding의 `composition`이 본문 번역을 참조합니다. 본문 번역을 고치면 조합된 설명도 다음 빌드에 반영됩니다.

새 원문·새 경로·문맥 충돌은 `pending.jsonl`, 시나리오 위치·해시 불일치는 `scenario_pending.jsonl`로 분리됩니다. `--apply-reuse`는 새 번역을 만들거나 유보 결정을 해제하지 않습니다. 일괄 번역·검수 결과를 정본에 반영하면 연결된 배포 경로가 함께 생성됩니다.

홈 대사처럼 같은 문자열이 다른 데이터 모양으로 표시되는 경우는 `policy/display_routes.json`에 확인된 경로 관계를 기록합니다. 예를 들어 도감의 `info_type`을 홈 응답의 `text.<음성 코드>`에 연결합니다. 위 crawler adapter는 이 규칙도 함께 적용하며 결과를 `display_routes/`와 최상위 `report.json`에 기록합니다. 전체 문구가 같고 게시 가능한 번역이 하나로 합의할 때만 연결하며, 유보 원문·문맥 충돌은 자동 확장하지 않습니다. 새 경로를 임의 추측하거나 홈 대사를 전역 UI 사전에 넣지 않습니다.

수집 없이 기존 catalog만 다시 연결하려면 다음 명령을 사용합니다.

```powershell
python tools/connect_existing_translations.py --root . --out <route-review>
python tools/connect_existing_translations.py --root . --out <route-apply> --apply
```

2026-12-01 홈 대사·이름 및 상점 등 3,484개 연결 보완 내용은 [텍스트 경로 보완 기록](docs/text-routes/20261201/RESULT_KO.md)을 참고하세요.

앱은 기존 `api_dict`, `api_templates`, `ui`, `names`, 시나리오 인덱스·샤드를 계속 읽습니다. `names`의 비캐릭터 471개는 해당 정본·UI·API에 보존했습니다. `ui_static_ko.json`의 740개는 UI와 같아 중복 파일을 제거했습니다. `ui_scoped.json`은 구버전 다운로드 호환용 빈 객체이며 문맥 증거는 `review/ui_variants.json`에 보존합니다. 기존 모드에도 scoped 문맥 선택 기능은 없었고, 0.5.2부터 다운로드도 생략합니다.

상세 계약·한계·검증은 [구조 개편 기록](docs/cdn-authoring/20261201/IMPLEMENTATION_KO.md)을 참고하세요.
