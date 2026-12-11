using Oranda.Core.Ai.Gate;
using Oranda.Language.Ai.Literals;

namespace Oranda.Language.Tests.Ai.Literals;

public class SqlLiteralMaskerTests
{
    private static readonly SqlLiteralMasker Masker = new();

    private static (string Masked, LiteralVault Vault) Mask(string sql)
    {
        var vault = Masker.CreateVault(sql);
        var result = Masker.Mask(sql, vault);
        Assert.True(result.Succeeded);
        return (result.Text, vault);
    }

    /// <summary>「주석도 가리기」 를 켠 사전으로 가린다(주석·힌트까지 가리던 예전 범위).</summary>
    private static (string Masked, LiteralVault Vault) MaskAll(string sql)
    {
        var vault = Masker.CreateVault(sql, maskComments: true);
        Assert.True(vault.MaskComments);
        var result = Masker.Mask(sql, vault);
        Assert.True(result.Succeeded);
        return (result.Text, vault);
    }

    [Fact]
    public void Strings_and_numbers_become_numbered_placeholders_and_equal_tokens_share_a_number()
    {
        var (masked, vault) = Mask("select * from t where a = 'KIM' and b in (1, 2.5, 1) and c = N'x' and d = q'[it's]' and e = 'KIM'");

        Assert.Equal("select * from t where a = :v1 and b in (:v2, :v3, :v2) and c = :v4 and d = :v5 and e = :v1", masked);
        Assert.Equal(5, vault.Count);
        Assert.True(vault.TryGetRaw(":v5", out var raw));
        Assert.Equal("q'[it's]'", raw);
    }

    [Fact]
    public void Date_and_timestamp_keywords_are_masked_together_with_their_string()
    {
        var (masked, vault) = Mask("select 1 from t where d >= DATE '2024-01-01' and ts < timestamp\n  '2024-01-01 00:00:00' and x = date'2025-01-01'");

        Assert.Equal("select :v1 from t where d >= :v2 and ts < :v3 and x = :v4", masked);
        Assert.True(vault.TryGetRaw(":v2", out var raw));
        Assert.Equal("DATE '2024-01-01'", raw);
    }

    [Fact]
    public void A_string_that_spans_lines_is_one_literal_but_adjacent_strings_on_different_lines_are_not_merged()
    {
        var (masked, vault) = Mask("select 'first\nsecond' as a,\n'x'\n'y' as b from dual");

        Assert.Equal("select :v1 as a,\n:v2\n:v3 as b from dual", masked);
        Assert.True(vault.TryGetRaw(":v1", out var raw));
        Assert.Equal("'first\nsecond'", raw);
    }

    [Fact]
    public void Comment_bodies_become_numbered_comment_placeholders_but_hints_are_kept()
    {
        var (masked, vault) = MaskAll("select /*+ INDEX(t ix_a) */ a -- secret note 'x'\nfrom t /* multi\nline 'y' */ where a = 1 -- secret note 'x'\r\n");

        // 주석 본문은 보내지 않는다: 같은 주석은 같은 번호, 줄 주석 끝의 \r 은 줄바꿈으로 남는다. 주석 안의 값은 리터럴 사전에 넣지 않는다.
        Assert.Equal("select /*+ INDEX(t ix_a) */ a --c1\nfrom t /*c2*/ where a = :v1 --c1\r\n", masked);
        Assert.Equal(1, vault.Count);
        Assert.Equal(2, vault.CommentCount);
        Assert.True(vault.TryGetComment("--c1", out var raw));
        Assert.Equal("-- secret note 'x'", raw);
        Assert.True(vault.TryGetComment("/*c2*/", out raw));
        Assert.Equal("/* multi\nline 'y' */", raw);
    }

    [Fact]
    public void Restore_puts_the_original_comments_back_where_the_model_kept_the_comment_placeholders()
    {
        var original = "select /* why */ a\nfrom t -- tail\nwhere a = 'KIM' /*c1*/";
        var (masked, vault) = MaskAll(original);
        Assert.Equal("select /*c1*/ a\nfrom t --c2\nwhere a = :v1 /*c3*/", masked);

        // 공백을 넣은 자리표시도 되돌린다. 원래 글이 /*c1*/ 이던 주석도 제자리로 돌아온다.
        var restored = Masker.Restore("select /*+ FULL(t) */ /* c1 */ a, b\nfrom t -- c2\nwhere a = :v1 /*c3*/", vault);

        Assert.True(restored.Succeeded);
        Assert.Equal("select /*+ FULL(t) */ /* why */ a, b\nfrom t -- tail\nwhere a = 'KIM' /*c1*/", restored.Text);
    }

