using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SocialMediaAdmin
{
    /// <summary>
    /// Renova automaticamente o token de usuário de longa duração (~60 dias) do Instagram antes de vencer.
    /// Checa a validade via /debug_token a cada 12h; quando faltam <see cref="DiasAntecedencia"/> dias ou menos,
    /// troca o token atual por um novo via fb_exchange_token (exige AppId/AppSecret em InstagramConfig, lidos
    /// ao vivo — não precisa restart pra configurar). O token renovado é persistido em
    /// Data/Instagram/instagram_token.json (git-ignored), nunca no appsettings.json.
    /// Continua rodando mesmo com SapinhosPrint:Dormindo = true, pra o bot não acordar com o token vencido.
    /// </summary>
    public class InstagramTokenService : BackgroundService
    {
        private const string GraphBase = "https://graph.facebook.com/v20.0/";
        private const int DiasAntecedencia = 10;
        private static readonly TimeSpan IntervaloChecagem = TimeSpan.FromHours(12);

        private readonly IConfiguration _configuration;
        private readonly ILogger<SocialMediaWorker> _logger;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly Instagram _instagram;

        private bool _avisouSemCredenciais;

        public InstagramTokenService(IConfiguration configuration, ILogger<SocialMediaWorker> logger, IHttpClientFactory httpClientFactory, Instagram instagram)
        {
            _configuration = configuration;
            _logger = logger;
            _httpClientFactory = httpClientFactory;
            _instagram = instagram;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await VerificarERenovar(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "💥 Erro inesperado na verificação do token do Instagram");
                }

                await Task.Delay(IntervaloChecagem, stoppingToken);
            }
        }

        private async Task VerificarERenovar(CancellationToken ct)
        {
            string appId = _configuration["SapinhosPrint:InstagramConfig:AppId"] ?? "";
            string appSecret = _configuration["SapinhosPrint:InstagramConfig:AppSecret"] ?? "";

            if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(appSecret))
            {
                if (!_avisouSemCredenciais)
                {
                    _logger.LogWarning("⚠️ InstagramConfig:AppId/AppSecret não configurados — renovação automática do token desativada.");
                    _avisouSemCredenciais = true;
                }
                return;
            }
            _avisouSemCredenciais = false;

            string token = _instagram.TokenAtual;
            if (string.IsNullOrWhiteSpace(token)) return;

            var info = await ConsultarToken(token, appId, appSecret, ct);
            if (info == null) return; // falha já logada

            if (!info.Valido)
            {
                _logger.LogCritical("🔑 TOKEN DO INSTAGRAM INVÁLIDO OU EXPIRADO (debug_token). Gere um novo token, atualize SapinhosPrint:InstagramConfig:InstagramToken e reinicie o serviço.");
                return;
            }

            if (info.ExpiraEm == null)
            {
                _logger.LogInformation("🔑 Token do Instagram não expira — nada a renovar.");
                return;
            }

            var restante = info.ExpiraEm.Value - DateTimeOffset.Now;
            _logger.LogInformation("🔑 Token do Instagram válido até {data:dd/MM/yyyy HH:mm} ({dias} dias).", info.ExpiraEm.Value.LocalDateTime, (int)restante.TotalDays);

            if (restante.TotalDays > DiasAntecedencia) return;

            _logger.LogInformation("🔄 Token vence em menos de {d} dias, renovando...", DiasAntecedencia);

            string? novoToken = await TrocarToken(token, appId, appSecret, ct);
            if (novoToken == null)
            {
                _logger.LogCritical("🔑 FALHA AO RENOVAR O TOKEN DO INSTAGRAM. Renove manualmente até {data:dd/MM/yyyy}, senão as publicações vão parar.", info.ExpiraEm.Value.LocalDateTime);
                return;
            }

            var novaInfo = await ConsultarToken(novoToken, appId, appSecret, ct);
            if (novaInfo == null || !novaInfo.Valido)
            {
                _logger.LogCritical("🔑 Token renovado não passou na validação — mantendo o atual. Renove manualmente até {data:dd/MM/yyyy}.", info.ExpiraEm.Value.LocalDateTime);
                return;
            }

            // A Meta pode devolver o mesmo token/mesma validade (ex.: renovação já feita no mesmo dia).
            // Só troca se a validade de fato aumentou; senão alerta pra renovação manual.
            if (novaInfo.ExpiraEm != null && novaInfo.ExpiraEm <= info.ExpiraEm.Value.AddDays(1))
            {
                _logger.LogCritical("🔑 A renovação não estendeu a validade do token (continua {data:dd/MM/yyyy}). Renove manualmente antes dessa data.", info.ExpiraEm.Value.LocalDateTime);
                return;
            }

            _instagram.AtualizarToken(novoToken);
            InstagramTokenStore.Salvar(novoToken, novaInfo.ExpiraEm, _instagram.TokenConfigOriginal, _logger);

            _logger.LogInformation("✅ Token do Instagram renovado. Nova validade: {data}.",
                novaInfo.ExpiraEm?.LocalDateTime.ToString("dd/MM/yyyy HH:mm") ?? "não expira");
        }

        private async Task<TokenInfo?> ConsultarToken(string token, string appId, string appSecret, CancellationToken ct)
        {
            try
            {
                var client = _httpClientFactory.CreateClient("InstagramAPI");
                string url = $"{GraphBase}debug_token?input_token={Uri.EscapeDataString(token)}&access_token={Uri.EscapeDataString($"{appId}|{appSecret}")}";

                var response = await client.GetAsync(url, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError("❌ debug_token falhou: HTTP {status} - {body}", (int)response.StatusCode, body);
                    return null;
                }

                using var doc = JsonDocument.Parse(body);
                var data = doc.RootElement.GetProperty("data");

                bool valido = data.TryGetProperty("is_valid", out var v) && v.GetBoolean();
                long expiresAt = data.TryGetProperty("expires_at", out var e) && e.TryGetInt64(out var ev) ? ev : 0;

                return new TokenInfo(valido, expiresAt > 0 ? DateTimeOffset.FromUnixTimeSeconds(expiresAt) : null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("💥 Erro ao consultar validade do token do Instagram: {msg}", ex.Message);
                return null;
            }
        }

        private async Task<string?> TrocarToken(string token, string appId, string appSecret, CancellationToken ct)
        {
            try
            {
                var client = _httpClientFactory.CreateClient("InstagramAPI");
                string url = $"{GraphBase}oauth/access_token?grant_type=fb_exchange_token" +
                             $"&client_id={Uri.EscapeDataString(appId)}" +
                             $"&client_secret={Uri.EscapeDataString(appSecret)}" +
                             $"&fb_exchange_token={Uri.EscapeDataString(token)}";

                var response = await client.GetAsync(url, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (!response.IsSuccessStatusCode)
                {
                    // Corpo de erro não contém o token, pode logar.
                    _logger.LogError("❌ fb_exchange_token falhou: HTTP {status} - {body}", (int)response.StatusCode, body);
                    return null;
                }

                // Corpo de sucesso contém o token novo — nunca logar.
                using var doc = JsonDocument.Parse(body);
                return doc.RootElement.TryGetProperty("access_token", out var t) ? t.GetString() : null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("💥 Erro ao renovar token do Instagram: {msg}", ex.Message);
                return null;
            }
        }

        private record TokenInfo(bool Valido, DateTimeOffset? ExpiraEm);
    }

    /// <summary>
    /// Persistência do token renovado em Data/Instagram/instagram_token.json (git-ignored).
    /// Guarda o hash do token do appsettings.json de onde ele foi derivado: se alguém trocar o token
    /// manualmente no appsettings depois, o hash não bate e o token do appsettings volta a valer.
    /// </summary>
    public static class InstagramTokenStore
    {
        private static string Caminho => Path.Combine(AppContext.BaseDirectory, "Data", "Instagram", "instagram_token.json");

        public static string ResolverTokenInicial(string tokenConfig, ILogger logger)
        {
            try
            {
                if (!File.Exists(Caminho)) return tokenConfig;

                var salvo = JsonSerializer.Deserialize<TokenSalvo>(File.ReadAllText(Caminho));
                if (salvo == null || string.IsNullOrWhiteSpace(salvo.Token)) return tokenConfig;

                if (salvo.OrigemConfigHash != Hash(tokenConfig))
                {
                    logger.LogInformation("🔑 Token do appsettings.json mudou desde a última renovação — usando o token do appsettings.");
                    return tokenConfig;
                }

                logger.LogInformation("🔑 Usando token renovado automaticamente em {data:dd/MM/yyyy}.", salvo.RenovadoEm.LocalDateTime);
                return salvo.Token;
            }
            catch (Exception ex)
            {
                logger.LogWarning("⚠️ Falha ao ler token renovado ({msg}) — usando o token do appsettings.", ex.Message);
                return tokenConfig;
            }
        }

        public static void Salvar(string token, DateTimeOffset? expiraEm, string tokenConfigOriginal, ILogger logger)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Caminho)!);

                var salvo = new TokenSalvo
                {
                    Token = token,
                    ExpiraEm = expiraEm,
                    RenovadoEm = DateTimeOffset.Now,
                    OrigemConfigHash = Hash(tokenConfigOriginal)
                };

                string tmp = Caminho + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(salvo, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, Caminho, overwrite: true);
            }
            catch (Exception ex)
            {
                logger.LogError("💥 Token renovado mas NÃO persistido ({msg}) — vale até o próximo restart do serviço.", ex.Message);
            }
        }

        private static string Hash(string valor) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(valor ?? "")));

        private class TokenSalvo
        {
            public string Token { get; set; } = "";
            public DateTimeOffset? ExpiraEm { get; set; }
            public DateTimeOffset RenovadoEm { get; set; }
            public string OrigemConfigHash { get; set; } = "";
        }
    }
}
