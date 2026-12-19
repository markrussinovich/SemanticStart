using System.Windows.Media;
using System.Windows.Threading;
using SemanticStart.App;
using SemanticStart.Core.Abstractions;
using SemanticStart.Core.Model;

namespace SemanticStart.Tests;

public sealed class OverlayViewModelTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(20)]
    public Task OpeningLoadsRecentLaunchesAndTypingThenClearingSearchesAgain(int limit) => OnDispatcherAsync(async () =>
    {
        var calls = new List<(string Query, int Limit)>();
        var viewModel = Create((query, count, _) =>
        {
            calls.Add((query, count));
            IReadOnlyList<SearchHit> hits = string.IsNullOrWhiteSpace(query)
                ? Enumerable.Range(0, count).Select(i => Hit($"recent-{i}")).ToArray()
                : [Hit("never-launched")];
            return Task.FromResult(hits);
        }, limit: limit);

        await viewModel.ShowAsync();
        Assert.Equal(limit, viewModel.Results.Count);
        Assert.Equal(0, viewModel.SelectedIndex);
        Assert.False(viewModel.IsResultsActive);
        Assert.Equal((string.Empty, limit), calls[^1]);
        Assert.Equal("recent-0", viewModel.SelectedItem?.Entity.Id);

        viewModel.Query = "never-launched";
        await viewModel.FlushPendingSearchAsync();
        Assert.Equal("never-launched", Assert.Single(viewModel.Results).Entity.Id);
        Assert.Equal(("never-launched", limit), calls[^1]);

        viewModel.Query = " ";
        await viewModel.FlushPendingSearchAsync();
        Assert.Equal(limit, viewModel.Results.Count);
        Assert.Equal((" ", limit), calls[^1]);
        Assert.Equal("recent-0", viewModel.SelectedItem?.Entity.Id);

        viewModel.Query = "";
        await viewModel.FlushPendingSearchAsync();
        Assert.Equal(limit, viewModel.Results.Count);
        viewModel.Clear();
    });

    [Fact]
    public Task ReopeningAndSavingLimitsRefreshBlankAndTypedResults() => OnDispatcherAsync(async () =>
    {
        var calls = new List<(string Query, int Limit)>();
        var viewModel = Create((query, count, _) =>
        {
            calls.Add((query, count));
            return Task.FromResult<IReadOnlyList<SearchHit>>(
                Enumerable.Range(0, count).Select(i => Hit($"{query}-{i}")).ToArray());
        });

        await viewModel.ShowAsync();
        viewModel.ApplyResultLimit(3);
        Assert.Equal(3, viewModel.Results.Count);
        Assert.Equal(("", 3), calls[^1]);

        viewModel.Query = "editor";
        await viewModel.FlushPendingSearchAsync();
        viewModel.ApplyResultLimit(20);
        Assert.Equal(20, viewModel.Results.Count);
        Assert.Equal(("editor", 20), calls[^1]);

        viewModel.Clear();
        var before = calls.Count;
        viewModel.ApplyResultLimit(8);
        Assert.Equal(before, calls.Count);
        Assert.Empty(viewModel.Results);

        await viewModel.ShowAsync();
        Assert.Equal(before + 1, calls.Count);
        Assert.Equal(("", 8), calls[^1]);
        Assert.Equal(8, viewModel.Results.Count);
        viewModel.Clear();
    });

    [Fact]
    public Task ChangingTypingDelayAppliesToTheNextQueryWithoutRestarting() => OnDispatcherAsync(async () =>
    {
        var viewModel = Create((query, _, _) =>
            Task.FromResult<IReadOnlyList<SearchHit>>([Hit(query.Length == 0 ? "frequent" : query)]));

        await viewModel.ShowAsync();
        viewModel.ApplySearchDebounce(0);
        viewModel.Query = "editor";
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Equal("editor", viewModel.SelectedItem?.Entity.Id);
        viewModel.Clear();
    });

    [Fact]
    public Task DebouncedEditsRestoreDefaultsAndDismissalCancelsQueuedWork() => OnDispatcherAsync(async () =>
    {
        var calls = new List<string>();
        var viewModel = Create((query, _, _) =>
        {
            calls.Add(query);
            return Task.FromResult<IReadOnlyList<SearchHit>>([Hit(query.Length == 0 ? "frequent" : query)]);
        }, debounce: 0);

        await viewModel.ShowAsync();
        viewModel.Query = "editor";
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Equal("editor", viewModel.SelectedItem?.Entity.Id);

        viewModel.Query = "";
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Equal("frequent", viewModel.SelectedItem?.Entity.Id);

        viewModel.Query = "obsolete";
        viewModel.Clear();
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.DoesNotContain("obsolete", calls);
        Assert.Empty(viewModel.Results);
        Assert.False(viewModel.IsSearching);
    });

    [Theory]
    [InlineData(0, false, "The index hasn't been built yet.")]
    [InlineData(12, false, "Launch apps from search")]
    [InlineData(0, true, "Discovering apps")]
    [InlineData(12, true, "Indexing in background")]
    public Task BlankQueryExplainsMissingHistoryOrIndex(int count, bool indexing, string message) => OnDispatcherAsync(async () =>
    {
        var viewModel = Create((_, _, _) => Task.FromResult<IReadOnlyList<SearchHit>>([]),
            indexState: () => (count, indexing));
        await viewModel.ShowAsync();
        Assert.Empty(viewModel.Results);
        Assert.Equal(-1, viewModel.SelectedIndex);
        Assert.StartsWith(message, viewModel.Status);
        viewModel.Clear();
    });

    [Fact]
    public Task OlderSearchCannotReplaceResultsOrClearTheCurrentBusyState() => OnDispatcherAsync(async () =>
    {
        var search = new ControlledSearch();
        var viewModel = Create(search.Run);
        var opening = viewModel.ShowAsync();
        var initial = search.Requests[^1];

        viewModel.Query = "editor";
        var typed = viewModel.FlushPendingSearchAsync();
        var current = search.Requests[^1];
        Assert.True(initial.Token.IsCancellationRequested);

        initial.Completion.SetResult([Hit("stale")]);
        await opening;
        Assert.True(viewModel.IsSearching);
        Assert.Empty(viewModel.Results);

        current.Completion.SetResult([Hit("editor")]);
        await typed;
        Assert.Equal("editor", Assert.Single(viewModel.Results).Entity.Id);
        Assert.False(viewModel.IsSearching);

        viewModel.Query = "";
        var cleared = viewModel.FlushPendingSearchAsync();
        var clearing = search.Requests[^1];
        viewModel.Query = "other";
        var other = viewModel.FlushPendingSearchAsync();
        search.Requests[^1].Completion.SetResult([Hit("other")]);
        await other;
        clearing.Completion.SetResult([Hit("frequent")]);
        await cleared;
        Assert.Equal("other", Assert.Single(viewModel.Results).Entity.Id);
        viewModel.Clear();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DismissedSearchCannotRepopulateOrChangeStatusAfterReopening(bool reopen) => OnDispatcherAsync(async () =>
    {
        var search = new ControlledSearch();
        var viewModel = Create(search.Run);
        var old = viewModel.ShowAsync();
        var initial = search.Requests[^1];
        viewModel.Clear();
        Assert.True(initial.Token.IsCancellationRequested);

        if (reopen)
        {
            var fresh = viewModel.ShowAsync();
            search.Requests[^1].Completion.SetResult([Hit("fresh")]);
            await fresh;
        }

        var status = viewModel.Status;
        initial.Completion.SetException(new InvalidOperationException("Stale search failed"));
        await old;
        Assert.Equal(status, viewModel.Status);
        Assert.False(viewModel.IsSearching);
        Assert.Equal(reopen ? ["fresh"] : Array.Empty<string>(), viewModel.Results.Select(r => r.Entity.Id));
        viewModel.Clear();
    });

    [Fact]
    public Task ChangedLimitOwnsResultsEvenIfTheOlderRequestFinishesLast() => OnDispatcherAsync(async () =>
    {
        var search = new ControlledSearch();
        var viewModel = Create(search.Run);
        var opening = viewModel.ShowAsync();
        var initial = search.Requests[^1];

        viewModel.ApplyResultLimit(3);
        var current = search.Requests[^1];
        Assert.Equal(3, current.Limit);
        Assert.True(initial.Token.IsCancellationRequested);
        var refreshed = WhenIdleAsync(viewModel);
        current.Completion.SetResult([Hit("one"), Hit("two"), Hit("three")]);
        await refreshed;
        initial.Completion.SetResult(Enumerable.Range(0, 8).Select(i => Hit($"old-{i}")).ToArray());
        await opening;
        Assert.Equal(["one", "two", "three"], viewModel.Results.Select(r => r.Entity.Id));
        viewModel.Clear();
    });

    [Fact]
    public Task EnterOnFirstOpeningFlushesDefaultsAndPreservesLaunchOptions() => OnDispatcherAsync(async () =>
    {
        var search = new ControlledSearch();
        var launches = new List<(string Id, LaunchOptions Options)>();
        var viewModel = Create(search.Run, (entity, options, _) =>
        {
            launches.Add((entity.Id, options));
            return Task.CompletedTask;
        });
        var opening = viewModel.ShowAsync();
        var initial = search.Requests[^1];
        var options = new LaunchOptions { RunAsAdministrator = true };
        var launch = viewModel.TryLaunchSelectedAsync(options);
        Assert.Empty(launches);
        Assert.False(await viewModel.TryLaunchSelectedAsync(options));

        search.Requests[^1].Completion.SetResult([Hit("frequent")]);
        Assert.True(await launch);
        Assert.Equal(("frequent", options), Assert.Single(launches));
        initial.Completion.SetResult([Hit("stale")]);
        await opening;
        Assert.Equal("frequent", viewModel.SelectedItem?.Entity.Id);
        viewModel.Clear();
    });

    [Theory]
    [InlineData("type")]
    [InlineData("hide-reopen")]
    [InlineData("settings")]
    public Task PendingEnterCannotLaunchFromAnObsoleteContext(string change) => OnDispatcherAsync(async () =>
    {
        var search = new ControlledSearch();
        var launches = new List<string>();
        var viewModel = Create(search.Run, (entity, _, _) =>
        {
            launches.Add(entity.Id);
            return Task.CompletedTask;
        });
        var opening = viewModel.ShowAsync();
        search.Requests[^1].Completion.SetResult([Hit("initial")]);
        await opening;

        viewModel.Query = "editor";
        var launch = viewModel.TryLaunchSelectedAsync(default);
        var pending = search.Requests[^1];
        Task fresh;
        if (change == "hide-reopen")
        {
            viewModel.Clear();
            fresh = viewModel.ShowAsync();
        }
        else if (change == "settings")
        {
            viewModel.ApplyResultLimit(3);
            fresh = WhenIdleAsync(viewModel);
        }
        else
        {
            viewModel.Query = "other";
            fresh = viewModel.FlushPendingSearchAsync();
        }

        search.Requests[^1].Completion.SetResult([Hit("fresh")]);
        await fresh;
        pending.Completion.SetResult([Hit("editor")]);
        Assert.False(await launch);
        Assert.Empty(launches);
        Assert.Equal("fresh", viewModel.SelectedItem?.Entity.Id);
        viewModel.Clear();
    });

    [Fact]
    public Task FailedOrCanceledSearchCannotLaunchPreviouslyVisibleResults() => OnDispatcherAsync(async () =>
    {
        var search = new ControlledSearch();
        var launches = new List<string>();
        var viewModel = Create(search.Run, (entity, _, _) =>
        {
            launches.Add(entity.Id);
            return Task.CompletedTask;
        });
        var opening = viewModel.ShowAsync();
        search.Requests[^1].Completion.SetResult([Hit("initial")]);
        await opening;
        viewModel.Query = "missing";
        var launch = viewModel.TryLaunchSelectedAsync(default);
        search.Requests[^1].Completion.SetException(new InvalidOperationException("Search failed"));
        Assert.False(await launch);
        Assert.Empty(launches);
        Assert.Equal("Search failed; see log for details.", viewModel.Status);

        using var cancellation = new CancellationTokenSource();
        var canceled = viewModel.TryLaunchSelectedAsync(default, cancellation.Token);
        cancellation.Cancel();
        search.Requests[^1].Completion.SetResult([Hit("canceled")]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
        Assert.Empty(launches);
        viewModel.Clear();
    });

    [Fact]
    public Task LaunchCompletionDoesNotDismissANewerOpening() => OnDispatcherAsync(async () =>
    {
        var launched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel = Create((_, _, _) => Task.FromResult<IReadOnlyList<SearchHit>>([Hit("frequent")]),
            (_, _, _) => launched.Task);
        await viewModel.ShowAsync();
        var launch = viewModel.TryLaunchSelectedAsync(default);
        viewModel.Clear();
        await viewModel.ShowAsync();
        launched.SetResult();
        Assert.False(await launch);
        Assert.Equal("frequent", viewModel.SelectedItem?.Entity.Id);
        viewModel.Clear();
    });

    private static OverlayViewModel Create(
        Func<string, int, CancellationToken, Task<IReadOnlyList<SearchHit>>> search,
        Func<Entity, LaunchOptions, CancellationToken, Task>? launch = null,
        int limit = 8,
        Func<(int Count, bool IsIndexing)>? indexState = null,
        int debounce = 2000) =>
        new(new AppSettings { ResultLimit = limit, SearchDebounceMilliseconds = debounce }, search,
            launch ?? ((_, _, _) => Task.CompletedTask),
            (_, _) => Task.FromResult<ImageSource?>(null), indexState ?? (() => (30, false)));

    private static SearchHit Hit(string id) => new()
    {
        Entity = new Entity
        {
            Id = id, DisplayName = id, Source = "test", Kind = EntityKind.Application,
            LaunchKind = LaunchKind.Executable, LaunchTarget = $"{id}.exe"
        },
        Score = 1
    };

    private static Task WhenIdleAsync(OverlayViewModel viewModel)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(OverlayViewModel.IsSearching) && !viewModel.IsSearching)
            {
                viewModel.PropertyChanged -= Changed;
                completion.TrySetResult();
            }
        }
        viewModel.PropertyChanged += Changed;
        return completion.Task;
    }

    private static async Task OnDispatcherAsync(Func<Task> test)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    await test();
                    completion.SetResult();
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private sealed class ControlledSearch
    {
        internal sealed record Request(string Query, int Limit, CancellationToken Token)
        {
            public TaskCompletionSource<IReadOnlyList<SearchHit>> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public List<Request> Requests { get; } = [];

        public Task<IReadOnlyList<SearchHit>> Run(string query, int limit, CancellationToken token)
        {
            var request = new Request(query, limit, token);
            Requests.Add(request);
            // Deliberately ignores cancellation: ownership checks must also reject late completions.
            return request.Completion.Task;
        }
    }
}
