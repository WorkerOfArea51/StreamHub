# StreamHub Official Changelog & Release History 🚀

All notable architectural milestones, performance optimizations, and visual updates for the **StreamHub (Android & Windows PC)** ecosystem are documented in this file.

---

## [v4.8.463] — 2026-12-04

### Added & Improved
- **Backdrop Startup Loading Screen (Android + Windows PC)**: Replaced the plain black player startup screen with the movie/show's backdrop artwork, dark cinema scrim, and loading indicator until the first video frame is ready (`PlayerScreen.kt`, `PlayerPage.xaml`, `PlayerPage.xaml.cs`).
- **Windows In-App Updater**: Added release notes display (with `RELEASE_NOTES.md` fallback) and a live download progress bar (`%` and MB/MB) with Cancel support (`AppUpdateService.cs`).

### Fixed
- **Windows Splash Resize Glitch**: Eliminated the top-left black-box resize flash on app launch (`MainWindow.xaml.cs`).
- **Windows `F11` Fullscreen**: Fixed double-toggle glitching across the desktop shell and video player (`MainWindow.xaml.cs`).
- **Instant PC Continue Watching**: Fixed `HomePage` not refreshing immediately when returning from `DetailsPage`/`PlayerPage` (`HomePage.xaml.cs`, `MainShellPage.xaml.cs`).

