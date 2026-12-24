using System.Text.Json;
using FocusGuard.Core;
using FocusGuard.Service;
using Microsoft.Extensions.DependencyInjection;

// A pretend child's PC: the service's own command handling and phone link, with made-up apps.
//   FOCUSGUARD_RELAY=http://localhost:8080/api/relay.php FOCUSGUARD_APP=http://localhost:8080/app/ dotnet run --project tools/FakePc -- <data folder>
// Type one IPC request a line, as JSON (the PIN is 1234), e.g. {"command":"pairPhone","pin":"1234"}. The answer is one line of JSON.

var store = new Store(args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "focusguard-fake-pc"));
if (!File.Exists(store.ConfigPath))
    store.SaveConfig(DefaultConfig.Create() with { ParentPin = PinHasher.Create("1234"), EnforcedUsers = new() { "Sam" }, Enabled = true });

var builder = Host.CreateApplicationBuilder();
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
builder.Services.AddSingleton(ServiceRoles.Parse(new[] { "--role", "enforcer" }));
builder.Services.AddSingleton(store);
builder.Services.AddSingleton<LimiterRuntime>();
builder.Services.AddSingleton<UpdateService>();
builder.Services.AddSingleton<PipeServer>();
builder.Services.AddHostedService<PhoneLinkService>();
using var host = builder.Build();
var runtime = host.Services.GetRequiredService<LimiterRuntime>();
runtime.AddInstalledApps(new[]
{
    new InstalledApp(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google Chrome"),
    new InstalledApp(@"C:\XboxGames\Minecraft\Minecraft.Windows.exe", "Minecraft"),
    new InstalledApp(@"C:\Program Files (x86)\Steam\steam.exe", "Steam"),
    new InstalledApp(@"C:\Users\Sam\AppData\Local\Roblox\RobloxPlayerBeta.exe", "Roblox"),
    new InstalledApp(@"C:\Users\Sam\AppData\Local\Discord\Discord.exe", "Discord"),
    new InstalledApp(@"C:\Program Files\Microsoft Office\WINWORD.EXE", "Microsoft Word"),
    new InstalledApp(@"C:\Program Files\Audacity\audacity.exe", "Audacity"),
    new InstalledApp(@"C:\Program Files\paint.net\paintdotnet.exe", "paint.net"),
});
runtime.AutoSortKnownApps();
await host.StartAsync();
// On a real PC the enforcer does this: it notices changes made to the settings files from outside.
using var watch = new Timer(_ => runtime.ReloadIfChanged(), null, 1000, 1000);

var commands = host.Services.GetRequiredService<PipeServer>();
while (Console.ReadLine() is { } line)
{
    var request = Ipc.Deserialize<IpcRequest>(line)!;
    // On a real PC only the tray may say which websites are open.
    if (request.Command == IpcCommands.SitesOpen) runtime.SitesOpen(request.Sites!, Array.Empty<string>(), DateTimeOffset.Now);
    // Pausing changes Windows' services, which aren't here.
    if (request.Command == IpcCommands.Maintenance && !OperatingSystem.IsWindows())
    {
        runtime.UpdateState(s => s with { MaintenanceUntil = DateTimeOffset.Now.AddMinutes(request.Minutes) });
        request = new IpcRequest { Command = IpcCommands.Status };
    }
    var response = await commands.AnswerAsync(request, CancellationToken.None);
    Console.WriteLine("> " + JsonSerializer.Serialize(response, PhoneSnapshots.Json));
}
await host.StopAsync();
