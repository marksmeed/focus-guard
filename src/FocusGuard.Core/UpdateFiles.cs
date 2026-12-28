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

    /// <summary>The files in a folder and their SHA-256. Kept in memory, so a file changed or added later isn't taken for one of these.</summary>
    public static Dictionary<string, byte[]> In(string folder, int rounds = 40, TimeSpan? wait = null)
    {
        folder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var left = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToList();
        for (var round = 1; ; round++)
        {
            Exception? last = null;
            left = left.Where(path =>
            {
                try { files[path.Substring(folder.Length + 1)] = Hash(path); return false; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { last = ex; return true; }
            }).ToList();
            if (left.Count == 0) return files;
            if (round >= rounds) throw new BlockedException(left, last);
            Thread.Sleep(wait ?? TimeSpan.FromSeconds(1));
        }
    }

    /// <summary>
    /// Makes the listed files in <paramref name="to"/> what the list says, and copies no others. Files that are right
    /// already aren't touched. One that can't be written doesn't stop the others, and is tried again; security software often
    /// holds a new program for some seconds. Every file is read back. Other files in <paramref name="to"/> stay.
    /// </summary>
    public static void Copy(IReadOnlyDictionary<string, byte[]> files, string from, string to, int rounds = 40, TimeSpan? wait = null) =>
        Put(files, (file, target) => File.Copy(Path.Combine(from, file), target, overwrite: true), to, rounds, wait);

    /// <param name="write">Writes one of the files to a path.</param>
    public static void Put(IReadOnlyDictionary<string, byte[]> files, Action<string, string> write, string to, int rounds = 40, TimeSpan? wait = null)
    {
        Directory.CreateDirectory(to);
        var left = files.Keys.ToList();
        Exception? last = null;
        for (var round = 1; ; round++)
        {
            left = left.Where(file => !TryPut(file, files[file], write, Path.Combine(to, file), ref last)).ToList();
            if (left.Count == 0) return;
            if (round >= rounds) throw new BlockedException(left, last);
            Thread.Sleep(wait ?? TimeSpan.FromSeconds(1));
        }
    }

    private static bool TryPut(string file, byte[] hash, Action<string, string> write, string target, ref Exception? last)
    {
        try
        {
            if (IsRight(target, hash)) return true;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            write(file, target);
            if (IsRight(target, hash)) return true;
            last = new IOException("it wasn't right after it was copied");
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            last = ex;
        }
        return false;
    }

    private static bool IsRight(string path, byte[] hash)
    {
        try { return File.Exists(path) && Hash(path).SequenceEqual(hash); }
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
