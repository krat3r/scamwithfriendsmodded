using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace Hotline
{
    /// <summary>
    /// Reflection helpers for game objects. Everything goes through names so a game
    /// update that renames a member disables one feature instead of the whole mod.
    /// </summary>
    internal static class Native
    {
        private static readonly MethodInfo memberwiseClone = AccessTools.Method(typeof(object), "MemberwiseClone");

        private static readonly Dictionary<string, Type> types = new Dictionary<string, Type>();
        private static readonly Dictionary<Type, Dictionary<string, MemberInfo>> members = new Dictionary<Type, Dictionary<string, MemberInfo>>();

        public static Type Type(string name)
        {
            if (types.TryGetValue(name, out var cached)) return cached;
            var found = AccessTools.TypeByName(name);
            if (found != null) types[name] = found;
            return found;
        }

        public static object New(Type type) => type == null ? null : Activator.CreateInstance(type, true);

        public static object Clone(object source) => source == null ? null : memberwiseClone.Invoke(source, null);

        // Optional game members are expected to vary between builds. AccessTools.Field
        // logs every miss, which floods the log when a catalog is repeatedly rebuilt.
        private static MemberInfo Member(Type type, string name)
        {
            if (!members.TryGetValue(type, out var cache)) members[type] = cache = new Dictionary<string, MemberInfo>();
            if (cache.TryGetValue(name, out var cached)) return cached;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            for (var current = type; current != null; current = current.BaseType)
            {
                MemberInfo found = current.GetField(name, flags);
                if (found == null) found = current.GetProperty(name, flags);
                if (found != null) { cache[name] = found; return found; }
            }
            cache[name] = null;
            return null;
        }

        private static FieldInfo Field(Type type, string name) => Member(type, name) as FieldInfo;
        private static PropertyInfo Property(Type type, string name) => Member(type, name) as PropertyInfo;

        public static object GetStatic(Type type, string name)
        {
            if (type == null) return null;
            var member = Member(type, name);
            return member is FieldInfo field ? field.GetValue(null) : (member as PropertyInfo)?.GetValue(null, null);
        }

        public static object Get(object target, string member)
        {
            if (target == null) return null;
            var field = Field(target.GetType(), member);
            if (field != null) return field.GetValue(target);
            var property = Property(target.GetType(), member);
            return property != null && property.CanRead ? property.GetValue(target, null) : null;
        }

        public static string GetString(object target, string member) => Get(target, member) as string;

        /// <summary>Sets a field or property, converting simple values. Returns false if the member doesn't exist.</summary>
        public static bool Set(object target, string member, object value)
        {
            if (target == null) return false;
            var field = Field(target.GetType(), member);
            if (field != null)
            {
                field.SetValue(target, Convert(value, field.FieldType));
                return true;
            }
            var property = Property(target.GetType(), member);
            if (property != null && property.CanWrite)
            {
                property.SetValue(target, Convert(value, property.PropertyType), null);
                return true;
            }
            return false;
        }

        public static Type MemberType(Type owner, string member)
        {
            var field = Field(owner, member);
            if (field != null) return field.FieldType;
            return Property(owner, member)?.PropertyType;
        }

        /// <summary>Copies items into a typed array, e.g. object list -> ConversationScamDefinition[].</summary>
        public static Array ToArray(Type elementType, IList items)
        {
            var array = Array.CreateInstance(elementType, items.Count);
            for (int i = 0; i < items.Count; i++) array.SetValue(items[i], i);
            return array;
        }

        private static object Convert(object value, Type type)
        {
            if (value == null || type.IsInstanceOfType(value)) return value;
            if (type.IsEnum) return value is string s ? Enum.Parse(type, s, true) : Enum.ToObject(type, value);
            return System.Convert.ChangeType(value, type);
        }
    }
}
