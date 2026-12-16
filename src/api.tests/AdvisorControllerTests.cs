using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WatchTracker.Api.Controllers;
using WatchTracker.Api.DTOs;
using WatchTracker.Api.Services;

namespace WatchTracker.Api.Tests;

public class AdvisorControllerTests
{
    [Fact]
    public async Task GetSession_returns_not_found_when_service_cannot_find_owned_session()
    {
        var controller = CreateController(new StubAdvisorService());

        var result = await controller.GetSession(42, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result.Result);
    }

    [Fact]
    public async Task SendMessage_returns_not_found_for_a_session_the_user_does_not_own()
    {
        var controller = CreateController(new StubAdvisorService());

        var result = await controller.SendMessage(
            42,
            new SendAdvisorMessageDto { Message = "Help me" },
            CancellationToken.None);

        Assert.IsType<NotFoundResult>(result.Result);
    }

    [Fact]
    public async Task SendMessage_rejects_a_blank_message_before_starting_anything()
    {
        var service = new StubAdvisorService { Session = Session(42) };
        var controller = CreateController(service);

        var result = await controller.SendMessage(
            42,
            new SendAdvisorMessageDto { Message = "   " },
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Equal(0, service.SendCalls);
    }

    [Fact]
    public async Task SendMessage_answers_at_once_and_the_reply_runs_in_the_background()
    {
        var service = new StubAdvisorService { Session = Session(42), Release = new TaskCompletionSource() };
        var jobs = Jobs(service);
        var controller = CreateController(service, jobs);

        var result = await controller.SendMessage(
            42,
            new SendAdvisorMessageDto { Message = " Help me " },
            CancellationToken.None);

        var accepted = Assert.IsType<AcceptedResult>(result.Result);
        var state = Assert.IsType<AdvisorChatStateDto>(accepted.Value);
        Assert.True(state.PendingReply!.Running);
        Assert.Equal("Help me", state.PendingReply.Message);

        service.Release.SetResult();
        await jobs.Completion(state.PendingReply!.Id)!;
        Assert.Equal("Help me", service.LastMessage);
        Assert.Equal(7, service.LastUserId);
    }

    [Fact]
    public async Task A_second_message_while_a_reply_is_running_is_a_conflict()
    {
        var service = new StubAdvisorService { Session = Session(42), Release = new TaskCompletionSource() };
        var jobs = Jobs(service);
        var controller = CreateController(service, jobs);
        var dto = new SendAdvisorMessageDto { Message = "Help me" };

        var first = await controller.SendMessage(42, dto, CancellationToken.None);
        var jobId = JobId(first);
        var second = await controller.SendMessage(42, dto, CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(second.Result);
        service.Release.SetResult();
        await jobs.Completion(jobId)!;
        Assert.Equal(1, service.SendCalls);
    }

    [Fact]
    public async Task A_generation_failure_is_reported_on_the_next_read()
    {
        var service = new StubAdvisorService
        {
            Session = Session(42),
            SendFailure = new InvalidOperationException("model failed")
        };
        var jobs = Jobs(service);
        var controller = CreateController(service, jobs);

        var sent = await controller.SendMessage(
            42,
            new SendAdvisorMessageDto { Message = "Help me" },
            CancellationToken.None);
        await jobs.Completion(JobId(sent))!;

        var read = await controller.GetSession(42, CancellationToken.None);
        var state = Assert.IsType<AdvisorChatStateDto>(Assert.IsType<OkObjectResult>(read.Result).Value);
        Assert.False(state.PendingReply!.Running);
        Assert.Equal("model failed", state.PendingReply.Error);
    }

    private static Guid JobId(ActionResult<AdvisorChatStateDto> result) =>
        Assert.IsType<AdvisorChatStateDto>(Assert.IsType<AcceptedResult>(result.Result).Value)
            .PendingReply!.Id;

    private static AdvisorChatStateDto Session(int id) => new()
    {
        Configured = true,
        Session = new AdvisorSessionDto { Id = id }
    };

    private static BackgroundAiJobs Jobs(ICollectionAdvisorService service) =>
        BackgroundAiJobsTests.Create(services => services.AddSingleton(service));

    private static AdvisorController CreateController(
        ICollectionAdvisorService service,
        BackgroundAiJobs? jobs = null)
    {
        var controller = new AdvisorController(
            service,
            jobs ?? Jobs(service),
            NullLogger<AdvisorController>.Instance);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(
                    new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, "7")],
                        "Test"))
            }
        };
        return controller;
    }

    private sealed class StubAdvisorService : ICollectionAdvisorService
    {
        public Exception? SendFailure { get; set; }
        public AdvisorChatStateDto? Session { get; set; }
        public TaskCompletionSource? Release { get; set; }
        public int SendCalls { get; private set; }
        public string? LastMessage { get; private set; }
        public int? LastUserId { get; private set; }

        public Task<AdvisorChatStateDto> GetCurrentStateAsync(
            int userId,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AdvisorChatStateDto?> GetStateAsync(
            int sessionId,
            int userId,
            CancellationToken ct = default) =>
            Task.FromResult(sessionId == Session?.Session.Id ? Session : null);

        public Task<AdvisorChatStateDto> StartNewSessionAsync(
            int userId,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AdvisorChatStateDto?> SendMessageAsync(
            int sessionId,
            int userId,
            SendAdvisorMessageDto dto,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AdvisorReplyStart?> BeginReplyAsync(
            int sessionId,
            int userId,
            SendAdvisorMessageDto dto,
            CancellationToken ct = default)
        {
            if (sessionId != Session?.Session.Id) return Task.FromResult<AdvisorReplyStart?>(null);
            if (string.IsNullOrWhiteSpace(dto.Message))
                throw new InvalidOperationException("Type a message before sending.");
            LastMessage = dto.Message.Trim();
            return Task.FromResult<AdvisorReplyStart?>(new AdvisorReplyStart(99, Session));
        }

        public Task CompleteReplyAsync(int replyId, int userId, CancellationToken ct = default)
        {
            SendCalls++;
            LastUserId = userId;
            if (SendFailure is not null) return Task.FromException(SendFailure);
            return Release?.Task ?? Task.CompletedTask;
        }

        public Task<AdvisorRecommendationFeedbackDto?> SaveFeedbackAsync(
            int messageId,
            int userId,
            SaveAdvisorFeedbackDto dto,
            CancellationToken ct = default) =>
            Task.FromResult<AdvisorRecommendationFeedbackDto?>(null);

        public Task<bool> RemoveFeedbackAsync(
            int feedbackId,
            int userId,
            CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<AdvisorWishlistActionResultDto?> AddToWishlistAsync(
            int messageId,
            int userId,
            AdvisorRecommendationActionDto dto,
            CancellationToken ct = default) =>
            Task.FromResult<AdvisorWishlistActionResultDto?>(null);
    }
}
