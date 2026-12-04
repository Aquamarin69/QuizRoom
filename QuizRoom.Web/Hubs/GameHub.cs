using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Authorization;
using QuizRoom.Contracts;
using QuizRoom.Web.Services;

namespace QuizRoom.Web.Hubs;

/// <summary>
/// SignalR-хаб игры (адрес /hubs/game). Группы: room:{code} - все участники и ведущий,
/// host:{code} - только ведущий. Методы ведущего работают только для владельца комнаты.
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

    /// <summary>Создаёт комнату. Id ведущего берётся из cookie-аутентификации.</summary>
    [Authorize]
    public async Task<CreateRoomResult> CreateRoom(int quizId)
    {
        // Без cookie hostId = 0: комната не создастся (викторина не найдена)
        var hostId = int.TryParse(Context.User?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;

        var result = await _rooms.CreateRoomAsync(hostId, Context.ConnectionId, quizId);
        if (result.Success && result.RoomCode is { } code)
        {
            _game.RegisterRoom(code, Context.ConnectionId);
            await Groups.AddToGroupAsync(Context.ConnectionId, GameBroadcaster.RoomGroup(code));
            await Groups.AddToGroupAsync(Context.ConnectionId, GameBroadcaster.HostGroup(code));
        }
        return result;
    }

    /// <summary>Начало игры. false, если нет игроков или вызвал не владелец.</summary>
    [Authorize]
    public async Task<bool> StartGame(string roomCode)
    {
        if (!_game.IsHost(roomCode, Context.ConnectionId)) return false;
        if (!_rooms.StartGame(roomCode, Context.ConnectionId)) return false;

        _game.MarkStarted(roomCode);
        await Clients.Group(GameBroadcaster.RoomGroup(roomCode)).GameStarted();
        _game.BeginAutoPlay(roomCode);   // дальше вопросы идут автоматически, без кнопок ведущего
        return true;
    }

    /// <summary>Настройки комнаты (режим «без подсказок», пауза). Только владелец и только до старта.</summary>
    [Authorize]
    public Task<bool> SetRoomSettings(string roomCode, bool hideAnswers, bool noTimeLimit) =>
        Task.FromResult(_game.IsHost(roomCode, Context.ConnectionId) && _game.Configure(roomCode, hideAnswers, noTimeLimit));

    /// <summary>Досрочное завершение игры.</summary>
    [Authorize]
    public async Task EndGame(string roomCode)
    {
        if (!_game.IsHost(roomCode, Context.ConnectionId)) return;
        await _game.FinishGameAsync(roomCode);
    }

    // ---------------- Игрок ----------------

    /// <summary>Вход игрока. При успехе всей группе уходит PlayerJoined.</summary>
    public async Task<JoinResult> JoinRoom(string roomCode, string nick)
    {
        var result = _rooms.JoinRoom(roomCode, nick, Context.ConnectionId);
        if (result.Success)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, GameBroadcaster.RoomGroup(roomCode));
            _game.RegisterPlayer(Context.ConnectionId, roomCode, nick.Trim());
            var (_, total) = _rooms.GetAnswerCount(roomCode);   // всего подключённых игроков
            await Clients.Group(GameBroadcaster.RoomGroup(roomCode)).PlayerJoined(nick.Trim(), total);
        }
        return result;
    }

    /// <summary>Возврат игрока по нику после обрыва связи.</summary>
    public async Task<RejoinResult> RejoinRoom(string roomCode, string nick)
    {
        var result = _rooms.RejoinRoom(roomCode, nick, Context.ConnectionId);
        if (result.Success)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, GameBroadcaster.RoomGroup(roomCode));
            _game.RegisterPlayer(Context.ConnectionId, roomCode, (nick ?? "").Trim());
            // Возвращаем игроку таймер его текущего вопроса (время идёт с момента показа)
            if (result.CurrentQuestion is not null)
                _game.EnsurePlayerTimer(roomCode, (nick ?? "").Trim(), result.CurrentQuestion);
            // В режиме «без подсказок» при возврате тоже не раскрываем итог вопроса
            if (_game.IsHidden(roomCode))
                result = result with { LastResult = GameBroadcaster.Redact(result.LastResult) };
        }
        return result;
    }

    /// <summary>
    /// Ответ игрока. Время фиксирует сервер. Игрок сразу получает итог и следующий вопрос,
    /// не дожидаясь остальных; когда все закончили, игра завершается.
    /// </summary>
    public async Task<AnswerResult> SubmitAnswer(string roomCode, int optionId)
    {
        var step = _rooms.SubmitSelfPaced(roomCode, Context.ConnectionId, optionId, DateTime.UtcNow);
        if (!step.Accepted) return new AnswerResult(false, step.Error);

        await _game.ProcessStepAsync(roomCode, step);
        return new AnswerResult(true, null);
    }

    /// <summary>Игрок ушёл со страницы или вернулся: сообщаем ведущему и пишем в лог сервера.</summary>
    public async Task ReportActivity(string roomCode, bool away)
    {
        if (!_game.TryGetPlayer(Context.ConnectionId, out var code, out var nick) || code != roomCode) return;
        _log.LogInformation("Комната {Code}: игрок {Nick} {Action}", code, nick, away ? "ушёл со страницы" : "вернулся на страницу");
        await Clients.Group(GameBroadcaster.HostGroup(code)).PlayerActivity(nick, away, DateTime.UtcNow);
    }

    // ---------------- Отключение ----------------

    /// <summary>
    /// Ведущий ушёл: игра завершается (HostDisconnected). Игрок ушёл: PlayerLeft;
    /// если он был последним неответившим, вопрос закрывается.
    /// </summary>
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _game.UnregisterPlayer(Context.ConnectionId);
        var result = _rooms.HandleDisconnect(Context.ConnectionId);
        if (result is not null)
        {
            var group = GameBroadcaster.RoomGroup(result.Code);
            if (result.WasHost)
            {
                _game.RemoveRoom(result.Code);
                await Clients.Group(group).HostDisconnected();
            }
            else if (result.Nick is not null)
            {
                await Clients.Group(group).PlayerLeft(result.Nick, result.TotalPlayers);
                await _game.AfterDisconnectAsync(result.Code);
            }
        }
        await base.OnDisconnectedAsync(exception);
    }
}