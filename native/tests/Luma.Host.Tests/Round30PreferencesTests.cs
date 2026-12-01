using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;
public class Round30PreferencesTests
{
 [Theory][InlineData(true)][InlineData(false)]
 public void IdleLineSettingRoundTrips(bool enabled){var json=JsonSerializer.Serialize(StateValidator.EmptyState(),ContractsJson.Options).Replace("\"preferences\":{",$"\"preferences\":{{\"hideActivationLineWhenIdle\":{enabled.ToString().ToLowerInvariant()},");var state=JsonSerializer.Deserialize<AppState>(json,ContractsJson.Options)!;using var doc=JsonDocument.Parse(JsonSerializer.Serialize(state,ContractsJson.Options));Assert.Equal(enabled,doc.RootElement.GetProperty("preferences").GetProperty("hideActivationLineWhenIdle").GetBoolean());}
 [Fact] public void VisualPreferenceDoesNotRestartArmedDwell(){using var edge=new EdgeActivation(()=>IntPtr.Zero,()=>[]);var preferences=new Preferences();edge.ApplyPreferences(preferences);var timer=(DispatcherTimer)typeof(EdgeActivation).GetField("_dwellTimer",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(edge)!;timer.Start();preferences.HideActivationLineWhenIdle=true;edge.ApplyPreferences(preferences);Assert.True(timer.IsEnabled);}
}
