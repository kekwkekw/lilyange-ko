# 배포 및 A90 확인 — 2026-12-01 KST

## 배포

- 구조 개편: `3cfddaa5e179c9029dd8ccba4a6ce8f1081dddb2`
- 플랫폼별 입력 해시 정렬 보완: `ad8906b0bd7d4e3c9b109db144de04a224baf0c5`
- [GitHub Actions 성공 기록](https://github.com/kekwkekw/lilyange-ko/actions/runs/46452552747): 단위 테스트 7개와 생성 파일 1,163개의 바이트 재현 검사 통과.
- 최종 CDN manifest SHA-256: `b1622f69f476135495aed0985b48855725a3cf8a49522fbbd04b2ab8909b3130`
- 공개 main의 manifest와 코어·폰트·이미지 카탈로그·참고 텍스트 10개 파일을 실제 내려받아 SHA-256 및 크기 검사 통과. PC의 이전 raw 응답 캐시를 구분하기 위해 검사 요청에는 query를 사용했다. A90의 정상 CDN URL은 query 없이 최신 manifest를 자동 수신했다.

## A90

SM-A908N의 LilyMod 0.5.2 실행과 CDN 자동 동기화를 확인했다.

- DLL SHA-256: `ab1134f21ed006fb6a61921730b8647df132bd99ba84c5e2e3720dddec127bdd`
- `CdnBaseUrl`을 `offline`에서 `https://raw.githubusercontent.com/kekwkekw/lilyange-ko/main`으로 복원.
- 로컬 override `UserData/LilyMod/cdn/`은 `cdn.backup-20261201/`로 보존. 계정·세이브 데이터는 삭제하지 않았다.
- 번역 파일을 ADB로 새 캐시에 밀어 넣지 않고 앱의 CDN 동기화로 수신했다. 첫 실행의 다운로드 4개, 이후 재실행의 다운로드 0개 로그를 확인했다.
- A90 cache의 최종 manifest와 `ui`, `names`, `api_dict`, `api_templates`, `scenario_index` 5개 파일 SHA가 공개 배포본과 일치했다.
- 실행 로그: `ui=12214, names=257, scenarios=1152, apiDict=16, apiTpl=3, apiCross=8857`.

처음에는 VPN이 꺼져 DMM 지역 제한이 표시되었다. 기존 OpenVPN 프로필은 첫 시도에 연결됐고, DMM의 마지막 로그인 방식인 Google 기존 세션으로 앱에 복귀했다. GAME START에서 한 번 나타난 다중 로그인 안내는 타이틀 복귀 후 재시도로 해소되어 홈과 도감에 정상 진입했다. 이 현상의 일반 원인을 새로 단정하지 않는다.

## 화면 검증 범위

- 홈: 캐릭터명 및 일반 UI, `/home_index`, `/loginpass_index` 실제 응답 치환 확인.
- 캐릭터 도감: `/character_book_index` 응답 치환과 목록 이름 표시 확인.
- 아폴로(성관): 이름, 출신·생일·신장·체중·CV·일러스트레이터·소개문이 한국어로 표시됨을 확인.
- 장비 도감: `/equipment_book_index` 응답 치환과 ‘대지의 잎사귀’ 이름·설명·스탯 UI의 한국어 표시 확인.
- 아폴로 스킬과 장비 104종 전체는 별도의 실제 응답 재생 검사에서 확인했다. 이번에 모든 스킬/장비 화면을 실기로 순회한 것은 아니다.

홈 대사 일부, SD 동작 라벨 및 이미지에 그려진 일본어 버튼은 이번 화면에도 남아 있다. 구조 이관 전후 UI/API/템플릿 내용과 모든 시나리오 파일은 보존되었으며, 이번 개편은 그 잔여 항목을 새로 번역하거나 이미지 교체 범위를 확대한 작업이 아니다.

## 백업과 작업 폴더

로컬 조사·백업 루트: `D:/A90_ROOT/cdn_restructure_20261201/`.

- 이전 DLL: `device_LilyMod_before.dll`
- 이전 설정: `device_config_before.json`
- 이전 모드 소스: `original_mod_sources_before/`
- 설치용 DLL·소스 ZIP: `LilyMod-0.5.2-CDN-20261201.zip`
- ZIP SHA-256: `f3c29131779be791ec63261fa7950d1e5837391a4487c35a39bd662f4abb575e`
- 화면·원 로그는 로컬 증거로 보관하고 공개 저장소에는 추가하지 않았다.

원래 `D:/lily_workspace/lilytrans` 작업 폴더도 fast-forward했고, 기존 미커밋 변경 6개는 파일 해시로 보존을 확인했다. 기존 `D:/lily_workspace/LilyMod`에는 변경된 소스 2개와 프로젝트 파일을 백업 후 반영했다.

## 이후 운영

범주별 정본 일괄 수정 → CDN 빌드 → 자동 검사 → main 게시 → 앱 실행 시 CDN 동기화 흐름을 사용한다. 이미 연결된 경로의 번역 수정에는 캐릭터별 DLL 수정이 필요 없다. 새 원문·새 필드·새 UI 문맥은 crawler 차분으로 드러나며, 알려진 필드는 검수된 기존 번역을 재사용한다. 기존 경로로 표현할 수 없는 문맥을 발견했을 때에만 mapping 또는 런타임 확장이 필요하다.
