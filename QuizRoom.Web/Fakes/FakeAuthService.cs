using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using QuizRoom.Contracts;
using QuizRoom.Web.Services;

namespace QuizRoom.Web.Fakes;

/// <summary>Заглушка авторизации для разработки фронтенда. Тестовый вход: demo / demo123.</summary>
public class FakeAuthService : IAuthService
{
    private static readonly Dictionary<string, string> Users = new() { ["demo"] = "demo123" };
    private readonly IHttpContextAccessor _http;
    private readonly HostSession _session;

    public FakeAuthService(IHttpContextAccessor http, HostSession session)
    {
        _http = http;
        _session = session;
    }

    public int? CurrentHostId => _session.HostId ?? (int.TryParse(
        _http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null);

    public async Task<AuthResult> RegisterAsync(string login, string password)
    {
        login = (login ?? "").Trim();
        if (string.IsNullOrWhiteSpace(login) || login.Length is < 3 or > 50)
            return new(false, "Логин должен быть от 3 до 50 символов");
        if (string.IsNullOrEmpty(password) || password.Length < 6)
            return new(false, "Пароль должен быть не короче 6 символов");
        lock (Users)
        {
            if (Users.ContainsKey(login)) return new(false, "Такой логин уже занят");
            Users[login] = password;
        }
        await SignInAsync(login);
        return new(true, null);
    }

    public async Task<AuthResult> LoginAsync(string login, string password)
    {
        lock (Users)
        {
            if (!Users.TryGetValue(login ?? "", out var stored) || stored != password)
                return new(false, "Проверьте логин и пароль");
        }
        await SignInAsync(login);
        return new(true, null);
    }

    public async Task LogoutAsync()
    {
        if (_http.HttpContext is { } context)
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        _session.HostId = null;
    }

    private async Task SignInAsync(string login)
    {
        var context = _http.HttpContext;
        if (context is null) return;
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "1"),
            new Claim(ClaimTypes.Name, login)
        };
        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
    }
}
