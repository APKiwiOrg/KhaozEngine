using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace KhaozEngine.Tests.Locomotion.Contacts;

/// <summary>Counts retained managed array payload without counting shared references twice.</summary>
internal static class SupportCostScratch
{
    readonly record struct ArrayLayout(int Stride, bool ContainsReferences);

    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly MethodInfo Size = typeof(SupportCostScratch).GetMethod(nameof(SizeOf), BindingFlags.Static | BindingFlags.Public)!;
    static readonly MethodInfo References = typeof(SupportCostScratch).GetMethod(nameof(ContainsReferences), BindingFlags.Static | BindingFlags.Public)!;
    static readonly ConcurrentDictionary<Type, ArrayLayout> ArrayLayouts = new();
    static readonly ConcurrentDictionary<Type, FieldInfo[]> ReferenceFields = new();
    public static int SizeOf<T>() => Unsafe.SizeOf<T>();
    public static bool ContainsReferences<T>() => RuntimeHelpers.IsReferenceOrContainsReferences<T>();

    static ArrayLayout Layout(Type type) => ArrayLayouts.GetOrAdd(type, static element =>
        new((int)Size.MakeGenericMethod(element).Invoke(null, null)!,
            (bool)References.MakeGenericMethod(element).Invoke(null, null)!));

    static FieldInfo[] StorageFields(Type type) => ReferenceFields.GetOrAdd(type, static owner =>
        Array.FindAll(owner.GetFields(Fields), static field =>
            !field.FieldType.IsPointer && !field.FieldType.IsByRef && Layout(field.FieldType).ContainsReferences));

    internal static long Visit(object? value, HashSet<object> seen)
    {
        if (value is null || value is string || value is Delegate) return 0;
        Type type = value.GetType();
        if (type.IsPrimitive || type.IsEnum) return 0;
        // Boxed value copies cannot own a reference cycle. Their referenced storage is deduplicated below.
        if (!type.IsValueType && !seen.Add(value)) return 0;
        if (value is Array array)
        {
            Type element = type.GetElementType()!;
            ArrayLayout layout = Layout(element);
            long bytes = array.LongLength * layout.Stride;
            // Inline values are already counted in the array payload. Follow only elements that can retain storage.
            if (layout.ContainsReferences)
                foreach (object? item in array) bytes += Visit(item, seen);
            return bytes;
        }
        // These roots contain reusable geometry and managed collection storage, never the simulation or a world.
        long total = 0;
        foreach (FieldInfo field in StorageFields(type))
        {
            total += Visit(field.GetValue(value), seen);
        }
        return total;
    }
}
