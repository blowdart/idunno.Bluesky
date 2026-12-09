// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using idunno.AtProto;
using idunno.AtProto.Repo;

using idunno.Bluesky.Feed.Gates;

namespace idunno.Bluesky;

public partial class BlueskyAgent
{
    /// <summary>
    /// Creates a thread gate record in the current user's repository for the specified <paramref name="post"/>
    /// </summary>
    /// <param name="post">The <see cref="AtUri"/> of the thread to be gated.</param>
    /// <param name="rules">The list of rules for replies to the specified <paramref name="post"/>.</param>
    /// <param name="hiddenReplies">A list of reply <see cref="AtUri"/>s that will be hidden for post.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="post"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    ///   Thrown when <paramref name="post"/> does not point to a post record or the current user does not own the record pointed to.
    ///   Also thrown when <paramref name="post"/> identifies a permissioned space.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    ///   Thrown when <paramref name="rules"/> or <paramref name="hiddenReplies"/> have more than the maximum number of entries.
    /// </exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current session is unauthenticated.</exception>
    public async Task<AtProtoHttpResult<CreateRecordResult>> AddThreadGate(
        AtUri post,
        ICollection<ThreadGateRule>? rules = null,
        ICollection<AtUri>? hiddenReplies = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);

        if (post.IsSpaceUri)
        {
            throw SpaceUriGuard.NotSupported(post, nameof(post));
        }

        if (!HasCredentials)
        {
            throw new AuthenticationRequiredException();
        }

        if (post.Collection != CollectionNsid.Post)
        {
            throw new ArgumentException("Does not point to a Post record", nameof(post));
        }

        if (!await IsRecordOwnedBy(post, RequireAccountDid(), cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            throw new ArgumentException("Post was not created by the current user.", nameof(post));
        }

        if (rules is not null && rules.Count != 0)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(rules.Count, Maximum.ThreadGateRules);
        }

