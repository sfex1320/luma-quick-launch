using System.Diagnostics;
using System.Text.Json;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;
public class ActionCustomizationTests
{
 private const string Json="""{"id":"a","name":"private","description":"","color":"mint","pinned":false,"customTargets":[{"id":"t","name":"file","path":"C:\\private.txt","kind":"file"}],"nodes":[{"id":"s","kind":"start","x":0,"y":0},{"id":"o","kind":"openFile","x":100,"y":0,"target":{"actionId":"a","targetId":"t"},"beforeDelayMs":800},{"id":"e","kind":"end","x":200,"y":0}],"edges":[{"id":"so","source":"s","target":"o"},{"id":"oe","source":"o","target":"e"}]}""";
 private sealed class Executor : IActionExecutor
 {
  public int Calls;public TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
  public Task<ActionOperationResult> ExecuteAsync(ActionNode n,ActionExecutionContext c,CancellationToken t){Interlocked.Increment(ref Calls);Assert.Single(c.Targets);Entered.TrySetResult();return Task.FromResult(new ActionOperationResult(true,true,"ok"));}
 }
 private static AppState State(){var s=TestStates.Empty();s.Actions=[JsonSerializer.Deserialize<ActionDefinition>(Json,ContractsJson.Options)!];return s;}
 [Fact] public async Task PrivateTargetsAndDelayExecuteWithoutLauncherProjects()
 {
  var state=State();Assert.Empty(StateValidator.Validate(state));Assert.Empty(ActionGraphValidator.Validate(state.Actions![0],state));
  var executor=new Executor();using var runner=new ActionRunner(()=>state,executor);var timer=Stopwatch.StartNew();var run=runner.Run("a");
  await executor.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));Assert.True(timer.ElapsedMilliseconds>=700);Assert.Equal("completed",(await ActionRunnerTests.Finished(runner,run.RunId)).Status);Assert.Empty(state.Projects);
 }
 [Theory][InlineData(false)][InlineData(true)] public async Task DelayCannotLaunchAfterCancellationOrPrivateTargetRebinding(bool rebind)
 {
  var state=State();var executor=new Executor();using var runner=new ActionRunner(()=>state,executor);var run=runner.Run("a");
  for(int i=0;i<100&&runner.GetRun(run.RunId)!.Nodes.First(n=>n.NodeId=="o").Status!="running";i++)await Task.Delay(10);
  if(rebind)state.Actions![0]=JsonSerializer.Deserialize<ActionDefinition>(Json.Replace("private.txt","changed.txt"),ContractsJson.Options)!;else runner.Cancel(run.RunId);
  var end=await ActionRunnerTests.Finished(runner,run.RunId);Assert.NotEqual("completed",end.Status);Assert.Equal(0,executor.Calls);
 }
 [Theory][InlineData("\"beforeDelayMs\":800","\"beforeDelayMs\":99")][InlineData("\"actionId\":\"a\"","\"actionId\":\"other\"")]
 public void RejectsMalformedPrivateConfiguration(string from,string to){var g=JsonSerializer.Deserialize<ActionDefinition>(Json.Replace(from,to),ContractsJson.Options)!;Assert.NotEmpty(ActionGraphValidator.Validate(g));}
 [Theory][InlineData(4097)][InlineData(4096)]public void CustomPathWireLimitsMatchRenderer(int count){var state=State();state.Actions![0].CustomTargets![0].Path="C:\\"+new string('a',count-3);Assert.Equal(count>4096,StateValidator.Validate(state).Count>0);}
 [Theory][InlineData("C:\\file\r\n.txt")][InlineData("C:\\file\0.txt")]public void RejectsCustomPathControlCharacters(string path){var state=State();state.Actions![0].CustomTargets![0].Path=path;Assert.NotEmpty(StateValidator.Validate(state));}
}
