// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Authentication;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Retains account authentication and nonce updates for a read sent only to that account's own PDS.</summary>
internal sealed record SpaceAccountRead(
    AccessCredentials Credentials,
    Func<AtProtoCredential, CancellationToken, Task> OnCredentialsUpdated);
