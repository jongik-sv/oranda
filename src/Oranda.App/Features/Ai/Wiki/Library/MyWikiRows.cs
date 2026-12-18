using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Library;

/// <summary>상태 거르기.</summary>
public enum MyWikiStatusFilter
{
    All,
    Personal,
    PendingReview,
    Shared,
    Merged,
    Unreadable,
}

/// <summary>업무 고르기 한 줄. 폴더가 없으면 이름 뒤에 「(찾을 수 없음)」.</summary>
public sealed record MyWikiAreaChoice(SqlWikiArea Area, bool Ready)
{
    public string Label => Ready ? Area.Name : WikiText.F(LibraryText.AreaNotFound, Area.Name);
}

/// <summary>모듈 거르기 한 줄. <see cref="Module"/> 이 null 이면 「전체」.</summary>
public sealed record MyWikiModuleChoice(string? Module, string Label);

/// <summary>상태 거르기 한 줄.</summary>
public sealed record MyWikiStatusChoice(MyWikiStatusFilter Filter, string Label);

/// <summary>쿼리 목록 한 줄. 체크는 「개인」(읽을 수 있는) 쿼리에서만 켤 수 있다(검토 대기·올림·반영됨은 팀에 올릴 수 없다).</summary>
public sealed partial class MyWikiQueryRow : ObservableObject
{
    internal MyWikiQueryRow(WikiQueryItem item)
    {
        Item = item;
        var doc = item.Document;
        Question = doc?.Question ?? Path.GetFileName(item.RelativePath);
        Module = item.Module;
        TablesText = doc is null || doc.Tables.Count == 0 ? ""
            : doc.Tables.Count == 1 ? doc.Tables[0]
            : WikiText.F(LibraryText.TablesMore, doc.Tables[0], doc.Tables.Count - 1);
        CreatedText = doc is not null
            ? doc.Created.ToString("MM-dd", CultureInfo.InvariantCulture)
            : item.Modified == DateTime.MinValue ? "" : item.Modified.ToString("MM-dd", CultureInfo.InvariantCulture);
        StatusText = doc?.Status switch
        {
            QueryStatus.Personal => LibraryLabels.StatusPersonal,
            QueryStatus.PendingReview => WikiText.L(LibraryText.StatusPending),
            QueryStatus.Shared => LibraryLabels.StatusShared,
            QueryStatus.Merged => WikiText.L(LibraryText.StatusMerged),
            _ => WikiText.L(LibraryText.StatusUnreadable),
        };
    }

    public WikiQueryItem Item { get; }

    public string RelativePath => Item.RelativePath;

    public QueryDocument? Document => Item.Document;

    public string Question { get; }

    public string Module { get; }

    /// <summary>첫 테이블 + 「외 n」.</summary>
    public string TablesText { get; }

    /// <summary>등록일 MM-dd(읽을 수 없으면 파일 수정일).</summary>
    public string CreatedText { get; }

    public string StatusText { get; }

    public bool IsReadable => Document is not null;

    public bool IsPersonal => Document?.Status == QueryStatus.Personal;

    public bool IsPending => Document?.Status == QueryStatus.PendingReview;

    public bool IsShared => Document?.Status == QueryStatus.Shared;

    public bool IsMerged => Document?.Status == QueryStatus.Merged;

    public bool IsUnreadable => Document is null;

    /// <summary>체크 상자를 켤 수 있다(개인 쿼리만).</summary>
    public bool CanCheck => IsPersonal;

    /// <summary>팀에 올릴 쿼리로 골랐다. 고를 수 없는 줄은 늘 false.</summary>
    [ObservableProperty]
    private bool _isChecked;

    internal Action? CheckedChanged { get; set; }

    partial void OnIsCheckedChanged(bool value)
    {
        if (value && !CanCheck)
        {
            IsChecked = false;
            return;
        }

        CheckedChanged?.Invoke();
    }

    internal bool Matches(string search) =>
        search.Length == 0
        || Question.Contains(search, StringComparison.OrdinalIgnoreCase)
        || Module.Contains(search, StringComparison.OrdinalIgnoreCase)
        || (Document?.Tables.Any(t => t.Contains(search, StringComparison.OrdinalIgnoreCase)) ?? false);

    internal bool Matches(MyWikiStatusFilter filter) => filter switch
    {
        MyWikiStatusFilter.Personal => IsPersonal,
        MyWikiStatusFilter.PendingReview => IsPending,
        MyWikiStatusFilter.Shared => IsShared,
        MyWikiStatusFilter.Merged => IsMerged,
        MyWikiStatusFilter.Unreadable => IsUnreadable,
        _ => true,
    };
}

/// <summary>위키 페이지(개념·테이블) 한 줄.</summary>
public sealed record MyWikiPageRow(WikiPageItem Item)
{
    public string KindText => Item.Kind == WikiPageKind.Concept ? LibraryLabels.KindConcept : WikiText.L(LibraryText.KindTable);

    public string Name => Item.Name;

    public string Summary => Item.Summary;

    public string RelativePath => Item.RelativePath;
}
