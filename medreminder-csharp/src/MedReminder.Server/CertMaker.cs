using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MedReminder.Server;

/// <summary>
/// Membuat sertifikat HTTPS buatan sendiri untuk mencoba kamera dari browser HP lewat Wi-Fi
/// (browser hanya mengizinkan kamera di https). Untuk hosting sungguhan pakai sertifikat dari layanan hosting.
/// Jalankan: dotnet run --project src/MedReminder.Server -- make-cert
/// </summary>
public static class CertMaker
{
    public static void Run(string[] args)
    {
        // Disimpan di folder kerja server (folder yang sama dengan appsettings.json saat dijalankan dari VS Code)
        var dir = Path.Combine(Directory.GetCurrentDirectory(), "certs");
        Directory.CreateDirectory(dir);
        var password = args.Length > 0 ? args[0] : "medreminder";

        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=MedReminder lokal", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        var ips = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
            .Distinct()
            .ToList();
        foreach (var ip in ips) san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
        var pfx = Path.Combine(dir, "medreminder.pfx");
        var crt = Path.Combine(dir, "medreminder.crt");
        File.WriteAllBytes(pfx, cert.Export(X509ContentType.Pfx, password));
        File.WriteAllText(crt, cert.ExportCertificatePem());

        Console.WriteLine("Sertifikat dibuat:");
        Console.WriteLine("  " + pfx);
        Console.WriteLine("  " + crt + " (untuk dipasang di HP bila perlu)");
        Console.WriteLine("Berlaku untuk: localhost, 127.0.0.1" + string.Concat(ips.Select(i => ", " + i)));
        Console.WriteLine();
        Console.WriteLine("Lalu jalankan server dengan profil https:");
        Console.WriteLine("  dotnet run --project src/MedReminder.Server --launch-profile https");
    }
}
