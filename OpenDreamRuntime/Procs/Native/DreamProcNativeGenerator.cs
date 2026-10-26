using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamShared.Dream;
using Robust.Shared.Random;

namespace OpenDreamRuntime.Procs.Native;

internal static class DreamProcNativeGenerator {
    [DreamProc("Rand")]
    public static DreamValue NativeProc_Rand(NativeProc.Bundle bundle, DreamObject? src, DreamObject? usr) {
        var genObj = (DreamObjectGenerator)src!;

        switch (genObj.Generator) {
            // Generators use the numbers of rand(), so rand_seed() sets them too
            case GeneratorColor colorGen:
                return new DreamValue(colorGen.Generate(bundle.DreamManager.Random));
            case IGeneratorNum numGen: {
                var result = numGen.Generate(bundle.DreamManager.Random);
                return new DreamValue(result);
            }
            case IGeneratorVector vecGen: {
                var rand = bundle.DreamManager.Random;
                var resultObj = vecGen.PrefersVector3
                    ? DreamObjectVector.CreateFromValue(vecGen.GenerateVector3(rand), bundle.ObjectTree)
                    : DreamObjectVector.CreateFromValue(vecGen.GenerateVector2(rand), bundle.ObjectTree);

                return new DreamValue(resultObj);
            }
            default:
                throw new DMException($"Invalid generator for Rand: {genObj}");
        }
    }
}
