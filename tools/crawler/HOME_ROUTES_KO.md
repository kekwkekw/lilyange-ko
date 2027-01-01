# 캐릭터 이름과 홈 말풍선 검증

HOLD 판단의 최상위 정본은 `policy/HOLD_POLICY_FROZEN.md`다. 보류·참고·번역 충돌·잠정 판정은 새 연결의 승인 근거로 쓰지 않는다. 기존 연결과 검수 이력은 보존한다.

## 수집과 이름 선별

`translation_queue.py ROOT INPUTS OFFICIAL OUT`에서 OFFICIAL의 `catalog_names.json`을 함께 읽는다. 합본 폴더에 없다면 `--catalog <공식 수집 결과의 catalog_names.json>`을 지정한다. `report.json`의 catalog_available이 false이면 선행 명칭 조사가 완료되지 않았다.

- `character_name_evidence.jsonl`은 캐릭터 ID별 공식 의상 후보와 도감 대조표다. 도감이 확인된 ID는 도감 표기를 우선한다. 동일 ID에 여러 의상명이나 표기 불일치가 있으면 자동 선택하지 않는다. 초상화 폴더명이나 시나리오의 기본 화자명으로 의상명을 대체하지 않는다.
- 미등장 캐릭터의 단일 공식 의상 후보는 이름 사전에 없을 때 character_names의 번역 또는 기존 번역 재사용 검토 대상으로 보낸다. 원문이 같은 추후 도감 단위와 하나로 관리한다. 새 이름은 도감 없이도 검수 후 등록할 수 있다. 이때 `home_routes.variant_record(character_id, jp)`로 만든 관측을 catalog/observations.jsonl에 넣고, 승인 정본의 observation_refs에 해당 record_id를 기록한다. 이 경로는 이름 사전만 추가하며 도감 관측을 생성하지 않는다.
- `home_gaps.jsonl`은 도감이 확인된 ID에 대해 이름과 대사 번호의 원문 미관측, 번역 확인 필요, 연결 누락을 구분한다. 도감 자료가 없는 실행에서 빈 파일은 전수 검사 근거가 아니다.

## 승인 후 빌드

1. 도감과 홈의 검증된 수집 자료를 미배포 후보로 가져온다. `lily_cdn.py ingest --apply-reuse`가 기존 관측과 이번 도감을 합쳐 `catalog/home_roster.json`을 기록한다. 일부 캐릭터만 관측해도 기존 항목을 제거하지 않는다. 같은 입력 묶음 안에서 동일 ID와 번호의 원문이 충돌하면 자료를 먼저 확인한다.
2. 도감 경로, 캐릭터 ID, 음성 번호, 일본어 원문을 근거로 삼는다. 구 분류명 뒤의 숫자는 ID와 일치해야 한다. 번호가 누락된 경우 도감에서 일치하는 원문과 번호를 재수집하거나 기존 자료를 재처리한다. 번호를 추측하지 않는다. 홈에서 동일 ID와 원문을 확인한 경우에만 번호 유실 또는 신규 번호에 대해 두 말풍선 경로의 text[*] 연결을 허용한다. 다른 메뉴로 넓히지 않는다.
3. Stage B 승인 정본과 관측을 등록한다. 후보에 `python tools/connect_existing_translations.py --root CANDIDATE --out REPORT --apply`를 실행해 이름 사전·도감·고정 홈·랜덤 홈 연결을 저장한다. 다시 실행하면 이미 연결된 원문은 중복 추가되지 않는다.
4. `python tools/lily_cdn.py build --root CANDIDATE --out NEW_DIR`는 등록된 도감 목록을 다시 확인하고 새 승인분의 누락된 연결을 자동 계산한다. 누락된 번호나 번역 및 경로 충돌이 남아 있으면 최종 빌드에 실패한다. 수집 직후 update_pipeline의 미리보기만 미완료 항목을 home_gaps로 별도 보고한다. 기존 도감 목록이 도입되기 전의 자료를 재현할 때는 당시 산출물을 유지한다.
5. 생성물 대조 후 고정 홈과 랜덤 홈을 별도 프로세스에서 도감보다 먼저 재생한다. 한글 이름과 음성 번호 전체를 확인한다. 원문 유지가 확정된 영문 표기는 별도 대조한다. 서버 응답을 모의한 검사와 실기에서 직접 확인한 범위를 분리해 기록한다.