    [Fact]
    public void A_comment_placeholder_of_the_other_kind_or_an_unknown_number_is_left_as_written()
    {
        var (_, vault) = MaskAll("select a -- tail\nfrom t");

        // 줄 주석을 블록 자리(/*c1*/)에 넣으면 같은 줄의 뒤 글이 주석이 된다: 되돌리지 않는다. 주석은 실행되지 않으니 실패로 보지도 않는다.
        var restored = Masker.Restore("select /*c1*/ a from t /*c7*/ --c9", vault);

        Assert.True(restored.Succeeded);
        Assert.Equal("select /*c1*/ a from t /*c7*/ --c9", restored.Text);
    }

    [Fact]
    public void An_unclosed_block_comment_at_the_end_is_emptied_instead_of_failing()
    {
        var (masked, vault) = MaskAll("select a from t where a = 1 /* 잘린 메모");

        // V$SQL 의 SQL_TEXT 처럼 잘린 글: 제자리에 되돌릴 수 없으니 사전에 넣지 않고 본문만 비운다.
        Assert.Equal("select a from t where a = :v1 /**/", masked);
        Assert.Equal(0, vault.CommentCount);
        Assert.Equal("A = :v1 /**/", Masker.MaskPredicate("A = 1 /* 잘린", vault));
    }

    [Fact]
    public void Comment_placeholders_are_not_restored_inside_a_hint_or_as_a_hint()
    {
        var (masked, vault) = MaskAll("select a /*+ PARALLEL(t 64) */ from t -- old */ and s = 'Y'");
        Assert.Equal("select a /*c1*/ from t --c2", masked);

        // 힌트 본문 안의 주석 자리표시는 LLM 이 쓴 것이다(줄 주석의 */ 가 힌트를 닫을 수 있다). 힌트 자리가 아니던 /*+ 는 SELECT 바로 뒤에 넣지 않는다.
        Assert.Equal("select /*+ FULL(t) --c2\n */ a from t", Masker.Restore("select /*+ FULL(t) --c2\n */ a from t", vault).Text);
        Assert.Equal("select /*c1*/ a from t", Masker.Restore("select /*c1*/ a from t", vault).Text);
        Assert.Equal("select a /*+ PARALLEL(t 64) */ from t", Masker.Restore("select a /*c1*/ from t", vault).Text);
    }

