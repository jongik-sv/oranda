using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;

namespace Oranda.Tibero.Driver;

/// <summary>
/// 드라이버 어댑터의 식 만들기: 리플렉션으로 찾은 드라이버 멤버를 컴파일한 대리자(설정자·생성자·리더 읽기·LOB·예외 속성)로 바꾼다.
/// </summary>
internal sealed partial class TiberoDriver
{
    // ---- 식 만들기 ----

    private static Action<DbCommand, T> CommandSetter<T>(Type commandType, PropertyInfo property)
    {
        var c = Expression.Parameter(typeof(DbCommand), "c");
        var v = Expression.Parameter(typeof(T), "v");
        var body = Expression.Assign(Expression.Property(Expression.Convert(c, commandType), property), v);
        return Expression.Lambda<Action<DbCommand, T>>(body, c, v).Compile();
    }

    private static Action<DbParameter, object> ParameterSetter(Type parameterType, PropertyInfo property, Type enumType)
    {
        var p = Expression.Parameter(typeof(DbParameter), "p");
        var v = Expression.Parameter(typeof(object), "v");
        var body = Expression.Assign(
            Expression.Property(Expression.Convert(p, parameterType), property),
            Expression.Convert(v, enumType));
        return Expression.Lambda<Action<DbParameter, object>>(body, p, v).Compile();
    }

    private static Func<int, int, int, int, int, int, int, object> BuildNewTimeStamp(ConstructorInfo ctor)
    {
        var ps = Enumerable.Range(0, 7).Select(n => Expression.Parameter(typeof(int), "a" + n)).ToArray();
        var body = Expression.Convert(Expression.New(ctor, ps), typeof(object));
        return Expression.Lambda<Func<int, int, int, int, int, int, int, object>>(body, ps).Compile();
    }

    private static Func<DateTime, string, object> BuildNewTimeStampTz(ConstructorInfo ctor)
    {
        var d = Expression.Parameter(typeof(DateTime), "d");
        var s = Expression.Parameter(typeof(string), "s");
        var body = Expression.Convert(Expression.New(ctor, d, s), typeof(object));
        return Expression.Lambda<Func<DateTime, string, object>>(body, d, s).Compile();
    }

    private static Func<DbDataReader, int, byte[]?> BuildReadRaw(Type readerType, MethodInfo getter, PropertyInfo isNull, PropertyInfo value)
    {
        var r = Expression.Parameter(typeof(DbDataReader), "r");
        var i = Expression.Parameter(typeof(int), "i");
        var tmp = Expression.Variable(getter.ReturnType, "b");
        var body = Expression.Block(
            [tmp],
            Expression.Assign(tmp, Expression.Call(Expression.Convert(r, readerType), getter, i)),
            Expression.Condition(
                Expression.Property(tmp, isNull),
                Expression.Constant(null, typeof(byte[])),
                Expression.Property(tmp, value)));
        return Expression.Lambda<Func<DbDataReader, int, byte[]?>>(body, r, i).Compile();
    }

    private static Func<DbDataReader, int, Stream?> BuildLobGetter(Type readerType, MethodInfo getter, Type lobType, PropertyInfo isNull)
    {
        var r = Expression.Parameter(typeof(DbDataReader), "r");
        var i = Expression.Parameter(typeof(int), "i");
        var tmp = Expression.Variable(lobType, "l");
        var body = Expression.Block(
            [tmp],
            Expression.Assign(tmp, Expression.Convert(Expression.Call(Expression.Convert(r, readerType), getter, i), lobType)),
            Expression.Condition(
                Expression.OrElse(Expression.Equal(tmp, Expression.Constant(null, lobType)), Expression.Property(tmp, isNull)),
                Expression.Constant(null, typeof(Stream)),
                Expression.Convert(tmp, typeof(Stream))));
        return Expression.Lambda<Func<DbDataReader, int, Stream?>>(body, r, i).Compile();
    }

