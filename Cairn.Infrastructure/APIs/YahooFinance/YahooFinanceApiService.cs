using Cairn.Infrastructure.APIs.YahooFinance.Responses;
using Cairn.Application.DTO.YahooFinance;
using Cairn.Application.Interfaces.APIs;
using Microsoft.Extensions.Options;
using System.Net.Http.Json;
using System.Text.Json;
using YahooFinanceApi;

namespace Cairn.Infrastructure.APIs.YahooFinance
{
    public class YahooFinanceApiService : IYahooFinanceApiService   
    {
        private readonly YahooFinanceApiOptions _options;
        private readonly HttpClient _httpClient;

        public YahooFinanceApiService(IOptions<YahooFinanceApiOptions> options, HttpClient httpClient)
        {
            _options = options.Value;
            _httpClient = httpClient;

            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0");
        }

        private static readonly HashSet<string> TypesAcceptes = new(StringComparer.OrdinalIgnoreCase)
        {
            "EQUITY", "ETF", "MUTUALFUND", "CRYPTOCURRENCY"
        };

        private static readonly string[] SuffixesEuro =
        {
            "-EUR", ".PA", ".DE", ".F", ".AS", ".MI", ".MC", ".BR", ".LS", ".VI", ".HE", ".IR"
        };

        public async Task<Dictionary<string, decimal>> GetPrixActuelAsync(IEnumerable<string> tickers)
        {
            var dictionnairePrix = new Dictionary<string, decimal>();
            
            if (!tickers.Any())
                return dictionnairePrix;

            try
            {
                // On ajoute le taux EUR/USD aux tickers à interroger
                var listeTickers = tickers.ToList();
                if (!listeTickers.Contains("EURUSD=X"))
                    listeTickers.Add("EURUSD=X");


                IReadOnlyDictionary<string, Security> resultats = await Yahoo.Symbols(listeTickers.ToArray()).QueryAsync();

                // Récupération du taux de change EUR -> USD (ex: 1.08)
                decimal tauxEurUsd = 1.0m;
                if (resultats.TryGetValue("EURUSD=X", out var dataFx))
                {
                    tauxEurUsd = (decimal)dataFx.RegularMarketPrice;
                }

                foreach (var ticker in tickers)
                {
                    if (resultats.TryGetValue(ticker, out var data))
                    {
                        decimal prixOriginal = (decimal)data.RegularMarketPrice;
                        string devise = data.Currency; 

                        // Si c'est en USD, on convertit en EUR
                        if (string.Equals(devise, "USD", StringComparison.OrdinalIgnoreCase))
                            prixOriginal = prixOriginal / tauxEurUsd;

                        dictionnairePrix[ticker] = Math.Round(prixOriginal, 2);
                    }
                    else
                    {
                        Console.WriteLine($"AVERTISSEMENT (YahooApi): ticker non trouvé {ticker}");
                        throw new Exception("ERREUR de ticker");
                    }
                }
            }
            catch (Exception)
            {
                Console.WriteLine($"ERREUR inconnue avec l'API Yahoo Finance, impossible de recuperer le prix des actifs.");
                throw new Exception($"Echec du chargement du patrimoine, connectez-vous à internet pour visualiser votre patrimoine");
            }

            return dictionnairePrix;
        }

        public async Task<IReadOnlyList<PointCoursDto>> GetHistoriqueQuotidienEnEurosAsync(string ticker, DateTime dateDebut)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(ticker);

            var (devise, cours) = await LireSerieQuotidienneYahooAsync(ticker, dateDebut);

            if (cours.Count == 0)
                return [];

            if (devise == "EUR")
                return cours.Select(p => new PointCoursDto { Date = p.DateUtc, Prix = p.Cloture }).ToArray();

            if (devise != "USD")
                throw new NotSupportedException($"Conversion en euros non prise en charge pour {ticker} : {devise ?? "devise inconnue"}.");

            // EURUSD=X donne des dollars pour 1 euro : on divise donc le prix USD.
            var (_, tauxBruts) = await LireSerieQuotidienneYahooAsync("EURUSD=X", dateDebut);

            var taux = tauxBruts
                .Where(p => p.Cloture > 0)
                .Select(p => (Jour: DateOnly.FromDateTime(p.DateUtc), Valeur: p.Cloture))
                .ToArray();

            const int decalageMaxJours = 4; // Règle Cairn pour les trous courts du calendrier.
            var points = new List<PointCoursDto>(cours.Count);
            var indexTaux = -1;

