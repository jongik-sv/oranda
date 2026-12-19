namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>「팀 위키」 고르기 한 줄.</summary>
/// <param name="Label">보이는 글(이름 · 폴더 (표시)).</param>
/// <param name="Folder">팀 위키 폴더.</param>
public sealed record TeamWikiChoice(string Label, string Folder)
{
    public override string ToString() => Label;
}

/// <summary>맞춤 방법 고르기 한 줄.</summary>
public sealed record TeamMethodChoice(TeamShareMethod Method, string Label, string Note)
{
    public override string ToString() => Label;
}

/// <summary>올릴 쿼리 한 줄: 질문 → 대상 경로(준비 전에는 기여 폴더).</summary>
public sealed record TeamShareRow(string Question, string Target);

/// <summary>팀 위키 검사 한 줄. 아이콘 대신 「통과/경고/오류」 글 표(테마 색).</summary>
public sealed record TeamCheckRow(string Level, string Badge, string Message, string? Query)
{
    public bool IsOk => Level == "ok";

    public bool IsWarn => Level == "warn";

    public bool IsError => !IsOk && !IsWarn;

    public bool HasQuery => !string.IsNullOrEmpty(Query);
}
