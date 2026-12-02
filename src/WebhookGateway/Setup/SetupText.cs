using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace WebhookGateway.Setup;

public static class SetupKeyComparer
{
    public static bool EqualsSecret(string? expected, string? provided)
    {
        var left = SHA256.HashData(Encoding.UTF8.GetBytes(expected ?? ""));
        var right = SHA256.HashData(Encoding.UTF8.GetBytes(provided ?? ""));
        return CryptographicOperations.FixedTimeEquals(left, right) && !string.IsNullOrEmpty(expected);
    }
}

public static class SetupKeyGenerator
{
    public static string Create()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    }
}

public static class SecretText
{
    public static string Redact(string? text, params string?[] secrets)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var result = text;
        foreach (var secret in secrets)
        {
            if (!string.IsNullOrEmpty(secret) && secret.Length >= 4)
            {
                result = result.Replace(secret, "[redacted]", StringComparison.Ordinal);
            }
        }

        result = result.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
        return result.Length <= 400 ? result : result[..400];
    }
}

public static class PublicUrlRules
{
    public static bool TryNormalizeHttpsUrl(string? input, out string url, out string error)
    {
        url = "";
        if (string.IsNullOrWhiteSpace(input) || input.Any(char.IsWhiteSpace))
        {
            error = "Paste the full https trigger URL from the flow.";
            return false;
        }

        var trimmed = input.Trim();
        if (trimmed.Length > 2000 || !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            error = "That trigger URL is not a valid absolute URL.";
            return false;
        }

        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "The trigger URL must use https and must not include a username or password.";
            return false;
        }

        if (IsBlockedHost(uri.IdnHost))
        {
            error = "That host cannot be used as the flow trigger URL.";
            return false;
        }

        url = uri.AbsoluteUri;
        error = "";
        return true;
    }

    public static bool TryNormalizeSalesforceInstance(string? input, out string instanceUrl, out string error)
    {
        instanceUrl = "";
        if (string.IsNullOrWhiteSpace(input) || !Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri))
        {
            error = "Enter the Salesforce instance URL, such as https://yourdomain.my.salesforce.com.";
            return false;
        }

        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "The Salesforce instance URL must start with https and must not include a username or password.";
            return false;
        }

        if (uri.AbsolutePath is not "/" and not "")
        {
            error = "Use only the site root, for example https://yourdomain.my.salesforce.com.";
            return false;
        }

        if (!IsSalesforceHost(uri.IdnHost))
        {
            error = "That host is not a Salesforce instance. Use the My Domain URL from Salesforce Setup.";
            return false;
        }

        instanceUrl = $"https://{uri.IdnHost}";
        error = "";
        return true;
    }

    public static string WebhookUrl(string? scheme, string? host, string? forwardedProto)
    {
        var name = (host ?? "").Trim();
        var proto = string.IsNullOrWhiteSpace(forwardedProto)
            ? scheme
            : forwardedProto.Split(',')[0].Trim();
        if (!name.Contains("localhost", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("127.0.0.1", StringComparison.Ordinal))
        {
            proto = "https";
        }

        if (string.IsNullOrWhiteSpace(proto))
        {
            proto = "https";
        }

        return $"{proto}://{name}/api/webhooks/calendly";
    }

    private static bool IsSalesforceHost(string host)
    {
        if (IsBlockedHost(host))
        {
            return false;
        }

        return host.EndsWith(".salesforce.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".force.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".salesforce.mil", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".cloudforce.com", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBlockedHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return true;
        }

        if (IPAddress.TryParse(host, out _))
        {
            return true;
        }

        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase);
    }
}

public static class AzureSiteIdentity
{
    public static bool TryResolve(
        string? subscriptionId,
        string? resourceGroup,
        string? siteName,
        string? ownerName,
        string? websiteResourceGroup,
        out string resolvedSubscription,
        out string resolvedResourceGroup,
        out string resolvedSite)
    {
        resolvedSite = (siteName ?? "").Trim();
        resolvedSubscription = (subscriptionId ?? "").Trim();
        resolvedResourceGroup = FirstNonEmpty(resourceGroup, websiteResourceGroup);
        if (string.IsNullOrEmpty(resolvedSubscription) || string.IsNullOrEmpty(resolvedResourceGroup))
        {
            TryParseOwner(ownerName, ref resolvedSubscription, ref resolvedResourceGroup);
        }

        return Guid.TryParse(resolvedSubscription, out _)
            && resolvedResourceGroup.Length > 0
            && resolvedSite.Length > 0
            && !resolvedSite.Contains('/', StringComparison.Ordinal);
    }

    private static void TryParseOwner(string? ownerName, ref string subscriptionId, ref string resourceGroup)
    {
        if (string.IsNullOrWhiteSpace(ownerName))
        {
            return;
        }

        var plus = ownerName.IndexOf('+', StringComparison.Ordinal);
        if (plus <= 0 || plus >= ownerName.Length - 1)
        {
            return;
        }

        if (string.IsNullOrEmpty(subscriptionId))
        {
            subscriptionId = ownerName[..plus].Trim();
        }

        if (!string.IsNullOrEmpty(resourceGroup))
        {
            return;
        }

        var rest = ownerName[(plus + 1)..].Trim();
        const string suffix = "webspace";
        var marker = rest.LastIndexOf('-');
        if (marker > 0 && rest.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            rest = rest[..marker];
        }

        resourceGroup = rest;
    }

    private static string FirstNonEmpty(string? first, string? second)
    {
        if (!string.IsNullOrWhiteSpace(first))
        {
            return first.Trim();
        }

        return string.IsNullOrWhiteSpace(second) ? "" : second.Trim();
    }
}
