using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using QuizRoom.Contracts;
using QuizRoom.Web.Components;
using QuizRoom.Web.Data;
using QuizRoom.Web.Fakes;
using QuizRoom.Web.Hubs;
using QuizRoom.Web.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSignalR();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<HostSession>();
builder.Services.AddScoped<ProfileService>();
builder.Services.AddCascadingAuthenticationState();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/host/auth";
        options.Cookie.Name = "QuizRoom.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.SlidingExpiration = true;
    });
builder.Services.AddAuthorization();

var useFakes = builder.Configuration.GetValue<bool>("UseFakes");
if (useFakes)
{
    builder.Services.AddScoped<IAuthService, FakeAuthService>();
    builder.Services.AddSingleton<IQuizService, FakeQuizService>();
}
else
{
    var connectionString = builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Не задана строка подключения ConnectionStrings:Default.");

    builder.Services.AddDbContext<AppDbContext>(options =>
        options.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)));
    builder.Services.AddScoped<IAuthService, AuthService>();
    builder.Services.AddScoped<IQuizService, QuizService>();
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

if (!useFakes)
{
    // Применяем миграции при старте приложения.
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
}

app.MapPost("/api/auth/register", async (AuthRequest request, IAuthService auth) =>
    Results.Json(await auth.RegisterAsync(request.Login, request.Password))).AllowAnonymous();

app.MapPost("/api/auth/login", async (AuthRequest request, IAuthService auth) =>
    Results.Json(await auth.LoginAsync(request.Login, request.Password))).AllowAnonymous();

app.MapPost("/api/auth/logout", async (IAuthService auth) =>
{
    await auth.LogoutAsync();
    return Results.Ok();
}).AllowAnonymous();

app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
if (!useFakes)
    app.MapHub<GameHub>("/hubs/game");

app.Run();

public sealed record AuthRequest(string Login, string Password);
