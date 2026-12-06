// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Preserve the established namespace independently of folder layout.
namespace idunno.Bluesky.Notifications;
#pragma warning restore IDE0130

/// <summary>
/// Represents the available settings for activity subscriptions.
/// </summary>
/// <param name="Post">A flag indicating whether to subscribe to notifications for posts.</param>
/// <param name="Reply">A flag indicating whether to subscribe to notifications for replies.</param>
public sealed record ActivitySubscription([property: JsonRequired] bool Post, [property: JsonRequired] bool Reply)
{
}
