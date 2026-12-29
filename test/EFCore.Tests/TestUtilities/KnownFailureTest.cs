// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.TestUtilities;

// The tests set an environment variable that every KnownFailure call reads, so they must not run in parallel with other tests
[Collection(nameof(KnownFailureCollection))]
public class KnownFailureTest : IDisposable
{
    private const string Variable = "EF_KNOWN_FAILURES";
    private const string Issue = "prolepsis-dotnet/efcore#123";

    private readonly string? _originalValue = Environment.GetEnvironmentVariable(Variable);

    public KnownFailureTest()
        => Environment.SetEnvironmentVariable(Variable, null);

    public void Dispose()
        => Environment.SetEnvironmentVariable(Variable, _originalValue);

    [Theory, InlineData(false), InlineData(true)]
    public async Task Passes_when_the_test_fails_with_the_expected_error(bool async)
    {
        await Run(async, "Expected message", () => throw new InvalidOperationException("The Expected message."));

        await Run(async, "System.InvalidOperationException", () => throw new InvalidOperationException("abc"));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Fails_when_the_test_passes(bool async)
    {
        var exception = await Record.ExceptionAsync(() => Run(async, "abc", () => { }));

        Assert.NotNull(exception);
        Assert.Contains(Issue, exception.Message);
        Assert.Contains("now passes", exception.Message);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Fails_when_the_test_passes_and_the_expected_error_matches_the_report(bool async)
    {
        var exception = await Record.ExceptionAsync(() => Run(async, "now passes", () => { }));

        Assert.NotNull(exception);
        Assert.Contains(Issue, exception.Message);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Fails_with_the_original_exception_when_the_error_is_different(bool async)
    {
        var original = new InvalidOperationException("abc");

        var thrown = await Record.ExceptionAsync(() => Run(async, "ABC", () => throw original));

        Assert.Same(original, thrown);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Finds_the_expected_error_in_an_inner_exception(bool async)
        => await Run(async, "abc", () => throw new DbUpdateException("Outer", new InvalidOperationException("abc")));

    [Theory, InlineData(false), InlineData(true)]
    public async Task Finds_the_expected_error_in_any_exception_of_an_AggregateException(bool async)
        => await Run(
            async,
            "abc",
            () => throw new AggregateException(
                new InvalidOperationException("first"),
                new InvalidOperationException("second", new ArgumentException("abc"))));

    [Theory, InlineData(false), InlineData(true)]
    public async Task Rethrows_dynamic_skips(bool async)
    {
        // Record.ExceptionAsync doesn't record skips, so catch the exception directly
        try
        {
            await Run(async, "reason", () => Assert.Skip("reason"));
        }
        catch (Exception e)
        {
            Assert.StartsWith("$XunitDynamicSkip$", e.Message);
            return;
        }

        Assert.Fail("The skip was swallowed.");
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Rethrows_the_original_exception_when_EF_KNOWN_FAILURES_is_fail(bool async)
    {
        var original = new InvalidOperationException("abc");
        Environment.SetEnvironmentVariable(Variable, "fail");

        var thrown = await Record.ExceptionAsync(() => Run(async, "abc", () => throw original));

        Assert.Same(original, thrown);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Passes_when_the_test_passes_and_EF_KNOWN_FAILURES_is_fail(bool async)
    {
        var ran = false;
        Environment.SetEnvironmentVariable(Variable, "fail");

        await Run(async, "abc", () => ran = true);

        Assert.True(ran);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Rejects_an_empty_issue_or_expected_error(bool async)
    {
        var ran = false;

        if (async)
        {
            Func<Task> test = () =>
            {
                ran = true;
                return Task.CompletedTask;
            };

            await Assert.ThrowsAsync<ArgumentException>(() => KnownFailure.Run("", "abc", test));
            await Assert.ThrowsAsync<ArgumentException>(() => KnownFailure.Run(Issue, "", test));
        }
        else
        {
            Action test = () => ran = true;

            Assert.Throws<ArgumentException>(() => KnownFailure.Run("", "abc", test));
            Assert.Throws<ArgumentException>(() => KnownFailure.Run(Issue, "", test));
        }

        Assert.False(ran);
    }

    [Theory]
    [InlineData("dotnet/efcore#12345", true)]
    [InlineData("prolepsis-dotnet/efcore#123", true)]
    [InlineData("prolepsis-dotnet/efcore#123, dotnet/efcore#12345", true)]
    [InlineData("pending", false)]
    [InlineData("#123", false)]
    [InlineData("dotnet/efcore#", false)]
    [InlineData("dotnet/efcore#0", false)]
    [InlineData("dotnet/efcore#1,dotnet/efcore#2", false)]
    [InlineData("dotnet/efcore#1\n", false)]
    [InlineData("see dotnet/efcore#1", false)]
    public async Task Requires_issue_numbers(string issue, bool valid)
    {
        Action test = () => throw new InvalidOperationException("abc");
        Func<Task> asyncTest = () => throw new InvalidOperationException("abc");

        if (valid)
        {
            KnownFailure.Run(issue, "abc", test);
            await KnownFailure.Run(issue, "abc", asyncTest);
        }
        else
        {
            Assert.Throws<ArgumentException>(() => KnownFailure.Run(issue, "abc", test));
            await Assert.ThrowsAsync<ArgumentException>(() => KnownFailure.Run(issue, "abc", asyncTest));
        }
    }

    // Runs the body through the Task overload, after a yield, or through the Action overload
    private static async Task Run(bool async, string expectedError, Action body)
    {
        if (async)
        {
            await KnownFailure.Run(
                Issue, expectedError, async () =>
                {
                    await Task.Yield();
                    body();
                });
        }
        else
        {
            KnownFailure.Run(Issue, expectedError, body);
        }
    }
}

[CollectionDefinition(nameof(KnownFailureCollection), DisableParallelization = true)]
public class KnownFailureCollection;
