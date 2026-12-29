using System.Net;
using System.Net.Http.Headers;

namespace FocusGuard.Core.Tests;

public sealed class UpdateInstallTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fgupdate").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Folder(string name, params (string Path, string Text)[] files)
    {
        var folder = Path.Combine(_dir, name);
        foreach (var (path, text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, path))!);
            File.WriteAllText(Path.Combine(folder, path), text);
        }
        return folder;
    }

    [Fact]
    public void Copies_what_differs_and_leaves_the_rest_alone()
    {
        var from = Folder("new", ("a.dll", "2"), ("same.dll", "x"), (Path.Combine("sub", "b.dll"), "2"));
        var to = Folder("old", ("a.dll", "1"), ("same.dll", "x"), ("setup.exe", "s"));
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(to, "same.dll"), stamp);
        UpdateFiles.Copy(UpdateFiles.In(from), from, to, 1);
        Assert.Equal("2", File.ReadAllText(Path.Combine(to, "a.dll")));
        Assert.Equal("2", File.ReadAllText(Path.Combine(to, "sub", "b.dll")));
        Assert.Equal("s", File.ReadAllText(Path.Combine(to, "setup.exe")));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Path.Combine(to, "same.dll")));
    }

    [Fact]
    public void One_blocked_file_is_named_and_the_old_version_can_still_be_put_back()
    {
        var from = Folder("new", ("a.dll", "2"), ("b.dll", "2"), ("c.dll", "2"));
        var to = Folder("old", ("a.dll", "1"), ("c.dll", "1"));
        var backup = Folder("backup", ("a.dll", "1"), ("c.dll", "1"));
        Directory.CreateDirectory(Path.Combine(to, "b.dll")); // A folder in the way: can't be written, whoever runs this.
        var blocked = Assert.Throws<UpdateFiles.BlockedException>(() => UpdateFiles.Copy(UpdateFiles.In(from), from, to, 2, TimeSpan.Zero));
        Assert.Equal(new[] { "b.dll" }, blocked.Files);
        Assert.Equal("2", File.ReadAllText(Path.Combine(to, "c.dll")));
        UpdateFiles.Copy(UpdateFiles.In(backup), backup, to, 1);
        Assert.Equal("1", File.ReadAllText(Path.Combine(to, "a.dll")));
        Assert.Equal("1", File.ReadAllText(Path.Combine(to, "c.dll")));
    }

    [Fact]
    public void Only_the_listed_files_arrive_and_only_as_they_were_listed()
    {
        var from = Folder("new", ("a.dll", "2"), ("b.dll", "2"));
        var files = UpdateFiles.In(from);
        File.WriteAllText(Path.Combine(from, "extra.dll"), "x");
        File.WriteAllText(Path.Combine(from, "b.dll"), "changed");
        var to = Folder("old", ("a.dll", "1"));
        var blocked = Assert.Throws<UpdateFiles.BlockedException>(() => UpdateFiles.Copy(files, from, to, 2, TimeSpan.Zero));
        Assert.Equal(new[] { "b.dll" }, blocked.Files);
        Assert.Equal("2", File.ReadAllText(Path.Combine(to, "a.dll")));
        Assert.False(File.Exists(Path.Combine(to, "extra.dll")));
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_named()
    {
        var folder = Folder("old", ("a.dll", "1"));
        File.CreateSymbolicLink(Path.Combine(folder, "gone.dll"), Path.Combine(_dir, "nowhere"));
        var blocked = Assert.Throws<UpdateFiles.BlockedException>(() => UpdateFiles.In(folder, 2, TimeSpan.Zero));
        Assert.EndsWith("gone.dll", Assert.Single(blocked.Files));
    }

    [Fact]
    public async Task A_file_that_is_free_again_later_is_copied()
    {
        var from = Folder("new", ("a.dll", "2"));
        var inTheWay = Directory.CreateDirectory(Path.Combine(Folder("old", ("z", "")), "a.dll")).FullName;
        var free = Task.Run(async () => { await Task.Delay(200); Directory.Delete(inTheWay); });
        UpdateFiles.Copy(UpdateFiles.In(from), from, Path.Combine(_dir, "old"), 100, TimeSpan.FromMilliseconds(50));
        await free;
        Assert.Equal("2", File.ReadAllText(inTheWay));
    }

    /// <summary>Sends some bytes on each connection, then ends it or goes quiet.</summary>
    private sealed class Server : HttpMessageHandler
    {
        public required byte[] File;
        public int Each = 400;
        public bool Quiet, Parts = true;
        public readonly List<long?> Asked = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var from = request.Headers.Range?.Ranges.Single().From;
            Asked.Add(from);
            var start = Parts ? (int)(from ?? 0) : 0;
            var content = new StreamContent(new Some(File.AsSpan(start, Math.Min(Each, File.Length - start)).ToArray(), Quiet));
            var partial = Parts && from is not null;
            if (partial) content.Headers.ContentRange = new ContentRangeHeaderValue(start, File.Length - 1, File.Length);
            return Task.FromResult(new HttpResponseMessage(partial ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class Some(byte[] bytes, bool quiet) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var read = await base.ReadAsync(buffer, ct);
            if (read == 0 && quiet) await Task.Delay(Timeout.Infinite, ct);
            return read;
        }
    }

    private static readonly byte[] Zip = Enumerable.Range(0, 1000).Select(i => (byte)(i * 7)).ToArray();
    private string Target => Path.Combine(_dir, "update.zip");
    private Task Get(Server server, int attempts = 2, long? size = null, int longest = 60_000) => UpdateDownload.GetAsync(new HttpClient(server), "https://example.test/u.zip", Target,
        size ?? Zip.Length, TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(longest), attempts, TimeSpan.Zero, _ => { }, CancellationToken.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Carries_on_where_a_download_stopped_or_went_quiet(bool quiet)
    {
        var server = new Server { File = Zip, Quiet = quiet };
        await Get(server, attempts: 10); // A slow test computer can go quiet by itself, and then the same place is asked for again.
        Assert.Equal(Zip, File.ReadAllBytes(Target));
        Assert.Equal(new long?[] { null, 400, 800 }, server.Asked.Distinct());
    }

    [Fact]
    public async Task Gives_up_when_nothing_arrives_and_uses_what_it_has_next_time()
    {
        var server = new Server { File = Zip, Each = 0, Quiet = true };
        await File.WriteAllBytesAsync(Target, Zip[..300]);
        await Assert.ThrowsAsync<IOException>(() => Get(server));
        Assert.Equal(2, server.Asked.Count);
        server.Each = 1000;
        await Get(server);
        Assert.Equal(300, server.Asked[^1]);
        Assert.Equal(Zip, File.ReadAllBytes(Target));
        await Get(server); // Complete already: nothing more is asked for.
        Assert.Equal(3, server.Asked.Count);
    }

    [Fact]
    public async Task A_trickle_is_stopped_in_the_end_and_kept()
    {
        var server = new Server { File = Zip, Each = 1, Quiet = true };
        await Assert.ThrowsAsync<IOException>(() => Get(server, longest: 700));
        Assert.InRange(new FileInfo(Target).Length, 1, 20);
    }

    [Fact]
    public async Task Starts_again_when_the_server_has_no_parts_and_refuses_too_much()
    {
        await File.WriteAllBytesAsync(Target, new byte[300]);
        await Get(new Server { File = Zip, Each = 1000, Parts = false });
        Assert.Equal(Zip, File.ReadAllBytes(Target));
        File.Delete(Target);
        await Assert.ThrowsAsync<InvalidDataException>(() => Get(new Server { File = Zip, Each = 1000 }, size: 900));
    }

    [Fact]
    public void Tells_of_a_part_that_never_stays_running_but_not_after_sleep()
    {
        var trouble = new StartTrouble();
        var at = TimeSpan.FromHours(1);
        for (var s = 0; s < 120; s += 3) Assert.False(trouble.Look(false, at + TimeSpan.FromSeconds(s)));
        Assert.True(trouble.Look(false, at + TimeSpan.FromSeconds(120)));
        Assert.False(trouble.Look(false, at + TimeSpan.FromHours(8))); // slept
        Assert.False(trouble.Look(true, at + TimeSpan.FromHours(8) + TimeSpan.FromSeconds(3)));
        Assert.False(trouble.Look(false, at + TimeSpan.FromHours(8) + TimeSpan.FromSeconds(40)));
    }
}
