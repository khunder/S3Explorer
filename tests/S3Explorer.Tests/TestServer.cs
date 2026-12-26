using S3Explorer.Abstractions;
using S3Explorer.Core;
using Xunit;

namespace S3Explorer.Tests;

/// <summary>
/// Two MinIO servers used only by the tests, on ports 19700 and 19710 of this computer. Both use the user and password in
/// .env.test (MINIO_ROOT_USER and MINIO_ROOT_PASSWORD), a file in the root folder that git ignores.
/// </summary>
internal static class TestServer
{
    public const string Endpoint = "http://127.0.0.1:19700";
    public static readonly string Root = FindRoot();
    private static readonly Dictionary<string, string> Env = ReadEnv();
    public static bool Configured => Env.Count > 0;

    public static Account Account => new() { Name = "test", Endpoint = Endpoint, AccessKey = Env["MINIO_ROOT_USER"], SecretKey = Env["MINIO_ROOT_PASSWORD"] };
    /// <summary>A second, separate server, for copying between accounts.</summary>
    public static Account Second => new() { Name = "second", Type = "minio", Endpoint = "http://127.0.0.1:19710", AccessKey = Account.AccessKey, SecretKey = Account.SecretKey };
    public static S3Connection Connection => new("test", new Uri(Endpoint), "us-east-1", Account.AccessKey, Account.SecretKey);
    public static string NewName() => "t-" + Guid.NewGuid().ToString("N")[..12];

    private static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d!.FullName, "Directory.Build.props"))) d = d.Parent;
        return d.FullName;
    }

    private static Dictionary<string, string> ReadEnv()
    {
        var file = Path.Combine(Root, ".env.test");
        return File.Exists(file) ? File.ReadAllLines(file).Where(l => l.Contains('=')).ToDictionary(l => l[..l.IndexOf('=')], l => l[(l.IndexOf('=') + 1)..]) : [];
    }
}

/// <summary>Skipped when the test server has not been set up.</summary>
internal sealed class ServerFactAttribute : FactAttribute
{
    public ServerFactAttribute() { if (!TestServer.Configured) Skip = "No .env.test; see TestServer.cs."; }
}

internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("s3explorer-test-").FullName;
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() => Directory.Delete(Path, true);
}
