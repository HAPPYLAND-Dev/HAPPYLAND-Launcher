using System.Security.Cryptography;

namespace TechTeaStudio.HyperionMinecraftLauncher.Core.Downloads;

public sealed record DownloadFile(
    string Url,
    string Path,
    long? Size = null,
    string? Hash = null,
    HashAlgorithmName? HashAlgorithm = null,
    IReadOnlyList<string>? Mirrors = null,
    string? ResumePath = null)
{
    internal string PartPath => ResumePath ?? Path + ".happyland.part";
    public static readonly HttpRequestOptionsKey<bool> BypassMirror = new("Happyland.BypassMirror");
}
