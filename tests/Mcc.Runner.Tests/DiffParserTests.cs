using Mcc.Runner.Git;

namespace Mcc.Runner.Tests;

public class DiffParserTests
{
    [Fact]
    public void Reads_new_side_hunk_ranges_per_file()
    {
        const string diff = """
            diff --git a/src/a.cs b/src/a.cs
            index 1111111..2222222 100644
            --- a/src/a.cs
            +++ b/src/a.cs
            @@ -10,7 +10,8 @@ class A
             context
            -old
            +new
            +added
            @@ -40 +41,2 @@
            -x
            +y
            +z
            diff --git a/README.md b/README.md
            --- a/README.md
            +++ b/README.md
            @@ -1,3 +1,3 @@
             a
            -b
            +c
            """;

        var files = DiffParser.Parse(diff);

        Assert.Equal(["src/a.cs", "README.md"], files.Select(f => f.Path));
        Assert.Equal([new LineRange(10, 17), new LineRange(41, 42)], files[0].Hunks);
        Assert.Equal([new LineRange(1, 3)], files[1].Hunks);
    }

    [Fact]
    public void New_files_are_included_and_deleted_files_are_not()
    {
        const string diff = """
            diff --git a/new.txt b/new.txt
            new file mode 100644
            --- /dev/null
            +++ b/new.txt
            @@ -0,0 +1,2 @@
            +one
            +two
            diff --git a/gone.txt b/gone.txt
            deleted file mode 100644
            --- a/gone.txt
            +++ /dev/null
            @@ -1,2 +0,0 @@
            -one
            -two
            """;

        var files = DiffParser.Parse(diff);

        Assert.Single(files);
        Assert.Equal("new.txt", files[0].Path);
        Assert.Equal([new LineRange(1, 2)], files[0].Hunks);
    }

    [Fact]
    public void Single_line_hunk_without_count_is_one_line()
    {
        var files = DiffParser.Parse("--- a/x\n+++ b/x\n@@ -5 +5 @@\n-a\n+b\n");

        Assert.Equal([new LineRange(5, 5)], files[0].Hunks);
    }

    [Fact]
    public void Pure_deletion_is_anchored_to_where_the_lines_were()
    {
        var files = DiffParser.Parse("--- a/x\n+++ b/x\n@@ -5,2 +4,0 @@\n-a\n-b\n");

        Assert.Equal([new LineRange(4, 4)], files[0].Hunks);
    }

    [Fact]
    public void Handles_crlf_and_paths_with_spaces()
    {
        // Git ends paths containing spaces with a tab on the ---/+++ lines.
        var files = DiffParser.Parse("--- a/my file.txt\t\r\n+++ b/my file.txt\t\r\n@@ -1 +1 @@\r\n-a\r\n+b\r\n");

        Assert.Equal("my file.txt", files[0].Path);
    }

    [Fact]
    public void Unquotes_git_quoted_paths()
    {
        Assert.Equal("tab\there.txt", DiffParser.Unquote("\"tab\\there.txt\""));
        Assert.Equal("café.txt", DiffParser.Unquote("\"caf\\303\\251.txt\""));
        Assert.Equal("plain.txt", DiffParser.Unquote("plain.txt"));
    }

    [Fact]
    public void Binary_file_changes_have_no_hunks()
    {
        const string diff = """
            diff --git a/img.png b/img.png
            index 1..2 100644
            Binary files a/img.png and b/img.png differ
            """;

        Assert.Empty(DiffParser.Parse(diff));
    }

    [Theory]
    [InlineData(10, 17, 17, 20, true)]
    [InlineData(10, 17, 1, 10, true)]
    [InlineData(10, 17, 12, 13, true)]
    [InlineData(10, 17, 18, 20, false)]
    [InlineData(10, 17, 1, 9, false)]
    public void Ranges_overlap_inclusively(int start, int end, int otherStart, int otherEnd, bool expected) =>
        Assert.Equal(expected, new LineRange(start, end).Overlaps(otherStart, otherEnd));
}
