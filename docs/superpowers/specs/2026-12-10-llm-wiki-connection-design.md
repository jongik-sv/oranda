# 시안: AI 대화에 llm-wiki 붙이기 (위키 연결)

- 날짜: 2026-12-10
- 상태: 시안 (사용자 검토 전)
- 고른 방식: 방법 3 — 명령 규격과 MCP 를 둘 다 받고, 어느 쪽이든 「검색」 하나를 정해 둔다

## 1. 왜

AI 대화에서 「지난달 반품 건수를 공장별로」 처럼 물으면 AI 가 llm-wiki 의 테이블 정의·업무 용어·쿼리 예시를 참고해 SQL 을 만들고, 그 SQL 이 편집기에 바로 들어가게 하고 싶다.

조건 하나가 설계를 정한다: **Oranda 를 다른 사람에게 가져가도, 그 사람이 자기 방식으로 만든 llm-wiki 가 붙어야 한다.** llm-wiki 는 만든 사람마다 폴더 구조·문서 형식·검색 방법이 다르다(Karpathy 식 `index.md`+규칙 문서, graphify 그래프, 자체 nl2sql 파이프라인 등). 그래서 Oranda 는 위키 안을 해석하지 않고, **위키가 가진 검색 도구를 부르기만 한다.** 위키마다 검색 도구가 있어야 한다(사용자 결정).

## 2. 목표 · 비목표 · 하면 안 되는 것

목표
- 위키 하나를 「위키 연결」 로 등록하면 AI 대화가 질문마다 그 위키를 검색해 SQL 을 만든다.
- 검색 도구는 두 가지 중 하나로 붙는다: Oranda 명령 규격을 따르는 명령, 또는 MCP 서버.
- 어떤 AI(Claude Code·Codex·API 프로필·기타 CLI)를 써도 최소한 「검색 결과를 보고 SQL 만들기」 는 된다.
- 만든 SQL 은 편집기에 자동으로 들어간다(실행은 하지 않는다).
- 위키 주인이 위키 폴더에 연결 설명 파일을 두면, 다른 사람은 「폴더 고르기」 한 번으로 붙인다.

비목표
- Oranda 가 위키를 만들거나 고치는 일(수집·정리·lint 는 위키 쪽 몫).
- Oranda 안의 임베딩·벡터 검색(검색은 위키 도구가 한다).
- 만든 SQL 을 자동 실행.

하면 안 되는 것(이러면 동작해도 실패)
- 위키 도구가 위키나 DB 를 바꾸게 두는 것: Oranda 는 읽기 도구만 AI 에게 넘긴다.
- 운영 접속·마스킹 규칙을 위키 경로로 우회하는 것(§7).
- 특정 위키 구조(내 위키의 `dbschema/`·`nl2sql/` 등)를 Oranda 코드가 아는 것: 내 위키도 다른 위키와 똑같이 연결 규격으로만 붙는다.

## 3. 지금 구조에서 출발점

- 일반 AI 대화: `AiTuningFlow.General.cs` 의 `PrepareGeneralAsync` 가 프롬프트(사용자 글 + 지시 + 활성 탭 SQL)를 만들고 `RunGeneralAsync` 가 돌린다. 답은 Markdown 글뿐이고 코드 블록은 복사만 된다.
- 편집기에 넣는 길은 이미 있다: `AiFeatureCard.Insert`(「편집기에 넣기」), `AiSuggestionBar` → `IEditorContext.ProposeEditAsync`(수락·버리기 띠).
- AI 도구: 앱 안 AI 는 `AgentTools` 의 튜닝 도구 12개만 쓴다. API 프로필은 `IAgentGate` 로 앱 안에서, Claude Code 는 실행마다 만드는 `--mcp-config`(`orandactl mcp`)로 받는다. Claude Code 는 `--tools ""` 로 내장 파일 도구를 끈다 — 그래서 위키 파일을 AI 가 직접 읽을 수 없고, Oranda 가 도구로 줘야 한다.
- 기타 CLI(`CustomCliDriver`)는 도구가 없고 받은 글로만 답한다.
- 사용자 지식 파일·검색 설정은 아직 없다.

## 4. 위키 연결

설정 「AI」 탭 아래 「위키」 묶음. 연결은 여러 개 둘 수 있고, 하나를 기본으로 고른다(대화 창에서 바꿀 수 있다).

