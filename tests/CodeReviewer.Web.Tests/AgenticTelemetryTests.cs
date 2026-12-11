using System.Diagnostics.Metrics;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticTelemetryTests
{
    [Fact]
    public void MeasurementsContainOnlyNumericValuesAndClosedLowCardinalityTags()
    {
        var seen=new List<(string Name,KeyValuePair<string,object?>[] Tags)>();using var listener=new MeterListener();
        listener.InstrumentPublished=(instrument,owner)=>{if(instrument.Meter.Name==AgenticTelemetry.MeterName)owner.EnableMeasurementEvents(instrument);};
        listener.SetMeasurementEventCallback<long>((instrument,value,tags,state)=>{lock(seen)seen.Add((instrument.Name,tags.ToArray()));});listener.Start();
        AgenticTelemetry.Reserved(100,true);AgenticTelemetry.Error(ModelErrorKind.RateLimited);AgenticTelemetry.Latency(25);
        Assert.Contains(seen,m=>m.Name=="review.model.requests");Assert.Contains(seen,m=>m.Name=="review.model.latency_ms");
        Assert.All(seen.SelectMany(m=>m.Tags),tag=>Assert.True(tag.Key=="tuning" && tag.Value is bool || tag.Key=="error" && Enum.TryParse<ModelErrorKind>(tag.Value as string,out _)));
        Assert.All(typeof(AgenticTelemetry).GetMethods(System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Static),method=>
            Assert.All(method.GetParameters(),parameter=>Assert.NotEqual(typeof(string),parameter.ParameterType)));
    }
}
