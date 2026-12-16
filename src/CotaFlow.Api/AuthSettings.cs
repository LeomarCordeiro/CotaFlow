using Microsoft.AspNetCore.Identity;

namespace CotaFlow.Api;

public sealed class AuthSettings
{
    public string Issuer { get; set; } = "CotaFlow.Lab";
    public string Audience { get; set; } = "CotaFlow.Api";
    public string SigningKeyBase64 { get; set; } = "";
    public string OperatorPasswordHash { get; set; } = "";
    public string ReviewerPasswordHash { get; set; } = "";
    public string AuditorPasswordHash { get; set; } = "";
    public int TokenMinutes { get; set; } = 15;

    public byte[] SigningKey() => Convert.FromBase64String(SigningKeyBase64);

    public bool IsValid()
    {
        if (string.IsNullOrWhiteSpace(Issuer) || string.IsNullOrWhiteSpace(Audience) ||
            TokenMinutes is < 1 or > 30) return false;
        try
        {
            var key = SigningKey();
            if (key.Length < 32) return false;
            return new[] { OperatorPasswordHash, ReviewerPasswordHash, AuditorPasswordHash }
                .All(IsIdentityV3Hash) &&
                new[] { OperatorPasswordHash, ReviewerPasswordHash, AuditorPasswordHash }.Distinct().Count() == 3;
        }
        catch (FormatException) { return false; }
    }

    private static bool IsIdentityV3Hash(string encoded)
    {
        if (string.IsNullOrWhiteSpace(encoded) || encoded.Length > 512) return false;
        var bytes = Convert.FromBase64String(encoded);
        // Identity V3 marker. Verification remains delegated to PasswordHasher.
        return bytes.Length >= 45 && bytes[0] == 1;
    }

    public static PasswordHasher<string> CreatePasswordHasher() =>
        new(Microsoft.Extensions.Options.Options.Create(
            new PasswordHasherOptions { IterationCount = 210_000 }));
}
