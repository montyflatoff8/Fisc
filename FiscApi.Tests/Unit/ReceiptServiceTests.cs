using FiscApi.Configuration;
using FiscApi.Models;
using FiscApi.Repositories;
using FiscApi.Services;
using FiscApi.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace FiscApi.Tests.Unit;

/// <summary>ReceiptService with a mocked repository and storage (no files, no database).</summary>
public class ReceiptServiceTests
{
    private readonly Mock<ITransactionRepository> _repository = new Mock<ITransactionRepository>();
    private readonly Mock<IReceiptStorage> _storage = new Mock<IReceiptStorage>();
    private readonly ReceiptService _service;

    public ReceiptServiceTests()
    {
        _service = new ReceiptService(_repository.Object, _storage.Object,
            Options.Create(new ReceiptOptions()), NullLogger<ReceiptService>.Instance);
    }

    private void GivenTransaction(int id, bool hasReceipt = false)
    {
        string? contentType = hasReceipt
            ? "image/jpeg"
            : null;

        _repository.Setup(r =>
                r.GetByIdAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Transaction { Id = id, HasReceipt = hasReceipt, ReceiptContentType = contentType });
    }

    [Fact]
    public async Task Upload_ValidJpeg_SavesFileAndMarksTransaction()
    {
        GivenTransaction(7);
        _repository.Setup(r =>
                r.SetReceiptAsync(7, "image/jpeg", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        ReceiptUploadResult result = await _service.UploadAsync(7, new MemoryStream(TestImages.Jpeg), TestImages.Jpeg.Length, "image/jpeg", default);

        Assert.Equal(ReceiptUploadOutcome.Success, result.Outcome);
        _storage.Verify(s =>
            s.SaveAsync(7, It.IsAny<Stream>(), "image/jpeg", It.IsAny<CancellationToken>()), Times.Once);
        _repository.Verify(r =>
            r.SetReceiptAsync(7, "image/jpeg", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Upload_MissingTransaction_ReturnsNotFoundAndSavesNothing()
    {
        ReceiptUploadResult result = await _service.UploadAsync(99, new MemoryStream(TestImages.Jpeg), TestImages.Jpeg.Length, "image/jpeg", default);

        Assert.Equal(ReceiptUploadOutcome.NotFound, result.Outcome);
        _storage.Verify(s =>
                s.SaveAsync(It.IsAny<int>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Upload_NotAnImage_ReturnsInvalidWithMessage()
    {
        GivenTransaction(7);

        ReceiptUploadResult result = await _service.UploadAsync(7, new MemoryStream(TestImages.NotAnImage), TestImages.NotAnImage.Length, "image/jpeg", default);

        Assert.Equal(ReceiptUploadOutcome.Invalid, result.Outcome);
        Assert.False(string.IsNullOrEmpty(result.Error));
        _storage.Verify(s =>
                s.SaveAsync(It.IsAny<int>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Upload_TransactionDeletedDuringUpload_RemovesTheSavedFile()
    {
        GivenTransaction(7);
        _repository.Setup(r =>
                r.SetReceiptAsync(7, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        ReceiptUploadResult result = await _service.UploadAsync(7, new MemoryStream(TestImages.Jpeg), TestImages.Jpeg.Length, "image/jpeg", default);

        Assert.Equal(ReceiptUploadOutcome.NotFound, result.Outcome);
        _storage.Verify(s =>
            s.Delete(7), Times.Once);
    }

    [Fact]
    public async Task Delete_WhenNoReceipt_ReturnsNotFound()
    {
        GivenTransaction(7, hasReceipt: false);

        Assert.Equal(ServiceOutcome.NotFound, await _service.DeleteAsync(7, default));
    }

    [Fact]
    public async Task Delete_WithReceipt_ClearsFlagAndDeletesFile()
    {
        GivenTransaction(7, hasReceipt: true);

        ServiceOutcome outcome = await _service.DeleteAsync(7, default);

        Assert.Equal(ServiceOutcome.Success, outcome);
        _repository.Verify(r =>
            r.SetReceiptAsync(7, null, It.IsAny<CancellationToken>()), Times.Once);
        _storage.Verify(s =>
            s.Delete(7), Times.Once);
    }

    [Fact]
    public async Task Get_WhenFlagSetButFileMissing_ReturnsNull()
    {
        GivenTransaction(7, hasReceipt: true);
        _storage.Setup(s =>
                s.OpenRead(7))
            .Returns((Stream?)null);

        Assert.Null(await _service.GetAsync(7, default));
    }
}
