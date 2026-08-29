using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SocialMediaAdmin
{
    public class CatalogIndexService
    {
        private readonly ILogger<SocialMediaWorker> _logger;

        private readonly Dictionary<string, List<string>> _indexedData;
        private readonly Dictionary<string, Dictionary<string, CategorizedEntry>> _categorizedData;
        private readonly Dictionary<string, List<string>> _sinonimosMapeados;
        private readonly HashSet<string> _unsafeSet;
        private readonly Dictionary<string, double> _weights;
        private readonly HashSet<string> _safeKeys;
        private readonly HashSet<string> _safeTitulosLimpos;

        public CatalogIndexService(ILogger<SocialMediaWorker> logger)
        {
            _logger = logger;

            string dataFolder = Path.Combine(AppContext.BaseDirectory, "Data", "Catalog");

            _indexedData = LoadJson<Dictionary<string, List<string>>>(Path.Combine(dataFolder, "meu_indice.json")) ?? new();
            _categorizedData = LoadJson<Dictionary<string, Dictionary<string, CategorizedEntry>>>(Path.Combine(dataFolder, "sapinhos_categorizado.json")) ?? new();
            _sinonimosMapeados = LoadJson<Dictionary<string, List<string>>>(Path.Combine(dataFolder, "sinonimos_mapeados.json")) ?? new();

            var safetyData = LoadJson<SafetyRegistry>(Path.Combine(dataFolder, "safety_registry.json"));
            _unsafeSet = new HashSet<string>(safetyData?.Unsafe ?? new());

            var allPaths = new HashSet<string>();
            foreach (var ids in _indexedData.Values)
            {
                foreach (var id in ids) allPaths.Add(id);
            }
            int totalDocuments = allPaths.Count;

            _weights = new Dictionary<string, double>();
            foreach (var (key, ids) in _indexedData)
            {
                double idf = Math.Log10((totalDocuments + 1.0) / (ids.Count + 1.0));
                _weights[key] = idf;
            }

            _safeKeys = new HashSet<string>(_indexedData
                .Where(kv => kv.Value.Any(id => !_unsafeSet.Contains(id)))
                .Select(kv => kv.Key));

            _safeTitulosLimpos = new HashSet<string>(_categorizedData.Values
                .SelectMany(porCategoria => porCategoria)
                .Where(kv => kv.Value.Ids.Any(id => !_unsafeSet.Contains(id)))
                .Select(kv => kv.Key));

            _logger.LogInformation("📚 CatalogIndexService carregado: {keys} chaves, {docs} arquivos, {safe} chaves seguras, {safeTitulos} títulos limpos seguros.", _indexedData.Count, totalDocuments, _safeKeys.Count, _safeTitulosLimpos.Count);
        }

        private T? LoadJson<T>(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    _logger.LogError("❌ Arquivo de catálogo não encontrado: {path}", path);
                    return default;
                }

                string json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<T>(json);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Falha ao carregar arquivo de catálogo: {path}", path);
                return default;
            }
        }

        public bool IsUnsafe(string fileId) => _unsafeSet.Contains(fileId);

        public bool TituloLimpoSeguro(string tituloLimpo) => _safeTitulosLimpos.Contains(tituloLimpo);

        public List<string> EncontrarChavesRelevantes(string searchTerm, List<string> termosExpandidos, bool permitirFallbackBruto = true)
        {
            var chavesEncontradas = new List<string>();

            if (termosExpandidos.Count > 0)
            {
                var termosNormalizadosIA = termosExpandidos.Select(NormalizarTexto).ToList();

                foreach (var termoIA in termosNormalizadosIA)
                {
                    if (_sinonimosMapeados.TryGetValue(termoIA, out var listaSinonimos))
                    {
                        chavesEncontradas.Add(termoIA);
                        chavesEncontradas.AddRange(listaSinonimos);
                    }

                    foreach (var (tokenPrincipal, listaValores) in _sinonimosMapeados)
                    {
                        if (listaValores.Any(v => NormalizarTexto(v) == termoIA))
                        {
                            chavesEncontradas.Add(tokenPrincipal);
                            chavesEncontradas.AddRange(listaValores);
                        }
                    }
                }

                foreach (var tokenDoIndice in _indexedData.Keys)
                {
                    string tokenNormalizado = NormalizarTexto(tokenDoIndice);
                    bool matchSemantico = termosNormalizadosIA.Any(termoIA =>
                        tokenNormalizado.Contains(termoIA) || termoIA.Contains(tokenNormalizado));

                    if (matchSemantico) chavesEncontradas.Add(tokenDoIndice);
                }
            }

            var keysToSearch = chavesEncontradas.Distinct().Where(k => _indexedData.ContainsKey(k)).ToList();

            if (keysToSearch.Count == 0 && permitirFallbackBruto)
            {
                var palavrasChave = searchTerm.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Select(NormalizarTexto)
                    .Where(p => p.Length > 1 && p != "e" && p != "ou" && p != "com")
                    .ToList();

                string termNormalizado = NormalizarTexto(searchTerm);

                keysToSearch = _indexedData.Keys.Where(key =>
                {
                    string keyNorm = NormalizarTexto(key);
                    return palavrasChave.Any(p => keyNorm.Contains(p)) || keyNorm.Contains(termNormalizado);
                }).ToList();
            }

            var chavesSeguras = keysToSearch.Where(k => _safeKeys.Contains(k)).ToList();

            return chavesSeguras.Count > 0 ? chavesSeguras : new List<string>();
        }

        public List<string> ChavesSeguras => _safeKeys.ToList();

        public List<string>? ArquivosDaChave(string key) => _indexedData.TryGetValue(key, out var ids) ? ids : null;

        public static string NormalizarTexto(string texto)
        {
            if (string.IsNullOrEmpty(texto)) return "";

            string normalized = texto.ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var filtered = normalized.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark);

            return new string(filtered.ToArray()).Trim();
        }
    }

    public class CategorizedEntry
    {
        [JsonPropertyName("ids")]
        public List<string> Ids { get; set; } = new();

        [JsonPropertyName("termos_originais")]
        public List<string> TermosOriginais { get; set; } = new();
    }

    public class SafetyRegistry
    {
        [JsonPropertyName("safe")]
        public List<string> Safe { get; set; } = new();

        [JsonPropertyName("unsafe")]
        public List<string> Unsafe { get; set; } = new();
    }
}
