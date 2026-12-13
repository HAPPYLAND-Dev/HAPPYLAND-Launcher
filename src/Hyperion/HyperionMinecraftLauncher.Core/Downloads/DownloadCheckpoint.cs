using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace TechTeaStudio.HyperionMinecraftLauncher.Core.Downloads;

// Intervals are half-open. Segment.Next includes reserved writes, so it cannot be persisted.
internal sealed class DownloadCheckpoint(string path, DownloadFile file, string source)
{
    internal readonly record struct Interval(long Start, long End);
    private sealed record Snapshot(string Identity, long Length, string? ETag, List<Interval> Written);
    private readonly string identity = file.Hash is null ? source : $"{file.HashAlgorithm?.Name ?? "SHA1"}:{file.Hash}";
    private readonly string metadata = path + ".json";
    private readonly List<Interval> written = [];
    private long nextSave;
    private long length;
    private string? tag;

    public void Begin(long size, RangeConditionHeaderValue? validator)
    {
        length = size;
        tag = validator?.EntityTag?.ToString();
        nextSave = Environment.TickCount64 + 2000;
    }

    public bool Restore(SafeFileHandle handle, out long size, out RangeConditionHeaderValue? validator,
        out List<Interval> missing)
    {
        size = 0;
        validator = null;
        missing = [];
        if (!File.Exists(metadata)) return false;
        Snapshot? saved;
        try { saved = JsonSerializer.Deserialize<Snapshot>(File.ReadAllBytes(metadata)); }
        catch (JsonException) { return false; }
        if (saved is null || saved.Identity != identity || saved.Length <= 0 ||
            (file.Size.HasValue && file.Size != saved.Length) || saved.Written is not { Count: > 0 }) return false;
        if (file.Hash is null)
        {
            if (!EntityTagHeaderValue.TryParse(saved.ETag, out var etag) || etag.IsWeak || etag.Tag == "*") return false;
            validator = new RangeConditionHeaderValue(etag);
        }
        var diskLength = RandomAccess.GetLength(handle);
        if (diskLength > saved.Length) return false;
        long cursor = 0;
        foreach (var part in saved.Written)
        {
            if (part.Start < cursor || part.End <= part.Start || part.End > diskLength) return false;
            if (part.Start > cursor) missing.Add(new(cursor, part.Start));
            cursor = part.End;
        }
        if (cursor < saved.Length) missing.Add(new(cursor, saved.Length));
        if (missing.Count == 0 && file.Hash is null) return false;
        size = saved.Length;
        Begin(size, validator);
        written.AddRange(saved.Written);
        return true;
    }

    public void Record(SafeFileHandle handle, long start, long end)
    {
        lock (written)
        {
            int index = written.FindIndex(part => part.End >= start);
            if (index < 0) written.Add(new(start, end));
            else
            {
                if (written[index].End == start)
                {
                    start = written[index].Start;
                    written.RemoveAt(index);
                }
                if (index < written.Count && written[index].Start == end)
                {
                    end = written[index].End;
                    written.RemoveAt(index);
                }
                written.Insert(index, new(start, end));
            }
            if (Environment.TickCount64 >= nextSave) Save(handle);
        }
    }

    // Called periodically under the per-file lock, or once all writers have stopped.
    public void Save(SafeFileHandle handle)
    {
        if (written.Count == 0) return;
        RandomAccess.FlushToDisk(handle);
        File.WriteAllBytes(metadata + ".tmp", JsonSerializer.SerializeToUtf8Bytes(new Snapshot(identity, length, tag, written)));
        File.Move(metadata + ".tmp", metadata, true);
        nextSave = Environment.TickCount64 + 2000;
    }

    public void Clear()
    {
        written.Clear();
        File.Delete(metadata);
        File.Delete(metadata + ".tmp");
    }
}
