---
name: sql-ingest
description: 등록된 쿼리 파일을 읽어 SQL 위키의 concepts 와 tables 페이지에 넣는다(ingest).
allowed-tools: Read, Grep, Glob, Edit, Write
---

# 쿼리 넣기

인자로 받은 `queries/…md` 파일(여럿 가능)을 위키에 넣는다.

## 절차

1. 인자의 각 파일을 읽는다. 질문, 테이블, 바인드, 설명, SQL 을 파악한다. `schema/<테이블>.md` 가 있으면 컬럼 뜻의 근거로 읽는다.
2. 관련 `concepts/<용어>.md`·`tables/<테이블>.md` 페이지를 만들거나 고친다. 이미 있으면 내용을 덮지 말고 보탠다.
3. 페이지끼리 `[[링크]]` 를 잇고, 페이지에서 쿼리 파일로 링크한다 (쿼리 파일은 고치지 않는다).
4. `index.md` 에 새 페이지를 올리거나 설명을 고친다.
5. `log.md` 맨 아래에 `- YYYY-MM-DD ingest: <파일>` 한 줄을 붙인다(파일마다 한 줄).

## 지킬 것

- `queries/` 파일의 SQL·작성자·날짜는 고치지 않는다.
- `schema/` 는 Oranda 가 만든 레이아웃이다. 고치지 않는다. `index.md` 의 `schema/_tables` 줄도 남긴다.
- 셸을 쓰지 않는다. 접속 주소·사용자·바인드 값은 적지 않는다.
- 쿼리에 없는 사실은 지어내지 않는다.
