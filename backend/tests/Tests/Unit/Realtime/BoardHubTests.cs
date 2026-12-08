using System.Security.Claims;
using Contracts.Features.Boards;
using Contracts.Features.Boards.CheckAccess;
using Kaban.Realtime.Features.Boards;
using MassTransit;
using Microsoft.AspNetCore.SignalR;
using Moq;
using Xunit;

namespace Kaban.Tests.Unit.Realtime;

[Trait("Category", "Unit")]
public sealed class BoardHubTests
{
    [Theory]
    [InlineData(0, "17")]
    [InlineData(-1, "17")]
    [InlineData(8, null)]
    [InlineData(8, "wrong")]
    [InlineData(8, "0")]
    [InlineData(8, "-1")]
    [Trait("TestId", "UNIT-RT-001")]
    public async Task InvalidBoardOrActorIsRejectedBeforeMessaging(int boardId, string? userId)
    {
        var client = new Mock<IRequestClient<CheckBoardAccessRequest>>(MockBehavior.Strict);
        var groups = new Mock<IGroupManager>(MockBehavior.Strict);
        using var hub = new BoardHub(client.Object) { Context = Caller(userId, default), Groups = groups.Object };

        await Assert.ThrowsAsync<HubException>(() => hub.JoinBoard(boardId));

        client.VerifyNoOtherCalls();
        groups.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("TestId", "UNIT-RT-002")]
    public async Task WorkerDecisionControlsMembershipAndUsesConnectionCancellation(bool allowed)
    {
        using var cancellation = new CancellationTokenSource();
        var client = new Mock<IRequestClient<CheckBoardAccessRequest>>(MockBehavior.Strict);
        var groups = new Mock<IGroupManager>(MockBehavior.Strict);
        var decision = new CheckBoardAccessResult(allowed);
        client.Setup(x => x.GetResponse<CheckBoardAccessResult>(
                new CheckBoardAccessRequest(8, 17), cancellation.Token, It.IsAny<RequestTimeout>()))
            .ReturnsAsync(Mock.Of<Response<CheckBoardAccessResult>>(x => x.Message == decision));
        if (allowed)
            groups.Setup(x => x.AddToGroupAsync("client-1", "board:8", cancellation.Token)).Returns(Task.CompletedTask);
        using var hub = new BoardHub(client.Object) { Context = Caller("17", cancellation.Token), Groups = groups.Object };

        if (allowed)
            await hub.JoinBoard(8);
        else
            await Assert.ThrowsAsync<HubException>(() => hub.JoinBoard(8));

        client.VerifyAll();
        groups.VerifyAll();
        if (!allowed)
            groups.VerifyNoOtherCalls();
    }

    [Fact]
    [Trait("TestId", "UNIT-RT-003")]
    public async Task BoardChangedIsForwardedOnlyToTheBoardGroup()
    {
        var message = new BoardChanged(19);
        var context = Mock.Of<ConsumeContext<BoardChanged>>(x => x.Message == message);
        var receiver = new Mock<IBoardClient>(MockBehavior.Strict);
        var clients = new Mock<IHubClients<IBoardClient>>(MockBehavior.Strict);
        var hub = new Mock<IHubContext<BoardHub, IBoardClient>>(MockBehavior.Strict);
        receiver.Setup(x => x.BoardChanged(19)).Returns(Task.CompletedTask);
        clients.Setup(x => x.Group("board:19")).Returns(receiver.Object);
        hub.SetupGet(x => x.Clients).Returns(clients.Object);
        await new BoardChangedConsumer(hub.Object).Consume(context);
        receiver.VerifyAll();
        clients.VerifyAll();
        hub.VerifyAll();
    }

    private static HubCallerContext Caller(string? userId, CancellationToken cancellationToken)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            userId is null ? [] : [new Claim("user_id", userId)], "test"));
        return Mock.Of<HubCallerContext>(x => x.User == principal && x.ConnectionId == "client-1"
                                                                   && x.ConnectionAborted == cancellationToken);
    }
}
