using System.IO;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Metadata;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>자동 등록 창: 문장마다 할 일(새 쿼리·바뀜·다시 생성·건너뜀)을 가르고 시작 전 안내를 보인다.</summary>
public sealed partial class WikiAutoRegisterViewModel
{
    /// <summary>화면 스레드 밖에서 읽은 업무 위키의 지금 모습.</summary>
    /// <param name="Registered">등록된 쿼리.</param>
    /// <param name="Missing">등록된 쿼리의 원본 파일 가운데 지금 없는 것.</param>
    /// <param name="Folders">전에 등록한 원본 폴더 가운데 지금 있는 것.</param>
    /// <param name="Leftovers">넣지 못하고 남은 쿼리.</param>
    private sealed record Snapshot(IReadOnlyList<RegisteredQuery> Registered, IReadOnlySet<string> Missing, IReadOnlyList<string> Folders, IReadOnlyList<string> Leftovers);

    /// <summary>
    /// 할 일을 다시 가른다(<see cref="QuerySourceMatch"/>). 조회가 아니면 「쿼리 아님」, 코드가 10줄 이하면 「10줄 이하 · 분석 안 함」, 업무 위키나 앞 문장에 같은 SQL 이 있으면 「이미 있음」
    /// (「이미 있는 쿼리도 다시 생성」 을 켰고 「검토 대기」 면 다시 생성), 등록한 뒤 원본이 바뀐 문장은 「바뀜」. 원본에서 없어진 등록 쿼리는 목록 끝에 알리기만 한다.
    /// 이미 저장한 문장은 그대로 둔다.
    /// </summary>
    private void Classify(Snapshot snapshot)
    {
        _snapshot = snapshot;
        _origins.Clear();
        Remove(i => i.IsGone);
        foreach (var item in Items.Where(i => !i.IsQuery))
        {
            item.Skip = WikiText.L(AutoRegisterText.SkipNotQuery);
        }

        var queries = Items.Where(i => i.IsQuery).ToList();
        var compared = QuerySourceMatch.Compare(
            [.. queries.Select(i => new SourceQuery(i.FilePath, i.Title, i.Key, i.BoundKey))],
            snapshot.Registered,
            _files.Keys,
            file => snapshot.Missing.Contains(file) && _folders.Any(f => IsUnder(file, QueryOrigin.Normal(f))));
        for (var i = 0; i < queries.Count; i++)
        {
            if (!queries[i].IsDone)
            {
                Classify(queries[i], compared.Items[i], snapshot);
            }
        }

        foreach (var gone in compared.Gone)
        {
            Items.Add(new WikiAutoRegisterItem(ShortPath(gone.Origin!.File), gone.Document.Question, isQuery: false, _production, title: gone.Origin.Title)
            {
                IsGone = true,
                Skip = WikiText.L(AutoRegisterText.SkipGone),
            });
        }

        Leftover = snapshot.Leftovers.Count;
        ShowPlan();
        StartCommand.NotifyCanExecuteChanged();
        ReadAgainCommand.NotifyCanExecuteChanged();
    }

    /// <summary>이 창에서 읽은 폴더 안의 파일이면 그 폴더 기준 경로, 아니면 전체 경로.</summary>
    private string ShortPath(string file) =>
        _folders.Select(QueryOrigin.Normal).Where(f => IsUnder(file, f)).MinBy(f => f.Length) is { } folder ? Path.GetRelativePath(folder, file).Replace('\\', '/') : file;

