using Microsoft.AspNetCore.SignalR;
using QuizRoom.Contracts;
using QuizRoom.Web.Services;

namespace QuizRoom.Web.Hubs;

/// <summary>
/// SignalR-хаб игры (адрес /hubs/game). Группы: room:{code} - все участники и ведущий,
/// host:{code} - только ведущий. Хаб без [Authorize]: hostId передаёт серверная страница,
/// права на управление комнатой проверяются через IRoomManager.IsHost по connectionId.
/// </summary>
public class GameHub : Hub<IQuizHubClient>, IQuizHubServer
{
    private readonly IRoomManager _rooms;
    private readonly GameBroadcaster _game;
    private readonly ILogger<GameHub> _log;

    public GameHub(IRoomManager rooms, GameBroadcaster game, ILogger<GameHub> log)
    {
        _rooms = rooms;
        _game = game;
        _log = log;
    }

    // ---------------- Ведущий ----------------

    /// <summary>Создаёт комнату по своей викторине. Ведущий входит в обе группы.</summary>
    public async Task<CreateRoomResult> CreateRoom(int hostId, int quizId)
    {
        var result = await _rooms.CreateRoomAsync(hostId, Context.ConnectionId, quizId);
        if (result.Success && result.RoomCode is { } code)
        {
            _game.RegisterRoom(code);
            await Groups.AddToGroupAsync(Context.ConnectionId, GameBroadcaster.RoomGroup(code));
            await Groups.AddToGroupAsync(Context.ConnectionId, GameBroadcaster.HostGroup(code));
        }
        return result;
    }

    /// <summary>Начало игры. false, если нет игроков или вызвал не владелец.</summary>
    public async Task<bool> StartGame(string roomCode)
    {
        if (!_rooms.IsHost(roomCode, Context.ConnectionId)) return false;
        if (!_rooms.StartGame(roomCode, Context.ConnectionId)) return false;

        _game.MarkStarted(roomCode);
        await Clients.Group(GameBroadcaster.RoomGroup(roomCode)).GameStarted();
        return true;
    }

    /// <summary>Следующий вопрос. После последнего вопроса сервер сам шлёт GameEnded.</summary>
    public async Task NextQuestion(string roomCode)
    {
        if (!_rooms.IsHost(roomCode, Context.ConnectionId)) return;
        await _game.StartNextQuestionAsync(roomCode);
    }

    /// <summary>Досрочное завершение игры.</summary>
    public async Task EndGame(string roomCode)
    {
        if (!_rooms.IsHost(roomCode, Context.ConnectionId)) return;
        await _game.FinishGameAsync(roomCode);
    }

    // ---------------- Игрок ----------------

    /// <summary>Вход игрока. При успехе ведущему уходит PlayerJoined.</summary>
    public async Task<JoinResult> JoinRoom(string roomCode, string nick)
    {
        var result = _rooms.JoinRoom(roomCode, nick, Context.ConnectionId);
        if (result.Success)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, GameBroadcaster.RoomGroup(roomCode));
            var (_, total) = _rooms.GetAnswerCount(roomCode);   // всего игроков в комнате
            await Clients.Group(GameBroadcaster.HostGroup(roomCode)).PlayerJoined(nick.Trim(), total);
        }
        return result;
    }

    /// <summary>Ответ игрока. Время фиксирует сервер. Если ответили все, вопрос закрывается.</summary>
    public async Task<AnswerResult> SubmitAnswer(string roomCode, int optionId)
    {
        var result = _rooms.SubmitAnswer(roomCode, Context.ConnectionId, optionId, DateTime.UtcNow);
        if (result.Accepted)
        {
            var (answered, total) = _rooms.GetAnswerCount(roomCode);
            await Clients.Group(GameBroadcaster.HostGroup(roomCode)).AnswerCountChanged(answered, total);
            await _game.CloseIfAllAnsweredAsync(roomCode);
        }
        return result;
    }

    // ---------------- Отключение ----------------

    /// <summary>
    /// Ведущий ушёл: игрокам уходит HostDisconnected, комната удалена.
    /// Игрок ушёл: остаётся в комнате (переподключение вне ТЗ).
    /// </summary>
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var hostCode = _rooms.HandleDisconnect(Context.ConnectionId);
        if (hostCode is not null)
        {
            _game.RemoveRoom(hostCode);
            await Clients.Group(GameBroadcaster.RoomGroup(hostCode)).HostDisconnected();
        }
        if (exception is not null)
            _log.LogWarning(exception, "Соединение SignalR {ConnectionId} закрыто с ошибкой", Context.ConnectionId);

        await base.OnDisconnectedAsync(exception);
    }
}