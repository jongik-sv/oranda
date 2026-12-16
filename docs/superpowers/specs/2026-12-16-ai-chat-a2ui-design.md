# AI 대화에 A2UI 화면 그리기 (2026-12-16)

## 왜

AI 답이 글뿐이면 고르기·입력이 필요한 일에서 사용자가 문장으로 다시 적어야 한다. A2UI(Agent to UI, v1.0)는 AI 가 화면을 JSON 으로 설명하면 앱이 자기 부품으로 그리는 공개 규격이다. 코드를 실행하지 않고, 앱이 가진 부품만 그린다.

## 정한 것

| 항목 | 결정 |
| --- | --- |
| 규격 | v1.0 만. v0.9 는 받지 않는다(프롬프트가 v1.0 만 보여 준다) |
| 나르는 길 | 답 글 안의 `<a2ui-json>[ … ]</a2ui-json>` (공식 direct JSON). 드라이버를 고치지 않으므로 Claude Code·Codex·agy·opencode·API·기타 CLI 모두 된다 |
| 그리는 때 | 블록이 닫힐 때 한 번. 닫히기 전에는 「화면을 만드는 중」 한 줄 |
| 화면 상태 | 대화 하나에 `A2uiConversation` 하나. 뒤 차례의 `updateComponents`·`updateDataModel` 은 앞 줄의 화면을 그 자리에서 고친다. 같은 id 로 다시 만들면 앞 화면은 읽기 전용이 되고 새 화면을 그린다 |
| 누름 | Button 의 `event` → 이어 말하기. 대화에는 짧은 글, AI 에는 규격의 `action` JSON 을 함께 보낸다. 답하는 중에는 꺼진다 |
| 잘못된 JSON | 블록 전체를 적용하지 않고 까닭·원문·「AI 에게 고쳐 달라고 하기」(규격의 `error` JSON) 를 보인다 |
| 설정 | AI 탭 「AI 가 화면을 그리게 하기」(`ai.a2ui`, 기본 켬). 끄면 프롬프트에 넣지 않는다. 이미 온 블록은 그린다 |

## 안전

- 화면 머리에 늘 「AI 가 만든 화면」 을 적어 앱의 확인 카드와 구분한다.
- 화면의 단추는 이어 말하기와 링크 열기만 한다. 앱 명령·SQL 실행으로 바로 가는 길은 없다(AI 가 도구로 부르면 지금처럼 확인 카드를 거친다).
- 원격 그림·동영상·소리는 받지 않는다(주소만 링크로). `data:` 그림만 그린다.
- 비밀번호 칸(`obscured`)은 거절한다.
- `openUrl` 은 http/https 만, 사용자가 눌렀을 때만, 주소를 단추 도움말에 보인다.
- 한도: 블록 256 KB, 부품 500개, 깊이 50, 목록 200줄, 화면 하나에 그린 부품 2,000개. `regex` 는 256자·시간 제한.
- 가림: 값 되돌리기(`LiteralVault`)는 JSON 글이 아니라 풀어낸 값에, 읽기 전용 글에만 한다. 입력 칸은 자리표시를 그대로 둔다(되돌린 값이 다시 AI 로 나가지 않게).

## 부품

Text, Image, Icon, Row, Column, List, Card, Tabs, Modal, Divider, Button, TextField, CheckBox, ChoicePicker, Slider, DateTimeInput. Video·AudioPlayer 는 링크만.
함수: required, regex, length, numeric, email, formatString, formatNumber, formatCurrency, formatDate, pluralize, openUrl, and, or, not, `@index`.
입력 부품의 `value` 가 바인딩이 아니면 부품 id 로 묶고, 누를 때 데이터 모델 전체를 함께 보낸다(입력이 조용히 사라지지 않게).

## 글을 쓰는 곳

사람이 읽는 곳(복사·내보내기·보고서·문제 보고)은 블록을 글로 풀어 쓴다(`A2uiPlainText`). 프로바이더 쪽 대화 기록은 손대지 않는다.

## 코드 자리

- `src/Oranda.Core/Ai/A2ui/` — 글 나누기, 메시지 읽기·검사, 화면 상태, 값·함수, 글로 풀기, 프롬프트. Avalonia 없음.
- `src/Oranda.App/Features/Ai/Chat/A2ui/` — 그리기와 대화 연결.

## 만들며 정한 것

- Modal 은 새 창이 아니라 단추 아래에 펼친다(대화 창이 좁고, 떠 있는 창은 앱의 확인 창과 헷갈린다).
- 입력 부품은 그릴 때 보이는 값을 데이터 모델에 적는다. 만지지 않은 칸도 보이는 대로 나간다.
- 검사 글은 그 칸을 만진 뒤에 보이고, 단추는 처음부터 꺼진다(까닭은 도움말).
- 누름은 「엑셀로 저장해줘」 같은 앱 요청 판정을 거치지 않고, 위키가 켜져 있어도 일반 대화로 간다.
- 앞 대화를 잇지 못하는 차례(기타 CLI, 위키를 켠 사이)에는 누른 화면을 글로 풀어 함께 보낸다.
- 한 줄에 다 들어가지 않으면 먼저 줄이고, 그래도 안 되면 다음 줄로 넘긴다(대화 창 폭 300 까지 확인).

규격 원본: `a2ui-project/a2ui` 의 `specification/v1_0`, 시험 사례는 그 저장소의 `response_parser` 적합성 사례를 옮겼다.
