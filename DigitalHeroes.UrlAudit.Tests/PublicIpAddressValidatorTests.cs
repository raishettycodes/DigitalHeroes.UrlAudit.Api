using System.Net;
using DigitalHeroes.UrlAudit.Api.Security;

namespace DigitalHeroes.UrlAudit.Tests;

public class PublicIpAddressValidatorTests
{
    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("93.184.216.34")]
    [InlineData("192.31.196.1")]
    [InlineData("192.52.193.1")]
    [InlineData("192.175.48.1")]
    [InlineData("2606:4700:4700::1111")]
    public void IsPublic_PublicAddress_ReturnsTrue(string value)
    {
        var address = IPAddress.Parse(value);

        Assert.True(PublicIpAddressValidator.IsPublic(address));
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("10.0.0.1")]
    [InlineData("100.64.0.1")]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.1.1")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.1.1")]
    [InlineData("192.0.2.1")]
    [InlineData("192.88.99.1")]
    [InlineData("198.18.0.1")]
    [InlineData("198.51.100.1")]
    [InlineData("203.0.113.1")]
    [InlineData("224.0.0.1")]
    [InlineData("240.0.0.1")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    [InlineData("ff02::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2001:1::1")]
    [InlineData("2002::1")]
    [InlineData("3fff::1")]
    [InlineData("3fff:0fff:ffff::1")]
    [InlineData("5f00::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:192.168.1.1")]
    public void IsPublic_NonPublicAddress_ReturnsFalse(string value)
    {
        var address = IPAddress.Parse(value);

        Assert.False(PublicIpAddressValidator.IsPublic(address));
    }

    [Fact]
    public void IsPublic_NullAddress_Throws()
    {
        Assert.Throws<ArgumentNullException>(
            () => PublicIpAddressValidator.IsPublic(null!));
    }
}
