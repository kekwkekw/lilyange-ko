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

새 번역은 기존 용어·검수 절차에 따라 `authoring/ko/` 및 필요한 bindings에 반영한다. 원문 키·수치·태그를 보존한다. candidate를 직접 편집했다면 생성 계획을 재사용하지 말고 정본에 승인 변경을 반영한 뒤 새 출력 폴더로 prepare한다. 입력 없이 실행하면 현재 정본만 빌드할 수 있다.

```powershell
python tools/update_pipeline.py apply --run D:/runs/update-001
```

apply는 준비 후 정본이 달라졌거나 산출물 해시가 달라졌으면 덮어쓰지 않는다. 변경 파일만 백업하고 파일별 교체 후 manifest를 마지막에 반영한다. 처리 중 쓰기 예외에는 이미 쓴 파일을 복구한다. 전원 차단을 포함한 파일시스템 전체 트랜잭션을 보장하지는 않는다. 이전 파일은 실행 폴더의 `backup/`에 남는다. 파일 삭제는 자동 처리하지 않는다.

Git diff로 의도한 변경을 확인한 뒤 기존 승인 범위에 따라 커밋·게시한다. 도구가 Git push, 기기 조작, 유료 API, 신규 HOLD 해제를 실행하지 않는다. Actions는 정본과 배포 파일 일치 및 변경 충돌/복구 관련 테스트를 실행한다.

원본 응답과 실행 폴더는 저장소에 넣지 않는다. `--capture-dir`은 이미 확보한 인증 응답을 받아 처리하는 기능이며, 인증 없이 모든 API를 수집할 수 있다는 의미가 아니다.
