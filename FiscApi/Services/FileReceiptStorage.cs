using FiscApi.Configuration;
using Microsoft.Extensions.Options;

namespace FiscApi.Services;

/// <summary>
/// Saves receipt images as files: {Folder}/{transactionId}.jpg or .png. Works the same with the
/// Json and SqlServer data sources, and keeps large images out of the database.
/// Registered as a SINGLETON (it only holds the folder path).
/// </summary>
public class FileReceiptStorage : IReceiptStorage
{
    private readonly string _folder;

    public FileReceiptStorage(IOptions<ReceiptOptions> options, IWebHostEnvironment environment)
    {
        _folder = Path.IsPathRooted(options.Value.Folder)
            ? options.Value.Folder
            : Path.Combine(environment.ContentRootPath, options.Value.Folder);
        Directory.CreateDirectory(_folder);
    }

    public async Task SaveAsync(int transactionId, Stream content, string contentType, CancellationToken cancellationToken)
    {
        // Remove any old image first, in case the type changed (.png replaced by .jpg).
        Delete(transactionId);

        var path = Path.Combine(_folder, transactionId + ReceiptRules.FileExtension(contentType));
        var tempPath = path + ".tmp";

        // Same pattern as JsonTransactionRepository: write a temp file, then swap it in,
        // so a failed upload never leaves a half-written image behind.
        await using (var file = File.Create(tempPath))
        {
            await content.CopyToAsync(file, cancellationToken);
        }

        File.Move(tempPath, path, overwrite: true);
    }

    public Stream? OpenRead(int transactionId)
    {
        var path = FindFile(transactionId);
        return path is null ? null : File.OpenRead(path);
    }

    public void Delete(int transactionId)
    {
        var path = FindFile(transactionId);
        if (path is not null)
        {
            File.Delete(path);
        }
    }

    private string? FindFile(int transactionId)
    {
        foreach (var extension in new[] { ".jpg", ".png" })
        {
            var path = Path.Combine(_folder, transactionId + extension);
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }
}
