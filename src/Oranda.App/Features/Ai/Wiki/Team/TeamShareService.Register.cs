using System.IO;
using System.Text.Json;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Transfer.Copy.ExternalLoad;
using Oranda.Platform.Ai.Cli;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>팀에 올리기의 등록 명령 방법: 팀 위키가 정한 명령을 돌려 팀 형식으로 넣는다.</summary>
public sealed partial class TeamShareService
{
    // ---------- 등록 명령 ----------

    /// <summary>
    /// 팀 등록 명령: <c>&lt;명령…&gt; --author &lt;이름&gt; &lt;절대 경로.md&gt;…</c>, 작업 폴더 = worktree, 120초. 첫 마디가 저장소 상대 경로면 worktree 기준 절대 경로로,
    /// 이름만이면 PATH 에서 찾는다. 답(JSON)의 검사·대상 경로를 모은다. JSON 이 아니거나 사용 오류·실행 실패·시간 초과면 오류 검사 한 줄.
    /// </summary>
    private async Task RunRegisterAsync(
        IReadOnlyList<string> command,
        SqlWikiArea area,
        IReadOnlyList<WikiQueryItem> items,
        string author,
        string worktree,
        List<TeamCheck> checks,
        List<(string RelativePath, string TeamPath)> mapping,
        CancellationToken ct)
    {
        var exe = command[0];
        if ((exe.Contains('/', StringComparison.Ordinal) || exe.Contains('\\', StringComparison.Ordinal)) && !Path.IsPathRooted(exe))
        {
            exe = Path.GetFullPath(Path.Combine(worktree, exe.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
        }

        var sources = items.Select(i => SourcePath(area, i)).ToList();
        // 기여 폴더 검사와 같은 다듬은 이름(공백 → '-')을 넘긴다: 날 이름이면 등록 명령이 contrib/<날 이름>/ 에 써 기여 폴더 밖으로 거부된다.
        List<string> args = [.. command.Skip(1), "--author", TeamShareNames.AuthorSegment(author), .. sources];
        var env = new Dictionary<string, string?>();
        if (LoginShellPath.Current() is { } path)
        {
            env["PATH"] = path;
        }

        ExternalProcessResult result;
        try
        {
            result = await processes.RunAsync(new ExternalProcessStart(exe, args, worktree, env, null, RegisterLimit), ct).ConfigureAwait(false);
        }
        catch (ExternalProcessException ex)
        {
            // 명령을 띄우지 못했다(없음·권한·Windows 에서 sh 스크립트 등): 다른 방법으로 올릴 수 있다고 알린다.
            checks.Add(Error(WithHint(WikiText.F(TeamText.RegisterStartFailed, Scrub(ex.Message)))));
            return;
        }

        if (result.TimedOut)
        {
            checks.Add(Error(WikiText.L(TeamText.RegisterTimedOut)));
            return;
        }

        var lastError = Scrub(LastLine(result.StandardError));
        var json = ParseOutput(result.StandardOutput);
        if (json is null)
        {
            var detail = lastError ?? Scrub(LastLine(result.StandardOutput)) ?? WikiText.F(TeamText.RegisterFailed, result.ExitCode);
            var message = WikiText.F(TeamText.RegisterBadOutput, detail);
            checks.Add(Error(result.ExitCode is 126 or 127 ? WithHint(message) : message)); // 126·127: 셸이 명령을 찾지 못했거나 실행할 수 없다
            return;
        }

        bool? ok;
        using (json)
        {
            var root = json.RootElement;
            ok = root.TryGetProperty("ok", out var okValue) && okValue.ValueKind is JsonValueKind.True or JsonValueKind.False ? okValue.GetBoolean() : null;
            var usage = Str(root, "error");
            if (usage is { Length: > 0 })
            {
                checks.Add(Error(WikiText.F(TeamText.RegisterUsage, Scrub(usage))));
            }
            else if (!root.TryGetProperty("files", out var none) || none.ValueKind != JsonValueKind.Array)
            {
                // 사용 오류가 아닌데 files 가 없다: 어느 쿼리도 바꿨다는 답이 없다.
                checks.AddRange(items.Select(i => new TeamCheck("warn", WikiText.L(TeamText.RegisterMissingFile), i.RelativePath)));
            }

            if (root.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var file in files.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.Object))
                {
                    var source = Str(file, "source") ?? "";
                    var relative = MatchSource(source, area, items);
                    if (relative is not null)
                    {
                        seen.Add(relative);
                        var target = Str(file, "target") ?? "";
                        if (RepoPath(worktree, target) is { } teamPath)
                        {
                            mapping.Add((relative, teamPath));
                        }
                        else
                        {
                            checks.Add(new TeamCheck("warn", WikiText.F(TeamText.RegisterTargetOutside, Scrub(target)), relative));
                        }
                    }

                    if (file.TryGetProperty("checks", out var list) && list.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var check in list.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object))
                        {
                            var level = Str(check, "level") is "ok" or "warn" or "error" ? Str(check, "level")! : "warn";
                            checks.Add(new TeamCheck(level, Scrub(Str(check, "message")) ?? "", relative ?? (source.Length > 0 ? Scrub(source) : null)));
                        }
                    }
                }

                foreach (var item in items.Where(i => !seen.Contains(i.RelativePath)))
                {
                    checks.Add(new TeamCheck("warn", WikiText.L(TeamText.RegisterMissingFile), item.RelativePath));
                }
            }
        }

        if ((result.ExitCode != 0 || ok == false) && !checks.Any(c => c.Level == "error"))
        {
            checks.Add(Error(lastError is null ? WikiText.F(TeamText.RegisterFailed, result.ExitCode) : WikiText.F(TeamText.RegisterFailedWith, lastError)));
        }
    }

    /// <summary>등록 명령 답: stdout 전체가 JSON 객체면 그것, 아니면 <c>{</c> 로 시작하는 마지막 줄(앞에 다른 출력이 섞인 경우). 못 읽으면 null.</summary>
    private static JsonDocument? ParseOutput(string? stdout)
    {
        var text = (stdout ?? "").Trim();
        var candidates = new List<string> { text };
        var last = text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith('{'));
        if (last is not null && last != text)
        {
            candidates.Add(last);
        }

        foreach (var candidate in candidates.Where(c => c.StartsWith('{')))
        {
            try
            {
                var doc = JsonDocument.Parse(candidate);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    return doc;
                }

                doc.Dispose();
            }
            catch (JsonException)
            {
            }
        }

        return null;
    }

    /// <summary>화면에 보일 명령 출력에서 주소의 <c>사용자:비밀번호@</c> 를 지운다(<see cref="TeamShareNames.ScrubText"/>).</summary>
    private static string? Scrub(string? text) => text is null ? null : TeamShareNames.ScrubText(text);

    private static string WithHint(string message) => message + " " + WikiText.L(TeamText.RegisterOtherMethods);

    /// <summary>등록 명령 답의 <c>source</c>(보낸 절대 경로, 또는 <c>queries/…</c>)에 맞는 개인 쿼리 상대 경로.</summary>
    private static string? MatchSource(string source, SqlWikiArea area, IReadOnlyList<WikiQueryItem> items)
    {
        if (source.Length == 0)
        {
            return null;
        }

        if (!Path.IsPathRooted(source))
        {
            var relative = Clean(source);
            return items.FirstOrDefault(i => string.Equals(i.RelativePath, relative, StringComparison.Ordinal))?.RelativePath;
        }

        var wanted = Comparable(source);
        return items.FirstOrDefault(i => string.Equals(Comparable(SourcePath(area, i)), wanted, PathComparison))?.RelativePath;
    }
}
