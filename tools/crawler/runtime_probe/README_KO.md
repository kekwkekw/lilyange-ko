# 표시 경로 검사

일곱째 인자로 `unbound.jsonl`을 지정하면 전용 표시 규칙 밖에 있는 API 사전의 경로·원문 쌍도 검사한다. 일반 UI 단독 조회 및 부분 번역 검사를 먼저 끝낸다. 이후 합성한 필드별 응답을 모드의 관측 함수에 통과시키고, 기본 선택과 화면 문맥을 적용한 결과를 나눠 기록한다. 와일드카드는 확인된 퀘스트 상세 경로로만 모의한다. `observed`는 같은 원문·경로를 과거 API에서 보았다는 뜻이다. 화면에 표시됐다는 의미는 없다.

같은 폴더의 `slot-audit.json`과 `unbound.jsonl`을 한 번에 생성한다. `review_intake.py`가 건수·상태·중복을 검사하고 `Text/02_review/route_replay.csv`에 검토할 쌍만 모은다. 원문과 번역문은 내보내지 않는다.

- `match`는 승인 번역과 일치한다. `owner_required`는 해당 화면의 상위 객체가 인식될 때 일치한다.
- `different`는 다른 번역이 선택된 경우다. 축약 의도와 실제 화면 문맥을 먼저 확인한다.
- `partial`, `missing`은 잔존 원문이나 미해결 후보, `unsupported`는 모의 범위 밖, `fallback_only`는 API 대조가 일치하지 않아도 표시 단계에서 일치한 경우다. 어느 경우에도 자동 번역 대기열에 넣지 않는다.

여섯째 인자에 출력 JSONL 경로를 지정하면 일반 UI에서 일본어가 남은 문자열을 관측된 API 경로별로 재생한다. 단일 값과 배열 표본 하나로 구성한 응답이며 Unity 화면·주변 필드의 영향을 확인할 수 없다. 원문 해시, 경로, endpoint와 판정만 남긴다. resolved_api는 해당 경로에서만 해소된 결과다.

LilyMod의 UI 사전 조회와 표시 필드별 선택·거절을 PC에서 구분한다. 기존 세 인자 실행은 UI 조회 결과만 출력한다. 넷째 인자로 보고서를 지정하면 API 사전의 경로별 번역을 확인한다. 다섯째 인자로 수집기가 정리한 obs/texts.jsonl을 넘기면 해당 원문과 경로의 관측 여부 및 장비 ID가 붙는다.

프로젝트를 작업 폴더에 복사한 뒤 현재 CDN 저장소를 기준으로 실행한다. .NET 10 SDK를 사용한다.

~~~powershell
dotnet build Check.csproj "-p:ModSource=$cdn/source/LilyMod/src" -c Release --configfile NuGet.config
dotnet bin/Release/net10.0/Check.dll $cdn ui-in.json ui-matches.json slot-audit.json obs/texts.jsonl partial.jsonl unbound.jsonl
~~~

- ui-matches.json은 API를 재생하기 전의 일반 UI 조회 결과다. 이 파일을 보고서에 따라 수정하거나 바로 배포하지 않는다.
- slot-audit.json의 checked는 전용 슬롯이 있거나 장비 팝업으로 확인할 수 있는 API 경로·원문 쌍이다. observed_pairs는 같은 경로·원문이 입력 자료에도 있는 경우다. unbound_pairs는 전용 슬롯을 모델링하지 않은 항목이다.
- rejected는 해당 슬롯의 ResolveDisplay가 거절한 쌍이다. different는 다른 문구로 표시를 허용한 쌍이다. 서로 다른 사전에서 동일 원문에 다른 문구를 지정했는지 확인한다.
- 장비 팝업은 FieldHooks.Gear의 GearName·GearBody 슬롯으로 검사한다. 교환소 등 중첩 경로는 사전의 해당 항목만 사용해 로컬 응답을 구성하고 PrepareDisplayJson을 거친다. value_guard는 숫자 또는 태그 비교에서 거절된 경우다. 다른 화면의 API 문구는 DisplayCatalog.Classify가 지정한 슬롯에 대입한다.
- 검사 결과에는 원문 대신 UTF-8 SHA-256을 기록한다. 게임의 실제 UI 배치, 여러 화면의 관측 순서, 장비 여부를 판별할 수 없는 일반 설명란, 응답에 없는 동적 문구는 실기 확인 대상으로 남는다.

- UI 조회가 성공해도 결과가 비었거나 원문과 같거나 일본어가 남으면 ui-matches.json에서 제외한다. 줄바꿈과 태그를 경계로 일부만 치환한 경우도 포함한다. 6개 인수를 사용한 검사에서는 이 결과를 버리기 전에 해당 API 경로를 따로 대조해 partial.jsonl에 기록한다. 예전 캐시를 읽는 Python 수집기도 같은 기준을 적용한다. 한자가 의도적으로 남은 표기는 검토 대상으로 돌아갈 수 있다.

회귀 검사는 원본 위치에서 python -B test_probe.py를 실행한다. 시험 데이터와 빌드 파일은 임시 폴더에만 저장한다.
