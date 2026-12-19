using System;
using System.Collections.Generic;
using System.Linq;
using Oranda.App.Features.Binds;
using Oranda.Core.Execution;
using Oranda.Core.Security;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>
/// 대화 하나가 쓰는 바인드 값: 시작이 확정될 때 시작 탭에서 한 번 담고(사본), 이어 말하기는 이 값만 쓴다.
/// 그래서 시작 뒤에 다른 탭을 활성으로 바꾸거나 목록 값을 고쳐도 대화의 값은 바뀌지 않는다(바꾸려면 튜닝을 다시 시작한다).
/// </summary>
internal sealed class TuningStartBinds
{
    public IReadOnlyDictionary<string, BindValue> Current { get; private set; } = new Dictionary<string, BindValue>();

    /// <summary>시작 탭의 값을 담고, 시작이 거부되면 되돌릴 앞 값을 돌려준다.</summary>
    public IReadOnlyDictionary<string, BindValue> Capture(SqlStatement? statement, BindVariableStore? list)
    {
        var previous = Current;
        Current = AiTuningLauncher.StartBinds(statement, list);
        return previous;
    }

    /// <summary>
    /// 맡는 곳이 준 값(MyBatis 펼친 SQL 의 바인드)을 사본으로 담고 앞 값을 돌려준다. 비밀로 보이는 이름은 <see cref="Capture"/> 와 같이 뺀다.
    /// </summary>
    public IReadOnlyDictionary<string, BindValue> Use(IReadOnlyDictionary<string, BindValue> binds)
    {
        ArgumentNullException.ThrowIfNull(binds);
        var previous = Current;
        Current = binds.Where(pair => !SensitiveBindNames.IsSensitive(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        return previous;
    }

    /// <summary>시작이 거부됐을 때 앞 대화의 값으로 되돌린다.</summary>
    public void Restore(IReadOnlyDictionary<string, BindValue> previous) => Current = previous ?? throw new ArgumentNullException(nameof(previous));
}
