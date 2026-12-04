using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using QuizRoom.Contracts;
using QuizRoom.Web.Hubs;

namespace QuizRoom.Web.Services;

/// <summary>
/// Помощник хаба: ведёт игру в самостоятельном режиме. После «Начать игру» каждый игрок получает первый вопрос,
/// ответил - сразу получил следующий, время на каждый вопрос отсчитывает серверный таймер игрока.
/// Игра заканчивается, когда все подключённые игроки ответили на все вопросы (или ведущий завершил её досрочно).
/// Singleton: таймеры должны жить дольше одного вызова хаба.
/// </summary>
public class GameBroadcaster
{
    /// <summary>Служебное состояние комнаты на стороне хаба.</summary>
    private sealed class RoomRuntime
    {
        public string HostConnectionId { get; init; } = "";
        public bool Started { get; set; }                       // вызван StartGame
        public bool HideAnswers { get; set; }                   // режим «без подсказок»
        public CancellationTokenSource? StartDelay { get; set; } // пауза перед первым вопросом
        // Таймеры вопросов игроков (ключ - ник без учёта регистра)
        public ConcurrentDictionary<string, CancellationTokenSource> PlayerTimers { get; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Пауза перед первым вопросом после «Начать игру», секунд.</summary>
    public const int FirstQuestionDelaySec = 3;

    private readonly ConcurrentDictionary<string, RoomRuntime> _runtime = new();
    // connectionId игрока -> (код комнаты, ник): нужно для журнала активности
    private readonly ConcurrentDictionary<string, (string Code, string Nick)> _players = new();
    private readonly IRoomManager _rooms;
    private readonly IHubContext<GameHub, IQuizHubClient> _hub;
    private readonly ILogger<GameBroadcaster> _log;

    public GameBroadcaster(IRoomManager rooms, IHubContext<GameHub, IQuizHubClient> hub,
        ILogger<GameBroadcaster> log)
    {
        _rooms = rooms;
        _hub = hub;
        _log = log;
    }

    /// <summary>Имя группы всех участников комнаты.</summary>
    public static string RoomGroup(string code) => $"room:{code}";

    /// <summary>Имя группы ведущего.</summary>
    public static string HostGroup(string code) => $"host:{code}";

    /// <summary>Запоминает, какое соединение владеет комнатой.</summary>
    public void RegisterRoom(string code, string hostConnectionId) =>
        _runtime[code] = new RoomRuntime { HostConnectionId = hostConnectionId };

    /// <summary>Проверка: соединение - ведущий этой комнаты.</summary>
    public bool IsHost(string code, string connectionId) =>
        _runtime.TryGetValue(code ?? "", out var rt) && rt.HostConnectionId == connectionId;

    /// <summary>Настройки комнаты. Меняются только до старта игры.</summary>
    public bool Configure(string code, bool hideAnswers, bool noTimeLimit)
    {
        if (!_runtime.TryGetValue(code ?? "", out var rt) || rt.Started) return false;
        rt.HideAnswers = hideAnswers;
        _rooms.ConfigureRoom(code!, noTimeLimit);
        return true;
    }

    /// <summary>Включён ли режим «без подсказок».</summary>
    public bool IsHidden(string code) =>
        _runtime.TryGetValue(code ?? "", out var rt) && rt.HideAnswers;

    /// <summary>Скрывает правильный ответ, очки и рейтинг в итоге вопроса.</summary>
    public static PlayerQuestionResultDto? Redact(PlayerQuestionResultDto? r) =>
        r is null ? null : r with
        {
            CorrectOptionId = 0, IsCorrect = false, PointsEarned = 0, TotalScore = 0,
            Rank = 0, TopLeaderboard = new List<LeaderboardEntryDto>(), Hidden = true
        };

    public void RegisterPlayer(string connectionId, string code, string nick) =>
        _players[connectionId] = (code, nick);

    public bool TryGetPlayer(string connectionId, out string code, out string nick)
    {
        if (_players.TryGetValue(connectionId, out var p)) { code = p.Code; nick = p.Nick; return true; }
        code = nick = "";
        return false;
    }

    public void UnregisterPlayer(string connectionId) => _players.TryRemove(connectionId, out _);

    /// <summary>Игра начата (после этого игроки получают вопросы).</summary>
    public void MarkStarted(string code)
    {
        if (_runtime.TryGetValue(code, out var rt)) rt.Started = true;
    }

    /// <summary>Забывает комнату и останавливает все её таймеры.</summary>
    public void RemoveRoom(string code)
    {
        if (!_runtime.TryRemove(code, out var rt)) return;
        rt.StartDelay?.Cancel();
        foreach (var timer in rt.PlayerTimers.Values) timer.Cancel();
        rt.PlayerTimers.Clear();
    }

    // ---------------- Ход игры ----------------

    /// <summary>Через несколько секунд после «Начать игру» все игроки одновременно получают первый вопрос.</summary>
    public void BeginAutoPlay(string code)
    {
        if (!_runtime.TryGetValue(code ?? "", out var rt)) return;
        rt.StartDelay?.Cancel();
        var cts = new CancellationTokenSource();
        rt.StartDelay = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(FirstQuestionDelaySec), cts.Token);
                var steps = _rooms.BeginSelfPaced(code!);
                foreach (var step in steps)
                    await DeliverAsync(code!, step);
                await SendProgressAsync(code!, _rooms.GetProgress(code!));
                _log.LogInformation("Комната {Code}: игра началась, игроков {Count}", code, steps.Count);
            }
            catch (OperationCanceledException) { /* игру завершили до старта */ }
            catch (Exception ex)
            {
                _log.LogError(ex, "Ошибка старта игры в комнате {Code}", code);
            }
        });
    }

    /// <summary>Игрок ответил (или время вышло): отправляем итог, следующий вопрос и обновляем прогресс ведущего.</summary>
    public async Task ProcessStepAsync(string code, PlayerStepResult step)
    {
        if (_runtime.TryGetValue(code, out var rt) && rt.PlayerTimers.TryRemove(step.Nick, out var old))
            old.Cancel();   // таймер прошлого вопроса больше не нужен

        await DeliverAsync(code, step);
        await SendProgressAsync(code, step.Progress);

        if (step.AllFinished)
            await FinishGameAsync(code);
    }

    /// <summary>Отправляет игроку итог вопроса и следующий вопрос (или «вы закончили») и запускает таймер.</summary>
    private async Task DeliverAsync(string code, PlayerStepResult step)
    {
        var hide = IsHidden(code);
        if (step.Connected)
        {
            var client = _hub.Clients.Client(step.ConnectionId);
            if (step.Feedback is not null)
                await client.PlayerQuestionEnded(hide ? Redact(step.Feedback)! : step.Feedback);
            if (step.Next is not null)
                await client.QuestionStarted(step.Next);
            else if (step.PlayerFinished)
                await client.PlayerFinished();
        }
        if (step.Next is not null && _runtime.TryGetValue(code, out var rt))
            StartPlayerTimer(code, rt, step.Nick, step.Next);
    }

    private Task SendProgressAsync(string code, List<PlayerProgressDto> progress)
    {
        // В режиме «без подсказок» очки не раскрываем и ведущему (экран может быть на проекторе)
        var list = IsHidden(code) ? progress.Select(p => p with { Score = 0 }).ToList() : progress;
        return _hub.Clients.Group(HostGroup(code)).ProgressChanged(list);
    }

    /// <summary>Серверный таймер вопроса игрока: по истечении времени вопрос засчитывается как неотвеченный.</summary>
    private void StartPlayerTimer(string code, RoomRuntime rt, string nick, QuestionForPlayerDto question, double alreadyElapsedSec = 0)
    {
        if (question.TimeLimitSec <= 0) return;   // вопрос без ограничения времени

        if (rt.PlayerTimers.TryRemove(nick, out var old)) old.Cancel();
        var cts = new CancellationTokenSource();
        rt.PlayerTimers[nick] = cts;
        var delay = Math.Max(0, question.TimeLimitSec - alreadyElapsedSec);

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delay), cts.Token);
                var step = _rooms.TimeoutSelfPaced(code, nick, question.Index);
                if (step is null) return;                       // игрок уже ответил на этот вопрос
                rt.PlayerTimers.TryRemove(nick, out _);
                await ProcessStepAsync(code, step);
            }
            catch (OperationCanceledException) { /* игрок ответил раньше */ }
            catch (Exception ex)
            {
                _log.LogError(ex, "Ошибка таймера игрока {Nick} в комнате {Code}", nick, code);
            }
        });
    }

    /// <summary>После возврата игрока гарантируем, что у его текущего вопроса есть таймер.</summary>
    public void EnsurePlayerTimer(string code, string nick, QuestionForPlayerDto question)
    {
        if (!_runtime.TryGetValue(code ?? "", out var rt) || rt.PlayerTimers.ContainsKey(nick)) return;
        var started = question.StartedAtUtc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(question.StartedAtUtc, DateTimeKind.Utc)
            : question.StartedAtUtc.ToUniversalTime();
        StartPlayerTimer(code!, rt, nick, question, (DateTime.UtcNow - started).TotalSeconds);
    }

    /// <summary>После отключения игрока проверяем, не остались ли в игре только закончившие; обновляем прогресс.</summary>
    public async Task AfterDisconnectAsync(string code)
    {
        if (!_runtime.ContainsKey(code)) return;
        await SendProgressAsync(code, _rooms.GetProgress(code));
        if (_rooms.AllFinished(code))
            await FinishGameAsync(code);
    }

    /// <summary>Завершает игру и рассылает итоговый рейтинг.</summary>
    public async Task FinishGameAsync(string code)
    {
        RemoveRoom(code);
        var board = _rooms.EndGame(code);
        await _hub.Clients.Group(RoomGroup(code)).GameEnded(board);
    }
}
