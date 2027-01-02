// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.Metrics;

using idunno.AtProto.DidPlcDirectory;
using idunno.AtProto.Firehose;
using idunno.AtProto.Jetstream.Spaces;
using idunno.AtProto.Plc;
using idunno.AtProto.Space;

using OpenTelemetry;
using OpenTelemetry.Metrics;

namespace idunno.AtProto.Test;

public class AtProtoMetricsExtensionsTests
{
    [Fact]
    public void AddAtProtoFirehoseMetricsRejectsNull()
    {
        Assert.Throws<ArgumentNullException>(
            "builder",
            () => AtProtoMetricsExtensions.AddAtProtoFirehoseMetrics(null!));
    }

    [Fact]
    public void AddAtProtoFirehoseMetricsReturnsTheBuilder()
    {
        MeterProviderBuilder builder = Sdk.CreateMeterProviderBuilder();

        Assert.Same(builder, builder.AddAtProtoFirehoseMetrics());
    }

    [Fact]
    public void AddAtProtoFirehoseMetricsCollectsOnlyTheFirehoseMeter()
    {
        using RecordingMetricExporter exporter = new();
        using PeriodicExportingMetricReader reader = new(exporter);
        using MeterProvider provider = Sdk.CreateMeterProviderBuilder()
            .AddAtProtoFirehoseMetrics()
            .AddReader(reader)
            .Build();
        using Meter firehoseMeter = new(FirehoseMetrics.MeterName, FirehoseMetrics.MeterVersion);
        using Meter otherMeter = new("idunno.AtProto.Test.Unregistered");
        Counter<long> firehoseCounter = firehoseMeter.CreateCounter<long>("test.firehose.messages");
        Counter<long> otherCounter = otherMeter.CreateCounter<long>("test.unregistered.messages");

        firehoseCounter.Add(1);
        otherCounter.Add(1);

        Assert.True(provider.ForceFlush());
        Assert.Contains("test.firehose.messages", exporter.MetricNames);
        Assert.DoesNotContain("test.unregistered.messages", exporter.MetricNames);
    }

    [Fact]
    public void AddPlcDirectoryStreamMetricsCollectsStreamMetricsButNotDirectoryRequests()
    {
        using RecordingMetricExporter exporter = new();
        using PeriodicExportingMetricReader reader = new(exporter);
        using MeterProvider provider = Sdk.CreateMeterProviderBuilder()
            .AddPlcDirectoryStreamMetrics()
            .AddReader(reader)
            .Build();
        PlcDirectoryStream stream = new();
        DirectoryMetrics directory = new(meterFactory: null);

        stream.Metrics.MessagesReceived.Add(1);
        directory.TotalRequests.Add(1);

        Assert.True(provider.ForceFlush());
        Assert.Contains("idunno.atproto.directorystream.total.messages", exporter.MetricNames);
        Assert.DoesNotContain("idunno.atproto.directory.requests.total", exporter.MetricNames);
    }

    [Fact]
    public void AddAtProtoSpacesMetricsRejectsNull()
    {
        Assert.Throws<ArgumentNullException>(
            "builder",
            () => AtProtoMetricsExtensions.AddAtProtoSpacesMetrics(null!));
    }

    [Fact]
    public void AddAtProtoSpacesMetricsReturnsTheBuilder()
    {
        MeterProviderBuilder builder = Sdk.CreateMeterProviderBuilder();

        Assert.Same(builder, builder.AddAtProtoSpacesMetrics());
    }

    [Fact]
    public void AddAtProtoSpacesMetricsCollectsOnlyTheSpacesMeter()
    {
        using RecordingMetricExporter exporter = new();
        using PeriodicExportingMetricReader reader = new(exporter);
        using MeterProvider provider = Sdk.CreateMeterProviderBuilder()
            .AddAtProtoSpacesMetrics()
            .AddReader(reader)
            .Build();
        using Meter spacesMeter = new(SpaceMetrics.MeterName, SpaceMetrics.MeterVersion);
        using Meter otherMeter = new("idunno.AtProto.Test.Unregistered");
        Counter<long> spacesCounter = spacesMeter.CreateCounter<long>("test.spaces.operations");
        Counter<long> otherCounter = otherMeter.CreateCounter<long>("test.unregistered.operations");

        spacesCounter.Add(1);
        otherCounter.Add(1);

        Assert.True(provider.ForceFlush());
        Assert.Contains("test.spaces.operations", exporter.MetricNames);
        Assert.DoesNotContain("test.unregistered.operations", exporter.MetricNames);
    }

    [Fact]
    public void AddAtProtoJetstreamSpacesMetricsRejectsNull()
    {
        Assert.Throws<ArgumentNullException>(
            "builder",
            () => AtProtoMetricsExtensions.AddAtProtoJetstreamSpacesMetrics(null!));
    }

    [Fact]
    public void AddAtProtoJetstreamSpacesMetricsCollectsTheControlClientMeterButNotTheSpacesMeter()
    {
        using RecordingMetricExporter exporter = new();
        using PeriodicExportingMetricReader reader = new(exporter);
        using MeterProvider provider = Sdk.CreateMeterProviderBuilder()
            .AddAtProtoJetstreamSpacesMetrics()
            .AddReader(reader)
            .Build();
        JetstreamSpacesAppMetrics metrics = new(meterFactory: null);
        using Meter spacesMeter = new(SpaceMetrics.MeterName, SpaceMetrics.MeterVersion);
        Counter<long> spacesCounter = spacesMeter.CreateCounter<long>("test.spaces.operations");

        metrics.RecordNotification(error: null);
        spacesCounter.Add(1);

        Assert.True(provider.ForceFlush());
        Assert.Contains("idunno.atproto.jetstream.spaces.total.notifications", exporter.MetricNames);
        Assert.DoesNotContain("test.spaces.operations", exporter.MetricNames);
    }

    // Microsoft.Extensions.Diagnostics.Testing (MetricCollector<T>) attaches directly to System.Diagnostics.Metrics
    // listeners, bypassing the OpenTelemetry SDK's meter filtering, readers, and exporter pipeline. A custom
    // BaseExporter<Metric> is required here to verify that OpenTelemetry's MeterProviderBuilder actually subscribes
    // to and exports the expected registered meters.
    private sealed class RecordingMetricExporter : BaseExporter<Metric>
    {
        public HashSet<string> MetricNames { get; } = [];

        public override ExportResult Export(in Batch<Metric> batch)
        {
            foreach (Metric metric in batch)
            {
                MetricNames.Add(metric.Name);
            }

            return ExportResult.Success;
        }
    }
}
