using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using SocialMediaAdmin;
using System.Text.Json;
using System.Text.Json.Serialization;

using IHost host = Host.CreateDefaultBuilder(args)
    .UseWindowsService(options =>
    {
        options.ServiceName = "SapinhosPrintBot";
    })
    .ConfigureAppConfiguration((context, config) => {
        config.SetBasePath(AppContext.BaseDirectory)
              .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);
    })
    .UseSerilog((context, services, loggerConfiguration) => {
        var sapinhoSection = context.Configuration.GetSection("SapinhosPrint");
        string logPath = sapinhoSection["LogPath"] ?? "Logs/";

        string logFullPath = Path.IsPathRooted(logPath)
            ? Path.Combine(logPath, "log-.txt")
            : Path.Combine(AppContext.BaseDirectory, logPath, "log-.txt");

        loggerConfiguration
            .MinimumLevel.Information()
            .WriteTo.Console()
            .WriteTo.File(logFullPath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}");
    })
    .ConfigureServices((context, services) =>
    {
        services.AddSingleton<TikTok>();
        services.AddSingleton<Instagram>();
        services.AddSingleton<VideoProductionService>();

        var sapinhoSection = context.Configuration.GetSection("SapinhosPrint");
        string nodeUrl = sapinhoSection["NodeUrl"] ?? "";

        services.AddHttpClient("NodeBackend", client =>
        {
            client.BaseAddress = new Uri(nodeUrl);
            client.Timeout = TimeSpan.FromSeconds(300);
        });

        services.AddHttpClient("InstagramAPI");
        services.AddHttpClient("TikTokAPI");


        services.AddHostedService<SocialMediaWorker>();
    })
    .Build();

await host.RunAsync();


public class SocialMediaWorker : BackgroundService
{
    private readonly IHostApplicationLifetime _hostLifetime;

    private readonly ILogger<SocialMediaWorker> _logger;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;

    private readonly IConfigurationSection _sapinhoSection;

    private readonly Dictionary<string, DayPlan> _scheduler;

    private VideoProductionService _videoProductionService;
    private Instagram _instagramService;
    private TikTok _tiktokService;

