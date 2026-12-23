# Design Reference Register

All nine design reference boards from `Design reference\` have been copied into `assets/design-reference/` (leaving the original folder untouched) and visually inspected on 2026-12-19.

| Workspace File (`assets/design-reference/`) | Original File | Dimensions | Design Scope | Status |
|---|---|---|---|---|
| `board-00-identity-alt-dashboard.jpg` | `Identity .jpg` | `10880 × 6120` | Brand identity system, app/tray icons, palette, shell & Overview dashboard variant | **Inspected** |
| `board-01-brand-dashboard.jpg` | `Board 1 .jpg` | `10880 × 6120` | Master design system: wordmark, swatches, typography, core UI elements, shell, tray menu & Overview dashboard | **Inspected** |
| `board-02-onboarding.jpg` | `Board 2 .jpg` | `5440 × 3060` | Splash, welcome, privacy, hardware discovery, monitoring presets, game setup, tools, loading/empty states, permission & update flows | **Inspected** |
| `board-03-hardware-cooling.jpg` | `Board 3 .jpg` | `5440 × 3060` | Hardware overview/details (CPU, GPU, RAM, Storage, Motherboard), Cooling Control Centre, fan curve editor & sensor compatibility | **Inspected** |
| `board-04-rgb-integrations.jpg` | `Board 4 .jpg` | `5440 × 3060` | RGB lighting overview, effects controller, profiles, conflict/error states, Integrations catalogue & connection modal | **Inspected** |
| `board-05-games-profiles.jpg` | `Board 5 .jpg` | `5440 × 3060` | Game library, Add Game modal, Game detail, Profiles overview, Profile editor & Restoration history | **Inspected** |
| `board-06-performance.jpg` | `Board 6 .jpg` | `5440 × 3060` | Live performance telemetry, PresentMon active/unavailable states, session history, session detail, comparisons & data management | **Inspected** |
| `board-07-diagnostics.jpg` | `Board 7 .jpg` | `5440 × 3060` | Diagnostics overview, scan progress matrix, evidence-backed results, Troubleshooting centre, 5-step wizard & report export | **Inspected** |
| `board-08-settings-lifecycle.jpg` | `Board 8 .jpg` | `5440 × 3060` | Settings (17 categories), Notification Centre flyout, System Tray menu, Close confirmation & Shutdown sequence | **Inspected** |

## Canonical Authority & Component Mapping
1. **Navigation & brand authority:** `board-01-brand-dashboard.jpg` + `docs/PRODUCT_SPEC.md` govern the persistent sidebar, top bar, status bar, wordmark, and color tokens across every page. Minor sidebar label drift or generative spelling typos in Boards 3–8 are deliberately corrected to match Board 01.
2. **Design tokens:** Centralized in `src/TRex.GamePilot.App/Themes/DesignTokens.xaml` and `ControlStyles.xaml` (never duplicated inline across pages).
3. **Brand artwork:** The supplied T-Rex emblem from `board-01-brand-dashboard.jpg` / `board-00-identity-alt-dashboard.jpg` is extracted cleanly for the app icon and sidebar logo; full contact-sheet boards are never bundled into the shipped application.
4. **Honesty policy:** Mock hardware names, temperatures, game titles, and FPS values shown in the boards are design layout illustrations only. Production builds display honest idle, unavailable, or real measured values.
5. **Visual QA:** After each UI phase, capture screenshots of the running WinUI 3 window at `1440×900` and `1280×720` (100% display scaling where available) and compare directly against the corresponding board.
