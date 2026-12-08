using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// Reads BYOND's binary savefile format into a <see cref="SaveNode"/> tree, and writes it (<see cref="Write"/>).
/// OpenDream writes this format only with the cvar opendream.savefile_byond_format; else the first save after a
/// read writes OpenDream's own form (keep a backup with <see cref="Backup"/>).
/// </summary>
/// <remarks>
/// Format notes from 20kdc/byond-data-docs (CC0: formats/RAD.md, formats/SAV.md, algorithms/XORJUMP9.md) and from
/// tests against BYOND 516 (agent byondsav, 2026-12-08). Little-endian.
/// File: a sequence of blocks: u32 length, u8 used (1, or 0 for a free block), then length bytes.
/// The first block is the header (u32 version, u32 lowest version that reads it, 8 bytes more).
/// Each other used block is a directory: u32 index, i32 parent index (-1 for the root), u8 name length, name,
/// u32 data length, data (the directory's values, one after the other), unused bytes to the end of the block.
/// Name bytes are XORed with a key that starts at 0x53, data bytes with one that starts at 0x3A; the key adds 9
/// after each byte. Children are in the order of their index.
/// A value is a type byte, then: 00 null; 01 text (u16 length, UTF-8); 02 file (u32 length, u32 crc, u8 kind,
/// u16 name length, name, data); 03 type path (as text); 04 float32; 0B object (as text: the path of its directory);
/// 0C a list that comes before in the same directory data (text, u32 byte offset of that list); 0D list; 0F matrix
/// (6 float32s); 11 vector (u8 count, float32s). Other types (09 appearance, 0E mutable_appearance) are not read:
/// the directory's value is null, as BYOND does for a type it does not know.
/// A list is runs of u32 count, u8 "more runs follow". Runs change between "no values" and "with values", the
/// first is "no values". Run one holds count keys. Each later run starts with the value slot of the last key of
/// the run before (a value in a "with values" run), then count - 1 keys; in a "with values" run each key has its
/// value, except the last key when more runs follow.
/// </remarks>
public static class SavefileByondBinary {
    private const byte NameKey = 0x53, DataKey = 0x3A;
    private const int MaxDepth = 256;

    public sealed class Result {
        /// <summary>The file is damaged: a block runs past the end or its data past its block. What was read is kept.</summary>
        public string? Error;

        /// <summary>Values that could not be read and are now null</summary>
        public readonly List<string> Unsupported = new();
    }

