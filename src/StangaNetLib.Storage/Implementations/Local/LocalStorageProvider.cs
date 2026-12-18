using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;
using StangaNetLib.Core.Common;
using StangaNetLib.Core.Guards;
using StangaNetLib.Storage.Abstractions;
using StangaNetLib.Storage.Models;
using StangaNetLib.Storage.Settings;

namespace StangaNetLib.Storage.Implementations.Local;

/// <summary>
/// Local filesystem storage provider implementing <see cref="IBlobStorageService"/>,
/// <see cref="IPresignedUrlService"/>, and <see cref="IContainerManager"/>.
/// Intended for development and integration testing; not suitable for production multi-instance deployments.
/// Blob metadata is stored in companion <c>.storagemeta</c> JSON sidecar files adjacent to each blob.
/// </summary>
internal sealed class LocalStorageProvider : IBlobStorageService, IPresignedUrlService, IContainerManager
{
    private const string MetaSuffix = ".storagemeta";

    private readonly StorageSettings _settings;

    public LocalStorageProvider(IOptions<StorageSettings> options)
    {
        _settings = Guard.Against.Null(options, nameof(options)).Value;
    }

    // ── IBlobStorageService ──────────────────────────────────────────────────

    public async Task<Result<BlobUploadResult>> UploadAsync(
        string containerName, string blobKey, Stream content, string contentType,
        IReadOnlyDictionary<string, string>? metadata = null,
        CancellationToken ct = default)
    {
        Guard.Against.NullOrWhiteSpace(containerName, nameof(containerName));
        Guard.Against.NullOrWhiteSpace(blobKey, nameof(blobKey));
        Guard.Against.Null(content, nameof(content));
        Guard.Against.NullOrWhiteSpace(contentType, nameof(contentType));

        if (!TryResolveFilePath(containerName, blobKey, out var filePath, out var pathError))
            return Result<BlobUploadResult>.Failure(pathError);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);

            await using (var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await content.CopyToAsync(fs, ct);
            }

            var sidecar = new BlobSidecar(contentType, metadata?.ToDictionary(kv => kv.Key, kv => kv.Value) ?? []);
            await File.WriteAllTextAsync(GetMetaFilePath(filePath), JsonSerializer.Serialize(sidecar), ct);

            var fileInfo = new FileInfo(filePath);
            var etag     = ComputeETag(filePath);