```
위키 연결 ───────────────────────────────────────────────
 ● 업무 위키 (기본)        명령    검색 시험 ✓ 0.8초
 ○ 팀 공용 위키            MCP     검색 시험 ✓ 2.1초
 [폴더에서 추가…] [직접 추가…] [고치기] [지우기]

 업무 위키 ────────────────────────────────────────────
 이름        [업무 위키                     ]
 종류        (●) 명령   ( ) MCP 서버
 작업 폴더   [~/wiki/업무 ……………………] [찾기]
 검색 명령   [python3 tools/oranda_search.py   ]
 읽기 명령   [python3 tools/oranda_read.py     ]  (없어도 됨)
 검사 명령   [python3 tools/oranda_validate.py ]  (없어도 됨)
 시간 제한   [15] 초     검색 결과 최대 [12] 개
 외부 AI 로 보내기  [✓] 허용 (끄면 로컬 AI 프로필에서만 쓴다)
 [검색 시험: "고객별 주문 건수"]  → 결과 8개 · 0.8초
```

연결 한 건의 설정(`settings.ai.wikis[]`)
- `id`, `name`, `kind`(`command`|`mcp`), `workDir`
- 명령: `search`, `read`(선택), `validate`(선택) 각각 명령줄
- MCP: `command`, `args`, `env`(값은 OS 비밀 저장소 참조만), `searchTool`(검색으로 쓸 도구 이름), `searchArg`(질문을 넣을 인자 이름), `allowedTools`(AI 에게 넘길 읽기 도구 목록, 기본 비움)
- `timeoutSeconds`, `maxItems`, `allowCloudAi`

### 4.1 위키가 들고 다니는 연결 설명 파일

위키 주인이 위키 폴더에 `.oranda/wiki.json` 을 두면 「폴더에서 추가…」 가 읽어 위 칸을 채운다. 다른 사람은 위키 폴더만 고르면 된다. 경로는 위키 폴더 기준 상대 경로다. 비밀값은 넣지 않는다(이름만 적고 붙일 때 묻는다).

```json
{
  "schema": "oranda.wiki/1",
  "name": "업무 위키",
  "kind": "command",
  "search": ["python3", "tools/oranda_search.py"],
  "read": ["python3", "tools/oranda_read.py"],
  "validate": ["python3", "tools/oranda_validate.py"],
  "rules": "AGENTS.md",
  "dialect": "oracle"
}
```

MCP 위키 예

```json
{
  "schema": "oranda.wiki/1",
  "name": "팀 공용 위키",
  "kind": "mcp",
  "command": "python3",
  "args": ["tools/wiki-mcp/server.py"],
  "searchTool": "wiki_query",
  "searchArg": "question",
  "allowedTools": ["wiki_explain", "wiki_read_page"]
}
```

`rules` 는 위키의 규칙 문서(SQL 문법 규칙, 금지 사항 등). 있으면 프롬프트에 짧게 붙인다(§5, 상한 있음).

## 5. 명령 규격 `oranda.wiki/1`

위키 주인이 만드는 얇은 연결 스크립트가 지킬 약속. 표준 입력으로 JSON 한 개를 받고 표준 출력으로 JSON 한 개를 낸다. 0 이 아닌 종료 코드나 시간 초과는 실패로 본다(표준 오류는 오류 문구로만 보인다).

검색 `search`

```json
// 입력
{ "question": "고객별 지난달 주문 건수", "maxItems": 12, "dialect": "oracle",
  "context": { "schema": "SALES", "statement": "SELECT …" } }
// 출력
{ "items": [
  { "id": "tables/ORDERS", "kind": "table", "title": "ORDERS 주문",
    "text": "| 컬럼 | 형식 | 설명 |\n| ORDER_NO | … |", "score": 0.82 },
  { "id": "queries/q-104", "kind": "query", "title": "월별 주문 집계",
    "text": "SELECT … FROM ORDERS …", "score": 0.71 },
  { "id": "terms/반품", "kind": "term", "title": "반품",
    "text": "반품은 RTN_YN='Y' 이고 …", "score": 0.55 } ],
  "notes": "고객 테이블 후보가 둘이다: CUSTOMERS, CUST_MST" }
```

- `kind` 는 `table`·`column`·`query`·`term`·`code`·`doc` 중 하나(모르면 `doc`). Oranda 는 이 순서로 프롬프트에 정리해 넣는다.
- `text` 는 위키가 고른 조각 그대로. Oranda 는 항목마다·전체 글자 상한으로 자른다.
- `context.statement` 는 마스킹 규칙을 거친 활성 탭 SQL(§7). 위키가 안 쓰면 무시한다.

