# 🐸 Sapinhos Print - Instagram & Facebook Automation Bot

Sistema inteligente de automação de marketing para a **Sapinhos Print**, focado em social media para peças de impressão 3D. O projeto utiliza IA para geração de conteúdo e uma arquitetura resiliente para agendamento e publicação multi-plataforma.

## 🚀 Arquitetura do Projeto

O ecossistema é dividido em dois serviços principais que trabalham em conjunto:

1.  **Worker Service (C# .NET 8):** O "cérebro" do agendamento. Monitora horários estratégicos, faz o polling de status da Meta API e gerencia a lógica de publicação.
2.  **Backend API (Node.js):** O "especialista" em conteúdo. Integra com o Google Drive para buscar mídias e utiliza o **Gemini 2.5 Flash** para criar legendas contextuais e hashtags personalizadas.

## ✨ Funcionalidades

* **Agendamento Inteligente:** Cronograma personalizado por dia da semana (Stories e Feed).
* **IA Copywriter:** Legendas geradas automaticamente pelo Gemini 2.5, adaptadas para o público de Penápolis-SP.
* **Resiliência de Publicação:** Lógica de *Polling* que aguarda o processamento da mídia nos servidores da Meta antes de publicar, evitando o erro `Media ID not available`.
* **Multi-Rede:** Suporte para Instagram (Feed/Stories) e Facebook (Feed/Status).
* **Filtro Semântico:** Busca inteligente de arquivos no Google Drive baseada em termos de busca (ex: Solo Leveling, Frieren, Naruto).

## 🛠️ Stack Tecnológica

* **Linguagens:** C# (.NET 8), JavaScript (Node.js)
* **IA:** Google Gemini 2.5 Flash API
* **APIs de Social Media:** Facebook Graph API & Instagram Graph API
* **Cloud/Hosting:** Azure App Services (API) & Azure Worker (Scheduler)
* **Logs:** Serilog com filtros de ruído para HttpClient.

## 📋 Configuração (appsettings.json)

```json
{
  "SapinhosPrint": {
    "NodeUrl": "[https://sua-api-no-azure.net/](https://sua-api-no-azure.net/)",
    "InstagramId": "SEU_INSTA_ID",
    "InstagramToken": "SEU_TOKEN_60_DIAS",
    "FacebookPageId": "61575193967231",
    "FacebookPageToken": "SEU_TOKEN_PERPETUO"
  },
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "System.Net.Http.HttpClient": "Warning"
    }
  }
}