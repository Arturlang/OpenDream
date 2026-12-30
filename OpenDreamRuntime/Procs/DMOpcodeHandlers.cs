using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using DMCompiler;
using DMCompiler.Bytecode;
using JetBrains.Annotations;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs.Native;
using OpenDreamRuntime.Rendering;
using OpenDreamRuntime.Resources;
using OpenDreamShared.Dream;
using Robust.Shared.Random;
using FormatSuffix = DMCompiler.Bytecode.StringFormatEncoder.FormatSuffix;
using BlendType = OpenDreamRuntime.Objects.DreamIconOperationBlend.BlendType;

namespace OpenDreamRuntime.Procs {
    internal static partial class DMOpcodeHandlers {
        #region Values

        public static ProcStatus PushReferenceValue(DMProcState state) {
            state.PushReferenceValue(state.ReadReference());
            return ProcStatus.Continue;
        }

        public static ProcStatus Assign(DMProcState state) {
            var reference = state.ReadReference();
            using var value = state.Pop();

            state.AssignReference(reference, value);
            state.Push(value);
            return ProcStatus.Continue;
        }

        public static ProcStatus AssignInto(DMProcState state) {
            var reference = state.ReadReference();
            using var value = state.Pop();
            using var first = state.GetReferenceValue(reference, peek: true);

            //TODO call operator:= for DreamObjects
            state.AssignReference(reference, value);
            state.Push(value);

            return ProcStatus.Continue;
        }

        public static ProcStatus CreateList(DMProcState state) {
            int size = state.ReadInt();
            if (size == 0 && state.TryAssignEmptyList())
                return ProcStatus.Continue;

            var list = state.Proc.ObjectTree.CreateList(size);

            var popped = state.PopCount(size);
            foreach (DreamValue value in popped) {
                list.AddValue(value);
                value.Dispose();
            }
            state.ReleasePoppedStackValues(size);

            state.Push(new DreamValue(list));
            list.DecRef();
            return ProcStatus.Continue;
        }

        public static ProcStatus CreateMultidimensionalList(DMProcState state) {
            var dimensionCount = state.ReadInt();
            var list = state.Proc.ObjectTree.CreateList();
            var dimensionSizes = state.PopCount(dimensionCount);

            // Same as new /list(1, 2, 3)
            using (var listInitArgs = new DreamProcArguments(dimensionSizes)) // Needs disposed of before we modify the stack again with Push()
                list.Initialize(listInitArgs);
            foreach (var value in dimensionSizes)
                value.Dispose();
            state.ReleasePoppedStackValues(dimensionCount);

            state.Push(new DreamValue(list));
            list.DecRef();
            return ProcStatus.Continue;
        }

        public static ProcStatus CreateAssociativeList(DMProcState state) {
            var size = state.ReadInt();
            var list = state.Proc.ObjectTree.CreateList(size);
            var popped = state.PopCount(size * 2);

            for (int i = 0; i < popped.Length; i += 2) {
                using var key = popped[i];
                using var value = popped[i + 1];

                if (key.IsNull) {
                    list.AddValue(value);
                } else {
                    list.SetValue(key, value, allowGrowth: true);
                }
            }
            state.ReleasePoppedStackValues(size * 2);

            state.Push(new DreamValue(list));
            list.DecRef();
            return ProcStatus.Continue;
        }

        public static ProcStatus CreateAssociativeListMasked(DMProcState state) {
            var size = state.ReadInt();
            var keyMask = state.ReadString();
            var list = state.Proc.ObjectTree.CreateList(size);
            var popped = state.PopCount(size * 2);

            for (int i = 0; i < popped.Length; i += 2) {
                using var key = popped[i];
                using var value = popped[i + 1];

                if (keyMask[i / 2] == '0') {
                    list.AddValue(value);
                } else {
                    list.SetValue(key, value, allowGrowth: true);
                }
            }
            state.ReleasePoppedStackValues(size * 2);

            state.Push(new DreamValue(list));
            list.DecRef();
            return ProcStatus.Continue;
        }

        public static ProcStatus CreateStrictAssociativeList(DMProcState state) {
            var size = state.ReadInt();
            var list = state.Proc.ObjectTree.CreateAssocList(size);
            var popped = state.PopCount(size * 2);

            for (int i = 0; i < popped.Length; i += 2) {
                using var key = popped[i];
                using var value = popped[i + 1];

                list.SetValue(key, value, allowGrowth: true);
            }
            state.ReleasePoppedStackValues(size * 2);

            state.Push(new DreamValue(list));
            list.DecRef();
            return ProcStatus.Continue;
        }

        private static IDreamValueEnumerator GetContentsEnumerator(AtomManager atomManager, DreamValue value, TreeEntry? filterType) {
            if (!value.TryGetValueAsIDreamList(out var list)) {
                if (value.TryGetValueAsDreamObject(out var dreamObject)) {
                    if (dreamObject == null)
                        return DreamValueArrayEnumerator.Create([], null);

                    if (dreamObject is DreamObjectAtom) {
                        using var contents = dreamObject.GetVariable("contents");

                        list = contents.MustGetValueAsDreamList();
                    } else if (dreamObject is DreamObjectWorld) {
                        return new WorldContentsEnumerator(atomManager, filterType);
                    }
                }
            }

            if (list != null) {
                // world.contents has its own special enumerator to prevent the huge copy
                if (list is WorldContentsList)
                    return new WorldContentsEnumerator(atomManager, filterType);

                // A plain list copies into pooled storage, which the enumerator gives back on Dispose
                DreamValue[] values;
                int count;
                bool rented, pooledAssoc = false;
                Dictionary<DreamValue, DreamValue>? assocValues = null;
                if (list is DreamList plainList && plainList.TryRentCopy(out var rentedValues, out count)) {
                    rented = rentedValues != null;
                    values = rentedValues ?? [];
                    if (plainList.IsAssociative) {
                        assocValues = DreamValueArrayEnumeratorBase.RentAssoc();
                        plainList.CopyAssocValuesTo(assocValues);
                        pooledAssoc = true;
                    }
                } else {
                    values = list.CopyToArray();
                    count = values.Length;
                    rented = false;
                    assocValues = list.IsAssociative ? list.CopyAssocValues() : null;
                }

                for (var i = 0; i < count; i++)
                    values[i].IncRef();
                if (assocValues != null)
                    foreach (var copiedAssocValue in assocValues.Values)
                        copiedAssocValue.IncRef();

                return filterType == null
                    ? DreamValueArrayEnumerator.Create(values, count, rented, assocValues, pooledAssoc)
                    : FilteredDreamValueArrayEnumerator.Create(values, count, rented, assocValues, pooledAssoc, filterType);
            }

            // BYOND ignores all floats, strings, types, etc. here and just doesn't run the loop.
            return DreamValueArrayEnumerator.Create([], null);
        }

        public static ProcStatus CreateListEnumerator(DMProcState state) {
            var enumeratorId = state.ReadInt();
            using var list = state.Pop();
            var enumerator = GetContentsEnumerator(state.Proc.AtomManager, list, null);

            state.Enumerators[enumeratorId] = enumerator;
            return ProcStatus.Continue;
        }

        public static ProcStatus CreateFilteredListEnumerator(DMProcState state) {
            var enumeratorId = state.ReadInt();
            var filterTypeId = state.ReadInt();
            var filterType = state.Proc.ObjectTree.GetTreeEntry(filterTypeId);
            using var list = state.Pop();
            var enumerator = GetContentsEnumerator(state.Proc.AtomManager, list, filterType);

            state.Enumerators[enumeratorId] = enumerator;
            return ProcStatus.Continue;
        }

        public static ProcStatus CreateTypeEnumerator(DMProcState state) {
            var enumeratorId = state.ReadInt();
            using var typeValue = state.Pop();
            if (!typeValue.TryGetValueAsType(out var type)) {
                throw new DMException($"Cannot create a type enumerator with type {typeValue}");
            }

            if (type == state.Proc.ObjectTree.Client) {
                state.Enumerators[enumeratorId] = new DreamObjectEnumerator(state.DreamManager.Clients);
                return ProcStatus.Continue;
            }

            if (type.ObjectDefinition.IsSubtypeOf(state.Proc.ObjectTree.Atom)) {
                state.Enumerators[enumeratorId] = new WorldContentsEnumerator(state.Proc.AtomManager, type);
                return ProcStatus.Continue;
            }

            if (type.ObjectDefinition.IsSubtypeOf(state.Proc.ObjectTree.Datum)) {
                var datumEnumerator = state.Proc.RefManager.EnumerateType(RefType.DreamObjectDatum);

                state.Enumerators[enumeratorId] = new DreamObjectEnumerator(datumEnumerator, type);
                return ProcStatus.Continue;
            }

            throw new DMException($"Type enumeration of {type} is not supported");
        }

        public static ProcStatus CreateRangeEnumerator(DMProcState state) {
            var enumeratorId = state.ReadInt();
            using var step = state.Pop();
            using var rangeEnd = state.Pop();
            using var rangeStart = state.Pop();

            if (!step.TryGetValueAsFloat(out var stepValue))
                throw new DMException($"Invalid step {step}, must be a number");
            if (!rangeEnd.TryGetValueAsFloat(out var rangeEndValue))
                throw new DMException($"Invalid end {rangeEnd}, must be a number");
            if (!rangeStart.TryGetValueAsFloat(out var rangeStartValue))
                throw new DMException($"Invalid start {rangeStart}, must be a number");

            state.Enumerators[enumeratorId] = new DreamValueRangeEnumerator(rangeStartValue, rangeEndValue, stepValue);
            return ProcStatus.Continue;
        }

        /// <summary>
        /// new /proc/proc_name(Destination,Name,Desc). Its own method because the lambda captures state: in
        /// CreateObject the closure would be allocated on every call, including every ordinary new.
        /// </summary>
        private static void AddVerbToTarget(DMProcState state, DMProcState.DMStackArgumentInfo argumentInfo, DreamValue val, DreamProc proc) {
            using var arguments = state.PopProcArguments(null, argumentInfo);
            var destination = arguments.GetArgument(0);

            // TODO: Name and Desc arguments

            if (destination.TryGetValueAsDreamObject<DreamObjectAtom>(out var atom)) {
                state.Proc.AtomManager.UpdateAppearance(atom, appearance => {
                    state.Proc.VerbSystem?.RegisterVerb(proc);

                    if (proc.VerbId is { } verbId)
                        appearance.Verbs.Add(verbId);
                });
            } else if (destination.TryGetValueAsDreamObject<DreamObjectClient>(out var client)) {
                client.ClientVerbs.AddValue(val);
            }
        }

