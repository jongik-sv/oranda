using Oranda.Core.Ai.Wiki;
using Oranda.Core.Execution;
using Oranda.Language.Ai.Wiki;

namespace Oranda.Language.Tests.Ai;

public sealed class WikiPromptAnswerTests
{
    [Fact]
    public void Skill_prompt_starts_with_the_skill_call_on_one_line()
    {
        var prompt = WikiPrompt.Build(new WikiPromptInput(WikiMode.Skill, "/wiki-sql", "지난달 반품\n건수", "Oracle", "SCOTT", null));

        Assert.StartsWith("/wiki-sql 지난달 반품 건수\n", prompt, StringComparison.Ordinal);
        Assert.Contains("DB: Oracle · 접속 스키마: SCOTT", prompt, StringComparison.Ordinal);
        Assert.Contains("지금 편집기 SQL: 없음", prompt, StringComparison.Ordinal);
        Assert.Contains("```sql oranda", prompt, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(WikiMode.Skill, false)]
    [InlineData(WikiMode.Index, false)]
    [InlineData(WikiMode.Skill, true)]
    public void Attached_images_add_a_short_section_in_every_prompt_shape(WikiMode mode, bool followUp)
    {
        var input = new WikiPromptInput(mode, "wiki-sql", "이 화면의 값", "Oracle", null, null, ImageCount: 2);
        var prompt = followUp ? WikiPrompt.BuildFollowUp(input) : WikiPrompt.Build(input);

        Assert.Contains(WikiPrompt.ImagesHeading + "\n- 사용자가 이미지 2장을 이 메시지에 함께 붙였다", prompt, StringComparison.Ordinal);
        if (mode == WikiMode.Skill && !followUp)
        {
            Assert.StartsWith("/wiki-sql 이 화면의 값\n", prompt, StringComparison.Ordinal); // 스킬 호출은 그대로 첫 줄
        }

        var none = followUp ? WikiPrompt.BuildFollowUp(input with { ImageCount = 0 }) : WikiPrompt.Build(input with { ImageCount = 0 });
        Assert.DoesNotContain(WikiPrompt.ImagesHeading, none, StringComparison.Ordinal);
    }

    [Fact]
    public void Skill_prompt_needs_a_skill_name()
    {
        Assert.Throws<ArgumentException>(() => WikiPrompt.Build(new WikiPromptInput(WikiMode.Skill, " ", "q", null, null, null)));
    }

    [Fact]
    public void Index_prompt_reads_index_first_and_ends_with_the_question()
    {
        var prompt = WikiPrompt.Build(new WikiPromptInput(WikiMode.Index, null, "공장별 반품", "Tibero", null, "SELECT 1 FROM DUAL"));

        Assert.StartsWith("이 폴더는 Karpathy 식 llm-wiki 다.", prompt, StringComparison.Ordinal);
        Assert.Contains("index.md 를 읽고", prompt, StringComparison.Ordinal);
        Assert.Contains("log.md 에도 적지 않는다", prompt, StringComparison.Ordinal);
        Assert.Contains("```sql\nSELECT 1 FROM DUAL\n```", prompt, StringComparison.Ordinal);
        Assert.Contains("접속 스키마: 모름", prompt, StringComparison.Ordinal);
        Assert.EndsWith("[질문]\n공장별 반품\n", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Index_prompt_starts_from_a_nested_index_file_relative_to_the_wiki_root()
    {
        var prompt = WikiPrompt.Build(new WikiPromptInput(WikiMode.Index, null, "공장별 반품", "Oracle", null, null, IndexPath: "modules/a/index.md"));

        Assert.Contains("- modules/a/index.md: 이 질문의 시작 index.", prompt, StringComparison.Ordinal);
        Assert.Contains("1. modules/a/index.md 를 읽고", prompt, StringComparison.Ordinal);
        Assert.Contains("이 폴더(위키 맨 위) 기준", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("1. index.md 를 읽고", prompt, StringComparison.Ordinal);
        Assert.EndsWith("[질문]\n공장별 반품\n", prompt, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("index.md")]
    [InlineData("../x/index.md")]
    public void Index_prompt_without_a_nested_start_file_is_unchanged(string? indexPath)
    {
        var plain = WikiPrompt.Build(new WikiPromptInput(WikiMode.Index, null, "q", null, null, null));

        Assert.Equal(plain, WikiPrompt.Build(new WikiPromptInput(WikiMode.Index, null, "q", null, null, null, IndexPath: indexPath)));
        Assert.Contains("- index.md: 모든 페이지의 링크와 한 줄 요약. 여기서 시작한다.", plain, StringComparison.Ordinal);
    }

    [Fact]
    public void Oranda_block_wins_over_a_later_plain_sql_block()
    {
        var result = WikiAnswer.Read("근거\n```sql oranda\nSELECT A FROM T;\n```\n참고\n```sql\nDELETE FROM T\n```\n");

        Assert.Equal(WikiAnswerKind.Query, result.Kind);
        Assert.Equal("SELECT A FROM T", result.Sql);
    }

    [Fact]
    public void Last_plain_sql_block_is_used_without_an_oranda_block()
    {
        var result = WikiAnswer.Read("```sql\nSELECT 1 FROM DUAL\n```\n고침:\n```SQL\nWITH X AS (SELECT 1 C FROM DUAL) SELECT C FROM X\n```");

        Assert.Equal(WikiAnswerKind.Query, result.Kind);
        Assert.StartsWith("WITH X", result.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_and_multiple_statements_are_told_apart()
    {
        Assert.Equal(WikiAnswerKind.Write, WikiAnswer.Read("```sql oranda\nUPDATE T SET A = 1\n```").Kind);
        var many = WikiAnswer.Read("```sql oranda\nSELECT 1 FROM DUAL;\nSELECT 2 FROM DUAL;\n```");
        Assert.Equal(WikiAnswerKind.MultipleStatements, many.Kind);
        Assert.Contains("SELECT 2", many.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Answer_without_sql_is_a_question_only_when_it_ends_with_one()
    {
        Assert.Equal(WikiAnswerKind.Question, WikiAnswer.Read("공정을 가릴까요, 전부 볼까요?\n").Kind);
        Assert.Equal(WikiAnswerKind.NoSql, WikiAnswer.Read("위키에서 찾지 못했습니다.").Kind);
        Assert.Equal(WikiAnswerKind.NoSql, WikiAnswer.Read("```sql oranda\n\n```").Kind);
        Assert.Equal(WikiAnswerKind.NoSql, WikiAnswer.Read("```python\nprint(1)\n```").Kind);
    }

    [Theory]
    [InlineData(WikiMode.Skill, "nl2sql")]
    [InlineData(WikiMode.Index, null)]
    public void Both_prompts_give_today_and_ask_for_sources_and_a_binds_block(WikiMode mode, string? skill)
    {
        var prompt = WikiPrompt.Build(new WikiPromptInput(mode, skill, "이번 달 입사자", "Oracle", "SCOTT", null, Today: new DateOnly(2026, 12, 11)));

        Assert.Contains("- 오늘: 2026-12-11\n", prompt, StringComparison.Ordinal);
        Assert.Contains(WikiPrompt.BindsInstruction, prompt, StringComparison.Ordinal);
        Assert.Contains("```binds oranda", prompt, StringComparison.Ordinal);
        Assert.Contains("SQL 에 그대로 두고 값으로 바꾸지 않는다", prompt, StringComparison.Ordinal);
        Assert.Contains(WikiPrompt.SourcesInstruction, prompt, StringComparison.Ordinal);
        Assert.Contains("\n/* 출처\n - 원본 쿼리: ", prompt, StringComparison.Ordinal);
        Assert.Contains("이미 /* 출처 주석으로 시작하면 그대로 두고 둘째 것을 더하지 않는다", prompt, StringComparison.Ordinal); // 스킬이 만든 것은 그대로(대비책)
        Assert.Contains("절대 경로 금지", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void A_leading_sources_comment_keeps_a_query_a_query_and_stays_in_the_text()
    {
        const string sql = "/* 출처\n - 원본 쿼리: queries/emp/EMP001.md (사원조회)\n - 테이블 설명: tables/EMP.md\n - 해석: 재직 = 퇴사일 없음\n*/\n"
            + "SELECT /*+ ADHOC EMP001 */ ename FROM EMP WHERE deptno = :DEPTNO";
        var result = WikiAnswer.Read("```sql oranda\n" + sql + "\n```");

        Assert.Equal(WikiAnswerKind.Query, result.Kind);
        Assert.Equal(sql, result.Sql);
        Assert.Equal(["DEPTNO"], result.BindNames);
    }

    [Fact]
    public void The_binds_block_gives_values_only_for_binds_in_the_statement()
    {
        var result = WikiAnswer.Read(
            "```sql oranda\nSELECT ename FROM EMP WHERE hiredate >= TO_DATE(:FR_DD, 'YYYYMMDD') AND hiredate < TO_DATE(:TO_DD, 'YYYYMMDD') AND deptno = :DEPTNO\n```\n"
            + "```binds oranda\n{\":fr_dd\": \"20261201\", \"TO_DD\": \"20261211\", \"DEPTNO\": 10, \"EMPNO\": \"7369\", \"X\": \"\"}\n```");

        Assert.Equal(WikiAnswerKind.Query, result.Kind);
        Assert.Contains(":FR_DD", result.Sql, StringComparison.Ordinal); // SQL 은 바꾸지 않는다
        Assert.Equal(2, result.Binds.Count); // 숫자 값·문장에 없는 이름·빈 값은 버린다
        Assert.Equal("20261201", result.Binds["FR_DD"]);
        Assert.Equal("20261211", result.Binds["to_dd"]);
        Assert.Equal(["DEPTNO"], result.MissingBinds);
    }

    [Theory]
    [InlineData("```binds oranda\n{not json\n```")]
    [InlineData("```binds oranda\n[\"20261201\"]\n```")]
    [InlineData("```binds\n{\"DEPTNO\":\"10\"}\n```")]
    [InlineData("")]
    public void A_missing_or_unreadable_binds_block_gives_no_values(string binds)
    {
        var result = WikiAnswer.Read("```sql oranda\nSELECT ename FROM EMP WHERE deptno = :DEPTNO\n```\n" + binds);

        Assert.Equal(WikiAnswerKind.Query, result.Kind);
        Assert.Empty(result.Binds);
        Assert.Equal(["DEPTNO"], result.MissingBinds);
    }

    // ---- 설계 결정 13: 이어 묻기·직전 위키 탭·바인드만 온 답 ----

    private static readonly WikiPromptTab EmpTab = new(
        "입사자", "SELECT ename FROM EMP WHERE hiredate BETWEEN :FR_DD AND :TO_DD", [new("FR_DD", "20261201"), new("TO_DD", "")]);

    [Theory]
    [InlineData(WikiMode.Skill, "nl2sql")]
    [InlineData(WikiMode.Index, null)]
    public void Both_prompts_allow_a_binds_only_answer_for_a_value_change(WikiMode mode, string? skill)
    {
        var prompt = WikiPrompt.Build(new WikiPromptInput(mode, skill, "q", null, null, null));

        Assert.Contains(WikiPrompt.FollowUpInstruction, prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void A_follow_up_has_no_skill_call_and_carries_the_info_block_and_the_last_wiki_tab()
    {
        var prompt = WikiPrompt.BuildFollowUp(new WikiPromptInput(
            WikiMode.Skill, "nl2sql", "올해 1월을 바인드 변수에 넣어줘", "Oracle", "SCOTT", null, Today: new DateOnly(2026, 12, 11), LastWikiTab: EmpTab with { IsEditor = true }));

        Assert.StartsWith("올해 1월을 바인드 변수에 넣어줘\n\n[Oranda 에서 온 정보]\n", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("/nl2sql", prompt, StringComparison.Ordinal);
        Assert.Contains("- 오늘: 2026-12-11\n", prompt, StringComparison.Ordinal);
        Assert.Contains("- 직전 위키 SQL(새 탭 「입사자」 · 지금 편집기 탭):\n```sql\n" + EmpTab.Sql + "\n```\n", prompt, StringComparison.Ordinal);
        Assert.Contains("- 그 탭의 바인드 값: FR_DD=20261201, TO_DD=NULL\n", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("지금 편집기 SQL", prompt.Replace("지금 편집기 탭", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal); // 같은 탭을 두 번 싣지 않는다
        Assert.Contains(WikiPrompt.FollowUpInstruction, prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void An_active_tab_other_than_the_last_wiki_tab_is_sent_too_and_both_are_labelled()
    {
        var prompt = WikiPrompt.Build(new WikiPromptInput(WikiMode.Skill, "nl2sql", "q", null, null, "SELECT * FROM DEPT", LastWikiTab: EmpTab));

        Assert.Contains("- 지금 편집기 SQL:\n```sql\nSELECT * FROM DEPT\n```\n", prompt, StringComparison.Ordinal);
        Assert.Contains("- 직전 위키 SQL(새 탭 「입사자」):\n", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("지금 편집기 SQL: 없음", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void A_whole_document_is_labelled_and_a_long_one_is_cut()
    {
        var whole = WikiPrompt.Build(new WikiPromptInput(WikiMode.Skill, "nl2sql", "q", null, null, "-- 메모\n", EditorWholeDocument: true));
        Assert.Contains("- 지금 편집기 SQL(문서 전체):\n```sql\n-- 메모\n```", whole, StringComparison.Ordinal);

        var longSql = "SELECT * FROM EMP\n" + new string('x', WikiPrompt.EditorSqlLimit);
        var cut = WikiPrompt.Build(new WikiPromptInput(WikiMode.Skill, "nl2sql", "q", null, null, longSql, EditorWholeDocument: true));
        Assert.Contains("- 지금 편집기 SQL(문서 전체, 앞 20000자만):\n```sql\nSELECT * FROM EMP\n", cut, StringComparison.Ordinal);
        Assert.DoesNotContain(longSql, cut, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("값만 바꿨습니다.\n```binds oranda\n{\":FR_DD\":\"20260101\",\"TO_DD\":\"20260131\",\"N\":1}\n```")]
    [InlineData("이렇게 넣을까요?\n```binds oranda\n{\"FR_DD\":\"20260101\",\"TO_DD\":\"20260131\"}\n```\n맞나요?")]
    public void A_binds_block_without_sql_is_a_binds_only_answer(string answer)
    {
        var result = WikiAnswer.Read(answer);

        Assert.Equal(WikiAnswerKind.BindsOnly, result.Kind);
        Assert.Null(result.Sql);
        Assert.Equal(2, result.Binds.Count);
        Assert.Equal("20260101", result.Binds["FR_DD"]);
        Assert.Equal("20260131", result.Binds["to_dd"]);
    }

    [Fact]
    public void An_empty_binds_block_without_sql_is_not_binds_only()
    {
        Assert.Equal(WikiAnswerKind.NoSql, WikiAnswer.Read("```binds oranda\n{}\n```").Kind);
    }

    // ---- 위키가 쓰는 DML·DDL·PL/SQL(새 탭에 열기만 한다) ----

    [Theory]
    [InlineData("UPDATE EMP SET sal = sal * 1.1 WHERE deptno = :DEPTNO", StatementKind.Dml)]
    [InlineData("DELETE FROM EMP WHERE empno = :EMPNO", StatementKind.Dml)]
    [InlineData("INSERT INTO DEPT (deptno, dname) VALUES (50, 'EXAMPLE')", StatementKind.Dml)]
    [InlineData("MERGE INTO EMP e USING DEPT d ON (e.deptno = d.deptno) WHEN MATCHED THEN UPDATE SET e.sal = e.sal", StatementKind.Dml)]
    public void A_single_dml_is_a_write(string sql, StatementKind kind)
    {
        var result = WikiAnswer.Read("```sql oranda\n" + sql + ";\n```");

        Assert.Equal(WikiAnswerKind.Write, result.Kind);
        Assert.Equal(kind, result.StatementKind);
        Assert.Equal(sql, result.Sql);
    }

    [Fact]
    public void A_package_body_ending_with_a_slash_is_one_write_and_keeps_the_slash()
    {
        const string body = "CREATE OR REPLACE PACKAGE BODY EMP_PKG AS\n  PROCEDURE RAISE_SAL(p_deptno NUMBER) IS\n  BEGIN\n    UPDATE EMP SET sal = sal * 1.1 WHERE deptno = p_deptno;\n  END;\nEND EMP_PKG;\n/";
        var result = WikiAnswer.Read("```sql oranda\n/* 출처\n - 원본 쿼리: queries/emp.md\n*/\n" + body + "\n```");

        Assert.Equal(WikiAnswerKind.Write, result.Kind);
        Assert.Equal(StatementKind.Ddl, result.StatementKind); // CREATE OR REPLACE 는 DDL 로 나뉜다(블록 하나)
        Assert.StartsWith("/* 출처", result.Sql, StringComparison.Ordinal);
        Assert.EndsWith("END EMP_PKG;\n/", result.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void A_procedure_with_inner_semicolons_is_one_statement()
    {
        const string proc = "CREATE OR REPLACE PROCEDURE RAISE_DEPT(p_deptno IN NUMBER) AS\n  v_cnt NUMBER;\nBEGIN\n  SELECT COUNT(*) INTO v_cnt FROM EMP WHERE deptno = p_deptno;\n  UPDATE EMP SET sal = sal + 100 WHERE deptno = p_deptno;\nEND;";
        var result = WikiAnswer.Read("```sql oranda\n" + proc + "\n/\n```");

        Assert.Equal(WikiAnswerKind.Write, result.Kind);
        Assert.Equal(StatementKind.Ddl, result.StatementKind); // CREATE OR REPLACE 는 DDL 로 나뉜다(블록 하나)
        Assert.Contains("UPDATE EMP SET sal = sal + 100", result.Sql, StringComparison.Ordinal);
        Assert.EndsWith("END;\n/", result.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Ddl_with_comments_and_an_index_is_multiple_statements_with_the_whole_block()
    {
        const string block = "/* 출처\n - 테이블 설명: tables/EMP_HIST.md\n*/\nCREATE TABLE EMP_HIST (empno NUMBER(4), chg_dt DATE);\n"
            + "COMMENT ON TABLE EMP_HIST IS '사원 이력';\nCOMMENT ON COLUMN EMP_HIST.empno IS '사번';\nCOMMENT ON COLUMN EMP_HIST.chg_dt IS '변경일';\n"
            + "CREATE INDEX EMP_HIST_IX1 ON EMP_HIST (empno, chg_dt);";
        var result = WikiAnswer.Read("```sql oranda\n" + block + "\n```");

        Assert.Equal(WikiAnswerKind.MultipleStatements, result.Kind);
        Assert.Equal(block, result.Sql);
    }

    [Fact]
    public void A_single_ddl_is_a_write_with_the_ddl_kind()
    {
        var result = WikiAnswer.Read("```sql oranda\nCREATE TABLE EMP_COPY AS SELECT * FROM EMP\n```");

        Assert.Equal(WikiAnswerKind.Write, result.Kind);
        Assert.Equal(StatementKind.Ddl, result.StatementKind);
    }

    // ---- 사용자 문제 제보 2026-12-11: 가리는 대화는 값을 가린 SQL 을 싣는다 ----

    [Fact]
    public void A_masked_prompt_labels_the_sql_lists_bind_names_only_and_asks_to_keep_placeholders()
    {
        var prompt = WikiPrompt.Build(new WikiPromptInput(
            WikiMode.Skill, "nl2sql", "q", "Oracle", "SCOTT", "SELECT * FROM EMP WHERE ename = :v1", EditorWholeDocument: true, LastWikiTab: EmpTab,
            Masked: new WikiPromptMask(":v1", "/*c1*/·--c1")));

        Assert.Contains("- 지금 편집기 SQL(문서 전체, 값은 가림: 따옴표 값·숫자는 자리표시로 바뀜):\n```sql\nSELECT * FROM EMP WHERE ename = :v1\n```", prompt, StringComparison.Ordinal);
        Assert.Contains("- 직전 위키 SQL(새 탭 「입사자」, 값은 가림: 따옴표 값·숫자는 자리표시로 바뀜):", prompt, StringComparison.Ordinal);
        Assert.Contains("- 그 탭의 바인드 값: 가림(FR_DD, TO_DD)", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("FR_DD=20261201", prompt, StringComparison.Ordinal); // 지시문의 보기 JSON 이 아니라 탭의 값
        Assert.Contains("- 위 SQL 의 따옴표 값·숫자는 :v1 꼴 자리표시로 바뀌었다, 주석은 /*c1*/·--c1 꼴 자리표시로 바뀌었다.", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void The_masked_editor_label_without_other_notes_is_exactly_as_specified()
    {
        var prompt = WikiPrompt.BuildFollowUp(new WikiPromptInput(
            WikiMode.Skill, "nl2sql", "q", null, null, "SELECT :v1 FROM dual", Masked: new WikiPromptMask(":v1")));

        Assert.Contains("- 지금 편집기 SQL(값은 가림: 따옴표 값·숫자는 자리표시로 바뀜):\n", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("주석은", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void A_masked_prompt_without_any_sql_says_none_and_adds_no_placeholder_line()
    {
        var prompt = WikiPrompt.Build(new WikiPromptInput(WikiMode.Skill, "nl2sql", "q", null, null, null, Masked: new WikiPromptMask(":v1")));

        Assert.Contains("- 지금 편집기 SQL: 없음", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("자리표시로 바뀌었다", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_restores_the_sql_block_before_splitting_so_placeholders_are_not_binds()
    {
        var answer = "```sql oranda\nSELECT * FROM EMP WHERE ename = :v1 AND deptno = :DEPTNO\n```\n```binds oranda\n{\"DEPTNO\":\"10\",\"v1\":\"x\"}\n```";

        var result = WikiAnswer.Read(answer, sql => sql.Replace(":v1", "'EMP'", StringComparison.Ordinal));

        Assert.Equal(WikiAnswerKind.Query, result.Kind);
        Assert.Equal("SELECT * FROM EMP WHERE ename = 'EMP' AND deptno = :DEPTNO", result.Sql);
        Assert.Equal(["DEPTNO"], result.BindNames);
        Assert.Equal("10", result.Binds["DEPTNO"]); // 바인드 블록의 값은 그대로(질문에서 온 값)
        Assert.False(result.Binds.ContainsKey("v1"));
    }
}
