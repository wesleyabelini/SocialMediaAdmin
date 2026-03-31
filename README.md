# 🐸 Sapinhos Print Platform - Content Management for 3D Creators

A specialized content management and publishing platform designed for **3D printing artists and independent creators**. The platform helps creators bridge the gap between their design portfolio and social media presence through AI-powered storytelling and automated publishing workflows.

## 🚀 Overview

Sapinhos Print Platform is a multi-service ecosystem built to handle the complex media requirements of 3D printing showcases:

1.  **Creator Hub (C# .NET 8):** The core engine that manages the media lifecycle, coordinates multi-platform publishing schedules, and ensures high-fidelity video processing.
2.  **Creative API (Node.js):** Our intelligent content layer. It integrates with cloud storage to fetch creator assets and utilizes **Google Gemini** to generate professional scripts and context-aware captions.

## ✨ Key Features for Creators

* **Multi-Platform Sync:** Unified dashboard to manage content across Instagram, Facebook, and TikTok (Direct Post V2).
* **AI Storytelling Engine:** Automatically transforms technical 3D design descriptions into engaging social media scripts using advanced LLMs.
* **Professional Voiceovers:** Integrated with **ElevenLabs** to provide high-quality narrations for 3D printing timelapses and final product reveals.
* **Smart Asset Management:** Semantic search and tagging of Google Drive files, making it easy for artists to find and publish specific models (e.g., Solo Leveling, Sci-Fi, Game Art).
* **Optimized Publishing:** Intelligent polling system that ensures media is fully processed by social network servers before going live, maintaining maximum quality.

## 🛠️ Technology Stack

* **Core:** C# (.NET 8), JavaScript (Node.js)
* **Intelligence:** Google Gemini AI & ElevenLabs Voice Synthesis
* **Official Integrations:** TikTok Content Posting API v2, Instagram Graph API, Facebook Graph API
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
    },
    "TikTokConfig": {
      "ClientKey": "TIKTOK_CLIENT_KEY",
      "AccessToken": "SECURE_USER_TOKEN"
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