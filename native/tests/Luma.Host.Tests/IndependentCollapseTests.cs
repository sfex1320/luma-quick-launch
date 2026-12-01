using System.Text.Json;
using Luma.Host.Bridge;
using Xunit;
namespace Luma.Host.Tests;
public class IndependentCollapseTests
{
    [Theory]
    [InlineData(149)] [InlineData(10001)]
    public void RejectsOutOfRangeDelay(int delay)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(StateValidator.EmptyState(), ContractsJson.Options))!;
        node["preferences"]!["collapseDelayMs"] = delay;
        Assert.NotEmpty(StateValidator.Validate(JsonSerializer.Deserialize<AppState>(node.ToJsonString(), ContractsJson.Options)!));
    }
    [Fact]
    public void PreservesIndependentClickOptOut()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(StateValidator.EmptyState(), ContractsJson.Options))!;
        node["preferences"]!["collapseOnOutsideClick"] = false;
        var state = JsonSerializer.Deserialize<AppState>(node.ToJsonString(), ContractsJson.Options)!;
        Assert.Contains("\"collapseOnOutsideClick\":false", JsonSerializer.Serialize(state, ContractsJson.Options));
    }
}
