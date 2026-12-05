using Cairn.Application.DTO.YahooFinance;

namespace Cairn.Application.Interfaces.APIs
{
    public interface IYahooFinanceApiService
    {
        Task<Dictionary<string, decimal>> GetPrixActuelAsync(IEnumerable<string> symboles);

        Task<IReadOnlyList<PointCoursDto>> GetHistoriqueQuotidienEnEurosAsync(string ticker, DateTime dateDebut);

        Task<YahooFinanceResultDto?> GetInfoActifYahoo(string? code, string libelle);
    }
}

