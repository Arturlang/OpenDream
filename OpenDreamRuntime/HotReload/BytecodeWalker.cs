using DMCompiler.Bytecode;

namespace OpenDreamRuntime.HotReload;

/// <summary>What an id operand in bytecode points into</summary>
public enum IdKind : byte {
    String,
    Type,
    Proc,
    Global,
    /// <summary>The string of PushModifiedType: json of var overrides, with type and proc ids in it</summary>
    ModifiedTypeJson,
    /// <summary>A jump target: an offset in the same code</summary>
    Label
}

/// <summary>
/// Finds the operands of compiled DM code that hold ids of the compile's tables, and can write new ids over
/// them. Every operand keeps its width, so jump offsets stay right.
/// </summary>
public static class BytecodeWalker {
    /// <summary>
    /// Calls <paramref name="map"/> for each id operand; the result is written back when it differs.
    /// Returns false when the code does not decode to its exact end (another compiler's opcodes).
    /// </summary>
    public static bool Walk(byte[] code, Func<IdKind, int, int> map) {
        int pc = 0;
        try {
            while (pc < code.Length)
                pc = Step(code, pc, map);
        } catch (IndexOutOfRangeException) {
            return false;
        } catch (ArgumentOutOfRangeException) {
            return false;
        } catch (InvalidOperationException) {
            return false;
        }

        return pc == code.Length;
    }

    /// <summary>The instructions of the code: where each starts and ends, and its opcode</summary>
    public static List<(int Start, int End, DreamProcOpcode Opcode)>? Instructions(byte[] code) {
        var list = new List<(int, int, DreamProcOpcode)>();
        int pc = 0;
        try {
            while (pc < code.Length) {
                int next = Step(code, pc, (_, id) => id);
                list.Add((pc, next, (DreamProcOpcode)code[pc]));
                pc = next;
            }
        } catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidOperationException) {
            return null;
        }

        return pc == code.Length ? list : null;
    }

    /// <summary>One instruction at <paramref name="pc"/>; returns where the next one starts</summary>
    public static int Step(byte[] code, int pc, Func<IdKind, int, int> map) {
        var opcode = (DreamProcOpcode)code[pc++];
        var metadata = OpcodeMetadataCache.GetMetadata(opcode);
        if (metadata.VariableArgs)
            return WalkVariable(code, pc, opcode, map);

        var args = metadata.RequiredArgs;
        if (args == null)
            return pc;

        foreach (var arg in args) {
            switch (arg) {
                case OpcodeArgType.ArgType:
                    pc += 1;
                    break;
                case OpcodeArgType.Reference:
                    pc = WalkReference(code, pc, map);
                    break;
                case OpcodeArgType.String:
                case OpcodeArgType.Resource:
                    Id(code, pc, opcode == DreamProcOpcode.PushModifiedType ? IdKind.ModifiedTypeJson : IdKind.String, map);
                    pc += 4;
                    break;
                case OpcodeArgType.TypeId:
                    // Prompt's operand is a set of value types, not a type
                    if (opcode != DreamProcOpcode.Prompt)
                        Id(code, pc, IdKind.Type, map);
                    pc += 4;
                    break;
                case OpcodeArgType.FilterId:
                    Id(code, pc, IdKind.Type, map);
                    pc += 4;
                    break;
                case OpcodeArgType.ProcId:
                    Id(code, pc, IdKind.Proc, map);
                    pc += 4;
                    break;
                case OpcodeArgType.Label:
                    Id(code, pc, IdKind.Label, map);
                    pc += 4;
                    break;
                default:
                    pc += 4;
                    break;
            }
        }

        return pc;
    }

    private static int WalkVariable(byte[] code, int pc, DreamProcOpcode opcode, Func<IdKind, int, int> map) {
        int count = BitConverter.ToInt32(code, pc);
        pc += 4;
        for (int i = 0; i < count; i++) {
            switch (opcode) {
                case DreamProcOpcode.PushNRefs:
                case DreamProcOpcode.CreateListNRefs:
                    pc = WalkReference(code, pc, map);
                    break;
                case DreamProcOpcode.PushNFloats:
                case DreamProcOpcode.CreateListNFloats:
                    pc += 4;
                    break;
                case DreamProcOpcode.PushNResources:
                case DreamProcOpcode.CreateListNResources:
                case DreamProcOpcode.PushNStrings:
                case DreamProcOpcode.CreateListNStrings:
                    Id(code, pc, IdKind.String, map);
                    pc += 4;
                    break;
                case DreamProcOpcode.PushNOfStringFloats:
                    Id(code, pc, IdKind.String, map);
                    pc += 8;
                    break;
                case DreamProcOpcode.NPushFloatAssign:
                    pc = WalkReference(code, pc + 4, map);
                    break;
                default:
                    throw new InvalidOperationException($"Unknown variable-length opcode {opcode}");
            }
        }

        return pc;
    }

    private static int WalkReference(byte[] code, int pc, Func<IdKind, int, int> map) {
        var type = (DMReference.Type)code[pc++];
        switch (type) {
            case DMReference.Type.Argument:
            case DMReference.Type.Local:
                return pc + 1;
            case DMReference.Type.Global:
                Id(code, pc, IdKind.Global, map);
                return pc + 4;
            case DMReference.Type.GlobalProc:
                Id(code, pc, IdKind.Proc, map);
                return pc + 4;
            case DMReference.Type.Field:
            case DMReference.Type.SrcField:
            case DMReference.Type.SrcProc:
                Id(code, pc, IdKind.String, map);
                return pc + 4;
            case DMReference.Type.Src:
            case DMReference.Type.Self:
            case DMReference.Type.Usr:
            case DMReference.Type.Args:
            case DMReference.Type.World:
            case DMReference.Type.SuperProc:
            case DMReference.Type.ListIndex:
            case DMReference.Type.Callee:
            case DMReference.Type.Caller:
            case DMReference.Type.NoRef:
                return pc;
            default:
                throw new InvalidOperationException($"Invalid reference type {type}");
        }
    }

    private static void Id(byte[] code, int pc, IdKind kind, Func<IdKind, int, int> map) {
        int id = BitConverter.ToInt32(code, pc);
        int mapped = map(kind, id);
        if (mapped != id)
            BitConverter.TryWriteBytes(code.AsSpan(pc, 4), mapped);
    }
}
