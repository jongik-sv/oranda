using System.Globalization;
using Oranda.App.Features.Localization;
using Oranda.App.Shell.Features;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;

namespace Oranda.App.Features.SchemaBrowser;

// SchemaBrowserViewModel 의 일부: 필터 적용과 찾을 곳(이름·주석·컬럼) 거르기(Tree.cs 에서 나눔, 동작 불변).
public sealed partial class SchemaBrowserViewModel
{
    partial void OnFilterTextChanged(string value) => ScheduleFilter();

    private void OnTypesChanged(object? sender, EventArgs e)
    {
        RememberTypes();
        ScheduleFilter();
    }

    partial void OnInvalidOnlyChanged(bool value)
    {
        _invalidByOwner.Clear(); // 켜고 끌 때는 INVALID 목록을 서버에서 새로 읽는다
        ScheduleFilter();
    }

    partial void OnFavoritesOnlyChanged(bool value) => ScheduleFilter();

    private void ScheduleFilter()
    {
        if (_suppressFilterSchedule)
        {
            return;
        }

        _debounce?.Cancel();
        if (DebounceMilliseconds <= 0)
        {
            _ = ApplyFilterCoreAsync(_filter.InvalidOnly == InvalidOnly, default);
            return;
        }

        var cts = _debounce = new CancellationTokenSource();
        _ = DelayedApplyAsync(cts.Token);
    }

    private async Task DelayedApplyAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(DebounceMilliseconds, ct);
            await ApplyFilterCoreAsync(_filter.InvalidOnly == InvalidOnly, ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private SchemaFilter BuildFilter() => new(FilterText, Types.SelectedTypes, InvalidOnly, FavoritesOnly, FilterScope);

    /// <summary>필터를 적용한다: 이미 불러온 스키마 노드를 비우고 펼쳐 있던 것만 다시 읽는다.</summary>
    public Task ApplyFilterAsync(CancellationToken ct = default) => ApplyFilterCoreAsync(reuseInvalid: false, ct);

    /// <param name="reuseInvalid">참이면 앞서 읽은 INVALID 목록을 다시 쓴다(이름·유형 거르기만 바뀐 때: 서버를 한 번 덜 부른다).</param>
    private async Task ApplyFilterCoreAsync(bool reuseInvalid, CancellationToken ct)
    {
        _filter = BuildFilter();
        _reuseInvalid = reuseInvalid;
        var gen = Interlocked.Increment(ref _generation);
        var reload = new List<SchemaNode>();

        // 다시 읽어도 펼쳐 둔 범주와 고른 객체는 그대로 둔다(컴파일·DDL 뒤 트리가 접히지 않게).
        var openCategories = new Dictionary<SchemaNode, HashSet<string>>();
        var selectedKey = SelectedNode?.Ref is { } picked ? SchemaSql.FavoriteKey(picked) : null;
        foreach (var root in Roots.Where(r => r.Kind == SchemaNodeKind.Schema))
        {
            if (root.Loaded || root.IsExpanded)
            {
                reload.Add(root);
                openCategories[root] = root.Children
                    .Where(c => c.Kind == SchemaNodeKind.Category && c.IsExpanded && c.CategoryType is not null)
                    .Select(c => c.CategoryType!)
                    .ToHashSet(StringComparer.Ordinal);
                // 읽는 동안 옛 트리를 그대로 둔다: 지우고 「…」 를 보였다가 다시 짓는 깜박임·접힘·스크롤 튐을 없앤다.
                // 새 결과는 LoadSchemaAsync 가 한 번에 바꿔 끼운다.
                root.Loaded = false;
                continue;
            }

            root.ResetChildren();
        }

        foreach (var n in reload)
        {
            if (gen != _generation)
            {
                return;
            }

            await ExpandAsync(n, ct);
            foreach (var cat in n.Children.Where(c => c.Kind == SchemaNodeKind.Category && c.CategoryType is { } t && openCategories[n].Contains(t)).ToList())
            {
                await ExpandAsync(cat, ct);
                cat.IsExpandedSilently = true;
                if (selectedKey is not null
                    && cat.Children.FirstOrDefault(c => c.Ref is { } r && SchemaSql.FavoriteKey(r) == selectedKey) is { } again)
                {
                    SelectedNode = again;
                }
            }
        }
    }

    /// <summary>
    /// 찾을 곳에 따라 거른다: 이름(모든 유형) 또는 표·뷰의 테이블 명·컬럼명·컬럼 comment 중 하나라도 맞으면 남긴다.
    /// 이름·컬럼명은 서버 이름 조건과 같은 뜻(대소문자 구분, 입력은 대문자로)이고 주석은 대소문자를 가리지 않는다.
    /// </summary>
    internal static IReadOnlyList<DbObjectRef> MatchBeyondNames(IReadOnlyList<DbObjectRef> objects, string namePattern, SchemaSearchScope scope,
        IReadOnlyDictionary<string, string>? tableComments, IReadOnlyList<ColumnText>? columns)
    {
        var name = CachedMetadataProvider.LikeToRegex(namePattern);
        var text = CachedMetadataProvider.LikeToRegex(namePattern, ignoreCase: true);
        var tables = new HashSet<string>(StringComparer.Ordinal);
        if (scope.HasFlag(SchemaSearchScope.TableComment) && tableComments is not null)
        {
            tables.UnionWith(tableComments.Where(c => text.IsMatch(c.Value)).Select(c => c.Key));
        }

        if (columns is not null)
        {
            var byName = scope.HasFlag(SchemaSearchScope.ColumnName);
            var byComment = scope.HasFlag(SchemaSearchScope.ColumnComment);
            tables.UnionWith(columns
                .Where(c => (byName && name.IsMatch(c.Column)) || (byComment && c.Comment is { } cm && text.IsMatch(cm)))
                .Select(c => c.Table));
        }

        var byObjectName = scope.HasFlag(SchemaSearchScope.Name);
        return [.. objects.Where(o => (byObjectName && name.IsMatch(o.Name)) || (SchemaNode.IsTableLike(o.ObjectType) && tables.Contains(o.Name)))];
    }

    /// <summary>필터를 모두(빠른 필터·저장 필터) 풀고 바로 적용한다(입력 지연 타이머는 쓰지 않는다 — 다시 읽기가 겹치지 않게).</summary>
    private async Task ClearFilterAsync(CancellationToken ct)
    {
        _suppressFilterSchedule = true;
        try
        {
            FilterText = string.Empty;
            Types.Reset();
            InvalidOnly = false;
            FavoritesOnly = false;
        }
        finally
        {
            _suppressFilterSchedule = false;
        }

        _debounce?.Cancel();
        if (ActiveSavedFilter is not null)
        {
            await SelectSavedFilterAsync(null, ct); // 숨겼던 스키마를 되살리고 다시 거른다
        }
        else
        {
            await ApplyFilterAsync(ct);
        }
    }
}
