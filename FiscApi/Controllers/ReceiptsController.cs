using FiscApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FiscApi.Controllers;

/// <summary>
/// Receipt photo for one transaction: api/transactions/{id}/receipt.
/// Upload and delete need a token (same "TransactionWrite" policy as other writes);
/// reading is public, like GET api/transactions. Logging happens in ReceiptService.
/// </summary>
[ApiController]
[Route("api/transactions/{id:int}/receipt")]
public class ReceiptsController : ControllerBase
{
    // Request body limit: the 5 MB image plus room for the multipart form wrapping.
    private const long MaxRequestBytes = 6 * 1024 * 1024;

    private readonly IReceiptService _service;

    public ReceiptsController(IReceiptService service)
    {
        _service = service;
    }


    // POST /api/transactions/5/receipt   (multipart/form-data with one part named "file")
    [HttpPost]
    [Authorize("TransactionWrite")]
    [RequestSizeLimit(MaxRequestBytes)]
    [Consumes("multipart/form-data")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Upload(int id, IFormFile file, CancellationToken cancellationToken)
    {
        await using Stream content = file.OpenReadStream();
        ReceiptUploadResult result = await _service.UploadAsync(id, content, file.Length, file.ContentType, cancellationToken);

        IActionResult response = result.Outcome switch
        {
            ReceiptUploadOutcome.Success => NoContent(),
            ReceiptUploadOutcome.NotFound => NotFound(),
            // Same 400 shape as other validation errors, keyed by the form field name.
            ReceiptUploadOutcome.Invalid => ValidationProblem(new ValidationProblemDetails(
                new Dictionary<string, string[]> { ["file"] = [result.Error!] })),
            _ => throw new InvalidOperationException($"Unexpected outcome: {result.Outcome}")
        };

        return response;
    }


    // GET /api/transactions/5/receipt  -> the image (image/jpeg or image/png)
    [HttpGet]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken)
    {
        ReceiptFile? receipt = await _service.GetAsync(id, cancellationToken);

        // File() disposes the stream once the response has been sent.
        IActionResult response = receipt is null
            ? NotFound()
            : File(receipt.Content, receipt.ContentType);

        return response;
    }


    // DELETE /api/transactions/5/receipt
    [HttpDelete]
    [Authorize("TransactionWrite")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        ServiceOutcome outcome = await _service.DeleteAsync(id, cancellationToken);

        IActionResult response = outcome == ServiceOutcome.Success
            ? NoContent()
            : NotFound();

        return response;
    }
}
