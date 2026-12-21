using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>Commands the installer runs as an administrator, before the services start.</summary>
public static class CliCommands
{
    /// <summary>set-pin &lt;new&gt; [current]. The current PIN is required once one exists.</summary>
    public static int SetPin(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("Usage: FocusGuard.Service.exe set-pin <new PIN> [current PIN]");
            return 2;
        }
        var store = new Store(Store.DefaultDirectory);
        var config = store.LoadConfig();
        if (config.ParentPin is not null && (args.Length < 2 || !PinHasher.Verify(args[1], config.ParentPin)))
        {
            Console.Error.WriteLine("A PIN is already set. Give the current PIN as the second argument.");
            return 3;
        }
        try
        {
            store.SaveConfig(config with { ParentPin = PinHasher.Create(args[0]) });
            Console.WriteLine("Parent PIN set.");
            return 0;
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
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
}
