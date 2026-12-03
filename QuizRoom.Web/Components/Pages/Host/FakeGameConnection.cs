using System.Collections.Concurrent;
using QuizRoom.Contracts;

namespace QuizRoom.Web.Components.Pages.Host;

/// <summary>
/// Имитация SignalR-подключения ведущего для автономной разработки и тестирования UI
/// до подключения реального GameHub. Работает по контрактам из QuizRoom.Contracts.
/// </summary>
public sealed class FakeGameConnection : IAsyncDisposable
{
    private static readonly ConcurrentDictionary<string, FakeRoomSession> Sessions = new();
    private static readonly string[] SampleNicks =
    [
        "Алексей", "Мария", "Дмитрий", "София", "Иван", "Анна", "Максим", "Елена"
    ];

    private readonly IQuizService _quizService;
    private FakeRoomSession? _attachedSession;

    public FakeGameConnection(IQuizService quizService)
    {
        _quizService = quizService;
    }

    public event Action<string, int>? PlayerJoined;
    public event Action? GameStarted;
    public event Action<QuestionForPlayerDto>? QuestionStarted;
    public event Action<int, int>? AnswerCountChanged;
    public event Action<HostQuestionResultDto>? HostQuestionEnded;
    public event Action<List<LeaderboardEntryDto>>? GameEnded;

    /// <summary>
    /// Создаёт фейковую игровую комнату по викторине.
    /// Возвращает ошибку «Викторина без вопросов», если викторина пуста или не найдена.
    /// </summary>
    public async Task<CreateRoomResult> CreateRoomAsync(int hostId, int quizId)
    {
        var quiz = await _quizService.GetQuizAsync(quizId);
        if (quiz is null || quiz.Questions.Count == 0)
        {
            return new CreateRoomResult(false, null, "Викторина без вопросов");
        }

        string code;
        do
        {
            code = Random.Shared.Next(100000, 999999).ToString();
        }
        while (Sessions.ContainsKey(code));

        var session = new FakeRoomSession(code, hostId, quiz);
        Sessions[code] = session;
        Attach(code);

        return new CreateRoomResult(true, code, null);
    }

    /// <summary>
    /// Привязывает текущий экземпляр соединения к существующей комнате по её коду.
    /// </summary>
    public bool Attach(string roomCode)
    {
        if (!Sessions.TryGetValue(roomCode, out var session))
        {
            return false;
        }

        if (_attachedSession is not null && !ReferenceEquals(_attachedSession, session))
        {
            Detach();
        }

        if (!ReferenceEquals(_attachedSession, session))
        {
            _attachedSession = session;
            session.PlayerJoined += OnSessionPlayerJoined;
            session.GameStarted += OnSessionGameStarted;
            session.QuestionStarted += OnSessionQuestionStarted;
            session.AnswerCountChanged += OnSessionAnswerCountChanged;
            session.HostQuestionEnded += OnSessionHostQuestionEnded;
            session.GameEnded += OnSessionGameEnded;
        }

        return true;
    }

    /// <summary>
    /// Запускает фоновую имитацию подключения игроков в лобби по таймеру.
    /// </summary>
    public void StartLobbySimulation(string roomCode)
    {
        if (Sessions.TryGetValue(roomCode, out var session))
        {
            session.StartLobbySimulation();
        }
    }

    /// <summary>
    /// Ручное добавление тестового игрока в лобби (для быстрой отладки).
    /// </summary>
    public void SimulateJoinPlayer(string roomCode)
    {
        if (Sessions.TryGetValue(roomCode, out var session))
        {
            session.AddSimulatedPlayer();
        }
    }

    /// <summary>
    /// Возвращает снимок текущего состояния комнаты (игроки, статус, вопрос, итоги).
    /// </summary>
    public FakeRoomSnapshot? GetSnapshot(string roomCode)
    {
        return Sessions.TryGetValue(roomCode, out var session) ? session.GetSnapshot() : null;
    }

    /// <summary>
    /// Начинает игру и запускает первый вопрос. Возвращает false, если нет игроков.
    /// </summary>
    public Task<bool> StartGameAsync(string roomCode)
    {
        if (!Sessions.TryGetValue(roomCode, out var session))
        {
            return Task.FromResult(false);
        }

        bool started = session.StartGame();
        return Task.FromResult(started);
    }

