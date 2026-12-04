// QuizRoom — контракты между backend и frontend.
// Положить в отдельную папку/проект QuizRoom.Contracts. Менять только через pull request с согласия TL.

namespace QuizRoom.Contracts;

// ======================= Общие типы =======================

public enum RoomStatus { Lobby, Question, QuestionResults, Finished }

/// <summary>Строка рейтинга (краткого и итогового).</summary>
public record LeaderboardEntryDto(int Rank, string Nick, int Score);

// ======================= Авторизация ведущего =======================

public record AuthResult(bool Success, string? Error);

public interface IAuthService
{
    /// <summary>Регистрация. Ошибки: логин занят, недопустимая длина логина/пароля.</summary>
    Task<AuthResult> RegisterAsync(string login, string password);

    /// <summary>Вход. При неверных данных: "Проверьте логин и пароль".</summary>
    Task<AuthResult> LoginAsync(string login, string password);

    Task LogoutAsync();

    /// <summary>Id текущего ведущего или null, если не авторизован.</summary>
    int? CurrentHostId { get; }
}

// ======================= Викторины (редактор ведущего) =======================
// Здесь IsCorrect есть — это DTO ТОЛЬКО для редактора, игрокам не отправляется.

public record QuizSummaryDto(int Id, string Title, int QuestionCount);

public record OptionEditDto(int? Id, string Text, bool IsCorrect);

public record QuestionEditDto(
    int? Id,
    int OrderNum,
    string Text,
    int TimeLimitSec,
    List<OptionEditDto> Options);

public record QuizEditDto(int Id, string Title, List<QuestionEditDto> Questions);

