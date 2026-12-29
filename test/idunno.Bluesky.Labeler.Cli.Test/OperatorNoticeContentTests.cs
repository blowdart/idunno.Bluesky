// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.AspNet.Labeler.UI;

using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace idunno.Bluesky.Labeler.Cli.Test;

/// <summary>Verifies startup handling for configured Xenon notice files.</summary>
public class OperatorNoticeContentTests
{
    [Fact]
    public async Task MissingConfiguredFileFailsStartupWithSettingAndPath()
    {
        string missingPath = Path.Combine(
            Path.GetTempPath(),
            "xenon-missing-notice-" + Guid.NewGuid().ToString("N"),
            "terms.html");
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        OperatorNoticeContentStartupService service = new(
            Options.Create(new OperatorNoticeFiles { TermsFile = missingPath }),
            builder.Environment,
            new OperatorNoticeContent(),
            NullLogger<OperatorNoticeContentStartupService>.Instance);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StartAsync(CancellationToken.None));

        Assert.Contains("LabelerUI:TermsFile", exception.Message, StringComparison.Ordinal);
        Assert.Contains(missingPath, exception.Message, StringComparison.Ordinal);
    }
}
