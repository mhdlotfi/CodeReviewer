using System.Text.Json;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class ModelSchemaDiagnosticsTests
{
    [Theory]
    [InlineData("$.Payload.Claims[0].Kind","$.Payload.Claims[0].Kind")]
    [InlineData("$.Payload.CheckedScopes[1].Coverage","$.Payload.CheckedScopes[1].Coverage")]
    [InlineData("$.secretCanary","$")]
    [InlineData("$['secretCanary']","$")]
    [InlineData("$.Payload.Claims[1000].Kind","$")]
    public void FieldDiagnosticContainsOnlyKnownPropertyNamesAndNeverResponseText(string path,string expected)
    {
        var result=ModelSchemaDiagnostics.From(new JsonException("secret-canary",path,0,0));
        Assert.Equal(expected,result.Path);Assert.DoesNotContain("secret",JsonSerializer.Serialize(result),StringComparison.OrdinalIgnoreCase);
        Assert.InRange(result.RepairHint.Length,1,100);
    }
    [Fact]
    public void ContractFailureDoesNotExposeExceptionMessage()
    {
        var result=ModelSchemaDiagnostics.From(new ArgumentException("secret-canary"));
        Assert.Equal("ContractViolation",result.Code);Assert.Equal("$",result.Path);Assert.DoesNotContain("secret",JsonSerializer.Serialize(result));
    }
}
