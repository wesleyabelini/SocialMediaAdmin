using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using Serilog;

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
            .MinimumLevel.Debug()
            .WriteTo.Console()
            .WriteTo.File(logFullPath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}");
    })
    .ConfigureServices((context, services) =>
    {
        var sapinhoSection = context.Configuration.GetSection("SapinhosPrint");
        string nodeUrl = sapinhoSection["NodeUrl"] ?? "";

        services.AddHttpClient("NodeBackend", client => 
        { 
            client.BaseAddress = new Uri(nodeUrl); 
            client.Timeout = TimeSpan.FromSeconds(300);
        });

        services.AddHttpClient("InstagramAPI");

        services.AddHostedService<InstagramWorker>();
    })
    .Build();

await host.RunAsync();

public class InstagramWorker : BackgroundService
{
    private readonly ILogger<InstagramWorker> _logger;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly IConfigurationSection _sapinhoSection;
    private readonly Dictionary<string, DayPlan> _scheduler;

    public InstagramWorker(ILogger<InstagramWorker> logger, IHttpClientFactory httpClientFactory, IConfiguration configuration)
    {
        try
        {
            _logger = logger;
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
            _sapinhoSection = _configuration.GetSection("SapinhosPrint");
            _scheduler = _configuration.GetSection("Scheduler").Get<Dictionary<string, DayPlan>>() ?? new();
        }
        catch (Exception ex)
        {
            _logger.LogError("💥 Erro na inicialização do serviço: {msg}", ex.Message);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("--- Sapinhos Print: Serviço Iniciado ---");
        string ultimoMinutoPostado = "";

        while (!stoppingToken.IsCancellationRequested)
        {
            var agora = DateTime.Now;
            string horaAtual = agora.ToString("HH:mm");

            if (horaAtual != ultimoMinutoPostado)
            {
                string diaSemana = agora.DayOfWeek.ToString();

                if (_scheduler.TryGetValue(diaSemana, out var planoHoje))
                {
                    // --- BLOCO STORIES ---
                    if (planoHoje.Stories?.Time != null && planoHoje.Stories.Time.Contains(horaAtual))
                    {
                        _logger.LogInformation("⏰ Hora do Story! ({h})", horaAtual);
                        await ExecutarFluxoPostagem(planoHoje.Stories.Search, "1", "story");
                        ultimoMinutoPostado = horaAtual;
                    }

                    // --- BLOCO FEEDS ---
                    var feedAgendado = planoHoje.Feeds?.FirstOrDefault(f => f.Time == horaAtual);
                    if (feedAgendado != null)
                    {
                        _logger.LogInformation("⏰ Hora do Feed! ({h}) - Qtd: {n}", horaAtual, feedAgendado.Image);
                        await ExecutarFluxoPostagem(feedAgendado.Search, feedAgendado.Image, "feed");
                        ultimoMinutoPostado = horaAtual;
                    }
                }
                else
                {
                    _logger.LogDebug("ℹ️ Nenhum agendamento para {d} às {h}", diaSemana, horaAtual);
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }

        _logger.LogInformation("--- Sapinhos Print: Serviço Finalizado ---");
    }

    private async Task ExecutarFluxoPostagem(string search, string qtdImagens, string destino)
    {
        try
        {
            var nodeClient = _httpClientFactory.CreateClient("NodeBackend");
            var parameters = new Dictionary<string, string> {
                { "search", search },
                { "image", qtdImagens },
                { "type", destino }
            };

            var content = new FormUrlEncodedContent(parameters);
            var response = await nodeClient.PostAsync("api/random-story", content);

            if (!response.IsSuccessStatusCode)
            {
                var erroBody = await response.Content.ReadAsStringAsync();
                _logger.LogError("❌ Erro no Node: {status} - {msg}", response.StatusCode, erroBody);
                return;
            }

            var json = await response.Content.ReadAsStringAsync();
            var items = JsonDocument.Parse(json).RootElement.EnumerateArray().ToList();
            string nodeUrl = _sapinhoSection["NodeUrl"];

            if (destino == "story")
            {
                string url = $"{nodeUrl}media/{items[0].GetProperty("fileId").GetString()}/{items[0].GetProperty("name").GetString()}";
                string cId = await CrateStoreItem(url, _httpClientFactory);
                
                if (!string.IsNullOrEmpty(cId))
                {
                    await PublishMediaContainer(cId, _httpClientFactory);
                }
            }
            else
            {
                string caption = items[0].GetProperty("caption").GetString();
                
                if (items.Count == 1)
                {
                    string url = $"{nodeUrl}media/{items[0].GetProperty("fileId").GetString()}/{items[0].GetProperty("name").GetString()}";
                    string cId = await CreateFeedItem(url, caption, _httpClientFactory);
                    
                    if (!string.IsNullOrEmpty(cId))
                    {
                        await PublishMediaContainer(cId, _httpClientFactory);
                    }
                }
                else
                {
                    var childrenIds = new List<string>();
                    foreach (var item in items)
                    {
                        string url = $"{nodeUrl}media/{item.GetProperty("fileId").GetString()}/{item.GetProperty("name").GetString()}";
                        string childId = await CreateCarouselFeedItem(url, _httpClientFactory);
                        
                        if (!string.IsNullOrEmpty(childId))
                        {
                            childrenIds.Add(childId);
                        }
                    }

                    string masterId = await CreateCarouselContainer(childrenIds, caption, _httpClientFactory);
                    
                    if (!string.IsNullOrEmpty(masterId))
                    {
                        await PublishMediaContainer(masterId, _httpClientFactory);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError("💥 Erro no fluxo de postagem: {msg}", ex.Message);
        }
    }

    private async Task<string> CrateStoreItem(string imageUrl, IHttpClientFactory factory)
    {
        var client = factory.CreateClient("InstagramAPI");
        var parameters = new Dictionary<string, string> {
            { "image_url", imageUrl },
            { "media_type", "STORIES" },
            { "access_token", _sapinhoSection["InstagramToken"] }
        };

        var response = await client.PostAsync($"https://graph.facebook.com/v25.0/{_sapinhoSection["InstagramId"]}/media", new FormUrlEncodedContent(parameters));
        var result = await response.Content.ReadAsStringAsync();
        
        return response.IsSuccessStatusCode ? JsonDocument.Parse(result).RootElement.GetProperty("id").GetString() : "";
    }

    private async Task<string> CreateFeedItem(string url, string caption, IHttpClientFactory factory)
    {
        var client = factory.CreateClient("InstagramAPI");
        var parameters = new Dictionary<string, string> {
            { "image_url", url },
            { "caption", caption },
            { "access_token", _sapinhoSection["InstagramToken"] }
        };

        var response = await client.PostAsync($"https://graph.facebook.com/v20.0/{_sapinhoSection["InstagramId"]}/media", new FormUrlEncodedContent(parameters));
        var result = await response.Content.ReadAsStringAsync();
        
        return response.IsSuccessStatusCode ? JsonDocument.Parse(result).RootElement.GetProperty("id").GetString() : "";
    }

    private async Task<string> CreateCarouselFeedItem(string imageUrl, IHttpClientFactory factory)
    {
        var client = factory.CreateClient("InstagramAPI");
        var parameters = new Dictionary<string, string> {
            { "image_url", imageUrl },
            { "is_carousel_item", "true" },
            { "access_token", _sapinhoSection["InstagramToken"] }
        };

        var response = await client.PostAsync($"https://graph.facebook.com/v20.0/{_sapinhoSection["InstagramId"]}/media", new FormUrlEncodedContent(parameters));
        var result = await response.Content.ReadAsStringAsync();
        
        return response.IsSuccessStatusCode ? JsonDocument.Parse(result).RootElement.GetProperty("id").GetString() : "";
    }

    private async Task<string> CreateCarouselContainer(List<string> ids, string caption, IHttpClientFactory factory)
    {
        var client = factory.CreateClient("InstagramAPI");
        var parameters = new Dictionary<string, string> {
            { "caption", caption },
            { "media_type", "CAROUSEL" },
            { "children", string.Join(",", ids) },
            { "access_token", _sapinhoSection["InstagramToken"] }
        };

        var response = await client.PostAsync($"https://graph.facebook.com/v20.0/{_sapinhoSection["InstagramId"]}/media", new FormUrlEncodedContent(parameters));
        var result = await response.Content.ReadAsStringAsync();
        
        return response.IsSuccessStatusCode ? JsonDocument.Parse(result).RootElement.GetProperty("id").GetString() : "";
    }

    private async Task PublishMediaContainer(string creationId, IHttpClientFactory factory)
    {
        var client = factory.CreateClient("InstagramAPI");
        string instagramId = _sapinhoSection["InstagramId"] ?? "";
        string instagramToken = _sapinhoSection["InstagramToken"] ?? "";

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
                    _logger.LogDebug("🔍 Status da mídia (Tentativa {n}): {status}", tentativas, statusCode);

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
                { "access_token", _sapinhoSection["InstagramToken"] }
            };

            var response = await client.PostAsync($"https://graph.facebook.com/v20.0/{_sapinhoSection["InstagramId"]}/media_publish", new FormUrlEncodedContent(parameters));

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
}