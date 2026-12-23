using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <param name="What">One line for a parent. Null when nothing could be found out.</param>
/// <param name="Suggest">"times", "block", "choose" or "unknown".</param>
/// <param name="Group">For "times": the app group.</param>
public sealed record ProgramAnswer(
    [property: JsonPropertyName("what")] string? What, [property: JsonPropertyName("suggest")] string? Suggest, [property: JsonPropertyName("group")] string? Group = null)
{
    internal bool IsSound() => Suggest switch
    {
        "unknown" => What is null && Group is null,
        "times" => IsLine() && Group is "games" or "videos" or "social",
        "block" or "choose" => IsLine() && Group is null,
        _ => false,
    };

    private bool IsLine() => What is { Length: >= 10 and <= 400 } && What == What.Trim() && !What.Any(char.IsControl);
}

/// <summary>
/// What was found out about programs whose names PCs sent, by the name and company they were sent with
/// (<see cref="UnknownPrograms.Key"/>). They are published without a person checking them first, so they are signed with a
/// key of their own, are only shown to parents, and never leave a program open or suggest that.
/// </summary>
public sealed record ProgramAnswers
{
    public const string FileKind = "program-answers";
    public const string Url = "https://focusguard.uk/api/answers.php";
    public const int MaxBytes = 2 * 1024 * 1024;
    /// <summary>SubjectPublicKeyInfo (DER, base64) of the key for these answers. Nothing else is accepted with it.</summary>
    public const string PublicKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAExR9+CoxalvpBktZWXrRLBAfXu2uonSmFGFKsIyYkyDhMzHX1EuNa1bgy3fysHA30GuxySmha4YJzHJyLSrWF+A==";

    public static readonly ProgramAnswers None = new();
    private static volatile ProgramAnswers _current = None;

    [JsonPropertyName("kind")] public string Kind { get; init; } = "";
    [JsonPropertyName("version")] public long Version { get; init; }
    [JsonPropertyName("answers")] public Dictionary<string, ProgramAnswer> Answers { get; init; } = new();

    /// <summary>The answers in use.</summary>
    public static ProgramAnswers Current => _current;

    /// <summary>Starts using answers, unless the ones in use are as new.</summary>
    public static bool Use(ProgramAnswers? answers)
    {
        if (answers is null || answers.Version <= _current.Version) return false;
        _current = answers;
        return true;
    }

    public ProgramAnswer? For(string? key) => key is not null && Answers.TryGetValue(key, out var answer) ? answer : null;

    private sealed record Signed([property: JsonPropertyName("data")] byte[]? Data, [property: JsonPropertyName("signature")] byte[]? Signature);

    /// <summary>
    /// Reads the file from the website: the answers and their signature in one, so the two always belong together. Null when
    /// it isn't signed with the right key or isn't a file of answers. One bad answer is only left out.
    /// </summary>
    public static ProgramAnswers? Read(byte[] file, string publicKey = PublicKey)
    {
        try
        {
            if (file.Length > MaxBytes || JsonSerializer.Deserialize<Signed>(file) is not { Data: { } data, Signature: { } signature }) return null;
            if (!Updates.VerifySignature(data, signature, publicKey)) return null;
            if (JsonSerializer.Deserialize<ProgramAnswers>(data) is not { Kind: FileKind, Version: > 0, Answers: { } answers } read) return null;
            return read with { Answers = answers.Where(a => a.Value?.IsSound() == true).ToDictionary(a => a.Key, a => a.Value) };
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
