using System.ComponentModel;
using XboxBridge.App.Shared;
using XboxBridge.Core.Abstractions;
using XboxBridge.Core.Games;
using XboxBridge.Core.XboxLibrary;

namespace XboxBridge.Tests.App;

[TestClass]
public sealed class SharedTests
{
    [TestMethod]
    public void EveryLibraryProblem_HasItsOwnMessage()
    {
        string[] messages = Enum.GetValues<LibraryProblem>()
            .Select(problem => ProblemMessages.Describe(new LibraryException(problem)))
            .ToArray();

        CollectionAssert.AllItemsAreUnique(messages);
        CollectionAssert.DoesNotContain(messages, ProblemMessages.Unknown);
        Assert.AreEqual(
            "The Xbox app overwrote the change. If you're in Xbox mode, try again from the desktop.",
            ProblemMessages.Describe(new LibraryException(LibraryProblem.ChangesLost)));
    }

    [TestMethod]
    public void EveryExpectedFailure_HasAMessage()
    {
        Exception[] failures =
        [
            new StateReadOnlyException(), new GameGoneException(), new InvalidApiKeyException(), new InvalidImageException(),
            new HttpRequestException(), new TaskCanceledException(), new TimeoutException(), new IOException(),
            new UnauthorizedAccessException(), new Win32Exception(2),
        ];

        foreach (Exception failure in failures)
        {
            Assert.AreNotEqual(ProblemMessages.Unknown, ProblemMessages.Describe(failure), failure.GetType().Name);
        }

        Assert.DoesNotContain("add", ProblemMessages.Describe(new StateReadOnlyException())); // it stops other changes too
        Assert.Contains("Portal", ProblemMessages.Describe(new DuplicateGameException("Portal")));
        Assert.AreEqual(ProblemMessages.Unknown, ProblemMessages.Describe(new FormatException("secret detail")));
    }

    [TestMethod]
    public async Task LatestOnly_DropsTheLateResult_EvenIfItIgnoresCancelling()
    {
        LatestOnly work = new();
        TaskCompletionSource<string> slow = new();
        List<string> shown = [];
        Task first = work.RunAsync(_ => slow.Task, Show);
        await work.RunAsync(_ => Task.FromResult("second"), Show);

        slow.SetResult("first");
        await first;

        CollectionAssert.AreEqual(new[] { "second" }, shown);
        Assert.IsFalse(work.IsBusy);

        Task Show(string text, CancellationToken ct)
        {
            shown.Add(text);
            return Task.CompletedTask;
        }
    }

    [TestMethod]
    public async Task LatestOnly_StaleFailureIsDropped_ButTheLatestIsThrown()
    {
        LatestOnly work = new();
        TaskCompletionSource<string> slow = new();
        Task first = work.RunAsync(_ => slow.Task, (_, _) => Task.CompletedTask);
        Task second = work.RunAsync<string>(_ => throw new IOException(), (_, _) => Task.CompletedTask);

        slow.SetException(new IOException());

        await first;
        await Assert.ThrowsExactlyAsync<IOException>(() => second);
        Assert.IsFalse(work.IsBusy);
    }

    [TestMethod]
    public async Task LibraryWork_Finish_StopsWhatCanStop_AndWaitsForTheRest()
    {
        LibraryWork work = new();
        TaskCompletionSource adding = new();
        TaskCompletionSource writing = new();
        Task first = work.RunAsync(() => adding.Task, stop: () => adding.SetException(new IOException()));
        Task second = work.RunAsync(() => writing.Task);

        Task finish = work.FinishAsync();
        await Assert.ThrowsExactlyAsync<IOException>(() => first);
        Assert.IsFalse(finish.IsCompleted);
        Assert.IsTrue(work.IsRunning);

        writing.SetResult();
        await finish.WaitAsync(TimeSpan.FromSeconds(5));
        await second;
        Assert.IsFalse(work.IsRunning);
    }

    [TestMethod]
    public async Task LibraryWork_WithNothingRunning_FinishesAtOnce()
    {
        LibraryWork work = new();
        await work.RunAsync(() => Task.CompletedTask);

        Assert.IsFalse(work.IsRunning);
        Assert.IsTrue(work.FinishAsync().IsCompletedSuccessfully);
    }

    [TestMethod]
    public async Task LatestOnly_Cancel_StopsTheWork()
    {
        LatestOnly work = new();
        Task running = work.RunAsync(
            async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return 1;
            },
            (_, _) => throw new AssertFailedException("shown after cancelling"));
        Assert.IsTrue(work.IsBusy);

        work.Cancel();

        await running;
        Assert.IsFalse(work.IsBusy);
    }

    [TestMethod]
    public async Task DialogTurns_ASecondClickIsIgnored_ButWhatMustBeSaidWaits()
    {
        DialogTurns turns = new();
        TaskCompletionSource<string?> open = new();
        Task<string?> first = turns.AskAsync(() => open.Task);

        Assert.IsNull(await turns.AskAsync(() => Task.FromResult<string?>("second")));
        Task<string?> waiting = turns.AskInTurnAsync(() => Task.FromResult<string?>("third"));
        Assert.IsFalse(waiting.IsCompleted);

        open.SetResult("first");
        Assert.AreEqual("first", await first);
        Assert.AreEqual("third", await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [TestMethod]
    public async Task DialogTurns_AFailedDialog_FreesTheTurn()
    {
        DialogTurns turns = new();
        await Assert.ThrowsExactlyAsync<IOException>(() => turns.AskAsync<string>(() => throw new IOException()));

        Assert.AreEqual("next", await turns.AskAsync(() => Task.FromResult<string?>("next")));
    }
}