읽기 `read`(선택): `{ "id": "tables/ORDERS" }` → `{ "id": …, "title": …, "text": … }`. 도구를 부를 수 있는 AI 가 검색 결과를 더 깊이 볼 때 쓴다.

검사 `validate`(선택): `{ "sql": "…", "dialect": "oracle" }` → `{ "ok": false, "errors": ["ORDERS.CUST_ID 컬럼 없음"] }`. 위키가 아는 테이블·컬럼으로 SQL 을 검사한다(예: 내 위키의 sqlglot 검사기).

## 6. 흐름

```
질문 입력 ─▶ ① 위키 검색(Oranda 가 먼저 부른다, 시간 제한)
             │   결과: 상위 N 조각 + notes
             ▼
          ② 프롬프트 조립: 사용자 질문 + <wiki> 조각 + 위키 규칙 요약 + 현재 접속 방언·스키마
             │   + 지시: "SQL 은 ```sql oranda 블록 하나로"
             ▼
          ③ AI 실행
             │  도구 가능한 AI: 위키 읽기 도구(wiki_read, allowedTools) + 기존 describe_object 등
             │  도구 없는 AI(기타 CLI): ②의 글만 보고 답
             ▼
          ④ 답에서 SQL 뽑기 ─▶ ⑤ 검사(Oranda 구문 검사 + 위키 validate 있으면)
             │                     실패면 오류를 붙여 AI 에게 한 번 다시 묻기(설정으로 끔)
             ▼
          ⑥ 편집기에 넣기(자동) + 대화에 「위키 근거」 카드(쓴 조각 제목·id)
