// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using idunno.Bluesky.AspNet.Labeler.UI;

namespace idunno.Bluesky.Labeler.Cli.Test;

/// <summary>Prevents read-only state inspection from being presented as a completed mutation.</summary>
public class UiOperationFeedbackTests
{
    [Theory]
    [InlineData("getRetirementState", "", false)]
    [InlineData("getRetirementState", "saved-workflow-id", false)]
    [InlineData("getOperation", "command-id", false)]
    [InlineData("getPolicy", "command-id", false)]
    [InlineData("searchModeration", "command-id", false)]
    [InlineData("beginRetirement", "", false)]
    [InlineData("beginRetirement", "command-id", true)]
    [InlineData("changeTeam", "command-id", true)]
    [InlineData("savePolicy", "command-id", true)]
    public void OnlyMutationCommandsWithAnOperationIdProduceCompletionFeedback(string method, string operationId, bool expected) =>
        Assert.Equal(expected, UiPageHelpers.ShouldShowOperationCompletion(method, operationId));

    [Theory]
    [InlineData("NotStarted", "Not Started")]
    [InlineData("Active", "Active")]
    [InlineData("AwaitingHostAcknowledgement", "Awaiting Host Acknowledgement")]
    [InlineData("HTTPStatus", "HTTP Status")]
    public void EnumLabelsSeparatePascalCaseWords(string value, string expected) =>
        Assert.Equal(expected, UiPageHelpers.FormatEnumLabel(value));

    [Theory]
    [InlineData("tools.ozone.report.defs#reasonMisleadingSpam", "Spam")]
    [InlineData("com.atproto.moderation.defs#reasonSpam", "Spam (legacy)")]
    [InlineData("example.custom#reason", "example.custom#reason")]
    [InlineData(null, "")]
    public void ReportReasonNamesPreserveUnknownIdentifiers(string? value, string expected) =>
        Assert.Equal(expected, ReportReasonOptions.Format(value));

