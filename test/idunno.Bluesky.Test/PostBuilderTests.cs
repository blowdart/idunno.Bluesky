// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel.DataAnnotations;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.AtProto.Repo;
using idunno.Bluesky.Actor;
using idunno.Bluesky.Embed;
using idunno.Bluesky.Embed.Gallery;
using idunno.Bluesky.Feed.Gates;
using idunno.Bluesky.RichText;

namespace idunno.Bluesky.Test;

[ExcludeFromCodeCoverage]
public class PostBuilderTests
{
    [Theory]
    [InlineData(null, false, 1)]
    [InlineData(null, true, 2)]
    [InlineData("Valid post", false, 0)]
    [InlineData("Valid post", true, 1)]
    [InlineData(" ", false, 0)]
    public void ValidatePreservesExistingValidationRules(string? text, bool hasLabels, int expectedErrorCount)
    {
        PostBuilder builder = new(text);
        if (hasLabels)
        {
            builder.SetSelfLabels(new PostSelfLabels(new SelfLabels(new SelfLabel(SelfLabelValues.Nudity))));
        }

        string[] expectedErrors = [.. builder.ValidationErrors()];
#pragma warning disable CA1859 // Exercise validation through the DataAnnotations interface, not just the concrete builder.
        IValidatableObject validatable = builder;
#pragma warning restore CA1859
        ValidationResult[] results = [.. validatable.Validate(new ValidationContext(builder))];
        List<ValidationResult> annotationResults = [];

        Assert.Equal(expectedErrorCount, results.Length);
        Assert.Equal(expectedErrors, results.Select(result => result.ErrorMessage));
        Assert.All(results, result => Assert.Empty(result.MemberNames));
        Assert.Equal(expectedErrorCount == 0, builder.IsValid());
        Assert.Equal(builder.IsValid(), Validator.TryValidateObject(builder, new ValidationContext(builder), annotationResults, validateAllProperties: true));
        Assert.Equal(expectedErrors, annotationResults.Select(result => result.ErrorMessage));
    }

    [Fact]
    public void ValidateCapturesBuilderStateBeforeEnumeration()
    {
        PostBuilder builder = new(text: null);
        IEnumerable<ValidationResult> invalidResults = builder.Validate(new ValidationContext(builder));

        builder.WithText("Valid post");
        IEnumerable<ValidationResult> validResults = builder.Validate(new ValidationContext(builder));

        Assert.Empty(validResults);
        Assert.Single(invalidResults);
        Assert.Single(invalidResults);
        Assert.True(builder.IsValid());

        builder.SetSelfLabels(new PostSelfLabels(new SelfLabels(new SelfLabel(SelfLabelValues.Nudity))));

        Assert.Empty(validResults);
        Assert.False(builder.IsValid());
    }

    [Fact]
    public void ValidateRejectsNullContextImmediately()
    {
        PostBuilder builder = new("Valid post");

        Assert.Throws<ArgumentNullException>(() => builder.Validate(null!));
    }

    [Fact]
    public void FluentEmbedAndInteractionPreferencesMethodsReturnTheBuilder()
    {
        PostBuilder builder = new("Test post");

        PostBuilder result = builder
            .WithEmbed(new EmbeddedExternal("https://example.com", "Example", "An example card"))
            .WithInteractionPreferences(new PostInteractionSettingsPreferences(
                [new FollowerRule()],
                [new DisableEmbeddingRule()]));

        Assert.Same(builder, result);
        Assert.IsType<EmbeddedExternal>(builder.Embed);
        Assert.IsType<FollowerRule>(Assert.Single(builder.ThreadGateRules!));
        Assert.IsType<DisableEmbeddingRule>(Assert.Single(builder.PostGateRules!));
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("   ")]
    [InlineData("\t\t")]
    [InlineData("\n\n")]
    [InlineData(" \t\r\n ")]
    public void BuilderPreservesWhitespaceOnlyText(string text)
    {
        PostBuilder builder = new(text);
        Assert.True(builder.HasText);
        Assert.Equal(text, builder.ToPost().Text);

        PostBuilder fluentBuilder = new();
        fluentBuilder.WithText(text);
        Assert.Equal(text, fluentBuilder.ToPost().Text);

        builder.WithEmbed(new EmbeddedExternal("https://example.com", "Example", "An example card"));
        Post post = builder.ToPost();
        Assert.Equal(text, post.Text);
        Assert.IsType<EmbeddedExternal>(post.EmbeddedRecord);
    }

