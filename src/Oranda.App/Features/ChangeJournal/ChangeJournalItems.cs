using System.Globalization;
using Oranda.Core.Journal;

namespace Oranda.App.Features.ChangeJournal;

/// <summary>변경 일지 목록의 한 줄(화면용).</summary>
public sealed record JournalItem(JournalEntry Entry) : IJournalRow
{
    public long Id => Entry.Id;

    public DateTimeOffset At => Entry.CapturedAt;

    /// <summary>DDL 보관본은 영향 행·시점이 없다.</summary>
    public string RowsText => string.Empty;

    public string PointText => string.Empty;

    /// <summary>원복 스크립트 칸: 「DDL 보관」(보관 실패면 「보관 실패」).</summary>
    public string ScriptText => IsFailure ? "보관 실패" : "DDL 보관";

    public bool IsScriptWarning => false;

    public bool IsChild => false;

    public string ExpandGlyph => string.Empty;

    public string TimeText => Entry.CapturedAt.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public string ObjectText => $"{Entry.Owner}.{Entry.Name}";

    public string TypeText => Entry.ObjectType;

    public string CauseText => Entry.Cause == JournalCause.Ddl ? "DDL 실행" : "컴파일";

    public string ProfileName => Entry.ProfileName;

    /// <summary>보관 실패면 이유, 아니면 실행한 문장 요약.</summary>
    public string SummaryText => Entry.FailureReason is { } reason ? "보관 실패: " + reason : Entry.StatementSummary ?? string.Empty;

    public bool IsFailure => Entry.IsFailure;

    /// <summary>앞 아이콘 키: 보관 실패 = 오류, 컴파일 = 컴파일, DDL 실행 = SQL.</summary>
    public string IconKey => IsFailure ? "error" : Entry.Cause == JournalCause.Compile ? "compile" : "fileSql";
}

/// <summary>차이 보기 한 줄. <see cref="Kind"/> 은 <c>+</c>(새 쪽에만), <c>-</c>(옛 쪽에만), 공백(같음).</summary>
public sealed record DiffLine(string Text, char Kind)
{
    public bool IsAdded => Kind == '+';

    public bool IsRemoved => Kind == '-';
}
