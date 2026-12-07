using FiscApi.DTOs;
using FiscApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FiscApi.Controllers;

/// <summary>
/// HTTP endpoints for transactions. Each action calls the service once and maps the result
/// to a status code. No file access or business rules here; unexpected errors are handled
/// by UseExceptionHandler in Program.cs, so there's no try/catch. Logging happens in TransactionService.
/// </summary>
[ApiController]
[Route("api/transactions")]
[Produces("application/json")]
public class TransactionsController : ControllerBase
{
    private readonly ITransactionService _service;

    public TransactionsController(ITransactionService service)
    {
        _service = service;
    }


    // GET /api/transactions?type=Expense&category=Groceries  (both filters optional)
    [HttpGet]
    [AllowAnonymous]
    [ProducesResponseType<IReadOnlyList<TransactionResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<TransactionResponse>>> GetAll(
        [FromQuery] string? type,
        [FromQuery] string? category,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<TransactionResponse> transactions = await _service.GetAllAsync(type, category, cancellationToken);
        ActionResult<IReadOnlyList<TransactionResponse>> response = Ok(transactions);

        return response;
    }


    // GET /api/transactions/5
    [HttpGet("{id:int}")]
    [AllowAnonymous]
    [ProducesResponseType<TransactionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TransactionResponse>> GetById(int id, CancellationToken cancellationToken)
    {
        TransactionResponse? transaction = await _service.GetByIdAsync(id, cancellationToken);
        ActionResult<TransactionResponse> response = transaction is null
            ? NotFound()
            : Ok(transaction);

        return response;
    }


    // POST /api/transactions
    [HttpPost]
    [Authorize("TransactionWrite")]
    [ProducesResponseType<TransactionResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TransactionResponse>> Create(
        TransactionRequest request,
        CancellationToken cancellationToken)
    {
        ServiceResult<TransactionResponse> result = await _service.CreateAsync(request, cancellationToken);

        ActionResult<TransactionResponse> response = result.Outcome switch
        {
            // 201 + Location header pointing at GET /api/transactions/{id}
            ServiceOutcome.Success => CreatedAtAction(nameof(GetById), new { id = result.Value!.Id }, result.Value),
            ServiceOutcome.Duplicate => DuplicateProblem(),
            _ => throw new InvalidOperationException($"Unexpected outcome: {result.Outcome}")
        };

        return response;
    }


    // PUT /api/transactions/5
    [HttpPut("{id:int}")]
    [Authorize("TransactionWrite")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        int id,
        TransactionRequest request,
        CancellationToken cancellationToken)
    {
        ServiceOutcome outcome = await _service.UpdateAsync(id, request, cancellationToken);

        IActionResult response = outcome switch
        {
            ServiceOutcome.Success => NoContent(),
            ServiceOutcome.NotFound => NotFound(),
            ServiceOutcome.Duplicate => DuplicateProblem(),
            _ => throw new InvalidOperationException($"Unexpected outcome: {outcome}")
        };

        return response;
    }


    // DELETE /api/transactions/5
    [HttpDelete("{id:int}")]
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

    // 409 body for the duplicate-transaction business rule, in problem-details format.
    private ObjectResult DuplicateProblem()
    {
        ObjectResult problem = Problem(
            title: "Duplicate transaction",
            detail: "A transaction with the same date, amount, and description already exists.",
            statusCode: StatusCodes.Status409Conflict);

        return problem;
    }
}
