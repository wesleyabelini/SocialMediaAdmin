# Muse.md — SocialMediaAdmin: melhorias para avaliar

Data: 2026-12-04
Projeto: `wesleyabelini/SocialMediaAdmin` — Sapinhos Print Platform
Repositório: https://github.com/wesleyabelini/SocialMediaAdmin
Branch de referência: `main` (commit `04ad6a05c151fce6a99aeed286cecca7157e1c7c`)
Fontes: `README.md`, `CLAUDE.md`, `AUDITORIA.md` (última revisão 2026-07-23), `Program.cs`

Este documento é um registro para avaliação posterior com o Claude.
Nenhuma melhoria aqui foi implementada ainda.

## Princípio

Manter sempre o Gemma local (Ollama), sem trocar por LLM em nuvem,
para preservar o custo quase zero por post.

- Legendas, roteiros de voz e expansão de termos de busca continuam
  locais, com os modelos `gemma-4-E2B` (legendas/voz) e `gemma-4-E4B`
  (expansão de busca), e `nomic-embed-text` para embeddings.
- Melhorias de confiabilidade, ranking e operação não devem criar
  dependência de nuvem por post.
- O Muse (agente pessoal) entra como apoio externo, não como substituto
  do serviço: post avulso, revisão antes de publicar, ajuda no código
  pelo GitHub e ponte para o que o serviço não cobre.

## Resumo executivo

O SocialMediaAdmin é um Windows Service em C# .NET 8 ("Creator Hub")
que automatiza a publicação no Instagram (Stories, Feed, Reels) para
a Sapinhos Print, uma criadora de impressão 3D.

Ele lê uma agenda semanal, escolhe mídia do catálogo local, gera
legenda e roteiro com o Gemma local, produz vídeo com ffmpeg e publica
pela Instagram Graph API. Um segundo serviço sincroniza tendências
via TMDb e Jikan e alimenta a agenda com os valores mágicos
`trending` / `upcoming`.

Os dois bugs críticos de story/feed sem mídia, registrados no
`AUDITORIA.md`, já estão corrigidos no código atual: um post sem
mídia agora é pulado com aviso, sem derrubar o worker.

O maior risco restante é operacional e silencioso: o token do
Instagram expira em cerca de 60 dias e não há renovação automática.

## Melhorias por prioridade

| # | Melhoria | Arquivo(s) | Prioridade |
|---|----------|------------|------------|
| 1 | Renovação automática do token do Instagram | `Instagram.cs` | Crítica |
| 2 | Content-Type correto para PNG no `/media` | `LocalMediaSearchService.cs`, Node `sapinhos_print_catalog` | Alta |
| 3 | Scheduler com `IOptionsMonitor`, sem restart | `Program.cs` | Alta |
| 4 | Deduplicação do carrossel por `fileId` | `LocalMediaSearchService.cs` | Média |
| 5 | Usar os pesos IDF já calculados | `CatalogIndexService.cs`, `LocalMediaSearchService.cs` | Média |
| 6 | Fallback visível quando o Ollama falha | `LocalMediaSearchService.cs`, `GemmaService.cs` | Média |

## 1. Renovação automática do token do Instagram

- **Problema:** `Instagram.cs` não tem nenhum mecanismo de renovação
  de token. Tokens de usuário de longa duração da Graph API expiram
  (tipicamente ~60 dias) e precisam ser trocados por um novo via
  `GET /oauth/access_token?grant_type=fb_exchange_token...` antes
  de vencer.
- **Impacto:** sem isso, todas as publicações começam a falhar
  silenciosamente (só aparece como erro nos logs) até alguém perceber
  e gerar um token novo manualmente.
- **Solução sugerida:** implementar renovação periódica do token e
  persistir o novo token; no mínimo, alertar quando
  `PublishMediaContainer` / `Create*Item` começarem a retornar erro
  de autenticação de forma consistente.
- **Esforço estimado:** médio.
- **Critério de aceite:** o serviço renova o token antes do vencimento
  sem intervenção manual, e registra em log a renovação; uma falha de
  autenticação gera um alerta distinto, não só um erro genérico.

## 2. Content-Type correto para PNG no `/media`

- **Problema:** a rota `/media/:fileId/:name` do Node
  (`sapinhos_print_catalog`) sempre responde
  `Content-Type: image/jpeg`, mesmo para arquivos PNG. O
  `LocalMediaSearchService.SupportedMimes` aceita `image/jpeg` e
  `image/png`, então um post com mídia PNG chega à Graph API com o
  Content-Type errado.
