using System.Text;

namespace Yuehua.VisionPlugin;

/// <summary>
/// 文件夹级的特征索引缓存（单个二进制文件，放在 %LOCALAPPDATA%\Yuehua\embed\ 下，
/// 不往用户的图片目录里塞任何东西）。
///
/// 布局：magic「YHEI」+ 版本 + 模型标签 + 维度 + 条目数 + 每张图（路径、mtime、字节数、float[dim]）。
/// 校验用「路径 + mtime + 字节数」三元组：文件被替换 / 修改后自动重新编码，没变就跳过。
/// 模型或输入尺寸变了（标签不同）则整份重建，避免不同模型的向量混在一起比。
/// </summary>
internal sealed class IndexStore
{
    private const int Magic = 0x49454859;   // "YHEI"
    private const int Version = 1;

    private readonly Dictionary<string, Entry> _map = new(StringComparer.OrdinalIgnoreCase);

    public string ModelTag { get; }
    public int Dim { get; }
    public int Count => _map.Count;

    private IndexStore(string modelTag, int dim)
    {
        ModelTag = modelTag;
        Dim = dim;
    }

    private readonly record struct Entry(long Ticks, long Size, float[] Vec);

    public static IndexStore Load(string path, string modelTag, int dim)
    {
        var empty = new IndexStore(modelTag, dim);
        if (!File.Exists(path)) return empty;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var br = new BinaryReader(fs, Encoding.UTF8);
            if (br.ReadInt32() != Magic) return empty;
            if (br.ReadInt32() != Version) return empty;
            if (br.ReadString() != modelTag) return empty;
            if (br.ReadInt32() != dim) return empty;

            var count = br.ReadInt32();
            for (var i = 0; i < count; i++)
            {
                var p = br.ReadString();
                var ticks = br.ReadInt64();
                var size = br.ReadInt64();
                var vec = new float[dim];
                for (var k = 0; k < dim; k++) vec[k] = br.ReadSingle();
                empty._map[p] = new Entry(ticks, size, vec);
            }
            return empty;
        }
        catch
        {
            // 缓存损坏就当没有：宁可重算一遍，也不要报错中断检索
            return new IndexStore(modelTag, dim);
        }
    }

    public bool TryGet(string path, long ticks, long size, out float[] vec)
    {
        if (_map.TryGetValue(path, out var e) && e.Ticks == ticks && e.Size == size)
        {
            vec = e.Vec;
            return true;
        }
        vec = Array.Empty<float>();
        return false;
    }

    public void Put(string path, long ticks, long size, float[] vec)
        => _map[path] = new Entry(ticks, size, vec);

    public IReadOnlyCollection<string> Paths => _map.Keys;

    public IEnumerable<(string Path, float[] Vec)> Items()
    {
        foreach (var kv in _map) yield return (kv.Key, kv.Value.Vec);
    }

    /// <summary>落盘（先写临时文件再原子替换），顺带丢掉已经不存在的文件，避免缓存只涨不消。</summary>
    public void Save(string path)
    {
        foreach (var p in _map.Keys.ToList())
            if (!File.Exists(p)) _map.Remove(p);

        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var bw = new BinaryWriter(fs, Encoding.UTF8))
        {
            bw.Write(Magic);
            bw.Write(Version);
            bw.Write(ModelTag);
            bw.Write(Dim);
            bw.Write(_map.Count);
            foreach (var kv in _map)
            {
                bw.Write(kv.Key);
                bw.Write(kv.Value.Ticks);
                bw.Write(kv.Value.Size);
                foreach (var v in kv.Value.Vec) bw.Write(v);
            }
        }
        File.Move(tmp, path, true);
    }
}
