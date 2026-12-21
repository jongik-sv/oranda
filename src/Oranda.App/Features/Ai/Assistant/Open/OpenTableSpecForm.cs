using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.TableSpec;
using Oranda.App.Shell;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Sessions;
using Oranda.Core.Transfer;

namespace Oranda.App.Features.Ai.Assistant.Open;

/// <summary>
/// <c>open_with</c> form <c>table_spec</c>(기능 3 「TB_ 테이블 컬럼 주석 전부 엑셀로」): 테이블 정의서 화면을 소유자·이름 패턴·뺄 컬럼·형태로 채워 연다.
/// 파일은 사람이 화면의 「정의서 만들기…」 로 저장할 곳을 골라 쓴다(이 도구는 경로를 정하지 않는다). 메타데이터만 읽는다(바탕 명령 등급 = 바로).
/// 컬럼 주석 목록이면 이 대화 접속의 허용 수준이 Metadata 이상일 때 서로 다른 주석을 돌려주어(쪽 나눔) AI 가 띄어쓰기를 고칠 수 있게 하고,
/// 같은 값으로 다시 부르며 준 고침(<c>comment_fixes</c>)은 공백만 다를 때만 받아 그 화면에 넣는다.
/// </summary>
internal sealed class OpenTableSpecForm(IServiceProvider services) : IOpenWithForm
{
    public const string CommandId = "oranda.tools.tableSpec";

    /// <summary>한 번에 돌려주는 주석 수.</summary>
    internal const int CommentPage = 300;

    public string Form => AssistantOpenForms.TableSpec;

    public IReadOnlySet<string> Fields { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        AssistantOpenFields.Owners, AssistantOpenFields.NamePattern, AssistantOpenFields.ExcludeColumns, AssistantOpenFields.Layout,
        AssistantOpenFields.MergeSame, AssistantOpenFields.CommentFixes, AssistantOpenFields.CommentOffset, AssistantOpenFields.Format,
    };

    /// <summary>시험용: 세션·문서 탭을 다루는 길.</summary>
    internal ITableSpecDesk Desk { get; init; } = new AppTableSpecDesk(services);

    public async Task<AgentToolOutput> OpenAsync(OpenWithCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var session = call.Session;
        var profile = session.Profile;
        var layout = call.Text(AssistantOpenFields.Layout) is "columns" ? TableSpecLayout.Columns : TableSpecLayout.Tables;
        var owners = call.Texts(AssistantOpenFields.Owners).Select(o => o.Trim('"').ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToList();
        // SQL LIKE 이스케이프(TB\_%)로 준 패턴도 받는다: Oranda 패턴에서 _ 는 이미 글자 그대로다.
        var pattern = call.Text(AssistantOpenFields.NamePattern)?.Replace("\\_", "_", StringComparison.Ordinal).Replace("\\%", "%", StringComparison.Ordinal) ?? string.Empty;
        var exclude = call.Texts(AssistantOpenFields.ExcludeColumns);
        var merge = call.Flag(AssistantOpenFields.MergeSame, true);
        var offset = call.Number(AssistantOpenFields.CommentOffset, 0, min: 0);
        var fixes = Fixes(call.Args);
        var format = call.Text(AssistantOpenFields.Format) switch
        {
            null or "xlsx" => TableSpecFormat.Xlsx,
            "md" => TableSpecFormat.Markdown,
            "html" => TableSpecFormat.Html,
            _ => throw new AppToolArgumentException(AssistantOpenFields.Format, "must be one of: xlsx, md, html"),
        };

        if (layout != TableSpecLayout.Columns && (fixes.Count > 0 || call.Args.ContainsKey(AssistantOpenFields.CommentOffset) || call.Args.ContainsKey(AssistantOpenFields.ExcludeColumns) || call.Args.ContainsKey(AssistantOpenFields.MergeSame)))
        {
            return AppToolOutputs.Deny(AgentErrorCodes.InvalidArguments,
                "exclude_columns, merge_same, comment_fixes and comment_offset need layout columns.");
        }

        if (Desk.SessionOf(profile.Id) is not { } db)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.Connection,
                $"Not opened: connection \"{profile.Name}\" is not open in Oranda. Ask the user to connect it first.");
        }

        var key = string.Join('|', profile.Id, string.Join(',', owners), pattern, string.Join(',', exclude), layout, merge);
        var (vm, reused) = Desk.FindOrOpen(key, db, layout);
        vm.Owner = owners.Count > 0 ? string.Join(", ", owners) : vm.Owner;
        vm.NameText = pattern;
        vm.ExcludeText = string.Join(", ", exclude);
        vm.MergeSame = merge;
        vm.Layout = TableSpecViewModel.Layouts.First(l => l.Layout == layout);
        vm.Format = TableSpecViewModel.Formats.First(f => f.Format == format);

        var result = new JsonObject
        {
            ["title"] = OpenWithResults.Describe(services, CommandId, OpenWithText.TableSpecTitle).Title,
            ["reused_window"] = reused,
            ["owners"] = new JsonArray([.. vm.Owners.Select(o => (JsonNode)o)]),
            ["next"] = "The user must press 「정의서 만들기…」 in the window and choose where to save; tell them so. Do not say that a file was written.",
        };

        if (layout != TableSpecLayout.Columns)
        {
            return OpenWithResults.Ok(Form, AssistantStatus.Done, result);
        }

