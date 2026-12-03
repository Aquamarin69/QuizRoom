using Microsoft.AspNetCore.Authentication.Cookies;
using QuizRoom.Contracts;
using QuizRoom.Web.Components;
using QuizRoom.Web.Fakes;
using QuizRoom.Web.Services;

var builder = WebApplication.CreateBuilder(args);

// Локальные настройки (пароль БД и т.п.), файл не попадает в git
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSignalR();

// Cookie-аутентификация ведущего
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.Cookie.HttpOnly = true;
    });
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();

// ---- Сервисы: заглушки или реальные (переключатель UseFakes в appsettings) ----
var useFakes = builder.Configuration.GetValue<bool>("UseFakes");

if (useFakes)
{
    builder.Services.AddScoped<IAuthService, FakeAuthService>();
    builder.Services.AddSingleton<IQuizService, FakeQuizService>();

    // Временная заглушка IGameConnection, пока не готов полноценный FakeGameConnection
    builder.Services.AddScoped<IGameConnection, StubGameConnection>();
}
else
{
    // TODO (Влад): подключить БД, реальные сервисы, IRoomManager и HubGameConnection
    // builder.Services.AddScoped<IGameConnection, HubGameConnection>();
    throw new InvalidOperationException(
        "Реальные сервисы ещё не подключены. Установите \"UseFakes\": true в appsettings.");
}

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
// TODO (Влад): app.MapHub<QuizHub>("/hubs/game");

app.Run();

public sealed class StubGameConnection : IGameConnection
{
    public Task<CreateRoomResult> CreateRoomAsync(int quizId) =>
        Task.FromResult(new CreateRoomResult(false, null, "Не реализовано"));

    public Task<bool> StartGameAsync(string roomCode) =>
        Task.FromResult(false);

    public Task NextQuestionAsync(string roomCode) =>
        Task.CompletedTask;

    public Task EndGameAsync(string roomCode) =>
        Task.CompletedTask;

    public Task<JoinResult> JoinRoomAsync(string roomCode, string nick) =>
        Task.FromResult(new JoinResult(false, "Сервис подключения пока не настроен"));

    public Task<AnswerResult> SubmitAnswerAsync(string roomCode, int optionId) =>
        Task.FromResult(new AnswerResult(false, "Сервис подключения пока не настроен"));

    public event Action<string, int>? PlayerJoined;
    public event Action<int, int>? AnswerCountChanged;
    public event Action<HostQuestionResultDto>? HostQuestionEnded;
    public event Action? GameStarted;
    public event Action<QuestionForPlayerDto>? QuestionStarted;
    public event Action<List<LeaderboardEntryDto>>? GameEnded;
    public event Action? HostDisconnected;
    public event Action<PlayerQuestionResultDto>? PlayerQuestionEnded;
}