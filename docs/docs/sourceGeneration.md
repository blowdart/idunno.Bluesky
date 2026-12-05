# JSON Source Generation Support

> [!NOTE]
> The following information is only relevant if you are using your own record types with an `AtProtoAgent`, calling the `AtProtoServer` methods directly or
> using the `AtProtoHttpClient` directly.
> If you are using a `BlueskyAgent` you do not need to take any action.

If you are using your own record types with an `AtProtoAgent` Native AOT requires 
[JSON serialization source generation](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/source-generation).

### Unknown JSON properties

The SDK's JSON options tolerate unknown properties whose names begin with `$`, such as `"$via": "kazahana"`.
This applies to direct deserialization with `BlueskyJsonSerializerOptions.Default` or `.Options`,
`AtProtoJsonSerializerOptions`, the server options, chained SDK options and agent HTTP JSON options, including nested
posts, embeds, feed views and typed repository envelopes.

Unknown properties are retained, with their original names and JSON values, when the selected concrete contract has
`[JsonExtensionData]`. Otherwise they are discarded. `$type` still selects the contract; unrecognized discriminators use
the contract's existing fallback policy unless the base opts into open-union preservation described below. Malformed
discriminators and invalid or missing required fields still fail. The protocol's `$link` and `$bytes` representations
are unchanged.

With `ReferenceHandler.Preserve` or a custom reference handler, unknown fields are normalized across the complete object or collection root before
the built-in serializer reads it in a single operation. `$id`, `$ref` and `$values` retain their reference semantics,
including shared references between siblings. `ReferenceHandler.IgnoreCycles` does not reserve those names on reads;
they are treated like other unknown fields on polymorphic contracts.
Custom converters also receive tolerant options in Preserve mode; their explicit nested serializer calls retain the
normal System.Text.Json boundary for reference resolution, while ordinary sibling references share the root operation.
System.Text.Json's parameterized-constructor limitations still apply: a constructor argument containing reference
metadata can fail to deserialize, even when that JSON was produced with the same options. For example, a chat
`AddMember` log with `relatedProfiles` cannot round-trip with `ReferenceHandler.Preserve`. The SDK does not remove
or reinterpret reference metadata to work around that limitation.

The tolerant decoder uses source-generated type metadata, without reflection-based type construction, and supports
trimmed and Native AOT applications on .NET 9 and .NET 10. Custom JSON
converters retain control of their own wire formats and receive the SDK options for decoding nested values, including
when a custom converter is registered for a value type or a property. Type-attached reference converters retain their
null-handling policies, including null sentinels and null validation. Agent constructors copy and finalize JSON options
after caller configuration, including builder callbacks and later changes to builder options made before `Build()`.
The agent's serializer options are read-only; the original caller options remain unchanged and mutable.
Using a source-generation context directly, rather than the SDK options, does not enable tolerant decoding.
Normalization respects the configured `MaxDepth` and copies opaque extension values without reformatting their raw JSON.
Known protocol scalar converters remain on their direct path rather than allocating forwarding buffers.
Converters for dictionary-key types in the selected contract graph also retain their direct path, preserving both their
value and key conversion hooks. Decorated SDK resolvers retain their underlying resolution path without incorporating
the decorator into its own resolver chain.

### Configuring options for direct serialization

Use `AtProtoJsonSerializerOptions.Create(configure)` or `BlueskyJsonSerializerOptions.Create(configure)` to configure
mutable options before the SDK installs tolerant converters and wraps the final resolver chain:

```c#
JsonSerializerOptions options = BlueskyJsonSerializerOptions.Create(options =>
{
    options.TypeInfoResolverChain.Insert(0, YourAppJsonSerializerContext.Default);
    options.WriteIndented = true;
});
```

The result is a new read-only snapshot. Configuration callbacks may prepend or replace resolvers; if replacing the
entire resolver, include every context needed by your application. Custom settings, converters and metadata modifiers
are preserved. Shared `Default` options remain read-only and unchanged. Do not serialize using the callback's options;
SDK adaptation is installed only on the returned copy after the callback completes.
Resolver and converter instances are shared rather than deep-cloned; do not mutate those objects after finalization.

When a consumer-generated context includes SDK chat-log types, retain the Bluesky resolver in this chain: the SDK's
public converters may need generated metadata for nested SDK types that your context does not include. The chat-log
JSON constructors and the converters referenced by their generated contracts are public so a context generated in a
different assembly can use them.

