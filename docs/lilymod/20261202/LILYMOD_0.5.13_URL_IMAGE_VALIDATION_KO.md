# LilyMod 0.5.13 URL 이미지 실기 검증 — 2026-12-02

## 결론

최종 이미지 8개는 A90 캐시에 모두 정상 반영되어 있었지만, 0.5.11의 런타임은 서버 이미지가 실제로 사용하는 `TextureAssetsManager.LoadTexture(GameObject, string, Action, string)` 경로를 후킹하지 않았다. 또한 게임 요청 URL에는 `?2606161000` 같은 리비전 쿼리가 붙지만 이미지 카탈로그는 쿼리 없는 정규 URL을 키로 사용했다. 이 두 조건 때문에 URL 이미지가 파일 검증을 통과하고도 화면에 적용되지 않았다.

0.5.13에서 해당 오버로드를 후킹하고, 리비전 포함 키를 먼저 찾은 뒤 없을 때만 쿼리 없는 정규 URL 키로 폴백하도록 수정했다. A90에서 가챠 4315·4316과 홈의 서버 배너가 한국어 이미지로 표시되는 것을 확인했다.

## 변경과 검사

- 변경 파일: `source/LilyMod/src/ImagePatch.cs`, `source/LilyMod/src/LilyModCoreAndNani.cs`
- 버전: 0.5.13
- 빌드: .NET SDK 10.0.404, 경고 0 / 오류 0
- 직접 UI 제목·동적 문장 회귀시험: 26/26 통과
- A90 설치 DLL과 최종 소스 빌드가 바이트 단위로 일치
- DLL SHA-256: `d604bb592235a1406e9e7614cc77629e2d59692c612ad525ac7d9517ee024a8e`
- 앱 데이터·번역 캐시 초기화 없음, CDN 이미지 수동 전송 없음

## 최종 8개 실기 판정

| 대상 | 실제 표시 | 판정 |
|---|---|---|
| `mgacha/4315/gacha_img` | 가챠 4315 주 배너에서 한국어 표시 | PASS |
| `mgacha/4315/gacha_img_1` | 같은 화면의 보조 레이어에서 한국어 표시 | PASS |
| `mgacha/4316/gacha_img` | 가챠 4316 주 배너에서 한국어 표시 | PASS |
| `mgacha/4316/gacha_img_1` | 같은 화면의 보조 레이어에서 한국어 표시 | PASS |
| `Story_ririan_button_ver1` | 스토리 루트 버튼의 실제 Sprite가 `LilyMod:Story_ririan_button_ver1`임을 화면·UI 검사로 확인 | PASS |
| `Story_ririan_button_ver2` | 현재 계정 상태에서 변형이 활성화되지 않음 | NOT_CHECKED |
| `help/story_1.png` | `/character_story_index`의 최초 도움말 이미지로 보이나 현재 상태에서 도움말 팝업이 다시 나타나지 않음 | NOT_CHECKED |
| `landing/popup_bnr_26120103` | `/home_index`의 로그인 팝업 항목이며 현재 세션에서 재표시되지 않음 | NOT_CHECKED |

실제 표시가 확인된 5개는 2400×1080 화면에서 잘림·비율 왜곡·레이어 위치 이탈이 없었다. 나머지 3개도 카탈로그와 A90 캐시의 키·파일·SHA-256 일치는 앞선 356개 연결/352개 PNG 검증에서 확인됐다. 단, 그 정적 무결성을 실제 표시 PASS로 확대하지 않았다. 도움말·로그인 팝업을 다시 띄우기 위한 앱 데이터나 열람 상태 초기화는 검증 위험에 비해 필요성이 낮아 수행하지 않았다.

로컬 화면 근거는 `D:\A90_ROOT\a90_lilymod_validation_20261202`의 `129_0513_gacha_4315.png`, `130_0513_gacha_4316.png`, `132_0513_story_buttons_ready.png`, `story_root_ui_inspection.json`에 보존한다.

## 별도 잔존 항목

가챠 화면의 교환 버튼·가챠 포인트 안내와 Android 뒤로 가기의 게임 종료 확인창에 일본어가 남아 있었다. 이는 이번 최종 8개 PNG 안의 문자가 아니라 별도 공용 UI 이미지·텍스트 경로다. 최종 8개의 적용 실패로 판정하지 않았고, 이번 수정 범위를 추가 번역 작업으로 넓히지 않았다.

이번 검증에서 뽑기·구매·스토리 개방을 누르지 않았으며 재화 소모는 0이다. 홈 진입 후 OpenVPN을 종료해 VPN 네트워크가 0개임을 확인했고, 게임은 홈 화면에서 유지됐다.
