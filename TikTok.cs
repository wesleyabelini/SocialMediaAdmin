using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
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
        private readonly IConfigurationSection _tiktokSection;

        public TikTokConfig _tiktokconfig;
        public bool isActive;

        public TikTok(IConfiguration configuration, ILogger<SocialMediaWorker> logger, IHttpClientFactory httpClientFactory) 
        {
            _configuration = configuration;
            _logger = logger;
            _httpClientFactory = httpClientFactory;

            _sapinhoSection = _configuration.GetSection("SapinhosPrint");
            _tiktokSection = _configuration.GetSection("SapinhosPrint:TikTokConfig");

            _tiktokconfig = _tiktokSection.Get<TikTokConfig>() ?? new TikTokConfig();
            isActive = _tiktokconfig != null && !string.IsNullOrEmpty(_tiktokconfig.ClientKey) && !string.IsNullOrEmpty(_tiktokconfig.ClientSecret);
        }

        public async Task ObterTokenInicial() 
        {
            AbrirNavegadorParaAutenticacao();

            _logger.LogInformation("⏳ Aguardando autorização do TikTok... Por favor, autorize a aplicação no navegador.");

            Task.Delay(10000).Wait();

            string code = await GetTikTokAccess();

            if(string.IsNullOrEmpty(code))
            {
                _logger.LogError("❌ Código de autorização do TikTok não obtido. Verifique o processo de autenticação.");
                return;
            }

            var client = _httpClientFactory.CreateClient("TikTokAPI");
            var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("client_key", _tiktokconfig.ClientKey),
                new KeyValuePair<string, string>("client_secret", _tiktokconfig.ClientSecret),
                new KeyValuePair<string, string>("code", code),
                new KeyValuePair<string, string>("grant_type", "authorization_code"),
                new KeyValuePair<string, string>("redirect_uri", "https://sapinhosprintapi-a3hramfthxgkfbfm.centralus-01.azurewebsites.net/api/capturar-tiktok")
            });

            var response = await client.PostAsync("https://open.tiktokapis.com/v2/oauth/token/", content);
            var result = await response.Content.ReadAsStringAsync();

            if (response.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(result);
                var root = doc.RootElement;

                _tiktokconfig.AccessToken = root.GetProperty("access_token").GetString();
                _tiktokconfig.RefreshToken = root.GetProperty("refresh_token").GetString();

                _logger.LogInformation("✅ Token obtido com sucesso e carregado em memória.");

                await SalvarNovoTokenNoJson(_tiktokconfig.AccessToken, _tiktokconfig.RefreshToken);

                _logger.LogInformation("💾 Tokens do TikTok salvos no appsettings.json para uso futuro.");
            }
            else
            {
                _logger.LogError("❌ Erro ao trocar code por token: {res}", result);
            }
        }

        public void AbrirNavegadorParaAutenticacao()
        {
            string state = new Random().Next(1000, 9999).ToString();
            string url = $"https://www.tiktok.com/v2/auth/authorize/" +
                         $"?client_key={_tiktokconfig.ClientKey}" +
                         $"&scope=user.info.basic,video.upload,user.info.stats,user.info.profile,video.list,video.publish" +
                         $"&response_type=code" +
                         $"&redirect_uri=https://sapinhosprintapi-a3hramfthxgkfbfm.centralus-01.azurewebsites.net/api/capturar-tiktok" +
                         $"&state={state}";

            _logger.LogInformation("🌐 Abrindo navegador para autorização do TikTok...");

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                _logger.LogError("❌ Não foi possível abrir o navegador automaticamente: {msg}. Abra manualmente: {url}", ex.Message, url);
            }
        }

        private async Task<string?> GetTikTokAccess()
        {
            try
            {
                string nodeUrl = _sapinhoSection["NodeUrl"] ?? "";
                var nodeClient = _httpClientFactory.CreateClient("NodeBackend");

                var response = await nodeClient.GetAsync($"{nodeUrl}api/tiktok-bridge");

                if (response.IsSuccessStatusCode)
                {
                    var json = await response.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(json);

                    if (doc.RootElement.TryGetProperty("code", out var codeElement))
                    {
                        return codeElement.GetString();
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError("💥 Erro ao buscar código na ponte do Node: {msg}", ex.Message);
            }

            return null;
        }

        public async Task RefreshTikTokToken(string refreshToken)
        {
            var client = _httpClientFactory.CreateClient("TikTokAPI");

            var dict = new Dictionary<string, string>
            {
                { "client_key", _tiktokconfig.ClientKey },
                { "client_secret", _tiktokconfig.ClientSecret },
                { "grant_type", "refresh_token" },
                { "refresh_token", refreshToken }
            };

            var response = await client.PostAsync("https://open.tiktokapis.com/v2/oauth/token/", new FormUrlEncodedContent(dict));
            var result = await response.Content.ReadAsStringAsync();

            if (response.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(result);
                var data = doc.RootElement.GetProperty("data");

                _tiktokconfig.AccessToken = data.GetProperty("access_token").GetString();
                _tiktokconfig.RefreshToken = data.GetProperty("refresh_token").GetString();

                await SalvarNovoTokenNoJson(_tiktokconfig.AccessToken, _tiktokconfig.RefreshToken);

                _logger.LogInformation("✅ Token do TikTok renovado com sucesso!");
            }

            _logger.LogError("❌ Falha ao renovar token TikTok: {status}", response.StatusCode);
        }

        public async Task<bool> UploadVideoDiretoTikTok(byte[] videoBytes, string caption)
        {
            try
            {
                if (string.IsNullOrEmpty(_tiktokconfig.AccessToken))
                {
                    _logger.LogError("❌ AccessToken do TikTok não encontrado no appsettings.");
                    return false;
                }

                var client = _httpClientFactory.CreateClient("TikTokAPI");
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _tiktokconfig.AccessToken);

                long videoSize = videoBytes.Length;

                var initPayload = new
                {
                    post_info = new
                    {
                        title = caption,
                        //privacy_level = "PUBLIC_TO_EVERYONE",
                        privacy_level = "SELF_ONLY",
                        //video_label = "COMMERCIAL_CONTENT",
                        video_label = "UNSPECIFIED",
                        brand_content_toggle = false,
                        brand_organic_toggle = false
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

        public async Task SalvarNovoTokenNoJson(string novoAccessToken, string novoRefreshToken)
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
                    var sectionToUpdate = rootNode["SapinhosPrint"]?["TikTokConfig"];

                    if (sectionToUpdate != null)
                    {
                        sectionToUpdate["AccessToken"] = novoAccessToken;
                        sectionToUpdate["RefreshToken"] = novoRefreshToken;
                        sectionToUpdate["ExpireTime"] = DateTime.Now.AddHours(23).ToString("yyyy-MM-dd HH:mm:ss");

                        var options = new JsonSerializerOptions { WriteIndented = true };

                        File.WriteAllText(path, rootNode.ToJsonString(options));

                        _logger.LogInformation("💾 [Sapinhos Print] appsettings.json atualizado com SUCESSO!");
                    }
                    else
                    {
                        _logger.LogError("❌ Falha ao localizar 'SapinhosPrint:TikTokConfig' dentro do arquivo lido.");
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
        public string ClientKey { get; set; }
        public string ClientSecret { get; set; }
        public string AccessToken { get; set; }
        public string RefreshToken { get; set; }
        public string ExpireTime { get; set; }
    }
}
