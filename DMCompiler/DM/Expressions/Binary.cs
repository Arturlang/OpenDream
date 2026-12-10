using System.Diagnostics.CodeAnalysis;
using DMCompiler.Bytecode;
using DMCompiler.Compiler;

namespace DMCompiler.DM.Expressions;

internal abstract class BinaryOp(Location location, DMExpression lhs, DMExpression rhs) : DMExpression(location) {
    protected DMExpression LHS { get; } = lhs;
    protected DMExpression RHS { get; } = rhs;

    public override DMComplexValueType ValType => LHS.ValType;
    public override bool PathIsFuzzy => true;

    public override bool HasSideEffects => LHS.HasSideEffects || RHS.HasSideEffects;
    public override bool ReadsOnlyLocals => LHS.ReadsOnlyLocals && RHS.ReadsOnlyLocals;
    public override bool WritesLocals => LHS.WritesLocals || RHS.WritesLocals;
}

#region Simple

// x + y
internal sealed class Add(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Number lhsNum && rhs is Number rhsNum) {
            constant = new Number(Location, lhsNum.Value + rhsNum.Value);
        } else if (lhs is String lhsString && rhs is String rhsString) {
            constant = new String(Location, lhsString.Value + rhsString.Value);
        } else {
            constant = null;
            return false;
        }

        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.Add();
    }
}

// x - y
internal sealed class Subtract(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Number lhsNum && rhs is Number rhsNum) {
            constant = new Number(Location, lhsNum.Value - rhsNum.Value);
        } else {
            constant = null;
            return false;
        }

        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.Subtract();
    }
}

// x * y
internal sealed class Multiply(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Number lhsNum && rhs is Number rhsNum) {
            constant = new Number(Location, lhsNum.Value * rhsNum.Value);
        } else {
            constant = null;
            return false;
        }

        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.Multiply();
    }
}

// x / y
internal sealed class Divide(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Number lhsNum && rhs is Number rhsNum) {
            constant = new Number(Location, lhsNum.Value / rhsNum.Value);
        } else if (rhs is Null) {
            compiler.Emit(WarningCode.BadExpression, Location, "Division by null is invalid");
            constant = null;
            return false;
        } else {
            constant = null;
            return false;
        }

        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.Divide();
    }
}

// x % y
internal sealed class Modulo(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Number lhsNum && rhs is Number rhsNum) {
            constant = new Number(Location, (int)lhsNum.Value % (int)rhsNum.Value);
        } else {
            constant = null;
            return false;
        }

        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.Modulus();
    }
}

// x %% y
internal sealed class ModuloModulo(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Number lhsNum && rhs is Number rhsNum) {
            // BYOND docs say that A %% B is equivalent to B * fract(A/B)
            var fraction = lhsNum.Value / rhsNum.Value;
            fraction -= MathF.Truncate(fraction);
            constant = new Number(Location, fraction * rhsNum.Value);
        } else {
            constant = null;
            return false;
        }

        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.ModulusModulus();
    }
}

// x ** y
internal sealed class Power(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Number lhsNum && rhs is Number rhsNum) {
            constant = new Number(Location, MathF.Pow(lhsNum.Value, rhsNum.Value));
        } else {
            constant = null;
            return false;
        }

        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.Power();
    }
}

// x << y
internal sealed class LeftShift(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Number lhsNum && rhs is Number rhsNum) {
            constant = new Number(Location, SharedOperations.BitShiftLeft((int)lhsNum.Value, (int)rhsNum.Value));
        } else {
            constant = null;
            return false;
        }

        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.BitShiftLeft();
    }
}

// x >> y
internal sealed class RightShift(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Number lhsNum && rhs is Number rhsNum) {
            constant = new Number(Location, SharedOperations.BitShiftRight((int)lhsNum.Value, (int)rhsNum.Value));
        } else {
            constant = null;
            return false;
        }

        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.BitShiftRight();
    }
}

// x & y
internal sealed class BinaryAnd(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool PathIsFuzzy => true;

    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Number lhsNum && rhs is Number rhsNum) {
            constant = new Number(Location, ((int)lhsNum.Value) & ((int)rhsNum.Value));
        } else {
            constant = null;
            return false;
        }

        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.BinaryAnd();
    }
}