    [Fact]
    public void ToPostShouldCaptureGateRulesAtomicallyWithThePost()
    {
        PostBuilder postBuilder = new("Test post")
        {
            ThreadGateRules = [new FollowerRule()],
            PostGateRules = [new DisableEmbeddingRule()]
        };

        Post post = postBuilder.ToPost(out List<ThreadGateRule>? threadGateRules, out List<PostGateRule>? postGateRules);

        Assert.NotNull(post);

        Assert.NotNull(threadGateRules);
        Assert.Equal(postBuilder.ThreadGateRules!.Count, threadGateRules.Count);
        Assert.IsType<FollowerRule>(Assert.Single(threadGateRules));

        Assert.NotNull(postGateRules);
        Assert.IsType<DisableEmbeddingRule>(Assert.Single(postGateRules));
    }

    [Fact]
    public void ToPostShouldReturnCopiesOfTheGateRulesRatherThanTheBuildersOwnLists()
    {
        PostBuilder postBuilder = new("Test post")
        {
            ThreadGateRules = [new FollowerRule()],
            PostGateRules = [new DisableEmbeddingRule()]
        };

        _ = postBuilder.ToPost(out List<ThreadGateRule>? threadGateRules, out List<PostGateRule>? postGateRules);

        Assert.NotNull(threadGateRules);
        Assert.NotNull(postGateRules);

        threadGateRules.Clear();
        postGateRules.Clear();

        Assert.NotNull(postBuilder.ThreadGateRules);
        Assert.Single(postBuilder.ThreadGateRules);
        Assert.NotNull(postBuilder.PostGateRules);
        Assert.Single(postBuilder.PostGateRules);
    }

    [Fact]
    public void ToPostShouldReturnNullGateRulesWhenNoneAreConfigured()
    {
        PostBuilder postBuilder = new("Test post");

        _ = postBuilder.ToPost(out List<ThreadGateRule>? threadGateRules, out List<PostGateRule>? postGateRules);

        Assert.Null(threadGateRules);
        Assert.Null(postGateRules);
    }

    [Fact]
    public void DisableRepliesUsesAnEmptyThreadGateWithoutChangingPostGateRules()
    {
        PostBuilder builder = new("Test post")
        {
            PostGateRules = [new DisableEmbeddingRule()],
            DisableReplies = true
        };

        _ = builder.ToPost(out List<ThreadGateRule>? threadGateRules, out List<PostGateRule>? postGateRules);

        Assert.Empty(threadGateRules!);
        Assert.IsType<DisableEmbeddingRule>(Assert.Single(postGateRules!));
    }

    [Fact]
    public void SettingPostGateRulesDoesNotChangeReplyRestrictionState()
    {
        PostBuilder builder = new("Test post")
        {
            PostGateRules = [new DisableEmbeddingRule()]
        };

        Assert.False(builder.DisableReplies);
    }

    [Fact]
    public void DisablingEmbeddingRemovesEveryDisableRuleWithoutMutatingDuringEnumeration()
    {
        PostBuilder builder = new("Test post")
        {
            PostGateRules = [new DisableEmbeddingRule(), new DisableEmbeddingRule()],
            DisableEmbedding = false
        };

        Assert.Null(builder.PostGateRules);
    }

    [Fact]
    public async Task ExtractFacetsShouldNotApplyFacetsWhenTheTextChangesDuringExtraction()
    {
        PostBuilder postBuilder = new("Hello #world");

        // Facet indexes are byte offsets into the text they were extracted from, so facets
        // extracted from text that has since been replaced must be discarded.
        MutatingFacetExtractor extractor = new(postBuilder, "Something completely different");

        PostBuilder result = await postBuilder.ExtractFacetsAsync(extractor, TestContext.Current.CancellationToken);

        Assert.Same(postBuilder, result);
        Assert.Empty(postBuilder.Facets);
    }

    [Fact]
    public async Task ExtractFacetsShouldApplyFacetsWhenTheTextIsUnchanged()
    {
        PostBuilder postBuilder = new("Hello #world");

        MutatingFacetExtractor extractor = new(postBuilder, null);

        PostBuilder result = await postBuilder.ExtractFacetsAsync(extractor, TestContext.Current.CancellationToken);

        Assert.Same(postBuilder, result);
        Assert.Single(postBuilder.Facets);
    }

