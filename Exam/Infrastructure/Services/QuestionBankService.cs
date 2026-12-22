using Exam.Core.Domain;
using Exam.Core.DTOs.QuestionBank;
using Exam.Core.Enums;
using Exam.Core.Exceptions;
using Exam.Core.Interfaces;
using Exam.Infrastructure;
using Exam.Infrastructure.Banking;
using Microsoft.EntityFrameworkCore;

namespace Exam.Infrastructure.Services
{
    public class QuestionBankService : IQuestionBankService
    {
        private readonly ExamDbContext _context;
        private readonly CurrentTenant _tenant;

        public QuestionBankService(ExamDbContext context, CurrentTenant tenant)
        {
            _context = context;
            _tenant = tenant;
        }

        public async Task<QuestionBankImportResultDto> ImportCsvAsync(Stream csvStream, CancellationToken cancellationToken = default)
        {
            var result = new QuestionBankImportResultDto();
            var rows = QuestionBankCsv.Parse(csvStream);
            if (rows.Count == 0)
            {
                result.Errors.Add("CSV boşdur və ya başlıq sətri yoxdur.");
                return result;
            }

            var qnums = rows.Select(r => r.Entity.Qnum).Where(q => !string.IsNullOrWhiteSpace(q)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var existing = await _context.QuestionBank
                .Where(q => qnums.Contains(q.Qnum))
                .ToListAsync(cancellationToken);
            var existingByQnum = existing.ToDictionary(q => q.Qnum, StringComparer.OrdinalIgnoreCase);
            var existingIds = existing.Select(q => q.Id).ToList();
            var existingOptions = existingIds.Count == 0
                ? new List<QuestionBankOption>()
                : await _context.QuestionBankOptions
                    .Where(o => existingIds.Contains(o.QuestionBankId))
                    .ToListAsync(cancellationToken);

            var insertedRows = new List<QuestionBankImportRow>();
            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.Entity.Qnum))
                {
                    result.Skipped++;
                    result.Errors.Add($"Sətir {row.Line}: Qnum boşdur.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(row.Entity.Text))
                {
                    result.Skipped++;
                    result.Errors.Add($"Sətir {row.Line} ({row.Entity.Qnum}): Text boşdur.");
                    continue;
                }

                if (existingByQnum.TryGetValue(row.Entity.Qnum, out var current))
                {
                    CopyBankFields(row.Entity, current);
                    var opts = existingOptions.Where(o => o.QuestionBankId == current.Id).ToList();
                    _context.QuestionBankOptions.RemoveRange(opts);
                    foreach (var o in row.Options)
                        o.QuestionBankId = current.Id;
                    _context.QuestionBankOptions.AddRange(row.Options);
                    result.Updated++;
                }
                else
                {
                    _context.QuestionBank.Add(row.Entity);
                    existingByQnum[row.Entity.Qnum] = row.Entity;
                    insertedRows.Add(row);
                    result.Inserted++;
                }
            }

            await _context.SaveChangesAsync(cancellationToken);

            foreach (var row in insertedRows)
            {
                foreach (var o in row.Options)
                    o.QuestionBankId = row.Entity.Id;
                if (row.Options.Count > 0)
                    _context.QuestionBankOptions.AddRange(row.Options);
            }

            await _context.SaveChangesAsync(cancellationToken);
            return result;
        }

