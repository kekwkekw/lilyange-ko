# Authenticated collection → authoring reuse

## 시간차가 있는 행사

1. 새 공지와 수집 시각을 KST로 대조한다. 홈 수집이 하루 이내여도 자정, 05시, 정오를 넘겼으면 `home_predates_*_kst`를 확인한다. 정기 시각은 재점검 신호다. 실제 행사별 일정은 공지 본문을 우선한다.
2. `event_coverage.json`의 `campaign_checks`는 공지 종류와 제목에 따라 필요한 화면별 마지막 수집을 비교한다. `observed_after_notice`는 시각만 확인한다. 동일 ID나 실제 표시 일치까지 보증하지 않는다. 예전 자료에 시각이 없으면 미확인으로 둔다.
3. 당일 최초 접속 전에 수집을 준비한다. 로그인 보너스가 다시 나오지 않으면 이미 저장된 게임 이미지 캐시의 `mloginbonus`도 `--device-images`에 포함한다. `device_display_without_url`은 원본 후보로만 보존하고 캐시명에서 배포 URL을 만들지 않는다.
4. 홈, 일일 패스, 상점, 이벤트 목록과 각 개방 스테이지의 상세를 확인한다. 일반 퀘스트도 `/quest_detail`의 별 조건과 적 정보를 따로 본다. 개방 예정 스테이지는 다음 개방일에 다시 수집한다.
5. 가챠 목록과 상세는 둘 다 필요하다. `banner`가 빈 바탕일 수 있다. `logo`, `banner_logo`, `gacha_img`는 별도 확인한다. 동일한 픽셀의 홈 광고가 있어도 두 경로를 유지한다. OCR 결과가 비어도 `06_review`, `08_gacha_layers`, `missing_references.jsonl`을 확인한다. 원본 미확보, 글자 없음, 기존 제외는 구분한다.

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

저장소는 공통 수집·정규화·분류·검사 모듈의 비교 기준이다. 전체 실행 명령 `refresh_translation.py`, APK·원격 이미지 수집과 OCR 조립기는 로컬 PC에서 관리한다. 개인 캡처, 스냅샷, 작업 중인 초벌 파일은 저장소 밖에 보관한다. `compare_sources.py --pc <PC 프로젝트 루트> --checkout <저장소 루트>`는 공통 소스와 정책 파일·테스트의 줄바꿈을 통일해 해시를 비교한다. PC 전용 파일은 비교 대상에 넣지 않는다.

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

## Outputs

- crawl/auth-import/: local broad payloads, endpoint schema map, text records and referenced asset URLs. Import does not download referenced images.
- crawl/unified-master/: category records and original book IDs.
- observed_routes/: added bindings, common patterns and withheld observations.
- remaining_pending.jsonl: unresolved sources after reuse and patterns.
- report.json: connection/exclusion counts and remaining pending count.

These are local work products. Selected official observations enter the authoring catalog; tools/lily_cdn.py generates the CDN runtime dictionaries. The 48 observed endpoints are not an exhaustive game API count. Box gacha, unavailable arena internals, and spending/result flows were not collected.
