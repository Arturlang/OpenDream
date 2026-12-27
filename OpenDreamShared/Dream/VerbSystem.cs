using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using Robust.Shared.Analyzers;
using Robust.Shared.GameObjects;
using Robust.Shared.Serialization;

namespace OpenDreamShared.Dream;

[Virtual]
public class VerbSystem : EntitySystem {
    [Serializable, NetSerializable]
    public struct VerbInfo {
        /// <summary>
        /// Display name of the verb
        /// <code>/mob/verb/show_inventory() becomes "show inventory"</code>
        /// or <code>set name = "Show Inventory"</code>
        /// </summary>
        public string Name;

        /// <summary>
        /// The verb panel this verb shows in
        /// <code>set category = "Debug"</code>
        /// </summary>
        public string Category;

        /// <summary>
        /// The "invisibility" attribute of this verb
        /// <code>set invisibility = 50</code>
        /// </summary>
        public sbyte Invisibility;

        /// <summary>
        /// The "hidden" attribute of this verb
        /// <code>set hidden = TRUE</code>
        /// </summary>
        public bool HiddenAttribute;

        /// <summary>
        /// If this verb should be shown in the popup menu. Defaults to true.
        /// <code>set popup_menu = TRUE</code>
        /// </summary>
        public bool ShowInPopupAttribute;

        /// <summary>
        /// Where the verb's src must be for the client to be able to execute it.
        /// <code>set src = usr</code>
        /// </summary>
        public VerbAccessibility Accessibility;

        /// <summary>
        /// Max distance to the verb's src in tiles, <see cref="NoRange"/> for the whole view
        /// <code>set src in view(1)</code>
        /// </summary>
        public int SrcRange;

        public const int NoRange = -1;

        /// <summary>
        /// The arguments of this verb
        /// </summary>
        public VerbArg[] Arguments;

        /// <returns>The text used to execute this verb in an INPUT control</returns>
        [Pure]
        public string GetCommandName() =>
            Name.ToLowerInvariant().Replace(" ", "-"); // Case-insensitive, dashes instead of spaces

        [Pure]
        public string GetCategoryOrDefault(string defaultCategory) =>
            string.IsNullOrWhiteSpace(Category) ? defaultCategory : Category;

        // TODO: Hidden verbs probably shouldn't be sent to the client in the first place?
        [Pure]
        public bool IsHidden(bool ignoreHiddenAttr, sbyte seeInvisibility) =>
            (!ignoreHiddenAttr && (HiddenAttribute || Name.StartsWith('.'))) || seeInvisibility < Invisibility;

        // If the verb's first argument is an atom type, it takes that type as a target
        [Pure]
        public DreamValueType? GetTargetType() =>
            (Arguments.Length != 0 && !Arguments[0].NotMenuTarget) ? Arguments[0].Types : null;

        /// <summary>
        /// Whether the verb uses "set src in ...". The user picks the src, so the right-click menu lists the verb on it.
        /// With "set src = ..." the menu lists the verb on valid targets for its first argument instead.
        /// </summary>
        [Pure]
        public bool PicksSrc() => Accessibility is VerbAccessibility.InView or VerbAccessibility.InOView
            or VerbAccessibility.InRange or VerbAccessibility.InORange or VerbAccessibility.InWorld or VerbAccessibility.InUsr;

        public override string ToString() => GetCommandName();
    }

    [Serializable, NetSerializable]
    public struct VerbArg {
        /// <summary>
        /// Name of the argument
        /// </summary>
        public string Name;

        /// <summary>
        /// Types the argument is allowed to be
        /// </summary>
        public DreamValueType Types;

        /// <summary>The argument is "in oview()" or "in orange()": usr is not a choice</summary>
        public bool ExcludesUsr;

        /// <summary>The argument is "in usr", so only usr's contents are valid</summary>
        public bool InUsr;

        /// <summary>The argument is "in usr.loc", so only things on usr's tile are valid</summary>
        public bool InUsrLoc;

        /// <summary>Max distance in tiles for an argument like "in view(1)", or <see cref="VerbInfo.NoRange"/></summary>
        public int Range;

        /// <summary>The argument is "as anything": a right-click on an atom does not fill it</summary>
        public bool NotMenuTarget;
    }

    [Serializable, NetSerializable]
    public enum VerbAccessibility : byte {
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

    [Serializable, NetSerializable]
    public sealed class AllVerbsEvent(List<VerbInfo> verbs) : EntityEventArgs {
        public List<VerbInfo> Verbs = verbs;
    }

    [Serializable, NetSerializable]
    public sealed class RegisterVerbEvent(int verbId, VerbInfo verbInfo) : EntityEventArgs {
        public int VerbId = verbId;
        public VerbInfo VerbInfo = verbInfo;
    }

    [Serializable, NetSerializable]
    public sealed class UpdateClientVerbsEvent(List<int> verbIds) : EntityEventArgs {
        public List<int> VerbIds = verbIds;
    }

    [Serializable, NetSerializable]
    public sealed class ExecuteVerbEvent(ClientObjectReference src, int verbId, object?[] arguments) : EntityEventArgs {
        public ClientObjectReference Src = src;
        public int VerbId = verbId;
        public object?[] Arguments = arguments;
    }

    [Serializable, NetSerializable]
    public sealed class RegisterRepeatVerbEvent(ClientObjectReference src, int verbId) : EntityEventArgs {
        public ClientObjectReference Src = src;
        public int VerbId = verbId;
    }

    [Serializable, NetSerializable]
    public sealed class UnregisterRepeatVerbEvent(ClientObjectReference src, int verbId) : EntityEventArgs {
        public ClientObjectReference Src = src;
        public int VerbId = verbId;
    }
}