        public async Task<FromBankResultDto> CopyFromBankAsync(int examId, FromBankRequestDto quota, CancellationToken cancellationToken = default)
        {
            var exam = await _context.Exams.FirstOrDefaultAsync(e => e.Id == examId, cancellationToken);
            if (exam == null || !_tenant.CanAccessExam(exam))
                throw new KeyNotFoundException("İmtahan tapılmadı.");

            quota ??= new FromBankRequestDto();
            ExamSharing.EnsurePublicAllowsTopics(exam.IsPublic, quota.Topics ?? Enumerable.Empty<string>());
            var kind = PaperQuotas.ParseKind(quota.Kind, quota.Audience);
            var allowSituation = PaperQuotas.AllowSituation(kind, quota.Audience);
            var allowIsbat = PaperQuotas.AllowIsbat(kind, quota.Audience);
            var audienceFilter = PaperQuotas.NormalizeAudience(quota.Audience)
                ?? PaperQuotas.AudienceFromKind(kind);

            var paper = ResolveQuota(quota, kind, exam.TotalQuestions);

            if (!allowSituation)
                paper = new PaperQuota { Mcq = paper.Mcq, OpenCoded = paper.OpenCoded, Written = paper.Written, Situation = 0, FillAny = paper.FillAny };

            var query = _context.QuestionBank.AsNoTracking().AsQueryable();
            if (audienceFilter is "weekly" or "teacher")
            {
                query = query.Where(q => q.Audience != null && q.Audience != "");
            }
            if (!string.IsNullOrWhiteSpace(quota.Grade))
            {
                var grade = PaperQuotas.NormalizeGrade(quota.Grade);
                query = query.Where(q => q.Grade == null || q.Grade == "" || q.Grade.Contains(grade));
            }
            if (!string.IsNullOrWhiteSpace(quota.DifficultyLevel))
            {
                var levels = quota.DifficultyLevel
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                query = query.Where(q => q.DifficultyLevel != null && levels.Contains(q.DifficultyLevel));
            }
            if (quota.Topics is { Count: > 0 })
            {
                var topics = quota.Topics.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();
                if (topics.Count > 0)
                    query = query.Where(q => q.MainTopic != null && topics.Contains(q.MainTopic));
            }
            if (!string.IsNullOrWhiteSpace(quota.Subject))
            {
                var subject = quota.Subject.Trim();
                query = query.Where(q => q.Subject == null || q.Subject == "" || q.Subject == subject);
            }
            if (!string.IsNullOrWhiteSpace(quota.Language))
            {
                var lang = quota.Language.Trim();
                query = query.Where(q => q.Language == null || q.Language == "" || q.Language == lang);
            }

            var pool = await query.ToListAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(audienceFilter))
                pool = pool.Where(q => PaperQuotas.BankAudienceFits(q.Audience, audienceFilter)).ToList();
            if (!allowIsbat)
                pool = pool.Where(q => !IsIsbat(q)).ToList();
            if (!allowSituation)
                pool = pool.Where(q => string.IsNullOrWhiteSpace(q.SituationId)).ToList();

            var copyCounts = await LoadCopyCountsAsync(cancellationToken);
            var selected = SelectPool(pool, paper, allowSituation, copyCounts);
            ExamSharing.EnsurePublicAllowsTopics(
                exam.IsPublic,
                (quota.Topics ?? Enumerable.Empty<string>()).Concat(selected.Select(q => q.MainTopic)));
            await ReplaceOrConflictAsync(examId, cancellationToken);
            var selectedIds = selected.Select(q => q.Id).ToList();
            var bankOptions = selectedIds.Count == 0
                ? new List<QuestionBankOption>()
                : await _context.QuestionBankOptions
                    .AsNoTracking()
                    .Where(o => selectedIds.Contains(o.QuestionBankId))
                    .ToListAsync(cancellationToken);

            var added = 0;
            var copied = new List<string>();
            var counts = new Dictionary<BankSlot, int>
            {
                [BankSlot.Mcq] = 0,
                [BankSlot.OpenCoded] = 0,
                [BankSlot.Written] = 0,
                [BankSlot.Situation] = 0
            };

            var pending = new List<(Question Question, QuestionBank Bank)>();
            foreach (var bank in selected)
            {
                var question = new Question
                {
                    ExamId = examId,
                    Text = ExamQuestionText(bank),
                    Type = bank.Type,
                    InputKind = string.IsNullOrWhiteSpace(bank.InputKind)
                        ? (bank.Type == QuestionType.OpenEnded ? "Text" : "Choice")
                        : bank.InputKind,
                    CorrectText = bank.CorrectText,
                    Points = bank.Points > 0 ? bank.Points : 1,
                    FigureUrl = bank.FigureUrl,
                    SourceQnum = bank.Qnum
                };
                _context.Questions.Add(question);
                pending.Add((question, bank));
            }

            await _context.SaveChangesAsync(cancellationToken);

            foreach (var (question, bank) in pending)
            {
                var slot = Classify(bank);
                var opts = bankOptions.Where(o => o.QuestionBankId == bank.Id).ToList();
                if (opts.Count > 0 && question.Type != QuestionType.OpenEnded)
                {
                    _context.QuestionOptions.AddRange(opts.Select(o => new QuestionOption
                    {
                        QuestionId = question.Id,
                        OptionText = o.OptionText,
                        IsCorrect = o.IsCorrect
                    }));
                }

                added++;
                copied.Add(bank.Qnum);
                counts[slot] = counts[slot] + 1;
            }

