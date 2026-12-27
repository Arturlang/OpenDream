using DMCompiler.DM;

namespace DMCompiler.Json;

public sealed class ProcDefinitionJson {
    public int OwningTypeId { get; init; }
    public required string Name { get; init; }
    public ProcAttributes Attributes { get; init; }

    public int MaxVariableId { get; init; }
    public int MaxStackSize { get; init; }
    public List<ProcArgumentJson>? Arguments { get; init; }
    public List<LocalVariableJson>? Locals { get; init; }
    public required List<SourceInfoJson> SourceInfo { get; init; }
    public byte[]? Bytecode { get; init; }

    public bool IsVerb { get; init; }
    public VerbSrc? VerbSrc { get; init; }

    /// <summary>The number in "set src in view(1)"</summary>
    public int? VerbSrcRange { get; init; }
    public string? VerbName { get; init; }
    public string? VerbCategory { get; init; }
    public string? VerbDesc { get; init; }
    public sbyte Invisibility { get; init; }
}

public struct ProcArgumentJson {
    public required string Name { get; init; }
    public DMValueType Type { get; init; }

    /// <summary>The argument is "in oview()" or "in orange()": usr is not a choice</summary>
    public bool ExcludesUsr { get; init; }

    /// <summary>"in usr" or "in usr.loc"</summary>
    public VerbArgumentIn In { get; init; }

    /// <summary>The number in "in view(1)"</summary>
    public int? Range { get; init; }

    /// <summary>The argument is "as anything": a right-click on an atom does not fill it</summary>
    public bool NotMenuTarget { get; init; }
}

public struct LocalVariableJson {
    public int Offset { get; init; }
    public int? Remove { get; init; }
    public string? Add { get; init; }
}

public struct SourceInfoJson {
    public int Offset { get; init; }
    public int? File { get; set; }
    public int Line { get; init; }
}

public class LineComparer : IEqualityComparer<SourceInfoJson> {
    public bool Equals(SourceInfoJson? x, SourceInfoJson? y) {
        return x?.Line == y?.Line;
    }

    public bool Equals(SourceInfoJson x, SourceInfoJson y) {
        return x.Line == y.Line;
    }

    public int GetHashCode(SourceInfoJson obj) {
        return obj.Line.GetHashCode();
    }
}
