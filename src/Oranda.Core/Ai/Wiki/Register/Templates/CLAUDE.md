# {{AREA}} SQL 위키

Oranda 가 만든 「{{AREA}}」 업무의 개인 SQL 위키다. DB 종류는 {{DB}}, 모듈은 {{MODULES}}. 만든 날 {{TODAY}}.

## 구조

- `queries/<모듈>/*.md` 원본. 등록한 쿼리이며 쿼리마다 파일 하나다.
- `concepts/<용어>.md` 업무 용어: 뜻, 계산식, 쓰는 테이블·컬럼, 관련 쿼리.
- `tables/<테이블>.md` 테이블 메모: 쓰는 컬럼, 조인 조건, 코드값 뜻, 쓰는 쿼리.
- `schema/<테이블>.md` Oranda 가 DB 사전에서 읽어 만든 레이아웃: 컬럼, 타입, 키, 인덱스. 없을 수 있다. 목록은 `schema/_tables.md`.
- `index.md` 목차. `log.md` 넣기·점검 기록.
- 사람이 `concepts/` 에 직접 쓴 md 도 위키 페이지로 읽는다.

## 원본 불변

- `queries/` 파일의 SQL·작성자·날짜는 고치지 않는다.
- `schema/` 는 고치지 않는다(다시 만들면 덮어쓴다).
- 위키 페이지(`concepts/`, `tables/`, `index.md`, `log.md`)만 만들거나 고친다.
- 셸 명령을 쓰지 않는다. 접속 주소·사용자·비밀번호·바인드 값은 어느 파일에도 적지 않는다.

## 출력 형식

- 질문에 답할 때는 `index.md` → `concepts/` → `tables/` → `schema/` → `queries/` 순으로 읽고 근거 파일을 함께 밝힌다.
- 최종 SQL 은 맨 끝에 ```` ```sql oranda ```` 코드 블록 하나로 적는다.
- 바인드 값이 필요하면 바로 뒤에 ```` ```binds oranda ```` 코드 블록 하나로 JSON 객체(이름 → 문자열 값)를 적는다.

## 업무 규칙

{{RULES}}
