using System.Security.Claims;
using Exam.Core.Domain;
using Exam.Core.DTOs.QuestionBank;
using Exam.Core.Enums;
using Exam.Infrastructure;
using Exam.Infrastructure.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Exam.Tests;

public class QuestionBankTopicFilterTests
{
    [Fact]
    public async Task CopyFromBank_keeps_only_the_requested_MainTopic()
    {
        await using var db = CreateDb();
        SeedExam(db, 10);
        db.QuestionBank.AddRange(
            Bank(1, "FN-1", "Funksiyalar və qrafiklər"),
            Bank(2, "FN-2", "Funksiyalar və qrafiklər"),
            Bank(3, "TR-1", "Triqonometrik funksiyalar. Triqonometrik tənliklər"),
            Bank(4, "UC-1", "Üçbucaqlar"));
        await db.SaveChangesAsync();

        var service = new QuestionBankService(db, AdminTenant(db));
        var result = await service.CopyFromBankAsync(10, new FromBankRequestDto
        {
            Count = 10,
            Topics = new List<string> { "Funksiyalar" }
        });

        Assert.Equal(2, result.Added);
        Assert.Equal(new[] { "FN-1", "FN-2" }, result.CopiedQnums.OrderBy(x => x));
        Assert.DoesNotContain("TR-1", result.CopiedQnums);
        Assert.DoesNotContain("UC-1", result.CopiedQnums);
    }

    [Fact]
    public async Task CopyFromBank_does_not_fill_empty_topic_from_other_chapters()
    {
        await using var db = CreateDb();
        SeedExam(db, 11);
        db.QuestionBank.Add(Bank(1, "UC-1", "Üçbucaqlar"));
        await db.SaveChangesAsync();

        var service = new QuestionBankService(db, AdminTenant(db));
        var result = await service.CopyFromBankAsync(11, new FromBankRequestDto
        {
            Count = 25,
            Topics = new List<string> { "Funksiyalar və qrafiklər" }
        });

        Assert.Equal(0, result.Added);
        Assert.Empty(result.CopiedQnums);
        Assert.Contains(result.Warnings, w => w.Contains("Mövzu filtri", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CopyFromBank_cetin_fallback_stays_in_topic()
    {
        await using var db = CreateDb();
        SeedExam(db, 12);
        db.QuestionBank.AddRange(
            Bank(1, "F-A", "Funksiyalar və qrafiklər", "asan"),
            Bank(2, "F-O", "Funksiyalar və qrafiklər", "orta"),
            Bank(3, "U-C", "Üçbucaqlar", "çətin"));
        await db.SaveChangesAsync();

        var service = new QuestionBankService(db, AdminTenant(db));
        var result = await service.CopyFromBankAsync(12, new FromBankRequestDto
        {
            Count = 2,
            Topics = new List<string> { "Funksiyalar və qrafiklər" },
            CetinCount = 2,
            DifficultyStrict = false
        });

        Assert.Equal(2, result.Added);
        Assert.Contains("F-A", result.CopiedQnums);
        Assert.Contains("F-O", result.CopiedQnums);
        Assert.DoesNotContain("U-C", result.CopiedQnums);
        Assert.Contains(result.Warnings, w => w.Contains("çətin→orta→asan", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CopyFromBank_listed_cetin_still_falls_back_inside_topic()
    {
        await using var db = CreateDb();
        SeedExam(db, 13);
        db.QuestionBank.AddRange(
            Bank(1, "F-O", "Funksiyalar və qrafiklər", "orta"),
            Bank(2, "U-C", "Üçbucaqlar", "çətin"));
        await db.SaveChangesAsync();

        var service = new QuestionBankService(db, AdminTenant(db));
        var result = await service.CopyFromBankAsync(13, new FromBankRequestDto
        {
            Count = 1,
            Topics = new List<string> { "Funksiyalar və qrafiklər" },
            DifficultyLevel = "Çətin",
            DifficultyStrict = false
        });

        Assert.Equal(1, result.Added);
        Assert.Equal(new[] { "F-O" }, result.CopiedQnums);
        Assert.DoesNotContain("U-C", result.CopiedQnums);
    }

    private static void SeedExam(ExamDbContext db, int examId)
    {
        db.Subjects.Add(new Subject { Id = 1, Name = "Riyaziyyat" });
        db.Exams.Add(new Exam.Core.Domain.Exam
        {
            Id = examId,
            SubjectId = 1,
            Title = "Teacher sınaq",
            DurationMinutes = 40,
            TotalQuestions = 25,
            StartTime = DateTime.UtcNow.AddHours(-1),
            EndTime = DateTime.UtcNow.AddHours(1),
            Status = ExamStatus.Live,
            TeacherId = 1
        });
    }

    private static ExamDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ExamDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new ExamDbContext(options);
    }

    private static CurrentTenant AdminTenant(ExamDbContext db)
    {
        var http = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, "1"),
                        new Claim(ClaimTypes.Role, "Admin")
                    },
                    "test"))
            }
        };
        return new CurrentTenant(http, db);
    }

    private static QuestionBank Bank(int id, string qnum, string topic, string difficulty = "orta") => new()
    {
        Id = id,
        Qnum = qnum,
        Text = qnum,
        Type = QuestionType.SingleChoice,
        InputKind = "Choice",
        Points = 1,
        Audience = "teacher",
        MainTopic = topic,
        DifficultyLevel = difficulty
    };
}
