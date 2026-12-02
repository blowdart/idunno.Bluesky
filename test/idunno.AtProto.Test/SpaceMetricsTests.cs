// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Diagnostics.Metrics;

using idunno.AtProto.Space;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace idunno.AtProto.Test;

public sealed class SpaceMetricsTests
{
    [Fact]
    public void AccessChecksRecordOutcomeAndDuration()
    {
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
        using MetricCollector<long> accessChecks = new(
            meterFactory,
            SpaceMetrics.MeterName,
            "idunno.atproto.spaces.total.access_checks");
        using MetricCollector<double> accessCheckDuration = new(
            meterFactory,
            SpaceMetrics.MeterName,
            "idunno.atproto.spaces.access_check.duration");
        SpaceMetrics metrics = new(meterFactory);

        metrics.RecordAccessCheck(Stopwatch.GetTimestamp(), SpaceAccessCheckOutcome.Read);

        CollectedMeasurement<long> accessCheck = Assert.Single(accessChecks.GetMeasurementSnapshot());
        Assert.Equal(1, accessCheck.Value);
        Assert.Equal(SpaceAccessCheckOutcome.Read, accessCheck.Tags.Single(tag => tag.Key == "outcome").Value);
        CollectedMeasurement<double> duration = Assert.Single(accessCheckDuration.GetMeasurementSnapshot());
        Assert.True(duration.Value >= 0);
        Assert.Equal(SpaceAccessCheckOutcome.Read, duration.Tags.Single(tag => tag.Key == "outcome").Value);
    }

    [Fact]
    public void CredentialLookupsRecordTheirBoundedOutcome()
    {
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
        using MetricCollector<long> lookups = new(
            meterFactory,
            SpaceMetrics.MeterName,
            "idunno.atproto.spaces.total.credential_lookups");
        SpaceMetrics metrics = new(meterFactory);

        metrics.RecordCredentialLookup(SpaceCredentialLookupOutcome.Renewed);

        CollectedMeasurement<long> lookup = Assert.Single(lookups.GetMeasurementSnapshot());
        Assert.Equal(1, lookup.Value);
        Assert.Equal(SpaceCredentialLookupOutcome.Renewed, lookup.Tags.Single(tag => tag.Key == "outcome").Value);
    }

    [Fact]
    public void VerificationFailuresRecordOnlyProtocolCodesAndLogWithoutExceptionMessages()
    {
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
        using MetricCollector<long> failures = new(
            meterFactory,
            SpaceMetrics.MeterName,
            "idunno.atproto.spaces.total.verification_failures");
        using FakeLoggerProvider provider = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(provider));
        ILogger logger = loggerFactory.CreateLogger(nameof(SpaceMetricsTests));
        SpaceMetrics metrics = new(meterFactory);

        Assert.False(metrics.RecordVerificationFailure(
            SpaceOperation.GetRecord,
            new SpaceMacException("sensitive response content"),
            logger));
        Assert.False(metrics.RecordVerificationFailure(
            SpaceOperation.GetRecord,
            new InvalidOperationException("not a protocol verification failure"),
            logger));

        CollectedMeasurement<long> failure = Assert.Single(failures.GetMeasurementSnapshot());
        Assert.Equal(1, failure.Value);
        Assert.Equal(SpaceOperation.GetRecord, failure.Tags.Single(tag => tag.Key == "operation").Value);
        Assert.Equal("InvalidSpaceMac", failure.Tags.Single(tag => tag.Key == "code").Value);
        FakeLogRecord log = Assert.Single(provider.Collector.GetSnapshot());
        Assert.Equal(3020, log.Id.Id);
        Assert.Contains("InvalidSpaceMac", log.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sensitive response content", log.Message, StringComparison.Ordinal);
    }
}