```

① 을 Oranda 가 먼저 부르는 이유: 도구를 못 부르는 AI 에서도 되고, AI 가 위키를 찾느라 도구 호출 예산(지금 12회)을 쓰지 않는다. 도구 가능한 AI 는 ③ 에서 더 볼 수 있다.

③ 의 위키 도구는 `wiki_search`(같은 검색을 다른 말로 다시), `wiki_read`(명령 규격의 read, 또는 MCP `allowedTools`)다. 기존 `AgentTools` 옆에 둔다. 앱 안 AI 실행에만 내준다: 밖에서 붙는 에이전트(E-20, `AgentGate.External`)에는 보이지 않는다 — 밖의 에이전트는 이미 파일을 읽고 위키의 자기 도구를 직접 쓸 수 있고, Oranda 가 그 모델이 로컬인지 알 수 없어 `allowCloudAi` 를 지킬 수 없기 때문이다(내 판단). Claude Code 는 실행마다 만드는 MCP 설정에 위키 MCP 를 함께 넣지 않고, `orandactl mcp` 가 위키 도구를 대신 내준다 — 그래야 허용 목록·시간 제한·로그가 한 곳(`AgentGate`)을 지난다.

④ 답에서 SQL 뽑기: 지시대로 ```` ```sql oranda ```` 블록만 찾는다. 그냥 ```` ```sql ```` 블록은 넣지 않는다(SQL 을 인용한 설명·검토 답이 편집기에 들어가지 않게, 내 판단). 없으면 글 답만 보인다.

⑥ 편집기에 넣기 기본 동작(내 판단, 바꿀 수 있음)
- 활성 SQL 탭이 비었으면 거기에, 아니면 커서 자리에 빈 줄을 두고 넣는다.
- 넣은 범위를 잠깐 강조하고 한 번의 실행 취소로 되돌릴 수 있다.
- 설정 「위키 SQL 넣기」: 커서 자리(기본) / 새 SQL 탭 / 넣지 않고 카드만(「편집기에 넣기」 단추).
- 실행은 하지 않는다. 운영 접속이면 강조 띠에 「운영 접속 — 실행 전 확인」 을 보인다.

## 7. 안전 · 운영 · 마스킹

- 위키 명령과 MCP 서버는 사용자 권한으로 내 PC 에서 돈다. 처음 붙일 때 「이 위키는 다음 명령을 실행합니다」 를 보이고 확인을 받는다(연결 설명 파일로 추가할 때 특히).
- AI 에게 넘기는 위키 도구는 검색·읽기뿐이다. MCP 의 다른 도구는 `allowedTools` 에 사용자가 넣은 것만 넘긴다.
- 위키로 보내는 `context.statement` 와 AI 로 보내는 프롬프트는 지금 규칙을 그대로 따른다: 마스킹 접속이면 리터럴 마스킹, 접근 수준 상한(D-068), 민감 컬럼(D-069).
- 위키 조각은 DB 데이터가 아니지만 사내 문서일 수 있다. `allowCloudAi` 를 끄면 그 위키는 로컬 AI 에서만 쓴다(D-045 의 로컬 AI 구분 재사용). 지금 AI 가 로컬이 아니면 위키 없이 답하고, 대화에 「이 위키는 로컬 AI 에서만 씁니다 — 위키 없이 답했습니다」 를 보인다(막지 않는다, 내 판단). 로컬 모델을 감싼 기타 CLI 도 「로컬」 로 표시할 수 있게 기타 CLI 설정에 확인란을 더한다(내 판단).
- 기타 CLI 는 지금처럼 마스킹·운영 접속에서 막힌다. 위키 경로라고 풀지 않는다.
- 검색 질문·결과 크기·걸린 시간은 AI 실행 기록에 남긴다(조각 본문은 남기지 않는다).

## 8. 내 위키를 붙이는 예(검증용 첫 연결)

내 llm-wiki 는 이미 검색 엔진이 있으므로 연결 스크립트만 쓴다(위키 쪽 작업, Oranda 코드 아님).
- `search`: `nl2sql/cli/retrieve.py --json` 결과(후보 테이블·컬럼·조인·코드값)를 `items` 로 옮긴다.
- `validate`: `nl2sql/cli/validate.py` 결과를 `{ok, errors}` 로 옮긴다.
- 또는 MCP 로: 위키의 graphify MCP 서버를 붙이고 `searchTool` 을 그 서버의 질의 도구로 고른다.

다른 사람 위키의 최소 예(Karpathy 식 md 위키): `index.md` 와 페이지에서 질문 낱말을 찾는 30줄짜리 검색 스크립트 하나면 규격을 만족한다. 이 예제 스크립트를 사용자 설명서에 싣는다.

## 9. 다른 방법과 고른 이유

| 방법 | 장점 | 단점 |
|---|---|---|
| 1. MCP 만 | 표준, 이미 MCP 가 있는 위키는 그대로 붙음 | 도구 모양이 제각각이라 AI 가 알아서 골라야 함, 도구 없는 AI(기타 CLI) 불가, 쓰기 도구 섞임 |
| 2. Oranda 명령 규격만 | 예측 가능, Oranda 가 먼저 검색해 모든 AI 에서 됨 | 위키마다 연결 스크립트 필요, MCP 만 있는 위키는 바로 못 붙음 |
| **3. 둘 다 + 검색 하나 지정 (고름)** | 어떤 위키든 붙고, 어떤 AI 든 최소한 검색은 됨, Oranda 쪽 흐름은 하나 | 연결 설정·코드가 가장 큼 |

고른 이유: 다른 사람 위키가 MCP 일지 스크립트일지 미리 알 수 없다. 3 은 그 차이를 연결 설정에서만 흡수하고, 검색 → SQL → 편집기 흐름은 하나로 둔다.

## 10. 단계

1. 명령 규격 + 설정 + ①②④⑥ (Oranda 가 먼저 검색, 편집기에 넣기). 내 위키 연결 스크립트로 확인.
2. MCP 위키 연결(검색 도구 지정) + 도구 가능한 AI 에 `wiki_read`·허용 도구 넘기기.
3. 검사(⑤)와 한 번 다시 묻기, 「위키 근거」 카드, `.oranda/wiki.json` 폴더에서 추가.
4. 사용자 설명서(위키 연결, 규격, 최소 예제 스크립트), 결정 기록(D-0xx).

시험
- 규격: 가짜 위키 명령(고정 JSON 출력)으로 검색·시간 초과·잘못된 JSON·0 아닌 종료.
- MCP: 테스트용 MCP 서버로 도구 목록·검색 도구 지정·허용 밖 도구 차단.
- 흐름: 가짜 AI 드라이버로 프롬프트에 위키 조각이 들어가는지, SQL 블록이 편집기에 들어가는지, 운영·마스킹에서 규칙이 그대로인지.

## 11. 남은 결정 (사용자)

- 「자동 입력」 기본 자리: 커서 자리(시안) / 새 탭 / 카드만.
- AI 대화에서 위키를 쓰는 때: 위키 연결이 있으면 모든 질문(시안) / 대화 창의 「위키」 켜기 단추를 누른 때만.
- 검사 실패 때 AI 에게 다시 묻는 횟수: 1회(시안) / 0회.

## 12. 짓는 사람에게 남기는 것

- 프롬프트 안 위키 조각 배치·글자 상한 값, `kind` 별 정리 방식.
- MCP 클라이언트 구현(기존 `orandactl mcp` 서버 쪽 코드 재사용 범위).
- 설정 화면 세부 배치, 검색 시험 결과 보이기.
