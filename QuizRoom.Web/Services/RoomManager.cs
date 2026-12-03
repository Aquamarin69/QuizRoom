using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using QuizRoom.Contracts;
using QuizRoom.Web.Data;

namespace QuizRoom.Web.Services;

/// <summary>Вариант ответа в памяти комнаты.</summary>
public sealed record GameOption(int Id, string Text, bool IsCorrect);

/// <summary>Вопрос в памяти комнаты (загружается из БД один раз при создании комнаты).</summary>
public sealed record GameQuestion(int Id, string Text, int TimeLimitSec, List<GameOption> Options);

/// <summary>
/// Игровое ядро: комнаты в памяти сервера (IRoomManager из Contracts.cs).
/// Время ответа считается на сервере. Очки считает Scoring.Calculate.
/// Регистрируется как Singleton: состояние общее для всех подключений.
/// </summary>
public class RoomManager : IRoomManager
{
    private const int MaxPlayers = 30;   // не более 30 игроков в комнате
    private const int TopCount = 5;      // размер краткого рейтинга

    // Все комнаты: ключ - код из 6 цифр
    private readonly ConcurrentDictionary<string, Room> _rooms = new();
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RoomManager> _log;

    public RoomManager(IServiceScopeFactory scopeFactory, ILogger<RoomManager> log)
    {
        _scopeFactory = scopeFactory;
        _log = log;
    }

    // ---------- Состояние (в БД не пишется) ----------

    private sealed class Player
    {
        public string Nick { get; init; } = "";
        public string ConnectionId { get; init; } = "";
        public int Score { get; set; }
        public int? AnswerOptionId { get; set; }       // ответ на текущий вопрос
        public DateTime? AnsweredAtUtc { get; set; }   // серверное время ответа
    }

    private sealed class Room
    {
        public object Lock { get; } = new();
        public string Code { get; init; } = "";
        public int QuizId { get; init; }
        public int HostId { get; init; }
        public string HostConnectionId { get; init; } = "";
        public List<GameQuestion> Questions { get; init; } = new();
        public List<Player> Players { get; } = new();
        public RoomStatus Status { get; set; } = RoomStatus.Lobby;
        public bool GameStarted { get; set; }          // после старта вход закрыт
        public int CurrentIndex { get; set; } = -1;
        public DateTime QuestionStartedUtc { get; set; }
    }

    // ---------- Создание комнаты ----------

    /// <summary>Создаёт комнату: только своя викторина, пустая отклоняется.</summary>
    public async Task<CreateRoomResult> CreateRoomAsync(int hostId, string hostConnectionId, int quizId)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Фильтр по HostId: чужую викторину запустить нельзя
        var quiz = await db.Quizzes
            .AsNoTracking()
            .Include(q => q.Questions).ThenInclude(x => x.Options)
            .FirstOrDefaultAsync(q => q.Id == quizId && q.HostId == hostId);

        if (quiz is null)
        {
            _log.LogWarning("Ведущий {HostId} не смог запустить викторину {QuizId}: не найдена", hostId, quizId);
            return new CreateRoomResult(false, null, "Викторина не найдена");
        }
        if (quiz.Questions.Count == 0)
        {
            _log.LogInformation("Ведущий {HostId}: викторина {QuizId} без вопросов", hostId, quizId);
            return new CreateRoomResult(false, null, "Викторина без вопросов");
        }

        var questions = quiz.Questions
            .OrderBy(x => x.OrderNum)
            .Select(x => new GameQuestion(x.Id, x.Text, x.TimeLimitSec,
                x.Options.OrderBy(o => o.Id)
                    .Select(o => new GameOption(o.Id, o.Text, o.IsCorrect))
                    .ToList()))
            .ToList();

