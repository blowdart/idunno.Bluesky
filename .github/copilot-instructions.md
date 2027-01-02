## Overview

`idunno.Bluesky` is a .NET 8/9/10 SDK for [Bluesky](https://bsky.social/) and the underlying
[AT Protocol](https://endpoints.bsky.app/#bluesky-app/description/introduction). The solution ships several NuGet packages layered on top of each other;
most work happens in `src/idunno.AtProto` (the AT Protocol/XRPC client) and `src/idunno.Bluesky` (the Bluesky-specific client built on top of it).
DTOs are built from the AtProto and Bluesky [lexicon]https://github.com/bluesky-social/atproto/tree/main/lexicons.

## Build, test, and lint

* Requires the .NET SDK pinned in `global.json` (SDK 11, rolling forward to the latest minor version). The solution file is `idunno.Bluesky.slnx`.
* Build (also runs all code + documentation analyzers): `dotnet build` from the repository root.
* Tests run on **Microsoft.Testing.Platform (MTP)**, selected by `global.json`, with xUnit v3. Use the [MTP `dotnet test` options](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-test-mtp) and the test application's `dotnet test --help` for framework-specific filters; do not assume VSTest option formats or interpret MTP exit code 5 as zero tests.
* Run the test suite: `dotnet test` from the repository root. By default this runs the net10.0 tests only (see below).
* Run a single test project: `dotnet test --project test/idunno.Bluesky.Test/idunno.Bluesky.Test.csproj`.
* Run a single test class: `dotnet test --project test/idunno.Bluesky.Test/idunno.Bluesky.Test.csproj --filter-class idunno.Bluesky.Test.PostBuilderTests`. Use `--filter-method` with a fully qualified method name for a single test.
* Tests multi-target `net8.0;net9.0;net10.0`, and every framework is always built. `test/Directory.Build.targets` makes only the net10.0 builds test applications unless `TestAllTargetFrameworks` is `true`, so plain `dotnet test` and Visual Studio's Test Explorer run net10.0 only and need only the .NET 10 runtime. For the builds it excludes, it also removes the `TestContainer` and `TestingPlatformServer` project capabilities that the test packages declare unconditionally; Test Explorer uses those to choose test sources and would otherwise try to run the excluded builds through VSTest. Inside Visual Studio (`BuildingInsideVisualStudio`), `test/Directory.Build.props` goes further and sets the test projects' `TargetFrameworks` to `TestTargetFrameworks` (net10.0 by default), so Visual Studio neither builds nor discovers the net8.0 and net9.0 test builds; command-line builds still compile every framework. Set `TestAllTargetFrameworks=true` (environment variable or `-p:`) for both the build and the test run to include net8.0 and net9.0; without it, `dotnet test --project <test project> --framework net8.0` fails with "No test projects were found". Anything that must cover every framework (`test.ps1 -Full`/`-AllFrameworks`, the release workflows, `benchmarks/capture.ps1`) sets it. CI runs one `ci-build.yml` matrix job per framework, each setting `TestTargetFrameworks` to its framework rather than passing `--framework`, which would also retarget the net10.0-only test projects; there is also a `Build and Test` job that the Development Branches ruleset requires and that passes only when every framework passed. The root `Directory.Build.targets` replaces Visual Studio's `CollectSuggestedVisualStudioComponentIds` design-time target so opening the solution does not prompt for the out-of-support .NET 8 and 9 runtimes; `test/Directory.Build.targets` must keep importing it.
* Build analyzers (SonarAnalyzer, PublicApiAnalyzers, documentation analyzers) run during `dotnet build`, and `<TreatWarningsAsErrors>` is on. The pre-commit gate also requires separate informational-severity style and analyzer checks; a clean build alone does not establish that informational diagnostics are clean.
* **CI builds `Debug`, not `Release`.** Some analyzers, notably the documentation analyzers (`CSENSE*`), only run in `Debug`, so a clean `Release` build proves nothing about CI.
* **Never trust an incremental build as a pre-commit gate.** If you have just built an individual project, a subsequent solution build reuses that result and silently skips its analyzers. Pass `--no-incremental`.
* **Windows toolchain discovery.** Do not assume build tools are on `PATH` or installed on `C:`. Before concluding that a toolchain is unavailable, inspect Visual Studio's registered installation locations and search other mounted drives for its environment scripts (such as `vcvars64.bat`) or required executables.

### GitHub Actions failed-test protocol

When a GitHub Actions workflow fails, especially its test stage:

1. Do not rerun, rerun failed jobs, or dispatch the workflow until the original failure has been fully diagnosed or the user explicitly authorizes a rerun.
2. Treat the original workflow attempt as perishable evidence. Before any rerun, record the workflow run ID, job IDs, attempt number, commit SHA, and failing check names. Retrieve the failed job logs with `gh run view <run-id> --log-failed`, inspect check-run annotations and summaries with `gh api`, and list and download all workflow artifacts, especially test-result, JUnit, TRX, coverage, and diagnostic artifacts. Save relevant output locally if GitHub only exposes it transiently.
3. Identify and record each failing test, target framework, test project, exception, and stack trace before taking recovery action.
4. If logs are unavailable because the run is still in progress, wait for the run to finalize. Do not rerun merely because one job is failed while another job remains in progress.
5. Only after preserving the evidence may a failed job be rerun. Report clearly that a rerun tests for flakiness but does not diagnose or fix the original failure.
6. If the original test name or failure details cannot be recovered, state that explicitly. Do not infer the failing test from aggregate counts or claim that a green rerun fixes the issue.
7. A PR may be merged only after the original failure has been diagnosed or explicitly accepted as an unresolvable infrastructure/flaky failure, the required checks pass on the final commit, and any required CodeQL/Copilot review conditions are satisfied.

Never use `gh run rerun --failed` as the first response to a failed CI test job. Preserve the original logs, annotations, artifacts, and failing-test identity first. A rerun can overwrite or obscure the diagnostic context.

## Requesting Copilot code review

This repository automatically runs Copilot code review. Before requesting another review, check for an existing review run on the PR's current head commit:

1. Read the current head SHA with `gh pr view <number> --repo <owner/repo> --json headRefOid --jq .headRefOid`.
2. Query `gh api repos/<owner>/<repo>/commits/<head-sha>/check-runs --paginate` and inspect checks named `copilot-pull-request-reviewer`. A `queued` or `in_progress` status means review is pending or running; do not request a duplicate.
3. Read completed review bodies with `gh api repos/<owner>/<repo>/pulls/<number>/reviews --paginate`, as well as inline review threads as described below. A successful check alone does not establish that there are no findings.

An empty `reviewRequests` or REST `requested_reviewers` list does **not** mean automatic review is unavailable or not running. Use the current-head check runs to determine execution status, and completed reviews/threads to determine findings.

When a manual review request is needed, run `gh pr edit <number> --repo <owner/repo> --add-reviewer '@copilot'`, then inspect both `reviewRequests` and current-head check runs. Do not claim that the manual request succeeded without evidence of assignment or a newly queued/running review. If neither is visible, report only that the request could not be verified; do not infer that automatic review is disabled. Do not use `gh pr review` to request Copilot: it submits a review as the authenticated user instead.

## Checking Copilot review findings

For every check of Copilot findings on a pull request, read the full history of Copilot review bodies **and** inline review threads. Review bodies can contain findings in sections such as "Previously missed" that have no inline comment; checking only new comments or unresolved threads is insufficient.

Report new findings, previously missed findings, and older findings that remain unaddressed. Check each finding against the current PR head before calling it addressed; an outdated or resolved thread alone does not prove the code is fixed, and an unresolved thread may already be fixed. Distinguish the finding's code status from its GitHub thread status.

## Pre-commit gate

### Disposable database prerequisites

Before **every full test run**, provision fresh, disposable PostgreSQL 17 and MySQL 8.4 Docker containers, plus a standalone Redis 7.4 container and a single node Redis 7.4 cluster. Do not start the suite with missing database configuration and rediscover the same prerequisite failures.

Use `pwsh -File ./test.ps1` for the local gate. By default it runs a fast incremental Debug build without analyzers
(shared compilation on), provisions the databases, verifies authenticated access from the runner, runs every test
project on net10.0 only (`-AllFrameworks` runs every framework), records timings/logs and cleans up. Its database passes run one test application at a time, and the Redis tests run last on their own. Use `pwsh -File ./test.ps1 -Full`
for the clean, analyzer-enabled build on every framework that matches CI; run it before committing, because the fast build does not run
the code, documentation or spelling analyzers.

When testing every framework (`-Full` or `-AllFrameworks`), `test.ps1` installs, or updates to the latest patch, the ASP.NET Core
runtime for each test target framework in a per-user folder (`LocalApplicationData/idunno.Bluesky/test-runtimes`) and points the tests
at it with `DOTNET_ROOT`. It also installs the SDK version `global.json` selects there and runs the tests with that folder's
`dotnet`, because `dotnet test` can point test hosts at the directory of the `dotnet` that launched them. Older runtimes therefore do not need to be installed machine-wide. Running every framework with plain
`dotnet test` and `TestAllTargetFrameworks=true` needs every target runtime installed machine-wide; use `test.ps1` instead of installing them.

* Set `LABELER_TEST_POSTGRESQL_CONNECTION` and `LABELER_TEST_MYSQL_CONNECTION` in the test process to administrative connections on those disposable servers. The labeler fixtures create and drop their own databases; never point them at a live labeler database or reuse production containers, credentials, or volumes.
* Set `AUTH_TEST_REDIS_CONNECTION` and `AUTH_TEST_REDIS_CLUSTER_CONNECTION` to StackExchange.Redis configuration strings for the disposable standalone server and cluster. The cluster must announce its published loopback port so clients can follow it. Redis store tests run against both, because only a cluster rejects scripts whose keys span hash slots.
* PostgreSQL, MySQL and Redis tests skip when their connection variables are missing in Visual Studio or plain `dotnet test`. `test.ps1` and the shared CI test action set `IDUNNO_TEST_REQUIRE_EXTERNAL_SERVICES=true` for tests that use `test/Shared/ExternalTestService.cs`, making a missing connection fail instead. Read connection variables through that helper in new tests. The separate Bot SDK provider step in CI rejects skips with `--fail-skips on`. Skipped database or Redis tests do not count as passing the gate.
* Use unique test-container names, generated temporary passwords, disposable storage, and loopback-only published ports. Verify authenticated database connections through the published ports from the test runner before launching the full suite; a running container or an in-container readiness probe alone is insufficient.
* Do not set `DOTNET_PROCESSOR_COUNT` or otherwise throttle test concurrency locally. `test.ps1` limits only how many test applications run at once (`--max-parallel-test-modules 1` for its database passes, then the Redis project on its own); xUnit parallelism inside each test application is the default. Labeler fixtures use bounded pools keyed by unique per-test databases and clear only their own pool before dropping the database. Do not disable pooling, clear all pools, change machine-wide TCP settings or weaken fixture isolation to work around resource exhaustion.
* Record the elapsed time and preserve the complete test log and database diagnostics. In a `finally` block, remove only the containers and disposable storage created for that run, including when tests fail. Do not report the commit gate as passed unless every required test passes.

These database prerequisites also apply to targeted runs that include PostgreSQL or MySQL labeler conformance tests, or Redis store tests.

Before *every* commit, run all of these from the repository root and require every step to be clean:

1. `dotnet build idunno.Bluesky.slnx -c Debug --no-incremental` — must report 0 warnings and 0 errors. This is the only step that restores and builds.
2. `dotnet test --no-build --no-restore` — every test in every test project must pass on every target framework. Plain `dotnet test` covers net10.0 only, so use `test.ps1 -Full`, which builds and tests every framework with private runtimes, for steps 1 and 2.
3. `dotnet format style idunno.Bluesky.slnx --no-restore --severity info --verify-no-changes` — must exit 0 with no outstanding style diagnostics.
4. `dotnet format analyzers idunno.Bluesky.slnx --no-restore --severity info --verify-no-changes` — must exit 0 with no outstanding analyzer diagnostics.

`test.ps1` covers the build and full-suite steps; run both `dotnet format` checks separately afterward. `dotnet format` has no `--no-build` option, so `--no-restore` is as far as it can skip.
Run the checks sequentially, not in parallel with each other or other build/test commands: concurrent workspace
loading can contend over generated files and produce misleading diagnostics. `--verify-no-changes` must remain
enabled so verification does not edit files. If workspace-loading warnings appear, rerun the affected check with
`--verbosity diagnostic` and investigate them before treating the result as conclusive.

Do not commit on the strength of a single project build, a `Release` build, an incremental build, a filtered test run, or a clean build without the informational checks. Those are for iterating; the full gate includes CI's build/test validation and the additional informational checks. If any step fails, fix it before committing rather than pushing and waiting for CI to tell you.

The build/test gate does not replace separate CI validation: run `trimTest.ps1` when changing package inventories,
trimming/AOT surfaces or their analysis projects. Validate changed Linux-only behavior on Linux; a Windows skip is not evidence that it works.

## Architecture

The SDK is layered; understanding the layers requires reading across `Agent`, `*Server`, and result types:

* **Two-layer API per protocol.** Each protocol has a low-level static `*Server` class (`AtProtoServer`, `BlueskyServer`) that wraps raw XRPC endpoints, and a stateful `*Agent` class (`AtProtoAgent`, `BlueskyAgent`) that layers session management, authentication, and background token refresh on top. `BlueskyAgent : AtProtoAgent : Agent`. Application code normally uses an agent.
* **Result wrapper, not exceptions, for HTTP outcomes.** API methods return `AtProtoHttpResult<T>`. Check `.Succeeded` and read `.Result`; HTTP/AT errors surface via the result (`.StatusCode`, `.AtErrorDetail`), not thrown exceptions. Exceptions are reserved for programming errors and unrecoverable states.
* **Feature-partial classes.** Both agents and servers are `partial` classes split into files/folders by feature area (`Repo`, `Server`, `Actions`, `Feed`, `Graph`, `Actor`, `Notifications`, `Chat`, `Bookmarks`, `Moderation`, etc.). Add a new endpoint by extending the relevant partial in its feature folder, not by growing one file.
* **Source-generated JSON.** Serialization is AOT/trimming-safe: `JsonSerializerIsReflectionEnabledByDefault` is `false` and types are registered in a `SourceGenerationContext` (`JsonSerializerContext`). New serializable types must be added to the appropriate context; do not rely on reflection-based `System.Text.Json`.
* **Packages.** `idunno.AtProto.Types` (base types) → `idunno.AtProto` (protocol client, Jetstream, DID/handle resolution) → `idunno.Bluesky` (Bluesky client). `idunno.AtProto.OAuthCallback` provides a local OAuth callback server; `idunno.Bluesky.AspNet.Authentication` provides ASP.NET auth handlers. Samples live in `samples/` (mostly console apps sharing `--handle`/`--password`/`--authcode` args and `Samples.Common`).

## Adding lexicon generated types

When adding a lexicon repository record, register both the concrete record type and its `AtProtoRepositoryRecord<TRecord>` envelope in the appropriate `SourceGenerationContext`. For example, register `Generator` and `AtProtoRepositoryRecord<Generator>` in `idunno.Bluesky`'s context. Repository APIs such as `GetBlueskyRecord<TRecord>` and `ListBlueskyRecords<TRecord>` deserialize the envelope, so registering only the record type is not sufficient; reflection-based serialization is disabled. Follow nearby registrations for `TypeInfoPropertyName` naming.

Register each type separately: the concrete record registration supports direct serialization and record values, while the envelope registration supports typed repository reads. For lexicon DTOs that are not repository records (such as definitions and views), register the DTO and any response/request models that use it as appropriate; they do not need a repository-record envelope.

Add serialization tests that deserialize a repository record through `AtProtoRepositoryRecord<TRecord>` using the library's configured source-generated serializer options. Testing the record type alone does not verify that the closed generic envelope has source-generated metadata.

For records derived from `BlueskyRecord`, also register the concrete type and its lexicon `$type` discriminator on `BlueskyRecord`, and test deserialization through the base type to verify polymorphic dispatch. This discriminator registration is separate from source-generation registration.

Each lexicon record must also declare its own `[JsonPolymorphic]` and `[JsonDerivedType(typeof(Self), "<lexicon-nsid>")]` metadata. Base-type polymorphism metadata does not ensure that serializing a value directly as its concrete type writes the lexicon `$type`. Keep these types non-sealed because `System.Text.Json` does not support polymorphism metadata on sealed types. Add a direct concrete-serialization test for every record that verifies the serialized `$type` equals its lexicon NSID; a data-driven test matrix is appropriate when adding or auditing multiple records.

### Adding XRPC endpoints

* **Directory layout.** Group endpoints by lexicon namespace in a feature directory with three subfolders:
  `<Feature>/Server/<Method>.cs` (partial `AtProtoServer`), `<Feature>/Agent/<Method>.cs` (partial `AtProtoAgent`), and
  `<Feature>/Defs/` for lexicon types. For example, `com.atproto.sync.getHostStatus` lives in `Sync/Server/GetHostStatus.cs`,
  `Sync/Agent/GetHostStatus.cs` and `Sync/Defs/HostDescription.cs`. Server and agent partials stay in the `idunno.AtProto`
  namespace; Defs types go in `idunno.AtProto.<Feature>`, with `#pragma warning disable IDE0130` around the namespace declaration.
* **Inline endpoint paths.** Write the XRPC path directly in the `endpoint` argument or request URI, for example
  `$"/xrpc/com.atproto.sync.getLatestCommit?did={Uri.EscapeDataString(did.Value)}"`. Do not add `const` endpoint fields.
* **Follow the lexicon.** Build parameters, outputs and errors from the lexicon JSON. List the lexicon's named errors in the
  method's `<remarks>`. Reuse an existing type when its shape matches the lexicon output (e.g. `Repo.Commit` for `{ cid, rev }`)
  rather than creating a duplicate.
* **Typed errors.** Map each lexicon-declared error for an implemented endpoint to an `AtErrorDetail` subclass. Reuse an
  existing mapped error where appropriate; otherwise add a typed error and register it with the appropriate mapper:
  `AtProtoError.Map`, `BlueskyError.Map`, or a package-specific mapper (create one if needed). Wire new mappers into the
  relevant client's mapper chain without dropping common mappings, preserve error details and leave unknown errors unchanged.
  Add mapper tests for each error's concrete type.
* **Open string enums.** A lexicon string with `knownValues` becomes a C# enum with a trailing `Unknown` member and a hand-written
  `JsonConverter` that maps unrecognised values to `Unknown` (see `AccountStatus` / `HostStatus`). Do not rely on
  `JsonStringEnumConverter`.
* **Serialization registration.** Register every new response or Defs type in `SourceGenerationContext`.
* **Binary and large responses.** `AtProtoHttpClient<T>` buffers responses and caps them at `MaximumResponseSize`, so do not use
  it for CAR files or blobs. Use the shared streaming helper in `Sync/Server/SyncStreamRequest.cs`, which returns a stream that owns,
  and disposes, the `HttpResponseMessage`. When a caller needs response metadata, return a disposable wrapper type (e.g. `BlobContent`).
* **Untrusted server data.** Values a server reports about content, such as `Content-Type` and `Content-Length`, are untrusted.
  Say so in the XML docs, and do not use them for security decisions.
* **Repo-scoped agent methods.** Agent methods that take a repository accept an `AtIdentifier`, then resolve the DID and PDS
  (see `ResolveSyncRepo`) before calling the server method.
* **Endpoint status docs.** When you implement, rename or remove an endpoint, update `docs/docs/endpointStatus.md`. Add or
  change the row in the matching protocol table and group (e.g. **Sync** under AT Protocol Endpoints), keeping rows in alphabetical
  order by endpoint. Link the endpoint to its lexicon JSON, and name the public agent method in the Class / Method column.

## Key conventions

* **Text file encoding and line endings.** Create new text files as UTF-8 without a byte-order mark (BOM). Use CRLF in Windows working trees, while respecting Git's line-ending normalization and `.gitattributes`.
  The default `text=auto` stores normalized LF in Git; `core.autocrlf=true` checks those files out as CRLF on Windows. LF in a committed file or GitHub diff is therefore expected and is not a CRLF violation.
  Do not raise review findings solely because normalized text files contain LF in Git, or add `-text` exceptions to bypass normalization. Preserve existing explicit `.gitattributes` exceptions.
  When checking line endings locally, use `git ls-files --eol` and `git check-attr text eol` to distinguish indexed content from working-tree content.
* **Public API tracking.** Public surface is tracked by the Roslyn `PublicApiAnalyzers` in `PublicAPI.Shipped.txt` / `PublicAPI.Unshipped.txt` per project. When you add, change, or remove a public member the build will fail until you update `PublicAPI.Unshipped.txt` accordingly.
  Public `record` types also generate `Equals`, `GetHashCode`, `ToString`, `<Clone>$`, `==` and `!=`. All of these must be listed
  in `PublicAPI.Unshipped.txt`, alongside the properties and their `init` accessors.
* **Add new doc files to the solution.** When you create a documentation file under `docs/`, add a `<File Path="..." />` entry for it to the matching `<Folder>` in `idunno.Bluesky.slnx`, keeping entries in alphabetical order, and add it to the relevant `toc.yml`.
* **Update the changelog.** Record user-visible changes to established packages under the unreleased section of `CHANGELOG.md`, grouped by package. For a package or project first introduced in the current unreleased version, keep its entry as a concise feature list: describe its capabilities, consolidate related work, and do not add per-revision fixes, changes, or breaking-change entries. Once the package has shipped, document subsequent user-visible changes in the normal release-note sections.
* **Third-party notices.** Whenever a dependency is added, removed, upgraded, or changes license, update `THIRD-PARTY-NOTICES.txt` for the affected distributed component. Keep dependency listings version-free and preserve any copyright or license text required for third-party code bundled in the repository.
* **Targeting & trimming.** Trimming/AOT (`IsTrimmable`, `IsAotCompatible`) is enabled for net9.0+ only (net8.0 is excluded). Keep new code trimming-safe.
* **Strong naming / InternalsVisibleTo.** Assemblies are strong-named (`key.snk`). Internal members are exposed to matching test projects via `InternalsVisibleTo` in the csproj, so internal types are testable.
* **Spelling.** A spell-check analyzer runs during build; add legitimate domain words to the shared `exclusion.dic` at the repo root rather than suppressing warnings inline.
* **Do not edit build/config infrastructure** (`.editorconfig`, `.gitignore`, `global.json`, `Directory.Build.props`/`.targets`, `Directory.Packages.props`, `nuget.config`) unless explicitly asked. Dependency changes are maintainers-only.

## C# style

* Target the latest C# language version (currently C# 13); do not use preview language features.
* Apply the formatting in `.editorconfig`. Use file-scoped namespaces and single-line `using` directives.
* **Follow style while writing code, not only at the commit gate.** Informational-severity style diagnostics do not fail the build, so a clean build does not prove code follows style. Write new and changed code to satisfy every `.editorconfig` rule, including informational ones. After changing a project, run `dotnet format style <project> --no-restore --severity info --verify-no-changes` and `dotnet format analyzers <project> --no-restore --severity info --verify-no-changes` on it, and fix every finding before moving on. Rules that are easy to miss include:
  * IDE1006 naming: private and internal `static` fields, including `static readonly` ones, use an `s_` prefix (e.g. `internal static readonly TimeSpan s_requestDeadline`); instance fields use `_camelCase`; `const` fields keep PascalCase.
  * IDE0028 / IDE0300–IDE0305: use collection expressions, including constructor arguments through `with(...)` (e.g. `HashSet<string> names = [with(StringComparer.Ordinal)];`).
* Follow IDE0007/IDE0008 and the repository's `csharp_style_var_*` settings. Prefer explicit types; do not use `var` where the configured rules prefer a declared type.
* When a parameter or argument list wraps across lines, put each parameter or argument on its own line, including the first. Apply this to declarations, constructors and calls.
* Use named arguments when calling methods or constructors with four or more parameters, including optional parameters, so long calls are understandable without consulting their declarations. Expanded `params` elements remain positional when they cannot be named individually.
* Document private and internal classes and methods as well as public APIs. Explain their purpose and important invariants, not merely what their names already say.
* Put the opening brace of a block on its own new line; keep a method's final `return` on its own line.
* Prefer pattern matching and switch expressions. Use `nameof` instead of string literals for member names.
* Use `?.` where applicable (e.g. `scope?.Dispose()`) and `ObjectDisposedException.ThrowIf` for disposal guards.
* Follow IDE0290: prefer primary constructors where possible (e.g. `PagedCidCollection(IList<Cid> list, string? cursor = null) : ReadOnlyCollection<Cid>(list)`),
  and positional records for internal response models (e.g. `internal sealed record ListReposResponse([property: JsonRequired] List<HostedRepository> Repos, string? Cursor);`).
  Simple argument validation can remain in field or property initializers and is not, by itself, a reason to avoid a primary constructor.
  Keep an explicit constructor when it needs different accessibility from the type (such as an `internal` constructor on a public type), or when cross-argument validation or multi-step initialization is clearer in a constructor body.
* Every public API needs XML doc comments following the guidance in [`docs.instructions.md`](instructions/docs.instructions.md), which is applied automatically to `*.cs` files.

### Nullable reference types

* Nullable is enabled repo-wide. Declare variables non-nullable and validate `null` at entry points.
* Use `is null` / `is not null`, never `== null` / `!= null`.
* Trust the null annotations — don't add null checks the type system says are unnecessary.

## Regression and side-effect review

Before considering a change complete, identify the assumptions and invariants it touches. Check whether behavior can vary with call order, state or cache lifetime, configuration, input shape, or API path. Add focused regression tests for the relevant boundary cases, then review the full diff for unintended effects on adjacent behavior. Do not stop after making only the reported case pass; choose checks that are relevant to the change rather than attempting every possible combination.

## Testing conventions

* Prefer official Microsoft packages (such as `Microsoft.Extensions.Diagnostics.Testing` for metrics/logging test collectors and `Microsoft.Extensions.Time.Testing` for fake time providers) over hand-rolling custom test helpers or factories.
* Tests whose behavior depends on time must use `FakeTimeProvider`, with the same clock used to generate timestamps and evaluate deadlines. Use a fixed initial instant rather than seeding from `UtcNow`. Timestamps used only as inert data do not require fake time.
* Wait for explicit timer-registration or operation-phase signals before advancing fake time. Do not use sleeps, polling, elapsed-duration assertions, or short real-time deadlines to establish ordering.
* Use explicit synchronization for concurrency tests; fake time does not control task scheduling.
* Real-time timeouts are permitted as hang watchdogs, not as evidence of correctness. Database-clock tests must control persisted deadlines using database time rather than assuming application and database clocks agree.
* Any new library clock or synchronization seams added solely for testing must remain internal, with no public API changes.
* Tests use the xUnit v3 SDK (`xunit.v3`).
* Don't emit `// Arrange` / `// Act` / `// Assert` comments. Match the method naming and casing of nearby tests.
* Prefer a single `[Theory]` with `[InlineData]`/`[MemberData]` over many near-duplicate `[Fact]` methods.
* Test projects are split by purpose: `*.Test` (unit), `*.Serialization.Test` (JSON (de)serialization, often against captured responses), and `*.Integration.Test` (uses `TestServerBuilder` to stand up a mock server).
* Add endpoint tests to the matching `*.Integration.Test` project, using `TestServerBuilder`. Assert the request path and query
  parameters, a successful response, and the expected typed `AtErrorDetail` for each lexicon error. A test that asserts on
  `Content-Length` must set it explicitly, because `TestServer` does not send it by default.
* Any code you commit must build cleanly and keep related tests passing. Actually run the build and the affected tests to confirm — don't assume a fix works.

## Checkin conventions

* Run the pre-commit gate above (full `Debug` `--no-incremental` solution build, whole test suite, and sequential informational style/analyzer verification) and require it to be clean before committing. Never commit on the strength of a partial or incremental build.
* **Branch naming.** When the branch-creation mechanism supports slash-separated names, name new work branches `wip/{github-username}/{short-kebab-case-subject}` (for example, `wip/blowdart/add-feed-filter`). Determine the username from the authenticated GitHub account; do not guess it. Keep the subject concise and descriptive. If the mechanism requires a different format, follow its constraints; do not use raw Git commands or other workarounds to force the requested format.
* Do not make verbose commit messages. Use the imperative mood and keep it short (e.g., "Add X", "Fix Y", "Update Z").
* Never commit directly to `main`. Use a feature branch and open a pull request. The PR description should summarize the change, link to any relevant issues, and note any breaking changes.
* Never create unsigned commits. All commits must be signed with a GPG key or SSH key.
* If commit signing fails because the configured signer (including 1Password) requires interaction or returns an error, stop and report the error. Do not retry, change signing methods or configuration, or delegate a retry. Wait for explicit user instructions in the active session; if the user instructs you to try again, resume the signing attempt. Do not work around signing failures or commit unsigned.
* **Verifying signatures.** Trusted signing keys are listed in `.ssh-allowed-signers` (see `.ssh-allowed-signers.md`). Verify with a per-command override and make no global or repository git configuration changes: `git -c gpg.ssh.allowedSignersFile=.ssh-allowed-signers log -1 --format='%h %G? %GS' <rev>`. `G` is a good signature from a trusted key, `U` is a good signature from a key that is not listed, and `N` is normally no signature. Without an allowed-signers file some git versions also report `N` together with a `gpg.ssh.allowedSignersFile` error, so check the commit's `gpgsig` header (`git cat-file -p <rev>`) before concluding that a commit is unsigned.
