# XenoAtom.Graphics

A modern, low-level graphics library for .NET powered by Vulkan.

Pre-release project. Remove this line at stable release.

Paths/commands below are relative to this directory.

## Orientation

- Library: `src/XenoAtom.Graphics/`
- Tests: `src/XenoAtom.Graphics.Tests/` (MSTest, they need a Vulkan driver; CI runs them on Lavapipe)
- Sample: `src/VkCube/`
- Docs to keep in sync with behavior: `readme.md` and the docs under `doc/` (e.g., `doc/**/*.md`)

## Build & Test

```sh
# from the project root (this folder)
cd src
dotnet build -c Release
dotnet test -c Release
```

All tests must pass and docs must be updated before submitting.

## Contribution Rules (Do/Don't)

- Keep diffs focused; avoid drive-by refactors/formatting and unnecessary dependencies.
- Follow existing patterns and naming; prefer clarity over cleverness.
- New/changed behavior requires tests; bug fix = regression test first, then fix.
- All public APIs require XML docs (avoid CS1591) and should document thrown exceptions.

## C# Conventions (Project Defaults)

- Naming: `PascalCase` public/types/namespaces, `camelCase` locals/params, `_camelCase` private fields, `I*` interfaces.
- Style: file-scoped namespaces; `using` outside namespace (`System` first); `var` when the type is obvious.
- Nullability: enabled — respect annotations; use `ArgumentNullException.ThrowIfNull()`; prefer `is null`/`is not null`; don't suppress warnings without a justification comment.
- Exceptions: validate inputs early; throw specific exceptions (e.g., `ArgumentException`/`ArgumentNullException`) with meaningful messages.
- Async: `Async` suffix; no `async void` (except event handlers); use `ConfigureAwait(false)` in library code; consider `ValueTask<T>` on hot paths.

## Vulkan

- Vulkan only, through `XenoAtom.Interop.vulkan`. Do not add other backends or windowing dependencies to the library.
- Tests must run clean under the Khronos validation layers when they are installed: a validation error is a bug.
- Keep the library independent of any window system or OS project: platform-specific presentation plugs in through its public extension points.
- State which thread may call an API and who owns each native handle in its XML docs.

## Performance / AOT / Trimming

- Minimize allocations (`Span<T>`, `stackalloc`, `ArrayPool<T>`, `StringBuilder` in loops); recording and submitting commands must not allocate in steady state.
- Keep code AOT/trimmer-friendly: avoid reflection; prefer source generators; use `[DynamicallyAccessedMembers]` when reflection is unavoidable.
- Use `sealed` for non-inheritable classes; prefer `ReadOnlySpan<char>` for parsing.

## API Design

- Follow .NET guidelines; keep APIs small and hard to misuse.
- Prefer overloads over optional parameters (binary compatibility); consider `Try*` methods alongside throwing versions.
- Mark APIs `[Obsolete("message", error: false)]` before removal once stable (can be skipped while pre-release).

## Git / Pre-Submit

- Commits: commit after each self-contained logical step; imperative subject, < 72 chars; one logical change per commit; reference issues when relevant; don't delete unrelated local files.
- Commit subjects must start with a dotnet-releaser autolabel prefix: `Breaking Change`, `Add`, `Fix`/`Bugfix`, `Enhance`/`Refactor`, `Improve Perf`, `Add`/`Improve`/`Fix`/`Update` followed by `ci`/`doc`/`test`/`example`/`translation`/`accessibility`, or `Update Depend...`/`Bump <dependency>` for dependencies. Put any GitHub issue reference at the end in parentheses, e.g. `Fix parser error (#18)`.
- Checklist: each self-contained step is committed; build+tests pass; docs updated if behavior changed; public APIs have XML docs; changes covered by unit tests.

## Local References

- This project is using several packages with source code that can be available locally for code inspection / documentation:
  - `XenoAtom` libraries (`XenoAtom.Interop`, `XenoAtom.Allocators`, `XenoAtom.Collections`, `XenoAtom.ShaderCompiler`...etc.) at `..` (e.g. `../XenoAtom.Interop/`).
  - `XenoAtom.Melody` at `../XenoAtom.Melody/`: an OS that will provide its own swapchain on top of this library.
