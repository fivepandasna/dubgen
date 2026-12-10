using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Dubgen.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Dubgen;

/// <summary>Sends a Wake-on-LAN magic packet to wake a remote Subgen machine.</summary>
internal static class WakeOnLanClient
{
    /// <summary>How many times the packet is sent. UDP is fire-and-forget, so a few repeats guard against a dropped packet.</summary>
    private const int Repeats = 3;

    /// <summary>
    /// Sends the magic packet. Returns true if it was sent (WoL gives no confirmation that the machine woke).
    /// Never throws for bad settings or socket errors (they are logged); only rethrows cancellation of <paramref name="ct"/>.
    /// </summary>
    public static async Task<bool> SendAsync(WakeOnLanSettings settings, ILogger logger, CancellationToken ct)
    {
        if (!settings.Enabled)
        {
            return false;
        }

        if (!TryParseMac(settings.MacAddress, out var mac))
        {
            logger.LogWarning("Dubgen: Wake-on-LAN is enabled but the MAC address is missing or invalid");
            return false;
        }

        var addressText = string.IsNullOrWhiteSpace(settings.BroadcastAddress) ? "255.255.255.255" : settings.BroadcastAddress.Trim();
        if (!IPAddress.TryParse(addressText, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
        {
            logger.LogWarning("Dubgen: Wake-on-LAN broadcast address {Address} is not a valid IPv4 address", addressText);
            return false;
        }

        var port = settings.Port is > 0 and <= 65535 ? settings.Port : 9;

        // Magic packet: 6 x 0xFF followed by the MAC address repeated 16 times (102 bytes).
        var packet = new byte[6 + (16 * 6)];
        for (var i = 0; i < 6; i++)
        {
            packet[i] = 0xFF;
        }

        for (var i = 0; i < 16; i++)
        {
            Buffer.BlockCopy(mac, 0, packet, 6 + (i * 6), 6);
        }

        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
            var endpoint = new IPEndPoint(address, port);
            for (var i = 0; i < Repeats; i++)
            {
                await udp.SendAsync(packet, endpoint, ct).ConfigureAwait(false);
                if (i < Repeats - 1)
                {
                    await Task.Delay(100, ct).ConfigureAwait(false);
                }
            }

            logger.LogInformation("Dubgen: Wake-on-LAN packet sent to {Mac} via {Address}:{Port}", FormatMac(mac), address, port);
            return true;
        }
        catch (SocketException ex)
        {
            logger.LogWarning("Dubgen: Wake-on-LAN send to {Address}:{Port} failed: {Message}", address, port, ex.Message);
            return false;
        }
    }

    /// <summary>Accepts AA:BB:CC:DD:EE:FF, AA-BB-CC-DD-EE-FF, AABB.CCDD.EEFF or AABBCCDDEEFF.</summary>
    internal static bool TryParseMac(string? text, out byte[] mac)
    {
        mac = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var hex = text.Trim().Replace(":", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(".", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);
        if (hex.Length != 12)
        {
            return false;
        }

        var bytes = new byte[6];
        for (var i = 0; i < 6; i++)
        {
            if (!byte.TryParse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
            {
                return false;
            }
        }

        mac = bytes;
        return true;
    }

    private static string FormatMac(byte[] mac) => BitConverter.ToString(mac).Replace('-', ':');
}
