// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto.Plc;

/// <summary>Represents a service entry in a PLC <see cref="Update"/> operation.</summary>
/// <param name="type">The service type, such as <c>AtprotoPersonalDataServer</c>.</param>
/// <param name="endpoint">The service endpoint URL.</param>
/// <remarks>
/// <para>The type and endpoint are unsanitized strings chosen by the DID controller. They may contain control characters, terminal
/// escape sequences, line breaks, or bidirectional formatting characters. Escape or replace these before display or logging, and
/// validate the endpoint before connecting to it.</para>
/// </remarks>
public sealed class Service(string type, string endpoint)
{
    /// <summary>Gets the service type.</summary>
    /// <value>The reported type, such as <c>AtprotoPersonalDataServer</c>.</value>
    public string Type { get; } = type;

    /// <summary>Gets the service endpoint.</summary>
    /// <value>The untrusted endpoint URL, as reported.</value>
    public string Endpoint { get; } = endpoint;
}
