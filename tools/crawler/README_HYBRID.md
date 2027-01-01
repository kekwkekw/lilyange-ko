# 리리안제 수집기와 번역 대기열

## 미션 보상 이미지 확인

1. 미션 목록의 공통 아이콘과 보상 상세의 개별 그림을 따로 검토한다. 설명이나 목록이 한글이어도 아이콘 안의 글자를 확인한다. 미보유 캐릭터도 리리안 도감 → 미션 → 친밀도 18에서 왼쪽 보상 아이콘으로 열람할 수 있다. 수령이나 일괄 수령은 누르지 않는다.
2. 매 회차 `event_coverage`의 `mission_badges.json`과 `mission_badge_review` 경고를 확인한다. 관측한 여섯 자리 캐릭터 배지 주소를 확장자별로 대조한다. `binding_only`는 연결과 배포 파일만 확인한 상태다. `verified`는 원본도 일치한다. 미수집 화면은 관측 0건으로 표시되므로 도감의 새 캐릭터와 이전 회차 이월분을 따로 점검한다.
3. 전체 이미지 검사에서 `image_rechecks.jsonl`의 `character_badge_needs_review`와 `default_icon_needs_review`를 확인한다. 기기 캐시만 있는 배지와 APK의 `*_defaulticon` 계열은 OCR이 비었거나 과거에 일본어 없음으로 판정했어도 새 그림과 미연결 항목을 직접 본다. 베이스는 HARD 보상 목록에 공통으로 표시된다. 기기 캐시의 날짜 접미사로 URL을 추정하지 않는다. 보류·제외 근거는 유지한다.
4. 100×100 캐릭터 배지에서 기존 ‘推し’ 날개와 배치가 같으면 승인된 ‘최애’ 라벨(98×38, 좌상단 1,60)을 재사용한다. 라벨 밖 RGBA 보존을 확인하고 실제 주소와 대응하는 등록 경로를 검사한다. 문구나 모양이 다르면 별도 검토한다.
5. 후보에 대해 `python tools/check_authoring_build.py --badge-check REVIEW/mission_badges.json`을 실행한다. 여러 회차는 옵션을 반복한다. 관측이 없으면 빈 검사표로 통과 처리하지 않는다. 미연결, 변경·확인 실패 원본, 불일치 파일은 원인을 정리하고 목록과 상세의 실기 표시까지 확인한다.

### 도감과 친밀도 18 보상 대조

- 매회 도감을 열고 `/character_book_index`의 이름과 캐릭터 ID를 포함한다. `affinity_badges.json` 결과에서 `observed`는 이번 도감 관측만 뜻한다. 배지 화면을 열었다는 의미로 해석하지 않는다. `character_book_incomplete`는 기존 ID 미관측 또는 식별 실패를 뜻하므로 수집 범위를 먼저 확인한다.
- `affinity_reward_review`의 신규 ID, 이름 변경, 추가 변형 및 연결 오류는 도감에서 보상 목록과 아이콘을 다시 확인한다. 새 ID의 보상은 확인 전까지 미열람으로 남긴다. 과거에 18단계가 없던 캐릭터도 새 근거가 나오면 재확인한다. ID로 미확인 주소를 만들지 않는다.
- 확인을 마치면 도구 옆의 `affinity_badges.json` 원장에 조사일, ID별 원문 이름의 UTF-8 SHA-256과 관측 배지 키·원본 PNG 해시·확인한 별칭 여부를 기록한다. 18단계가 보이지 않았으면 `no_18`로 기록한다. 2027-01-02 기준 도감 255종 중 199종의 390경로를 검사하며 56종은 당시 18단계 미확인이다. 기존 변형 8종은 무확장자만 확인했다.
- 빌드 검사는 원장에 등록된 전체 경로와 배포 PNG를 검사한다. 새 원본은 회차별 관측 파일로 별도 대조한다. 결과 폴더의 `affinity_routes.json`은 배지 검사 옵션으로 다시 사용할 수 있다.

### 카니발 보상과 아이템 설명

`composed_rewards.jsonl`의 팀별 보상 제목과 수량 조건을 별도로 확인한다. 이름 단독 번역으로 합성 완료를 판정하지 않는다. 상세창에서 기존 요약이 표시되면 원문 전체에 대응하는 상세 번역을 우선 재사용하고, 작은 목록용 번역은 별도 경로에 유지한다. `required_text_routes`의 `detail_ui`는 상세 API와 화면 공통 번역의 일치 및 줄 수를 함께 검사한다.

## 실행 환경

이 저장소에는 수집·분류 공통 모듈과 오프라인 표시 검사가 있다. 전체 회차를 실행하는 `refresh_translation.py`와 기기 자료는 별도 PC 작업 폴더에 있다. 아래 명령은 별도 표시가 없으면 저장소 루트에서 실행한다.

공통 도구는 Python 3.12 이상과 Pillow를 사용한다. Unity 번들 내부를 읽을 때는 UnityPy가 필요하다. 로컬 자료 검토에는 UnityPy 1.25.4를 사용했다. 표시 검사는 .NET 10 SDK로 실행하며, 모드 변경 시에도 GitHub Actions에서 같은 검사를 실행한다.

```powershell
python tools/crawler/compare_sources.py --pc $Pc --checkout $Checkout
python -m unittest discover -s tools -p "test_*.py"
python tools/crawler/runtime_probe/test_probe.py
```

## 이번 회차의 이월 소재 및 조합 확인

