using System.Reflection;

namespace TerraformValidation.IntegrationTests.CrossFeature;

/// <summary>
/// A tiny <see cref="DispatchProxy"/>-based interceptor used to stand in for very large
/// third-party interfaces (the AWS SDK clients, StackExchange.Redis) in cross-feature
/// integration tests. Only the handful of members a test actually exercises need to be
/// handled; every other member returns the type's default value.
///
/// This keeps the tests deterministic (no network, no real AWS/Redis) while still driving the
/// real production service/handler code paths against the intercepted client.
/// </summary>
public class InterceptProxy : DispatchProxy
{
    private Func<MethodInfo, object?[]?, object?> _handler = (_, _) => null;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) return null;
        return _handler(targetMethod, args);
    }

    /// <summary>
    /// Creates a proxy for interface <typeparamref name="T"/>. The supplied handler receives the
    /// invoked method and its arguments and returns the value to hand back to the caller. Methods
    /// the handler does not care about should be routed through <see cref="Default"/>.
    /// </summary>
    public static T Create<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        object proxy = Create<T, InterceptProxy>()!;
        ((InterceptProxy)proxy)._handler = handler;
        return (T)proxy;
    }

    /// <summary>
    /// Returns a sensible default for a method's return type: a completed <c>Task</c> /
    /// <c>Task&lt;T&gt;</c> for asynchronous members (so awaiting never NREs) and the default
    /// value for synchronous members.
    /// </summary>
    public static object? Default(MethodInfo method)
    {
        var returnType = method.ReturnType;

        if (returnType == typeof(Task))
            return Task.CompletedTask;

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var resultType = returnType.GetGenericArguments()[0];
            var result = resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
            return typeof(Task).GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(resultType)
                .Invoke(null, new[] { result });
        }

        if (returnType == typeof(void))
            return null;

        return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
    }
}
