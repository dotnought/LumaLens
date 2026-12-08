using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using LumaLens.Core;

namespace LumaLens.Runtime
{
    internal static class GameTypes
    {
        private static readonly string[] GameAssemblies = { "AzureValley", "Assembly-CSharp" };

        internal static Assembly? Assembly(string name) => AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(assembly => assembly.GetName().Name == name);

        internal static void Load(string name)
        {
            if (Assembly(name) != null)
                return;

            try
            {
                System.Reflection.Assembly.Load(new AssemblyName(name));
            }
            catch (FileNotFoundException)
            {
                // The loader can make this available when it enters the first gameplay scene.
            }
        }

        internal static Type? Exact(string assembly, string fullName) => Assembly(assembly)?.GetType(fullName, false);

        internal static Type? GameType(string name)
        {
            foreach (var assemblyName in GameAssemblies)
            {
                var assembly = Assembly(assemblyName);
                if (assembly == null)
                    continue;
                var type = assembly.GetType(name, false) ??
                    LoadableTypes(assembly).SingleOrDefault(candidate => candidate.Name == name);
                if (type != null)
                    return type;
            }

            return null;
        }

        private static IEnumerable<Type> LoadableTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException partial)
            {
                return partial.Types.OfType<Type>();
            }
        }
    }

    internal sealed class NamedState
    {
        private readonly Func<object?, string>? _string;
        private readonly Func<object?, long>? _number;
        private readonly Type _type;
        private readonly Dictionary<long, string> _names = new Dictionary<long, string>();

        private NamedState(MemberInfo member, Type type, bool isStatic)
        {
            IsStatic = isStatic;
            _type = type;
            if (_type.IsEnum)
            {
                _number = MemberAccess.Read<long>(member);
                Declared = string.Join(", ", Enum.GetNames(_type));
            }
            else
            {
                _string = MemberAccess.Read<string>(member);
                Declared = "string";
            }
        }

        internal bool IsStatic { get; }
        internal string Declared { get; }

        internal static NamedState? Discover(Type? owner, string name)
        {
            var getter = MemberAccess.Getter(owner, name) ?? MemberAccess.Method(owner, "get_" + name, null);
            if (getter != null && IsNamed(getter.ReturnType))
                return new NamedState(getter, getter.ReturnType, getter.IsStatic);

            var field = owner?.GetField(name, MemberAccess.Either);
            return field != null && IsNamed(field.FieldType)
                ? new NamedState(field, field.FieldType, field.IsStatic) : null;
        }

        private static bool IsNamed(Type type) => type.IsEnum || type == typeof(string);

        internal string Read(object? instance)
        {
            if (_string != null)
                return _string(instance) ?? "";

            var number = _number!(instance);
            if (!_names.TryGetValue(number, out var name))
            {
                name = Enum.ToObject(_type, number).ToString();
                // Known enum values and combinations are cached. Future values still fail closed.
                if (_names.Count < 128)
                    _names.Add(number, name);
            }

            return name;
        }
    }
}
