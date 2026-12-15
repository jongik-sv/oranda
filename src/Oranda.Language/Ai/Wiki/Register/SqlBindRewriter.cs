using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Language.Ai.Wiki.Register;

/// <summary>고른 리터럴을 <c>:이름</c> 바인드로 바꾸고 바인드 목록(값 없음)을 만든다. 바꿀 수 없는 리터럴(<see cref="SqlValueFinding.Bindable"/> 거짓, 기간)은 골라도 그대로 둔다.</summary>
public static class SqlBindRewriter
{
    public static (string Sql, IReadOnlyList<QueryBind> Binds) Apply(
        string sql, IReadOnlyList<SqlValueFinding> chosen, IReadOnlyList<string> names)
    {
        if (chosen.Count != names.Count) throw new ArgumentException("chosen 과 names 의 개수가 다르다.", nameof(names));

        var binds = new List<QueryBind>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in SqlValueScanner.Scan(sql, false).ExistingBinds)
            if (seen.Add(e)) binds.Add(new QueryBind(e, "VARCHAR2"));

        var bindable = Enumerable.Range(0, chosen.Count).Where(i => chosen[i].Bindable).ToList();
        var result = sql;
        foreach (var i in bindable.OrderByDescending(i => chosen[i].Start))
            result = result.Remove(chosen[i].Start, chosen[i].Length).Insert(chosen[i].Start, ":" + names[i]);

        foreach (var i in bindable)
            if (seen.Add(names[i]))
                binds.Add(new QueryBind(names[i], chosen[i].Kind switch
                {
                    SqlValueKind.Number => "NUMBER",
                    SqlValueKind.Date => "DATE",
                    SqlValueKind.Timestamp => "TIMESTAMP",
                    _ => "VARCHAR2",
                }));
        return (result, binds);
    }
}
