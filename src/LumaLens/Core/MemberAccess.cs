using System;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace LumaLens.Core
{
    internal static class MemberAccess
    {
        internal const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        internal const BindingFlags Either = Instance | BindingFlags.Static;
        internal static readonly Type[] NoArguments = Type.EmptyTypes;

        internal static FieldInfo? Field(Type? owner, string name, Type expected)
        {
            var field = owner?.GetField(name, Instance);
            return field?.FieldType == expected ? field : null;
        }

        internal static MethodInfo? Method(Type? owner, string name, Type? returns, params Type[] arguments) =>
            owner?.GetMethods(Instance).SingleOrDefault(method => method.Name == name &&
                !method.IsGenericMethod && (returns == null || method.ReturnType == returns) &&
                method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(arguments));

        internal static MethodInfo? Getter(Type? owner, string name, Type? expected = null)
        {
            var getter = owner?.GetProperty(name, Either)?.GetGetMethod(true);
            return getter != null && getter.GetParameters().Length == 0 &&
                (expected == null || getter.ReturnType == expected) ? getter : null;
        }

        internal static Expression On(Expression instance, Type owner) => Expression.Convert(instance, owner);

        internal static Func<object?, T> Read<T>(MemberInfo member)
        {
            var instance = Expression.Parameter(typeof(object));
            var read = ReadMember(member, instance);
            return Expression.Lambda<Func<object?, T>>(Expression.Convert(read, typeof(T)), instance).Compile();
        }

        internal static Action<object, T> Write<T>(FieldInfo member)
        {
            var instance = Expression.Parameter(typeof(object));
            var value = Expression.Parameter(typeof(T));
            var field = Expression.Field(On(instance, member.DeclaringType!), member);
            return Expression.Lambda<Action<object, T>>(Expression.Assign(field, value), instance, value).Compile();
        }

        internal static Expression ReadMember(MemberInfo member, Expression instance)
        {
            if (member is FieldInfo field)
                return Expression.Field(field.IsStatic ? null : On(instance, field.DeclaringType!), field);

            var getter = (MethodInfo)member;
            return Expression.Call(getter.IsStatic ? null : On(instance, getter.DeclaringType!), getter);
        }

        internal static Func<object, string, object?> DevicePathFinder(MethodInfo method)
        {
            var device = Expression.Parameter(typeof(object));
            var path = Expression.Parameter(typeof(string));
            var zero = Expression.Constant(0);
            var call = Expression.Call(method, On(device, method.GetParameters()[0].ParameterType), path, zero);
            return Expression.Lambda<Func<object, string, object?>>(Expression.Convert(call, typeof(object)),
                device, path).Compile();
        }

        internal sealed class ReadOnlyItems
        {
            internal ReadOnlyItems(MethodInfo getter)
            {
                var read = getter.ReturnType;
                var count = Getter(read, "Count", typeof(int)) ?? throw new MissingMemberException(read.Name, "Count");
                var item = read.GetProperty("Item", Instance, null, read.GetGenericArguments()[0],
                    new[] { typeof(int) }, null)?.GetGetMethod(true)
                    ?? throw new MissingMemberException(read.Name, "Item[int]");

                var instance = Expression.Parameter(typeof(object));
                var index = Expression.Parameter(typeof(int));
                var array = ReadMember(getter, instance);
                Count = Expression.Lambda<Func<object?, int>>(Expression.Call(array, count), instance).Compile();

                var call = Expression.Call(array, item, index);
                At = Expression.Lambda<Func<object?, int, object?>>(Expression.Convert(call, typeof(object)),
                    instance, index).Compile();
            }

            internal Func<object?, int> Count { get; }
            internal Func<object?, int, object?> At { get; }
        }
    }
}