`event_coverage.py`는 전체 실행과 재생에서 `current_urls.jsonl`과 `current_texts.jsonl`을 우선한다. 별도 회차 파일이 없는 구 자료만 `urls.jsonl`과 `texts.jsonl`로 대조한다. 경로 수는 번역 필요 이미지 수와 구분한다. `observed_promotions.jsonl`은 경로 단위 대조표이며 홈·패스·상품의 미연결 주소는 요약에도 표시한다. `composed_news.jsonl`은 카니발의 정적 아이템명만으로 구성한 문장 검사표다. 텍스트 단독 실행에서도 `Text/02_review`의 같은 이름 파일과 `SUMMARY.json`을 확인한다. 카니발이 열려도 아이템 필드가 수집되지 않았다면 재관측이 필요하다.

홈 팝업은 `image_exclusions.json`의 원본 해시를 해당 회차의 `images/index.json`과 `images/png`에서 확인한 경우에만 이벤트 집계에서 `excluded`로 분리한다. 신년 팝업 28·30번의 제외 결정은 같은 캠페인의 배너, 가챠 본체, 다른 팝업으로 확대하지 않는다. URL만 있거나 보관본뿐인 경우, 같은 URL에서 그림이 바뀐 경우에는 다시 확인한다.

실행 예시는 `python tools/crawler/event_coverage.py --obs OBS --official OFFICIAL --cdn . --out REVIEW`다. [확정 전 대조 방법](../../docs/UPDATE_PIPELINE_KO.md)을 따른다.

## 출처별 수집과 누락 추적

PC 실행기는 신뢰하는 로컬 `--cdn` 체크아웃의 공통 모듈과 검사 프로젝트를 사용한다. 수집 전에 공유 파일의 차이를 `preflight.json`에 기록하고 해당 모드와 빌드한다. 테스트 차이와 실행 파일 차이는 별도다. 원본·관측·외부 사이트의 자료와 출력은 Git 밖에 둔다.

