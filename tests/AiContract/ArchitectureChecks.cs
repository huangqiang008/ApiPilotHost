using Microsoft.AspNetCore.Mvc;
using System.Reflection;

internal static class ArchitectureChecks
{
    internal static void Run(TestPilotStore store)
    {
        var assembly = typeof(ApiControllerBase).Assembly;
        var controllers = assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.IsAssignableTo(typeof(ControllerBase))).ToArray();
        Type[] expected = [typeof(ProjectController), typeof(EnvironmentController), typeof(PlanController),
            typeof(ExecutionController), typeof(PreparationController), typeof(ResultController),
            typeof(CleanupController), typeof(McpController), typeof(McpConfigurationController), typeof(AccessController)];
        if (expected.Except(controllers).Any()) throw new Exception("缺少独立的 API 控制器");

        using var host = ControllerFixture.Create(store);
        using var first = host.Services.CreateScope();
        using var second = host.Services.CreateScope();
        foreach (var controller in controllers)
        {
            foreach (var parameter in controller.GetConstructors().Single().GetParameters())
            {
                var type = parameter.ParameterType;
                if (type == typeof(IServiceProvider) || type == typeof(TestPilotStore) ||
                    type.Namespace?.StartsWith("TestPilot.Api.Repositories", StringComparison.Ordinal) == true)
                    throw new Exception($"{controller.Name} 直接依赖了存储或服务容器");
            }

            foreach (var action in controller.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public))
            {
                foreach (var parameter in action.GetParameters().Where(p => p.IsDefined(typeof(FromBodyAttribute))))
                {
                    if (parameter.ParameterType.Namespace?.StartsWith("TestPilot.Api.Models", StringComparison.Ordinal) == true)
                        throw new Exception($"{controller.Name}.{action.Name} 直接绑定了业务模型");
                }
            }

            ActivatorUtilities.CreateInstance(first.ServiceProvider, controller);
        }

        var a = first.ServiceProvider;
        var b = second.ServiceProvider;
        if (ReferenceEquals(a.GetRequiredService<IPlanService>(), b.GetRequiredService<IPlanService>()) ||
            ReferenceEquals(a.GetRequiredService<IPlanningRepository>(), b.GetRequiredService<IPlanningRepository>()))
            throw new Exception("计划服务和仓储应使用请求作用域");
        if (!ReferenceEquals(a.GetRequiredService<TestPilotExecutions>(), b.GetRequiredService<TestPilotExecutions>()) ||
            !ReferenceEquals(a.GetRequiredService<TestPilotScans>(), b.GetRequiredService<TestPilotScans>()))
            throw new Exception("任务和预览需要跨请求共享");
        Console.WriteLine($"PASS: {controllers.Length} independent controllers, request models and DI lifetimes.");
    }
}
