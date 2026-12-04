using System.Reflection;
using System.Runtime.CompilerServices;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class ExecBoundaryTests
{
    [Fact]
    public void ExecTypes_DoNotDependOnTaskOrDispatchLifecycle()
    {
        Assembly assembly = typeof(PathExecutionController).Assembly;
        Type[] execTypes =
        {
            typeof(PathExecutionController),
            typeof(PathExecutionState),
            assembly.GetType(
                "RobotSim.Core.Simulation.ManualRunScanner",
                throwOnError: true)!,
        };

        foreach (Type execType in execTypes)
        {
            AssertNoForbiddenTypes(execType.BaseType);
            foreach (Type interfaceType in execType.GetInterfaces())
            {
                AssertNoForbiddenTypes(interfaceType);
            }

            foreach (FieldInfo field in execType.GetFields(
                         BindingFlags.Instance |
                         BindingFlags.Static |
                         BindingFlags.Public |
                         BindingFlags.NonPublic |
                         BindingFlags.DeclaredOnly))
            {
                AssertNoForbiddenTypes(field.FieldType);
            }

            foreach (PropertyInfo property in execType.GetProperties(
                         BindingFlags.Instance |
                         BindingFlags.Static |
                         BindingFlags.Public |
                         BindingFlags.NonPublic |
                         BindingFlags.DeclaredOnly))
            {
                AssertNoForbiddenTypes(property.PropertyType);
            }

            foreach (MethodBase method in execType.GetMethods(
                         BindingFlags.Instance |
                         BindingFlags.Static |
                         BindingFlags.Public |
                         BindingFlags.NonPublic |
                         BindingFlags.DeclaredOnly).Cast<MethodBase>()
                     .Concat(execType.GetConstructors(
                         BindingFlags.Instance |
                         BindingFlags.Static |
                         BindingFlags.Public |
                         BindingFlags.NonPublic)))
            {
                AssertNoForbiddenTypes(method is MethodInfo methodInfo
                    ? methodInfo.ReturnType
                    : typeof(void));
                foreach (ParameterInfo parameter in method.GetParameters())
                {
                    AssertNoForbiddenTypes(parameter.ParameterType);
                }
            }
        }

        string testDirectory = Path.GetDirectoryName(ThisFile())!;
        string sourceDirectory = Path.GetFullPath(
            Path.Combine(testDirectory, "..", "..", "src", "RobotSim.Core", "Simulation"));
        string[] sourceFiles =
        {
            Path.Combine(sourceDirectory, "PathExecutionController.cs"),
            Path.Combine(sourceDirectory, "PathExecutionState.cs"),
            Path.Combine(sourceDirectory, "ManualRunScanner.cs"),
        };
        string[] forbiddenTokens =
        {
            "RobotSim.Core.Tasks",
            "RobotSim.Core.Dispatch",
            "SortingTask",
            "SortingDispatcher",
            "TaskState",
        };

        foreach (string sourceFile in sourceFiles)
        {
            Assert.True(
                File.Exists(sourceFile),
                $"EXEC boundary source is missing: {sourceFile}");
            string source = File.ReadAllText(sourceFile);
            foreach (string token in forbiddenTokens)
            {
                Assert.DoesNotContain(token, source, StringComparison.Ordinal);
            }
        }
    }

    private static void AssertNoForbiddenTypes(Type? type)
    {
        if (type is null)
        {
            return;
        }

        if (type.IsArray)
        {
            AssertNoForbiddenTypes(type.GetElementType());
            return;
        }

        if (type.IsByRef || type.IsPointer)
        {
            AssertNoForbiddenTypes(type.GetElementType());
            return;
        }

        Type? nullableType = Nullable.GetUnderlyingType(type);
        if (nullableType is not null)
        {
            AssertNoForbiddenTypes(nullableType);
            return;
        }

        string? namespaceName = type.Namespace;
        Assert.False(
            namespaceName is "RobotSim.Core.Tasks" or "RobotSim.Core.Dispatch",
            $"EXEC type must not depend on {namespaceName}: {type.FullName}");

        if (!type.IsGenericType)
        {
            return;
        }

        foreach (Type argument in type.GetGenericArguments())
        {
            AssertNoForbiddenTypes(argument);
        }
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
