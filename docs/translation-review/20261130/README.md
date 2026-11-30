# 2026-11-30 Stage B integration

Codex first draft and ChatGPT Pro review were integrated under the user's approval of the final-review recommendation.

- 22,570 units: 22,515 accepted (including 191 provisionally adopted names/readings), 55 withheld for source/condition/context defects.
- 151 corrected IDs: existing name consistency 64, Korean particles 18, daily-pass term consistency 69.
- 18,917 reconstructed source strings are accepted; 66 remain unresolved.
- Frozen HOLD policy SHA-256: bd2a8ae7c07000ddad460c367368e21117d8075085aa8ffdf031d97fff437459.
- The original Pro review statuses are retained in the decision records. AUTHORITY_FREEZE is the immutable input metadata, not the integration completion flag.

## Published data

UI 12,214; names 728; API pairs 38,677 across 16 endpoints; scenario fragments 100,750 in 1,152 scripts.
Compared with the local Stage 4 baseline: +9,093 UI, +145 names, +16,164 API pairs, +1,041 net scenario fragments.
All 3,121 baseline UI entries, 583 names, 22,513 API pairs, and 99,709 scenario translations are preserved. Script 10102 has 176 deterministic position relocations supported by unique current raw guards; its translations are unchanged.
The first import added 1,186 positions. Alignment filled 12 more positions and coalesced 157 overlapping candidate positions while retaining the existing guarded translations. Net positions added: 1,186 + 12 - 157 = 1,041.

`translations/ko/reference/news.jsonl` and `community.jsonl` contain hash-keyed translated reference text. They are not automatically connected to invented API paths. No original game binaries or source-Japanese scenario plaintext were added.

## Validation

The original Stage B validator reports zero errors/warnings and keeps 55 review_required rows. The CDN builder verifies every core/scenario hash. Actual LilyMod `LilytransCache.cs` replayed 11 stored sanitized device captures: 8,236 newly translated string fields and 71,228 unchanged non-string fields. Apollo(Star Crown) name/profile/skills and all 104 equipment names/descriptions pass. Scenario positive and changed-source rejection tests: 1,374 each.

The A90 was not attached during this integration. Live device download/automatic refresh was not verified. These are saved-capture/runtime-code tests, not a new phone login.

## Rebuild

1. Validate the immutable Stage A/B input and approved adoption results with the original handoff validator.
2. Run `tools/import_lilyange_stage_b.py --base <baseline-cdn-repository> --handoff <Stage-B-handoff> --adoption <approved-adoption-directory> --master <verified-unified-master> --crawler-root <public-crawler-root> --out <new-cdn-directory> --audit <external-audit-directory>`.
3. Run `tools/align_lilyange_scenario_positions.py --base <same-baseline> --candidate <new-cdn-directory> --handoff <same-handoff> --adoption <same-adoption> --crawler-root <same-crawler-root> --audit <same-audit-directory>`.
4. Verify with `tools/build_lilytrans_cdn.py --verify-only --out-dir <new-cdn-directory>`, then replay captured responses and scenario guard cases.

The importer requires the existing standard-library builder alongside it. The external source inputs/captures are not committed. Every new API pair uses an observed official endpoint/path; community-only references never become official master paths. Existing dictionary rows win over incoming candidates.