- **Impacto:** causa plausível de falhas de publicação silenciosas e
  aparentemente aleatórias, só com arquivos PNG específicos.
- **Solução sugerida:** correção definitiva no Node, retornando o
  Content-Type real do arquivo. Mitigação local possível, sem depender
  do outro repositório: remover `image/png` de `SupportedMimes` até
  o bug ser corrigido — reduz a diversidade de mídia elegível, mas
  elimina o risco.
- **Esforço estimado:** baixo (mitigação local) / baixo-médio (correção no Node).
- **Critério de aceite:** nenhum post PNG é enviado com Content-Type
  `image/jpeg`; ou PNGs voltam a ser elegíveis após a correção no Node.

## 3. Scheduler com `IOptionsMonitor`, sem restart

- **Problema:** o `Scheduler` é lido uma única vez no construtor do
  `SocialMediaWorker`, num `Dictionary` simples, e nunca mais é
  reavaliado pelo loop de polling. Editar o calendário semanal em
  `appsettings.json` não tem efeito até reiniciar o Windows Service.
  Valores escalares (`NodeUrl`, `OllamaUrl` etc.) já são lidos ao vivo,
  com `reloadOnChange: true`.
- **Impacto:** fácil ajustar a grade e não entender por que a mudança
  "não pegou".
- **Solução sugerida:** usar `IOptionsMonitor` / `IOptionsSnapshot`
  para o `Scheduler`, ou recarregar a seção no início de cada ciclo
  de polling. O mesmo padrão vale para `TrendingConfig`, hoje ligado
  uma vez no construtor de `TmdbService` / `TrendingSyncService`.
- **Esforço estimado:** baixo-médio.
- **Critério de aceite:** editar a agenda em `appsettings.json`
  passa a valer no próximo ciclo, sem restart; o log registra a
  recarga da agenda.

## 4. Deduplicação do carrossel por `fileId`

- **Problema:** o loop em `LocalMediaSearchService.BuscarMidiaLocal`
  sorteia candidatos independentemente a cada iteração, sem controlar
  quais `fileId`s já foram escolhidos no mesmo post.
- **Impacto:** num feed com 3 imagens, a mesma foto pode aparecer
  duas vezes no mesmo carrossel.
- **Solução sugerida:** manter um `HashSet<string>` de `fileId`s já
  usados nesse `BuscarMidiaLocal` e excluí-los do sorteio.
- **Esforço estimado:** baixo.
- **Critério de aceite:** nenhum carrossel gerado contém o mesmo
  `fileId` duas vezes.

## 5. Usar os pesos IDF já calculados

- **Problema:** o construtor de `CatalogIndexService` calcula
  `_weights` (IDF, mesma fórmula do Node:
  `log10((N+1)/(DF+1))`), mas nenhum outro método lê esse dicionário.
  `EncontrarChavesRelevantes` retorna as chaves sem ordenar por
  relevância, e `LocalMediaSearchService` sorteia uniformemente.
- **Impacto:** tags raras e específicas do catálogo não têm prioridade
  sobre tags genéricas na escolha da mídia.
- **Solução sugerida:** usar `_weights` para ordenar ou ponderar o
  sorteio em `EncontrarChavesRelevantes` / `BuscarMidiaLocal`.
  Alternativa, se a intenção original não for essa: remover o cálculo
  para economizar processamento na inicialização.
- **Esforço estimado:** baixo-médio.
- **Critério de aceite:** uma busca por um termo específico passa a
  favorecer chaves raras e específicas em vez de sortear
  uniformemente; ou o cálculo morto é removido com justificativa.

## 6. Fallback visível quando o Ollama falha

- **Problema:** se a expansão de termos falhar, ou o Ollama estiver
  fora do ar, `LocalMediaSearchService` cai para todas as chaves
  seguras do catálogo (`ChavesSeguras`). O post passa a sortear uma
  imagem aleatória de todo o catálogo, sem relação com o tema
  programado, sem alerta distinto de "funcionou normalmente".
  O mesmo vale para legenda/voz, que caem para valores padrão
  fixos quando o Gemma falha.
- **Impacto:** conteúdo fora do tema pode ser publicado sem ninguém
  perceber.