// x ^ y
internal sealed class BinaryXor(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Number lhsNum && rhs is Number rhsNum) {
            constant = new Number(Location, ((int)lhsNum.Value) ^ ((int)rhsNum.Value));
        } else {
            constant = null;
            return false;
        }

        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.BinaryXor();
    }
}

// x | y
internal sealed class BinaryOr(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Number lhsNum && rhs is Number rhsNum) {
            constant = new Number(Location, ((int)lhsNum.Value) | ((int)rhsNum.Value));
        } else {
            constant = null;
            return false;
        }

        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.BinaryOr();
    }
}

// x == y
internal sealed class Equal(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override void EmitPushValue(ExpressionContext ctx) {
        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.Equal();
    }
}

// x != y
internal sealed class NotEqual(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override void EmitPushValue(ExpressionContext ctx) {
        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.NotEqual();
    }
}

// x ~= y
internal sealed class Equivalent(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override void EmitPushValue(ExpressionContext ctx) {
        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.Equivalent();
    }
}

// x ~! y
internal sealed class NotEquivalent(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override void EmitPushValue(ExpressionContext ctx) {
        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.NotEquivalent();
    }
}

// x > y
internal sealed class GreaterThan(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Null && rhs is Number rhsNum1) {
            constant = new Number(Location, (0 > rhsNum1.Value) ? 1 : 0);
        } else if (lhs is Number lhsNum && rhs is Number rhsNum2) {
            constant = new Number(Location, (lhsNum.Value > rhsNum2.Value) ? 1 : 0);
        } else {
            constant = null;
            return false;
        }

        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.GreaterThan();
    }
}

// x >= y
internal sealed class GreaterThanOrEqual(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.GreaterThanOrEqual();
    }

    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Null && rhs is Number rhsNum1) {
            constant = new Number(Location, (0 >= rhsNum1.Value) ? 1 : 0);
        } else if (lhs is Number lhsNum && rhs is Number rhsNum2) {
            constant = new Number(Location, (lhsNum.Value >= rhsNum2.Value) ? 1 : 0);
        } else {
            constant = null;
            return false;
        }

        return true;
    }
}

// x < y
internal sealed class LessThan(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.LessThan();
    }

    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Null && rhs is Number rhsNum1) {
            constant = new Number(Location, (0 < rhsNum1.Value) ? 1 : 0);
        } else if (lhs is Number lhsNum && rhs is Number rhsNum2) {
            constant = new Number(Location, (lhsNum.Value < rhsNum2.Value) ? 1 : 0);
        } else {
            constant = null;
            return false;
        }

        return true;
    }
}

// x <= y
internal sealed class LessThanOrEqual(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.LessThanOrEqual();
    }

    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Null && rhs is Number rhsNum1) {
            constant = new Number(Location, (0 <= rhsNum1.Value) ? 1 : 0);
        } else if (lhs is Number lhsNum && rhs is Number rhsNum2) {
            constant = new Number(Location, (lhsNum.Value <= rhsNum2.Value) ? 1 : 0);
        } else {
            constant = null;
            return false;
        }

        return true;
    }
}

// x <=> y
internal sealed class Compare(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.Compare();
    }

    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!LHS.TryAsConstant(compiler, out var lhs) || !RHS.TryAsConstant(compiler, out var rhs)) {
            constant = null;
            return false;
        }

        if (lhs is Null && rhs is Number rhsNum) {
            constant = new Number(Location, Math.Sign(-rhsNum.Value));
        } else if (lhs is Number lhsNum && rhs is Null) {
            constant = new Number(Location, Math.Sign(lhsNum.Value));
        } else if (lhs is Number lhsNum2 && rhs is Number rhsNum2) {
            constant = new Number(Location, Math.Sign(lhsNum2.Value - rhsNum2.Value));
        } else {
            constant = null;
            return false;
        }

        return true;
    }
}

// x || y
internal sealed class Or(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (LHS.TryAsConstant(compiler, out var lhs)) {
            if (lhs.IsTruthy()) {
                constant = lhs;
                return true;
            }

            if (RHS.TryAsConstant(compiler, out var rhs)) {
                constant = rhs;
                return true;
            }
        }

        constant = null;
        return false;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        string endLabel = ctx.Proc.NewLabelName();

        LHS.EmitPushValue(ctx);
        ctx.Proc.BooleanOr(endLabel);
        RHS.EmitPushValue(ctx);
        ctx.Proc.AddLabel(endLabel);
    }
}

