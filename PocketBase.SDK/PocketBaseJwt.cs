using System.Globalization;
using System.Text.Json;

namespace PocketBase.SDK;

/// <summary>JWT helpers (port of the JS SDK <c>tools/jwt.ts</c>). The token signature is NOT verified.</summary>
public static class PocketBaseJwt
{
    private static readonly IReadOnlyDictionary<string, JsonElement> Empty = new Dictionary<string, JsonElement>();

    /// <summary>Returns the JWT payload claims (empty if the token is missing or malformed).</summary>
    public static IReadOnlyDictionary<string, JsonElement> GetTokenPayload(string? token)
    {
        if (string.IsNullOrEmpty(token)) return Empty;

        var parts = token.Split('.');
        if (parts.Length < 2) return Empty;

        try
        {
            var b64 = parts[1].Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(b64));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return Empty;

            var result = new Dictionary<string, JsonElement>();
            foreach (var p in doc.RootElement.EnumerateObject()) result[p.Name] = p.Value.Clone();
            return result;
        }
        catch (Exception e) when (e is FormatException or JsonException or ArgumentException)
        {
            return Empty;
        }
    }

    /// <summary>
    /// Checks whether a JWT token is expired.
    /// Tokens without <c>exp</c> claim are considered valid; tokens with empty payload (invalid strings) are considered expired.
    /// </summary>
    /// <param name="token">The token to check.</param>
    /// <param name="expirationThreshold">Seconds subtracted from the token <c>exp</c> claim.</param>
    public static bool IsTokenExpired(string? token, double expirationThreshold = 0) =>
        IsExpired(GetExpiration(token), expirationThreshold);

    /// <summary>
    /// Returns the token <c>exp</c> claim: <c>null</c> for a missing/malformed payload (treated as expired)
    /// and <c>0</c> when the token has no expiration.
    /// </summary>
    internal static double? GetExpiration(string? token)
    {
        var payload = GetTokenPayload(token);
        if (payload.Count == 0) return null;

        if (!payload.TryGetValue("exp", out var expElement)) return 0;

        return expElement.ValueKind switch
        {
            JsonValueKind.Number => expElement.GetDouble(),
            JsonValueKind.String when double.TryParse(expElement.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) => v,
            _ => 0,
        };
    }

    internal static bool IsExpired(double? exp, double expirationThreshold)
    {
        if (exp is not { } value) return true;

        // JS: `!payload.exp` (0/null/empty) is treated as "no expiration"
        if (value == 0) return false;

        return value - expirationThreshold <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d;
    }
}
