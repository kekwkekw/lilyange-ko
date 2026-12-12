# CDN 업데이트 절차

수집 완료 데이터 → 승인 번역 재사용 → 실제 관측 경로 연결 → 번역 대기 분리 → CDN 빌드 → 변경분 반영 순서다. 기존 공개 crawler와 인증 캡처 importer를 사용하며, 새 네트워크 수집기나 자동 번역 API를 추가하지 않는다.

## 일반 업데이트

저장소 루트에서 실행한다. 출력은 저장소 밖의 새 디렉터리를 사용한다.

```powershell
python tools/update_pipeline.py prepare --root . --master D:/runs/latest/hybrid/unified-master --out D:/runs/update-001
# 실제 기기에서 이미 회수한 캡처를 입력할 때는 --master 대신:
# --capture-dir D:/captures/latest
```

`report.json`은 전체 결과, `plan.json`은 변경 경로와 해시다. `candidate/`는 수정 후보 정본, `cdn/`은 생성된 배포 파일이다. 실제 저장소는 prepare로 변경하지 않는다.

| 파일 | 용도 |
|---|---|
| `translation_queue.jsonl` | 같은 원문을 한 번으로 묶은 신규 번역 검토 대상. 모든 관측 문맥 유지 |
| `pending_sources.jsonl` | 번역 제외 문자열·보류를 포함하는 전체 미연결 목록 |
| `scenario_review.jsonl` | 정확한 스크립트·위치·원문 해시의 확인 대기 |
| `delta/` | 기존 importer의 상세 재사용·경로 연결 결과 |

큐가 비어도 입력에 없는 자산까지 번역 완료라는 뜻은 아니다. 수식 근거 대기와 테스트/참고 자료는 별도 분류로 남는다. `review/asset_dispositions.json`은 운영상 분류이며 동결 HOLD 정책이나 게시 결정을 대신하지 않는다.

새 번역은 [공통 번역 기준](../policy/terminology_ko.json)을 적용해 `authoring/ko/` 및 필요한 bindings에 반영한다. 원문 키·수치·태그를 보존한다. candidate를 직접 편집했다면 생성 계획을 재사용하지 말고 정본에 승인 변경을 반영한 뒤 새 출력 폴더로 prepare한다. 입력 없이 실행하면 현재 정본만 빌드할 수 있다.

## 초벌과 검수에 함께 적용하는 기준

1. HOLD 및 blocked 판정은 [동결 정본](../policy/HOLD_POLICY_FROZEN.md)을 따른다. 용어와 분리하며 기존 보류를 임의로 재개하지 않는다.
2. 사용자 결정, 원문과 설정, 근거가 있는 프로젝트 용어 순으로 대조한다. 용례 수나 특정 캐릭터의 과거 표기만으로 예외를 만들지 않는다. 2026년 12월 12일 이전 인계물과 당일 초벌·검수 기록은 과거 작업을 설명하는 자료다. 당시 생성 스크립트의 문구나 legacy_glossary를 새 인계에 복사하지 않는다.
3. prepare가 만드는 REVIEW_KO.md와 terminology_ko.json을 Stage A와 B에 함께 전달한다. 상세 크롤러 인계에서는 Text/03_reference에 생성된다. Stage B는 원문과 콘텍스트를 다시 확인한다. 임시 독음이 결정된 경우 근거를 남기고 용어집을 갱신한다.
4. 기존 경로는 게시 당시의 승인 범위를 유지한다. 새 경로와 숫자 제목의 근거로는 보류되지 않은 accepted 항목만 사용하고, 동일 원문의 게시 번역이 다르면 별도 검토한다. 확인한 이름은 reviewed_names에서 별도로 관리한다. 화면 폭이나 캐릭터 말투 차이는 해당 위치와 화자에 한정한다.
5. 빌드는 한국어 값의 폐기 표기 및 정수 뒤 로·으로를 확인한다. 의도한 차이인 경우 원문·화면·근거와 허용 범위를 함께 좁혀 기록한다. 일괄 치환하거나 원문 키를 바꾸지 않는다. 기존 이미지 예외 6종은 compact_image_ids로 한정한다. 픽셀 판독은 별도다.

### 배치에서 표기 충돌을 추적할 때

크롤러가 만든 Text 폴더와 같은 ID의 결과 JSONL을 사용한다. 과거 결과와 비교할 때만 실행해도 된다. 아래 예시에서 첫 줄은 초벌, 둘째 줄은 검수 결과, 셋째 줄은 현재 정본을 읽는다.

```powershell
python tools/review_ko_terms.py --text ../run/Text --results ../run/stage_b_results.jsonl --field stage_a_ko --out ../run/terms_a.jsonl
python tools/review_ko_terms.py --text ../run/Text --results ../run/stage_b_results.jsonl --out ../run/terms_b.jsonl
python tools/review_ko_terms.py --text ../run/Text --out ../run/terms_current.jsonl
```

보고서는 ID와 충돌 내용만 기록한다. 보류와 미승인 검수 결과를 제외하며 표기 검사가 대사 감수나 이미지 대조를 대신하지 않는다. 경로 검토 자료의 review_only 및 display_reference_ko는 화면에 표시됐던 용례로만 취급한다. 새 번역이나 자동 연결의 승인 근거가 되지 않는다.

```powershell
python tools/update_pipeline.py apply --run D:/runs/update-001
```

apply는 준비 후 정본이 달라졌거나 산출물 해시가 달라졌으면 덮어쓰지 않는다. 변경 파일만 백업하고 파일별 교체 후 manifest를 마지막에 반영한다. 처리 중 쓰기 예외에는 이미 쓴 파일을 복구한다. 전원 차단을 포함한 파일시스템 전체 트랜잭션을 보장하지는 않는다. 이전 파일은 실행 폴더의 `backup/`에 남는다. 파일 삭제는 자동 처리하지 않는다.

Git diff로 의도한 변경을 확인한 뒤 기존 승인 범위에 따라 커밋·게시한다. 도구가 Git push, 기기 조작, 유료 API, 신규 HOLD 해제를 실행하지 않는다. Actions는 정본과 배포 파일 일치 및 변경 충돌/복구 관련 테스트를 실행한다.

원본 응답과 실행 폴더는 저장소에 넣지 않는다. `--capture-dir`은 이미 확보한 인증 응답을 받아 처리하는 기능이며, 인증 없이 모든 API를 수집할 수 있다는 의미가 아니다.
