// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.RegularExpressions;

namespace Microsoft.EntityFrameworkCore.TestUtilities;

/// <summary>
///     Marks a test that fails because of a known product bug. The test still runs, and the run fails if the test starts to pass
///     or fails for another reason.
/// </summary>
/// <remarks>
///     Set the environment variable <c>EF_KNOWN_FAILURES</c> to <c>fail</c> to run marked tests as if they had no mark: a
///     failing test fails with its own exception, and a passing test passes.
/// </remarks>
public static class KnownFailure
{
    // An exception whose message starts with this skips the test at run time; the xUnit constant is internal
    private const string DynamicSkipToken = "$XunitDynamicSkip$";

    /// <summary>
    ///     Runs a test that is expected to fail because of a known bug.
    /// </summary>
    /// <param name="issue">
    ///     The issue for the bug, <c>prolepsis-dotnet/efcore#123</c> or <c>dotnet/efcore#12345</c>. A test that fails because of several
    ///     bugs has all of them, separated by a comma and a space.
    /// </param>
    /// <param name="expectedError">
    ///     Text that must occur in the type name or message of the exception, or of one of its inner exceptions.
    /// </param>
    /// <param name="test">The test.</param>
    public static async Task Run(string issue, string expectedError, Func<Task> test)
    {
        CheckArguments(issue, expectedError);

        if (IgnoreMarks())
        {
            await test();
            return;
        }

        try
        {
            await test();
        }
        catch (Exception e) when (IsKnownFailure(e, expectedError))
        {
            return;
        }

        FailBecauseTestPassed(issue);
    }

    /// <summary>
    ///     Runs a test that is expected to fail because of a known bug.
    /// </summary>
    /// <param name="issue">
    ///     The issue for the bug, <c>prolepsis-dotnet/efcore#123</c> or <c>dotnet/efcore#12345</c>. A test that fails because of several
    ///     bugs has all of them, separated by a comma and a space.
    /// </param>
    /// <param name="expectedError">
    ///     Text that must occur in the type name or message of the exception, or of one of its inner exceptions.
    /// </param>
    /// <param name="test">The test.</param>
    public static void Run(string issue, string expectedError, Action test)
    {
        CheckArguments(issue, expectedError);

        if (IgnoreMarks())
        {
            test();
            return;
        }

        try
        {
            test();
        }
        catch (Exception e) when (IsKnownFailure(e, expectedError))
        {
            return;
        }

        FailBecauseTestPassed(issue);
    }

    private static void CheckArguments(string issue, string expectedError)
    {
        ArgumentException.ThrowIfNullOrEmpty(issue);
        ArgumentException.ThrowIfNullOrEmpty(expectedError);

        if (!Regex.IsMatch(issue, @"^(prolepsis-)?dotnet/efcore#[1-9][0-9]*(, (prolepsis-)?dotnet/efcore#[1-9][0-9]*)*\z"))
        {
            throw new ArgumentException($"'{issue}' isn't an issue such as 'dotnet/efcore#12345'.", nameof(issue));
        }
    }

    // Read on every call, so that the real results can be seen without a new build
    private static bool IgnoreMarks()
        => Environment.GetEnvironmentVariable("EF_KNOWN_FAILURES") == "fail";

    // Used as an exception filter, so that any other exception leaves the test without being caught
    private static bool IsKnownFailure(Exception exception, string expectedError)
        => !exception.Message.StartsWith(DynamicSkipToken, StringComparison.Ordinal)
            && Contains(exception, expectedError);

    private static bool Contains(Exception exception, string expectedError)
        => exception.GetType().FullName!.Contains(expectedError, StringComparison.Ordinal)
            || exception.Message.Contains(expectedError, StringComparison.Ordinal)
            || (exception is AggregateException aggregate
                ? aggregate.InnerExceptions.Any(e => Contains(e, expectedError))
                : exception.InnerException != null && Contains(exception.InnerException, expectedError));

    private static void FailBecauseTestPassed(string issue)
        => Assert.Fail($"The test now passes. Remove the known failure mark for issue '{issue}'.");
}
