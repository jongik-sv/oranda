-- 복사 사전 점검: 표·시퀀스의 객체 권한(같은 뷰에 있다). 부여받은 대상(GRANTEE)은 호출한 쪽이 거른다. 열 = GRANTEE, PRIVILEGE.
-- 바인드: OWN(소유자), TBL(표 또는 시퀀스 이름).
-- Oracle 판과 달라진 점: Tibero 의 all_tab_privs 에는 table_schema 가 없고 소유자 열이 owner 다(TM0b 실측 -8026).
-- 또 Tibero 의 all_tab_privs 는 롤에 준 권한을 돌려주지 않는다(Oracle 은 켜진 롤의 행도 준다). 롤로만 받은 계정이
-- 「원본 읽기 권한 없음」이 되므로 role_tab_privs 의 행을 롤 이름을 GRANTEE 로 더한다(2026-12-09 사용자 실측: 켜진 롤의 행 4건,
-- all_tab_privs 0건). 호출한 쪽이 GRANTEE 를 켜진 롤(session_roles)과 맞춘다.
-- role_tab_privs 의 열은 실측된 role·owner·table_name·privilege 만 쓴다(column_name 은 Tibero 에서 확인하지 못했다).
-- id: copy.table_privs
-- dbms: tibero
-- min-version: 6
-- requires: all_tab_privs, role_tab_privs
-- license: none
SELECT GRANTEE, PRIVILEGE FROM ALL_TAB_PRIVS WHERE OWNER = :OWN AND TABLE_NAME = :TBL
UNION ALL
SELECT ROLE, PRIVILEGE FROM ROLE_TAB_PRIVS WHERE OWNER = :OWN AND TABLE_NAME = :TBL
