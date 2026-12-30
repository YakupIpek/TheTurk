using System.Numerics;
using System.Runtime.CompilerServices;
using TheTurk.Bitboards;

namespace TheTurk.Engine;

public enum HashEntryType : byte
{
    None,
    Exact,
    LowerBound, // fail high
    UpperBound  // fail low
}

public struct TEntry
{
    public ulong Hash;
    public int Score;
    public Move BestMove;
    public int Age;
    public short Depth;
    public HashEntryType Flag;

    public static int SizeOf() => Unsafe.SizeOf<TEntry>();
}

public class TranspositionTable
{
    public readonly TEntry[] table;
    private readonly ulong mask;
    private int currentAge;

    public TranspositionTable(int sizeMB)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sizeMB);
        long capacity = (long)sizeMB * 1024 * 1024 / TEntry.SizeOf();
        int size = 1 << BitOperations.Log2((ulong)Math.Min(capacity, Array.MaxLength));
        table = new TEntry[size];
        mask = (ulong)(size - 1);
    }

    public void IncrementAge() => currentAge++;

    public void Store(ulong hash, int depth, int height, int score, HashEntryType flag, Node<Move>? bestMove)
        => StoreMove(hash, depth, height, score, flag, bestMove?.Value ?? default);

    internal void StoreMove(ulong hash, int depth, int height, int score, HashEntryType flag, Move bestMove)
    {
        ref var entry = ref table[hash & mask];
        if (entry.Flag != HashEntryType.None && currentAge - entry.Age <= 2)
        {
            if (entry.Depth > depth || (entry.Depth == depth &&
                entry.Flag == HashEntryType.Exact && flag != HashEntryType.Exact))
                return;
        }

        if (ChessEngine.GetCheckmateInfo(score).IsCheckmate)
            score += Math.Sign(score) * height;

        entry = new TEntry
        {
            Hash = hash, Depth = checked((short)depth), Score = score,
            Flag = flag, BestMove = bestMove, Age = currentAge
        };
    }

    private static Node<Move>? AsNode(Move move) =>
        move.Flags == Piece.None ? null : new Node<Move>(move);

    public Node<Move>? TryGetBestMove(ulong hash, int depth)
    {
        ref readonly var entry = ref table[hash & mask];
        return entry.Hash == hash && entry.Depth >= depth ? AsNode(entry.BestMove) : null;
    }

    public (bool Valid, int Score, Node<Move>? BestMove) TryGetBestMove(
        ulong hash, int depth, int height, bool isPvNode, int alpha, int beta)
    {
        ref readonly var entry = ref table[hash & mask];
        if (entry.Flag == HashEntryType.None || entry.Hash != hash || currentAge - entry.Age > 2)
            return (false, 0, null);

        var move = AsNode(entry.BestMove);
        if (entry.Depth < depth)
            return (false, 0, move);

        int score = entry.Score;
        if (ChessEngine.GetCheckmateInfo(score).IsCheckmate)
            score -= Math.Sign(score) * height;

        bool valid = entry.Flag switch
        {
            HashEntryType.Exact => !isPvNode,
            HashEntryType.LowerBound => score >= beta,
            HashEntryType.UpperBound => score <= alpha,
            _ => false
        };
        return (valid, valid ? score : 0, move);
    }
}