            foreach (var point in cours)
            {
                var jour = DateOnly.FromDateTime(point.DateUtc);

                // Dernier taux du même jour UTC ou d'un jour antérieur.
                while (indexTaux + 1 < taux.Length && taux[indexTaux + 1].Jour <= jour)
                    indexTaux++;

                if (indexTaux < 0 || jour.DayNumber - taux[indexTaux].Jour.DayNumber > decalageMaxJours)
                    continue; // Aucun taux exploitable : on n'invente pas de cours en euros.

                points.Add(
                    new PointCoursDto 
                    { 
                        Date = point.DateUtc, 
                        Prix = point.Cloture / taux[indexTaux].Valeur 
                    }
                );
            }

            if (points.Count == 0)
                throw new InvalidOperationException($"Aucun taux historique exploitable pour convertir {ticker} en euros.");

            return points;
        }

        public async Task<YahooFinanceResultDto?> GetInfoActifYahoo(string? code, string libelle)
        {
            // on essaie d'abord avec l'ISIN, puis libellé + "EUR" (cryptos), puis libellé seul
            var requetes = new List<string>();
            if (!string.IsNullOrWhiteSpace(code))
                requetes.Add(code);
            if (!string.IsNullOrWhiteSpace(libelle))
            {
                requetes.Add($"{libelle} EUR");
                requetes.Add(libelle);
            }

            foreach (var requete in requetes)
            {
                var result = await SearchOnYahoo(requete);
                if (result != null)
                    return result;
            }

            return null;
        }

        private async Task<YahooFinanceResultDto?> SearchOnYahoo(string requete)
        {
            var url = _options.BaseUri + string.Format(_options.SearchEndPoint, Uri.EscapeDataString(requete));
            var reponse = await _httpClient.GetFromJsonAsync<YahooSearchApiResponse>(url);

            return reponse?.Quotes
                .Where(q => q.IsYahooFinance && TypesAcceptes.Contains(q.QuoteType ?? ""))
                .OrderByDescending(q => EstEnEuros(q.Ticker))
                .ThenByDescending(q => q.Score)
                .Select(q => new YahooFinanceResultDto
                {
                   Ticker = q.Ticker,
                   TypeActif = q.QuoteType ?? string.Empty
                })
                .FirstOrDefault();
        }

        private static bool EstEnEuros(string ticker)
        {
            return SuffixesEuro.Any(s => ticker.EndsWith(s, StringComparison.OrdinalIgnoreCase));
        }

        private async Task<(string? Devise, List<(DateTime DateUtc, decimal Cloture)> Points)> LireSerieQuotidienneYahooAsync(string ticker, DateTime dateDebut)
        {
            var period1 = new DateTimeOffset(dateDebut.Date, TimeSpan.Zero).ToUnixTimeSeconds();
            var period2 = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var interval = "1d"; // Quotidien

            var url = _options.BaseUri + string.Format(_options.ChartEndPoint, Uri.EscapeDataString(ticker), period1, period2, interval);

            using var response = await _httpClient.GetAsync(url);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync();
            using var document = await JsonDocument.ParseAsync(stream);
            var chart = document.RootElement.GetProperty("chart");

            if (chart.TryGetProperty("error", out var erreur) && erreur.ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException($"Erreur Yahoo Chart pour {ticker} : {erreur}");

            var resultats = chart.GetProperty("result");
            if (resultats.ValueKind == JsonValueKind.Null || resultats.GetArrayLength() == 0)
                return (null, []);

            var serie = resultats[0];
            var meta = serie.GetProperty("meta");
            var devise = meta.TryGetProperty("currency", out var currency)
                ? currency.GetString()?.Trim().ToUpperInvariant()
                : null;

            if (!serie.TryGetProperty("timestamp", out var dates) || dates.ValueKind == JsonValueKind.Null)
                return (devise, []);

            var clotures = serie.GetProperty("indicators").GetProperty("quote")[0].GetProperty("close");
            if (dates.GetArrayLength() != clotures.GetArrayLength())
                throw new JsonException($"Dates et clôtures incohérentes pour {ticker}.");

            var points = new List<(DateTime DateUtc, decimal Cloture)>(dates.GetArrayLength());

            for (var i = 0; i < dates.GetArrayLength(); i++)
            {
                if (clotures[i].ValueKind == JsonValueKind.Null)
                    continue;

                var dateUtc = DateTimeOffset.FromUnixTimeSeconds(dates[i].GetInt64()).UtcDateTime;
                points.Add((dateUtc, clotures[i].GetDecimal()));
            }

            points.Sort((a, b) => a.DateUtc.CompareTo(b.DateUtc));
            return (devise, points);
        }
    }
}
