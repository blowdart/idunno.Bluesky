// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace idunno.Bluesky.AspNet.Labeler.UI;

/// <summary>Provides optional file paths for operator-authored Xenon notices.</summary>
internal sealed class OperatorNoticeFiles
{
    /// <summary>Gets or sets the optional path to the Terms page HTML fragment.</summary>
    public string? TermsFile { get; set; }

    /// <summary>Gets or sets the optional path to the Privacy page HTML fragment.</summary>
    public string? PrivacyFile { get; set; }
}

/// <summary>Stores notice fragments loaded before the Xenon host accepts requests.</summary>
internal sealed class OperatorNoticeContent
{
    /// <summary>Gets the Terms fragment, or <see langword="null" /> when the built-in page is used.</summary>
    public string? TermsHtml { get; private set; }

    /// <summary>Gets the Privacy fragment, or <see langword="null" /> when the built-in page is used.</summary>
    public string? PrivacyHtml { get; private set; }

    /// <summary>Sets the content loaded during application startup.</summary>
    /// <param name="termsHtml">The Terms fragment, if configured.</param>
    /// <param name="privacyHtml">The Privacy fragment, if configured.</param>
    internal void Set(string? termsHtml, string? privacyHtml)
    {
        TermsHtml = termsHtml;
        PrivacyHtml = privacyHtml;
    }
}

/// <summary>Loads configured notice fragments before the host begins serving requests.</summary>
internal sealed partial class OperatorNoticeContentStartupService(
    IOptions<OperatorNoticeFiles> files,
    IWebHostEnvironment environment,
    OperatorNoticeContent content,
    ILogger<OperatorNoticeContentStartupService> logger) : IHostedService
{
    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        string? termsHtml = await LoadAsync(
            files.Value.TermsFile,
            "LabelerUI:TermsFile",
            cancellationToken).ConfigureAwait(false);
        string? privacyHtml = await LoadAsync(
            files.Value.PrivacyFile,
            "LabelerUI:PrivacyFile",
            cancellationToken).ConfigureAwait(false);

        content.Set(termsHtml, privacyHtml);
        LogSelection("Terms", "LabelerUI:TermsFile", files.Value.TermsFile);
        LogSelection("Privacy", "LabelerUI:PrivacyFile", files.Value.PrivacyFile);
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Reads one configured fragment relative to the application content root.</summary>
    private async Task<string?> LoadAsync(
        string? configuredPath,
        string settingName,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(configuredPath, environment.ContentRootPath);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            throw new InvalidOperationException(
                $"The configured {settingName} path '{configuredPath}' is invalid.",
                exception);
        }

        string html;
        try
        {
            html = await File.ReadAllTextAsync(fullPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"The configured {settingName} file '{fullPath}' could not be read.",
                exception);
        }

        if (string.IsNullOrWhiteSpace(html))
        {
            throw new InvalidOperationException(
                $"The configured {settingName} file '{fullPath}' is empty.");
        }

        return html;
    }

    /// <summary>Logs whether a notice uses its built-in content or a configured fragment.</summary>
    private void LogSelection(string pageName, string settingName, string? configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            LogUsingBuiltIn(logger, pageName, settingName);
            return;
        }

        LogCustomNoticeLoaded(logger, pageName, configuredPath);
    }

    /// <summary>Logs that a page uses its built-in notice.</summary>
    [LoggerMessage(
        EventId = 7500,
        Level = LogLevel.Information,
        Message = "Using the built-in Xenon {PageName} notice because {SettingName} is not configured.")]
    private static partial void LogUsingBuiltIn(ILogger logger, string pageName, string settingName);

    /// <summary>Logs that an operator-authored notice was loaded.</summary>
    [LoggerMessage(
        EventId = 7501,
        Level = LogLevel.Information,
        Message = "Loaded the custom Xenon {PageName} notice from {Path}.")]
    private static partial void LogCustomNoticeLoaded(ILogger logger, string pageName, string path);
}
