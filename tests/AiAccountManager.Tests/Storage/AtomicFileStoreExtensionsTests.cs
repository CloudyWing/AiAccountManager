using CloudyWing.AiAccountManager.Windows.Storage;
using CloudyWing.DesktopKit.Core;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Storage;

[TestFixture]
public sealed class AtomicFileStoreExtensionsTests {
    private const string FileName = "data.json";
    private string? dataRoot;
    private AtomicFileStore? store;

    private string FilePath => Path.Combine(
        dataRoot ?? throw new InvalidOperationException("Test data directory is not initialized."), FileName);

    private AtomicFileStore Store => store ?? throw new InvalidOperationException("File store is not initialized.");

    [SetUp]
    public void SetUp() {
        dataRoot = Path.Combine(Path.GetTempPath(), "AiAccountManager.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataRoot);
        store = new AtomicFileStore(dataRoot);
    }

    [TearDown]
    public void TearDown() {
        if (dataRoot is not null && Directory.Exists(dataRoot)) {
            Directory.Delete(dataRoot, recursive: true);
        }
    }

    [Test]
    public async Task SaveExpectedAsync_NewFile_Saves() {
        AtomicWriteResult result = await SaveAsync(null, "new"u8.ToArray());

        Assert.That(result.Status, Is.EqualTo(AtomicWriteStatus.Saved));
        Assert.That(await File.ReadAllBytesAsync(FilePath), Is.EqualTo("new"u8.ToArray()));
    }

    [Test]
    public async Task SaveExpectedAsync_NewFileAlreadyExists_ReturnsConflictAndPreservesContent() {
        await File.WriteAllBytesAsync(FilePath, "old"u8.ToArray());

        AtomicWriteResult result = await SaveAsync(null, "new"u8.ToArray());

        Assert.That(result.Status, Is.EqualTo(AtomicWriteStatus.Conflict));
        Assert.That(await File.ReadAllBytesAsync(FilePath), Is.EqualTo("old"u8.ToArray()));
    }

    [Test]
    public async Task SaveExpectedAsync_HashMismatch_ReturnsConflictAndPreservesContent() {
        await File.WriteAllBytesAsync(FilePath, "old"u8.ToArray());

        AtomicWriteResult result = await SaveAsync(AtomicFileStore.ComputeSha256("other"u8.ToArray()), "new"u8.ToArray());

        Assert.That(result.Status, Is.EqualTo(AtomicWriteStatus.Conflict));
        Assert.That(await File.ReadAllBytesAsync(FilePath), Is.EqualTo("old"u8.ToArray()));
    }

    [Test]
    public async Task SaveExpectedAsync_HashForMissingFile_ReturnsConflict() {
        AtomicWriteResult result = await SaveAsync(AtomicFileStore.ComputeSha256("old"u8.ToArray()), "new"u8.ToArray());

        Assert.That(result.Status, Is.EqualTo(AtomicWriteStatus.Conflict));
        Assert.That(File.Exists(FilePath), Is.False);
    }

    [Test]
    public async Task SaveExpectedAsync_ValidationFails_ThrowsAndWritesNothing() {
        await Assert.ThrowsAsync<InvalidDataException>(async () => await Store.SaveExpectedAsync(
            FileName, null, "new"u8.ToArray(), _ => false, CancellationToken.None
        ));

        Assert.That(File.Exists(FilePath), Is.False);
    }

    private Task<AtomicWriteResult> SaveAsync(string? expectedSha256, byte[] content) {
        return Store.SaveExpectedAsync(FileName, expectedSha256, content, _ => true, CancellationToken.None);
    }
}
