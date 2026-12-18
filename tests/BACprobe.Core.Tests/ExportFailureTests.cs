using BACprobe.Core.Export;

namespace BACprobe.Core.Tests;

public class ExportFailureTests
{
    private const string Path = @"C:\Users\tech\Documents\AHU-1-points.xlsx";

    [Theory]
    [MemberData(nameof(Failures))]
    public void Every_failure_says_what_why_and_what_next(Exception ex, string cause)
    {
        var text = ExportFailure.Explain(ex, Path);
        Assert.StartsWith("Could not save AHU-1-points.xlsx:", text);
        Assert.Contains(ex.Message.TrimEnd('.'), text);
        Assert.Contains("Likely cause: " + cause, text);
        Assert.Contains("Next step:", text);
    }

    public static TheoryData<Exception, string> Failures() => new()
    {
        { new IOException("The process cannot access the file because it is being used by another process."), "the file is open in Excel" },
        { new UnauthorizedAccessException("Access to the path is denied."), "the folder is protected" },
        { new DirectoryNotFoundException("Could not find a part of the path."), "the folder was removed" },
        { new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)), "the disk is full" },
        { new ArgumentException("Value can't be NaN or infinity. (Parameter 'number')"), "something in the data" },
        { new InvalidOperationException("boom"), "something in the data" },
    };

    [Fact]
    public void File_problems_are_told_apart_from_bugs()
    {
        Assert.True(ExportFailure.IsFileProblem(new IOException("x")));
        Assert.True(ExportFailure.IsFileProblem(new UnauthorizedAccessException("x")));
        Assert.False(ExportFailure.IsFileProblem(new ArgumentException("x")));
    }
}
