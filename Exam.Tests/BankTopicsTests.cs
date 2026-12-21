using Exam.Core.Domain;
using Exam.Infrastructure.Banking;

namespace Exam.Tests;

public class BankTopicsTests
{
    [Fact]
    public void Funksiyalar_resolves_to_graphs_chapter_not_every_function_word()
    {
        var wanted = BankTopics.Resolve(new[] { "Funksiyalar" });
        Assert.Equal(new[] { "Funksiyalar və qrafiklər" }, wanted);

        var pool = new[]
        {
            Bank("G", "Funksiyalar və qrafiklər"),
            Bank("T", "Triqonometrik funksiyalar. Triqonometrik tənliklər"),
            Bank("L", "Üstlü və loqarifmik funksiyalar"),
            Bank("I", "İbtidai funksiya və inteqral"),
            Bank("U", "Üçbucaqlar"),
        };
        var hit = BankTopics.Filter(pool, wanted);
        Assert.Equal(new[] { "G" }, hit.Select(q => q.Qnum));
    }

    [Fact]
    public void Exact_catalog_title_does_not_substring_match()
    {
        var wanted = BankTopics.Resolve(new[] { "Funksiyalar və qrafiklər" });
        Assert.Equal(new[] { "Funksiyalar və qrafiklər" }, wanted);
        Assert.True(BankTopics.Matches("Funksiyalar və qrafiklər", wanted));
        Assert.False(BankTopics.Matches("Üstlü və loqarifmik funksiyalar", wanted));
        Assert.False(BankTopics.Matches("Üçbucaqlar", wanted));
    }

    [Fact]
    public void Fold_treats_schwa_as_spelling_not_as_contains()
    {
        var wanted = BankTopics.Resolve(new[] { "Heqiqi ededler" });
        Assert.Equal(new[] { "Həqiqi ədədlər" }, wanted);
        Assert.True(BankTopics.Matches("Həqiqi ədədlər", wanted));
        Assert.False(BankTopics.Matches("Kompleks ədədlər", wanted));
    }

    [Fact]
    public void Empty_topic_filter_does_not_invent_rows()
    {
        var pool = new[] { Bank("U", "Üçbucaqlar") };
        var wanted = BankTopics.Resolve(new[] { "Funksiyalar və qrafiklər" });
        Assert.Empty(BankTopics.Filter(pool, wanted));
    }

    [Fact]
    public void Difficulty_fallback_stays_inside_the_same_topic()
    {
        var copies = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var pool = new[]
        {
            Bank("F-ASAN", "Funksiyalar və qrafiklər", "asan"),
            Bank("F-ORTA", "Funksiyalar və qrafiklər", "orta"),
            Bank("U-CETIN", "Üçbucaqlar", "çətin"),
            Bank("U-ORTA", "Üçbucaqlar", "orta"),
        };
        var topicPool = BankTopics.Filter(pool, BankTopics.Resolve(new[] { "Funksiyalar" }));
        var bands = new Dictionary<string, int>
        {
            [BankDifficulty.Asan] = 0,
            [BankDifficulty.Orta] = 0,
            [BankDifficulty.Cetin] = 2
        };
        var taken = BankDifficulty.Fill(
            topicPool, 2, Array.Empty<QuestionBank>(), copies, new Random(1), bands, out var fell);

        Assert.True(fell);
        Assert.Equal(2, taken.Count);
        Assert.All(taken, q => Assert.Equal("Funksiyalar və qrafiklər", q.MainTopic));
        Assert.DoesNotContain(taken, q => q.MainTopic == "Üçbucaqlar");
    }

    private static QuestionBank Bank(string qnum, string topic, string difficulty = "orta") => new()
    {
        Id = qnum.GetHashCode(),
        Qnum = qnum,
        Text = qnum,
        MainTopic = topic,
        DifficultyLevel = difficulty
    };
}
