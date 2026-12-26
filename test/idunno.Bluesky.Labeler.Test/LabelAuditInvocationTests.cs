// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.Labeler.Administration;

namespace idunno.Bluesky.Labeler.Test;

public class LabelAuditInvocationTests
{
    [Fact]
    public void NestedScopesKeepTheOuterInvocationAndRestoreItWhenDisposed()
    {
        Assert.Null(LabelAuditInvocation.Current);
        using (LabelAuditInvocation.Begin())
        {
            string? outer = LabelAuditInvocation.Current;
            Assert.NotNull(outer);
            using (LabelAuditInvocation.Begin())
            {
                Assert.Equal(outer, LabelAuditInvocation.Current);
            }

            Assert.Equal(outer, LabelAuditInvocation.Current);
        }

        Assert.Null(LabelAuditInvocation.Current);
    }

    [Fact]
    public async Task ConcurrentOperationsHaveTheirOwnInvocation()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using SemaphoreSlim started = new(0);
        using SemaphoreSlim release = new(0);

        async Task<string?> RunAsync()
        {
            using LabelAuditInvocation.Scope scope = LabelAuditInvocation.Begin();
            started.Release();
            await release.WaitAsync(token);
            return LabelAuditInvocation.Current;
        }

        Task<string?> first = Task.Run(RunAsync, token);
        Task<string?> second = Task.Run(RunAsync, token);
        await started.WaitAsync(token);
        await started.WaitAsync(token);
        release.Release(2);
        string?[] invocations = await Task.WhenAll(first, second);

        Assert.All(invocations, invocation => Assert.NotNull(invocation));
        Assert.NotEqual(invocations[0], invocations[1]);
        Assert.Null(LabelAuditInvocation.Current);
    }
}
