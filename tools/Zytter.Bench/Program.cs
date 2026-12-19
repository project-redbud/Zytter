using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Zytter.Bench;
using Zytter.Server.Auth;
using Zytter.Server.Features.Accounts;
using Zytter.Server.Features.Battle;
using Zytter.Server.Persistence;

BenchOptions options;
try
{
    options = BenchOptions.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine($"参数错误：{ex.Message}");
    Console.Error.WriteLine();
    Console.Error.WriteLine(BenchOptions.HelpText);
    return 1;
}

if (options.ShowHelp)
{
    Console.WriteLine(BenchOptions.HelpText);
    return 0;
}

try
{
    if (options.Fresh)
    {
        DeleteIfExists(options.DbPath);
        DeleteIfExists(options.DbPath + "-wal");
        DeleteIfExists(options.DbPath + "-shm");
    }

    string? dbDir = Path.GetDirectoryName(options.DbPath);
    if (!string.IsNullOrEmpty(dbDir)) Directory.CreateDirectory(dbDir);
    Directory.CreateDirectory(options.OutputDir);

    var config = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:zytter"] = $"Data Source={options.DbPath}",
            ["Server:Name"] = "AI 平衡性测试",
            ["Urls"] = "bench://local",
            ["Tokens:Secret"] = "zytter-bench-token-secret",
        })
        .Build();

    var services = new ServiceCollection();
    services.AddLogging(builder =>
    {
        builder.AddSimpleConsole(o =>
        {
            o.SingleLine = true;
            o.TimestampFormat = "HH:mm:ss ";
        });
        builder.SetMinimumLevel(options.Verbose ? LogLevel.Information : LogLevel.Warning);
    });
    services.AddDbContextFactory<AppDbContext>(o => o.UseSqlite($"Data Source={options.DbPath}"));
    services.AddSingleton<IConfiguration>(config);
    services.AddSingleton<TokenService>();
    services.AddSingleton<AccountService>();
    services.AddSingleton<MatchRecorder>();

    await using var provider = services.BuildServiceProvider();
    var dbFactory = provider.GetRequiredService<IDbContextFactory<AppDbContext>>();
    await using (var db = await dbFactory.CreateDbContextAsync())
        await db.Database.MigrateAsync();

    var runner = new BenchRunner(
        dbFactory,
        provider.GetRequiredService<AccountService>(),
        provider.GetRequiredService<MatchRecorder>(),
        provider.GetRequiredService<ILogger<BenchRunner>>(),
        options);

    return await runner.RunAsync();
}
catch (Exception ex)
{
    Console.Error.WriteLine($"执行失败：{ex.Message}");
    if (options.Verbose)
        Console.Error.WriteLine(ex);
    return 1;
}

static void DeleteIfExists(string path)
{
    if (File.Exists(path)) File.Delete(path);
}
