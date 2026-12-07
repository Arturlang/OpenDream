using OpenDreamRuntime.Procs;
using OpenDreamShared.Dream;


namespace OpenDreamRuntime.Objects.Types;

public sealed class DreamObjectGenerator(DreamObjectDefinition objectDefinition) : DreamObject(objectDefinition) {
    public IGenerator Generator { get; private set; } = default!;

    public override void Initialize(DreamProcArguments args) {
        // A type that is not text is "num"
        var type = args.GetArgument(0);
        if (!type.TryGetValueAsString(out var typeStr))
            typeStr = "num";

        var a = args.GetArgument(1);
        var b = args.GetArgument(2);
        var distribution = DistributionNumberToEnum((int)args.GetArgument(3).UnsafeGetValueAsFloat());

        switch (typeStr) {
            case "num":
            case "circle":
            case "sphere": {
                // Bounds that are not numbers are 0, and they are not swapped
                a.TryGetValueAsFloat(out var low);
                b.TryGetValueAsFloat(out var high);

                Generator = typeStr switch {
                    "num" => new GeneratorNum(low, high, distribution),
                    "circle" => new GeneratorCircle(low, high, distribution),
                    "sphere" => new GeneratorSphere(low, high, distribution),
                    _ => throw new ArgumentOutOfRangeException()
                };

                break;
            }
            case "vector":
            case "box": {
                if (!IsVectorOrList(a) || !IsVectorOrList(b))
                    throw new DMException("expected vector or list");

                var low = DreamObjectVector.CreateFromValue(a, ObjectTree);
                var high = DreamObjectVector.CreateFromValue(b, ObjectTree);

                if (low.Is3D || high.Is3D)
                    Generator = typeStr == "vector"
                        ? new GeneratorVector3(low.AsVector3, high.AsVector3, distribution)
                        : new GeneratorBox3(low.AsVector3, high.AsVector3, distribution);
                else
                    Generator = typeStr == "vector"
                        ? new GeneratorVector2(low.AsVector2, high.AsVector2, distribution)
                        : new GeneratorBox2(low.AsVector2, high.AsVector2, distribution);

                low.DecRef();
                high.DecRef();
                break;
            }
            case "square":
            case "cube": {
                // A number is the same size on each axis (TGMC: generator(GEN_SQUARE, 0, 112, LINEAR_RAND)); it was 0
                var low = a.TryGetValueAsFloat(out var lowNum) ? DreamObjectVector.Create(ObjectTree, lowNum, lowNum, lowNum, typeStr == "cube")
                    : DreamObjectVector.CreateFromValue(a, ObjectTree);
                var high = b.TryGetValueAsFloat(out var highNum) ? DreamObjectVector.Create(ObjectTree, highNum, highNum, highNum, typeStr == "cube")
                    : DreamObjectVector.CreateFromValue(b, ObjectTree);

                try {
                    Generator = typeStr switch {
                        "square" => new GeneratorSquare(low.AsVector2, high.AsVector2, distribution),
                        "cube" => new GeneratorCube(low.AsVector3, high.AsVector3, distribution),
                        _ => throw new ArgumentOutOfRangeException()
                    };

                    break;
                } finally {
                    low.DecRef();
                    high.DecRef();
                }
            }
            case "color": {
                a.TryGetValueAsString(out var lowText);
                b.TryGetValueAsString(out var highText);
                ColorHelpers.TryParseColor(lowText ?? "", out var lowColor);
                ColorHelpers.TryParseColor(highText ?? "", out var highColor);
                Generator = new GeneratorColor(lowColor, highColor, distribution);
                break;
            }
            default:
                throw new DMException($"unknown generator type {typeStr}");
        }
    }

    private static bool IsVectorOrList(DreamValue value) {
        return value.TryGetValueAsDreamObject<DreamObjectVector>(out _) || value.TryGetValueAsDreamList(out _);
    }

    public T RequireType<T>() where T : IGenerator {
        if (Generator is not T casted)
            throw new Exception($"Expected generator type {typeof(T)} but got {Generator.GetType()}");

        return casted;
    }

    private GeneratorDistribution DistributionNumberToEnum(int number) {
        return number switch {
            0 => GeneratorDistribution.Uniform,
            1 => GeneratorDistribution.Normal,
            2 => GeneratorDistribution.Linear,
            3 => GeneratorDistribution.Square,
            _ => GeneratorDistribution.Uniform // Default to UNIFORM_RAND
        };
    }
}
