namespace Acme.Notes.Analyzers.Tests;

public sealed class RuleTests
{
    [Fact]
    public async Task Reading_the_clock_directly_is_reported()
    {
        const string Source = """
            using System;
            class C
            {
                DateTimeOffset A() => DateTimeOffset.UtcNow;
                DateTime B() => DateTime.Now;
                DateTimeOffset C1(TimeProvider time) => time.GetUtcNow();
            }
            """;

        var diagnostics = await Check.DiagnosticsAsync(new TimeProviderAnalyzer(), Source);

        Assert.Equal([("EK0001", "DateTimeOffset.UtcNow"), ("EK0001", "DateTime.Now")], diagnostics);
    }

    [Fact]
    public async Task Blocking_on_a_task_is_reported()
    {
        const string Source = """
            using System.Threading;
            using System.Threading.Tasks;
            class C
            {
                int A(Task<int> task) => task.Result;
                void B(Task task) => task.Wait();
                int C1(Task<int> task) => task.GetAwaiter().GetResult();
                void D(SemaphoreSlim gate) => gate.Wait();
                async Task<int> E(Task<int> task) => await task;
            }
            """;

        var diagnostics = await Check.DiagnosticsAsync(new BlockingAnalyzer(), Source);

        Assert.Equal(["EK0002", "EK0002", "EK0002"], diagnostics.Select(diagnostic => diagnostic.Id));
        Assert.Equal(["task.Result", "task.Wait()", "task.GetAwaiter().GetResult()"], diagnostics.Select(diagnostic => diagnostic.Text));
    }

    [Fact]
    public async Task An_async_void_method_is_reported_but_an_event_handler_is_not()
    {
        const string Source = """
            using System;
            using System.Threading.Tasks;
            class C
            {
                async void Run() => await Task.Delay(1);
                async void OnClick(object sender, EventArgs e) => await Task.Delay(1);
                async Task RunAsync() => await Task.Delay(1);
            }
            """;

        var diagnostics = await Check.DiagnosticsAsync(new AsyncVoidAnalyzer(), Source);

        Assert.Equal([("EK0003", "Run")], diagnostics);
    }

    [Fact]
    public async Task The_async_void_fix_returns_Task()
    {
        const string Source = """
            using System.Threading.Tasks;
            class C
            {
                async void Run() => await Task.Delay(1);
            }
            """;

        var fixedSource = await Check.FixAsync(new AsyncVoidAnalyzer(), new AsyncVoidCodeFix(), Source);

        Assert.Contains("async Task Run()", fixedSource, StringComparison.Ordinal);
    }
}
