using System.Net;

namespace DigitalHeroes.UrlAudit.Api.Security;

public static class PublicIpAddressValidator
{
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();

        if (address.AddressFamily ==
            System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return IsPublicIPv4(bytes);
        }

        if (address.AddressFamily ==
            System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            return IsPublicIPv6(bytes);
        }

        return false;
    }

    private static bool IsPublicIPv4(byte[] b)
    {
        if (b.Length != 4)
            return false;

        // Reject unspecified, private, loopback, and link-local.
        if (b[0] == 0 ||
            b[0] == 10 ||
            b[0] == 127 ||
            (b[0] == 169 && b[1] == 254) ||
            (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
            (b[0] == 192 && b[1] == 168))
            return false;

        // Reject carrier-grade NAT.
        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
            return false;

        // Reject protocol assignments and documentation ranges.
        if (b[0] == 192 && b[1] == 0 && b[2] == 0)
            return false;

        if (b[0] == 192 && b[1] == 0 && b[2] == 2)
            return false;

        if (b[0] == 192 && b[1] == 88 && b[2] == 99)
            return false;

        if (b[0] == 198 && (b[1] == 18 || b[1] == 19))
            return false;

        if (b[0] == 198 && b[1] == 51 && b[2] == 100)
            return false;

        if (b[0] == 203 && b[1] == 0 && b[2] == 113)
            return false;

        // Reject multicast and reserved address space.
        if (b[0] >= 224)
            return false;

        return true;
    }

    private static bool IsPublicIPv6(byte[] b)
    {
        if (b.Length != 16)
            return false;

        // Only global unicast space (2000::/3) is permitted.
        if ((b[0] & 0xE0) != 0x20)
            return false;

        // Conservatively reject IPv6 special-purpose 2001::/23.
        if (b[0] == 0x20 && b[1] == 0x01 &&
            (b[2] & 0xFE) == 0x00)
            return false;

        // Reject documentation range 2001:db8::/32.
        if (b[0] == 0x20 &&
            b[1] == 0x01 &&
            b[2] == 0x0D &&
            b[3] == 0xB8)
            return false;

        // Reject documentation range 3fff::/20.
        if (b[0] == 0x3F &&
            b[1] == 0xFF &&
            (b[2] & 0xF0) == 0x00)
            return false;

        // Reject 6to4 transition addresses.
        if (b[0] == 0x20 && b[1] == 0x02)
            return false;

        return true;
    }
}
