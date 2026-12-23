using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using EarPC.Bluetooth;
using Xunit;

namespace EarPC.Tests;

public sealed class AppUpdaterTests : IDisposable
{
    private static readonly byte[] Payload = Encoding.ASCII.GetBytes("new version");
    private static readonly string PayloadHash = Convert.ToHexString(SHA256.HashData(Payload));
    private readonly string _dir = Directory.CreateTempSubdirectory("earpc-upd").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static HttpClient Client(byte[] body) => new(new BytesHandler(body));

    private static UpdateCheckResult Update(string? hash) =>
        new(true, true, "2.1.0", "2.2.0", null, null, "https://github.com/x/y/releases/download/v2.2.0/a.exe", hash);

    [Fact]
    public async Task VerifiedDownloadIsStaged()
    {
        var updater = new AppUpdater(_dir, portable: true, _ => "2.2.0.0");
        using var client = Client(Payload);
        await updater.DownloadAsync(Update(PayloadHash), client);

        Assert.Equal(Payload, File.ReadAllBytes(updater.StagedPath));
        updater.CleanUp();
        Assert.False(Directory.Exists(updater.Folder));
    }

    [Theory]
    [InlineData("00", "2.2.0.0")]
    [InlineData(null, "2.2.0.0")]
    [InlineData("good", "2.1.0.0")]
    public async Task UnverifiableDownloadIsRejected(string? hash, string fileVersion)
    {
        var updater = new AppUpdater(_dir, portable: true, _ => fileVersion);
        using var client = Client(Payload);
        await Assert.ThrowsAnyAsync<Exception>(() =>
            updater.DownloadAsync(Update(hash == "good" ? PayloadHash : hash), client));
        Assert.False(File.Exists(updater.StagedPath));
        Assert.False(File.Exists(updater.StagedPath + ".part"));
    }

    [Fact]
    public async Task FailedInstallIsRemembered()
    {
        var updater = new AppUpdater(_dir, portable: true, _ => "2.2.0.0");
        using var client = Client(Payload);
        await updater.DownloadAsync(Update(PayloadHash), client);
        File.WriteAllText(Path.Combine(updater.Folder, "failed.txt"), "2.2.0");
        updater.CleanUp();
        Assert.False(File.Exists(updater.StagedPath));
        Assert.True(updater.HasFailed("2.2.0"));
        Assert.False(updater.HasFailed("2.3.0"));

        // Asking for it by hand tries again.
        await updater.DownloadAsync(Update(PayloadHash), client);
        Assert.True(File.Exists(updater.StagedPath));
        Assert.False(updater.HasFailed("2.2.0"));
    }

    [Theory]
    [InlineData("https://github.com/trelowney/Nothing-Ear-PC/releases/download/v9.0.0/a.exe", true)]
    [InlineData("https://example.com/a.exe", false)]
    [InlineData("http://github.com/trelowney/Nothing-Ear-PC/releases/download/v9.0.0/a.exe", false)]
    public async Task ReleaseAssetIsAcceptedOnlyFromThisRepository(string url, bool accepted)
    {
        string json = $$"""
            {"tag_name":"v9.0.0","assets":[
              {"name":"other.zip","browser_download_url":"https://github.com/z","digest":"sha256:ff"},
              {"name":"{{AppUpdater.PortableAsset}}","browser_download_url":"{{url}}","digest":"sha256:{{PayloadHash}}"}]}
            """;
        using var client = Client(Encoding.UTF8.GetBytes(json));
        var result = await UpdateChecker.CheckForUpdateAsync("2.1.0", client);
        Assert.True(result.UpdateAvailable);
        Assert.Equal(accepted ? url : null, result.DownloadUrl);
        Assert.Equal(accepted ? PayloadHash : null, result.Sha256);
    }

    [Fact]
    public async Task InstalledCopyUsesTheInstaller()
    {
        string url = "https://github.com/trelowney/Nothing-Ear-PC/releases/download/v2.2.0/" + AppUpdater.InstallerAsset;
        string json = $$"""{"tag_name":"v2.2.0","assets":[{"name":"{{AppUpdater.InstallerAsset}}","browser_download_url":"{{url}}","digest":"sha256:{{PayloadHash}}"}]}""";
        using var api = Client(Encoding.UTF8.GetBytes(json));
        var result = await UpdateChecker.CheckForUpdateAsync("2.1.0", api, portable: false);
        Assert.Equal(url, result.DownloadUrl);

        var updater = new AppUpdater(_dir, portable: false, _ => null);
        using var files = Client(Payload);
        await updater.DownloadAsync(result, files);
        Assert.EndsWith(".msi", updater.StagedPath);
        Assert.True(File.Exists(updater.StagedPath));
    }

    private sealed class BytesHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }
}
