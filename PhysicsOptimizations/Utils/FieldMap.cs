using System;
using System.Reflection;
using System.Reflection.Emit;

namespace PhysicsOptimizer.Utils
{
    /// <summary>
    /// Compiled copies between the fields of a type that is only known at run time (a mod's) and those of one of ours.
    /// Each pair reads "ours=theirs", or one name when both are the same. Theirs may be a path through other objects and
    /// structs, such as "Settings.WaveHeight". A missing field or a changed type throws here, before anything runs.
    /// </summary>
    internal static class FieldMap
    {
        private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        public static FieldInfo Field(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                FieldInfo field = t.GetField(name, Declared);
                if (field != null) return field;
            }
            throw new MissingFieldException($"this version has no {type.Name}.{name}");
        }

        public static Action<object, T> Reader<T>(Type theirs, params string[] pairs) where T : class
        {
            var method = new DynamicMethod("Read" + theirs.Name, null, new[] { typeof(object), typeof(T) }, typeof(FieldMap).Module, true);
            ILGenerator il = method.GetILGenerator();
            foreach (string pair in pairs)
            {
                Split(pair, typeof(T), out FieldInfo own, out string path);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldarg_0);
                // A struct arrives boxed
                il.Emit(theirs.IsValueType ? OpCodes.Unbox : OpCodes.Castclass, theirs);
                Type at = theirs;
                string[] names = path.Split('.');
                for (int i = 0; i < names.Length; i++)
                {
                    FieldInfo step = Field(at, names[i]);
                    at = step.FieldType;
                    il.Emit(i < names.Length - 1 && at.IsValueType ? OpCodes.Ldflda : OpCodes.Ldfld, step);
                }
                Require(own.FieldType, at, pair);
                il.Emit(OpCodes.Stfld, own);
            }
            il.Emit(OpCodes.Ret);
            return (Action<object, T>)method.CreateDelegate(typeof(Action<object, T>));
        }

        public static Action<T, object> Writer<T>(Type theirs, params string[] pairs) where T : class
        {
            var method = new DynamicMethod("Write" + theirs.Name, null, new[] { typeof(T), typeof(object) }, typeof(FieldMap).Module, true);
            ILGenerator il = method.GetILGenerator();
            foreach (string pair in pairs)
            {
                Split(pair, typeof(T), out FieldInfo own, out string name);
                FieldInfo their = Field(theirs, name);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Castclass, theirs);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, own);
                if (!own.FieldType.IsValueType && own.FieldType.IsAssignableFrom(their.FieldType)) il.Emit(OpCodes.Castclass, their.FieldType);
                else Require(their.FieldType, own.FieldType, pair);
                il.Emit(OpCodes.Stfld, their);
            }
            il.Emit(OpCodes.Ret);
            return (Action<T, object>)method.CreateDelegate(typeof(Action<T, object>));
        }

        private static void Split(string pair, Type ours, out FieldInfo own, out string path)
        {
            int at = pair.IndexOf('=');
            own = Field(ours, at < 0 ? pair : pair.Substring(0, at));
            path = pair.Substring(at + 1);
        }

        private static void Require(Type to, Type from, string pair)
        {
            if (to != from && (from.IsValueType || !to.IsAssignableFrom(from))) throw new MissingFieldException($"{pair} is now a {from.Name}");
        }
    }
}
