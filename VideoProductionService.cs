using FFMpegCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace SocialMediaAdmin
{
    public class VideoProductionService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<SocialMediaWorker> _logger;

        private readonly IHttpClientFactory _httpClientFactory;

        private readonly IConfigurationSection _sapinhoSection;
        private readonly IConfigurationSection _elevenLabsSection;

        private readonly string _tempFolder;
        private readonly string _musicFolder;

        public ElevenLabsConfig _elevenLabsConfig;

        public VideoProductionService(IConfiguration configuration, IHttpClientFactory httpClientFactory, ILogger<SocialMediaWorker> logger)
        {
            try
            {
                _configuration = configuration;
                _logger = logger;
                _httpClientFactory = httpClientFactory;

                _sapinhoSection = _configuration.GetSection("SapinhosPrint");
                _elevenLabsSection = _configuration.GetSection("SapinhosPrint:ElevenLabsConfig");

                _elevenLabsConfig = _elevenLabsSection.Get<ElevenLabsConfig>() ?? new ElevenLabsConfig();

                _tempFolder = _sapinhoSection.GetValue<string>("TempFolder") ?? string.Empty;
                _musicFolder = _sapinhoSection.GetValue<string>("MusicFolder") ?? string.Empty;

                if (!Directory.Exists(_tempFolder))
                {
                    Directory.CreateDirectory(_tempFolder);
                }

                if (!Directory.Exists(_musicFolder))
                {
                    Directory.CreateDirectory(_musicFolder);
                }
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "Erro ao inicializar VideoProductionService");
                throw;
            }
        }

        public async Task<string> GerarNarracaoAsync(string texto)
        {
            _logger.LogInformation("Iniciando geração de narração para o texto: {Texto}", texto);

            string finalText = Regex.Replace(texto, @"#\w+", "").Trim();
            finalText = Regex.Replace(finalText, @"\s+", " ");
            finalText = finalText.Replace("Penápolis-SP", "Penápolis");

            if (string.IsNullOrWhiteSpace(finalText))
            {
                _logger.LogWarning("Texto para narração está vazio."); 
                return null;
            }

            try
            {
                var client = _httpClientFactory.CreateClient();
                client.DefaultRequestHeaders.Add("xi-api-key", _elevenLabsConfig.ElevenLabsKey);

                var request = new
                {
                    text = finalText,
                    model_id = "eleven_multilingual_v2",
                    voice_settings = new { stability = 0.5, similarity_boost = 0.75 }
                };

                var response = await client.PostAsJsonAsync($"https://api.elevenlabs.io/v1/text-to-speech/{_elevenLabsConfig.ElevenLabsVoiceId}", request);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError("Erro ao gerar narração: {StatusCode} - {ReasonPhrase}", response.StatusCode, response.ReasonPhrase);
                    return null;
                }

                string audioPath = Path.Combine(_tempFolder, $"audio_{DateTime.Now.Ticks}.mp3");
                var audioBytes = await response.Content.ReadAsByteArrayAsync();
                await File.WriteAllBytesAsync(audioPath, audioBytes);

                _logger.LogInformation("Narração gerada com sucesso: {AudioPath}", audioPath);

                return audioPath;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exceção ao gerar narração");
                return null;
            }
        }

        public async Task<string> CrateVideoSlide(string search, List<MediaFileInfo> items)
        {
            string tempFolder = _sapinhoSection["TempFolder"] ?? string.Empty;
            string nodeUrl = _sapinhoSection["NodeUrl"];
            string audioPath = string.Empty;

            if (string.IsNullOrEmpty(search))
            {
                audioPath = tempFolder + "defaultVoice.mp3";
            }
            else
            {
                audioPath = await GerarNarracaoAsync(items[0].Voice);
            }

            if (string.IsNullOrEmpty(audioPath))
            {
                _logger.LogWarning("⚠️ Falha ao gerar narração, usando áudio padrão.");
                audioPath = tempFolder + "defaultVoice.mp3";
            }

            List<string> urls = items.Select(i => $"{nodeUrl}media/{i.FileId}/{i.Name}").ToList();
            List<string> caminhosLocais = await DownloadImagensParaLocal(urls);

            return await CriarVideoSlideshowAsync(caminhosLocais, audioPath);
        }

        public async Task<string> CriarVideoSlideshowAsync(List<string> caminhosFotos, string caminhoAudio)
        {
            _logger.LogInformation("🎬 Iniciando criação de vídeo slideshow com {FotoCount} fotos e áudio em {AudioPath}", caminhosFotos.Count, caminhoAudio);

            if (caminhosFotos == null || caminhosFotos.Count == 0)
            {
                _logger.LogWarning("⚠️ Nenhuma foto fornecida.");
                return null;
            }

            if (string.IsNullOrWhiteSpace(caminhoAudio) || !File.Exists(caminhoAudio))
            {
                _logger.LogWarning("⚠️ Áudio inválido.");
                return null;
            }

            try
            {
                string musicaFundo = SortearMusicaFundo();
                string videoOutput = Path.Combine(_tempFolder, $"final_sapinho_{DateTime.Now.Ticks}.mp4");

                var audioAnalysis = await FFProbe.AnalyseAsync(caminhoAudio);
                double duracaoTotal = audioAnalysis.Duration.TotalSeconds;
                var culture = System.Globalization.CultureInfo.InvariantCulture;

                string dValue = (duracaoTotal / caminhosFotos.Count * 25).ToString("0.00", culture);
                string duracaoStr = duracaoTotal.ToString("0.00", culture);

                var arguments = FFMpegArguments.FromFileInput(caminhosFotos[0]);
                for (int i = 1; i < caminhosFotos.Count; i++)
                {
                    arguments.AddFileInput(caminhosFotos[i]);
                }
                arguments.AddFileInput(caminhoAudio);

                bool temMusica = !string.IsNullOrEmpty(musicaFundo) && File.Exists(musicaFundo);
                if (temMusica)
                {
                    arguments.AddFileInput(musicaFundo);
                }

                int qtdFotos = caminhosFotos.Count;
                int idxNarracao = qtdFotos;
                int idxMusica = idxNarracao + 1;

                string videoParts = "";
                for (int i = 0; i < qtdFotos; i++)
                {
                    videoParts += string.Format(culture,
                        "[{0}:v]scale=1080:1920:force_original_aspect_ratio=decrease,pad=1080:1920:(ow-iw)/2:(oh-ih)/2,setsar=1:1," +
                        "zoompan=z='if(lte(zoom,1.0),1.5,zoom-0.0015)':d={1}:s=1080x1920[v{0}];",
                        i, dValue);
                }

                string concatVideos = "";
                for (int i = 0; i < qtdFotos; i++) concatVideos += $"[v{i}]";
                concatVideos += $"concat=n={qtdFotos}:v=1:a=0[v_final];";

                string audioMix;
                if (temMusica)
                {
                    audioMix = string.Format(culture, "[{0}:a]volume=1.0[a1];[{1}:a]volume=0.1[a2];[a1][a2]amix=inputs=2:duration=first[outa]", idxNarracao, idxMusica);
                }
                else
                {
                    audioMix = string.Format(culture, "[{0}:a]volume=1.0[outa]", idxNarracao);
                }

                string filterCompleto = videoParts + concatVideos + audioMix;

                await arguments
                    .OutputToFile(videoOutput, overwrite: true, options => options
                        .WithVideoCodec(FFMpegCore.Enums.VideoCodec.LibX264)
                        .WithAudioCodec(FFMpegCore.Enums.AudioCodec.LibMp3Lame)
                        .WithConstantRateFactor(21)
                        .WithCustomArgument($"-filter_complex \"{filterCompleto}\" -map \"[v_final]\" -map \"[outa]\" -t {duracaoStr}"))
                    .ProcessAsynchronously();

                _logger.LogInformation("✅ Vídeo slideshow criado com sucesso: {VideoPath}", videoOutput);
                return videoOutput;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "💥 Erro ao criar vídeo slideshow");
                throw;
            }
        }

        private async Task<List<string>> DownloadImagensParaLocal(List<string> urls)
        {
            var client = _httpClientFactory.CreateClient();
            var caminhosLocais = new List<string>();
            string tempFolder = _sapinhoSection["TempFolder"] ?? string.Empty;

            var tarefas = urls.Select(async url =>
            {
                try
                {
                    var response = await client.GetAsync(url);
                    if (response.IsSuccessStatusCode)
                    {
                        string fileName = $"img_{Guid.NewGuid()}.jpg";
                        string fullPath = Path.Combine(tempFolder, fileName);

                        var bytes = await response.Content.ReadAsByteArrayAsync();
                        await File.WriteAllBytesAsync(fullPath, bytes);

                        lock (caminhosLocais)
                        {
                            caminhosLocais.Add(fullPath);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError("💥 Falha ao baixar imagem para o vídeo: {url} - {msg}", url, ex.Message);
                }
            });

            await Task.WhenAll(tarefas);
            return caminhosLocais;
        }

        private string SortearMusicaFundo()
        {
            var arquivos = Directory.GetFiles(_musicFolder, "*.mp3");

            if (arquivos.Length == 0)
            {
                return null;
            }

            return arquivos[new Random().Next(arquivos.Length)];
        }
    }

    public class ElevenLabsConfig
    {
        public string ElevenLabsKey { get; set; }
        public string ElevenLabsVoiceId { get; set; }
    }
}
