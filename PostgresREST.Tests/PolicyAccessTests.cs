using PostgresREST.Helpers;

namespace PostgresREST.Tests;

public sealed class PolicyAccessTests
{
    [Theory]
    [InlineData("*", "GET", true)]
    [InlineData("*", "DELETE", true)]
    [InlineData("delete", "DELETE", true)]
    [InlineData("GET", "DELETE", false)]
    public void DeniedVerbsHonorWildcardAndCase(string denied, string requested, bool expected)
    {
        Assert.Equal(expected, PolicyAccess.IsDenied([denied], requested));
    }

    [Fact]
    public void MissingDeniedVerbsDoNotDenyAnOperation()
    {
        Assert.False(PolicyAccess.IsDenied(null, "GET"));
        Assert.False(PolicyAccess.IsDenied([], "GET"));
    }
}
