using CancellationDemo.Domain;
using Microsoft.EntityFrameworkCore;

namespace CancellationDemo.Repository;

public interface IPaymentRepository
{
    Task<Payment?> GetAsync(
        long id,
        CancellationToken cancellationToken);

    Task AddAsync(
        Payment payment,
        CancellationToken cancellationToken);

    Task SaveChangesAsync(
        CancellationToken cancellationToken);
}

public sealed class PaymentRepository(
    AppDbContext dbContext)
    : IPaymentRepository
{
    public Task<Payment?> GetAsync(
        long id,
        CancellationToken cancellationToken)
    {
        return dbContext.Payments
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.Id == id,
                cancellationToken);
    }

    public async Task AddAsync(
        Payment payment,
        CancellationToken cancellationToken)
    {
        await dbContext.Payments.AddAsync(payment, cancellationToken);
    }

    public Task SaveChangesAsync(
        CancellationToken cancellationToken)
    {
        return dbContext.SaveChangesAsync(cancellationToken);
    }
}