    private static Func<DbDataReader, int, DateTime?> BuildReadLtz(Type readerType, MethodInfo getter, Type ltzType, PropertyInfo isNull, PropertyInfo value)
    {
        var r = Expression.Parameter(typeof(DbDataReader), "r");
        var i = Expression.Parameter(typeof(int), "i");
        var tmp = Expression.Variable(ltzType, "t");
        var body = Expression.Block(
            [tmp],
            Expression.Assign(tmp, Expression.Convert(Expression.Call(Expression.Convert(r, readerType), getter, i), ltzType)),
            Expression.Condition(
                Expression.Property(tmp, isNull),
                Expression.Constant(null, typeof(DateTime?)),
                Expression.Convert(Expression.Property(tmp, value), typeof(DateTime?))));
        return Expression.Lambda<Func<DbDataReader, int, DateTime?>>(body, r, i).Compile();
    }

    private static Func<Stream, bool> BuildIsNClob(Type clobType, PropertyInfo isNClob)
    {
        var s = Expression.Parameter(typeof(Stream), "s");
        var body = Expression.Property(Expression.Convert(s, clobType), isNClob);
        return Expression.Lambda<Func<Stream, bool>>(body, s).Compile();
    }

    private static Func<Stream, char[], int, int, int> BuildReadChars(Type clobType, MethodInfo read)
    {
        var s = Expression.Parameter(typeof(Stream), "s");
        var buffer = Expression.Parameter(typeof(char[]), "buffer");
        var offset = Expression.Parameter(typeof(int), "offset");
        var count = Expression.Parameter(typeof(int), "count");
        var body = Expression.Call(Expression.Convert(s, clobType), read, buffer, offset, count);
        return Expression.Lambda<Func<Stream, char[], int, int, int>>(body, s, buffer, offset, count).Compile();
    }

    private static Func<Stream, Stream> BuildClone(Type lobType, MethodInfo clone)
    {
        var s = Expression.Parameter(typeof(Stream), "s");
        var body = Expression.Convert(Expression.Call(Expression.Convert(s, lobType), clone), typeof(Stream));
        return Expression.Lambda<Func<Stream, Stream>>(body, s).Compile();
    }

    private static Func<object, bool> BuildIsNullable(Type nullableType, PropertyInfo isNull)
    {
        var o = Expression.Parameter(typeof(object), "o");
        var body = Expression.Property(Expression.Convert(o, nullableType), isNull);
        return Expression.Lambda<Func<object, bool>>(body, o).Compile();
    }

    private static Func<Exception, int> BuildExceptionProp(Type exceptionType, PropertyInfo property)
    {
        var e = Expression.Parameter(typeof(Exception), "e");
        var body = Expression.Property(Expression.Convert(e, exceptionType), property);
        return Expression.Lambda<Func<Exception, int>>(body, e).Compile();
    }

    private static Func<object, object?> BoxedProp(Type owner, PropertyInfo property)
    {
        var o = Expression.Parameter(typeof(object), "o");
        var body = Expression.Convert(Expression.Property(Expression.Convert(o, owner), property), typeof(object));
        return Expression.Lambda<Func<object, object?>>(body, o).Compile();
    }

    private static Func<object, bool> BoolProp(Type owner, PropertyInfo property)
    {
        var o = Expression.Parameter(typeof(object), "o");
        var body = Expression.Property(Expression.Convert(o, owner), property);
        return Expression.Lambda<Func<object, bool>>(body, o).Compile();
    }

    private static Func<object, int> IntProp(Type owner, PropertyInfo property)
    {
        var o = Expression.Parameter(typeof(object), "o");
        var body = Expression.Property(Expression.Convert(o, owner), property);
        return Expression.Lambda<Func<object, int>>(body, o).Compile();
    }

    private static Func<object, object?> BuildCursorReader(Type cursorType, MethodInfo getReader)
    {
        var o = Expression.Parameter(typeof(object), "o");
        var body = Expression.Convert(Expression.Call(Expression.Convert(o, cursorType), getReader), typeof(DbDataReader));
        return Expression.Lambda<Func<object, object?>>(body, o).Compile();
    }
}
