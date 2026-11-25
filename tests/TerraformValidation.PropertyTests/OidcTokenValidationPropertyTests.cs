using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 10: OIDC Token Validation
///
/// For any OIDC token, the SSO_Service SHALL accept it if and only if:
///   (a) the JWT signature is valid against the provider's JWKS keys,
///   (b) the issuer matches the configured issuer URL,
///   (c) the audience contains the configured client ID, and
///   (d) the token has not expired.
///
/// Component under test: OidcHandler (Infrastructure.Services.SsoService.cs).
///
/// Validates: Requirements 19.4, 19.5
/// </summary>
public class OidcTokenValidationPropertyTests
{
    private const string Issuer = "https://idp.example.com";
    private const string ClientId = "platform-client-id";
    private const string Kid = "test-signing-key";

    // Precomputed RSA keys so we do not pay the keygen cost on every iteration.
    // The "server" key is published via JWKS; a token signed with it has a valid signature.
    // The "rogue" key shares the same kid but is NOT published, so a token signed with it
    // is validated against the published server key and fails signature verification.
    private static readonly RSA ServerRsa = RSA.Create(2048);
    private static readonly RSA RogueRsa = RSA.Create(2048);

    private static readonly RsaSecurityKey ServerKey = new(ServerRsa) { KeyId = Kid };
    private static readonly RsaSecurityKey RogueKey = new(RogueRsa) { KeyId = Kid };

    private static readonly string JwksJson = BuildJwksJson(ServerKey);

    /// <summary>
    /// 19.4 + 19.5: The OIDC id_token is accepted if and only if all four conditions hold —
    /// valid JWKS signature, matching issuer, matching audience (client id), and not expired.
    /// Any single violated condition must cause rejection.
    /// </summary>
    [Property(MaxTest = 100)]
    public Property Token_Accepted_IffSignatureAndIssuerAndAudienceAndNotExpired()
    {
        var boolGen = Gen.Elements(false, true);
        var gen =
            from signatureValid in boolGen
            from issuerMatches in boolGen
            from audienceMatches in boolGen
            from notExpired in boolGen
            select (signatureValid, issuerMatches, audienceMatches, notExpired);

        return Prop.ForAll(Arb.From(gen), input =>
        {
            var (signatureValid, issuerMatches, audienceMatches, notExpired) = input;

            var now = DateTime.UtcNow;
            var tokenIssuer = issuerMatches ? Issuer : "https://rogue-issuer.example.com";
            var tokenAudience = audienceMatches ? ClientId : "some-other-audience";

            // Expiry must clear the 5-minute clock-skew tolerance either way.
            var (notBefore, expires) = notExpired
                ? (now.AddMinutes(-10), now.AddHours(1))
                : (now.AddHours(-2), now.AddHours(-1));

            var signingKey = signatureValid ? ServerKey : RogueKey;

            var idToken = CreateJwt(tokenIssuer, tokenAudience, notBefore, expires, signingKey);

            var handler = new OidcHandler(
                new FakeHttpClientFactory(new FakeIdpHandler(idToken, JwksJson)),
                NullLogger<OidcHandler>.Instance);

            var config = new SsoConfiguration
            {
                Protocol = "oidc",
                OidcIssuerUrl = Issuer,
                OidcClientId = ClientId,
                OidcClientSecret = "secret"
            };

            var result = handler.ExchangeCodeAsync("auth-code", config).GetAwaiter().GetResult();

            var expectedAccepted = signatureValid && issuerMatches && audienceMatches && notExpired;

            // iff: accepted exactly when every condition holds.
            return result.IsValid == expectedAccepted;
        });
    }

    // ---- JWT + JWKS helpers ----

    private static string CreateJwt(string issuer, string audience, DateTime notBefore, DateTime expires, RsaSecurityKey signingKey)
    {
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            NotBefore = notBefore,
            Expires = expires,
            IssuedAt = notBefore,
            Subject = new ClaimsIdentity(new[]
            {
                new Claim("email", "user@example.com"),
                new Claim("given_name", "Test"),
                new Claim("family_name", "User")
            }),
            SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256)
        };

        var tokenHandler = new JwtSecurityTokenHandler { SetDefaultTimesOnTokenCreation = false };
        var token = tokenHandler.CreateToken(descriptor);
        return tokenHandler.WriteToken(token);
    }

    private static string BuildJwksJson(RsaSecurityKey key)
    {
        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(key);
        var keyObj = new Dictionary<string, string>
        {
            ["kty"] = "RSA",
            ["use"] = "sig",
            ["alg"] = "RS256",
            ["kid"] = key.KeyId,
            ["n"] = jwk.N,
            ["e"] = jwk.E
        };
        return JsonSerializer.Serialize(new { keys = new[] { keyObj } });
    }

    // ---- Fake OIDC provider (discovery, token, JWKS endpoints) ----

    private sealed class FakeIdpHandler : HttpMessageHandler
    {
        private readonly string _idToken;
        private readonly string _jwksJson;

        public FakeIdpHandler(string idToken, string jwksJson)
        {
            _idToken = idToken;
            _jwksJson = jwksJson;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;

            HttpResponseMessage response;
            if (path.EndsWith("openid-configuration", StringComparison.Ordinal))
            {
                var discovery = JsonSerializer.Serialize(new
                {
                    issuer = Issuer,
                    token_endpoint = $"{Issuer}/token",
                    jwks_uri = $"{Issuer}/jwks"
                });
                response = Json(discovery);
            }
            else if (path.EndsWith("/token", StringComparison.Ordinal))
            {
                var tokenResponse = JsonSerializer.Serialize(new
                {
                    id_token = _idToken,
                    access_token = "access",
                    token_type = "Bearer"
                });
                response = Json(tokenResponse);
            }
            else if (path.EndsWith("/jwks", StringComparison.Ordinal))
            {
                response = Json(_jwksJson);
            }
            else
            {
                response = new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return Task.FromResult(response);
        }

        private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json")
        };
    }

    private sealed class FakeHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public FakeHttpClientFactory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }
}