        var code = CreateRoom(hostId, hostConnectionId, questions, quizId);
        return new CreateRoomResult(true, code, null);
    }

    /// <summary>Создаёт комнату из готового списка вопросов (без БД; используется и в тестах).</summary>
    public string CreateRoom(int hostId, string hostConnectionId, List<GameQuestion> questions, int quizId = 0)
    {
        while (true)
        {
            var code = Random.Shared.Next(100000, 1000000).ToString();   // 6 цифр
            var room = new Room
            {
                Code = code,
                QuizId = quizId,
                HostId = hostId,
                HostConnectionId = hostConnectionId,
                Questions = questions
            };
            if (_rooms.TryAdd(code, room))
            {
                _log.LogInformation("Запущена комната {Code}, викторина {QuizId}, вопросов: {Count}",
                    code, quizId, questions.Count);
                return code;
            }
        }
    }

    // ---------- Подключение игроков ----------

    /// <summary>Вход игрока по коду и нику.</summary>
    public JoinResult JoinRoom(string code, string nick, string connectionId)
    {
        if (!_rooms.TryGetValue(code ?? "", out var room))
            return JoinFail(code ?? "", "Комната не найдена");

        nick = (nick ?? "").Trim();

        lock (room.Lock)
        {
            if (room.GameStarted || room.Status != RoomStatus.Lobby)
                return JoinFail(room.Code, "Игра уже началась");
            if (nick.Length is < 2 or > 20)
                return JoinFail(room.Code, "Недопустимая длина ника");
            // Ник уникален в комнате без учёта регистра
            if (room.Players.Any(p => string.Equals(p.Nick, nick, StringComparison.OrdinalIgnoreCase)))
                return JoinFail(room.Code, "Ник занят");
            if (room.Players.Count >= MaxPlayers)
                return JoinFail(room.Code, "Комната заполнена");

            room.Players.Add(new Player { Nick = nick, ConnectionId = connectionId });
            _log.LogInformation("Игрок {Nick} вошёл в комнату {Code} (игроков: {Count})",
                nick, room.Code, room.Players.Count);
            return new JoinResult(true, null);
        }
    }

    private JoinResult JoinFail(string code, string error)
    {
        _log.LogInformation("Отказ при входе в комнату {Code}: {Error}", code, error);
        return new JoinResult(false, error);
    }

    // ---------- Ход игры ----------

    /// <summary>Принадлежит ли соединение ведущему этой комнаты.</summary>
    public bool IsHost(string code, string connectionId) =>
        _rooms.TryGetValue(code ?? "", out var room) && room.HostConnectionId == connectionId;

    /// <summary>Начало игры. false, если нет игроков, игра уже идёт или вызвал не ведущий.</summary>
    public bool StartGame(string code, string hostConnectionId)
    {
        if (!_rooms.TryGetValue(code ?? "", out var room)) return false;
        lock (room.Lock)
        {
            if (room.HostConnectionId != hostConnectionId) return false;
            if (room.GameStarted || room.Status != RoomStatus.Lobby || room.Players.Count == 0)
                return false;

            room.GameStarted = true;
            _log.LogInformation("Игра в комнате {Code} началась, игроков: {Count}", room.Code, room.Players.Count);
            return true;
        }
    }

    /// <summary>Следующий вопрос или null (вопросы кончились или переход сейчас невозможен).</summary>
    public QuestionForPlayerDto? StartNextQuestion(string code)
    {
        if (!_rooms.TryGetValue(code ?? "", out var room)) return null;
        lock (room.Lock)
        {
            if (!room.GameStarted || room.Status == RoomStatus.Question || room.Status == RoomStatus.Finished)
                return null;
            if (room.CurrentIndex + 1 >= room.Questions.Count)
                return null;

            room.CurrentIndex++;
            room.Status = RoomStatus.Question;
            room.QuestionStartedUtc = DateTime.UtcNow;

            // Сбрасываем ответы прошлого вопроса
            foreach (var p in room.Players)
            {
                p.AnswerOptionId = null;
                p.AnsweredAtUtc = null;
            }

            _log.LogInformation("Вопрос {Index} из {Total} в комнате {Code} начат",
                room.CurrentIndex + 1, room.Questions.Count, room.Code);
            return BuildQuestionDto(room);
        }
    }

    /// <summary>Приём ответа: один раз на вопрос, время считается по серверу.</summary>
    public AnswerResult SubmitAnswer(string code, string connectionId, int optionId, DateTime receivedAtUtc)
    {
        if (!_rooms.TryGetValue(code ?? "", out var room))
            return new AnswerResult(false, "Комната не найдена");

        lock (room.Lock)
        {
            var player = room.Players.FirstOrDefault(p => p.ConnectionId == connectionId);
            if (player is null)
                return new AnswerResult(false, "Комната не найдена");

            if (room.Status != RoomStatus.Question)
                return new AnswerResult(false, "Время вышло");

            var q = room.Questions[room.CurrentIndex];
            var elapsed = (receivedAtUtc - room.QuestionStartedUtc).TotalSeconds;
            if (elapsed > q.TimeLimitSec)
                return new AnswerResult(false, "Время вышло");

            if (player.AnswerOptionId is not null)
                return new AnswerResult(false, "Ответ уже отправлен");

            if (!q.Options.Any(o => o.Id == optionId))
                return new AnswerResult(false, "Ответ не принят");

            player.AnswerOptionId = optionId;
            player.AnsweredAtUtc = receivedAtUtc;
            return new AnswerResult(true, null);
        }
    }

    /// <summary>Сколько игроков ответили и сколько всего (отключившиеся остаются в комнате).</summary>
    public (int Answered, int Total) GetAnswerCount(string code)
    {
        if (!_rooms.TryGetValue(code ?? "", out var room)) return (0, 0);
        lock (room.Lock)
            return (room.Players.Count(p => p.AnswerOptionId is not null), room.Players.Count);
    }

    /// <summary>
    /// Закрывает вопрос: считает очки, места и итоги. Идемпотентно:
    /// повторный вызов (гонка таймера и «все ответили») вернёт null.
    /// </summary>
    public QuestionClosure? CloseQuestion(string code)
    {
        if (!_rooms.TryGetValue(code ?? "", out var room)) return null;
        lock (room.Lock)
        {
            if (room.Status != RoomStatus.Question) return null;

            var q = room.Questions[room.CurrentIndex];
            var correctId = q.Options.First(o => o.IsCorrect).Id;

            // Шаг 1: начисляем очки всем (без ответа или неверно - 0)
            var results = new List<(Player P, bool Answered, bool Correct, int Points)>();
            foreach (var p in room.Players)
            {
                var answered = p.AnswerOptionId is not null;
                var correct = answered && p.AnswerOptionId == correctId;
                var elapsed = answered
                    ? Math.Max(0, (p.AnsweredAtUtc!.Value - room.QuestionStartedUtc).TotalSeconds)
                    : 0;
                var points = Scoring.Calculate(correct, elapsed, q.TimeLimitSec);
                p.Score += points;
                results.Add((p, answered, correct, points));
            }

            room.Status = RoomStatus.QuestionResults;

            // Шаг 2: места считаем уже по обновлённым очкам
            var top = BuildLeaderboard(room, TopCount);
            var forPlayers = new Dictionary<string, PlayerQuestionResultDto>();
            foreach (var (p, answered, correct, points) in results)
            {
                forPlayers[p.ConnectionId] = new PlayerQuestionResultDto(
                    correctId, answered, correct, points, p.Score, RankOf(room, p), top);
            }

            var answeredCount = results.Count(r => r.Answered);
            var forHost = new HostQuestionResultDto(correctId, answeredCount, room.Players.Count, top);

            _log.LogInformation("Вопрос {Index} в комнате {Code} закрыт: ответили {Answered} из {Total}",
                room.CurrentIndex + 1, room.Code, answeredCount, room.Players.Count);
            return new QuestionClosure(forHost, forPlayers);
        }
    }

    /// <summary>Завершает игру и возвращает итоговый рейтинг.</summary>
    public List<LeaderboardEntryDto> EndGame(string code)
    {
        if (!_rooms.TryGetValue(code ?? "", out var room)) return new List<LeaderboardEntryDto>();
        lock (room.Lock)
        {
            room.Status = RoomStatus.Finished;
            _log.LogInformation("Игра в комнате {Code} завершена, игроков: {Count}", room.Code, room.Players.Count);
            return BuildLeaderboard(room, null);
        }
    }

    /// <summary>
    /// Разрыв соединения. Ведущий: комната завершается и удаляется, возвращается её код.
    /// Игрок: остаётся в комнате (переподключение в первую версию не входит), возвращается null.
    /// </summary>
    public string? HandleDisconnect(string connectionId)
    {
        foreach (var pair in _rooms)
        {
            var room = pair.Value;
            lock (room.Lock)
            {
                if (room.HostConnectionId != connectionId) continue;

                room.Status = RoomStatus.Finished;
                _rooms.TryRemove(pair.Key, out _);
                _log.LogInformation("Ведущий отключился, комната {Code} закрыта", room.Code);
                return room.Code;
            }
        }
        return null;
    }

    // ---------- Вспомогательные методы (вызываются внутри lock) ----------

    /// <summary>Текущий вопрос для игрока (поля IsCorrect нет).</summary>
    private static QuestionForPlayerDto BuildQuestionDto(Room room)
    {
        var q = room.Questions[room.CurrentIndex];
        return new QuestionForPlayerDto(
            room.CurrentIndex + 1, room.Questions.Count, q.Text, q.TimeLimitSec,
            room.QuestionStartedUtc,
            q.Options.Select(o => new OptionForPlayerDto(o.Id, o.Text)).ToList());
    }

    /// <summary>Место: одинаковые очки дают одинаковое место, следующее пропускается (1, 2, 2, 4).</summary>
    private static int RankOf(Room room, Player p) =>
        1 + room.Players.Count(x => x.Score > p.Score);

    /// <summary>Рейтинг: по очкам, внутри ничьей по нику.</summary>
    private static List<LeaderboardEntryDto> BuildLeaderboard(Room room, int? top)
    {
        var entries = room.Players
            .OrderByDescending(p => p.Score)
            .ThenBy(p => p.Nick, StringComparer.OrdinalIgnoreCase)
            .Select(p => new LeaderboardEntryDto(RankOf(room, p), p.Nick, p.Score))
            .ToList();
        return top is null ? entries : entries.Take(top.Value).ToList();
    }
}