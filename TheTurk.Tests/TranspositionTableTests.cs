using Microsoft.VisualStudio.TestTools.UnitTesting;
using TheTurk.Bitboards;
using TheTurk.Engine;

namespace TheTurk.Tests;

[TestClass]
public class TranspositionTableTests
{
    [TestMethod]
    public void PreserveDeepExactScoreUntilItExpires()
    {
        var table = new TranspositionTable(1);
        const ulong hash = 42;
        ulong collision = hash + (ulong)table.table.Length;
        table.Store(hash, 8, 0, 70, HashEntryType.Exact, null);
        table.Store(collision, 2, 0, 5, HashEntryType.Exact, null);
        table.Store(hash, 8, 0, 4, HashEntryType.LowerBound, null);

        var saved = table.TryGetBestMove(hash, 8, 0, false, 0, 1);
        Assert.IsTrue(saved.Valid);
        Assert.AreEqual(70, saved.Score);
        Assert.IsFalse(table.TryGetBestMove(collision, 2, 0, false, 0, 1).Valid);

        for (int i = 0; i < 3; i++)
            table.IncrementAge();

        table.Store(collision, 2, 0, 5, HashEntryType.Exact, null);
        Assert.IsTrue(table.TryGetBestMove(collision, 2, 0, false, 0, 1).Valid);
    }

    [DataTestMethod]
    [DataRow("4k3/3p4/8/4P3/8/8/8/4K3 b - - 0 1", true)]
    [DataRow("k3r3/3p4/8/4P3/8/8/8/4K3 b - - 0 1", false)]
    public void EnPassantOnlyChangesHashWhenLegal(string fen, bool canCapture)
    {
        var board = Notation.GetBoardState(fen);
        Assert.IsTrue(board.Play(Notation.GetMoveUci(board, "d7d5")));
        var incremental = board.ZobristKey;
        board.UpdateHash();
        Assert.AreEqual(incremental, board.ZobristKey);

        var skipped = new BoardState();
        skipped.PlayNullMove(board);
        var nullHash = skipped.ZobristKey;
        skipped.UpdateHash();
        Assert.AreEqual(nullHash, skipped.ZobristKey);

        board.EnPassant = 0;
        board.UpdateHash();
        Assert.AreEqual(canCapture, incremental != board.ZobristKey);
    }
}
