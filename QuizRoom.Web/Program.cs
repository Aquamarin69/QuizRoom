using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using QuizRoom.Contracts;
using QuizRoom.Web.Components;
using QuizRoom.Web.Data;
using QuizRoom.Web.Fakes;
using QuizRoom.Web.Hubs;
using QuizRoom.Web.Services;

var builder = WebApplication.CreateBuilder(args);

// Локальные настройки (пароль БД и т.п.), файл не попадает в git
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSignalR();
builder.Services.AddHttpContextAccessor();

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
}
else
{
    // База данных MySQL. Версия задана явно, чтобы приложение стартовало и без запущенной БД
    var connectionString = builder.Configuration.GetConnectionString("Default");
    builder.Services.AddDbContext<AppDbContext>(o =>
        o.UseMySql(connectionString, new MySqlServerVersion(new Version(8, 0, 36))));

    builder.Services.AddScoped<IAuthService, AuthService>();
    builder.Services.AddScoped<IQuizService, QuizService>();

    // Игровое ядро и помощник хаба хранят состояние комнат, поэтому Singleton
    builder.Services.AddSingleton<IRoomManager, RoomManager>();
    builder.Services.AddSingleton<GameBroadcaster>();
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

// Хаб игры работает только на реальных сервисах (в режиме заглушек его заменяет FakeGameConnection)
if (!useFakes)
    app.MapHub<GameHub>("/hubs/game");

app.Run();