// x && y
internal sealed class And(Location location, DMExpression lhs, DMExpression rhs) : BinaryOp(location, lhs, rhs) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (LHS.TryAsConstant(compiler, out var lhs) && !lhs.IsTruthy()) {
            constant = lhs;
            return true;
        }

        if (RHS.TryAsConstant(compiler, out var rhs)) {
            constant = rhs;
            return true;
        }

        constant = null;
        return false;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (LHS.TryAsConstant(ctx.Compiler, out var lhs)) {
            if (lhs.IsTruthy()) {
                if (RHS.TryAsConstant(ctx.Compiler, out var constant)) {
                    constant.EmitPushValue(ctx);
                    return;
                }

                RHS.EmitPushValue(ctx);
                return;
            }

            lhs.EmitPushValue(ctx);
            return;
        }

        string endLabel = ctx.Proc.NewLabelName();

        LHS.EmitPushValue(ctx);
        ctx.Proc.BooleanAnd(endLabel);
        RHS.EmitPushValue(ctx);
        ctx.Proc.AddLabel(endLabel);
    }
}

// x in y
internal sealed class In(Location location, DMExpression expr, DMExpression container) : BinaryOp(location, expr, container) {
    public override void EmitPushValue(ExpressionContext ctx) {
        LHS.EmitPushValue(ctx);
        RHS.EmitPushValue(ctx);
        ctx.Proc.IsInList();
    }
}

#endregion

#region Compound Assignment

internal abstract class AssignmentBinaryOp(Location location, DMExpression lhs, DMExpression rhs)
    : BinaryOp(location, lhs, rhs) {
    /// <summary>
    /// Generic interface for emitting the assignment operation. Has its conditionality and reference generation already handled.
    /// </summary>
    /// <remarks>You should always make use of the reference argument, unless you totally override AssignmentBinaryOp's EmitPushValue method.</remarks>
    /// <param name="ctx"></param>
    /// <param name="reference">A reference to the LHS emitted via <see cref="DMExpression.EmitReference(ExpressionContext,string,DMExpression.ShortCircuitMode)"/></param>
    /// <param name="endLabel"></param>
    protected abstract void EmitOp(ExpressionContext ctx, DMReference reference, string endLabel);

    public override bool HasSideEffects => true;
    public override bool ReadsOnlyLocals => false;
    public override bool WritesLocals => LHS is not (Field or GlobalField or Dereference) || LHS.WritesLocals || RHS.WritesLocals;
    public DMExpression Target => LHS;

    /// <summary>False for an op that evaluates its right side only on some condition (&amp;&amp;=, ||=)</summary>
    protected virtual bool CanEvaluateRhsFirst => true;

    // True while the right side is on the stack under the reference's operands
    private bool _rhsPushed;

    public override void EmitPushValue(ExpressionContext ctx) {
        // initial(v) and (v op= x) are references only for the ops that read v first (BYOND: "bad assignment")
        if (LHS is Initial or AssignmentBinaryOp && this is Assignment or AssignmentInto) {
            ctx.Compiler.Emit(WarningCode.BadExpression, Location, "attempt to reference r-value");
            ctx.Proc.PushNullAndError();
            return;
        }

        string endLabel = ctx.Proc.NewLabelName();

        if (CanEvaluateRhsFirst && LHS is Dereference lhs && lhs.NeedsRhsFirst(RHS, ctx.Compiler)) {
            // BYOND evaluates the right side before the left side's operands (L[i] = i++).
            // The value then moves up over the operands.
            RHS.EmitPushValue(ctx);
            DMReference reference = LHS.EmitReference(ctx, endLabel);
            var operands = reference.RefType switch {
                DMReference.Type.Field => 1,
                DMReference.Type.ListIndex => 2,
                _ => 0
            };

            if (operands > 0)
                ctx.Proc.RaiseValue(operands);

            _rhsPushed = true;
            try {
                EmitOp(ctx, reference, endLabel);
            } finally {
                _rhsPushed = false;
            }
        } else {
            DMReference reference = LHS.EmitReference(ctx, endLabel);
            EmitOp(ctx, reference, endLabel);
        }

        ctx.Proc.AddLabel(endLabel);
    }

    // BYOND: (v op= x) op= y does the inner op, then the outer op on v. v is evaluated again.
    public override DMReference EmitReference(ExpressionContext ctx, string endLabel, ShortCircuitMode shortCircuitMode = ShortCircuitMode.KeepNull) {
        EmitPushValue(ctx);
        ctx.Proc.Pop();

        var target = LHS;
        while (target is AssignmentBinaryOp assign)
            target = assign.LHS;

        return target.EmitReference(ctx, endLabel, shortCircuitMode);
    }

    /// <summary>Pushes the right side, unless it is on the stack already</summary>
    protected void EmitRhs(ExpressionContext ctx) {
        if (!_rhsPushed)
            RHS.EmitPushValue(ctx);
    }
}

