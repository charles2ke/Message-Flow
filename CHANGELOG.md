# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- In all four ports: middlewares for validation, metrics, timeouts, retries and circuit breaking; a handler
  registry with ordering, conditions, discovery and duplicate detection; notifications with sequential
  and parallel strategies; chains without a response and streamed responses; an unhandled-request sink;
  and the export of a composition as JSON or Mermaid.
- `MessageFlow.DependencyInjection`, an optional NuGet package registering chains and notification
  handlers in `Microsoft.Extensions.DependencyInjection`, with assembly scanning and scoped handlers.
  The other ports document container recipes instead.
- A conformance suite: the scenarios in `conformance/scenarios.json` run in the tests of every port.
- A guide for migrating from MediatR.
- A dependency-free Python 3.9+ implementation of the core pipeline API.
- A dependency-free Node/TypeScript implementation of the core pipeline API.
- A GitHub Pages site with a Swagger UI playground, served by the JavaScript port in the browser.
- Release automation for the Python and Node ports: pushing a `v*` tag now publishes the PyPI
  distribution and the npm package with the tag version.
- Enterprise and compliance material: `ENTERPRISE.md` (licensing, data handling, operational
  characteristics, supply-chain controls, governance and framework mapping), a real vulnerability
  disclosure policy in `SECURITY.md` with response targets and a support window, plus
  `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md`, `SUPPORT.md`, `CODEOWNERS`, issue forms and a pull
  request template.
- Supply-chain hardening: an OpenSSF Scorecard workflow, CodeQL analysis extended to the Java,
  Python and TypeScript ports, and an SPDX SBOM, signed build provenance attestations and npm
  publish provenance for every release.

### Changed

- The C# library now multi-targets `net8.0` and `net10.0`, so existing .NET 8 consumers keep
  working; the tests, samples and benchmarks target `net10.0` and the workflows install only the
  .NET 10 SDK.
- The npm package is now published as `@charles2ke/messageflow`; npm rejects the unscoped
  `messageflow` name because the unrelated `message-flow` package already exists.
- A chain fallback is now bound to the pipeline directly, removing one delegate call per request
  that reaches the fallback.
- CI is cheaper: workflow runs are cancelled when superseded, the per-port workflows only run when
  their directory changes, dependencies are cached, and the README job reuses the coverage artifact
  instead of running the test suite a second time.
- The landing page language cards of the site are generated from `docs/public/languages.js`, the
  same catalogue the playground serves.

## [1.0.0] - 2026-08-28

### Added

- Async-first, immutable Chain of Responsibility pipelines for .NET 8.
- Reusable, inline, middleware-style, branching, and composable handlers.
- Optional fallbacks, structured logging, tracing, and cancellation support.
- A dependency-free Java 17 implementation of the core pipeline API.

[Unreleased]: https://github.com/charles2ke/Message-Flow/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/charles2ke/Message-Flow/releases/tag/v1.0.0
