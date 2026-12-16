namespace Oranda.Core.Ai.A2ui;

/// <summary>블록 하나를 적용한 결과.</summary>
/// <param name="Raw">온 JSON 글(원문 보기).</param>
/// <param name="Created">이 블록이 새로 만든 화면(나타난 차례대로).</param>
/// <param name="Updated">이 블록이 고친, 앞에서 만든 화면.</param>
/// <param name="Error">적용하지 못했으면 그 까닭. 이때 다른 것은 비어 있다.</param>
public sealed record A2uiBlock(string Raw, IReadOnlyList<A2uiSurface> Created, IReadOnlyList<A2uiSurface> Updated, A2uiError? Error);

/// <summary>
/// 대화 하나의 화면들. 메시지는 대화 전체에서 화면 id 로 이어지므로(뒤 차례가 앞 화면을 고칠 수 있다) 대화가 갖고,
/// 새 대화를 시작하면 새로 만들고 앞의 것은 <see cref="CloseAll"/> 로 닫는다.
/// </summary>
public sealed class A2uiConversation
{
    private readonly Dictionary<string, A2uiSurface> _surfaces = new(StringComparer.Ordinal);

    public A2uiSurface? Find(string surfaceId) => _surfaces.GetValueOrDefault(surfaceId);

    /// <summary>블록을 읽어 적용한다. 같은 블록을 두 번 적용하지 않는 것은 부르는 쪽 몫이다.</summary>
    public A2uiBlock Apply(string json)
    {
        var read = A2uiReader.Read(json);
        if (read.Error is { } error)
        {
            return new A2uiBlock(json, [], [], error);
        }

        var created = new List<A2uiSurface>();
        var updated = new List<A2uiSurface>();
        foreach (var message in read.Messages)
        {
            A2uiError? problem = null;
            switch (message)
            {
                case A2uiCreateSurface create:
                    // 모델은 다음 차례에도 같은 id(main)로 새 화면을 만들곤 한다: 규격의 「지우고 다시 만들기」 로 본다.
                    var surface = Replace(new A2uiSurface(create.SurfaceId, create.DataModel, create.SendDataModel), created);
                    problem = surface.Put(create.Components);
                    break;
                case A2uiUpdateComponents update:
                    problem = Target(update.SurfaceId, created, updated).Put(update.Components);
                    break;
                case A2uiUpdateDataModel data:
                    var target = Target(data.SurfaceId, created, updated);
                    if (!target.Set(A2uiPointer.Resolve("/", data.Path), data.Value))
                    {
                        problem = new A2uiError("DATA_ERROR", $"'{data.Path}' is not a place in the data model that can hold a value.", data.SurfaceId);
                    }

                    break;
                case A2uiDeleteSurface delete:
                    if (_surfaces.Remove(delete.SurfaceId, out var gone))
                    {
                        gone.Close();
                        created.Remove(gone);
                    }

                    break;
            }

            if (problem is not null)
            {
                return new A2uiBlock(json, created, updated, problem);
            }
        }

        return new A2uiBlock(json, created, updated, null);
    }

    public void CloseAll()
    {
        foreach (var surface in _surfaces.Values)
        {
            surface.Close();
        }

        _surfaces.Clear();
    }

    /// <summary>고칠 화면. 만들지 않고 고치기부터 보내면 새로 만든다(규격은 오류지만 모델이 자주 빠뜨린다).</summary>
    private A2uiSurface Target(string id, List<A2uiSurface> created, List<A2uiSurface> updated)
    {
        if (!_surfaces.TryGetValue(id, out var surface))
        {
            return Replace(new A2uiSurface(id), created);
        }

        if (!created.Contains(surface) && !updated.Contains(surface))
        {
            updated.Add(surface);
        }

        return surface;
    }

    private A2uiSurface Replace(A2uiSurface surface, List<A2uiSurface> created)
    {
        if (_surfaces.TryGetValue(surface.Id, out var previous))
        {
            previous.Close();
            created.Remove(previous);
        }

        _surfaces[surface.Id] = surface;
        created.Add(surface);
        return surface;
    }
}
