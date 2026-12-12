using Quillio.App.Services;

namespace Quillio.App.Tests;

public sealed class SingleInstanceServiceTests
{
    [Fact]
    public void FirstInstanceIsPrimary_AndSecondInstanceIsNotPrimary()
    {
        var channel = "test-" + Guid.NewGuid().ToString("N");
        using var primary = new SingleInstanceService(channel);
        using var secondary = new SingleInstanceService(channel);

        Assert.True(primary.IsPrimary);
        Assert.False(secondary.IsPrimary);
    }

    [Fact]
    public async Task SecondaryInstance_ForwardsFilePathToPrimary()
    {
        var channel = "test-" + Guid.NewGuid().ToString("N");
        using var primary = new SingleInstanceService(channel);
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.StartListening(msg => received.TrySetResult(msg));

        using var secondary = new SingleInstanceService(channel);
        Assert.False(secondary.IsPrimary);

        const string expectedPath = @"C:\Documentos\Relatório Final (2026).pdf";
        var sent = await secondary.SendToPrimaryAsync(expectedPath);

        Assert.True(sent);
        Assert.Equal(expectedPath, await received.Task.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task SecondaryInstance_WithNoFile_SendsEmptyMessageToFocusPrimary()
    {
        var channel = "test-" + Guid.NewGuid().ToString("N");
        using var primary = new SingleInstanceService(channel);
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.StartListening(msg => received.TrySetResult(msg));

        using var secondary = new SingleInstanceService(channel);
        var sent = await secondary.SendToPrimaryAsync(null);

        Assert.True(sent);
        Assert.Equal(string.Empty, await received.Task.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public void AfterDisposingPrimary_NextInstanceBecomesPrimary()
    {
        var channel = "test-" + Guid.NewGuid().ToString("N");
        var first = new SingleInstanceService(channel);
        Assert.True(first.IsPrimary);
        first.Dispose();

        using var next = new SingleInstanceService(channel);
        Assert.True(next.IsPrimary);
    }
}
