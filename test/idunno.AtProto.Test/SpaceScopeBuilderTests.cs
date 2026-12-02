// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Space;

namespace idunno.AtProto.Test;

public class SpaceScopeBuilderTests
{
    [Theory]
    [InlineData("space:my.bulletin.board?authority=*&action=read", true, true, false)]
    [InlineData("space?spaceType=my.bulletin.board&authority=*&action=read_self", false, true, false)]
    [InlineData("space:*?authority=*&collection=my.bulletin.post&action=create", false, false, true)]
    [InlineData("space:*?authority=*", true, true, false)]
    [InlineData("space:*?authority=*&collection=*", true, true, true)]
    [InlineData("space:*?authority=did:plc:other&collection=*", false, false, false)]
    [InlineData("space:*?authority=*&skey=other&collection=*", false, false, false)]
    public void ParsedGrantsRespectReadImplicationAndExplicitWriteCollections(string value, bool read, bool readSelf, bool create)
    {
        SpaceAtUri space = new("at:space/did:plc:owner/my.bulletin.board/self");
        SpaceScope scope = SpaceScope.Parse(value);

        Assert.Equal(read, scope.Matches(space, SpaceScopeActions.Read));
        Assert.Equal(readSelf, scope.Matches(space, SpaceScopeActions.ReadSelf));
        Assert.Equal(create, scope.Matches(space, SpaceScopeActions.Create, new Nsid("my.bulletin.post")));
    }

    [Fact]
    public void SelfAuthorityRequiresTheGrantingAccountAndManagementIsIndependent()
    {
        SpaceAtUri space = new("at:space/did:plc:owner/my.bulletin.board/self");
        SpaceScope scope = SpaceScope.Parse("space:my.bulletin.board?action=read_self&manage=update");

        Assert.False(scope.Matches(space, SpaceScopeActions.ReadSelf));
        Assert.False(scope.Matches(space, SpaceScopeActions.ReadSelf, accountDid: new Did("did:plc:other")));
        Assert.True(scope.Matches(space, SpaceScopeActions.ReadSelf, accountDid: space.SpaceDid));
        Assert.True(scope.MatchesManagement(space, SpaceScopeManageOperations.Update, space.SpaceDid));
        Assert.False(scope.MatchesManagement(space, SpaceScopeManageOperations.Delete, space.SpaceDid));
        Assert.False(scope.Matches(space, SpaceScopeActions.Update, new Nsid("my.bulletin.post"), space.SpaceDid));
    }

    [Fact]
    public void ScopeParsingDecodesValuesAndNormalizesDuplicateCollections()
    {
        SpaceScope scope = SpaceScope.Parse(
            "space:my.bulletin.board?authority=did%3Aweb%3Alocalhost%253A8080&skey=a%7Eb&collection=my.bulletin.post&collection=my.bulletin.post&action=create");
        Assert.Equal("did:web:localhost%3A8080", scope.Authority);
        Assert.Equal("a~b", scope.SpaceKey);
        Assert.Single(scope.Collections);
        Assert.True(scope.Matches(
            new SpaceAtUri("at:space/did:web:localhost%3A8080/my.bulletin.board/a~b"),
            SpaceScopeActions.Create,
            new Nsid("my.bulletin.post")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("space:my.bulletin.board?action=bogus")]
    [InlineData("space:my.bulletin.board?action=")]
    [InlineData("space:my.bulletin.board?authority=*&authority=self")]
    [InlineData("space:my.bulletin.board?collection=not-an-nsid")]
    [InlineData("space:my.bulletin.board?skey=%x")]
    [InlineData("space:my.bulletin.board?skey=a+b")]
    [InlineData("space:my.bulletin.board?unknown=value")]
    [InlineData("space:my.bulletin.board space:*")]
    [InlineData("space")]
    public void InvalidScopeSyntaxIsNotAGrant(string? value)
    {
        Assert.False(SpaceScope.TryParse(value, out SpaceScope? scope));
        Assert.Null(scope);
    }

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
