# ADR 0004: Local-first catalog, no cloud services

## Context
Photographs are private by default. Organizers that require accounts or cloud processing
create surveillance risk, cost, and availability dependencies.

## Decision
The organizer is fully functional offline. Catalog, thumbnails, search indexes, embeddings,
and any AI inference stay on-device. No telemetry, analytics, remote logging, accounts,
paid APIs, or cloud recognition/OCR — ever, at any milestone. Optional local AI runs through
loopback to locally installed engines only (docs/local-ai.md).

## Alternatives considered
Cloud AI enrichment (rejected: privacy + availability + recurring cost).

## Consequences
Some features (semantic search quality) depend on local hardware; mitigated by the
three-level intelligence split with CPU-capable defaults.

## Revisit conditions
None.
