# CDN 정본 분리와 호환 배포 — 2026-12-01

## 구현 범위

범주별 정본 → 경로 binding → 기존 런타임 CDN의 단일 빌드 경로를 만들었다. 게임의 공식 Master DB를 그대로 복제한 구조가 아니다. API 응답과 추출 자료에서 실제 확인한 ID·필드·출처를 유지한다.

시나리오 1,152파일과 별도로 정본 1,108파일에 편집 항목 18,889개, runtime binding 51,148개, 비시나리오 관측 47,848개를 이관했다. 스킬 499파일, 프로필·대사 248파일, 캐릭터명 246파일, 장비 105파일이며, 각 영역의 `shared.json`도 파일 수에 포함된다. 이 수는 게임 전체 엔티티 수나 번역 커버리지 분모가 아니다.

## 편집 계약

일반 항목에는 `entry_id`, `source_jp`, `source_sha256`, `field_role`, `entity_refs`, `translation_ko`, `protected_format`, `publication`, `review_status`, `decision_refs`, `observation_refs`가 있다. ID·필드·원문 리비전·번역 변형·런타임 연결을 구분한다. entry ID는 엔티티 ID가 아니라 번역 항목 식별자다. 같은 원문과 번역이라도 의미 범주·필드가 다르면 별도 항목이며, 같은 범주의 같은 번역을 여러 엔티티가 공유할 수 있다.

`translation_ko`를 수정하면 연결된 API·UI·이름 출력이 함께 바뀐다. 의도적으로 문맥별 번역을 분리할 때에는 항목과 해당 binding을 함께 분리한다. 동일 endpoint/path/source에 서로 다른 번역을 넣으면 빌드가 실패한다. 현재 모드는 이 경우 엔티티 ID별 선택을 지원하지 않는다. 확인 없이 순서로 번역을 선택하지 않는다.

보호 형식은 이관 시 검증된 번역의 변수·태그·숫자·줄바꿈을 기준으로 동결했다. 원문 오탈자 수정과 승인된 기존 차이를 재해석하지 않는다. 보호 형식을 의도적으로 바꾸려면 해당 검수 근거와 함께 계약을 갱신한다. 시나리오는 위치·guard·line hash·mode를 보존하고 번역의 보호 형식도 검사한다. 시나리오 일본어 평문은 공개 정본에 추가하지 않는다.

`published_baseline`은 현재 게시본을 보존했다는 뜻이며 신규 Pro 검수 완료를 의미하지 않는다. `project_provisional`은 기존 잠정 결정을 보존한다. `review_required` 등 새 미승인 상태는 게시할 수 없다. `publication=withheld` 항목은 출력하지 않는다. HOLD 정책 SHA는 기존 `bd2a8ae7c07000ddad460c367368e21117d8075085aa8ffdf031d97fff437459`를 유지한다. 유보 55건과 잠정 191건은 별도 review 기록에 보존했다. 기존 151건 교정 근거는 기존 `docs/translation-review/20261130/` 감사 문서와 함께 유지한다.

## 수집과 일괄 번역

`tools/crawler/export_authoring_delta.py`는 v0.2.0 `unified-master` 완료 manifest와 산출물 해시를 확인한다. 신규 API binding은 이미 관측한 endpoint/path/category이고, 의미 범주·필드·원문 해시가 맞으며 게시 가능 번역이 하나로 합의할 때만 재사용한다. 적용 시 신규 비시나리오 관측도 catalog에 보존한다. 같은 입력 재적용은 중복 binding을 만들지 않는다.

새 원문은 `pending.jsonl`로 일괄 검수할 수 있다. 검수 후 해당 범주의 정본 항목을 추가하고 `authoring/manifest.json` 파일 목록과 `bindings/runtime.json`에 연결한다. 새 schema는 원본을 확인하여 `policy/field_roles.json`에 추가한다. 시나리오는 별도의 위치·원문 guard 검수가 필요하며 원문 문자열만 같다는 이유로 자동 연결하지 않는다. 원문 평문이 포함된 로컬 번역 대기 파일은 그대로 공개 저장소에 넣지 않는다.

기존 실제 수집본의 건식 실행에서 재사용 가능한 새 binding 144개, 비시나리오 검토 단위 381개, 시나리오 위치/guard 검토 6개를 출력했다. 이번 구조 이관에서는 이 새 binding이나 대기 번역을 게시하지 않았다. 이는 구조 변경으로 누락된 번역 수가 아니며, 수집본과 기존 게시 범위 사이의 차이를 드러낸 결과다.

## 앱과 CDN

LilyMod 0.5.2는 기존 CDN 경로를 읽으며, UI scoped 다운로드를 중단하고 API 교차 fallback에서 서로 다른 번역이 있는 원문을 제외한다. endpoint/path에 직접 대응하는 문맥별 번역은 유지한다. 이름 사전은 728 → 257개이며, 제외한 471개는 같은 번역의 UI와 충돌 없는 API fallback에서 유지됨을 확인했다. `ui_static_ko.json` 740개도 모두 UI의 동일 번역이다.

`ui_scoped.json`은 `{}`로 남아 구버전 다운로드를 만족한다. 실제 53개 원문의 문맥별 자료는 `review/ui_variants.json`에 보존한다. scoped 런타임 선택 기능은 이번에 새로 구현하지 않았다.

기존 `manifest.generated_at` 및 검수 메타데이터는 이관 기준 게시본의 시간을 유지한다. 새 `manifest.authoring.input_digest`는 실제 정본·binding·정책·참고 번역의 바이트를 식별한다. 동일 입력 빌드는 동일 바이트를 생성한다. 공개 CDN과 앱 캐시의 확인 기준은 manifest SHA 및 core SHA다.

## 검증

- 7개 단위 테스트: 정본 1회 수정의 API/UI 전파, 동일 입력 재현, 문맥 충돌 거부, 원문·형식 변조 거부, 유보 제외, 수집 재사용과 중복 방지, 시나리오 계약 검사.
- 시나리오 1,152개·100,750조각의 전체 JSON 의미 비교에서 변경 0. 기존 UI 12,214개·API 38,677개·동적 템플릿 의미 동일.
- 보관한 실제 API 응답 11개를 이전/새 모드 코드에 재입력하여 결과 전체 JSON 동일. 아폴로(성관) 이름·프로필·스킬 및 장비 104종의 이름·설명 검사.
- 원문과 위치를 연결한 비어 있지 않은 시나리오 100,593건의 실제 런타임 번역과 각각의 원문 변경 거부 검사. 100,750 전체의 실기 재생을 뜻하지 않는다.
- .NET 10 Android DLL Release 빌드. 실제 게임 DLL과 Unity interop는 로컬 빌드 의존성이며 저장소에 배포하지 않는다.

기계 검사 기록은 같은 폴더의 JSON 파일에, 배포·A90 확인은 별도 `DEPLOYMENT_KO.md`에 기록한다.

## 남은 경계

ID별 API selector, 실제 화면 문맥 기반 UI selector, immutable release URL과 core 세대 단위 원자 교체는 후속 런타임 설계 대상이다. 기존 자료로 소유 원본을 확정하지 못한 compatibility 항목은 유지한다. 게임 전체 수집 완료나 모든 화면 번역 완료를 이번 작업으로 새로 주장하지 않는다.

플랫폼별 경로 정렬 차이는 상대 POSIX 경로 문자열 정렬로 제거했으며 혼합 대소문자 파일명 회귀검사를 추가했다.