    private sealed class MutatingFacetExtractor(PostBuilder postBuilder, string? replacementText) : IFacetExtractor
    {
        public async Task<IList<Facet>> ExtractFacets(string text, CancellationToken cancellationToken = default)
        {
            await Task.Yield();

            if (replacementText is not null)
            {
                postBuilder.WithText(replacementText);
            }

            return [new Facet(new ByteSlice(6, 12), [new TagFacetFeature("world")])];
        }
    }
    [Fact]
    public void SettingTextViaBuilderConstructorShouldSetPostRecordText()
    {
        const string expected = "Test Text";

        PostBuilder builder = new(expected);
        Post postRecord = builder.ToPost();

        Assert.Equal(expected, postRecord.Text);
    }

    [Fact]
    public void SettingTextViaBuilderConstructorShouldReflectInBuilderTextProperty()
    {
        const string expected = "Test Text";

        var builder = new PostBuilder(expected);

        Assert.Equal(expected, builder.Text);
    }

    [Fact]
    public void SettingALanguageViaBuilderConstructorShouldSetPostRecordLangs()
    {
        const string expected = "en-uk";

        var builder = new PostBuilder("hello", lang: expected);

        Post postRecord = builder.ToPost();

        Assert.NotNull(postRecord.Langs);
        string item = Assert.Single(postRecord.Langs);
        Assert.Equal(expected, item);
    }

    [Fact]
    public void SettingALanguageViaBuilderConstructorShouldReflectInBuilderLanguageProperty()
    {
        const string expected = "en-uk";

        var builder = new PostBuilder("hello", lang: expected);

        Assert.NotNull(builder.Langs);
        string item = Assert.Single(builder.Langs);
        Assert.Equal(expected, item);
    }

    [Fact]
    public void SettingALanguagesViaBuilderConstructorShouldSetPostRecordLangs()
    {
        string[] expected = ["en-uk", "en-ie"];

        var builder = new PostBuilder("hello", expected);

        Post postRecord = builder.ToPost();

        Assert.NotNull(postRecord.Langs);
        Assert.Equal(expected, postRecord.Langs);
    }

    [Fact]
    public void SettingLanguagesViaBuilderConstructorShouldReflectInBuilderLanguageProperty()
    {
        string[] expected = ["en-uk", "en-ie"];

        var builder = new PostBuilder("hello", langs: expected);

        Assert.NotNull(builder.Langs);
        Assert.Equal(expected, builder.Langs);
    }

    [Fact]
    public void ConstructorShouldNotAllowPostsOverMaximumLength()
    {
        string exact = new('a', Maximum.PostLengthInGraphemes);
        string tooLong = new('a', Maximum.PostLengthInGraphemes + 1);

        _ = new PostBuilder(exact);

        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>("text", () =>
        {
            _ = new PostBuilder(tooLong);
        });
    }

    [Fact]
    public void AddingAStringToAPostBuilderAppendsTheString()
    {
        var builder = new PostBuilder("hello");
        builder += " world";

        Assert.Equal("hello world", builder.Text);

        Post postRecord = builder.ToPost();

        Assert.Equal("hello world", postRecord.Text);
    }

    [Fact]
    public void AddingACharacterToAPostBuilderAppendsTheString()
    {
        var builder = new PostBuilder("hello");
        builder += '!';

        Assert.Equal("hello!", builder.Text);

        Post postRecord = builder.ToPost();

        Assert.Equal("hello!", postRecord.Text);
    }

    [Fact]
    public void AddingAStringToAPostBuilderCreatedWithNoTextAppendsTheString()
    {
        var builder = new PostBuilder("");
        builder += "hello world";

        Assert.Equal("hello world", builder.Text);

        Post postRecord = builder.ToPost();

        Assert.Equal("hello world", postRecord.Text);
    }

    [Fact]
    public void AddingACharacterToAPostBuilderCreatedWithNoTextAppendsTheCharacter()
    {
        var builder = new PostBuilder("");
        builder += '!';

        Assert.Equal("!", builder.Text);

        Post postRecord = builder.ToPost();

        Assert.Equal("!", postRecord.Text);
    }

    [Fact]
    public void TryingToGetThePostRecordForAPostWithNullTextNoImagesAndIsNotARepostThrowsPostBuilderException()
    {
        var builder = new PostBuilder((string?)null);
        Assert.Throws<PostBuilderException>(() =>
        {
            _ = builder.ToPost();
        });
    }

    [Fact]
    public void TryingToGetThePostRecordForAPostWithEmptyTextAndNoEmbedSucceeds()
    {
        PostBuilder builder = new(string.Empty);

        Assert.Equal(string.Empty, builder.ToPost().Text);
    }

