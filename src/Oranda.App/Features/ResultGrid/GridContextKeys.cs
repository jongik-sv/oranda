using System;
using System.Collections.Generic;
using System.Linq;
using Oranda.App.Features.GridEdit;

namespace Oranda.App.Features.ResultGrid;

/// <summary>
/// 결과 그리드 명령의 활성 조건 키(commands.md). 키마다 값을 정하는 곳은 여기 하나다: 포커스를 받은 그리드가 셸에 알릴 때(<see cref="SqlResultPaneView"/>)와
/// 앱 안 대화가 보이는 결과를 볼 때 같은 값을 쓴다.
/// </summary>
internal static class GridContextKeys
{
    private static readonly Dictionary<string, Func<ResultGridModel, SqlResultPaneViewModel?, GridEditSession?, bool>> Readers = new(StringComparer.Ordinal)
    {
        ["gridHasResult"] = (m, _, _) => m.HasResult,
        ["gridHasSelection"] = (m, _, _) => m.HasSelection,
        ["gridHasMoreRows"] = (m, _, _) => m.HasMoreRows, // 「모두 가져오기」
        ["gridQueryResult"] = (_, pane, _) => pane?.CanCountRows ?? false, // 「전체 행 수 세기」: 질의 문장이 만든 결과

        // 편집 모드 키: 행 추가·반영 등의 활성 조건.
        ["gridEditing"] = (_, _, es) => es is { CanEdit: true },
        ["gridRowsEditable"] = (_, pane, es) => es is { CanEdit: true } || (es is null && (pane?.CanStartEditMode ?? false)), // 행 삭제·복제: 편집 모드이거나 켤 수 있는 결과
        ["gridDirty"] = (_, _, es) => es is { IsDirty: true },
        ["gridNotEditable"] = (_, _, es) => es is { CanEdit: false },
        ["singleTable"] = (_, _, es) => es?.Capability.CanAddRowId ?? false,
    };

    /// <summary>이 결과의 모든 키와 값.</summary>
    public static IEnumerable<(string Key, bool Value)> Of(ResultGridModel model, SqlResultPaneViewModel? pane)
    {
        var edit = GridEditBinding.Of(model);
        return Readers.Select(r => (r.Key, r.Value(model, pane, edit)));
    }

    /// <summary>이 결과에서 키 하나의 값. 결과가 없으면 거짓, 그리드의 키가 아니면 null.</summary>
    public static bool? Read(string key, SqlResultPaneViewModel? pane) =>
        !Readers.TryGetValue(key, out var read) ? null
        : pane?.Model is { } model && read(model, pane, GridEditBinding.Of(model));
}
