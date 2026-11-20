using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Text;
using System.Text.Json;

namespace SocialMediaAdmin
{
    public class GemmaService
    {
        private readonly IConfiguration _configuration;
        private readonly HttpClient _httpClient;
        private readonly ILogger _logger;
        private readonly IConfigurationSection _sapinhoSection;
        private readonly TrendingLookupService _trendingLookupService;

        private string OllamaUrl;

        public GemmaService(IConfiguration configuration, IHttpClientFactory httpClientFactory, ILogger<SocialMediaWorker> logger, TrendingLookupService trendingLookupService)
        {
            _configuration = configuration;
            _sapinhoSection = _configuration.GetSection("SapinhosPrint");
            _logger = logger;
            _trendingLookupService = trendingLookupService;

            _httpClient = httpClientFactory.CreateClient();
            _httpClient.Timeout = TimeSpan.FromMinutes(2);

            OllamaUrl = _sapinhoSection["OllamaUrl"] ?? "http://localhost:11434/api/generate";
        }

        public async Task<string> GerarLegenda(string search, bool isCarousel = false)
        {
            const string defaultLegenda = "Olha que incrível esse modelo! 🐸 Ele faz parte do nosso catálogo técnico e pode ser produzido sob encomenda especialmente para você. Curtiu? Comenta aqui qual outro personagem você gostaria de ver! #sapinhosprint #impressao3d #penapolis";
            const string exemplosEngajamentoFallback = "naruto, dragon ball, gatos";

            if (string.IsNullOrEmpty(search)) return defaultLegenda;

            var exemplosTrend = await _trendingLookupService.ObterExemplosAleatoriosAsync(3);
            string exemplosEngajamento = exemplosTrend.Count > 0 ? string.Join(", ", exemplosTrend) : exemplosEngajamentoFallback;

            var prompt = $@"
    CONTEXTO DE SEGURANÇA E NICHO:
    - Você é um Especialista em Social Media para a 'Sapinhos Print'.
    - O conteúdo é estritamente sobre CULTURA GEEK, ANIMES, FILMES e DECORAÇÃO.
    - Termos de fantasia ou nomes de personagens são seguros.

    CONTEXTO DO NEGÓCIO:
    - IMPORTANTE: Não diga que a peça 'está saindo'. 
    - As fotos são modelos da nossa base técnica que PODEMOS fabricar sob encomenda.
    - LOGÍSTICA: Foco em Penápolis-SP e região. Não enviamos para todo o Brasil.
    
    OBJETIVO: Criar uma legenda para o tema: '{search}'.
    {(isCarousel ? "Inclua uma frase incentivando a deslizar o carrossel." : "")}

    DIRETRIZES DE COPYWRITING:
    1. GANCHO: Conecte o tema '{search}' ao desejo de personalização.
    2. CONCEITO: Deixe claro que este design está disponível para produção personalizada.
    3. ENGAJAMENTO: Peça para comentarem outros temas (ex: {exemplosEngajamento}).
    4. CTA: Chamar na DM para consultar disponibilidade e retirada na região.
    
    RESTRIÇÃO DE HASHTAGS:
    - Use APENAS MINÚSCULO e SEM ACENTO. 
    - Obrigatórias: #sapinhosprint #impressao3d #penapolis.
    - Adicione hashtags do tema em minúsculo e sem acento.

    Responda APENAS com o texto da legenda final.";

            var requestBody = new
            {
                model = "gemma-4-E2B",
                prompt = prompt,
                stream = false,
                options = new
                {
                    temperature = 0.7,
                    num_predict = 1000
                }
            };

            try
            {
                var json = JsonSerializer.Serialize(requestBody);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await _httpClient.PostAsync(OllamaUrl, content);

                if (!response.IsSuccessStatusCode)
                {
                    var errorDetails = await response.Content.ReadAsStringAsync();
                    _logger.LogError(errorDetails);
                    return defaultLegenda;
                }

                var jsonResponse = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(jsonResponse);

                string textoGerado = doc.RootElement.GetProperty("response").GetString() ?? "";

                return string.IsNullOrWhiteSpace(textoGerado) ? defaultLegenda : textoGerado.Trim();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Falha ao gerar legenda com Ollama");
                return defaultLegenda;
            }
        }

        public async Task<string> GetRoteiroVoz(string search, bool voiceEnabled)
        {
            if (!voiceEnabled) return "";

            const string defaultVoz = "Confira os detalhes impressionantes deste design que acabamos de preparar! Aqui na Sapinhos Print, nós fabricamos este e muitos outros modelos sob encomenda especialmente para você. Se você busca qualidade e exclusividade para sua coleção, mande uma mensagem agora no Direct. Atendemos Penápolis e toda a região!";

            if (string.IsNullOrEmpty(search)) return defaultVoz;

            var prompt = $@"
    [INSTRUÇÃO CRÍTICA]: 
    - Atue como narrador profissional para a 'Sapinhos Print'.
    - Tema: '{search}'.
    - Proibido usar emojis, hashtags, aspas ou asteriscos.
    - Máximo 25 palavras.

    CONTEXTO DO NEGÓCIO:
    - Fabricação sob encomenda em Penápolis e região.
    - Foco em precisão técnica e exclusividade.

    ESCOLHA UMA ABORDAGEM:
    - Detalhe: Destaque a fidelidade do design.
    - Setup: Como ele transforma o ambiente.
    - Ação: Transformar ideias em realidade.

    SAÍDA: 
    Retorne APENAS o texto da fala, pronto para leitura, sem introduções ou explicações.";

            var requestBody = new
            {
                model = "gemma-4-E2B",
                prompt = prompt,
                stream = false,
                options = new
                {
                    temperature = 0.6,
                    num_predict = 100
                }
            };

            try
            {
                var json = JsonSerializer.Serialize(requestBody);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await _httpClient.PostAsync(OllamaUrl, content);

                if (!response.IsSuccessStatusCode) return defaultVoz;

                var jsonResponse = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(jsonResponse);

                string roteiroGerado = doc.RootElement.GetProperty("response").GetString() ?? "";

                return LimparTextoParaVoz(roteiroGerado, defaultVoz);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Falha ao gerar roteiro de voz com Ollama");
                return defaultVoz;
            }
        }