    private void Classify(WikiAutoRegisterItem item, SourceQueryMatch match, Snapshot snapshot)
    {
        switch (match)
        {
            case { State: SourceQueryState.Changed } when IsShort(item):
                item.Skip = ShortText;
                break;
            case { State: SourceQueryState.Changed, Registered: { } old }:
                item.Assign(WikiAutoRegisterAction.Update, old, WikiText.L(AutoRegisterText.PlanChanged));
                break;
            case { State: SourceQueryState.Same, Registered: { } old }:
                // 원본을 모르거나(옛 판에서 등록) 원본 파일이 옮겨졌다: 다음에 바뀐 것을 알아보게 지금 자리를 적는다.
                if (item.ToOrigin() is { } origin && (old.Origin is null || (old.Origin.File != origin.File && snapshot.Missing.Contains(old.Origin.File))))
                {
                    _origins[old.RelativePath] = origin;
                }

                if (Regenerate && old.Document.Status == QueryStatus.PendingReview && IsShort(item))
                {
                    item.Skip = ShortText;
                }
                else if (Regenerate && old.Document.Status == QueryStatus.PendingReview)
                {
                    item.Assign(WikiAutoRegisterAction.Regenerate, old, WikiText.L(AutoRegisterText.PlanRegenerate));
                }
                else
                {
                    item.Skip = WikiText.L(Regenerate ? AutoRegisterText.SkipReviewed : AutoRegisterText.SkipExisting);
                }

                break;
            case { State: SourceQueryState.Repeated }:
                item.Skip = WikiText.L(AutoRegisterText.SkipExisting);
                break;
            case var _ when IsShort(item): // 새 쿼리
                item.Skip = ShortText;
                break;
            default:
                item.Assign(WikiAutoRegisterAction.Register, null, "");
                break;
        }
    }

    /// <summary>코드가 <see cref="ShortMax"/> 줄 이하인 짧은 쿼리는 AI 로 분석하지 않는다(새로 등록·바뀜·다시 생성 모두). 원본 위치를 적는 일은 AI 를 쓰지 않으므로 그대로 한다.</summary>
    private bool IsShort(WikiAutoRegisterItem item) => SqlCodeLines.Count(item.Sql) <= ShortMax;

    private string ShortText => WikiText.F(AutoRegisterText.SkipShort, ShortMax);

    /// <summary>시작하기 전에 할 일을 보인다: 처리할 쿼리 수와 AI 실행 수, 이어서 정리할 쿼리 수. 아직 아무것도 없으면 무엇을 해야 하는지.</summary>
    private void ShowPlan()
    {
        if (IsBusy)
        {
            return;
        }

        var parts = new List<string>();
        if (Items.Count(i => i.IsPending) is var pending and > 0)
        {
            parts.Add(Work is { UsesAi: true }
                ? WikiText.F(AutoRegisterText.Plan, pending, pending + ((pending + ChunkSize - 1) / ChunkSize))
                : WikiText.F(AutoRegisterText.PlanNoAi, pending));
            var updates = Items.Count(i => i.IsPending && i.Action == WikiAutoRegisterAction.Update);
            var regenerates = Items.Count(i => i.IsPending && i.Action == WikiAutoRegisterAction.Regenerate);
            if (updates + regenerates > 0)
            {
                parts.Add(WikiText.F(AutoRegisterText.PlanKinds, pending - updates - regenerates, updates, regenerates));
            }
        }
        else if (_origins.Count > 0)
        {
            parts.Add(WikiText.F(AutoRegisterText.PlanOrigins, _origins.Count));
        }

        if (Leftover > 0)
        {
            parts.Add(WikiText.F(AutoRegisterText.PlanLeftover, Leftover));
        }

        if (parts.Count == 0 && Items.Count == 0)
        {
            parts.Add(WikiText.L(AutoRegisterText.PlanNothing));
        }

        Stage = _blocked ? "" : string.Join(" · ", parts);
    }

    /// <summary>업무 위키의 지금 모습을 읽는다(화면 스레드 밖에서). 읽지 못하거나 틀린 파일은 건너뛴다.</summary>
    private Snapshot TakeSnapshot()
    {
        var book = QueryOrigins.Read(Area.SqlFolder);
        List<RegisteredQuery> registered =
        [
            .. SqlWikiCatalog.Queries(Area.SqlFolder).Where(q => q.Document is not null).OrderBy(q => q.RelativePath, StringComparer.Ordinal)
                .Select(q => new RegisteredQuery(q.RelativePath, q.Document!, book.Queries.GetValueOrDefault(q.RelativePath))),
        ];
        var missing = registered.Select(r => r.Origin?.File).OfType<string>().Distinct(StringComparer.Ordinal).Where(f => !File.Exists(f)).ToHashSet(StringComparer.Ordinal);
        return new Snapshot(registered, missing, [.. book.Folders.Where(Directory.Exists)], Work is { } work && !_blocked ? work.Leftovers() : []);
    }
}
