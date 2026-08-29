using Microsoft.Extensions.Logging;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace SocialMediaAdmin
{
    public class LocalMediaSearchService
    {
        private static readonly HashSet<string> SupportedMimes = new() { "image/jpeg", "image/jpg", "image/png" };

        private readonly ILogger<SocialMediaWorker> _logger;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly GemmaService _gemmaService;
        private readonly CatalogIndexService _catalogIndexService;
        private readonly QualidadeRegistryService _qualidadeRegistryService;

        public LocalMediaSearchService(ILogger<SocialMediaWorker> logger, IHttpClientFactory httpClientFactory, GemmaService gemmaService, CatalogIndexService catalogIndexService, QualidadeRegistryService qualidadeRegistryService)
        {
            _logger = logger;
            _httpClientFactory = httpClientFactory;
            _gemmaService = gemmaService;
            _catalogIndexService = catalogIndexService;
            _qualidadeRegistryService = qualidadeRegistryService;
        }

        public async Task<List<MediaFileInfo>> BuscarMidiaLocal(string search, int count)
        {
            try
            {
                List<string> termosExpandidos;

                try
                {
                    termosExpandidos = await _gemmaService.ExpandirTermosBusca(search);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "⚠️ Falha ao expandir termos de busca localmente, seguindo com fallback.");
                    termosExpandidos = new List<string>();
                }

                var chavesRelevantes = _catalogIndexService.EncontrarChavesRelevantes(search, termosExpandidos);
                var finalSelectionKeys = chavesRelevantes.Count > 0 ? chavesRelevantes : _catalogIndexService.ChavesSeguras;

                if (finalSelectionKeys.Count == 0)
                {
                    _logger.LogWarning("⚠️ Nenhuma chave segura disponível no índice local para a busca '{s}'", search);
                    return new List<MediaFileInfo>();
                }

                var random = new Random();
                var results = new List<MediaFileInfo>();

                for (int j = 0; j < count; j++)
                {
                    MediaFileInfo? fileFound = null;

                    for (int i = 0; i < 15; i++)
                    {
                        string selectedKey = finalSelectionKeys[random.Next(finalSelectionKeys.Count)];
                        var fileIds = _catalogIndexService.ArquivosDaChave(selectedKey);

                        if (fileIds == null || fileIds.Count == 0) continue;

                        string candidate = fileIds[random.Next(fileIds.Count)];

                        if (_catalogIndexService.IsUnsafe(candidate)) continue;
                        if (!await _qualidadeRegistryService.AprovadoOuChecarAsync(candidate)) continue;

                        var info = await ObterInfoArquivo(candidate);

                        if (info?.MimeType != null && SupportedMimes.Contains(info.MimeType.ToLowerInvariant()))
                        {
                            fileFound = new MediaFileInfo
                            {
                                FileId = candidate,
                                Name = info.NomeArquivo ?? candidate,
                                Tag = selectedKey,
                                MimeType = info.MimeType
                            };
                            break;
                        }
                    }

                    if (fileFound != null) results.Add(fileFound);
                }

                return results;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Erro ao buscar mídia localmente para '{s}'", search);
                return new List<MediaFileInfo>();
            }
        }

        private async Task<ImageInfoResponse?> ObterInfoArquivo(string fileId)
        {
            try
            {
                var client = _httpClientFactory.CreateClient("NodeBackend");
                var response = await client.PostAsJsonAsync("api/GetImageInfo", new { fileId });

                if (!response.IsSuccessStatusCode) return null;

                return await response.Content.ReadFromJsonAsync<ImageInfoResponse>();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "⚠️ Falha ao obter metadata do arquivo {id} no Node", fileId);
                return null;
            }
        }
    }

    public class ImageInfoResponse
    {
        [JsonPropertyName("nomeArquivo")]
        public string? NomeArquivo { get; set; }

        [JsonPropertyName("mimeType")]
        public string? MimeType { get; set; }
    }
}
