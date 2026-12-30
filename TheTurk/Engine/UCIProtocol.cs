using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using TheTurk.Moves;
using TheTurk.Pieces;

namespace TheTurk.Engine;

public class UCIProtocol
{
    public ChessEngine engine;

    public UCIProtocol()
    {
        engine = new ChessEngine(new Board());
    }

    public async Task Start()
    {
        var channel = Channel.CreateUnbounded<string[]>(new() { SingleReader = true, SingleWriter = true });

        var listener = CommandListener(channel.Writer);

        var handler = CommandHandlerAsync(channel.Reader);

        await Task.WhenAll(listener, handler);

    }

    public async Task CommandListener(ChannelWriter<string[]> writer)
    {

        using var stream = Console.OpenStandardInput();
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (true)
        {
            var input = await reader.ReadLineAsync();

            if (input == null)
            {
                writer.TryComplete();
                return;
            }

            var command = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (engine.ExitRequested)
            {
                continue;
            }

            if (command is ["stop"])
            {
                engine.ExitRequested = true;
                continue;
            }

            await writer.WriteAsync(command);
        }
    }

    private async Task CommandHandlerAsync(ChannelReader<string[]> reader)
    {

        await foreach (var command in reader.ReadAllAsync())
        {
            ProcessCommand(command);
        }
    }

    public void ProcessCommand(string[] command)
    {
        switch (command)
        {
            case []: break;
            case ["uci"]:
                Console.WriteLine("id name TheTurk");
                Console.WriteLine("id author Yakup Ipek");
                Console.WriteLine("uciok");
                break;

            case ["isready"]:
                Console.WriteLine("readyok");
                break;

            case ["ucinewgame"]:
                engine = new ChessEngine(new Board());
                break;

            case ["position", "fen", string f, string e, string n, string s, string t, string r, "moves", .. var moves]:
                engine.Board.SetUpBoard(string.Join(' ', f, e, n, s, t, r));
                ApplyMoves(moves);
                break;

            case ["position", "fen", .. var fen]:
                engine.Board.SetUpBoard(string.Join(' ', fen));
                break;

            case ["position", "startpos"]:
                engine.Board.SetUpBoard();
                break;

            case ["position", "startpos", "moves", .. var moves]:
                engine.Board.SetUpBoard();
                ApplyMoves(moves);
                break;

            case ["go", "movetime", string time] when int.TryParse(time, out var duration):
                HandleGo(duration);
                break;

            case ["go", "infinite"]:
                HandleGo(int.MaxValue);
                break;

            case ["go", .. var options] when TryGetClockBudget(options, out var budget):
                HandleGo(budget);
                break;

            case ["show"]:
                engine.Board.ShowBoard();
                break;

            case ["zobrist"]:
                Console.WriteLine(engine.Board.ZobristKey);
                break;

            case ["quit"]:
                Environment.Exit(0);
                break;

            default:
                Console.WriteLine("[DEBUG] Unknown command!");
                break;
        }
    }

    public void ApplyMoves(string[] moves)
    {
        foreach (var moveNotation in moves)
        {
            var from = Coordinate.NotationToSquare(moveNotation);//convert string notation coordinate

            var board = engine.Board;
            var king = board.Side == Color.White ? board.WhiteKing : board.BlackKing;

            var move = from.GetPiece(engine.Board)
                           .GenerateMoves(engine.Board)
                           .FirstOrDefault(m => m.IONotation() == moveNotation);

            if (move is null)
            {
                Console.WriteLine("illegal move : " + moveNotation);
                return;
            }

            var state = board.MakeMove(move);

            var attacked = king.From.IsAttackedSquare(board, king.OppenentColor);

            if (attacked)
            {
                Console.WriteLine($"illegal move : {moveNotation} - Reason : King exposed to check.");

                board.UndoMove(move, state);
                return;
            }

            board.ThreeFoldRepetetion.TrimGameHistory();
        }
    }

    private bool TryGetClockBudget(string[] options, out int budget)
    {
        budget = 0;
        bool white = engine.Board.Side == Color.White;
        int remaining = -1;
        int increment = 0;
        int moves = 30;
        for (int i = 0; i + 1 < options.Length; i++)
        {
            if (!int.TryParse(options[i + 1], out int value) || value < 0)
                continue;

            if (options[i] == (white ? "wtime" : "btime"))
                remaining = value;
            else if (options[i] == (white ? "winc" : "binc"))
                increment = value;
            else if (options[i] == "movestogo" && value > 0)
                moves = value;
        }

        if (remaining < 0)
            return false;

        // Reserve time for scheduling and communication with the GUI.
        int available = Math.Max(1, remaining - Math.Max(10, remaining / 20));
        budget = (int)Math.Clamp((long)available / moves + increment * 3L / 4, 1, available);
        return true;
    }

    private void HandleGo(int time)
    {
        var bestMove = engine.Board.GenerateMoves().FirstOrDefault();
        if (bestMove is null)
        {
            Console.WriteLine("bestmove 0000");
            return;
        }

        foreach (var result in engine.Run(time))
        {
            WriteOutput(result);
            if (result.BestLine.Count > 0)
                bestMove = result.BestLine[0];
        }

        Console.WriteLine("bestmove " + bestMove.IONotation());
    }

    public static void WriteOutput(EngineResult result)
    {
        if (result.BestLine.Any())
        {
            var score = result.MateIn != 0 ? $"mate {result.MateIn}" : $"cp {result.Score}";

            Console.Write($"info depth {result.Ply} score {score} nodes {result.NodesCount} time {result.ElapsedTime} pv ");

            foreach (var move in result.BestLine ?? [])
            {
                Console.Write(move.IONotation() + " ");
            }

            Console.WriteLine();
        }
    }

}
