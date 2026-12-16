using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using WatchTracker.Api.DTOs;
using WatchTracker.Api.Services;

namespace WatchTracker.Api.Tests;

public class BackgroundAiJobsTests
{
    [Fact]
    public async Task A_job_runs_then_finishes_with_its_result()
    {
        var release = new TaskCompletionSource<string>();
        var jobs = Create();

        var (job, started) = jobs.Start(7, "test", (_, _) => release.Task, message: "question");
        Assert.True(started);
        Assert.True(job.Running);
        Assert.Equal("question", job.Message);
        Assert.Null(jobs.Get(7, job.Id)!.Result);

        release.SetResult("answer");
        await jobs.Completion(job.Id)!;

        var done = jobs.Get(7, job.Id)!;
        Assert.False(done.Running);
        Assert.Null(done.Error);
        Assert.Null(done.Message);
        Assert.Equal("answer", done.Result);
        Assert.NotNull(done.FinishedAt);
    }

    [Fact]
    public async Task Only_the_owner_can_read_a_job()
    {
        var jobs = Create();
        var (job, _) = jobs.Start(7, "test", (_, _) => Task.FromResult(1));
        await jobs.Completion(job.Id)!;

        Assert.NotNull(jobs.Get(7, job.Id));
        Assert.Null(jobs.Get(8, job.Id));
    }

    [Fact]
    public async Task A_start_under_a_running_scope_returns_that_job_and_starts_nothing()
    {
        var release = new TaskCompletionSource();
        var jobs = Create();
        var runs = 0;

        var (first, _) = jobs.StartDiscardingResult(7, "test", (_, _) => { runs++; return release.Task; }, "s");
        var (second, started) = jobs.StartDiscardingResult(7, "test", (_, _) => { runs++; return Task.CompletedTask; }, "s");

        Assert.False(started);
        Assert.Equal(first.Id, second.Id);

        // Another user's scope of the same name is theirs alone.
        var (other, otherStarted) = jobs.StartDiscardingResult(8, "test", (_, _) => Task.CompletedTask, "s");
        Assert.True(otherStarted);
        await jobs.Completion(other.Id)!;

        release.SetResult();
        await jobs.Completion(first.Id)!;
        Assert.Equal(1, runs);

        var (third, restarted) = jobs.StartDiscardingResult(7, "test", (_, _) => Task.CompletedTask, "s");
        Assert.True(restarted);
        Assert.NotEqual(first.Id, third.Id);
        await jobs.Completion(third.Id)!;
    }

    [Fact]
    public async Task A_scope_lookup_reports_the_latest_job_without_its_result()
    {
        var jobs = Create();
        var (job, _) = jobs.Start(7, "test", (_, _) => Task.FromResult("big"), "s");
        await jobs.Completion(job.Id)!;

        var found = jobs.FindByScope(7, "s")!;
        Assert.Equal(job.Id, found.Id);
        Assert.Null(found.Result);
        Assert.Null(jobs.FindByScope(8, "s"));
    }

    [Fact]
    public async Task A_discarded_result_is_not_kept()
    {
        var jobs = Create();
        var (job, _) = jobs.StartDiscardingResult(7, "test", (_, _) => Task.FromResult("state"));
        await jobs.Completion(job.Id)!;

        Assert.Null(jobs.Get(7, job.Id)!.Result);
    }

    [Fact]
    public async Task A_rejection_keeps_its_user_facing_message()
    {
        var jobs = Create();
        var (job, _) = jobs.Start<int>(7, "test", (_, _) =>
            Task.FromException<int>(new InvalidOperationException("Set the Ollama URL.")));
        await jobs.Completion(job.Id)!;

        Assert.Equal("Set the Ollama URL.", jobs.Get(7, job.Id)!.Error);
    }

    [Fact]
    public async Task An_unreachable_service_is_named_without_leaking_its_address()
    {
        var jobs = Create();
        var (job, _) = jobs.Start<int>(7, "test", (_, _) =>
            Task.FromException<int>(new HttpRequestException("10.2.1.14 refused")));
        await jobs.Completion(job.Id)!;

        var error = jobs.Get(7, job.Id)!.Error!;
        Assert.Contains("could not be reached", error);
        Assert.DoesNotContain("10.2.1.14", error);
    }

    [Fact]
    public async Task An_unexpected_failure_does_not_leak_its_message()
    {
        var jobs = Create();
        var (job, _) = jobs.Start<int>(7, "test", (_, _) =>
            Task.FromException<int>(new NullReferenceException("secret detail")));
        await jobs.Completion(job.Id)!;

        var error = jobs.Get(7, job.Id)!.Error!;
        Assert.DoesNotContain("secret detail", error);
        Assert.Null(jobs.Get(7, job.Id)!.Result);
    }

