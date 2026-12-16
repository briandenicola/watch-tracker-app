using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using WatchTracker.Api.Services;

namespace WatchTracker.Api.Tests;

public class BackgroundAiJobsTests
{
    [Fact]
    public async Task A_job_reports_running_then_finishes_without_an_error()
    {
        var release = new TaskCompletionSource();
        var jobs = Create();

        Assert.True(jobs.TryStart("k", "test", (_, _) => release.Task, "question"));
        var running = jobs.Get("k");
        Assert.True(running!.Running);
        Assert.Equal("question", running.Message);

        release.SetResult();
        await jobs.Completion("k")!;

        var done = jobs.Get("k");
        Assert.False(done!.Running);
        Assert.Null(done.Error);
        Assert.Null(done.Message);
        Assert.NotNull(done.FinishedAt);
    }

    [Fact]
    public async Task A_second_start_is_refused_while_the_first_is_running()
    {
        var release = new TaskCompletionSource();
        var jobs = Create();
        var runs = 0;

        Assert.True(jobs.TryStart("k", "test", (_, _) => { runs++; return release.Task; }));
        Assert.False(jobs.TryStart("k", "test", (_, _) => { runs++; return Task.CompletedTask; }));

        release.SetResult();
        await jobs.Completion("k")!;
        Assert.Equal(1, runs);

        // Once finished, the same key can run again.
        Assert.True(jobs.TryStart("k", "test", (_, _) => Task.CompletedTask));
        await jobs.Completion("k")!;
    }

    [Fact]
    public async Task A_rejection_keeps_its_user_facing_message()
    {
        var jobs = Create();

        jobs.TryStart("k", "test", (_, _) =>
            Task.FromException(new InvalidOperationException("Set the Ollama URL.")));
        await jobs.Completion("k")!;

        Assert.Equal("Set the Ollama URL.", jobs.Get("k")!.Error);
    }

    [Fact]
    public async Task An_unexpected_failure_does_not_leak_its_message()
    {
        var jobs = Create();

        jobs.TryStart("k", "test", (_, _) =>
            Task.FromException(new HttpRequestException("10.2.1.14 refused")));
        await jobs.Completion("k")!;

        var error = jobs.Get("k")!.Error;
        Assert.NotNull(error);
        Assert.DoesNotContain("10.2.1.14", error);
    }

    [Fact]
    public async Task The_job_gets_services_from_its_own_scope()
    {
        var jobs = Create(services => services.AddScoped<Marker>());
        Marker? seen = null;

        jobs.TryStart("k", "test", (provider, _) =>
        {
            seen = provider.GetRequiredService<Marker>();
            return Task.CompletedTask;
        });
        await jobs.Completion("k")!;

        Assert.NotNull(seen);
    }

    [Fact]
    public void An_unknown_key_has_no_status() =>
        Assert.Null(Create().Get("missing"));

    internal static BackgroundAiJobs Create(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        configure?.Invoke(services);
        var provider = services.BuildServiceProvider();
        return new BackgroundAiJobs(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new StubLifetime(),
            NullLogger<BackgroundAiJobs>.Instance);
    }

    private sealed class Marker;

    private sealed class StubLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}
