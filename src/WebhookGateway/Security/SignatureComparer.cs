using System.Security.Cryptography;

namespace WebhookGateway.Security;

public static class SignatureComparer
{
    public static bool EqualsHex(ReadOnlySpan<byte> expectedHash, string candidateHex)
    {
        if (!TryDecodeHex(candidateHex, out var actual) || actual.Length != expectedHash.Length)
        {
            CryptographicOperations.FixedTimeEquals(expectedHash, expectedHash);
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(expectedHash, actual);
    }

    public static bool TryDecodeHex(string hex, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrEmpty(hex) || (hex.Length % 2) != 0)
        {
            return false;
        }

        var decoded = new byte[hex.Length / 2];
        for (var i = 0; i < decoded.Length; i++)
        {
            var high = FromHex(hex[i * 2]);
            var low = FromHex(hex[(i * 2) + 1]);
            if (high < 0 || low < 0)
            {
                return false;
            }

            decoded[i] = (byte)((high << 4) | low);
        }

        bytes = decoded;
        return true;
    }

    private static int FromHex(char value)
    {
        if (value is >= '0' and <= '9')
        {
            return value - '0';
        }

        if (value is >= 'a' and <= 'f')
        {
            return value - 'a' + 10;
        }

        if (value is >= 'A' and <= 'F')
        {
            return value - 'A' + 10;
        }

        return -1;
    }
}
