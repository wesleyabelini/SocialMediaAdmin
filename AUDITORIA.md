# AUDITORIA.md

Lista viva de falhas, riscos e melhorias encontradas em revisão de código no `SocialMediaAdmin`. Não é um changelog — quando algo daqui for corrigido ou reavaliado, atualize a entrada em vez de só apagar (mesma convenção usada no `AUDITORIA.md` do `sapinhos_print_catalog`).

Última revisão: 2026-12-08 (itens 1–3 atualizados, item 17 novo; renovação automática do token e modo `Dormindo`). Revisão anterior: 2026-07-23, após a remoção do TikTok, a migração da seleção de mídia para busca local, e uma leitura cruzada do repositório `sapinhos_print_catalog` (Node) de onde `Data/Catalog/` é copiado.

## 🔴 Críticos

### 1. Story sem mídia derruba o worker inteiro
**[Program.cs:141-147](Program.cs#L141-L147)**

```csharp
if(midiasStory == null || midiasStory.Count == 0)
{
    _logger.LogWarning("⚠️ Nenhuma mídia encontrada para o story agendado...");
}

string legendaStory = await _gemmaService.GerarLegenda(planoHoje.Stories.Search, false);
midiasStory[0].Caption = legendaStory;
```

O aviso é logado, mas a execução continua e indexa `midiasStory[0]` mesmo com a lista vazia. Isso lança `ArgumentOutOfRangeException` **fora de qualquer `try/catch`**, dentro do loop principal do `BackgroundService`. Como `ExecuteAsync` não está protegido, a exceção sobe, o host derruba o worker e ele para de postar completamente até alguém reiniciar o serviço manualmente — sem log de causa clara além do stack trace genérico do host.

Cenário que dispara: `LocalMediaSearchService.BuscarMidiaLocal` não encontra nenhuma imagem válida pro termo do Story agendado (índice sem match seguro, ou Node fora do ar pra confirmar o `mimeType`).

**Sugestão:** trocar o aviso por um `continue`/`return` que pula a postagem daquele horário, igual já é feito no bloco de Feeds (item 2 também precisa de ajuste, ver abaixo).

**Status (2026-12-08): ✅ corrigido** (junto com a ligação `trending`/`upcoming`, 2026-08-28) — sem mídia, o Story agora é pulado com `LogWarning` e o loop segue.

### 2. Feed sem mídia para o worker inteiro (não só pula o post)
**[Program.cs:162-166](Program.cs#L162-L166)**

```csharp
if(midiasStory == null || midiasStory.Count == 0)
{
    _logger.LogWarning("⚠️ Nenhuma mídia encontrada para o feed agendado...");
    break;
}
```

Esse `break` está dentro do `while (!stoppingToken.IsCancellationRequested)` — ou seja, sai do loop de polling **inteiro**, não só pula a postagem daquele minuto. Um único horário sem mídia disponível encerra o `ExecuteAsync` e, com isso, o worker para de checar qualquer agendamento futuro (Stories e Feeds de todos os outros dias) até reiniciar o serviço manualmente.

**Sugestão:** trocar `break` por `continue` (ou simplesmente não fazer nada e deixar o fluxo pular o resto do bloco), preservando o loop de polling.

**Status (2026-12-08): ✅ corrigido** (2026-08-28) — o `break` foi removido; o Feed sem mídia é pulado com `LogWarning` e o loop de polling continua.

### 3. Token de longa duração do Instagram sem renovação
**[Instagram.cs](Instagram.cs)** (arquivo inteiro)

Diferente do antigo `TikTok.cs` (que tinha `RefreshTikTokToken` + `ExpireTime` + checagem periódica no worker), `Instagram.cs` não tem nenhum mecanismo de renovação de token. Tokens de usuário de longa duração da Graph API expiram (tipicamente ~60 dias) e precisam ser trocados por um novo via `GET /oauth/access_token?grant_type=fb_exchange_token...` antes de vencer. Sem isso, todas as publicações começam a falhar silenciosamente (só aparece como erro nos logs) até alguém perceber e gerar um token novo manualmente.

**Sugestão:** implementar renovação periódica (ou, no mínimo, alertar quando `PublishMediaContainer`/`Create*Item` começarem a retornar erro de autenticação consistentemente).

**Status (2026-12-08, 2ª atualização): ✅ corrigido.** O token configurado é de usuário de ~60 dias. O novo `InstagramTokenService` (`BackgroundService`) checa a validade via `/debug_token` a cada 12h e, faltando ≤ 10 dias, renova via `fb_exchange_token` (`InstagramConfig:AppId`/`AppSecret`, lidos ao vivo). O token renovado vai pra `Data/Instagram/instagram_token.json` (git-ignored), nunca pro `appsettings.json`; se o token do `appsettings.json` for trocado manualmente depois, ele volta a valer (o arquivo guarda o hash do token de origem). Se a renovação falhar ou não estender a validade, `LogCritical` com a data-limite pra renovação manual. Continua rodando com `Dormindo = true`.

Histórico — **1ª atualização (2026-12-08): 🟡 parcialmente mitigado — alerta sim, renovação não.** Na prática a falha era pior que "só aparece nos logs": todos os `Create*Item` e o `CreateCarouselContainer` retornavam `""` em resposta não-sucesso **sem logar o corpo**, então um token vencido não deixava rastro nenhum. Agora todas as chamadas à Graph API (criação de container, polling de status, `WaitVideoProcessing`, `media_publish`) passam por `LogErroGraph`, que loga o corpo do erro e, para `code 190` (OAuthException), emite um `LogCritical` próprio ("🔑 TOKEN DO INSTAGRAM INVÁLIDO OU EXPIRADO"). Pendente: verificar no Access Token Debugger da Meta se o token configurado é de Página ("Expires: Never" — nesse caso não há o que renovar) ou de usuário de ~60 dias (aí a renovação via `fb_exchange_token` precisa de `AppId`/`AppSecret` em config e de persistir o token novo, já que `Instagram` lê o token só no construtor).

### 17. Feed com 1 imagem publicava em dobro
**[Program.cs](Program.cs)** — bloco de Feeds do `SocialMediaWorker.ExecuteAsync`

O bloco tinha dois `if` independentes: `if (midiasStory.Count == 1) PublishFeedImage(...)` e, logo em seguida, `if (IsVideo) PublishReels(...) else PublishFeedImages(...)`. Com 1 mídia, os dois rodavam:
- `IsVideo: false` → publicava a imagem e depois tentava um carrossel de 1 item (a Graph API exige 2–10 filhos, então falhava — em silêncio, ver item 3).
- `IsVideo: true` → publicava **um post de imagem e um Reels**, dois posts no mesmo horário.

Também acontecia com feeds de várias imagens em que só 1 candidata passou pelos filtros (NSFW, qualidade, mimetype).

**Status (2026-12-08): ✅ corrigido** — os três formatos viraram `if (IsVideo) / else if (Count == 1) / else`, mutuamente exclusivos.

## 🟠 Confiabilidade / comportamento

### 4. Mesma imagem pode repetir dentro de um carrossel/feed
**[LocalMediaSearchService.cs:52-83](LocalMediaSearchService.cs#L52-L83)**

O loop `for (int j = 0; j < count; j++)` sorteia candidatos independentemente a cada iteração — não há controle de quais `fileId` já foram escolhidos nas iterações anteriores do mesmo post. Num feed com `Image: 3`, é possível (embora não garantido) que a mesma foto apareça duas vezes no mesmo carrossel.

**Sugestão:** manter um `HashSet<string>` de `fileId`s já usados nesse `BuscarMidiaLocal` e excluí-los do sorteio.

### 5. Polling duplicado para Reels
**[Instagram.cs:68-90](Instagram.cs#L68-L90)** (`PublishReels`) + **[Instagram.cs:245-271](Instagram.cs#L245-L271)** (`WaitVideoProcessing`) + **[Instagram.cs:289-363](Instagram.cs#L289-L363)** (`PublishMediaContainer`)

`PublishReels` chama `WaitVideoProcessing` (até 20 tentativas × 15s = ~5min) e, se `pronto == true`, chama `PublishMediaContainer`, que **também** faz seu próprio polling de status (até 12 tentativas × 5s = 1min) antes de publicar. Pra Reels, o status do vídeo acaba sendo checado duas vezes com lógicas praticamente idênticas e duplicadas.

**Sugestão:** unificar num único método de espera reutilizado por todos os fluxos (stories/feed/carrossel/reels), já que a lógica de poll por `status_code` é a mesma em todos.

### 6. Fallback silencioso pro catálogo inteiro quando a IA local falha
**[LocalMediaSearchService.cs:41](LocalMediaSearchService.cs#L41)**

```csharp
var finalSelectionKeys = chavesRelevantes.Count > 0 ? chavesRelevantes : _catalogIndexService.ChavesSeguras;
```

Esse é o mesmo comportamento que o `/api/random-story` do Node já tinha (fallback pra todas as chaves seguras do catálogo), então não é uma regressão — mas vale registrar: se o Ollama estiver fora do ar, ou a expansão de termos falhar, o post agendado passa a sortear uma imagem **aleatória de todo o catálogo**, sem relação nenhuma com o tema programado, e isso não gera nenhum alerta distinto de "funcionou normalmente".

**Sugestão:** logar em nível `Warning` (não só `Debug`/silencioso) quando cair nesse fallback total, pra dar visibilidade de que o conteúdo postado não é o pretendido.

### 7. Sem recuperação de horário de postagem perdido
**[Program.cs:113-227](Program.cs#L113-L227)**

O loop poll a cada 30s e compara `horaAtual` (formato `HH:mm`) contra os horários configurados. Se o serviço estiver parado, reiniciando, ou muito lento exatamente no minuto agendado, aquele post é perdido pro dia — não existe fila/catch-up pra horários que passaram enquanto o serviço estava indisponível.

**Sugestão:** não necessariamente crítico pra um caso de uso de poucos posts/dia, mas vale considerar checar "horários perdidos desde a última execução" na inicialização, se isso já causou posts pulados na prática.

### 8. Cancelamento não propagado nas chamadas de rede
**[Program.cs](Program.cs)** (todo o `ExecuteAsync`)

Nenhuma chamada HTTP (Node, Instagram, Ollama via `GemmaService`) recebe o `stoppingToken`. Num shutdown do Windows Service (deploy, restart), uma chamada em andamento (ex: os até 5 minutos de `WaitVideoProcessing`) não é cancelada — o host espera a operação terminar (ou até seu próprio timeout) antes de finalizar, atrasando o shutdown gracioso.

**Sugestão:** passar `stoppingToken` adiante nos métodos que aceitam `CancellationToken` (a maioria dos métodos de `HttpClient` aceita).

## 🟡 Inconsistências / qualidade de código

### 9. Versão da Graph API inconsistente
**[Instagram.cs:144](Instagram.cs#L144)** usa `v25.0`; todos os outros endpoints (`CreateFeedItem`, `CreateCarouselFeedItem`, `CreateVideoFeedItem`, `WaitVideoProcessing`, `CreateCarouselContainer`, `PublishMediaContainer`) usam `v20.0`. Não é necessariamente um bug hoje, mas duas versões de API coexistindo é um risco de comportamento divergente se uma delas for descontinuada.

**Sugestão:** padronizar numa única versão (a mais recente suportada) e testar todos os fluxos.

### 10. Condicional redundante em `CatalogIndexService`
**[CatalogIndexService.cs:130-132](CatalogIndexService.cs#L130-L132)**

```csharp
var chavesSeguras = keysToSearch.Where(k => _safeKeys.Contains(k)).ToList();
return chavesSeguras.Count > 0 ? chavesSeguras : new List<string>();
```

O ternário não muda nada — `chavesSeguras.Count > 0 ? chavesSeguras : new List<string>()` é equivalente a simplesmente `return chavesSeguras;` (uma lista vazia já é o próprio "else"). Só ruído de leitura.

### 11. `CreateCarouselContainer`/`PublishMediaContainer` sem try/catch próprio
**[Instagram.cs:273-287](Instagram.cs#L273-L287)** e **[Instagram.cs:289-363](Instagram.cs#L289-L363)**

Diferente de `CrateStoreItem`, `CreateFeedItem`, `CreateCarouselFeedItem`, `CreateVideoFeedItem` e `WaitVideoProcessing` (todos com try/catch interno que loga e retorna vazio/false), esses dois métodos deixam exceções subirem. Na prática não derruba nada porque os chamadores (`PublishFeedImages`, `PublishStory`, etc.) têm try/catch — mas é uma inconsistência de estilo que vale alinhar.

### 12. Pesos IDF calculados mas nunca usados em `CatalogIndexService`
**[CatalogIndexService.cs:40-44](CatalogIndexService.cs#L40-L44)**

O construtor calcula `_weights` (mesma fórmula de IDF que o `server.js` usa: `log10((N+1)/(DF+1))`), mas nenhum outro método da classe lê esse dicionário depois — `grep _weights` só aparece na própria computação. `EncontrarChavesRelevantes` retorna as chaves batidas sem ordenar por relevância, e `LocalMediaSearchService` sorteia uniformemente entre elas. Ou seja: tags raras/específicas do catálogo não têm nenhuma prioridade sobre tags genéricas na hora de escolher a mídia, ao contrário do que a rota `/images` do Node faz (lá o IDF realmente influencia o ranking).

**Sugestão:** ou remover o cálculo (economiza processamento na inicialização, ~21k iterações), ou efetivamente usar `_weights` para ordenar/ponderar o sorteio em `EncontrarChavesRelevantes`/`BuscarMidiaLocal` — a segunda opção é provavelmente a intenção original, já que a fórmula foi copiada de propósito do Node.

## 🔵 Dependências

### 13. Pacotes `Microsoft.Extensions.*` na versão 10.0.5 num projeto `net8.0`
**[SocialMediaAdmin.csproj:12-14](SocialMediaAdmin.csproj#L12-L14)**

```xml
<TargetFramework>net8.0</TargetFramework>
...
<PackageReference Include="Microsoft.Extensions.Hosting" Version="10.0.5" />
<PackageReference Include="Microsoft.Extensions.Hosting.WindowsServices" Version="10.0.5" />
<PackageReference Include="Microsoft.Extensions.Http" Version="10.0.5" />
```

O projeto builda normalmente hoje, então não é um bug confirmado — mas referenciar pacotes de uma major (`10.x`) bem à frente do `TargetFramework` (`net8.0`) é incomum e vale confirmar se foi intencional (ex: "update all NuGet packages" no Visual Studio pegando versões de uma major mais nova) ou se deveria estar fixado na linha `8.x` compatível com .NET 8 LTS.

## 🟣 Acoplamento com `sapinhos_print_catalog` (Node)

Achados que dependem do código do repositório Node (`sapinhos_print_catalog`, não editável a partir daqui) mas que afetam diretamente publicações feitas por este projeto.

### 14. `/media/:fileId/:name` sempre responde `Content-Type: image/jpeg`, mesmo pra PNG
Bug confirmado no `AUDITORIA.md` do próprio `sapinhos_print_catalog` (item #7 de lá): a rota `/media/:fileId/:name` do Node hardcoda `Content-Type: image/jpeg` independente do tipo real do arquivo. `LocalMediaSearchService.SupportedMimes` aceita tanto `image/jpeg` quanto `image/png` como candidatos válidos — então qualquer post cuja mídia sorteada seja um PNG chega pra API do Graph do Instagram com o `Content-Type` errado na URL (`image_url`/`video_url`), o que é uma causa plausível de falhas de publicação silenciosas e aparentemente aleatórias (só acontecem com arquivos PNG específicos, sem relação óbvia com o termo de busca).

**Mitigação local possível** (sem depender do outro repo): remover `image/png` de `SupportedMimes` em `LocalMediaSearchService.cs` até o bug ser corrigido do lado do Node — reduz a diversidade de mídia elegível, mas elimina o risco. Correção definitiva é do lado de lá.

### 15. Contratos frágeis com o Node (sem checagem de schema)
- **`POST /api/GetImageInfo`**: `ImageInfoResponse` em `LocalMediaSearchService.cs` faz bind por nome dos campos `nomeArquivo`/`mimeType`. Uma renomeação desses campos no `server.js` quebra silenciosamente a detecção de mimetype aqui — o candidato simplesmente nunca bate no filtro de `SupportedMimes` e o retry consome uma tentativa das 15, sem log que aponte a causa real.
- **`POST /api/upload-base64`**: retorna `{ url: "temp/<fileName>.mp4" }` (path relativo); `Instagram.CreateVideoFeedItem` monta a URL final por concatenação simples de string (`nodeUrl + publicUrl`). Se o formato de resposta virar uma URL absoluta, a publicação de Reels quebra.

Nenhum dos dois tem teste de contrato/schema validation — só descobre a quebra quando um post falhar.

### 16. `Scheduler` exige restart do serviço pra valer
**[Program.cs](Program.cs)** — construtor do `SocialMediaWorker`

`Scheduler` é lido uma única vez no construtor, num `Dictionary` simples (não `IOptionsMonitor`/`IOptionsSnapshot`), e nunca mais reavaliado pelo loop de polling. Editar o calendário semanal em `appsettings.json` **não tem efeito até reiniciar o serviço Windows** — diferente dos valores escalares (`NodeUrl`, `OllamaUrl`, etc.), que são lidos ao vivo via `IConfiguration` e pegam mudança sem restart (`reloadOnChange: true`). Não é bug, é comportamento esperado dado o design — mas fácil de esquecer na hora de ajustar a grade de conteúdo e não entender por que a mudança "não pegou".

## Notas

- **`Data/Catalog/*.json`** não é gerado por este repositório — é uma cópia manual do `sapinhos_print_catalog`, sem sincronização automática. Já documentado em detalhe no `CLAUDE.md` (seção "Data/Catalog") e na memória do projeto; não repetido aqui como "falha", só como lembrete de que esta auditoria não cobre a qualidade/atualidade dos dados do catálogo em si.
- TikTok foi removido deliberadamente (ver `CLAUDE.md`) — não é uma lacuna, é uma decisão registrada.
