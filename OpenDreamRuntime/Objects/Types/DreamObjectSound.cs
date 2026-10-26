namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// BYOND keeps /sound vars as given, with no clamp or type change.
/// These getters change the values only for what the client gets.
/// </summary>
public sealed class DreamObjectSound(DreamObjectDefinition objectDefinition) : DreamObject(objectDefinition) {
    /// <summary>0 is "any free channel". A value out of 1 to 1024 also gives 0.</summary>
    public ushort Channel {
        get {
            var channel = GetFloatVar("channel");
            return channel is >= 1 and <= 1024 ? (ushort)channel : (ushort)0;
        }
    }

    public ushort Volume {
        get {
            var volume = GetFloatVar("volume");
            return float.IsNaN(volume) ? (ushort)0 : (ushort)Math.Clamp(volume, 0f, 100f);
        }
    }

    public float Offset {
        get {
            var offset = GetFloatVar("offset");
            return float.IsFinite(offset) && offset > 0 ? offset : 0f;
        }
    }

    /// <summary>0 is no repeat, 2 is repeat forwards and backwards, any other true value is 1.</summary>
    public byte Repeat {
        get {
            var repeat = GetFloatVar("repeat");
            if (repeat == 0 || float.IsNaN(repeat))
                return 0;

            return repeat == 2 ? (byte)2 : (byte)1;
        }
    }

    private float GetFloatVar(string varName) {
        using var value = GetVariable(varName);
        return value.TryGetValueAsFloat(out var result) ? result : 0f;
    }
}
