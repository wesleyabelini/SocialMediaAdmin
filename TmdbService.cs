using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace SocialMediaAdmin
{
    public class TmdbService
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<SocialMediaWorker> _logger;
        private readonly string _apiKey;

        public bool isActive => !string.IsNullOrEmpty(_apiKey);

        public TmdbService(IConfiguration configuration, IHttpClientFactory httpClientFactory, ILogger<SocialMediaWorker> logger)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;

            _apiKey = configuration["SapinhosPrint:TrendingConfig:TmdbApiKey"] ?? "";
        }

        public async Task<List<TrendingItem>> GetTrendingAsync()
        {
            if (!isActive)
            {
                _logger.LogWarning("⚠️ TmdbApiKey não configurada. Pulando busca de trending no TMDb.");
                return new List<TrendingItem>();
            }

            var itens = new List<TrendingItem>();
            itens.AddRange(await BuscarLista("trending/movie/week", "tmdb_movie", "trending"));
            itens.AddRange(await BuscarLista("trending/tv/week", "tmdb_tv", "trending"));
            return itens;
        }

        public async Task<List<TrendingItem>> GetUpcomingAsync()
        {
            if (!isActive)
            {
                _logger.LogWarning("⚠️ TmdbApiKey não configurada. Pulando busca de lançamentos no TMDb.");
                return new List<TrendingItem>();
            }

            var itens = new List<TrendingItem>();
            itens.AddRange(await BuscarLista("movie/upcoming", "tmdb_movie", "upcoming"));
            itens.AddRange(await BuscarLista("tv/on_the_air", "tmdb_tv", "upcoming"));
            return itens;
        }

        private async Task<List<TrendingItem>> BuscarLista(string endpoint, string source, string category)
        {
            try
            {
                var client = _httpClientFactory.CreateClient("TmdbAPI");
                string url = $"{endpoint}?api_key={_apiKey}&language=pt-BR";

                var response = await GetComRetry(client, url);

                if (response == null || !response.IsSuccessStatusCode)
                {
                    var erroBody = response != null ? await response.Content.ReadAsStringAsync() : "sem resposta (falha de conexão)";
                    _logger.LogError("❌ Falha ao consultar TMDb ({endpoint}) após retries: {status} - {msg}", endpoint, response?.StatusCode, erroBody);
                    return new List<TrendingItem>();
                }

                var resultado = await response.Content.ReadFromJsonAsync<TmdbResponse>();

                if (resultado?.Results == null) return new List<TrendingItem>();

                return resultado.Results.Select(r => new TrendingItem
                {
                    Source = source,
                    Category = category,
                    Title = r.Title ?? r.Name ?? "",
                    OriginalTitle = r.OriginalTitle ?? r.OriginalName ?? "",
                    ReleaseDate = r.ReleaseDate ?? r.FirstAirDate ?? "",
                    Popularity = r.Popularity
                }).Where(i => !string.IsNullOrWhiteSpace(i.Title)).ToList();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Erro ao consultar TMDb ({endpoint})", endpoint);
                return new List<TrendingItem>();
            }
        }

        // Conexões com a TMDb ocasionalmente falham no handshake TLS (reset transitório do host remoto)
        // antes mesmo de chegar uma resposta HTTP — vale tentar de novo em vez de perder a coleta do dia.
        private async Task<HttpResponseMessage?> GetComRetry(HttpClient client, string url, int tentativas = 3)
        {
            for (int tentativa = 1; tentativa <= tentativas; tentativa++)
            {
                bool ultimaTentativa = tentativa == tentativas;

                try
                {
                    var response = await client.GetAsync(url);
                    if (response.IsSuccessStatusCode) return response;

                    _logger.LogWarning("⚠️ TMDb retornou {status} (tentativa {tentativa}/{tentativas}){sufixo}", response.StatusCode, tentativa, tentativas, ultimaTentativa ? "" : " — tentando novamente...");
                    if (ultimaTentativa) return response;
                }
                catch (HttpRequestException ex)
                {
                    _logger.LogWarning(ex, "⚠️ Falha de conexão ao consultar TMDb (tentativa {tentativa}/{tentativas}){sufixo}", tentativa, tentativas, ultimaTentativa ? "" : " — tentando novamente...");
                    if (ultimaTentativa) return null;
                }

                await Task.Delay(TimeSpan.FromSeconds(2 * tentativa));
            }

            return null;
        }
    }

    public class TmdbResponse
    {
        [JsonPropertyName("results")]
        public List<TmdbResult> Results { get; set; } = new();
    }

    public class TmdbResult
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("original_title")]
        public string? OriginalTitle { get; set; }

        [JsonPropertyName("original_name")]
        public string? OriginalName { get; set; }

        [JsonPropertyName("release_date")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("first_air_date")]
        public string? FirstAirDate { get; set; }

        [JsonPropertyName("popularity")]
        public double Popularity { get; set; }
    }
}
