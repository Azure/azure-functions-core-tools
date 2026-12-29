// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Azure.Functions.Cli.Workloads.Host.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Azure.Functions.Cli.Workloads.Host.Tests;

public sealed class HostListeningAddressIntegrationTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    public async Task EmitSnapshot_AfterBindingPortZero_ReportsReachableNonzeroPort(string address)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using IHost host = new HostBuilder()
            .ConfigureWebHost(builder => builder
                .UseKestrel()
                .UseUrls($"http://{address}:0")
                .ConfigureServices(services =>
                {
                    services.AddSingleton<BoundHostAddressReader>();
                    services.AddSingleton<HostListeningEventEmitter>();
                })
                .Configure(app => app.Run(context => context.Response.WriteAsync("ephemeral-port", context.RequestAborted))))
            .Build();
        using var writer = new StringWriter();
        await host.StartAsync(cancellation.Token);

        try
        {
            host.Services.GetRequiredService<HostListeningEventEmitter>().EmitSnapshot(writer);

            using var document = JsonDocument.Parse(writer.ToString());
            var uri = new Uri(document.RootElement.GetProperty("attributes").GetProperty("host.listen_uri").GetString()!);
            uri.Host.Should().Be(address);
            uri.Port.Should().BeInRange(1, 65535);
            IServer server = host.Services.GetRequiredService<IServer>();
            string boundAddress = server.Features.Get<IServerAddressesFeature>()!.Addresses.Should().ContainSingle().Subject;
            new Uri(boundAddress).Host.Should().Be(address);
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
            Uri requestUri = address == "0.0.0.0" ? new UriBuilder(uri) { Host = "127.0.0.1" }.Uri : uri;
            (await client.GetStringAsync(requestUri, cancellation.Token)).Should().Be("ephemeral-port");
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task HttpsPortZero_HonorsTheSuppliedCertificateAndClientCertificatePolicy(bool passwordProtected, bool requireClientCertificate)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using X509Certificate2 testCertificate = CreateLocalhostCertificate();
        DirectoryInfo temp = Directory.CreateTempSubdirectory("func-https-");
        try
        {
            string path = Path.Combine(temp.FullName, "localhost.pfx");
            string? passwordPath = passwordProtected ? Path.Combine(temp.FullName, "password.txt") : null;
            string? password = passwordProtected ? " test password " : null;
            await File.WriteAllBytesAsync(path, testCertificate.Export(X509ContentType.Pfx, password), cancellationToken);
            if (passwordPath is not null)
            {
                await File.WriteAllTextAsync(passwordPath, $"{password}\r\n", cancellationToken);
            }

            var https = new HostHttpsOptions(new IPEndPoint(IPAddress.Loopback, 0), path, passwordPath);
            using HostHttpsCertificate certificate = await new HostHttpsCertificateLoader().LoadAsync(https, cancellationToken);
            var settings = new Dictionary<string, string?>();
            if (requireClientCertificate)
            {
                settings["Kestrel:EndpointDefaults:ClientCertificateMode"] = "RequireCertificate";
            }

            using IHost host = BuildHttpsHost(https, certificate, settings);
            await host.StartAsync(cancellationToken);

            try
            {
                using var writer = new StringWriter();
                host.Services.GetRequiredService<HostListeningEventEmitter>().EmitSnapshot(writer);
                using var document = JsonDocument.Parse(writer.ToString());
                JsonElement attributes = document.RootElement.GetProperty("attributes");
                var bindUri = new Uri(attributes.GetProperty("host.listen_uri").GetString()!);
                var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
                policy.CustomTrustStore.Add(testCertificate);
                using var handler = new SocketsHttpHandler { UseProxy = false };
                handler.SslOptions.CertificateChainPolicy = policy;
                using var client = new HttpClient(handler);

                bindUri.Scheme.Should().Be(Uri.UriSchemeHttps);
                bindUri.Host.Should().Be("127.0.0.1");
                bindUri.Port.Should().BeInRange(1, 65535);
                if (requireClientCertificate)
                {
                    Func<Task> request = () => client.GetStringAsync(bindUri, cancellationToken);
                    await request.Should().ThrowAsync<HttpRequestException>();
                }
                else
                {
                    (await client.GetStringAsync(bindUri, cancellationToken)).Should().Be("secure");
                }
            }
            finally
            {
                await host.StopAsync(CancellationToken.None);
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task HttpsWithNamedEndpoints_RejectsConflictingConfiguration()
    {
        using var certificate = new HostHttpsCertificate(CreateLocalhostCertificate(), new X509Certificate2Collection());
        var https = new HostHttpsOptions(new IPEndPoint(IPAddress.Loopback, 0), "unused.pfx", null);
        using IHost host = BuildHttpsHost(https, certificate, new Dictionary<string, string?>
        {
            ["Kestrel:Endpoints:ProjectEndpoint:Url"] = "https://127.0.0.1:0",
            ["Kestrel:Endpoints:ProjectEndpoint:ClientCertificateMode"] = "RequireCertificate",
        });

        Func<Task> start = () => host.StartAsync(TestContext.Current.CancellationToken);

        await start.Should().ThrowExactlyAsync<HostHttpsException>().WithMessage("*Kestrel:Endpoints*");
    }

    [Fact]
    public async Task HttpsWrongPassword_FailsWithoutIncludingPasswordInTheMessage()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using X509Certificate2 certificate = CreateLocalhostCertificate();
        DirectoryInfo temp = Directory.CreateTempSubdirectory("func-https-");
        try
        {
            string path = Path.Combine(temp.FullName, "localhost.pfx");
            string passwordPath = Path.Combine(temp.FullName, "password.txt");
            const string wrongPassword = "wrong test password";
            await File.WriteAllBytesAsync(path, certificate.Export(X509ContentType.Pfx, "test password"), cancellationToken);
            await File.WriteAllTextAsync(passwordPath, wrongPassword, cancellationToken);
            var https = new HostHttpsOptions(new IPEndPoint(IPAddress.Loopback, 0), path, passwordPath);

            Func<Task> act = async () =>
            {
                using HostHttpsCertificate loaded = await new HostHttpsCertificateLoader().LoadAsync(https, cancellationToken);
            };

            (await act.Should().ThrowExactlyAsync<HostHttpsException>()).Which
                .Message.Should().Contain("--cert-password-file").And.NotContain(wrongPassword);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static IHost BuildHttpsHost(HostHttpsOptions https, HostHttpsCertificate certificate, Dictionary<string, string?> settings)
        => new HostBuilder().ConfigureWebHost(builder =>
        {
            builder.UseKestrel((context, options) => options.Configure(context.Configuration.GetSection("Kestrel")))
                .UseUrls("http://127.0.0.1:0")
                .UseSetting(WebHostDefaults.PreferHostingUrlsKey, "true")
                .ConfigureAppConfiguration(config => config.AddInMemoryCollection(settings))
                .ConfigureServices(services =>
                {
                    services.AddSingleton<BoundHostAddressReader>();
                    services.AddSingleton<HostListeningEventEmitter>();
                })
                .Configure(app => app.Run(context => context.Response.WriteAsync("secure", context.RequestAborted)));
            https.Configure(builder, certificate);
        }).Build();

    private static X509Certificate2 CreateLocalhostCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
    }
}
