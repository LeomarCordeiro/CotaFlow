using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using CotaFlow.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CotaFlow.Api;

// Local laboratory identity adapter. No default accounts/passwords are embedded.
// Subject and role are fixed by configuration, not accepted from the request.
public sealed class LabCredentialVerifier(IOptions<AuthSettings> settings) : ICredentialVerifier
{
    private readonly PasswordHasher<string> _hasher = AuthSettings.CreatePasswordHasher();

    public OperationActor? Verify(string? username, string? password)
    {
        if (username is null || password is null || username.Length > 64 ||
            password.Length is < 1 or > 256)
            return null;

        var config = settings.Value;
        var actor = username switch
        {
            "operator" => new OperationActor("operator", ActorRole.Operator),
            "reviewer" => new OperationActor("reviewer", ActorRole.Reviewer),
            "auditor" => new OperationActor("auditor", ActorRole.Auditor),
            _ => null
        };
        // Perform password verification even for an unknown well-formed username.
        var hash = actor?.Role switch
        {
            ActorRole.Operator => config.OperatorPasswordHash,
            ActorRole.Reviewer => config.ReviewerPasswordHash,
            ActorRole.Auditor => config.AuditorPasswordHash,
            _ => config.OperatorPasswordHash
        };
        var verified = _hasher.VerifyHashedPassword(username, hash, password);
        return actor is not null && verified != PasswordVerificationResult.Failed ? actor : null;
    }
}

public sealed class JwtAccessTokenIssuer(IOptions<AuthSettings> settings, TimeProvider clock)
    : IAccessTokenIssuer
{
    public AccessToken Issue(OperationActor actor)
    {
        var config = settings.Value;
        var now = clock.GetUtcNow();
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, actor.Subject),
            new Claim("role", actor.Role.ToString()),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new Claim(JwtRegisteredClaimNames.Iat, now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64)
        };
        var token = new JwtSecurityToken(
            config.Issuer, config.Audience, claims,
            now.UtcDateTime, now.AddMinutes(config.TokenMinutes).UtcDateTime,
            new SigningCredentials(new SymmetricSecurityKey(config.SigningKey()), SecurityAlgorithms.HmacSha256));
        return new AccessToken(new JwtSecurityTokenHandler().WriteToken(token), config.TokenMinutes * 60);
    }
}

public static class AuthenticatedActor
{
    public static OperationActor From(ClaimsPrincipal user)
    {
        var subject = user.FindFirstValue(JwtRegisteredClaimNames.Sub);
        var role = user.FindFirstValue("role");
        if (user.Identity?.IsAuthenticated != true || string.IsNullOrWhiteSpace(subject) ||
            !Enum.TryParse<ActorRole>(role, ignoreCase: false, out var parsed) ||
            !Enum.IsDefined(parsed) || parsed.ToString() != role)
            throw new ApplicationForbiddenException();
        return new OperationActor(subject, parsed);
    }
}