- **Solução sugerida:** logar em nível `Warning` quando cair nesse
  fallback total. Recomendação: pular o post nesse caso, em vez de
  publicar uma imagem aleatória.
- **Esforço estimado:** baixo.
- **Critério de aceite:** uma falha do Ollama gera um aviso claro no
  log e, se a decisão for pular, nenhum post fora do tema é publicado.

## Já corrigido — não entra no plano

- Story sem mídia derrubava o worker inteiro (`midiasStory[0]` com
  lista vazia, fora de `try/catch`). Corrigido: o post é pulado com aviso.
- Feed sem mídia usava `break` dentro do `while` de polling, encerrando
  o worker inteiro. Corrigido: o post é pulado, o loop continua.

Quando algo daqui for corrigido, atualizar a entrada no `AUDITORIA.md`
em vez de só apagar, seguindo a convenção já usada no repositório.

## Outras melhorias registradas (prioridade menor)

- Padronizar a versão da Graph API: `Instagram.cs` usa `v25.0` em um
  endpoint e `v20.0` nos demais.
- Unificar o polling de processamento de vídeo: `PublishReels` chama
  `WaitVideoProcessing` e depois `PublishMediaContainer`, que faz seu
  próprio polling com lógica praticamente idêntica.
- Propagar o `CancellationToken` nas chamadas HTTP (Node, Instagram,
  Ollama), para um shutdown gracioso não esperar até 5 minutos de
  `WaitVideoProcessing`.
- Não parar o `TrendingSyncService` junto quando o Instagram está
  inativo: hoje `StopApplication()` no `SocialMediaWorker` derruba
  os dois serviços hospedados no mesmo `IHost`.
- Sem recuperação de horário perdido: se o serviço estiver parado no
  minuto agendado, aquele post é perdido no dia. Avaliar um catch-up
  na inicialização.
- Sem projeto de testes no repositório. Começar por
  `CatalogIndexService.EncontrarChavesRelevantes` e pela resolução
  de `trending` / `upcoming`.
- Pacotes `Microsoft.Extensions.*` na versão `10.0.5` num projeto
  `net8.0`: confirmar se foi intencional ou se deveriam estar na
  linha `8.x`.

## O que o apoio externo (Muse) facilita, sem substituir o serviço

O serviço continua fazendo o volume barato, com o Gemma local.
O Muse, como agente pessoal, facilita o que o serviço não cobre
sozinho:

- Post avulso sem deploy e sem serviço rodando: criar imagem/vídeo,
  legenda e publicar direto no Instagram.
- Revisão antes de publicar: qualidade, legenda e tendência nos
  posts mais importantes.
- Ajuda no código pelo GitHub: implementar as melhorias acima,
  escrever testes e abrir PR.
- Ponte para TikTok (removido do serviço e a ser reconstruído),
  WhatsApp (rascunhos de resposta a clientes), Gmail e Mercado Livre.

## Ordem sugerida em 3 etapas

1. **Etapa 1 — confiabilidade:** renovação do token do Instagram
   (item 1) e fallback visível do Ollama (item 6).
2. **Etapa 2 — operação:** scheduler sem restart (item 3) e
   Content-Type correto para PNG (item 2).
3. **Etapa 3 — qualidade da escolha:** dedup do carrossel (item 4)
   e ranking por IDF (item 5).

## Checklist de decisões

- [ ] Pular o post quando o Ollama falhar? Recomendação: sim.
- [ ] Mitigar PNG localmente agora, ou corrigir primeiro no Node?
- [ ] Scheduler sem restart: `IOptionsMonitor` ou recarga por ciclo?
- [ ] Usar os pesos IDF para ranking, ou remover o cálculo morto?
- [ ] Token do Instagram: renovação automática, ou alerta + renovação manual?

## Prompt pronto para colar no Claude

> No repositório `wesleyabelini/SocialMediaAdmin`, leia `README.md`,
> `CLAUDE.md`, `AUDITORIA.md` e `Muse.md`. O princípio é manter
> sempre o Gemma local (Ollama), sem trocar por LLM em nuvem, para
> preservar o custo quase zero por post. Implemente as melhorias do
> `Muse.md` na ordem sugerida em 3 etapas, começando pela renovação
> automática do token do Instagram e pelo fallback visível quando o
> Ollama falha. Não implemente nada fora dessa lista sem confirmar
> antes. Atualize o `AUDITORIA.md` para cada item corrigido, em vez
> de só apagar a entrada.
