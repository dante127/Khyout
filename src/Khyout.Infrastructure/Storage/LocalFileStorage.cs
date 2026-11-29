using Khyout.Application.Abstractions;

namespace Khyout.Infrastructure.Storage;

/// <summary>Local-disk media storage rooted at the configured directory.</summary>
public sealed class LocalFileStorage(string rootPath) : IFileStorage
{
    public Task<string> SaveAsync(string fileName, byte[] bytes, CancellationToken cancellationToken = default)
    {
        // Callers pass server-generated names; still refuse anything that is not a bare file name
        // so a future caller cannot write outside the storage root.
        if (string.IsNullOrWhiteSpace(fileName)
            || Path.GetFileName(fileName) != fileName
            || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("Storage file name must be a plain file name.", nameof(fileName));
        }

        Directory.CreateDirectory(rootPath);
        var root = Path.GetFullPath(rootPath);
        var path = Path.GetFullPath(Path.Combine(root, fileName));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException("Storage path escapes the storage root.", nameof(fileName));
        }

        File.WriteAllBytes(path, bytes);
        return Task.FromResult(fileName);
    }
}
