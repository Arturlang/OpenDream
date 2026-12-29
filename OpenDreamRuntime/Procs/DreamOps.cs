using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using DMCompiler;
using DMCompiler.Bytecode;
using JetBrains.Annotations;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs.Native;
using OpenDreamRuntime.Rendering;
using OpenDreamRuntime.Resources;
using OpenDreamShared.Dream;
using FormatSuffix = DMCompiler.Bytecode.StringFormatEncoder.FormatSuffix;
using BlendType = OpenDreamRuntime.Objects.DreamIconOperationBlend.BlendType;

namespace OpenDreamRuntime.Procs;

/// <summary>
/// The meaning of DM value operations. The opcode handlers and generated code both call these.
/// </summary>
/// <remarks>
/// Ownership: arguments are borrowed (the helper does not keep or release them).
/// A returned DreamValue is owned: the caller must Dispose() it, normally after a Push().
/// When a helper returns one of its arguments, it adds a ref to it first.
/// A helper that sets a var or list item lets the var or list take its own ref.
/// A DMProcState argument is only context: the caller of operator overload procs, the object tree and managers.
/// Helpers never touch its value stack.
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
        } else if (first.TryGetValueAsDreamResource(out _)) {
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

        if (first.TryGetValueAsDreamResource(out _))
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
        if (first.TryGetValueAsDreamObject<DreamAssocList>(out var alist))
            return new DreamValue(alist.Intersect(second));

        if (!first.IsDreamObject<DreamList>() && !first.IsNull && !second.IsNull)
            return new DreamValue(first.MustGetValueAsInteger() & second.MustGetValueAsInteger());

        if (!first.TryGetValueAsDreamList(out var list))
            return new DreamValue(0);

        DreamList newList = objectTree.CreateList();

        if (second.TryGetValueAsIDreamList(out var secondList)) {
            int len = list.GetLength();

            for (int i = 1; i <= len; i++) {
                using var value = list.GetValue(new DreamValue(i));

                if (secondList.ContainsValue(value))
                    AddWithAssociation(list, newList, value);
            }
        } else {
            int len = list.GetLength();

            for (int i = 1; i <= len; i++) {
                using var value = list.GetValue(new DreamValue(i));

                if (value == second)
                    AddWithAssociation(list, newList, value);
            }
        }

        return new DreamValue(newList);
    }

    /// <summary>
    /// Adds the value and its associated value. A number has none: list[number] is an index, so it read another
    /// element or failed out of bounds (TGMC: armor_features_flags &amp; ARMOR_FIRE_RESISTANT).
    /// </summary>
    private static void AddWithAssociation(DreamList list, DreamList newList, DreamValue value) {
        newList.AddValue(value);
        if (value.Type == DreamValue.DreamValueType.Float)
            return;

        using var associativeValue = list.GetValue(value);
        if (!associativeValue.IsNull)
            newList.SetValue(value, associativeValue);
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
        // BYOND: the items of a not in b, then those of b not in a, each with its association
        if (first.TryGetValueAsIDreamList(out var list)) {
            second.TryGetValueAsIDreamList(out var secondList);
            DreamAssocList? newAList = null;
            DreamList? newList = null;
            if (list is DreamAssocList)
                newAList = objectTree.CreateAssocList();
            else
                newList = objectTree.CreateList();

            void Add(DreamValue value, IDreamList? from) {
                if (newList != null) {
                    newList.AddWithOperandAssoc(value, from);
                } else if (from != null && DreamList.TryGetOperandAssoc(from, value, out var assoc)) {
                    newAList!.SetValue(value, assoc);
                } else {
                    newAList!.SetValue(value, DreamValue.Null);
                }
            }

            foreach (var value in list.CopyToArray()) {
                if (secondList != null ? !secondList.ContainsValue(value) : value != second)
                    Add(value, list);
            }

            if (secondList != null) {
                foreach (var value in secondList.CopyToArray()) {
                    if (!list.ContainsValue(value))
                        Add(value, secondList);
                }
            } else if (!list.ContainsValue(second)) {
                Add(second, null);
            }

            return newList != null ? new DreamValue(newList) : new DreamValue(newAList!);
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

    // += -= |= &= can change an object in place. Then the reference is not written back, only dropped.

    /// <summary>
    /// True when a += b changes the object a in place: the caller drops the reference first, then calls <see cref="AppendInPlace"/>.
    /// Otherwise the caller calls <see cref="Append"/> and writes the result back.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryGetAppendTarget(DreamValue first, [NotNullWhen(true)] out DreamObject? target) {
        // An atom's pixloc += moves the atom, so it is written back. An icon += changes the icon, as in BYOND
        if (first.TryGetValueAsDreamObject(out target) && target != null && target is not DreamObjectPixloc)
            return true;

        target = null;
        return false;
    }

    /// <summary>a += b where a changes in place</summary>
    [MustDisposeResource]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DreamValue AppendInPlace(DreamObject target, DreamValue second) {
        return target.OperatorAppend(second);
    }

    /// <summary>The value part of a += b. The caller writes the result back.</summary>
    [MustDisposeResource]
    public static DreamValue Append(DreamValue first, DreamValue second, DMProcState state) {
        if (first.TryGetValueAsDreamResource(out _))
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

    /// <summary>
    /// The value part of a -= b. assigns is false when a changed in place:
    /// then the caller drops the reference and does not write the result back.
    /// </summary>
    [MustDisposeResource]
    public static DreamValue Remove(DreamValue first, DreamValue second, out bool assigns) {
        switch (first.Type) {
            case DreamValue.DreamValueType.DreamObject when !first.IsNull: {
                var firstObject = first.MustGetValueAsDreamObject()!;

                // An atom's pixloc -= moves the atom
                assigns = firstObject is DreamObjectPixloc;
                return firstObject.OperatorRemove(second);
            }
            case DreamValue.DreamValueType.DreamObject when first.IsNull: // null is treated as 0
            case DreamValue.DreamValueType.Float:
                if (second.Type != DreamValue.DreamValueType.Float && !second.IsNull)
                    goto default;

                // UnsafeGetValueAsFloat() so that null is treated as 0.
                assigns = true;
                return new DreamValue(first.UnsafeGetValueAsFloat() - second.UnsafeGetValueAsFloat());
            default:
                throw new DMException($"Invalid remove operation on {first} and {second}");
        }
    }

    /// <summary>
    /// The value part of a |= b. assigns is false when a changed in place:
    /// then the caller drops the reference and does not write the result back.
    /// </summary>
    [MustDisposeResource]
    public static DreamValue Combine(DreamValue first, DreamValue second, out bool assigns) {
        if (first.TryGetValueAsDreamObject(out var firstObj)) {
            if (firstObj != null) {
                assigns = false;
                return firstObj.OperatorCombine(second);
            }

            assigns = true;
            second.IncRef();
            return second;
        }

        assigns = true;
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

    /// <summary>
    /// The value part of a &amp;= b. assigns is false when a changed in place:
    /// then the caller drops the reference and does not write the result back.
    /// </summary>
    [MustDisposeResource]
    public static DreamValue Mask(DreamValue first, DreamValue second, out bool assigns) {
        assigns = true;
        switch (first.Type) {
            case DreamValue.DreamValueType.DreamObject when !first.IsNull:
                assigns = false;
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

    #region Comparisons

    /// <summary>a &gt; b. Owned result: a itself when b is reference-like, else 1 or 0.</summary>
    [MustDisposeResource]
    public static DreamValue GreaterThan(DreamValue first, DreamValue second) {
        if (TryGetReferenceComparisonResult(first, second, out var referenceResult)) {
            referenceResult.IncRef();
            return referenceResult;
        }

        return new DreamValue(IsGreaterThan(first, second) ? 1 : 0);
    }

    /// <summary>a &gt;= b. Owned result: a itself when b is reference-like, else 1 or 0.</summary>
    [MustDisposeResource]
    public static DreamValue GreaterThanOrEqual(DreamValue first, DreamValue second) {
        if (TryGetReferenceComparisonResult(first, second, out var referenceResult)) {
            referenceResult.IncRef();
            return referenceResult;
        }

        if (first.TryGetValueAsFloat(out float lhs) && lhs == 0.0 && second.IsNull) return new DreamValue(1);
        if (first.IsNull && second.TryGetValueAsFloat(out float rhs) && rhs == 0.0) return new DreamValue(1);
        if (first.IsNull && second.TryGetValueAsString(out var s) && s == "") return new DreamValue(1);
        return new DreamValue((IsEqual(first, second) || IsGreaterThan(first, second)) ? 1 : 0);
    }

    /// <summary>a &lt; b. Owned result: a itself when b is reference-like, else 1 or 0.</summary>
    [MustDisposeResource]
    public static DreamValue LessThan(DreamValue first, DreamValue second) {
        if (TryGetReferenceComparisonResult(first, second, out var referenceResult)) {
            referenceResult.IncRef();
            return referenceResult;
        }

        return new DreamValue(IsLessThan(first, second) ? 1 : 0);
    }

    /// <summary>a &lt;= b. Owned result: a itself when b is reference-like, else 1 or 0.</summary>
    [MustDisposeResource]
    public static DreamValue LessThanOrEqual(DreamValue first, DreamValue second) {
        if (TryGetReferenceComparisonResult(first, second, out var referenceResult)) {
            referenceResult.IncRef();
            return referenceResult;
        }

        if (first.TryGetValueAsFloat(out float lhs) && lhs == 0.0 && second.IsNull) return new DreamValue(1);
        if (first.IsNull && second.TryGetValueAsFloat(out float rhs) && rhs == 0.0) return new DreamValue(1);
        if (first.IsNull && second.TryGetValueAsString(out var s) && s == "") return new DreamValue(1);
        return new DreamValue((IsEqual(first, second) || IsLessThan(first, second)) ? 1 : 0);
    }

    /// <summary>start &lt;= value &lt;= end. Non-numbers count as 0.</summary>
    public static bool IsInRange(DreamValue value, DreamValue start, DreamValue end) {
        if (value.Type != DreamValue.DreamValueType.Float) value = new DreamValue(0f);
        if (start.Type != DreamValue.DreamValueType.Float) start = new DreamValue(0f);
        if (end.Type != DreamValue.DreamValueType.Float) end = new DreamValue(0f);

        return (IsEqual(start, value) || IsLessThan(start, value)) && (IsEqual(value, end) || IsLessThan(value, end));
    }

    /// <summary>The case test of switch: lower &lt;= value &lt;= upper</summary>
    public static bool IsInSwitchRange(DreamValue value, DreamValue lower, DreamValue upper) {
        bool matchesLower = IsGreaterThan(value, lower) || IsEqual(value, lower);
        bool matchesUpper = IsLessThan(value, upper) || IsEqual(value, upper);
        return matchesLower && matchesUpper;
    }

    /// <summary>The truth of a value, as in if(a)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsTruthy(DreamValue value) => value.IsTruthy();

    /// <summary>!a</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DreamValue Not(DreamValue value) => new(value.IsTruthy() ? 0 : 1);

    /// <summary>isnull(a)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsNull(DreamValue value) => value.IsNull;

    /// <summary>istype(value, typeValue)</summary>
    public static bool IsType(DreamValue value, DreamValue typeValue) {
        return TypeMatch(value, typeValue) != null;
    }

    /// <summary>astype(value, typeValue). Owned result: value itself or null.</summary>
    [MustDisposeResource]
    public static DreamValue AsType(DreamValue value, DreamValue typeValue) {
        var match = TypeMatch(value, typeValue);
        if (match == null)
            return DreamValue.Null;

        match.IncRef();
        return new DreamValue(match);
    }

    /// <summary>istype() with a type known at compile time</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsTypeDirect(DreamValue value, TreeEntry type) {
        return value.TryGetValueAsDreamObject(out var dreamObject) && dreamObject != null && dreamObject.IsSubtypeOf(type);
    }

    // The object in value when it is of the type, else null
    private static DreamObject? TypeMatch(DreamValue value, DreamValue typeValue) {
        TreeEntry? type;

        if (typeValue.TryGetValueAsDreamObject(out var typeObject)) {
            if (typeObject == null) {
                return null;
            }

            type = typeObject.ObjectDefinition.TreeEntry;
        } else if (typeValue.TryGetValueAsAppearance(out _)) {
            // /image matches an appearance
            return value.TryGetValueAsDreamObject<DreamObjectImage>(out var imageObject) ? imageObject : null;
        } else if (!typeValue.TryGetValueAsType(out type)) {
            return null;
        }

        if (value.TryGetValueAsDreamObject(out var dreamObject) && dreamObject != null && dreamObject.IsSubtypeOf(type))
            return dreamObject;

        return null;
    }

    /// <summary>value in listValue</summary>
    public static bool IsInList(DreamValue value, DreamValue listValue, DreamObjectTree objectTree) {
        if (!listValue.TryGetValueAsDreamObject(out var listObject) || listObject == null)
            return false;

        IDreamList? list;
        switch (listObject) {
            case DreamObjectAtom or DreamObjectWorld:
                using (var contents = listObject.GetVariable("contents"))
                    list = contents.MustGetValueAsDreamList();

                break;
            case DreamObjectSavefile savefile:
                list = new SavefileDirList(objectTree.List.ObjectDefinition, savefile);
                break;
            case IDreamList dreamList:
                list = dreamList;
                break;
            default:
                list = (IDreamList?)null;
                break;
        }

        // BYOND ignores all floats, strings, types, etc. here and just returns 0.
        return list != null && list.ContainsValue(value);
    }

    /// <summary>a == b</summary>
    public static bool IsEqual(DreamValue first, DreamValue second) {
        // Mismatched types are unequal, except that a modified type still compares
        // equal to the plain type it was derived from.
        if (first.Type != second.Type) {
            if (first.Type == DreamValue.DreamValueType.DreamType &&
                second.Type == DreamValue.DreamValueType.ModifiedDreamType)
                return first.MustGetValueAsType().Equals(second.MustGetValueAsType());

            if (first.Type == DreamValue.DreamValueType.ModifiedDreamType &&
                second.Type == DreamValue.DreamValueType.DreamType)
                return first.TryGetValueAsModifiedType(out var firstModified) &&
                    firstModified.Type.Equals(second.MustGetValueAsType());

            return false;
        }

        // Now we don't have to worry about null for the rest of this method
        switch (first.Type) {
            case DreamValue.DreamValueType.DreamObject: {
                DreamObject? firstValue = first.MustGetValueAsDreamObject();

                return firstValue == second.MustGetValueAsDreamObject();
            }
            case DreamValue.DreamValueType.Float: {
                float firstValue = first.MustGetValueAsFloat();

                // ReSharper disable once CompareOfFloatsByEqualityOperator
                return firstValue == second.MustGetValueAsFloat();
            }
            case DreamValue.DreamValueType.String: {
                string firstValue = first.MustGetValueAsString();

                return firstValue == second.MustGetValueAsString();
            }
            case DreamValue.DreamValueType.DreamType: {
                var firstValue = first.MustGetValueAsType();

                switch (second.Type) {
                    case DreamValue.DreamValueType.DreamType: return firstValue.Equals(second.MustGetValueAsType());
                    case DreamValue.DreamValueType.ModifiedDreamType: return firstValue.Equals(second.MustGetValueAsType());
                    case DreamValue.DreamValueType.Float:
                    case DreamValue.DreamValueType.DreamObject:
                    case DreamValue.DreamValueType.String: return false;
                }

                break;
            }
            case DreamValue.DreamValueType.ModifiedDreamType: {
                if (!first.TryGetValueAsModifiedType(out var firstValue))
                    return false;

                switch (second.Type) {
                    case DreamValue.DreamValueType.ModifiedDreamType:
                        return second.TryGetValueAsModifiedType(out var secondValue) && firstValue.Equals(secondValue);
                    case DreamValue.DreamValueType.DreamType: return firstValue.Type.Equals(second.MustGetValueAsType());
                    case DreamValue.DreamValueType.Float:
                    case DreamValue.DreamValueType.DreamObject:
                    case DreamValue.DreamValueType.String: return false;
                }

                break;
            }
            case DreamValue.DreamValueType.DreamProc:
                return first.MustGetValueAsProc() == second.MustGetValueAsProc();
            case DreamValue.DreamValueType.DreamResource: {
                DreamResource firstValue = first.MustGetValueAsDreamResource();

                DreamResource secondValue = second.MustGetValueAsDreamResource();

                if (firstValue.ResourcePath != secondValue.ResourcePath)
                    return false;
                // Two files in the cache can have the same name
                return !firstValue.OnlyInCache || !secondValue.OnlyInCache || firstValue.Id == secondValue.Id ||
                       firstValue.ResourceData.AsSpan().SequenceEqual(secondValue.ResourceData);
            }
            case DreamValue.DreamValueType.Appearance: {
                MutableAppearance firstValue = first.MustGetValueAsAppearance();

                return firstValue.Equals(second.MustGetValueAsAppearance());
            }
        }

        throw new NotImplementedException($"Equal comparison for {first} and {second} is not implemented");
    }

    public static bool IsEquivalent(DreamValue first, DreamValue second) {
        if (first.TryGetValueAsDreamObject<DreamObject>(out var firstObject)) {
            using var opResult = firstObject.OperatorEquivalent(second);

            return opResult.IsTruthy();
        }

        // Behaviour is otherwise equivalent (pun intended) to ==
        return IsEqual(first, second);
    }

    public static int Compare(DreamValue first, DreamValue second) {
        if (IsCompareEqual(first, second))
            return 0;

        return IsLessThan(first, second) ? -1 : 1;
    }

    private static bool IsCompareEqual(DreamValue first, DreamValue second) {
        if (IsEqual(first, second))
            return true;

        if (first.TryGetValueAsFloat(out var lhs) && lhs == 0.0f && second.IsNull)
            return true;

        if (first.IsNull && second.TryGetValueAsFloat(out var rhs) && rhs == 0.0f)
            return true;

        if (first.IsNull && second.TryGetValueAsString(out var str) && str == string.Empty)
            return true;

        return false;
    }

    private static bool TryGetReferenceComparisonResult(DreamValue first, DreamValue second,
        out DreamValue result) {
        // BYOND leaves the left operand untouched whenever the right operand is reference-like regardless of the left operand's runtime representation
        // The reverse is a runtime error: reference <op> null
        if (!second.IsNull && second.Type != DreamValue.DreamValueType.Float && second.Type != DreamValue.DreamValueType.String) {
            result = first;
            return true;
        }

        result = default;
        return false;
    }

    public static bool IsGreaterThan(DreamValue first, DreamValue second) {
        switch (first.Type) {
            case DreamValue.DreamValueType.Float when second.Type == DreamValue.DreamValueType.Float:
                return first.MustGetValueAsFloat() > second.MustGetValueAsFloat();
            case DreamValue.DreamValueType.Float when second.IsNull:
                return first.MustGetValueAsFloat() > 0;
            case DreamValue.DreamValueType.String when second.Type == DreamValue.DreamValueType.String:
                return string.Compare(first.MustGetValueAsString(), second.MustGetValueAsString(), StringComparison.Ordinal) > 0;
            default: {
                if (first.IsNull) {
                    if (second.Type == DreamValue.DreamValueType.Float) return 0 > second.MustGetValueAsFloat();
                    if (second.TryGetValueAsString(out _)) return false;
                    if (second.IsNull) return false;
                }

                throw new DMException("Invalid greater than comparison on " + first + " and " + second);
            }
        }
    }

    public static bool IsLessThan(DreamValue first, DreamValue second) {
        switch (first.Type) {
            case DreamValue.DreamValueType.Float when second.Type == DreamValue.DreamValueType.Float:
                return first.MustGetValueAsFloat() < second.MustGetValueAsFloat();
            case DreamValue.DreamValueType.Float when second.IsNull:
                return first.MustGetValueAsFloat() < 0;
            case DreamValue.DreamValueType.String when second.Type == DreamValue.DreamValueType.String:
                return string.Compare(first.MustGetValueAsString(), second.MustGetValueAsString(), StringComparison.Ordinal) < 0;
            default: {
                if (first.IsNull) {
                    if (second.Type == DreamValue.DreamValueType.Float) return 0 < second.MustGetValueAsFloat();
                    if (second.TryGetValueAsString(out var s)) return s != "";
                    if (second.IsNull) return false;
                }

                throw new DMException("Invalid less than comparison between " + first + " and " + second);
            }
        }
    }

    #endregion Comparisons

    #region Text

    /// <summary>
    /// Helper function of <see cref="FormatString"/> to handle text macros that are "suffix" (coming after the noun) pronouns
    /// </summary>
    /// <param name="formattedString"></param>
    /// <param name="interps"></param>
    /// <param name="prevInterpIndex"></param>
    /// <param name="pronouns">This should be in MALE,FEMALE,PLURAL,NEUTER order.</param>
    private static void HandleSuffixPronoun(ref StringBuilder formattedString, ReadOnlySpan<DreamValue> interps, int prevInterpIndex, string[] pronouns) {
        if (prevInterpIndex == -1 || prevInterpIndex >= interps.Length) // We should probably be throwing here
            return;
        if (!interps[prevInterpIndex].TryGetValueAsDreamObject<DreamObject>(out var dreamObject))
            return;
        if (!dreamObject.TryGetVariable("gender", out var objectGender)) // NOTE: in DM, this has to be a native property.
            return;
        if (!objectGender.TryGetValueAsString(out var genderStr))
            return;

        switch(genderStr) {
            case "male":
                formattedString.Append(pronouns[0]);
                return;
            case "female":
                formattedString.Append(pronouns[1]);
                return;
            case "plural":
                formattedString.Append(pronouns[2]);
                return;
            case "neuter":
                formattedString.Append(pronouns[3]);
                return;
            default:
                return;
        }
    }

    private static readonly (int Value, string Numeral)[] RomanNumerals = [
        (1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"),
        (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i")
    ];

    private static void ToRoman(ref StringBuilder formattedString, ReadOnlySpan<DreamValue> interps, int nextInterpIndex, bool upperCase) {
        if(!interps[nextInterpIndex].TryGetValueAsFloat(out float value)) {
            return;
        }

        if(float.IsNaN(value)) {
            formattedString.Append('-'); //BYOND prints - for this
            return;
        }

        if(value < 0) {
            formattedString.Append('-');
            value = MathF.Abs(value);
        }

        if (float.IsInfinity(value)) {
            formattedString.Append("inf");
            return;
        }

        var intValue = (int)value;
        foreach (var (numeralValue, numeral) in RomanNumerals) {
            for (; intValue >= numeralValue; intValue -= numeralValue)
                formattedString.Append(upperCase ? numeral.ToUpperInvariant() : numeral);
        }
    }

    /// <summary>
    /// "text [a] more [b]": fills the interpolations into unformattedString and runs the text macros.
    /// The interps are borrowed.
    /// </summary>
    // One builder kept between calls: a new one each time (with its buffers) was a tenth of the server's garbage
    [ThreadStatic] private static StringBuilder? _formatBuilder;

    public static string FormatString(string unformattedString, ReadOnlySpan<DreamValue> interps, DMProcState state) {
        // Taken while in use: an interpolated value can run DM code that formats a string too
        StringBuilder formattedString = _formatBuilder ?? new StringBuilder(256);
        _formatBuilder = null;
        formattedString.Clear();

        FormatSuffix? postPrefix = null; // Prefix that needs the effects of a suffix

        int nextInterpIndex = 0; // If we find a prefix macro, this is what it points to
        int prevInterpIndex = -1; // If we find a suffix macro, this is what it points to (treating -1 as a 'null' state here)

        foreach(char c in unformattedString) {
            if (!StringFormatEncoder.Decode(c, out var formatType)) {
                formattedString.Append(c);
                continue;
            }

            switch (formatType) {
                //Interp values
                case FormatSuffix.StringifyWithArticle:{
                    // TODO: use postPrefix for \th interpolation
                    formattedString.Append(StringifyForInterpolation(interps[nextInterpIndex], state, formattedString.Length == 0));
                    prevInterpIndex = nextInterpIndex;
                    nextInterpIndex++;
                    continue;
                }
                case FormatSuffix.ReferenceOfValue: {
                    var refStr = state.Proc.RefManager.GetRefString(interps[nextInterpIndex]);
                    formattedString.Append(refStr);

                    //suffix macro marker is not updated because suffixes do not point to \ref[] interpolations
                    nextInterpIndex++;
                    continue;
                }
                case FormatSuffix.StringifyNoArticle: {
                    if (interps[nextInterpIndex].TryGetValueAsDreamObject<DreamObject>(out var dreamObject)) {
                        if (dreamObject.TryOperatorStringify(state, out var operatorResult)) {
                            formattedString.Append(operatorResult.Stringify());
                            operatorResult.Dispose();
                        } else {
                            formattedString.Append(dreamObject.GetNameUnformatted());
                        }
                    } else if (postPrefix is not (FormatSuffix.LowerRoman or FormatSuffix.UpperRoman) &&
                               interps[nextInterpIndex].TryGetValueAsString(out var interpStr)) {
                        formattedString.Append(StringFormatDecoder.RemoveFormatting(interpStr));
                    }

                    // NOTE probably should put this above the TryGetAsDreamObject function and continue if formatting has occured
                    if(postPrefix != null) { // Cursed Hack
                        switch (postPrefix) {
                            case FormatSuffix.LowerRoman:
                                ToRoman(ref formattedString, interps, nextInterpIndex, false);
                                break;
                            case FormatSuffix.UpperRoman:
                                ToRoman(ref formattedString, interps, nextInterpIndex, true);
                                break;
                        }

                        postPrefix = null;
                    }

                    //Things that aren't objects or strings just print nothing in this case
                    prevInterpIndex = nextInterpIndex;
                    nextInterpIndex++;
                    continue;
                }
                case FormatSuffix.NoStringify:
                    prevInterpIndex = nextInterpIndex;
                    nextInterpIndex++;
                    break;

                //Macro values//
                //Prefix macros
                case FormatSuffix.UpperDefiniteArticle:
                case FormatSuffix.LowerDefiniteArticle: {
                    if (interps[nextInterpIndex].TryGetValueAsDreamObject<DreamObject>(out var dreamObject)) {
                        if (dreamObject.TryGetVariable("name", out var objectName)) {
                            string nameStr = objectName.Stringify();
                            if (!DreamObject.StringIsProper(nameStr)) {
                                formattedString.Append(formatType == FormatSuffix.UpperDefiniteArticle ? "The " : "the ");
                            }

                            objectName.Dispose();
                        }
                    } else if (interps[nextInterpIndex].TryGetValueAsString(out var textValue) && !DreamObject.StringIsProper(textValue)) {
                        formattedString.Append(formatType == FormatSuffix.UpperDefiniteArticle ? "The " : "the ");
                    }

                    continue;
                }
                case FormatSuffix.UpperIndefiniteArticle:
                case FormatSuffix.LowerIndefiniteArticle: {
                    var interpValue = interps[nextInterpIndex];
                    string displayName;
                    bool isPlural = false;

                    if (interpValue.TryGetValueAsDreamObject<DreamObject>(out var dreamObject)) {
                        displayName = dreamObject.GetRawName();

                        // Aayy babe whats ya pronouns
                        if (dreamObject.TryGetVariable("gender", out var gender) &&
                            gender.TryGetValueAsString(out var genderStr)) {
                            // NOTE: In Byond, this part does not work if var/gender is not a native property of this object.
                            isPlural = (genderStr == "plural");
                        }

                        gender.Dispose();
                    } else if (interpValue.TryGetValueAsString(out var interpStr)) {
                        displayName = interpStr;
                    } else {
                        break;
                    }

                    if (DreamObject.StringIsProper(displayName))
                        break; // Proper nouns don't need articles, I guess.

                    // saves some wordiness with the ternaries below
                    bool wasCapital = formatType == FormatSuffix.UpperIndefiniteArticle;

                    if (isPlural)
                        formattedString.Append(wasCapital ? "Some " : "some ");
                    else if (DreamObject.StringStartsWithVowel(displayName))
                        formattedString.Append(wasCapital ? "An " : "an ");
                    else
                        formattedString.Append(wasCapital ? "A " : "a ");

                    break;
                }
                //Suffix macros
                case FormatSuffix.UpperSubjectPronoun:
                    HandleSuffixPronoun(ref formattedString, interps, prevInterpIndex, new[] { "He", "She", "They", "It" });
                    break;
                case FormatSuffix.LowerSubjectPronoun:
                    HandleSuffixPronoun(ref formattedString, interps, prevInterpIndex, new[] { "he", "she", "they", "it" });
                    break;
                case FormatSuffix.UpperPossessiveAdjective:
                    HandleSuffixPronoun(ref formattedString, interps, prevInterpIndex, new[] { "His", "Her", "Their", "Its" });
                    break;
                case FormatSuffix.LowerPossessiveAdjective:
                    HandleSuffixPronoun(ref formattedString, interps, prevInterpIndex, new[] { "his", "her", "their", "its" });
                    break;
                case FormatSuffix.ObjectPronoun:
                    HandleSuffixPronoun(ref formattedString, interps, prevInterpIndex, new[] { "him", "her", "them", "it" });
                    break;
                case FormatSuffix.ReflexivePronoun:
                    HandleSuffixPronoun(ref formattedString, interps, prevInterpIndex, new[] { "himself", "herself", "themselves", "itself" });
                    break;
                case FormatSuffix.UpperPossessivePronoun:
                    HandleSuffixPronoun(ref formattedString, interps, prevInterpIndex, new[] { "His", "Hers", "Theirs", "Its" });
                    break;
                case FormatSuffix.LowerPossessivePronoun:
                    HandleSuffixPronoun(ref formattedString, interps, prevInterpIndex, new[] { "his", "hers", "theirs", "its" });
                    break;
                case FormatSuffix.PluralSuffix:
                    if (interps[prevInterpIndex].TryGetValueAsFloat(out var pluralNumber) && pluralNumber.Equals(1f))
                        continue;

                    formattedString.Append("s");
                    continue;
                case FormatSuffix.OrdinalIndicator:
                    var interp = interps[prevInterpIndex];
                    if (interp.TryGetValueAsInteger(out var ordinalNumber)) {
                        // For some mystical reason byond converts \th to integers
                        // This is slightly hacky but the only reliable way I know how to replace the number
                        // Need to call stringy to make sure its the right length to cut
                        formattedString.Length -= interps[prevInterpIndex].Stringify().Length;
                        formattedString.Append(ordinalNumber);
                        int lastDigits = ordinalNumber % 100;
                        formattedString.Append(lastDigits is < 0 or (>= 11 and <= 13) ? "th" : (lastDigits % 10) switch {
                            1 => "st",
                            2 => "nd",
                            3 => "rd",
                            _ => "th"
                        });
                    } else if (interp.IsNull) {
                        formattedString.Append("0th");
                    } else if(interp.TryGetValueAsString(out var interpString)) {
                        var lastIdx = formattedString.ToString().LastIndexOf(interpString);
                        if (lastIdx != -1) { // Can this even fail?
                            formattedString.Remove(lastIdx, interpString.Length);
                            formattedString.Append("0th");
                        }
                    } else if (interp.TryGetValueAsDreamObject(out var interpObj) && interpObj != null) {
                        var typeStr = interpObj.ObjectDefinition.Type;
                        var lastIdx = formattedString.ToString().LastIndexOf(typeStr);
                        if (lastIdx != -1) { // Can this even fail?
                            formattedString.Remove(lastIdx, typeStr.Length);
                            formattedString.Append("0th");
                        }
                    } else {
                        // TODO: if the preceding expression value is not a float, it should be replaced with 0 (0th)
                        // we support this behavior for some non-floats but not all, so just append 0th anyways for now
                        formattedString.Append("0th");
                    }

                    continue;
                case FormatSuffix.LowerRoman:
                    postPrefix = formatType;
                    continue;
                case FormatSuffix.UpperRoman:
                    postPrefix = formatType;
                    continue;
                case FormatSuffix.Icon:
                    AppendIconMacro(formattedString, interps[nextInterpIndex], state);
                    continue;
                default:
                    if (Enum.IsDefined(typeof(FormatSuffix), formatType)) {
                        //Likely an unimplemented text macro, ignore it
                        break;
                    }

                    throw new Exception("Invalid special character");
            }
        }

        var formatted = formattedString.ToString();
        if (formattedString.Capacity <= 8192)
            _formatBuilder = formattedString;
        return formatted;
    }

    /// <summary>
    /// "\icon[x]" as BYOND 516 writes it: &lt;IMG CLASS=icon SRC=[ref of the icon file] ICONSTATE='state'&gt;.
    /// An atom, image or appearance gives its icon and icon_state, an /icon its own file, a text only the state;
    /// anything else SRC=[0x0]. No ICONSTATE when the state is empty. Maptext draws it (runechat's icons).
    /// </summary>
    private static void AppendIconMacro(StringBuilder formattedString, DreamValue value, DMProcState state) {
        uint iconRef = 0;
        string? iconState = null;
        var resourceManager = state.Proc.DreamResourceManager;

        if (value.TryGetValueAsDreamObject<DreamObjectIcon>(out var iconObject)) {
            iconRef = state.Proc.RefManager.GetRef(new DreamValue(iconObject.Icon.GenerateDMI()));
        } else if (value.TryGetValueAsDreamResource(out _)) {
            iconRef = state.Proc.RefManager.GetRef(value);
        } else if (value.TryGetValueAsString(out var text)) {
            iconState = text;
        } else {
            int? iconId = null;
            if (value.TryGetValueAsDreamObject(out var dreamObject) && dreamObject != null) {
                // A mutable_appearance is read as it is: no appearance is made for it
                if (dreamObject is DreamObjectImage { IsMutableAppearance: true, MutableAppearance: { } mutable })
                    (iconId, iconState) = (mutable.Icon, mutable.IconState);
                else if (state.Proc.AtomManager.TryGetAppearance(dreamObject, out var appearance))
                    (iconId, iconState) = (appearance.Icon, appearance.IconState);
            } else if (value.TryGetValueAsAppearance(out var valueAppearance)) {
                (iconId, iconState) = (valueAppearance.Icon, valueAppearance.IconState);
            }

            if (iconId is { } id && resourceManager.TryLoadResource(id, out var iconResource))
                iconRef = state.Proc.RefManager.GetRef(new DreamValue(iconResource));
        }

        formattedString.Append("<IMG CLASS=icon SRC=[0x").Append(iconRef.ToString("x")).Append(']');
        if (!string.IsNullOrEmpty(iconState))
            formattedString.Append(" ICONSTATE='").Append(iconState).Append('\'');
        formattedString.Append('>');
    }

    /// <summary>addtext() and other joins of many values: the text values in order, others give nothing</summary>
    public static string Concatenate(ReadOnlySpan<DreamValue> values) {
        // An approximate guess at how big this string is going to be.
        int estimatedStringSize = values.Length * 10; // FIXME: We can do better with string size prediction here.
        var builder = new StringBuilder(estimatedStringSize);

        foreach (DreamValue add in values) {
            if (add.TryGetValueAsString(out var addStr)) {
                builder.Append(addStr);
            }
        }

        return builder.ToString();
    }

    private static string StringifyForInterpolation(DreamValue value, DMProcState state, bool atTextStart) {
        if (!value.TryGetValueAsDreamObject<DreamObject>(out var dreamObject)) {
            // BYOND drops \proper and \improper of embedded text (TG-20: "\improper Traitor" showed a "1")
            return value.TryGetValueAsString(out var text) ? StringFormatDecoder.RemoveNounMarkers(text) : value.Stringify();
        }

        if (!dreamObject.TryOperatorStringify(state, out var operatorResult))
            return dreamObject.GetTextName(atTextStart);

        string result = operatorResult.Stringify();
        operatorResult.Dispose();
        return result;
    }

    #endregion Text

    #region Fields and indexes

    /// <summary>a.b from the interpreter, with the string id of the name</summary>
    [MustDisposeResource]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DreamValue GetField(DreamValue owner, int fieldId, string field, AtomManager atomManager) {
        if (owner.Type == DreamValue.DreamValueType.DreamObject && owner.GetRawDreamObject() is { Deleted: false } ownerObj) {
            if (!ownerObj.TryGetVariable(fieldId, field, out var fieldValue))
                ThrowTypeHasNoField(field, ownerObj);

            return fieldValue;
        }

        return GetField(owner, field, atomManager);
    }

    /// <summary>a.b</summary>
    [MustDisposeResource]
    public static DreamValue GetField(DreamValue owner, string field, AtomManager atomManager) {
        if (owner.Type == DreamValue.DreamValueType.DreamObject) {
            var ownerObj = owner.GetRawDreamObject();
            if (ownerObj == null) {
                ThrowCannotGetFieldFromOwner(owner, field);
                return DreamValue.Null;
            }

            if (ownerObj.Deleted)
                return DreamValue.Null;

            if (!ownerObj.TryGetVariable(field, out var fieldValue))
                ThrowTypeHasNoField(field, ownerObj);

            return fieldValue;
        } else if (owner.TryGetValueAsProc(out var ownerProc)) {
            return ownerProc.GetField(field);
        } else if (owner.TryGetValueAsAppearance(out var appearance)) {
            if (!atomManager.TryGetBareAppearanceVar(appearance, field, out var appearanceValue))
                ThrowInvalidAppearanceVar(field);

            return appearanceValue;
        } else if (owner.TryGetValueAsDreamResource(out var resource)) {
            switch (field) {
                case "hash":
                    return resource.ResourceData is { } data
                        ? new DreamValue(Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant())
                        : DreamValue.Null;
                case "name":
                    return new DreamValue(resource.ResourcePath ?? string.Empty);
            }
        } else if (owner.TryGetValueAsType(out var ownerType)) {
            // The type's initial value. A var the type does not have is null, no runtime (BYOND 516;
            // Goonstation's IS_ABSTRACT reads type:_always_abstract from every type)
            return ownerType.TryGetTypeVar(field, out var val) ? val : DreamValue.Null;
        }

        ThrowCannotGetFieldFromOwner(owner, field);
        return DreamValue.Null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCannotGetFieldFromOwner(DreamValue owner, string field) {
        throw new DMException($"Cannot get field \"{field}\" from {owner}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidAppearanceVar(string field) {
        throw new DMException($"Invalid appearance var \"{field}\"");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowTypeHasNoField(string field, DreamObject ownerObj) {
        throw new DMException($"Type {ownerObj.ObjectDefinition.Type} has no field called \"{field}\"");
    }

    /// <summary>a.b = value. The var takes its own ref to value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetField(DreamValue owner, string field, DreamValue value) {
        if (!owner.TryGetValueAsDreamObject(out var ownerObj) || ownerObj == null)
            ThrowCannotAssignFieldOn(field, owner);

        ownerObj!.SetVariable(field, value);
    }

    /// <summary>a.b = value from the interpreter, with the string id of the name</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetField(DreamValue owner, int fieldId, string field, DreamValue value) {
        if (!owner.TryGetValueAsDreamObject(out var ownerObj) || ownerObj == null)
            ThrowCannotAssignFieldOn(field, owner);

        ownerObj!.SetVariable(fieldId, field, value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCannotAssignFieldOn(string field, DreamValue owner) {
        if (owner.Type == DreamValue.DreamValueType.Appearance)
            throw new DMException($"Static appearances are not modifiable. (Attempted to assign appearance.{field}.)");

        throw new DMException($"Cannot assign field \"{field}\" on {owner}");
    }

    /// <summary>a[b]</summary>
    [MustDisposeResource]
    public static DreamValue GetIndex(DreamValue indexing, DreamValue index, DMProcState state) {
        if (indexing.TryGetValueAsDreamList(out var listObj)) {
            return listObj.GetValue(index);
        }

        if (indexing.TryGetValueAsString(out string? strValue)) {
            if (!index.TryGetValueAsInteger(out int strIndex))
                ThrowAttemptedToIndexString(index);

            // BYOND: the index counts bytes, as copytext() does.
            var c = ByteText.CharAt(strValue, strIndex);
            if (c == null)
                throw new DMException("list index out of bounds");

            return new DreamValue(c);
        }

        if (indexing.TryGetValueAsDreamObject<DreamObject>(out var dreamObject)) {
            return dreamObject.OperatorIndex(index, state);
        }

        ThrowCannotGetIndex(indexing, index);
        return default;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCannotGetIndex(DreamValue indexing, DreamValue index) {
        throw new DMException($"Cannot get index {index} of {indexing}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowAttemptedToIndexString(DreamValue index) {
        throw new DMException($"Attempted to index string with {index}");
    }

    /// <summary>a[b] = value. The list takes its own ref to value.</summary>
    public static void SetIndex(DreamValue indexing, DreamValue index, DreamValue value, DMProcState state) {
        if (indexing.TryGetValueAsIDreamList(out var dreamList)) {
            // L[key] = value from a proc: the size its lists reach, for a new key table. Only a size: a hint left
            // after an error does not change what a list holds.
            DreamList.CurrentSizeHint = state.Proc.ListSizeHint;
            dreamList.SetValue(index, value);
            DreamList.CurrentSizeHint = null;
        } else if (indexing.TryGetValueAsDreamObject<DreamObject>(out var dreamObject)) {
            dreamObject.OperatorIndexAssign(index, state, value);
        } else {
            ThrowCannotAssignListIndex(index, indexing);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCannotAssignListIndex(DreamValue index, DreamValue indexing) {
        throw new DMException($"Cannot assign to index {index} of {indexing}");
    }

    #endregion Fields and indexes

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