전체 실행과 별개로 아래 명령으로 관측 자료만 비교할 수 있다. `--download`만 인터넷을 사용한다. 출력은 각각 새 경로로 지정한다. 사이트는 [공개 캐릭터 도감](https://lilyange.future.moe/)과 그 페이지가 직접 연결하는 목록만 읽는다. 선택 자료를 생략한 경우 해당 범위는 미확인이다.

```powershell
python tools/crawler/community_roster.py --download $Snapshot
python tools/crawler/source_inventory.py --run $Run --cdn $Checkout --dest $Output --future $Snapshot --reports $Reports --device $DeviceIndex --prior $KnownOriginals
```

- `--run`은 official/runs/refresh-01과 local을 함께 가진 회차다. `--previous`는 직전 ready/Sources를 지정한다. changes.jsonl은 신규 관측과 내용 차이만 담는다. 목록에서 사라진 ID를 삭제하지 않는다.
- `--device`는 두 앱의 assets/res/img 파일에서 얻은 SHA-256과 절대 경로 목록이다. PC에 폴더 복사본 두 개가 있으면 대신 `--app-images <원본 img 폴더> <한글판 img 폴더>`를 쓴다. 원본 앱과 한글판 정보를 분리한다. `--device-png`에 로컬 PNG 폴더를 주면 파일 해시로 출처를 확인하고 크기와 RGBA로 대조한다. `device_variants`는 같은 파일명의 다른 바이트, `device_recheck`는 등록 원본과 일치가 확인되지 않은 파일이다. 둘 모두 실제 픽셀을 확인하기 전 교체하지 않는다.
- `--reports`는 기존 조사 JSON이 있는 폴더다. a90_capture_urls, a90_cache_audit와 cdn_probe_results, cdn_followup_results, cdn_edge_results 중 있는 자료를 읽는다. 운영 경로로 한정한다. 이전 실패와 추가 조사 성공이 겹치면 recovery_review에 올린다. 확장자·캐시 접미사는 추정 연결로만 쓰고 별도 주소를 생성하거나 자동 등록하지 않는다. 빈 응답과 실패 기록 없는 미보유를 구분한다.
- `official_roster`는 공식 ID 전체를 유지한다. `roster_gaps`는 미확인 ID, 이름 키, 스킬, 도감 프로필과 대사의 관측 공백을 담는다. `characters`는 사이트 번호와 스킬의 game_id를 연결한 뒤 도감명과 폴더명을 별도로 비교한다. `character_review`에는 표기 차이, 임시 프로필, 출처 충돌이 남는다. 사이트 자체 ID·번역·예정일·장비를 공식 자료로 승격하지 않는다.
- `guard_changed`는 시나리오 원문 변경, `partial_routes`는 일반 UI 치환 후 일본어가 남고 해당 API 경로에서도 해소되지 않은 후보이다. 경로별 실제 화면 검토 전 확정하지 않는다. 기존 번역 대기열, HOLD, 참고 전용 및 사용자 제외 건수를 유지한다. 자료가 없는 회차에서 항목 수 0은 완전 수집을 뜻하지 않는다.
- `image_decisions`는 기존 이미지 작업 목록의 원본 변경·미판정 행을 일반 바인딩과 가챠 레이어 양쪽에서 대조한 결과다. 단독 실행 시 `--inventory <ready/Images/inventory.jsonl>`을 지정한다. inspect와 ambiguous를 먼저 확인한다. 일치한 경우도 원본 자료가 등록된 근거일 뿐 실기 표시를 보증하지 않는다.

## 전체 수집과 평소 갱신

PC 작업 폴더의 `refresh_translation.py collect --online`에서 최초 정리와 누락 복구에는 `--scope full`, 평소에는 `--scope update`를 쓴다. 새 `--run`과 새 `--out`을 매번 지정한다. 두 방식 모두 이전 출처, 새 관측, 공지, 보조 자료를 원문·이미지 취합 전에 읽는다. `--community-online`으로 받은 외부 목록은 참고용으로 따로 둔다. 목록 ID를 공식 게임 ID로 해석하거나 임의 요청으로 바꾸지 않는다. `--news-archive`를 지정하면 과거 공지에서 장비 근거를 보존한다. 전체 모드도 현재 비공개인 화면까지 보장하지 않는다.

1. `--history` 첫 경로에는 직전 회차의 local 폴더를 지정한다. 나머지 경로는 보관한 이미지 원본과 스테이지 관측 대조에 쓴다. `--previous-sources`에는 같은 기준으로 정리했던 ready/Sources를 넣는다. `--prior-official`은 공식 자료, `--prior`는 기존 원본 PNG 대조용이다. 보존한 입력을 다시 검사할 때는 `replay`를 사용한다.
2. A90에서 실제로 열 수 있는 화면과 메뉴만 조사한다. 수집 시한은 해당 회차에 허용된 시간으로 한정한다. 설정 복구 시각, 이전 파일명 목록, 실행별 관측 시각을 구분한다. 18분은 과거 한 회차에서 정한 시간이다. 완료하면 즉시 복원하고 원문과 구별되는 비식별 관측 자료만 보존한다. 기기 원시 자료와 계정 관련 파일은 저장소·번역 인계본에 넣지 않는다.
3. 앱 실행별로 `python tools/crawler/capture_receipts.py <해당 실행 로그> <실행 전 파일명 목록> <이미 필터링한 화면 폴더> <새 출력 폴더>`를 실행한다. 목록에는 경로를 제외한 파일명만 한 줄씩 쓴다. 생성한 폴더를 각각 `--captures`로 넘긴다. 같은 바이트를 재사용한 경우도 최근 화면 관측과 최초 보존 시각을 분리한다. 모호하거나 없는 기록은 관측으로 세지 않는다. 여러 실행의 로그를 날짜 없이 한 파일로 섞지 않는다.
4. 실제 서버가 명시한 일반 PNG만 새로 확인한다. 보관 사진, 기기 캐시, 다른 확장자, URL이나 파일 바이트만 다른 경우와 픽셀 변경을 구분한다. `--device-index`는 같은 시점의 해시 목록, `--device-png`는 각 앱의 img 폴더다. `--shop-before`에는 상점에 들어가기 전의 mshop 폴더를 별도로 지정한다. 실패했던 주소는 새로운 성공 근거 없이는 반복하지 않는다.

### 클라이언트 전수 조사와 진도별 수집

`web_bootstrap_bundle_keys.jsonl`에서 WebGL 초기 목록과 현행 목록을 따로 비교한다. 같은 키에 여러 이벤트 타입이 달릴 수 있다. `game_objects`는 프리팹 키의 대응이고 `routes`는 이벤트 등 세부 타입을 포함한 결과다. `local_key_comparison`은 두 플랫폼의 기본 번들에 선언된 키와 타입을 비교한다. 파일을 받지 못한 경우 이 비교가 성공해도 원본 검사는 미완료다.

공식 Addressables 목록의 파일 확보와 내부 문자열 조사는 각각 집계한다. 최초 `--scope full`은 Android·WebGL의 검증된 원격 번들을 모두 읽는다. 다음 `update`에도 직전 `--previous-sources`의 `remote_*.jsonl`을 제공하면 파일을 다시 해시한 뒤 내용·역할·검사기 버전이 같은 성공 기록만 재사용한다. 스냅샷에 파일이 없거나 검사에 실패하면 해당 범위를 미확인으로 남긴다. `catalog_links.json`과 `apk_bundle_keys.jsonl`은 내장 카탈로그와 현행 목록을 자산 키·타입·의존 번들로 비교한다. 경로 일치만으로 두 버전의 파일이 같다고 보지 않는다.

현행 수집에서는 APK의 정적 일본어와 비식별 응답의 필요한 게임 필드를 `local/evidence`에 보존한다. `--history`로 지정한 각 local 폴더의 captures가 있으면 과거 근거로 사용한다. `--previous-sources`의 `quest_memory.jsonl`도 이어받는다. 과거에만 본 층·개방 여부를 현재 실적으로 집계하지 않는다. 이전 형식의 회차를 다시 읽을 때는 다음과 같이 별도 폴더를 만들 수 있다. 여러 입력은 `--captures` 또는 `--archive`를 반복한다. 기존 입력과의 일치 여부를 확인하며 이 단계에서 네트워크나 기기를 사용하지 않는다.

```powershell
python "$Checkout/tools/crawler/snapshot_evidence.py" --local "$Run/local" --captures $CurrentCaptures --archive $PastCaptures --apk $OriginalApk --out $Evidence
python "$Pc/tools/crawler/refresh_translation.py" replay --scope full --cdn $Checkout --run $Run --evidence $Evidence --dotnet $Dotnet --previous-sources $PriorSources --out $NewOutput
```

- `ready/Sources/quest_access.csv`에서 장·난이도·스테이지가 같은 상세, 별 조건, 첫 보상, 드롭과 적 편성을 나눠 본다. 같은 난이도·드롭 번호에서 관찰된 아이템은 후보로만 쓴다. 서로 다른 구성은 충돌로 표시하고 수량·확률은 추정하지 않는다. 일반 퀘스트와 총력전도 섞지 않는다.
- `quest_frontier.csv`는 진도상 열려 있는 선행 지점과 뒤에 연결된 전투·스토리 수를, `quest_towers.jsonl`은 로비와 공식 도움말의 요일을 보여 준다. 선행 조건명 불일치, 순환, 중복 ID 및 상세 부재는 `quest_links.jsonl`에서 확인한다. `quest_followup.csv`는 이미 잠금으로 확인한 항목을 뒤에 둔다. 자동 개방이나 요청 재생은 하지 않는다.
- `client_text.jsonl`에는 APK·WebGL 기본 자산, 코드 문자열, 원격 UI와 필드의 원문 및 위치가 있다. 시나리오는 전용 위치 조사로 보낸다. `client_review.csv`는 우선 볼 문구와 서식이다. `client_short.csv`는 `client_other.csv` 중 짧은 안내와 조합 표현을 따로 뽑은 부분집합이다. 숫자·날짜 예시 조회는 실제 표시 증거가 아니다. 앱에 없는 WebGL 전용 문구와 로그·필터·개발용 문자열을 구별한다.
- 이 결과는 로컬 조사 자료다. 정적 추출만으로 초벌 대기열이나 번역 사전에 넣지 않는다. 실기 또는 표시 코드에서 문맥과 조합 방식을 확인한 뒤 기존 경로를 우선 사용한다. 과거 원문과 입력 증거는 공개 저장소에 올리지 않는다.

### 결과를 읽는 순서

- `ready/INDEX_KO.html`에서 캐릭터 이름·ID·의상과 시나리오를 찾아본다. 이름 출처, 현재 관측, 사전 일치, 실기 확인은 서로 독립적이다. `field_changes.jsonl`은 개수가 같은 원문 교체와 CDN만 변경된 경우를 구분한다. 비교 자료의 범위를 넓혀 처음 보인 항목도 added에 포함된다.
- `quest_coverage.jsonl`에서 퀘스트 ID·난이도·스테이지 ID별 목록과 상세 수신을 비교한다. 목록에 같은 제목이 있는 것만으로 적·드롭·별 조건 수집을 완료 처리하지 않는다. `quest_missions.jsonl`은 조건 ID별 원문과 실제 관측 스테이지, 목록의 잠재 적용 수를 나눈다. 과거 상세만 있는 행은 새 회차의 상세로 계산하지 않는다.
- `quest_followup.csv`에서 다음 방문 후보를 목록 신규·이름과 별 조건 ID 및 적 편성·보상 참조 차이·상세 미확보·과거 표본 순으로 확인한다. `quest_history.jsonl`은 상세 응답을 받은 당시의 정보와 근거 해시를 보관한다. 방문을 건너뛰어도 이전 회차의 `ready/Sources`를 `--previous-sources`로 계속 전달하면 근거가 이어진다. 같은 참조 번호 안에서 적 정보와 드롭이 바뀌면 목록만으로는 알 수 없다. 목록에서 빠진 스테이지와 이번에 이미 상세를 수신한 곳은 방문 후보에서 뺀다. 개방 여부나 재화 사용 가능 여부는 화면에서 확인하며 자동으로 진입하지 않는다.
- `logo_review.jsonl`에서 현재 로고의 표시 필드와 미션 ID, 실제 원본 경로, 원본 파일 일치 및 번역 연결을 먼저 확인한다. 미션 2190이 과거 2073 로고를 사용한 사례처럼 파일 번호는 미션 ID와 다를 수 있다. 작은 글자가 OCR에서 0자로 잡혀도 육안 확인 대상에 남긴다. 로고 파일을 찾았다는 이유만으로 실기 표시나 수정 필요 여부를 단정하지 않는다.
- `item_components.jsonl`은 획득처와 사용처 항목, 개별 사전 키만 보존한다. 화면의 순서·생략·조합은 따로 확인한다. `album_routes.jsonl`에는 가챠 상세의 배열 대응과 도감 원문을 나란히 놓는다. `album_reuse_candidates.jsonl`은 양쪽에서 일치한 유형으로 찾은 검토 자료다. 자동 연결하거나 미관측 캐릭터를 노출됐다고 판정하지 않는다.
- `Sources/stage_coverage.json`, `receipt_by_path.jsonl`, `image_delta.jsonl`, `alternate_checks.jsonl`에서 출처별 결과와 비교의 한계를 확인한다. OCR이 비어도 신규 배너·이벤트 로고와 글자가 들어갈 수 있는 아이콘을 확인한다. 일반·조립·가챠 레이어와 기존 제외 근거를 먼저 대조한다.

## 시간차가 있는 행사

1. 새 공지와 수집 시각을 KST로 대조한다. 홈 수집이 하루 이내여도 자정, 05시, 정오를 넘겼으면 `home_predates_*_kst`를 확인한다. 정기 시각은 재점검 신호다. 실제 행사별 일정은 공지 본문을 우선한다.
2. `event_coverage.json`의 `campaign_checks`는 공지 종류와 제목에 따라 필요한 화면별 마지막 수집을 비교한다. `observed_after_notice`는 시각만 확인한다. 동일 ID나 실제 표시 일치까지 보증하지 않는다. 예전 자료에 시각이 없으면 미확인으로 둔다.
3. 당일 최초 접속 전에 수집을 준비한다. 로그인 보너스가 다시 나오지 않으면 이미 저장된 게임 이미지 캐시의 `mloginbonus`도 `--device-images`에 포함한다. `device_display_without_url`은 원본 후보로만 보존하고 캐시명에서 배포 URL을 만들지 않는다.
4. 홈, 일일 패스, 상점, 이벤트 목록과 각 개방 스테이지의 상세를 확인한다. 일반 퀘스트도 `/quest_detail`의 별 조건과 적 정보를 따로 본다. 개방 예정 스테이지는 다음 개방일에 다시 수집한다.
5. 가챠 목록과 상세는 둘 다 필요하다. `banner`가 빈 바탕일 수 있다. `logo`, `banner_logo`, `gacha_img`는 별도 확인한다. 동일한 픽셀의 홈 광고가 있어도 두 경로를 유지한다. OCR 결과가 비어도 `06_review`, `08_gacha_layers`, `missing_references.jsonl`을 확인한다. 원본 미확보, 글자 없음, 기존 제외는 구분한다.

### 시나리오가 없는 이벤트와 카니발

가챠는 `event_coverage.json`의 `gacha`에서 상품 ID와 시작일별로 `/gacha_rate`의 본문 및 상세 배너를 대조한다. `gacha_detail_review`에 과거 상시 상품이 포함될 수 있다. 공지 기준일과 비교해 이번 작업과 분리한다. 목록의 `banner`와 상세의 `banner_logo`는 다른 파일이다. 홈 배너와 원본이 같으면 작업본을 재사용하되 두 URL을 모두 기록한다.

- 새 회차의 PC 수집기 `refresh_translation.py`에 현재 허용된 관측 폴더(`--captures`, 반복 가능)와 게임 이미지 SHA-256 목록(`--device-index`)을 전달한다. 직접 `lily_full.py run`을 쓰면 각각 `--event-captures`, `--event-device-index`다. `--event-seeds` 수동 목록과 섞지 않는다.
- `event-special/observed_ids.json`은 이벤트 목록·상세·특효 화면의 퀘스트 ID 및 정규 게임 폴더의 이벤트 배너 번호만 기록한다. 카탈로그 범위 밖은 근거가 있는 ID만 추가한다. 결과의 `observed_additions`와 `evidence_issues`를 확인하고 근거가 달라지면 새 회차로 실행한다. 그림 번호와 퀘스트 번호가 다를 수 있어 특효 응답을 다시 대조한다.
- 유형 22는 `/carnival_index`를 대조하고 보상 화면은 `/carnival_reward`를 따로 확인한다. 로컬 자료 준비 시 `auth_assets.carnival.project`로 고정 문구만 추린다. 개인 순위, 선택 상태, 다른 이용자의 소식은 제외한다. 팀명 두 필드는 번역 검토 대상이며 자동 등록하지 않는다. 팀 선택이 필요한 항목은 미관측으로 기록한다.
- `stage_id == story_id > 0`, `quest_type == 0`, `battle_max_wave == 0`이 모두 명시된 경우에만 전투 상세 요청에서 제외한다. 해당 `story_ids`의 대사·선택지는 시나리오 원문 검사에서 대조한다.

## 기간 한정 상점 이미지

1. 매 갱신 때 상점 진입 전 게임의 `assets/res/img/mshop`을 별도 폴더에 복사한다. 기간 한정 탭에서 아래까지 스크롤해 타일이 로드된 뒤 다시 복사한다. 상품 구매·무료 수령은 하지 않는다. 일일 패스의 `/loginpass_index`만 있으면 상점은 미확인이다.
2. PC 전체 수집은 `refresh_translation.py collect`에 `--shop-before <진입 전 mshop> --device-images <진입 후 img>`를 준다. `obs/shop_input.json`에 공개 경로와 대조용 해시를 고정한다. 수집 단계는 최신 유효 `/shop_index`의 상품 이미지와 캐시 신규·변경 후보를 함께 받아 일반 이미지 파이프라인으로 보낸다. replay는 저장한 자료만 읽는다. 이전 자료에 스냅샷이 없으면 미확인 경고를 유지한다.
3. `ready/COVERAGE.json` 및 `ready/Images/SUMMARY.json`의 `shop_tiles.requires_followup`, `shop_tiles.json`과 `shop_pending.jsonl`을 함께 본다. 캐시명에서 파생한 주소는 수집 후보로만 사용한다. 파일명 뒤 숫자는 캐시 변형이며 상품 ID에 합치지 않는다. 동일 URL도 다시 받고 원본 교체 여부를 비교한다. 제외 이력을 적용하며 자동 게시하지 않는다.
4. 별도 조사나 빠른 차분 수집에도 아래 절차를 포함한다. `update_pipeline.py prepare`는 `--shop-before`와 `--shop-after`에 각각 mshop 폴더를 받으며 다운로드 없이 목록만 만든다. 아래 명령의 `observed_images.py`는 PC 전용이다. 기존 전체 인벤토리를 덮어쓰지 않도록 별도 출력 폴더를 쓴다.

```powershell
$probe = @('--root', $cdn, '--capture-dir', $captures, '--before', $before, '--after', $after, '--out', $out)
python tools/crawler/shop_tiles.py @probe
python tools/crawler/observed_images.py "$out/shop_images" "$out/shop_urls.jsonl" --online --workers 2
python tools/crawler/shop_tiles.py @probe --inventory "$out/shop_images/index.json" --cache-png "$run/local/extra/shop_cache_png.json"
```

PC 전용 `extra_images.py`는 상점 캐시 파일 해시와 추출한 PNG 해시를 연결한 `shop_cache_png.json`을 만든다. 같은 수집 회차의 자료가 없으면 `--cache-png`를 생략한다. 기기 파일과 원본이 직접 일치하지 않아 대조 자료가 필요한 `cache_unverified`와 양쪽 PNG가 다른 `cache_mismatch`를 구분한다.

## 홈 광고는 매 갱신 때 따로 확인

홈에 정상 접속한 뒤 새 `/home_index` 수집 시각을 확인한다. 단말에서 같은 응답 본문은 이전 파일을 재사용할 수 있다. 기기 파일을 오늘 복사해도 새 응답을 확보했다고 볼 수 없다. 홈 방문이나 공개 카탈로그만으로는 최신 광고를 보장하지 않는다.

- 작은 배너는 `home_canvas.banner_url`, 큰 팝업은 `landing_all`과 `landing`에서 읽는다. 자동 팝업을 이미 닫았으면 `landing`이 비어 있을 수 있다. 광고 번호만 보고 URL을 만들지 않는다.
- PC 수집기는 `ready/Images/home_ads.json`, `home_ads_urls.jsonl`과 `ready/COVERAGE.json`을 생성한다. 저장소의 `update_pipeline.py prepare`도 동일한 홈 목록을 내보낸다. prepare는 다운로드하지 않으므로 `bound_unverified`는 경로만 연결된 상태다.
- `no_home_index`, `renew_home_index`(24시간 경과 또는 시계 오차), `incomplete_home_input`이 있으면 현재 시점의 누락 0건으로 보고하지 않는다. 24시간은 재수집을 권하는 운영 기준이다. 당일 새 광고가 보이면 이보다 짧아도 새로 수집한다. 과거 회차 재생은 그 당시 자료만 평가한다.
- `collect`·`refetch`는 원본 확보, `review`·`source_changed`는 원본 대조 대상이다. `unpaired`는 한쪽만 관측된 광고 번호다. 정상 단독 광고인지 확인하고 미관측 URL을 추측하지 않는다. `excluded`는 기존 원본 해시 기반 제외다. HOLD나 신규 번역으로 합산하지 않는다.

홈만 비교하려면 새 작업 폴더에서 아래 순서로 진행한다. 두 번째 줄은 PC 전체 수집기 전용이다. 공개 이미지 경로만 전달하고 캡처 원문은 비공개로 유지한다.

```powershell
python tools/crawler/home_ads.py --root $cdn --capture-dir $captures --out $out
python tools/crawler/observed_images.py "$out/images" "$out/home_ads_urls.jsonl" --online --workers 2
python tools/crawler/home_ads.py --root $cdn --capture-dir $captures --out $out --inventory "$out/images/index.json"
```

번역 작업에는 [공통 작업 지침과 제외 기록 양식](../../docs/UPDATE_PIPELINE_KO.md#원본-보존과-제외-사유-기록)을 적용합니다. 신규 인계에는 최신 `REVIEW_KO.md`와 동결 `HOLD_POLICY_FROZEN.md`를 함께 전달합니다. 과거 승인본 중 이번 배포에만 허용한 구도 변경본은 참조 자료에서 제외합니다.

Public collection remains anonymous. Android response collection requires a normally logged-in app and does not prove anonymous access or full-game coverage. No BaiNiaoGKD dependency or paid model API is used.

## PC와 저장소의 역할

저장소는 공통 수집·정규화·분류·검사 모듈의 비교 기준이다. 전체 실행 명령 `refresh_translation.py`, APK·원격 이미지 수집과 OCR 조립기는 로컬 PC에서 관리한다. 개인 캡처, 스냅샷, 작업 중인 초벌 파일은 저장소 밖에 보관한다. `compare_sources.py --pc <PC 프로젝트 루트> --checkout <저장소 루트>`는 줄바꿈을 통일하고 공통 소스·정책과 테스트를 따로 비교한다. 어느 한쪽이라도 다르면 종료 코드 1이다. PC 전용 파일은 비교 대상에 넣지 않는다.

PC 수집기의 `--ui-consumers`는 로컬 Android 참조 함수 목록이다. JSONL 각 행의 `source_file`(메타데이터 SHA-256), `index`(문구 번호), `source_sha256`(원문 SHA-256)이 모두 일치할 때만 `methods` 배열을 쓴다. 버전 변경 시 이전 목록의 `unmatched`를 확인하고 현재 클라이언트의 참조 목록을 다시 만든다. 목록이 없거나 불일치해도 표현 자체를 이용한 선별은 계속된다.

`Sources/client_consumers.csv`는 버튼·표시 행·오류·설정·로딩과 조합형·문맥 확인 대상을 구별한다. `client_short.csv`와 중복될 수 있다. 참조 함수만으로 실제 표시를 확정하지 않는다. `Text/02_review/route_replay.csv`는 API 관측 후의 표시 선택을 검토하는 별도 자료다. 두 결과 모두 검토 전용이며 기존 보류·참고·표시 제외를 유지한다.

수집기 출력에서 가장 먼저 `ready/Text/INTAKE.json`과 `ready/event_coverage.md`를 확인한다. `field_review`에 경로가 남아 있어도 번역할 수 있다. 현행 CDN 적용 여부를 결정할 때는 경로와 스킬 효과 ID를 별도로 점검한다. 번역 재사용, 표시 거절, 본문 유형 확인, 이미지 제외를 서로 다른 항목으로 관리한다.

이미 정규화한 자료로 인계 파일을 다시 만들 때는 아래 순서를 쓴다. 새 작업 폴더에서 시작하고 `$Local`에는 같은 기준본의 관측 자료와 APK 추출문, 시나리오 재생 위치, [표시 검사](runtime_probe/README_KO.md)로 만든 UI 조회 결과와 슬롯 검사가 필요하다. 공지 자료가 별도면 마지막 명령의 `--official`만 해당 자료로 바꾸고 이전 공식 자료를 `--prior`로 전달할 수 있다.

```powershell
python tools/crawler/translation_queue.py $Cdn $Local $Official "$Out/draft"
python tools/crawler/assemble_text.py $Cdn $Local $Official "$Out/draft" "$Out/ready/Text"
python tools/crawler/review_intake.py --ready "$Out/ready" --cdn $Cdn --official $Official --slots "$Local/slot-audit.json"
```

## A90 가챠 자동 연결 (LilyMod 0.6.6 이상)

아래 일반 수집에서 기간을 지정해 broad 모드를 켜면 가챠 측정도 함께 켜집니다. 설정이 적용되면 가챠 목록을 열고 원본 캐시 측정을 기다립니다. 경로당 약 0.4초 간격이라 24개 경로라면 첫 순회에 약 9~10초가 걸리고, 원본 로딩이나 재시도가 있으면 더 걸립니다. 완료 여부는 현재 목록의 메인·교대 경로 수와 측정 상태로 확인합니다.

일반 `--pull`은 같은 폴더에 `gacha_gpu.json`도 저장합니다. **회차마다 새 폴더를 사용하고 목록과 측정 파일을 함께 보관하세요.** `tools/update_pipeline.py prepare --capture-dir ... --out ...`은 후보 정본에 새로 연결한 수를 `gpu_bound`로 보고합니다. 로컬 전체 수집기의 `refresh_translation.py`는 이미지 인계 폴더 `ready/Images`에도 측정 파일을 전달합니다.

여러 폴더를 합칠 때는 각 폴더의 최신 `/gacha_index`에 있는 `captured_at_utc`로 회차를 구분합니다. 최신 목록에서 측정이 끝나지 않았으면 과거 회차의 성공으로 채우지 않습니다. 입력 순서나 파일 수정 시각은 사용하지 않습니다. GPU 단독 파일처럼 시점을 확인할 수 없거나 시각이 같은 기록끼리 충돌하면 해당 경로가 `ambiguous`로 인계됩니다. 현재 회차에서 다시 측정한 자료만으로 재검토하세요.

가챠 그림은 일반 이미지 목록과 [전용 표시 레이어](../../docs/UPDATE_PIPELINE_KO.md#가챠-표시-레이어-인계)를 함께 대조합니다. 다음 명령은 저장한 자료만 읽으며, 출력 폴더에 `gacha_layers.json`을 만듭니다. `--capture-dir`은 여러 번 지정할 수 있습니다. `--inventory`에는 원본 이미지 수집기의 index.json 또는 inventory/all.json을 지정합니다. 교대 URL은 단일 문자열과 배열을 모두 읽으며 각 URL의 번호와 리비전을 유지합니다.

```powershell
python tools/crawler/gacha_layers.py --root . --capture-dir D:/runs/current/captures --inventory D:/runs/current/local/images/index.json --out D:/runs/current/layer-review
```

`review_layer`는 라벨 검토, `check_direct_png`는 일반 교체 사전 대조, `measurement_required`는 기기 측정 확인, `source_conflict`와 `changed_source`는 원본 대조가 필요합니다. `gpu_unbound`와 `empty_layer`는 기존 경로를 확인합니다. `registered`도 실기 검증 완료를 의미하지 않습니다. `--gpu-only`를 쓰면 API 경로 중 아예 측정되지 않은 URL은 알 수 없으니 일반 수집 목록도 함께 사용합니다.

원화 편집이 어려워도 기본·교대별 `gacha_label_tasks.json`을 유지합니다. 같은 유형의 `reuse_candidates`에서 문구·스타일·판을 찾고, 원화는 보존한 채 검수한 글자만 표시 레이어로 연결합니다. HOLD와 사용자 제외를 지킵니다. `review/gacha_labels.json`에 원문에서 확인한 필요 문구를 위치별로 중복 포함 기록합니다. `review_required`와 `review_mismatch`를 해소하고 최신 수집본으로 `python tools/check_authoring_build.py --gacha-check D:/runs/current/layer-review/gacha_layers.json`을 실행합니다. 새 수집본 없이 기존 파일만 검사하면 미등록 교대를 발견할 수 없습니다. 홈 팝업은 `popup_followup.json`에서 따로 확인합니다. 배너나 라벨 파일만 있는 경우는 미적용입니다.

API 본문을 추가로 수집하지 않고 가챠만 측정할 때는 다음 절차를 사용합니다. 기존에 별도로 켠 API 수집 설정은 그대로 유지됩니다.

```powershell
python tools/crawler/pull_auth_capture.py --serial DEVICE --gpu-only --enable --minutes 30
# 앱을 시작한 뒤 가챠 목록을 엽니다. 뽑기나 탭별 순회는 필요하지 않습니다.
python tools/crawler/pull_auth_capture.py --serial DEVICE --gpu-only --pull --out-dir D:/crawler_work/gpu-run
python tools/crawler/pull_auth_capture.py --serial DEVICE --gpu-only --disable
python tools/update_pipeline.py prepare --root . --out D:/crawler_work/new-run --gacha-captures D:/crawler_work/gpu-run
```

직접 빌드할 때는 `python tools/lily_cdn.py build --root . --out D:/crawler_work/new-build --gacha-captures D:/crawler_work/gpu-run`을 사용합니다. 이 옵션은 성공 시 현재 작업 트리의 정본에도 일치한 값을 기록합니다. 두 명령 모두 `--gacha-captures`에 `ready/Images`를 지정할 수 있습니다. 원본 ID·URL·메인/교대·리비전·PNG 해시가 모두 같은 경로만 연결합니다. 기존 번역 및 이미지 작업은 그대로 유지합니다.

`measured`는 원본 캐시의 GPU 측정 수이고 `confirmed_on_screen`은 실제 화면에서도 관측된 수입니다. `pending`이 남으면 캐시 다운로드가 끝난 뒤 목록을 다시 열어 수집합니다. 누락·충돌한 신규 경로는 빌드가 중단됩니다. 구형 모드에서 이미 등록된 값의 재생은 가능합니다.

## Collect

LilyMod supports CaptureMode=broad. It passively records successful game responses; the PC tool does not issue game actions or visit menus. The seven-endpoint field policy applies to **strict mode**, not broad mode. Broad mode already captures quest preparation, equipment preparation, harvest, snowroll, guide, gacha trade and other routes. Authentication and integrity endpoints remain excluded.

```powershell
python tools/crawler/pull_auth_capture.py --serial DEVICE --enable --minutes 30
# --enable selects broad unless --capture-mode strict is explicitly supplied.
# Open intended menus in the app, then:
python tools/crawler/pull_auth_capture.py --serial DEVICE --pull --out-dir D:/crawler_work/captures
python tools/crawler/pull_auth_capture.py --serial DEVICE --disable
python tools/crawler/export_authoring_delta.py --root . --capture-dir D:/crawler_work/captures --out D:/crawler_work/update-001 --apply-reuse
```

The last command imports captures, constructs the unified master, and connects approved translations. It performs no network requests. Use a new output directory for a new capture snapshot. Alternatively, pass an existing completed `--master <run>/hybrid/unified-master`.

Captures use auth_capture_v2/ on the device; broad envelopes have schema v3. Incremental pull reuses existing immutable files. A damaged file is reported independently. Broad redaction checks forbidden structured keys; user names/chat and account-shaped data can remain. Keep raw captures and import outputs outside the repository.

For this A90, connect VPN for login, disconnect after reaching home, and reconnect on access issues. Do not spend currency without authorization. Harvest is a reward-collection action, not a read-only request.

## Fields and future updates

For routine updates, use [the staged update pipeline](../../docs/UPDATE_PIPELINE_KO.md): `tools/update_pipeline.py prepare --capture-dir ... --out ...`, then `apply --run ...`. The individual adapter remains available for investigations. Achievement and badge IDs are retained through catalog import alongside existing character/equipment/ability IDs.

policy/observed_text_fields.json records 294 official display fields observed on 2026-12-01. Exact endpoint/path matches are publication candidates. New fields remain local pending observations until their role is identified. This publication list does not restrict broad collection.

user_data.*, account endpoints, chat messages, and user-name fields are excluded from new authoring observations and bindings. Official quest chapter comments remain eligible. Raw responses are not copied wholesale to the CDN catalog.

Identity recovery handles m_character_id, equipment_id, nested info/effect IDs, and ability levels. The reviewed-schema overlay projects known fields so ability_lock cannot cancel identity recovery; original broad fields remain captured. default_iconFrame is not an ult_ skill.

The adapter reuses exact sources when publishable authoring translations agree. Existing withheld decisions take priority. Numbered titles derive patterns from approved stems/numbered translations. Equipment descriptions can reuse a body plus the common maximum-upgrade annotation.

## 교환소 로고

회차의 `mexchange/` URL은 이전 캐시 여부와 관계없이 우선 검사한다. PC 온라인 수집에서는 관측한 교환소 로고를 다시 확인한다. `exchange_logo_review` 경고가 있으면 `exchange_logos.json`에서 원본 변경과 연결 누락을 구분한다. `binding_only`는 원본 대조 없이 URL과 번역 파일만 확인한 상태다. 후보 빌더의 `--exchange-check`에 해당 파일을 전달해 배포용 연결을 다시 검사한다.

## Outputs

- crawl/auth-import/: local broad payloads, endpoint schema map, text records and referenced asset URLs. Import does not download referenced images.
- crawl/unified-master/: category records and original book IDs.
- observed_routes/: added bindings, common patterns and withheld observations.
- remaining_pending.jsonl: unresolved sources after reuse and patterns.
- report.json: connection/exclusion counts and remaining pending count.

These are local work products. Selected official observations enter the authoring catalog; tools/lily_cdn.py generates the CDN runtime dictionaries. The 48 observed endpoints are not an exhaustive game API count. Box gacha, unavailable arena internals, and spending/result flows were not collected.
