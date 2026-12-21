// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Tools;

public class ExeTest
{
    [Fact]
    public void ToArguments_works()
    {
        var result = ToArguments(
        [
            "",
            "Good",
            "Good\\",
            "Needs quotes",
            "Needs escaping\\",
            "Needs escaping\\\\",
            "Needs \"escaping\"",
            "Needs \\\"escaping\"",
            "Needs escaping\\\\too"
        ]);

        Assert.Equal(
            "\"\" "
            + "Good "
            + "Good\\ "
            + "\"Needs quotes\" "
            + "\"Needs escaping\\\\\" "
            + "\"Needs escaping\\\\\\\\\" "
            + "\"Needs \\\"escaping\\\"\" "
            + "\"Needs \\\\\\\"escaping\\\"\" "
            + "\"Needs escaping\\\\\\\\too\"",
            result);
    }

    [Fact]
    public void ToArguments_escapes_quotes_in_arguments_without_spaces()
        => Assert.Equal(
            "\"{\\\"tenant\\\":\\\"blue\\\"}\" \"say\\\\\\\"hi\" plain",
            ToArguments(["{\"tenant\":\"blue\"}", "say\\\"hi", "plain"]));

    private static string ToArguments(IReadOnlyList<string> args)
        => (string)typeof(Exe).GetMethod("ToArguments", BindingFlags.Static | BindingFlags.Public)!
            .Invoke(null, [args])!;
}
