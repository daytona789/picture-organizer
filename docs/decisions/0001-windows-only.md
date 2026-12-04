# ADR 0001: Windows only

## Context
The product is a personal photo organizer tightly integrated with Windows folder workflows,
NTFS paths, and future local acceleration options.

## Decision
Windows 10/11 x64 only. No cross-platform abstraction layers, no Android-style content URIs,
no speculative platform shims.

## Alternatives considered
Avalonia / cross-platform .NET UI — rejected: no requirement to run elsewhere; adds testing
matrix and design compromises.

## Consequences
Free use of Windows-specific APIs (paths, shell integration later). Porting later would be a
rewrite of the shell, not of Core (which stays plain net10.0 by construction).
