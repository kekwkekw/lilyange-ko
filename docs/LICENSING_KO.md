# 라이선스 적용 범위

Copyright © 2026 kekwkekw

**SPDX-License-Identifier: AGPL-3.0-only**

이 저장소에서 프로젝트가 작성하고 이용을 허락할 권리를 보유한 부분은 [GNU Affero General Public License 제3판](../LICENSE)으로 배포합니다. 적용 버전은 제3판으로 한정합니다.

| 구분 | 적용 범위 |
|---|---|
| LilyMod와 개발 도구 | 자체 작성한 Android 모드 코드, 네이티브 브리지, 수집·빌드 도구, 테스트와 문서 |
| 번역과 데이터 | 권리를 보유한 한국어 번역문, 직접 작성한 매핑·규칙과 그 빌드 결과 중 해당 기여분 |
| 게임 원본 | 일본어 원문, 게임명·로고, 캐릭터, 일러스트와 교체 이미지에 포함된 게임 원본 부분의 권리는 각 권리자에게 있습니다. 이 라이선스로 해당 부분의 재사용 권한을 부여하지 않습니다. |
| 외부 구성 요소 | 폰트와 외부 라이브러리에는 각각의 라이선스가 적용됩니다. |

이 저장소에는 한국어 교체 PNG와 표시 경로가 포함됩니다. 원본 게임 APK, 게임 실행 파일, 음원, 게임 AssetBundle, 수집한 원본 API 응답은 배포하지 않습니다.

## 폰트

| 글꼴 | 사용 위치 | 저작권과 이용 조건 |
|---|---|---|
| Noto Sans KR Regular | [배포용 TTF](../fonts/NotoSansKR-Regular.ttf) 및 모드 내장 폰트 번들 | [Adobe 저작권 고지와 SIL OFL 1.1](../THIRD_PARTY_LICENSES/NotoSansKR-OFL.txt) |
| Resource Han Rounded KR Medium · Bold 0.990 | 모드 내장 폰트 번들 | [Cyano Hao 및 Adobe 고지](../source/LilyMod/fontpack/NOTICE.txt) · [SIL OFL 1.1](../source/LilyMod/fontpack/ResourceHanRounded-OFL.txt) |

폰트를 재배포할 때는 해당 저작권 고지와 라이선스 전문을 함께 유지하세요. 0.7.6 이후 신규 설치 ZIP은 기존 패치기와의 호환을 위해 `UserData/LilyMod/THIRD_PARTY_LICENSES/NotoSansKR-OFL.txt`에 LilyMod의 라이선스 전문과 두 폰트의 고지를 구분해 담습니다. 소스 ZIP에는 위의 개별 파일이 들어 있습니다. [패키징과 검사](PACKAGING_KO.md) 및 [폰트 로딩 설명](../source/LilyMod/README.md)을 참고하세요.

## 소스와 외부 의존성

[LilyMod 소스](../source/LilyMod/)와 [번역 빌드 도구](../tools/)는 이 저장소에서 관리합니다. 특정 배포본을 확인할 때는 [릴리스 목록](https://github.com/kekwkekw/lilyange-ko/releases)에서 해당 버전의 태그와 소스 파일을 확인하세요.

게임에서 생성한 IL2CPP 상호 운용 어셈블리와 LemonLoader 환경의 MelonLoader, Harmony 및 Il2CppInterop 등 빌드 참조는 별도로 준비합니다. 설치기 [KoPatcher](https://github.com/kekwkekw/kopatcher)는 별도 프로젝트이며 자체 저장소의 이용 조건을 따릅니다.
