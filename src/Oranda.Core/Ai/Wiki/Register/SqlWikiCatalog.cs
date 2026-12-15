namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>개인 위키 쿼리 목록의 한 줄.</summary>
/// <param name="RelativePath"><c>queries/&lt;모듈&gt;/&lt;파일&gt;.md</c>(구분자 <c>/</c>).</param>
/// <param name="Module">모듈 폴더 이름.</param>
/// <param name="Document">읽은 내용. 읽기 실패·형식 틀림이면 null.</param>
/// <param name="Modified">파일 수정 시각.</param>
public sealed record WikiQueryItem(string RelativePath, string Module, QueryDocument? Document, DateTime Modified);

/// <summary>개인 위키 페이지 종류.</summary>
public enum WikiPageKind
{
    /// <summary>개념(<c>concepts/</c>).</summary>
    Concept,

    /// <summary>테이블(<c>tables/</c>).</summary>
    Table,
}

/// <summary>개인 위키 페이지(개념·테이블) 한 줄.</summary>
/// <param name="Kind">종류.</param>
/// <param name="Name">파일 이름(확장자 뺌).</param>
/// <param name="RelativePath">위키 폴더 기준 상대 경로(<c>/</c> 구분).</param>
/// <param name="Summary">첫 글줄(제목·앞머리 제외, 120자까지).</param>
public sealed record WikiPageItem(WikiPageKind Kind, string Name, string RelativePath, string Summary);

/// <summary>개인 SQL 위키 폴더의 쿼리·페이지 목록(읽기 전용).</summary>
public static class SqlWikiCatalog
{
    private const int SummaryLength = 120;

    /// <summary><c>queries/&lt;모듈&gt;/*.md</c> 를 수정 시각 최근 순으로. 모듈 폴더 이름이 틀리면 뺀다. 폴더가 없으면 빈 목록.</summary>
    public static IReadOnlyList<WikiQueryItem> Queries(string sqlFolder)
    {
        var result = new List<WikiQueryItem>();
        try
        {
            var root = Path.Combine(sqlFolder, SqlWikiLayout.QueriesFolder);
            if (!Directory.Exists(root)) return result;
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var module = Path.GetFileName(dir);
                if (!SqlWikiLayout.IsModuleName(module)) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*.md"))
                {
                    QueryDocument? doc = null;
                    try { doc = QueryDocumentFormat.Read(File.ReadAllText(file)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    DateTime modified;
                    try { modified = File.GetLastWriteTime(file); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { modified = DateTime.MinValue; }
                    result.Add(new WikiQueryItem(SqlWikiLayout.QueryRelativePath(module, Path.GetFileName(file)), module, doc, modified));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return [.. result.OrderByDescending(i => i.Modified).ThenBy(i => i.RelativePath, StringComparer.Ordinal)];
    }

    /// <summary><c>concepts/*.md</c>, <c>tables/*.md</c>. 개념 먼저, 각각 이름 순.</summary>
    public static IReadOnlyList<WikiPageItem> Pages(string sqlFolder)
    {
        var result = new List<WikiPageItem>();
        Add(result, sqlFolder, SqlWikiLayout.ConceptsFolder, WikiPageKind.Concept);
        Add(result, sqlFolder, SqlWikiLayout.TablesFolder, WikiPageKind.Table);
        return result;
    }

    private static void Add(List<WikiPageItem> result, string sqlFolder, string folder, WikiPageKind kind)
    {
        try
        {
            var dir = Path.Combine(sqlFolder, folder);
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir, "*.md").OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal))
            {
                var summary = "";
                try { summary = Summarize(File.ReadAllText(file)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                result.Add(new WikiPageItem(kind, Path.GetFileNameWithoutExtension(file), $"{folder}/{Path.GetFileName(file)}", summary));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string Summarize(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var i = 0;
        if (lines.Length > 0 && lines[0].TrimEnd() == "---")
        {
            var end = Array.FindIndex(lines, 1, l => l.TrimEnd() == "---");
            if (end > 0) i = end + 1;
        }

        for (; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.Length <= SummaryLength) return line;
            var cut = new System.Text.StringBuilder();
            var e = System.Globalization.StringInfo.GetTextElementEnumerator(line);
            for (var n = 0; n < SummaryLength && e.MoveNext(); n++) cut.Append(e.GetTextElement());
            return cut.ToString();
        }

        return "";
    }
}
