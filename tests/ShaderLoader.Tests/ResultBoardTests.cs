namespace ShaderLoader.Tests;

// What mods see of the loader: the gate that holds results back until Ready.
[TestClass]
public class ResultBoardTests
{
    private static ResultBoard<string> Board(List<Exception> errors = null) => new(e => errors?.Add(e));

    [TestMethod]
    public void NothingShowsBeforeReady()
    {
        var board = Board();
        board.Set("A", "built", null);
        board.Set("B", null, "why");
        Assert.IsNull(board.Built("A"));
        Assert.IsNull(board.Error("B"));
        board.RaiseReady();
        Assert.AreEqual("built", board.Built("A"));
        Assert.AreEqual("why", board.Error("B"));
        Assert.IsNull(board.Built("B"));
        Assert.IsNull(board.Built("Nobody"));
        Assert.IsNull(board.Error("A"));
    }

    [TestMethod]
    public void ReadyIsRaisedOnceAndALateSubscriberIsCalledAtOnce()
    {
        var board = Board();
        int early = 0, late = 0;
        board.AddReady(() => early++);
        board.RaiseReady();
        board.RaiseReady();
        board.AddReady(() => late++);
        Assert.AreEqual((1, 1), (early, late));
    }

    [TestMethod]
    public void ARemovedHandlerIsNotCalled()
    {
        var board = Board();
        int calls = 0;
        void Handler() => calls++;
        board.AddReady(Handler);
        board.RemoveReady(Handler);
        board.RaiseReady();
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    public void AThrowingHandlerDoesNotStopTheOthers()
    {
        var errors = new List<Exception>();
        var board = Board(errors);
        int calls = 0;
        board.AddReady(() => throw new InvalidOperationException("first"));
        board.AddReady(() => calls++);
        board.RaiseReady();
        Assert.AreEqual(1, calls);
        Assert.AreEqual("first", errors.Single().Message);
    }

    [TestMethod]
    public void FillMissingFillsOnlyShadersWithoutAResult()
    {
        var board = Board();
        board.Set("A", "built", null);
        board.Set("B", null, "own error");
        board.FillMissing(new[] { "A", "B", "C" }, "the loader failed");
        board.RaiseReady();
        Assert.AreEqual("built", board.Built("A"));
        Assert.IsNull(board.Error("A"));
        Assert.AreEqual("own error", board.Error("B"));
        Assert.AreEqual("the loader failed", board.Error("C"));
    }

    [TestMethod]
    public void ARefusalNeverShowsOnABuiltShader()
    {
        var board = Board();
        board.Set("Shared", "A's", null);
        board.Set("Y", "C's", null);
        board.Refuse(new[] { "Shared", "Y", "OnlyB" }, "refused");
        board.RaiseReady();
        Assert.AreEqual("A's", board.Built("Shared"));
        Assert.IsNull(board.Error("Shared"));
        Assert.IsNull(board.Error("Y"));
        Assert.AreEqual("C's", board.Built("Y"));
        Assert.AreEqual("refused", board.Error("OnlyB"));
        Assert.IsNull(board.Built("OnlyB"));
    }
}