            return Result<BlobUploadResult>.Success(new BlobUploadResult(containerName, blobKey, contentType, etag, fileInfo.Length));
        }
        catch (Exception ex)
        {
            return Result<BlobUploadResult>.Failure(Error.Internal($"Upload failed: {ex.Message}"));
        }
    }

    public Task<Result<BlobDownloadResult>> DownloadAsync(
        string containerName, string blobKey, CancellationToken ct = default)
    {
        Guard.Against.NullOrWhiteSpace(containerName, nameof(containerName));
        Guard.Against.NullOrWhiteSpace(blobKey, nameof(blobKey));

        if (!TryResolveFilePath(containerName, blobKey, out var filePath, out var pathError))
            return Task.FromResult(Result<BlobDownloadResult>.Failure(pathError));

        if (!File.Exists(filePath))
            return Task.FromResult(Result<BlobDownloadResult>.Failure(Error.NotFound("Blob", $"{containerName}/{blobKey}")));

        try
        {
            var sidecar     = ReadSidecar(filePath);
            var stream      = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            var fileInfo    = new FileInfo(filePath);
            var result      = new BlobDownloadResult(
                stream,
                sidecar?.ContentType ?? "application/octet-stream",
                fileInfo.Length,
                (IReadOnlyDictionary<string, string>)(sidecar?.Metadata ?? new Dictionary<string, string>()));

            return Task.FromResult(Result<BlobDownloadResult>.Success(result));
        }
        catch (Exception ex)
        {
            return Task.FromResult(Result<BlobDownloadResult>.Failure(Error.Internal($"Download failed: {ex.Message}")));
        }
    }

    public Task<Result> DeleteAsync(string containerName, string blobKey, CancellationToken ct = default)
    {
        Guard.Against.NullOrWhiteSpace(containerName, nameof(containerName));
        Guard.Against.NullOrWhiteSpace(blobKey, nameof(blobKey));

        if (!TryResolveFilePath(containerName, blobKey, out var filePath, out var pathError))
            return Task.FromResult(Result.Failure(pathError));

        try
        {
            if (File.Exists(filePath))
                File.Delete(filePath);

            var metaPath = GetMetaFilePath(filePath);
            if (File.Exists(metaPath))
                File.Delete(metaPath);

            return Task.FromResult(Result.Success());
        }
        catch (Exception ex)
        {
            return Task.FromResult(Result.Failure(Error.Internal($"Delete failed: {ex.Message}")));
        }
    }

    public Task<bool> ExistsAsync(string containerName, string blobKey, CancellationToken ct = default)
    {
        Guard.Against.NullOrWhiteSpace(containerName, nameof(containerName));
        Guard.Against.NullOrWhiteSpace(blobKey, nameof(blobKey));

        return Task.FromResult(
            TryResolveFilePath(containerName, blobKey, out var filePath, out _) && File.Exists(filePath));
    }

    public Task<Result<BlobMetadata>> GetMetadataAsync(string containerName, string blobKey, CancellationToken ct = default)
    {
        Guard.Against.NullOrWhiteSpace(containerName, nameof(containerName));
        Guard.Against.NullOrWhiteSpace(blobKey, nameof(blobKey));

        if (!TryResolveFilePath(containerName, blobKey, out var filePath, out var pathError))
            return Task.FromResult(Result<BlobMetadata>.Failure(pathError));

        if (!File.Exists(filePath))
            return Task.FromResult(Result<BlobMetadata>.Failure(Error.NotFound("Blob", $"{containerName}/{blobKey}")));

        var fileInfo = new FileInfo(filePath);
        var sidecar  = ReadSidecar(filePath);
        var metadata = new BlobMetadata(
            containerName,
            blobKey,
            sidecar?.ContentType ?? "application/octet-stream",
            fileInfo.Length,
            new DateTimeOffset(fileInfo.LastWriteTimeUtc, TimeSpan.Zero),
            (IReadOnlyDictionary<string, string>)(sidecar?.Metadata ?? new Dictionary<string, string>()));

        return Task.FromResult(Result<BlobMetadata>.Success(metadata));
    }

    public Task<Result<IReadOnlyList<BlobItem>>> ListBlobsAsync(
        string containerName, string? prefix = null, CancellationToken ct = default)
    {
        Guard.Against.NullOrWhiteSpace(containerName, nameof(containerName));

        if (!TryResolveContainerPath(containerName, out var containerPath, out var pathError))
            return Task.FromResult(Result<IReadOnlyList<BlobItem>>.Failure(pathError));

        if (!Directory.Exists(containerPath))
            return Task.FromResult(Result<IReadOnlyList<BlobItem>>.Success(
                (IReadOnlyList<BlobItem>)Array.Empty<BlobItem>()));

        try
        {
            var files = Directory.GetFiles(containerPath, "*", SearchOption.AllDirectories);
            IReadOnlyList<BlobItem> items = files
                .Select(f => Path.GetRelativePath(containerPath, f).Replace('\\', '/'))
                .Where(rel => !rel.EndsWith(MetaSuffix, StringComparison.Ordinal))
                .Where(rel => prefix is null || rel.StartsWith(prefix, StringComparison.Ordinal))
                .Select(rel =>
                {
                    var info = new FileInfo(Path.Combine(containerPath, rel));
                    return new BlobItem(containerName, rel, info.Length,
                        new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
                })
                .ToList()
                .AsReadOnly();

            return Task.FromResult(Result<IReadOnlyList<BlobItem>>.Success(items));
        }
        catch (Exception ex)
        {
            return Task.FromResult(Result<IReadOnlyList<BlobItem>>.Failure(
                Error.Internal($"List failed: {ex.Message}")));
        }
    }

    public Task<Result> CopyAsync(
        string sourceContainer, string sourceBlobKey, string destContainer, string destBlobKey, CancellationToken ct = default)
    {
        Guard.Against.NullOrWhiteSpace(sourceContainer, nameof(sourceContainer));
        Guard.Against.NullOrWhiteSpace(sourceBlobKey, nameof(sourceBlobKey));
        Guard.Against.NullOrWhiteSpace(destContainer, nameof(destContainer));
        Guard.Against.NullOrWhiteSpace(destBlobKey, nameof(destBlobKey));

        if (!TryResolveFilePath(sourceContainer, sourceBlobKey, out var sourcePath, out var sourceError))
            return Task.FromResult(Result.Failure(sourceError));

        if (!TryResolveFilePath(destContainer, destBlobKey, out var destPath, out var destError))
            return Task.FromResult(Result.Failure(destError));

        if (!File.Exists(sourcePath))
            return Task.FromResult(Result.Failure(Error.NotFound("Blob", $"{sourceContainer}/{sourceBlobKey}")));

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            File.Copy(sourcePath, destPath, overwrite: true);

            var sourceMetaPath = GetMetaFilePath(sourcePath);
            if (File.Exists(sourceMetaPath))
                File.Copy(sourceMetaPath, GetMetaFilePath(destPath), overwrite: true);

            return Task.FromResult(Result.Success());
        }
        catch (Exception ex)
        {
            return Task.FromResult(Result.Failure(Error.Internal($"Copy failed: {ex.Message}")));
        }
    }

    public async Task<Result> MoveAsync(
        string sourceContainer, string sourceBlobKey, string destContainer, string destBlobKey, CancellationToken ct = default)
    {
        var copyResult = await CopyAsync(sourceContainer, sourceBlobKey, destContainer, destBlobKey, ct);
        if (copyResult.IsFailure) return copyResult;
        return await DeleteAsync(sourceContainer, sourceBlobKey, ct);
    }

    // ── IPresignedUrlService ─────────────────────────────────────────────────

    public Task<Result<PresignedUrl>> GenerateUploadUrlAsync(
        string containerName, string blobKey, TimeSpan expiry, string? contentType = null, CancellationToken ct = default)
        => BuildLocalPresignedUrl(containerName, blobKey, expiry);

    public Task<Result<PresignedUrl>> GenerateDownloadUrlAsync(
        string containerName, string blobKey, TimeSpan expiry, CancellationToken ct = default)
        => BuildLocalPresignedUrl(containerName, blobKey, expiry);

    private Task<Result<PresignedUrl>> BuildLocalPresignedUrl(string containerName, string blobKey, TimeSpan expiry)
    {
        Guard.Against.NullOrWhiteSpace(containerName, nameof(containerName));
        Guard.Against.NullOrWhiteSpace(blobKey, nameof(blobKey));

        if (!TryResolveFilePath(containerName, blobKey, out _, out var pathError))
            return Task.FromResult(Result<PresignedUrl>.Failure(pathError));

        if (string.IsNullOrWhiteSpace(_settings.LocalBaseUrl))
            return Task.FromResult(Result<PresignedUrl>.Failure(new Error(
                "Storage.PresignedUrlNotSupported",
                "Pre-signed URLs require StorageSettings:LocalBaseUrl to be configured.",
                ErrorType.Validation)));

        var expiresAt = DateTimeOffset.UtcNow.Add(expiry);
        var url       = $"{_settings.LocalBaseUrl.TrimEnd('/')}/{containerName}/{blobKey}?expires={Uri.EscapeDataString(expiresAt.ToString("O"))}";
        return Task.FromResult(Result<PresignedUrl>.Success(new PresignedUrl(url, expiresAt)));
    }

    // ── IContainerManager ────────────────────────────────────────────────────

    public Task<Result> CreateContainerAsync(string containerName, CancellationToken ct = default)
    {
        Guard.Against.NullOrWhiteSpace(containerName, nameof(containerName));

        if (!TryResolveContainerPath(containerName, out var containerPath, out var pathError))
            return Task.FromResult(Result.Failure(pathError));

        try
        {
            Directory.CreateDirectory(containerPath);
            return Task.FromResult(Result.Success());
        }
        catch (Exception ex)
        {
            return Task.FromResult(Result.Failure(Error.Internal($"Create container failed: {ex.Message}")));
        }
    }

    public Task<Result> DeleteContainerAsync(string containerName, CancellationToken ct = default)
    {
        Guard.Against.NullOrWhiteSpace(containerName, nameof(containerName));

        if (!TryResolveContainerPath(containerName, out var path, out var pathError))
            return Task.FromResult(Result.Failure(pathError));

        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
            return Task.FromResult(Result.Success());
        }
        catch (Exception ex)
        {
            return Task.FromResult(Result.Failure(Error.Internal($"Delete container failed: {ex.Message}")));
        }
    }

    public Task<bool> ContainerExistsAsync(string containerName, CancellationToken ct = default)
    {
        Guard.Against.NullOrWhiteSpace(containerName, nameof(containerName));
        return Task.FromResult(
            TryResolveContainerPath(containerName, out var path, out _) && Directory.Exists(path));
    }

    public Task<Result<IReadOnlyList<string>>> ListContainersAsync(CancellationToken ct = default)
    {
        try
        {
            if (!Directory.Exists(_settings.LocalBasePath))
                return Task.FromResult(Result<IReadOnlyList<string>>.Success(
                    (IReadOnlyList<string>)Array.Empty<string>()));

            IReadOnlyList<string> names = Directory
                .GetDirectories(_settings.LocalBasePath)
                .Select(Path.GetFileName)
                .Where(n => n is not null)
                .Select(n => n!)
                .ToList()
                .AsReadOnly();

            return Task.FromResult(Result<IReadOnlyList<string>>.Success(names));
        }
        catch (Exception ex)
        {
            return Task.FromResult(Result<IReadOnlyList<string>>.Failure(
                Error.Internal($"List containers failed: {ex.Message}")));
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Resolves a container directory under <see cref="StorageSettings.LocalBasePath"/>.
    /// A container name must be a single path segment: no separators, no <c>.</c>/<c>..</c>,
    /// no characters invalid in file names. Prevents path traversal outside the base path.
    /// </summary>
    private bool TryResolveContainerPath(string containerName, out string path, out Error error)
    {
        path = string.Empty;
        if (!IsSafeSegment(containerName))
        {
            error = InvalidContainerName(containerName);
            return false;
        }

        var basePath = Path.GetFullPath(_settings.LocalBasePath);
        var candidate = Path.GetFullPath(Path.Combine(basePath, containerName));
        if (!IsStrictlyUnder(candidate, basePath))
        {
            error = InvalidContainerName(containerName);
            return false;
        }

        path = candidate;
        error = Error.None;
        return true;
    }

    /// <summary>
    /// Resolves a blob file path. A blob key is a <c>/</c>-separated relative path whose segments
    /// are all safe (see <see cref="IsSafeSegment"/>); backslashes, rooted keys, and keys that would
    /// collide with metadata sidecar files are rejected. The resolved path must stay inside the container.
    /// </summary>
    private bool TryResolveFilePath(string containerName, string blobKey, out string path, out Error error)
    {
        path = string.Empty;
        if (!TryResolveContainerPath(containerName, out var containerPath, out error))
            return false;

        var segments = blobKey.Split('/');
        if (blobKey.Contains('\\')
            || blobKey.EndsWith(MetaSuffix, StringComparison.OrdinalIgnoreCase)
            || !segments.All(IsSafeSegment))
        {
            error = InvalidBlobKey(blobKey);
            return false;
        }

        var candidate = Path.GetFullPath(Path.Combine([containerPath, .. segments]));
        if (!IsStrictlyUnder(candidate, containerPath))
        {
            error = InvalidBlobKey(blobKey);
            return false;
        }

        path = candidate;
        error = Error.None;
        return true;
    }

    private static readonly char[] InvalidSegmentChars =
        Path.GetInvalidFileNameChars().Union(['/', '\\']).ToArray();

    private static bool IsSafeSegment(string segment)
        => !string.IsNullOrWhiteSpace(segment)
           && segment != "."
           && segment != ".."
           && segment.Trim() == segment
           && segment.IndexOfAny(InvalidSegmentChars) < 0;

    private static bool IsStrictlyUnder(string candidate, string root)
    {
        var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return candidate.StartsWith(rootWithSeparator, comparison);
    }

    private static Error InvalidContainerName(string containerName)
        => Error.Validation("ContainerName", $"Container name '{containerName}' is not a valid single path segment.");

    private static Error InvalidBlobKey(string blobKey)
        => Error.Validation("BlobKey", $"Blob key '{blobKey}' is not a valid relative path inside the container.");

    private static string GetMetaFilePath(string filePath)
        => filePath + MetaSuffix;

    private static BlobSidecar? ReadSidecar(string filePath)
    {
        var metaPath = GetMetaFilePath(filePath);
        if (!File.Exists(metaPath)) return null;

        try
        {
            return JsonSerializer.Deserialize<BlobSidecar>(File.ReadAllText(metaPath));
        }
        catch
        {
            // Corrupt sidecar: fall back to defaults rather than failing the operation.
            return null;
        }
    }

    private static string ComputeETag(string filePath)
    {
        // Not a security use: the ETag is a change-detection identifier (S3-style MD5), not an integrity
        // guarantee against tampering. Do not replace it — existing ETags would all change.
        using var md5    = MD5.Create();
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(md5.ComputeHash(stream)).ToLowerInvariant();
    }

    private sealed record BlobSidecar(string ContentType, Dictionary<string, string> Metadata);
}
