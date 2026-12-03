using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Midway.Client;
using Midway.Server.Infrastructure;

namespace Midway.Server.Certificates;

/// <summary>
/// Midway's own certificate authority. Decrypting HTTPS in the forward proxy means presenting a
/// certificate for every host a client asks for; this CA signs them. Clients that should be
/// inspected trust its certificate (downloadable from the UI); nothing else ever does.
/// </summary>
public sealed class CertificateAuthority
{
    private readonly ConcurrentDictionary<string, X509Certificate2> _leaves = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<X509Certificate2> _ca;
    private readonly string _pfxPath;
    private readonly string _crtPath;

    public CertificateAuthority(MidwayPaths paths)
    {
        _pfxPath = Path.Combine(paths.CaDir, "midway-ca.pfx");
        _crtPath = Path.Combine(paths.CaDir, "midway-ca.crt");
        _ca = new Lazy<X509Certificate2>(LoadOrCreate);
    }

    public X509Certificate2 Certificate => _ca.Value;

    public string Pem => Certificate.ExportCertificatePem();

    public CaInfo Info => new()
    {
        Subject = Certificate.Subject,
        Fingerprint = Convert.ToHexString(Certificate.GetCertHash(HashAlgorithmName.SHA256)),
        NotAfter = Certificate.NotAfter.ToUniversalTime(),
    };

    /// <summary>A server certificate for <paramref name="host"/>, signed by the CA, cached.</summary>
    public X509Certificate2 ForHost(string host) => _leaves.GetOrAdd(host, CreateLeaf);

    private X509Certificate2 LoadOrCreate()
    {
        if (File.Exists(_pfxPath))
        {
            var existing = X509CertificateLoader.LoadPkcs12FromFile(_pfxPath, null, X509KeyStorageFlags.Exportable);
            if (existing.NotAfter > DateTime.Now.AddDays(30)) return existing;
        }

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Midway Development CA, O=Midway", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));

        File.WriteAllBytes(_pfxPath, created.Export(X509ContentType.Pfx));
        File.WriteAllText(_crtPath, created.ExportCertificatePem());
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }

    private X509Certificate2 CreateLeaf(string host)
    {
        var ca = Certificate;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={host}", key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        if (IPAddress.TryParse(host, out var ip)) san.AddIpAddress(ip);
        else san.AddDnsName(host);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, true, false));

        var serial = new byte[12];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7F;
        var notAfter = DateTimeOffset.UtcNow.AddDays(397) < ca.NotAfter ? DateTimeOffset.UtcNow.AddDays(397) : new DateTimeOffset(ca.NotAfter);
        using var caKey = ca.GetRSAPrivateKey()!;
        var signer = X509SignatureGenerator.CreateForRSA(caKey, RSASignaturePadding.Pkcs1);
        using var signed = request.Create(ca.SubjectName, signer, DateTimeOffset.UtcNow.AddDays(-1), notAfter, serial);
        using var withKey = signed.CopyWithPrivateKey(key);

        // SChannel on Windows refuses ephemeral keys for a TLS server; a round trip through PKCS#12 fixes that.
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);
    }
}
