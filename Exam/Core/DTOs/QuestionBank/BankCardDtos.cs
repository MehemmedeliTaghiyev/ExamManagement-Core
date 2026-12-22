namespace Exam.Core.DTOs.QuestionBank
{
    public class BankTopicDto
    {
        public string Topic { get; set; } = "";
        public int Count { get; set; }
        public int Pending { get; set; }
        public int Approved { get; set; }
    }

    public class BankCardOptionDto
    {
        public int Id { get; set; }
        public string Text { get; set; } = "";
        public bool IsCorrect { get; set; }
    }

    public class BankCardDto
    {
        public int Id { get; set; }
        public string Qnum { get; set; } = "";
        public string Text { get; set; } = "";
        public string InputKind { get; set; } = "Choice";
        public string Type { get; set; } = "SingleChoice";
        public string? CorrectText { get; set; }
        public string? DifficultyLevel { get; set; }
        public string? Grade { get; set; }
        public string? MainTopic { get; set; }
        public string? FigureUrl { get; set; }
        public bool Approved { get; set; }
        public List<BankCardOptionDto> Options { get; set; } = new();
    }

    public class UpdateBankCardDto
    {
        public string? Text { get; set; }
        public string? CorrectText { get; set; }
        public string? FigureUrl { get; set; }
        public bool? ClearFigure { get; set; }
        public List<BankCardOptionDto>? Options { get; set; }
    }

    public class CreateBankCardDto
    {
        public string? MainTopic { get; set; }
        public string? Text { get; set; }
        public string? InputKind { get; set; }
        public string? CorrectText { get; set; }
        public string? DifficultyLevel { get; set; }
        public string? Grade { get; set; }
        public List<BankCardOptionDto>? Options { get; set; }
    }
}
