using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using SocialMediaAdmin;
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
        services.AddSingleton<Instagram>();
        services.AddSingleton<VideoProductionService>();
        services.AddSingleton<GemmaService>();
        services.AddSingleton<CatalogIndexService>();
        services.AddSingleton<QualidadeRegistryService>();
        services.AddSingleton<LocalMediaSearchService>();
        services.AddSingleton<TmdbService>();
        services.AddSingleton<JikanService>();
        services.AddSingleton<CatalogEmbeddingService>();
        services.AddSingleton<TrendingLookupService>();

        var sapinhoSection = context.Configuration.GetSection("SapinhosPrint");
        string nodeUrl = sapinhoSection["NodeUrl"] ?? "";

        services.AddHttpClient("NodeBackend", client =>
        {
            client.BaseAddress = new Uri(nodeUrl);
            client.Timeout = TimeSpan.FromSeconds(300);
        });

        services.AddHttpClient("InstagramAPI");

        services.AddHttpClient("TmdbAPI", client =>
        {
            client.BaseAddress = new Uri("https://api.themoviedb.org/3/");
        });

        services.AddHttpClient("JikanAPI", client =>
        {
            client.BaseAddress = new Uri("https://api.jikan.moe/v4/");
        });

        services.AddHostedService<SocialMediaWorker>();
        services.AddHostedService<TrendingSyncService>();
        services.AddHostedService<InstagramTokenService>();
    })
    .Build();

await host.RunAsync();


public class SocialMediaWorker : BackgroundService
{
    private readonly IHostApplicationLifetime _hostLifetime;

    private readonly ILogger<SocialMediaWorker> _logger;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;

    private readonly Dictionary<string, DayPlan> _scheduler;

    private GemmaService _gemmaService;
    private VideoProductionService _videoProductionService;
    private Instagram _instagramService;
    private LocalMediaSearchService _localMediaSearchService;
    private TrendingLookupService _trendingLookupService;

