namespace Oranda.App.Features.ConnectionManager;

/// <summary>라벨 색 견본 하나(이름 + <c>#RRGGBB</c>).</summary>
public sealed record LabelColorPreset(string Name, string Hex)
{
    /// <summary>풍선 도움말·낭독기 이름.</summary>
    public string Tip => $"{Name} {Hex}";
}

/// <summary>콤보 상자 한 줄(값 + 글자).</summary>
public sealed record ChoiceItem<T>(T Value, string Label)
{
    public override string ToString() => Label;
}
