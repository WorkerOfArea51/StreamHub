<p align="center">
  <img src="art/streamhub_banner.svg" alt="StreamHub Banner" width="100%" />
</p>

<p align="center">
  <a href="https://github.com/WorkerOfArea51/StreamHub">
    <img src="https://readme-typing-svg.demolab.com?font=Fira+Code&weight=600&size=16&duration=3000&pause=1000&color=FF3366&center=true&vCenter=true&width=680&lines=Ultra-High-Performance+Android+%26+Windows+Streaming+Ecosystem;Media3+ExoPlayer+(Android)+%2B+Direct3D11+libmpv+(Windows+PC);AniList+GraphQL+%2B+TMDB+v3+Metadata+%2B+Cloudflare+D1%2FKV+Edge;Dual-Slot+Phone+%2B+PC+VIP+Vouchers+%26+Synced+Watch+Progress" alt="Typing SVG" />
  </a>
</p>

<p align="center">
  <a href="https://github.com/WorkerOfArea51/StreamHub"><img src="https://img.shields.io/badge/Android-Kotlin%202.0%20%2B%20Compose-FF3366?style=for-the-badge&logo=android&logoColor=white" alt="Platform Android" /></a>
  <a href="https://github.com/WorkerOfArea51/StreamHub"><img src="https://img.shields.io/badge/Windows-WinUI%203%20%2B%20libmpv%20D3D11-0078D4?style=for-the-badge&logo=windows&logoColor=white" alt="Platform Windows" /></a>
  <a href="https://developer.android.com/media/media3"><img src="https://img.shields.io/badge/Engine-Media3%20ExoPlayer-00C853?style=for-the-badge&logo=googleplay&logoColor=white" alt="Media3 ExoPlayer" /></a>
  <a href="https://developers.cloudflare.com/d1/"><img src="https://img.shields.io/badge/Backend-Cloudflare%20D1%20%2B%20KV-F38020?style=for-the-badge&logo=cloudflare&logoColor=white" alt="Cloudflare D1 + KV" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-38BDF8?style=for-the-badge&logo=open-source-initiative&logoColor=white" alt="MIT License" /></a>
</p>

---

## ⚡ Overview

