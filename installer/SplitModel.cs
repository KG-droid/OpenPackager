// Splits a GGUF model into parts, because an MSI cannot hold a file of 2 GB or more. llama.cpp opens the first part and finds the others by name.
// dotnet run installer/SplitModel.cs -- model.gguf folder/name [megabytes per part]
using System.Text;

var (input, output, limit) = (args[0], args[1], (args.Length > 2 ? long.Parse(args[2]) : 900) << 20);
using var source = File.OpenRead(input);
using var reader = new BinaryReader(source);
if (reader.ReadUInt32() != 0x46554747) throw new InvalidDataException("This is not a GGUF file.");
var version = reader.ReadUInt32();
if (version != 3) throw new InvalidDataException($"GGUF version {version} is not supported.");
var (tensorCount, valueCount) = (reader.ReadInt64(), reader.ReadInt64());

var valuesStart = source.Position;
var alignment = 32L;
for (var i = 0L; i < valueCount; i++)
{
    var key = ReadText();
    if (key.StartsWith("split.", StringComparison.Ordinal)) throw new InvalidDataException("The model is split already.");
    var type = reader.ReadUInt32();
    if (key == "general.alignment") alignment = reader.ReadUInt32(); else Skip(type);
}
source.Position = valuesStart;
var valuesLength = checked((int)(ValuesEnd() - valuesStart));
source.Position = valuesStart;
var values = reader.ReadBytes(valuesLength);

var tensors = new List<Tensor>();
source.Position = valuesStart + values.Length;
for (var i = 0L; i < tensorCount; i++)
{
    var start = source.Position;
    ReadText();
    var dimensions = reader.ReadUInt32();
    source.Position += dimensions * 8 + 4;
    var description = source.Position - start;
    var offset = reader.ReadInt64();
    var after = source.Position;
    source.Position = start;
    tensors.Add(new(reader.ReadBytes((int)description), offset));
    source.Position = after;
}
var dataStart = Align(source.Position);
var ends = tensors.Select(t => t.Offset).Append(source.Length - dataStart).Order().ToArray();
long SizeOf(Tensor t) => ends[Array.BinarySearch(ends, t.Offset) + 1] - t.Offset;

var parts = new List<List<Tensor>> { new() };
var size = 0L;
foreach (var tensor in tensors)
{
    if (parts[^1].Count > 0 && size + SizeOf(tensor) > limit) { parts.Add([]); size = 0; }
    parts[^1].Add(tensor);
    size += SizeOf(tensor);
}

Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
var buffer = new byte[1 << 20];
for (var part = 0; part < parts.Count; part++)
{
    var name = $"{output}-{part + 1:00000}-of-{parts.Count:00000}.gguf";
    using var target = File.Create(name);
    using var writer = new BinaryWriter(target);
    writer.Write(0x46554747u); writer.Write(version); writer.Write((long)parts[part].Count); writer.Write((part == 0 ? valueCount : 0) + 3);
    if (part == 0) writer.Write(values);
    WriteText("split.no"); writer.Write(2u); writer.Write((ushort)part);
    WriteText("split.count"); writer.Write(2u); writer.Write((ushort)parts.Count);
    WriteText("split.tensors.count"); writer.Write(5u); writer.Write((int)tensorCount);
    var offset = 0L;
    foreach (var tensor in parts[part]) { writer.Write(tensor.Description); writer.Write(offset); offset = Align(offset + SizeOf(tensor)); }
    Pad();
    foreach (var tensor in parts[part])
    {
        source.Position = dataStart + tensor.Offset;
        for (var left = SizeOf(tensor); left > 0;) { var read = source.Read(buffer, 0, (int)Math.Min(left, buffer.Length)); if (read == 0) throw new EndOfStreamException(); writer.Write(buffer, 0, read); left -= read; }
        Pad();
    }
    Console.WriteLine($"{name}: {target.Length / 1e6:N0} MB");

    void WriteText(string text) { writer.Write((long)text.Length); writer.Write(Encoding.UTF8.GetBytes(text)); }
    void Pad() { writer.Flush(); writer.Write(new byte[Align(target.Position) - target.Position]); }
}

long Align(long position) => (position + alignment - 1) / alignment * alignment;
string ReadText() => Encoding.UTF8.GetString(reader.ReadBytes(checked((int)reader.ReadInt64())));
long ValuesEnd() { for (var i = 0L; i < valueCount; i++) { ReadText(); Skip(reader.ReadUInt32()); } return source.Position; }
void Skip(uint type)
{
    if (type == 8) { var length = reader.ReadInt64(); source.Position += length; return; }
    if (type == 9)
    {
        var (item, count) = (reader.ReadUInt32(), reader.ReadInt64());
        if (item is 8 or 9) for (var i = 0L; i < count; i++) Skip(item); else source.Position += count * Width(item);
        return;
    }
    source.Position += Width(type);
}
static int Width(uint type) => type switch { 0 or 1 or 7 => 1, 2 or 3 => 2, 4 or 5 or 6 => 4, 10 or 11 or 12 => 8, _ => throw new InvalidDataException($"Unknown type {type}.") };

internal sealed record Tensor(byte[] Description, long Offset);
