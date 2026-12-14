using Contracts.Features.Boards;
using Contracts.Features.Boards.AddColumn;
using Contracts.Features.Boards.Create;
using Contracts.Features.Boards.Delete;
using Contracts.Features.Boards.DeleteColumn;
using Contracts.Features.Boards.Get;
using Contracts.Features.Boards.Rename;
using Contracts.Features.Boards.RenameColumn;
using Contracts.Features.Tasks.Common;
using Contracts.Features.Tasks.Create;
using Contracts.Features.Tasks.Delete;
using Contracts.Features.Tasks.Move;
using Contracts.Features.Tasks.Update;
using Kaban.Tests.Infrastructure.Fixtures;
using Kaban.Worker.Features.Boards;
using Kaban.Worker.Features.Boards.Domain;
using Kaban.Worker.Features.Projects.Domain;
using Kaban.Worker.Features.Tasks;
using Kaban.Worker.Features.Tasks.Domain;
using Kaban.Worker.Features.Teams.Domain;
using Kaban.Worker.Infrastructure.Database;
using MassTransit;
using MassTransit.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using BoardEntity = Kaban.Worker.Features.Boards.Domain.Boards;
using ProjectEntity = Kaban.Worker.Features.Projects.Domain.Projects;
using TeamEntity = Kaban.Worker.Features.Teams.Domain.Teams;
using UserEntity = Kaban.Worker.Features.Users.Domain.Users;

namespace Kaban.Tests.Integration.Worker;

[Trait("Category", "Integration")]
public sealed class TaskConsumerTests : IAsyncLifetime
{
    private readonly TestDatabase _database = new();
    private ITestHarness _harness = null!;
    private ServiceProvider? _provider;
    private int _board;
    private int _source;
    private int _target;
    private int _foreignColumn;
    private int _owner;
    private int _member;
    private int _outsider;
    private int _nextRequestId;