/// <summary>Список понятных сообщений об ошибках. Пусто — валидно.</summary>
public record ValidationResult(List<string> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>Все методы работают только с викторинами текущего ведущего (фильтр по host_id).</summary>
public interface IQuizService
{
    Task<List<QuizSummaryDto>> GetMyQuizzesAsync();
    Task<QuizEditDto?> GetQuizAsync(int quizId);
    Task<(int? QuizId, ValidationResult Validation)> CreateQuizAsync(string title);
    Task<ValidationResult> RenameQuizAsync(int quizId, string title);
    Task DeleteQuizAsync(int quizId);

    /// <summary>
    /// Создание/обновление вопроса. Проверки: текст, 2–4 варианта, ровно один правильный,
    /// время на ответ, длины полей, не более 20 вопросов в викторине.
    /// </summary>
    Task<ValidationResult> SaveQuestionAsync(int quizId, QuestionEditDto question);
    Task DeleteQuestionAsync(int quizId, int questionId);
}

// ======================= Игра: DTO для игрока и ведущего =======================

/// <summary>Вариант ответа для игрока. Поля IsCorrect НЕТ намеренно.</summary>
public record OptionForPlayerDto(int Id, string Text);

/// <summary>Вопрос для игрока. Правильный ответ не передаётся.</summary>
public record QuestionForPlayerDto(
    int Index,                // номер вопроса, с 1
    int Total,                // всего вопросов
    string Text,
    int TimeLimitSec,
    DateTime StartedAtUtc,    // серверное время начала (для отрисовки таймера)
    List<OptionForPlayerDto> Options);

/// <summary>Итог вопроса для конкретного игрока (отправляется персонально).</summary>
public record PlayerQuestionResultDto(
    int CorrectOptionId,
    bool Answered,
    bool IsCorrect,
    int PointsEarned,
    int TotalScore,
    int Rank,
    List<LeaderboardEntryDto> TopLeaderboard,
    bool Hidden = false);   // Hidden = true: ведущий включил режим «без подсказок», итоги скрыты до конца игры

/// <summary>Число ответов по одному варианту.</summary>
public record OptionAnswerCountDto(int OptionId, int Count);

/// <summary>Итог вопроса для ведущего.</summary>
public record HostQuestionResultDto(
    int CorrectOptionId,
    int AnsweredCount,
    int TotalPlayers,
    List<LeaderboardEntryDto> TopLeaderboard,
    List<OptionAnswerCountDto> AnswersPerOption,    // число ответов по каждому варианту
    bool Hidden = false);                           // режим «без подсказок»: правильный ответ и рейтинг скрыты

/// <summary>Результат возврата игрока в игру после обрыва связи.</summary>
public record RejoinResult(
    bool Success,
    string? Error,
    RoomStatus Status,
    int TotalPlayers,
    QuestionForPlayerDto? CurrentQuestion,
    bool AlreadyAnswered,
    PlayerQuestionResultDto? LastResult,
    bool PlayerFinished = false);   // самостоятельный режим: игрок уже ответил на все вопросы

/// <summary>Прогресс одного игрока для экрана ведущего (самостоятельный режим).</summary>
public record PlayerProgressDto(string Nick, int Answered, int Total, int Score, bool Finished);

/// <summary>
/// Шаг игрока в самостоятельном режиме: ответ (или истечение времени) и сразу следующий вопрос.
/// Feedback - итог пройденного вопроса, Next - следующий вопрос (null, если игрок закончил).
/// </summary>
public record PlayerStepResult(
    bool Accepted,
    string? Error,
    string ConnectionId,
    string Nick,
    bool Connected,
    PlayerQuestionResultDto? Feedback,
    QuestionForPlayerDto? Next,
    bool PlayerFinished,
    bool AllFinished,
    List<PlayerProgressDto> Progress);

/// <summary>Итоги закрытого вопроса: для ведущего и для каждого игрока.</summary>
public record QuestionClosure(
    HostQuestionResultDto ForHost,
    Dictionary<string, PlayerQuestionResultDto> ForPlayers);   // ключ — connectionId

/// <summary>Результат отключения: хабу нужно знать, кому слать PlayerLeft.</summary>
public record DisconnectResult(string Code, bool WasHost, string? Nick, int TotalPlayers);

public record JoinResult(bool Success, string? Error);       // Error: "Комната не найдена", "Игра уже началась", "Ник занят", "Недопустимая длина ника", "Комната заполнена"
public record AnswerResult(bool Accepted, string? Error);    // Error: "Время вышло", "Ответ уже отправлен"
public record CreateRoomResult(bool Success, string? RoomCode, string? Error); // Error: "Викторина без вопросов"

// ======================= Игровое ядро (реализует Влад) =======================

public interface IRoomManager
{
    /// <summary>Создать комнату: загрузить вопросы из БД в память, сгенерировать числовой код.</summary>
    Task<CreateRoomResult> CreateRoomAsync(int hostId, string hostConnectionId, int quizId);

    JoinResult JoinRoom(string code, string nick, string connectionId);

    /// <summary>Возврат игрока по нику с новым connectionId.</summary>
    RejoinResult RejoinRoom(string code, string nick, string newConnectionId);

    bool StartGame(string code, string hostConnectionId);
    QuestionForPlayerDto? StartNextQuestion(string code);
    AnswerResult SubmitAnswer(string code, string connectionId, int optionId, DateTime receivedAtUtc);

    /// <summary>Сколько игроков ответили и сколько всего.</summary>
    (int Answered, int Total) GetAnswerCount(string code);

    /// <summary>Закрыть вопрос. Идемпотентно: при гонке таймера и «все ответили» второй вызов вернёт null.</summary>
    QuestionClosure? CloseQuestion(string code);

    /// <summary>Завершить игру и вернуть итоговый рейтинг (для GameEnded).</summary>
    List<LeaderboardEntryDto> EndGame(string code);

    /// <summary>Вызывается при разрыве соединения. Если это ведущий — игра завершается.</summary>
    DisconnectResult? HandleDisconnect(string connectionId);

    // --- Самостоятельный режим: каждый игрок идёт по вопросам в своём темпе ---

    /// <summary>Настройка комнаты до старта: игнорировать лимиты времени вопросов.</summary>
    void ConfigureRoom(string code, bool noTimeLimit);

    /// <summary>Старт: выдаёт первый вопрос каждому подключённому игроку.</summary>
    List<PlayerStepResult> BeginSelfPaced(string code);

    /// <summary>Ответ игрока: считает очки и сразу выдаёт следующий вопрос. Время считается по серверу.</summary>
    PlayerStepResult SubmitSelfPaced(string code, string connectionId, int optionId, DateTime receivedAtUtc);

    /// <summary>Время на вопрос истекло: ответ не засчитывается, игрок переходит дальше. null - вопрос уже пройден.</summary>
    PlayerStepResult? TimeoutSelfPaced(string code, string nick, int questionIndex);

    /// <summary>Прогресс всех игроков (для ведущего).</summary>
    List<PlayerProgressDto> GetProgress(string code);

    /// <summary>Все подключённые игроки закончили все вопросы.</summary>
    bool AllFinished(string code);
}

/// <summary>Чистая функция подсчёта очков. Покрыта unit-тестами.</summary>
public static class Scoring
{
    /// <summary>Максимум очков за вопрос (мгновенный верный ответ). Минимум за верный ответ - половина.</summary>
    public const int MaxPoints = 100;

    /// <summary>очки = round(MaxPoints * (1 - 0.5 * t / T)), то есть 50..100; 0 за неверный/отсутствующий ответ.</summary>
    public static int Calculate(bool isCorrect, double elapsedSec, int timeLimitSec)
    {
        if (!isCorrect) return 0;
        if (timeLimitSec <= 0) return MaxPoints;   // вопрос без ограничения времени: скорость не учитывается
        if (elapsedSec < 0 || elapsedSec > timeLimitSec) return 0;
        return (int)Math.Round(MaxPoints * (1 - 0.5 * elapsedSec / timeLimitSec), MidpointRounding.AwayFromZero);
    }
}

// ======================= SignalR хаб =======================
// Группы: "room:{code}" — все участники, "host:{code}" — только ведущий.
// Методы ведущего помечены [Authorize] (cookie-аутентификация).

/// <summary>Методы, которые клиент вызывает на сервере.</summary>
public interface IQuizHubServer
{
    // --- Ведущий ---
    Task<CreateRoomResult> CreateRoom(int quizId);
    Task<bool> StartGame(string roomCode);          // false, если нет игроков
    Task EndGame(string roomCode);

    /// <summary>Настройки комнаты до старта: режим «без подсказок» и игра без ограничения времени. false - нельзя изменить.</summary>
    Task<bool> SetRoomSettings(string roomCode, bool hideAnswers, bool noTimeLimit);

    // --- Игрок ---
    Task<JoinResult> JoinRoom(string roomCode, string nick);
    Task<RejoinResult> RejoinRoom(string roomCode, string nick);
    Task<AnswerResult> SubmitAnswer(string roomCode, int optionId);

    /// <summary>Игрок ушёл со страницы (away = true) или вернулся (false). Сообщение уходит ведущему.</summary>
    Task ReportActivity(string roomCode, bool away);
}

/// <summary>События, которые сервер отправляет клиентам.</summary>
public interface IQuizHubClient
{
    // --- Всей группе room:{code} (экран ожидания игрока показывает число игроков) ---
    Task PlayerJoined(string nick, int totalPlayers);
    Task PlayerLeft(string nick, int totalPlayers);

    // --- Ведущему ---
    Task AnswerCountChanged(int answered, int totalPlayers);
    Task ProgressChanged(List<PlayerProgressDto> players);        // прогресс и очки игроков для ведущего
    Task PlayerActivity(string nick, bool away, DateTime atUtc);   // журнал активности игроков для ведущего
    Task HostQuestionEnded(HostQuestionResultDto result);

    // --- Всем в комнате ---
    Task GameStarted();
    Task QuestionStarted(QuestionForPlayerDto question);
    Task GameEnded(List<LeaderboardEntryDto> finalLeaderboard);
    Task HostDisconnected();                         // игра завершена из-за отключения ведущего

    // --- Игроку персонально ---
    Task PlayerQuestionEnded(PlayerQuestionResultDto result);   // итог только что отвеченного вопроса
    Task PlayerFinished();                                       // игрок ответил на все вопросы, ждёт остальных
}