# ADR 0005: CommunityToolkit.Mvvm for presentation plumbing

## Context
The brief originally prescribed hand-written ObservableObject/RelayCommand/AsyncRelayCommand
and forbade "large MVVM frameworks". CommunityToolkit.Mvvm is a small, source-generated,
Microsoft/.NET Foundation-maintained package that provides exactly these primitives.

## Dependency review (per docs/dependency-policy.md)
- Needed for: observable properties, relay commands, command running/cancel state — otherwise
  hand-maintained boilerplate.
- License: MIT. No native binaries. Installer-size impact: small managed assembly.
- Maintenance: actively maintained by Microsoft; wide WPF adoption.
- Milestone: M0 (foundation).

## Decision
Use CommunityToolkit.Mvvm 8.4.2 (pinned centrally). Do NOT adopt ReactiveUI, MediatR,
AutoMapper, or any application framework.

## Consequences
Less boilerplate, consistent generator behavior across milestones. Generator requires
`partial` view models; classic `[ObservableProperty]` field syntax used for compatibility.

## Revisit conditions
Only if a generator bug blocks a milestone; fallback is hand-rolled base types in App.
