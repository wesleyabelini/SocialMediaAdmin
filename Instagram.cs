using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net.Http.Json;
using System.Text.Json;

namespace SocialMediaAdmin
{
    public class Instagram
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<SocialMediaWorker> _logger;

        private readonly IHttpClientFactory _httpClientFactory;

        private readonly IConfigurationSection _sapinhoSection;
        private readonly IConfigurationSection _instagramSection;

        private VideoProductionService _videoProductionService;

        public InstagramConfig _instagramConfig;
        public bool isActive;

        public Instagram(IConfiguration configuration, ILogger<SocialMediaWorker> logger, IHttpClientFactory httpClientFactory, VideoProductionService videoProductionService)
        {
            _configuration = configuration;
            _logger = logger;
            _httpClientFactory = httpClientFactory;

            _sapinhoSection = _configuration.GetSection("SapinhosPrint");
            _instagramSection = _configuration.GetSection("SapinhosPrint:InstagramConfig");

            _videoProductionService = videoProductionService;
            _instagramConfig = _instagramSection.Get<InstagramConfig>() ?? new InstagramConfig();
            isActive = _instagramConfig != null && !string.IsNullOrEmpty(_instagramConfig.InstagramId) && !string.IsNullOrEmpty(_instagramConfig.InstagramToken);
        }

