# 명령 설명표 (`site/command-help/`)

앱 안 AI 대화와 공개 도움말의 「메뉴 명령 전체 목록」이 읽는 표입니다. 앱 빌드 때 `Oranda.Core` 에 포함 리소스(`command-help/<영역>.json`)로 들어가므로 따로 복사하지 않습니다.

## 파일 나누기

- 영역마다 파일 하나입니다. 영역은 명령 id 의 **둘째 마디**입니다. `oranda.view.themeDark` → `view.json`, `oranda.edit.copy` → `edit.json`.
- 다른 영역의 id 를 넣으면 읽을 때 예외가 납니다.
- 새 영역은 새 파일로 만듭니다.

## 모양

최상위는 객체의 배열입니다. 항목 하나가 명령 하나입니다.

```json
[
  {
    "id": "oranda.view.themeDark",
    "page": "settings/options",
    "section": "테마와 글자 크기 바꾸기",
    "what": "화면 색을 어두운 테마로 바꾸고 설정에 저장합니다.",
    "when": "언제나",
    "words": ["다크 모드", "어둡게", "야간 모드"]
  }
]
```

| 칸 | 뜻 | 쓰는 법 |
|---|---|---|
| `id` | 명령 id | `scope.json` 의 id 와 같아야 합니다. 파일 안·파일 사이에서 겹치면 안 됩니다. |
| `page` | 도움말 쪽 | `scope.json` 에서 이 명령에 배정된 `page` 와 같습니다(`settings/options`). |
| `section` | 그 쪽의 h2 또는 h3 제목 | 제목 글을 그대로 씁니다. 그 절의 글에 명령 이름(한국어 제목)이 나와야 합니다. 이름 비교는 공백·`…`·굵게 표시를 뺍니다. |
| `what` | 무엇이 일어나는지 한 문장 | 명령 이름을 되풀이하지 않습니다. 처리기 코드를 읽고 쓰며 코드에서 확인한 것만 씁니다. |
| `when` | 쓸 수 있는 때 | 메뉴에서 고르거나 AI 에게 시킬 때의 조건을 `Enablement` 식과 메뉴의 탭 조건(`MenuVisibility.TabScopes`)으로 풀어 씁니다. `When` 의 `editorFocus` 같은 포커스 키는 단축키가 듣는 자리만 정하므로 「편집기에 포커스가 있을 때」로 쓰지 않고, 그 키의 탭 조건(`editorFocus` = SQL·PL/SQL·MyBatis 편집기 탭이 앞에 있을 때)으로 씁니다. 포커스 키는 마지막으로 포커스가 있던 화면을 가리키므로 대화 창에서 시킬 때의 조건이 아닙니다. 메뉴와 AI 는 앞에 있는 문서에만 명령을 쓰므로(`AssistantVisibleDocument` 의 표) 문서에 쓰는 명령은 「…탭이 열려 있을 때」·「…탭이 활성일 때」가 아니라 「…탭이 앞에 있을 때」로 씁니다. 열려 있어도, 편집기의 활성 탭이어도 다른 문서 뒤에 있으면 회색입니다. `Enablement` 자체가 포커스 키를 쓰면(예: undo 의 `plsqlEditorFocus`) 메뉴와 AI 는 그 키를 「그 편집기 탭이 앞에 있다」로 읽으므로 그렇게 씁니다. 늘 되면 「언제나」. |
| `words` | 사용자가 말할 법한 다른 말 2~5개 | 검색에 쓰입니다. 「열기」「저장」처럼 다른 명령과 헷갈리는 낱말은 단독으로 쓰지 않습니다. 비워 둬도 읽히지만 적을수록 AI 가 잘 찾습니다. |

`what`·`when`·`page`·`section` 은 비어 있으면 안 됩니다. 글은 한국어로 씁니다(영어 표는 따로 두지 않습니다).

## 어느 시험이 잡는가

- `tests/Oranda.Core.Tests/Ai/Manual/CommandHelpTableTests.cs`: 파일 모양. 비었거나 영역이 다르거나 id 가 겹친 줄이 있으면 실패하고, 견본 줄이 가리키는 쪽·절이 실제로 있는지 봅니다.
- `tests/Oranda.App.Tests/Manual/CommandHelpCoverageTests.cs`(명령 설명 채우기 작업에서 추가): `scope.json` 에 `page` 가 있는 명령마다 이 표에 한 줄이 있는지, `page` 가 같은지, `section` 이 그 쪽에 있고 절 글에 명령 이름이 나오는지, 표에만 있는 id 가 없는지 봅니다. **줄이 빠지면 여기서 실패합니다.**
- `tests/Oranda.App.Tests/Manual/CommandHelpFrontRuleTests.cs`: 앞에 있는 문서에만 쓰는 명령의 `when` 이 「…탭이 열려 있을 때」나 「…탭(문서)이 활성일 때」라고 하면 실패합니다.
- 절 제목(h2)을 바꾸면 `python3 tools/manual-index/gen.py` 로 색인을 다시 만들고, 이 표의 `section` 도 함께 고칩니다.
