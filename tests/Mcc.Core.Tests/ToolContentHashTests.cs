using System.Text;
using Mcc.Core.Tools;

namespace Mcc.Core.Tests;

public class ToolContentHashTests
{
    private static ToolFile Text(string path, string content) => new(path, Encoding.UTF8.GetBytes(content));

    private static ToolFile[] SampleTool() =>
    [
        new("tool.yaml", "id: demo\r\nversion: 1.0.0\r\n"u8.ToArray()),
        new("SKILL.md", [0xEF, 0xBB, 0xBF, .. "---\nname: demo\n---\nDo it.\n"u8]),
        new("scripts/check.sh", "echo hi\n"u8.ToArray()),
    ];

    [Fact]
    public void Matches_independently_computed_value()
    {
        // Computed with Python hashlib from the documented v1 format (see ToolContentHash remarks).
        // If this fails, the algorithm changed and its header version must change too.
        Assert.Equal("e3a80e33741d4ffc4f541e092903109c781c6a8645061e72800827bb0906b8f7", ToolContentHash.Compute(SampleTool()));
    }

    [Fact]
    public void File_order_does_not_matter()
    {
        Assert.Equal(ToolContentHash.Compute(SampleTool()), ToolContentHash.Compute(SampleTool().Reverse()));
    }

    [Fact]
    public void Line_endings_and_bom_do_not_matter()
    {
        var windows = new[] { Text("SKILL.md", "﻿---\r\nname: demo\r\n---\r\nDo it.\r\n") };
        var unix = new[] { Text("SKILL.md", "---\nname: demo\n---\nDo it.\n") };

        Assert.Equal(ToolContentHash.Compute(windows), ToolContentHash.Compute(unix));
    }

    [Fact]
    public void Path_separators_do_not_matter()
    {
        Assert.Equal(
            ToolContentHash.Compute([Text(@"scripts\check.sh", "x")]),
            ToolContentHash.Compute([Text("scripts/check.sh", "x")]));
    }

    [Fact]
    public void Any_content_change_changes_it()
    {
        var edited = SampleTool();
        edited[2] = Text("scripts/check.sh", "echo bye\n");

        Assert.NotEqual(ToolContentHash.Compute(SampleTool()), ToolContentHash.Compute(edited));
    }

    [Fact]
    public void Renaming_adding_or_removing_a_file_changes_it()
    {
        var original = ToolContentHash.Compute(SampleTool());

        Assert.NotEqual(original, ToolContentHash.Compute([.. SampleTool()[..2], Text("scripts/other.sh", "echo hi\n")]));
        Assert.NotEqual(original, ToolContentHash.Compute([.. SampleTool(), Text("notes.md", "")]));
        Assert.NotEqual(original, ToolContentHash.Compute(SampleTool()[..2]));
    }

    [Fact]
    public void Files_cannot_run_into_each_other()
    {
        Assert.NotEqual(
            ToolContentHash.Compute([Text("a", "xy"), Text("b", "")]),
            ToolContentHash.Compute([Text("a", "x"), Text("b", "y")]));
    }

    [Fact]
    public void Binary_files_are_not_normalized()
    {
        byte[] crlf = [0x00, 0x0D, 0x0A];
        byte[] lf = [0x00, 0x0A];

        Assert.Equal(crlf, ToolContentHash.NormalizeContent(crlf));
        Assert.NotEqual(ToolContentHash.Compute([new("x.bin", crlf)]), ToolContentHash.Compute([new("x.bin", lf)]));
    }

    [Theory]
    [InlineData("tool.yaml", true)]
    [InlineData("scripts/check.sh", true)]
    [InlineData(@"scripts\check.sh", true)]
    [InlineData(".DS_Store", false)]
    [InlineData(".git/config", false)]
    [InlineData("scripts/.cache/x", false)]
    [InlineData("Thumbs.db", false)]
    [InlineData("docs/desktop.ini", false)]
    public void Hidden_and_os_files_are_excluded(string path, bool included) =>
        Assert.Equal(included, ToolContentHash.IsIncluded(path));
}
