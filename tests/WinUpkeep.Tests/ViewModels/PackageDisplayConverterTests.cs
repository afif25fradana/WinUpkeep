namespace WinUpkeep.Tests.ViewModels;

using System.Globalization;
using WinUpkeep.Core.Models;
using WinUpkeep.Presentation.Converters;
using Xunit;

public sealed class PackageDisplayConverterTests
{
    private readonly PackageDisplayConverter _converter = new();

    [Theory]
    [InlineData(PackageStatus.UpdateAvailable, "Update Available")]
    [InlineData(PackageStatus.UpToDate, "Up to Date")]
    [InlineData(PackageStatus.Installing, "Installing...")]
    [InlineData(PackageStatus.Success, "Updated")]
    [InlineData(PackageStatus.Failed, "Failed")]
    [InlineData(PackageStatus.Skipped, "Skipped")]
    [InlineData(PackageStatus.Cancelled, "Cancelled")]
    [InlineData(PackageStatus.ManualUpgradeRequired, "Manual Required")]
    [InlineData(PackageStatus.UserScopeRequired, "User Scope")]
    public void Convert_PackageStatus_ReturnsDisplayLabel(PackageStatus status, string expected)
    {
        var result = _converter.Convert(status, typeof(string), null, CultureInfo.InvariantCulture);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(PackageSource.WinGet, "WinGet")]
    [InlineData(PackageSource.NpmGlobal, "npm")]
    public void Convert_PackageSource_ReturnsDisplayLabel(PackageSource source, string expected)
    {
        var result = _converter.Convert(source, typeof(string), null, CultureInfo.InvariantCulture);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void Convert_NullOrUnknownValue_ReturnsFallbackString()
    {
        Assert.Equal(string.Empty, _converter.Convert(null, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("custom", _converter.Convert("custom", typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ConvertBack_ThrowsNotSupportedException()
    {
        Assert.Throws<NotSupportedException>(() =>
            _converter.ConvertBack("Updated", typeof(PackageStatus), null, CultureInfo.InvariantCulture));
    }
}
