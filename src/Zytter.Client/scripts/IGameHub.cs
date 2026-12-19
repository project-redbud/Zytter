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
        _connection.InvokeCoreAsync(method, args);

    public Task<T> InvokeAsync<T>(string method, params object?[] args) =>
        _connection.InvokeCoreAsync<T>(method, args);

    public Task<object?> InvokeCoreAsync(string method, Type returnType, object?[] args, CancellationToken cancellationToken) =>
        _connection.InvokeCoreAsync(method, returnType, args, cancellationToken);
}
