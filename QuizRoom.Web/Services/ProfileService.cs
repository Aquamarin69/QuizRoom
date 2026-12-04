using System.Text.Json;
using Microsoft.JSInterop;

namespace QuizRoom.Web.Services;

/// <summary>Профиль пользователя: ник и аватар. Хранится в браузере (localStorage), регистрация не нужна.</summary>
public sealed record UserProfile(string Nick, string AvatarSeed);

/// <summary>Одна сыгранная игра в истории устройства. Total = 0: число верных ответов неизвестно (режим «без подсказок»).</summary>
public sealed record GameHistoryItem(string Code, string Nick, int Rank, int Score, int Players, int Correct, int Total, DateTime DateUtc);

/// <summary>Сводка по истории: игр сыграно, средний процент верных ответов (-1, если считать нечего), лучшее место за последние 10 игр, сумма очков.</summary>
public sealed record ProfileStats(int Games, int AveragePercent, int BestRank, int TotalPoints);

/// <summary>
/// Чтение и запись профиля и истории игр через JS-мост (localStorage).
/// Методы вызываются только после первой отрисовки компонента, когда JS уже доступен.
/// </summary>
public sealed class ProfileService
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private readonly IJSRuntime _js;
    private UserProfile? _cached;

    public ProfileService(IJSRuntime js) => _js = js;

    public async Task<UserProfile> GetAsync()
    {
        if (_cached is not null) return _cached;
        UserProfile? profile = null;
        try
        {
            var json = await _js.InvokeAsync<string>("quizRoom.profileGet");
            if (!string.IsNullOrWhiteSpace(json))
                profile = JsonSerializer.Deserialize<UserProfile>(json, Json);
        }
        catch { /* повреждённые данные: создадим профиль заново */ }

        if (profile is null || string.IsNullOrEmpty(profile.AvatarSeed))
        {
            profile = new UserProfile(profile?.Nick ?? "", AvatarGenerator.RandomSeed());
            await SaveAsync(profile);
        }
        return _cached = profile;
    }

    public async Task SaveAsync(UserProfile profile)
    {
        _cached = profile;
        try { await _js.InvokeVoidAsync("quizRoom.profileSet", JsonSerializer.Serialize(profile)); }
        catch { /* профиль - необязательная функция */ }
    }

    public async Task<List<GameHistoryItem>> GetHistoryAsync()
    {
        try
        {
            var json = await _js.InvokeAsync<string>("quizRoom.historyGet");
            return JsonSerializer.Deserialize<List<GameHistoryItem>>(json, Json) ?? new();
        }
        catch { return new(); }
    }

    public async Task AddHistoryAsync(GameHistoryItem item)
    {
        try { await _js.InvokeVoidAsync("quizRoom.historyAdd", JsonSerializer.Serialize(item)); }
        catch { /* история - необязательная функция */ }
    }

    public static ProfileStats Stats(IReadOnlyList<GameHistoryItem> history)
    {
        var known = history.Where(h => h.Total > 0).ToList();
        var percent = known.Count == 0 ? -1 : (int)Math.Round(100.0 * known.Sum(h => h.Correct) / known.Sum(h => h.Total));
        // Лучшее место считаем только по последним 10 играм (история хранится от новых к старым)
        var best = history.Count == 0 ? 0 : history.Take(10).Min(h => h.Rank);
        return new ProfileStats(history.Count, percent, best, history.Sum(h => h.Score));
    }
}
