using System.Net.Http;
using System.Security.Cryptography;

namespace NoviumLauncher.Core;

public sealed record DownloadProgress(long BytesRead, long? TotalBytes, string Stage)
{
    public double? Fraction => TotalBytes is > 0 ? (double)BytesRead / TotalBytes.Value : null;
}

/// <summary>
/// Downloads a file to disk, resuming where it can.
///
/// A partial file is kept next to the target as ".part". If the server
/// supports range requests - and the Novium API does - an interrupted
/// download continues from where it stopped instead of starting over.
/// </summary>
public static class Downloader
{
    public static async Task DownloadFileAsync(
        HttpClient http,
        string url,
        string destination,
        IProgress<DownloadProgress>? progress,
        string? expectedSha256 = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var partFile = destination + ".part";

        // Already have it, and it matches? Then there is nothing to do.
        if (File.Exists(destination) && expectedSha256 != null &&
            string.Equals(await Sha256FileAsync(destination, ct), expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            Log.Info($"{Path.GetFileName(destination)} is already present and verified");
            progress?.Report(new DownloadProgress(new FileInfo(destination).Length,
                new FileInfo(destination).Length, "Already downloaded"));
            return;
        }

        long existing = File.Exists(partFile) ? new FileInfo(partFile).Length : 0;

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (existing > 0)
        {
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
            Log.Info($"resuming {Path.GetFileName(destination)} at {existing} bytes");
        }

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        // The server ignored the range (or the part file is stale): start over.
        if (existing > 0 && response.StatusCode != System.Net.HttpStatusCode.PartialContent)
        {
            Log.Warn("server did not honour the range request; restarting the download");
            existing = 0;
            File.Delete(partFile);
        }

        if (!response.IsSuccessStatusCode)
            throw new NoviumApiException((int)response.StatusCode,
                $"Download failed: {(int)response.StatusCode} {response.ReasonPhrase}");

        var total = response.Content.Headers.ContentLength is { } len ? existing + len : (long?)null;

        await using (var input = await response.Content.ReadAsStreamAsync(ct))
        await using (var output = new FileStream(partFile,
                         existing > 0 ? FileMode.Append : FileMode.Create,
                         FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
        {
            var buffer = new byte[1 << 16];
            long read = existing;
            int n;
            var lastReport = DateTime.MinValue;
            while ((n = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n), ct);
                read += n;
                // Reporting every chunk floods the UI thread; 20/second is plenty.
                if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 50)
                {
                    progress?.Report(new DownloadProgress(read, total, "Downloading"));
                    lastReport = DateTime.UtcNow;
                }
            }
            progress?.Report(new DownloadProgress(read, total, "Downloading"));
        }

        if (expectedSha256 != null)
        {
            progress?.Report(new DownloadProgress(0, null, "Verifying"));
            var actual = await Sha256FileAsync(partFile, ct);
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partFile);
                throw new NoviumApiException(0,
                    "The download did not match the checksum the server published, so it was discarded. Please try again.");
            }
        }

        if (File.Exists(destination)) File.Delete(destination);
        File.Move(partFile, destination);
        Log.Info($"downloaded {Path.GetFileName(destination)}");
    }

    public static async Task<string> Sha256FileAsync(string path, CancellationToken ct = default)
    {
        using var sha = SHA256.Create();
        await using var s = File.OpenRead(path);
        var hash = await sha.ComputeHashAsync(s, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
