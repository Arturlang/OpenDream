using OpenDreamShared;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace OpenDreamRuntime;

public sealed partial class EntryPoint {
    /// <summary>Refuses clients with an incompatible build and tells them both versions</summary>
    private static void CheckClientBuilds() {
        var sawmill = Logger.GetSawmill("opendream");
        var name = BuildInfo.Name;
        var types = IoCManager.Resolve<IRobustSerializer>().GetSerializableTypesHashString();
#if TOOLS
        // Lets the test harness fake another version
        if (Environment.GetEnvironmentVariable("OPENDREAM_TEST_BUILD")?.Split('|') is [var testName, var testTypes])
            (name, types) = (testName, testTypes.Length > 0 ? testTypes : types);
#endif

        IoCManager.Resolve<IServerNetManager>().ClientBuildCallback = (endPoint, handshake) => {
            var clientName = BuildInfo.HandshakeName(handshake);
            var refusal = BuildInfo.Refusal(name, types, handshake);
            if (refusal != null)
                sawmill.Info($"{endPoint} refused: its client is OpenDream {clientName}, this server is {name}");
            else if (clientName != null && clientName != name)
                sawmill.Info($"{endPoint} joins with OpenDream {clientName}, this server is {name}");
            return refusal;
        };
    }
}
