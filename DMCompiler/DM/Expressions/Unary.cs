using System.Diagnostics.CodeAnalysis;
using DMCompiler.Bytecode;

namespace DMCompiler.DM.Expressions;

internal abstract class UnaryOp(Location location, DMExpression expr) : DMExpression(location) {
    protected DMExpression Expr { get; } = expr;

    public override bool HasSideEffects => Expr.HasSideEffects;
    public override bool ReadsOnlyLocals => Expr.ReadsOnlyLocals;
    public override bool WritesLocals => Expr.WritesLocals;
}

// -x
internal sealed class Negate(Location location, DMExpression expr) : UnaryOp(location, expr) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!Expr.TryAsConstant(compiler, out constant) || constant is not Number number)
            return false;

        // BYOND folds -x as 0 - x: 0, not -0, and a NaN keeps its sign (-1.#IND is "NaN")
        var value = number.Value;
        constant = new Number(Location, value == 0 ? 0 : float.IsNaN(value) ? value : -value);
        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        Expr.EmitPushValue(ctx);
        ctx.Proc.Negate();
    }
}

// !x
internal sealed class Not(Location location, DMExpression expr) : UnaryOp(location, expr) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!Expr.TryAsConstant(compiler, out constant)) return false;

        constant = new Number(Location, constant.IsTruthy() ? 0 : 1);
        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        Expr.EmitPushValue(ctx);
        ctx.Proc.Not();
    }
}

// ~x
internal sealed class BinaryNot(Location location, DMExpression expr) : UnaryOp(location, expr) {
    public override bool TryAsConstant(DMCompiler compiler, [NotNullWhen(true)] out Constant? constant) {
        if (!Expr.TryAsConstant(compiler, out constant) || constant is not Number constantNum)
            return false;

        constant = new Number(Location, (~(int)constantNum.Value) & 0xFFFFFF);
        return true;
    }

    public override void EmitPushValue(ExpressionContext ctx) {
        if (TryAsConstant(ctx.Compiler, out var constant)) {
            constant.EmitPushValue(ctx);
            return;
        }

        Expr.EmitPushValue(ctx);
        ctx.Proc.BinaryNot();
    }
}

internal abstract class AssignmentUnaryOp(Location location, DMExpression expr) : UnaryOp(location, expr) {
    public override bool HasSideEffects => true;
    public override bool ReadsOnlyLocals => false;
    public override bool WritesLocals => Expr is not (Field or GlobalField or Dereference) || Expr.WritesLocals;

    protected abstract void EmitOp(DMProc proc, DMReference reference);

    public override void EmitPushValue(ExpressionContext ctx) {
        string endLabel = ctx.Proc.NewLabelName();

        // BYOND: (v op= x)++ is v++. The op= does not run.
        var target = Expr;
        while (target is AssignmentBinaryOp assign)
            target = assign.Target;

        DMReference reference = target.EmitReference(ctx, endLabel);
        EmitOp(ctx.Proc, reference);

        ctx.Proc.AddLabel(endLabel);
    }
}

// ++x
internal sealed class PreIncrement(Location location, DMExpression expr) : AssignmentUnaryOp(location, expr) {
    protected override void EmitOp(DMProc proc, DMReference reference) {
        proc.PreIncrement(reference);
    }
}

// x++
internal sealed class PostIncrement(Location location, DMExpression expr) : AssignmentUnaryOp(location, expr) {
    protected override void EmitOp(DMProc proc, DMReference reference) {
        proc.Increment(reference);
    }
}

// --x
internal sealed class PreDecrement(Location location, DMExpression expr) : AssignmentUnaryOp(location, expr) {
    protected override void EmitOp(DMProc proc, DMReference reference) {
        proc.PreDecrement(reference);
    }
}

// x--
internal sealed class PostDecrement(Location location, DMExpression expr) : AssignmentUnaryOp(location, expr) {
    protected override void EmitOp(DMProc proc, DMReference reference) {
        proc.Decrement(reference);
    }
}

// &x
internal sealed class PointerRef(Location location, DMExpression expr) : UnaryOp(location, expr) {
    public override void EmitPushValue(ExpressionContext ctx) {
        Expr.EmitPushValue(ctx);
        ctx.Compiler.UnimplementedWarning(Location, "Pointers are currently unimplemented and identifiers will be treated as normal variables.");
    }

    public override DMReference EmitReference(ExpressionContext ctx, string endLabel,
        ShortCircuitMode shortCircuitMode = ShortCircuitMode.KeepNull) {
        return Expr.EmitReference(ctx, endLabel, shortCircuitMode);
    }
}

// *x
internal sealed class PointerDeref(Location location, DMExpression expr) : UnaryOp(location, expr) {
    public override void EmitPushValue(ExpressionContext ctx) {
        Expr.EmitPushValue(ctx);
        ctx.Compiler.UnimplementedWarning(Location, "Pointers are currently unimplemented and identifiers will be treated as normal variables.");
    }

    public override DMReference EmitReference(ExpressionContext ctx, string endLabel,
        ShortCircuitMode shortCircuitMode = ShortCircuitMode.KeepNull) {
        return Expr.EmitReference(ctx, endLabel, shortCircuitMode);
    }
}
