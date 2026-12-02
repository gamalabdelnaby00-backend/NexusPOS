using System.IO;

namespace UniversalPOS.Desktop.Api;

/// <summary>
/// In API mode the pictures stay on the server. They are copied once into the same local folder the screens already read
/// (%LocalAppData%/NexusPOS/ProductImages), so showing a picture never waits for the network.
/// </summary>
public static class ApiImages
{
    public static async Task PrefetchAsync(IEnumerable<string?> imageKeys)
    {
        if (!ApiMode.IsEnabled) return;
        var root = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusPOS", "ProductImages"));

        var missing = new List<(string Key, string Target)>();
        foreach (var key in imageKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct())
        {
            string target = Path.GetFullPath(Path.Combine(root, key!.Replace('/', Path.DirectorySeparatorChar)));
            // A key that would leave the folder is ignored, never written.
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            if (!File.Exists(target)) missing.Add((key!, target));
        }

        // A few at a time; a picture that cannot be fetched is simply not shown (the list never fails because of a picture).
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(missing.Select(async item =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var bytes = await ApiMode.Client.GetBytesAsync("api/images/" + string.Join('/', item.Key.Split('/').Select(Uri.EscapeDataString))).ConfigureAwait(false);
                if (bytes is null) return;
                Directory.CreateDirectory(Path.GetDirectoryName(item.Target)!);
                await File.WriteAllBytesAsync(item.Target, bytes).ConfigureAwait(false);
            }
            catch (Exception) { /* no picture */ }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
    }
}
