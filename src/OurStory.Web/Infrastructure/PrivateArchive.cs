// Licensed under the MIT License.
using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace OurStory.Web.Infrastructure;

/// <summary>只接收扁平、未压缩的私有素材包。不将 ZIP 路径传给文件系统。</summary>
public static partial class PrivateArchive {
    [GeneratedRegex(@"\A(?:manifest\.json|[a-z0-9-]{1,48}\.(?:webp|png|jpg|jpeg|gif))\z")]
    private static partial Regex FileName();

    public static Dictionary<string, byte[]> Read(byte[] bytes, int maxFileBytes, int maxTotalBytes, int maxFiles) {
        static InvalidDataException Invalid() => new("请检查 ZIP 格式、文件名、大小和校验值。仅支持平铺的 Store 存储包。");
        int Short(int i) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i));
        uint Word(int i) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i));
        int end = bytes.Length - 22;
        if (bytes.Length > maxTotalBytes || end < 0 || Word(end) != 0x06054b50 || Short(end + 20) != 0 ||
            Word(end + 4) != 0 || Short(end + 8) != Short(end + 10)) throw Invalid();
        int count = Short(end + 10), cursor = (int)Word(end + 16);
        if (count < 1 || count > maxFiles || cursor < 0 || cursor > end || Word(end + 12) != end - cursor) throw Invalid();
        int directory = cursor;
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var spans = new List<(int Start, int End)>();
        for (int i = 0; i < count; i++) {
            if (cursor > end - 46 || Word(cursor) != 0x02014b50 || (Short(cursor + 8) & ~0x800) != 0 ||
                Short(cursor + 10) != 0 || Short(cursor + 34) != 0 || (Word(cursor + 38) & 0xf0000010) is not (0 or 0x80000000))
                throw Invalid();
            int n = Short(cursor + 28), size = (int)Word(cursor + 24), start = (int)Word(cursor + 42);
            if (size < 1 || size > maxFileBytes || size != Word(cursor + 20) || n is < 1 or > 64 ||
                cursor + 46 + n > end || start < 0 || start > directory - 30 - n ||
                Word(start) != 0x04034b50 || Short(start + 26) != n ||
                !bytes.AsSpan(start + 6, 20).SequenceEqual(bytes.AsSpan(cursor + 8, 20)) ||
                !bytes.AsSpan(start + 30, n).SequenceEqual(bytes.AsSpan(cursor + 46, n))) throw Invalid();
            string name = Encoding.ASCII.GetString(bytes, cursor + 46, n);
            int offset = start + 30 + n + Short(start + 28);
            if (!FileName().IsMatch(name) || (name == "manifest.json" && size > 16384) ||
                offset > directory - size || spans.Any(s => s.Start < offset + size && s.End > start) ||
                files.ContainsKey(name) || Checksum(bytes.AsSpan(offset, size)) != Word(cursor + 16)) throw Invalid();
            spans.Add((start, offset + size));
            files.Add(name, bytes.AsSpan(offset, size).ToArray());
            cursor += 46 + n + Short(cursor + 30) + Short(cursor + 32);
        }
        if (cursor != end || !files.ContainsKey("manifest.json") || spans.Sum(s => s.End - s.Start) != directory) throw Invalid();
        return files;
    }

    private static uint Checksum(ReadOnlySpan<byte> data) {
        uint crc = uint.MaxValue;
        foreach (var b in data) {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320u;
        }
        return ~crc;
    }
}
