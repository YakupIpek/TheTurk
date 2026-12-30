using System.Text;
using System.Threading.Channels;
using TheTurk.Bitboards;

namespace TheTurk.Engine;

public class UCIProtocol
{
    public ChessEngine engine;
    public BoardState board;
    private readonly List<(ulong Key, bool Cancel)> positionHistory = [];

    public UCIProtocol()
    {
        engine = new ChessEngine();
        board = Notation.GetStartingPosition();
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

            if (input == null) { writer.TryComplete(); return; }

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
                engine = new ChessEngine(); //? remove or keep it ?
                board = Notation.GetStartingPosition();
                ApplyMoves([]);
                break;

            case ["position", "fen", string f, string e, string n, string s, string t, string r, "moves", .. var moves]:

                board = Notation.GetBoardState(string.Join(' ', f, e, n, s, t, r));
                ApplyMoves(moves);

                break;

            case ["position", "fen", .. var fen]:

                board = Notation.GetBoardState(string.Join(' ', fen));
                ApplyMoves([]);

                break;

            case ["position", "startpos"]:
                board = Notation.GetStartingPosition();
                ApplyMoves([]);
                break;

            case ["position", "startpos", "moves", .. var moves]:
                board = Notation.GetStartingPosition();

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
                ShowBoard();
                break;

            case ["zobrist"]:
                Console.WriteLine(board.ZobristKey);
                break;

            case ["quit"]:
                Environment.Exit(0);
                break;

            default:
                Console.WriteLine("[DEBUG] Unknown command!");
                break;
        }
    }

    private void ShowBoard()
    {
        const string pieces = "KQRBNPkqrbnp";
        const string symbols = "♔♕♖♗♘♙♚♛♜♝♞♟";
        bool color = !Console.IsOutputRedirected;
        var foreground = Console.ForegroundColor;
        var background = Console.BackgroundColor;

        void RestoreColors()
        {
            if (!color) return;
            Console.BackgroundColor = background;
            Console.ForegroundColor = foreground;
        }

        try
        {
            for (int rank = 7; rank >= 0; rank--)
            {
                for (int row = 0; row < 3; row++)
                {
                    Console.Write(row == 1 ? $" {rank + 1} " : "   ");
                    for (int file = 0; file < 8; file++)
                    {
                        var piece = board.GetPiece(rank * 8 + file);
                        int index = pieces.IndexOf(Notation.GetChar(piece));
                        if (color)
                        {
                            Console.BackgroundColor = (rank + file) % 2 == 0
                                ? ConsoleColor.DarkGray : ConsoleColor.Gray;
                            Console.ForegroundColor = index < 6 ? ConsoleColor.White : ConsoleColor.Black;
                        }
                        char center = row == 1 && index >= 0 ? symbols[index] : ' ';
                        Console.Write($"  {center}  ");
                    }
                    RestoreColors();
                    Console.WriteLine();
                }
            }
            Console.WriteLine("     a    b    c    d    e    f    g    h");
            Console.WriteLine(board.SideToMove == Color.White ? "White to move" : "Black to move");
        }
        finally
        {
            RestoreColors();
        }
    }

    public void ApplyMoves(params string[] moves)
    {
        positionHistory.Clear();
        positionHistory.Add((board.ZobristKey, false));

        foreach (var moveNotation in moves)
        {
            var from = Notation.GetSquare(moveNotation);//convert string notation coordinate

            var move = Notation.GetMoveUci(board, moveNotation);

            var next = new BoardState();

            if (!next.Play(board, move))
            {
                Console.WriteLine("illegal move : " + moveNotation);
                return;
            }

            var cancel = move.CapturedPieceType() is not Piece.None || move.MovingPieceType() is Piece.Pawn;

            if (cancel)
                positionHistory.Clear();

            positionHistory.Add((next.ZobristKey, cancel));

            board = next;
        }
    }

    private bool TryGetClockBudget(string[] options, out int budget)
    {
        budget = 0;
        bool white = board.SideToMove == Color.White;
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
        var next = new BoardState();
        var fallback = new MoveGen(board).GenerateMoves()
            .FirstOrDefault(move => next.PlayWithoutHashAndEval(board, move));
        if (fallback.Equals(default(Move)))
        {
            Console.WriteLine("bestmove 0000");
            return;
        }

        // Run consumes the repetition history, even when the GUI repeats go.
        engine.RepetitionDetector = new RepetitionDetector();
        foreach (var (key, cancel) in positionHistory)
            engine.RepetitionDetector.Add(key, cancel);

        var bestMove = fallback;
        foreach (var result in engine.Run(board, time))
        {
            WriteOutput(result);
            if (result.BestLine.Count > 0)
                bestMove = result.BestLine[0];
        }

        Console.WriteLine("bestmove " + bestMove);
    }

    public static void WriteOutput(EngineResult result)
    {
        if (result.BestLine.Any())
        {
            var score = result.MateIn != 0 ? $"mate {result.MateIn}" : $"cp {result.Score}";

            Console.Write($"info depth {result.Ply} score {score} nodes {result.NodesCount} time {result.ElapsedTime} pv ");

            foreach (var move in result.BestLine ?? [])
            {
                Console.Write(move + " ");
            }

            Console.WriteLine();
        }
    }

}