When a consumer-generated context includes `Post`, register it directly or include a containing type that references
it. `Post.TextForJson` is the writable JSON property for the required `text` field; it shares its value with the
application-facing `Text` property. The public JSON constructor binds the required wire value and validates it, while
the other post fields bind through the constructor. Do not mark the internal setters of those fields with
`[JsonInclude]`: a consumer-generated context cannot access them, and its generated setter would fail at runtime.
This contract is exercised by the non-friend `PublicApiSmoke` application with reflection-based JSON serialization
disabled.

> [!WARNING]
> The legacy `.Options` properties, `new JsonOptions()`, and `BuildChainedTypeInfoResolverJsonSerializerOptions(...)`
> return mutable options for compatibility. Arbitrary mutations to already-returned `JsonSerializerOptions` are not
> intercepted. Appending a resolver is supported, but prepending a resolver, replacing a resolver that precedes the SDK
> wrapper, replacing `TypeInfoResolver`, or customizing a copy made with `new JsonSerializerOptions(...)` can bypass
> SDK contract adaptation. Deserialization may throw rather than tolerate unknown metadata. Prefer the `Create`
> callbacks or pass configured `JsonOptions` to an agent constructor, which finalizes its own copy.

For legacy direct-call code, use `AtProtoServer.BuildChainedTypeInfoResolverJsonSerializerOptions(customizedOptions)`
**after** resolver customization to restore adaptation around the customized resolver. This helper returns fresh mutable
AtProto defaults and chains the supplied resolver; it does not copy the supplied settings or converters. Reapply those
settings to its result if needed, or use a `Create` callback instead. Later arbitrary resolver mutations can bypass the
wrapper again. No API promises to intercept arbitrary mutations of mutable returned options.

### Custom open Lexicon unions

An open union can contain a future variant that is not registered in your application yet. To retain its `$type` and
payload, have a concrete, deserializable union base implement `idunno.AtProto.Json.IOpenLexiconUnion`, and mark its
readable and writable `ExtensionData` property with `[JsonExtensionData]`. Register known variants with the standard
`[JsonDerivedType]` attribute. Include the base, variants, and enclosing records or collections in your generated
context, and configure that context through the SDK's JSON options:

```csharp
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using idunno.AtProto;
using idunno.AtProto.Json;

[JsonPolymorphic]
[JsonDerivedType(typeof(ImageAttachment), "example.record#image")]
public record Attachment : IOpenLexiconUnion
{
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? ExtensionData { get; set; }
}

public record ImageAttachment : Attachment
{
    public string? Alt { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Attachment))]
[JsonSerializable(typeof(ImageAttachment))]
internal partial class AppJsonContext : JsonSerializerContext;
```

```csharp
JsonSerializerOptions options = AtProtoJsonSerializerOptions.Create(configured =>
    configured.TypeInfoResolverChain.Insert(0, AppJsonContext.Default));

Attachment? attachment = JsonSerializer.Deserialize<Attachment>(
    """{"$type":"example.record#future","data":{"count":1}}""", options);
string json = JsonSerializer.Serialize(attachment, options);
// json retains "$type" and the nested "data" object.
```

The base must be able to deserialize the future variant's shape: any required base fields remain required. An unknown
variant fails rather than silently losing its discriminator if the selected contract lacks readable and writable
extension data. The marker alone does not install the SDK adapter; plain `JsonSerializerOptions` or a context used
directly do not provide this behavior. If using reference preservation with async-enumerable writes, configure matching
`CreateReadOptions` and `CreateWriteOptions` instances as described above.

### Configuring the agent for source generation

You must configure the `AtProtoAgent` to use the source generation context either for your classes via `JsonOptions`,

```c#
JsonOptions httpJsonOptions = new();
httpJsonOptions.JsonSerializerOptions.TypeInfoResolverChain.Add(SourceGenerationContext.Default);

using (AtProtoAgent agent = new(
    service: server,
    options: new ()
    {
        HttpJsonOptions = httpJsonOptions
    }))
{
    // Your code to use the agent
}
```

or through the agent builder

