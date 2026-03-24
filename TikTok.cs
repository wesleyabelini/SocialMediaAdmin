using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SocialMediaAdmin
{
    public class TikTok
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<SocialMediaWorker> _logger;

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfigurationSection _sapinhoSection;

        public TikTokConfig _tiktokconfig;
        public bool isActive;

        public TikTok(IConfiguration configuration, ILogger<SocialMediaWorker> logger, IHttpClientFactory httpClientFactory) 
        {
            _configuration = configuration;
            _logger = logger;
            _httpClientFactory = httpClientFactory;

            _sapinhoSection = _configuration.GetSection("SapinhosPrint");

            _tiktokconfig = _sapinhoSection.Get<TikTokConfig>() ?? new TikTokConfig();
            isActive = _tiktokconfig != null && !string.IsNullOrEmpty(_tiktokconfig.ClientKey) && !string.IsNullOrEmpty(_tiktokconfig.ClientSecret);
        }

        public async Task ObterTokenInicial(string code)
        {
            var client = _httpClientFactory.CreateClient();
            var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("client_key", _tiktokconfig.ClientKey),
                new KeyValuePair<string, string>("client_secret", _tiktokconfig.ClientSecret),
                new KeyValuePair<string, string>("code", code),
                new KeyValuePair<string, string>("grant_type", "authorization_code"),
                new KeyValuePair<string, string>("redirect_uri", "https://sapinhosprint.com.br/callback")
            });

            var response = await client.PostAsync("https://open.tiktokapis.com/v2/oauth/token/", content);
            var result = await response.Content.ReadAsStringAsync();

            _logger.LogInformation("🔑 Resultado do Token: {json}", result);
        }

        public async Task<string?> RefreshTikTokToken(string refreshToken)
        {
            var client = _httpClientFactory.CreateClient();

            var dict = new Dictionary<string, string>
            {
                { "client_key", _tiktokconfig.ClientKey },
                { "client_secret", _tiktokconfig.ClientSecret },
                { "grant_type", "refresh_token" },
                { "refresh_token", refreshToken }
            };

            var response = await client.PostAsync("https://open.tiktokapis.com/v2/oauth/token/", new FormUrlEncodedContent(dict));

            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                _logger.LogInformation("✅ Token do TikTok renovado com sucesso.");
                return json;
            }

            _logger.LogError("❌ Falha ao renovar token TikTok: {status}", response.StatusCode);
            return null;
        }

        public async Task<bool> UploadVideoDiretoTikTok(byte[] videoBytes, string caption)
        {
            try
            {
                string accessToken = _sapinhoSection.GetValue<string>("AccessToken") ?? string.Empty;

                if (string.IsNullOrEmpty(accessToken))
                {
                    _logger.LogError("❌ AccessToken do TikTok não encontrado no appsettings.");
                    return false;
                }

                var client = _httpClientFactory.CreateClient();
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

                long videoSize = videoBytes.Length;

                var initPayload = new
                {
                    post_info = new
                    {
                        title = caption,
                        privacy_level = "PUBLIC_TO_EVERYONE", // Ou "SELF_ONLY" para testar sem ninguém ver
                        video_label = "COMMERCIAL_CONTENT"    // Bom para a Sapinhos Print
                    },
                    source_info = new
                    {
                        source = "FILE_UPLOAD",
                        video_size = videoSize,
                        chunk_size = videoSize,
                        total_chunk_count = 1
                    }
                };

                var initContent = new StringContent(JsonSerializer.Serialize(initPayload), Encoding.UTF8, "application/json");
                var initResponse = await client.PostAsync("https://open.tiktokapis.com/v2/post/publish/video/init/", initContent);

                if (!initResponse.IsSuccessStatusCode)
                {
                    var erro = await initResponse.Content.ReadAsStringAsync();
                    _logger.LogError("💥 Erro no Init TikTok: {status} - {msg}", initResponse.StatusCode, erro);
                    return false;
                }

                var initJson = JsonDocument.Parse(await initResponse.Content.ReadAsStringAsync());

                string uploadUrl = initJson.RootElement.GetProperty("data").GetProperty("upload_url").GetString()!;

                using (var content = new ByteArrayContent(videoBytes))
                {
                    content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
                    content.Headers.Add("Content-Range", $"bytes 0-{videoSize - 1}/{videoSize}");

                    var uploadResponse = await client.PutAsync(uploadUrl, content);

                    if (uploadResponse.IsSuccessStatusCode)
                    {
                        _logger.LogInformation("✅ [Sapinhos Print] Vídeo postado no TikTok! Tamanho: {size} bytes", videoSize);
                        return true;
                    }

                    _logger.LogError("❌ Erro no envio dos bytes para o TikTok: {status}", uploadResponse.StatusCode);
                }

                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Exceção ao enviar vídeo para o TikTok: {message}", ex.Message);
                return false;
            }
        }

        public void SalvarNovoTokenNoJson(string novoAccessToken, string novoRefreshToken)
        {
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");

                if (!File.Exists(path))
                {
                    _logger.LogError("⚠️ Arquivo appsettings.json não encontrado em: {p}", path);
                    return;
                }

                string jsonString = File.ReadAllText(path);
                var rootNode = JsonNode.Parse(jsonString);

                if (rootNode != null)
                {
                    var tikTokSection = rootNode["SapinhosPrint"]?["TikTok"];

                    if (tikTokSection != null)
                    {
                        tikTokSection["AccessToken"] = novoAccessToken;
                        tikTokSection["RefreshToken"] = novoRefreshToken;
                        tikTokSection["ExpireTime"] = DateTime.Now.AddHours(23).ToString("HH:mm");
                        tikTokSection["Code"] = "";

                        var options = new JsonSerializerOptions { WriteIndented = true };
                        File.WriteAllText(path, rootNode.ToJsonString(options));

                        _logger.LogInformation("💾 [Sapinhos Print] Tokens do TikTok atualizados no appsettings.json!");
                    }
                    else
                    {
                        _logger.LogError("❌ Seção 'SapinhosPrint:TikTok' não encontrada no JSON para atualização.");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Falha ao persistir novos tokens no disco: {msg}", ex.Message);
            }
        }
}

    public class TikTokConfig
    {
        public string Code { get; set; }
        public string ClientKey { get; set; }
        public string ClientSecret { get; set; }
        public string AccessToken { get; set; }
        public string RefreshToken { get; set; }
        public string ExpireTime { get; set; }
    }
}
