// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.AtProto.Repo.Models;

/// <summary>
/// The response from <c>com.atproto.repo.uploadBlob</c>.
/// </summary>
/// <param name="Blob">The uploaded blob. The Lexicon requires it, so a response without it fails deserialization.</param>
internal sealed record CreateBlobResponse([property: JsonRequired] Blob Blob);