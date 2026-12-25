using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace FocusGuard.Core;

/// <summary>
/// Copies one version of the program over another. Shared with Setup, which runs on the older .NET that Windows comes with.
/// </summary>
public static class UpdateFiles
{
    /// <summary>Some files couldn't be copied, usually because another program holds them or doesn't let them be changed.</summary>
    public sealed class BlockedException : IOException
    {
        public BlockedException(IReadOnlyList<string> files, Exception? inner)
            : base($"Couldn't replace {string.Join(", ", files.Take(3))}{(files.Count > 3 ? $" and {files.Count - 3} more" : "")}: {inner?.Message}", inner) => Files = files;

        public IReadOnlyList<string> Files { get; }
    }

    /// <summary>
    /// Makes every file in <paramref name="to"/> that is also in <paramref name="from"/> the same. Files that are right
    /// already aren't touched. One that can't be written doesn't stop the others, and is tried again; security software often
    /// holds a new program for some seconds. Every file is read back. Files only in <paramref name="to"/> stay.
    /// </summary>
    public static void Copy(string from, string to, int rounds = 40, TimeSpan? wait = null)
    {
        from = Path.GetFullPath(from).TrimEnd(Path.DirectorySeparatorChar);
        Directory.CreateDirectory(to);
        var left = Directory.GetFiles(from, "*", SearchOption.AllDirectories).Select(f => f.Substring(from.Length + 1)).ToList();
        Exception? last = null;
        for (var round = 1; ; round++)
        {
            left = left.Where(file => !TryCopy(Path.Combine(from, file), Path.Combine(to, file), ref last)).ToList();
            if (left.Count == 0) return;
            if (round >= rounds) throw new BlockedException(left, last);
            Thread.Sleep(wait ?? TimeSpan.FromSeconds(1));
        }
    }

    private static bool TryCopy(string source, string target, ref Exception? last)
    {
        try
        {
            if (Same(source, target)) return true;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);
            if (Same(source, target)) return true;
            last = new IOException("it didn't match after it was copied");
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            last = ex;
        }
        return false;
    }

    private static bool Same(string source, string target)
    {
        try
        {
            if (!File.Exists(target) || new FileInfo(source).Length != new FileInfo(target).Length) return false;
            return Hash(source).SequenceEqual(Hash(target));
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }

    private static byte[] Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sha = SHA256.Create();
        return sha.ComputeHash(stream);
    }
}
