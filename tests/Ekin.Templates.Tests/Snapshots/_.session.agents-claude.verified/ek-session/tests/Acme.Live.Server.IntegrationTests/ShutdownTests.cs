using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Acme.Live.Server.IntegrationTests;

public sealed class ShutdownTests(ServerFactory factory)
{
    [Fact]
    public async Task Stopping_tells_clients_when_to_come_back_and_refuses_new_ones()
    {
        // A server of its own, since this one is stopped.
        await using var own = factory.WithWebHostBuilder(_ => { });
        await using var client = await ServerFactory.ConnectAsync(own);
        await client.ReceiveAsync("welcome");

        var stopping = own.Services.GetRequiredService<IHostApplicationLifetime>();
        var drain = own.Services.GetRequiredService<DrainState>();
        var stop = Task.Run(stopping.StopApplication, TestContext.Current.CancellationToken);

        Assert.Equal(5, (await client.ReceiveAsync("server-closing")).GetProperty("retryAfterSeconds").GetInt32());
        Assert.Equal(1012, await client.ClosedAsync());
        Assert.True(drain.IsDraining);
        await stop;
    }
}
