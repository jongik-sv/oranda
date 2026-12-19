using System.IO;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>SQL 위키 준비 창: 쪽마다의 검사와, 결과를 만드는 도움(업무 이름·홈·모듈 읽기).</summary>
public sealed partial class SqlWikiSetupViewModel
{
    // ---- 검사 --------------------------------------------------------------------------------

    private void Recompute()
    {
        var error = Page == 1 ? Page1Error(out var ok) : Page2Error(out ok);
        Error = error;
        CanNext = ok;
    }

    private string Page1Error(out bool ok)
    {
        ok = false;
        if (Mode == SqlWikiSetupMode.Connect)
        {
            if (ConnectFolder is null)
            {
                return string.Empty;
            }

            if (_connectState is SqlWikiHomeState.Ready or SqlWikiHomeState.Partial)
            {
                ok = true;
                return string.Empty;
            }

            return WikiText.L(SetupText.NotFound);
        }

        if (WikiNames.Clean(AreaName) is not { } name)
        {
            return string.Empty;
        }

        if (name.Length > MaxAreaNameLength)
        {
            return WikiText.F(SetupText.NameTooLong, MaxAreaNameLength);
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/', StringComparison.Ordinal) || name.Contains('\\', StringComparison.Ordinal) || name is "." or "..")
        {
            return WikiText.L(SetupText.NameBadChars);
        }

        if (_wiki.Areas.Any(a => string.Equals(a.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
        {
            return WikiText.L(SetupText.NameTaken);
        }

        if (string.IsNullOrWhiteSpace(Home))
        {
            return WikiText.L(SetupText.HomeEmpty);
        }

        if (!Path.IsPathFullyQualified(Home.Trim()))
        {
            return WikiText.L(SetupText.HomeNotRooted);
        }

        if (OverlapsSource(Home.Trim()))
        {
            return WikiText.L(SetupText.SourceOverlap); // 「이미 위키」 보다 먼저: 「있는 위키 연결」 로 가도 다시 이리로 온다
        }

        var state = SqlWikiLayout.Probe(Home.Trim());
        if (state == SqlWikiHomeState.Ready || (state == SqlWikiHomeState.Partial && HasEntries(Path.Combine(Home.Trim(), SqlWikiLayout.FolderName))))
        {
            return WikiText.L(SetupText.AlreadyWiki);
        }

        ok = true;
        return string.Empty;
    }

    private string Page2Error(out bool ok)
    {
        var bad = SplitModules(ModulesText).FirstOrDefault(m => !SqlWikiLayout.IsModuleName(m)); // 설정 파일을 읽을 때와 같은 규칙(맞지 않는 모듈은 읽을 때 빠진다)
        ok = bad is null;
        return bad is null ? string.Empty : WikiText.F(SetupText.ModuleBad, bad);
    }

    // ---- 도움 --------------------------------------------------------------------------------

    private SqlWikiSetup BuildSetup() => new(
        ResolveAreaName(),
        Mode == SqlWikiSetupMode.Connect && ConnectFolder is { } connect ? connect : Home,
        WikiAgentKind.ClaudeCode, // 실행 AI 는 늘 Claude Code(지금 위키 실행은 Codex 스킬을 고를 수 없다, 조정 결정 2026-12-15). 스킬은 두 AI 용으로 다 만든다.
        QuestionMode,
        Db,
        SplitModules(ModulesText),
        SelectedMainWiki.Folder,
        TimeoutSeconds,
        string.IsNullOrWhiteSpace(Rules) ? null : Rules.Trim());

    private string ResolveAreaName() =>
        Mode == SqlWikiSetupMode.Connect && ConnectFolder is { } home ? ConnectArea(home).Name : WikiNames.Clean(AreaName) ?? string.Empty;

    /// <summary>
    /// 연결할 업무: 같은 홈의 업무가 이미 있으면 그 id·이름. 아니면 <c>oranda-wiki.json</c> 의 업무 이름(없으면 폴더 이름)으로 새 업무를 만들고,
    /// 다른 업무와 이름이 겹치면 뒤에 번호를 붙인다.
    /// </summary>
    private SqlWikiArea ConnectArea(string home)
    {
        if (_wiki.Areas.FirstOrDefault(a => WikiNames.SameFolder(a.Home, home)) is { } known)
        {
            return known with { Home = home };
        }

        var wanted = ReadConfigArea(home) ?? WikiNames.FolderName(home);
        if (wanted.Length > MaxAreaNameLength)
        {
            wanted = wanted[..MaxAreaNameLength].TrimEnd();
        }

        var name = wanted;
        for (var n = 2; _wiki.Areas.Any(a => string.Equals(a.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)); n++)
        {
            name = $"{wanted} ({n})";
        }

        _connectAreaId ??= Guid.NewGuid();
        return new SqlWikiArea(_connectAreaId.Value, name, home);
    }

    private static string? ReadConfigArea(string home)
    {
        try
        {
            var path = Path.Combine(home, SqlWikiLayout.FolderName, SqlWikiLayout.ConfigFile);
            return File.Exists(path) && SqlWikiConfig.Read(File.ReadAllText(path)) is { } config ? WikiNames.Clean(config.Area) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string ResolveHome(string picked) => SqlWikiLayout.ResolveHome(picked);

    private static IReadOnlyList<string> SplitModules(string text) =>
        [.. text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal)];

    private static bool HasEntries(string folder)
    {
        try
        {
            return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static int CountMarkdown(string home, string folder)
    {
        try
        {
            var path = Path.Combine(home, SqlWikiLayout.FolderName, folder);
            return Directory.Exists(path) ? Directory.EnumerateFiles(path, "*.md", SearchOption.AllDirectories).Count() : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
