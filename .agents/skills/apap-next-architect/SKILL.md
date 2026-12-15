---
name: apap-next-architect
description: Architecture guardrails, 4-layer dependency boundaries, and C1-C10 veto redlines for APAP-NEXT.
---
# apap-next-architect

1. Read `docs/ARCHITECTURE.md` and `docs/ROADMAP.md` before modifying code; treat `docs/INCEPTION_REPORT.md` as the baseline specification.
2. Enforce strict 4-layer one-way dependencies (`Core` -> `Windows` / `Games/*` -> `Plugins/*` -> `Desktop` / `web`).
3. Validate every change against **C1–C10** (live-screen truth, resilient per-stuck-point recovery, zero bloat abstraction, subtraction first, pure-algorithm tests only, zero hot-path blocking I/O, independent panic/key-release watchdog, no environment gates, centralized i18n copy without disclaimers, and multi-locale template/OCR config defaulting to `zh-CN`).
4. Verify with `dotnet build ApapNext.sln` and `dotnet run --project tests/Core.Tests/Apap.Core.Tests.csproj --no-build`.
