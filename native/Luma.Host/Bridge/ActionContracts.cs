using System.Text.Json.Serialization;

namespace Luma.Host.Bridge;


public sealed record SavedTarget
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ProjectId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ItemId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ActionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? TargetId { get; init; }
}


public sealed class ActionNode
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string Kind { get; set; } = "";
    [JsonRequired] public double X { get; set; }
    [JsonRequired] public double Y { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Label { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SavedTarget? Target { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SavedTarget? App { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<SavedTarget>? Files { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SavedTarget? SourceFolder { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? Extensions { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? DelayMs { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? BeforeDelayMs { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? TimeoutMs { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Container { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Repeat { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ImportMode { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? DocumentNodeId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? FailurePolicy { get; set; }
}


public sealed class ActionDefinition
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string Name { get; set; } = "";
    [JsonRequired] public string Description { get; set; } = "";
    [JsonRequired] public string Color { get; set; } = "mint";
    [JsonRequired] public bool Pinned { get; set; }
    [JsonRequired] public List<ActionNode> Nodes { get; set; } = [];
    [JsonRequired] public List<ActionEdge> Edges { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ActionViewport? Viewport { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<LaunchItem>? CustomTargets { get; set; }
}

public sealed record ActionEdge
{
    [JsonRequired] public string Id { get; init; } = "";
    [JsonRequired] public string Source { get; init; } = "";
    [JsonRequired] public string Target { get; init; } = "";
}

public sealed record ActionViewport
{
    [JsonRequired] public double X { get; init; }
    [JsonRequired] public double Y { get; init; }
    [JsonRequired] public double Zoom { get; init; } = 1;
}
public sealed record ActionNodeResult(string NodeId, string Status, string Message, bool Verified);
public sealed record ActionRun(string RunId, string ActionId, string Name, string Status, long Serial,
    IReadOnlyList<ActionNodeResult> Nodes, string StartedAt, string? FinishedAt);
