using System.Text.Json;
using Luma.Host.Bridge;
using Xunit;

namespace Luma.Host.Tests;

public class OpeningPreferencesTests
{
    [Theory]
    [InlineData(false, "showSuccessNotices")]
    [InlineData(true, "showSuccessNotices")]
    [InlineData(true, "keepOpenAfterLaunch")]
    [InlineData(false, "keepOpenAfterLaunch")]
    public void OptionalSuccessNoticePreferenceSurvivesSave(bool enabled, string field="showSuccessNotices")
    {
        var json = JsonSerializer.Serialize(StateValidator.EmptyState(), ContractsJson.Options);
        var state = JsonSerializer.Deserialize<AppState>(json.Replace("\"preferences\":{", $"\"preferences\":{{\"{field}\":{enabled.ToString().ToLowerInvariant()},"), ContractsJson.Options)!;
        using var restored = JsonDocument.Parse(JsonSerializer.Serialize(state, ContractsJson.Options));
        Assert.Equal(enabled, restored.RootElement.GetProperty("preferences").GetProperty(field).GetBoolean());
    }
    [Theory]
    [InlineData("folderOpenContainer", "tab")]
    [InlineData("folderRepeat", "new")]
    [InlineData("appRepeat", "new")]
    [InlineData("tabFallback", "window")]
    [InlineData("edgeActivationMode", "click")]
    [InlineData("edgeCollapseMode", "click")]
    [InlineData("activationPlacement", "taskbar-both")]
    public void NewPreferenceSurvivesSave(string field, string value)
    {
        var original = JsonSerializer.Serialize(StateValidator.EmptyState(), ContractsJson.Options);
        var state = JsonSerializer.Deserialize<AppState>(original.Replace("\"preferences\":{", $"\"preferences\":{{\"{field}\":\"{value}\","), ContractsJson.Options)!;
        using var restored = JsonDocument.Parse(JsonSerializer.Serialize(state, ContractsJson.Options));
        Assert.True(restored.RootElement.GetProperty("preferences").TryGetProperty(field, out var saved));
        Assert.Equal(value, saved.GetString());
    }

    [Theory]
    [InlineData("folderOpenContainer", "panel")]
    [InlineData("folderRepeat", "always")]
    [InlineData("appRepeat", "always")]
    [InlineData("tabFallback", "silent")]
    [InlineData("edgeActivationMode", "letters")]
    [InlineData("edgeCollapseMode", "letters")]
    [InlineData("activationPlacement", "bottom")]
    public void InvalidPolicyCannotBeSaved(string field, string value)
    {
        var json = JsonSerializer.Serialize(StateValidator.EmptyState(), ContractsJson.Options);
        var state = JsonSerializer.Deserialize<AppState>(json.Replace("\"preferences\":{", $"\"preferences\":{{\"{field}\":\"{value}\","), ContractsJson.Options)!;
        Assert.NotEmpty(StateValidator.Validate(state));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosingHoverPreferenceSurvivesSave(bool enabled)
    {
        var json = JsonSerializer.Serialize(StateValidator.EmptyState(), ContractsJson.Options);
        var state = JsonSerializer.Deserialize<AppState>(json.Replace("\"preferences\":{", $"\"preferences\":{{\"hoverReopensClosing\":{enabled.ToString().ToLowerInvariant()},"), ContractsJson.Options)!;
        using var restored = JsonDocument.Parse(JsonSerializer.Serialize(state, ContractsJson.Options));
        Assert.Equal(enabled, restored.RootElement.GetProperty("preferences").GetProperty("hoverReopensClosing").GetBoolean());
    }
}
