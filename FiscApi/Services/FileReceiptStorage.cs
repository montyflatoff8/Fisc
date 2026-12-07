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
    private static readonly string[] Extensions = [".jpg", ".png"];

    private readonly string _folder;
    private readonly ILogger<FileReceiptStorage> _logger;

    public FileReceiptStorage(IOptions<ReceiptOptions> options, IWebHostEnvironment environment,
        ILogger<FileReceiptStorage> logger)
    {
        _logger = logger;
        _folder = Path.IsPathRooted(options.Value.Folder)
            ? options.Value.Folder
            : Path.Combine(environment.ContentRootPath, options.Value.Folder);
        Directory.CreateDirectory(_folder);
    }

    public async Task SaveAsync(int transactionId, Stream content, string contentType, CancellationToken cancellationToken)
    {
        // Remove any old image first, in case the type changed (.png replaced by .jpg).
        Delete(transactionId);

        string path = Path.Combine(_folder, transactionId + ReceiptRules.FileExtension(contentType));
        string tempPath = path + ".tmp";

        // Same pattern as JsonTransactionRepository: write a temp file, then swap it in,
        // so a failed upload never leaves a half-written image behind.
        try
        {
            await using (FileStream file = File.Create(tempPath))
            {
                await content.CopyToAsync(file, cancellationToken);
            }

            File.Move(tempPath, path, overwrite: true);
            _logger.LogDebug("Wrote receipt file for transaction {TransactionId}", transactionId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not write receipt file for transaction {TransactionId}", transactionId);
            DeleteTempFile(tempPath);

            // Let UseExceptionHandler turn it into a 500; the upload must not look successful.
            throw;
        }
    }

    public Stream? OpenRead(int transactionId)
    {
        Stream? stream = null;
        string? path = FindFile(transactionId);

        if (path is not null)
        {
            try
            {
                stream = File.OpenRead(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Treated like a missing image (404) rather than crashing the request.
                _logger.LogError(ex, "Could not open receipt file for transaction {TransactionId}", transactionId);
            }
        }

        return stream;
    }

    public void Delete(int transactionId)
    {
        string? path = FindFile(transactionId);

        if (path is not null)
        {
            try
            {
                File.Delete(path);
                _logger.LogDebug("Deleted receipt file for transaction {TransactionId}", transactionId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Degraded but still working: the record is updated, only a stray file remains.
                _logger.LogWarning(ex, "Could not delete receipt file for transaction {TransactionId}", transactionId);
            }
        }
    }

    private string? FindFile(int transactionId)
    {
        string? found = null;

        foreach (string extension in Extensions)
        {
            string path = Path.Combine(_folder, transactionId + extension);
            if (found is null && File.Exists(path))
            {
                found = path;
            }
        }

        return found;
    }

    private void DeleteTempFile(string tempPath)
    {
        try
        {
            File.Delete(tempPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not remove a temporary receipt file");
        }
    }
}
