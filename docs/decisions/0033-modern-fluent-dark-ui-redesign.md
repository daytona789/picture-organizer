# ADR 0033 — Modern Fluent Dark UI Redesign

- **Status:** Accepted
- **Date:** 2026-09-14
- **Deciders:** Core Team

## Context

Picture Organizer is a privacy-first, 100% offline photo organizer built with WPF on .NET 10. While feature-rich (OCR, face recognition, semantic search, AI vision tagging, smart albums, duplicate detection, and non-destructive organization), the application interface initially used standard Windows desktop controls with minimal styling.

To match modern macOS Apple Photos and Windows 11 Fluent design aesthetics, the interface required a cohesive, beautiful design system that preserves all durable rules:
1. Sacred originals remain untouched (read-only scanning).
2. Zero cloud, zero telemetry, 100% offline execution.
3. Zero third-party UI library bloat (native WPF XAML, avoiding heavy packages that inflate installer size).
4. Full accessibility and dark-mode contrast.

## Decision

We introduced a unified modern dark-mode design system directly in native WPF XAML (`App.xaml`):

1. **Color Palette & Visual Hierarchy:**
   - **Canvas Background:** `#0D0E11` (deep, immersive dark background).
   - **Sidebar Navigation:** `#14161A` with subtle border `#22252B`.
   - **Card Elevations:** Primary `#1A1C22`, Secondary `#20232A`, Hover `#262A32`, Border `#2D313A`.
   - **Accents:** Electric Blue `#3B82F6` (primary), Purple `#8B5CF6`, Gold `#F59E0B` (ratings, warnings), Emerald `#10B981` (success/completion), Coral `#EF4444` (destructive/cancel).
   - **Typography:** Primary text `#F3F4F6`, Secondary text `#9CA3AF`, Muted text `#6B7280`.

2. **Core Reusable Styles (`App.xaml`):**
   - `ModernPrimaryButtonStyle`: Rounded (6px radius), vibrant primary accent fill, smooth hover/pressed state transitions.
   - `ModernSecondaryButtonStyle`: Dark card fill with subtle outline border, refined typography.
   - `ModernCardBorderStyle`: Rounded (10px radius) card container with subtle 1px border.
   - `SidebarNavigationItemStyle`: Modern list item with left active indicator bar and rounded hover highlights.
   - `GalleryTileButtonStyle`: Elevated photo tile buttons with glowing accent selection rings.

3. **Shell & Page Redesigns:**
   - **Sidebar Navigation:** Added app branding header with camera icon, "100% Offline & Private" pill badge, grouped navigation categories, and local catalog footer.
   - **Gallery Page:** Integrated modern search/sort toolbar card, rounded inspector preview card, and pill tag chips.
   - **Albums Page:** Modernized event suggestions with glowing category borders, interactive toggle chips, and granularity picker.
   - **Library Page:** Elevated folder cards with photo count pill badges, modernized active job progress banner with Pause/Resume/Cancel controls.
   - **Organize & Export Page:** Structured 3-step modern card workflow with stat preview tiles and completion banner.
   - **Search, Duplicates, Similar, People, Timeline, Jobs, Settings, Diagnostics Pages:** Unified typography, buttons, and inspectors.

## Consequences

- **Positive:** Sleek, modern, and professional aesthetic comparable to top-tier modern photo managers.
- **Positive:** Zero added package dependencies or binary size impact.
- **Positive:** Strict adherence to offline and privacy commitments.
- **Positive:** 100% backwards compatibility with existing ViewModels and unit tests (all 426 tests pass).
- **Negative:** Requires disciplined reuse of design tokens in XAML across any future pages.
