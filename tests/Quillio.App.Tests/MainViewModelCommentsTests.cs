using System.IO;
using Quillio.App.Services;
using Quillio.App.ViewModels;
using Quillio.Core;

namespace Quillio.App.Tests;

/// <summary>
/// Testes de comentários em trechos, respostas em thread, reações com emoji, resolução e perfil local do autor.
/// </summary>
public sealed class MainViewModelCommentsTests : IDisposable
{
    private readonly TempPdfs _pdfs = new();
    private readonly List<MainViewModel> _viewModels = new();
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"quillio-profile-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        foreach (var vm in _viewModels) vm.Dispose();
        _pdfs.Dispose();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private UserProfileStore CreateProfileStore(string initialName = "Mayllon")
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.json");
        var store = new UserProfileStore(path);
        store.SaveDisplayName(initialName);
        return store;
    }

    private (MainViewModel Vm, EditableDocument Document) Open(string name, UserProfileStore? profileStore = null)
    {
        var path = _pdfs.Create(name, (400, 300));
        var document = EditableDocument.Open(path);
        var vm = new MainViewModel(userProfileStore: profileStore ?? CreateProfileStore());
        _viewModels.Add(vm);
        vm.AttachDocument(document);
        return (vm, document);
    }

    [Fact]
    public void UserProfileStore_PersistsAuthorIdAcrossDisplayNameChanges()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "profile.json");
        var store = new UserProfileStore(path);

        var first = store.Load();
        Assert.False(string.IsNullOrWhiteSpace(first.AuthorId));
        Assert.False(string.IsNullOrWhiteSpace(first.DisplayName));

        var updated = store.SaveDisplayName("Mayllon Veras");
        Assert.Equal(first.AuthorId, updated.AuthorId);
        Assert.Equal("Mayllon Veras", updated.DisplayName);

        var reloaded = new UserProfileStore(path).Load();
        Assert.Equal(first.AuthorId, reloaded.AuthorId);
        Assert.Equal("Mayllon Veras", reloaded.DisplayName);
    }

    [Fact]
    public async Task CommentTool_DragHighlight_OpensSidebarInEditMode_AndSavesThreadAndReactions()
    {
        var store = CreateProfileStore("Mayllon");
        var (vm, document) = Open("comentarios.pdf", store);
        vm.IsAnnotationMode = true;
        vm.SelectedTool = AnnotationTool.Comment;

        var ok = await vm.CommitHighlightDragAsync(0, 40, 60, 200, 80);
        Assert.True(ok);
        Assert.True(vm.IsAnnotationsSidebarOpen);

        var item = Assert.Single(vm.DocumentAnnotations);
        Assert.True(item.IsHighlight);
        Assert.True(item.IsEditingComment);
        Assert.Equal("Mayllon", item.Author);

        // Salva o comentário principal
        item.DraftCommentText = "Verificar fonte de dados";
        Assert.True(await vm.SaveHighlightCommentAsync(item));

        item = Assert.Single(vm.DocumentAnnotations);
        Assert.False(item.IsEditingComment);
        Assert.Equal("Verificar fonte de dados", item.PreviewText);
        Assert.Equal("Comentário", item.TypeLabel);

        // Responde na thread
        vm.BeginReplyHighlight(item);
        Assert.True(item.IsReplying);
        item.DraftReplyText = "Conferido e aprovado.";
        Assert.True(await vm.SaveHighlightReplyAsync(item));

        item = Assert.Single(vm.DocumentAnnotations);
        var reply = Assert.Single(item.Replies);
        Assert.Equal("Mayllon", reply.Author);
        Assert.Equal("Conferido e aprovado.", reply.Text);

        // Reage com emoji e verifica agrupamento + IsMine
        Assert.True(await vm.ToggleHighlightReactionAsync(item, "👍"));
        item = Assert.Single(vm.DocumentAnnotations);
        var reaction = Assert.Single(item.Reactions);
        Assert.Equal("👍", reaction.Emoji);
        Assert.Equal(1, reaction.Count);
        Assert.True(reaction.IsMine);
        Assert.Contains("Mayllon", reaction.Tooltip);

        // Trocar o nome de exibição no perfil mantém IsMine = true pelo AuthorId
        vm.BeginEditAuthorName();
        vm.DraftAuthorName = "Mayllon V.";
        vm.SaveAuthorName();
        Assert.Equal("Mayllon V.", vm.CurrentAuthorName);
        item = Assert.Single(vm.DocumentAnnotations);
        Assert.True(Assert.Single(item.Reactions).IsMine);

        // Marca como resolvido
        Assert.True(await vm.ToggleHighlightResolvedAsync(item));
        item = Assert.Single(vm.DocumentAnnotations);
        Assert.True(item.IsResolved);
        Assert.Equal("Reabrir", item.ResolveButtonLabel);

        // Confirma persistência no PDF do Core
        var savedHighlight = Assert.Single(document.GetHighlightAnnotations(0));
        Assert.Equal("Verificar fonte de dados", savedHighlight.Text);
        Assert.True(savedHighlight.IsResolved);
        Assert.Single(savedHighlight.Replies!);
        Assert.Single(savedHighlight.Reactions!);
    }

    [Fact]
    public async Task CreateHighlightFromAreaSelection_CreatesRectangularHighlightAndStartsComment()
    {
        var store = CreateProfileStore("Mayllon");
        var (vm, document) = Open("area-grafico.pdf", store);

        vm.UpdateAreaSelection(0, 50, 80, 120, 90, isDragging: false);
        vm.FinishAreaSelection();
        Assert.True(vm.HasAreaSelection);

        Assert.True(await vm.CreateHighlightFromAreaSelectionAsync(startComment: true));
        Assert.False(vm.HasAreaSelection);
        Assert.True(vm.IsAnnotationsSidebarOpen);

        var item = Assert.Single(vm.DocumentAnnotations);
        Assert.True(item.IsHighlight);
        Assert.True(item.IsEditingComment);
        Assert.Equal("Mayllon", item.Author);

        var saved = Assert.Single(document.GetHighlightAnnotations(0));
        Assert.Equal(50, saved.Left, 1);
        Assert.Equal(80, saved.Top, 1);
        Assert.Equal(120, saved.Width, 1);
        Assert.Equal(90, saved.Height, 1);
    }
}
