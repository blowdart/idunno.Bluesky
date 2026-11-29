// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable BSKYSpaces

using idunno.AtProto.Space;

namespace idunno.AtProto.Test;

public class SpaceScopeBuilderTests
{
    [Fact]
    public void ForSpaceBuildsExactSpaceReadScope()
    {
        SpaceAtUri space = new("at:space/did:plc:owner/my.bulletin.board/self");

        string scope = SpaceScopeBuilder.ForSpace(space).WithActions(SpaceScopeActions.Read).Build();

        Assert.Equal("space:my.bulletin.board?authority=did:plc:owner&skey=self&action=read", scope);
    }

    [Fact]
    public void ForSpaceRejectsRecordUri()
    {
        SpaceAtUri record = new("at:space/did:plc:owner/my.bulletin.board/self/did:plc:author/my.bulletin.post/3abc");

        Assert.Throws<ArgumentException>(() => SpaceScopeBuilder.ForSpace(record));
    }

    [Fact]
    public void DefaultsAreOmitted()
    {
        string scope = SpaceScopeBuilder.ForSpaceType(new Nsid("my.bulletin.board"))
            .WithActions(SpaceScopeActions.Read | SpaceScopeActions.Create | SpaceScopeActions.Update | SpaceScopeActions.Delete)
            .Build();

        Assert.Equal("space:my.bulletin.board", scope);
    }

    [Fact]
    public void WildcardsAndCanonicalOrderingAreApplied()
    {
        string scope = SpaceScopeBuilder.ForAnySpaceType()
            .WithAnyAuthority()
            .WithCollections(new Nsid("my.bulletin.post"), new Nsid("my.bulletin.like"))
            .WithCollections(new Nsid("my.bulletin.post"))
            .WithActions(SpaceScopeActions.Delete)
            .WithActions(SpaceScopeActions.ReadSelf | SpaceScopeActions.Create)
            .WithManageOperations(SpaceScopeManageOperations.Delete | SpaceScopeManageOperations.Create)
            .Build();

        Assert.Equal(
            "space:*?authority=*&collection=my.bulletin.like&collection=my.bulletin.post&action=read_self&action=create&action=delete&manage=create&manage=delete",
            scope);
    }

    [Fact]
    public void AnyCollectionOverridesSpecificCollections()
    {
        string scope = SpaceScopeBuilder.ForSpaceType(new Nsid("my.bulletin.board"))
            .WithCollections(new Nsid("my.bulletin.post"))
            .WithAnyCollection()
            .WithActions(SpaceScopeActions.Create)
            .Build();

        Assert.Equal("space:my.bulletin.board?collection=*&action=create", scope);
    }

    [Fact]
    public void SelfAuthorityAndAnySpaceKeyRestoreDefaults()
    {
        SpaceAtUri space = new("at:space/did:plc:owner/my.bulletin.board/self");

        string scope = SpaceScopeBuilder.ForSpace(space)
            .WithSelfAuthority()
            .WithAnySpaceKey()
            .WithActions(SpaceScopeActions.Read)
            .Build();

        Assert.Equal("space:my.bulletin.board?action=read", scope);
    }

    [Theory]
    [InlineData("did:plc:owner", "a~b", "space:my.bulletin.board?authority=did:plc:owner&skey=a%7Eb&action=read")]
    [InlineData("did:plc:owner", "a:b", "space:my.bulletin.board?authority=did:plc:owner&skey=a:b&action=read")]
    public void ValuesAreEncodedLikeTheReferenceImplementation(string authority, string spaceKey, string expected)
    {
        string scope = SpaceScopeBuilder.ForSpaceType(new Nsid("my.bulletin.board"))
            .WithAuthority(new Did(authority))
            .WithSpaceKey(spaceKey)
            .WithActions(SpaceScopeActions.Read)
            .Build();

        Assert.Equal(expected, scope);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PercentEncodedExplicitAuthoritiesAreRejected(bool fromSpace)
    {
        Did authority = new("did:web:localhost%3A8080");
        Nsid spaceType = new("my.bulletin.board");
        SpaceScopeBuilder builder = fromSpace
            ? SpaceScopeBuilder.ForSpace(new SpaceAtUri(authority, spaceType, "self"))
            : SpaceScopeBuilder.ForSpaceType(spaceType).WithAuthority(authority).WithSpaceKey("self");
        builder.WithActions(SpaceScopeActions.Read);

        Assert.Throws<NotSupportedException>(builder.Build);
        Assert.Equal("space:my.bulletin.board?skey=self&action=read", builder.WithSelfAuthority().Build());
    }

    [Fact]
    public void BuildRequiresAnAction()
    {
        SpaceScopeBuilder builder = SpaceScopeBuilder.ForSpaceType(new Nsid("my.bulletin.board"))
            .WithManageOperations(SpaceScopeManageOperations.Create);

        Assert.Throws<InvalidOperationException>(builder.Build);
    }

    [Fact]
    public void InvalidSpaceKeyIsRejected()
    {
        SpaceScopeBuilder builder = SpaceScopeBuilder.ForAnySpaceType();

        Assert.Throws<ArgumentException>(() => builder.WithSpaceKey("not valid"));
    }

    [Fact]
    public void UndefinedFlagsAreRejected()
    {
        SpaceScopeBuilder builder = SpaceScopeBuilder.ForAnySpaceType();

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithActions((SpaceScopeActions)64));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithManageOperations((SpaceScopeManageOperations)8));
    }
}
