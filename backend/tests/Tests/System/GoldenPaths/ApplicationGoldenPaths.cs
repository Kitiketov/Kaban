using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Kaban.Api.Features.Auth.Application.DTO;
using Kaban.Api.Features.Boards.Application.DTO;
using Kaban.Api.Features.Projects.Application.DTO;
using Kaban.Api.Features.Tasks.Application.DTO;
using Kaban.Api.Features.Teams.Application.DTO;
using Kaban.Api.Features.Users.Application.DTO;
using Kaban.Tests.Infrastructure.Fixtures;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Xunit;

namespace Kaban.Tests.System.GoldenPaths;

[Trait("Category", "System")]
[Collection("RabbitMQ host")]
public sealed class ApplicationGoldenPaths : IAsyncLifetime
{
    private const string Password = "Only-for-local-tests-63!";
    private static int _requestId;
    private readonly KabanSystem _system = new();

    public Task InitializeAsync() => _system.InitializeAsync();
    public Task DisposeAsync() => _system.DisposeAsync().AsTask();

    [ExternalServicesFact]
    [Trait("Flow", "Golden")]
    [Trait("TestId", "GP-001")]
    public async Task Global_WorkFlowsFromRegistrationToDone()
    {
        using var owner = _system.CreateClient();
        var (user, _) = await RegisterAndLogin(owner);
        var team = await CreateTeam(owner);
        var project = await CreateProject(owner, team.Id);
        Assert.Equal(team.Id, project.TeamId);
        var board = await CreateBoard(owner, project.Id);
        Assert.Equal(project.Id, board.ProjectId);
        var todo = await AddColumn(owner, board.Id, "To do");
        var done = await AddColumn(owner, board.Id, "Done");
        var task = await CreateTask(owner, board.Id, todo.Id, "Release", user.Id);
        var remaining = await CreateTask(owner, board.Id, todo.Id, "Follow up");
        Assert.Equal(user.Id, task.UserId);
        Assert.NotEqual(task.Id, remaining.Id);

        var moved = await MoveTask(owner, task.Id, done.Id);
        var snapshot = await Board(owner, board.Id);
        Assert.Equal(project.Id, snapshot.ProjectId);
        Assert.Equal(remaining.Id, Assert.Single(Column(snapshot, todo.Id).Tasks).Id);
        var completed = Assert.Single(Column(snapshot, done.Id).Tasks);
        Assert.Equal((task.Id, "Release", done.Id), (completed.Id, completed.Name, completed.ColumnId));
        Assert.Equal(user.Id, moved.UserId);
        Assert.Equal(user.Id, completed.UserId);
    }