        public async Task PublishFeedImages(List<MediaFileInfo> items)
        {
            try
            {
                string nodeUrl = _sapinhoSection["NodeUrl"];
                List<string> childIds = new List<string>();

                foreach (var item in items)
                {
                    string url = $"{nodeUrl}media/{item.FileId}/{item.Name}";
                    string childId = await CreateCarouselFeedItem(url, _httpClientFactory);

                    if (!string.IsNullOrEmpty(childId))
                    {
                        childIds.Add(childId);
                    }
                }

                string masterId = await CreateCarouselContainer(childIds, items[0].Caption, _httpClientFactory);

                if (!string.IsNullOrEmpty(masterId))
                {
                    await PublishMediaContainer(masterId, _httpClientFactory);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError("💥 Erro no fluxo de postagem: {msg}", ex.Message);
            }
        }

        public async Task PublishReels(string videoPath, List<MediaFileInfo> items)
        {
            try
            {
                if (string.IsNullOrEmpty(videoPath))
                {
                    _logger.LogWarning("⚠️ Caminho do vídeo para Reels está vazio. Verifique a produção do vídeo.");
                    return;
                }

                string videoId = await CreateVideoFeedItem(videoPath, items[0].Caption, _httpClientFactory);

                bool pronto = await WaitVideoProcessing(videoId, _httpClientFactory);
                if (pronto)
                {
                    await PublishMediaContainer(videoId, _httpClientFactory);
                }
            }
            catch(Exception ex)
            {
                _logger.LogError("💥 Erro ao publicar reels: {msg}", ex.Message);
            }
        }

        public async Task PublishStory(List<MediaFileInfo> items)
        {
            try
            {
                string nodeUrl = _sapinhoSection["NodeUrl"];

                string url = $"{nodeUrl}media/{items[0].FileId}/{items[0].Name}";
                string cId = await CrateStoreItem(url, _httpClientFactory);

                if (!string.IsNullOrEmpty(cId))
                {
                    await PublishMediaContainer(cId, _httpClientFactory);
                }
            }
            catch(Exception ex)
            {
                _logger.LogError("💥 Erro ao publicar story: {msg}", ex.Message);
            }
        }

        public async Task PublishFeedImage(MediaFileInfo item)
        {
            try
            {
                string nodeUrl = _sapinhoSection["NodeUrl"];

                string url = $"{nodeUrl}media/{item.FileId}/{item.Name}";
                string cId = await CreateFeedItem(url, item.Caption, _httpClientFactory);

                if (!string.IsNullOrEmpty(cId))
                {
                    await PublishMediaContainer(cId, _httpClientFactory);
                }
            }
            catch(Exception ex)
            {
                _logger.LogError("💥 Erro ao publicar imagem no feed: {msg}", ex.Message);
            }
        }

        public async Task<string> CrateStoreItem(string imageUrl, IHttpClientFactory factory)
        {
            try
            {
                var client = factory.CreateClient("InstagramAPI");
                var parameters = new Dictionary<string, string>
            {
                { "image_url", imageUrl },
                { "media_type", "STORIES" },
                { "access_token", _instagramConfig.InstagramToken }
            };

                var response = await client.PostAsync($"https://graph.facebook.com/v25.0/{_instagramConfig.InstagramId}/media", new FormUrlEncodedContent(parameters));
                var result = await response.Content.ReadAsStringAsync();

                return response.IsSuccessStatusCode ? JsonDocument.Parse(result).RootElement.GetProperty("id").GetString() : "";
            }
            catch (Exception ex)
            {
                _logger.LogError("💥 Erro ao criar item de story: {msg}", ex.Message);
                return string.Empty;
            }
        }

        public async Task<string> CreateFeedItem(string url, string caption, IHttpClientFactory factory)
        {
            try
            {
                var client = factory.CreateClient("InstagramAPI");
                var parameters = new Dictionary<string, string>
            {
                { "image_url", url },
                { "caption", caption },
                { "access_token", _instagramConfig.InstagramToken }
            };

                var response = await client.PostAsync($"https://graph.facebook.com/v20.0/{_instagramConfig.InstagramId}/media", new FormUrlEncodedContent(parameters));
                var result = await response.Content.ReadAsStringAsync();

                return response.IsSuccessStatusCode ? JsonDocument.Parse(result).RootElement.GetProperty("id").GetString() : "";
            }
            catch (Exception ex)
            {
                _logger.LogError("💥 Erro ao criar item de feed: {msg}", ex.Message);
                return string.Empty;
            }
        }

        public async Task<string> CreateCarouselFeedItem(string imageUrl, IHttpClientFactory factory)
        {
            try
            {
                var client = factory.CreateClient("InstagramAPI");
                var parameters = new Dictionary<string, string>
            {
                { "image_url", imageUrl },
                { "is_carousel_item", "true" },
                { "access_token", _instagramConfig.InstagramToken }
            };

                var response = await client.PostAsync($"https://graph.facebook.com/v20.0/{_instagramConfig.InstagramId}/media", new FormUrlEncodedContent(parameters));
                var result = await response.Content.ReadAsStringAsync();

                return response.IsSuccessStatusCode ? JsonDocument.Parse(result).RootElement.GetProperty("id").GetString() : "";
            }
            catch (Exception ex)
            {
                _logger.LogError("💥 Erro ao criar item de carrossel: {msg}", ex.Message);
                return string.Empty;
            }
        }

        public async Task<string> CreateVideoFeedItem(string videoPath, string caption, IHttpClientFactory factory)
        {
            try
            {
                var client = factory.CreateClient();
                string nodeUrl = _sapinhoSection["NodeUrl"] ?? "";

                byte[] videoBytes = await File.ReadAllBytesAsync(videoPath);
                string base64Video = Convert.ToBase64String(videoBytes);

                var uploadPayload = new
                {
                    base64Data = base64Video,
                    fileName = Path.GetFileNameWithoutExtension(videoPath)
                };

                var uploadResponse = await client.PostAsJsonAsync($"{nodeUrl}api/upload-base64", uploadPayload);
                var uploadResult = await uploadResponse.Content.ReadAsStringAsync();
                string publicUrl = JsonDocument.Parse(uploadResult).RootElement.GetProperty("url").GetString();

                var instaClient = factory.CreateClient("InstagramAPI");
                var parameters = new Dictionary<string, string> {
                { "video_url", nodeUrl + publicUrl },
                { "media_type", "REELS" },
                { "caption", caption },
                { "share_to_feed", "true" },
                { "access_token", _instagramConfig.InstagramToken }
            };

                var response = await instaClient.PostAsync($"https://graph.facebook.com/v20.0/{_instagramConfig.InstagramId}/media", new FormUrlEncodedContent(parameters));
                var result = await response.Content.ReadAsStringAsync();

                return response.IsSuccessStatusCode ? JsonDocument.Parse(result).RootElement.GetProperty("id").GetString() : "";
            }
            catch (Exception ex)
            {
                _logger.LogError("💥 Exceção ao criar item de vídeo: {msg}", ex.Message);
                return string.Empty;
            }
        }

        public async Task<bool> WaitVideoProcessing(string containerId, IHttpClientFactory factory)
        {
            try
            {
                var client = factory.CreateClient("InstagramAPI");
                string token = _instagramConfig.InstagramToken;

                for (int i = 0; i < 20; i++) // Tenta por uns 3-5 minutos
                {
                    var response = await client.GetAsync($"https://graph.facebook.com/v20.0/{containerId}?fields=status_code&access_token={token}");
                    var result = await response.Content.ReadAsStringAsync();
                    var status = JsonDocument.Parse(result).RootElement.GetProperty("status_code").GetString();

                    if (status == "FINISHED") return true;
                    if (status == "ERROR") return false;

                    await Task.Delay(15000);
                }

                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError("💥 Erro ao verificar processamento do vídeo: {msg}", ex.Message);
                return false;
            }
        }

        public async Task<string> CreateCarouselContainer(List<string> ids, string caption, IHttpClientFactory factory)
        {
            var client = factory.CreateClient("InstagramAPI");
            var parameters = new Dictionary<string, string> {
                { "caption", caption },
                { "media_type", "CAROUSEL" },
                { "children", string.Join(",", ids) },
                { "access_token", _instagramConfig.InstagramToken }
            };

            var response = await client.PostAsync($"https://graph.facebook.com/v20.0/{_instagramConfig.InstagramId}/media", new FormUrlEncodedContent(parameters));
            var result = await response.Content.ReadAsStringAsync();

            return response.IsSuccessStatusCode ? JsonDocument.Parse(result).RootElement.GetProperty("id").GetString() : "";
        }

        public async Task PublishMediaContainer(string creationId, IHttpClientFactory factory)
        {
            var client = factory.CreateClient("InstagramAPI");
            string instagramId = _instagramConfig.InstagramId ?? "";
            string instagramToken = _instagramConfig.InstagramToken ?? "";

            _logger.LogInformation("⏳ Iniciando verificação de processamento para o Container: {id}", creationId);

            bool pronto = false;
            int tentativas = 0;

            while (!pronto && tentativas < 12)
            {
                tentativas++;
                await Task.Delay(TimeSpan.FromSeconds(5));

                try
                {
                    var statusUrl = $"https://graph.facebook.com/v20.0/{creationId}?fields=status_code&access_token={instagramToken}";
                    var check = await client.GetAsync(statusUrl);
                    var result = await check.Content.ReadAsStringAsync();

                    if (check.IsSuccessStatusCode)
                    {
                        var statusCode = JsonDocument.Parse(result).RootElement.GetProperty("status_code").GetString();
                        _logger.LogInformation("🔍 Status da mídia (Tentativa {n}): {status}", tentativas, statusCode);

                        if (statusCode == "FINISHED")
                        {
                            pronto = true;
                            _logger.LogInformation("✅ Mídia processada com sucesso em {s}s.", tentativas * 5);
                        }
                        else if (statusCode == "ERROR")
                        {
                            _logger.LogError("❌ Instagram reportou erro no processamento da mídia.");
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("⚠️ Falha ao consultar status: {msg}. Tentando novamente...", ex.Message);
                }
            }

            if (!pronto)
            {
                _logger.LogError("⏰ Tempo esgotado para processamento da mídia. Não será possível publicar.");
                return;
            }

            try
            {
                var parameters = new Dictionary<string, string>
                {
                    { "creation_id", creationId },
                    { "access_token", _instagramConfig.InstagramToken }
                };

                var response = await client.PostAsync($"https://graph.facebook.com/v20.0/{_instagramConfig.InstagramId}/media_publish", new FormUrlEncodedContent(parameters));

                if (response.IsSuccessStatusCode)
                {
                    _logger.LogInformation("🚀 Mídia postada com sucesso!");
                }
                else
                {
                    _logger.LogError("❌ Falha na publicação: {res}", await response.Content.ReadAsStringAsync());
                }
            }
            catch (Exception ex)
            {
                _logger.LogError("💥 Erro ao publicar mídia: {msg}", ex.Message);
            }
        }
    }

    public class InstagramConfig
    {
        public string InstagramId { get; set; } = "";
        public string InstagramToken { get; set; } = "";
    }
}