    /// <summary>
    /// Запускает следующий вопрос или завершает игру, если вопросы закончились.
    /// </summary>
    public Task NextQuestionAsync(string roomCode)
    {
        if (Sessions.TryGetValue(roomCode, out var session))
        {
            session.StartNextQuestion();
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Досрочно завершает игру и рассылает итоговый рейтинг.
    /// </summary>
    public Task EndGameAsync(string roomCode)
    {
        if (Sessions.TryGetValue(roomCode, out var session))
        {
            session.EndGame();
        }

        return Task.CompletedTask;
    }

    private void Detach()
    {
        if (_attachedSession is null)
        {
            return;
        }

        _attachedSession.PlayerJoined -= OnSessionPlayerJoined;
        _attachedSession.GameStarted -= OnSessionGameStarted;
        _attachedSession.QuestionStarted -= OnSessionQuestionStarted;
        _attachedSession.AnswerCountChanged -= OnSessionAnswerCountChanged;
        _attachedSession.HostQuestionEnded -= OnSessionHostQuestionEnded;
        _attachedSession.GameEnded -= OnSessionGameEnded;
        _attachedSession = null;
    }

    private void OnSessionPlayerJoined(string nick, int total) => PlayerJoined?.Invoke(nick, total);
    private void OnSessionGameStarted() => GameStarted?.Invoke();
    private void OnSessionQuestionStarted(QuestionForPlayerDto q) => QuestionStarted?.Invoke(q);
    private void OnSessionAnswerCountChanged(int answered, int total) => AnswerCountChanged?.Invoke(answered, total);
    private void OnSessionHostQuestionEnded(HostQuestionResultDto res) => HostQuestionEnded?.Invoke(res);
    private void OnSessionGameEnded(List<LeaderboardEntryDto> lb) => GameEnded?.Invoke(lb);

    public ValueTask DisposeAsync()
    {
        Detach();
        return ValueTask.CompletedTask;
    }

    private sealed class FakeRoomSession
    {
        private readonly object _sync = new();
        private readonly List<FakePlayer> _players = new();
        private readonly List<QuestionEditDto> _questions;
        private readonly int _hostId;

        private CancellationTokenSource? _lobbyCts;
        private CancellationTokenSource? _questionCts;
        private RoomStatus _status = RoomStatus.Lobby;
        private int _currentQuestionIndex = -1;
        private QuestionForPlayerDto? _currentQuestionDto;
        private HostQuestionResultDto? _lastQuestionResult;
        private List<LeaderboardEntryDto>? _finalLeaderboard;
        private int _answeredCount;
        private int _nextNickIndex;

        public FakeRoomSession(string code, int hostId, QuizEditDto quiz)
        {
            Code = code;
            _hostId = hostId;
            QuizTitle = quiz.Title;
            _questions = quiz.Questions.OrderBy(q => q.OrderNum).ToList();
        }

        public string Code { get; }
        public string QuizTitle { get; }

        public event Action<string, int>? PlayerJoined;
        public event Action? GameStarted;
        public event Action<QuestionForPlayerDto>? QuestionStarted;
        public event Action<int, int>? AnswerCountChanged;
        public event Action<HostQuestionResultDto>? HostQuestionEnded;
        public event Action<List<LeaderboardEntryDto>>? GameEnded;

        public FakeRoomSnapshot GetSnapshot()
        {
            lock (_sync)
            {
                return new FakeRoomSnapshot(
                    Code,
                    QuizTitle,
                    _status,
                    _players.Select(p => p.Nick).ToList(),
                    _currentQuestionDto,
                    _answeredCount,
                    _players.Count,
                    _lastQuestionResult,
                    _finalLeaderboard);
            }
        }

        public void StartLobbySimulation()
        {
            lock (_sync)
            {
                if (_status != RoomStatus.Lobby || _lobbyCts is not null)
                {
                    return;
                }

                _lobbyCts = new CancellationTokenSource();
                var token = _lobbyCts.Token;

                _ = Task.Run(async () =>
                {
                    try
                    {
                        // Имитируем постепенный вход 4 игроков с интервалом 1.3 сек
                        for (int i = 0; i < 4; i++)
                        {
                            await Task.Delay(1300, token);
                            AddSimulatedPlayer();
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }, token);
            }
        }

        public void AddSimulatedPlayer()
        {
            string? addedNick = null;
            int total = 0;

            lock (_sync)
            {
                if (_status != RoomStatus.Lobby || _players.Count >= 30)
                {
                    return;
                }

                string baseNick = SampleNicks[_nextNickIndex % SampleNicks.Length];
                int suffix = _nextNickIndex / SampleNicks.Length;
                addedNick = suffix == 0 ? baseNick : $"{baseNick} {suffix + 1}";
                _nextNickIndex++;

                _players.Add(new FakePlayer(addedNick));
                total = _players.Count;
            }

            PlayerJoined?.Invoke(addedNick, total);
        }

        public bool StartGame()
        {
            lock (_sync)
            {
                if (_status != RoomStatus.Lobby || _players.Count == 0)
                {
                    return false;
                }

                _lobbyCts?.Cancel();
                _lobbyCts?.Dispose();
                _lobbyCts = null;
                _status = RoomStatus.Question;
            }

            GameStarted?.Invoke();
            StartNextQuestion();
            return true;
        }

        public void StartNextQuestion()
        {
            QuestionForPlayerDto dto;
            QuestionEditDto sourceQuestion;
            int totalPlayers;

            lock (_sync)
            {
                _questionCts?.Cancel();
                _questionCts?.Dispose();
                _questionCts = null;

                _currentQuestionIndex++;
                if (_currentQuestionIndex >= _questions.Count)
                {
                    EndGameInternal();
                    return;
                }

                _status = RoomStatus.Question;
                _answeredCount = 0;
                _lastQuestionResult = null;
                sourceQuestion = _questions[_currentQuestionIndex];
                int effectiveTimeLimit = sourceQuestion.TimeLimitSec > 0 ? sourceQuestion.TimeLimitSec : 30;

                dto = new QuestionForPlayerDto(
                    _currentQuestionIndex + 1,
                    _questions.Count,
                    sourceQuestion.Text,
                    effectiveTimeLimit,
                    DateTime.UtcNow,
                    sourceQuestion.Options
                        .Select((o, idx) => new OptionForPlayerDto(o.Id ?? (idx + 1), o.Text))
                        .ToList());

                _currentQuestionDto = dto;
                totalPlayers = _players.Count;
                _questionCts = new CancellationTokenSource();
            }

            QuestionStarted?.Invoke(dto);
            RunQuestionSimulation(sourceQuestion, dto, totalPlayers, _questionCts.Token);
        }

        public void EndGame()
        {
            List<LeaderboardEntryDto> leaderboard;
            lock (_sync)
            {
                _lobbyCts?.Cancel();
                _questionCts?.Cancel();
                leaderboard = BuildLeaderboardLocked();
                _finalLeaderboard = leaderboard;
                _status = RoomStatus.Finished;
            }

            GameEnded?.Invoke(leaderboard);
        }

        private void EndGameInternal()
        {
            var leaderboard = BuildLeaderboardLocked();
            _finalLeaderboard = leaderboard;
            _status = RoomStatus.Finished;
            _ = Task.Run(() => GameEnded?.Invoke(leaderboard));
        }

        private void RunQuestionSimulation(
            QuestionEditDto sourceQuestion,
            QuestionForPlayerDto dto,
            int totalPlayers,
            CancellationToken token)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    // Запускаем таймер вопроса и ответы фейковых игроков
                    var timeoutTask = Task.Delay(TimeSpan.FromSeconds(dto.TimeLimitSec), token);

                    for (int i = 0; i < totalPlayers; i++)
                    {
                        int delayMs = Random.Shared.Next(900, Math.Min(3500, dto.TimeLimitSec * 800));
                        await Task.Delay(delayMs, token);

                        int answered;
                        int total;
                        bool allAnswered;

                        lock (_sync)
                        {
                            if (_status != RoomStatus.Question || i >= _players.Count)
                            {
                                break;
                            }

                            double elapsed = (DateTime.UtcNow - dto.StartedAtUtc).TotalSeconds;
                            bool isCorrect = Random.Shared.NextDouble() < 0.65;
                            int points = Scoring.Calculate(isCorrect, elapsed, dto.TimeLimitSec);
                            _players[i].Score += points;

                            _answeredCount++;
                            answered = _answeredCount;
                            total = _players.Count;
                            allAnswered = answered >= total;
                        }

                        AnswerCountChanged?.Invoke(answered, total);

                        if (allAnswered)
                        {
                            CloseQuestion(sourceQuestion);
                            return;
                        }
                    }

                    await timeoutTask;
                    CloseQuestion(sourceQuestion);
                }
                catch (OperationCanceledException)
                {
                }
            }, token);
        }

        private void CloseQuestion(QuestionEditDto sourceQuestion)
        {
            HostQuestionResultDto result;

            lock (_sync)
            {
                if (_status != RoomStatus.Question)
                {
                    return;
                }

                _status = RoomStatus.QuestionResults;
                _questionCts?.Cancel();

                int correctId = sourceQuestion.Options
                    .Select((o, idx) => new { o.IsCorrect, Id = o.Id ?? (idx + 1) })
                    .FirstOrDefault(x => x.IsCorrect)?.Id ?? 1;

                var topLeaderboard = BuildLeaderboardLocked().Take(5).ToList();
                result = new HostQuestionResultDto(correctId, _answeredCount, _players.Count, topLeaderboard);
                _lastQuestionResult = result;
            }

            HostQuestionEnded?.Invoke(result);
        }

        private List<LeaderboardEntryDto> BuildLeaderboardLocked()
        {
            var ordered = _players
                .OrderByDescending(p => p.Score)
                .ThenBy(p => p.Nick, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var result = new List<LeaderboardEntryDto>(ordered.Count);
            int currentRank = 1;

            for (int i = 0; i < ordered.Count; i++)
            {
                if (i > 0 && ordered[i].Score < ordered[i - 1].Score)
                {
                    currentRank = i + 1;
                }

                result.Add(new LeaderboardEntryDto(currentRank, ordered[i].Nick, ordered[i].Score));
            }

            return result;
        }
    }

    private sealed class FakePlayer
    {
        public FakePlayer(string nick) => Nick = nick;
        public string Nick { get; }
        public int Score { get; set; }
    }
}

/// <summary>
/// Снимок состояния игровой комнаты для инициализации экранов ведущего.
/// </summary>
public sealed record FakeRoomSnapshot(
    string RoomCode,
    string QuizTitle,
    RoomStatus Status,
    List<string> Players,
    QuestionForPlayerDto? CurrentQuestion,
    int AnsweredCount,
    int TotalPlayers,
    HostQuestionResultDto? LastQuestionResult,
    List<LeaderboardEntryDto>? FinalLeaderboard);
