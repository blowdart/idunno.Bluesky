// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto.Plc;

/// <summary>Represents a service entry in a PLC <see cref="Update"/> operation.</summary>
/// <param name="type">The service type, such as <c>AtprotoPersonalDataServer</c>.</param>
/// <param name="endpoint">The service endpoint URL.</param>
public sealed class Service(string type, string endpoint)
{
    /// <summary>Gets the service type.</summary>
    /// <value>The reported type, such as <c>AtprotoPersonalDataServer</c>.</value>
    public string Type { get; } = type;

    /// <summary>Gets the service endpoint.</summary>
    /// <value>The untrusted endpoint URL, as reported.</value>
    public string Endpoint { get; } = endpoint;
}
