using Microsoft.Extensions.Logging.Abstractions;

namespace ChargesApi;

public class AuditLog
{
    private readonly ILogger<AuditLog> _logger;

    public AuditLog(ILogger<AuditLog> logger)
    {
        _logger = logger;
    }

// Parameterless constructor for tests or simple usage; uses NullLogger to avoid null checks
public AuditLog() : this(NullLogger<AuditLog>.Instance)
{
}

    public async Task LogChargeAsync(Charge charge, string customerEmail)
    {
        await Task.Delay(50);
        _logger.LogInformation("[audit] charge={ChargeId} amount={Amount} currency={Currency} email={Email} at={Time}", charge.Id, charge.Amount, charge.Currency, customerEmail, charge.CreatedAt);
    }
}
