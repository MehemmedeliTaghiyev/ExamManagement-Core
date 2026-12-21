using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Exam.Core.Domain;

namespace Exam.Infrastructure.Banking
{
    /// <summary>
    /// Exact MainTopic matching for from-bank. Fold is spelling-only (ə→e);
    /// it is not a substring / reverse-Contains search. A short name such as
    /// "Funksiyalar" resolves to at most one catalog chapter whose first clause
    /// is that name — never to every chapter that merely contains the word.
    /// </summary>
    public static class BankTopics
    {
        private static readonly Regex ClauseSplit = new(
            @"\s+və\s+|[.;|/·]+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>Official DİM / calendar MainTopic values (bank chapter names).</summary>
        public static readonly IReadOnlyList<string> Catalog = new[]
        {
            "Həqiqi ədədlər",
            "Kompleks ədədlər",
            "Nisbət. Tənasüb. Faiz",
            "Rasional ifadələr",
            "n-ci dərəcədən kök. İrrasional ifadələr. Üstlü qüvvət",
            "Ölçmə. Statistika. Çoxluqlar. Birləşmələr və ehtimal",
            "Birdəyişənli tənliklər və məsələ həlli",
            "Tənliklər sistemi və məsələ həlli",
            "Bərabərsizliklər",
            "Ədədi ardıcıllıqlar. Silsilələr",
            "Funksiyalar və qrafiklər",
            "Triqonometrik funksiyalar. Triqonometrik tənliklər",
            "Üstlü və loqarifmik funksiyalar",
            "Üstlü və loqarifmik tənliklər və bərabərsizliklər",
            "Sadə həndəsi fiqurlar",
            "Çevrə və dairə",
            "Üçbucaqlar",
            "Dördbucaqlılar və çoxbucaqlılar",
            "Fiqurların sahəsi",
            "Koordinatlar üsulu. Hərəkət. Oxşarlıq. Vektorlar",
            "Fəzada nöqtə, düz xətt, müstəvi",
            "Çoxüzlülər, onların səthi və həcmi",
            "Fırlanma fiqurları, onların səthi və həcmi",
            "Törəmə və onun tətbiqləri",
            "Ardıcıllığın və funksiyanın limiti",
            "İbtidai funksiya və inteqral",
        };

        private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["functions"] = "Funksiyalar və qrafiklər",
            ["function"] = "Funksiyalar və qrafiklər",
            ["funksiya"] = "Funksiyalar və qrafiklər",
        };

        public static string Fold(string? raw)
        {
            var s = (raw ?? "").Trim().ToLowerInvariant();
            s = s.Normalize(NormalizationForm.FormD);
            var chars = s.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark);
            s = new string(chars.ToArray());
            return s
                .Replace("ə", "e")
                .Replace("ı", "i")
                .Replace("ö", "o")
                .Replace("ü", "u")
                .Replace("ğ", "g")
                .Replace("ç", "c")
                .Replace("ş", "s")
                .Replace('\u0131', 'i')
                .Replace('\u0130', 'i');
        }

        public static bool EqualsFold(string? a, string? b)
        {
            var left = Fold(a);
            var right = Fold(b);
            return left.Length > 0 && left == right;
        }

        /// <summary>
        /// Map UI / payload names to canonical MainTopic strings.
        /// Unresolvable names are kept as trimmed input (still exact-matched, never substring).
        /// </summary>
        public static List<string> Resolve(IEnumerable<string>? topics)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in topics ?? Enumerable.Empty<string>())
            {
                var name = (raw ?? "").Trim();
                if (name.Length == 0) continue;
                var canonical = Canonical(name);
                if (!seen.Add(canonical)) continue;
                result.Add(canonical);
            }
            return result;
        }

        public static string Canonical(string name)
        {
            var trimmed = (name ?? "").Trim();
            if (trimmed.Length == 0) return "";
            var exact = Catalog.FirstOrDefault(c => EqualsFold(c, trimmed));
            if (exact != null) return exact;

            var folded = Fold(trimmed);
            if (Aliases.TryGetValue(folded, out var alias) || Aliases.TryGetValue(trimmed, out alias))
                return alias;

            var clauseHits = Catalog.Where(c => EqualsFold(FirstClause(c), trimmed)).ToList();
            if (clauseHits.Count == 1) return clauseHits[0];

            return trimmed;
        }

        public static bool Matches(string? mainTopic, IReadOnlyList<string> wanted)
        {
            if (wanted == null || wanted.Count == 0) return true;
            if (string.IsNullOrWhiteSpace(mainTopic)) return false;
            return wanted.Any(w => EqualsFold(mainTopic, w));
        }

        public static List<QuestionBank> Filter(IEnumerable<QuestionBank> pool, IReadOnlyList<string> wanted)
        {
            var list = pool?.ToList() ?? new List<QuestionBank>();
            if (wanted == null || wanted.Count == 0) return list;
            return list.Where(q => Matches(q.MainTopic, wanted)).ToList();
        }

        public static string FirstClause(string? title)
        {
            var t = (title ?? "").Trim();
            if (t.Length == 0) return "";
            var parts = ClauseSplit.Split(t);
            return parts.Length == 0 ? t : parts[0].Trim();
        }
    }
}
