using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal sealed class PackVfs {
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    static readonly JsonDocumentOptions JsonReadOptions = new() {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    readonly Dictionary<string, VfsEntry> _entries = new(StringComparer.Ordinal);

    public int RenamedFiles { get; private set; }
    public int ConvertedImages { get; private set; }
    public IEnumerable<string> AllPaths => _entries.Keys;

    public bool FileExists(string path) {
        return _entries.ContainsKey(NormalizeRelative(path));
    }

    public bool DirectoryExists(string directory) {
        string normalized = NormalizeRelative(directory);
        if (normalized.Length == 0) return _entries.Count > 0;
        string prefix = normalized + "/";
        foreach (string key in _entries.Keys) {
            if (key.StartsWith(prefix, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public bool Exists(string path) {
        string normalized = NormalizeRelative(path);
        return _entries.ContainsKey(normalized) || DirectoryExists(normalized);
    }

    public string[] Files(string directory, string? suffix = null, bool recursive = true) {
        string normalized = NormalizeRelative(directory);
        string prefix = normalized.Length == 0 ? "" : normalized + "/";
        List<string> results = [];

        foreach (string key in _entries.Keys) {
            if (prefix.Length > 0 && !key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (!recursive) {
                ReadOnlySpan<char> remainder = key.AsSpan(prefix.Length);
                if (remainder.Contains('/')) continue;
            }
            if (suffix is not null && !key.EndsWith(suffix, StringComparison.Ordinal)) continue;
            results.Add(key);
        }

        results.Sort(StringComparer.Ordinal);
        return [.. results];
    }

    public string[] SubDirectories(string directory) {
        string normalized = NormalizeRelative(directory);
        string prefix = normalized.Length == 0 ? "" : normalized + "/";
        HashSet<string> dirs = new(StringComparer.Ordinal);

        foreach (string key in _entries.Keys) {
            if (prefix.Length > 0 && !key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            ReadOnlySpan<char> remainder = key.AsSpan(prefix.Length);
            int slash = remainder.IndexOf('/');
            if (slash > 0) {
                dirs.Add(new string(remainder[..slash]));
            }
        }

        string[] sorted = [.. dirs];
        Array.Sort(sorted, StringComparer.Ordinal);
        return sorted;
    }

    public void AddSourceFile(string path, string? diskPath, ZipArchiveEntry? archiveEntry, long length) {
        EnsureValidWritableTarget(path, overwrite: false);
        _entries[path] = new SourceEntry(diskPath, archiveEntry, length);
    }

    public Stream OpenRead(string path) {
        if (!_entries.TryGetValue(NormalizeRelative(path), out VfsEntry? entry)) {
            throw new FileNotFoundException($"资源包内找不到文件：{path}", path);
        }
        return entry.OpenRead();
    }

    public byte[] ReadBytes(string path) {
        if (!_entries.TryGetValue(NormalizeRelative(path), out VfsEntry? entry)) {
            throw new FileNotFoundException($"资源包内找不到文件：{path}", path);
        }
        return entry.ReadBytes();
    }

    public JsonNode ReadJson(string path) {
        if (!_entries.TryGetValue(NormalizeRelative(path), out VfsEntry? entry)) {
            throw new FileNotFoundException($"资源包内找不到 JSON 文件：{path}", path);
        }
        if (entry is JsonEntry jsonEntry) {
            return jsonEntry.Node.DeepClone();
        }
        try {
            using Stream stream = entry.OpenRead();
            return JsonNode.Parse(stream, documentOptions: JsonReadOptions)
                ?? throw new InvalidDataException($"JSON 内容为空：{path}");
        } catch (JsonException error) {
            throw new InvalidDataException($"资源 JSON 无效：{path} ({error.Message})", error);
        }
    }

    public JsonObject ReadJsonObject(string path) {
        return ReadJson(path) as JsonObject
            ?? throw new InvalidDataException($"资源 JSON 根节点必须是对象：{path}");
    }

    public void WriteJson(string path, JsonNode data) {
        EnsureValidWritableTarget(path, overwrite: true);
        _entries[path] = new JsonEntry(data.DeepClone());
    }

    public void WriteBytes(string path, byte[] bytes, bool isConvertedImage = false, bool overwrite = true) {
        EnsureValidWritableTarget(path, overwrite);
        _entries[path] = new BytesEntry(bytes);
        if (isConvertedImage) ConvertedImages++;
    }

    public void Move(string source, string destination, bool overwrite = false) {
        source = NormalizeRelative(source);
        destination = NormalizeRelative(destination);
        if (source.Equals(destination, StringComparison.Ordinal)) return;

        if (_entries.TryGetValue(source, out VfsEntry? singleEntry)) {
            if (DirectoryExists(destination)) {
                throw new InvalidDataException($"规则文件/目录冲突：{source} -> {destination}");
            }
            if (!overwrite && _entries.ContainsKey(destination)) {
                throw new InvalidDataException($"规则输出冲突：{source} -> {destination}");
            }
            EnsureValidWritableTarget(destination, overwrite: true);
            _entries.Remove(source);
            _entries[destination] = singleEntry;
            RenamedFiles++;
            return;
        }

        if (!DirectoryExists(source)) return;
        if (_entries.ContainsKey(destination)) {
            throw new InvalidDataException($"规则文件/目录冲突：{source} -> {destination}");
        }

        string sourcePrefix = source + "/";
        string[] children = _entries.Keys
            .Where(k => k.StartsWith(sourcePrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        if (!DirectoryExists(destination)) {
            List<(string OldKey, string NewKey, VfsEntry Entry)> moved = new(children.Length);
            foreach (string child in children) {
                string target = destination + "/" + child[sourcePrefix.Length..];
                ValidatePath(target);
                moved.Add((child, target, _entries[child]));
            }
            foreach ((string oldKey, _, _) in moved) _entries.Remove(oldKey);
            foreach ((_, string newKey, VfsEntry entry) in moved) {
                EnsureValidWritableTarget(newKey, overwrite: false);
                _entries[newKey] = entry;
            }
            RenamedFiles++;
            return;
        }

        foreach (string child in children) {
            string target = destination + "/" + child[sourcePrefix.Length..];
            Move(child, target, overwrite);
        }
    }

    public void BatchRename(IReadOnlyList<(string Source, string Destination, bool KeepCopyOfSource)> operations) {
        if (operations.Count == 0) return;

        HashSet<string> sources = new(StringComparer.Ordinal);
        foreach ((string src, _, bool keepCopy) in operations) {
            if (!keepCopy) sources.Add(src);
        }

        HashSet<string> destinations = new(StringComparer.Ordinal);
        foreach ((string src, string dst, _) in operations) {
            ValidatePath(dst);
            if (!destinations.Add(dst) || ((_entries.ContainsKey(dst) || DirectoryExists(dst)) && !sources.Contains(dst))) {
                throw new InvalidDataException($"重命名 \"{src}\" 会覆盖已存在的资源 \"{dst}\"。");
            }
        }

        List<(string Source, string Destination, bool KeepCopyOfSource, VfsEntry Entry)> staged = new(operations.Count);
        foreach ((string src, string dst, bool keepCopy) in operations) {
            VfsEntry entry = _entries[src];
            staged.Add((src, dst, keepCopy, keepCopy ? entry.CloneForCopy() : entry));
        }

        foreach ((string src, _, bool keepCopy, _) in staged) {
            if (!keepCopy) _entries.Remove(src);
        }

        foreach ((string _, string dst, bool keepCopy, VfsEntry entry) in staged) {
            EnsureValidWritableTarget(dst, overwrite: true);
            _entries[dst] = entry;
            if (!keepCopy) RenamedFiles++;
        }
    }

    public void Copy(string source, string destination, bool overwrite = false) {
        source = NormalizeRelative(source);
        destination = NormalizeRelative(destination);
        if (!_entries.TryGetValue(source, out VfsEntry? entry)) {
            throw new FileNotFoundException($"无法复制不存在的包内文件：{source}", source);
        }
        if (!overwrite && _entries.ContainsKey(destination)) {
            throw new InvalidDataException($"复制目标已存在：{destination}");
        }
        EnsureValidWritableTarget(destination, overwrite);
        _entries[destination] = entry.CloneForCopy();
    }

    public void Delete(string path) {
        string normalized = NormalizeRelative(path);
        _entries.Remove(normalized);
        string prefix = normalized + "/";
        string[] toDelete = _entries.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        foreach (string key in toDelete) {
            _entries.Remove(key);
        }
    }

    public void StripPrefix(string prefix) {
        string normalizedPrefix = NormalizeRelative(prefix) + "/";
        KeyValuePair<string, VfsEntry>[] snapshot = _entries.ToArray();
        _entries.Clear();
        foreach ((string key, VfsEntry entry) in snapshot) {
            if (!key.StartsWith(normalizedPrefix, StringComparison.Ordinal)) continue;
            string stripped = key[normalizedPrefix.Length..];
            if (stripped.Length == 0) continue;
            _entries[stripped] = entry;
        }
    }

    public void RecordImage() => ConvertedImages++;
    public void RecordRename(int count = 1) => RenamedFiles += count;

    void EnsureValidWritableTarget(string path, bool overwrite) {
        ValidatePath(path);
        if (!overwrite && _entries.ContainsKey(path)) {
            throw new InvalidDataException($"输出路径冲突：{path}");
        }
        if (DirectoryExists(path)) {
            throw new InvalidDataException($"输出文件与目录冲突：{path}");
        }
        int separator = path.IndexOf('/');
        while (separator >= 0) {
            string parent = path[..separator];
            if (_entries.ContainsKey(parent)) {
                throw new InvalidDataException($"输出目录与已有文件冲突：{path}");
            }
            separator = path.IndexOf('/', separator + 1);
        }
    }

    static string NormalizeRelative(string path) {
        return path.TrimEnd('/');
    }

    public static void ValidatePath(string path) {
        if (path.Length == 0 || path[0] == '/' || path.Contains('\\')) {
            throw new InvalidDataException($"不安全的包内路径：{path}");
        }
        foreach (string part in path.Split('/')) {
            if (part.Length == 0 || part is "." or ".." || part[^1] is ' ' or '.') {
                throw new InvalidDataException($"不安全的包内路径：{path}");
            }
            foreach (char character in part) {
                if (character < 32 || character is '<' or '>' or ':' or '"' or '|' or '?' or '*') {
                    throw new InvalidDataException($"包内路径包含 Windows 非法字符：{path}");
                }
            }
            string name = part.Split('.')[0].TrimEnd(' ');
            if (name.Equals("CON", StringComparison.OrdinalIgnoreCase) || name.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("AUX", StringComparison.OrdinalIgnoreCase) || name.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || name.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
                (name.Length == 4 && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && "123456789¹²³".Contains(name[3]))) {
                throw new InvalidDataException($"包内路径使用了 Windows 保留设备名：{path}");
            }
        }
    }

    abstract class VfsEntry {
        public abstract Stream OpenRead();
        public abstract byte[] ReadBytes();
        public abstract VfsEntry CloneForCopy();
    }

    public static Stream OpenBoundedSource(string? diskPath, ZipArchiveEntry? archiveEntry, long expectedLength) {
        if (archiveEntry is not null) {
            return new BoundedReadStream(archiveEntry.Open(), expectedLength);
        }
        FileStream stream = new(diskPath!, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
        if (stream.Length != expectedLength) {
            stream.Dispose();
            throw new IOException($"源文件在扫描后发生变化：{diskPath}");
        }
        return new BoundedReadStream(stream, expectedLength);
    }

    sealed class SourceEntry(string? diskPath, ZipArchiveEntry? archiveEntry, long expectedLength) : VfsEntry {
        public override Stream OpenRead() => OpenBoundedSource(diskPath, archiveEntry, expectedLength);

        public override byte[] ReadBytes() {
            using Stream stream = OpenRead();
            using MemoryStream ms = new(expectedLength <= int.MaxValue ? (int)expectedLength : 0);
            stream.CopyTo(ms);
            return ms.ToArray();
        }

        public override VfsEntry CloneForCopy() => new SourceEntry(diskPath, archiveEntry, expectedLength);
    }

    sealed class BytesEntry(byte[] bytes) : VfsEntry {
        public override Stream OpenRead() => new MemoryStream(bytes, writable: false);
        public override byte[] ReadBytes() => bytes;
        public override VfsEntry CloneForCopy() => new BytesEntry(bytes);
    }

    sealed class JsonEntry(JsonNode node) : VfsEntry {
        public JsonNode Node => node;
        public override Stream OpenRead() => new MemoryStream(ReadBytes(), writable: false);
        public override byte[] ReadBytes() => JsonSerializer.SerializeToUtf8Bytes(node, JsonOptions);
        public override VfsEntry CloneForCopy() => new JsonEntry(node.DeepClone());
    }

    sealed class BoundedReadStream(Stream input, long expectedLength) : Stream {
        long _position;

        public override bool CanRead => true;
        public override bool CanSeek => input.CanSeek;
        public override bool CanWrite => false;
        public override long Length => expectedLength;
        public override long Position {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer) {
            if (buffer.Length == 0) return 0;
            int count = input.Read(buffer[..(int)Math.Min(buffer.Length, expectedLength - _position + 1)]);
            if (count > expectedLength - _position) {
                throw new InvalidDataException("源文件实际大小超出声明长度。");
            }
            if (count == 0 && _position < expectedLength) {
                throw new InvalidDataException("源文件在读取到声明长度之前提前结束。");
            }
            _position += count;
            return count;
        }

        public override int ReadByte() {
            Span<byte> value = stackalloc byte[1];
            return Read(value) == 0 ? -1 : value[0];
        }

        public override long Seek(long offset, SeekOrigin origin) {
            long target = origin switch {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => checked(_position + offset),
                SeekOrigin.End => checked(expectedLength + offset),
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (target < 0 || target > expectedLength) {
                throw new IOException("试图定位到源文件边界之外。");
            }
            _position = input.Seek(target, SeekOrigin.Begin);
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing) {
            if (disposing) input.Dispose();
            base.Dispose(disposing);
        }
    }
}