    public async Task InitializeAsync()
    {
        try
        {
            await _database.InitializeAsync();
            await SeedBoard();
            _provider = WorkerHarness.Build(_database, typeof(CreateTaskConsumer), typeof(UpdateTaskConsumer),
                typeof(MoveTaskConsumer), typeof(DeleteTaskConsumer), typeof(AddBoardColumnConsumer),
                typeof(CreateBoardConsumer), typeof(GetBoardConsumer), typeof(RenameBoardConsumer),
                typeof(RenameBoardColumnConsumer), typeof(DeleteBoardConsumer), typeof(DeleteBoardColumnConsumer));
            _harness = _provider.GetRequiredService<ITestHarness>();
            await _harness.Start();
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        await using var database = _database;
        await using var provider = _provider;
    }

    [PostgresFact]
    [Trait("TestId", "INT-TASK-001")]
    public async Task AssignmentChangesDoNotCreateDuplicateLinksAndCanBeCleared()
    {
        var task = await Create("Assigned", _source, _owner);
        Assert.Equal(_owner, Assert.Single(await Assignees(task.Id)));

        var repeated = await Update(task, _source, _owner);
        Assert.Equal(_owner, repeated.UserId);
        Assert.Equal(_owner, Assert.Single(await Assignees(task.Id)));

        var reassigned = await Update(task, _target, _member);
        Assert.Equal((_target, _member), (reassigned.ColumnId, reassigned.UserId));
        Assert.Equal(_member, Assert.Single(await Assignees(task.Id)));
        Assert.Equal(_target, (await ReadTask(task.Id)).ColumnId);

        var cleared = await Update(task, _target, null);
        Assert.Null(cleared.UserId);
        Assert.Empty(await Assignees(task.Id));
    }

    [PostgresFact]
    [Trait("TestId", "INT-TASK-002")]
    public async Task CreateRejectsWrongColumnAndNonMemberAssigneeWithoutWriting()
    {
        var column = await Reject<CreateTaskRequest, TaskColumnNotFound>(CreateRequest("Wrong column", _foreignColumn));
        Assert.Equal((_board, _foreignColumn), (column.BoardId, column.ColumnId));

        var assignee = await Reject<CreateTaskRequest, TaskUserNotFound>(CreateRequest("Wrong assignee", _source, _outsider));
        Assert.Equal(_outsider, assignee.UserId);

        await using var db = _database.OpenContext();
        Assert.Empty(await db.Tasks.ToListAsync());
        Assert.Empty(await db.UserTasks.ToListAsync());
    }

    [PostgresFact]
    [Trait("TestId", "INT-TASK-005")]
    public async Task SuccessfulCreateRequestReplayReturnsTheStoredResult()
    {
        var request = CreateRequest("Replay", _source);
        var first = Success(await Send<CreateTaskRequest, TaskSuccess>(request));
        var replay = Success(await Send<CreateTaskRequest, TaskSuccess>(request));

        Assert.Equal(first, replay);
        await using var db = _database.OpenContext();
        Assert.Single(await db.Tasks.ToListAsync());
        Assert.Single(_harness.Published.Select<BoardChanged>());
    }

    [PostgresFact]
    [Trait("TestId", "INT-TASK-006")]
    public async Task RejectedRequestsReplayEachTypedFailure()
    {
        var neighbor = await Create("Neighbor", _source);
        var moving = await Create("Moving", _target);

        await AssertReplaysFailure<CreateTaskRequest, TaskColumnNotFound>(
            CreateRequest("Wrong column", _foreignColumn));
        await AssertReplaysFailure<CreateTaskRequest, TaskUserNotFound>(
            CreateRequest("Wrong assignee", _source, _outsider));
        await AssertReplaysFailure<UpdateTaskRequest, TaskNotFound>(
            new(int.MaxValue, "Missing", null, 2, null, null, _source, null, NextRequestId()));
        await AssertReplaysFailure<MoveTaskRequest, TaskNotInColumn>(
            new(moving.Id, _target, neighbor.Id, null, NextRequestId()));
    }

    [PostgresFact]
    [Trait("TestId", "INT-TASK-007")]
    public async Task ReusingRequestIdForAnotherOperationFaults()
    {
        var request = CreateRequest("Original operation", _source);
        var created = Success(await Send<CreateTaskRequest, TaskSuccess>(request));

        await Assert.ThrowsAsync<RequestFaultException>(() =>
            Request<DeleteTaskRequest, DeleteTaskSuccess>(new(created.Id, request.RequestId)));

        Assert.Equal(created.Id, (await ReadTask(created.Id)).Id);
    }

    [PostgresFact]
    [Trait("TestId", "INT-TASK-003")]
    public async Task UpdateRejectsMissingTasksForeignColumnsAndIneligibleAssignees()
    {
        var task = await Create("Original", _source, _owner);
        var missing = await Reject<UpdateTaskRequest, TaskNotFound>(
            new UpdateTaskRequest(int.MaxValue, "Missing", null, 2, null, null, _source, null, NextRequestId()));
        Assert.Equal(int.MaxValue, missing.TaskId);

        var foreign = await Reject<UpdateTaskRequest, TaskColumnNotFound>(
            new UpdateTaskRequest(task.Id, "Changed", null, 1, null, null, _foreignColumn, null, NextRequestId()));
        Assert.Equal(_foreignColumn, foreign.ColumnId);

        var outsider = await Reject<UpdateTaskRequest, TaskUserNotFound>(
            new UpdateTaskRequest(task.Id, "Changed", null, 1, null, _outsider, _source, null, NextRequestId()));
        Assert.Equal(_outsider, outsider.UserId);
        var persisted = await ReadTask(task.Id);
        Assert.Equal(("Original", _source), (persisted.Name, persisted.ColumnId));
        Assert.Equal(_owner, Assert.Single(await Assignees(task.Id)));
    }

    [PostgresFact]
    [Trait("TestId", "INT-RANK-001")]
    public async Task ParallelAppendsAllocateDistinctRanksAndPersistBeforeResponding()
    {
        var first = await Create("First", _source);
        var requests = Enumerable.Range(1, 6).Select(i => Create($"Parallel {i}", _source));
        var created = await Task.WhenAll(requests);

        await using var db = _database.OpenContext();
        var persisted = await db.Tasks.Where(x => x.BoardColumnId == _source).ToArrayAsync();
        Assert.Equal(7, persisted.Length);
        Assert.Equal(7, persisted.Select(x => x.TaskRank).Distinct(StringComparer.Ordinal).Count());
        Assert.All(created, item =>
        {
            Assert.True(StringComparer.Ordinal.Compare(first.Rank, item.Rank) < 0);
            Assert.Contains(persisted, x => x.Id == item.Id && x.TaskRank == item.Rank);
            Assert.Null(item.UserId);
        });
        Assert.True(await _harness.Published.Any<BoardChanged>(x => x.Context.Message.BoardId == _board));
    }

    [PostgresFact]
    [Trait("TestId", "INT-RANK-002")]
    public async Task MovingBeforeFirstAndAfterLastPersistsTheRequestedRank()
    {
        var first = await Create("First", _source);
        var last = await Create("Last", _source);
        var moving = await Create("Moving", _target);

        var before = Success(await Send<MoveTaskRequest, TaskSuccess>(
            new(moving.Id, _source, null, first.Id, NextRequestId())));
        Assert.True(StringComparer.Ordinal.Compare(before.Rank, first.Rank) < 0);
        Assert.Equal(_source, before.ColumnId);
        var after = Success(await Send<MoveTaskRequest, TaskSuccess>(
            new(moving.Id, _source, last.Id, null, NextRequestId())));
        Assert.True(StringComparer.Ordinal.Compare(last.Rank, after.Rank) < 0);
        Assert.Equal(after.Rank, (await ReadTask(moving.Id)).Rank);
    }

    [PostgresFact]
    [Trait("TestId", "INT-RANK-003")]
    public async Task RejectedMovesPreserveTheOriginalColumnAndRank()
    {
        var task = await Create("Moving", _source);
        Assert.Equal(int.MaxValue, (await Reject<MoveTaskRequest, TaskNotFound>(
            new(int.MaxValue, _source, null, null, NextRequestId()))).TaskId);
        Assert.Equal(_foreignColumn,
            (await Reject<MoveTaskRequest, TaskColumnNotFound>(
                new(task.Id, _foreignColumn, null, null, NextRequestId()))).ColumnId);
        Assert.Equal(int.MaxValue,
            (await Reject<MoveTaskRequest, TaskColumnNotFound>(
                new(task.Id, int.MaxValue, null, null, NextRequestId()))).ColumnId);
        var persisted = await ReadTask(task.Id);
        Assert.Equal((_source, task.Rank), (persisted.ColumnId, persisted.Rank));
    }

    [PostgresFact]
    [Trait("TestId", "INT-RANK-004")]
    public async Task RankServiceIdentifiesMissingAndForeignNeighboursOnBothSides()
    {
        var foreign = await Create("Other column", _target);
        await using var db = _database.OpenContext();
        var ranks = new TaskRankService(db);

        foreach (var (previous, next) in new (int?, int?)[] { (int.MaxValue, null), (null, int.MaxValue) })
        {
            var result = await ranks.CalculateMoveRankAsync(_source, previous, next, default);
            Assert.True(result.TryPickT1(out var failure, out _));
            Assert.Equal(int.MaxValue, Assert.IsType<TaskNotFound>(failure).TaskId);
        }
        foreach (var (previous, next) in new (int?, int?)[] { (foreign.Id, null), (null, foreign.Id) })
        {
            var result = await ranks.CalculateMoveRankAsync(_source, previous, next, default);
            Assert.True(result.TryPickT1(out var failure, out _));
            var wrongColumn = Assert.IsType<TaskNotInColumn>(failure);
            Assert.Equal((foreign.Id, _source), (wrongColumn.TaskId, wrongColumn.ColumnId));
        }
    }

    [PostgresFact]
    [Trait("TestId", "INT-MSG-001")]
    public async Task MissingNeighbourKeepsTheRankAndReturnsItsConcreteFailureContract()
    {
        var task = await Create("Moving", _source);
        var response = await _harness.GetRequestClient<MoveTaskRequest>().GetResponse<TaskSuccess, TaskNotFound>(
            new MoveTaskRequest(task.Id, _source, int.MaxValue, null, NextRequestId()),
            timeout: RequestTimeout.After(s: 10));

        var persisted = await ReadTask(task.Id);
        Assert.Equal((_source, task.Rank), (persisted.ColumnId, persisted.Rank));
        Assert.True(response.Is(out Response<TaskNotFound>? rejected), "The response must include the missing neighbour ID.");
        Assert.Equal(int.MaxValue, rejected.Message.TaskId);
    }

    [PostgresFact]
    [Trait("TestId", "INT-TASK-004")]
    public async Task DeleteCascadesTheAssigneeLinkAndSecondDeleteReturnsNotFound()
    {
        var task = await Create("Temporary task", _source, _owner);
        var result = await Send<DeleteTaskRequest, DeleteTaskSuccess>(new(task.Id, NextRequestId()));
        Assert.True(result.Is(out Response<DeleteTaskSuccess>? deleted));
        Assert.Equal(task.Id, deleted.Message.TaskId);
        Assert.Empty(await Assignees(task.Id));

        var again = await _harness.GetRequestClient<DeleteTaskRequest>()
            .GetResponse<DeleteTaskSuccess, TaskNotFound>(
                new DeleteTaskRequest(task.Id, NextRequestId()), timeout: RequestTimeout.After(s: 10));
        Assert.True(again.Is(out Response<TaskNotFound>? failure));
        Assert.Equal(task.Id, failure.Message.TaskId);
    }

    [PostgresFact]
    [Trait("TestId", "INT-DB-001")]
    public async Task FailedAssigneeInsertRollsBackTheTaskAndFaultsTheRequest()
    {
        await using var db = _database.OpenContext();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE user_tasks ADD CONSTRAINT qa_no_assignments CHECK (false) NOT VALID");

        await Assert.ThrowsAsync<RequestFaultException>(() => Create("Must roll back", _source, _owner));

        Assert.Empty(await db.Tasks.ToListAsync());
        Assert.Empty(await db.UserTasks.ToListAsync());
        Assert.Empty(_harness.Published.Select<BoardChanged>());
        var next = await Create("Can still create", _source);
        Assert.Equal(next.Id, (await db.Tasks.SingleAsync()).Id);
    }

    [PostgresFact]
    [Trait("TestId", "INT-MSG-002")]
    public async Task PublicationFaultDoesNotUndoTheAlreadyConfirmedCommit()
    {
        var observer = _harness.Bus.ConnectPublishObserver(new FailBoardChangedPublication());
        try
        {
            var task = await Create("Committed before publication", _source);
            Assert.True(await _harness.Sent.Any<Fault<CreateTaskRequest>>());

            var persisted = await ReadTask(task.Id);
            Assert.Equal(task.Name, persisted.Name);
            var attempted = Assert.Single(_harness.Published.Select<BoardChanged>());
            Assert.IsType<InvalidOperationException>(attempted.Exception);
        }
        finally
        {
            observer.Disconnect();
        }
    }

    [PostgresFact]
    [Trait("TestId", "INT-DB-002")]
    public async Task PostgreSqlRejectsADuplicateAssignmentLinkAndMissingForeignKey()
    {
        var task = await Create("Already assigned", _source, _owner);
        await using (var db = _database.OpenContext())
        {
            db.UserTasks.Add(new UserTasks { TaskId = task.Id, UserId = _owner });
            var unique = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(unique.InnerException).SqlState);
        }
        await using (var db = _database.OpenContext())
        {
            db.UserTasks.Add(new UserTasks { TaskId = task.Id, UserId = int.MaxValue });
            var foreignKey = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(foreignKey.InnerException).SqlState);
        }
        Assert.Equal(_owner, Assert.Single(await Assignees(task.Id)));
    }

    [PostgresFact]
    [Trait("TestId", "INT-COLUMN-001")]
    public async Task ParallelColumnsReceiveUniqueConsecutiveOrders()
    {
        var client = _harness.GetRequestClient<AddBoardColumnRequest>();
        var writes = Enumerable.Range(1, 4)
            .Select(i => client.GetResponse<AddBoardColumnSuccess>(new AddBoardColumnRequest(_board, $"Extra {i}"),
                timeout: RequestTimeout.After(s: 10)));
        var replies = await Task.WhenAll(writes);
        Assert.Equal(new[] { 2, 3, 4, 5 }, replies.Select(x => x.Message.Order).Order());
        await using var db = _database.OpenContext();
        Assert.Equal(Enumerable.Range(0, 6), await db.BoardColumns.Where(x => x.BoardId == _board)
            .OrderBy(x => x.BoardOrder).Select(x => x.BoardOrder).ToArrayAsync());
    }

    [PostgresFact]
    [Trait("TestId", "INT-BOARD-001")]
    public async Task UnknownBoardsAndColumnsCannotBeChanged()
    {
        await Assert.ThrowsAsync<RequestFaultException>(() => Request<CreateBoardRequest, CreateBoardSuccess>(
            new CreateBoardRequest(int.MaxValue, "Orphan")));
        await Assert.ThrowsAsync<RequestFaultException>(() => Request<GetBoardRequest, GetBoardSuccess>(new GetBoardRequest(int.MaxValue)));
        await Assert.ThrowsAsync<RequestFaultException>(() => Request<RenameBoardRequest, RenameBoardSuccess>(
            new RenameBoardRequest(int.MaxValue, "Missing")));
        await Assert.ThrowsAsync<RequestFaultException>(() => Request<AddBoardColumnRequest, AddBoardColumnSuccess>(
            new AddBoardColumnRequest(int.MaxValue, "Orphan")));
        await Assert.ThrowsAsync<RequestFaultException>(() => Request<RenameBoardColumnRequest, RenameBoardColumnSuccess>(
            new RenameBoardColumnRequest(int.MaxValue, "Missing")));

        Assert.False((await Request<DeleteBoardRequest, DeleteBoardSuccess>(new DeleteBoardRequest(int.MaxValue))).Message.Deleted);
        Assert.False((await Request<DeleteBoardColumnRequest, DeleteBoardColumnSuccess>(
            new DeleteBoardColumnRequest(int.MaxValue))).Message.Deleted);

        await using var db = _database.OpenContext();
        Assert.Equal(2, await db.Boards.CountAsync());
        Assert.Equal(3, await db.BoardColumns.CountAsync());
    }

    private async Task SeedBoard()
    {
        await using var db = _database.OpenContext();
        var owner = NewUser("owner");
        var member = NewUser("member");
        var outsider = NewUser("outsider");
        var team = new TeamEntity { TeamName = "Delivery" };
        var project = new ProjectEntity { ProjectName = "Release" };
        var role = new Roles { Team = team, RoleName = "member" };
        var board = new BoardEntity { Name = "Sprint", Project = project };
        var otherBoard = new BoardEntity { Name = "Another board", Project = project };
        var source = new BoardColumns { Board = board, ColumnName = "Source", BoardOrder = 0 };
        var target = new BoardColumns { Board = board, ColumnName = "Target", BoardOrder = 1 };
        var foreignColumn = new BoardColumns { Board = otherBoard, ColumnName = "Foreign", BoardOrder = 0 };
        db.AddRange(source, target, foreignColumn, outsider,
            new TeamProjects { Team = team, Project = project },
            new UserTeams { User = owner, Team = team, Role = role },
            new UserTeams { User = member, Team = team, Role = role });
        await db.SaveChangesAsync();
        (_board, _source, _target, _foreignColumn) = (board.Id, source.Id, target.Id, foreignColumn.Id);
        (_owner, _member, _outsider) = (owner.Id, member.Id, outsider.Id);
    }

    private static UserEntity NewUser(string name) => new()
    {
        Name = name,
        Email = $"{name}@example.test",
        HashedPassword = "unused-in-worker-tests"
    };

    private int NextRequestId() => Interlocked.Increment(ref _nextRequestId);

    private CreateTaskRequest CreateRequest(string name, int columnId, int? userId = null) =>
        new(name, null, 2, null, _board, userId, columnId, null, NextRequestId());

    private async Task<TaskSuccess> Create(string name, int columnId, int? userId = null) =>
        Success(await Send<CreateTaskRequest, TaskSuccess>(CreateRequest(name, columnId, userId)));

    private async Task<TaskSuccess> Update(TaskSuccess task, int columnId, int? userId) =>
        Success(await Send<UpdateTaskRequest, TaskSuccess>(
            new(task.Id, task.Name, null, 2, null, userId, columnId, null, NextRequestId())));

    private static TaskSuccess Success(Response<TaskSuccess, ITaskFailed> response)
    {
        Assert.True(response.Is(out Response<TaskSuccess>? success));
        return success.Message;
    }

    private Task<Response<TSuccess, ITaskFailed>> Send<TRequest, TSuccess>(TRequest request)
        where TRequest : class where TSuccess : class => _harness.GetRequestClient<TRequest>()
        .GetResponse<TSuccess, ITaskFailed>(request, timeout: RequestTimeout.After(s: 10));

    private Task<Response<TSuccess>> Request<TRequest, TSuccess>(TRequest request)
        where TRequest : class where TSuccess : class => _harness.GetRequestClient<TRequest>()
        .GetResponse<TSuccess>(request, timeout: RequestTimeout.After(s: 10));

    private async Task<TFailure> Reject<TRequest, TFailure>(TRequest request)
        where TRequest : class where TFailure : class, ITaskFailed
    {
        var result = await _harness.GetRequestClient<TRequest>()
            .GetResponse<TaskSuccess, TFailure>(request, timeout: RequestTimeout.After(s: 10));
        Assert.True(result.Is(out Response<TFailure>? rejected));
        return rejected.Message;
    }

    private async Task AssertReplaysFailure<TRequest, TFailure>(TRequest request)
        where TRequest : class where TFailure : class, ITaskFailed
    {
        var first = await Reject<TRequest, TFailure>(request);
        var replay = await Reject<TRequest, TFailure>(request);
        Assert.Equal(first, replay);
    }

    private async Task<int[]> Assignees(int taskId)
    {
        await using var db = _database.OpenContext();
        return await db.UserTasks.Where(x => x.TaskId == taskId).Select(x => x.UserId).ToArrayAsync();
    }

    private async Task<TaskSuccess> ReadTask(int taskId)
    {
        await using var db = _database.OpenContext();
        return (await db.Tasks.SingleAsync(x => x.Id == taskId)).ToTaskSuccess();
    }

    private sealed class FailBoardChangedPublication : IPublishObserver
    {
        public Task PrePublish<T>(PublishContext<T> context) where T : class =>
            context.Message is BoardChanged
                ? Task.FromException(new InvalidOperationException("Induced BoardChanged publication fault."))
                : Task.CompletedTask;

        public Task PostPublish<T>(PublishContext<T> context) where T : class => Task.CompletedTask;

        public Task PublishFault<T>(PublishContext<T> context, Exception exception) where T : class =>
            Task.CompletedTask;
    }
}
