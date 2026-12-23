---
name: winui3-architecture
description: Designs and implements native C# .NET 10 WinUI 3 desktop architecture, MVVM, dependency injection, navigation, Windows lifecycle and packaging for T-Rex GamePilot.
---

# WinUI 3 Architecture

## Setup discipline
Inspect the installed .NET SDKs, Visual Studio workloads, Windows SDK and Windows App SDK. Prefer current Microsoft-supported templates and documentation. The WinApp CLI is optional and may be preview; keep Visual Studio/MSBuild as a supported build path.

## Application foundation
- WinUI 3 with XAML and Segoe UI Variable where available.
- MVVM with CommunityToolkit.Mvvm.
- Constructor injection and a clear composition root.
- Typed navigation routes and page view models.
- Async commands, cancellation and explicit error states.
- Strongly typed options/settings.
- Central theme resources and reusable controls.
- Structured logging to a local app-data directory.

## UI engineering
- Keep code-behind limited to view lifecycle/visual behaviour that is genuinely view-specific.
- Keep business logic out of XAML and view models.
- Use observable properties and commands; avoid manual event subscriptions that leak.
- Prefer compiled bindings where compatible.
- Support keyboard navigation, focus visuals, accessible names and high contrast.
- Design loading, empty, error, unsupported and normal states.

## Windows lifecycle
Design explicitly for normal window, minimize, close-to-tray, restore, optional startup, active session shutdown, app exit and crash recovery. Do not install a Windows service for simple tray behaviour.

## Packaging
Select MSIX or an installer based on update, trust, permissions and distribution requirements. Do not package until the app runs on a clean test profile and licensing/third-party notices are reviewed.
