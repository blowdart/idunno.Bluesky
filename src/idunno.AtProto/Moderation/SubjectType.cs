// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.AtProto.Admin;
using idunno.AtProto.Repo;

namespace idunno.AtProto.Moderation;

/// <summary>
/// Base record for the subject of a moderation report.
/// </summary>
/// <remarks>
/// <para>The subject is an open Lexicon union. Known subjects are <see cref="StrongReference"/> and <see cref="RepoReference"/>;
/// a subject whose <c>$type</c> is not recognized by this SDK is read as an <see cref="UnknownSubject"/>.</para>
/// <para>Serialization is performed by <see cref="SubjectTypeConverter"/>, not by <c>[JsonPolymorphic]</c> attributes. To add a
/// subject kind, update that converter's <c>Read</c> and <c>Write</c> mappings; see its remarks and
/// <c>devnotes/lexicon-open-unions.md</c>.</para>
/// </remarks>
[JsonConverter(typeof(SubjectTypeConverter))]
public abstract record SubjectType
{
}