using System.IO;
using JetBrains.Annotations;

namespace OpenDreamClient.Resources.ResourceTypes;

/// <summary>Told when the data of a resource it uses is sent again</summary>
public interface IResourceUpdated {
    void ResourceUpdated();
}

[Virtual]
public class DreamResource {
    public readonly int Id;
    // A set: an icon removes itself when it goes, and thousands of icons can share one file. The icons themselves,
    // not a delegate each (bytes per new atom).
    public HashSet<IResourceUpdated> OnUpdateCallbacks = new(ReferenceEqualityComparer.Instance);

    protected byte[] Data;

    [UsedImplicitly]
    public DreamResource(int id, byte[] data) {
        Id = id;
        Data = data;
    }

    public void WriteTo(Stream stream) {
        stream.Write(Data);
    }

    /// <summary>
    /// A copy of the raw bytes, for handing a resource to something that wants a real
    /// file - fonts, for instance, which Robust loads through its own resource cache.
    /// </summary>
    public byte[] CopyData() => (byte[])Data.Clone();

    public virtual void UpdateData(byte[] data) {
        Data = data;
    }
}
