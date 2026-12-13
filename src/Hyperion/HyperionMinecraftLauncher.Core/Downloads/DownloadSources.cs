using System.Collections.Concurrent;
using System.Net.Http.Headers;

namespace TechTeaStudio.HyperionMinecraftLauncher.Core.Downloads;

// A batch can contain thousands of assets. Share a single small race per set of hosts.
internal sealed class DownloadSources(HttpClient http, CancellationToken batch)
{
    private readonly ConcurrentDictionary<string, Lazy<Task<int>>> winners = new();
    private readonly ConcurrentDictionary<string, long> cooldown = new();

    public async Task<string[]> OrderAsync(string[] urls)
    {
        if (urls.Length < 2) return urls;
        var hosts = urls.Select(url => new Uri(url).Authority).ToArray();
        var key = string.Join('|', hosts);
        var first = await winners.GetOrAdd(key, _ => new Lazy<Task<int>>(() => RaceAsync(urls))).Value
            .ConfigureAwait(false);
        return Enumerable.Range(0, urls.Length)
            .OrderBy(i => cooldown.TryGetValue(hosts[i], out var until) && until > Environment.TickCount64)
            .ThenBy(i => i != first)
            .Select(i => urls[i]).ToArray();
    }

    public void Penalize(string url) => cooldown[new Uri(url).Authority] = Environment.TickCount64 + 60_000;

    private async Task<int> RaceAsync(string[] urls)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(batch);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        var probes = Enumerable.Range(0, Math.Min(3, urls.Length))
            .Select(i => ProbeAsync(urls[i], i, timeout.Token)).ToList();
        while (probes.Count > 0)
        {
            var completed = await Task.WhenAny(probes).ConfigureAwait(false);
            probes.Remove(completed);
            if (await completed.ConfigureAwait(false) is int winner)
            {
                await timeout.CancelAsync().ConfigureAwait(false);
                return winner;
            }
        }
        return 0;
    }

    private async Task<int?> ProbeAsync(string url, int index, CancellationToken ct)
    {
        const int sample = 32 * 1024;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Options.Set(DownloadFile.BypassMirror, true);
        request.Headers.Range = new RangeHeaderValue(0, sample - 1);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var count = await stream.ReadAtLeastAsync(new byte[sample], sample, false, ct).ConfigureAwait(false);
            return count > 0 ? index : null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            return null;
        }
    }
}
