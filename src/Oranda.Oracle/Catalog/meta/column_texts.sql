-- 소유자 하나의 테이블·뷰 컬럼 이름과 주석(스키마 브라우저 필터의 「컬럼명」·「컬럼 comment」 범위가 한 번 읽어 둔다). 바인드: owner
-- 숨은 열은 *_tab_columns 에 없다. 주석이 없는 열도 이름으로 찾도록 넣는다.
-- id: meta.column_texts
-- min-version: 11
-- requires: dba_tab_columns, all_tab_columns, dba_col_comments, all_col_comments
-- license: none
SELECT c.table_name, c.column_name, cm.comments
  FROM @PFX@_tab_columns c
  LEFT JOIN @PFX@_col_comments cm
    ON cm.owner = c.owner AND cm.table_name = c.table_name AND cm.column_name = c.column_name
 WHERE c.owner = :owner
   AND c.table_name NOT LIKE 'BIN$%'
