# Authenticated collection → authoring reuse

Public collection remains anonymous. Android response collection requires a normally logged-in app and does not prove anonymous access or full-game coverage. No BaiNiaoGKD dependency or paid model API is used.

## Collect

The installed LilyMod v0.5.4 supports CaptureMode=broad. It passively records successful game responses; the PC tool does not issue game actions or visit menus. The seven-endpoint field policy applies to **strict mode**, not broad mode. Broad mode already captures quest preparation, equipment preparation, harvest, snowroll, guide, gacha trade and other routes. Authentication and integrity endpoints remain excluded.

```powershell
python tools/crawler/pull_auth_capture.py --serial DEVICE --enable
# --enable selects broad unless --capture-mode strict is explicitly supplied.
# Open intended menus in the app, then:
python tools/crawler/pull_auth_capture.py --serial DEVICE --pull --out-dir D:/crawler_work/captures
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
