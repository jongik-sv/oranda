using System.Data.Common;
using System.Reflection;

namespace Oranda.Tibero.Driver;

/// <summary>
/// 드라이버 어댑터의 1단계 탐색(<see cref="Binder"/>): 드라이버 형식·멤버를 찾고 없는 것을 모은다.
/// </summary>
internal sealed partial class TiberoDriver
{
    /// <summary>형식과 이름(없는 형식이어도 이름은 남긴다).</summary>
    private readonly record struct Found(Type Type, string Name, bool Exists);

    /// <summary>1단계 탐색 도우미. 없는 멤버는 모두 모으고 자리 채움 값을 돌려준다(2단계는 모두 있을 때만 돈다).</summary>
    private sealed class Binder(Assembly assembly)
    {
        private static readonly PropertyInfo DummyProp = typeof(string).GetProperty(nameof(string.Length))!;

        private static readonly MethodInfo DummyMethod = typeof(object).GetMethod(nameof(ToString), Type.EmptyTypes)!;

        private static readonly ConstructorInfo DummyCtor = typeof(object).GetConstructor(Type.EmptyTypes)!;

        private static readonly FieldInfo DummyField = typeof(string).GetField(nameof(string.Empty))!;

        private readonly List<string> _missing = [];

        internal Found Find(string fullName, bool reportType)
        {
            var shortName = fullName[(fullName.LastIndexOf('.') + 1)..];
            var type = assembly.GetType(fullName, false);
            if (type is null)
            {
                if (reportType)
                {
                    Add(shortName);
                }

                return new Found(typeof(object), shortName, false);
            }

            return new Found(type, shortName, true);
        }

        internal PropertyInfo Prop(Found owner, string name, Type? valueType, bool write = false)
        {
            var property = owner.Exists
                ? owner.Type.GetProperties(PublicInstance).FirstOrDefault(p =>
                    p.Name == name && (valueType is null || p.PropertyType == valueType)
                    && (write ? p.GetSetMethod() is not null : p.GetGetMethod() is not null))
                : null;
            if (property is null)
            {
                Add(owner.Name + "." + name);
                return DummyProp;
            }

            return property;
        }

        internal MethodInfo Method(Found owner, string name, params Type[] parameters)
        {
            // 정확한 인자 형식만(넓히기 변환으로 다른 겹치기를 고르지 않게).
            var method = owner.Exists ? owner.Type.GetMethod(name, PublicInstance | BindingFlags.ExactBinding, null, parameters, null) : null;
            if (method is null)
            {
                Add(owner.Name + "." + name);
                return DummyMethod;
            }

            return method;
        }

        internal ConstructorInfo Ctor(Found owner, params Type[] parameters)
        {
            // TiberoTimeStamp 는 7인자 생성자가 (…, int nanosecond)·(…, double millisecond) 둘이다 — 정확히 맞는 것만.
            var ctor = owner.Exists ? owner.Type.GetConstructor(PublicInstance | BindingFlags.ExactBinding, null, parameters, null) : null;
            if (ctor is null)
            {
                Add(owner.Name + ".ctor");
                return DummyCtor;
            }

            return ctor;
        }

        internal FieldInfo StaticField(Found owner, string name)
        {
            var field = owner.Exists ? owner.Type.GetField(name, BindingFlags.Public | BindingFlags.Static) : null;
            if (field is null || !typeof(DbProviderFactory).IsAssignableFrom(field.FieldType))
            {
                Add(owner.Name + "." + name);
                return DummyField;
            }

            return field;
        }

        internal object? EnumValue(Found enumType, string name)
        {
            if (enumType.Exists && enumType.Type.IsEnum && Enum.TryParse(enumType.Type, name, false, out var value))
            {
                return value;
            }

            Add(enumType.Name + "." + name);
            return null;
        }

        internal DbProviderFactory? FactoryInstance(FieldInfo field)
        {
            if (_missing.Count > 0)
            {
                return null;
            }

            var factory = field.GetValue(null) as DbProviderFactory;
            if (factory is null)
            {
                Add(field.DeclaringType!.Name + "." + field.Name);
            }

            return factory;
        }

        internal void ThrowIfAny(string version, string location)
        {
            if (_missing.Count > 0)
            {
                throw new TiberoDriverBindException(_missing, version, location);
            }
        }

        private void Add(string item)
        {
            if (!_missing.Contains(item))
            {
                _missing.Add(item);
            }
        }
    }
}
