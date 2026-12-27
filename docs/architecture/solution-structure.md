# Solution structure

[Architecture](overview.md) · [Allowed references](dependency-rules.md)

## Today

[Adminbot.sln](../../Adminbot.sln) contains the root [web application](../../Adminbot.csproj),
[Domain](../../src/Adminbot.Domain/Adminbot.Domain.csproj), [Application](../../src/Adminbot.Application/Adminbot.Application.csproj)
and the non-publishable [xUnit suite](../../Adminbot.Tests/Adminbot.Tests.csproj). The suite explicitly
compiles only top-level `*.cs` files. [Shared library defaults](../../src/Directory.Build.props) enable
nullable analysis without changing the transitional executable. The root `Domain/` still contains
adapters; namespace alone is not evidence that a type is in the new Domain assembly.

The first read-only slice is [GetClientDownloadMenu](../../src/Adminbot.Application/ClientDownloads/GetClientDownloadMenu.cs).
Domain defines supported targets. Application selects ordered options from the validated destination
and current switch. [ClientDownloadFlow](../../Services/ClientDownloadFlow.cs) in the root host reads
the live switch and owns localization, fixed URLs, callback formatting and the single Telegram send.
Bot-specific access, acknowledgement and disabled replies stay at their original boundaries.
No release lookup, configuration write or state transition is part of this query.

For pricing, [the catalog adapter](../../Services/XuiV3PurchaseService.cs) resolves eligibility and
two rates from one catalog. [Domain pricing](../../src/Adminbot.Domain/Pricing) handles unit arithmetic;
[StorefrontQuote](../../src/Adminbot.Application/Pricing/StorefrontQuote.cs) computes a gross selling
price and cost. [The storefront adapter](../../Services/TenantStorefrontPricing.cs) maps one bot's
settings, including manual service/plan keys. [DiscountTerms](../../src/Adminbot.Domain/Discounts/DiscountTerms.cs)
is numerical only. The existing discount service still checks the authenticated quote, locks the
code and reserves it in the same transaction as the order. No second writer or pricing of paid orders.

## Destination, not a list of files to scaffold immediately

```text
Adminbot.sln
src/
  Adminbot.Domain/          business types, invariants and pure policies
  Adminbot.Application/     modules, use cases, contracts, validators and ports
  Adminbot.Persistence/     EF Core, migrations, transaction and query adapters
  Adminbot.Infrastructure/  XUI, payment, site, filesystem and other external adapters
  Adminbot.Telegram/        receivers, callbacks, keyboards, localization, message transport
  Adminbot.Web/             HTTP endpoints, webhook parsing and response mapping
  Adminbot.Workers/         scheduling, leases, bounded execution and shutdown
  Adminbot.Host/            only production executable; DI and configuration composition
tests/
  Adminbot.UnitTests/
  Adminbot.IntegrationTests/
  Adminbot.ContractTests/
  Adminbot.EndToEndTests/
  Adminbot.ArchitectureTests/
  Adminbot.TestSupport/     shared test library, not a test runner
releases/
  unreleased/               reviewed change fragments
  versions/                 published notes per audience
```

Module folders are created only in layers that need them. For example, an
`Application/Renewals/ConfirmRenewal/` slice contains the command, validator, handler and result.
Domain owns the target calculation; Persistence implements the claim port. A Telegram presenter
renders the result. A worker can request reconciliation without referencing a presenter.

## Transition constraints

1. Before adding nested projects, exclude `src/**` and `tests/**` from all root SDK compile,
   resource and content globs, including nested build output. Keep existing tests discovered;
   update [release verification](../../scripts/verify-release.sh) to prove discovery and results
   for every active suite in the same change. Never compile a source file in two projects.
2. Keep the root project as the executable and compatibility adapter until phase 15. Move composition
   into the final Host only with the solution, startup project, migration commands, test hosts,
   packaging, service entry point and rollback checks updated together. Never start both hosts.
3. Introduce `global.json`, `Directory.Build.props`, `Directory.Build.targets`,
   `Directory.Packages.props` and compiler/editor rules incrementally. Preserve resolved versions;
   do not bundle dependency upgrades with an extraction. New projects enable nullable analysis.
4. Keep `Assets/` and Persian resources intact. `Data/` is persistent environment state,
   never release content. The seven-file configuration layout is [phase 3](../refactoring/ROADMAP.md),
   not a prerequisite for loading the two files currently used. No test project or test support
   dependency may enter the production reference graph or publish output.
