using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using FuRIA.Server.Relay;
using FuRIA.Server.State;

var builder = WebApplication.CreateBuilder(args);

int? envPort = int.TryParse(Environment.GetEnvironmentVariable("PORT"), out int parsedEnvPort)
    ? parsedEnvPort
    : null;
int port = envPort ?? builder.Configuration.GetValue<int?>("FuriaServer:Port") ?? 5180;
string serverName = builder.Configuration.GetValue<string>("FuriaServer:ServerName") ?? "FuRIA";
string dataFile = builder.Configuration.GetValue<string>("FuriaServer:DataFilePath") ?? "data/furia-server.json";
int maxHistory = builder.Configuration.GetValue<int?>("FuriaServer:MaxMessagesPerChannel") ?? 250;

if (!args.Any(a => a.StartsWith("--urls", StringComparison.OrdinalIgnoreCase))
    && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
}

builder.Services.AddSingleton(new ServerStateStore(dataFile, serverName, maxHistory));
builder.Services.AddSingleton<FuriaHubService>();

var app = builder.Build();

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(15)
});

app.MapGet("/", (FuriaHubService hub) => Results.Ok(new
{
    service = "Discord FuRIA Server",
    status = "ok",
    serverName = hub.ServerName,
    onlineCount = hub.OnlineCount
}));

app.MapGet("/api/health", (FuriaHubService hub) => Results.Ok(new
{
    status = "ok",
    serverName = hub.ServerName,
    onlineCount = hub.OnlineCount,
    utcTime = DateTimeOffset.UtcNow
}));

app.Map("/ws", async (HttpContext context, FuriaHubService hub, IHostApplicationLifetime lifetime) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsync("WebSocket connection required.");
        return;
    }

    using var webSocket = await context.WebSockets.AcceptWebSocketAsync();
    await hub.HandleConnectionAsync(webSocket, lifetime.ApplicationStopping);
});

app.Lifetime.ApplicationStarted.Register(() =>
{
    Console.ForegroundColor = ConsoleColor.Cyan;
    Console.WriteLine("==================================================");
    Console.WriteLine($"  Discord FuRIA Server - [{serverName}]");
    Console.WriteLine("==================================================");
    Console.ResetColor();
    Console.WriteLine($"  Localhost : ws://127.0.0.1:{port}/ws");

    foreach (var ip in GetLocalIPv4Addresses())
    {
        Console.WriteLine($"  Rede/LAN  : ws://{ip}:{port}/ws");
    }

    Console.WriteLine("  Health    : http://127.0.0.1:" + port + "/api/health");
    Console.WriteLine("  Voz       : Full-duplex simultânea (sem pausador)");
    Console.WriteLine("==================================================");
});

app.Run();

static IEnumerable<string> GetLocalIPv4Addresses()
{
    var results = new List<string>();
    try
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up)
                continue;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            foreach (var addr in ni.GetIPProperties().UnicastAddresses)
            {
                if (addr.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr.Address))
                {
                    results.Add(addr.Address.ToString());
                }
            }
        }
    }
    catch
    {
    }
    return results.Distinct();
}
