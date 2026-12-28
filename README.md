# 리리안제 한국어 패치 · LilyMod

[![LilyMod 릴리스](https://img.shields.io/github/v/release/kekwkekw/lilyange-ko?label=LilyMod)](https://github.com/kekwkekw/lilyange-ko/releases/latest)
[![빌드 및 번역 검사](https://github.com/kekwkekw/lilyange-ko/actions/workflows/authoring.yml/badge.svg)](https://github.com/kekwkekw/lilyange-ko/actions/workflows/authoring.yml)
[![AGPL-3.0-only](https://img.shields.io/badge/license-AGPL--3.0--only-blue)](docs/LICENSING_KO.md)

안드로이드판 리리안제의 비공식 한국어 패치입니다. LilyMod가 시나리오, 메뉴, 캐릭터·스킬 설명, 교체 이미지와 일부 공지를 한국어로 표시합니다. 새 콘텐츠나 원본이 바뀐 화면에는 일본어가 남을 수 있습니다.

**[KoPatcher 설치 APK 받기](https://github.com/kekwkekw/kopatcher/releases/latest)** · [LilyMod 변경 내역](https://github.com/kekwkekw/lilyange-ko/releases/latest) · [문제 신고](https://github.com/kekwkekw/lilyange-ko/issues/new)

## 처음 설치하기

1. Android arm64 기기에 원본 리리안제(`jp.co.fanzagames.lilyange`)를 설치합니다.
2. 위 **KoPatcher 설치 APK 받기**에서 `KoPatcher-v<버전>.apk`를 받아 설치합니다. 모드 ZIP은 패치기가 자동으로 받습니다.
3. **한패 설치기**를 열고 안정 채널의 **리리안제** 카드에서 **한글판 만들기**를 누릅니다.
4. Android 설치창에서 설치를 마칩니다. 권한 설정을 다녀왔거나 창을 닫았다면 **설치 계속**을 선택합니다.
5. 한글판을 한 번 실행합니다. 패치기로 돌아와 게임 상세에서 마지막 실행 버전, 초기화와 번역 동기화 상태를 확인합니다.

**패치기 삭제나 앱 데이터 초기화에 주의하세요.** 기기에서 만든 서명 키를 잃으면 기존 한글판에 업데이트를 설치하지 못할 수 있습니다.

## 업데이트하기

| 변경된 항목 | 할 일 |
|---|---|
| 번역 문구·이미지 | 한글판을 실행하면 시작 시와 실행 중 20분마다 CDN을 확인합니다. 연결이 끊겨도 저장된 번역을 계속 사용합니다. |
| LilyMod | 패치기에서 **업데이트 다시 확인 → 리리안제 → 모드 업데이트**를 선택합니다. |
| 원본 게임 | 원본 게임을 먼저 업데이트한 뒤 패치기에서 한글판도 업데이트합니다. |
| KoPatcher | 2.1.1 이상은 **업데이트 다시 확인 → 패치기 업데이트**를 사용합니다. 2.1.0은 최신 APK를 받아 기존 앱 위에 설치합니다. |

LilyMod 0.7.6은 Galaxy A90에서 원본 1.6.201(206)과 KoPatcher 2.3.0으로 설치·갱신을 확인했습니다. 현재 기기의 지원 여부는 패치기 카드에서 확인하세요.

## 번역 설정

홈이나 스토리의 설정창에서 **번역** 탭을 엽니다.

- **표시**에서 한국어·일본어, UI 글꼴 굵기(자동·굵게·중간·얇게), 가독성 보정을 조절합니다.
- **대화창**에서 대화창과 이름창의 불투명도를 따로 바꿀 수 있습니다.
- 다음 실행에도 유지하려면 **기본값 저장 → 저장 및 적용**을 누릅니다. **이번 실행 → 이번만 적용**은 게임을 종료하면 풀립니다. 미리보기 중이거나 변경 사항을 적용하기 전에 게임의 **OK**만 누르면 변경이 취소됩니다.

## 문제가 있을 때

- **업데이트 후 이전 모드가 표시됩니다.** 한글판을 완전히 종료했다가 실행한 뒤 패치기에서 설치 버전과 마지막 실행 버전을 비교하세요.
- **일부 번역이 보이지 않습니다.** 번역 탭에서 표시 언어와 동기화 안내를 확인하세요. 새 콘텐츠나 특정 화면에서만 발생하면 메뉴 경로와 화면을 알려주세요.
- **서명이 다르다는 안내가 뜹니다.** 기존 앱과 데이터를 유지하고 [패치기 문제 해결 안내](https://github.com/kekwkekw/kopatcher#readme)를 먼저 확인하세요.

[이슈 등록](https://github.com/kekwkekw/lilyange-ko/issues/new) 시 기기와 Android 버전, 원본·패치기·모드 버전, 재현 순서를 적어 주세요. 캡처에서 계정명과 사용자 ID를 가리고 로그인 정보, 원본 응답, 전체 로그는 올리지 마세요.

## 개발과 라이선스

[개발 문서](docs/README.md) · [모드 빌드](source/LilyMod/README.md) · [번역 데이터 구조](docs/ARCHITECTURE_KO.md) · [CDN 갱신과 릴리스](docs/UPDATE_PIPELINE_KO.md)

프로젝트가 권리를 보유한 코드와 한국어 번역 기여분에는 [AGPL-3.0-only](LICENSE)를 적용합니다. 폰트에는 SIL OFL 1.1이 적용됩니다. 게임 원본의 권리는 각 권리자에게 있습니다. [적용 범위와 폰트 고지](docs/LICENSING_KO.md)를 확인하세요.