    [Fact]
    public void Tool_result_sql_text_gets_the_same_comment_placeholders_as_the_prompt()
    {
        var (masked, vault) = MaskAll("select /* 월말 정산 */ a from t where a = 'KIM'");

        // V$SQL 의 SQL_TEXT 처럼 같은 주석이 다시 오면 같은 번호, 새 주석은 다음 번호다.
        var fromTool = Masker.MaskPredicate("SELECT /* 월말 정산 */ A FROM T WHERE A = 'KIM' -- 다른 메모", vault);

        Assert.Equal("select /*c1*/ a from t where a = :v1", masked);
        Assert.Equal("SELECT /*c1*/ A FROM T WHERE A = :v1 --c2", fromTool);
        Assert.DoesNotContain("정산", fromTool, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("select 'abc from dual")]
    [InlineData("select q'[abc from dual")]
    [InlineData("select \"abc from dual")]
    [InlineData("select /*+ INDEX(t) from dual where a = 'x'")]
    [InlineData("select a ! b from dual")]
    public void Unreadable_text_fails_closed_without_returning_any_text(string sql)
    {
        var vault = Masker.CreateVault(sql);
        var result = Masker.Mask(sql, vault);

        Assert.False(result.Succeeded);
        Assert.Equal(string.Empty, result.Text);
    }

    [Fact]
    public void A_bind_shaped_like_our_placeholder_but_not_in_the_vault_fails_the_mask()
    {
        var vault = new LiteralVault();
        Assert.False(Masker.Mask("select * from t where a = :v7", vault).Succeeded);
    }

    [Fact]
    public void Existing_binds_are_kept_and_a_clashing_statement_gets_another_prefix()
    {
        var plain = Masker.CreateVault("select * from t where a = :1 and b = :name");
        Assert.Equal("v", plain.Prefix);

        var sql = "select * from t where a = :v1 and b = 'KIM' and c = :LIT1";
        var vault = Masker.CreateVault(sql);
        Assert.Equal("lit2", vault.Prefix);

        var (masked, _) = (Masker.Mask(sql, vault).Text, vault);
        Assert.Equal("select * from t where a = :v1 and b = :lit21 and c = :LIT1", masked);
    }

    [Fact]
    public void Restore_puts_the_original_tokens_back_for_placeholders_the_model_wrote()
    {
        var (_, vault) = Mask("select * from t where name = 'KIM' and n > 10 and d = DATE '2024-01-01'");

        var restored = Masker.Restore("SELECT /* fix */ * FROM t WHERE name = :v1 AND n > ':v2' AND d >= :V3 AND x = :other", vault);

        Assert.True(restored.Succeeded);
        Assert.Equal("SELECT /* fix */ * FROM t WHERE name = 'KIM' AND n > 10 AND d >= DATE '2024-01-01' AND x = :other", restored.Text);
    }

    [Fact]
    public void Restore_reports_a_placeholder_that_looks_like_ours_but_is_not_in_the_vault()
    {
        var (_, vault) = Mask("select * from t where a = 'KIM'");

        var restored = Masker.Restore("select * from t where a = :v1 and b = :v9", vault);

        Assert.False(restored.Succeeded);
        Assert.Equal(":v9", restored.UnknownPlaceholder);
        Assert.Equal(string.Empty, restored.Text);

        var quoted = Masker.Restore("select * from t where b = ':v9'", vault);
        Assert.Equal(":v9", quoted.UnknownPlaceholder);
    }

    [Fact]
    public void Restore_of_the_masked_target_statement_returns_the_original_with_comments()
    {
        var original = "select /* why */ * from t where a = 'KIM' -- tail";
        var (masked, vault) = Mask(original);

        Assert.Equal(original, Masker.Restore(masked, vault).Text);
    }

    [Fact]
    public void Restore_leaves_placeholders_inside_other_strings_and_comments_alone()
    {
        var (_, vault) = Mask("select 'KIM' from dual");

        var restored = Masker.Restore("select 'see :v1 here' from dual -- :v1", vault);

        Assert.Equal("select 'see :v1 here' from dual -- :v1", restored.Text);
    }

    [Fact]
    public void Predicates_are_masked_and_an_unreadable_predicate_is_redacted_whole()
    {
        var (_, vault) = Mask("select * from t where a = 'KIM'");

        var masked = Masker.MaskPredicate("\"A\"='KIM' AND \"B\">100 AND \"C\"=:B1 AND TO_CHAR(\"D\",'YYYY')='2024'", vault);

        Assert.Equal("\"A\"=:v1 AND \"B\">:v2 AND \"C\"=:B1 AND TO_CHAR(\"D\",'YYYY')=:v3", masked); // 서식 모델은 값이 아니다
        Assert.Equal("[가림]", Masker.MaskPredicate("\"A\"='unterminated", vault));
        Assert.Equal("[가림]", Masker.MaskPredicate("\"A\"=:v99", vault));
        Assert.Equal(string.Empty, Masker.MaskPredicate(string.Empty, vault));
    }

    [Fact]
    public void Only_the_first_hint_right_after_a_dml_keyword_is_kept_and_its_values_are_masked()
    {
        // 힌트 자리가 아닌 /*+ 는 평범한 주석이다(주석 자리표시). 올바른 자리의 힌트도 안의 문자열·숫자는 가린다.
        Assert.Equal(
            "select a from t where a = :v1 /*c1*/",
            MaskAll("select a from t where a = 1 /*+ 홍길동 010-1234-5678 'KIM' */").Masked);
        Assert.Equal(
            "select /*+ INDEX(t ix) OPT_PARAM(:v1 :v2) :v3 */ a from t",
            MaskAll("select /*+ INDEX(t ix) OPT_PARAM('x' 'y') 'SECRET' */ a from t").Masked);
        Assert.Equal(
            "select /*+ INDEX(t ix)\n :v1 :v2 */ a from t",
            MaskAll("select /*+ INDEX(t ix)\n 'SECRET' 12345 */ a from t").Masked);

        // 힌트 안에 주석(--)이 있거나 읽을 수 없으면 힌트 전체를 주석 자리표시로 바꾸고, 두 번째 힌트도 그렇게 한다.
        Assert.Equal("select /*c1*/ a from t", MaskAll("select /*+ INDEX(t ix) -- 900101 */ a from t").Masked);
        Assert.Equal("select /*+ FULL(t) */ /*c1*/ a from t", MaskAll("select /*+ FULL(t) */ /*+ 'SECRET' */ a from t").Masked);
        Assert.Equal("select /*c1*/ a from t", MaskAll("select /*+ FULL(t) $ */ a from t").Masked);
    }

    [Fact]
    public void Free_text_inside_a_hint_position_comment_is_dropped_but_real_hints_survive()
    {
        Assert.Equal("select /*c1*/ a from t", MaskAll("select /*+ 담당 홍길동 고객 김철수 kim@corp.com */ a from t").Masked);
        Assert.Equal("select /*c1*/ a from t", MaskAll("select /*+ written by kim for the test */ a from t").Masked);
        Assert.Equal(
            "select /*+ FULL(t) NO_MERGE LEADING(a b) PARALLEL(:v1) GATHER_PLAN_STATISTICS */ a from t",
            MaskAll("select /*+ FULL(t) NO_MERGE LEADING(a b) PARALLEL(8) GATHER_PLAN_STATISTICS */ a from t").Masked);
    }

    [Fact]
    public void Placeholders_inside_a_hint_are_restored_and_unknown_ones_are_reported()
    {
        var (_, vault) = MaskAll("select /*+ CARDINALITY(t 500) */ * from t where a = 'KIM'");

        Assert.Equal("select /*+ CARDINALITY(t 500) */ 1 from t", Masker.Restore("select /*+ CARDINALITY(t :v1) */ 1 from t", vault).Text);
        Assert.Equal(":v9", Masker.Restore("select /*+ CARDINALITY(t :v9) */ 1 from t", vault).UnknownPlaceholder);
    }

    [Fact]
    public void Restore_also_separates_a_following_quote_or_dot()
    {
        var (_, vault) = Mask("select * from t where a = 'KIM' and n = 12345");

        Assert.Equal("select 'KIM' 'x'", Masker.Restore("select :v1'x'", vault).Text);
        Assert.Equal("select 12345 .5", Masker.Restore("select :v2.5", vault).Text);
    }

    [Fact]
    public void A_placeholder_is_separated_from_a_following_identifier_character()
    {
        var (masked, _) = Mask("select case when a=1then 'x' else 'y'end from t where b=10AND c='z'or d=2");

        Assert.Equal("select case when a=:v1 then :v2 else :v3 end from t where b=:v4 AND c=:v5 or d=:v6", masked);
    }

    [Fact]
    public void Restore_separates_the_original_token_from_glued_neighbours()
    {
        var (_, vault) = Mask("select * from t where a = 'KIM' and n = 12345");

        Assert.Equal("select * from t where x 12345 and 'abc' 'KIM'", Masker.Restore("select * from t where x:v2 and 'abc':v1", vault).Text);
        Assert.Equal("select q 'KIM' from t", Masker.Restore("select q:v1 from t", vault).Text);
        Assert.Equal("select :v1b from t", Masker.Restore("select :v1b from t", vault).Text); // 다른 바인드 이름은 건드리지 않는다
    }

    [Theory]
    [InlineData(":v01")]
    [InlineData(":v99999999999")]
    [InlineData(":v0")]
    public void Restore_treats_non_canonical_numbers_of_our_prefix_as_unknown(string placeholder)
    {
        var (_, vault) = Mask("select * from t where a = 'KIM'");

        Assert.Equal(placeholder, Masker.Restore("select * from t where a = " + placeholder, vault).UnknownPlaceholder);
    }

    [Fact]
    public void Masked_text_never_contains_a_raw_literal()
    {
        var sql = "select * from t where a = 'S3CR3T' and b = 987654 and c = q'{key=\"pw\"}' and d = TIMESTAMP '2024-05-05 10:00:00'";
        var (masked, _) = Mask(sql);

        foreach (var secret in new[] { "S3CR3T", "987654", "key=", "pw", "2024-05-05" })
        {
            Assert.DoesNotContain(secret, masked, StringComparison.Ordinal);
        }
    }

    /// <summary>사용자 사례(2026-12-11)를 본뜬 문장: 힌트 자리의 업무 설명, 줄 주석, 서식 모델, 일반 값이 섞여 있다(이름은 예제).</summary>
    private const string BusinessStatement = """
        SELECT /*+ Q001  사원실적조회  Q001.select  nl2sql */
               E.HIRE_DD   -- 입사일(YYYYMMDD) — 조회 기간 기준일
             , TO_CHAR(E.HIRE_DH, 'YYYY-MM-DD HH24:MI') AS HIRE_DH -- 입사일시
             , EMP_UTIL_PKG.getName('EMP_TP', 'X', E.EMP_TP) AS EMP_TP_NM -- 구분명
          FROM EMP E
         WHERE E.DEPTNO = 10
           AND E.EMP_TP != 'E'  -- E = 이동 제외
        """;

    [Fact]
    public void By_default_comments_hints_and_format_models_are_sent_as_written_and_other_literals_are_masked()
    {
        var (masked, vault) = Mask(BusinessStatement);

        Assert.False(vault.MaskComments);
        Assert.Equal(
            BusinessStatement
                .Replace("'EMP_TP', 'X'", ":v1, :v2", StringComparison.Ordinal)
                .Replace("= 10", "= :v3", StringComparison.Ordinal)
                .Replace("!= 'E'", "!= :v4", StringComparison.Ordinal),
            masked);
        Assert.Contains("/*+ Q001  사원실적조회  Q001.select  nl2sql */", masked, StringComparison.Ordinal);
        Assert.Contains("-- 입사일(YYYYMMDD) — 조회 기간 기준일", masked, StringComparison.Ordinal);
        Assert.Contains("'YYYY-MM-DD HH24:MI'", masked, StringComparison.Ordinal);
        Assert.Equal(4, vault.Count);
        Assert.Equal(0, vault.CommentCount);

        // 되돌림: 가린 글 그대로면 원래 글, AI 가 별칭을 바꾼 글이면 값만 제자리로.
        Assert.Equal(BusinessStatement, Masker.Restore(masked, vault).Text);
        var renamed = masked.Replace("AS HIRE_DH", "AS \"입사일시\"", StringComparison.Ordinal);
        Assert.Equal(BusinessStatement.Replace("AS HIRE_DH", "AS \"입사일시\"", StringComparison.Ordinal), Masker.Restore(renamed, vault).Text);
    }

    [Fact]
    public void Mask_comments_on_masks_comments_and_hint_position_free_text_again_but_keeps_format_models()
    {
        var (masked, vault) = MaskAll(BusinessStatement);

        Assert.StartsWith("SELECT /*c1*/\n       E.HIRE_DD   --c2\n", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("입사일", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("사원실적조회", masked, StringComparison.Ordinal);
        Assert.Contains("TO_CHAR(E.HIRE_DH, 'YYYY-MM-DD HH24:MI')", masked, StringComparison.Ordinal);
        Assert.Contains("getName(:v1, :v2, E.EMP_TP)", masked, StringComparison.Ordinal);
        Assert.Equal(5, vault.CommentCount);
        Assert.Equal(BusinessStatement, Masker.Restore(masked, vault).Text);
    }

    [Theory]
    [InlineData("select to_date(:d, 'YYYYMMDD', 'NLS_DATE_LANGUAGE=AMERICAN') from dual", "select to_date(:d, 'YYYYMMDD', 'NLS_DATE_LANGUAGE=AMERICAN') from dual")]
    [InlineData("select TO_NUMBER('1,234', '9,999') from dual", "select TO_NUMBER(:v1, '9,999') from dual")]
    [InlineData("select to_timestamp('2024-01-01', 'YYYY-MM-DD'), to_timestamp_tz(x, 'YYYY TZH') from dual", "select to_timestamp(:v1, 'YYYY-MM-DD'), to_timestamp_tz(x, 'YYYY TZH') from dual")]
    [InlineData("select trunc(d, 'MM'), round(d, 'YEAR'), round(n, 2) from t", "select trunc(d, 'MM'), round(d, 'YEAR'), round(n, :v1) from t")]
    [InlineData("select to_char(trunc(d, 'MM'), 'YYYY-MM') from t where x = 'X'", "select to_char(trunc(d, 'MM'), 'YYYY-MM') from t where x = :v1")]
    [InlineData("select extract(year from d) from t where d > date '2024-01-01'", "select extract(year from d) from t where d > :v1")]
    [InlineData("select to_char(d, 'YYYY' || 'X') from t", "select to_char(d, :v1 || :v2) from t")]
    [InlineData("select to_char('X') , nvl(a, 'YYYY') , to_char(d, /* fmt */ 'DD') from t", "select to_char(:v1) , nvl(a, :v2) , to_char(d, /* fmt */ 'DD') from t")]
    public void Format_model_arguments_are_kept_only_when_the_whole_argument_is_one_string(string sql, string expected)
    {
        var (masked, vault) = Mask(sql);

        Assert.Equal(expected, masked);
        Assert.Equal(sql, Masker.Restore(masked, vault).Text);
    }

    [Fact]
    public void A_comment_that_mentions_a_placeholder_shape_gets_another_prefix_when_comments_are_sent()
    {
        const string sql = "select a from t where a = 'X' -- :v1 은 예전 값";

        Assert.Equal("lit", Masker.CreateVault(sql).Prefix); // 주석을 그대로 보내면 주석 속 :v1 과 겹치지 않게
        Assert.Equal("v", Masker.CreateVault(sql, maskComments: true).Prefix); // 주석을 가리면 주석 글은 나가지 않는다
        var (masked, _) = Mask(sql);
        Assert.Equal("select a from t where a = :lit1 -- :v1 은 예전 값", masked);
    }

}
