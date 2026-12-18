using System.Text;

namespace StangaNetLib.Storage.Tests;

/// <summary>
/// Regression tests: container names and blob keys must never resolve outside
/// <see cref="StorageSettings.LocalBasePath"/> (path traversal).
/// </summary>
public sealed class LocalPathTraversalTests : IDisposable
{
    private readonly string _sandbox;
    private readonly string _basePath;
    private readonly string _outsideFile;
    private readonly LocalStorageProvider _provider;

    public LocalPathTraversalTests()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), $"storage-traversal-{Guid.NewGuid():N}");
        _basePath = Path.Combine(_sandbox, "base");
        Directory.CreateDirectory(_basePath);

        // A file outside the base path that an attacker would try to read, overwrite, or delete.
        _outsideFile = Path.Combine(_sandbox, "secret.txt");
        File.WriteAllText(_outsideFile, "outside");

        _provider = new LocalStorageProvider(Options.Create(new StorageSettings
        {
            LocalBasePath = _basePath,
            LocalBaseUrl = "http://localhost/storage",
        }));
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandbox))
            Directory.Delete(_sandbox, recursive: true);
    }

    private static MemoryStream ToStream(string text) => new(Encoding.UTF8.GetBytes(text));

    public static TheoryData<string> TraversalKeys => new()
    {
        "../secret.txt",
        "../../secret.txt",
        "a/../../secret.txt",
        "a/../../../secret.txt",
        "./x",
        "a/./b",
        "/rooted",
        "a//b",
        "..\\secret.txt",
        "a\\..\\..\\secret.txt",
        " leading-space",
        "trailing-space ",
        "photo.jpg.storagemeta",
    };

    public static TheoryData<string> TraversalContainers => new()
    {
        "..",
        ".",
        "../base-sibling",
        "a/b",
        "a\\b",
        " padded ",
    };

    [Theory]
    [MemberData(nameof(TraversalKeys))]
    public async Task Upload_TraversalKey_IsRejected_AndWritesNothingOutside(string key)
    {
        using var stream = ToStream("pwned");

        var result = await _provider.UploadAsync("c", key, stream, "text/plain");

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Validation.BlobKey");
        File.ReadAllText(_outsideFile).Should().Be("outside");
        Directory.GetFiles(_sandbox, "*", SearchOption.AllDirectories).Should().Equal(_outsideFile);
    }

    [Theory]
    [MemberData(nameof(TraversalKeys))]
    public async Task Download_TraversalKey_IsRejected(string key)
    {
        var result = await _provider.DownloadAsync("c", key);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Validation.BlobKey");
    }

    [Theory]
    [MemberData(nameof(TraversalKeys))]
    public async Task Delete_TraversalKey_IsRejected_AndKeepsOutsideFile(string key)
    {
        var result = await _provider.DeleteAsync("c", key);

        result.IsFailure.Should().BeTrue();
        File.Exists(_outsideFile).Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(TraversalKeys))]
    public async Task Exists_TraversalKey_IsFalse(string key)
    {
        (await _provider.ExistsAsync("c", key)).Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(TraversalKeys))]
    public async Task GetMetadata_TraversalKey_IsRejected(string key)
    {
        (await _provider.GetMetadataAsync("c", key)).Error.Code.Should().Be("Validation.BlobKey");
    }

    [Theory]
    [MemberData(nameof(TraversalKeys))]
    public async Task PresignedUrls_TraversalKey_AreRejected(string key)
    {
        (await _provider.GenerateUploadUrlAsync("c", key, TimeSpan.FromMinutes(5))).IsFailure.Should().BeTrue();
        (await _provider.GenerateDownloadUrlAsync("c", key, TimeSpan.FromMinutes(5))).IsFailure.Should().BeTrue();
    }

    [Fact]
    public async Task Copy_ToTraversalDestination_IsRejected_AndDoesNotOverwrite()
    {
        using var stream = ToStream("legit");
        await _provider.UploadAsync("c", "ok.txt", stream, "text/plain");

        var result = await _provider.CopyAsync("c", "ok.txt", "c", "../../secret.txt");

        result.IsFailure.Should().BeTrue();
        File.ReadAllText(_outsideFile).Should().Be("outside");
    }

    [Fact]
    public async Task Copy_FromTraversalSource_IsRejected()
    {
        var result = await _provider.CopyAsync("c", "../../secret.txt", "c", "stolen.txt");

        result.IsFailure.Should().BeTrue();
        (await _provider.ExistsAsync("c", "stolen.txt")).Should().BeFalse();
    }

    [Fact]
    public async Task Move_FromTraversalSource_IsRejected_AndKeepsOutsideFile()
    {
        var result = await _provider.MoveAsync("c", "../../secret.txt", "c", "moved.txt");

        result.IsFailure.Should().BeTrue();
        File.Exists(_outsideFile).Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(TraversalContainers))]
    public async Task BlobOperations_TraversalContainer_AreRejected(string container)
    {
        using var stream = ToStream("x");

        (await _provider.UploadAsync(container, "k.txt", stream, "text/plain")).Error.Code
            .Should().Be("Validation.ContainerName");
        (await _provider.DownloadAsync(container, "k.txt")).Error.Code.Should().Be("Validation.ContainerName");
        (await _provider.ListBlobsAsync(container)).Error.Code.Should().Be("Validation.ContainerName");
        (await _provider.ExistsAsync(container, "k.txt")).Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(TraversalContainers))]
    public async Task ContainerOperations_TraversalContainer_AreRejected(string container)
    {
        (await _provider.CreateContainerAsync(container)).Error.Code.Should().Be("Validation.ContainerName");
        (await _provider.ContainerExistsAsync(container)).Should().BeFalse();
    }

    [Fact]
    public async Task DeleteContainer_DotDot_IsRejected_AndKeepsBaseAndOutsideFiles()
    {
        var result = await _provider.DeleteContainerAsync("..");

        result.IsFailure.Should().BeTrue();
        Directory.Exists(_basePath).Should().BeTrue();
        File.Exists(_outsideFile).Should().BeTrue();
    }

    [Fact]
    public async Task DeleteContainer_Dot_IsRejected_AndKeepsBase()
    {
        using var stream = ToStream("x");
        await _provider.UploadAsync("keep", "k.txt", stream, "text/plain");

        var result = await _provider.DeleteContainerAsync(".");

        result.IsFailure.Should().BeTrue();
        (await _provider.ExistsAsync("keep", "k.txt")).Should().BeTrue();
    }

    [Theory]
    [InlineData("file.txt")]
    [InlineData("images/2024/photo.jpg")]
    [InlineData("dots.in.name.v2.tar.gz")]
    [InlineData("..hidden-but-not-traversal")]
    [InlineData("a/b/c/d/e.bin")]
    public async Task LegitimateKeys_StillRoundTrip(string key)
    {
        using var stream = ToStream("content");

        (await _provider.UploadAsync("c", key, stream, "text/plain")).IsSuccess.Should().BeTrue();

        var download = await _provider.DownloadAsync("c", key);
        download.IsSuccess.Should().BeTrue();
        await using (download.Value!.Content)
        {
            using var reader = new StreamReader(download.Value.Content);
            (await reader.ReadToEndAsync()).Should().Be("content");
        }

        var list = await _provider.ListBlobsAsync("c");
        list.Value!.Select(b => b.BlobKey).Should().Contain(key);
    }
}
