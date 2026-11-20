using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace SocialMediaAdmin
{
    public class TrendingLookupService
    {
        private const string Separador = "--------------------------------------------------";

        private readonly ILogger<SocialMediaWorker> _logger;

        public TrendingLookupService(ILogger<SocialMediaWorker> logger)
        {
            _logger = logger;
        }

        public async Task<string?> EscolherTituloAleatorioAsync(string categoria)
        {
            var itens = await LerTrendingAtualAsync();

            if (itens == null)
            {
                LogarAviso($"⚠️ Search '{categoria}' pedido, mas trending_atual.json não existe ainda (o TrendingSync roda 1x/dia). Pulando.");
                return null;
            }

            var candidatos = itens
                .Where(i => string.Equals(i.Category, categoria, StringComparison.OrdinalIgnoreCase))
                .SelectMany(i => i.MatchedCatalogTitles)
                .ToList();

            if (candidatos.Count == 0)
            {
                LogarAviso($"⚠️ Search '{categoria}' pedido, mas nenhum item da categoria '{categoria}' está disponível em trending_atual.json hoje. Pulando.");
                return null;
            }

            var escolhido = candidatos[Random.Shared.Next(candidatos.Count)];

            _logger.LogInformation("");
            _logger.LogInformation(Separador);
            _logger.LogInformation("🔀 Scheduler: Search '{categoria}' resolvido para '{titulo}' (score {score:F2}) — {qtd} candidato(s) disponível(is) na categoria '{categoria}'.", categoria, escolhido.Title, escolhido.Score, candidatos.Count, categoria);
            _logger.LogInformation(Separador);
            _logger.LogInformation("");

            return escolhido.Title;
        }

        /// <summary>
        /// Sorteia até <paramref name="quantidade"/> títulos distintos (qualquer categoria) pra usar
        /// como exemplos de engajamento na legenda (ex: "comente outros temas que quer ver: X, Y, Z").
        /// Lista vazia se não houver dados — o chamador deve ter um fallback fixo, nunca depender disso.
        /// </summary>
        public async Task<List<string>> ObterExemplosAleatoriosAsync(int quantidade = 3)
        {
            var itens = await LerTrendingAtualAsync();
            if (itens == null) return new List<string>();

            var titulos = itens
                .SelectMany(i => i.MatchedCatalogTitles)
                .Select(m => m.Title)
                .Distinct()
                .ToList();

            if (titulos.Count == 0) return new List<string>();

            var sorteados = titulos.OrderBy(_ => Random.Shared.Next()).Take(quantidade).ToList();

            _logger.LogDebug("💡 Exemplos de engajamento sorteados do trending: {titulos}", string.Join(", ", sorteados));

            return sorteados;
        }

        private async Task<List<TrendingItem>?> LerTrendingAtualAsync()
        {
            string caminho = Path.Combine(AppContext.BaseDirectory, "Data", "Trending", "trending_atual.json");

            try
            {
                if (!File.Exists(caminho)) return null;

                string json = await File.ReadAllTextAsync(caminho);
                var resultado = JsonSerializer.Deserialize<TrendingResult>(json);

                return resultado?.Items ?? new List<TrendingItem>();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Falha ao ler/interpretar trending_atual.json");
                return null;
            }
        }

        private void LogarAviso(string mensagem)
        {
            _logger.LogInformation("");
            _logger.LogInformation(Separador);
            _logger.LogWarning(mensagem);
            _logger.LogInformation(Separador);
            _logger.LogInformation("");
        }
    }
}
