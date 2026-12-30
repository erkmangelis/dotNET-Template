using Microsoft.Extensions.DependencyInjection;

namespace Acme.Notes.Api.IntegrationTests;

public sealed class JobIdempotencyTests(ApiFactory api)
{
    [Fact]
    public async Task A_run_that_throws_leaves_the_key_free_so_a_retry_runs_the_work()
    {
        var key = Guid.NewGuid().ToString();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunOnceAsync(key, _ => throw new InvalidOperationException("Broken on purpose.")));
        var retried = await RunOnceAsync(key, _ => Task.CompletedTask);
        var repeated = await RunOnceAsync(key, _ => Task.CompletedTask);

        Assert.True(retried);
        Assert.False(repeated);
    }

    private async Task<bool> RunOnceAsync(string key, Func<CancellationToken, Task> work)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<JobIdempotency>().RunOnceAsync("test", key, work, TestContext.Current.CancellationToken);
    }
}
