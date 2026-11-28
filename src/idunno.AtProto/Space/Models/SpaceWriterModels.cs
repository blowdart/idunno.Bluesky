// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace idunno.AtProto.Space.Models;

/// <summary>Contains a space and repository for writer-management procedures.</summary>
[Experimental("BSKYSpaces", UrlFormat = "https://bluesky.idunno.dev/docs/spaces.html")]
internal sealed record SpaceWriterRequest(
    [property: JsonRequired] SpaceAtUri Space,
    [property: JsonRequired] Did Repo);

/// <summary>Contains a page of writer-set updates.</summary>
[Experimental("BSKYSpaces", UrlFormat = "https://bluesky.idunno.dev/docs/spaces.html")]
internal sealed record ListSpaceWritersResponse(
    [property: JsonRequired] List<SpaceWriterUpdate> Repos,
    string? Cursor);
