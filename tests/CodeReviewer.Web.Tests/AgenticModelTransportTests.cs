using CodeReviewer.Web.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CodeReviewer.Web.Tests;

public class AgenticModelTransportTests
{
    [Theory]
    [InlineData(true)][InlineData(false)]
    public void ModelProxySelectionIsExplicitAndDoesNotOverrideSourceTransport(bool proxy)
    {
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"ModelConnections:UseProxy",proxy.ToString()},{"SourceControlConnections:UseProxy","true"}}).Build();
        var services=new ServiceCollection();ServiceHttp.AddClients(services,config);using var provider=services.BuildServiceProvider();
        HttpClientHandler Handler(string name)
        {var handler=provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(name);while(handler is DelegatingHandler wrapper)handler=wrapper.InnerHandler!;return Assert.IsType<HttpClientHandler>(handler);}
        Assert.Equal(proxy,Handler(ServiceHttp.ClientName).UseProxy);Assert.True(Handler(ServiceHttp.SourceControlClientName).UseProxy);
    }
}