        // 컬럼 주석: 이 접속의 허용 수준이 메타데이터 이상일 때만 AI 로 보낸다(화면은 수준과 상관없이 채운다).
        if (OpenWithRules.LevelOf(session, profile) < AiAccessLevel.Metadata)
        {
            result["comments_withheld"] = "The AI access level of this connection is below Metadata, so the comments were not listed and comment_fixes cannot be used.";
            return OpenWithResults.Ok(Form, AssistantStatus.Done, result);
        }

        var rows = await vm.BuildColumnRowsAsync(ct).ConfigureAwait(true);
        var comments = ColumnCommentList.DistinctComments(rows);
        if (fixes.Count > 0)
        {
            var checkedFixes = ColumnCommentList.CheckFixes(fixes, comments.ToHashSet(StringComparer.Ordinal));
            vm.AddCommentFixes(checkedFixes.Accepted);
            result["fixes_accepted"] = checkedFixes.Accepted.Count;
            if (checkedFixes.NotSpacingOnly.Count > 0)
            {
                result["fixes_refused_not_spacing_only"] = new JsonArray([.. checkedFixes.NotSpacingOnly.Take(50).Select(c => (JsonNode)c)]);
            }

            if (checkedFixes.Unknown.Count > 0)
            {
                result["fixes_refused_unknown_comment"] = new JsonArray([.. checkedFixes.Unknown.Take(50).Select(c => (JsonNode)c)]);
            }
        }

        vm.ShowPreview(rows);
        var tables = rows.SelectMany(r => r.Tables).Distinct(StringComparer.Ordinal).Count();
        result["rows"] = rows.Count;
        result["tables"] = tables;
        result["fixes_total"] = vm.CommentFixes.Count;
        result["total_comments"] = comments.Count;
        result["comment_offset"] = offset;
        result["comments"] = new JsonArray([.. comments.Skip(offset).Take(CommentPage).Select(c => (JsonNode)c)]);
        if (offset + CommentPage < comments.Count)
        {
            result["next_comment_offset"] = offset + CommentPage;
        }

        if (rows.Count == 0)
        {
            result["note"] = "No column matched: check owners, name_pattern and exclude_columns.";
        }

        // 행 값이 아니라 메타데이터다(감사의 rows= 는 목록 줄 수).
        return OpenWithResults.Ok(Form, AssistantStatus.Done, result, rows.Count);
    }

    /// <summary><c>comment_fixes</c>: <c>{comment, fixed}</c> 목록. 게이트는 배열 안 객체 모양을 보지 않으므로 여기서 본다.</summary>
    private static List<(string Comment, string Fixed)> Fixes(JsonObject args)
    {
        if (!args.TryGetPropertyValue(AssistantOpenFields.CommentFixes, out var node) || node is null)
        {
            return [];
        }

        if (node is not JsonArray array)
        {
            throw new AppToolArgumentException(AssistantOpenFields.CommentFixes, "must be an array of {comment, fixed} objects");
        }

        var list = new List<(string, string)>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonObject pair
                || pair.Any(p => p.Key is not ("comment" or "fixed"))
                || pair["comment"] is not JsonValue c || !c.TryGetValue<string>(out var comment)
                || pair["fixed"] is not JsonValue f || !f.TryGetValue<string>(out var fixedText))
            {
                throw new AppToolArgumentException(AssistantOpenFields.CommentFixes, "must contain objects with the string fields comment and fixed only");
            }

            list.Add((comment, fixedText));
        }

        return list;
    }
}

/// <summary>정의서 화면을 다루는 길. UI 스레드에서 부른다.</summary>
internal interface ITableSpecDesk
{
    /// <summary>그 접속의 열린 작업 세션. 없으면 null.</summary>
    ISession? SessionOf(Guid profileId);

    /// <summary>같은 열쇠로 AI 가 연 화면이 아직 열려 있으면 그것(앞으로), 아니면 새로 연다.</summary>
    (TableSpecViewModel ViewModel, bool Reused) FindOrOpen(string key, ISession session, TableSpecLayout layout);
}

/// <summary>앱의 문서 탭.</summary>
internal sealed class AppTableSpecDesk(IServiceProvider services) : ITableSpecDesk
{
    public ISession? SessionOf(Guid profileId) => SessionRouter.ForProfile(services, profileId) is { } s && s.Profile.Id == profileId ? s : null;

    public (TableSpecViewModel ViewModel, bool Reused) FindOrOpen(string key, ISession session, TableSpecLayout layout)
    {
        var docking = (services.GetService(typeof(IShellUi)) as IShellUi)?.Docking;
        if (docking?.Documents.FirstOrDefault(d => d.Panel is TableSpecViewModel { AiKey: { } k } && k == key) is { } open)
        {
            docking.Activate(open);
            var found = (TableSpecViewModel)open.Panel;
            found.Attach(session);
            return (found, true);
        }

        var vm = new TableSpecViewModel(services) { AiKey = key };
        vm.Attach(session);
        var title = TableSpecText.L(layout == TableSpecLayout.Columns ? TableSpecText.ColumnListTitle : OpenWithText.TableSpecTitle);
        docking?.OpenDocument(TableSpecCommandHandler.PanelId, vm, title);
        return (vm, false);
    }
}