        private string LimparTextoParaVoz(string texto, string fallback)
        {
            if (string.IsNullOrWhiteSpace(texto)) return fallback;

            string limpo = texto.Replace("\"", "").Replace("*", "").Trim();

            return limpo;
        }

        public async Task<List<string>> ExpandirTermosBusca(string searchTerm)
        {
            if (string.IsNullOrWhiteSpace(searchTerm)) return new List<string>();

            var prompt = $@"
## FUNÇÃO
Você é o interpretador de intenções e entidades do catálogo da Sapinhos Print (loja de colecionáveis e impressão 3D).

## TAREFA
Leia o termo de busca abaixo e expanda-o em palavras-chave que correspondam a personagens, franquias, títulos de cultura pop ou objetos específicos do catálogo.

## DIRETRIZES DE MAPEAMENTO SEMÂNTICO
- Traduza descrições físicas ou vagas para nomes reais de personagens ou franquias conhecidas.
- Quebre termos complexos e inclua variações de nomes.
- Se o usuário pedir múltiplos personagens ou crossovers, retorne o nome de todos eles.
- REGRA CRÍTICA: retorne SOMENTE nomes próprios específicos (nome do personagem, nome exato da franquia/título, ou apelidos diretos desse personagem/franquia).
- PROIBIDO incluir: gêneros (anime, manhwa, webtoon, fantasia, ficção científica), categorias de produto (colecionável, figura de ação, impressão 3d, hunter, estatueta), ou palavras descritivas soltas (magia, elfos, aventura, guerreiro, espada, poder). Se a palavra também descreveria centenas de outros personagens diferentes, NÃO a inclua.

Exemplos de transformações esperadas:
- ""lutadora de cabelo azul do lol"" -> [""jinx"", ""league of legends"", ""lol""]
- ""moca de cabelo rosa de spy x family"" -> [""anya"", ""spy family""]
- ""goku contra vegeta"" -> [""goku"", ""vegeta"", ""dragon ball"", ""dragonball""]
- ""frieren"" -> [""frieren"", ""sousou no frieren"", ""frieren beyond journey's end""] (NÃO incluir ""fantasia"", ""magia"", ""elfa"", ""aventura"")

## FORMATO DE SAÍDA OBRIGATÓRIO
Responda APENAS com um array JSON plano de strings. Sem markdown, sem comentários, sem texto antes ou depois.

## BUSCA
""{searchTerm}""";

            var requestBody = new
            {
                model = "gemma-4-E4B",
                prompt = prompt,
                stream = false,
                format = new { type = "array", items = new { type = "string" } },
                options = new
                {
                    temperature = 0.1,
                    num_predict = 300
                }
            };

            try
            {
                var json = JsonSerializer.Serialize(requestBody);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await _httpClient.PostAsync(OllamaUrl, content);

                if (!response.IsSuccessStatusCode)
                {
                    var errorDetails = await response.Content.ReadAsStringAsync();
                    _logger.LogWarning("⚠️ Falha ao expandir termos de busca via Ollama: {msg}", errorDetails);
                    return new List<string>();
                }

                var jsonResponse = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(jsonResponse);

                string textoGerado = doc.RootElement.GetProperty("response").GetString() ?? "";
                if (string.IsNullOrWhiteSpace(textoGerado)) return new List<string>();

                textoGerado = textoGerado.Replace("```json", "").Replace("```", "").Trim();

                var termos = JsonSerializer.Deserialize<List<string>>(textoGerado);
                return termos ?? new List<string>();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "⚠️ Falha ao expandir/parsear termos de busca via Ollama");
                return new List<string>();
            }
        }

        public async Task<float[]?> GerarEmbedding(string texto)
        {
            if (string.IsNullOrWhiteSpace(texto)) return null;

            var requestBody = new
            {
                model = "nomic-embed-text",
                prompt = texto
            };

            try
            {
                string embeddingsUrl = new Uri(new Uri(OllamaUrl), "/api/embeddings").ToString();

                var json = JsonSerializer.Serialize(requestBody);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await _httpClient.PostAsync(embeddingsUrl, content);

                if (!response.IsSuccessStatusCode)
                {
                    var errorDetails = await response.Content.ReadAsStringAsync();
                    _logger.LogWarning("⚠️ Falha ao gerar embedding via Ollama: {msg}", errorDetails);
                    return null;
                }

                var jsonResponse = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(jsonResponse);

                if (!doc.RootElement.TryGetProperty("embedding", out var embeddingElement)) return null;

                return embeddingElement.EnumerateArray().Select(e => e.GetSingle()).ToArray();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "⚠️ Falha ao gerar/parsear embedding via Ollama");
                return null;
            }
        }
    }
}
