# 🐸 Sapinhos Print Platform - Content Management for 3D Creators

A specialized content management and publishing platform designed for **3D printing artists and independent creators**. The platform helps creators bridge the gap between their design portfolio and social media presence through AI-powered storytelling and automated publishing workflows.

## 🚀 Overview

Sapinhos Print Platform is a multi-service ecosystem built to handle the complex media requirements of 3D printing showcases:

1.  **Creator Hub (C# .NET 8):** The core engine that manages the media lifecycle, coordinates the publishing schedule, and ensures high-fidelity video processing.
2.  **Creative API (Node.js):** Our media layer. It integrates with cloud storage (Google Drive) to fetch and serve creator assets.

> **Note:** This version is focused exclusively on **Instagram** (Stories, Feed, Reels). TikTok support existed in an earlier iteration and was removed to be rebuilt from scratch in a future pass.

## ✨ Key Features for Creators

* **AI Storytelling Engine:** Automatically transforms technical 3D design descriptions into engaging social media scripts, generated locally via **Ollama** (no per-post cloud LLM cost).
* **Professional Voiceovers:** Integrated with **ElevenLabs** to provide high-quality narrations for 3D printing timelapses and final product reveals.
* **Smart Asset Management:** Semantic search and tagging of Google Drive files, making it easy for artists to find and publish specific models (e.g., Solo Leveling, Sci-Fi, Game Art) — matched locally against a synced catalog index, no cloud AI call required per search.
* **Optimized Publishing:** Intelligent polling system that ensures media is fully processed by Instagram before going live, maintaining maximum quality.

## 🛠️ Technology Stack

* **Core:** C# (.NET 8), JavaScript (Node.js)
* **Intelligence:** Local Ollama (Gemma models) for captions, voice scripts, and catalog search & ElevenLabs Voice Synthesis
* **Official Integrations:** Instagram Graph API
* **Cloud Infrastructure:** Azure App Services & Azure Worker Services
* **Observability:** Centralized logging via Serilog.

## 📋 Integration & Configuration

The platform is configured via a secure `appsettings.json`, allowing creators to define their unique weekly content strategies and secure API credentials:

```
{
  "SapinhosPrint": {
    "NodeUrl": "[https://api.creator-platform.net/](https://api.creator-platform.net/)",
    "ElevenLabsConfig": {
      "ElevenLabsVoiceId": "CREATOR_VOICE_ID"
    },
    "InstagramConfig": {
      "InstagramId": "CREATOR_INSTA_ID"
    }
  },
  "Scheduler": {
    "Monday": {
      "Stories": {
        "Search": "3D Sculpting Process",
        "Time": [ "09:00", "18:00" ]
      },
      "Feeds": [
        {
          "Search": "Final Print Reveal",
          "Time": "19:30",
          "IsVideo": true
        }
      ]
    }
  }
}
```