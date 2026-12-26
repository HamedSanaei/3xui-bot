# ADR 009 — Technology and operational defaults

**Status:** Accepted · [Engineering conventions](../../CONTRIBUTING.md)

## Context

The current .NET 10 host already supplies DI, logging and worker lifetimes. A rewrite of all
libraries at once would obscure behavior changes. These are targets, not packages installed here.

## Decision

- Use .NET 10 / C# 14, built-in DI, a small application dispatcher and FluentValidation at input
  boundaries. Use manual mappings for identities and money; consider Mapperly for proven repetition.
- Use EF Core in Persistence. Use IHttpClientFactory and Microsoft.Extensions.Http.Resilience
  where suitable, with explicit operation policies. Keep legacy cookie sessions isolated.
  No global POST retry, hedging or replay after an ambiguous external mutation.
- Use BackgroundService with durable state, TimeProvider for time and IMemoryCache for
  replaceable data. Do not introduce a second scheduler by default.
- Use ILogger with structured, redacted fields. Preserve durable financial audit and backup
  semantics. Add OpenTelemetry incrementally; Prometheus/Grafana are optional consumers.
- Centralize build/package rules, analyzers and editor settings incrementally. Enable nullable
  in new projects; migrate legacy code under tests.

## Consequences and verification

Review each new dependency for need and operational cost. Check the resolved graph, warnings,
Linux publish, HTTP request counts under faults and absence of sensitive data in telemetry.
No SDK-specific type enters a domain rule.
