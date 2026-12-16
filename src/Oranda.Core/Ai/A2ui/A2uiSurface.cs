using System.Text.Json.Nodes;

namespace Oranda.Core.Ai.A2ui;

/// <summary>무엇이 바뀌었나.</summary>
public enum A2uiChange
{
    /// <summary>부품이 더해지거나 바뀌었다: 다시 그린다.</summary>
    Components,

    /// <summary>데이터 모델이 바뀌었다: 묶인 값만 다시 읽는다.</summary>
    Data,

    /// <summary>새 화면이 같은 id 로 왔거나 AI 가 지웠거나 대화가 끝났다: 더 누를 수 없다.</summary>
    Closed,
}

/// <summary>
/// 화면 하나의 상태: 부품 표(평면, id 로 잇는다)와 데이터 모델. 대화 줄이 다시 그려져도 남도록 줄이 아니라 대화가 갖는다.
/// 한 스레드(UI)에서만 쓴다.
/// </summary>
public sealed class A2uiSurface
{
    public const string RootId = "root";

    private readonly Dictionary<string, A2uiComponent> _components = new(StringComparer.Ordinal);

    public A2uiSurface(string id, JsonNode? data = null, bool sendDataModel = false)
    {
        Id = id;
        Data = data ?? new JsonObject();
        SendDataModel = sendDataModel;
    }

    public string Id { get; }

    public IReadOnlyDictionary<string, A2uiComponent> Components => _components;

    public A2uiComponent? Root => _components.GetValueOrDefault(RootId);

    /// <summary>데이터 모델의 뿌리(보통 객체).</summary>
    public JsonNode? Data { get; private set; }

    /// <summary>누를 때 데이터 모델 전체를 함께 보낸다. AI 가 바랐거나, 바인딩 없는 입력 부품이 있어 앱이 자리를 정했을 때.</summary>
    public bool SendDataModel { get; private set; }

    public bool IsClosed { get; private set; }

    public event Action<A2uiChange>? Changed;

    public A2uiComponent? Find(string id) => _components.GetValueOrDefault(id);

    /// <summary>부품을 더하거나 같은 id 를 바꾼다. 한도를 넘으면 아무것도 바꾸지 않고 까닭을 돌려준다.</summary>
    public A2uiError? Put(IReadOnlyList<A2uiComponent> components)
    {
        ArgumentNullException.ThrowIfNull(components);
        if (_components.Count + components.Count(c => !_components.ContainsKey(c.Id)) > A2uiLimits.Components)
        {
            return new A2uiError(A2uiError.LimitExceeded, $"A surface can hold at most {A2uiLimits.Components} components.", Id, "/components");
        }

        foreach (var component in components)
        {
            _components[component.Id] = Bound(component);
        }

        if (components.Count > 0)
        {
            Changed?.Invoke(A2uiChange.Components);
        }

        return null;
    }

    public JsonNode? Get(string path) => A2uiPointer.Get(Data, path);

    /// <summary>값을 쓴다(중간 자리가 없으면 만든다). 쓸 수 없는 자리면 false.</summary>
    public bool Set(string path, JsonNode? value)
    {
        var data = Data;
        if (!A2uiPointer.Set(ref data, path, value))
        {
            return false;
        }

        Data = data;
        Changed?.Invoke(A2uiChange.Data);
        return true;
    }

    public void Close()
    {
        if (IsClosed)
        {
            return;
        }

        IsClosed = true;
        Changed?.Invoke(A2uiChange.Closed);
    }

    /// <summary>
    /// 입력 부품의 <c>value</c> 가 바인딩이 아니면 부품 id 로 묶고 온 값을 처음 값(<see cref="DefaultKey"/>)으로 둔다.
    /// 묶지 않으면 사용자가 넣은 값이 AI 에게 가지 않는다.
    /// </summary>
    private A2uiComponent Bound(A2uiComponent component)
    {
        if (!A2uiCatalog.IsInput(component.Type) || (component["value"] is JsonObject o && o["@path"].AsText() is not null))
        {
            return component;
        }

        var properties = (JsonObject)component.Properties.DeepClone();
        properties[DefaultKey] = properties["value"]?.DeepClone();
        properties["value"] = new JsonObject { ["@path"] = A2uiPointer.Escape(component.Id) };
        SendDataModel = true;
        return component with { Properties = properties };
    }

    /// <summary>앱이 묶은 입력 부품의 처음 값을 두는 속성 이름.</summary>
    internal const string DefaultKey = "@default";
}
