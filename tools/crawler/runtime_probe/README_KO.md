# 표시 경로 검사

LilyMod의 UI 사전 조회와 표시 필드별 선택·거절을 PC에서 구분한다. 기존 세 인자 실행은 UI 조회 결과만 출력한다. 넷째 인자로 보고서를 지정하면 API 사전의 경로별 번역을 확인한다. 다섯째 인자로 수집기가 정리한 obs/texts.jsonl을 넘기면 해당 원문과 경로의 관측 여부 및 장비 ID가 붙는다.

프로젝트를 작업 폴더에 복사한 뒤 현재 CDN 저장소를 기준으로 실행한다. .NET 10 SDK를 사용한다.

~~~powershell
dotnet build Check.csproj "-p:ModSource=$cdn/source/LilyMod/src" -c Release --configfile NuGet.config
dotnet bin/Release/net10.0/Check.dll $cdn ui-in.json ui-matches.json slot-audit.json obs/texts.jsonl
~~~

- ui-matches.json은 API를 재생하기 전의 일반 UI 조회 결과다. 이 파일을 보고서에 따라 수정하거나 바로 배포하지 않는다.
- slot-audit.json의 checked는 전용 슬롯이 있거나 장비 팝업으로 확인할 수 있는 API 경로·원문 쌍이다. observed_pairs는 같은 경로·원문이 입력 자료에도 있는 경우다. unbound_pairs는 전용 슬롯을 모델링하지 않은 항목이다.
- rejected는 해당 슬롯의 ResolveDisplay가 거절한 쌍이다. different는 다른 문구로 표시를 허용한 쌍이다. 서로 다른 사전에서 동일 원문에 다른 문구를 지정했는지 확인한다.
- 장비 팝업은 FieldHooks.Gear의 GearName·GearBody 슬롯으로 검사한다. 교환소 등 중첩 경로는 사전의 해당 항목만 사용해 로컬 응답을 구성하고 PrepareDisplayJson을 거친다. value_guard는 숫자 또는 태그 비교에서 거절된 경우다. 다른 화면의 API 문구는 DisplayCatalog.Classify가 지정한 슬롯에 대입한다.
- 검사 결과에는 원문 대신 UTF-8 SHA-256을 기록한다. 게임의 실제 UI 배치, 여러 화면의 관측 순서, 장비 여부를 판별할 수 없는 일반 설명란, 응답에 없는 동적 문구는 실기 확인 대상으로 남는다.

회귀 검사는 원본 위치에서 python -B test_probe.py를 실행한다. 시험 데이터와 빌드 파일은 임시 폴더에만 저장한다.
