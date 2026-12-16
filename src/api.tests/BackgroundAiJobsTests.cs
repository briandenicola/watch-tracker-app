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
    public async Task A_job_past_its_time_limit_is_stopped_and_says_which_limit()
    {
        var jobs = Create(timeLimit: TimeSpan.FromMilliseconds(50));

        var (job, _) = jobs.Start(7, "test", async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 1;
        });
        await jobs.Completion(job.Id)!;

        var error = jobs.Get(7, job.Id)!.Error!;
        Assert.Contains("AI time limit", error);
        Assert.Contains("AiTimeLimitMinutes", error);
    }

    [Fact]
    public async Task A_job_inside_its_time_limit_is_left_alone()
    {
        var jobs = Create(timeLimit: TimeSpan.FromSeconds(30));

        var (job, _) = jobs.Start(7, "test", async (_, ct) =>
        {
            await Task.Delay(50, ct);
            return "done";
        });
        await jobs.Completion(job.Id)!;

        Assert.Equal("done", jobs.Get(7, job.Id)!.Result);
    }

    [Theory]
    [InlineData("3", 3)]
    [InlineData("500", 60)]
    public async Task A_set_time_limit_is_used_up_to_the_maximum(string stored, int expectedMinutes) =>
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), await AiTimeLimit.ReadAsync(new StubSettings(stored)));

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("soon")]
    public async Task By_default_there_is_no_time_limit(string? stored) =>
        Assert.Null(await AiTimeLimit.ReadAsync(new StubSettings(stored)));

    [Fact]
    public async Task With_no_limit_a_slow_job_runs_to_the_end()
    {
        // No override and no settings service: the default, which is no limit.
        var jobs = Create();

        var (job, _) = jobs.Start(7, "test", async (_, ct) =>
        {
            await Task.Delay(200, ct);
            return "slow but done";
        });
        await jobs.Completion(job.Id)!;

        Assert.Equal("slow but done", jobs.Get(7, job.Id)!.Result);
    }

    [Fact]
    public void The_http_backstop_sits_above_the_largest_limit() =>
        Assert.True(AiTimeLimit.Backstop > TimeSpan.FromMinutes(AiTimeLimit.MaxMinutes));

    private sealed class StubSettings(string? aiTimeLimit) : IAppSettingsService
    {
        public Task<string> GetAsync(string key, string defaultValue = "") =>
            Task.FromResult(defaultValue);

        public Task<int> GetIntAsync(string key, int defaultValue) =>
            Task.FromResult(
                key == AppSettingsService.Keys.AiTimeLimitMinutes && int.TryParse(aiTimeLimit, out var value)
                    ? value
                    : defaultValue);

        public Task SetAsync(string key, string value) => Task.CompletedTask;
        public Task<Dictionary<string, string>> GetAllAsync() => Task.FromResult(new Dictionary<string, string>());
    }

    internal static BackgroundAiJobs Create(
        Action<IServiceCollection>? configure = null,
        IAiJobNotifier? notifier = null,
        TimeSpan? timeLimit = null)
    {
        var services = new ServiceCollection();
        configure?.Invoke(services);
        var provider = services.BuildServiceProvider();
        return new BackgroundAiJobs(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new StubLifetime(),
            notifier ?? new RecordingNotifier(),
            NullLogger<BackgroundAiJobs>.Instance)
        {
            TimeLimitOverride = timeLimit
        };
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
