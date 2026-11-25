using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.UnitTests;

public class EnvironmentNameTests
{
    [Theory]
    [InlineData("dev")]
    [InlineData("qa")]
    [InlineData("staging")]
    [InlineData("prod")]
    public void Parse_ValidName_ReturnsInstance(string name)
    {
        var env = EnvironmentName.Parse(name);
        Assert.Equal(name, env.Value);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("")]
    [InlineData("PROD")]
    public void Parse_InvalidName_Throws(string name)
    {
        Assert.ThrowsAny<Exception>(() => EnvironmentName.Parse(name));
    }

    [Fact]
    public void TryParse_Valid_ReturnsTrue()
    {
        Assert.True(EnvironmentName.TryParse("dev", out var result));
        Assert.Equal("dev", result!.Value);
    }

    [Fact]
    public void TryParse_Invalid_ReturnsFalse()
    {
        Assert.False(EnvironmentName.TryParse("bogus", out _));
    }
}

public class SlugValidatorTests
{
    [Theory]
    [InlineData("my-org", true)]
    [InlineData("abc", true)]
    [InlineData("a1b2c3", true)]
    [InlineData("ab", false)]          // too short
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("My-Org", false)]      // uppercase
    [InlineData("-start", false)]      // starts with dash
    [InlineData("end-", false)]        // ends with dash
    public void IsValid_ReturnsExpected(string? slug, bool expected)
    {
        Assert.Equal(expected, SlugValidator.IsValid(slug));
    }
}

public class PasswordValidatorTests
{
    [Theory]
    [InlineData("Abcdefg1", true)]
    [InlineData("StrongP4ss", true)]
    [InlineData("short1A", false)]     // too short
    [InlineData("alllowercase1", false)] // no uppercase
    [InlineData("ALLUPPERCASE1", false)] // no lowercase
    [InlineData("NoDigitsHere", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValid_ReturnsExpected(string? password, bool expected)
    {
        Assert.Equal(expected, PasswordValidator.IsValid(password));
    }
}