    [Fact]
    public void TryingToGetThePostRecordForAPostWithAnEmptyQuotePostSucceeds()
    {
        var builder = new PostBuilder("Quote")
        {
            QuotePost = new StrongReference(
                            new AtUri("at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.feed.post/3ksayja4oof2z"),
                            new Cid("bafyreih5pxnryqrmcfefnxcpqezzosgozd4n4nw37o6cu52h4m7wefjmmq"))

        };

        _ = builder.ToPost();
    }

    [Fact]
    public void TryingToGetThePostRecordForAnTextReplyPostSucceeds()
    {
        var builder = new PostBuilder("Reply")
        {
            InReplyTo = new ReplyReferences(
                            new StrongReference(
                                new AtUri("at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.feed.post/3ksayja4oof2z"),
                                new Cid("bafyreih5pxnryqrmcfefnxcpqezzosgozd4n4nw37o6cu52h4m7wefjmmq")),
                            new StrongReference(
                                new AtUri("at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.feed.post/3ksayja4oof2z"),
                                new Cid("bafyreih5pxnryqrmcfefnxcpqezzosgozd4n4nw37o6cu52h4m7wefjmmq")))

        };

        _ = builder.ToPost();
    }

    [Fact]
    public void TryingToGetThePostRecordForAnEmptyReplyPostSucceeds()
    {
        var builder = new PostBuilder("")
        {
            InReplyTo = new ReplyReferences(
                            new StrongReference(
                                new AtUri("at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.feed.post/3ksayja4oof2z"),
                                new Cid("bafyreih5pxnryqrmcfefnxcpqezzosgozd4n4nw37o6cu52h4m7wefjmmq")),
                            new StrongReference(
                                new AtUri("at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.feed.post/3ksayja4oof2z"),
                                new Cid("bafyreih5pxnryqrmcfefnxcpqezzosgozd4n4nw37o6cu52h4m7wefjmmq")))

        };

        Assert.Equal(string.Empty, builder.ToPost().Text);
    }

    [Fact]
    public void ConstructorAllowsAnEmptyTag()
    {
        List<string> tags = [string.Empty];

        PostBuilder builder = new("text", tags: tags);

        Assert.Equal(tags, builder.Tags);
    }

    [Fact]
    public void ConstructorThrowsWhenTagsContainNull()
    {
        List<string> tags = [null!];

        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => new PostBuilder("text", tags: tags));