```c#
var service = new Uri("https://pds.example.com");

var builder = AtProtoAgent.CreateBuilder()
    .ForService(service)
    .ConfigureHttpJsonOptions(options =>
    {
        options.JsonSerializerOptions.TypeInfoResolverChain.Insert(0, YourAppJsonSerializerContext.Default);
    });

using var agent = builder.Build();

// Your code to use the agent
```

For `BlueskyAgent` under Native AOT, include the Bluesky source-generation resolver before attaching a
`WithAddedModifier` wrapper so the modifier can receive Bluesky contracts as well as AT Protocol contracts.
The default `BlueskyAgentOptions` configures the Bluesky resolver before caller customization. A modifier attached
to an AtProto-only `new JsonOptions()` resolver cannot modify Bluesky contracts that are added later during agent
finalization.

### Calling `AtProtoServer` and `AtProtoHttpClient` methods directly.

If you are using the generic static server methods which take an `AtProtoRecord` or `AtProtoRecordType` you must use the method overloads which take a `jsonSerializerOptions` parameter.
The `jsonSerializerOptions` value must be a chained instance which adds the type resolver for your classes to the type resolver for the classes `AtProtoServer` uses internally.
To create a chained instance of `JsonSerializerOptions` call `AtProtoServer.BuildChainedTypeInfoResolverJsonSerializerOptions()`,
passing in the `SourceGenerationContext.Default` from your code where you have JSON source generation configured.

### Annotating your own classes for json source generation

The reference `AtProto` implementation is quite laissez faire about where the `$type` property appears in serialized JSON. Make sure that the
`AllowOutOfOrderMetadataProperties` is set to `true` in your `JsonSourceGenerationOptions` on your `SourceGenerationContext` class. For example,

```c#
    [JsonSourceGenerationOptions(
        AllowOutOfOrderMetadataProperties = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        IgnoreReadOnlyProperties = false,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        WriteIndented = false,
        UseStringEnumConverter = true)]
```

You must also ensure both your record classes (those deriving from `AtProtoRecord`) and your record value classes (those deriving from `AtProtoRecordValue`) are marked
as `JsonSerializable` in your `JsonSerializerContext`. Additionally you must also add the `AtProtoRecord<YourRecordValue>` class to the context.

For example, if you have a custom `AtProtoRecordValue` and corresponding `AtProtoRecord<TRecordValue>` it should look something like the following.

```c#
    public record CustomRecordValue : AtProtoRecordValue
    {
        public required string CustomRecordProperty { get; set; }
    }

    public record CustomAtProtoRecord : AtProtoRecord<CustomRecordValue>
    {
        public CustomAtProtoRecord(AtUri uri, Cid cid, CustomRecordValue value) : base(uri, cid, value)
        {
        }
    }

    [JsonSourceGenerationOptions(
        AllowOutOfOrderMetadataProperties = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        IgnoreReadOnlyProperties = false,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        WriteIndented = false,
        UseStringEnumConverter = true)]

    [JsonSerializable(typeof(CustomAtProtoRecord))]
    [JsonSerializable(typeof(CustomRecordValue))]
    [JsonSerializable(typeof(AtProtoRecord<CustomRecordValue>))]
    internal partial class SourceGenerationContext : JsonSerializerContext
    {
    }
```

# Native AOT

`idunno.AtProto`, `idunno.Bluesky`, the non-UI ASP.NET authentication packages, and the BotSdk packages (including their storage providers) support
[.NET native ahead-of-time (AOT)](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/).

`idunno.Bluesky.AspNet.Authentication.UI` contains Razor Pages and does not support trimming or Native AOT. Its
`AddBlueskyAuthenticationUI()` entry point is annotated with `RequiresUnreferencedCode` and `RequiresDynamicCode`.

Native AOT has benefits:

* Reduced disk footprint: Native AOT publishing produces a single executable containing just the code from external dependencies that is used by your application.
* Reduced startup time: Native AOT can show reduced start-up times, meaning your app is ready to respond more quickly.
* Reduced memory usage: Native AOT apps can show reduced memory demands, depending on the work it does.

If you wish to use AOT with your own classes you must enable JSON Source Generation for your `AtProtoRecordValue` and `AtProtoRecord` records and follow the guidance above.

# Trimming

Trimming is supported if your application targets .NET 9.0 or later. You cannot target .NET 8.0 due the use of v9 of `System.Text.Json` and
a [bug in the linker](https://github.com/dotnet/runtime/issues/114307).
