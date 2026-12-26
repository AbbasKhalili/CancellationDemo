using CancellationDemo.Domain;

namespace CancellationDemo.DTOs;

public record PaymentDto(long Id, decimal Amount, PaymentStatus Status);

public record CreatePaymentRequest(decimal Amount);