        Assert.Equal("tags", exception.ParamName);
    }

    [Fact]
    public void ConstructorThrowsWhenAnTooLongTagInGraphemesIsPassed()
    {
        List<string> tags = [new('x', Maximum.TagLengthInGraphemes + 1)];

        ArgumentOutOfRangeException caughtException = Assert.Throws<ArgumentOutOfRangeException>(() => new PostBuilder("text", tags: tags));

        Assert.Equal("tags", caughtException.ParamName);
    }

    [Fact]
    public void ConstructorThrowsWhenAnTooLongTagInBytesIsPassed()
    {
        List<string> tags = [new('x', Maximum.TagLengthInBytes + 1)];

        ArgumentOutOfRangeException caughtException = Assert.Throws<ArgumentOutOfRangeException>(() => new PostBuilder("text", tags: tags));

        Assert.Equal("tags", caughtException.ParamName);
    }

    [Fact]
    public void ConstructorSetsTagProperty()
    {
        List<string> tags = ["1", "2", "3", "4", "5", "6", "7", "8"];

        var actual = new PostBuilder("text", createdAt: DateTimeOffset.UtcNow, tags: tags);

        Assert.Equal(tags, actual.Tags);
    }

    [Fact]
    public void InReplyToIsSetInResultantPost()
    {
        var replyReferences = new ReplyReferences(
            new StrongReference("at://did:plc:identifier/app.bsky.feed.post/rkey", "bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4"),
            new StrongReference("at://did:plc:identifier/app.bsky.feed.post/rkey", "bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4"));

        var postBuilder = new PostBuilder("test")
        {
            InReplyTo = replyReferences
        };

        var post = postBuilder.ToPost();

        Assert.NotNull(post.Reply);
        Assert.Equal(replyReferences.Parent, post.Reply.Parent);
        Assert.Equal(replyReferences.Root, post.Reply.Root);

        postBuilder = new PostBuilder("test")
            .ReplyTo(replyReferences);

        post = postBuilder.ToPost();

        Assert.NotNull(post.Reply);
        Assert.Equal(replyReferences.Parent, post.Reply.Parent);
        Assert.Equal(replyReferences.Root, post.Reply.Root);
    }

    [Fact]
    public void QuoteIsSetInResultantPost()
    {
        var quotedPost = new StrongReference("at://did:plc:identifier/app.bsky.feed.post/rkey", "bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4");

        var postBuilder = new PostBuilder("test")
        {
            QuotePost = quotedPost
        };

        var post = postBuilder.ToPost();

        Assert.NotNull(post.EmbeddedRecord);
        EmbeddedRecord typed = Assert.IsType<EmbeddedRecord>(post.EmbeddedRecord);
        EmbeddedRecord embeddedRecord = typed;
        Assert.NotNull(embeddedRecord);
        Assert.Equal(quotedPost.Uri, embeddedRecord.Record.Uri);
        Assert.Equal(quotedPost.Cid, embeddedRecord.Record.Cid);

        postBuilder = new PostBuilder("test").Quote(quotedPost);

        post = postBuilder.ToPost();
        Assert.NotNull(post.EmbeddedRecord);
        EmbeddedRecord typed_2 = Assert.IsType<EmbeddedRecord>(post.EmbeddedRecord);
        embeddedRecord = typed_2;
        Assert.NotNull(embeddedRecord);
        Assert.Equal(quotedPost.Uri, embeddedRecord.Record.Uri);
        Assert.Equal(quotedPost.Cid, embeddedRecord.Record.Cid);
    }

    [Fact]
    public void CanSetBothQuoteAndReplyToInResultantPost()
    {
        var quotedPost = new StrongReference("at://did:plc:identifier/app.bsky.feed.post/rkey", "bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4");
        var replyReferences = new ReplyReferences(
            new StrongReference("at://did:plc:identifier/app.bsky.feed.post/rkey", "bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4"),
            new StrongReference("at://did:plc:identifier/app.bsky.feed.post/rkey", "bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4"));

        var postBuilder = new PostBuilder("test")
        {
            QuotePost = quotedPost,
            InReplyTo = replyReferences
        };

        var post = postBuilder.ToPost();
        Assert.NotNull(post.EmbeddedRecord);
        EmbeddedRecord typed = Assert.IsType<EmbeddedRecord>(post.EmbeddedRecord);
        EmbeddedRecord embeddedRecord = typed;
        Assert.NotNull(embeddedRecord);
        Assert.Equal(quotedPost.Uri, embeddedRecord.Record.Uri);
        Assert.Equal(quotedPost.Cid, embeddedRecord.Record.Cid);
        Assert.NotNull(post.Reply);
        Assert.Equal(replyReferences.Parent, post.Reply.Parent);
        Assert.Equal(replyReferences.Root, post.Reply.Root);

        postBuilder = new PostBuilder("test")
            .Quote(quotedPost)
            .ReplyTo(replyReferences);
        post = postBuilder.ToPost();

        Assert.NotNull(post.EmbeddedRecord);
        EmbeddedRecord typed_2 = Assert.IsType<EmbeddedRecord>(post.EmbeddedRecord);
        embeddedRecord = typed_2;
        Assert.NotNull(embeddedRecord);
        Assert.Equal(quotedPost.Uri, embeddedRecord.Record.Uri);
        Assert.Equal(quotedPost.Cid, embeddedRecord.Record.Cid);
        Assert.NotNull(post.Reply);
        Assert.Equal(replyReferences.Parent, post.Reply.Parent);
        Assert.Equal(replyReferences.Root, post.Reply.Root);

        postBuilder = new PostBuilder("test")
            .ReplyTo(replyReferences)
            .Quote(quotedPost);
        post = postBuilder.ToPost();

        Assert.NotNull(post.EmbeddedRecord);
        EmbeddedRecord typed_3 = Assert.IsType<EmbeddedRecord>(post.EmbeddedRecord);
        embeddedRecord = typed_3;
        Assert.NotNull(embeddedRecord);
        Assert.Equal(quotedPost.Uri, embeddedRecord.Record.Uri);
        Assert.Equal(quotedPost.Cid, embeddedRecord.Record.Cid);
        Assert.NotNull(post.Reply);
        Assert.Equal(replyReferences.Parent, post.Reply.Parent);
        Assert.Equal(replyReferences.Root, post.Reply.Root);

        postBuilder = new PostBuilder("test")
        {
            QuotePost = quotedPost,
        }.ReplyTo(replyReferences);
        post = postBuilder.ToPost();

        Assert.NotNull(post.EmbeddedRecord);
        EmbeddedRecord typed_4 = Assert.IsType<EmbeddedRecord>(post.EmbeddedRecord);
        embeddedRecord = typed_4;
        Assert.NotNull(embeddedRecord);
        Assert.Equal(quotedPost.Uri, embeddedRecord.Record.Uri);
        Assert.Equal(quotedPost.Cid, embeddedRecord.Record.Cid);
        Assert.NotNull(post.Reply);
        Assert.Equal(replyReferences.Parent, post.Reply.Parent);
        Assert.Equal(replyReferences.Root, post.Reply.Root);

        postBuilder = new PostBuilder("test")
        {
            InReplyTo = replyReferences,
        }.Quote(quotedPost);
        post = postBuilder.ToPost();

        Assert.NotNull(post.EmbeddedRecord);
        EmbeddedRecord typed_5 = Assert.IsType<EmbeddedRecord>(post.EmbeddedRecord);
        embeddedRecord = typed_5;
        Assert.NotNull(embeddedRecord);
        Assert.Equal(quotedPost.Uri, embeddedRecord.Record.Uri);
        Assert.Equal(quotedPost.Cid, embeddedRecord.Record.Cid);
        Assert.NotNull(post.Reply);
        Assert.Equal(replyReferences.Parent, post.Reply.Parent);
        Assert.Equal(replyReferences.Root, post.Reply.Root);
    }

    [Fact]
    public void SelfLabelsAreSetInResultantPost()
    {
        var selfLabels = new SelfLabels(new SelfLabel(SelfLabelValues.Nudity));
        var postSelfLabels = new PostSelfLabels(selfLabels);
        PostBuilder postBuilder = new PostBuilder(
            "text",
            images: [new(new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text")],
            createdAt: DateTimeOffset.UtcNow)
            .SetSelfLabels(postSelfLabels);

        var post = postBuilder.ToPost();
        Assert.Equivalent(
            selfLabels,
            post.Labels);

        postBuilder = new PostBuilder(
            "text",
            images: [new(new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text")],
            createdAt: DateTimeOffset.UtcNow)
            .ContainsNudity();

        post = postBuilder.ToPost();
        Assert.Equivalent(
            selfLabels,
            post.Labels);

        postBuilder = new PostBuilder(
            "text",
            images: [new(new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text")],
            createdAt: DateTimeOffset.UtcNow)
            .Add(new SelfLabel(SelfLabelValues.Nudity));

        post = postBuilder.ToPost();
        Assert.Equivalent(
            selfLabels,
            post.Labels);
    }

    [Fact]
    public void ConstructorShouldThrowWhenAddingTooManyImagesWithNoAspectRatio()
    {
        _ = new PostBuilder(
                "Image Test",
                images:
                [
                    new (new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text"),
                    new (new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text"),
                    new (new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text"),
                    new (new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text"),
                ]);

        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>("images", () =>
        {
            _ = new PostBuilder(
                "Image Test",
                images:
                [
                    new (new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text"),
                    new (new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text"),
                    new (new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text"),
                    new (new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text"),
                    new (new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text")
                ]);
        });
    }

    [Fact]
    public void ConstructorShouldThrownWhenAddingTooManyGalleryImages()
    {
        List<GalleryImage> galleryImages = [];

        for (int i = 0; i < 10; i++)
        {
            galleryImages.Add(new(new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text", new AspectRatio(128, 128)));
        }

        _ = new PostBuilder(
            "Gallery Images Test",
            galleryImages: galleryImages);

        galleryImages.Add(new(new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text", new AspectRatio(128, 128)));

        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>("galleryImages", () =>
        {
            _ = new PostBuilder(
                "Gallery Images Test",
                galleryImages: galleryImages);
        });
    }

    [Fact]
    public void ConstructorShouldNotThrowIfTooManyImagesWithAnAspectRatioButUnderTheGalleryLimitAreAdded()
    {
        List<EmbeddedImage> images = [];

        for (int i = 0; i < Maximum.GalleryItems; i++)
        {
            images.Add(new(new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text", new AspectRatio(128, 128)));
        }

        _ = new PostBuilder(
            "Gallery Auto Convert Images Test",
            images: images);

    }

    [Fact]
    public void ConstructorAddingOverImageMaximumWithAspectRatioResultsInAnEmbeddedGalleryRecord()
    {
        List<EmbeddedImage> images = [];

        for (int i = 0; i < Maximum.GalleryItems; i++)
        {
            images.Add(new(new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text", new AspectRatio(128, 128)));
        }

        PostBuilder postBuilder = new(
            "Gallery Auto Convert Images Test",
            images: images);

        Post post = postBuilder.ToPost();

        Assert.IsType<EmbeddedGallery>(post.EmbeddedRecord);
    }

    [Fact]
    public void ConstructorAddingUnderImageMaximumResultsInAnEmbeddedImagesRecord()
    {
        List<EmbeddedImage> images = [];

        for (int i = 0; i < Maximum.ImagesInPost; i++)
        {
            images.Add(new(new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1), "alt text", new AspectRatio(128, 128)));
        }

        PostBuilder postBuilder = new(
            "Gallery Auto Convert Images Test",
            images: images);

        Post post = postBuilder.ToPost();

        Assert.IsType<EmbeddedImages>(post.EmbeddedRecord);
    }

    [Fact]
    public void AddingImagesAndKeepingUnderThePostImageLimitResultsInAnEmbeddedImagesRecord()
    {
        PostBuilder postBuilder = new("Embedded Images Test");

        for (int i = 0; i < Maximum.ImagesInPost; i++)
        {
            postBuilder.Add(
                new EmbeddedImage(
                    image: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1),
                    altText: "alt text",
                    aspectRatio: new AspectRatio(128, 128))
                );
        }

        Post post = postBuilder.ToPost();
        Assert.IsType<EmbeddedImages>(post.EmbeddedRecord);
    }

    [Fact]
    public void AddingImagesArrayUnderThePostImageLimitResultsInAnEmbeddedImagesRecord()
    {
        List<EmbeddedImage> images = [];
        for (int i = 0; i < Maximum.ImagesInPost; i++)
        {
            images.Add(new EmbeddedImage(
                image: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1),
                altText: "alt text",
                aspectRatio: new AspectRatio(128, 128)));
        }

        PostBuilder postBuilder = new("Embedded Images Test");
        postBuilder.Add(images);

        Post post = postBuilder.ToPost();
        Assert.IsType<EmbeddedImages>(post.EmbeddedRecord);
    }

    [Fact]
    public void AddingImagesAndGoingOverThePostImageLimitResultsInAnEmbeddedGalleryRecord()
    {
        PostBuilder postBuilder = new("Embedded Images Test");

        for (int i = 0; i <= Maximum.ImagesInPost; i++)
        {
            postBuilder.Add(
                new EmbeddedImage(
                    image: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1),
                    altText: "alt text",
                    aspectRatio: new AspectRatio(128, 128))
                );
        }

        Post post = postBuilder.ToPost();
        Assert.IsType<EmbeddedGallery>(post.EmbeddedRecord);
    }

    [Fact]
    public void AddingGalleryImagesAndGoingOverTheGalleryImageLimitResultsInAnException()
    {
        PostBuilder postBuilder = new("Embedded Gallery Test");
        for (int i = 0; i < Maximum.GalleryItems; i++)
        {
            postBuilder.Add(
                new GalleryImage(
                    image: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1),
                    altText: "alt text",
                    aspectRatio: new AspectRatio(128, 128))
                );
        }
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>("image", () =>
        {
            postBuilder.Add(
                new GalleryImage(
                    image: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1),
                    altText: "alt text",
                    aspectRatio: new AspectRatio(128, 128))
                );
        });
    }

    [Fact]
    public void AddingImagesAndGoingOverTheGalleryImageLimitResultsInAnException()
    {
        PostBuilder postBuilder = new("Embedded Gallery Test");
        for (int i = 0; i < Maximum.GalleryItems; i++)
        {
            postBuilder.Add(
                new EmbeddedImage(
                    image: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1),
                    altText: "alt text",
                    aspectRatio: new AspectRatio(128, 128))
                );
        }
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>("image", () =>
        {
            postBuilder.Add(
                new EmbeddedImage(
                    image: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1),
                    altText: "alt text",
                    aspectRatio: new AspectRatio(128, 128))
                );
        });
    }

    [Fact]
    public void AddingGalleryImagesToAPostQuotingAPostResultsInAnEmbeddedRecordWithMedia()
    {
        PostBuilder postBuilder = new("Embedded Gallery Test");
        postBuilder.Quote(new StrongReference(
            "at://did:plc:hfgp6pj3akhqxntgqwramlbg/app.bsky.feed.post/3mo6lfpduzs27",
            "bafyreidy5bwjjqxh6v3mvlnbrmpn37qce5r7ggdvbfqq7yszm5uq2qbhyu"));
        for (int i = 0; i < Maximum.GalleryItems; i++)
        {
            postBuilder.Add(
                new GalleryImage(
                    image: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1),
                    altText: "alt text",
                    aspectRatio: new AspectRatio(128, 128))
                );
        }
        Post post = postBuilder.ToPost();
        Assert.IsType<EmbeddedRecordWithMedia>(post.EmbeddedRecord);
    }

    [Fact]
    public void CannotAddGalleryImagesWhenAPostBuilderAlreadyHasVideo()
    {
        PostBuilder postBuilder = new("Gallery/Video Test");
        postBuilder.Add(
            new EmbeddedVideo(
                video: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "video/mp4", 1),
                altText: "alt text",
                aspectRatio: new AspectRatio(128, 128))
            );

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
        {
            postBuilder.Add(
                 new GalleryImage(
                    image: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1),
                    altText: "alt text",
                    aspectRatio: new AspectRatio(128, 128))
                );
        });
    }

    [Fact]
    public void CannotAddedStrongReferenceWhenAPostBuilderAlreadyHasAQuote()
    {
        PostBuilder postBuilder = new("Double Quote Test");
        StrongReference originalQuote = new(
            "at://did:plc:hfgp6pj3akhqxntgqwramlbg/app.bsky.feed.post/3mo6lfpduzs27",
            "bafyreidy5bwjjqxh6v3mvlnbrmpn37qce5r7ggdvbfqq7yszm5uq2qbhyu");
        StrongReference replacementQuote = new(
            "at://did:plc:hfgp6pj3akhqxntgqwramlbg/app.bsky.feed.post/3mo6lfpduzs28",
            "bafyreidy5bwjjqxh6v3mvlnbrmpn37qce5r7ggdvbfqq7yszm5uq2qbhyu");

        postBuilder.Quote(originalQuote);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
        {
            _ = postBuilder + replacementQuote;
        });

        Assert.Equal(originalQuote, postBuilder.QuotePost);
    }

    [Fact]
    public void AddingImagesArrayUpToThePostImageLimitResultsInAnInvalidOperationException()
    {
        List<EmbeddedImage> images = [];
        for (int i = 0; i < Maximum.ImagesInPost; i++)
        {
            images.Add(new EmbeddedImage(
                image: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1),
                altText: $"Image {i + 1}",
                aspectRatio: new AspectRatio(128, 128)));
        }
        List<GalleryImage> galleryImages = [];
        for (int i = 0; i < Maximum.GalleryItems; i++)
        {
            galleryImages.Add(new GalleryImage(
                image: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1),
                altText: $"Gallery {i + 1}",
                aspectRatio: new AspectRatio(128, 128)));
        }

        PostBuilder postBuilder = new("Embedded Images Test");
        postBuilder.Add(images);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => postBuilder.Add(galleryImages));
    }

    [Theory]
    [InlineData(4, 6, false)]  // 10 -> ok
    [InlineData(4, 7, true)]   // 11 -> throw
    [InlineData(0, 10, false)] // 10 -> ok
    [InlineData(0, 11, true)]  // 11 -> throw
    [InlineData(3, 8, true)]   // 11 -> throw
    public void AddingImageBatchThatExceedsGalleryLimitWithExistingStandaloneImagesThrows(int standalone, int batch, bool shouldThrow)
    {
        PostBuilder postBuilder = new("Regression #7");

        List<EmbeddedImage> images = [];
        for (int i = 0; i < standalone; i++)
        {
            images.Add(new EmbeddedImage(
                image: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1),
                altText: $"Image {i + 1}",
                aspectRatio: new AspectRatio(128, 128)));
        }

        foreach (EmbeddedImage image in images)
        {
            postBuilder.Add(image);
        }

        images.Clear();
        for (int i = 0; i < batch; i++)
        {
            images.Add(new EmbeddedImage(
                image: new Blob(new CidLink("bafkreia3ww67kqsgkxy6bfgu4dxxyp52b3e2ghqbpoj7qt4iuupfx6c45a"), "image/jpg", 1),
                altText: $"Image {i + 1}",
                aspectRatio: new AspectRatio(128, 128)));
        }

        if (shouldThrow)
        {
            ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(
                "images", () => postBuilder.Add(images));
        }
        else
        {
            postBuilder.Add(images);
            Assert.Equal(standalone + batch, Assert.IsType<EmbeddedGallery>(postBuilder.ToPost().EmbeddedRecord).Count);
        }
    }

}
