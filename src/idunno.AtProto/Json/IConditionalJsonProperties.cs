// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto.Json;

/// <summary>Controls whether the declared <c>convoId</c> and <c>rev</c> properties are written by SDK JSON contracts.</summary>
internal interface IConditionalJsonProperties
{
    /// <summary>Determines whether a declared wire property should be written for this instance.</summary>
    /// <param name="name">The JSON property name.</param>
    /// <returns><see langword="true"/> if the property should be written; otherwise, <see langword="false"/>.</returns>
    bool ShouldWriteJsonProperty(string name);
}