    [Theory]
    [InlineData("audit-export-started", "Audit download started")]
    [InlineData("policy-observation", "Public policy checked")]
    [InlineData("authenticate-browser", "Browser sign-in")]
    [InlineData("deleteDraft", "Draft deletion")]
    [InlineData("team-read", "Team viewed")]
    [InlineData("policy-draft", "Policy draft")]
    [InlineData("remote-administration-enabled", "Remote administration enabled")]
    [InlineData("maintenance-AwaitingHostAcknowledgement", "Maintenance Awaiting Host Acknowledgement")]
    [InlineData("custom-action", "Custom action")]
    [InlineData("Moderate", "Permission check: moderate")]
    [InlineData("ManageTeam", "Permission check: manage team")]
    [InlineData("case-assign", "Case assignment changed")]
    [InlineData("case-inspection", "Case viewed")]
    [InlineData("beginRetirement", "Begin Retirement")]
    [InlineData("HTTPStatus", "HTTP Status")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void AuditActionNamesRetainReadableUnknownActions(string? value, string expected) =>
        Assert.Equal(expected, UiPageHelpers.FormatAuditAction(value));

    [Theory]
    [InlineData("""{"succeeded":true,"changed":true,"labelSequence":44}""", "Created label #44")]
    [InlineData("""{"succeeded":true,"changed":false,"labelSequence":4}""", "Matched existing label #4 (no change)")]
    [InlineData("""{"succeeded":true,"changed":false}""", "No change: nothing to withdraw")]
    [InlineData("""{"succeeded":true}""", "Succeeded")]
    [InlineData("""{"succeeded":false,"changed":false,"labelSequence":4}""", "Denied/failed")]
    [InlineData("""{"succeeded":true,"targetCount":1,"firstLabelSequence":7,"lastLabelSequence":7}""", "Created 1 label (#7)")]
    [InlineData("""{"succeeded":true,"targetCount":3,"firstLabelSequence":7,"lastLabelSequence":9}""", "Created 3 labels (#7–#9)")]
    [InlineData("""{"succeeded":true,"action":"automatic-assignment","targetCount":2}""", "Assigned 2 cases")]
    [InlineData("""{"succeeded":true,"action":"Moderate","target":"did:web:subject.invalid","labelValue":"spam"}""", "Allowed")]
    [InlineData("""{"succeeded":false,"action":"Moderate"}""", "Denied")]
    public void AuditOutcomesDistinguishCreatedFromMatchedLabels(string json, string expected)
    {
        using JsonDocument entry = JsonDocument.Parse(json);
        Assert.Equal(expected, UiPageHelpers.FormatAuditOutcome(entry.RootElement));
    }

    [Fact]
    public void PermissionChecksAreGroupedOnlyUnderTheLabelActionOfTheirOwnAttempt()
    {
        using JsonDocument page = JsonDocument.Parse("""
            [
                {"sequence":20,"operationId":"retry","action":"Moderate","actor":"did:web:a.invalid","succeeded":false,"target":"did:web:s.invalid","targetRequested":true},
                {"sequence":19,"operationId":"retry","action":"Moderate","actor":"did:web:a.invalid","succeeded":true,"target":"did:web:s.invalid"},
                {"sequence":18,"operationId":"retry","action":"Moderate","actor":"did:web:a.invalid","succeeded":true},
                {"sequence":17,"operationId":"retry","action":"Issue","actor":"did:web:a.invalid","succeeded":true,"target":"did:web:s.invalid"},
                {"sequence":16,"operationId":"retry","action":"Moderate","actor":"did:web:a.invalid","succeeded":true,"target":"did:web:s.invalid"},
                {"sequence":15,"operationId":"retry","action":"Moderate","actor":"did:web:a.invalid","succeeded":true},
                {"sequence":14,"operationId":"retry","action":"Moderate","actor":"did:web:a.invalid","succeeded":false,"target":"did:web:s.invalid","targetRequested":true},
                {"sequence":13,"operationId":"nothing","action":"Moderate","actor":"did:web:a.invalid","succeeded":true,"target":"at://did:web:s.invalid/app.bsky.feed.post/p"},
                {"sequence":12,"operationId":"nothing","action":"Negate","actor":"did:web:a.invalid","succeeded":true,"target":"at://did:web:s.invalid/app.bsky.feed.post/p"},
                {"sequence":11,"operationId":"nothing","action":"Moderate","actor":"did:web:a.invalid","succeeded":true,"target":"at://did:web:s.invalid/app.bsky.feed.post/p"},
                {"sequence":10,"operationId":"nothing","action":"Moderate","actor":"did:web:a.invalid","succeeded":true},
                {"sequence":9,"operationId":"shared","action":"case-assign","actor":"did:web:a.invalid","succeeded":true},
                {"sequence":8,"operationId":"shared","action":"Moderate","actor":"did:web:a.invalid","succeeded":true},
                {"sequence":7,"operationId":"nothing","action":"Moderate","actor":"did:web:b.invalid","succeeded":true},
                {"sequence":6,"operationId":"nothing","action":"Moderate","actor":"did:web:a.invalid","localIdentity":"system:other","succeeded":true},
                {"sequence":2,"operationId":"","action":"Inspect","actor":"did:web:a.invalid","succeeded":true},
                {"sequence":1,"operationId":"orphan","action":"Moderate","actor":"did:web:a.invalid","succeeded":true}
            ]
            """);

        IReadOnlyList<AuditRow> rows = UiPageHelpers.GroupAuditEvents(page.RootElement, contiguous: true);

        Assert.Equal(
            ["20:", "19:", "18:", "17:15,16", "14:", "12:10,11,13", "9:", "8:", "7:", "6:", "2:", "1:"],
            rows.Select(row => row.Entry.GetProperty("sequence").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" +
                string.Join(',', row.PermissionChecks.Select(check => check.GetProperty("sequence").GetInt64()))));
    }

    [Fact]
    public void PermissionChecksAreNotGroupedWhenTheirAttemptStartIsBeyondThePageEdge()
    {
        using JsonDocument page = JsonDocument.Parse("""
            [
                {"sequence":17,"operationId":"retry","action":"Issue","actor":"did:web:a.invalid","succeeded":true,"target":"did:web:s.invalid"},
                {"sequence":16,"operationId":"retry","action":"Moderate","actor":"did:web:a.invalid","succeeded":true,"target":"did:web:s.invalid"}
            ]
            """);

        IReadOnlyList<AuditRow> rows = UiPageHelpers.GroupAuditEvents(page.RootElement, contiguous: true);

        Assert.Equal([17L, 16L], rows.Select(row => row.Entry.GetProperty("sequence").GetInt64()));
        Assert.All(rows, row => Assert.Empty(row.PermissionChecks));
    }

    [Fact]
    public void PermissionChecksAreNotGroupedWhenThePageOmitsEventsWithinAnAttempt()
    {
        using JsonDocument page = JsonDocument.Parse("""
            [
                {"sequence":19,"operationId":"retry","action":"Moderate","actor":"did:web:a.invalid","succeeded":true,"target":"did:web:s.invalid"},
                {"sequence":17,"operationId":"retry","action":"Issue","actor":"did:web:a.invalid","succeeded":true,"target":"did:web:s.invalid"},
                {"sequence":16,"operationId":"retry","action":"Moderate","actor":"did:web:a.invalid","succeeded":true,"target":"did:web:s.invalid"},
                {"sequence":15,"operationId":"retry","action":"Moderate","actor":"did:web:a.invalid","succeeded":true}
            ]
            """);

        IReadOnlyList<AuditRow> rows = UiPageHelpers.GroupAuditEvents(page.RootElement, contiguous: false);

        Assert.Equal([19L, 17L, 16L, 15L], rows.Select(row => row.Entry.GetProperty("sequence").GetInt64()));
        Assert.All(rows, row => Assert.Empty(row.PermissionChecks));
    }

    [Theory]
    [InlineData("""{"actor":"did:web:actor.invalid","target":"did:web:subject.invalid","targetRequested":true}""", "did:web:actor.invalid")]
    [InlineData("""{"target":"did:web:subject.invalid","targetRequested":false}""", "did:web:subject.invalid")]
    [InlineData("""[{"target":"did:web:subject.invalid","requested":true},{"target":"did:web:other.invalid","requested":false}]""", "did:web:other.invalid")]
    public void IdentityWarmingSkipsUnverifiedRequestedTargets(string json, string expected)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        HashSet<AtProto.Did> identities = [];
        UiPageHelpers.CollectIdentities(document.RootElement, identities);
        Assert.Equal([expected], identities.Select(did => did.Value));
    }

    [Theory]
    [InlineData("beginRetirement", "permanent retirement")]
    [InlineData("purgeRetiredData", "deleting retained label history")]
    [InlineData("confirmRetirementHostStopped", "recording that this server process has stopped")]
    [InlineData("attestKeyRemoval", "recording signing-key removal")]
    public void RetirementConfirmationTitlesDescribeActions(string value, string expected) =>
        Assert.Equal(expected, UiPageHelpers.FormatRetirementAction(value));
}