            exam.TotalQuestions = await _context.Questions.CountAsync(q => q.ExamId == examId, cancellationToken);
            var copiedTopics = ExamSharing.DistinctTopics(selected.Select(q => q.MainTopic));
            if (copiedTopics.Count == 1)
                exam.Topic = copiedTopics[0];
            await TouchUsageAsync(selected.Select(s => s.Id).ToList(), cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);

            var warnings = new List<string>();
            if (!paper.FillAny)
            {
                WarnIfShort(warnings, "MCQ", paper.Mcq, counts[BankSlot.Mcq]);
                WarnIfShort(warnings, "open coded", paper.OpenCoded, counts[BankSlot.OpenCoded]);
                WarnIfShort(warnings, "written", paper.Written, counts[BankSlot.Written]);
                WarnIfShort(warnings, "situation", paper.Situation, counts[BankSlot.Situation]);
            }
            else if (paper.Mcq > added)
            {
                warnings.Add($"requested {paper.Mcq}, copied {added}.");
            }

            return new FromBankResultDto
            {
                ExamId = examId,
                Added = added,
                Mcq = counts[BankSlot.Mcq],
                OpenCoded = counts[BankSlot.OpenCoded],
                Written = counts[BankSlot.Written],
                Situation = counts[BankSlot.Situation],
                CopiedQnums = copied,
                Warnings = warnings
            };
        }

        private static PaperQuota ResolveQuota(FromBankRequestDto quota, PaperKind kind, int examTotal)
        {
            var known = PaperQuotas.ForKnownKind(quota.Grade, kind);
            var mcq = quota.McqCount ?? known?.Mcq;
            var open = quota.OpenCodedCount ?? known?.OpenCoded;
            var written = quota.WrittenCount ?? known?.Written;
            var situation = quota.SituationCount ?? known?.Situation;

            if (mcq == null && open == null && written == null && situation == null)
            {
                var n = quota.Count is > 0 ? quota.Count.Value : (examTotal > 0 ? examTotal : 10);
                return new PaperQuota { Mcq = n, FillAny = true };
            }

            return new PaperQuota
            {
                Mcq = mcq ?? 0,
                OpenCoded = open ?? 0,
                Written = written ?? 0,
                Situation = situation ?? 0
            };
        }

        private static List<QuestionBank> SelectPool(
            List<QuestionBank> pool,
            PaperQuota paper,
            bool allowSituation,
            IReadOnlyDictionary<string, int> copies)
        {
            var rng = Random.Shared;
            var used = new HashSet<int>();
            var result = new List<QuestionBank>();

            if (allowSituation && paper.Situation > 0)
            {
                var groups = pool
                    .Where(q => !string.IsNullOrWhiteSpace(q.SituationId))
                    .GroupBy(q => q.SituationId!, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderBy(x => x.Qnum).ToList())
                    .Where(g => g.Count > 0 && g.Count <= paper.Situation)
                    .ToList();

                var remaining = paper.Situation;
                while (remaining > 0)
                {
                    var fit = groups.Where(g => g.All(q => !used.Contains(q.Id)) && g.Count <= remaining).ToList();
                    if (fit.Count == 0) break;
                    var chosen = fit
                        .OrderBy(g => g.All(q => BankUsage.Unused(q, copies)) ? 0 : 1)
                        .ThenBy(g => g.Min(q => BankUsage.EffectiveUse(q, copies)))
                        .ThenBy(g => g.Min(q => q.LastUsedAt ?? DateTime.MinValue))
                        .ThenBy(g => g.Count == remaining ? 0 : 1)
                        .ThenByDescending(g => g.Count)
                        .ThenBy(_ => rng.Next())
                        .First();
                    foreach (var q in chosen)
                    {
                        if (used.Add(q.Id))
                            result.Add(q);
                    }
                    remaining -= chosen.Count;
                }
            }

            if (paper.FillAny)
            {
                var need = Math.Max(0, paper.Mcq - result.Count);
                var candidates = pool.Where(q => !used.Contains(q.Id) && Classify(q) != BankSlot.Situation);
                foreach (var q in BankUsage.TakePreferred(candidates, need, result, copies, rng))
                {
                    used.Add(q.Id);
                    result.Add(q);
                }
                return result;
            }

            TakeSlot(result, used, pool, BankSlot.Mcq, paper.Mcq, copies, rng);
            TakeSlot(result, used, pool, BankSlot.OpenCoded, paper.OpenCoded, copies, rng);
            TakeSlot(result, used, pool, BankSlot.Written, paper.Written, copies, rng);
            return result;
        }