    public SocialMediaWorker(ILogger<SocialMediaWorker> logger, IHttpClientFactory httpClientFactory, IConfiguration configuration, IHostApplicationLifetime hostLifetime, TikTok tiktok, Instagram insta, VideoProductionService videoP)
    {
        try
        {
            _logger = logger;
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
            _hostLifetime = hostLifetime;

            _sapinhoSection = _configuration.GetSection("SapinhosPrint");
            _scheduler = _configuration.GetSection("Scheduler").Get<Dictionary<string, DayPlan>>() ?? new();

            _videoProductionService = videoP;

            _tiktokService = tiktok;
            _instagramService = insta;
        }
        catch (Exception ex)
        {
            _logger.LogError("💥 Erro na inicialização do serviço: {msg}", ex.Message);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("--- Sapinhos Print: Serviço Iniciado ---");

        if ((_instagramService == null || !_instagramService.isActive) && (_tiktokService == null || !_tiktokService.isActive))
        {
            _logger.LogError("❌ Nenhuma plataforma ativa. Verifique as configurações.");
            _hostLifetime?.StopApplication();
            return;
        }

        if (_tiktokService != null && _tiktokService.isActive)
        {
            if (string.IsNullOrEmpty(_tiktokService._tiktokconfig.AccessToken))
            {
                _logger.LogWarning("⚠️ TikTok sem AccessToken. Verificando ponte no Node...");
                await _tiktokService.ObterTokenInicial();

                if (string.IsNullOrEmpty(_tiktokService._tiktokconfig.AccessToken))
                {
                    _logger.LogError("❌ Não foi possível obter credenciais do TikTok. Desativando módulo TikTok.");
                    _tiktokService.isActive = false;
                }
            }
        }

        string ultimoMinutoPostado = "";
        string ultimoMinutoAcordado = "";
        string ultimoMinutoRenovado = "";

        while (!stoppingToken.IsCancellationRequested)
        {
            var agora = DateTime.Now;
            var horaAlvoParaAcordar = agora.AddMinutes(10).ToString("HH:mm");

            string horaAtual = agora.ToString("HH:mm");
            string diaSemana = agora.DayOfWeek.ToString();

            if (_tiktokService?.isActive == true && !string.IsNullOrEmpty(_tiktokService._tiktokconfig.ExpireTime))
            {
                if (DateTime.TryParse(_tiktokService._tiktokconfig.ExpireTime, out DateTime dataExpiracao))
                {
                    if (agora >= dataExpiracao.AddMinutes(-30))
                    {
                        _logger.LogInformation("🔄 Token do TikTok próximo da expiração ({exp}). Renovando...", dataExpiracao);

                        await _tiktokService.RefreshTikTokToken(_tiktokService._tiktokconfig.RefreshToken);
                    }
                }
            }

            if (_scheduler.TryGetValue(diaSemana, out var planoHoje))
            {
                if (horaAtual != ultimoMinutoAcordado)
                {
                    if (planoHoje.Stories.Time.Contains(horaAlvoParaAcordar) || planoHoje.Feeds?.FirstOrDefault(f => f.Time == horaAlvoParaAcordar) != null)
                    {
                        await WakeUpServer();
                        ultimoMinutoAcordado = horaAtual;
                    }
                }

                if (horaAtual != ultimoMinutoPostado)
                {
                    List<MediaFileInfo> midiasStory;

                    // --- BLOCO STORIES ---
                    if (_instagramService.isActive && planoHoje.Stories?.Time != null && planoHoje.Stories.Time.Contains(horaAtual))
                    {
                        midiasStory = await RandomStory(planoHoje.Stories.Search, "1", "story");

                        if(midiasStory == null || midiasStory.Count == 0)
                        {
                            _logger.LogWarning("⚠️ Nenhuma mídia encontrada para o story agendado às {h} com a busca '{s}'", horaAtual, planoHoje.Stories.Search);
                        }

                        _logger.LogInformation("⏰ Hora do Story! ({h})", horaAtual);
                        await _instagramService.PublishStory(midiasStory);
                        ultimoMinutoPostado = horaAtual;
                    }

                    // --- BLOCO FEEDS ---
                    var feedAgendado = planoHoje.Feeds?.FirstOrDefault(f => f.Time == horaAtual);

                    if (feedAgendado != null)
                    {
                        midiasStory = await RandomStory(feedAgendado.Search, feedAgendado.Image, "feed", feedAgendado.IsVideo);

                        if(midiasStory == null || midiasStory.Count == 0)
                        {
                            _logger.LogWarning("⚠️ Nenhuma mídia encontrada para o feed agendado às {h} com a busca '{s}'", horaAtual, feedAgendado.Search);
                            break;
                        }

                        if(_instagramService.isActive && midiasStory.Count == 1)
                        {
                            _logger.LogInformation("⏰ Hora do Feed! ({h}) - Publicando 1 imagem", horaAtual);
                            await _instagramService.PublishFeedImage(midiasStory.First());
                        }

                        if (feedAgendado.IsVideo)
                        {
                            _logger.LogInformation("⏰ Hora do Reels! ({h})", horaAtual);
                            string videoPath = await _videoProductionService.CrateVideoSlide(feedAgendado.Search, midiasStory);

                            if (_instagramService.isActive)
                            {
                                await _instagramService.PublishReels(videoPath, midiasStory);
                            }

                            if (_tiktokService.isActive)
                            {
                                byte[] videoBytes = await System.IO.File.ReadAllBytesAsync(videoPath);

                                _logger.LogInformation("⏰ Hora do TikTok! ({h})", horaAtual);
                                await _tiktokService.UploadVideoDiretoTikTok(videoBytes, midiasStory[0].Caption);
                            }   
                        }
                        else
                        {
                            _logger.LogInformation("⏰ Hora do Feed! ({h}) - Publicando {qtd} imagens", horaAtual, midiasStory.Count);

                            if (_instagramService.isActive)
                            {
                                await _instagramService.PublishFeedImages(midiasStory);
                            }
                        }

                        ultimoMinutoPostado = horaAtual;
                    }
                }
            }
            else
            {
                _logger.LogDebug("ℹ️ Nenhum agendamento para {d} às {h}", diaSemana, horaAtual);
            }

            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }

        _logger.LogInformation("--- Sapinhos Print: Serviço Finalizado ---");
    }

    private async Task WakeUpServer()
    {
        try
        {
            _logger.LogInformation("⏳ Acordando o servidor Node para o agendamento das {h}...", DateTime.Now.AddMinutes(10).ToString("HH:mm"));

            var nodeClient = _httpClientFactory.CreateClient("NodeBackend");
            var response = await nodeClient.GetAsync("api/wakeup");

            if (!response.IsSuccessStatusCode)
            {
                var erroBody = await response.Content.ReadAsStringAsync();
                _logger.LogError("❌ Falha ao acordar o servidor Node: {status} - {msg}", response.StatusCode, erroBody);
                return;
            }

            var json = await response.Content.ReadAsStringAsync();
            _logger.LogInformation("✅ Node acordado com sucesso: {msg}", json);
        }
        catch (Exception ex)
        {
            _logger.LogError("💥 Erro ao acordar o servidor Node: {msg}", ex.Message);
        }
    }

    private async Task<List<MediaFileInfo>> RandomStory(string search, string qtdImagens, string destino, bool isVideo = false)
    {
        var nodeClient = _httpClientFactory.CreateClient("NodeBackend");
        var parameters = new Dictionary<string, string> {
                    { "search", search },
                    { "image", qtdImagens },
                    { "type", destino },
                    { "hasVoice", isVideo.ToString() }
                };

        var content = new FormUrlEncodedContent(parameters);
        var response = await nodeClient.PostAsync("api/random-story", content);

        if (!response.IsSuccessStatusCode)
        {
            var erroBody = await response.Content.ReadAsStringAsync();
            _logger.LogError("❌ Falha ao obter mídia do Node: {status} - {msg}", response.StatusCode, erroBody);
            return new List<MediaFileInfo>();
        }

        var json = await response.Content.ReadAsStringAsync();
        var result = JsonSerializer.Deserialize<List<MediaFileInfo>>(json);

        return result ?? new List<MediaFileInfo>();
    }
}

public class DayPlan
{
    public StoryPlan Stories { get; set; } = new();
    public List<FeedPlan> Feeds { get; set; } = new();
}

public class StoryPlan
{
    public string Search { get; set; } = "";
    public List<string> Time { get; set; } = new();
}

public class FeedPlan 
{
    public string Search { get; set; } = "";
    public string Time { get; set; } = "";
    public string Image { get; set; } = "1";
    public bool IsVideo { get; set; } = false;
}

public class MediaFileInfo
{
    [JsonPropertyName("fileId")]
    public string FileId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; }

    [JsonPropertyName("tag")]
    public string Tag { get; set; }

    [JsonPropertyName("mimeType")]
    public string MimeType { get; set; }

    [JsonPropertyName("caption")]
    public string Caption { get; set; }

    [JsonPropertyName("voice")]
    public string Voice { get; set; }
}