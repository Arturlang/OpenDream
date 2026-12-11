using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenDreamShared.Dream;
using Robust.Shared.Maths;

namespace Content.Tests;

/// <summary>
/// PERF-16: a colour filter compared with another (the filter shader lookup, each frame for each sprite with one)
/// allocated a boxed float for each of the matrix's 20 numbers.
/// </summary>
[TestFixture]
public sealed class FilterEqualsTests {
    private static DreamFilterColor Red() => new() {
        Color = new ColorMatrix(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0)
    };

    [Test]
    public void ColorFilterEqualsNeedsNoGarbage() {
        DreamFilter a = Red(), b = Red();
        Assert.That(a.Equals(b), Is.True);
        Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()));
        Assert.That(DreamFilter.SameValues(a, b), Is.True);
        DreamFilter other = Red() with { Space = 1 };
        Assert.That(a.Equals(other), Is.False);
        DreamFilter otherMatrix = Red() with { Color = ColorMatrix.Identity };
        Assert.That(a.Equals(otherMatrix), Is.False);

        // Warm up, then 1000 compares: before 1000 x (20 boxed floats + a FieldInfo array)
        a.Equals(b);
        var before = System.GC.GetAllocatedBytesForCurrentThread();
        var same = 0;
        for (var i = 0; i < 1000; i++) {
            if (a.Equals(b))
                same++;
        }

        var bytes = System.GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(same, Is.EqualTo(1000));
        Assert.That(bytes, Is.LessThan(1000), $"{bytes} bytes allocated by 1000 compares");
    }

    /// <summary>A change of any one field of any filter type (each of the colour matrix's 20 numbers too) makes the
    /// filter unequal: a kept shader or sprite found by an equal filter would show the old values</summary>
    [Test]
    public void EachFieldOfEachFilterCounts() {
        var types = typeof(DreamFilter).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(DreamFilter)) && !t.IsAbstract).ToList();
        Assert.That(types, Is.Not.Empty);
        foreach (var type in types) {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance)) {
                var variants = Variants(field.FieldType, field.GetValue(Activator.CreateInstance(type)));
                Assert.That(variants, Is.Not.Empty, $"{type.Name}.{field.Name}: no test value for {field.FieldType}");
                foreach (var value in variants) {
                    var a = (DreamFilter)Activator.CreateInstance(type)!;
                    var b = (DreamFilter)Activator.CreateInstance(type)!;
                    Assert.That(a.Equals(b), Is.True, type.Name);
                    field.SetValue(b, value);
                    Assert.That(a.Equals(b), Is.False, $"{type.Name}.{field.Name} = {value}");
                    Assert.That(b.Equals(a), Is.False, $"{type.Name}.{field.Name} = {value}");
                }
            }
        }
    }

    private static List<object> Variants(Type type, object? current) {
        if (type == typeof(float))
            return new List<object> { (float)current! + 1.5f };
        if (type.IsPrimitive && type != typeof(bool) && type != typeof(char))
            return new List<object> { Convert.ChangeType(Convert.ToDouble(current) + 1, type) };
        if (type == typeof(bool))
            return new List<object> { !(bool)current! };
        if (type == typeof(string))
            return new List<object> { current + "x" };
        if (type == typeof(Color)) {
            var color = (Color)current!;
            return new List<object> { color.WithRed(color.R > 0.5f ? 0.1f : 0.9f) };
        }

        if (type.IsEnum)
            return new List<object> { Enum.ToObject(type, Convert.ToInt64(current) + 1) };

        // A struct of numbers (a colour matrix, a transform): each number changed by itself
        if (type.IsValueType) {
            var list = new List<object>();
            foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Instance)) {
                if (f.FieldType != typeof(float))
                    continue;
                var boxed = current!;
                boxed = RuntimeHelpers.GetObjectValue(boxed); // A copy of the box
                f.SetValue(boxed, (float)f.GetValue(boxed)! + 0.25f);
                list.Add(boxed);
            }

            return list;
        }

        if (type.IsEnum)
            return new List<object> { Enum.ToObject(type, Convert.ToInt64(current) + 1) };
        return new List<object>();
    }
}
