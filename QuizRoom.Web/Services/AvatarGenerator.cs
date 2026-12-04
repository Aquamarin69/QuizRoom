using System.Text;

namespace QuizRoom.Web.Services;

/// <summary>
/// Генератор SVG-аватаров: по строке-«зерну» (seed) всегда получается один и тот же человечек
/// (цвет фона, форма причёски, глаза, рот, очки, новогодняя шапка).
/// </summary>
public static class AvatarGenerator
{
    private static readonly string[] Backgrounds = { "#6d28d9", "#2563eb", "#0d9488", "#d97706", "#db2777", "#16a34a", "#dc2626", "#0891b2" };
    private static readonly string[] Skins = { "#fde68a", "#fcd5b5", "#f5b88d", "#d9a066", "#c68642", "#fbcfe8" };
    private static readonly string[] Hairs = { "#1f2937", "#78350f", "#b45309", "#facc15", "#7c3aed", "#e11d48" };

    /// <summary>Возвращает готовую SVG-разметку квадратного аватара.</summary>
    public static string Create(string? seed, int size = 96)
    {
        // Детерминированный генератор на основе FNV-1a: string.GetHashCode() для этого не подходит (меняется между запусками)
        var state = 2166136261u;
        foreach (var ch in seed ?? "") state = (state ^ ch) * 16777619u;
        int Next(int mod)
        {
            state = state * 1664525u + 1013904223u;
            return (int)((state >> 16) % (uint)mod);
        }

        var bg = Backgrounds[Next(Backgrounds.Length)];
        var skin = Skins[Next(Skins.Length)];
        var hair = Hairs[Next(Hairs.Length)];
        var hairStyle = Next(6);     // 0 нет, 1 шапочка, 2 ёжик, 3 длинные, 4 пучок, 5 новогодняя шапка
        var eyes = Next(4);
        var mouth = Next(4);
        var glasses = Next(4) == 0;

        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 100 100\" width=\"{size}\" height=\"{size}\" role=\"img\" aria-label=\"Аватар\">");
        sb.Append("<defs><clipPath id=\"c\"><circle cx=\"50\" cy=\"50\" r=\"50\"/></clipPath></defs>");
        sb.Append($"<g clip-path=\"url(#c)\"><rect width=\"100\" height=\"100\" fill=\"{bg}\"/>");
        // плечи
        sb.Append("<ellipse cx=\"50\" cy=\"100\" rx=\"34\" ry=\"22\" fill=\"#ffffff\" opacity=\".9\"/>");
        // волосы за головой
        if (hairStyle == 3) sb.Append($"<rect x=\"23\" y=\"28\" width=\"54\" height=\"46\" rx=\"20\" fill=\"{hair}\"/>");
        // голова
        sb.Append($"<circle cx=\"50\" cy=\"48\" r=\"24\" fill=\"{skin}\"/>");
        // причёска поверх
        switch (hairStyle)
        {
            case 1: sb.Append($"<path d=\"M26 46 A24 24 0 0 1 74 46 Q50 30 26 46Z\" fill=\"{hair}\"/>"); break;
            case 2: sb.Append($"<polygon points=\"26,42 30,22 40,33 50,18 60,33 70,22 74,42\" fill=\"{hair}\"/>"); break;
            case 3: sb.Append($"<path d=\"M26 46 A24 24 0 0 1 74 46 Q50 32 26 46Z\" fill=\"{hair}\"/>"); break;
            case 4:
                sb.Append($"<path d=\"M26 46 A24 24 0 0 1 74 46 Q50 32 26 46Z\" fill=\"{hair}\"/><circle cx=\"50\" cy=\"20\" r=\"8\" fill=\"{hair}\"/>");
                break;
            case 5:
                sb.Append("<path d=\"M25 42 Q46 2 76 30 L74 42 Q50 34 25 42Z\" fill=\"#dc2626\"/>");
                sb.Append("<rect x=\"23\" y=\"38\" width=\"54\" height=\"9\" rx=\"4.5\" fill=\"#ffffff\"/><circle cx=\"76\" cy=\"30\" r=\"6\" fill=\"#ffffff\"/>");
                break;
        }
        // глаза
        switch (eyes)
        {
            case 0: sb.Append("<circle cx=\"40\" cy=\"50\" r=\"3\" fill=\"#111827\"/><circle cx=\"60\" cy=\"50\" r=\"3\" fill=\"#111827\"/>"); break;
            case 1: sb.Append("<path d=\"M35 51 Q40 45 45 51\" stroke=\"#111827\" stroke-width=\"3\" fill=\"none\" stroke-linecap=\"round\"/><path d=\"M55 51 Q60 45 65 51\" stroke=\"#111827\" stroke-width=\"3\" fill=\"none\" stroke-linecap=\"round\"/>"); break;
            case 2: sb.Append("<circle cx=\"40\" cy=\"50\" r=\"5\" fill=\"#fff\"/><circle cx=\"60\" cy=\"50\" r=\"5\" fill=\"#fff\"/><circle cx=\"41\" cy=\"50\" r=\"2.5\" fill=\"#111827\"/><circle cx=\"61\" cy=\"50\" r=\"2.5\" fill=\"#111827\"/>"); break;
            default: sb.Append("<path d=\"M35 50 H45\" stroke=\"#111827\" stroke-width=\"3\" stroke-linecap=\"round\"/><path d=\"M55 50 H65\" stroke=\"#111827\" stroke-width=\"3\" stroke-linecap=\"round\"/>"); break;
        }
        if (glasses)
            sb.Append("<circle cx=\"40\" cy=\"50\" r=\"7\" fill=\"none\" stroke=\"#111827\" stroke-width=\"2\"/><circle cx=\"60\" cy=\"50\" r=\"7\" fill=\"none\" stroke=\"#111827\" stroke-width=\"2\"/><path d=\"M47 50 H53\" stroke=\"#111827\" stroke-width=\"2\"/>");
        // рот
        switch (mouth)
        {
            case 0: sb.Append("<path d=\"M41 61 Q50 69 59 61\" stroke=\"#111827\" stroke-width=\"3\" fill=\"none\" stroke-linecap=\"round\"/>"); break;
            case 1: sb.Append("<ellipse cx=\"50\" cy=\"63\" rx=\"6\" ry=\"5\" fill=\"#7f1d1d\"/>"); break;
            case 2: sb.Append("<path d=\"M43 63 H57\" stroke=\"#111827\" stroke-width=\"3\" stroke-linecap=\"round\"/>"); break;
            default: sb.Append("<path d=\"M40 60 Q50 72 60 60 Z\" fill=\"#ffffff\" stroke=\"#111827\" stroke-width=\"2\" stroke-linejoin=\"round\"/>"); break;
        }
        sb.Append("</g></svg>");
        return sb.ToString();
    }

    /// <summary>Новое случайное зерно для аватара.</summary>
    public static string RandomSeed() => Guid.NewGuid().ToString("N")[..8];
}