**StreamHub** is a high-performance, zero-cost multi-platform media streaming ecosystem for **Android** (`android/app/`, built with Kotlin 2.0, Jetpack Compose Material 3, and Media3 ExoPlayer) and **Windows PC** (`windows/app/`, built with C# .NET 8, WinUI 3, and Direct3D11 hardware-accelerated `libmpv`).

Both apps share a unified **Cloudflare Workers + D1 SQLite + Auto-Sharded KV** backend for 15ms ETag-cached catalog delivery, dual-slot Phone + PC VIP access codes, and cloud-synced Watch History & My List.

---

## 📱 Visual Showcase

| 🏠 Home Feed | 🔍 Explore & Search | 📥 Offline Downloads | 📑 Watchlist | 👤 Personal Hub |
| :---: | :---: | :---: | :---: | :---: |
| <img src="art/screenshot_home.jpg" alt="Home Feed" width="200" /> | <img src="art/screenshot_search.jpg" alt="Explore & Search" width="200" /> | <img src="art/screenshot_downloads.jpg" alt="Offline Downloads" width="200" /> | <img src="art/screenshot_watchlist.jpg" alt="My List & Watchlist" width="200" /> | <img src="art/screenshot_profile.jpg" alt="Personal Hub" width="200" /> |

---

## ✨ Key Highlights & Features

| 🚀 Feature | 💡 Description |
| :--- | :--- |
| **📱 Native Android + 🖥️ Windows PC** | Full feature parity across mobile (Jetpack Compose + Media3 ExoPlayer) and desktop (WinUI 3 + Direct3D11 `libmpv` with Mica/Acrylic glass, SMTC media keys, Gamepad, and Mini-Player). |
| **⚡ Turbo HTTP Progressive Engine** | Sub-second playback initialization with HTTP Range requests, 2 MB TCP window scaling, `SmartMatroskaExtractor` MKV Cues resolution, and local disk caching. |
| **🔑 Dual-Slot Phone + PC Vouchers** | Cryptographic `SH-XXXX-YYYY-ZZZZ` passes bind 1 Android device and 1 Windows PC under the same 30-day pass with automatic Watch History & My List cloud sync. |
| **🌸 AniList GraphQL + TMDB v3** | Sub-200ms anime metadata from AniList GraphQL (`graphql.anilist.co`) and movies/series metadata from TMDB v3. |
| **📥 Resilient Offline Downloads** | Background HTTP range-resumable download queues on both Android and Windows with disk-space pre-checks, stale partial cleanup, and batch episode queuing. |
| **🎧 Dual-Audio, ASS/SSA & Boost** | Instant MKV audio/subtitle switching, native `libass` anime subtitle styling on PC, dialogue/volume boost up to 200%, and hardware surface screenshots on Android. |
| **🎬 Creator Studio & Story Arcs** | Built-in Owner Mode (server-authenticated via Cloudflare Worker) for catalog management, batch episode parsing, franchise ordering, broadcasts, and VIP voucher management. |
| **🔒 Zero Hardcoded Secrets** | Build-time key injection (`local.properties` / `windows/secrets.props` / GitHub Secrets), server-side HMAC-signed admin/sync tokens, Windows DPAPI vault, and Android `EncryptedSharedPreferences`. |

---

## 🛠️ Repository Layout & Tech Stack

```text
Project StreamHub/
├── android/app/            # Native Android App (Kotlin, Jetpack Compose, Media3 ExoPlayer)
├── windows/                # Native Windows PC App (C# .NET 8, WinUI 3, libmpv D3D11)
│   ├── StreamHub.sln
│   └── app/
├── cloudflare/             # Cloudflare Anycast Edge Worker + D1 Schema + Wrangler Config
├── .github/workflows/      # Dual-Platform CI/CD (ci.yml + release.yml: Android APKs + Windows x64 Installer)
├── art/                    # Banners & Showcase Assets
├── ARCHITECTURE.md         # Plain-English Cross-Platform System Blueprint
├── CHANGELOG.md            # Technical Version History
└── RELEASE_NOTES.md        # User-Facing Release Notes
```

See [ARCHITECTURE.md](ARCHITECTURE.md) for the complete module map, streaming sequence diagram, and security design.

---

## 🍴 Forking & Self-Hosting

### 1. Backend Setup (Cloudflare Worker + D1 + KV)
1. Create a free account on [Cloudflare](https://dash.cloudflare.com/).
2. Follow [cloudflare/README.md](cloudflare/README.md) to deploy `cloudflare/worker.js`, initialize D1 with `cloudflare/schema.sql`, and set Worker Secrets (`AUTH_SIGNING_SECRET`, `OWNER_PASSWORD`, `VIP_ACCESS_CODE`).
3. Update the Worker base URL in:
   - Android: `android/app/src/main/java/com/streamhub/app/data/StreamBackendConfig.kt`
   - Windows: `windows/app/Core/Config/BackendConfig.cs`

### 2. Configure API Keys (`local.properties`)
Copy `local.properties.example` to `local.properties` (gitignored) and add your TMDB v3 key:
```properties
streamhub.tmdb_api_key=YOUR_TMDB_API_KEY
```
*(Anime metadata uses AniList GraphQL and requires zero API keys. Owner & VIP passcodes live strictly in Cloudflare Worker Secrets.)*

### 3. Automated CI/CD Releases via GitHub Actions
[`.github/workflows/release.yml`](.github/workflows/release.yml) builds both **Android APKs** and **`StreamHub-Setup-x64.exe`** (with `SHA256SUMS.txt`) on `v*` tags or manual `workflow_dispatch` (while [`ci.yml`](.github/workflows/ci.yml) runs checks on pushes/PRs to `main`) when these repository secrets are configured:
- `RELEASE_KEYSTORE_BASE64`, `RELEASE_KEYSTORE_PASSWORD`, `RELEASE_KEY_ALIAS`, `RELEASE_KEY_PASSWORD`
- `STREAMHUB_TMDB_API_KEY`

---

## 📦 Building Locally

### Android (`android/app/`)
- **Prerequisites**: JDK 17+, Android SDK 34/35 (Min SDK 24, Target SDK 35)
```bash
# Build Debug APK
./gradlew :android:app:assembleDebug

# Run Unit Tests
./gradlew :android:app:testDebugUnitTest

# Install Debug APK on connected device
./gradlew :android:app:installDebug
```

### Windows PC (`windows/app/`)
- **Prerequisites**: .NET 8 SDK (`net8.0-windows10.0.19041.0`), Windows App SDK, and `libmpv-2.dll` placed at `windows/app/Native/libmpv-2.dll`
```powershell
dotnet restore windows/StreamHub.sln -p:Platform=x64
dotnet build windows/StreamHub.sln -c Release -p:Platform=x64 --no-restore
```

---

## 🔒 Private Access & Maintainer Contact

StreamHub includes a private community access gate on first launch:
<p align="left">
  <a href="https://t.me/Fil3Stor3_bot">
    <img src="https://img.shields.io/badge/Telegram-@Fil3Stor3__bot-0088CC?style=for-the-badge&logo=telegram&logoColor=white" alt="Telegram Bot" />
  </a>
</p>

## 📄 License

This project is licensed under the [MIT License](LICENSE).
