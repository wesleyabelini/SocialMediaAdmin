using Microsoft.Extensions.Logging;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace SocialMediaAdmin
{
    public class JikanService
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<SocialMediaWorker> _logger;

        public JikanService(IHttpClientFactory httpClientFactory, ILogger<SocialMediaWorker> logger)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        public async Task<List<TrendingItem>> GetTrendingAsync()
        {
            return await BuscarLista("top/anime?filter=airing&limit=25", "jikan_anime", "trending");
        }

        public async Task<List<TrendingItem>> GetUpcomingAsync()
        {
            // Respeita o rate limit da Jikan (~3 req/s) entre as duas chamadas do job diário.
            await Task.Delay(400);
            return await BuscarLista("seasons/upcoming?limit=25", "jikan_anime", "upcoming");
        }

        private async Task<List<TrendingItem>> BuscarLista(string endpoint, string source, string category)
        {
            try
            {
                var client = _httpClientFactory.CreateClient("JikanAPI");
                var response = await GetComRetry(client, endpoint);

                if (response == null || !response.IsSuccessStatusCode)
                {
                    var erroBody = response != null ? await response.Content.ReadAsStringAsync() : "sem resposta";
                    _logger.LogError("❌ Falha ao consultar Jikan ({endpoint}) após retries: {status} - {msg}", endpoint, response?.StatusCode, erroBody);
                    return new List<TrendingItem>();
                }

                var resultado = await response.Content.ReadFromJsonAsync<JikanResponse>();

                if (resultado?.Data == null) return new List<TrendingItem>();

                return resultado.Data.Select(r => new TrendingItem
                {
                    Source = source,
                    Category = category,
                    Title = r.TitleEnglish ?? r.Title ?? "",
                    OriginalTitle = r.Title ?? "",
                    ReleaseDate = r.Aired?.From ?? "",
                    Popularity = r.Members
                }).Where(i => !string.IsNullOrWhiteSpace(i.Title)).ToList();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Erro ao consultar Jikan ({endpoint})", endpoint);
                return new List<TrendingItem>();
            }
        }

        // A Jikan é conhecida por instabilidades intermitentes (504/502 quando o próprio MyAnimeList
        // está fora do ar) — como esse job roda só 1x/dia, vale a pena algumas tentativas com backoff
        // antes de desistir e perder a coleta do dia inteiro pra essa fonte.
        private async Task<HttpResponseMessage?> GetComRetry(HttpClient client, string endpoint, int tentativas = 3)
        {
            HttpResponseMessage? response = null;

            for (int tentativa = 1; tentativa <= tentativas; tentativa++)
            {
                response = await client.GetAsync(endpoint);

                if (response.IsSuccessStatusCode) return response;

                bool ultimaTentativa = tentativa == tentativas;
                _logger.LogWarning("⚠️ Jikan retornou {status} para {endpoint} (tentativa {tentativa}/{tentativas}){sufixo}", response.StatusCode, endpoint, tentativa, tentativas, ultimaTentativa ? "" : " — tentando novamente...");

                if (ultimaTentativa) return response;

                await Task.Delay(TimeSpan.FromSeconds(3 * tentativa));
            }

            return response;
        }
    }

    public class JikanResponse
    {
        [JsonPropertyName("data")]
        public List<JikanResult> Data { get; set; } = new();
    }

    public class JikanResult
    {
        [JsonPropertyName("mal_id")]
        public int MalId { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("title_english")]
        public string? TitleEnglish { get; set; }

        [JsonPropertyName("members")]
        public double Members { get; set; }

        [JsonPropertyName("aired")]
        public JikanAired? Aired { get; set; }
    }

    public class JikanAired
    {
        [JsonPropertyName("from")]
        public string? From { get; set; }
    }
}
