using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using ITfoxtec.Identity.Saml2;
using ITfoxtec.Identity.Saml2.Schemas;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens.Saml2;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;
using Saml2Config = ITfoxtec.Identity.Saml2.Saml2Configuration;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 9: SAML Assertion Validation
///
/// For any SAML assertion, the SSO_Service SHALL accept it if and only if:
///   (a) the XML signature is valid against the configured IDP certificate,
///   (b) the audience restriction matches the platform entity ID, and
///   (c) the current time falls within NotBefore minus 5 minutes and
///       NotOnOrAfter plus 5 minutes (clock skew tolerance).
///
/// Component under test: SamlHandler (Infrastructure.Services.SsoService.cs).
///
/// Validates: Requirements 18.4, 18.5, 18.6
/// </summary>
public class SamlAssertionValidationPropertyTests
{
    private const string PlatformEntityId = "https://platform.example.com/saml/metadata";
    private const string IdpIssuer = "https://idp.example.com";

    // Precomputed signing certificates so we do not pay the key-generation cost on every iteration.
    // The "server" certificate is the one published to the platform (config.SamlCertificate); an
    // assertion signed with it validates. The "rogue" certificate is NOT published, so an assertion
    // signed with it is validated against the server certificate and fails signature verification.
    private static readonly X509Certificate2 ServerCert = CreateSigningCertificate("CN=idp-signing");
    private static readonly X509Certificate2 RogueCert = CreateSigningCertificate("CN=rogue-signing");

    // The public server certificate as base64 DER — exactly the shape an admin pastes into the
    // SSO configuration's "certificate" field.
    private static readonly string ServerCertBase64 = Convert.ToBase64String(ServerCert.Export(X509ContentType.Cert));

    /// <summary>
    /// 18.4 + 18.5 + 18.6: A SAML assertion is accepted if and only if all three conditions hold —
    /// a valid signature against the configured IDP certificate, an audience restriction matching
    /// the platform entity ID, and timestamp conditions satisfied within the 5-minute clock skew
    /// tolerance. Any single violated condition must cause rejection.
    /// </summary>
    [Property(MaxTest = 100)]
    public Property Assertion_Accepted_IffSignatureAndAudienceAndTimestamp()
    {
        var boolGen = Gen.Elements(false, true);
        var gen =
            from signatureValid in boolGen
            from audienceMatches in boolGen
            from timestampValid in boolGen
            select (signatureValid, audienceMatches, timestampValid);

        return Prop.ForAll(Arb.From(gen), input =>
        {
            var (signatureValid, audienceMatches, timestampValid) = input;

            // Drive each independent condition:
            //  - signature: sign with the published server cert (valid) or the rogue cert (invalid).
            //  - audience:  restrict to the platform entity id (match) or an unrelated URI (mismatch).
            //  - timestamp: a +60m lifetime is comfortably valid; a -120m lifetime is expired well
            //               beyond the 5-minute skew tolerance in either direction.
            var signingCert = signatureValid ? ServerCert : RogueCert;
            var audience = audienceMatches ? PlatformEntityId : "https://attacker.example.com/other";
            var lifetimeMinutes = timestampValid ? 60 : -120;

            var samlResponse = BuildSamlResponse(signingCert, audience, lifetimeMinutes);

            var config = new SsoConfiguration
            {
                Protocol = "saml",
                Enabled = true,
                SamlEntityId = PlatformEntityId,
                SamlCertificate = ServerCertBase64,
                SamlEmailAttribute = "email",
                SamlFirstNameAttribute = "firstName",
                SamlLastNameAttribute = "lastName",
                SamlGroupsAttribute = "groups",
            };

            var handler = new SamlHandler(NullLogger<SamlHandler>.Instance);
            var result = handler.ValidateAssertionAsync(samlResponse, config).GetAwaiter().GetResult();

            var expectedAccepted = signatureValid && audienceMatches && timestampValid;

            // iff: accepted exactly when every condition holds.
            return result.IsValid == expectedAccepted;
        });
    }

    // ---- SAML response construction ----

    /// <summary>
    /// Builds a base64-encoded, signed SAML 2.0 authn response for the given signing certificate,
    /// audience restriction, and token lifetime, mirroring what a real identity provider emits over
    /// the HTTP-POST binding.
    /// </summary>
    private static string BuildSamlResponse(X509Certificate2 signingCert, string audience, int lifetimeMinutes)
    {
        var idpConfig = new Saml2Config
        {
            Issuer = IdpIssuer,
            SigningCertificate = signingCert,
            SignatureAlgorithm = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256",
            AuthnResponseSignType = Saml2AuthnResponseSignTypes.SignAssertion,
        };

        var response = new Saml2AuthnResponse(idpConfig)
        {
            Status = Saml2StatusCodes.Success,
            Issuer = IdpIssuer,
            // Recipient for the SubjectConfirmationData (the platform's assertion consumer URL).
            Destination = new Uri("https://platform.example.com/saml/acs"),
            NameId = new Saml2NameIdentifier("user@example.com"),
            ClaimsIdentity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "user@example.com"),
                new Claim("email", "user@example.com"),
                new Claim("firstName", "Test"),
                new Claim("lastName", "User"),
            }),
        };

        // appliesToAddress becomes the assertion's AudienceRestriction; the lifetimes drive the
        // SubjectConfirmationData and Conditions NotBefore/NotOnOrAfter windows.
        response.CreateSecurityToken(
            audience,
            subjectConfirmationLifetime: lifetimeMinutes,
            issuedTokenLifetime: lifetimeMinutes);

        var binding = new Saml2PostBinding();
        binding.Bind(response);

        // The platform's SamlHandler reads a base64-encoded (UTF-8) SAMLResponse form value.
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(binding.XmlDocument!.OuterXml));
    }

    /// <summary>
    /// Creates a self-signed RSA certificate and re-imports it as exportable so its private key is
    /// reliably usable for XML signing across platforms.
    /// </summary>
    private static X509Certificate2 CreateSigningCertificate(string subjectName)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subjectName, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var selfSigned = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        var pfxBytes = selfSigned.Export(X509ContentType.Pfx, "pw");
        return X509CertificateLoader.LoadPkcs12(pfxBytes, "pw", X509KeyStorageFlags.Exportable);
    }
}
