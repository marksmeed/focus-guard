using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace FocusGuard.Setup;

/// <summary>
/// What the service that was just installed says: a code for connecting a phone, and what works now. Setup has no room for the
/// parts that talk to it, so it runs FocusGuard.Service.exe watch-setup (see SetupWatch there) and reads its lines. Events come
/// on another thread.
/// </summary>
internal sealed class Watcher : IDisposable
{
    public sealed class Line
    {
        public Line(string kind, string title, string text) { Kind = kind; Title = title; Text = text; }
        public string Kind { get; }
        public string Title { get; }
        public string Text { get; }
    }

    /// <summary>The time the code runs out, and its rows of squares.</summary>
    public event Action<string, string[]>? Code;
    public event Action<string>? Problem;
    public event Action<string>? PhoneConnected;
    public event Action<List<Line>>? Working;

    private readonly Process _process = new();
    private List<Line> _lines = new();

    /// <summary>False when it can't be started. Setup then says less, but everything is installed.</summary>
    /// <param name="pin">Only for a code to connect a phone. Null when only listening.</param>
    public bool Start(string? pin)
    {
        _process.StartInfo = new ProcessStartInfo(Path.Combine(Installer.InstallDir, "FocusGuard.Service.exe"), "watch-setup --language " + Core.Words.Language + (pin is null ? "" : " --phone --pin -"))
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
        };
        _process.OutputDataReceived += (_, e) => { if (e.Data is not null) Read(e.Data.Split('\t')); };
        try
        {
            _process.Start();
            if (pin is not null) _process.StandardInput.WriteLine(pin); // Never on the command line. Closing this end later stops it.
            _process.StandardInput.Flush();
            _process.BeginOutputReadLine();
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private void Read(string[] parts)
    {
        switch (parts[0])
        {
            case "code" when parts.Length == 3: Code?.Invoke(parts[1], parts[2].Split('/')); break;
            case "problem" when parts.Length == 2: Problem?.Invoke(parts[1]); break;
            case "phone" when parts.Length == 2: PhoneConnected?.Invoke(parts[1]); break;
            case "line" when parts.Length == 4: _lines.Add(new Line(parts[1], parts[2], parts[3])); break;
            case "end":
                var lines = _lines;
                _lines = new();
                if (lines.Any()) Working?.Invoke(lines);
                break;
        }
    }

    public void Dispose()
    {
        Code = null;
        Problem = PhoneConnected = null;
        Working = null;
        try { _process.StandardInput.Close(); } catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        try { if (!_process.WaitForExit(500)) _process.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _process.Dispose();
    }
}
