using System.IO.Compression;
using System.Net;
using HnHiring.Web.Data;
using HnHiring.Web.Options;
using HnHiring.Web.Services;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Options;
using Sentry;

var isCli = CliRunner.IsCliCommand(args);

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseSentry();

builder.Services.Configure<HnHiringOptions>(
    builder.Configuration.GetSection(HnHiringOptions.SectionName));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<SqliteConnectionFactory>();
builder.Services.AddSingleton<HiringRepository>();
builder.Services.AddSingleton<ThreadCacheService>();
builder.Services.AddSingleton<ThreadSyncService>();

builder.Services.AddHttpClient<IAlgoliaClient, AlgoliaClient>((sp, client) =>
{
    var opts = sp.GetRequiredService<IOptions<HnHiringOptions>>().Value;
    client.BaseAddress = new Uri(opts.AlgoliaApiBaseUrl);
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("HnHiringViewer/1.0");
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AutomaticDecompression = DecompressionMethods.All
});

if (!isCli)
{
    builder.Services.AddHostedService<ThreadSyncBackgroundService>();

    builder.Services.AddResponseCompression(options =>
    {
        options.EnableForHttps = true;
        options.Providers.Add<BrotliCompressionProvider>();
        options.Providers.Add<GzipCompressionProvider>();
    });
    builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
    builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

    builder.Services.AddRazorPages(options =>
    {
        options.Conventions.AddPageRoute("/Index", "{year:int}/{month:int}");
        options.Conventions.AddPageRoute("/Index", "{threadId:long}");
    });
}

var app = builder.Build();

if (isCli)
{
    try
    {
        var exitCode = await CliRunner.RunAsync(args, app.Services);
        Environment.ExitCode = exitCode;
    }
    catch (Exception ex)
    {
        SentrySdk.CaptureException(ex);
        Console.Error.WriteLine(ex);
        Environment.ExitCode = 1;
    }
    finally
    {
        await SentrySdk.FlushAsync(TimeSpan.FromSeconds(2));
    }
    return;
}

// Ensure SQLite schema and WAL pragmas are initialized before serving traffic.
var dbFactory = app.Services.GetRequiredService<SqliteConnectionFactory>();
await dbFactory.InitializeAsync();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseResponseCompression();
app.UseRouting();
app.MapStaticAssets();
app.MapRazorPages().WithStaticAssets();

app.Run();

public partial class Program;
