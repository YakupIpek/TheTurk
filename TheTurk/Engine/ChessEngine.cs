using System.Data;
using System.Diagnostics;
using TheTurk.Bitboards;

namespace TheTurk.Engine
{


    public static class ResultExtensions
    {
        public static (int score, Node<Move>? line) Negate(this (int score, Node<Move>? line) result) => (-result.score, result.line);
    }

    public partial class ChessEngine
    {
        public const int CheckMateValue = 1_000_000,
                         StaleMateValue = 0,
                         Draw = 0,
                         SearchDepthLimit = 100;

        private KillerMoves killerMoves;
        private HistoryMoves historyMoves;
        private int searchDepth;
        private long timeLimit;
        private Stopwatch elapsedTime;
        public bool ExitRequested { get; set; }

        const int Infinity = int.MaxValue;
        int nodes;
        public TranspositionTable TranspositionTable;
        public RepetitionDetector RepetitionDetector;
        private List<Move> bestLine;

        /// <summary>
        /// 
        /// </summary>
        /// <param name="board"></param>
        /// <param name="protocol">Protocol will be used to write output of bestline</param>
        public ChessEngine()
        {
            ExitRequested = false;
            elapsedTime = new Stopwatch();
            TranspositionTable = new TranspositionTable(100);
            RepetitionDetector = new RepetitionDetector();
        }

        public IEnumerable<EngineResult> Run(BoardState board, long timeLimit, int startDepth = 1)
        {
            try
            {
                foreach (var result in RunInternal(board, timeLimit, startDepth))
                {
                    yield return result;
                }
            }
            finally
            {
                ExitRequested = false;
            }
        }

        public static (bool IsCheckmate, int MateIn, int Score) GetCheckmateInfo(int score)
        {
            var sign = Math.Sign(score);

            score = sign * score; //abs()

            var isMate = score + 2000 > CheckMateValue;

            if (!isMate)
                return (false, 0, 0);

            var mateIn = CheckMateValue -  score;

            return (true, sign * mateIn, sign * score);
        }

        public static int GetCheckMateOrStaleMateScore(BoardState board, int height)
        {
            var mate = CheckMateValue - height;
            return board.InCheck() ? -mate : StaleMateValue;
        }

        /// <param name="timeLimit">Time limit in millisecond</param>
        /// <returns></returns>
        private IEnumerable<EngineResult> RunInternal(BoardState board, long timeLimit, int startDepth)
        {
            this.timeLimit = timeLimit;

            elapsedTime.Restart();
            ExitRequested = false;
            historyMoves = new HistoryMoves();
            killerMoves = new KillerMoves();
            bestLine = [];

            var alpha = -Infinity;
            var beta = Infinity;

            TranspositionTable.IncrementAge();

            if (RepetitionDetector.Indexes.Count == 0)
                RepetitionDetector.Add(board.ZobristKey, false);

            RepetitionDetector.Migrate();

            if (RepetitionDetector.IsRepetition)
            {
                yield return new(0, Draw, elapsedTime.ElapsedMilliseconds, 0, []);
                yield break;
            }

            searchDepth = startDepth;

            do
            {
                nodes = 0;

                var (score, pv) = Search(board, alpha, beta, searchDepth, height: 0, nullMoveActive: true, isCaptureMove: false, collectPV: true);

                if (!CanSearch())
                    yield break;

                var validScore = score > alpha && score < beta;

                if (validScore is not true)
                {
                    // Make full window search again
                    alpha = -Infinity;
                    beta = Infinity;
                    continue;
                }

                var window = 20;
                alpha = score - window; //Narrow Aspiration window
                beta = score + window;

                bestLine = [.. pv!];

                var result = new EngineResult(searchDepth, score, elapsedTime.ElapsedMilliseconds, nodes, bestLine);

                yield return result;

                if (GetCheckmateInfo(score) is { IsCheckmate: true, MateIn: var mateIn } && Math.Abs(mateIn) + 1 <= searchDepth)
                    yield break;

                if (searchDepth >= SearchDepthLimit)
                    yield break;

                searchDepth++;

            } while (CanSearch());
        }

        private bool CanSearch()
        {
            return HaveTime() && !ExitRequested || !bestLine.Any();
        }