    [Fact]
    public async Task The_owner_is_told_when_a_job_starts_and_when_it_finishes()
    {
        var notifier = new RecordingNotifier();
        var jobs = Create(notifier: notifier);

        var (job, _) = jobs.Start(7, "test", (_, _) => Task.FromResult(42));
        await jobs.Completion(job.Id)!;

        Assert.Collection(
            notifier.Sent,
            first => { Assert.Equal(7, first.UserId); Assert.True(first.Job.Running); },
            last =>
            {
                Assert.Equal(7, last.UserId);
                Assert.False(last.Job.Running);
                Assert.Equal(42, last.Job.Result);
            });
    }

    [Fact]
    public async Task A_failed_push_does_not_fail_the_job()
    {
        var jobs = Create(notifier: new RecordingNotifier { Fail = true });

        var (job, _) = jobs.Start(7, "test", (_, _) => Task.FromResult(1));
        await jobs.Completion(job.Id)!;

        Assert.Null(jobs.Get(7, job.Id)!.Error);
    }

    [Fact]
    public async Task The_job_gets_services_from_its_own_scope()
    {
        var jobs = Create(services => services.AddScoped<Marker>());

        var (job, _) = jobs.Start(7, "test", (provider, _) =>
            Task.FromResult(provider.GetRequiredService<Marker>()));
        await jobs.Completion(job.Id)!;

        Assert.IsType<Marker>(jobs.Get(7, job.Id)!.Result);
    }

    [Fact]
    public async Task Stopping_a_running_job_ends_it_with_a_stopped_error()
    {
        var notifier = new RecordingNotifier();
        var jobs = Create(notifier: notifier);

        var (job, _) = jobs.Start(7, "test", async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 1;
        }, scope: "only-one");
        var stopped = jobs.Stop(7, job.Id);
        await jobs.Completion(job.Id)!;

        Assert.NotNull(stopped);
        var finished = jobs.Get(7, job.Id)!;
        Assert.False(finished.Running);
        Assert.Equal(BackgroundAiJobs.StoppedMessage, finished.Error);
        Assert.Contains(notifier.Sent, s => !s.Job.Running && s.Job.Error == BackgroundAiJobs.StoppedMessage);
        // The slot is free again.
        Assert.True(jobs.Start(7, "test", (_, _) => Task.FromResult(2), scope: "only-one").Started);
    }

    [Fact]
    public async Task Only_the_owner_can_stop_a_job()
    {
        var jobs = Create();
        using var release = new CancellationTokenSource();
        var (job, _) = jobs.Start(7, "test", async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, release.Token);
            return 1;
        });

        Assert.Null(jobs.Stop(8, job.Id));
        Assert.Null(jobs.Stop(7, Guid.NewGuid()));
        Assert.True(jobs.Get(7, job.Id)!.Running);
        release.Cancel();
        await jobs.Completion(job.Id)!;
    }

    [Fact]
    public async Task Stopping_a_finished_job_changes_nothing()
    {
        var jobs = Create();
        var (job, _) = jobs.Start(7, "test", (_, _) => Task.FromResult("done"));
        await jobs.Completion(job.Id)!;

        Assert.NotNull(jobs.Stop(7, job.Id));
        var after = jobs.Get(7, job.Id)!;
        Assert.Null(after.Error);
        Assert.Equal("done", after.Result);
    }

    [Fact]
    public async Task A_slow_job_runs_to_the_end()
    {
        var jobs = Create();

        var (job, _) = jobs.Start(7, "test", async (_, ct) =>
        {
            await Task.Delay(200, ct);
            return "slow but done";
        });
        await jobs.Completion(job.Id)!;

        Assert.Equal("slow but done", jobs.Get(7, job.Id)!.Result);
    }

    internal static BackgroundAiJobs Create(
        Action<IServiceCollection>? configure = null,
        IAiJobNotifier? notifier = null)
    {
        var services = new ServiceCollection();
        configure?.Invoke(services);
        var provider = services.BuildServiceProvider();
        return new BackgroundAiJobs(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new StubLifetime(),
            notifier ?? new RecordingNotifier(),
            NullLogger<BackgroundAiJobs>.Instance);
    }

    private sealed class Marker;

    internal sealed class RecordingNotifier : IAiJobNotifier
    {
        private readonly Lock gate = new();
        public List<(int UserId, AiJobStatusDto Job)> Sent { get; } = [];
        public bool Fail { get; init; }

        public Task JobChangedAsync(int userId, AiJobStatusDto job)
        {
            if (Fail) throw new InvalidOperationException("hub down");
            lock (gate) Sent.Add((userId, job));
            return Task.CompletedTask;
        }
    }

    private sealed class StubLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}