    [ExternalServicesFact]
    [Trait("Flow", "Golden")]
    [Trait("TestId", "GP-002")]
    public async Task Auth_RefreshKeepsTheRegisteredProfileAndSearchFindsIt()
    {
        using var owner = _system.CreateClient();
        var (user, tokens) = await RegisterAndLogin(owner);
        owner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.RefreshToken);
        var refreshed = await Send<TokenPairDto>(owner, HttpMethod.Post, "/api/auth/tokens/refresh");
        owner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", refreshed.AccessToken);
        Assert.Equal(user, await Send<UserDto>(owner, HttpMethod.Get, "/api/users/me"));
        using var colleague = _system.CreateClient();
        await RegisterAndLogin(colleague);
        var matches = await Send<UserDto[]>(colleague, HttpMethod.Get,
            $"/api/users?query={Uri.EscapeDataString(user.Email)}&limit=1");
        Assert.Equal(user, Assert.Single(matches));
    }

    [ExternalServicesFact]
    [Trait("Flow", "Golden")]
    [Trait("TestId", "GP-003")]
    public async Task Team_NewMemberSeesTheTeamWithTheDefaultRole()
    {
        using var owner = _system.CreateClient();
        using var member = _system.CreateClient();
        var (created, _) = await RegisterAndLogin(owner);
        var (invited, _) = await RegisterAndLogin(member);
        var team = await CreateTeam(owner);
        var membership = await AddMember(owner, team.Id, invited.Id);
        Assert.Equal(new TeamMembershipDto(team.Id, invited.Id, "member"), membership);

        var list = await Send<TeamListDto>(member, HttpMethod.Get, "/api/teams");
        Assert.Contains(new TeamSummaryDto(team.Id, team.Name, "member"), list.Teams);
        var details = await Team(owner, team.Id);
        Assert.Contains(details.Members, x => x.UserId == created.Id && x.Role == "owner");
        Assert.Contains(details.Members, x => x.UserId == invited.Id && x.Role == "member");
    }

    [ExternalServicesFact]
    [Trait("Flow", "Golden")]
    [Trait("TestId", "GP-004")]
    public async Task Role_CustomRoleAppearsInPersistedMembership()
    {
        using var owner = _system.CreateClient();
        using var member = _system.CreateClient();
        await RegisterAndLogin(owner);
        var (invited, _) = await RegisterAndLogin(member);
        var team = await CreateTeam(owner);
        await AddMember(owner, team.Id, invited.Id);
        var role = await Send<TeamRoleDto>(owner, HttpMethod.Post, $"/api/teams/{team.Id}/roles",
            new { Role = "reviewer" }, HttpStatusCode.Created);
        Assert.Equal(new TeamRoleDto(team.Id, "reviewer"), role);
        var changed = await Send<TeamMembershipDto>(owner, HttpMethod.Patch,
            $"/api/teams/{team.Id}/members/{invited.Id}/roles", new { role.Role });
        Assert.Equal(new TeamMembershipDto(team.Id, invited.Id, role.Role), changed);
        Assert.Contains((await Team(owner, team.Id)).Members, x => x.UserId == invited.Id && x.Role == role.Role);
    }

    [ExternalServicesFact]
    [Trait("Flow", "Golden")]
    [Trait("TestId", "GP-005")]
    public async Task Project_IsReadableAndLeavesTheTeamListWhenDeleted()
    {
        using var owner = _system.CreateClient();
        await RegisterAndLogin(owner);
        var team = await CreateTeam(owner);
        var project = await CreateProject(owner, team.Id);
        Assert.Equal(project, await Send<ProjectDto>(owner, HttpMethod.Get, $"/api/projects/{project.Id}"));
        var path = $"/api/teams/{team.Id}/projects";
        Assert.Contains((await Send<ProjectListDto>(owner, HttpMethod.Get, path)).Projects, x => x.Id == project.Id);
        using var deleted = await owner.DeleteAsync($"/api/projects/{project.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await Send<ProjectListDto>(owner, HttpMethod.Get, path)).Projects);
    }

    [ExternalServicesFact]
    [Trait("Flow", "Golden")]
    [Trait("TestId", "GP-006")]
    public async Task Board_RenameAndDeleteAreVisibleInTheProjectList()
    {
        using var owner = _system.CreateClient();
        var board = await PrepareBoard(owner);
        var path = $"/api/projects/{board.ProjectId}/kanbans";
        var renamed = await Send<BoardDto>(owner, HttpMethod.Put, $"/api/kanbans/{board.Id}", new { Name = "Sprint 2" });
        Assert.Equal(board with { Name = "Sprint 2" }, renamed);
        Assert.Equal(renamed, Assert.Single((await Send<BoardListDto>(owner, HttpMethod.Get, path)).Boards));
        using var deleted = await owner.DeleteAsync($"/api/kanbans/{board.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await Send<BoardListDto>(owner, HttpMethod.Get, path)).Boards);
    }

    [ExternalServicesFact]
    [Trait("Flow", "Golden")]
    [Trait("TestId", "GP-007")]
    public async Task Column_RenameKeepsOrderAndDeleteRemovesOnlyItsColumn()
    {
        using var owner = _system.CreateClient();
        var board = await PrepareBoard(owner);
        var first = await AddColumn(owner, board.Id, "Backlog");
        var second = await AddColumn(owner, board.Id, "Next");
        Assert.True(first.Order < second.Order);
        var renamed = await Send<BoardColumnDto>(owner, HttpMethod.Put, $"/api/columns/{second.Id}",
            new { Name = "Ready" });
        Assert.Equal(second with { Name = "Ready" }, renamed);
        var before = await Board(owner, board.Id);
        Assert.Equal(new[] { first.Id, second.Id }, before.Columns.Select(x => x.Id));
        Assert.Equal(renamed.Name, Column(before, second.Id).Name);
        using var deleted = await owner.DeleteAsync($"/api/columns/{first.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(second.Id, Assert.Single((await Board(owner, board.Id)).Columns).Id);
    }

    [ExternalServicesFact]
    [Trait("Flow", "Golden")]
    [Trait("TestId", "GP-008")]
    public async Task Task_EditAndDeleteAreVisibleInTheBoardSnapshot()
    {
        using var owner = _system.CreateClient();
        var board = await PrepareBoard(owner);
        var column = await AddColumn(owner, board.Id, "In progress");
        var task = await CreateTask(owner, board.Id, column.Id, "Draft");
        var updated = await Send<TaskDto>(owner, HttpMethod.Put, $"/api/tasks/{task.Id}",
            new { Name = "Review", Description = "Check scope", Priority = 4, ColumnId = column.Id });
        Assert.Equal(task.Id, updated.Id);
        var persisted = Assert.Single(Column(await Board(owner, board.Id), column.Id).Tasks);
        Assert.Equal(("Review", "Check scope", 4), (persisted.Name, persisted.Description, persisted.Priority));
        using var deleted = await SendRaw(owner, HttpMethod.Delete, $"/api/tasks/{task.Id}");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Empty(Column(await Board(owner, board.Id), column.Id).Tasks);
    }

    [ExternalServicesFact]
    [Trait("Flow", "Golden")]
    [Trait("TestId", "GP-009")]
    public async Task Assignment_CanBeChangedAndClearedAcrossSeparateRequests()
    {
        using var owner = _system.CreateClient();
        using var member = _system.CreateClient();
        var (first, _) = await RegisterAndLogin(owner);
        var (second, _) = await RegisterAndLogin(member);
        var team = await CreateTeam(owner);
        await AddMember(owner, team.Id, second.Id);
        var project = await CreateProject(owner, team.Id);
        var board = await CreateBoard(owner, project.Id);
        var todo = await AddColumn(owner, board.Id, "To do");
        var done = await AddColumn(owner, board.Id, "Done");
        var task = await CreateTask(owner, board.Id, todo.Id, "Assigned", first.Id);
        Assert.Equal(first.Id, task.UserId);

        var changed = await Send<TaskDto>(owner, HttpMethod.Put, $"/api/tasks/{task.Id}",
            new { task.Name, task.Priority, ColumnId = todo.Id, UserId = second.Id });
        var moved = await MoveTask(owner, task.Id, done.Id);
        Assert.Equal(second.Id, Assert.Single(Column(await Board(owner, board.Id), done.Id).Tasks).UserId);
        var cleared = await Send<TaskDto>(owner, HttpMethod.Put, $"/api/tasks/{task.Id}",
            new { task.Name, task.Priority, ColumnId = done.Id });
        Assert.Null(cleared.UserId);
        Assert.Null((await MoveTask(owner, task.Id, todo.Id)).UserId);
        Assert.Null(Assert.Single(Column(await Board(owner, board.Id), todo.Id).Tasks).UserId);
        Assert.Multiple(() => Assert.Equal(second.Id, changed.UserId), () => Assert.Equal(second.Id, moved.UserId));
    }

    [ExternalServicesFact]
    [Trait("Flow", "Golden")]
    [Trait("TestId", "GP-010")]
    public async Task Move_TransfersTheTaskBetweenColumnsOnOneBoard()
    {
        using var owner = _system.CreateClient();
        var board = await PrepareBoard(owner);
        var todo = await AddColumn(owner, board.Id, "To do");
        var done = await AddColumn(owner, board.Id, "Done");
        var task = await CreateTask(owner, board.Id, todo.Id, "Ship");
        Assert.Equal(todo.Id, Assert.Single(Column(await Board(owner, board.Id), todo.Id).Tasks).ColumnId);
        var moved = await MoveTask(owner, task.Id, done.Id);
        var snapshot = await Board(owner, board.Id);
        Assert.Empty(Column(snapshot, todo.Id).Tasks);
        Assert.Equal((task.Id, done.Id, moved.Rank), ProjectPosition(Assert.Single(Column(snapshot, done.Id).Tasks)));
    }

    [ExternalServicesFact]
    [Trait("Flow", "Golden")]
    [Trait("TestId", "GP-011")]
    public async Task Ordering_RepositionsTheTaskBetweenItsRequestedNeighbours()
    {
        using var owner = _system.CreateClient();
        var board = await PrepareBoard(owner);
        var column = await AddColumn(owner, board.Id, "To do");
        var first = await CreateTask(owner, board.Id, column.Id, "First");
        var last = await CreateTask(owner, board.Id, column.Id, "Last");
        var middle = await CreateTask(owner, board.Id, column.Id, "Move me");
        var moved = await MoveTask(owner, middle.Id, column.Id, first.Id, last.Id);
        var tasks = Column(await Board(owner, board.Id), column.Id).Tasks.OrderBy(x => x.Rank, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { first.Id, middle.Id, last.Id }, tasks.Select(x => x.Id));
        Assert.Equal(moved.Rank, tasks[1].Rank);
    }

    [ExternalServicesFact]
    [Trait("Flow", "Golden")]
    [Trait("TestId", "GP-012")]
    public async Task Realtime_SubscribersReceiveChangesForTheirBoards()
    {
        using var owner = _system.CreateClient();
        var (_, tokens) = await RegisterAndLogin(owner);
        var team = await CreateTeam(owner);
        var project = await CreateProject(owner, team.Id);
        var firstBoard = await CreateBoard(owner, project.Id, "First board");
        var secondBoard = await CreateBoard(owner, project.Id, "Second board");
        var first = await AddColumn(owner, firstBoard.Id, "New");
        var second = await AddColumn(owner, secondBoard.Id, "New");
        await using var firstHub = Connect(tokens.AccessToken);
        await using var secondHub = Connect(tokens.AccessToken);
        var firstEvent = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEvent = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var firstSubscription = firstHub.On<int>("BoardChanged", id => { firstEvent.TrySetResult(id); });
        using var secondSubscription = secondHub.On<int>("BoardChanged", id => { secondEvent.TrySetResult(id); });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await firstHub.StartAsync(deadline.Token);
        await secondHub.StartAsync(deadline.Token);
        await firstHub.InvokeAsync("JoinBoard", firstBoard.Id, deadline.Token);
        await secondHub.InvokeAsync("JoinBoard", secondBoard.Id, deadline.Token);

        var task = await CreateTask(owner, firstBoard.Id, first.Id, "Notify first");
        Assert.Equal(firstBoard.Id, await firstEvent.Task.WaitAsync(deadline.Token));
        Assert.Equal(task.Id, Assert.Single(Column(await Board(owner, firstBoard.Id), first.Id).Tasks).Id);
        await CreateTask(owner, secondBoard.Id, second.Id, "Notify second");
        Assert.Equal(secondBoard.Id, await secondEvent.Task.WaitAsync(deadline.Token));
    }

    [ExternalServicesFact]
    [Trait("Flow", "Golden")]
    [Trait("TestId", "GP-013")]
    public async Task Membership_GrantedAccessAndRemovalAreVisibleToTheMember()
    {
        using var owner = _system.CreateClient();
        using var member = _system.CreateClient();
        await RegisterAndLogin(owner);
        var (invited, tokens) = await RegisterAndLogin(member);
        var team = await CreateTeam(owner);
        var project = await CreateProject(owner, team.Id);
        var board = await CreateBoard(owner, project.Id);
        await AddMember(owner, team.Id, invited.Id);
        Assert.Equal(project, await Send<ProjectDto>(member, HttpMethod.Get, $"/api/projects/{project.Id}"));

        using var removed = await owner.DeleteAsync($"/api/teams/{team.Id}/members/{invited.Id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Empty((await Send<TeamListDto>(member, HttpMethod.Get, "/api/teams")).Teams);
        using var denied = await member.GetAsync($"/api/projects/{project.Id}");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        await using var hub = Connect(tokens.AccessToken);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await hub.StartAsync(deadline.Token);
        await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync("JoinBoard", board.Id, deadline.Token));
        using var deleted = await owner.DeleteAsync($"/api/teams/{team.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await Send<TeamListDto>(owner, HttpMethod.Get, "/api/teams")).Teams);
    }

    [ExternalServicesFact]
    [Trait("TestId", "SYS-MSG-001")]
    public async Task MissingTaskAndNeighbourAreReportedAsNotFoundAcrossTheRealBroker()
    {
        using var owner = _system.CreateClient();
        var board = await PrepareBoard(owner);
        var column = await AddColumn(owner, board.Id, "To do");
        var task = await CreateTask(owner, board.Id, column.Id, "Keep position");

        using var missing = await SendRaw(owner, HttpMethod.Delete, $"/api/tasks/{int.MaxValue}");
        using var missingNeighbour = await SendRaw(owner, HttpMethod.Patch, $"/api/tasks/{task.Id}",
            new { ColumnId = column.Id, PrevTaskId = int.MaxValue });

        foreach (var response in new[] { missing, missingNeighbour })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
            Assert.Contains($"TaskId: {int.MaxValue}", problem?.Detail);
        }
        Assert.Equal(task.Rank, Assert.Single(Column(await Board(owner, board.Id), column.Id).Tasks).Rank);
    }

    private HubConnection Connect(string accessToken) => new HubConnectionBuilder()
        .WithUrl(new Uri(_system.RealtimeAddress, "/hubs/boards"), options =>
        {
            options.AccessTokenProvider = () => Task.FromResult<string?>(accessToken);
        }).Build();

    private static async Task<(UserDto User, TokenPairDto Tokens)> RegisterAndLogin(HttpClient client)
    {
        var email = $"qa-{Guid.NewGuid():N}@example.test";
        using var registered = await client.PostAsJsonAsync("/api/users", new { Email = email, Name = "Test User", Password });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var tokens = await Send<TokenPairDto>(client, HttpMethod.Post, "/api/auth/sessions", new { Email = email, Password });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        var user = await Send<UserDto>(client, HttpMethod.Get, "/api/users/me");
        Assert.Equal(email, user.Email);
        Assert.True(user.Id > 0);
        return (user, tokens);
    }

    private static async Task<BoardDto> PrepareBoard(HttpClient owner)
    {
        await RegisterAndLogin(owner);
        var team = await CreateTeam(owner);
        var project = await CreateProject(owner, team.Id);
        return await CreateBoard(owner, project.Id);
    }

    private static Task<TeamDto> CreateTeam(HttpClient client) =>
        Send<TeamDto>(client, HttpMethod.Post, "/api/teams", new { Name = "Product" }, HttpStatusCode.Created);

    private static Task<TeamDetailsDto> Team(HttpClient client, int teamId) =>
        Send<TeamDetailsDto>(client, HttpMethod.Get, $"/api/teams/{teamId}");

    private static Task<TeamMembershipDto> AddMember(HttpClient client, int teamId, int userId) =>
        Send<TeamMembershipDto>(client, HttpMethod.Post, $"/api/teams/{teamId}/members", new { UserId = userId },
            HttpStatusCode.Created);

    private static Task<ProjectDto> CreateProject(HttpClient client, int teamId) =>
        Send<ProjectDto>(client, HttpMethod.Post, $"/api/teams/{teamId}/projects", new { Name = "Roadmap" },
            HttpStatusCode.Created);

    private static Task<BoardDto> CreateBoard(HttpClient client, int projectId, string name = "Delivery") =>
        Send<BoardDto>(client, HttpMethod.Post, $"/api/projects/{projectId}/kanbans", new { Name = name });

    private static Task<BoardColumnDto> AddColumn(HttpClient client, int boardId, string name) =>
        Send<BoardColumnDto>(client, HttpMethod.Post, $"/api/kanbans/{boardId}/columns", new { Name = name });

    private static Task<TaskDto> CreateTask(HttpClient client, int boardId, int columnId, string name, int? userId = null) =>
        Send<TaskDto>(client, HttpMethod.Post, $"/api/kanbans/{boardId}/tasks",
            new { Name = name, Priority = 2, ColumnId = columnId, UserId = userId }, HttpStatusCode.Created);

    private static Task<TaskDto> MoveTask(HttpClient client, int taskId, int columnId, int? previous = null, int? next = null) =>
        Send<TaskDto>(client, HttpMethod.Patch, $"/api/tasks/{taskId}",
            new { ColumnId = columnId, PrevTaskId = previous, NextTaskId = next });

    private static Task<BoardDetailsDto> Board(HttpClient client, int boardId) =>
        Send<BoardDetailsDto>(client, HttpMethod.Get, $"/api/kanbans/{boardId}");

    private static BoardColumnDetailsDto Column(BoardDetailsDto board, int columnId) =>
        Assert.Single(board.Columns, x => x.Id == columnId);

    private static (int, int, string) ProjectPosition(TaskDto task) => (task.Id, task.ColumnId, task.Rank);

    private static async Task<T> Send<T>(HttpClient client, HttpMethod method, string path, object? body = null,
        HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await SendRaw(client, method, path, body);
        Assert.True(response.StatusCode == expected,
            $"{method} {path}: expected {expected}, received {response.StatusCode}.");
        return Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>());
    }

    private static async Task<HttpResponseMessage> SendRaw(HttpClient client, HttpMethod method, string path,
        object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = JsonContent.Create(body);

        if (IsTaskMutation(method, path))
            request.Headers.Add("Idempotency-Key", Interlocked.Increment(ref _requestId).ToString());

        return await client.SendAsync(request);
    }

    private static bool IsTaskMutation(HttpMethod method, string path) =>
        (method == HttpMethod.Post &&
         path.StartsWith("/api/kanbans/", StringComparison.Ordinal) &&
         path.EndsWith("/tasks", StringComparison.Ordinal))
        || (path.StartsWith("/api/tasks/", StringComparison.Ordinal) &&
            (method == HttpMethod.Put || method == HttpMethod.Patch || method == HttpMethod.Delete));
}
