---
name: reference-to-winui-ui
description: Translates the supplied T-Rex GamePilot UI/UX reference boards into consistent, accessible WinUI 3 XAML pages, controls, resources and visual states.
---

# Reference Boards to WinUI

## Source of truth
Inspect `assets/design-reference/` and `docs/DESIGN_REFERENCE_REGISTER.md`. Visually open every relevant board. Do not substitute assumptions when an image is available.

## Tokens
- Background: #17191D
- Secondary background: #1D2025
- Elevated panel: #23272E
- Card: #292E36
- Hover: #343B45
- Border: #3A414B
- Primary blue: #4169F5
- Secondary blue: #5B83FF
- Lime: #C7F36B
- Primary text: #F4F5F7
- Secondary text: #A6ADB8
- Muted text: #777F8C
- Warning: #F4BB55
- Critical: #F16B70

## Build approach
1. Create shared resource dictionaries and typography/spacing/radius tokens.
2. Create the app shell, sidebar, top bar, content host and status area.
3. Create reusable cards, metric tiles, sensor rows, gauges, charts, buttons, badges, dialogs, toasts and empty states.
4. Implement pages from the boards in the exact navigation order.
5. Compare actual screenshots with the board at a normal Windows desktop viewport.

## Rules
- Keep component styling consistent across pages.
- Do not shrink fonts to cram information.
- Do not create one giant scroll page for the entire product.
- Do not use emojis as core icons.
- Use measured data or a clearly labelled design-time provider; never present sample readings as real data.
- Every control shown as interactive must perform a real action or be visibly disabled with an explanation.
- Respect Windows resizing, 100–200% display scaling, minimum window size and keyboard operation.