        if (hiddenReplies is not null && hiddenReplies.Count != 0)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(hiddenReplies.Count, Maximum.ThreadGateHiddenReplies);
        }

        ThreadGate threadGate = new(post, rules, hiddenReplies);

        return await AddThreadGate(threadGate, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates the specified <paramref name="threadGate"/> record in the current user's repository.
    /// </summary>
    /// <param name="threadGate">The <paramref name="threadGate"/> record to create.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="threadGate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="threadGate"/>'s post is not owned by the current user. Also thrown when the gated post is in a permissioned space.</exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current session is unauthenticated.</exception>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    public async Task<AtProtoHttpResult<CreateRecordResult>> AddThreadGate(
        ThreadGate threadGate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(threadGate);

        if (threadGate.Post.IsSpaceUri)
        {
            throw SpaceUriGuard.NotSupported(threadGate.Post, nameof(threadGate));
        }

        if (!HasCredentials)
        {
            throw new AuthenticationRequiredException();
        }

        if (!await IsRecordOwnedBy(threadGate.Post, RequireAccountDid(), cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            throw new ArgumentException("Post was not created by the current user.", nameof(threadGate));
        }

        return await CreateRecord(
            record: threadGate,
            jsonSerializerOptions: BlueskyServer.BlueskyJsonSerializerOptions,
            collection: CollectionNsid.ThreadGate,
            rKey: threadGate.Post.RecordKey,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a thread gate on the specified post, if one exists.
    /// </summary>
    /// <param name="post">The <paramref name="post"/> to delete the thread gate from.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="post"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="post"/> does not point to a post record, or its RecordKey is <see langword="null"/>. Also thrown when <paramref name="post"/> identifies a permissioned space.</exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current session is unauthenticated.</exception>
    public async Task<AtProtoHttpResult<DeleteResult>> DeleteThreadGate(
        AtUri post,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);

        if (post.IsSpaceUri)
        {
            throw SpaceUriGuard.NotSupported(post, nameof(post));
        }

        if (!HasCredentials)
        {
            throw new AuthenticationRequiredException();
        }

        if (post.RecordKey is null)
        {
            throw new ArgumentException("RecordKey is null", nameof(post));
        }

        if (post.Collection != CollectionNsid.Post)
        {
            throw new ArgumentException("does not point to a Post record", nameof(post));
        }

        if (!await IsRecordOwnedBy(post, RequireAccountDid(), cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            throw new ArgumentException("Post was not created by the current user.", nameof(post));
        }

        return await DeleteRecord(
            collection: CollectionNsid.ThreadGate,
            rKey: post.RecordKey,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates the specified <paramref name="threadGate"/> record in the current user's repository.
    /// </summary>
    /// <param name="threadGate">The <paramref name="threadGate"/> record to update.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="threadGate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    ///     Thrown when the <paramref name="threadGate"/>'s RecordKey is <see langword="null"/>, or it does not point to a Post record or it does not belong to the current user.
    ///     Also thrown when the gated post is in a permissioned space.
    /// </exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current session is unauthenticated.</exception>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    public async Task<AtProtoHttpResult<PutRecordResult>> UpdateThreadGate(
        ThreadGate threadGate,
        CancellationToken cancellationToken)
    {
        return await UpdateThreadGate(threadGate, swapRecord: null, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates the specified <see cref="ThreadGate"/> in the current user's repository.
    /// </summary>
    /// <param name="threadGate">The <see cref="ThreadGate"/> to update.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="threadGate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when the post the gate applies to does not point to a post record, its RecordKey is <see langword="null"/>, or it is not owned by the current user. Also thrown when the gated post is in a permissioned space.</exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current session is unauthenticated.</exception>
    public async Task<AtProtoHttpResult<PutRecordResult>> UpdateThreadGate(ThreadGate threadGate)
    {
        return await UpdateThreadGate(threadGate, swapRecord: null, cancellationToken: default).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates the specified <see cref="ThreadGate"/> in the current user's repository, replacing the record identified by <paramref name="swapRecord"/>.
    /// </summary>
    /// <param name="threadGate">The <see cref="ThreadGate"/> to update.</param>
    /// <param name="swapRecord">The <see cref="Cid"/> of the record the update is expected to replace, if the update should be conditional.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="threadGate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when the post the gate applies to does not point to a post record, its RecordKey is <see langword="null"/>, or it is not owned by the current user. Also thrown when the gated post is in a permissioned space.</exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current session is unauthenticated.</exception>
    /// <remarks>
    /// <para>Use <see cref="GetThreadGateRecord(AtUri, CancellationToken)"/> to read the <see cref="Cid"/> of the record being replaced. The update
    /// fails rather than discarding a change made since the record was read.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
         "Trimming",
         "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
         Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    public async Task<AtProtoHttpResult<PutRecordResult>> UpdateThreadGate(
        ThreadGate threadGate,
        Cid? swapRecord,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(threadGate);

        if (threadGate.Post.IsSpaceUri)
        {
            throw SpaceUriGuard.NotSupported(threadGate.Post, nameof(threadGate));
        }

        if (!HasCredentials)
        {
            throw new AuthenticationRequiredException();
        }

        if (threadGate.Post.RecordKey is null)
        {
            throw new ArgumentException("Post.RecordKey is null", nameof(threadGate));
        }

        if (threadGate.Post.Collection != CollectionNsid.Post)
        {
            throw new ArgumentException("Post does not point to a Post record", nameof(threadGate));
        }

        if (!await IsRecordOwnedBy(threadGate.Post, RequireAccountDid(), cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            throw new ArgumentException("Post was not created by the current user.", nameof(threadGate));
        }

        return await PutRecord(
            record: threadGate,
            jsonSerializerOptions: BlueskyServer.BlueskyJsonSerializerOptions,
            collection: CollectionNsid.ThreadGate,
            rKey: threadGate.Post.RecordKey,
            swapRecord: swapRecord,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the <see cref="ThreadGate"/> for the specified <paramref name="post"/>, if any.
    /// </summary>
    /// <param name="post">The <see cref="AtUri"/> for the post whose thread gate should be retrieved.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="post"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="post"/> does not point to a post record, or its RecordKey is <see langword="null"/>. Also thrown when <paramref name="post"/> identifies a permissioned space.</exception>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    public async Task<AtProtoHttpResult<ThreadGate>> GetThreadGate(
        AtUri post,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);

        if (post.IsSpaceUri)
        {
            throw SpaceUriGuard.NotSupported(post, nameof(post));
        }

        if (post.RecordKey is null)
        {
            throw new ArgumentException("RecordKey is null", nameof(post));
        }

        if (post.Collection != CollectionNsid.Post)
        {
            throw new ArgumentException("Does not point to a Post record", nameof(post));
        }

        AtProtoHttpResult<AtProtoRepositoryRecord<ThreadGate>> recordResponse = await GetThreadGateRecord(post, cancellationToken).ConfigureAwait(false);

        if (recordResponse.Succeeded)
        {
            return new AtProtoHttpResult<ThreadGate>(
                recordResponse.Result.Value,
                recordResponse.StatusCode,
                recordResponse.HttpResponseHeaders,
                recordResponse.AtErrorDetail,
                recordResponse.RateLimit);
        }
        else
        {
            return new AtProtoHttpResult<ThreadGate>(
                null,
                recordResponse.StatusCode,
                recordResponse.HttpResponseHeaders,
                recordResponse.AtErrorDetail,
                recordResponse.RateLimit);
        }
    }

    /// <summary>
    /// Gets the repository record holding the <see cref="ThreadGate"/> for the specified <paramref name="post"/>, if any.
    /// </summary>
    /// <param name="post">The <see cref="AtUri"/> for the post whose thread gate should be retrieved.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="post"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="post"/> does not point to a post record, or its RecordKey is <see langword="null"/>. Also thrown when <paramref name="post"/> identifies a permissioned space.</exception>
    /// <remarks>
    /// <para>Unlike <see cref="GetThreadGate(AtUri, CancellationToken)"/> the returned record carries its <see cref="Cid"/>, which
    /// <see cref="UpdateThreadGate(ThreadGate, Cid?, CancellationToken)"/> takes as a <c>swapRecord</c> to make an update conditional.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    public async Task<AtProtoHttpResult<AtProtoRepositoryRecord<ThreadGate>>> GetThreadGateRecord(
        AtUri post,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);

        if (post.IsSpaceUri)
        {
            throw SpaceUriGuard.NotSupported(post, nameof(post));
        }

        if (post.RecordKey is null)
        {
            throw new ArgumentException("RecordKey is null", nameof(post));
        }

        if (post.Collection != CollectionNsid.Post)
        {
            throw new ArgumentException("Does not point to a Post record", nameof(post));
        }

        // Gate records live in the repository of the post's author, using the post's record key.
        return await GetRecord<ThreadGate>(
            repo: post.Repo,
            collection: CollectionNsid.ThreadGate,
            rKey: post.RecordKey,
            jsonSerializerOptions: BlueskyServer.BlueskyJsonSerializerOptions,
            cid: null,
            service: GetGateService(post),
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates the specified <see cref="PostGate" /> record in the current user's repository.
    /// </summary>
    /// <param name="post">The <see cref="AtUri"/> of the post to create the gate against</param>
    /// <param name="rules">The collection of <see cref="PostGateRule"/>s the gate will contain.</param>
    /// <param name="detachedEmbeddingUris">The collection of <see cref="AtUri"/>s of posts that the post will detach from (removing itself as a quoted post).</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="post"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="post"/> is not owned by the current user. Also thrown when <paramref name="post"/> identifies a permissioned space.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    ///   Thrown when <paramref name="rules"/> is empty or has larger than the maximum number of rules allowed, or
    ///   when <paramref name="detachedEmbeddingUris"/> has larger than the number of uris allowed.</exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current session is unauthenticated.</exception>
    public async Task<AtProtoHttpResult<CreateRecordResult>> AddPostGate(
        AtUri post,
        ICollection<PostGateRule>? rules = null,
        ICollection<AtUri>? detachedEmbeddingUris = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);

        if (post.IsSpaceUri)
        {
            throw SpaceUriGuard.NotSupported(post, nameof(post));
        }

        if (!HasCredentials)
        {
            throw new AuthenticationRequiredException();
        }

        if (!await IsRecordOwnedBy(post, RequireAccountDid(), cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            throw new ArgumentException("Post was not created by the current user.", nameof(post));
        }

        if (rules is not null && rules.Count != 0)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(rules.Count, Maximum.PostGateRules);
        }

        if (detachedEmbeddingUris is not null && detachedEmbeddingUris.Count != 0)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(detachedEmbeddingUris.Count, Maximum.PostGateDetachedEmbeddingPosts);
        }

        return await AddPostGate(
            new PostGate(
                post,
                rules,
                detachedEmbeddingUris),
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates the specified <paramref name="postGate"/> record in the current user's repository.
    /// </summary>
    /// <param name="postGate">The <paramref name="postGate"/> record to create.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="postGate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    ///     Thrown when the <paramref name="postGate"/>'s RecordKey is <see langword="null"/>, or it does not point to a Post record or it does not belong to the current user.
    ///     Also thrown when the gated post is in a permissioned space.
    /// </exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current session is unauthenticated.</exception>
    [UnconditionalSuppressMessage(
         "Trimming",
         "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
         Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    public async Task<AtProtoHttpResult<CreateRecordResult>> AddPostGate(
        PostGate postGate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(postGate);

        if (postGate.Post.IsSpaceUri)
        {
            throw SpaceUriGuard.NotSupported(postGate.Post, nameof(postGate));
        }

        if (!HasCredentials)
        {
            throw new AuthenticationRequiredException();
        }

        if (postGate.Post.RecordKey is null)
        {
            throw new ArgumentException("Post.RecordKey is null", nameof(postGate));
        }

        if (postGate.Post.Collection != CollectionNsid.Post)
        {
            throw new ArgumentException("Post does not point to a Post record", nameof(postGate));
        }

        if (!await IsRecordOwnedBy(postGate.Post, RequireAccountDid(), cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            throw new ArgumentException("Post was not created by the current user.", nameof(postGate));
        }

        return await CreateRecord(
            record: postGate,
            jsonSerializerOptions: BlueskyServer.BlueskyJsonSerializerOptions,
            collection: CollectionNsid.PostGate,
            rKey: postGate.Post.RecordKey,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a post gate on the specified post, if one exists.
    /// </summary>
    /// <param name="post">The <paramref name="post"/> to delete the post gate from.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="post"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="post"/> does not point to a post record, or its RecordKey is <see langword="null"/>. Also thrown when <paramref name="post"/> identifies a permissioned space.</exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current session is unauthenticated.</exception>
    public async Task<AtProtoHttpResult<DeleteResult>> DeletePostGate(
        AtUri post,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);

        if (post.IsSpaceUri)
        {
            throw SpaceUriGuard.NotSupported(post, nameof(post));
        }

        if (post.RecordKey is null)
        {
            throw new ArgumentException("RecordKey is null", nameof(post));
        }

        if (post.Collection != CollectionNsid.Post)
        {
            throw new ArgumentException("does not point to a Post record", nameof(post));
        }

        if (!HasCredentials)
        {
            throw new AuthenticationRequiredException();
        }

        if (!await IsRecordOwnedBy(post, RequireAccountDid(), cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            throw new ArgumentException("Post was not created by the current user.", nameof(post));
        }

        return await DeleteRecord(
            collection: CollectionNsid.PostGate,
            rKey: post.RecordKey,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the <see cref="PostGate"/> for the specified <paramref name="post"/>, if any.
    /// </summary>
    /// <param name="post">The <see cref="AtUri"/> for the post whose post gate should be retrieved.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="post"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="post"/> does not point to a post record, or its RecordKey is <see langword="null"/>. Also thrown when <paramref name="post"/> identifies a permissioned space.</exception>
    [UnconditionalSuppressMessage(
         "Trimming",
         "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
         Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    public async Task<AtProtoHttpResult<PostGate>> GetPostGate(
        AtUri post,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);

        if (post.IsSpaceUri)
        {
            throw SpaceUriGuard.NotSupported(post, nameof(post));
        }

        if (post.RecordKey is null)
        {
            throw new ArgumentException("RecordKey is null", nameof(post));
        }

        if (post.Collection != CollectionNsid.Post)
        {
            throw new ArgumentException("Does not point to a Post record", nameof(post));
        }

        AtProtoHttpResult<AtProtoRepositoryRecord<PostGate>> recordResponse = await GetPostGateRecord(post, cancellationToken).ConfigureAwait(false);

        if (recordResponse.Succeeded)
        {
            return new AtProtoHttpResult<PostGate>(
                recordResponse.Result.Value,
                recordResponse.StatusCode,
                recordResponse.HttpResponseHeaders,
                recordResponse.AtErrorDetail,
                recordResponse.RateLimit);
        }
        else
        {
            return new AtProtoHttpResult<PostGate>(
                null,
                recordResponse.StatusCode,
                recordResponse.HttpResponseHeaders,
                recordResponse.AtErrorDetail,
                recordResponse.RateLimit);
        }
    }

    /// <summary>
    /// Gets the repository record holding the <see cref="PostGate"/> for the specified <paramref name="post"/>, if any.
    /// </summary>
    /// <param name="post">The <see cref="AtUri"/> for the post whose post gate should be retrieved.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="post"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="post"/> does not point to a post record, or its RecordKey is <see langword="null"/>. Also thrown when <paramref name="post"/> identifies a permissioned space.</exception>
    /// <remarks>
    /// <para>Unlike <see cref="GetPostGate(AtUri, CancellationToken)"/> the returned record carries its <see cref="Cid"/>, which
    /// <see cref="UpdatePostGate(PostGate, Cid?, CancellationToken)"/> takes as a <c>swapRecord</c> to make an update conditional.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Get().")]
    public async Task<AtProtoHttpResult<AtProtoRepositoryRecord<PostGate>>> GetPostGateRecord(
        AtUri post,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);

        if (post.IsSpaceUri)
        {
            throw SpaceUriGuard.NotSupported(post, nameof(post));
        }

        if (post.RecordKey is null)
        {
            throw new ArgumentException("RecordKey is null", nameof(post));
        }

        if (post.Collection != CollectionNsid.Post)
        {
            throw new ArgumentException("Does not point to a Post record", nameof(post));
        }

        // Gate records live in the repository of the post's author, using the post's record key.
        return await GetRecord<PostGate>(
            repo: post.Repo,
            collection: CollectionNsid.PostGate,
            rKey: post.RecordKey,
            cid: null,
            jsonSerializerOptions: BlueskyServer.BlueskyJsonSerializerOptions,
            service: GetGateService(post),
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates the specified <paramref name="postGate"/> record in the current user's repository.
    /// </summary>
    /// <param name="postGate">The <paramref name="postGate"/> record to update.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="postGate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    ///     Thrown when the <paramref name="postGate"/>'s RecordKey is <see langword="null"/>, or it does not point to a Post record or it does not belong to the current user.
    ///     Also thrown when the gated post is in a permissioned space.
    /// </exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current session is unauthenticated.</exception>
    [UnconditionalSuppressMessage(
         "Trimming",
         "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
         Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    public async Task<AtProtoHttpResult<PutRecordResult>> UpdatePostGate(
        PostGate postGate,
        CancellationToken cancellationToken)
    {
        return await UpdatePostGate(postGate, swapRecord: null, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates the specified <paramref name="postGate"/> record in the current user's repository.
    /// </summary>
    /// <param name="postGate">The <paramref name="postGate"/> record to update.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="postGate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    ///     Thrown when the <paramref name="postGate"/>'s RecordKey is <see langword="null"/>, or it does not point to a Post record or it does not belong to the current user.
    ///     Also thrown when the gated post is in a permissioned space.
    /// </exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current session is unauthenticated.</exception>
    public async Task<AtProtoHttpResult<PutRecordResult>> UpdatePostGate(PostGate postGate)
    {
        return await UpdatePostGate(postGate, swapRecord: null, cancellationToken: default).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates the specified <paramref name="postGate"/> record in the current user's repository, replacing the record identified by <paramref name="swapRecord"/>.
    /// </summary>
    /// <param name="postGate">The <paramref name="postGate"/> record to update.</param>
    /// <param name="swapRecord">The <see cref="Cid"/> of the record the update is expected to replace, if the update should be conditional.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="postGate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    ///     Thrown when the <paramref name="postGate"/>'s RecordKey is <see langword="null"/>, or it does not point to a Post record or it does not belong to the current user.
    ///     Also thrown when the gated post is in a permissioned space.
    /// </exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current session is unauthenticated.</exception>
    /// <remarks>
    /// <para>Use <see cref="GetPostGateRecord(AtUri, CancellationToken)"/> to read the <see cref="Cid"/> of the record being replaced. The update
    /// fails rather than discarding a change made since the record was read.</para>
    /// </remarks>
    [UnconditionalSuppressMessage(
         "Trimming",
         "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code",
         Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    [UnconditionalSuppressMessage("AOT",
        "IL3050:Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling.",
        Justification = "All types are preserved in the JsonSerializerOptions call to Post().")]
    public async Task<AtProtoHttpResult<PutRecordResult>> UpdatePostGate(
        PostGate postGate,
        Cid? swapRecord,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(postGate);

        if (postGate.Post.IsSpaceUri)
        {
            throw SpaceUriGuard.NotSupported(postGate.Post, nameof(postGate));
        }

        if (!HasCredentials)
        {
            throw new AuthenticationRequiredException();
        }

        if (postGate.Post.RecordKey is null)
        {
            throw new ArgumentException("Post.RecordKey is null", nameof(postGate));
        }

        if (postGate.Post.Collection != CollectionNsid.Post)
        {
            throw new ArgumentException("Post does not point to a Post record", nameof(postGate));
        }

        if (!await IsRecordOwnedBy(postGate.Post, RequireAccountDid(), cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            throw new ArgumentException("Post was not created by the current user.", nameof(postGate));
        }

        return await PutRecord(
            record: postGate,
            collection: CollectionNsid.PostGate,
            rKey: postGate.Post.RecordKey,
            jsonSerializerOptions: BlueskyServer.BlueskyJsonSerializerOptions,
            swapRecord: swapRecord,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> IsRecordOwnedBy(AtUri uri, Did did, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(did);

        Did? resolvedDid = null;

        if (uri.Repo is Handle handle)
        {
            resolvedDid = await ResolveHandle(handle, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        else if (uri.Repo is Did uriDid)
        {
            resolvedDid = uriDid;
        }

        return resolvedDid is not null && resolvedDid == did;
    }

    // Gate records live in the post author's repository, so they must be read from the author's PDS.
    // A null service lets GetRecord resolve that PDS; the current user's own posts use the authenticated service.
    private Uri? GetGateService(AtUri post) => HasCredentials && post.Repo is Did postDid && postDid == Did ? Service : null;
}
