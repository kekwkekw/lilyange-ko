# LilyMod 릴리스 패키징

[릴리스 절차](UPDATE_PIPELINE_KO.md) · [모드 빌드](../source/LilyMod/README.md) · [라이선스](LICENSING_KO.md) · [패키징 도구](../tools/package_lilymod.py)

**0.7.6 이후의 신규 모드**에 적용한다. 번역 데이터만 갱신하거나 과거 서명 목록을 갱신할 때는 새 ZIP을 만들지 않는다. 이 도구는 로컬에서만 실행된다. 서명 키, 채널, Git 태그와 GitHub 릴리스는 변경하지 않는다.

## 1. 두 ZIP 만들기

Git, .NET 10 SDK, Python 3.11 이상과 KoPatcher 도구의 `cryptography`가 필요하다. 검토한 KoPatcher 저장소의 로컬 경로를 사용한다. 게임 참조와 로더 경로는 [빌드 안내](../source/LilyMod/README.md)에 따라 설정한다.

1. 프로젝트의 `Version`과 `LilyModCoreAndNani.cs`의 `ModVersion`을 같은 새 버전으로 올린다. 배포 대상을 **먼저 로컬에 커밋**한다. 게시 전인 로컬 커밋으로 시험할 수 있다.
2. 작업 트리가 깨끗한 상태에서 해당 커밋의 Release DLL을 빌드한다. 버전과 커밋 식별자가 DLL에 들어가므로 후보를 확정한 뒤 커밋을 바꾸거나 재빌드하지 않는다.
3. 저장소 루트에서 실행한다. 아래 두 경로는 실제 작업 환경에 맞춘다. 출력은 두 저장소 밖의 존재하지 않는 폴더로 지정한다.

```powershell
$kp = (Resolve-Path ../../kopatcher/repo).Path
$out = Join-Path (Resolve-Path ..).Path 'release-candidate'
# Windows에 여러 Git이 있다면 Git for Windows를 선택한다.
$env:LILY_GIT = 'C:/Program Files/Git/cmd/git.exe'
python -B tools/package_lilymod.py prepare --kopatcher $kp --out $out
if ($LASTEXITCODE) { throw '패키징 실패' }
```

| 결과 | 용도 |
|---|---|
| `LilyMod-Android-ko-v<버전>.zip` | 실기 시험, 서명 및 두 저장소에 게시할 동일한 설치용 파일 |
| `LilyMod-<버전>-source.zip` | 해당 커밋의 전체 추적 파일. 게임 저장소에 같은 태그로 게시 |
| `package.json` | 내부 대조용 버전, 커밋, MVID, ZIP 해시와 설치 파일별 해시. 검증한 기록을 따로 보존 |

## 2. 자동으로 포함되는 고지

설치 ZIP은 KoPatcher의 `lilyange-r18` 카탈로그에 있는 경로 3개를 유지한다. DLL과 TTF는 원래 바이트 그대로 넣는다. **통합 고지**는 기존 경로 `UserData/LilyMod/THIRD_PARTY_LICENSES/NotoSansKR-OFL.txt`를 사용한다. 별도 경로 추가로 패치기 최소 버전이 올라가지 않는다.

| 고지 | 소스 ZIP 안의 정본 |
|---|---|
| AGPL-3.0-only 전문과 적용 범위 | `LICENSE`, `docs/LICENSING_KO.md` |
| Noto Sans KR 저작권과 OFL 1.1 | `THIRD_PARTY_LICENSES/NotoSansKR-OFL.txt` |
| Resource Han Rounded KR 저작권과 OFL 1.1 | `source/LilyMod/fontpack/NOTICE.txt`, `source/LilyMod/fontpack/ResourceHanRounded-OFL.txt` |

통합 고지는 UTF-8이며 버전별 소스 ZIP과 커밋 링크를 포함한다. 고지 원문은 줄바꿈을 LF로 맞춰 구획별로 싣는다. 소스 ZIP의 모든 파일은 Git 커밋과 바이트 단위로 대조한다. DLL 안의 둥근 글꼴 고지와 CDN 폰트 해시도 확인한다. 폰트 또는 라이선스를 의도적으로 변경할 때는 출처와 원문을 검토한 뒤 도구의 `TEXT_HASHES`와 검사도 함께 갱신한다.

## 3. 시험 후 서명·게시

실기에서 확인한 설치 ZIP과 준비 당시의 소스 ZIP, `package.json`을 함께 두고 같은 커밋에서 실행한다.

```powershell
python -B tools/package_lilymod.py verify --kopatcher $kp --out $out
if ($LASTEXITCODE) { throw '후보 불일치로 서명 중단' }
$record = Get-Content -Raw (Join-Path $out 'package.json') | ConvertFrom-Json
$zip = Join-Path $out $record.name
```

- [KoPatcher 출시 절차](https://github.com/kekwkekw/kopatcher/blob/main/RELEASES_KO.md)에 따라 현재 목록을 별도 스테이징 폴더에 준비한다. `publish.py`의 입력에는 **`--from-zip $zip --strict-catalog-files --module-id $record.mvid`**를 사용한다. `--version`은 `$record.version`, `--edition`은 `lilyange-r18`이다. 원본 코드, Unity 버전, 채널과 변경 요약은 회차별 승인값을 사용한다.
- 서명한 목록과 설치 ZIP을 KoPatcher의 `tools/verify.py`로 대조한다. [릴리스 절차](UPDATE_PIPELINE_KO.md)에 따라 게시하고 양쪽에서 받은 설치 ZIP의 SHA-256이 `sha256`과 같은지 확인한다. 소스 ZIP의 SHA-256은 `sourceSha256`, 태그의 커밋은 `sourceBase`와 같아야 한다.
- 릴리스 노트에 소스 ZIP과 해당 태그의 `docs/LICENSING_KO.md` 링크, 통합 고지 경로를 기재한다. 설치 ZIP의 소스 링크로 실제 다운로드가 가능한지 확인한 뒤 안정 목록을 갱신한다. 기존 게시물은 덮어쓰지 않는다.
