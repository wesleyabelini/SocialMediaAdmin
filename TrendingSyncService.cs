using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SocialMediaAdmin
{
    public class TrendingSyncService : BackgroundService
    {
        private const string Separador = "--------------------------------------------------";

        private readonly ILogger<SocialMediaWorker> _logger;
        private readonly IConfiguration _configuration;
        private readonly TmdbService _tmdbService;
        private readonly JikanService _jikanService;
        private readonly GemmaService _gemmaService;
        private readonly CatalogIndexService _catalogIndexService;
        private readonly CatalogEmbeddingService _catalogEmbeddingService;

        private readonly TimeSpan _horarioExecucao;
        private readonly double _similarityThreshold;
        private DateOnly? _ultimaExecucao;

        public TrendingSyncService(IConfiguration configuration, ILogger<SocialMediaWorker> logger, TmdbService tmdbService, JikanService jikanService, GemmaService gemmaService, CatalogIndexService catalogIndexService, CatalogEmbeddingService catalogEmbeddingService)
        {
            _logger = logger;
            _configuration = configuration;
            _tmdbService = tmdbService;
            _jikanService = jikanService;
            _gemmaService = gemmaService;
            _catalogIndexService = catalogIndexService;
            _catalogEmbeddingService = catalogEmbeddingService;

            string runTime = configuration["SapinhosPrint:TrendingConfig:RunTime"] ?? "03:00";
            _horarioExecucao = TimeSpan.TryParse(runTime, out var parsed) ? parsed : new TimeSpan(3, 0, 0);

            string threshold = configuration["SapinhosPrint:TrendingConfig:SimilarityThreshold"] ?? "0.75";
            _similarityThreshold = double.TryParse(threshold, System.Globalization.CultureInfo.InvariantCulture, out var parsedThreshold) ? parsedThreshold : 0.75;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("--- TrendingSync: Serviço Iniciado (execução diária às {h}) ---", _horarioExecucao);

            bool estavaDormindo = false;

            while (!stoppingToken.IsCancellationRequested)
            {
                // Mesmo interruptor do SocialMediaWorker, lido ao vivo (sem restart).
                bool dormindo = _configuration.GetValue<bool>("SapinhosPrint:Dormindo");

                if (dormindo != estavaDormindo)
                {
                    _logger.LogInformation(dormindo ? "😴 TrendingSync: modo dormindo ativado." : "⏰ TrendingSync: modo dormindo desativado.");
                    estavaDormindo = dormindo;
                }

                var agora = DateTime.Now;
                var hoje = DateOnly.FromDateTime(agora);

                // _ultimaExecucao == null: roda uma vez já no start (ou ao acordar, se dormiu desde o start),
                // independente do horário configurado — ajuda a testar e garante dados atualizados após um deploy.
                if (!dormindo && (_ultimaExecucao == null || (agora.TimeOfDay >= _horarioExecucao && _ultimaExecucao != hoje)))
                {
                    await ExecutarSincronizacao();
                    _ultimaExecucao = hoje;
                }

                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            }
        }

        private async Task ExecutarSincronizacao()
        {
            try
            {
                _logger.LogInformation("🔥 TrendingSync: iniciando coleta diária de trending/upcoming...");

                var candidatos = new List<TrendingItem>();
                candidatos.AddRange(await _tmdbService.GetTrendingAsync());
                candidatos.AddRange(await _tmdbService.GetUpcomingAsync());
                candidatos.AddRange(await _jikanService.GetTrendingAsync());
                candidatos.AddRange(await _jikanService.GetUpcomingAsync());

                _logger.LogInformation("📥 TrendingSync: {qtd} candidatos coletados. Carregando índice de embeddings do catálogo...", candidatos.Count);

                var indiceEmbeddings = _catalogEmbeddingService.CarregarEmbeddings();

                if (indiceEmbeddings.VetoresNormalizados.Count == 0)
                {
                    _logger.LogWarning("⚠️ TrendingSync: índice de embeddings vazio, nenhum candidato será cruzado com o catálogo nesta execução.");
                }

                var relevantes = new List<TrendingItem>();

                foreach (var candidato in candidatos)
                {
                    string tituloBusca = candidato.Title;

                    // Diferente do Scheduler (termos curados manualmente), um título de trending é ruído não
                    // revisado. Por isso: extrai o nome específico via Gemma, gera o embedding desse nome, e
                    // busca por similaridade de cosseno real no catálogo — sem nenhum fallback de substring,
                    // que já se mostrou capaz de gerar falsos-positivos grotescos (ex: "an" casando com "umbanda").
                    var termos = await _gemmaService.ExpandirTermosBusca(tituloBusca);

                    var melhoresPorTitulo = new Dictionary<string, double>();

                    foreach (var termo in termos)
                    {
                        var vetor = await _gemmaService.GerarEmbedding(termo);
                        if (vetor == null) continue;

                        var similares = _catalogEmbeddingService.EncontrarSimilares(indiceEmbeddings, vetor, _similarityThreshold);

                        foreach (var (titulo, score) in similares)
                        {
                            if (!_catalogIndexService.TituloLimpoSeguro(titulo)) continue;

                            if (!melhoresPorTitulo.TryGetValue(titulo, out var scoreAtual) || score > scoreAtual)
                            {
                                melhoresPorTitulo[titulo] = score;
                            }
                        }
                    }

                    if (melhoresPorTitulo.Count > 0)
                    {
                        candidato.MatchedCatalogTitles = melhoresPorTitulo
                            .OrderByDescending(kv => kv.Value)
                            .Select(kv => new CatalogMatch { Title = kv.Key, Score = kv.Value })
                            .ToList();
                        relevantes.Add(candidato);
                    }
                }

                _logger.LogInformation("✅ TrendingSync: {qtd} itens relevantes para o catálogo (de {total} candidatos).", relevantes.Count, candidatos.Count);

                LogarDetalhesDosRelevantes(relevantes);

                await SalvarResultado(relevantes);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Erro na sincronização diária de trending");
            }
        }

        private void LogarDetalhesDosRelevantes(List<TrendingItem> relevantes)
        {
            if (relevantes.Count == 0) return;

            _logger.LogInformation("");
            _logger.LogInformation(Separador);
            _logger.LogInformation("📋 TrendingSync: detalhe dos itens que entraram em trending_atual.json");

            foreach (var item in relevantes)
            {
                string titulosFormatados = string.Join(", ", item.MatchedCatalogTitles.Select(m => $"{m.Title} ({m.Score:F2})"));
                _logger.LogInformation("📌 [{source}/{category}] \"{title}\" → {titulos}", item.Source, item.Category, item.Title, titulosFormatados);
            }

            _logger.LogInformation(Separador);
            _logger.LogInformation("");
        }

        private async Task SalvarResultado(List<TrendingItem> itens)
        {
            string pastaTrending = Path.Combine(AppContext.BaseDirectory, "Data", "Trending");
            Directory.CreateDirectory(pastaTrending);

            string caminhoArquivo = Path.Combine(pastaTrending, "trending_atual.json");

            var resultado = new TrendingResult
            {
                GeneratedAt = DateTime.Now,
                Items = itens
            };

            string json = JsonSerializer.Serialize(resultado, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            await File.WriteAllTextAsync(caminhoArquivo, json);

            _logger.LogInformation("💾 TrendingSync: resultado salvo em {caminho}", caminhoArquivo);
        }
    }

    public class TrendingResult
    {
        [JsonPropertyName("generatedAt")]
        public DateTime GeneratedAt { get; set; }

        [JsonPropertyName("items")]
        public List<TrendingItem> Items { get; set; } = new();
    }

    public class TrendingItem
    {
        [JsonPropertyName("source")]
        public string Source { get; set; } = "";

        [JsonPropertyName("category")]
        public string Category { get; set; } = "";

        [JsonPropertyName("title")]
        public string Title { get; set; } = "";

        [JsonPropertyName("originalTitle")]
        public string OriginalTitle { get; set; } = "";

        [JsonPropertyName("releaseDate")]
        public string ReleaseDate { get; set; } = "";

        [JsonPropertyName("popularity")]
        public double Popularity { get; set; }

        [JsonPropertyName("matchedCatalogTitles")]
        public List<CatalogMatch> MatchedCatalogTitles { get; set; } = new();
    }

    public class CatalogMatch
    {
        [JsonPropertyName("title")]
        public string Title { get; set; } = "";

        [JsonPropertyName("score")]
        public double Score { get; set; }
    }
}
