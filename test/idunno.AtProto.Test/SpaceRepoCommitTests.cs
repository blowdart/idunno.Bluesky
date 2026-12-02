// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Space;

namespace idunno.AtProto.Test;

public class SpaceRepoCommitTests
{
    private static readonly Nsid s_collection = new("app.bsky.bookmark");
    private static readonly RecordKey s_rkey = new("record");
    private static readonly Cid s_first = new("bafyreidefdycgbfy3oglcb6ism3eqhyp5llsrpzxjsuac2gsy4mtrtx244");
    private static readonly Cid s_second = new("bafyreidpw4cbv6gr4ukh33z23pvvrpr3wi4gnpmi4doamlsl3sa4rgri2a");
    private static readonly TimestampIdentifier s_rev = new("3k4duaz5vfs2b");
    private static readonly SpaceAtUri s_space = new("at:space/did:plc:owner/app.bsky.bookmark/test");
    private static readonly Did s_repo = new("did:plc:writer");

    [Fact]
    public void LtHashMatchesTheOfficialVectorAndPreservesIndependentState()
    {
        SpaceLtHash hash = new SpaceLtHash().Add("one").Add("two");
        Assert.Equal(
            Convert.FromHexString("ae05cb6d224379d9710c290c8529945c5b0e0fde9ead30b9699057ce701c63e7"),
            hash.GetDigest());

        byte[] persisted = hash.GetState();
        SpaceLtHash restored = new(persisted);
        persisted[0] ^= 0xff;
        Assert.Equal(hash, restored);
        Assert.Equal(hash.GetHashCode(), restored.GetHashCode());
        Assert.Equal(hash, new SpaceLtHash().Add("two").Add("one"));
        Assert.True(hash.Remove("one").Remove("two").IsEmpty);
        Assert.False(restored.IsEmpty);
        Assert.Throws<ArgumentException>(() => new SpaceLtHash(new byte[32]));
    }

    [Fact]
    public void LtHashUsesMultisetAdditionAndSubtraction()
    {
        SpaceLtHash repeated = new SpaceLtHash().Add("record").Add("record");
        SpaceLtHash single = new SpaceLtHash().Add("record");

        Assert.NotEqual(single, repeated);
        Assert.Equal(single, repeated.Remove("record"));
        Assert.True(repeated.Remove("record").IsEmpty);
    }

    [Fact]
    public void ReplayAppliesCreateUpdateAndDeleteAndCanResumeFromState()
    {
        SpaceRepoOp create = new() { Rev = s_rev, Collection = s_collection, Rkey = s_rkey, Cid = s_first, Prev = null };
        SpaceRepoOp update = new() { Rev = s_rev, Collection = s_collection, Rkey = s_rkey, Cid = s_second, Prev = s_first };
        SpaceRepoOp delete = new() { Rev = s_rev, Collection = s_collection, Rkey = s_rkey, Cid = null, Prev = s_second };
        SpaceRepoCommit replay = new SpaceRepoCommit().ApplyOps([create, update]);
        SpaceRepoCommit expected = new SpaceRepoCommit().Add(s_collection, s_rkey, s_second);
        SpaceCommit commit = expected.ToCommit(s_space, s_repo, s_rev);

        Assert.True(replay.Matches(commit));
        Assert.Equal(expected.SetHash, replay.SetHash);
        SpaceRepoCommit resumed = new(replay.SetHash.GetState());
        Assert.True(resumed.Matches(commit));
        Assert.False(resumed.ApplyOp(delete).Matches(commit));
        Assert.True(resumed.SetHash.IsEmpty);
    }

    [Fact]
    public void RepoCommitCanStartFromReadRecords()
    {
        SpaceRepoRecord record = new(s_collection, s_rkey, s_first, default);
        SpaceRepoCommit fromRecords = SpaceRepoCommit.FromRecords([record]);
        SpaceRepoCommit added = new SpaceRepoCommit().Add(s_collection, s_rkey, s_first);

        Assert.Equal(added.SetHash, fromRecords.SetHash);
        Assert.True(fromRecords.Remove(s_collection, s_rkey, s_first).SetHash.IsEmpty);
    }

    [Fact]
    public void RecordPathRoundTripsItsComponents()
    {
        string path = SpaceRecordPath.Format(s_collection, s_rkey);
        (Nsid collection, RecordKey rkey) = SpaceRecordPath.Parse(path);

        Assert.Equal("app.bsky.bookmark/record", path);
        Assert.Equal(s_collection, collection);
        Assert.Equal(s_rkey, rkey);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("invalid/record")]
    [InlineData("app.bsky.bookmark/..")]
    [InlineData("app.bsky.bookmark/key/extra")]
    public void RecordPathRejectsInvalidIdentities(string path)
    {
        SpaceRepoVerificationException exception = Assert.Throws<SpaceRepoVerificationException>(() => SpaceRecordPath.Parse(path));
        Assert.Equal("InvalidSpaceRepo", exception.Code);
    }
}
