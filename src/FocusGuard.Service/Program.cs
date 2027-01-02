using FocusGuard.Core;
using FocusGuard.Service;

// FocusGuard.Service.exe runs as one of two Windows services that watch each other:
//   --role enforcer  closes blocked apps and answers the tray app (service "FocusGuard")
//   --role guard     only restarts the enforcer if it stops (service "FocusGuardGuard")
// It also has admin commands used by the installers:
//   FocusGuard.Service.exe set-pin <new> [current]
//   FocusGuard.Service.exe init-config
//   FocusGuard.Service.exe clear-app-rules        (as administrator: takes the list of apps not to open out of Windows)
//   FocusGuard.Service.exe remove-website-rules   (for uninstalling: also lets stopped apps start with the PC again)
// one that Firefox starts, as the person using it, to ask about websites (see FirefoxLink):
//   FocusGuard.Service.exe <path of firefox-link.json> <extension id>
// and one the updater starts from the downloaded copy of a new version:
//   FocusGuard.Service.exe apply-update <new files folder> <install folder>

if (args.Length > 0 && args[0] == SelfCheckService.WaitArgument && OperatingSystem.IsWindows())
    return SelfCheckService.Wait();
if (FirefoxLink.IsStart(args) && OperatingSystem.IsWindows())
    return FirefoxLinkProgram.Run();
if (args.Length > 0 && args[0] != "--role" && OperatingSystem.IsWindows()) Store.OpenLocked = RegistryAccess.OpenFileForBackup;
if (args.Length > 0 && args[0] == "set-pin")
    return CliCommands.SetPin(args.Skip(1).ToArray());
if (args.Length > 0 && args[0] == "init-config")
    return CliCommands.InitConfig();
if (args.Length > 0 && args[0] == "configure")
    return CliCommands.Configure(args.Skip(1).ToArray());
if (args.Length > 0 && args[0] == "verify-pin")
    return CliCommands.VerifyPin(args.Skip(1).ToArray());
if (args.Length > 0 && args[0] == "watch-setup" && OperatingSystem.IsWindows())
    return SetupWatch.Run(args.Skip(1).ToArray());
if (args.Length > 0 && args[0] == "check-app" && OperatingSystem.IsWindows())
    return CliCommands.CheckApp(args.Skip(1).ToArray());
if (args.Length > 0 && args[0] == "why-stopped" && OperatingSystem.IsWindows())
    return CliCommands.WhyStopped();
if (args.Length > 0 && args[0] == "check-webview" && OperatingSystem.IsWindows())
    return CliCommands.CheckWebView(args.Skip(1).ToArray());
if (args.Length > 0 && args[0] == "check-process" && OperatingSystem.IsWindows())
    return CliCommands.CheckProcess(args.Skip(1).ToArray());
if (args.Length > 0 && args[0] == "remove-website-rules" && OperatingSystem.IsWindows())
    return CliCommands.RemoveWebsiteRules();
if (args.Length > 0 && args[0] == "clear-app-rules" && OperatingSystem.IsWindows())
    return CliCommands.ClearAppRules(args.Skip(1).ToArray());
if (args.Length > 0 && args[0] == "health-check" && OperatingSystem.IsWindows())
    return HealthTask.Run();
if (args.Length > 0 && args[0] == "startup-check" && OperatingSystem.IsWindows())
    return StartupCheck.Run();
if (args.Length > 0 && args[0] == "apply-update")
    return UpdateApplier.Run(args.Skip(1).ToArray());

var role = ServiceRoles.Parse(args);
#if DEBUG
// For a test of what a parent hears when the main service can't start. Not in released versions.
if (role.IsEnforcer && Environment.GetEnvironmentVariable("FOCUSGUARD_TEST_NO_START") is { Length: > 0 } flag && File.Exists(flag))
{
    if (File.ReadAllText(flag).Trim() == "hang") Thread.Sleep(TimeSpan.FromSeconds(90)); // Started, but never ready.
    return 1;
}
#endif

Words.WriteEnglish();
// Without the usual defaults, which read settings from the PC's environment variables: nothing outside FocusGuard should
// decide how it runs. SafeEventLog sets up the logging.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, ContentRootPath = AppContext.BaseDirectory });
builder.Services.AddWindowsService(options => options.ServiceName = role.ServiceName);
if (OperatingSystem.IsWindows() && Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
    builder.Services.AddSingleton<IHostLifetime, ShutdownAwareLifetime>(); // In place of the one just added.
SafeEventLog.Use(builder.Logging);
builder.Services.AddSingleton(role);
builder.Services.AddSingleton(new Store(Store.DefaultDirectory));
builder.Services.AddSingleton<LimiterRuntime>();
builder.Services.AddHostedService<Watchdog>();

if (!role.IsEnforcer)
{
    builder.Services.AddSingleton<BackupAlertService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<BackupAlertService>());
    if (OperatingSystem.IsWindows()) builder.Services.AddHostedService<OwnProgramRulesStandIn>();
}

if (role.IsEnforcer)
{
    builder.Services.AddHostedService<ProcessEnforcer>();
    builder.Services.AddSingleton<PipeServer>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<PipeServer>());
    builder.Services.AddHostedService<PhoneLinkService>();
    builder.Services.AddHostedService<BrowserPolicyService>();
    if (OperatingSystem.IsWindows()) builder.Services.AddHostedService<SiteListService>();
    builder.Services.AddHostedService<SiteLookService>();
    builder.Services.AddHostedService<SiteLookUpService>();
    if (OperatingSystem.IsWindows()) builder.Services.AddHostedService<StartupAppsService>();
    builder.Services.AddSingleton<RefusedApps>();
    if (OperatingSystem.IsWindows())
    {
        builder.Services.AddSingleton<AppRulesService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<AppRulesService>());
    }
    if (OperatingSystem.IsWindows()) builder.Services.AddHostedService<PcHoursService>();
    if (OperatingSystem.IsWindows()) builder.Services.AddHostedService<SignInService>();
    if (OperatingSystem.IsWindows()) builder.Services.AddHostedService<ParentAccountService>();
    if (OperatingSystem.IsWindows()) builder.Services.AddHostedService<AntivirusService>();
    builder.Services.AddHostedService<InstalledAppsScanner>();
    builder.Services.AddHostedService<ClockSync>();
    builder.Services.AddHostedService<LearningService>();
    if (OperatingSystem.IsWindows()) builder.Services.AddHostedService<ProgramFolderGuard>();
    builder.Services.AddSingleton<UpdateService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<UpdateService>());
    if (OperatingSystem.IsWindows())
    {
        builder.Services.AddSingleton<SelfCheckService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<SelfCheckService>());
    }
}

builder.Build().Run();
return 0;
