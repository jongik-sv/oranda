namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>업무 홈의 개인 위키 상태.</summary>
public enum SqlWikiHomeState
{
    /// <summary>홈 폴더가 없거나 접근할 수 없다.</summary>
    Missing,

    /// <summary>홈은 있으나 <c>SQL</c> 폴더가 없다.</summary>
    NoSqlWiki,

    /// <summary><c>SQL</c> 폴더는 있으나 <c>oranda-wiki.json</c> 이 없다.</summary>
    Partial,

    /// <summary>쓸 수 있다.</summary>
    Ready,
}

/// <summary>개인 SQL 위키의 폴더 배치.</summary>
public static class SqlWikiLayout
{
    /// <summary>업무 홈 아래 개인 위키 폴더 이름.</summary>
    public const string FolderName = "SQL";

    /// <summary>위키 설정 파일 이름.</summary>
    public const string ConfigFile = "oranda-wiki.json";

    /// <summary>등록 쿼리 폴더.</summary>
    public const string QueriesFolder = "queries";

    /// <summary>개념 폴더.</summary>
    public const string ConceptsFolder = "concepts";

    /// <summary>테이블 폴더.</summary>
    public const string TablesFolder = "tables";

    /// <summary>색인 파일.</summary>
    public const string IndexFile = "index.md";

    /// <summary>기록 파일.</summary>
    public const string LogFile = "log.md";

    /// <summary>모듈을 정하지 않았을 때 쓰는 이름.</summary>
    public const string DefaultModule = "common";

    /// <summary>모듈 이름의 최대 길이.</summary>
    public const int MaxModuleNameLength = 40;

    /// <summary>
    /// 모듈 이름으로 쓸 수 있다: 1–40자, 글자·숫자(한글 포함, <see cref="char.IsLetterOrDigit(char)"/>)·<c>-</c>·<c>_</c> 만.
    /// 모듈은 폴더 이름이 되므로 <c>.</c>·<c>/</c>·<c>\</c>·공백·제어 문자를 막아 <c>..</c>·<c>../x</c>·<c>a b</c> 같은 이름이
    /// 쿼리 폴더 밖으로 나가거나 넣기 인자를 나누지 않게 한다.
    /// </summary>
    public static bool IsModuleName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= MaxModuleNameLength && name.All(c => char.IsLetterOrDigit(c) || c is '-' or '_');

    /// <summary><c>queries/&lt;모듈&gt;/&lt;파일&gt;</c> 상대 경로(구분자는 항상 <c>/</c>).</summary>
    public static string QueryRelativePath(string module, string fileName) => $"{QueriesFolder}/{module}/{fileName}";

    /// <summary>고른 폴더를 홈으로: 절대 경로로 바꾸고 끝 구분자를 뗀다. 고른 것이 <c>&lt;홈&gt;/SQL</c> 이면 그 윗 폴더를 홈으로 본다.</summary>
    public static string ResolveHome(string picked)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(picked));
        return string.Equals(Path.GetFileName(full), FolderName, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(full) is { Length: > 0 } parent
            ? parent
            : full;
    }

    /// <summary>홈 폴더 상태를 살핀다. 접근 예외는 <see cref="SqlWikiHomeState.Missing"/>.</summary>
    public static SqlWikiHomeState Probe(string home)
    {
        try
        {
            if (!Directory.Exists(home)) return SqlWikiHomeState.Missing;
            var sql = Path.Combine(home, FolderName);
            if (!Directory.Exists(sql)) return SqlWikiHomeState.NoSqlWiki;
            return File.Exists(Path.Combine(sql, ConfigFile)) ? SqlWikiHomeState.Ready : SqlWikiHomeState.Partial;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return SqlWikiHomeState.Missing;
        }
    }
}
