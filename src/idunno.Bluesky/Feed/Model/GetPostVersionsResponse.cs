// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.AtProto;

namespace idunno.Bluesky.Feed.Model;

internal sealed record GetPostVersionsResponse(
    [property: JsonRequired] AtUri Uri,
    [property: JsonRequired] IList<PostView> Versions);