        (int score, Node<Move>? line) Search(BoardState board, int alpha, int beta, int depth, int height, bool nullMoveActive, bool isCaptureMove, bool collectPV)
        {
            nodes++;

            //if time out or exit requested after 1st iteration,so leave thinking.
            if (!CanSearch())
                return (Draw, null);

            if (RepetitionDetector.IsRepetition)
                return (Draw, null);

            var isRoot = height == 0;
            var isLeaf = depth <= 0;

            if (Evaluation.IsInsufficientMatingMaterial(board) && !isRoot)
                return (Draw, null);

            var isPvNode = alpha + 1 != beta;

            var (valid, tScore, tMove) = TranspositionTable.TryGetBestMove(board.ZobristKey, depth, height, isPvNode, alpha, beta);

            if (valid)
            {
                return (tScore, tMove);
            }

            if (isLeaf)
            {
                var score = QuiescenceSearch(board, alpha, beta, height);

                return (score, null);
            }

            var moveGen = new MoveGen(board);
            var moves = moveGen.GenerateMoves();

            if (nullMoveActive && !isPvNode && !board.InCheck() && depth > 2 && !isCaptureMove)
            {
                var r = (depth > 6) ? 3 : 2; // Adaptive Null Move Reduction

                var next = new BoardState();
                next.PlayNullMove(board);

                var (score, _) = Search(next, -beta, -beta + 1, depth - r, height + 1, false, false, false).Negate();

                if (score >= beta)
                    return (score, null);
            }

            var movesIndex = -1;

            Node<Move>? variation = null;
            Move bestMove = default;

            var entryType = HashEntryType.UpperBound;
            var bestScore = -Infinity;

            var sortedMoves = SortMoves(board, moves, height, tMove?.Value);

            foreach (var move in sortedMoves)
            {
                var nextPosition = new BoardState();
                if (!nextPosition.Play(board, move))
                    continue;

                movesIndex++;

                RepetitionDetector.Add(nextPosition.ZobristKey, false);

                var score = 0;

                isCaptureMove = move.CapturedPieceType() is not Piece.None;

                bool? givesCheck = null;
                var importantMove = (movesIndex < 3) || depth >= 3 || move.IsPromotion() || move.IsEnPassant() || (isCaptureMove && movesIndex < 6) || (givesCheck ??= nextPosition.InCheck());

                Node<Move>? line = null;

                if (!importantMove)// Late Move Reduction
                {
                    (score, line) = Search(nextPosition, -beta, -alpha, depth - 3, height + 1, nullMoveActive: true, isCaptureMove, false).Negate();

                    importantMove = score > alpha && score < beta;
                }

                if (importantMove)
                {
                    var r = move.IsPromotion() || move.IsEnPassant() || (givesCheck ??= nextPosition.InCheck()) ? 0 : 1;

                    var pvNode = movesIndex == 0 &&  move.Equals(bestLine.ElementAtOrDefault(height));
                    (int score, Node<Move>? line) fullSearch(bool nullEnabled) => Search(nextPosition, -beta, -alpha, depth - r, height + 1, nullEnabled, isCaptureMove, collectPV).Negate();

                    if (pvNode) // Principal Variation Search in full
                        (score, line) = fullSearch(false);
                    else
                    {
                        //PVS null window
                        (score, line) = Search(nextPosition, -alpha - 1, -alpha, depth - 1, height + 1, nullMoveActive: true, isCaptureMove, false).Negate();

                        if (score > alpha && score < beta)
                            (score, line) = fullSearch(true);
                    }
                }

                RepetitionDetector.Remove();
                if (!CanSearch())
                    return (Draw, null);

                if (score > bestScore)
                {
                    bestScore = score;
                    bestMove = move;

                    if (score > alpha)
                    {
                        entryType = HashEntryType.Exact;
                        alpha = score;
                        historyMoves.AddMove(move);

                        if (collectPV)
                        {
                            variation = new Node<Move>(move, line);
                        }

                        if (alpha >= beta)
                        {
                            killerMoves.Add(move, height);

                            entryType = HashEntryType.LowerBound;
                            break;
                        }
                    }
                }
            }

            if (movesIndex == -1)
                return (GetCheckMateOrStaleMateScore(board, height), null);

            if (!CanSearch())
                return (Draw, null);

            TranspositionTable.StoreMove(board.ZobristKey, depth, height, bestScore, entryType, bestMove);

            return (bestScore, variation);
        }

        int QuiescenceSearch(BoardState board, int alpha, int beta, int depth)
        {
            nodes++;

            bool inCheck = board.InCheck();
            int bestScore = -Infinity;
            if (!inCheck)
            {
                bestScore = (int)board.SideToMove * Evaluation.Evaluate(board);
                if (bestScore >= beta)
                    return bestScore;

                alpha = Math.Max(alpha, bestScore);
            }

            var moveGen = new MoveGen(board);
            var moves = inCheck ? moveGen.GenerateMoves() : moveGen.GenerateQuiscenceMoves();

            foreach (var move in moves.OrderByDescending(move => move.MvvLvaScore()))
            {
                var nextPosition = new BoardState();
                if (!nextPosition.Play(board, move))
                    continue;

                // Quiet evasions can give check back and repeat a position.
                bool repeated = RepetitionDetector.Add(nextPosition.ZobristKey, false);
                int score = repeated ? Draw : -QuiescenceSearch(nextPosition, -beta, -alpha, depth + 1);
                RepetitionDetector.Remove();
                if (!CanSearch())
                    return Draw;

                if (score >= beta) // The move is too good
                    return score;

                if (score > bestScore)
                    bestScore = score;

                if (score > alpha)// Best move so far
                    alpha = score;
            }

            if (bestScore == -Infinity)
                return GetCheckMateOrStaleMateScore(board, depth);

            return bestScore;
        }


        /// <summary>
        /// Sort moves best to worst
        /// </summary>
        /// 
        /// <returns></returns>
        IEnumerable<Move> SortMoves(BoardState board, IEnumerable<Move> moves, int height, Move? tMove)
        {
            var killer = killerMoves.BestMoves.ElementAtOrDefault(height);
            var bestHistoryMove = board.SideToMove == Color.White ? historyMoves.WhiteBestMove : historyMoves.BlackBestMove;

            return moves.OrderByDescending(move =>
            {
                var priority = 0;

                if (move.CapturedPiece() is not Piece.None)
                    priority = move.MvvLvaScore();

                if (move.Equals(tMove))
                    priority += 1600;

                if (move.Equals(killer))
                    priority += 700;

                if (move.Equals(bestHistoryMove))
                    priority += 650;

                if (move.IsEnPassant())
                    priority += 400;

                if (move.IsPromotion())
                    priority += 400;

                return priority;
            });
        }

        bool HaveTime()
        {
            return timeLimit > elapsedTime.ElapsedMilliseconds;
        }
    }
}