    public SocialMediaWorker(ILogger<SocialMediaWorker> logger, IHttpClientFactory httpClientFactory, IConfiguration configuration, IHostApplicationLifetime hostLifetime, Instagram insta, VideoProductionService videoP, GemmaService gemma, LocalMediaSearchService localMediaSearch, TrendingLookupService trendingLookup)
    {
        try
        {
            _logger = logger;
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
            _hostLifetime = hostLifetime;
            _gemmaService = gemma;
            _localMediaSearchService = localMediaSearch;
            _trendingLookupService = trendingLookup;

            _scheduler = _configuration.GetSection("Scheduler").Get<Dictionary<string, DayPlan>>() ?? new();

            _videoProductionService = videoP;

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

        if (_instagramService == null || !_instagramService.isActive)
        {
            _logger.LogError("❌ Nenhuma plataforma ativa. Verifique as configurações.");
            _hostLifetime?.StopApplication();
            return;
        }

        string ultimoMinutoPostado = "";
        string ultimoMinutoAcordado = "";

        bool estavaDormindo = false;

        while (!stoppingToken.IsCancellationRequested)
        {
            // Lido ao vivo a cada ciclo (appsettings.json tem reloadOnChange), então liga/desliga sem restart.
            bool dormindo = _configuration.GetValue<bool>("SapinhosPrint:Dormindo");

            if (dormindo != estavaDormindo)
            {
                _logger.LogInformation(dormindo
                    ? "😴 Modo dormindo ATIVADO (SapinhosPrint:Dormindo = true): nenhuma publicação será feita."
                    : "⏰ Modo dormindo DESATIVADO: publicações retomadas. Horários que passaram durante o sono não são recuperados.");
                estavaDormindo = dormindo;
            }

            if (dormindo)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                continue;
            }

            var agora = DateTime.Now;
            var horaAlvoParaAcordar = agora.AddMinutes(10).ToString("HH:mm");

            string horaAtual = agora.ToString("HH:mm");
            string diaSemana = agora.DayOfWeek.ToString();

            if (_scheduler.TryGetValue(diaSemana, out var planoHoje))
            {
                if (horaAtual != ultimoMinutoAcordado)
                {
                    if (planoHoje.Stories.Time.Contains(horaAlvoParaAcordar) || planoHoje.Feeds?.Where(f => f.Time == horaAlvoParaAcordar).Count() > 0)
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
                        string? searchStory = await ResolverSearch(planoHoje.Stories.Search);

                        if (searchStory == null)
                        {
                            _logger.LogWarning("⚠️ Story agendado às {h} pulado: Search '{s}' não pôde ser resolvido.", horaAtual, planoHoje.Stories.Search);
                        }
                        else
                        {
                            midiasStory = await _localMediaSearchService.BuscarMidiaLocal(searchStory, 1);

                            if (midiasStory == null || midiasStory.Count == 0)
                            {
                                _logger.LogWarning("⚠️ Story agendado às {h} pulado: nenhuma mídia encontrada para a busca '{s}'", horaAtual, searchStory);
                            }
                            else
                            {
                                string legendaStory = await _gemmaService.GerarLegenda(searchStory, false);
                                midiasStory[0].Caption = legendaStory;

                                _logger.LogInformation("⏰ Hora do Story! ({h})", horaAtual);
                                await _instagramService.PublishStory(midiasStory);
                            }
                        }

                        ultimoMinutoPostado = horaAtual;
                    }

                    // --- BLOCO FEEDS ---
                    var feedAgendado = planoHoje.Feeds?.FirstOrDefault(f => f.Time == horaAtual);

                    if (feedAgendado != null)
                    {
                        string? searchFeed = await ResolverSearch(feedAgendado.Search);

                        if (searchFeed == null)
                        {
                            _logger.LogWarning("⚠️ Feed agendado às {h} pulado: Search '{s}' não pôde ser resolvido.", horaAtual, feedAgendado.Search);
                        }
                        else
                        {
                            int qtdImagens = int.TryParse(feedAgendado.Image, out int qtd) ? qtd : 1;
                            midiasStory = await _localMediaSearchService.BuscarMidiaLocal(searchFeed, qtdImagens);

                            if (midiasStory == null || midiasStory.Count == 0)
                            {
                                _logger.LogWarning("⚠️ Feed agendado às {h} pulado: nenhuma mídia encontrada para a busca '{s}'", horaAtual, searchFeed);
                            }
                            else
                            {
                                string legendaLocal;
                                string roteiroVoz = "";

                                try
                                {
                                    legendaLocal = await _gemmaService.GerarLegenda(searchFeed, midiasStory.Count > 1);
                                    roteiroVoz = await _gemmaService.GetRoteiroVoz(searchFeed, feedAgendado.IsVideo);
                                }
                                catch (Exception ex)
                                {
                                    _logger.LogWarning("⚠️ Falha ao usar Gemma local. Usando legenda padrão. Erro: {msg}", ex.Message);
                                    legendaLocal = "Confira esse modelo incrível da Sapinhos Print! 🐸 #sapinhosprint #3dprint";
                                }

                                foreach (var item in midiasStory)
                                {
                                    item.Caption = legendaLocal;
                                    item.Voice = roteiroVoz;
                                }

                                // Os três formatos são mutuamente exclusivos: antes, um feed com 1 imagem
                                // publicava a imagem E caía também no Reels/carrossel (post em dobro).
                                if (feedAgendado.IsVideo)
                                {
                                    _logger.LogInformation("⏰ Hora do Reels! ({h})", horaAtual);
                                    string videoPath = await _videoProductionService.CrateVideoSlide(searchFeed, midiasStory);

                                    if (_instagramService.isActive)
                                    {
                                        await _instagramService.PublishReels(videoPath, midiasStory);
                                    }
                                }
                                else if (midiasStory.Count == 1)
                                {
                                    _logger.LogInformation("⏰ Hora do Feed! ({h}) - Publicando 1 imagem", horaAtual);

                                    if (_instagramService.isActive)
                                    {
                                        await _instagramService.PublishFeedImage(midiasStory.First());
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

    private async Task<string?> ResolverSearch(string search)
    {
        string chave = search?.Trim().ToLowerInvariant() ?? "";

        if (chave != "trending" && chave != "upcoming") return search;

        return await _trendingLookupService.EscolherTituloAleatorioAsync(chave);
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