        private static void TakeSlot(
            List<QuestionBank> result,
            HashSet<int> used,
            List<QuestionBank> pool,
            BankSlot slot,
            int need,
            IReadOnlyDictionary<string, int> copies,
            Random rng)
        {
            if (need <= 0) return;
            var candidates = pool.Where(q => !used.Contains(q.Id) && Classify(q) == slot);
            foreach (var q in BankUsage.TakePreferred(candidates, need, result, copies, rng))
            {
                used.Add(q.Id);
                result.Add(q);
            }
        }

        internal static BankSlot Classify(QuestionBank q)
        {
            if (!string.IsNullOrWhiteSpace(q.SituationId))
                return BankSlot.Situation;
            if (QuestionBankCsv.IsOpenKind(q.InputKind) && !q.InputKind.Equals("Text", StringComparison.OrdinalIgnoreCase))
                return BankSlot.OpenCoded;
            if (q.Type == QuestionType.OpenEnded || q.InputKind.Equals("Text", StringComparison.OrdinalIgnoreCase))
                return BankSlot.Written;
            return BankSlot.Mcq;
        }

        private async Task ReplaceOrConflictAsync(int examId, CancellationToken cancellationToken)
        {
            var existing = await _context.Questions
                .Where(q => q.ExamId == examId)
                .ToListAsync(cancellationToken);
            if (existing.Count == 0) return;

            var bankSourced = existing.Where(q => !string.IsNullOrWhiteSpace(q.SourceQnum)).ToList();
            if (bankSourced.Count == 0)
            {
                throw new FromBankConflictException(
                    "Bu imtahanda bankdan kopyalanmamış suallar var (SourceQnum yoxdur). Əl ilə əlavə olunanları silməmək üçün from-bank rədd edildi.");
            }

            var ids = bankSourced.Select(q => q.Id).ToList();
            var answered = await _context.StudentAnswers
                .AnyAsync(a => ids.Contains(a.QuestionId), cancellationToken);
            if (answered)
            {
                throw new FromBankConflictException(
                    "Bank suallarının artıq cavabları var; from-bank əvəzləməsi rədd edildi.");
            }

            var optionIds = await _context.QuestionOptions
                .Where(o => ids.Contains(o.QuestionId))
                .Select(o => o.Id)
                .ToListAsync(cancellationToken);
            if (optionIds.Count > 0)
            {
                var optionAnswers = await _context.StudentAnswers
                    .Where(a => a.SelectedOptionId != null && optionIds.Contains(a.SelectedOptionId.Value))
                    .ToListAsync(cancellationToken);
                if (optionAnswers.Count > 0)
                    throw new FromBankConflictException(
                        "Bank suallarının artıq cavabları var; from-bank əvəzləməsi rədd edildi.");
            }

            var options = await _context.QuestionOptions
                .Where(o => ids.Contains(o.QuestionId))
                .ToListAsync(cancellationToken);
            _context.QuestionOptions.RemoveRange(options);
            _context.Questions.RemoveRange(bankSourced);
            await _context.SaveChangesAsync(cancellationToken);
        }

        internal static string ExamQuestionText(QuestionBank bank)
        {
            var text = bank.Text ?? "";
            var title = bank.SituationTitle?.Trim();
            if (!string.IsNullOrWhiteSpace(title)
                && !text.Contains(title, StringComparison.OrdinalIgnoreCase))
            {
                text = title + "\n\n" + text;
            }

            var figure = bank.FigureUrl?.Trim();
            if (!string.IsNullOrWhiteSpace(figure) && !text.Contains(figure, StringComparison.OrdinalIgnoreCase))
            {
                text = text + "\n\n<img src=\"" + figure + "\" alt=\"figure\" />\n\n![figure](" + figure + ")";
            }

            return text;
        }

