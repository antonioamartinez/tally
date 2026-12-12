using System.Text.RegularExpressions;

namespace Tally.Web.Infrastructure.Storage;

/// <summary>Keeps receipts as files under one folder. For development, tests and single-instance setups with a persistent volume.</summary>
public sealed partial class LocalDiskReceiptStore(string rootPath) : IReceiptStore
{
    private readonly string _root = Path.GetFullPath(rootPath);

    public async Task SaveAsync(string key, Stream content, string contentType, CancellationToken ct)
    {
        var path = Resolve(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await content.CopyToAsync(file, ct);
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        var path = Resolve(key);
        Stream? stream = File.Exists(path)
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true)
            : null;
        return Task.FromResult(stream);
    }

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        File.Delete(Resolve(key));
        return Task.CompletedTask;
    }

    // Keys come from the app, not the caller, but check anyway that one can't climb out of the root.
    private string Resolve(string key)
    {
        if (!KeyPattern().IsMatch(key))
        {
            throw new ArgumentException($"'{key}' is not a valid receipt key.", nameof(key));
        }

        return Path.Join(_root, key);
    }

    [GeneratedRegex("^[a-z0-9]+(/[a-z0-9]+)*$")]
    private static partial Regex KeyPattern();
}
