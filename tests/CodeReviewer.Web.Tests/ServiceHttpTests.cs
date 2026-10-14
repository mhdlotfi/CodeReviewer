using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CodeReviewer.Web.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CodeReviewer.Web.Tests;

public sealed class ServiceHttpTests
{
    private sealed class FailureFactory:IHttpClientFactory
    {
        private sealed class Handler:HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            {
                var response=new HttpResponseMessage(HttpStatusCode.InternalServerError){Content=new StringContent("private-token-sensitive-server-body")};
                response.Headers.Add("X-Request-Id","01SERVERTRACE123");return Task.FromResult(response);
            }
        }
        public HttpClient CreateClient(string name)=>new(new Handler());
    }
    [Fact]
    public async Task ServerFailureHasTypedStatusAndSafeCorrelationWithoutExposingResponseBody()
    {
        var error=await Assert.ThrowsAsync<SourceControlHttpException>(()=>new GitLabProvider(new FailureFactory()).TestAsync(new SourceConnection {BaseUrl="https://example.invalid",Token="synthetic"},default));
        Assert.Equal(500,error.StatusCode);Assert.Equal("01SERVERTRACE123",error.RequestId);
        var message=SourceControlErrors.Describe(error);Assert.Contains("HTTP 500",message);Assert.Contains("01SERVERTRACE123",message);
        Assert.DoesNotContain("TLS",message);Assert.DoesNotContain("private-token",message);Assert.DoesNotContain("private-token",error.ToString());
        Assert.Null(SourceControlHttpException.SafeRequestId("unsafe sensitive value"));Assert.Null(SourceControlHttpException.SafeRequestId(new string('a',101)));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProxyPolicyIsExplicitAndScopedToHandler(bool useProxy)
    {
        using var handler=ServiceHttp.CreateHandler(useProxy);
        Assert.Equal(useProxy,handler.UseProxy);
        using var modelHandler=ServiceHttp.CreateHandler();
        Assert.True(modelHandler.UseProxy);
    }

    [Theory]
    [InlineData(HttpRequestError.SecureConnectionError,"TLS")]
    [InlineData(HttpRequestError.ProxyTunnelError,"پراکسی")]
    [InlineData(HttpRequestError.NameResolutionError,"DNS")]
    public void SourceErrorsExplainCauseWithoutExposingRawMessage(HttpRequestError cause,string expected)
    {
        var message=SourceControlErrors.Describe(new HttpRequestException(cause,"private-token"));
        Assert.Contains(expected,message);
        Assert.DoesNotContain("private-token",message);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("", true)]
    [InlineData(ServiceHttp.ClientName, false)]
    [InlineData(ServiceHttp.ClientName, true)]
    [InlineData(ServiceHttp.SourceControlClientName, false)]
    [InlineData(ServiceHttp.SourceControlClientName, true)]
    public async Task AllRegisteredClientsAcceptUntrustedMismatchedAndExpiredCertificates(string clientName, bool expired)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=internal-test",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2),DateTimeOffset.UtcNow.AddDays(expired ? -1 : 1));
        using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx),null);
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
            using var tls = new SslStream(socket.GetStream(),false);
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate=certificate },timeout.Token);
                using var reader = new StreamReader(tls,Encoding.ASCII,leaveOpen:true);
                while(!string.IsNullOrEmpty(await reader.ReadLineAsync(timeout.Token))) { }
                await tls.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"),timeout.Token);
            }
            catch(Exception ex) when(ex is AuthenticationException or IOException) { throw; }
        });
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["SourceControlConnections:UseProxy"]="false",
            ["ServiceConnections:AllowUntrustedCertificates"]="false"
        }).Build();
        var services=new ServiceCollection();
        ServiceHttp.AddClients(services,config);
        using var provider=services.BuildServiceProvider();
        using var client=provider.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);
        Assert.Equal("OK",await client.GetStringAsync($"https://127.0.0.1:{port}",timeout.Token));
        await server;
    }
}