        internal static bool IsIsbat(QuestionBank q)
        {
            var blob = $"{q.MainTopic} {q.SituationTitle} {q.Text}";
            return blob.Contains("isbat", StringComparison.OrdinalIgnoreCase)
                || blob.Contains("sübut", StringComparison.OrdinalIgnoreCase)
                || blob.Contains("subut", StringComparison.OrdinalIgnoreCase);
        }

        private static void CopyBankFields(QuestionBank src, QuestionBank dest)
        {
            dest.Text = src.Text;
            dest.Type = src.Type;
            dest.InputKind = src.InputKind;
            dest.CorrectText = src.CorrectText;
            dest.DifficultyLevel = src.DifficultyLevel;
            dest.Points = src.Points;
            dest.Grade = src.Grade;
            dest.Subject = src.Subject;
            dest.Audience = src.Audience;
            dest.MainTopic = src.MainTopic;
            dest.Language = src.Language;
            dest.SituationId = src.SituationId;
            dest.SituationTitle = src.SituationTitle;
            dest.FigureUrl = src.FigureUrl;
        }

        private async Task<Dictionary<string, int>> LoadCopyCountsAsync(CancellationToken cancellationToken)
        {
            var rows = await _context.Questions
                .AsNoTracking()
                .Where(q => q.SourceQnum != null && q.SourceQnum != "")
                .Select(q => new { q.SourceQnum, q.ExamId })
                .ToListAsync(cancellationToken);
            return rows
                .GroupBy(r => r.SourceQnum!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(x => x.ExamId).Distinct().Count(), StringComparer.OrdinalIgnoreCase);
        }

        private async Task TouchUsageAsync(List<int> bankIds, CancellationToken cancellationToken)
        {
            if (bankIds.Count == 0) return;
            var rows = await _context.QuestionBank
                .Where(q => bankIds.Contains(q.Id))
                .ToListAsync(cancellationToken);
            var qnums = rows.Select(r => r.Qnum).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            var fresh = await _context.Questions
                .AsNoTracking()
                .Where(q => q.SourceQnum != null && qnums.Contains(q.SourceQnum))
                .Select(q => new { q.SourceQnum, q.ExamId })
                .ToListAsync(cancellationToken);
            var counts = fresh
                .GroupBy(r => r.SourceQnum!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(x => x.ExamId).Distinct().Count(), StringComparer.OrdinalIgnoreCase);
            var now = DateTime.UtcNow;
            foreach (var row in rows)
            {
                counts.TryGetValue(row.Qnum, out var n);
                row.UseCount = Math.Max(row.UseCount, n);
                row.LastUsedAt = now;
            }
        }

        private static void WarnIfShort(List<string> warnings, string label, int need, int got)
        {
            if (need > got)
                warnings.Add($"{label}: requested {need}, copied {got}.");
        }

