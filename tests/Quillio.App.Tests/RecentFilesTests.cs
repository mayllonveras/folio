using System.IO;
using Quillio.App.Services;
using Quillio.App.ViewModels;
using Quillio.Core;

namespace Quillio.App.Tests;

public sealed class RecentFilesTests : IDisposable
{
    private readonly TempPdfs _pdfs = new();
    private readonly string _storeDir = Path.Combine(Path.GetTempPath(), "quillio-recent-tests-" + Guid.NewGuid().ToString("N"));
    private readonly List<MainViewModel> _viewModels = new();

    public RecentFilesTests() => Directory.CreateDirectory(_storeDir);

    public void Dispose()
    {
        foreach (var vm in _viewModels) vm.Dispose();
        _pdfs.Dispose();
        try { Directory.Delete(_storeDir, recursive: true); } catch (IOException) { }
    }

    private RecentFilesStore CreateStore(int maxItems = RecentFilesStore.DefaultMaxItems)
        => new(Path.Combine(_storeDir, "recent-files.json"), maxItems);

    private MainViewModel CreateViewModel(RecentFilesStore store)
    {
        var vm = new MainViewModel(store);
        _viewModels.Add(vm);
        return vm;
    }

    [Fact]
    public void Store_WhenFileDoesNotExistOrIsCorrupt_ReturnsEmpty()
    {
        var path = Path.Combine(_storeDir, "corrupt.json");
        var store = new RecentFilesStore(path);

        Assert.Empty(store.Load());

        File.WriteAllText(path, "{ invalid json");
        Assert.Empty(store.Load());
    }

    [Fact]
    public void Store_CopyLegacyFileIfMissing_BringsOldListOnlyWhenNewOneDoesNotExist()
    {
        var legacy = Path.Combine(_storeDir, "Folio", "recent-files.json");
        var current = Path.Combine(_storeDir, "Quillio", "recent-files.json");
        var a = _pdfs.CreateDistinct("a.pdf", 1);
        new RecentFilesStore(legacy).Record(a);

        RecentFilesStore.CopyLegacyFileIfMissing(legacy, current);
        Assert.Equal(new[] { Path.GetFullPath(a) }, new RecentFilesStore(current).Load().Select(e => e.FilePath));

        // Com a lista nova já existente, a antiga não a sobrescreve.
        var b = _pdfs.CreateDistinct("b.pdf", 1);
        new RecentFilesStore(legacy).Record(b);
        RecentFilesStore.CopyLegacyFileIfMissing(legacy, current);
        Assert.Equal(new[] { Path.GetFullPath(a) }, new RecentFilesStore(current).Load().Select(e => e.FilePath));
    }

    [Fact]
    public void Store_Record_MovesDuplicateToTopAndRespectsLimit()
    {
        var store = CreateStore(maxItems: 2);
        var a = _pdfs.CreateDistinct("a.pdf", 1);
        var b = _pdfs.CreateDistinct("b.pdf", 1);
        var c = _pdfs.CreateDistinct("c.pdf", 1);

        store.Record(a);
        store.Record(b);
        store.Record(a); // volta para o topo sem duplicar

        var entries = store.Load();
        Assert.Equal(2, entries.Count);
        Assert.Equal(Path.GetFullPath(a), entries[0].FilePath);
        Assert.Equal(Path.GetFullPath(b), entries[1].FilePath);

        store.Record(c);
        entries = store.Load();
        Assert.Equal(2, entries.Count);
        Assert.Equal(Path.GetFullPath(c), entries[0].FilePath);
        Assert.Equal(Path.GetFullPath(a), entries[1].FilePath);
    }

    [Fact]
    public void Store_Load_IgnoresDeletedFiles()
    {
        var store = CreateStore();
        var existing = _pdfs.CreateDistinct("existing.pdf", 1);
        var deleted = _pdfs.CreateDistinct("deleted.pdf", 1);

        store.Record(deleted);
        store.Record(existing);
        File.Delete(deleted);

        var entries = store.Load();
        Assert.Single(entries);
        Assert.Equal(Path.GetFullPath(existing), entries[0].FilePath);
    }

    [Fact]
    public void ViewModel_LoadsRecentsOnStartup_AndRecordsOnAttach()
    {
        var store = CreateStore();
        var first = _pdfs.CreateDistinct("first.pdf", 2);
        var second = _pdfs.CreateDistinct("second.pdf", 1);
        store.Record(first);

        var vm = CreateViewModel(store);
        Assert.True(vm.HasRecentFiles);
        Assert.Single(vm.RecentFiles);
        Assert.Equal("first.pdf", vm.RecentFiles[0].FileName);

        vm.AttachDocument(EditableDocument.Open(second));
        Assert.Equal(2, vm.RecentFiles.Count);
        Assert.Equal("second.pdf", vm.RecentFiles[0].FileName);
        Assert.Equal("first.pdf", vm.RecentFiles[1].FileName);
    }

    [Fact]
    public void ViewModel_RemoveAndClearCommands_UpdateListAndStore()
    {
        var store = CreateStore();
        var a = _pdfs.CreateDistinct("a.pdf", 1);
        var b = _pdfs.CreateDistinct("b.pdf", 1);
        store.Record(a);
        store.Record(b);

        var vm = CreateViewModel(store);
        Assert.Equal(2, vm.RecentFiles.Count);

        vm.RemoveRecentCommand.Execute(vm.RecentFiles[0]);
        Assert.Single(vm.RecentFiles);
        Assert.Equal("a.pdf", vm.RecentFiles[0].FileName);
        Assert.Single(store.Load());

        vm.ClearRecentFilesCommand.Execute(null);
        Assert.Empty(vm.RecentFiles);
        Assert.False(vm.HasRecentFiles);
        Assert.Empty(store.Load());
    }

    [Fact]
    public async Task ViewModel_OpeningDeletedRecentFile_RemovesItAndReportsError()
    {
        var store = CreateStore();
        var path = _pdfs.CreateDistinct("gone.pdf", 1);
        store.Record(path);

        var vm = CreateViewModel(store);
        string? error = null;
        vm.ErrorOccurred += msg => error = msg;

        File.Delete(path);
        await vm.OpenAsync(path);

        Assert.NotNull(error);
        Assert.Empty(vm.RecentFiles);
        Assert.False(vm.HasRecentFiles);
        Assert.Empty(store.Load());
    }

    [Fact]
    public async Task RecentFileViewModel_WhenFileIsUnreadable_CompletesWithoutThumbnail()
    {
        var badPath = Path.Combine(_storeDir, "invalid.pdf");
        await File.WriteAllTextAsync(badPath, "not a pdf");

        var item = new RecentFileViewModel(badPath);
        await item.LoadThumbnailAsync(dpiScale: 1.0);

        Assert.False(item.HasThumbnail);
        Assert.Null(item.Thumbnail);
    }
}