// x = y
internal sealed class Assignment(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    public DMExpression Right => RHS;

    public override DreamPath? Path => LHS.Path;

    protected override void EmitOp(ExpressionContext ctx, DMReference reference, string endLabel) {
        EmitRhs(ctx);
        ctx.Proc.Assign(reference);

        if (!LHS.ValType.MatchesType(ctx.Compiler, RHS.ValType) && !LHS.ValType.IsUnimplemented) {
            if (ctx.Compiler.Settings.SkipAnythingTypecheck && RHS.ValType.IsAnything)
                return;

            ctx.Compiler.Emit(WarningCode.InvalidVarType, Location,
                $"Invalid var type {RHS.ValType}, expected {LHS.ValType}");
        }
    }
}

// x := y
internal sealed class AssignmentInto(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    public override DreamPath? Path => LHS.Path;

    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        EmitRhs(ctx);
        ctx.Proc.AssignInto(reference);
    }
}

// x += y
internal sealed class Append(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        EmitRhs(ctx);
        ctx.Proc.Append(reference);
    }
}

// x |= y
internal sealed class Combine(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        EmitRhs(ctx);
        ctx.Proc.Combine(reference);
    }
}

// x -= y
internal sealed class Remove(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        EmitRhs(ctx);
        ctx.Proc.Remove(reference);
    }
}

// x &= y
internal sealed class Mask(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        EmitRhs(ctx);
        ctx.Proc.Mask(reference);
    }
}

// x &&= y
internal sealed class LogicalAndAssign(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    protected override bool CanEvaluateRhsFirst => false;

    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        ctx.Proc.JumpIfFalseReference(reference, endLabel);
        RHS.EmitPushValue(ctx);
        ctx.Proc.Assign(reference);
    }
}

// x ||= y
internal sealed class LogicalOrAssign(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    protected override bool CanEvaluateRhsFirst => false;

    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        ctx.Proc.JumpIfTrueReference(reference, endLabel);
        RHS.EmitPushValue(ctx);
        ctx.Proc.Assign(reference);
    }
}

// x *= y
internal sealed class MultiplyAssign(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        EmitRhs(ctx);
        ctx.Proc.MultiplyReference(reference);
    }
}

// x /= y
internal sealed class DivideAssign(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        EmitRhs(ctx);
        ctx.Proc.DivideReference(reference);
    }
}

// x <<= y
internal sealed class LeftShiftAssign(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        EmitRhs(ctx);
        ctx.Proc.BitShiftLeftReference(reference);
    }
}

// x >>= y
internal sealed class RightShiftAssign(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        EmitRhs(ctx);
        ctx.Proc.BitShiftRightReference(reference);
    }
}

// x ^= y
internal sealed class XorAssign(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        EmitRhs(ctx);
        ctx.Proc.BinaryXorReference(reference);
    }
}

// x %= y
internal sealed class ModulusAssign(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        EmitRhs(ctx);
        ctx.Proc.ModulusReference(reference);
    }
}

// x %%= y
internal sealed class ModulusModulusAssign(Location location, DMExpression lhs, DMExpression rhs) : AssignmentBinaryOp(location, lhs, rhs) {
    protected override void EmitOp(ExpressionContext ctx, DMReference reference,
        string endLabel) {
        EmitRhs(ctx);
        ctx.Proc.ModulusModulusReference(reference);
    }
}

#endregion
