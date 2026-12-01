# LilyMod 0.5.11 A90 검증 — 2026-12-02

## 결과

LilyMod 0.5.10에서 검증한 직접 UI 제목 번역과 기존 broad API 캡처·이미지 교체 기능을 공개 소스에 통합했다. 이어서 최종 이미지 배포 직후 raw GitHub CDN의 공유 캐시 때문에 A90이 직전 manifest를 받을 수 있는 문제를 확인해 0.5.11에서 보완했다.

0.5.11은 manifest 요청에 실행별 nonce를, manifest가 가리키는 코어 파일·이미지 카탈로그·PNG 요청에는 기대 SHA-256을 쿼리로 붙인다. 응답 파일의 SHA-256 검증은 그대로 유지한다. 따라서 캐시된 이전 URL과 새 배포 URL을 분리하면서 변조되거나 불완전한 파일은 채택하지 않는다.

## 소스와 빌드

- 변경 파일: `AuthCapture.cs`, `FontAndUiPatch.cs`, `ImagePatch.cs`, `LilyModCoreAndNani.cs`, `LilytransCache.cs`
- 버전: 0.5.11
- 빌드: .NET SDK 10.0.404, 경고 0 / 오류 0
- 직접 UI 제목·동적 문장 런타임 시험: 26/26 통과
- A90 설치 DLL SHA-256: `aba8ebfbd86173faa5583ab39e522f2d533e86811e1bc9ea1c5808b89828dcc8`
- 설정 파일과 기존 캐시는 설치 전에 변경하지 않았고, 앱 캐시를 초기화하지 않았다.

## A90 자동 갱신

기기에 이미지·번역 CDN 파일을 수동 전송하지 않고 게임 재실행만으로 다음 상태에 도달했다.

| 항목 | 게시 기준 | A90 | 결과 |
|---|---:|---:|---|
| manifest SHA-256 | `1903fb0558acbed911706b2d9dbf5a7803ec2a0e498420f95a0a633c6eecbcc0` | 동일 | PASS |
| 이미지 카탈로그 SHA-256 | `2dc89f2ba3a3738ce00583e044f3d42d5d3924401d8b20df2dd1750d74a22c34` | 동일 | PASS |
| 이미지 연결 | 356 | 356 | PASS |
| 고유 PNG | 352 | 352 | PASS |
| 누락·해시 불일치 | 0 | 0 | PASS |

로그에서 `LilyMod: v0.5.11`과 `[LILY-IMG] Ready: 356 verified replacement images.`를 확인했다. 두 번째 재실행의 `downloaded=0, tracked=8`은 첫 0.5.11 실행에서 신규 8개를 이미 받은 뒤 최신 파일을 재사용한 결과다.

## 실기 범위와 기기 복원

최종 8개가 포함된 캐시의 자동 갱신과 파일 무결성은 확인했다. 다만 DMM 인증 이후 게임이 음량 안내 위의 `Now Loading` 상태에서 진행되지 않아, 최종 8개의 실제 화면 표시 품질은 이번 추가 검증에서 확인하지 않았다. 반복 로그인이나 재화 소모 동선은 진행하지 않았다.

이번 추가 작업에서 재화 소모는 없었다. 게임을 종료하고 OpenVPN 연결을 해제했으며, VPN 네트워크가 사라진 것을 확인한 뒤 A90을 Android 홈 화면으로 복원했다.

상세 기기 증거는 로컬 검증 폴더 `D:\A90_ROOT\a90_lilymod_validation_20261202`에 보존한다.
