using System.Reflection;
using System.Runtime.CompilerServices;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class SortingScenarioHostBoundaryTests
{
    [Fact]
    public void SimulationHostPublicSurface_HidesArbitraryFleetCallbacks()
    {
        MethodInfo[] callbacks = typeof(SimulationHost)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Where(method => method.DeclaringType == typeof(SimulationHost))
            .Where(method => method.GetParameters().Any(parameter =>
                parameter.ParameterType == typeof(Action<FleetSimulation>) ||
                parameter.ParameterType.IsGenericType &&
                parameter.ParameterType.GetGenericTypeDefinition() ==
                    typeof(Func<,>)))
            .ToArray();

        Assert.Empty(callbacks);
    }

    [Fact]
    public void FaultReplayContextQuery_UsesOwnerThreadCommandBoundary()
    {
        string sourcePath = SourcePath("Simulation", "SortingScenarioHost.cs");
        string commandSourcePath = SourcePath(
            "Simulation",
            "SortingScenarioCommands.cs");

        Assert.True(
            File.Exists(sourcePath),
            $"Scenario host source is missing: {sourcePath}");
        string source = File.ReadAllText(sourcePath);
        string commandSource = File.ReadAllText(commandSourcePath);

        Assert.Contains(
            "Submit(new CreateFaultReplayContextCommand()).Task;",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "scenario.CreateFaultReplayContext();",
            commandSource,
            StringComparison.Ordinal);
    }

    [Fact]
    public void FaultReplayContextQuery_DoesNotBlockUiThread()
    {
        string hostSource = File.ReadAllText(
            SourcePath("Simulation", "SortingScenarioHost.cs"));
        string commandSource = File.ReadAllText(
            SourcePath("Simulation", "SortingScenarioCommands.cs"));
        string formSource = File.ReadAllText(
            SourcePath("Forms", "MainForm.cs"));

        Assert.Contains(
            "Task<SimulationFaultReplayContext> CreateFaultReplayContextAsync()",
            hostSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "Submit(new CreateFaultReplayContextCommand()).Task;",
            hostSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "scenario.CreateFaultReplayContext();",
            commandSource,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Invoke(scenario => scenario.CreateFaultReplayContext());",
            hostSource,
            StringComparison.Ordinal);
        Assert.Equal(
            2,
            CountOccurrences(
                formSource,
                "await _host.CreateFaultReplayContextAsync()"));
    }

    [Fact]
    public void StepObserver_PassesActualBatchDeltaToBusinessDispatch()
    {
        string hostSource = File.ReadAllText(
            SourcePath("Simulation", "SortingScenarioHost.cs"));
        string scenarioSource = File.ReadAllText(Path.GetFullPath(
            Path.Combine(
                Path.GetDirectoryName(ThisFile())!,
                "..",
                "..",
                "src",
                "RobotSim.Core",
                "Simulation",
                "SortingScenario.cs")));

        Assert.Contains(
            "_scenario.AdvanceBusiness(",
            hostSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "report.DeltaSeconds",
            hostSource,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "_scenario.AdvanceBusiness(report.Snapshot);",
            hostSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "_dispatcher.Step(",
            scenarioSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "deltaSeconds,",
            scenarioSource,
            StringComparison.Ordinal);
    }

    private static string SourcePath(params string[] relativeSegments)
    {
        string testDirectory = Path.GetDirectoryName(ThisFile())!;
        return Path.GetFullPath(Path.Combine(
            new[] { testDirectory, "..", "..", "src", "RobotSim.WinForms" }
                .Concat(relativeSegments)
                .ToArray()));
    }

    private static int CountOccurrences(string source, string token)
    {
        int count = 0;
        int index = 0;
        while ((index = source.IndexOf(
                   token,
                   index,
                   StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += token.Length;
        }

        return count;
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
