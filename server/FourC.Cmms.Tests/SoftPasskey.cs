using System.Buffers.Binary;
using System.Buffers.Text;
using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FourC.Cmms.Tests;

/// <summary>
/// A software passkey for the tests (0.30.0): an ECDSA P-256 key that plays the browser and a platform authenticator. It answers a server's
/// creation options with a "none" attestation and its request options with an assertion, each as the JSON a browser's
/// <c>PublicKeyCredential.toJSON()</c> gives: <c>clientDataJSON</c> of the right type with the server's challenge and the page's origin
/// (<c>https://cmms.test</c>, the test host's <c>App:PublicUrl</c>, unless told otherwise), authenticator data with the hash of the relying
/// party's id, the flags (user present and verified, and attested credential data when created) and a sign count, and a COSE public key.
/// Test helper only: it never leaves the test project.
/// </summary>
internal sealed class SoftPasskey : IDisposable
{
    private const byte UserPresent = 0x01, UserVerified = 0x04, AttestedData = 0x40;

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly bool _counts;

    /// <param name="rpId">The relying party's id the authenticator is bound to (the server's <c>ServerDomain</c>).</param>
    /// <param name="counts">Whether the sign count goes up with each use; many platform passkeys always say 0.</param>
    public SoftPasskey(string rpId = "cmms.test", bool counts = true)
    {
        RpId = rpId;
        Origin = $"https://{rpId}";
        _counts = counts;
    }

    public string RpId { get; }

    /// <summary>The page's origin the browser puts in <c>clientDataJSON</c>.</summary>
    public string Origin { get; set; }

    public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(32);

    /// <summary>The credential's id as the server names it (base64url).</summary>
    public string Id => Base64Url.EncodeToString(CredentialId);

    /// <summary>The user handle the server gave at creation, returned with every assertion (a discoverable credential).</summary>
    public byte[]? UserHandle { get; private set; }

    public uint SignCount { get; private set; }

    /// <summary>Whether the person was verified (fingerprint, face or PIN); a key without it answers with user presence only.</summary>
    public bool Verifies { get; set; } = true;

    /// <summary>The credential JSON for <c>navigator.credentials.create()</c> with these creation options.</summary>
    public string Create(JsonElement options)
    {
        var rp = options.GetProperty("rp").GetProperty("id").GetString();
        if (rp != RpId) throw new InvalidOperationException($"The options are for {rp}, this passkey for {RpId}.");
        UserHandle = Base64Url.DecodeFromChars(options.GetProperty("user").GetProperty("id").GetString());
        var clientData = ClientData("webauthn.create", options.GetProperty("challenge").GetString()!, Origin);

        var attestation = new CborWriter(CborConformanceMode.Ctap2Canonical);
        attestation.WriteStartMap(3);
        attestation.WriteTextString("fmt");
        attestation.WriteTextString("none");
        attestation.WriteTextString("attStmt");
        attestation.WriteStartMap(0);
        attestation.WriteEndMap();
        attestation.WriteTextString("authData");
        attestation.WriteByteString(AuthenticatorData(attested: true));
        attestation.WriteEndMap();

        return JsonSerializer.Serialize(new
        {
            id = Id,
            rawId = Id,
            type = "public-key",
            response = new
            {
                clientDataJSON = Base64Url.EncodeToString(clientData),
                attestationObject = Base64Url.EncodeToString(attestation.Encode()),
                transports = new[] { "internal" },
            },
            authenticatorAttachment = "platform",
            clientExtensionResults = new { },
        });
    }

    /// <summary>
    /// The credential JSON for <c>navigator.credentials.get()</c> with these request options, from <paramref name="origin"/> (the passkey's own
    /// page by default). It answers whatever the allow list says, so a test can watch the server refuse a passkey that isn't listed.
    /// </summary>
    public string Get(JsonElement options, string? origin = null)
    {
        var rp = options.GetProperty("rpId").GetString();
        if (rp != RpId) throw new InvalidOperationException($"The options are for {rp}, this passkey for {RpId}.");
        if (_counts) SignCount++;
        var clientData = ClientData("webauthn.get", options.GetProperty("challenge").GetString()!, origin ?? Origin);
        var authData = AuthenticatorData(attested: false);
        var signature = _key.SignData([.. authData, .. SHA256.HashData(clientData)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        return JsonSerializer.Serialize(new
        {
            id = Id,
            rawId = Id,
            type = "public-key",
            response = new
            {
                clientDataJSON = Base64Url.EncodeToString(clientData),
                authenticatorData = Base64Url.EncodeToString(authData),
                signature = Base64Url.EncodeToString(signature),
                userHandle = UserHandle is null ? null : Base64Url.EncodeToString(UserHandle),
            },
            authenticatorAttachment = "platform",
            clientExtensionResults = new { },
        });
    }

    private static byte[] ClientData(string type, string challenge, string origin) =>
        JsonSerializer.SerializeToUtf8Bytes(new { type, challenge, origin, crossOrigin = false });

    /// <summary>rpIdHash (32) | flags (1) | signCount (4, big-endian) | on creation: AAGUID (16, zeros) | id length (2) | id | COSE key.</summary>
    private byte[] AuthenticatorData(bool attested)
    {
        var data = new List<byte>(SHA256.HashData(Encoding.UTF8.GetBytes(RpId)));
        data.Add((byte)(UserPresent | (Verifies ? UserVerified : 0) | (attested ? AttestedData : 0)));
        var count = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(count, SignCount);
        data.AddRange(count);
        if (!attested) return [.. data];

        data.AddRange(new byte[16]); // AAGUID: "none" attestation names no make
        var length = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)CredentialId.Length);
        data.AddRange(length);
        data.AddRange(CredentialId);
        data.AddRange(CosePublicKey());
        return [.. data];
    }

    /// <summary>The public key as COSE: kty EC2 (2), alg ES256 (-7), crv P-256 (1), x, y; keys in CTAP2 canonical order.</summary>
    private byte[] CosePublicKey()
    {
        var q = _key.ExportParameters(includePrivateParameters: false).Q;
        var w = new CborWriter(CborConformanceMode.Ctap2Canonical);
        w.WriteStartMap(5);
        w.WriteInt32(1); w.WriteInt32(2);
        w.WriteInt32(3); w.WriteInt32(-7);
        w.WriteInt32(-1); w.WriteInt32(1);
        w.WriteInt32(-2); w.WriteByteString(q.X!);
        w.WriteInt32(-3); w.WriteByteString(q.Y!);
        w.WriteEndMap();
        return w.Encode();
    }

    public void Dispose() => _key.Dispose();
}
