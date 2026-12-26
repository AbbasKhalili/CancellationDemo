using CancellationDemo.DTOs;
using CancellationDemo.Services;
using Microsoft.AspNetCore.Mvc;

namespace CancellationDemo.Controllers;

[ApiController]
[Route("api/[controller]")]
public class PaymentsController(IPaymentService _paymentService) : ControllerBase
{
    [HttpGet("{id:long}")]
    public async Task<IActionResult> Get(
        long id,
        CancellationToken cancellationToken)
    {
        var payment = await _paymentService.GetAsync(
            id,
            cancellationToken);

        return payment is null
            ? NotFound()
            : Ok(payment);
    }

    // POST /api/Payments
    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] CreatePaymentRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Amount <= 0)
        {
            return BadRequest(new
            {
                error = "invalid_amount",
                message = "Amount must be greater than zero."
            });
        }

        var payment = await _paymentService.CreateAsync(
            request,
            cancellationToken);

        return CreatedAtAction(
            nameof(Get),
            new { id = payment.Id },
            payment);
    }
}
