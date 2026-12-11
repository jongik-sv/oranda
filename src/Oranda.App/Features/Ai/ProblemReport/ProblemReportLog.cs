using System.Text;
using Oranda.App.Shell;

namespace Oranda.App.Features.Ai.ProblemReport;

/// <summary>
/// 오늘 앱 로그(<see cref="TraceLog.FilePath"/>, <c>logs/oranda-yyyyMMdd.log</c>)에서 보고서에 넣을 줄을 고른다: <c>[wiki]</c> 가 든 항목과 오류·경고 항목.
/// 추적 기록의 항목은 머리 줄(<c>Oranda.App Error: 0 : …</c>) 뒤에 들여 쓴 줄(<c>DateTime=…</c>·스택)이 붙으므로 항목 단위로 고른다.
/// 앱이 쓰는 중인 파일이라 함께 쓰기를 허용해 연다. 가리기는 보고서를 만들 때 한다(<see cref="ProblemReportScrubber"/>).
/// </summary>
public static class ProblemReportLog
{
    /// <summary>넣는 최대 줄 수(넘으면 끝쪽을 남긴다).</summary>
    public const int MaxLines = 3000;

    /// <summary>읽는 끝쪽 최대 크기(바이트).</summary>
    public const long MaxBytes = 8L * 1024 * 1024;

    /// <summary>오늘 로그에서 고른 줄. 파일이 없거나 읽지 못하면 null.</summary>
    public static IReadOnlyList<string>? ReadToday(string? path = null)
    {
        path ??= TraceLog.FilePath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxBytes)
            {
                stream.Seek(-MaxBytes, SeekOrigin.End);
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            return Filter(reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>항목(머리 줄 + 들여 쓴 줄) 가운데 <c>[wiki]</c> 가 들었거나 오류·경고인 것만 남긴다.</summary>
    public static IReadOnlyList<string> Filter(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var kept = new List<string>();
        var entry = new List<string>();
        foreach (var line in lines)
        {
            if (line.Length > 0 && char.IsWhiteSpace(line[0]) && entry.Count > 0)
            {
                entry.Add(line); // 앞 항목에 붙은 줄(DateTime=…·스택)
                continue;
            }

            Flush();
            if (line.Length > 0)
            {
                entry.Add(line);
            }
        }

        Flush();
        return kept.Count <= MaxLines ? kept : kept[^MaxLines..];

        void Flush()
        {
            if (entry.Count > 0 && Wanted(entry))
            {
                kept.AddRange(entry);
            }

            entry.Clear();
        }
    }

    private static bool Wanted(List<string> entry) =>
        entry.Exists(l => l.Contains("[wiki]", StringComparison.Ordinal))
        || entry[0].Contains(" Error:", StringComparison.Ordinal)
        || entry[0].Contains(" Warning:", StringComparison.Ordinal)
        || entry[0].Contains(" Critical:", StringComparison.Ordinal);
}
