using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// Reads BYOND's binary savefile format into a <see cref="SaveNode"/> tree. OpenDream does not write this format:
/// the first save after a read writes OpenDream's own format (keep a backup with <see cref="Backup"/>).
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
            File.WriteAllText(bad + ".txt", SavefileText.Write(readPart));
            return bad + ext;
        }

        return null;
    }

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
                    return new SaveFile(name, ext, fileData);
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
