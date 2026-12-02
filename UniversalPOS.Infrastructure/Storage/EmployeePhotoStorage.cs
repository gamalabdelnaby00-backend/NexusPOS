namespace UniversalPOS.Infrastructure.Storage;

/// <summary>
/// Employee photos kept in one folder, by a flat file name (what Employee.PhotoKey stores). JPEG, PNG or WebP, at most 5 MB.
/// The desktop keeps the same flat names in its own folder, so a photo fetched from the server is read like a local one.
/// </summary>
public sealed class EmployeePhotoStorage
{
    private const long MaxBytes = 5 * 1024 * 1024;
    private readonly string _root;

    public EmployeePhotoStorage(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("Photo storage root is required.", nameof(root));
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    public async Task<string> SaveAsync(Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        string extension = (contentType ?? "").ToLowerInvariant() switch
        {
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            _ => throw new ArgumentException("Only JPEG, PNG, and WebP images are supported.", nameof(contentType))
        };

        string key = $"{Guid.NewGuid():N}{extension}";
        string target = PathFor(key);
        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxBytes)
            {
                output.Close();
                File.Delete(target);
                throw new InvalidOperationException("The photo exceeds the 5 MB limit.");
            }
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
        if (total == 0)
        {
            output.Close();
            File.Delete(target);
            throw new InvalidOperationException("The uploaded photo is empty.");
        }
        return key;
    }

    public Stream? Open(string key)
    {
        string path = PathFor(key);
        return File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true) : null;
    }

    public void Delete(string key)
    {
        string path = PathFor(key);
        if (File.Exists(path)) File.Delete(path);
    }

    // A key is only ever a plain file name inside the folder.
    private string PathFor(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key != Path.GetFileName(key))
            throw new ArgumentException("Invalid photo key.", nameof(key));
        return Path.Combine(_root, key);
    }
}
