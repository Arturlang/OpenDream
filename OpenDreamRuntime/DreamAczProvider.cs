using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDreamPackaging;
using Robust.Packaging;
using Robust.Packaging.AssetProcessing;
using Robust.Server.ServerStatus;

namespace OpenDreamRuntime;

public sealed class DreamAczProvider(IDependencyCollection dependencies, string rootPath, string[] resources) : IMagicAczProvider, IFullHybridAczProvider {
    /// <summary>
    /// How many bytes of resources should be added before the ACZ is repackaged
    /// </summary>
    private const int AczInvalidateThreshold = 2 * 1024 * 1024; // Invalidate every 2MB of new resources

    /// <summary>
    /// Resources created at runtime rather than coming from disk
    /// </summary>
    /// A made icon's bytes are made when the package is built (see IconResource), not when the icon is made.
    private readonly Dictionary<int, Func<byte[]>> _extraResources = new();

    private int _nextInvalidate = AczInvalidateThreshold;

    public void AddResource(int resourceId, byte[] data) {
        AddLazyResource(resourceId, () => data, data.Length);
    }

    /// <param name="sizeGuess">Bytes counted toward the next repackage, as the data is not made yet</param>
    public void AddLazyResource(int resourceId, Func<byte[]> data, int sizeGuess) {
        lock (_extraResources)
            _extraResources.Add(resourceId, data);

        _nextInvalidate -= sizeGuess;
        if (_nextInvalidate <= 0) {
            _nextInvalidate = AczInvalidateThreshold;
            dependencies.Resolve<IStatusHost>().InvalidateAcz();
        }
    }

    public async Task Package(AssetPass pass, IPackageLogger logger, CancellationToken cancel) {
        var contentDir = DefaultMagicAczProvider.FindContentRootPath(dependencies);

        await DreamPackaging.WriteResources(contentDir, rootPath, resources, pass, logger, cancel);
    }

    public Task Package(AssetPass hybridPackageInput, AssetPass output, IPackageLogger logger, CancellationToken cancel) {
        var clientAssetGraph = new RobustClientAssetGraph();
        var resourceInput = clientAssetGraph.Input;
        output.AddDependency(clientAssetGraph.Output);
        output.AddDependency(hybridPackageInput);

        AssetGraph.CalculateGraph(
            clientAssetGraph.AllPasses.Concat(new[] { hybridPackageInput, output }).ToArray(),
            logger);

        Dictionary<int, Func<byte[]>> extra;
        lock (_extraResources)
            extra = new(_extraResources);

        DreamPackaging.WriteRscResources(rootPath, resources, extra.ToDictionary(pair => pair.Key, pair => pair.Value()),
            resourceInput);
        resourceInput.InjectFinished();

        return Task.CompletedTask;
    }
}
