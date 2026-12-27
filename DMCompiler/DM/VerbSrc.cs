namespace DMCompiler.DM;

/// <summary>
/// The value of "set src = ..." in a verb
/// </summary>
public enum VerbSrc {
    View,
    InView,
    OView,
    InOView,
    Range,
    InRange,
    ORange,
    InORange,
    World,
    InWorld,
    Usr,
    InUsr,
    UsrLoc,
    UsrGroup
}

/// <summary>
/// The "in ..." of a verb argument, limited to what the right-click menu needs
/// </summary>
public enum VerbArgumentIn {
    Anything,
    Usr,
    UsrLoc
}
