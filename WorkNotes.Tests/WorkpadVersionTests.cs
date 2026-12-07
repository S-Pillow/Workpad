using WorkNotes.Services;

namespace WorkNotes.Tests;

public class WorkpadVersionTests
{
    [Theory]
    [InlineData("2.0.1-dev+abc123", "2.0.1-dev")]
    [InlineData("2.1.0+5fe80ed", "2.1.0")]
    [InlineData("2.0.1", "2.0.1")]
    public void InformationalVersionUsesProductVersionWithoutCommitSuffix(string input, string expected)
    {
        Assert.Equal(expected, WorkpadVersion.Normalize(input, "fallback"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void MissingInformationalVersionFallsBack(string? input)
    {
        Assert.Equal("2.x", WorkpadVersion.Normalize(input, "2.x"));
    }

    [Fact]
    public void ExecutableDevelopmentBuildHasVersionMetadata()
    {
        Assert.False(string.IsNullOrWhiteSpace(WorkpadVersion.DisplayVersion()));
    }

    [Fact]
    public void TaggedReleaseBuildMatchesExpectedVersionWhenProvided()
    {
        // Release CI passes the tag-derived version; ordinary branch CI leaves
        // it unset and checks only that the metadata is present.
        var expected = Environment.GetEnvironmentVariable("WORKPAD_EXPECTED_VERSION");
        if (!string.IsNullOrWhiteSpace(expected))
            Assert.Equal(expected, WorkpadVersion.DisplayVersion());
    }
}
