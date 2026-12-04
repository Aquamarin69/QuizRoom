using QuizRoom.Contracts;
using Xunit;

namespace QuizRoom.Tests;

/// <summary>Тесты подсчёта очков: очки = round(100 * (1 - 0.5 * t / T)), то есть 50..100.</summary>
public class ScoringTests
{
    [Fact]
    public void Fast_answer_gives_max_points() =>
        Assert.Equal(100, Scoring.Calculate(true, 0, 20));

    [Fact]
    public void Example_from_spec_gives_88() =>
        // T = 20 с, ответ за 5 с: 100 * (1 - 0,5 * 5 / 20) = 87,5 -> 88
        Assert.Equal(88, Scoring.Calculate(true, 5, 20));

    [Fact]
    public void Slow_answer_gives_about_half() =>
        Assert.Equal(55, Scoring.Calculate(true, 18, 20));

    [Fact]
    public void Boundary_t_equals_T_gives_50() =>
        Assert.Equal(50, Scoring.Calculate(true, 20, 20));

    [Fact]
    public void After_time_limit_gives_zero() =>
        Assert.Equal(0, Scoring.Calculate(true, 20.01, 20));

    [Fact]
    public void Wrong_answer_gives_zero() =>
        Assert.Equal(0, Scoring.Calculate(false, 1, 20));

    [Fact]
    public void No_answer_gives_zero() =>
        // Отсутствие ответа считается неверным
        Assert.Equal(0, Scoring.Calculate(false, 0, 20));

    [Fact]
    public void Result_is_rounded_to_integer() =>
        // 100 * (1 - 0.5 / 3) = 83.33
        Assert.Equal(83, Scoring.Calculate(true, 1, 3));

    [Fact]
    public void Question_without_time_limit_gives_flat_max_points() =>
        Assert.Equal(100, Scoring.Calculate(true, 999, 0));

    [Fact]
    public void Question_without_time_limit_wrong_answer_gives_zero() =>
        Assert.Equal(0, Scoring.Calculate(false, 5, 0));
}
