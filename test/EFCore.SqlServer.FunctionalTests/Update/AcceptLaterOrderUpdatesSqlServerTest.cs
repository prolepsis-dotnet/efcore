// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.Update;

public class AcceptLaterOrderUpdatesSqlServerTest(NonSharedFixture fixture) : AcceptLaterOrderUpdatesTestBase(fixture)
{
    protected override ITestStoreFactory NonSharedTestStoreFactory
        => SqlServerTestStoreFactory.Instance;

    // The batch fails as a whole: the message names its entries, their foreign keys and the constraint.
    protected override string? ChangeAfterSaveFailure(string change, bool existing)
        => change switch
        {
            "move a comment" or "add a comment" => CommentFailure(existing),
            "link a label" => (existing
                    ? "Saving failed for Label, LabelPost(LabelsId=0, PostsId=0), Post(BlogId=1), Post(BlogId=1)"
                    : "Saving failed for Blog, Label, LabelPost(LabelsId=0, PostsId=0)")
                + ": foreign key FK_LabelPost_Post_PostsId",
            "new post" when !existing => "Saving failed for Blog, Label, Post(BlogId=0): foreign key FK_Post_ZBlog_BlogId",
            _ => null
        };

    private static string CommentFailure(bool existing)
        => (existing
                ? "Saving failed for Comment(PostId=0), Label, Post(BlogId=1), Post(BlogId=1)"
                : "Saving failed for Blog, Comment(PostId=0), Label")
            + ": foreign key FK_Comment_Post_PostId";
}
