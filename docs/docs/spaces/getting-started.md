# Getting started with Spaces in .NET

[Spaces overview](index.md) · [Data and records](data.md) · [Shared ASP.NET calendar](calendar.md)

This walkthrough creates a personal space, writes one note, and reads it back through an authenticated space session. It deliberately uses a test account's full password to keep the first experiment small. It is not a production authentication design or an application-owned permission model.

For a complete web application where the app makes owner/editor/viewer decisions, follow the separate [shared ASP.NET calendar walkthrough](calendar.md), including its identity, OAuth, hosting and role setup. Its source is [Samples.AspNetCalendar](https://github.com/blowdart/idunno.Bluesky/tree/main/samples/Samples.AspNetCalendar).

## 1. Prepare an account, host and SDK

You need:

* The .NET SDK pinned by this repository's `global.json`, and Git if building from source.
* A **test account on a PDS that supports the Spaces public beta**. Existing network accounts can use Spaces when their host supports it; a dedicated alpha PDS is no longer required. Confirm support with the host operator if unsure.
* The account's handle, its PDS HTTPS base URL, and its **full account password**, not an app password. If the account requires a second factor, obtain its current authentication code as well.
* A build of `idunno.AtProto` containing the Spaces APIs. Do not assume an older NuGet package includes them.

Use the source checkout for the commands below. If you do not already have it:

```powershell
git clone https://github.com/blowdart/idunno.Bluesky.git
Set-Location idunno.Bluesky
```

From the repository root, create a separate console project next to the checkout and reference the SDK project:

```powershell
dotnet --version
dotnet new console --name SpacesQuickstart --output ..\SpacesQuickstart --framework net10.0
dotnet add ..\SpacesQuickstart\SpacesQuickstart.csproj reference .\src\idunno.AtProto\idunno.AtProto.csproj
```

The sibling directory keeps this experiment outside the SDK solution and its build conventions. Run later commands from the repository root too. `dotnet run` will restore and build the console application and its project reference.

The example uses development NSIDs `com.example.notes` and `com.example.note`, whose illustrative [space and record Lexicons](data.md#spaces-collections-and-record-addresses) are shown in the data guide. They are not published schemas or SDK-provided types. For a deployed interoperable app, choose a namespace you control and publish its Lexicons. Check your host's requirements for resolving custom space types; the example's `validate: false` record write does not bypass host policy or make a missing schema resolvable.

## 2. Configure credentials without putting them in source

In PowerShell 7, set these variables for this shell only, replacing the host and handle with your test account:

```powershell
$env:SPACES_PDS = "https://your-spaces-pds.example"
$env:SPACES_HANDLE = "your-test-account.example"
$env:SPACES_PASSWORD = Read-Host "Full test-account password" -MaskInput
# Only if required by the account:
# $env:SPACES_AUTH_FACTOR = Read-Host "Authentication code" -MaskInput
```

Do not commit passwords, tokens or local credential files. Environment variables are a convenience for this local experiment, not a production secret store. The password still exists in process memory; use a disposable account, and use [OAuth](access.md#authentication) for a real application.

## 3. Replace the console program

Replace `..\SpacesQuickstart\Program.cs` with the following **complete single-file program**, including its record and JSON context declarations. There are no implicit agent, space, DTO or cancellation-token variables.

The example creates a fresh space on each run rather than treating every failed lookup as “not found.”

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto;
using idunno.AtProto.Repo;
using idunno.AtProto.Space;

string pds = ReadRequiredVariable("SPACES_PDS");
string handle = ReadRequiredVariable("SPACES_HANDLE");
string password = ReadRequiredVariable("SPACES_PASSWORD");
string? authFactor = Environment.GetEnvironmentVariable("SPACES_AUTH_FACTOR");
CancellationToken cancellationToken = CancellationToken.None;

using AtProtoAgent agent = new();
AtProtoHttpResult<bool> login = await agent.Login(
    identifier: handle,
    password: password,
    authFactorToken: authFactor,
    service: new Uri(pds, UriKind.Absolute),
    cancellationToken: cancellationToken);

if (!login.Succeeded || !login.Result)
{
    Console.Error.WriteLine($"Login failed ({login.StatusCode}): {login.AtErrorDetail?.Message}");
    return 1;
}

try
{
    Nsid spaceType = new("com.example.notes");
    Nsid collection = new("com.example.note");
    AtProtoHttpResult<SpaceAtUri> creation = await agent.CreateSpace(
        spaceType: spaceType,
        policy: new PersonalSpacePolicy(),
        skey: TimestampIdentifier.Next(),
        cancellationToken: cancellationToken);

    if (!creation.Succeeded)
    {
        Console.Error.WriteLine($"Space creation failed ({creation.StatusCode}): {creation.AtErrorDetail?.Message}");
        return 1;
    }

    SpaceAtUri space = creation.Result;
    Console.WriteLine($"Created personal space: {space}");

    JsonSerializerOptions jsonOptions = AtProtoJsonSerializerOptions.Create(
        options => options.TypeInfoResolverChain.Insert(0, NotesJsonContext.Default));
    Note note = new("My first permissioned note", DateTimeOffset.UtcNow);
    RecordKey recordKey = TimestampIdentifier.Next();

    AtProtoHttpResult<CreateRecordResult> written = await agent.CreateSpaceRecord(
        space: space,
        record: note,
        jsonSerializerOptions: jsonOptions,
        collection: collection,
        rkey: recordKey,
        validate: false,
        cancellationToken: cancellationToken);

    if (!written.Succeeded)
    {
        Console.Error.WriteLine($"Write failed ({written.StatusCode}): {written.AtErrorDetail?.Message}");
        return 1;
    }

    SpaceAtUri recordUri = new(
        spaceDid: space.SpaceDid,
        spaceType: space.SpaceType,
        spaceKey: space.SpaceKey,
        authorDid: agent.Credentials.Did,
        collection: collection,
        recordKey: recordKey);
    Console.WriteLine($"Created record: {recordUri}");

    await using SpaceSession session = agent.BeginSpaceSession(space);
    AtProtoHttpResult<AtProtoRepositoryRecord> read = await session.GetRecord(
        uri: recordUri,
        cancellationToken: cancellationToken);

    if (!read.Succeeded)
    {
        Console.Error.WriteLine($"Read failed ({read.StatusCode}): {read.AtErrorDetail?.Message}");
        return 1;
    }

    Note? fetched = read.Result.Value?.Deserialize<Note>(jsonOptions);
    if (fetched is null)
    {
        Console.Error.WriteLine("The response did not contain a note value.");
        return 1;
    }

    Console.WriteLine($"Read back: {fetched.Text}");
    return 0;
}
catch (SpaceException exception)
{
    Console.Error.WriteLine($"Spaces verification failed ({exception.Code}): {exception.Message}");
    return 1;
}

/// <summary>Reads a required local configuration value.</summary>
/// <param name="name">The environment variable to read.</param>
/// <returns>The nonempty configuration value.</returns>
static string ReadRequiredVariable(string name)
{
    string? value = Environment.GetEnvironmentVariable(name);
    if (string.IsNullOrWhiteSpace(value))
    {
        throw new InvalidOperationException($"Set {name} before running the example.");
    }

    return value;
}

/// <summary>Contains one note in the example notes space.</summary>
/// <param name="Text">The note's text.</param>
/// <param name="CreatedAt">The creation timestamp.</param>
[JsonPolymorphic]
[JsonDerivedType(typeof(Note), "com.example.note")]
internal record Note(
    [property: JsonRequired] string Text,
    [property: JsonRequired] DateTimeOffset CreatedAt) : AtProtoRecord;

/// <summary>Provides metadata for note values and typed repository envelopes.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Note))]
[JsonSerializable(typeof(AtProtoRepositoryRecord<Note>))]
internal sealed partial class NotesJsonContext : JsonSerializerContext;
```

This writes to the authenticated account's repository inside the new space. The personal policy admits its authority, not arbitrary other accounts. `BeginSpaceSession` lazily obtains and manages a credential; `GetRecord` performs the authenticated individual-record read. Ending the `await using` scope releases the session, and `using` releases the agent.

The DTO context is necessary even though the example is not published with AOT. The write explicitly composes the custom metadata with the protocol serializer; the read deserializes the returned record value, not the entire response, into `Note`. Read [source-generated record JSON](data.md#custom-record-dtos-and-source-generated-json) before adding your own types.

## 4. Run and check the result

From the repository root:

```powershell
try
{
    dotnet run --project ..\SpacesQuickstart\SpacesQuickstart.csproj
}
finally
{
    Remove-Item Env:\SPACES_PASSWORD -ErrorAction SilentlyContinue
    Remove-Item Env:\SPACES_AUTH_FACTOR -ErrorAction SilentlyContinue
}
```

On success, output identifies the new `at:space/...` space, its full record URI, and `Read back: My first permissioned note`. The space URI has an authority, type and key; the record URI additionally has its author, collection and record key. Here the authority and author are the same account. In a shared space they need not be.

Each run leaves a new personal space and note on your test PDS. Retain the printed space URI if you want to inspect or remove it later. Dispose of the test data when finished: on an authenticated agent, `DeleteSpace(space, cancellationToken: cancellationToken)` removes that space and its authority repository; check its HTTP result. For a failed write with an uncertain network outcome, inspect the printed space and the chosen record identity before retrying instead of assuming no write happened.

If it fails:

| Symptom | Check |
| --- | --- |
| `InvalidToken` / `Bad token scope` | Confirm you supplied a full test-account password, not any kind of app password; OAuth needs suitable `space:` permissions. |
| Endpoint not found or unsupported policy | Confirm the PDS supports the current Spaces beta and the chosen policy. |
| Custom type cannot be resolved or validated | Check the host's Lexicon requirements; publish your owned space/record Lexicons rather than assuming development NSIDs are registered. |
| HTTP authorization error | Inspect `StatusCode` and `AtErrorDetail`; account login and space access are different checks. |
| A local `SpaceException` | Treat verification as failed. Do not display or cache the data as trusted, or bypass verification to make the example succeed. |

These are real network operations against an evolving protocol, not an offline mock. An HTTP result and a local cryptographic verification exception are deliberately different; see [error handling](access.md#verification-failures-versus-http-errors).

## 5. Continue from a personal experiment to an application

* [Data and records](data.md): create/replace/delete/batch writes, pagination, blobs, custom DTOs and alpha URI compatibility.
* [Access and authentication](access.md): OAuth scopes, membership, credential lifetimes and app-managed access decisions.
* [Shared ASP.NET calendar](calendar.md): the full application-owned owner/editor/viewer setup and walkthrough, with [source](https://github.com/blowdart/idunno.Bluesky/tree/main/samples/Samples.AspNetCalendar).
* [Synchronization](sync.md): discover writers, verify complete snapshots, and safely replay state.

The existing [Bulletin sample](https://github.com/blowdart/idunno.Bluesky/tree/main/samples/Samples.Bulletin) demonstrates OAuth and working with an **already-created** Bulletin board. Create the board in Bulletin first; that sample is not a self-contained space-creation tutorial.

The official [Private App Tutorial](https://atproto.com/guides/private-app-tutorial) is a TypeScript personal-calendar introduction. Its SDK helpers and implicit credential behavior should not be assumed to have identical .NET signatures.
