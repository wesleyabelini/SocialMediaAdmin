using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SocialMediaAdmin
{
    /// <summary>
    /// Gate de qualidade visual (composição/enquadramento apresentável pra Instagram — não
    /// confundir com o gate de segurança do CatalogIndexService, que é sobre conteúdo impróprio).
    ///
    /// Carrega o snapshot sincronizado de qualidade_registry.json no startup (mesmo padrão do
    /// safety_registry.json em CatalogIndexService — precisa reiniciar o serviço pra ver dados
    /// novos sincronizados). Quando uma imagem candidata ainda não está nesse snapshot, invoca
    /// a MESMA lógica de classificação Python (pipeline/qualidade_visual.py, repo irmão na mesma
    /// máquina) via subprocesso — nunca uma reimplementação em C#, pra nunca haver dois critérios
    /// divergentes entre esta camada e a etapa em lote do pipeline.
    /// </summary>
    public class QualidadeRegistryService
    {
        private static readonly TimeSpan TimeoutSubprocesso = TimeSpan.FromSeconds(60);

        private readonly ILogger<SocialMediaWorker> _logger;
        private readonly IConfiguration _configuration;
        private readonly HashSet<string> _aprovadoSet;
        private readonly HashSet<string> _reprovadoSet;
        private readonly ConcurrentDictionary<string, bool> _cacheSessao = new();

        public QualidadeRegistryService(ILogger<SocialMediaWorker> logger, IConfiguration configuration)
        {
            _logger = logger;
            _configuration = configuration;

            string caminho = Path.Combine(AppContext.BaseDirectory, "Data", "Catalog", "qualidade_registry.json");
            var registry = LoadJson(caminho);

            _aprovadoSet = new HashSet<string>(registry?.Aprovado ?? new());
            _reprovadoSet = new HashSet<string>((registry?.Reprovado ?? new()).Select(r => r.Id));

            _logger.LogInformation("🖼️ QualidadeRegistryService carregado: {aprovados} aprovadas, {reprovadas} reprovadas.", _aprovadoSet.Count, _reprovadoSet.Count);
        }

        private QualidadeRegistry? LoadJson(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    _logger.LogWarning("⚠️ qualidade_registry.json não encontrado em {path} — todo candidato será checado sob demanda até a próxima sincronização.", path);
                    return null;
                }

                string json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<QualidadeRegistry>(json);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Falha ao carregar qualidade_registry.json: {path}", path);
                return null;
            }
        }

        /// <summary>true/false se já avaliado no snapshot sincronizado, null se ainda não avaliado.</summary>
        public bool? IsAprovado(string fileId)
        {
            if (_aprovadoSet.Contains(fileId)) return true;
            if (_reprovadoSet.Contains(fileId)) return false;
            return null;
        }

        /// <summary>
        /// Retorna se a imagem está aprovada, checando sob demanda (via subprocesso Python) quando
        /// ainda não estiver no snapshot sincronizado nem no cache desta sessão. Nunca lança —
        /// qualquer falha (timeout, processo, parse) é logada e tratada como reprovada, o chamador
        /// simplesmente tenta outro candidato.
        /// </summary>
        public async Task<bool> AprovadoOuChecarAsync(string fileId)
        {
            var jaAvaliado = IsAprovado(fileId);
            if (jaAvaliado.HasValue) return jaAvaliado.Value;

            if (_cacheSessao.TryGetValue(fileId, out bool cacheado)) return cacheado;

            bool resultado = await CheckOneViaPython(fileId);
            _cacheSessao[fileId] = resultado;
            return resultado;
        }

        private async Task<bool> CheckOneViaPython(string fileId)
        {
            var sapinhoSection = _configuration.GetSection("SapinhosPrint");
            string pythonExePath = sapinhoSection["PythonExePath"] ?? "";
            string catalogRepoPath = sapinhoSection["CatalogRepoPath"] ?? "";

            if (string.IsNullOrWhiteSpace(pythonExePath) || string.IsNullOrWhiteSpace(catalogRepoPath))
            {
                _logger.LogWarning("⚠️ PythonExePath/CatalogRepoPath não configurados — não é possível checar qualidade de {id} sob demanda.", fileId);
                return false;
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = pythonExePath,
                    WorkingDirectory = catalogRepoPath,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("-m");
                psi.ArgumentList.Add("pipeline.qualidade_visual");
                psi.ArgumentList.Add("--check-one");
                psi.ArgumentList.Add(fileId);

                using var process = Process.Start(psi);
                if (process == null)
                {
                    _logger.LogWarning("⚠️ Não foi possível iniciar o subprocesso Python pra checar {id}.", fileId);
                    return false;
                }

                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                var stderrTask = process.StandardError.ReadToEndAsync();
                using var cts = new CancellationTokenSource(TimeoutSubprocesso);

                try
                {
                    await process.WaitForExitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    _logger.LogWarning("⚠️ Timeout ({timeout}s) checando qualidade de {id} — encerrando subprocesso.", TimeoutSubprocesso.TotalSeconds, fileId);
                    TryKill(process);
                    return false;
                }

                string stdout = (await stdoutTask).Trim();
                string stderr = (await stderrTask).Trim();

                if (process.ExitCode != 0 || stdout != "OK")
                {
                    _logger.LogWarning("⚠️ Checagem de qualidade sob demanda falhou pra {id} (exit={exit}, stdout='{stdout}'). Stderr: {stderr}", fileId, process.ExitCode, stdout, stderr);
                    return false;
                }

                // O subprocesso Python grava em QUALIDADE_PENDENTES_DIR (pipeline/config.py, hoje fixo
                // pro path de produção D:\Services\SocialMediaAdmin\...). Em produção AppContext.BaseDirectory
                // já É essa pasta, então o default abaixo bate sozinho; QualidadePendentesDir só existe
                // pra permitir apontar pra outro lugar ao testar a partir do checkout de dev.
                string pendentesDir = sapinhoSection["QualidadePendentesDir"];
                if (string.IsNullOrWhiteSpace(pendentesDir))
                {
                    pendentesDir = Path.Combine(AppContext.BaseDirectory, "Data", "Pending", "qualidade_pendentes");
                }
                string destino = Path.Combine(pendentesDir, $"{fileId}.json");

                if (!File.Exists(destino))
                {
                    _logger.LogWarning("⚠️ Subprocesso reportou OK pra {id} mas {destino} não existe.", fileId, destino);
                    return false;
                }

                var resultado = JsonSerializer.Deserialize<QualidadeResultado>(File.ReadAllText(destino));
                return resultado?.Aprovado ?? false;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Erro ao checar qualidade de {id} via subprocesso Python.", fileId);
                return false;
            }
        }

        private void TryKill(Process process)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "⚠️ Falha ao encerrar subprocesso Python travado.");
            }
        }
    }

    public class QualidadeRegistry
    {
        [JsonPropertyName("aprovado")]
        public List<string> Aprovado { get; set; } = new();

        [JsonPropertyName("reprovado")]
        public List<QualidadeReprovadoEntry> Reprovado { get; set; } = new();
    }

    public class QualidadeReprovadoEntry
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("motivo")]
        public string? Motivo { get; set; }

        [JsonPropertyName("descricao")]
        public string? Descricao { get; set; }
    }

    public class QualidadeResultado
    {
        [JsonPropertyName("aprovado")]
        public bool Aprovado { get; set; }

        [JsonPropertyName("motivo")]
        public string? Motivo { get; set; }

        [JsonPropertyName("descricao")]
        public string? Descricao { get; set; }
    }
}
