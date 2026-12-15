using System.Globalization;
using System.Text;

namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>질문에서 등록 파일 이름(슬러그)을 만든다.</summary>
public static class QuerySlug
{
    private const string Forbidden = "\\/:*?\"<>|";

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>질문 앞 <paramref name="maxLength"/> 글자(텍스트 요소 단위)로 슬러그를 만든다.</summary>
    public static string Make(string question, int maxLength = 30)
    {
        var sb = new StringBuilder();
        foreach (var ch in question ?? "")
        {
            if (char.IsWhiteSpace(ch)) { AppendDash(sb); continue; }
            if (char.IsControl(ch) || Forbidden.Contains(ch)) continue;
            sb.Append(ch);
        }

        var cleaned = Trim(System.Text.RegularExpressions.Regex.Replace(sb.ToString(), "-{2,}", "-"));
        var cut = new StringBuilder();
        var e = StringInfo.GetTextElementEnumerator(cleaned);
        for (var n = 0; n < maxLength && e.MoveNext(); n++) cut.Append(e.GetTextElement());
        var slug = Trim(System.Text.RegularExpressions.Regex.Replace(cut.ToString(), "-{2,}", "-"));

        if (slug.Length == 0) return "query";
        var stem = slug.Split('.')[0];
        return Reserved.Contains(stem) ? slug + "-q" : slug;
    }

    /// <summary><paramref name="folder"/> 안에서 겹치지 않는 <c>slug.md</c>, <c>slug-2.md</c>… 를 돌려준다.</summary>
    public static string UniqueFileName(string folder, string slug)
    {
        var name = slug + ".md";
        for (var n = 2; File.Exists(Path.Combine(folder, name)); n++) name = $"{slug}-{n}.md";
        return name;
    }

    private static void AppendDash(StringBuilder sb)
    {
        if (sb.Length == 0 || sb[^1] != '-') sb.Append('-');
    }

    private static string Trim(string s) => s.Trim('-', '.');
}
