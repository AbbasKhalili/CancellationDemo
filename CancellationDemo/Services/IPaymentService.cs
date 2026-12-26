using CancellationDemo.Domain;
using CancellationDemo.DTOs;
using CancellationDemo.Repository;

namespace CancellationDemo.Services;

public interface IPaymentService
{
    Task<PaymentDto?> GetAsync(
        long id,
        CancellationToken cancellationToken);

    Task<PaymentDto> CreateAsync(
        CreatePaymentRequest request,
        CancellationToken cancellationToken);
}

public sealed class PaymentService(
    IPaymentRepository repository)
    : IPaymentService
{
    public async Task<PaymentDto?> GetAsync(
        long id,
        CancellationToken cancellationToken)
    {
        var payment = await repository.GetAsync(
            id,
            cancellationToken);

        if (payment is null)
            return null;

        return new PaymentDto(
            payment.Id,
            payment.Amount,
            payment.Status);
    }

    public async Task<PaymentDto> CreateAsync(
        CreatePaymentRequest request,
        CancellationToken cancellationToken)
    {
        var payment = new Payment
        {
            Amount = request.Amount,
            Status = PaymentStatus.Pending
        };

        await repository.AddAsync(payment, cancellationToken);

        // Check the token before the side effect (the commit).
        // A cancel after the commit does not undo the payment.
        cancellationToken.ThrowIfCancellationRequested();
        await repository.SaveChangesAsync(cancellationToken);

        return new PaymentDto(
            payment.Id,
            payment.Amount,
            payment.Status);
    }
}
