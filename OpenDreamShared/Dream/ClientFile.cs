using System;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Dream;

/// <summary>
/// A file the player picked. The client offers it and the server requests the data by its id.
/// </summary>
[Serializable, NetSerializable]
public struct ClientFile(int id, string name, int size) {
    public int Id = id;
    public string Name = name;
    public int Size = size;
}
