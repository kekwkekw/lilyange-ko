# LilyMod 저장 및 갱신 회귀 시험

.NET 10 SDK와 Python에서 실행한다. `--images`에는 실제 PNG가 모두 있는 로컬 CDN 루트를 지정한다. 생략 시 전체 이미지 묶음의 갱신과 재시작 2건을 제외한다.

```powershell
python -B -X utf8 tools/runtime_storage_tests/run.py --dotnet dotnet --images D:/path/to/cdn D:/path/to/results.json
```

비교할 소스 폴더는 `--baseline D:/path/to/src`로 선택할 수 있다. 결과 JSON에는 각 판정명과 성공 여부가 남는다. 실패한 판정이 있으면 종료 코드는 1이다.

- 임시 폴더에서 실제 시드 생성기를 실행하고 저장소·사전·표시 검증 코드와 이미지 로더·메인 루프 해당 부분을 묶어 빌드한다. NuGet 외부 소스를 끄고 HTTP는 메모리 처리기로 교체한다.
- 번역 데이터는 현재 저장소의 오프라인 시드와 표시 JSON을 사용한다. 각 고장 사례는 최소 합성 카탈로그와 임시 파일에만 주입한다. 표시 철회 시험은 임시 사본의 활성화 플래그만 바꾼다.
- 가상 시각으로 재시도 횟수와 주기를 검사한다. 앱 재시작은 같은 프로세스에서 활성 경로와 모의 표시 상태를 비운 뒤 실제 복구 함수를 호출한다.
- 실제 Unity 렌더링, Android 파일 시스템 및 장치 전원 차단, 실네트워크, APK 설치는 이 시험의 범위 밖이다.
