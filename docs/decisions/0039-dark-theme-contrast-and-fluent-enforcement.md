# ADR 0039 — Dark Theme Contrast & WPF Fluent Dark Mode Enforcement

## Status

Accepted — Post-Milestone 31

## Context

1. **Windows Light Mode vs. App Dark Canvas**: Picture Organizer uses a dark-first color scheme (deep canvas `#0D0E11`, card background `#1A1C22`). Prior to this fix, `App.TryApplyFluentTheme` loaded `PresentationFramework.Fluent;component/Themes/Fluent.xaml` without explicitly setting `ThemeMode = ThemeMode.Dark`. When the host Windows OS had Light Mode active (`AppsUseLightTheme = 1`), `Fluent.xaml` defaulted to the Light theme dictionary (`Fluent.Light.xaml`), resolving `TextFillColorPrimaryBrush`, `TextFillColorSecondaryBrush`, and default control foregrounds to black (`#000000`).
2. **Missing Foreground Inheritance in Templates and Pages**: In WPF, `TextBlock` is a `FrameworkElement` whose foreground is inherited via `TextElement.ForegroundProperty` (defaulting to `SystemColors.ControlTextBrushKey` / `#000000`). Custom templates such as `GalleryTileButtonStyle`, `RowVirtualizingListBoxItemStyle`, and multiple user control views omitted explicit `Foreground` or `TextElement.Foreground` bindings, causing labels and captions to render as black text on dark surfaces.

## Decision

1. **Explicit Dark Fluent Theme Enforcement in `App.xaml.cs`**:
   - Set `ThemeMode = ThemeMode.Dark` on startup.
   - Programmatically merge `pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.Dark.xaml` as the base theme dictionary with graceful fallback to `Fluent.xaml`.
2. **Global High-Contrast Token and System Color Overrides in `App.xaml`**:
   - Override Fluent brush tokens (`TextFillColorPrimaryBrush`, `TextFillColorSecondaryBrush`, `ControlFillColorDefaultBrush`, etc.) to light and card-appropriate values.
   - Override `SystemColors.WindowTextBrushKey` and `SystemColors.ControlTextBrushKey` to `#F3F4F6` so standard fallback controls never produce black text on dark cards.
   - Set `Foreground="{StaticResource TextPrimaryBrush}"` and `TextElement.Foreground="{StaticResource TextPrimaryBrush}"` on `GalleryTileButtonStyle` and `RowVirtualizingListBoxItemStyle`.
   - Provide dark card styles for `GridViewColumnHeader` for tabular views (`JobsPage`).
3. **Window and View Root Foreground Settings**:
   - Ensure `MainWindow` and all `UserControl` views set `Foreground="{StaticResource TextPrimaryBrush}"` and `TextElement.Foreground="{StaticResource TextPrimaryBrush}"`.
   - Update individual controls across views (`GalleryPage`, `SearchPage`, `AlbumsPage`, `OrganizePage`, `DuplicatesPage`, `SimilarPage`, `JobsPage`, `PeoplePage`, etc.) to use high-contrast primary and secondary text brushes.

## Consequences

- **Positive**: Complete visual readability with high contrast (`#F3F4F6` / `#9CA3AF`) across all pages, controls, and dialogs regardless of host Windows OS Light or Dark mode setting.
- **Positive**: Zero third-party dependencies added; leverages built-in .NET WPF Fluent theming.
- **Negative / Trade-offs**: Application is currently dark-mode only (matching media manager conventions like Lightroom and Apple Photos); configurable light theme would require full dual-palette tokenization.
