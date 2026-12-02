using System.Linq;
using System.Runtime.CompilerServices;
using DMCompiler;
using JetBrains.Annotations;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs.Native;
using OpenDreamShared.Dream;
using BlendType = OpenDreamRuntime.Objects.DreamIconOperationBlend.BlendType;

namespace OpenDreamRuntime.Procs;

/// <summary>
/// The meaning of DM value operations. The opcode handlers and generated code both call these.
/// </summary>
/// <remarks>
/// Ownership: arguments are borrowed (the helper does not keep or release them).
/// A returned DreamValue is owned: the caller must Dispose() it, normally after a Push().
/// When a helper returns one of its arguments, it adds a ref to it first.
/// A DMProcState argument is only the caller context for operator overload procs and new objects.
/// Helpers never touch its stack.
/// </remarks>
public static class DreamOps {
    #region Math

    /// <summary>a + b</summary>
    [MustDisposeResource]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DreamValue Add(DreamValue first, DreamValue second, DMProcState state) {
        if (first.TryGetValueAsFloat(out var a) & second.TryGetValueAsFloat(out var b))
            return new DreamValue(a + b);

        return AddSlow(first, second, state);
    }

    [MustDisposeResource]
    private static DreamValue AddSlow(DreamValue first, DreamValue second, DMProcState state) {
        if (first.TryGetValueAsDreamObject<DreamObject>(out var firstDreamObject))
            return firstDreamObject.OperatorAdd(second, state);

        DreamValue output = default;

        if (first.IsNull) {
            output = second;
            output.IncRef();
        } else if (first.TryGetValueAsDreamResource(out _) || first.TryGetValueAsDreamObject<DreamObjectIcon>(out _)) {
            output = IconOperation(state, BlendType.Add, first, second);
            // The old Add handler never released this ref. Kept, so ref counts do not change.
            output.IncRef();
        } else if (first.TryGetValueAsType(out _) || first.TryGetValueAsProc(out _)) {
            output = default; // Always errors
        } else if (second.IsNull) {
            output = first;
            output.IncRef();
        } else switch (first.Type) {
            case DreamValue.DreamValueType.Float: {
                float firstFloat = first.MustGetValueAsFloat();

                if (second.Type == DreamValue.DreamValueType.Float) {
                    output = new DreamValue(firstFloat + second.MustGetValueAsFloat());
                }

                break;
            }
            case DreamValue.DreamValueType.String when second.Type == DreamValue.DreamValueType.String:
                output = new DreamValue(first.MustGetValueAsString() + second.MustGetValueAsString());
                break;
        }

        if (output.Type == default)
            ThrowInvalidAddOperation(first, second);

        return output;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidAddOperation(DreamValue first, DreamValue second) {
        throw new DMException("Invalid add operation on " + first + " and " + second);
    }

    /// <summary>a - b</summary>
    [MustDisposeResource]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DreamValue Subtract(DreamValue first, DreamValue second, DMProcState state) {
        if (first.TryGetValueAsFloat(out var a) & second.TryGetValueAsFloat(out var b))
            return new DreamValue(a - b);

        return SubtractSlow(first, second, state);
    }

    [MustDisposeResource]
    private static DreamValue SubtractSlow(DreamValue first, DreamValue second, DMProcState state) {
        DreamValue output = default;

        if (first.TryGetValueAsFloat(out var firstFloat) || first.IsNull) {
            if (second.TryGetValueAsFloat(out var secondFloat) || second.IsNull) {
                output = new(firstFloat - secondFloat);
            }
        } else if (first.TryGetValueAsDreamObject<DreamObject>(out var firstObject)) {
            output = firstObject.OperatorSubtract(second, state);
        }

        if (output.Type == default)
            throw new DMException($"Invalid subtract operation on {first} and {second}");

        return output;
    }

    /// <summary>a * b</summary>
    [MustDisposeResource]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DreamValue Multiply(DreamValue first, DreamValue second, DMProcState state) {
        if (first.TryGetValueAsFloat(out var a) & second.TryGetValueAsFloat(out var b))
            return new DreamValue(a * b);

        return MultiplySlow(first, second, state);
    }

    [MustDisposeResource]
    private static DreamValue MultiplySlow(DreamValue first, DreamValue second, DMProcState state) {
        if (first.TryGetValueAsFloat(out var firstFloat) || first.IsNull) {
            var secondFloat = second.UnsafeGetValueAsFloat(); // Non-numbers are always treated as 0 here
            return new DreamValue(firstFloat * secondFloat);
        }

        if (first.TryGetValueAsDreamObject<DreamObject>(out var firstDreamObject))
            return firstDreamObject.OperatorMultiply(second, state);

        throw new DMException($"Invalid multiply operation on {first} and {second}");
    }

    /// <summary>The value part of a *= b. The caller writes the result back.</summary>
    [MustDisposeResource]
    public static DreamValue MultiplyRef(DreamValue first, DreamValue second, DMProcState state) {
        if (first.TryGetValueAsFloat(out var firstFloat) || first.IsNull) {
            var secondFloat = second.UnsafeGetValueAsFloat(); // Non-numbers are always treated as 0 here

            return new DreamValue(firstFloat * secondFloat);
        }

        if (first.TryGetValueAsDreamResource(out _) || first.TryGetValueAsDreamObject<DreamObjectIcon>(out _))
            return IconOperation(state, BlendType.Multiply, first, second);
        if (first.TryGetValueAsDreamObject<DreamObject>(out var firstDreamObject))
            return firstDreamObject.OperatorMultiplyRef(second, state);

        throw new DMException($"Invalid multiply operation on {first} and {second}");
    }

    /// <summary>a / b</summary>
    [MustDisposeResource]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DreamValue Divide(DreamValue first, DreamValue second, DMProcState state) {
        // Division by zero takes the slow path, which throws
        if ((first.TryGetValueAsFloat(out var a) & second.TryGetValueAsFloat(out var b)) && b != 0)
            return new DreamValue(a / b);

        return DivideSlow(first, second, state);
    }

    [MustDisposeResource]
    private static DreamValue DivideSlow(DreamValue first, DreamValue second, DMProcState state) {
        switch (first.Type) {
            case DreamValue.DreamValueType.DreamObject when first.IsNull:
                return new DreamValue(0);
            case DreamValue.DreamValueType.Float when second.IsNull:
                throw new DMException($"Attempted to divide {first} by null");
            case DreamValue.DreamValueType.Float when second.Type == DreamValue.DreamValueType.Float:
                var secondFloat = second.MustGetValueAsFloat();
                if (secondFloat == 0) {
                    throw new DMException("Division by zero");
                }

                return new DreamValue(first.MustGetValueAsFloat() / secondFloat);
            case DreamValue.DreamValueType.Float when second.TryGetValueAsDreamObject<DreamObjectVector>(out _):
                return first; // A number divided by a vector stays the same, as in BYOND. A float holds no ref.
            case DreamValue.DreamValueType.DreamObject:
                return first.MustGetValueAsDreamObject()!.OperatorDivide(second, state);
            default:
                throw new DMException($"Invalid divide operation on {first} and {second}");
        }
    }

    /// <summary>The value part of a /= b. The caller writes the result back.</summary>
    [MustDisposeResource]
    public static DreamValue DivideRef(DreamValue first, DreamValue second, DMProcState state) {
        if (first.TryGetValueAsFloat(out var firstFloat) || first.IsNull) {
            if (second.TryGetValueAsDreamObject<DreamObjectVector>(out _))
                throw new DMException($"Undefined operation: {first.Stringify()} /= {second}");

            var secondFloat = second.UnsafeGetValueAsFloat(); // Non-numbers are always treated as 0 here
            return new DreamValue(firstFloat / secondFloat);
        }

        if (first.TryGetValueAsDreamObject<DreamObject>(out var firstDreamObject))
            return firstDreamObject.OperatorDivideRef(second, state);

        throw new DMException($"Invalid divide operation on {first} and {second}");
    }

    /// <summary>% and %% of a vector, or of a pixloc as vector(x, y). Only a vector changes in place.</summary>
    private static bool TryVectorModulus(DreamValue first, DreamValue second, bool fractional, bool inPlace, out DreamValue result) {
        if (first.TryGetValueAsDreamObject<DreamObjectVector>(out var vector)) {
            result = vector.Modulus(second, fractional, inPlace);
            return true;
        }

        if (first.TryGetValueAsDreamObject<DreamObjectPixloc>(out var pixloc)) {
            result = pixloc.Modulus(second, fractional);
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>a % b. inPlace is true for a %= b.</summary>
    [MustDisposeResource]
    public static DreamValue Modulus(DreamValue first, DreamValue second, bool inPlace = false) {
        if (TryVectorModulus(first, second, false, inPlace, out var vectorResult))
            return vectorResult;

        if (first.TryGetValueAsInteger(out var firstInt) || first.IsNull) {
            if (second.TryGetValueAsInteger(out var secondInt)) {
                return new DreamValue(firstInt % secondInt);
            }
        }

        throw new DMException($"Invalid modulus operation on {first} and {second}");
    }

    /// <summary>a %% b. inPlace is true for a %%= b.</summary>
    [MustDisposeResource]
    public static DreamValue ModulusModulus(DreamValue first, DreamValue second, bool inPlace = false) {
        if (TryVectorModulus(first, second, true, inPlace, out var vectorResult))
            return vectorResult;

        if (first.TryGetValueAsFloat(out var firstFloat) && second.TryGetValueAsFloat(out var secondFloat)) {
            // BYOND docs say that A %% B is equivalent to B * fract(A/B)
            // BREAKING CHANGE: The floating point precision is slightly different between OD and BYOND, giving slightly different values
            var fraction = firstFloat / secondFloat;
            fraction -= MathF.Truncate(fraction);
            return new DreamValue(fraction * secondFloat);
        }

        throw new DMException("Invalid modulusmodulus operation on " + first + " and " + second);
    }

    /// <summary>a ** b</summary>
    public static DreamValue Power(DreamValue first, DreamValue second) {
        if (!first.TryGetValueAsFloat(out var floatFirst) && !first.IsNull)
            throw new DMException($"Invalid power operation on {first} and {second}");

        var floatSecond = second.UnsafeGetValueAsFloat(); // Non-numbers treated as 0 here

        return new DreamValue(MathF.Pow(floatFirst, floatSecond));
    }

    /// <summary>-a</summary>
    [MustDisposeResource]
    public static DreamValue Negate(DreamValue first) {
        if (first.TryGetValueAsDreamObject<DreamObjectVector>(out var vector))
            return new DreamValue(vector.Negated());

        if (first.TryGetValueAsDreamObject<DreamObjectPixloc>(out _))
            return new DreamValue(-0f); // As BYOND

        float value = first.UnsafeGetValueAsFloat();

        return new DreamValue(value == 0 ? 0 : -value); // BYOND gives 0, not -0
    }

    /// <summary>The new value of ++ and --. BYOND coerces every non-number including null to 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DreamValue Increment(DreamValue value, float adjustment) {
        return new DreamValue(value.UnsafeGetValueAsFloat() + adjustment);
    }

    #endregion Math

    #region Bitwise

    /// <summary>a &amp; b</summary>
    [MustDisposeResource]
    public static DreamValue BitAnd(DreamValue first, DreamValue second, DreamObjectTree objectTree) {
        if (!first.IsDreamObject<DreamList>() && !first.IsNull && !second.IsNull)
            return new DreamValue(first.MustGetValueAsInteger() & second.MustGetValueAsInteger());

        if (!first.TryGetValueAsDreamList(out var list))
            return new DreamValue(0);

        DreamList newList = objectTree.CreateList();

        if (second.TryGetValueAsDreamList(out var secondList)) {
            int len = list.GetLength();

            for (int i = 1; i <= len; i++) {
                using var value = list.GetValue(new DreamValue(i));

                if (secondList.ContainsValue(value)) {
                    using var associativeValue = list.GetValue(value);

                    newList.AddValue(value);
                    if (!associativeValue.IsNull) newList.SetValue(value, associativeValue);
                }
            }
        } else {
            int len = list.GetLength();

            for (int i = 1; i <= len; i++) {
                using var value = list.GetValue(new DreamValue(i));

                if (value == second) {
                    using var associativeValue = list.GetValue(value);

                    newList.AddValue(value);
                    if (!associativeValue.IsNull) newList.SetValue(value, associativeValue);
                }
            }
        }

        return new DreamValue(newList);
    }

    /// <summary>~a</summary>
    public static DreamValue BitNot(DreamValue input) {
        if (input.TryGetValueAsInteger(out var value))
            return new DreamValue((~value) & 0xFFFFFF);

        if (input.TryGetValueAsDreamObject<DreamObjectMatrix>(out _)) { // TODO ~ on /matrix
            throw new NotImplementedException("/matrix does not support the '~' operator yet");
        }

        return new DreamValue(16777215); // 2^24 - 1
    }

    /// <summary>a | b</summary>
    [MustDisposeResource]
    public static DreamValue BitOr(DreamValue first, DreamValue second, DMProcState state) {
        if (first.IsNull) {
            second.IncRef();
            return second;
        }

        if (first.TryGetValueAsDreamObject<DreamObject>(out var firstDreamObject))
            return firstDreamObject.OperatorOr(second, state);

        if (!second.IsNull) {
            if (first.Type == DreamValue.DreamValueType.Float && second.Type == DreamValue.DreamValueType.Float)
                return new DreamValue(first.MustGetValueAsInteger() | second.MustGetValueAsInteger());

            throw new DMException("Invalid or operation on " + first + " and " + second);
        }

        if (first.TryGetValueAsInteger(out int firstInt))
            return new DreamValue(firstInt);

        throw new DMException("Invalid or operation on " + first + " and " + second);
    }

    /// <summary>a ^ b, and the value part of a ^= b</summary>
    [MustDisposeResource]
    public static DreamValue BitXor(DreamValue first, DreamValue second, DreamObjectTree objectTree) {
        if (first.TryGetValueAsDreamList(out var list)) {
            DreamList newList = objectTree.CreateList();
            List<DreamValue> values;

            if (second.TryGetValueAsDreamList(out var secondList)) {
                values = secondList.EnumerateValues().ToList();
            } else {
                values = new List<DreamValue> { second };
            }

            foreach (DreamValue value in values) {
                bool inFirstList = list.ContainsValue(value);
                bool inSecondList = secondList?.ContainsValue(value) == true;

                if (inFirstList ^ inSecondList) {
                    newList.AddValue(value);

                    using var associatedValue = inFirstList ? list.GetValue(value) : secondList?.GetValue(value) ?? DreamValue.Null;
                    if (!associatedValue.IsNull) newList.SetValue(value, associatedValue);
                }
            }

            return new DreamValue(newList);
        }

        switch (first.Type) {
            case DreamValue.DreamValueType.Float when second.Type == DreamValue.DreamValueType.Float:
                return new DreamValue(first.MustGetValueAsInteger() ^ second.MustGetValueAsInteger());
            case DreamValue.DreamValueType.DreamObject when first.IsNull && second.IsNull:
                return DreamValue.Null;
            case DreamValue.DreamValueType.DreamObject when first.IsNull && second.Type == DreamValue.DreamValueType.Float:
                return new DreamValue(second.MustGetValueAsInteger());
            case DreamValue.DreamValueType.Float when second.IsNull:
                return new DreamValue(first.MustGetValueAsInteger());
            default:
                throw new DMException($"Invalid xor operation on {first} and {second}");
        }
    }

    /// <summary>a &lt;&lt; b, and the value part of a &lt;&lt;= b</summary>
    public static DreamValue BitShiftLeft(DreamValue first, DreamValue second) {
        switch (first.Type) {
            case DreamValue.DreamValueType.DreamObject when first.IsNull:
                return new DreamValue(0);
            case DreamValue.DreamValueType.Float when second.Type == DreamValue.DreamValueType.Float:
                return new DreamValue(SharedOperations.BitShiftLeft(first.MustGetValueAsInteger(), second.MustGetValueAsInteger()));
            case DreamValue.DreamValueType.Float when second.IsNull:
                return new DreamValue(first.MustGetValueAsInteger());
            default:
                throw new DMException($"Invalid bit shift left operation on {first} and {second}");
        }
    }

    /// <summary>a &gt;&gt; b, and the value part of a &gt;&gt;= b</summary>
    public static DreamValue BitShiftRight(DreamValue first, DreamValue second) {
        switch (first.Type) {
            case DreamValue.DreamValueType.DreamObject when first.IsNull:
                return new DreamValue(0);
            case DreamValue.DreamValueType.Float when second.Type == DreamValue.DreamValueType.Float:
                return new DreamValue(SharedOperations.BitShiftRight(first.MustGetValueAsInteger(), second.MustGetValueAsInteger()));
            case DreamValue.DreamValueType.Float when second.IsNull:
                return new DreamValue(first.MustGetValueAsInteger());
            default:
                throw new DMException($"Invalid bit shift right operation on {first} and {second}");
        }
    }

    #endregion Bitwise

    #region Assign operators

    // += -= |= &= change an object in place and do not write the reference back.
    // The *Assigns() checks tell the caller whether to write the result back or only drop the reference.

    /// <summary>False when a += b changes the object in place.</summary>
    public static bool AppendAssigns(DreamValue first) {
        if (!first.TryGetValueAsDreamObject(out var firstObj) || firstObj == null)
            return true;

        // An atom's pixloc += moves the atom
        return firstObj is DreamObjectPixloc or DreamObjectIcon;
    }

    /// <summary>The value part of a += b</summary>
    [MustDisposeResource]
    public static DreamValue Append(DreamValue first, DreamValue second, DMProcState state) {
        if (first.TryGetValueAsDreamResource(out _) || first.TryGetValueAsDreamObject<DreamObjectIcon>(out _))
            return IconOperation(state, BlendType.Add, first, second);

        if (first.TryGetValueAsDreamObject(out var firstObj)) {
            if (firstObj != null)
                return firstObj.OperatorAppend(second);

            second.IncRef();
            return second;
        }

        if (!second.IsNull) {
            switch (first.Type) {
                case DreamValue.DreamValueType.Float when second.Type == DreamValue.DreamValueType.Float:
                    return new DreamValue(first.MustGetValueAsFloat() + second.MustGetValueAsFloat());
                case DreamValue.DreamValueType.String when second.Type == DreamValue.DreamValueType.String:
                    return new DreamValue(first.MustGetValueAsString() + second.MustGetValueAsString());
                default:
                    throw new DMException("Invalid append operation on " + first + " and " + second);
            }
        }

        first.IncRef();
        return first;
    }

    /// <summary>False when a -= b changes the object in place.</summary>
    public static bool RemoveAssigns(DreamValue first) {
        // An atom's pixloc -= moves the atom
        return first.Type != DreamValue.DreamValueType.DreamObject || first.IsNull ||
               first.MustGetValueAsDreamObject() is DreamObjectPixloc;
    }

    /// <summary>The value part of a -= b</summary>
    [MustDisposeResource]
    public static DreamValue Remove(DreamValue first, DreamValue second) {
        switch (first.Type) {
            case DreamValue.DreamValueType.DreamObject when !first.IsNull:
                return first.MustGetValueAsDreamObject()!.OperatorRemove(second);
            case DreamValue.DreamValueType.DreamObject when first.IsNull: // null is treated as 0
            case DreamValue.DreamValueType.Float:
                if (second.Type != DreamValue.DreamValueType.Float && !second.IsNull)
                    goto default;

                // UnsafeGetValueAsFloat() so that null is treated as 0.
                return new DreamValue(first.UnsafeGetValueAsFloat() - second.UnsafeGetValueAsFloat());
            default:
                throw new DMException($"Invalid remove operation on {first} and {second}");
        }
    }

    /// <summary>False when a |= b changes the object in place.</summary>
    public static bool CombineAssigns(DreamValue first) {
        return !first.TryGetValueAsDreamObject(out var firstObj) || firstObj == null;
    }

    /// <summary>The value part of a |= b</summary>
    [MustDisposeResource]
    public static DreamValue Combine(DreamValue first, DreamValue second) {
        if (first.TryGetValueAsDreamObject(out var firstObj)) {
            if (firstObj != null)
                return firstObj.OperatorCombine(second);

            second.IncRef();
            return second;
        }

        if (!second.IsNull) {
            if (first.TryGetValueAsInteger(out var firstInt) && second.TryGetValueAsInteger(out var secondInt))
                return new DreamValue(firstInt | secondInt);

            if (first.IsNull) {
                second.IncRef();
                return second;
            }

            throw new DMException("Invalid combine operation on " + first + " and " + second);
        }

        if (first.Type == DreamValue.DreamValueType.Float)
            return first; // A float holds no ref

        throw new DMException("Invalid combine operation on " + first + " and " + second);
    }

    /// <summary>False when a &amp;= b changes the object in place.</summary>
    public static bool MaskAssigns(DreamValue first) {
        return first.Type != DreamValue.DreamValueType.DreamObject || first.IsNull;
    }

    /// <summary>The value part of a &amp;= b</summary>
    [MustDisposeResource]
    public static DreamValue Mask(DreamValue first, DreamValue second) {
        switch (first.Type) {
            case DreamValue.DreamValueType.DreamObject when !first.IsNull:
                return first.MustGetValueAsDreamObject()!.OperatorMask(second);
            case DreamValue.DreamValueType.DreamObject: // null
                return new DreamValue(0);
            case DreamValue.DreamValueType.Float when second.Type == DreamValue.DreamValueType.Float:
                return new DreamValue(first.MustGetValueAsInteger() & second.MustGetValueAsInteger());
            case DreamValue.DreamValueType.Float when second.IsNull:
                return new DreamValue(0);
            default:
                throw new DMException("Invalid mask operation on " + first + " and " + second);
        }
    }

    #endregion Assign operators

    #region Helpers

    /// <summary>Makes a new /icon from icon and blends blend into it. Returns an owned value.</summary>
    [MustDisposeResource]
    public static DreamValue IconOperation(DMProcState state, BlendType blendType, DreamValue icon, DreamValue blend) {
        // Create a new /icon and blend it
        // Note that BYOND creates something other than an /icon, but it behaves the same as one in most reasonable interactions
        var iconObj = state.Proc.ObjectTree.CreateObject<DreamObjectIcon>(state.Proc.ObjectTree.Icon);
        if (!state.Proc.DreamResourceManager.TryLoadIcon(icon, out var from)) {
            iconObj.DecRef();
            throw new DMException($"Failed to create an icon from {from}");
        }

        iconObj.Icon.InsertStates(from, DreamValue.Null, DreamValue.Null, DreamValue.Null);
        DreamProcNativeIcon.Blend(iconObj.Icon, blend, blendType, 0, 0);
        return new DreamValue(iconObj);
    }

    #endregion Helpers
}