    public static bool IsByond(ReadOnlySpan<byte> data) {
        if (data.Length < 13)
            return false;
        uint headerLength = BinaryPrimitives.ReadUInt32LittleEndian(data);
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data[5..]);
        return headerLength is >= 8 and <= 1024 && data[4] == 1 && 5 + headerLength <= data.Length && version is > 0 and < 100000;
    }

    public static Result Read(ReadOnlySpan<byte> data, SaveNode root) {
        var result = new Result();
        var entries = new SortedDictionary<uint, (int Parent, string Name, List<SaveValue> Values)>();
        int pos = 0;
        bool header = true;
        while (pos + 5 <= data.Length) {
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
            bool used = data[pos + 4] == 1;
            if (length > data.Length - pos - 5) {
                result.Error = $"block at byte {pos} runs past the end of the file";
                break;
            }

            var block = data.Slice(pos + 5, (int)length);
            pos += 5 + (int)length;
            if (header) {
                header = false;
                continue;
            }

            if (!used)
                continue;
            if (block.Length < 13) {
                result.Error = $"block at byte {pos - block.Length - 5} is too short";
                continue;
            }

            uint index = BinaryPrimitives.ReadUInt32LittleEndian(block);
            int parent = BinaryPrimitives.ReadInt32LittleEndian(block[4..]);
            int nameLength = block[8];
            if (9 + nameLength + 4 > block.Length) {
                result.Error = $"directory {index} has a name past its block";
                continue;
            }

            string name = DecodeText(Unxor(block.Slice(9, nameLength), NameKey));
            uint dataLength = BinaryPrimitives.ReadUInt32LittleEndian(block[(9 + nameLength)..]);
            if (dataLength > block.Length - 13 - nameLength) {
                result.Error = $"directory {index} \"{name}\" has data past its block";
                continue;
            }

            var values = ReadValues(Unxor(block.Slice(13 + nameLength, (int)dataLength), DataKey), name, result);
            entries.TryAdd(index, (parent, name, values));
        }

        // The tree: children of each index, in index order
        var children = new Dictionary<long, List<uint>>();
        uint? rootIndex = null;
        foreach (var (index, entry) in entries) {
            if (entry.Parent == -1 && rootIndex == null)
                rootIndex = index;
            else if (entry.Parent != -1)
                (children.TryGetValue(entry.Parent, out var list) ? list : children[entry.Parent] = new()).Add(index);
        }

        if (rootIndex is { } r) {
            root.Values.AddRange(entries[r].Values);
            var visited = new HashSet<uint> { r };
            var stack = new Stack<(uint Index, SaveNode Node)>();
            stack.Push((r, root));
            while (stack.Count > 0) {
                var (index, node) = stack.Pop();
                if (!children.TryGetValue(index, out var kids))
                    continue;
                foreach (uint kid in kids) {
                    var entry = entries[kid];
                    if (entry.Name.Length == 0 || !visited.Add(kid))
                        continue;
                    var child = node.GetOrAddChild(entry.Name);
                    child.Values.AddRange(entry.Values);
                    stack.Push((kid, child));
                }
            }
        }

        return result;
    }

    /// <summary>Keeps a copy of a BYOND savefile (name.byond.bak) before OpenDream first writes over it.</summary>
    public static void Backup(string path) {
        string backup = path + ".byond.bak";
        if (File.Exists(path) && !File.Exists(backup))
            File.Copy(path, backup);
    }

    /// <summary>
    /// As BYOND does with a damaged savefile: a copy as name_bad_NNN.sav, and what could be read as name_bad_NNN.txt.
    /// Returns the copy's path.
    /// </summary>
    public static string? KeepDamaged(string path, SaveNode readPart) {
        if (!File.Exists(path))
            return null;
        string stem = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path));
        string ext = Path.GetExtension(path);
        for (int i = 0; i < 1000; i++) {
            string bad = $"{stem}_bad_{i:000}";
            if (File.Exists(bad + ext))
                continue;
            File.Copy(path, bad + ext);
            File.WriteAllText(bad + ".txt", SavefileText.Write(readPart, byondForm: true));
            return bad + ext;
        }

        return null;
    }

    #region Writing

    /// <summary>The version BYOND 516 writes in the header, and the lowest version that reads the file</summary>
    private const uint Version = 516, LowestVersion = 295;

    /// <summary>BYOND splits a longer directory name into a directory and a child</summary>
    private const int MaxNameBytes = 255;

    /// <summary>BYOND cuts text at this many bytes</summary>
    private const int MaxTextBytes = ushort.MaxValue;

    /// <summary>
    /// The tree in BYOND's format, as BYOND 516 writes a new file: the header, then one block per directory in
    /// tree order (the root first, index 0), with no free space.
    /// </summary>
    public static byte[] Write(SaveNode root) {
        var output = new MemoryStream();
        var header = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Version);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), LowestVersion);
        WriteBlock(output, header);

        uint nextIndex = 0;
        var stack = new Stack<(SaveNode Node, byte[] Name, int Parent)>();
        stack.Push((root, Array.Empty<byte>(), -1));
        while (stack.Count > 0) {
            var (node, name, parent) = stack.Pop();
            uint index = nextIndex++;
            // A long name: this part, and a child with the rest that holds the values and children
            if (name.Length > MaxNameBytes) {
                WriteDirectory(output, index, parent, name.AsSpan(0, MaxNameBytes), Array.Empty<byte>());
                stack.Push((node, name[MaxNameBytes..], (int)index));
                continue;
            }

            WriteDirectory(output, index, parent, name, EncodeValues(node.Values, null));
            for (int i = node.ChildNames.Count - 1; i >= 0; i--) {
                string childName = node.ChildNames[i];
                if (childName.Length == 0 || !node.TryGetChild(childName, out var child))
                    continue;
                stack.Push((child, Encoding.UTF8.GetBytes(childName), (int)index));
            }
        }

        return output.ToArray();
    }

    private static void WriteBlock(MemoryStream output, ReadOnlySpan<byte> block) {
        Span<byte> head = stackalloc byte[5];
        BinaryPrimitives.WriteUInt32LittleEndian(head, (uint)block.Length);
        head[4] = 1;
        output.Write(head);
        output.Write(block);
    }

    private static void WriteDirectory(MemoryStream output, uint index, int parent, ReadOnlySpan<byte> name, byte[] data) {
        var block = new byte[13 + name.Length + data.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(block, index);
        BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(4), parent);
        block[8] = (byte)name.Length;
        Xor(name, block.AsSpan(9), NameKey);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(9 + name.Length), (uint)data.Length);
        Xor(data, block.AsSpan(13 + name.Length), DataKey);
        WriteBlock(output, block);
    }

    private static void Xor(ReadOnlySpan<byte> data, Span<byte> destination, byte key) {
        for (int i = 0; i < data.Length; i++) {
            destination[i] = (byte)(data[i] ^ key);
            key += 9;
        }
    }

    /// <summary>
    /// A directory's values as BYOND stores them (not XORed). listStarts, if given, gets for each value the byte
    /// offsets of its lists in the order they start (BYOND's N in object("",N)).
    /// </summary>
    public static byte[] EncodeValues(IReadOnlyList<SaveValue> values, List<List<int>>? listStarts) {
        var writer = new ValueWriter();
        foreach (var value in values) {
            writer.ListStarts.Clear();
            writer.Write(value);
            listStarts?.Add(new List<int>(writer.ListStarts));
        }

        return writer.ToArray();
    }

    /// <summary>
    /// object("",N) of a BYOND text export: N is a byte offset in the binary data of the directory's values.
    /// Changes each such reference (read as <see cref="SaveListRef"/> with the offset) to the list's number.
    /// A reference to no list start becomes null.
    /// </summary>
    public static void ResolveListOffsets(List<SaveValue> values) {
        var writer = new ValueWriter { ResolveOffsets = true };
        foreach (var value in values) {
            writer.ListStarts.Clear();
            writer.Write(value);
        }
    }

    /// <summary>BYOND's file kind byte for a file name (BYOND 516, by extension; a savefile object is 7)</summary>
    public static byte FileKind(string name, string? ext) {
        string e = (Path.HasExtension(name) ? Path.GetExtension(name) : ext ?? string.Empty).ToLowerInvariant();
        return e switch {
            ".mid" or ".midi" or ".xm" or ".mod" or ".s3m" or ".it" => 1,
            ".wav" or ".ogg" or ".mp3" or ".raw" or ".wma" => 2,
            ".dmi" => 3,
            ".bmp" => 5,
            ".png" => 6,
            ".zip" => 9,
            ".rsc" => 10,
            ".jpg" or ".jpeg" => 11,
            ".gif" => 13,
            ".ttf" => 14,
            _ => 0
        };
    }

    /// <summary>
    /// The runs of a list (see the remarks on the class): the items in turns without and with values. Run r holds
    /// the items First to First + Length - 1; the first run has no values and can be empty. Count is the number
    /// BYOND writes: Length, plus one when more runs follow (the next run's first key is written in this run).
    /// </summary>
    public static List<(int Count, int First, int Length)> ListRuns(List<(SaveValue Key, SaveValue? Value)> items) {
        var runs = new List<(int Count, int First, int Length)>();
        int start = 0;
        bool withValues = false;
        for (int i = 0; i < items.Count; i++) {
            if (items[i].Value != null == withValues)
                continue;
            runs.Add((i - start + 1, start, i - start));
            start = i;
            withValues = !withValues;
        }

        runs.Add((items.Count - start, start, items.Count - start));
        return runs;
    }

    /// <summary>For each item, the count of the run that holds its key. BYOND's ExportText puts each key of a run of more than 10 on its own line.</summary>
    public static int[] KeyRunCounts(List<(SaveValue Key, SaveValue? Value)> items) {
        var result = new int[items.Count];
        var runs = ListRuns(items);
        for (int r = 0; r < runs.Count; r++) {
            var (count, first, length) = runs[r];
            for (int i = r == 0 ? first : first + 1; i < first + length; i++)
                result[i] = count;
            if (r < runs.Count - 1)
                result[first + length] = count;
        }

        return result;
    }

    private sealed class ValueWriter {
        private readonly MemoryStream _data = new();

        public readonly List<int> ListStarts = new();
        public bool ResolveOffsets;

        public byte[] ToArray() => _data.ToArray();

        private void U8(byte b) => _data.WriteByte(b);

        private void U16(ushort v) {
            Span<byte> b = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(b, v);
            _data.Write(b);
        }

        private void U32(uint v) {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(b, v);
            _data.Write(b);
        }

        private void F32(float v) {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteSingleLittleEndian(b, v);
            _data.Write(b);
        }

        private void Text(string text) {
            var bytes = Encoding.UTF8.GetBytes(text);
            int length = Math.Min(bytes.Length, MaxTextBytes);
            U16((ushort)length);
            _data.Write(bytes, 0, length);
        }

        public void Write(SaveValue value) {
            switch (value) {
                case SaveNull:
                    U8(0x00);
                    break;
                case SaveText text:
                    U8(0x01);
                    Text(text.Value);
                    break;
                case SaveType type:
                    U8(0x03);
                    Text(type.Path);
                    break;
                case SaveNumber number:
                    U8(0x04);
                    F32(number.Value);
                    break;
                case SaveObject obj:
                    U8(0x0B);
                    Text(obj.Path);
                    break;
                case SaveFile file:
                    U8(0x02);
                    U32((uint)file.Data.Length);
                    U32(SavefileText.Crc32(file.Data));
                    U8(file.Kind ?? FileKind(file.Name, file.Ext));
                    Text(file.Name);
                    _data.Write(file.Data);
                    break;
                case SaveListRef listRef:
                    U8(0x0C);
                    Text(string.Empty);
                    U32(listRef.Index >= 0 && listRef.Index < ListStarts.Count ? (uint)ListStarts[listRef.Index] : uint.MaxValue);
                    break;
                case SaveList list:
                    ListStarts.Add((int)_data.Position);
                    U8(0x0D);
                    WriteList(list.Items);
                    break;
                case SaveMatrix matrix:
                    U8(0x0F);
                    for (int i = 0; i < 6; i++)
                        F32(i < matrix.Values.Length ? matrix.Values[i] : 0);
                    break;
                case SaveVector vector:
                    U8(0x11);
                    U8((byte)vector.Values.Length);
                    foreach (var v in vector.Values)
                        F32(v);
                    break;
                default:
                    U8(0x00);
                    break;
            }
        }

        private void WriteList(List<(SaveValue Key, SaveValue? Value)> items) {
            var runs = ListRuns(items);
            for (int r = 0; r < runs.Count; r++) {
                var (count, first, length) = runs[r];
                bool more = r < runs.Count - 1;
                U32((uint)count);
                U8(more ? (byte)1 : (byte)0);
                for (int i = first; i < first + length; i++) {
                    // A later run's first key is in the run before; its value (if any) starts this run
                    if (r == 0 || i > first)
                        WriteItem(items, i, items[i].Key, true);
                    if (items[i].Value is { } value)
                        WriteItem(items, i, value, false);
                }

                if (more)
                    WriteItem(items, first + length, items[first + length].Key, true);
            }
        }

        private void WriteItem(List<(SaveValue Key, SaveValue? Value)> items, int index, SaveValue value, bool isKey) {
            if (ResolveOffsets && value is SaveListRef { Index: var offset }) {
                int found = ListStarts.IndexOf(offset);
                SaveValue resolved = found >= 0 ? new SaveListRef(found) : SaveNull.Instance;
                items[index] = isKey ? (resolved, items[index].Value) : (items[index].Key, resolved);
                value = resolved;
            }

            Write(value);
        }
    }

    #endregion

    private static byte[] Unxor(ReadOnlySpan<byte> data, byte key) {
        var result = new byte[data.Length];
        for (int i = 0; i < data.Length; i++) {
            result[i] = (byte)(data[i] ^ key);
            key += 9;
        }

        return result;
    }

    private static List<SaveValue> ReadValues(byte[] data, string name, Result result) {
        var values = new List<SaveValue>();
        var reader = new ValueReader(data);
        try {
            while (!reader.AtEnd)
                values.Add(reader.ReadTopValue());
        } catch (UnsupportedException e) {
            // BYOND reads a value it does not know as null
            result.Unsupported.Add($"\"{name}\": {e.Message}");
            values.Clear();
            values.Add(SaveNull.Instance);
        }

        return values;
    }

    /// <summary>UTF-8; text that is not UTF-8 (older BYOND versions) as Windows-1252</summary>
    private static string DecodeText(ReadOnlySpan<byte> bytes) {
        try {
            return StrictUtf8.GetString(bytes);
        } catch (DecoderFallbackException) {
            var builder = new StringBuilder(bytes.Length);
            foreach (byte b in bytes)
                builder.Append(b is >= 0x80 and <= 0x9F ? Cp1252High[b - 0x80] : (char)b);
            return builder.ToString();
        }
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private const string Cp1252High = "€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008DŽ\u008F" +
                                      "\u0090‘’“”•–—˜™š›œ\u009DžŸ";

    private sealed class UnsupportedException(string message) : Exception(message);

    private sealed class ValueReader(byte[] data) {
        private int _pos;

        /// <summary>The byte offsets of the lists of the value being read, in the order they start</summary>
        private readonly List<int> _listStarts = new();

        public bool AtEnd => _pos >= data.Length;

        public SaveValue ReadTopValue() {
            _listStarts.Clear();
            return ReadValue(0);
        }

        private byte U8() {
            if (_pos >= data.Length)
                throw new UnsupportedException("data ends inside a value");
            return data[_pos++];
        }

        private ReadOnlySpan<byte> Bytes(int count) {
            if (count < 0 || count > data.Length - _pos)
                throw new UnsupportedException("data ends inside a value");
            var span = data.AsSpan(_pos, count);
            _pos += count;
            return span;
        }

        private ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Bytes(2));
        private uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Bytes(4));
        private float F32() => BinaryPrimitives.ReadSingleLittleEndian(Bytes(4));
        private string Text() => DecodeText(Bytes(U16()));

        private SaveValue ReadValue(int depth) {
            if (depth > MaxDepth)
                throw new UnsupportedException("lists nested too deep");

            int start = _pos;
            byte type = U8();
            switch (type) {
                case 0x00: return SaveNull.Instance;
                case 0x01: return new SaveText(Text());
                case 0x03: return new SaveType(Text());
                case 0x04: return new SaveNumber(F32());
                case 0x0B: return new SaveObject(Text());
                case 0x02: {
                    int length = (int)Math.Min(U32(), int.MaxValue);
                    U32(); // CRC
                    byte kind = U8();
                    string name = Text();
                    byte[] fileData = Bytes(length).ToArray();
                    // The kind gives the extension of a file with no name (an icon object's data)
                    string? ext = kind switch { 3 => ".dmi", 7 => ".sav", _ => null };
                    return new SaveFile(name, ext, fileData) { Kind = kind };
                }
                case 0x0C: {
                    string path = Text();
                    uint offset = U32();
                    int index = offset <= int.MaxValue ? _listStarts.IndexOf((int)offset) : -1;
                    if (path.Length != 0 || index < 0)
                        throw new UnsupportedException($"list reference \"{path}\",{offset}");
                    return new SaveListRef(index);
                }
                case 0x0D:
                    _listStarts.Add(start);
                    return ReadList(depth);
                case 0x0F: {
                    var numbers = new float[6];
                    for (int i = 0; i < 6; i++)
                        numbers[i] = F32();
                    return new SaveMatrix(numbers);
                }
                case 0x11: {
                    int count = U8();
                    var numbers = new float[count];
                    for (int i = 0; i < count; i++)
                        numbers[i] = F32();
                    if (count is not (2 or 3))
                        throw new UnsupportedException($"vector of {count}");
                    return new SaveVector(numbers);
                }
                default:
                    throw new UnsupportedException($"value type 0x{type:x2}");
            }
        }

        private SaveList ReadList(int depth) {
            var items = new List<(SaveValue Key, SaveValue? Value)>();
            bool withValues = false, first = true;
            while (true) {
                uint count = U32();
                bool more = U8() != 0;
                uint keys = count;
                if (!first) {
                    if (count == 0)
                        throw new UnsupportedException("empty list run");
                    if (withValues && items.Count > 0)
                        items[^1] = (items[^1].Key, ReadValue(depth + 1));
                    keys = count - 1;
                }

                for (uint i = 0; i < keys; i++) {
                    var key = ReadValue(depth + 1);
                    SaveValue? value = withValues && (i < keys - 1 || !more) ? ReadValue(depth + 1) : null;
                    items.Add((key, value));
                }

                first = false;
                withValues = !withValues;
                if (!more)
                    return new SaveList(items);
            }
        }
    }
}