        public async Task<IReadOnlyList<BankTopicDto>> ListTopicsAsync(CancellationToken cancellationToken = default)
        {
            EnsureApprovedColumn();
            var rows = await _context.QuestionBank
                .AsNoTracking()
                .Select(q => new { q.MainTopic, q.Approved })
                .ToListAsync(cancellationToken);

            return rows
                .Select(q => string.IsNullOrWhiteSpace(q.MainTopic) ? "Mövzu yoxdur" : q.MainTopic.Trim())
                .GroupBy(topic => topic, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var sample = rows.Where(r =>
                    {
                        var name = string.IsNullOrWhiteSpace(r.MainTopic) ? "Mövzu yoxdur" : r.MainTopic.Trim();
                        return string.Equals(name, g.Key, StringComparison.OrdinalIgnoreCase);
                    }).ToList();
                    var approved = sample.Count(r => r.Approved);
                    return new BankTopicDto
                    {
                        Topic = g.First(),
                        Count = sample.Count,
                        Approved = approved,
                        Pending = sample.Count - approved
                    };
                })
                .OrderBy(t => t.Topic, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        public async Task<IReadOnlyList<BankCardDto>> ListCardsAsync(string? topic, bool skipApproved, CancellationToken cancellationToken = default)
        {
            EnsureApprovedColumn();
            var query = _context.QuestionBank.AsQueryable();
            if (!string.IsNullOrWhiteSpace(topic))
            {
                var needle = topic.Trim();
                if (string.Equals(needle, "Mövzu yoxdur", StringComparison.OrdinalIgnoreCase))
                    query = query.Where(q => q.MainTopic == null || q.MainTopic == "");
                else
                    query = query.Where(q => q.MainTopic == needle);
            }
            if (skipApproved)
                query = query.Where(q => !q.Approved);

            var rows = await query
                .OrderBy(q => q.Qnum)
                .ThenBy(q => q.Id)
                .ToListAsync(cancellationToken);
            return await MapCardsAsync(rows, cancellationToken);
        }

        public async Task<BankCardDto> CreateCardAsync(CreateBankCardDto dto, CancellationToken cancellationToken = default)
        {
            EnsureApprovedColumn();
            dto ??= new CreateBankCardDto();
            var topic = (dto.MainTopic ?? "").Trim();
            var text = (dto.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(topic))
                throw new ArgumentException("Mövzu yazın.");
            if (string.IsNullOrWhiteSpace(text))
                throw new ArgumentException("Şərt yazın.");

            var kind = (dto.InputKind ?? "Choice").Trim();
            var open = string.Equals(kind, "Text", StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, "Integer", StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, "Decimal", StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, "OpenEnded", StringComparison.OrdinalIgnoreCase);

            var options = (dto.Options ?? new List<BankCardOptionDto>())
                .Select(o => new QuestionBankOption
                {
                    OptionText = (o.Text ?? "").Trim(),
                    IsCorrect = o.IsCorrect
                })
                .Where(o => o.OptionText.Length > 0 || o.IsCorrect)
                .ToList();

            if (open)
            {
                if (string.IsNullOrWhiteSpace(dto.CorrectText))
                    throw new ArgumentException("Açıq cavab yazın.");
            }
            else if (options.Count < 2)
            {
                throw new ArgumentException("Ən azı iki cavab variantı yazın.");
            }
            else if (!options.Any(o => o.IsCorrect))
            {
                throw new ArgumentException("Düzgün cavabı işarələyin.");
            }

            var row = new QuestionBank
            {
                Qnum = await NextAdminQnumAsync(cancellationToken),
                Text = text,
                Type = open ? QuestionType.OpenEnded : QuestionType.SingleChoice,
                InputKind = open ? "Text" : "Choice",
                CorrectText = string.IsNullOrWhiteSpace(dto.CorrectText) ? null : dto.CorrectText.Trim(),
                DifficultyLevel = NormalizeDifficulty(dto.DifficultyLevel),
                Grade = string.IsNullOrWhiteSpace(dto.Grade) ? null : dto.Grade.Trim(),
                Subject = "Riyaziyyat",
                MainTopic = topic,
                Approved = false,
            };

            _context.QuestionBank.Add(row);
            await _context.SaveChangesAsync(cancellationToken);

            if (!open && options.Count > 0)
            {
                foreach (var opt in options)
                    opt.QuestionBankId = row.Id;
                _context.QuestionBankOptions.AddRange(options);
                await _context.SaveChangesAsync(cancellationToken);
            }

            var mapped = await MapCardsAsync(new List<QuestionBank> { row }, cancellationToken);
            return mapped[0];
        }

        public async Task<BankCardDto?> UpdateCardAsync(int id, UpdateBankCardDto dto, CancellationToken cancellationToken = default)
        {
            EnsureApprovedColumn();
            var row = await _context.QuestionBank.FirstOrDefaultAsync(q => q.Id == id, cancellationToken);
            if (row == null) return null;
            dto ??= new UpdateBankCardDto();

            if (dto.Text != null)
                row.Text = dto.Text.Trim();
            if (dto.CorrectText != null)
                row.CorrectText = string.IsNullOrWhiteSpace(dto.CorrectText) ? null : dto.CorrectText.Trim();
            if (dto.ClearFigure == true)
                row.FigureUrl = null;
            else if (dto.FigureUrl != null)
                row.FigureUrl = string.IsNullOrWhiteSpace(dto.FigureUrl) ? null : dto.FigureUrl.Trim();

            if (dto.Options != null)
            {
                var existing = await _context.QuestionBankOptions
                    .Where(o => o.QuestionBankId == row.Id)
                    .ToListAsync(cancellationToken);
                _context.QuestionBankOptions.RemoveRange(existing);
                var next = dto.Options
                    .Select(o => new QuestionBankOption
                    {
                        QuestionBankId = row.Id,
                        OptionText = (o.Text ?? "").Trim(),
                        IsCorrect = o.IsCorrect
                    })
                    .Where(o => o.OptionText.Length > 0 || o.IsCorrect)
                    .ToList();
                if (next.Count > 0)
                    _context.QuestionBankOptions.AddRange(next);
            }

            await _context.SaveChangesAsync(cancellationToken);
            var mapped = await MapCardsAsync(new List<QuestionBank> { row }, cancellationToken);
            return mapped.FirstOrDefault();
        }

        public async Task<BankCardDto?> SetFigureAsync(int id, string figureUrl, CancellationToken cancellationToken = default)
        {
            EnsureApprovedColumn();
            var row = await _context.QuestionBank.FirstOrDefaultAsync(q => q.Id == id, cancellationToken);
            if (row == null) return null;
            row.FigureUrl = string.IsNullOrWhiteSpace(figureUrl) ? null : figureUrl.Trim();
            await _context.SaveChangesAsync(cancellationToken);
            var mapped = await MapCardsAsync(new List<QuestionBank> { row }, cancellationToken);
            return mapped.FirstOrDefault();
        }

        public async Task<BankCardDto?> ApproveCardAsync(int id, CancellationToken cancellationToken = default)
        {
            EnsureApprovedColumn();
            var row = await _context.QuestionBank.FirstOrDefaultAsync(q => q.Id == id, cancellationToken);
            if (row == null) return null;
            row.Approved = true;
            await _context.SaveChangesAsync(cancellationToken);
            var mapped = await MapCardsAsync(new List<QuestionBank> { row }, cancellationToken);
            return mapped.FirstOrDefault();
        }

        private void EnsureApprovedColumn()
        {
            try
            {
                _context.Database.ExecuteSqlRaw(
                    "IF COL_LENGTH('QuestionBank', 'Approved') IS NULL ALTER TABLE QuestionBank ADD Approved bit NOT NULL CONSTRAINT DF_QuestionBank_Approved DEFAULT(0);");
            }
            catch
            {
                /* already exists / no permission */
            }
        }

        private async Task<List<BankCardDto>> MapCardsAsync(List<QuestionBank> rows, CancellationToken cancellationToken)
        {
            if (rows.Count == 0) return new List<BankCardDto>();
            var ids = rows.Select(r => r.Id).ToList();
            var options = await _context.QuestionBankOptions
                .AsNoTracking()
                .Where(o => ids.Contains(o.QuestionBankId))
                .OrderBy(o => o.Id)
                .ToListAsync(cancellationToken);
            var byBank = options.GroupBy(o => o.QuestionBankId).ToDictionary(g => g.Key, g => g.ToList());

            return rows.Select(row =>
            {
                byBank.TryGetValue(row.Id, out var opts);
                return new BankCardDto
                {
                    Id = row.Id,
                    Qnum = row.Qnum,
                    Text = row.Text ?? "",
                    InputKind = row.InputKind ?? "Choice",
                    Type = row.Type.ToString(),
                    CorrectText = row.CorrectText,
                    DifficultyLevel = row.DifficultyLevel,
                    Grade = row.Grade,
                    MainTopic = row.MainTopic,
                    FigureUrl = row.FigureUrl,
                    Approved = row.Approved,
                    Options = (opts ?? new List<QuestionBankOption>()).Select(o => new BankCardOptionDto
                    {
                        Id = o.Id,
                        Text = o.OptionText,
                        IsCorrect = o.IsCorrect
                    }).ToList()
                };
            }).ToList();
        }

        private async Task<string> NextAdminQnumAsync(CancellationToken cancellationToken)
        {
            var existing = await _context.QuestionBank.AsNoTracking()
                .Where(q => q.Qnum.StartsWith("A"))
                .Select(q => q.Qnum)
                .ToListAsync(cancellationToken);
            var max = 0;
            foreach (var q in existing)
            {
                var tail = q.Length > 1 ? q[1..] : "";
                if (int.TryParse(tail, out var n) && n > max)
                    max = n;
            }
            var used = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
            string next;
            do
            {
                max++;
                next = "A" + max.ToString("000000");
            } while (used.Contains(next));
            return next;
        }

        private static string? NormalizeDifficulty(string? raw)
        {
            var v = (raw ?? "").Trim().ToLowerInvariant();
            if (v is "asan" or "easy") return "asan";
            if (v is "orta" or "medium") return "orta";
            if (v is "çətin" or "cetin" or "cətin" or "hard") return "çətin";
            return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        }
    }
}
