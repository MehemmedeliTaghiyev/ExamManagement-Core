using Exam.Core.DTOs.QuestionBank;

namespace Exam.Core.Interfaces
{
    public interface IQuestionBankService
    {
        Task<QuestionBankImportResultDto> ImportCsvAsync(Stream csvStream, CancellationToken cancellationToken = default);
        Task<FromBankResultDto> CopyFromBankAsync(int examId, FromBankRequestDto quota, CancellationToken cancellationToken = default);
        Task<IReadOnlyList<BankTopicDto>> ListTopicsAsync(CancellationToken cancellationToken = default);
        Task<IReadOnlyList<BankCardDto>> ListCardsAsync(string? topic, bool skipApproved, CancellationToken cancellationToken = default);
        Task<BankCardDto> CreateCardAsync(CreateBankCardDto dto, CancellationToken cancellationToken = default);
        Task<BankCardDto?> UpdateCardAsync(int id, UpdateBankCardDto dto, CancellationToken cancellationToken = default);
        Task<BankCardDto?> SetFigureAsync(int id, string figureUrl, CancellationToken cancellationToken = default);
        Task<BankCardDto?> ApproveCardAsync(int id, CancellationToken cancellationToken = default);
    }
}
