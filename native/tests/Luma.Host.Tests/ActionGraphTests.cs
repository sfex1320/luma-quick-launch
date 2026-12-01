using System.Text.Json;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;
public class ActionGraphTests
{
    internal static ActionDefinition Valid() => new() { Id="a", Name="test", Description="", Color="mint", Pinned=true,
        Nodes=[new(){Id="s",Kind="start"},new(){Id="d",Kind="delay",DelayMs=100},new(){Id="e",Kind="end"}],
        Edges=[new(){Id="sd",Source="s",Target="d"},new(){Id="de",Source="d",Target="e"}] };
    [Fact] public void LiteralGraphIsValid() => Assert.Empty(ActionGraphValidator.Validate(Valid()));
    [Theory] [InlineData("cycle")] [InlineData("disconnected")] [InlineData("missing")] [InlineData("null")] [InlineData("limit")] [InlineData("kind")] [InlineData("delay")]
    public void InvalidGraphIsRejected(string fault)
    {
        var g=Valid();
        switch(fault) {
            case "cycle": g.Edges.Add(new(){Id="ds",Source="d",Target="s"}); break;
            case "disconnected": g.Nodes.Add(new(){Id="x",Kind="end"}); break;
            case "missing": g.Nodes[1].Kind="openFile";g.Nodes[1].DelayMs=null; break;
            case "null": g.Nodes.Add(null!); break;
            case "limit": g.Nodes.AddRange(Enumerable.Range(1,65).Select(i=>new ActionNode{Id="x"+i,Kind="end"}));break;
            case "kind": g.Nodes[1].Kind="script";break;
            case "delay": g.Nodes[1].DelayMs=600001;break;
        }
        Assert.NotEmpty(ActionGraphValidator.Validate(g));
    }
    [Fact] public void UnknownNodeFieldsAreRejected() => Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<ActionNode>("""{"id":"a","kind":"start","x":0,"y":0,"script":"evil"}""",ContractsJson.Options));
    [Fact] public void MissingSavedTargetAndWrongImportApplicationAreRejected()
    {
        var state=TestStates.OneProject("p",@"C:\Windows\notepad.exe");state.Projects[0].Items[0].Kind="app";
        var g=Valid(); g.Nodes[1]=new(){Id="d",Kind="import",App=new(){ProjectId="p",ItemId="main"},Files=[new(){ProjectId="p",ItemId="gone"}],ImportMode="psLayers"};
        Assert.NotEmpty(ActionGraphValidator.Validate(g,state));
    }
    [Fact] public void WaitReadyRequiresAnUpstreamOpeningOfTheSameApp()
    {
        var graph=Valid();graph.Nodes[1]=new(){Id="d",Kind="waitReady",App=new(){ProjectId="p",ItemId="app"},TimeoutMs=5000};
        Assert.NotEmpty(ActionGraphValidator.Validate(graph));
    }
}
