using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>Commands the installer runs as an administrator, before the services start.</summary>
public static class CliCommands
{
    /// <summary>"-" means read the value from standard input, so a PIN doesn't show up in the list of running programs.</summary>
    private static string? Secret(string? value) => value == "-" ? ReadSecret() : value;

    /// <summary>
    /// A line from standard input. Setup puts an invisible mark (U+FEFF) before it on a PC where Windows is set to use UTF-8
    /// for every language, and that isn't part of the PIN.
    /// </summary>
    internal static string? ReadSecret() => Console.In.ReadLine()?.TrimStart('\uFEFF').Trim();

    /// <summary>set-pin &lt;new&gt; [current]. The current PIN is required once one exists.</summary>
    public static int SetPin(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("Usage: FocusGuard.Service.exe set-pin <new PIN> [current PIN]");
            return 2;
        }
        var store = new Store(Store.DefaultDirectory);
        if (CannotRead(store)) return 3;
        var config = store.LoadConfig();
        // The protected copy wins: deleting the settings files doesn't make the PIN go away.
        var kept = OperatingSystem.IsWindows() ? ConfigVault.Load() : null;
        if (kept?.ParentPin is not null) config = kept;
        if (config.ParentPin is not null && (args.Length < 2 || !VerifySlowly(args[1], config.ParentPin)))
        {
            Console.Error.WriteLine("A PIN is already set. Give the current PIN as the second argument.");
            return 3;
        }
        try
        {
            config = config with { ParentPin = PinHasher.Create(args[0]) };
            store.SaveConfig(config);
            if (OperatingSystem.IsWindows()) ConfigVault.Save(config, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
            Console.WriteLine("Parent PIN set.");
            return 0;
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    /// <summary>Settings that are there but can't be read may have a parent PIN, so they are never taken for "none yet".</summary>
    private static bool CannotRead(Store store)
    {
        if (!(File.Exists(store.ConfigPath) && store.TryLoad<LimiterConfig>(store.ConfigPath).Value is null) &&
            !(OperatingSystem.IsWindows() && ConfigVault.Unreadable())) return false;
        Console.Error.WriteLine("FocusCollie already has settings here, and they can't be read.");
        return true;
    }

    /// <summary>Writes the default config if there is none yet.</summary>
    public static int InitConfig()
    {
        var store = new Store(Store.DefaultDirectory);
        if (File.Exists(store.ConfigPath))
        {
            Console.WriteLine($"Config already exists at {store.ConfigPath}");
            return 0;
        }
        store.SaveConfig(DefaultConfig.Create());
        Console.WriteLine($"Default config written to {store.ConfigPath}");
        return 0;
    }

    /// <summary>
    /// configure --pin &lt;pin&gt; [--user &lt;name&gt;] [--email &lt;address&gt;] [--learn | --enabled] [--send-unknown yes|no] [--harden].
    /// Used by Setup on a fresh install: writes new settings with the PIN, the child's account and the chosen options. --learn
    /// starts learning mode; --enabled skips it and starts blocking once the running programs have been checked. Refuses when a PIN is already set,
    /// so it can't be used to get round a forgotten (or unknown) PIN.
    /// </summary>
    public static int Configure(string[] args)
    {
        string? Value(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var pin = Secret(Value("--pin"));
        if (pin is null)
        {
            Console.Error.WriteLine("Usage: FocusGuard.Service.exe configure --pin <PIN> [--user <name>] [--email <address>] [--learn | --enabled] [--send-unknown yes|no] [--harden]");
            return 2;
        }
        var store = new Store(Store.DefaultDirectory);
        if (CannotRead(store)) return 3;
        if (store.TryLoad<LimiterConfig>(store.ConfigPath).Value?.ParentPin is not null ||
            (OperatingSystem.IsWindows() && ConfigVault.Load()?.ParentPin is not null))
        {
            Console.Error.WriteLine("FocusCollie already has settings with a parent PIN. Use set-pin with the current PIN instead.");
            return 3;
        }
        try
        {
            var user = Value("--user");
            var email = Value("--email")?.Trim();
            if (email is { Length: > 0 } && !ParentEmail.LooksValid(email)) throw new ArgumentException("That email address doesn't look right.");
            var config = DefaultConfig.Create() with
            {
                ParentPin = PinHasher.Create(pin),
                EnforcedUsers = string.IsNullOrWhiteSpace(user) ? new List<string>() : new List<string> { user.Trim() },
                Enabled = args.Contains("--enabled"),
                CheckFirst = args.Contains("--enabled"),
                SendUnknown = Value("--send-unknown") switch { "yes" => true, "no" => false, _ => null },
                SendUnknownFrom = Value("--send-unknown") == "yes" ? DateTimeOffset.Now + UnknownPrograms.Grace : null,
                SendSoon = Value("--send-unknown") == "yes",
                SendSites = Value("--send-sites") switch { "yes" => true, "no" => false, _ => null },
                HardenServices = args.Contains("--harden"),
                ParentEmail = string.IsNullOrEmpty(email) ? null : email,
            };
            if (args.Contains("--learn")) config = Learning.Fresh(config with { CheckFirst = false }, DateTimeOffset.Now);
            store.SaveConfig(config);
            return 0;
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    /// <summary>
    /// clear-app-rules: takes FocusGuard's list of apps not to open out of Windows, by hand. For a PC where FocusGuard
    /// doesn't answer. A running FocusGuard with the setting on writes its list again when it next closes a blocked app.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static int ClearAppRules(string[] args)
    {
        var (ok, said) = ClearAppRulesNow();
        if (args.Length == 2 && args[0] == "--result")
        {
            try { File.WriteAllText(args[1], $"{(ok ? 0 : 1)}\n{said}"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        (ok ? Console.Out : Console.Error).WriteLine(said);
        return ok ? 0 : 1;
    }

    /// <summary>
    /// Windows shows that list only to itself, so an administrator's call is handed to a task that runs once as Windows.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static (bool Ok, string Said) ClearAppRulesNow()
    {
        using (var me = System.Security.Principal.WindowsIdentity.GetCurrent())
            if (!me.IsSystem) return ClearAppRulesAsWindows();
        try
        {
            var was = AppRulesWindows.Remove();
            try { File.Delete(Path.Combine(Store.DefaultDirectory, "app-rules.json")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return (true, was ? "FocusCollie's list of apps not to open has been taken out of Windows." : "Windows had no list of FocusCollie's.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static (bool Ok, string Said) ClearAppRulesAsWindows()
    {
        const string task = "FocusGuard Clear App Rules";
        const int createOrUpdate = 6, asServiceAccount = 5;
        var result = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", $"focusguard-clear-{Guid.NewGuid():N}.txt");
        var program = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "FocusGuard.Service.exe");
        static string X(string text) => System.Security.SecurityElement.Escape(text)!;
        // Asked of the Task Scheduler directly, without starting another program. It runs on battery too.
        var xml = $"""
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Takes FocusGuard's list of apps not to open out of Windows, once.</Description></RegistrationInfo>
              <Principals><Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <ExecutionTimeLimit>PT2M</ExecutionTimeLimit>
                <Enabled>true</Enabled>
              </Settings>
              <Actions Context="Author"><Exec><Command>{X(program)}</Command><Arguments>clear-app-rules --result "{X(result)}"</Arguments></Exec></Actions>
            </Task>
            """;
        dynamic? folder = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("The Task Scheduler isn't there.");
            dynamic service = Activator.CreateInstance(type)!;
            service.Connect();
            folder = service.GetFolder("\\");
            dynamic registered = folder.RegisterTask(task, xml, createOrUpdate, "SYSTEM", null, asServiceAccount, null);
            registered.Run(null);
            for (var waited = 0; waited < 100 && !File.Exists(result); waited++) Thread.Sleep(250); // Under Setup's own half minute.
            Thread.Sleep(250); // Let the writer finish.
            var lines = File.Exists(result) ? File.ReadAllLines(result) : Array.Empty<string>();
            return lines.Length < 2 ? (false, "Windows didn't run the task that clears the list.") : (lines[0] == "0", lines[1]);
        }
        catch (UnauthorizedAccessException) { return (false, "This needs an administrator: open Terminal (Admin) and run it again."); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return (false, ex.Message);
        }
        finally
        {
            try { folder?.DeleteTask(task, 0); } catch (Exception) { /* nothing more to do */ }
            try { File.Delete(result); } catch (Exception) { /* left in Windows' temporary folder */ }
        }
    }

    /// <summary>
    /// remove-website-rules: takes FocusGuard's lists out of the browsers and puts back what was there before. Also lets
    /// the apps it stopped start with the PC again: PCs that updated themselves still have an older uninstaller, which
    /// only knows this command.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static int RemoveWebsiteRules()
    {
        var failed = 0;
        void Failed(Exception ex) { Console.Error.WriteLine(ex.Message); failed = 1; }
        foreach (var putBack in new[] { () => BrowserPolicies.Apply(SitePolicy.None), () => StartupItems.PutBackEverything(Failed), () => { if (ClearAppRulesNow() is { Ok: false } clear) throw new InvalidOperationException(clear.Said); } })
        {
            try { putBack(); }
            catch (Exception ex) { Failed(ex); }
        }
        return failed;
    }

    /// <summary>verify-pin &lt;pin&gt;: exit code 0 if it is the parent PIN in the saved settings, 3 if not.</summary>
    public static int VerifyPin(string[] args)
    {
        var pin = args.Length > 0 ? Secret(args[0]) : null;
        if (pin is null) return 3;
        var store = new Store(Store.DefaultDirectory);
        var (config, _) = store.TryLoad<LimiterConfig>(store.ConfigPath);
        // The settings files may be gone with only a protected copy left: check the PIN there too.
        return VerifySlowly(pin, config?.ParentPin, OperatingSystem.IsWindows() ? ConfigVault.Load()?.ParentPin : null) ? 0 : 3;
    }

    /// <summary>
    /// Checks a PIN after ten seconds, one check at a time on the whole PC, as a limit on guessing. The service
    /// has its own limit; this is for when it isn't there to ask.
    /// </summary>
    private static bool VerifySlowly(string pin, params PinHash?[] hashes)
    {
        try
        {
            using var turn = new Mutex(false, @"Global\FocusGuardVerifyPin");
            try { if (!turn.WaitOne(TimeSpan.FromSeconds(45))) return false; }
            catch (AbandonedMutexException) { /* the last one was ended; it's ours now */ }
            try
            {
                // Before the check, so ending a slow command early gives nothing away.
                Thread.Sleep(TimeSpan.FromSeconds(10));
                return hashes.Any(h => PinHasher.Verify(pin, h));
            }
            finally { turn.ReleaseMutex(); }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            return false;
        }
    }

    /// <summary>
    /// check-app &lt;program path&gt;: says how FocusGuard would treat a program (exempt, its signer, the rule it
    /// matches), using the saved settings. For testing on a real PC; changes nothing and needs no PIN.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static int CheckApp(string[] args)
    {
        if (args.Length == 0) { Console.Error.WriteLine("Usage: FocusGuard.Service.exe check-app <program path>"); return 2; }
        var path = Path.GetFullPath(args[0]);
        var store = new Store(Store.DefaultDirectory);
        var config = File.Exists(store.ConfigPath) ? store.LoadConfig() : DefaultConfig.Create();
        config = DefaultConfig.AddKnownFolders(AppGroups.Ensure(config));
        KnownPrograms.Use(store.LoadDownloadedKnownPrograms(), ConfigVault.LoadKnownProgramsVersion());
        var essential = Essentials.IsEssential(path, ProgramFiles.Folders, ProgramFiles.IsOneDrive);
        var publisher = ProgramFiles.Publisher(path);
        var rule = new RuleEngine(config, new LimiterState()).MatchApp(ProgramFiles.AppFor(path, config));
        Console.WriteLine($"essential={essential}");
        Console.WriteLine($"helper={ProgramFiles.IsHelper(path)}");
        Console.WriteLine($"security={ProgramFiles.IsSecuritySoftware(path)}");
        Console.WriteLine($"antivirus={string.Join(",", AntivirusService.Look().Found)}"); // On this PC, whatever the program.
        Console.WriteLine($"antivirus running={string.Join("; ", ProgramFiles.ProtectedAntivirus())}");
        Console.WriteLine($"antivirus listed={PcFacts.Antivirus(PcFactsReader.Antivirus())}");
        Console.WriteLine($"windows={PcFactsReader.Windows()}");
        Console.WriteLine($"publisher={publisher ?? "(none)"}");
        Console.WriteLine($"pc maker={ProgramFiles.PcManufacturer ?? "(none)"}; by it={PcMaker.Of(ProgramFiles.PcManufacturer, publisher) ?? "no"}");
        Console.WriteLine($"name={ProgramFiles.OwnName(path) ?? "(none)"}");
        Console.WriteLine($"details={NativeMethods.OwnWords(path)?.Details}");
        Console.WriteLine($"part={ProgramFiles.IsAppPart(path)}");
        Console.WriteLine($"setup={ProgramFiles.IsOwnSetup(path)}");
        Console.WriteLine($"stamp={NativeMethods.FileStamp(path) ?? "(none)"}");
        Console.WriteLine($"rule={rule?.Id ?? "(none)"}");
        Console.WriteLine($"group={rule?.Group ?? config.DefaultGroup}");
        if (PcHelpers.PackageOf(path, ProgramFiles.Folders) is { } package) Console.WriteLine($"package={NativeMethods.DescribePackage(package)}");
        return 0;
    }

    /// <summary>Says what Windows' logs hold about FocusGuard being stopped in the last week. For working out a problem on a PC.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static int WhyStopped()
    {
        using var logs = LoggerFactory.Create(b => b.AddConsole().SetMinimumLevel(LogLevel.Debug));
        var found = WindowsLogReader.Newest(logs.CreateLogger("logs"));
        Console.WriteLine(found is null ? "stopped=nothing found" : $"stopped={found.By} {WindowsLogs.Describe(found, DateTimeOffset.Now)}");
        Console.WriteLine($"online={InternetCheck.Online(logs.CreateLogger("online"))}");
        return 0;
    }

    /// <summary>
    /// check-process &lt;process id&gt;: says where Windows thinks a program is and whether its own file is still there.
    /// For testing on a real PC.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static int CheckProcess(string[] args)
    {
        if (args.Length == 0 || !int.TryParse(args[0], out var id)) { Console.Error.WriteLine("Usage: FocusGuard.Service.exe check-process <process id>"); return 2; }
        var path = NativeMethods.GetProcessPath(id);
        Console.WriteLine($"path={path ?? "(none)"}");
        Console.WriteLine($"ownfile={(path is null ? "(none)" : NativeMethods.RunsFrom(id, path).ToString())}");
        return 0;
    }

    /// <summary>
    /// check-webview &lt;process id&gt;: says which program a running WebView2 belongs to and whether that alone would keep
    /// it open. For testing on a real PC.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static int CheckWebView(string[] args)
    {
        if (args.Length == 0 || !int.TryParse(args[0], out var id)) { Console.Error.WriteLine("Usage: FocusGuard.Service.exe check-webview <process id>"); return 2; }
        string? asked = null;
        var host = ProgramFiles.AllowedWebViewHost(id, path => { asked = path; return false; });
        Console.WriteLine($"host={host ?? asked ?? "(none)"}");
        Console.WriteLine($"leftopen={host is not null}");
        return 0;
    }
}
