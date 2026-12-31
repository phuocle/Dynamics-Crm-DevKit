# Analyzer Development Rules

Apply these rules to any analyzer development work in
`DynamicsCrm.DevKit.Analyzers/` — before and while changing analyzer code.

## Structure

| Path | Purpose |
|---|---|
| `DynamicsCrm.DevKit.Analyzers/` | Analyzer project targeting `netstandard2.0` |
| `DynamicsCrm.DevKit.Analyzers/CrmAnalyzers/` | Analyzer implementations |
| `DynamicsCrm.DevKit.Analyzers/Core/` | IDs, descriptors, base classes, and helpers |
| `DynamicsCrm.DevKit.Analyzers.UnitTests/Tests/` | MSTest + Roslyn analyzer tests |
| `DynamicsCrm.DevKit.Analyzers.UnitTests/Verifier/` | `CSharpAnalyzerVerifier<T>` |
| `DynamicsCrm.DevKit.Tests/TestAnalyzers/` | Visual Studio integration samples |
| `DynamicsCrm.DevKit.Wiki/analyzer/` | Analyzer documentation (`DEVKITxxxx.md`) |

The current analyzer range is `DEVKIT1001` through `DEVKIT1021` (21 analyzers).

## Before changing an analyzer

Read:

1. `Core/DiagnosticIdentifiers.cs`.
2. `Core/DiagnosticDescriptors.cs`.
3. `Core/AnalyzerHelper.cs` and any helper used by the analyzer.
4. The corresponding file under `CrmAnalyzers/`.
5. Existing unit tests, integration sample, and documentation for the same
   diagnostic ID.

## Implementation and tests

- All analyzers inherit `BaseDiagnosticAnalyzer`.
- Keep identifiers, descriptors, implementation, tests, integration sample,
  and documentation aligned.
- Unit tests use MSTest with the Roslyn analyzer test framework. Use `[|code|]` markup
  for expected diagnostics when appropriate.
- Each supported diagnostic ID must have a matching `DEVKITxxxx.cs`
  integration sample under `TestAnalyzers/`.
- AI cannot validate Visual Studio integration behavior; ask the user to
  verify that portion manually.

## Verification

Execute the devkit-skill-build-analyzer skill. If only a narrow test is
needed during iteration, run it first, but complete the analyzer workflow
before handoff.

When adding a new analyzer, also update:

- `DiagnosticIdentifiers.cs` and `DiagnosticDescriptors.cs`.
- The analyzer implementation and unit test.
- The `TestAnalyzers/DEVKITxxxx.cs` integration sample.
- `DynamicsCrm.DevKit.Wiki/analyzer/DEVKITxxxx.md` and `DynamicsCrm.DevKit.Wiki/Analyzers.md`.
- `DynamicsCrm.DevKit.Analyzers/README.md` and `AnalyzerReleases.Unshipped.md`.