        public static ProcStatus CreateObject(DMProcState state) {
            var argumentInfo = state.ReadProcArguments();
            using var val = state.Pop();
            using var overridesVal = state.Pop();
            Dictionary<string, object?>? overrides = null;
            if (overridesVal.TryGetValueAsString(out var jsonDict)) {
                overrides = JsonSerializer.Deserialize<Dictionary<string, object?>>(jsonDict);
            }

            TreeEntry? objectType;
            if (val.TryGetValueAsModifiedType(out var modifiedType)) {
                overrides ??= JsonSerializer.Deserialize<Dictionary<string, object?>>(modifiedType.VariableOverridesJson);

                objectType = modifiedType.Type;
            } else if (!val.TryGetValueAsType(out objectType)) {
                if (val.TryGetValueAsString(out var pathString)) {
                    if (!state.Proc.ObjectTree.TryGetTreeEntry(pathString, out objectType)) {
                        ThrowCannotCreateUnknownObject(val);
                    }
                } else if (val.TryGetValueAsProc(out var proc)) {
                    AddVerbToTarget(state, argumentInfo, val, proc);
                    return ProcStatus.Continue;
                } else {
                    ThrowCannotCreateObjectFromInvalid(val);
                }
            }

            if (objectType == null)
                ThrowCannotCreateUnknownObject(val);

            if (objectType == null)
                return ProcStatus.Continue;

            if (objectType == state.Proc.ObjectTree.List && overrides == null &&
                argumentInfo.Type == DMCallArgumentsType.None && state.TryAssignEmptyList())
                return ProcStatus.Continue;

            var objectDef = objectType.ObjectDefinition;
            var newProc = objectDef.GetProc("New");
            var newArguments = state.PopProcArguments(newProc, argumentInfo);

            if (objectDef.IsSubtypeOf(state.Proc.ObjectTree.Turf)) {
                // Turfs are special. They're never created outside of map initialization
                // So instead this will replace an existing turf's type and return that same turf
                DreamValue loc = newArguments.GetArgument(0);
                if (!loc.TryGetValueAsDreamObject<DreamObjectTurf>(out var turf)) {
                    ThrowInvalidTurfLoc(loc);
                    return ProcStatus.Continue;
                }

                state.Proc.DreamMapManager.SetTurf(turf, objectDef, newArguments, state.Usr);
                if (overrides is not null) {
                    foreach (var varOverride in overrides) {
                        using var overrideValue = state.Proc.ObjectTree.GetDreamValueFromJsonElement(varOverride.Value);

                        turf.SetVariable(varOverride.Key, overrideValue);
                    }
                }

                state.Push(loc);
                return ProcStatus.Continue;
            }

            var newObject = state.Proc.ObjectTree.CreateObject(objectType);
            if (overrides is not null) {
                foreach (var varOverride in overrides) {
                    using var overrideValue = state.Proc.ObjectTree.GetDreamValueFromJsonElement(varOverride.Value);

                    newObject.SetVariable(varOverride.Key, overrideValue);
                }
            }

            var s = newObject.InitProc(state.Thread, state.Usr, newArguments);

            state.Thread.PushProcState(s);
            newObject.DecRef();
            return ProcStatus.Called;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowInvalidTurfLoc(DreamValue loc) {
            throw new DMException($"Invalid turf loc {loc}");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowCannotCreateObjectFromInvalid(DreamValue val) {
            throw new DMException($"Cannot create object from invalid type {val}");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowCannotCreateUnknownObject(DreamValue val) {
            throw new DMException($"Cannot create unknown object {val}");
        }

        public static ProcStatus DestroyEnumerator(DMProcState state) {
            var enumeratorId = state.ReadInt();

            state.Enumerators[enumeratorId]?.Dispose();
            state.Enumerators[enumeratorId] = null;
            return ProcStatus.Continue;
        }

        public static ProcStatus Enumerate(DMProcState state) {
            var enumeratorId = state.ReadInt();
            var outputRef = state.ReadReference();
            var jumpToIfFailure = state.ReadInt();

            var enumerator = state.Enumerators[enumeratorId];
            if (enumerator == null || !enumerator.Enumerate(state, outputRef, DreamReference.NoRef))
                state.Jump(jumpToIfFailure);

            return ProcStatus.Continue;
        }

        public static ProcStatus EnumerateAssoc(DMProcState state) {
            var enumeratorId = state.ReadInt();
            var assocRef = state.ReadReference();
            var outputRef = state.ReadReference();
            var jumpToIfFailure = state.ReadInt();

            var enumerator = state.Enumerators[enumeratorId];
            if (enumerator == null || !enumerator.Enumerate(state, outputRef, assocRef))
                state.Jump(jumpToIfFailure);

            return ProcStatus.Continue;
        }

        public static ProcStatus EnumerateNoAssign(DMProcState state) {
            var enumeratorId = state.ReadInt();
            var enumerator = state.Enumerators[enumeratorId];
            var jumpToIfFailure = state.ReadInt();

            if (enumerator == null || !enumerator.Enumerate(state, DreamReference.NoRef, DreamReference.NoRef))
                state.Jump(jumpToIfFailure);

            return ProcStatus.Continue;
        }

        public static ProcStatus FormatString(DMProcState state) {
            string unformattedString = state.ReadString();
            int interpCount = state.ReadInt();
            var interps = state.PopCount(interpCount);
            string formatted = DreamOps.FormatString(unformattedString, interps, state);

            foreach (var interp in interps)
                interp.Dispose();
            state.ReleasePoppedStackValues(interpCount);

            state.Push(new DreamValue(formatted));
            return ProcStatus.Continue;
        }

        public static ProcStatus Initial(DMProcState state) {
            using var key = state.Pop();
            using var owner = state.Pop();

            // number indices always perform a normal list access here
            if (key.TryGetValueAsInteger(out _)) {
                using var indexResult = DreamOps.GetIndex(owner, key, state);

                state.Push(indexResult);
                return ProcStatus.Continue;
            }

            if (!key.TryGetValueAsString(out string? property)) {
                throw new DMException("Invalid var for initial() call: " + key);
            }

            TreeEntry treeEntry;
            if (owner.TryGetValueAsDreamObject(out var dreamObject)) {
                switch (dreamObject) {
                    // Calling initial() on a null value just returns null
                    case null:
                        state.Push(DreamValue.Null);
                        return ProcStatus.Continue;
                    // initial(object.vars.foo) should act like initial(object.foo)
                    case DreamListVars varsList:
                        treeEntry = varsList.DreamObject.ObjectDefinition.TreeEntry;
                        break;
                    default:
                        treeEntry = dreamObject.ObjectDefinition.TreeEntry;
                        break;
                }
            } else if (owner.TryGetValueAsType(out var ownerType)) {
                treeEntry = ownerType;
            } else {
                state.DreamManager.OptionalException<ArgumentException>(DMCompiler.Compiler.WarningCode.InitialVarOnPrimitiveException, "Initial() attempted to get the initial value of a variable on a primitive.");
                state.Push(DreamValue.Null);
                return ProcStatus.Continue;
            }

            if (!treeEntry.TryGetTypeVar(property, out DreamValue result)) {
                result = DreamValue.Null;
            }

            // BYOND has no compile-time value for a var initialized to e.g. list(), and returns an opaque truthy
            // placeholder instead. Code relies on that to test whether a type sets such a var at all.
            if (result.IsNull && treeEntry.ObjectDefinition.RuntimeInitVariables?.Contains(property) == true)
                result = new DreamValue(new DreamObjectInitialPlaceholder(state.Proc.ObjectTree.Root.ObjectDefinition));

            // BYOND 516 (PARITY-10): initial(D.vars) is the vars list; initial(A.transform) with no compile-time
            // value is the identity matrix
            if (result.IsNull) {
                var objectTree = state.Proc.ObjectTree;
                if (property == "vars" && owner.TryGetValueAsDreamObject(out var varsOwner) && varsOwner != null &&
                    varsOwner is not DreamListVars && varsOwner.TryGetVariable("vars", out var vars)) {
                    result = vars;
                } else if (property == "transform" && (treeEntry.ObjectDefinition.IsSubtypeOf(objectTree.Atom) ||
                                                       treeEntry.ObjectDefinition.IsSubtypeOf(objectTree.Image))) {
                    result = new DreamValue(DreamObjectMatrix.MakeMatrix(objectTree, 1, 0, 0, 0, 1, 0));
                }
            }

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus IsNull(DMProcState state) {
            using var value = state.Pop();

            state.Push(new DreamValue(DreamOps.IsNull(value) ? 1 : 0));
            return ProcStatus.Continue;
        }

        public static ProcStatus IsInList(DMProcState state) {
            using var listValue = state.Pop();
            using var value = state.Pop();

            state.Push(DreamOps.IsInList(value, listValue, state.Proc.ObjectTree) ? DreamValue.True : DreamValue.False);
            return ProcStatus.Continue;
        }

        public static ProcStatus RaiseValue(DMProcState state) {
            state.RaiseValue(state.ReadInt());
            return ProcStatus.Continue;
        }

        public static ProcStatus Pop(DMProcState state) {
            state.PopDrop();
            return ProcStatus.Continue;
        }

        public static ProcStatus PopReference(DMProcState state) {
            DreamReference reference = state.ReadReference();
            state.PopReference(reference);
            return ProcStatus.Continue;
        }

        public static ProcStatus PushFloat(DMProcState state) {
            float value = state.ReadFloat();

            state.Push(new DreamValue(value));
            return ProcStatus.Continue;
        }

        public static ProcStatus PushNull(DMProcState state) {
            state.Push(DreamValue.Null);
            return ProcStatus.Continue;
        }

        public static ProcStatus PushType(DMProcState state) {
            int typeId = state.ReadInt();
            var type = state.Proc.ObjectTree.Types[typeId];

            state.Push(new DreamValue(type));
            return ProcStatus.Continue;
        }

        public static ProcStatus PushModifiedType(DMProcState state) {
            int typeId = state.ReadInt();
            var type = state.Proc.ObjectTree.Types[typeId];
            string variableOverridesJson = state.ReadString();

            state.Push(new DreamValue(new DreamModifiedType(type, variableOverridesJson)));
            return ProcStatus.Continue;
        }

        public static ProcStatus PushProc(DMProcState state) {
            int procId = state.ReadInt();

            state.Push(new DreamValue(state.Proc.ObjectTree.Procs[procId]));
            return ProcStatus.Continue;
        }

        public static ProcStatus PushResource(DMProcState state) {
            string resourcePath = state.ReadString();

            state.Push(new DreamValue(state.Proc.DreamResourceManager.LoadResource(resourcePath)));
            return ProcStatus.Continue;
        }

        public static ProcStatus PushString(DMProcState state) {
            state.Push(new DreamValue(state.ReadString()));
            return ProcStatus.Continue;
        }

        public static ProcStatus PushGlobalVars(DMProcState state) {
            var globalVarsList = new DreamGlobalVars(state.Proc.ObjectTree.List.ObjectDefinition);

            state.Push(new DreamValue(globalVarsList));
            globalVarsList.DecRef();
            return ProcStatus.Continue;
        }

        #endregion Values

        #region Math

        public static ProcStatus Add(DMProcState state) {
            if (state.TryPeekFloats(out var firstNum, out var secondNum)) {
                state.ReplaceFloats(firstNum + secondNum);
                return ProcStatus.Continue;
            }

            using var second = state.Pop();
            using var first = state.Pop();
            using var result = DreamOps.Add(first, second, state);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus Append(DMProcState state) {
            using var result = AppendHelper(state);

            state.Push(result);
            return ProcStatus.Continue;
        }

        /// <summary>
        /// Identical to <see cref="Append"/> except it never pushes the result to the stack
        /// </summary>
        public static ProcStatus AppendNoPush(DMProcState state) {
            AppendHelper(state).Dispose();
            return ProcStatus.Continue;
        }

        [MustDisposeResource]
        private static DreamValue AppendHelper(DMProcState state) {
            DreamReference reference = state.ReadReference();
            using var second = state.Pop();
            using var first = state.GetReferenceValue(reference, peek: true);

            if (DreamOps.TryGetAppendTarget(first, out var target)) {
                state.PopReference(reference);
                return DreamOps.AppendInPlace(target, second);
            }

            var result = DreamOps.Append(first, second, state);
            state.AssignReference(reference, result);
            return result;
        }

        public static ProcStatus Increment(DMProcState state) {
            return IncrementDecrement(state, 1, returnPrevious: true);
        }

        public static ProcStatus PreIncrement(DMProcState state) {
            return IncrementDecrement(state, 1, returnPrevious: false);
        }

        public static ProcStatus Decrement(DMProcState state) {
            return IncrementDecrement(state, -1, returnPrevious: true);
        }

        public static ProcStatus PreDecrement(DMProcState state) {
            return IncrementDecrement(state, -1, returnPrevious: false);
        }

        private static ProcStatus IncrementDecrement(DMProcState state, float adjustment, bool returnPrevious) {
            var reference = state.ReadReference();
            using var value = state.GetReferenceValue(reference, peek: true);
            DreamValue result = DreamOps.Increment(value, adjustment);

            state.AssignReference(reference, result);

            state.Push(returnPrevious ? value : result);
            return ProcStatus.Continue;
        }

        public static ProcStatus BitAnd(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();
            using var result = DreamOps.BitAnd(first, second, state.Proc.ObjectTree);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus BitNot(DMProcState state) {
            using var input = state.Pop();

            state.Push(DreamOps.BitNot(input));
            return ProcStatus.Continue;
        }

        public static ProcStatus BitOr(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();
            using var result = DreamOps.BitOr(first, second, state);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus BitShiftLeft(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();

            state.Push(DreamOps.BitShiftLeft(first, second));
            return ProcStatus.Continue;
        }

        public static ProcStatus BitShiftLeftReference(DMProcState state) {
            DreamReference reference = state.ReadReference();
            using var second = state.Pop();
            using var first = state.GetReferenceValue(reference, peek: true);
            DreamValue result = DreamOps.BitShiftLeft(first, second);

            state.AssignReference(reference, result);
            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus BitShiftRight(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();

            state.Push(DreamOps.BitShiftRight(first, second));
            return ProcStatus.Continue;
        }

        public static ProcStatus BitShiftRightReference(DMProcState state) {
            var reference = state.ReadReference();
            using var second = state.Pop();
            using var first = state.GetReferenceValue(reference, peek: true);
            DreamValue result = DreamOps.BitShiftRight(first, second);

            state.AssignReference(reference, result);
            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus BitXor(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();
            using var result = DreamOps.BitXor(first, second, state.Proc.ObjectTree);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus BitXorReference(DMProcState state) {
            using var second = state.Pop();
            DreamReference reference = state.ReadReference();
            using var first = state.GetReferenceValue(reference, peek: true);
            using var result = DreamOps.BitXor(first, second, state.Proc.ObjectTree);

            state.AssignReference(reference, result);
            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus BooleanAnd(DMProcState state) {
            using var a = state.Pop();
            int jumpPosition = state.ReadInt();

            if (!a.IsTruthy()) {
                state.Push(a);
                state.Jump(jumpPosition);
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus BooleanNot(DMProcState state) {
            using var value = state.Pop();

            state.Push(DreamOps.Not(value));
            return ProcStatus.Continue;
        }

        public static ProcStatus BooleanOr(DMProcState state) {
            using var a = state.Pop();
            int jumpPosition = state.ReadInt();

            if (a.IsTruthy()) {
                state.Push(a);
                state.Jump(jumpPosition);
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus Combine(DMProcState state) {
            var reference = state.ReadReference();
            using var second = state.Pop();
            using var first = state.GetReferenceValue(reference, peek: true);
            using var result = DreamOps.Combine(first, second, out bool assigns);

            if (assigns)
                state.AssignReference(reference, result);
            else
                state.PopReference(reference);
            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus Divide(DMProcState state) {
            // Division by zero takes the slow path, which pops before it throws
            if (state.TryPeekFloats(out var firstNum, out var secondNum) && secondNum != 0) {
                state.ReplaceFloats(firstNum / secondNum);
                return ProcStatus.Continue;
            }

            using var second = state.Pop();
            using var first = state.Pop();
            using var result = DreamOps.Divide(first, second, state);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus DivideReference(DMProcState state) {
            var reference = state.ReadReference();
            using var second = state.Pop();
            using var first = state.GetReferenceValue(reference, peek: true);
            using var result = DreamOps.DivideRef(first, second, state);

            state.AssignReference(reference, result);
            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus Mask(DMProcState state) {
            var reference = state.ReadReference();
            using var second = state.Pop();
            using var first = state.GetReferenceValue(reference, peek: true);
            using var result = DreamOps.Mask(first, second, out bool assigns);

            if (assigns)
                state.AssignReference(reference, result);
            else
                state.PopReference(reference);
            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus Modulus(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();
            using var result = DreamOps.Modulus(first, second);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus ModulusModulus(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();
            using var result = DreamOps.ModulusModulus(first, second);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus ModulusReference(DMProcState state) {
            using var second = state.Pop();
            var reference = state.ReadReference();
            using var first = state.GetReferenceValue(reference, peek: true);
            using var result = DreamOps.Modulus(first, second, inPlace: true);

            state.AssignReference(reference, result);
            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus ModulusModulusReference(DMProcState state) {
            using var second = state.Pop();
            var reference = state.ReadReference();
            using var first = state.GetReferenceValue(reference, peek: true);
            using var result = DreamOps.ModulusModulus(first, second, inPlace: true);

            state.AssignReference(reference, result);
            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus Multiply(DMProcState state) {
            if (state.TryPeekFloats(out var firstNum, out var secondNum)) {
                state.ReplaceFloats(firstNum * secondNum);
                return ProcStatus.Continue;
            }

            using var second = state.Pop();
            using var first = state.Pop();
            using var result = DreamOps.Multiply(first, second, state);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus MultiplyReference(DMProcState state) {
            var reference = state.ReadReference();
            using var second = state.Pop();
            using var first = state.GetReferenceValue(reference, peek: true);
            using var result = DreamOps.MultiplyRef(first, second, state);

            state.AssignReference(reference, result);
            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus Negate(DMProcState state) {
            using var first = state.Pop();
            using var result = DreamOps.Negate(first);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus Power(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();

            state.Push(DreamOps.Power(first, second));
            return ProcStatus.Continue;
        }

        public static ProcStatus Remove(DMProcState state) {
            var reference = state.ReadReference();
            using var second = state.Pop();
            using var first = state.GetReferenceValue(reference, peek: true);
            using var result = DreamOps.Remove(first, second, out bool assigns);

            if (assigns)
                state.AssignReference(reference, result);
            else
                state.PopReference(reference);
            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus Subtract(DMProcState state) {
            if (state.TryPeekFloats(out var firstNum, out var secondNum)) {
                state.ReplaceFloats(firstNum - secondNum);
                return ProcStatus.Continue;
            }

            using var second = state.Pop();
            using var first = state.Pop();
            using var result = DreamOps.Subtract(first, second, state);

            state.Push(result);
            return ProcStatus.Continue;
        }

        #endregion Math

        #region Comparisons

        public static ProcStatus CompareEquals(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();

            state.Push(new DreamValue(DreamOps.IsEqual(first, second) ? 1 : 0));
            return ProcStatus.Continue;
        }

        public static ProcStatus CompareEquivalent(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();

            state.Push(new DreamValue(DreamOps.IsEquivalent(first, second) ? 1 : 0));
            return ProcStatus.Continue;
        }

        public static ProcStatus CompareGreaterThan(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();
            using var result = DreamOps.GreaterThan(first, second);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus CompareGreaterThanOrEqual(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();
            using var result = DreamOps.GreaterThanOrEqual(first, second);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus CompareLessThan(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();
            using var result = DreamOps.LessThan(first, second);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus CompareLessThanOrEqual(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();
            using var result = DreamOps.LessThanOrEqual(first, second);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus Compare(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();

            state.Push(new DreamValue(DreamOps.Compare(first, second)));
            return ProcStatus.Continue;
        }

        public static ProcStatus CompareNotEquals(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();

            state.Push(new DreamValue(DreamOps.IsEqual(first, second) ? 0 : 1));
            return ProcStatus.Continue;
        }

        public static ProcStatus CompareNotEquivalent(DMProcState state) {
            using var second = state.Pop();
            using var first = state.Pop();

            state.Push(new DreamValue(DreamOps.IsEquivalent(first, second) ? 0 : 1));
            return ProcStatus.Continue;
        }

        public static ProcStatus IsInRange(DMProcState state) {
            var end = state.Pop();
            var start = state.Pop();
            var var = state.Pop();

            // A non-number is swapped for 0 before the Dispose() calls below, so its stack ref is never released.
            // Kept as it was, so ref counts do not change.
            if (var.Type != DreamValue.DreamValueType.Float) var = new DreamValue(0f);
            if (start.Type != DreamValue.DreamValueType.Float) start = new DreamValue(0f);
            if (end.Type != DreamValue.DreamValueType.Float) end = new DreamValue(0f);

            state.Push(new DreamValue(DreamOps.IsInRange(var, start, end) ? 1 : 0));
            end.Dispose();
            start.Dispose();
            var.Dispose();
            return ProcStatus.Continue;
        }

        public static ProcStatus AsType(DMProcState state) {
            using var typeValue = state.Pop();
            using var value = state.Pop();
            using var result = DreamOps.AsType(value, typeValue);

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus IsType(DMProcState state) {
            using var typeValue = state.Pop();
            using var value = state.Pop();

            state.Push(DreamOps.IsType(value, typeValue) ? DreamValue.True : DreamValue.False);
            return ProcStatus.Continue;
        }

        #endregion Comparisons

        #region Flow

        public static ProcStatus Call(DMProcState state) {
            DreamReference procRef = state.ReadReference();
            var argumentInfo = state.ReadProcArguments();

            DreamObject? instance;
            DreamProc proc;
            switch (procRef.Type) {
                case DMReference.Type.Self: {
                    instance = state.Instance;
                    proc = state.Proc;
                    break;
                }
                case DMReference.Type.SuperProc: {
                    instance = state.Instance;
                    if (state.Proc.SuperProc is not { } superProc) {
                        //Attempting to call a super proc where there is none will just return null
                        state.Push(DreamValue.Null);
                        return ProcStatus.Continue;
                    }

                    proc = superProc;

                    break;
                }
                case DMReference.Type.GlobalProc: {
                    instance = null;
                    proc = state.Proc.ObjectTree.Procs[procRef.Value];

                    break;
                }
                case DMReference.Type.SrcProc: {
                    instance = state.Instance;
                    if (instance == null)
                        throw new DMException("Cannot call src proc without an instance");

                    var procName = state.ResolveString(procRef.Value);
                    if (!instance.TryGetProc(procName, out var srcProc))
                        throw new DMException($"Type {instance.ObjectDefinition.Type} has no proc called \"{procName}\"");

                    proc = srcProc;

                    break;
                }
                default: throw new Exception($"Invalid proc reference type {procRef.Type}");
            }

            DreamProcArguments arguments = state.PopProcArguments(proc, argumentInfo);

            return state.Call(proc, instance, arguments);
        }

        public static ProcStatus CallStatement(DMProcState state) {
            var argumentsInfo = state.ReadProcArguments();
            using var source = state.Pop();
            // Null for call(a), where a is a proc reference
            using var procId = state.Pop();

            switch (source.Type) {
                case DreamValue.DreamValueType.DreamObject: {
                    DreamObject? dreamObject = source.MustGetValueAsDreamObject();
                    if (dreamObject is DreamObjectExternalProc externalProc) {
                        DreamProcArguments arguments = state.PopProcArguments(null, argumentsInfo);

                        return CallExtLoaded(state, externalProc, arguments);
                    }

                    DreamProc? proc = null;

                    switch (procId.Type) {
                        case DreamValue.DreamValueType.String:
                            proc = dreamObject?.GetProc(procId.MustGetValueAsString());
                            break;
                        case DreamValue.DreamValueType.DreamProc: {
                            proc = procId.MustGetValueAsProc();
                            break;
                        }
                    }

                    if (proc != null) {
                        DreamProcArguments arguments = state.PopProcArguments(proc, argumentsInfo);

                        return state.Call(proc, dreamObject, arguments);
                    }

                    throw new DMException($"Invalid proc ({procId} on {dreamObject})");
                }
                case DreamValue.DreamValueType.DreamProc: {
                    var proc = source.MustGetValueAsProc();

                    DreamProcArguments arguments = state.PopProcArguments(proc, argumentsInfo);

                    return state.Call(proc, null, arguments);
                }
                case DreamValue.DreamValueType.String:
                    if (procId.IsNull) {
                        // BYOND needs the full path here, call("name") doesn't work
                        if (state.Proc.ObjectTree.TryGetProcByPath(source.MustGetValueAsString(), out var pathProc)) {
                            DreamProcArguments arguments = state.PopProcArguments(pathProc, argumentsInfo);

                            return state.Call(pathProc, null, arguments);
                        }

                        // Clear the arguments from the stack. An arglist gives its own error, which BYOND does not show.
                        try {
                            state.PopProcArguments(null, argumentsInfo).Dispose();
                        } catch (DMException) { }

                        throw new DMException("bad proc");
                    }

                    // DLL Invoke
                    return CallExt(state, source, procId, argumentsInfo);

                default:
                    throw new DMException($"Call statement has an invalid source ({source})");
            }
        }

        public static ProcStatus Error(DMProcState state) {
            throw new Exception("Reached an error opcode");
        }

        public static ProcStatus Invalid(DMProcState state) {
            throw new Exception("Reached an invalid opcode!");
        }

        public static ProcStatus Jump(DMProcState state) {
            int position = state.ReadInt();

            state.Jump(position);
            return ProcStatus.Continue;
        }

        public static ProcStatus JumpIfFalse(DMProcState state) {
            int position = state.ReadInt();
            using var value = state.Pop();

            if (!value.IsTruthy()) {
                state.Jump(position);
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus JumpIfNull(DMProcState state) {
            int position = state.ReadInt();

            if (state.Peek().IsNull) {
                state.PopDrop();
                state.Jump(position);
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus JumpIfNullNoPop(DMProcState state) {
            int position = state.ReadInt();

            if (state.Peek().IsNull) {
                state.Jump(position);
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus JumpIfTrueReference(DMProcState state) {
            DreamReference reference = state.ReadReference();
            int position = state.ReadInt();

            using var value = state.GetReferenceValue(reference, true);

            if (value.IsTruthy()) {
                state.PopReference(reference);
                state.Push(value);
                state.Jump(position);
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus JumpIfFalseReference(DMProcState state) {
            DreamReference reference = state.ReadReference();
            int position = state.ReadInt();

            using var value = state.GetReferenceValue(reference, true);

            if (!value.IsTruthy()) {
                state.PopReference(reference);
                state.Push(value);
                state.Jump(position);
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus DereferenceField(DMProcState state) {
            int nameId = state.ReadInt();
            using var owner = state.Pop();
            using var value = DreamOps.GetField(owner, nameId, state.ResolveString(nameId), state.Proc.AtomManager);

            state.Push(value);
            return ProcStatus.Continue;
        }

        public static ProcStatus Return(DMProcState state) {
            using var returnValue = state.Pop();

            state.SetReturn(returnValue);
            return ProcStatus.Returned;
        }

        public static ProcStatus Throw(DMProcState state) {
            using var value = state.Pop();

            throw new DMThrowException(value);
        }

        public static ProcStatus Try(DMProcState state) {
            var catchPosition = state.ReadInt();
            var exceptionVarRef = state.ReadReference();
            if (exceptionVarRef.Type != DMReference.Type.Local)
                throw new Exception(
                    $"The reference to place a caught exception into must be a local. {exceptionVarRef} is not valid.");

            state.StartTryBlock(catchPosition, exceptionVarRef.Value);
            return ProcStatus.Continue;
        }

        public static ProcStatus TryNoValue(DMProcState state) {
            state.StartTryBlock(state.ReadInt());
            return ProcStatus.Continue;
        }

        public static ProcStatus EndTry(DMProcState state) {
            state.EndTryBlock();
            return ProcStatus.Continue;
        }

        public static ProcStatus Sin(DMProcState state) {
            float x = state.UnsafePopAsFloat();
            float result = SharedOperations.Sin(x);

            state.Push(new DreamValue(result));
            return ProcStatus.Continue;
        }

        public static ProcStatus Cos(DMProcState state) {
            float x = state.UnsafePopAsFloat();
            float result = SharedOperations.Cos(x);

            state.Push(new DreamValue(result));
            return ProcStatus.Continue;
        }

        public static ProcStatus Tan(DMProcState state) {
            float x = state.UnsafePopAsFloat();
            float result = SharedOperations.Tan(x);

            state.Push(new DreamValue(result));
            return ProcStatus.Continue;
        }

        public static ProcStatus ArcSin(DMProcState state) {
            float x = state.UnsafePopAsFloat();
            float result = SharedOperations.ArcSin(x);

            state.Push(new DreamValue(result));
            return ProcStatus.Continue;
        }

        public static ProcStatus ArcCos(DMProcState state) {
            float x = state.UnsafePopAsFloat();
            float result = SharedOperations.ArcCos(x);

            state.Push(new DreamValue(result));
            return ProcStatus.Continue;
        }

        public static ProcStatus ArcTan(DMProcState state) {
            float a = state.UnsafePopAsFloat();
            float result = SharedOperations.ArcTan(a);

            state.Push(new DreamValue(result));
            return ProcStatus.Continue;
        }

        public static ProcStatus ArcTan2(DMProcState state) {
            float y = state.UnsafePopAsFloat();
            float x = state.UnsafePopAsFloat();
            float result = SharedOperations.ArcTan(x, y);

            state.Push(new DreamValue(result));
            return ProcStatus.Continue;
        }

        public static ProcStatus Sqrt(DMProcState state) {
            float a = state.UnsafePopAsFloat();
            if (a < 0)
                throw new DMException($"illegal: sqrt({(float.IsInfinity(a) ? "-inf" : a.ToString("F6", System.Globalization.CultureInfo.InvariantCulture))})");

            float result = SharedOperations.Sqrt(a);

            state.Push(new DreamValue(result));
            return ProcStatus.Continue;
        }

        /// <summary>log(base, X). Values that are not numbers are 0. X and the base must not be 0 or less, and the base not 1.</summary>
        public static ProcStatus Log(DMProcState state) {
            using var baseArg = state.Pop();
            using var valueArg = state.Pop();
            valueArg.TryGetValueAsFloat(out var value);
            baseArg.TryGetValueAsFloat(out var baseValue);
            if (value <= 0 || baseValue <= 0 || baseValue == 1)
                throw new DMException($"log({DreamProcNativeHelpers.FormatSignificant(baseValue, 6)},{DreamProcNativeHelpers.FormatSignificant(value, 6)}) is not computable");

            float result = SharedOperations.Log(value, baseValue);

            state.Push(new DreamValue(result));
            return ProcStatus.Continue;
        }

        public static ProcStatus LogE(DMProcState state) {
            using var arg = state.Pop();
            arg.TryGetValueAsFloat(out var y);
            if (y <= 0)
                throw new DMException($"log({DreamProcNativeHelpers.FormatSignificant(y, 6)}) is not computable");

            float result = SharedOperations.Log(y);

            state.Push(new DreamValue(result));
            return ProcStatus.Continue;
        }

        public static ProcStatus Abs(DMProcState state) {
            float a = state.UnsafePopAsFloat();
            float result = SharedOperations.Abs(a);

            state.Push(new DreamValue(result));
            return ProcStatus.Continue;
        }

        public static ProcStatus SwitchCase(DMProcState state) {
            int casePosition = state.ReadInt();
            using var testValue = state.Pop();
            using var value = state.Pop();

            if (DreamOps.IsEqual(value, testValue)) {
                state.Jump(casePosition);
            } else {
                state.Push(value);
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus SwitchCaseRange(DMProcState state) {
            int casePosition = state.ReadInt();
            using var rangeUpper = state.Pop();
            using var rangeLower = state.Pop();
            using var value = state.Pop();

            if (DreamOps.IsInSwitchRange(value, rangeLower, rangeUpper)) {
                state.Jump(casePosition);
            } else {
                state.Push(value);
            }

            return ProcStatus.Continue;
        }

        //Copy & run the interpreter in a new thread
        //Jump the current thread to after the spawn's code
        public static ProcStatus Spawn(DMProcState state) {
            int jumpTo = state.ReadInt();
            float delay = state.UnsafePopAsFloat();

            // TODO: It'd be nicer if we could use something such as DreamThread.Spawn here
            // and have state.Spawn return a ProcState instead
            DreamThread newContext = state.Spawn();

            //Negative delays mean the spawned code runs immediately
            if (delay < 0) {
                newContext.Resume().Dispose();
                // TODO: Does the rest of the proc get scheduled?
                // Does the value of the delay mean anything?
            } else {
                state.ProcScheduler.ScheduleSpawn(newContext, delay);
            }

            state.Jump(jumpTo);
            return ProcStatus.Continue;
        }

        public static ProcStatus DebuggerBreakpoint(DMProcState state) {
            return state.DebugManager.HandleBreakpoint(state);
        }

        public static ProcStatus ReturnReferenceValue(DMProcState state) {
            var reference = state.ReadReference();
            using var value = state.GetReferenceValue(reference);

            state.SetReturn(value);
            return ProcStatus.Returned;
        }

        #endregion Flow

        #region Builtins

        public static ProcStatus GetStep(DMProcState state) {
            using var d = state.Pop();
            using var l = state.Pop();

            // An area has no step. A dir that is not a number is 0.
            if (!l.TryGetValueAsDreamObject<DreamObjectAtom>(out var loc) || loc is DreamObjectArea) {
                state.Push(DreamValue.Null);
                return ProcStatus.Continue;
            }

            d.TryGetValueAsInteger(out var dir);
            // A step key held through a frame change keeps its world direction (SHUTTLE-12)
            if (loc is DreamObjectMovable movable && (dir & 15) != 0 && (dir & (int)(AtomDirection.Up | AtomDirection.Down)) == 0 &&
                (movable.KeyLatch != 0 || state.Proc.DreamMapManager.HasMovingGrids)) {
                var asked = dir;
                dir = state.Proc.DreamMapManager.KeyStepDir(movable, dir, true);
                var to = DreamProcNativeHelpers.GetStep(state.Proc.AtomManager, state.Proc.DreamMapManager, loc, (AtomDirection)dir);
                state.Push(new(state.Proc.DreamMapManager.KeyStepAllowed(movable, asked, to) ? to : movable.Loc));
                return ProcStatus.Continue;
            }

            state.Push(new(DreamProcNativeHelpers.GetStep(state.Proc.AtomManager, state.Proc.DreamMapManager, loc, (AtomDirection)dir)));
            return ProcStatus.Continue;
        }

        public static ProcStatus Length(DMProcState state) {
            using var o = state.Pop();

            state.Push(DreamProcNativeRoot._length(o, true));
            return ProcStatus.Continue;
        }

        public static ProcStatus GetDir(DMProcState state) {
            using var loc2R = state.Pop();
            using var loc1R = state.Pop();

            // Pixlocs compare their pixel positions
            if (loc1R.TryGetValueAsDreamObject<DreamObjectPixloc>(out var pixloc1) &&
                loc2R.TryGetValueAsDreamObject<DreamObjectPixloc>(out var pixloc2)) {
                float dx = pixloc2.X - pixloc1.X, dy = pixloc2.Y - pixloc1.Y;
                var pixlocDir = (dy > 0 ? AtomDirection.North : dy < 0 ? AtomDirection.South : AtomDirection.None) |
                                (dx > 0 ? AtomDirection.East : dx < 0 ? AtomDirection.West : AtomDirection.None);

                state.Push(new DreamValue((int)pixlocDir));
                return ProcStatus.Continue;
            }

            if (!loc1R.TryGetValueAsDreamObject<DreamObjectAtom>(out var loc1)) {
                state.Push(new DreamValue(0));
                return ProcStatus.Continue;
            }

            if (!loc2R.TryGetValueAsDreamObject<DreamObjectAtom>(out var loc2)) {
                state.Push(new DreamValue(0));
                return ProcStatus.Continue;
            }

            // A flying ship and its host: in the tiles of Loc1's level (SHUTTLE-10), so get_step(Loc1, get_dir(Loc1, Loc2)) goes towards Loc2
            var pos1 = state.Proc.AtomManager.GetAtomPosition(loc1);
            var pos2 = state.Proc.AtomManager.GetAtomPosition(loc2);
            state.Proc.DreamMapManager.InFrameOf(pos1, ref pos2);
            state.Push(new((int)DreamProcNativeHelpers.GetDir(pos1, pos2)));
            return ProcStatus.Continue;
        }

        public static ProcStatus Gradient(DMProcState state) {
            var argumentInfo = state.ReadProcArguments();
            DreamValue result;

            // With named arguments, the index is named or it is the last argument with no name (BYOND)
            if (argumentInfo.Type == DMCallArgumentsType.FromStackKeyed) {
                var stack = state.PopCount(argumentInfo.StackSize);
                try {
                    var items = new List<DreamValue>(stack.Length / 2);
                    DreamValue? index = null, space = null;
                    for (int i = 0; i < stack.Length; i += 2) {
                        stack[i].TryGetValueAsString(out var key);
                        if (key == "index")
                            index = stack[i + 1];
                        else if (key == "space")
                            space = stack[i + 1];
                        else
                            items.Add(stack[i + 1]);
                    }

                    // gradient(list, index) takes its index from the second argument, if it has no name, and its
                    // space from the list
                    if (items.Count > 0 && items[0].TryGetValueAsDreamList(out _)) {
                        index = stack.Length > 3 && stack[2].IsNull ? stack[3] : null;
                        space = null;
                        items.RemoveRange(1, items.Count - 1);
                    } else if (index == null && stack.Length >= 2 && stack[^2].IsNull) {
                        // /tg/ BlendHSV: gradient(0, a, 1, b, "loop", space = COLORSPACE_HSV, amount)
                        index = stack[^1];
                        items.RemoveAt(items.Count - 1);
                    }

                    if (index is not { } indexValue)
                        throw new DMException("missing index");
                    result = CalculateGradient(items, space ?? DreamValue.Null, indexValue);
                } finally {
                    foreach (var value in stack)
                        value.Dispose();
                }
            } else if (argumentInfo.Type == DMCallArgumentsType.FromArgumentList) {
                using var argListValue = state.Pop();
                if (!argListValue.TryGetValueAsDreamList(out var argList))
                    throw new DMException("Invalid gradient() arguments");

                var items = new List<DreamValue>();
                DreamValue? index = null, space = null;
                bool keyed = false;
                foreach (var value in argList.EnumerateValues()) {
                    value.TryGetValueAsString(out var key);
                    if (key == "index" && argList.ContainsKey(value)) {
                        index = argList.GetValue(value);
                        keyed = true;
                    } else if (key == "space" && argList.ContainsKey(value)) {
                        space = argList.GetValue(value);
                        keyed = true;
                    } else {
                        items.Add(value);
                    }
                }

                // Without named arguments the last one is the index, as in a plain call
                if (!keyed && items.Count > 0) {
                    index = items[^1];
                    items.RemoveAt(items.Count - 1);
                }

                if (index is not { } indexValue)
                    throw new DMException("missing index");
                result = CalculateGradient(items, space ?? DreamValue.Null, indexValue);
            } else {
                using var arguments = state.PopProcArguments(null, argumentInfo);
                var items = new List<DreamValue>(arguments.Count);
                for (int i = 0; i < arguments.Count - 1; i++)
                    items.Add(arguments.Values[i]);

                result = CalculateGradient(items, DreamValue.Null, arguments.Count > 0 ? arguments.Values[^1] : DreamValue.Null);
            }

            state.Push(result);
            return ProcStatus.Continue;
        }

        public static ProcStatus Rgb(DMProcState state) {
            var argumentInfo = state.ReadProcArguments();
            using var arguments = new DMProcState.DMStackArguments(state, argumentInfo);

            var argumentsArray = arguments.ToArray();
            if (argumentsArray.Length is < 3 or > 5)
                throw new DMException("Expected 3 to 5 arguments for rgb()");

            var values = new (string?, float?)[arguments.Count];
            for (int i = 0; i < argumentsArray.Length; i++) {
                var arg = argumentsArray[i];
                float? argValue = arg.Value.IsNull ? null : arg.Value.UnsafeGetValueAsFloat();

                if (arg.Key.TryGetValueAsString(out var argName)) {
                    values[i] = (argName, argValue);
                } else {
                    values[i] = (null, argValue);
                }
            }

            var result = SharedOperations.ParseRgb(values);
            state.Push(new DreamValue(result));
            return ProcStatus.Continue;
        }

        /* vars:

        animate smoothly:

        alpha
        color
        glide_size
        infra_luminosity
        layer
        maptext_width, maptext_height, maptext_x, maptext_y
        luminosity
        pixel_x, pixel_y, pixel_w, pixel_z
        icon_w, icon_z
        transform

        do not animate smoothly:

        dir
        icon
        icon_state
        invisibility
        maptext
        suffix

        */
        private static readonly string[] AnimatePositionalParams = ["time", "loop", "easing", "flags", "delay", "tag", "command"];

        // BYOND 516 only accepts these, by name or in a list
        private static readonly HashSet<string> AnimateVars = [
            "alpha", "appearance", "color", "dir", "icon", "icon_state", "infra_luminosity", "invisibility", "layer",
            "luminosity", "maptext", "maptext_height", "maptext_width", "maptext_x", "maptext_y", "pixel_w", "pixel_x",
            "pixel_y", "pixel_z", "space", "suffix", "transform"
        ];

        public static ProcStatus Animate(DMProcState state) {
            var argumentInfo = state.ReadProcArguments();
            using var callArguments = new DMProcState.DMStackArguments(state, argumentInfo);
            var arguments = new Dictionary<string, DreamValue>();

            if (callArguments.Count == 0) {
                state.Push(DreamValue.Null);
                return ProcStatus.Continue;
            }

            try {
                var argumentsArray = callArguments.ToArray();
                foreach (var (name, value) in argumentsArray) {
                    if (name.TryGetValueAsString(out var argName))
                        AddAnimateArgument(arguments, argName, value);
                }

                // An unnamed appearance or list of vars is the appearance argument, but only if there's also a named one
                var takesUnnamedLook = arguments.Count > 0 && !arguments.ContainsKey("appearance");
                var hasObjectArg = arguments.TryGetValue("Object", out var objArg);
                if (!hasObjectArg && argumentsArray[0].Key == DreamValue.Null && !IsAnimateLook(argumentsArray[0].Value)) {
                    objArg = argumentsArray[0].Value;
                    hasObjectArg = true;
                }

                // Unnamed arguments after the object fill time, loop, easing, flags, delay, tag, command in order,
                // skipping those given by name (BYOND). TGMC's SpinAnimation passes its loop so:
                // animate(src, transform = M, time = speed, loops, flags = ...). They were dropped, so nothing looped.
                var positionalParam = 0;
                for (var i = hasObjectArg && argumentsArray[0].Key == DreamValue.Null ? 1 : 0; i < argumentsArray.Length; i++) {
                    if (argumentsArray[i].Key != DreamValue.Null)
                        continue;

                    if (IsAnimateLook(argumentsArray[i].Value)) {
                        if (takesUnnamedLook)
                            AddAnimateArgument(arguments, "appearance", argumentsArray[i].Value);
                        continue;
                    }

                    while (positionalParam < AnimatePositionalParams.Length && arguments.ContainsKey(AnimatePositionalParams[positionalParam]))
                        positionalParam++;
                    if (positionalParam >= AnimatePositionalParams.Length)
                        break;

                    var value = argumentsArray[i].Value;
                    value.IncRef();
                    arguments[AnimatePositionalParams[positionalParam++]] = value;
                }

                bool chainAnim = false;

                if (!objArg.TryGetValueAsDreamObject<DreamObject>(out var obj)) {
                    if (hasObjectArg && objArg.IsNull) {
                        state.Push(DreamValue.Null);
                        return ProcStatus.Continue;
                    }

                    // A filter object read from a list (O.filters[1]) is gone once no var holds it; its filter is not
                    if (state.Thread.LastAnimatedObject is not ({ Deleted: false, Deleting: false } or DreamObjectFilter) ||
                        state.Thread.LastAnimatedObject is not { } lastObj) {
                        state.Push(DreamValue.Null);
                        return ProcStatus.Continue;
                    }

                    obj = lastObj;
                    chainAnim = true;
                }

                state.Thread.LastAnimatedObject = obj;
                // animate(Object) alone stops its animations (DM reference). It was sent as an empty step that put
                // back the vars at the call, over vars set after it in the same tick (animate(D); D.pixel_y = 0).
                if (!chainAnim && callArguments.Count == 1) {
                    if (obj is DreamObjectFilter stopFilter) {
                        if (FilterOwner(stopFilter) is { } stopOwner)
                            state.Proc.AtomManager.StopAppearanceAnimation(stopOwner.Owner, FilterAnimationTag(stopOwner, stopFilter));
                    } else {
                        state.Proc.AtomManager.StopAppearanceAnimation(obj, null);
                    }

                    state.Push(DreamValue.Null);
                    return ProcStatus.Continue;
                }

                if (obj is not DreamObjectFilter) {
                    foreach (var name in arguments.Keys) {
                        if (name != "Object" && !AnimateVars.Contains(name) && Array.IndexOf(AnimatePositionalParams, name) < 0)
                            throw new DMException($"bad arg name '{name}'"); // BYOND's message
                    }
                }

                var chainStep = chainAnim;

                arguments.TryGetValue("time", out var timeArg);
                arguments.TryGetValue("loop", out var loopArg);
                arguments.TryGetValue("easing", out var easingArg);
                arguments.TryGetValue("flags", out var flagsArg);
                arguments.TryGetValue("delay", out var delayArg);
                arguments.TryGetValue("tag", out var tagArg);
                arguments.TryGetValue("command", out var commandArg);
                loopArg.TryGetValueAsInteger(out int loop);
                easingArg.TryGetValueAsInteger(out int easing);
                flagsArg.TryGetValueAsInteger(out int flagsInt);
                delayArg.TryGetValueAsInteger(out int delay);
                string? tag = null;
                if (tagArg.TryGetValueAsString(out var tagString) && tagString.Length > 0)
                    tag = tagString;
                string? command = null;
                if (commandArg.TryGetValueAsString(out var commandString) && commandString.Length > 0)
                    command = commandString;

                if (!timeArg.TryGetValueAsFloat(out float time)) {
                    // A non-number time arg results in the animation happening instantly
                    time = 0f;
                }

                if (!Enum.IsDefined(typeof(AnimationEasing), easing & ~((int)AnimationEasing.EaseIn | (int)AnimationEasing.EaseOut)))
                    throw new ArgumentOutOfRangeException("easing", easing, $"Invalid easing value in animate(): {easing}");

                var flags = (AnimationFlags)flagsInt;
                if (tag is not null)
                    flags |= AnimationFlags.AnimationParallel;
                if ((flags & (AnimationFlags.AnimationParallel | AnimationFlags.AnimationContinue)) != 0)
                    chainAnim = true;
                if ((flags & AnimationFlags.AnimationEndNow) != 0)
                    chainAnim = false;

                var atomManager = state.Proc.AtomManager;
                if (obj is DreamObjectFilter filterObject) {
                    AnimateFilter(state, filterObject, arguments, TimeSpan.FromMilliseconds(time * 100), (AnimationEasing)easing,
                        loop, flags, delay, chainStep && (flags & AnimationFlags.AnimationEndNow) == 0, command);
                    state.Push(DreamValue.Null);
                    return ProcStatus.Continue;
                }

                if (tag is not null && !arguments.Any(arg => atomManager.IsValidAppearanceVar(arg.Key))) {
                    atomManager.StopAppearanceAnimation(obj, tag);
                    state.Push(DreamValue.Null);
                    return ProcStatus.Continue;
                }

                var duration = TimeSpan.FromMilliseconds(time * 100);
                atomManager.AnimateAppearance(obj, duration, (AnimationEasing)easing, loop, flags, delay, chainAnim, tag, command, appearance => {
                    bool isRelative = flags.HasFlag(AnimationFlags.AnimationRelative);

                    foreach (var arg in arguments) {
                        if (!atomManager.IsValidAppearanceVar(arg.Key))
                            continue;

                        var animateValue = arg.Value;

                        if (arg.Key == "appearance") {
                            if (obj is not DreamObjectClient && atomManager.TryCreateAppearanceFor(obj, animateValue, out var look)) {
                                atomManager.TakeUndrawnVars(obj, animateValue, look);
                                appearance.CopyFrom(look);
                                look.Dispose();
                            }

                            continue;
                        }

                        if (isRelative) {
                            switch (arg.Key) {
                                case "transform":
                                    if (!animateValue.TryGetValueAsDreamObject<DreamObjectMatrix>(out var multTransform))
                                        break;

                                    var objTransformClone = DreamObjectMatrix.MakeMatrix(state.Proc.ObjectTree, appearance.Transform);

                                    DreamObjectMatrix.MultiplyMatrix(objTransformClone, multTransform);
                                    animateValue = new(objTransformClone);
                                    break;
                                case "color": {
                                    ColorMatrix cMatrix;
                                    if (animateValue.TryGetValueAsString(out var colorStr) && Color.TryParse(colorStr, out var colorObj)) {
                                        cMatrix = new ColorMatrix(colorObj);
                                    } else if (!animateValue.TryGetValueAsDreamList(out var colorList) || !DreamProcNativeHelpers.TryParseColorMatrix(colorList, out cMatrix)) {
                                        cMatrix = ColorMatrix.Identity; //fallback to identity if invalid
                                    }

                                    ColorMatrix objCMatrix;
                                    using var objColor = obj.GetVariable("color");
                                    if (objColor.TryGetValueAsString(out var objColorStr) && Color.TryParse(objColorStr, out var objColorObj)) {
                                        objCMatrix = new ColorMatrix(objColorObj);
                                    } else if (!objColor.TryGetValueAsDreamList(out var objColorList) || !DreamProcNativeHelpers.TryParseColorMatrix(objColorList, out objCMatrix)) {
                                        objCMatrix = ColorMatrix.Identity; //fallback to identity if invalid
                                    }

                                    ColorMatrix.Multiply(ref objCMatrix, ref cMatrix, out var resultMatrix);
                                    animateValue = new DreamValue(new DreamList(state.Proc.ObjectTree.List.ObjectDefinition, resultMatrix.GetValues().Select(x => new DreamValue(x)).ToArray(), null));
                                    break;
                                }
                                case "pixel_x":
                                case "pixel_y":
                                case "pixel_z":
                                case "pixel_w":
                                case "icon_z":
                                case "icon_w":
                                case "maptext_width":
                                case "maptext_height":
                                case "maptext_x":
                                case "maptext_y":
                                case "luminosity":
                                case "layer":
                                case "alpha": {
                                    using var originalValue = atomManager.GetAppearanceVar(appearance, arg.Key);
                                    var originalFloat = originalValue.UnsafeGetValueAsFloat();

                                    animateValue = new(animateValue.UnsafeGetValueAsFloat() + originalFloat);
                                    break;
                                }
                            }
                        }

                        obj.SetVariableValue(arg.Key, animateValue);
                        atomManager.SetAppearanceVar(appearance, arg.Key, animateValue);
                    }
                });

                state.Push(DreamValue.Null);
                return ProcStatus.Continue;
            } finally {
                foreach (var argument in arguments.Values)
                    argument.Dispose();
            }
        }

        /// <summary>The filter list of the atom that has this filter now, or null</summary>
        private static DreamFilterList? FilterOwner(DreamObjectFilter filter) {
            if (filter.ReadOnly || filter.AttachedTo is not { } list || list.Owner.Deleted)
                return null;

            return list.GetIndexOfFilter(filter.Filter) >= 0 ? list : null;
        }

        /// <summary>The client animation tag of one filter of an atom: its steps run beside the atom's own</summary>
        private static string FilterAnimationTag(DreamFilterList list, DreamObjectFilter filter) {
            return "\u0001filter " + (filter.Filter.FilterName ?? list.GetIndexOfFilter(filter.Filter).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>Whether animate() accepts the value as an unnamed appearance argument</summary>
        private static bool IsAnimateLook(DreamValue value) {
            return value.TryGetValueAsAppearance(out _) || value.TryGetValueAsDreamList(out _) ||
                   (value.TryGetValueAsDreamObject<DreamObjectImage>(out var image) && image.IsMutableAppearance);
        }

        private static void AddAnimateArgument(Dictionary<string, DreamValue> arguments, string name, DreamValue value) {
            if (name == "appearance" && value.TryGetValueAsDreamList(out var list)) {
                // A list of vars and their values
                foreach (var key in list.EnumerateValues().ToArray()) {
                    if (!key.TryGetValueAsString(out var varName))
                        continue;

                    using var varValue = list.GetValue(key);
                    AddAnimateArgument(arguments, varName, varValue);
                }

                return;
            }

            value.IncRef();
            if (arguments.TryGetValue(name, out var old))
                old.DecRef();
            arguments[name] = value;
        }

        /// <summary>
        /// animate() of a filter. The vars change at once on the server, as for an atom. The client animates the
        /// filter as a parallel step of the owner atom's appearance, with a tag for the filter.
        /// </summary>
        private static void AnimateFilter(DMProcState state, DreamObjectFilter filterObject, Dictionary<string, DreamValue> arguments,
            TimeSpan duration, AnimationEasing easing, int loop, AnimationFlags flags, int delay, bool chainStep, string? command) {
            var relative = (flags & AnimationFlags.AnimationRelative) != 0;

            DreamFilter Apply(DreamFilter filter) {
                foreach (var (name, value) in arguments) {
                    if (name == "Object" || Array.IndexOf(AnimatePositionalParams, name) >= 0)
                        continue;

                    var newValue = value;
                    if (relative && value.TryGetValueAsFloat(out var add)) {
                        try {
                            using var old = DreamFilterHelpers.GetVar(filter, name, state.Proc.ObjectTree);
                            if (old.TryGetValueAsFloat(out var oldFloat))
                                newValue = new DreamValue(oldFloat + add);
                        } catch (Exception) {
                        }
                    }

                    try {
                        filter = DreamFilterHelpers.SetVar(filter, name, newValue) ?? filter;
                    } catch (Exception) {
                        throw new DMException($"bad arg name '{name}'"); // BYOND's error for a var the filter has not
                    }
                }

                return filter;
            }

            if (filterObject.ReadOnly)
                return;

            var list = FilterOwner(filterObject);
            if (list == null)
                throw new DMException("Cannot animate abstract filter");

            var tag = FilterAnimationTag(list, filterObject);
            // The first step has the tag (the client runs it in parallel); a chained step joins its sequence
            state.Proc.AtomManager.AnimateAppearance(list.Owner, duration, easing, loop, flags & ~AnimationFlags.AnimationParallel,
                delay, chainStep, chainStep ? null : tag, command, appearance => {
                    var index = -1;
                    for (var i = 0; i < appearance.Filters.Count; i++) {
                        if (appearance.Filters[i] == filterObject.Filter) {
                            index = i;
                            break;
                        }
                    }

                    var newFilter = Apply(filterObject.Filter);
                    filterObject.Filter = newFilter;
                    if (index >= 0)
                        appearance.Filters[index] = newFilter;
                });
        }

        public static ProcStatus LocateCoord(DMProcState state) {
            var z = (int)state.UnsafePopAsFloat();
            var y = (int)state.UnsafePopAsFloat();
            var x = (int)state.UnsafePopAsFloat();

            state.Proc.DreamMapManager.TryGetTurfAt((x, y), z, out var turf);
            state.Push(new DreamValue(turf));
            return ProcStatus.Continue;
        }

        public static ProcStatus Locate(DMProcState state) {
            using var containerStack = state.Pop();
            using var value = state.Pop();
            if (!containerStack.TryGetValueAsDreamObject(out var container)) {
                state.Push(DreamValue.Null);
                return ProcStatus.Continue;
            }

            // Enumerate atoms rather than creating a list of every /atom using WorldContentsList.GetValues()
            if (container is DreamObjectWorld && value.Type != DreamValue.DreamValueType.String) {
                // "locate(value) in world" only works on type paths. Other values return null.
                if (value.TryGetValueAsType(out var searchingType)) {
                    var result = state.Proc.AtomManager.EnumerateAtoms(searchingType).FirstOrDefault();

                    state.Push(new(result));
                } else {
                    state.Push(DreamValue.Null);
                }

                return ProcStatus.Continue;
            }

            DreamList? containerList;
            if (container is DreamObjectAtom) {
                using var contents = container.GetVariable("contents");

                contents.TryGetValueAsDreamList(out containerList);
            } else {
                containerList = container as DreamList;
            }

            if (value.TryGetValueAsString(out var refString)) {
                using var refValue = state.Proc.RefManager.LocateRef(refString);

                if(container is not DreamObjectWorld && containerList is not null) { //if it's a valid ref, it's in world, we don't need to check
                    state.Push(containerList.ContainsValue(refValue) ? refValue : DreamValue.Null);
                } else {
                    state.Push(refValue);
                }
            } else if (value.TryGetValueAsType(out var ancestor)) {
                if (containerList == null) {
                    state.Push(DreamValue.Null);

                    return ProcStatus.Continue;
                }

                foreach (DreamValue containerItem in containerList.EnumerateValues()) {
                    DreamObjectDefinition itemDef;
                    if (containerItem.TryGetValueAsType(out var type)) {
                        itemDef = type.ObjectDefinition;
                    } else if (containerItem.TryGetValueAsDreamObject(out var dmObject) && dmObject != null) {
                        itemDef = dmObject.ObjectDefinition;
                    } else {
                        continue;
                    }

                    if (itemDef.IsSubtypeOf(ancestor)) {
                        state.Push(containerItem);

                        return ProcStatus.Continue;
                    }
                }

                state.Push(DreamValue.Null);
            } else {
                if (containerList == null) {
                    state.Push(DreamValue.Null);

                    return ProcStatus.Continue;
                }

                state.Push(containerList.ContainsValue(value) ? value : DreamValue.Null);
            }

            return ProcStatus.Continue;
        }

        /// <summary>
        /// pick(w1; v1, w2; v2, ...). A weight that is not a number is 0. At least one weight must not be 0.
        /// A pick past every cumulative weight, as with NaN or infinite weights, takes the last value.
        /// </summary>
        public static ProcStatus PickWeighted(DMProcState state) {
            int count = state.ReadInt();

            // The stack has the last pair on top
            var values = new DreamValue[count];
            var weights = new float[count];
            for (int i = count - 1; i >= 0; i--) {
                values[i] = state.Pop();
                using var weightValue = state.Pop();
                weights[i] = weightValue.TryGetValueAsFloat(out var weight) ? weight : 0;
            }

            float totalWeight = 0;
            foreach (var weight in weights)
                totalWeight += weight;

            if (totalWeight == 0) {
                foreach (var value in values)
                    value.Dispose();
                throw new DMException("At least one element must have non-zero probability");
            }

            float pick = state.DreamManager.Random.NextFloat() * totalWeight;
            int chosen = count - 1;
            float cumulative = 0;
            for (int i = 0; i < count; i++) {
                cumulative += weights[i];
                if (pick < cumulative) {
                    chosen = i;
                    break;
                }
            }

            state.Push(values[chosen]);
            for (int i = 0; i < count; i++) {
                if (i != chosen)
                    values[i].Dispose();
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus PickUnweighted(DMProcState state) {
            int count = state.ReadInt();

            if (count == 1) {
                using var value = state.Pop();

                List<DreamValue> values;
                if (value.TryGetValueAsIDreamList(out var list)) {
                    if (list is not DreamList dreamList)
                        throw new DMException("cannot read from list");

                    // A plain list: no copy of it for each pick (PERF-12: 61 MB in 140 s of a /tg/ round)
                    if (list.GetType() == typeof(DreamList)) {
                        var length = dreamList.GetLength();
                        if (length == 0)
                            throw new DMException("pick() from empty list");

                        using var picked = dreamList.GetValue(new DreamValue(state.DreamManager.Random.Next(0, length) + 1));
                        state.Push(picked);
                        return ProcStatus.Continue;
                    }

                    values = list.EnumerateValues().ToList();
                } else {
                    state.Push(value);
                    return ProcStatus.Continue;
                }

                if (values.Count == 0)
                    throw new DMException("pick() from empty list");

                state.Push(values[state.DreamManager.Random.Next(0, values.Count)]);
            } else {
                int pickedIndex = state.DreamManager.Random.Next(0, count);
                var possibleValues = state.PopCount(count);
                var pickedValue = possibleValues[pickedIndex];
                pickedValue.IncRef();

                foreach (var value in possibleValues)
                    value.Dispose();
                state.ReleasePoppedStackValues(count);
                state.Push(pickedValue);
                pickedValue.DecRef();
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus Prob(DMProcState state) {
            using var probability = state.Pop();

            if (probability.TryGetValueAsFloat(out float probabilityValue)) {
                int result = state.DreamManager.Random.Prob(probabilityValue) ? 1 : 0;

                state.Push(new DreamValue(result));
            } else {
                state.Push(new DreamValue(0));
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus IsSaved(DMProcState state) {
            using var key = state.Pop();
            using var owner = state.Pop();

            // number indices always evaluate to false here
            if (key.TryGetValueAsFloat(out _)) {
                state.Push(DreamValue.False);
                return ProcStatus.Continue;
            }

            if (!key.TryGetValueAsString(out string? property)) {
                throw new DMException($"Invalid var for issaved() call: {key}");
            }

            if (owner.TryGetValueAsDreamObject<DreamObject>(out var dreamObject)) {
                state.Push(dreamObject.IsSaved(property) ? DreamValue.True : DreamValue.False);
                return ProcStatus.Continue;
            }

            DreamObjectDefinition objectDefinition;
            if (owner.TryGetValueAsDreamObject<DreamObject>(out var dreamObject2)) {
                objectDefinition = dreamObject2.ObjectDefinition;
            } else if (owner.TryGetValueAsType(out var type)) {
                objectDefinition = type.ObjectDefinition;
            } else {
                throw new DMException($"Invalid owner for issaved() call {owner}");
            }

            if (objectDefinition.GlobalVariables.ContainsKey(property)
            || (objectDefinition.ConstVariables is not null && objectDefinition.ConstVariables.Contains(property))
            || (objectDefinition.TmpVariables is not null && objectDefinition.TmpVariables.Contains(property))) {
                state.Push(new DreamValue(0));
            } else {
                state.Push(new DreamValue(1));
            }

            return ProcStatus.Continue;
        }

        #endregion Builtins

        #region Others

        private static void PerformOutput(DreamValue a, DreamValue b) {
            if (a.TryGetValueAsDreamResource(out var resource)) {
                resource.Output(b);
            } else if (a.TryGetValueAsDreamObject(out var dreamObject)) {
                if (dreamObject == null)
                    return;

                dreamObject.OperatorOutput(b);
            } else if (a.TryGetValueAsFloatCoerceNull(out _)) { // no-op
                // TODO: When we have runtime pragmas we should probably emit a no-op runtime. They probably meant to do <<= not <<
            }

            // BYOND 516: a text or other left side does nothing too (no file is written)
        }

        public static ProcStatus OutputReference(DMProcState state) {
            DreamReference leftRef = state.ReadReference();
            using var right = state.Pop();

            if (leftRef.Type == DMReference.Type.ListIndex) {
                state.GetIndexReferenceValues(leftRef, out var outputIndex, out var indexing, peek: true);

                if (indexing.TryGetValueAsDreamObject<DreamObjectSavefile>(out _)) {
                    // Savefiles get some special treatment.
                    // "savefile[A] << B" is the same as "savefile[A] = B", but an A that is not text does nothing
                    if (!outputIndex.TryGetValueAsString(out _)) {
                        state.PopReference(leftRef);
                        return ProcStatus.Continue;
                    }

                    state.AssignReference(leftRef, right);
                    return ProcStatus.Continue;
                }
            }

            using var value = state.GetReferenceValue(leftRef);
            PerformOutput(value, right);
            return ProcStatus.Continue;
        }

        public static ProcStatus Output(DMProcState state) {
            using var right = state.Pop();
            using var left = state.Pop();

            PerformOutput(left, right);
            return ProcStatus.Continue;
        }

        public static ProcStatus Input(DMProcState state) {
            DreamReference leftRef = state.ReadReference();
            DreamReference rightRef = state.ReadReference();

            if (leftRef.Type == DMReference.Type.ListIndex) {
                state.GetIndexReferenceValues(leftRef, out _, out var indexing, peek: true);

                if (indexing.TryGetValueAsDreamObject<DreamObjectSavefile>(out _)) {
                    // Savefiles get some special treatment.
                    // "savefile[A] >> B" is the same as "B = savefile[A]"
                    state.AssignReference(rightRef, state.GetReferenceValue(leftRef));
                    return ProcStatus.Continue;
                } else {
                    // Pop the reference's stack values
                    state.PopReference(leftRef);
                    state.PopReference(rightRef);
                }
            } else {
                using var leftValue = state.GetReferenceValue(leftRef);

                if (leftValue.TryGetValueAsDreamObject<DreamObjectSavefile>(out var savefile)) {
                    // Savefiles get some special treatment.
                    // "savefile >> B" is the same as "B = savefile[current_dir]"
                    using var result = savefile.OperatorInput();

                    state.AssignReference(rightRef, result);
                    return ProcStatus.Continue;
                }
            }

            throw new NotImplementedException($"Input operation is unimplemented for {leftRef} and {rightRef}");
        }

        public static ProcStatus Browse(DMProcState state) {
            using var optionsStack = state.Pop();
            using var bodyStack = state.Pop();
            using var receiverStack = state.Pop();

            optionsStack.TryGetValueAsString(out var options);
            if (!receiverStack.TryGetValueAsDreamObject<DreamObject>(out var receiver))
                return ProcStatus.Continue;

            IEnumerable<DreamConnection> clients;
            if (receiver is DreamObjectMob { Connection: {} mobConnection }) {
                clients = new[] { mobConnection };
            } else if (receiver is DreamObjectClient receiverClient) {
                clients = new[] { receiverClient.Connection };
            } else if (receiver == state.DreamManager.WorldInstance) {
                clients = state.DreamManager.Connections;
            } else {
                return ProcStatus.Continue; // BYOND 516: a datum, obj or list gets nothing, no error
            }

            DreamResource? browseResource = null;
            string? browseValue;
            if (bodyStack.TryGetValueAsDreamResource(out var resource)) {
                browseResource = resource;
                browseValue = null;
            } else if (bodyStack.TryGetValueAsString(out browseValue) || bodyStack.IsNull) {
                // Got it.
            } else if (bodyStack.TryGetValueAsDreamObject<DreamObjectIcon>(out var icon)) {
                // BYOND sends an /icon as its file
                browseResource = icon.Icon.GenerateDMI();
            } else {
                throw new DMException($"Invalid browse() body: expected resource or string, got {bodyStack}");
            }

            foreach (DreamConnection client in clients) {
                if (browseResource != null)
                    client.Browse(browseResource, options);
                else
                    client.Browse(browseValue, options);
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus BrowseResource(DMProcState state) {
            using var filename = state.Pop();
            using var value = state.Pop();
            using var receiverStack = state.Pop();

            // BYOND: a value that is not a file (null, a number, a datum) is "bad resource file"
            if (!value.TryGetValueAsDreamResource(out var file)) {
                if (value.IsNull || value.TryGetValueAsString(out _) || !state.Proc.DreamResourceManager.TryLoadIcon(value, out var icon))
                    throw new DMException("bad resource file");

                file = icon;
            }

            if (!receiverStack.TryGetValueAsDreamObject<DreamObject>(out var receiver))
                return ProcStatus.Continue;

            var name = filename.TryGetValueAsString(out var resourceFileName) ? resourceFileName : Path.GetFileName(file.ResourcePath) ?? string.Empty;
            switch (receiver) {
                case DreamObjectMob receiverMob:
                    receiverMob.Connection?.BrowseResource(file, name);
                    break;
                case DreamObjectClient receiverClient:
                    receiverClient.Connection?.BrowseResource(file, name);
                    break;
                case DreamObjectWorld:
                    foreach (var connection in state.DreamManager.Connections)
                        connection.BrowseResource(file, name);
                    break;
                // Other receivers (a datum) are ignored, as in BYOND
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus LoadResource(DMProcState state) {
            using var filesStack = state.Pop();
            using var receiverStack = state.Pop();
            if (!filesStack.TryGetValueAsDreamList(out var files) ||
                !receiverStack.TryGetValueAsDreamObject<DreamObject>(out var receiver))
                return ProcStatus.Continue;

            // Numbers are keep times. Our client never unloads files, so they're ignored.
            var resources = state.Proc.DreamResourceManager;
            var loaded = new List<DreamResource>();
            foreach (var value in files.EnumerateValues()) {
                if (value.TryGetValueAsDreamResource(out var resource)) {
                    loaded.Add(resource);
                } else if (value.TryGetValueAsString(out var path)) {
                    if (path != string.Empty && resources.DoesFileExist(path) && !path.EndsWith('/'))
                        loaded.Add(resources.LoadResource(path));
                } else if (value.TryGetValueAsDreamObject<DreamObjectIcon>(out _) && resources.TryLoadIcon(value, out var icon)) {
                    loaded.Add(icon);
                }
            }

            if (receiver is DreamObjectWorld) {
                foreach (var connection in state.DreamManager.Connections)
                    connection.LoadResources(loaded);
            } else if (receiver is DreamList list) {
                foreach (var entry in list.EnumerateValues()) {
                    if (entry.TryGetValueAsDreamObject(out var entryObj))
                        SendTo(entryObj);
                }
            } else {
                SendTo(receiver);
            }

            return ProcStatus.Continue;

            void SendTo(DreamObject? player) {
                if (player is DreamObjectMob mob)
                    mob.Connection?.LoadResources(loaded);
                else if (player is DreamObjectClient client)
                    client.Connection.LoadResources(loaded);
            }
        }

        public static ProcStatus DeleteObject(DMProcState state) {
            using var value = state.Pop();
            if (value.IsNull)
                return ProcStatus.Continue;

            if (!value.TryGetValueAsDreamObject<DreamObject>(out var dreamObject))
                throw new DMException("bad del");

            if (dreamObject is DreamList list && list.GetType() != typeof(DreamList)) {
                if (list is DreamFilterList)
                    return ProcStatus.Continue;

                throw new DMException("bad del"); // Built-in lists like contents, overlays and vars
            }

            dreamObject.Delete();

            // We just deleted our src, end the proc
            return state.Instance is { Deleted: true } ? ProcStatus.Returned : ProcStatus.Continue;
        }

        public static ProcStatus OutputControl(DMProcState state) {
            using var controlStack = state.Pop();
            using var messageStack = state.Pop();
            using var receiverStack = state.Pop();
            controlStack.TryGetValueAsString(out var control);
            control ??= string.Empty;
            string message = messageStack.Stringify();
            if (!receiverStack.TryGetValueAsDreamObject<DreamObject>(out var receiver))
                return ProcStatus.Continue;

            // TODO: When errors are more strict (or a setting for it added), a null receiver should error

            if (receiver is DreamObjectMob receiverMob) {
                receiverMob.Connection?.OutputControl(message, control);
            } else if (receiver is DreamObjectClient receiverClient) {
                receiverClient.Connection.OutputControl(message, control);
            } else if (receiver is DreamObjectWorld) {
                // Output to every player
                foreach (var connection in state.DreamManager.Connections) {
                    connection.OutputControl(message, control);
                }
            } else if (receiver is DreamList list) {
                // Output to every mob in the left-hand list.
                foreach (var entry in list.EnumerateValues()) {
                    if (entry.TryGetValueAsDreamObject(out var entryObj)) {
                        if (entryObj is DreamObjectMob entryMob) {
                            entryMob.Connection?.OutputControl(message, control);
                        } else if (entryObj is DreamObjectClient entryClient) {
                            entryClient.Connection.OutputControl(message, control);
                        }
                    }
                }
            }

            // BYOND 516: other receivers (a datum, an obj) get nothing, no error

            return ProcStatus.Continue;
        }

        public static ProcStatus Prompt(DMProcState state) {
            DreamValueType types = (DreamValueType)state.ReadInt();
            using var list = state.Pop();
            DreamValue message, title, defaultValue;

            using var arg1 = state.Pop();
            using var arg2 = state.Pop();
            using var arg3 = state.Pop();
            using var arg4 = state.Pop();
            arg1.TryGetValueAsDreamObject(out var recipient);

            if (recipient is DreamObjectMob or DreamObjectClient) {
                message = arg2;
                title = arg3;
                defaultValue = arg4;
            } else {
                recipient = state.Usr;
                message = arg1;
                title = arg2;
                defaultValue = arg3;
                // arg4 isn't used, and should be null
            }

            DreamConnection? connection = null;
            if (recipient is DreamObjectMob recipientMob)
                connection = recipientMob.Connection;
            else if (recipient is DreamObjectClient recipientClient)
                connection = recipientClient.Connection;

            if (connection == null) {
                state.Push(DreamValue.Null);
                return ProcStatus.Continue;
            }

            Task<DreamValue> promptTask;
            if (list.TryGetValueAsDreamList(out var valueList)) {
                promptTask = connection.PromptList(types, valueList, title.Stringify(), message.Stringify(), defaultValue);
            } else {
                promptTask = connection.Prompt(types, title.Stringify(), message.Stringify(), defaultValue.Stringify());
            }

            // Could use a better solution. Either no anonymous async native proc at all, or just a better way to call them.
            var waiter = AsyncNativeProc.CreateAnonymousState(state.Thread, async _ => await promptTask);
            state.Thread.PushProcState(waiter);
            return ProcStatus.Called;
        }

        public static ProcStatus Link(DMProcState state) {
            using var url = state.Pop();
            using var receiverStack = state.Pop();
            if (!receiverStack.TryGetValueAsDreamObject<DreamObject>(out var receiver))
                return ProcStatus.Continue;

            DreamConnection? connection = receiver switch {
                DreamObjectMob receiverMob => receiverMob.Connection,
                DreamObjectClient receiverClient => receiverClient.Connection,
                _ => null // BYOND 516: other receivers get nothing, no error
            };

            if (!url.TryGetValueAsString(out var urlStr)) {
                throw new DMException($"Invalid link() url: {url}");
            } else if (string.IsNullOrWhiteSpace(urlStr)) {
                return ProcStatus.Continue;
            }

            connection?.SendLink(urlStr);
            return ProcStatus.Continue;
        }

        public static ProcStatus Ftp(DMProcState state) {
            using var name = state.Pop();
            using var file = state.Pop();
            using var receiverStack = state.Pop();
            if (!receiverStack.TryGetValueAsDreamObject<DreamObject>(out var receiver))
                return ProcStatus.Continue;

            DreamConnection? connection;
            if (receiver is DreamObjectMob receiverMob) {
                connection = receiverMob.Connection;
            } else if (receiver is DreamObjectClient receiverClient) {
                connection = receiverClient.Connection;
            } else {
                return ProcStatus.Continue; // BYOND 516: other receivers get nothing, no error
            }

            if (!file.TryGetValueAsDreamResource(out var resource)) {
                if (file.TryGetValueAsString(out var resourcePath)) {
                    if (!state.Proc.DreamResourceManager.DoesFileExist(resourcePath))
                        return ProcStatus.Continue; // Do nothing

                    resource = state.Proc.DreamResourceManager.LoadResource(resourcePath);
                } else if (file.TryGetValueAsDreamObject<DreamObjectIcon>(out var icon)) {
                    resource = icon.Icon.GenerateDMI();
                } else {
                    throw new DMException($"{file} is not a valid file");
                }
            }

            if (!name.TryGetValueAsString(out var suggestedName))
                suggestedName = Path.GetFileName(resource.ResourcePath) ?? string.Empty;

            connection?.SendFile(resource, suggestedName);
            return ProcStatus.Continue;
        }

        ///<summary>Right now this is used exclusively by addtext() calls, to concatenate its arguments together,
        ///but later it might make sense to have this be a simplification path for detected repetitive additions of strings,
        ///so as to slightly reduce the amount of re-allocation taking place.
        ///</summary>.
        public static ProcStatus MassConcatenation(DMProcState state) {
            int count = state.ReadInt();

            // One or zero arguments -- shouldn't really ever happen. addtext() compiletimes with <2 args and stringification should probably be a different opcode
            if (count < 2) {
                // TODO: tweak this warning if this ever gets used for other sorts of string concat
                Logger.GetSawmill("opendream.opcodes").Warning($"addtext() called with {count} arguments at runtime.");
                state.Push(DreamValue.Null);
                return ProcStatus.Continue;
            }

            var popped = state.PopCount(count);
            string result = DreamOps.Concatenate(popped);

            foreach (DreamValue add in popped)
                add.Dispose();
            state.ReleasePoppedStackValues(count);

            state.Push(new DreamValue(result));
            return ProcStatus.Continue;
        }

        public static ProcStatus DereferenceIndex(DMProcState state) {
            using var index = state.Pop();
            using var obj = state.Pop();
            using var indexResult = DreamOps.GetIndex(obj, index, state);

            state.Push(indexResult);
            return ProcStatus.Continue;
        }

        public static ProcStatus IndexRefWithString(DMProcState state) {
            var reference = state.ReadReference();
            using var refValue = state.GetReferenceValue(reference);

            var index = new DreamValue(state.ReadString());
            using var indexResult = DreamOps.GetIndex(refValue, index, state);

            state.Push(indexResult);
            return ProcStatus.Continue;
        }

        public static ProcStatus DereferenceCall(DMProcState state) {
            string name = state.ReadString();
            var argumentInfo = state.ReadProcArguments();
            using var arguments = new DMProcState.DMStackArguments(state, argumentInfo);
            using var obj = state.Pop();

            if (!obj.TryGetValueAsDreamObject(out var instance) || instance == null)
                throw new DMException($"Cannot dereference proc \"{name}\" from {obj}");
            if (!instance.TryGetProc(name, out var proc))
                throw new DMException($"Type {instance.ObjectDefinition.Type} has no proc called \"{name}\"");

            return state.Call(proc, instance, arguments.ToProcArguments(proc));
        }

        #endregion Others

        #region Helpers

        /// <summary>
        /// gradient() as in BYOND. A number before a color is its position, and a number with no color is a transparent stop.
        /// Colors without a position are spaced evenly between their neighbors, from 0 to 1.
        /// </summary>
        private static DreamValue CalculateGradient(List<DreamValue> items, DreamValue spaceValue, DreamValue indexValue) {
            // gradient(list, index): the items and the space come from the list, and an index that is not a number or list is 0
            bool listForm = items.Count > 0 && items[0].TryGetValueAsDreamList(out _);
            if (listForm && items.Count > 1)
                throw new DMException(items[0].MustGetValueAsDreamList().GetLength() == 0 ? "bad gradient" : "missing index");
            if (listForm) {
                var list = items[0].MustGetValueAsDreamList();
                items = new List<DreamValue>();
                foreach (var value in list.EnumerateValues()) {
                    if (value.TryGetValueAsString(out var key) && key == "space" && list.ContainsKey(value)) {
                        spaceValue = list.GetValue(value);
                        continue;
                    }

                    items.Add(value);
                }
            }

            float index;
            if (indexValue.TryGetValueAsFloat(out var indexFloat))
                index = indexFloat;
            else if (listForm)
                index = 0;
            else
                throw new DMException("missing index");

            var transparent = new Color(0, 0, 0, 0);
            var positions = new List<float?>();
            var colors = new List<Color>();
            bool loop = false;
            float? pending = null;
            foreach (var item in items) {
                if (item.TryGetValueAsFloat(out var position)) {
                    if (pending != null) {
                        positions.Add(pending);
                        colors.Add(transparent);
                    }

                    pending = position;
                    continue;
                }

                item.TryGetValueAsString(out var text);
                if (text == "loop") {
                    loop = true;
                    continue;
                }

                if (pending == null && text == null)
                    continue;

                positions.Add(pending);
                colors.Add(text != null && DreamProcNativeRoot.TryParseRgb2NumColor(text, out var color, out _) ? color : transparent);
                pending = null;
            }

            if (pending != null) {
                positions.Add(pending);
                colors.Add(transparent);
            }

            if (positions.Count == 0)
                throw new DMException("bad gradient");

            positions[0] ??= 0;
            positions[^1] ??= Math.Max(1, positions.Max() ?? 1);
            for (int i = 1; i < positions.Count; i++) {
                if (positions[i] != null)
                    continue;

                int known = i + 1;
                while (positions[known] == null)
                    known++;

                float start = positions[i - 1]!.Value, end = positions[known]!.Value;
                for (int j = i; j < known; j++)
                    positions[j] = start + (end - start) * (j - i + 1) / (known - i + 1);
            }

            // Stops go in order of position. The sort is stable, and NaN goes last.
            var order = Enumerable.Range(0, positions.Count)
                .OrderBy(i => float.IsNaN(positions[i]!.Value) ? float.PositiveInfinity : positions[i]!.Value).ToArray();
            positions = order.Select(i => positions[i]).ToList();
            colors = order.Select(i => colors[i]).ToList();

            // A loop repeats from 0, or the first position if it is negative, to the last position, at least every 1
            if (loop) {
                float low = Math.Min(positions[0]!.Value, 0);
                index = low + (index - low) % Math.Max(positions[^1]!.Value - low, 1);
            }

            if (float.IsNaN(index))
                return new DreamValue("#00000000");

            int stop = 0;
            if (index >= positions[0]) {
                while (stop + 1 < positions.Count && index >= positions[stop + 1])
                    stop++;
            }

            float left = positions[stop]!.Value;
            if (stop + 1 == positions.Count || !(index > left) || !(positions[stop + 1] > left))
                return new DreamValue(GradientHex(colors[stop].RByte, colors[stop].GByte, colors[stop].BByte, colors[stop].AByte));

            float t = (index - left) / (positions[stop + 1]!.Value - left);
            Color a = colors[stop], b = colors[stop + 1];
            byte alpha = Lerp(a.AByte, b.AByte, t);
            spaceValue.TryGetValueAsFloat(out var spaceFloat);
            var space = SharedOperations.ToColorSpace(spaceFloat);
            if (space == SharedOperations.ColorSpace.RGB)
                return new DreamValue(GradientHex(Lerp(a.RByte, b.RByte, t), Lerp(a.GByte, b.GByte, t), Lerp(a.BByte, b.BByte, t), alpha));

            var (h1, s1, v1) = ToColorSpace(space, a);
            var (h2, s2, v2) = ToColorSpace(space, b);
            // A colour with no hue (grey) takes the hue of the other. In HSV, black also takes its saturation
            // (BYOND 516, parity global gradient: black to #ff8000 at 0.5 is #804000).
            if (s1 == 0) h1 = h2;
            if (s2 == 0) h2 = h1;
            if (space == SharedOperations.ColorSpace.HSV) {
                if (v1 == 0) s1 = s2;
                if (v2 == 0) s2 = s1;
            }

            // The hue takes the short way around. At 180 degrees it goes down.
            double delta = h2 - h1;
            if (delta >= 180)
                delta -= 360;
            else if (delta < -180)
                delta += 360;

            double hue = ((h1 + delta * t) % 360 + 360) % 360;
            var (r, g, bl) = SharedOperations.ToRgb(space, hue, s1 + (s2 - s1) * t, v1 + (v2 - v1) * t);
            return new DreamValue(GradientHex(r, g, bl, alpha));

            // BYOND adds the float difference and truncates
            static byte Lerp(byte from, byte to, float t) {
                float difference = (to - from) * t;
                return (byte)Math.Clamp((int)(from + difference), 0, 255);
            }

            static string GradientHex(byte r, byte g, byte b, byte a) =>
                a == 255 ? $"#{r:x2}{g:x2}{b:x2}" : $"#{r:x2}{g:x2}{b:x2}{a:x2}";

            static (double, double, double) ToColorSpace(SharedOperations.ColorSpace space, Color color) {
                if (space == SharedOperations.ColorSpace.HCY)
                    return SharedOperations.RgbToHcy(color.R, color.G, color.B);

                var vector = space == SharedOperations.ColorSpace.HSV ? Color.ToHsv(color) : Color.ToHsl(color);
                return (vector.X * 360, vector.Y * 100, vector.Z * 100);
            }
        }

        #endregion Helpers

        #region Peephole Optimizations

        public static ProcStatus NullRef(DMProcState state) {
            state.AssignReference(state.ReadReference(), DreamValue.Null);
            return ProcStatus.Continue;
        }

        public static ProcStatus AssignNoPush(DMProcState state) {
            DreamReference reference = state.ReadReference();
            if (state.TryPopIntoLocal(reference))
                return ProcStatus.Continue;

            using var value = state.Pop();

            state.AssignReference(reference, value);
            return ProcStatus.Continue;
        }

        public static ProcStatus PushReferenceAndDereferenceField(DMProcState state) {
            var reference = state.ReadReference();
            var fieldId = state.ReadInt();
            using var owner = state.GetReferenceValue(reference);
            using var value = DreamOps.GetField(owner, fieldId, state.ResolveString(fieldId), state.Proc.AtomManager);

            state.Push(value);
            return ProcStatus.Continue;
        }

        public static ProcStatus PushNStrings(DMProcState state) {
            int count = state.ReadInt();

            for (int i = 0; i < count; i++) {
                string str = state.ReadString();

                state.Push(new DreamValue(str));
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus PushNFloats(DMProcState state) {
            int count = state.ReadInt();

            for (int i = 0; i < count; i++) {
                float flt = state.ReadFloat();

                state.Push(new DreamValue(flt));
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus PushNRefs(DMProcState state) {
            int count = state.ReadInt();

            for (int i = 0; i < count; i++) {
                state.PushReferenceValue(state.ReadReference());
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus PushNResources(DMProcState state) {
            int count = state.ReadInt();

            for (int i = 0; i < count; i++) {
                string resourcePath = state.ReadString();
                state.Push(new DreamValue(state.Proc.DreamResourceManager.LoadResource(resourcePath)));
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus PushStringFloat(DMProcState state) {
            string str = state.ReadString();
            float flt = state.ReadFloat();

            state.Push(new DreamValue(str));
            state.Push(new DreamValue(flt));

            return ProcStatus.Continue;
        }

        public static ProcStatus JumpIfReferenceFalse(DMProcState state) {
            var reference = state.ReadReference();
            var jumpTo = state.ReadInt();
            using var value = state.GetReferenceValue(reference);

            if (!value.IsTruthy()) {
                state.Jump(jumpTo);
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus SwitchOnFloat(DMProcState state) {
            float testValue = state.ReadFloat();
            int casePosition = state.ReadInt();
            using var test = state.Pop();
            if (test.TryGetValueAsFloat(out var value)) {
                if (testValue.Equals(value)) {
                    state.Jump(casePosition);
                } else {
                    state.Push(test);
                }
            } else {
                state.Push(test);
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus SwitchOnString(DMProcState state) {
            string testValue = state.ReadString();
            int casePosition = state.ReadInt();
            using var test = state.Pop();
            if (test.TryGetValueAsString(out var value)) {
                if (testValue.Equals(value)) {
                    state.Jump(casePosition);
                } else {
                    state.Push(test);
                }
            } else {
                state.Push(test);
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus PushNOfStringFloat(DMProcState state) {
            int count = state.ReadInt();

            for (int i = 0; i < count; i++) {
                string str = state.ReadString();
                float flt = state.ReadFloat();

                state.Push(new DreamValue(str));
                state.Push(new DreamValue(flt));
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus PushFloatAssign(DMProcState state) {
            float flt = state.ReadFloat();
            DreamReference reference = state.ReadReference();
            state.AssignReference(reference, new DreamValue(flt));
            return ProcStatus.Continue;
        }

        public static ProcStatus NPushFloatAssign(DMProcState state) {
            int count = state.ReadInt();

            for (int i = 0; i < count; i++) {
                float flt = state.ReadFloat();
                DreamReference reference = state.ReadReference();
                state.AssignReference(reference, new DreamValue(flt));
            }

            return ProcStatus.Continue;
        }

        public static ProcStatus CreateListNFloats(DMProcState state) {
            int size = state.ReadInt();
            var list = state.Proc.ObjectTree.CreateList(size);

            for (int i = 0; i < size; i++) {
                float flt = state.ReadFloat();

                list.AddValue(new DreamValue(flt));
            }

            state.Push(new DreamValue(list));
            list.DecRef();
            return ProcStatus.Continue;
        }

        public static ProcStatus CreateListNStrings(DMProcState state) {
            int size = state.ReadInt();
            var list = state.Proc.ObjectTree.CreateList(size);

            for (int i = 0; i < size; i++) {
                string str = state.ReadString();

                list.AddValue(new DreamValue(str));
            }

            state.Push(new DreamValue(list));
            list.DecRef();
            return ProcStatus.Continue;
        }

        public static ProcStatus CreateListNRefs(DMProcState state) {
            int size = state.ReadInt();
            var list = state.Proc.ObjectTree.CreateList(size);

            for (int i = 0; i < size; i++) {
                var reference = state.ReadReference();
                using var value = state.GetReferenceValue(reference);

                list.AddValue(value);
            }

            state.Push(new DreamValue(list));
            list.DecRef();
            return ProcStatus.Continue;
        }

        public static ProcStatus CreateListNResources(DMProcState state) {
            int size = state.ReadInt();
            var list = state.Proc.ObjectTree.CreateList(size);

            for (int i = 0; i < size; i++) {
                string resourcePath = state.ReadString();
                list.AddValue(new DreamValue(state.Proc.DreamResourceManager.LoadResource(resourcePath)));
            }

            state.Push(new DreamValue(list));
            list.DecRef();
            return ProcStatus.Continue;
        }

        public static ProcStatus IsTypeDirect(DMProcState state) {
            using var value = state.Pop();
            int typeId = state.ReadInt();
            var typeValue = state.Proc.ObjectTree.Types[typeId];

            state.Push(new DreamValue(DreamOps.IsTypeDirect(value, typeValue) ? 1 : 0));
            return ProcStatus.Continue;
        }

        public static ProcStatus ReturnFloat(DMProcState state) {
            state.SetReturn(new DreamValue(state.ReadFloat()));
            return ProcStatus.Returned;
        }

        #endregion
    }
}
