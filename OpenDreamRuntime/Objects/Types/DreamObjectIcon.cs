using OpenDreamRuntime.Procs;
using OpenDreamShared.Dream;

namespace OpenDreamRuntime.Objects.Types;

public sealed class DreamObjectIcon : DreamObject {
    public DreamIcon Icon;

    public DreamObjectIcon(DreamObjectDefinition objectDefinition) : base(objectDefinition) {
        Icon = new(DreamManager, DreamResourceManager);
    }

    public override void Initialize(DreamProcArguments args) {
        base.Initialize(args);

        // TODO confirm BYOND behavior of invalid args for icon, dir, and frame
        DreamValue icon = args.GetArgument(0);
        DreamValue state = args.GetArgument(1);
        DreamValue dir = args.GetArgument(2);
        DreamValue frame = args.GetArgument(3);
        DreamValue moving = args.GetArgument(4);

        if (!icon.IsNull) {
            if (icon.TryGetValueAsDreamObject<DreamObjectIcon>(out var iconObj)) {
                // Copy directly only when no constructor selectors were supplied; otherwise filter the source DMI.
                if (state.IsNull && dir.IsNull && frame.IsNull && moving.IsNull) {
                    Icon.CopyFrom(iconObj.Icon);
                } else {
                    Icon.InsertStates(iconObj.Icon.GeneratePixels(), state, dir, frame, isConstructor: true);
                }
            } else {
                if (!DreamResourceManager.TryLoadIcon(icon, out var iconRsc))
                    throw new DMException($"Cannot create an icon from {icon}");

                Icon.InsertStates(iconRsc, state, dir, frame, isConstructor: true);
            }
        }
    }

    protected override bool TryGetVar(string varName, out DreamValue value) {
        switch (varName) {
            case "icon":
                // TODO: Figure out what this gives you (whatever ref ID 0xC is)
                value = DreamValue.Null;
                return true;
            default:
                return base.TryGetVar(varName, out value);
        }
    }

    protected override void SetVar(string varName, DreamValue value) {
        switch (varName) {
            case "icon":
                break;
            default:
                base.SetVar(varName, value);
                break;
        }
    }

    // Icon arithmetic, as in BYOND: + - * with a color text, another icon, or (only *) a number.
    // The plain operators give a new icon. += -= *= change this icon.
    public override DreamValue OperatorAdd(DreamValue b, DMProcState state) =>
        BlendNew(b, DreamIconOperationBlend.BlendType.Add);

    public override DreamValue OperatorSubtract(DreamValue b, DMProcState state) =>
        BlendNew(b, DreamIconOperationBlend.BlendType.Subtract);

    public override DreamValue OperatorMultiply(DreamValue b, DMProcState state) =>
        BlendNew(b, DreamIconOperationBlend.BlendType.Multiply);

    public override DreamValue OperatorMultiplyRef(DreamValue b, DMProcState state) =>
        BlendInPlace(b, DreamIconOperationBlend.BlendType.Multiply);

    public override DreamValue OperatorAppend(DreamValue b) =>
        BlendInPlace(b, DreamIconOperationBlend.BlendType.Add);

    public override DreamValue OperatorRemove(DreamValue b) =>
        BlendInPlace(b, DreamIconOperationBlend.BlendType.Subtract);

    private DreamValue BlendNew(DreamValue b, DreamIconOperationBlend.BlendType type) {
        var result = ObjectTree.CreateObject<DreamObjectIcon>(ObjectTree.Icon);
        result.Icon.CopyFrom(Icon);
        try {
            ApplyArithmetic(result.Icon, b, type);
        } catch {
            result.DecRef();
            throw;
        }

        return new DreamValue(result);
    }

    private DreamValue BlendInPlace(DreamValue b, DreamIconOperationBlend.BlendType type) {
        ApplyArithmetic(Icon, b, type);
        IncRef();
        return new DreamValue(this);
    }

    /// <summary>One step of icon arithmetic on <paramref name="icon"/>. Other operands give "bad icon operation".</summary>
    public static void ApplyArithmetic(DreamIcon icon, DreamValue b, DreamIconOperationBlend.BlendType type) {
        if (b.TryGetValueAsString(out var colorText)) {
            if (!ColorHelpers.TryParseColor(colorText, out var color))
                throw new DMException("bad icon operation");

            icon.ApplyOperation(new DreamIconOperationBlendColor(type, 1, 1, color));
        } else if (b.TryGetValueAsFloat(out var factor)) {
            if (type != DreamIconOperationBlend.BlendType.Multiply || factor < 0)
                throw new DMException("bad icon operation");

            icon.ApplyOperation(new DreamIconOperationSetIntensity(factor, factor, factor));
        } else if (b.TryGetValueAsDreamObject<DreamObjectIcon>(out _) || b.TryGetValueAsDreamResource(out _)) {
            icon.ApplyOperation(new DreamIconOperationBlendImage(type, 1, 1, b));
        } else {
            throw new DMException("bad icon operation");
        }
    }

    public DreamObjectIcon Clone() {
        var newIcon = new DreamObjectIcon(ObjectDefinition) {
            Icon = new(DreamManager, DreamResourceManager)
        };
        newIcon.Icon.CopyFrom(Icon);

        return newIcon;
    }

    public void Turn(DreamValue angle) {
        if(Icon.Width != Icon.Height)
            return;

        if (!angle.TryGetValueAsFloat(out var degrees) || degrees == 0)
            return;

        Icon.ApplyOperation(new DreamIconOperationTurn(degrees));
    }
}
