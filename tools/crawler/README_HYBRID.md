# Authenticated collection → authoring reuse

번역 작업에는 [공통 작업 지침과 제외 기록 양식](../../docs/UPDATE_PIPELINE_KO.md#원본-보존과-제외-사유-기록)을 적용합니다. 신규 인계에는 최신 `REVIEW_KO.md`와 동결 `HOLD_POLICY_FROZEN.md`를 함께 전달합니다. 과거 승인본 중 이번 배포에만 허용한 구도 변경본은 참조 자료에서 제외합니다.

Public collection remains anonymous. Android response collection requires a normally logged-in app and does not prove anonymous access or full-game coverage. No BaiNiaoGKD dependency or paid model API is used.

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
