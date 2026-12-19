using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace Zytter.Client;

/// <summary>
/// 客户端使用的大厅/对局/聊天连接抽象：在线模式为 SignalR HubConnection 包装，
/// 离线模式为进程内的 <see cref="OfflineHub"/>（直接驱动 Core 引擎与 AI），界面层无需区分两种模式。
/// 方法签名与 HubConnection 的常用调用形式保持一致。
/// </summary>
public interface IGameHub
{
    HubConnectionState State { get; }

    event Func<Exception?, Task>? Closed;

    IDisposable On<T>(string methodName, Func<T, Task> handler);

    Task StartAsync();

    Task DisposeAsync();

    Task InvokeAsync(string method, params object?[] args);

    Task<T> InvokeAsync<T>(string method, params object?[] args);

    Task<object?> InvokeCoreAsync(string method, Type returnType, object?[] args, CancellationToken cancellationToken);
}

/// <summary>在线模式的 SignalR 连接包装。</summary>
public sealed class SignalRGameHub : IGameHub
{
    private readonly HubConnection _connection;

    public SignalRGameHub(HubConnection connection) => _connection = connection;

    public HubConnectionState State => _connection.State;

    public event Func<Exception?, Task>? Closed
    {
        add => _connection.Closed += value;
        remove => _connection.Closed -= value;
    }

    public IDisposable On<T>(string methodName, Func<T, Task> handler) =>
        _connection.On(methodName, handler);

    public Task StartAsync() => _connection.StartAsync();

    public Task DisposeAsync() => _connection.DisposeAsync().AsTask();

    // 注意：HubConnection 的 params 重载在传入 object?[] 时会被绑定成「单个数组参数」，
    // 导致服务端收到参数个数不符（"Failed to invoke '...' due to an error on the server."）。
    // 统一使用显式 args 数组重载。
    public Task InvokeAsync(string method, params object?[] args) =>
        CleanAsync(_connection.InvokeCoreAsync(method, args));

    public Task<T> InvokeAsync<T>(string method, params object?[] args) =>
        CleanAsync(_connection.InvokeCoreAsync<T>(method, args));

    public Task<object?> InvokeCoreAsync(string method, Type returnType, object?[] args, CancellationToken cancellationToken) =>
        CleanAsync(_connection.InvokeCoreAsync(method, returnType, args, cancellationToken));

    // ==================== 错误消息清理 ====================
    // SignalR 服务端会把 HubException 业务提示包成
    // "An unexpected error occurred invoking 'X' on the server. HubException: 中文提示"。
    // 客户端统一剥掉外壳，只保留业务可读文案（离线 HubException 无外壳则原样保留）。
    private static async Task<T> CleanAsync<T>(Task<T> task)
    {
        try
        {
            return await task;
        }
        catch (HubException ex)
        {
            string cleaned = CleanHubMessage(ex.Message);
            if (cleaned == ex.Message) throw;
            throw new HubException(cleaned);
        }
    }

    private static async Task CleanAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (HubException ex)
        {
            string cleaned = CleanHubMessage(ex.Message);
            if (cleaned == ex.Message) throw;
            throw new HubException(cleaned);
        }
    }

    /// <summary>剥离 SignalR 英文异常外壳，返回中文业务提示。</summary>
    public static string CleanHubMessage(string message)
    {
        if (string.IsNullOrEmpty(message)) return message;

        const string hubPrefix = "HubException: ";
        int hubIdx = message.IndexOf(hubPrefix, StringComparison.Ordinal);
        if (hubIdx >= 0)
        {
            string inner = message[(hubIdx + hubPrefix.Length)..].Trim();
            if (inner.Length > 0) return inner;
        }

        const string failedPrefix = "Failed to invoke '";
        if (message.StartsWith(failedPrefix, StringComparison.Ordinal))
        {
            const string suffix = " due to an error on the server.";
            int s = message.IndexOf(suffix, StringComparison.Ordinal);
            if (s >= 0)
            {
                string rest = message[(s + suffix.Length)..].Trim();
                if (rest.Length > 0)
                {
                    int secondHub = rest.IndexOf(hubPrefix, StringComparison.Ordinal);
                    return secondHub >= 0 ? rest[(secondHub + hubPrefix.Length)..].Trim() : rest;
                }
            }
        }

        return message;
    }
}
