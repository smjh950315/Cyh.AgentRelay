using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;

namespace Cyh.AgentRelay.Api.Relay;

internal sealed class RelayIdentity
{
    private readonly (string Id, byte[] Hash)[] devices;

    public RelayIdentity(IConfiguration configuration)
    {
        devices = configuration.GetSection("Relay:DeviceTokens").GetChildren().Select(device =>
        {
            if (device.Key.Length is < 1 or > 64 ||
                !device.Key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
                !TryHash(device.Value, out var hash))
            {
                throw new InvalidOperationException("Relay device IDs must be alphanumeric (including - and _) and tokens must encode 32 bytes.");
            }
            return (device.Key, hash);
        }).ToArray();

        if (devices.Select(device => Convert.ToHexString(device.Hash)).Distinct().Count() != devices.Length)
        {
            throw new InvalidOperationException("Relay device tokens must be distinct.");
        }
    }

    public string? Authenticate(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (context.Request.Headers.Authorization.Count != 1 ||
            !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
            !TryHash(header[7..], out var hash))
        {
            return null;
        }

        foreach (var device in devices)
        {
            if (CryptographicOperations.FixedTimeEquals(device.Hash, hash))
            {
                return device.Id;
            }
        }
        return null;
    }

    public static bool TryHash(string? token, out byte[] hash)
    {
        hash = [];
        if (token is not { Length: 43 } ||
            !token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return false;
        }
        var bytes = WebEncoders.Base64UrlDecode(token);
        if (bytes.Length != 32 || WebEncoders.Base64UrlEncode(bytes) != token)
        {
            return false;
        }

        hash = SHA256.HashData(bytes);
        return true;
    }
}
