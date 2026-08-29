using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace SocialMediaAdmin
{
    public class CatalogEmbeddingService
    {
        private readonly ILogger<SocialMediaWorker> _logger;

        public CatalogEmbeddingService(ILogger<SocialMediaWorker> logger)
        {
            _logger = logger;
        }

        public EmbeddingIndex CarregarEmbeddings()
        {
            string caminho = Path.Combine(AppContext.BaseDirectory, "Data", "Catalog", "sapinhos_embeddings.json");

            try
            {
                if (!File.Exists(caminho))
                {
                    _logger.LogWarning("⚠️ sapinhos_embeddings.json não encontrado em {caminho}. Rode a sincronização do catálogo (pipeline sapinhos_print_catalog) antes de esperar matches no Trending Sync.", caminho);
                    return new EmbeddingIndex();
                }

                string json = File.ReadAllText(caminho);
                var bruto = JsonSerializer.Deserialize<Dictionary<string, float[]>>(json) ?? new();

                var vetoresNormalizados = new Dictionary<string, float[]>(bruto.Count);
                foreach (var (titulo, vetor) in bruto)
                {
                    vetoresNormalizados[titulo] = Normalizar(vetor);
                }

                _logger.LogInformation("🧮 CatalogEmbeddingService: {qtd} vetores de embedding carregados.", vetoresNormalizados.Count);

                return new EmbeddingIndex { VetoresNormalizados = vetoresNormalizados };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Falha ao carregar sapinhos_embeddings.json");
                return new EmbeddingIndex();
            }
        }

        public List<(string Titulo, double Score)> EncontrarSimilares(EmbeddingIndex indice, float[] vetorAlvo, double threshold)
        {
            var resultado = new List<(string Titulo, double Score)>();

            if (indice.VetoresNormalizados.Count == 0) return resultado;

            var alvoNormalizado = Normalizar(vetorAlvo);

            foreach (var (titulo, vetor) in indice.VetoresNormalizados)
            {
                double score = ProdutoEscalar(alvoNormalizado, vetor);
                if (score >= threshold)
                {
                    resultado.Add((titulo, score));
                }
            }

            return resultado.OrderByDescending(r => r.Score).ToList();
        }

        private static float[] Normalizar(float[] vetor)
        {
            double normaSq = 0;
            foreach (var v in vetor) normaSq += (double)v * v;

            double norma = Math.Sqrt(normaSq);
            if (norma == 0) return vetor;

            var normalizado = new float[vetor.Length];
            for (int i = 0; i < vetor.Length; i++)
            {
                normalizado[i] = (float)(vetor[i] / norma);
            }

            return normalizado;
        }

        private static double ProdutoEscalar(float[] a, float[] b)
        {
            int tamanho = Math.Min(a.Length, b.Length);
            double soma = 0;
            for (int i = 0; i < tamanho; i++)
            {
                soma += (double)a[i] * b[i];
            }

            return soma;
        }
    }

    public class EmbeddingIndex
    {
        public Dictionary<string, float[]> VetoresNormalizados { get; set; } = new();
    }
}
